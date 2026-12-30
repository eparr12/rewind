namespace Rewind.Core.Tests;

public sealed class FakeWebApiTests
{
    // TEST-1: a client test that holds the client's next step back on a RendererThread can fail without
    // its fix only because of this. The failure the test gives reaches HttpClient at once, while the token
    // is still live, as a real handler's does from the network. If it waited on the renderer's thread as
    // well, HttpClient would see it only after the test cancels, and would make it a cancellation itself.
    [Fact]
    public void HoldAnswer_FailedWhileTheCallWaitsOnTheRenderer_FailsHttpClientsCallAtOnce()
    {
        var api = new FakeWebApi();
        using var http = new HttpClient(api);
        var answer = api.HoldAnswer("/movie");
        var sending = new RendererThread().Start(() => http.GetAsync(new Uri("https://api.test/movie"), TestContext.Current.CancellationToken));

        answer.SetException(new HttpRequestException("No such host is known."));

        Assert.IsType<HttpRequestException>(sending.Exception?.InnerException);
    }

    // As a real handler does, so that a test can stop a call while its answer is still held back.
    [Fact]
    public async Task HoldAnswer_CallerCancels_EndsTheCallWithoutTheAnswer()
    {
        using var api = new FakeWebApi();
        using var http = new HttpClient(api);
        api.HoldAnswer("/movie");
        using var caller = new CancellationTokenSource();
        var sending = http.GetAsync(new Uri("https://api.test/movie"), caller.Token);

        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }
}
