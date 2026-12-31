using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rewind.Core.Devices;

namespace Rewind.Core.Tests.Devices;

public sealed class SftpNasTests : IDisposable
{
    // Made up: 43 characters of base64, as a real one is.
    private const string NotOurs = "NotOurNas/NotOurNas/NotOurNas/NotOurNas/Not";

    // SSH.NET waits on the real clock, so these waits are real too. ShortWait is long enough for a server on this PC to
    // answer in. TooLong is less than two of them in a row, and less than the 5 seconds a wait lasts without a test's limit.
    private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan TooLong = 1.9 * ShortWait;

    // The most one piece of a file takes on its way: 32 KB, and what SSH puts around it.
    private const long OnePiece = 33 * 1024;

    // Enough for one of the two requests a delete takes, at about 160 bytes each, and too little for both.
    private const long OneRequest = 240;

    private readonly RewindPaths _paths = new() { Root = Path.Combine(Path.GetTempPath(), $"rewind-test-{Guid.NewGuid():N}") };
    private readonly ListLogger<SftpNas> _log = new();

    private string KeyFile => Path.Combine(_paths.Keys, "nas");

    public static TheoryData<string> NotPrivateKeys =>
    [
        "",
        "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIMadeUpForATestAndNotAnyonesKey rewind", // its public half
        PemEncoding.WriteString("OPENSSH PRIVATE KEY", "openssh-key-v1\0"u8), // cut short after its first few bytes
    ];

    public void Dispose()
    {
        if (Directory.Exists(_paths.Root))
        {
            Directory.Delete(_paths.Root, recursive: true);
        }
    }

