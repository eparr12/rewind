using Rewind.Core.Devices;

namespace Rewind.Core.Tests;

/// <summary>
/// Our NAS, as each test sets it up (TEST-5), with its files in memory. It records each call it gets, in order, and a
/// test can have any one of them fail, or have something done as it ends, such as a cancel. A call that's cancelled
/// before it starts never gets here, and neither does a put whose file can't be read, as with <see cref="SftpNas"/>.
/// </summary>
internal sealed class FakeNas : INas, INasConnection
{
    private readonly List<string> _calls = [];

    /// <summary>What comes of connecting. Only <see cref="NasStatus.Connected"/> comes with a connection.</summary>
    public NasStatus Status { get; init; } = NasStatus.Connected;

    /// <summary>What's on it: each file's bytes, by its path, such as catalog/catalog.json. Capitals count, as on Linux.</summary>
    public SortedDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>The calls it got, in order, such as "connect" and "put backups/rewind-2026-10-23-2215.db".</summary>
    public IReadOnlyList<string> Calls => _calls;

    /// <summary>Which call fails, by its place in <see cref="Calls"/>, as one does when the NAS goes away.</summary>
    public int? FailsAt { get; init; }

    /// <summary>What to do as each call ends, given its place in <see cref="Calls"/>.</summary>
    public Action<int>? AfterEach { get; init; }

    public Task<NasAnswer> ConnectAsync(CancellationToken cancellationToken) =>
        AnswerAsync("connect", () => new NasAnswer(Status, Status == NasStatus.Connected ? this : null), cancellationToken);

    public Task<IReadOnlyList<NasFile>> ListFilesAsync(string folder, CancellationToken cancellationToken) =>
        AnswerAsync<IReadOnlyList<NasFile>>($"list {folder}", () => [.. FilesIn(folder)], cancellationToken);

    public async Task PutAsync(string file, string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(file, cancellationToken);
        await AnswerAsync($"put {path}", () => Files[path] = bytes, cancellationToken);
        Files.Remove(path + ".partial"); // the file goes up under this name first, so one that was there becomes it
    }

    public Task DeleteAsync(string path, CancellationToken cancellationToken) =>
        AnswerAsync($"delete {path}", () => Files.Remove(path) ? path : throw Failure($"no {path}"), cancellationToken);

    public ValueTask DisposeAsync() => new(AnswerAsync("dispose", () => this, CancellationToken.None));

    // The files right in a folder, and none of those in the folders inside it.
    private IEnumerable<NasFile> FilesIn(string folder) =>
        from file in Files
        let slash = file.Key.LastIndexOf('/')
        where file.Key[..slash] == folder
        select new NasFile(file.Key[(slash + 1)..], file.Value.Length);

    private Task<T> AnswerAsync<T>(string call, Func<T> answer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var place = _calls.Count;
        _calls.Add(call);
        if (place == FailsAt)
        {
            throw Failure(call);
        }

        var answered = answer();
        AfterEach?.Invoke(place);
        return Task.FromResult(answered);
    }

    private static NasException Failure(string what) => new($"The test's NAS failed: {what}", new IOException());
}
