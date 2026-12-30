using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Channels;

namespace Rewind.Core.Tests;

/// <summary>
/// A web API for tests, such as TMDB's or UPCitemdb's (TEST-5): each request gets the answer set up
/// for its path and query, or 404 Not Found, and is recorded. Nothing goes over the network.
/// </summary>
internal class FakeWebApi : HttpMessageHandler
{
    private readonly Dictionary<string, Func<Task<HttpResponseMessage>>> _answers = new(StringComparer.Ordinal);
    private readonly List<SentRequest> _requests = [];
    private readonly Channel<SentRequest> _sent = Channel.CreateUnbounded<SentRequest>();

    /// <summary>Every request so far, oldest first.</summary>
    public IReadOnlyList<SentRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>Waits for the next request, such as one a background service makes in its own time.</summary>
    public ValueTask<SentRequest> NextRequestAsync(CancellationToken cancellationToken) => _sent.Reader.ReadAsync(cancellationToken);

    public void AnswerJson(string pathAndQuery, string json, HttpStatusCode status = HttpStatusCode.OK) =>
        Answer(pathAndQuery, () => Json(json, status));

    public void AnswerJpeg(string path, byte[] jpeg) =>
        Answer(path, () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(jpeg) { Headers = { ContentType = new MediaTypeHeaderValue("image/jpeg") } },
        });

    /// <summary>Answers 200 OK with a web page, as a Wi-Fi sign-in page does.</summary>
    public void AnswerHtml(string pathAndQuery) =>
        Answer(pathAndQuery, () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><body>Sign in to the Wi-Fi</body></html>", Encoding.UTF8, "text/html"),
        });

    /// <summary>Answers with this body, sent as this Content-Type, such as "application/json; charset=windows-1252".</summary>
    public void AnswerAs(string pathAndQuery, string body, string contentType, HttpStatusCode status = HttpStatusCode.OK) =>
        Answer(pathAndQuery, () => new HttpResponseMessage(status)
        {
            Content = new StringContent(body) { Headers = { ContentType = MediaTypeHeaderValue.Parse(contentType) } },
        });

    public void AnswerStatus(string pathAndQuery, HttpStatusCode status) =>
        Answer(pathAndQuery, () => new HttpResponseMessage(status));

    /// <summary>Throws instead of answering, as HttpClient does when the register is offline or the API is slow.</summary>
    public void Throw(string pathAndQuery, Exception exception) =>
        _answers[pathAndQuery] = () => throw exception;

    /// <summary>Answers with what the task gives, once it does, such as an answer the test holds back.</summary>
    public void AnswerLater(string pathAndQuery, Func<Task<HttpResponseMessage>> answer) =>
        _answers[pathAndQuery] = answer;

    /// <summary>
    /// Holds the answer back until the test gives it, with SetResult or SetException. Whatever waits on
    /// it runs then and there, so once SetException returns, HttpClient has the failure, as it would from
    /// the network, and only the caller's own next step can still be waiting its turn, such as on a
    /// <see cref="RendererThread"/>.
    /// </summary>
    public TaskCompletionSource<HttpResponseMessage> HoldAnswer(string pathAndQuery)
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>();
        AnswerLater(pathAndQuery, () => answer.Task);
        return answer;
    }

    protected static HttpResponseMessage Json(string json, HttpStatusCode status) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected void Answer(string pathAndQuery, Func<HttpResponseMessage> answer) =>
        _answers[pathAndQuery] = () => Task.FromResult(answer());

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // HttpClient always gives the request its URI before a handler sees it.
        var uri = request.RequestUri!;
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(", ", h.Value), StringComparer.OrdinalIgnoreCase);
        var sent = new SentRequest(uri, headers);
        lock (_requests)
        {
            _requests.Add(sent);
        }

        _sent.Writer.TryWrite(sent);

        // A real handler answers from the network's own threads and never comes back to the caller's
        // context, so an answer the test gives later reaches HttpClient at once, wherever the caller is
        // waiting. It also stops waiting for one as soon as the caller cancels.
        return _answers.TryGetValue(uri.PathAndQuery, out var answer)
            ? await answer().WaitAsync(cancellationToken).ConfigureAwait(false)
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    /// <summary>One request the API received.</summary>
    /// <param name="Uri">Where it went.</param>
    /// <param name="Headers">Its headers, by name, each with its values joined by commas.</param>
    public sealed record SentRequest(Uri Uri, IReadOnlyDictionary<string, string> Headers)
    {
        /// <summary>Its Authorization header, or null when it had none.</summary>
        public string? Authorization => Headers.GetValueOrDefault("Authorization");
    }
}