    [Fact]
    public async Task ConnectAsync_OurNas_ConnectsAndLogsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);

        var answer = await NasAt(nas.Settings).ConnectAsync(ct);
        await using var connection = answer.Connection;

        Assert.Equal(NasStatus.Connected, answer.Status);
        Assert.NotNull(connection);
        Assert.Empty(_log.Entries);
    }

    // SEC-4: the register's key is never offered to a machine that isn't our NAS. The server's own log names the account
    // for every sign-in, even one that's refused. OBS-3: ours has the fingerprint to compare when the NAS is replaced.
    // The setting here is the right letters in the wrong case, which base64 tells apart.
    [Fact]
    public async Task ConnectAsync_AnotherFingerprint_AnswersSoAndWarnsWithoutSigningIn()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        var shown = nas.Settings.HostKeySha256;
        var ours = string.Concat(shown.Select(c => char.IsAsciiLetterUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)));
        nas.Settings.HostKeySha256 = ours;

        var answer = await NasAt(nas.Settings).ConnectAsync(ct);

        Assert.Equal(new(NasStatus.NotOurNas), answer);
        Assert.DoesNotContain(nas.Settings.User, await nas.LogUpToAsync("127.0.0.1 port", ct), StringComparison.Ordinal);
        Assert.Contains($"{shown}, and Nas:HostKeySha256 is {ours}", OneWarning(), StringComparison.Ordinal);
    }

    // SEC-4: our NAS has an RSA key too, but the setting is its Ed25519 key's, so even the RSA key's own fingerprint
    // doesn't get a machine trusted.
    [Fact]
    public async Task ConnectAsync_ServerWithOnlyAnRsaKey_AnswersNotOurNasAndWarnsOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct, rsaOnly: true);

        var answer = await NasAt(nas.Settings).ConnectAsync(ct);

        Assert.Equal(new(NasStatus.NotOurNas), answer);
        Assert.Contains("didn't prove it's our NAS", OneWarning(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectAsync_KeyTheNasDoesntKnow_AnswersNotLetInAndWarnsOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        PutKey(NewKey());

        var answer = await NasAt(nas.Settings).ConnectAsync(ct);

        Assert.Equal(new(NasStatus.NotLetIn), answer);
        Assert.Contains($"didn't let {nas.Settings.User} in", OneWarning(), StringComparison.Ordinal);
    }

    // A missing key is noticed here, not as Rewind starts, and before anything is asked of the NAS.
    [Fact]
    public async Task ConnectAsync_NoKeyFile_AnswersNotLetInWithoutConnecting()
    {
        using var listener = Listen();

        var answer = await NasAt(SettingsFor(listener), ShortWait).ConnectAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new(NasStatus.NotLetIn), answer);
        Assert.False(listener.Pending());
        Assert.Contains(KeyFile, OneWarning(), StringComparison.Ordinal);
    }

    // SSH.NET throws an exception of its own for the first two, and an ArgumentOutOfRangeException for the third.
    [Theory]
    [MemberData(nameof(NotPrivateKeys))]
    public async Task ConnectAsync_KeyFileThatIsntAPrivateKey_AnswersNotLetInAndWarnsOnce(string text)
    {
        using var listener = Listen();
        PutKey(text);

        var answer = await NasAt(SettingsFor(listener), ShortWait).ConnectAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new(NasStatus.NotLetIn), answer);
        Assert.Contains(KeyFile, OneWarning(), StringComparison.Ordinal);
    }

    // GEN-7: the NAS is on, but its SFTP service isn't.
    [Fact]
    public async Task ConnectAsync_NothingListening_AnswersSoAndWarnsOnce()
    {
        var listener = Listen();
        var settings = SettingsFor(listener);
        listener.Dispose();
        PutKey(NewKey());

        var answer = await NasAt(settings, ShortWait).ConnectAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new(NasStatus.NoAnswer), answer);
        Assert.Contains($"{settings.Host}, port {settings.Port}", OneWarning(), StringComparison.Ordinal);
    }

    // GEN-7: something took the call and never spoke. The wait ends at its limit.
    [Fact]
    public async Task ConnectAsync_NeverAnswered_AnswersSoOnceTheLimitIsUp()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = Listen();
        PutKey(NewKey());

        var answer = await NasAt(SettingsFor(listener), ShortWait).ConnectAsync(ct).WaitAsync(TooLong, ct);

        Assert.Equal(new(NasStatus.NoAnswer), answer);
        Assert.Contains("No answer", OneWarning(), StringComparison.Ordinal);
    }

    // GEN-7: something that calls itself an SSH server sends a first message that ends too soon, which SSH.NET throws an
    // ArgumentOutOfRangeException for.
    [Fact]
    public async Task ConnectAsync_AnswerThatMakesNoSense_AnswersNoAnswerAndWarnsOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = Listen();
        PutKey(NewKey());

        var connecting = NasAt(SettingsFor(listener), ShortWait).ConnectAsync(ct);
        using var rewind = await TakeTheCallAsync(listener, ct);
        await rewind.GetStream().WriteAsync("SSH-2.0-Nonsense\r\n\0\0\0\u000c\u0004\u00141234560000"u8.ToArray(), ct);

        Assert.Equal(new(NasStatus.NoAnswer), await connecting);
        Assert.Contains("No answer", OneWarning(), StringComparison.Ordinal);
    }

    // The register's key is there, so only the missing host stops this. To .NET an empty name is this PC, so a connection
    // that was opened all the same would get some other answer, and a warning.
    [Fact]
    public async Task ConnectAsync_NotSetUp_OpensNoConnection()
    {
        PutKey(NewKey());

        var answer = await NasAt(new(), ShortWait).ConnectAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new(NasStatus.NotSetUp), answer);
        Assert.Empty(_log.Entries);
    }

    // There's no key file, so a call that started all the same would warn about that.
    [Fact]
    public async Task ConnectAsync_CancelledBeforeItStarts_ThrowsAndLogsNothing()
    {
        using var listener = Listen();
        var nas = NasAt(SettingsFor(listener), ShortWait);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => nas.ConnectAsync(new CancellationToken(canceled: true)));

        Assert.Empty(_log.Entries);
    }

    [Fact]
    public async Task ConnectAsync_CancelledWhileItWaits_ThrowsAtOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = Listen();
        PutKey(NewKey());
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var connecting = NasAt(SettingsFor(listener)).ConnectAsync(cancel.Token);
        using var rewind = await TakeTheCallAsync(listener, ct);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(TooLong, ct));
    }

    // SSH.NET doesn't hear a cancel once the two ends start agreeing on keys. That wait still ends at its limit, and by
    // then it's the caller's cancel, not a NAS that didn't answer, so the log has no warning.
    [Fact]
    public async Task ConnectAsync_CancelledDuringTheKeyExchange_ThrowsAndLogsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = Listen();
        PutKey(NewKey());
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var connecting = NasAt(SettingsFor(listener), ShortWait).ConnectAsync(cancel.Token);
        using var rewind = await TakeTheCallAsync(listener, ct);
        await rewind.GetStream().WriteAsync("SSH-2.0-Silent\r\n"u8.ToArray(), ct);
        await ReadPastTheFirstLineAsync(rewind.GetStream(), ct);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(TooLong, ct));
        Assert.Empty(_log.Entries);
    }

    // Close Out starts on the screens' thread. Work that came back to it would stop here, since nothing runs its queue.
    [Fact]
    public async Task ConnectAsync_FromTheScreensThread_NeverComesBackToIt()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = Listen();
        PutKey(NewKey());

        var connecting = new RendererThread().Start(() => NasAt(SettingsFor(listener), ShortWait).ConnectAsync(ct));

        await connecting.WaitAsync(TooLong, ct);
    }

    // The same for the calls on the connection. The NAS has gone silent, so each hands back while it still waits. An answer
    // that was quick enough to be in by then would leave nothing to come back.
    [Fact]
    public async Task PutListAndDeleteAsync_FromTheScreensThread_NeverComeBackToIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        using var cable = new NasCable(nas.Settings);
        await using var connection = await ConnectAsync(nas.Settings, ct, ShortWait);
        var file = await WriteFileAsync(100, ct);
        cable.Pull();

        var putting = new RendererThread().Start(() => connection.PutAsync(file, "backups/tonight.db", ct));
        var listing = new RendererThread().Start(() => connection.ListFilesAsync("backups", ct));
        var deleting = new RendererThread().Start(() => connection.DeleteAsync("backups/tonight.db", ct));

        await Assert.ThrowsAsync<NasException>(() => putting.WaitAsync(TooLong, ct));
        await Assert.ThrowsAsync<NasException>(() => listing.WaitAsync(TooLong, ct));
        await Assert.ThrowsAsync<NasException>(() => deleting.WaitAsync(TooLong, ct));
    }

    // The NAS's own log has each connection's end.
    [Fact]
    public async Task DisposeAsync_OurNas_ClosesTheConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        var connection = await ConnectAsync(nas.Settings, ct);

        await connection.DisposeAsync();

        var log = await nas.LogUpToAsync("Disconnected from user", ct);
        Assert.Contains("Disconnected from user", log, StringComparison.Ordinal);
    }

    // SSH.NET gives a silent NAS a second to say goodbye, and the screens' thread would stop for it.
    [Fact]
    public async Task DisposeAsync_SilentNas_HandsBackBeforeItsDone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        using var cable = new NasCable(nas.Settings);
        var connection = await ConnectAsync(nas.Settings, ct);
        cable.Pull();

        var disposing = connection.DisposeAsync().AsTask();
        var handedBack = !disposing.IsCompleted;
        await disposing.WaitAsync(TooLong, ct);

        Assert.True(handedBack);
    }

    // ADR-0013: whole, over a longer one, though an earlier put was cut short and left a longer .partial still. The file is
    // several pieces long, since one goes up a piece at a time.
    [Fact]
    public async Task PutAsync_LongerFileThere_ReplacesItWhole()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        await using var connection = await ConnectAsync(nas.Settings, ct);
        var file = await WriteFileAsync(100_000, ct);
        var onNas = Path.Combine(nas.Files, "backups", "tonight.db");
        await File.WriteAllBytesAsync(onNas, new byte[200_000], ct);
        await File.WriteAllBytesAsync(onNas + ".partial", new byte[300_000], ct);

        await connection.PutAsync(file, "backups/tonight.db", ct);

        Assert.Equal(await File.ReadAllBytesAsync(file, ct), await File.ReadAllBytesAsync(onNas, ct));
        Assert.Equal([onNas], Directory.EnumerateFileSystemEntries(Path.Combine(nas.Files, "backups")));
    }

    [Fact]
    public async Task PutAsync_FolderThatIsntThere_ThrowsNasException()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        await using var connection = await ConnectAsync(nas.Settings, ct);
        var file = await WriteFileAsync(100, ct);

        var failure = await Assert.ThrowsAsync<NasException>(() => connection.PutAsync(file, "nowhere/tonight.db", ct));

        Assert.Equal("The NAS didn't take nowhere/tonight.db.", failure.Message);
    }

    // One connection can take many files, and a server lets it have only so many open at once. This one allows fewer than
    // the test puts, so each has to be closed once it's up.
    [Fact]
    public async Task PutAsync_MoreFilesThanCanBeOpenAtOnce_PutsThemAll()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct, limit: TestNas.FewOpenFiles);
        await using var connection = await ConnectAsync(nas.Settings, ct);
        var file = await WriteFileAsync(100, ct);

        for (var i = 1; i <= 40; i++)
        {
            await connection.PutAsync(file, $"catalog/thumbs/{i}.jpg", ct);
        }

        Assert.Equal(40, Directory.EnumerateFiles(Path.Combine(nas.Files, "catalog", "thumbs"), "*.jpg").Count());
    }

    // ADR-0013: the old file is still there, whole, and what went up of the new one isn't. The longer file is refused at its
    // first piece, and the shorter one at its last, which SSH.NET holds back until it's flushed.
    [Theory]
    [InlineData(100_000)]
    [InlineData(5_000)]
    public async Task PutAsync_NasIsFull_ThrowsAndLeavesTheOldFileAlone(int length)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct, limit: TestNas.NoRoom);
        await using var connection = await ConnectAsync(nas.Settings, ct);
        var file = await WriteFileAsync(length, ct);
        var onNas = Path.Combine(nas.Files, "backups", "tonight.db");
        await File.WriteAllTextAsync(onNas, "the old one", ct);

        await Assert.ThrowsAsync<NasException>(() => connection.PutAsync(file, "backups/tonight.db", ct));

        Assert.Equal([onNas], Directory.EnumerateFileSystemEntries(Path.Combine(nas.Files, "backups")));
        Assert.Equal("the old one", await File.ReadAllTextAsync(onNas, ct));
    }

    // The same when a folder stands where the file goes, so it goes up whole and then can't take its place.
    [Fact]
    public async Task PutAsync_FolderInItsPlace_ThrowsAndLeavesNoPartial()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        await using var connection = await ConnectAsync(nas.Settings, ct);
        var file = await WriteFileAsync(100, ct);
        var inTheWay = Path.Combine(nas.Files, "backups", "tonight.db");
        Directory.CreateDirectory(inTheWay);

        await Assert.ThrowsAsync<NasException>(() => connection.PutAsync(file, "backups/tonight.db", ct));

        Assert.Equal([inTheWay], Directory.EnumerateFileSystemEntries(Path.Combine(nas.Files, "backups")));
    }

    // The NAS is never blamed for a file of ours, so this throws what the read threw.
    [Fact]
    public async Task PutAsync_FileWeCantRead_ThrowsWhatTheReadThrew()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        await using var connection = await ConnectAsync(nas.Settings, ct);

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => connection.PutAsync(Path.Combine(_paths.Root, "missing.db"), "backups/tonight.db", ct));
    }

    // A link is left out, since a delete goes through one to the file it points to.
    [Fact]
    public async Task ListFilesAsync_FilesAFolderAndALink_ListsTheFilesWithTheirLengths()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct); // its catalog folder has thumbs in it
        await using var connection = await ConnectAsync(nas.Settings, ct);
        await File.WriteAllBytesAsync(Path.Combine(nas.Files, "catalog", "catalog.json"), new byte[1234], ct);
        await File.WriteAllBytesAsync(Path.Combine(nas.Files, "catalog", "empty.txt"), [], ct);
        File.CreateSymbolicLink(Path.Combine(nas.Files, "catalog", "link.txt"), "empty.txt");

        var files = await connection.ListFilesAsync("catalog", ct);

        Assert.Equal([new("catalog.json", 1234), new("empty.txt", 0)], files.OrderBy(file => file.Name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task ListFilesAsync_ServerStoppedSinceTheLastCall_ThrowsNasException()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        await using var connection = await ConnectAsync(nas.Settings, ct);
        await connection.ListFilesAsync("backups", ct);
        await nas.StopAsync();

        var failure = await Assert.ThrowsAsync<NasException>(() => connection.ListFilesAsync("backups", ct));

        Assert.Equal("The NAS didn't list backups.", failure.Message);
    }

    [Fact]
    public async Task ListFilesAsync_ServerSilentSinceTheLastCall_ThrowsOnceTheLimitIsUp()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        using var cable = new NasCable(nas.Settings);
        await using var connection = await ConnectAsync(nas.Settings, ct, ShortWait);
        await connection.ListFilesAsync("backups", ct);
        cable.Pull();

        await Assert.ThrowsAsync<NasException>(() => connection.ListFilesAsync("backups", ct).WaitAsync(TooLong, ct));
    }

    [Fact]
    public async Task ListFilesAsync_CancelledWhileItWaits_ThrowsAtOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        using var cable = new NasCable(nas.Settings);
        await using var connection = await ConnectAsync(nas.Settings, ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cable.Pull();

        var listing = connection.ListFilesAsync("backups", cancel.Token);
        await cable.Pulled.WaitAsync(TooLong, ct);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => listing.WaitAsync(TooLong, ct));
    }

    // SSH.NET's limit doesn't reach a send that waits for room in the network's buffers: with a limit of 2 seconds, its own
    // UploadFile was still waiting after 20. So Rewind never has more than one piece on its way. A silent NAS is waited for
    // once, not once for each step, even when it's a file's last piece that gets no answer. The shorter file is all last piece.
    [Theory]
    [InlineData(4_000_000, 1_000_000)]
    [InlineData(15_000, 5_000)]
    public async Task PutAsync_NasGoesSilentPartway_ThrowsOnceTheLimitIsUpHavingSentOnePiece(int length, long sentFirst)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        using var cable = new NasCable(nas.Settings);
        await using var connection = await ConnectAsync(nas.Settings, ct, ShortWait);
        var file = await WriteFileAsync(length, ct);
        cable.Pull(after: sentFirst);

        var putting = connection.PutAsync(file, "backups/tonight.db", ct);
        await cable.Pulled.WaitAsync(TooLong, ct);

        await Assert.ThrowsAsync<NasException>(() => putting.WaitAsync(TooLong, ct));
        Assert.InRange(cable.Lost, 1, OnePiece);
    }

    // As the NAS is asked to open the file, with part of it up, and with its last piece on the way.
    [Theory]
    [InlineData(4_000_000, 0)]
    [InlineData(4_000_000, 1_000_000)]
    [InlineData(15_000, 5_000)]
    public async Task PutAsync_CancelledWhileItWaits_ThrowsAtOnce(int length, long sentFirst)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        using var cable = new NasCable(nas.Settings);
        await using var connection = await ConnectAsync(nas.Settings, ct);
        var file = await WriteFileAsync(length, ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cable.Pull(after: sentFirst);

        var putting = connection.PutAsync(file, "backups/tonight.db", cancel.Token);
        await cable.Pulled.WaitAsync(TooLong, ct);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => putting.WaitAsync(TooLong, ct));
    }

    [Fact]
    public async Task DeleteAsync_FileOnTheNas_DeletesThatOneAlone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        await using var connection = await ConnectAsync(nas.Settings, ct);
        var thumbs = Path.Combine(nas.Files, "catalog", "thumbs");
        await File.WriteAllBytesAsync(Path.Combine(thumbs, "948.jpg"), [], ct);
        await File.WriteAllBytesAsync(Path.Combine(thumbs, "948-2368c0e9.jpg"), [], ct);

        await connection.DeleteAsync("catalog/thumbs/948.jpg", ct);

        Assert.Equal([Path.Combine(thumbs, "948-2368c0e9.jpg")], Directory.EnumerateFileSystemEntries(thumbs));
    }

    [Fact]
    public async Task DeleteAsync_FileThatIsntThere_ThrowsNasException()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        await using var connection = await ConnectAsync(nas.Settings, ct);

        var failure = await Assert.ThrowsAsync<NasException>(() => connection.DeleteAsync("catalog/thumbs/948.jpg", ct));

        Assert.Equal("The NAS didn't delete catalog/thumbs/948.jpg.", failure.Message);
    }

    // Why a list leaves links out: SSH.NET asks the NAS where the path leads, and deletes what's there. The link stays, and
    // then points to nothing.
    [Fact]
    public async Task DeleteAsync_Link_DeletesTheFileItPointsTo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        await using var connection = await ConnectAsync(nas.Settings, ct);
        var page = Path.Combine(nas.Files, "catalog", "index.html");
        await File.WriteAllBytesAsync(page, [], ct);
        var link = File.CreateSymbolicLink(Path.Combine(nas.Files, "catalog", "thumbs", "948.jpg"), page);

        await connection.DeleteAsync("catalog/thumbs/948.jpg", ct);

        Assert.False(File.Exists(page));
        Assert.Equal([link.FullName], Directory.EnumerateFileSystemEntries(Path.Combine(nas.Files, "catalog", "thumbs")));
    }

    // SSH.NET asks the NAS where the file is, and then to delete it. Whichever gets no answer, that's the one wait. The file
    // is there, so a delete that got through would throw nothing.
    [Theory]
    [InlineData(0)]
    [InlineData(OneRequest)]
    public async Task DeleteAsync_NasGoesSilent_ThrowsOnceTheLimitIsUp(long sentFirst)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        using var cable = new NasCable(nas.Settings);
        await using var connection = await ConnectAsync(nas.Settings, ct, ShortWait);
        await File.WriteAllBytesAsync(Path.Combine(nas.Files, "catalog", "thumbs", "948.jpg"), [], ct);
        cable.Pull(after: sentFirst);

        await Assert.ThrowsAsync<NasException>(() => connection.DeleteAsync("catalog/thumbs/948.jpg", ct).WaitAsync(TooLong, ct));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(OneRequest)]
    public async Task DeleteAsync_CancelledWhileItWaits_ThrowsAtOnce(long sentFirst)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var nas = await TestNas.StartAsync(_paths, ct);
        using var cable = new NasCable(nas.Settings);
        await using var connection = await ConnectAsync(nas.Settings, ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cable.Pull(after: sentFirst);

        var deleting = connection.DeleteAsync("catalog/thumbs/948.jpg", cancel.Token);
        await cable.Pulled.WaitAsync(TooLong, ct);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => deleting.WaitAsync(TooLong, ct));
    }

    // A clerk is waiting for the checklist.
    [Fact]
    public void WaitLimit_UnlessATestSetsIt_IsFiveSeconds() =>
        Assert.Equal(TimeSpan.FromSeconds(5), NasAt(new()).WaitLimit);

    private SftpNas NasAt(NasOptions settings, TimeSpan? waitLimit = null)
    {
        var (options, paths) = (Options.Create(settings), Options.Create(_paths));
        return waitLimit is { } limit ? new(options, paths, _log) { WaitLimit = limit } : new(options, paths, _log);
    }

    private async Task<INasConnection> ConnectAsync(NasOptions settings, CancellationToken cancellationToken, TimeSpan? waitLimit = null)
    {
        var answer = await NasAt(settings, waitLimit).ConnectAsync(cancellationToken);
        Assert.NotNull(answer.Connection);
        return answer.Connection;
    }

    // The text of the one entry in the log, once it's shown to be a warning with its reason, and to have none of the
    // private key in it (SEC-7).
    private string OneWarning()
    {
        var (level, message, exception) = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.NotNull(exception);
        var written = $"{message}{Environment.NewLine}{exception}";
        var key = File.Exists(KeyFile) ? File.ReadAllLines(KeyFile).Where(line => line.Length > 0 && !line.StartsWith('-')) : [];
        Assert.All(key, line => Assert.DoesNotContain(line, written, StringComparison.Ordinal));
        return message;
    }

    private void PutKey(string text)
    {
        Directory.CreateDirectory(_paths.Keys);
        File.WriteAllText(KeyFile, text);
    }

    private static string NewKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return key.ExportECPrivateKeyPem();
    }

    private async Task<string> WriteFileAsync(int length, CancellationToken cancellationToken)
    {
        var bytes = new byte[length];
        new Random(42).NextBytes(bytes); // TEST-4
        var file = Path.Combine(_paths.Root, "tonight.db");
        await File.WriteAllBytesAsync(file, bytes, cancellationToken);
        return file;
    }

    private static TcpListener Listen()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return listener;
    }

    // A limit, so a Rewind that never calls fails the test instead of holding it up for good.
    private static Task<TcpClient> TakeTheCallAsync(TcpListener listener, CancellationToken cancellationToken) =>
        listener.AcceptTcpClientAsync(cancellationToken).AsTask().WaitAsync(TooLong, cancellationToken);

    private static NasOptions SettingsFor(TcpListener listener) => new()
    {
        Host = "127.0.0.1",
        Port = ((IPEndPoint)listener.LocalEndpoint).Port,
        HostKeySha256 = NotOurs,
    };

    // SSH.NET names itself on the first line, and starts on the keys after it.
    private static async Task ReadPastTheFirstLineAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var next = new byte[1];
        do
        {
            await stream.ReadExactlyAsync(next, cancellationToken);
        }
        while (next[0] != '\n');

        await stream.ReadExactlyAsync(next, cancellationToken);
    }
}
