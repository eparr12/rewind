using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rewind.Core.Catalog;
using Rewind.Core.CloseOut;
using Rewind.Core.Data;
using Rewind.Core.Devices;
using Rewind.Core.Tests.Devices;

namespace Rewind.Core.Tests.CloseOut;

public sealed class NasCopierTests
{
    private const string Tonight = "rewind-2026-10-23-2215.db";
    private const string LastWeek = "rewind-2026-10-16-2215.db";
    private const string Halloween = "948-2368c0e9.jpg";
    private const string Jaws = "578-c5ff25bd.jpg";

    // Written out here, not by PhoneCatalog: two movies with pictures, and between them one with none.
    private const string Catalog = """
        {"version":1,"generatedAt":"2026-10-24T02:15:00Z","movies":[
        {"title":"Halloween","year":1978,"rating":"R","minutes":91,"genres":["Horror"],"thumb":"thumbs/948-2368c0e9.jpg","upcs":["043396012356"]},
        {"title":"Home Movies","year":null,"rating":null,"minutes":null,"genres":[],"thumb":null,"upcs":[]},
        {"title":"Jaws","year":1975,"rating":"PG","minutes":124,"genres":["Adventure","Horror"],"thumb":"thumbs/578-c5ff25bd.jpg","upcs":[]}]}
        """;

    // A first copy, to a NAS that has only the plain pictures Build Plan 7.1 put there by hand. The tests name a call by
    // its place in here.
    private static readonly string[] EveryCall =
    [
        "connect",
        "list backups",
        $"put backups/{Tonight}",
        $"put backups/{LastWeek}",
        "list catalog/thumbs",
        $"put catalog/thumbs/{Halloween}",
        $"put catalog/thumbs/{Jaws}",
        "put catalog/index.html",
        "put catalog/tmdb-logo.svg",
        "put catalog/sw.js",
        "put catalog/catalog.json",
        "list catalog/thumbs",
        "delete catalog/thumbs/578.jpg",
        "delete catalog/thumbs/948.jpg",
        "dispose",
    ];

    // A copy to a NAS that has every backup and thumbnail.
    private static readonly string[] OnlyTheAppAndTheCatalog =
    [
        "connect",
        "list backups",
        "list catalog/thumbs",
        "put catalog/index.html",
        "put catalog/tmdb-logo.svg",
        "put catalog/sw.js",
        "put catalog/catalog.json",
        "list catalog/thumbs",
        "dispose",
    ];

    // SSH.NET waits on the real clock, so this wait is real too, and long enough for a server on this PC to answer in.
    private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(1.5);

    // ADR-0020: the newest backup first, so a NAS that fills up partway has tonight's, and catalog.json after the last
    // thumbnail, so it never names one that isn't there. Between them goes the phone app, with sw.js after the files it
    // names, since a phone looks for a new version by that one alone (ADR-0024). Only then is anything deleted.
    [Fact]
    public async Task CopyAsync_FirstCopy_SendsTheCatalogLastAndThenDeletes()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        var nas = NasWithPlainPictures();

        var copy = await CopierFor(rewind, nas).CopyAsync(ct);

        Assert.Equal(new(NasCopyStatus.Copied, 2, 2), copy);
        Assert.Equal(EveryCall, nas.Calls);
    }

    [Fact]
    public async Task CopyAsync_FirstCopy_PutsEachFileInItsPlaceByteForByte()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        var nas = NasWithPlainPictures();

        await CopierFor(rewind, nas).CopyAsync(ct);

        Assert.Equal(UpToDate(rewind), nas.Files);
    }

    // By name and length, so nothing on the NAS is ever read back: what it has here is as long as ours, with none of the
    // same bytes. The phone app and catalog.json go every time.
    [Fact]
    public async Task CopyAsync_NasHasThemAll_SendsOnlyTheAppAndTheCatalog()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        var nas = new FakeNas();
        var log = new ListLogger<NasCopier>();
        foreach (var (path, ours) in UpToDate(rewind))
        {
            nas.Files[path] = new byte[ours.Length];
        }

        var copy = await CopierFor(rewind, nas, log).CopyAsync(ct);

        Assert.Equal(new(NasCopyStatus.Copied, 0, 0), copy);
        Assert.Equal(OnlyTheAppAndTheCatalog, nas.Calls);
        Assert.Equal([LogLevel.Information], log.Entries.Select(entry => entry.Level));
    }

    // An edit can leave a file as long as it was, and a new stamp always leaves sw.js so. Both nights' files are the same
    // lengths here, and the NAS still has the new version after the second (ADR-0024).
    [Fact]
    public async Task CopyAsync_NewVersionOfTheSameLengths_ReplacesTheOldOne()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        var nas = NasWithPlainPictures();
        var copier = CopierFor(rewind, nas);
        await copier.CopyAsync(ct);
        await PutAppAsync(rewind, version: 2, ct);

        await copier.CopyAsync(ct);

        Assert.Equal(UpToDate(rewind), nas.Files);
    }

    // GEN-7: an app that isn't there, or has lost its sw.js, holds up nothing else. None of it goes, since part of an app
    // would only spoil the one on the NAS.
    [Theory]
    [InlineData("phone")]
    [InlineData("phone/sw.js")]
    public async Task CopyAsync_NoWholeApp_SendsTheRestAndWarnsOnce(string missing)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        Directory.Move(OnRegister(rewind, missing), OnRegister(rewind, $"{missing}.old")); // it moves a file too
        var nas = NasWithPlainPictures();
        var log = new ListLogger<NasCopier>();

        var copy = await CopierFor(rewind, nas, log).CopyAsync(ct);

        Assert.Equal(new(NasCopyStatus.Copied, 2, 2), copy);
        Assert.Equal([.. EveryCall[..7], .. EveryCall[10..]], nas.Calls);
        var warning = Assert.Single(log.Entries, entry => entry.Level >= LogLevel.Warning);
        Assert.Equal(
            (LogLevel.Warning, $"The phone app isn't in {OnRegister(rewind, "phone")}, or its sw.js isn't, so none of it goes to the NAS, which keeps the app it has; a new build of Rewind puts it back there"),
            (warning.Level, warning.Message));
    }

    // Such as the empty file that a power cut soon after a put can leave on the NAS. Ours are whole, so there's nothing for
    // anyone to put right, and the log has no warning.
    [Fact]
    public async Task CopyAsync_ShorterFilesOnTheNas_AreReplacedWithoutAWarning()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        var nas = new FakeNas();
        var log = new ListLogger<NasCopier>();
        foreach (var (path, ours) in UpToDate(rewind))
        {
            nas.Files[path] = new byte[ours.Length - 1];
        }

        var copy = await CopierFor(rewind, nas, log).CopyAsync(ct);

        Assert.Equal(new(NasCopyStatus.Copied, 2, 2), copy);
        Assert.Equal(UpToDate(rewind), nas.Files);
        Assert.Equal([LogLevel.Information], log.Entries.Select(entry => entry.Level));
    }

    // Neither a backup nor the picture under a name ever changes, so here it's ours that have lost a byte, as on a failing
    // disk. The NAS's may be the last good ones, so they stay, and the log has one warning for each (ADR-0022). The phone
    // app and catalog.json do change, so they go whatever their length.
    [Fact]
    public async Task CopyAsync_LongerFilesOnTheNas_AreLeftAloneWithAWarningForEach()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        var nas = new FakeNas();
        var log = new ListLogger<NasCopier>();
        foreach (var (path, ours) in UpToDate(rewind))
        {
            nas.Files[path] = new byte[ours.Length + 1];
        }

        var copy = await CopierFor(rewind, nas, log).CopyAsync(ct);

        Assert.Equal(new(NasCopyStatus.Copied, 0, 0), copy);
        Assert.Equal(OnlyTheAppAndTheCatalog, nas.Calls);
        Assert.Equal(
            [ShorterHere(Tonight, 7, 8), ShorterHere(LastWeek, 8, 9), ShorterHere(Halloween, 6, 7), ShorterHere(Jaws, 5, 6)],
            log.Entries.Where(entry => entry.Level >= LogLevel.Warning).Select(entry => (entry.Level, entry.Message)));
    }

    // SEC-2: only what catalog.json names ever reaches the phones. The outbox has a picture that it doesn't name, one that
    // a crash left unfinished, and the time of the last copy, which stays on the register (ADR-0021). In the backups folder
    // only a backup counts as one: the README says to keep the scanner driver's installer there.
    [Theory]
    [InlineData("outbox/thumbs/4232-2368c0e9.jpg")]
    [InlineData("outbox/thumbs/578-c5ff25bd.jpg.partial")]
    [InlineData("outbox/last-nas-copy.txt")]
    [InlineData("backups/TEEMI-VCOM-Driver-Setup.exe")]
    [InlineData("backups/rewind-2026-10-09-2215.db.partial")]
    public async Task CopyAsync_StrayFileOnTheRegister_IsNeverSent(string stray)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        await PutAsync(rewind, stray, [0x53], ct);
        var nas = new FakeNas();

        await CopierFor(rewind, nas).CopyAsync(ct);

        // The calls, and not what's there at the end: a picture that catalog.json doesn't name would be gone again by then.
        Assert.Equal([.. EveryCall[..12], "dispose"], nas.Calls);
    }

    // ADR-0019's leftovers all go from catalog/thumbs: a plain picture, a replaced one, a retired movie's, one with the
    // right name in other capitals, and two that were cut short. The put of Jaws turns one of those into the finished file,
    // so a list from before the puts would have the NAS asked for a file that's gone. Nothing else is touched: a backup
    // the register no longer keeps, one cut short, a file that has left the phone app, and a folder in catalog/thumbs.
    [Fact]
    public async Task CopyAsync_MoreOnTheNas_DeletesOnlyThumbnailsTheCatalogDoesntName()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        string[] kept =
        [
            "backups/rewind-2026-01-02-2100.db",
            "backups/rewind-2026-01-09-2100.db.partial",
            "catalog/old-app.js",
            "catalog/thumbs/kept/948.jpg",
        ];
        string[] leftovers =
        [
            "catalog/thumbs/578-c5ff25bd.jpg.partial",
            "catalog/thumbs/578-9f86d081.jpg",
            "catalog/thumbs/948-2368C0E9.jpg",
            "catalog/thumbs/948.jpg",
            "catalog/thumbs/4232-2368c0e9.jpg",
            "catalog/thumbs/4232-9f86d081.jpg.partial",
        ];
        var nas = new FakeNas();
        foreach (var path in kept.Concat(leftovers))
        {
            nas.Files[path] = new byte[6]; // as long as our picture of Halloween, so only its name tells 948-2368C0E9.jpg from it
        }

        await CopierFor(rewind, nas).CopyAsync(ct);

        Assert.Equal(UpToDate(rewind).Keys.Concat(kept).Order(StringComparer.Ordinal), nas.Files.Keys);
    }

    // Information (OBS-3): a Close Out step, with what went, and then which thumbnails were deleted. The NAS has last week's
    // backup by now, so only tonight's counts.
    [Fact]
    public async Task CopyAsync_Copied_CountsAndLogsWhatWentAndEachThumbnailDeleted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        var nas = NasWithPlainPictures();
        nas.Files[$"backups/{LastWeek}"] = await File.ReadAllBytesAsync(OnRegister(rewind, $"backups/{LastWeek}"), ct);
        var log = new ListLogger<NasCopier>();

        var copy = await CopierFor(rewind, nas, log).CopyAsync(ct);

        Assert.Equal(new(NasCopyStatus.Copied, 1, 2), copy);
        Assert.Equal(
            [
                (LogLevel.Information, "Copied to the NAS: backups 1, thumbnails 2, phone app files 3, and catalog.json", (Exception?)null),
                (LogLevel.Information, "Deleted the thumbnail 578.jpg from the NAS, since catalog.json doesn't name it", null),
                (LogLevel.Information, "Deleted the thumbnail 948.jpg from the NAS, since catalog.json doesn't name it", null),
            ],
            log.Entries);
    }

    // The first failure ends the copy, since every later call could wait just as long for the same one. So the only call
    // after it closes the connection, and nothing has been deleted. An answer, not an exception (NET-12), and one warning
    // with what the NAS did (OBS-4).
    [Theory]
    [InlineData(1, 0, 0)] // listing its backups
    [InlineData(2, 0, 0)] // tonight's backup
    [InlineData(3, 1, 0)] // last week's
    [InlineData(4, 2, 0)] // listing its thumbnails
    [InlineData(5, 2, 0)] // the first one
    [InlineData(6, 2, 1)] // the second
    [InlineData(7, 2, 2)] // the phone app's index.html
    [InlineData(8, 2, 2)] // its tmdb-logo.svg
    [InlineData(9, 2, 2)] // its sw.js
    [InlineData(10, 2, 2)] // catalog.json
    public async Task CopyAsync_NasFailsBeforeTheCatalogIsUp_StopsThereAndWarnsOnce(int failsAt, int backups, int thumbs)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        var nas = NasWithPlainPictures(failsAt);
        var log = new ListLogger<NasCopier>();

        var copy = await CopierFor(rewind, nas, log).CopyAsync(ct);

        Assert.Equal(new(NasCopyStatus.StoppedPartway, backups, thumbs), copy);
        Assert.Equal([.. EveryCall[..(failsAt + 1)], "dispose"], nas.Calls);
        var (level, message, exception) = Assert.Single(log.Entries);
        Assert.Equal(
            (LogLevel.Warning, $"The copy to the NAS stopped partway: backups {backups}, thumbnails {thumbs}; the next copy sends whatever the NAS is still missing"),
            (level, message));
        Assert.IsType<NasException>(exception);
    }

    // Once catalog.json is up the copy is done, so a delete that fails doesn't undo it. The rest wait for the next copy, and
    // the log says that only the ones that went did.
    [Theory]
    [InlineData(11, 0)] // listing the thumbnails again
    [InlineData(12, 0)] // the first delete
    [InlineData(13, 1)] // the second
    public async Task CopyAsync_DeleteFails_IsStillCopiedAndWarnsOnce(int failsAt, int deleted)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        var nas = NasWithPlainPictures(failsAt);
        var log = new ListLogger<NasCopier>();

        var copy = await CopierFor(rewind, nas, log).CopyAsync(ct);

        Assert.Equal(new(NasCopyStatus.Copied, 2, 2), copy);
        Assert.Equal([.. EveryCall[..(failsAt + 1)], "dispose"], nas.Calls);
        var warning = Assert.Single(log.Entries, entry => entry.Level >= LogLevel.Warning);
        Assert.Equal(
            (LogLevel.Warning, "The copy to the NAS is done, but thumbnails that catalog.json doesn't name may still be there; the next copy tries to delete them again"),
            (warning.Level, warning.Message));
        Assert.IsType<NasException>(warning.Exception);
        Assert.Equal(deleted, log.Entries.Count(entry => entry.Message.StartsWith("Deleted", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task CopyAsync_CancelledBeforeItStarts_ThrowsWithoutConnecting()
    {
        await using var rewind = new TempRewind();
        await FillAsync(rewind, TestContext.Current.CancellationToken);
        var nas = NasWithPlainPictures();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CopierFor(rewind, nas).CopyAsync(new CancellationToken(canceled: true)));

        Assert.Empty(nas.Calls);
    }

    // NET-7: cancelled as each call ends, up to sw.js's, so the next one is the first that can hear it.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public async Task CopyAsync_CancelledBeforeTheCatalogIsUp_ThrowsAndLogsNothing(int after)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var nas = NasWithPlainPictures(afterEach: call => CancelAt(after, call, cancel));
        var log = new ListLogger<NasCopier>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CopierFor(rewind, nas, log).CopyAsync(cancel.Token));

        Assert.Equal([.. EveryCall[..(after + 1)], "dispose"], nas.Calls);
        Assert.Empty(log.Entries);
    }

    // NET-7: from the moment catalog.json's put ends, nothing hears a cancel. Every leftover still goes, and the answer
    // comes back.
    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    public async Task CopyAsync_CancelledOnceTheCatalogIsUp_StillDeletesAndAnswers(int after)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var nas = NasWithPlainPictures(afterEach: call => CancelAt(after, call, cancel));

        var copy = await CopierFor(rewind, nas).CopyAsync(cancel.Token);

        Assert.Equal((new(NasCopyStatus.Copied, 2, 2), true), (copy, cancel.IsCancellationRequested));
        Assert.Equal(EveryCall, nas.Calls);
    }

    // NET-12, OBS-4: an answer, and not a line in the log, since SftpNas has said why by now.
    [Theory]
    [InlineData(NasStatus.NotSetUp, NasCopyStatus.NotSetUp)]
    [InlineData(NasStatus.NoAnswer, NasCopyStatus.NoAnswer)]
    [InlineData(NasStatus.NotOurNas, NasCopyStatus.NotOurNas)]
    [InlineData(NasStatus.NotLetIn, NasCopyStatus.NotLetIn)]
    public async Task CopyAsync_NotConnected_AnswersWhyAndLogsNothing(NasStatus status, NasCopyStatus expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        var nas = new FakeNas { Status = status };
        var log = new ListLogger<NasCopier>();

        var copy = await CopierFor(rewind, nas, log).CopyAsync(ct);

        Assert.Equal(new(expected, 0, 0), copy);
        Assert.Equal(["connect"], nas.Calls);
        Assert.Empty(log.Entries);
    }

    // A status that INas never gives without a connection is a bug, not an answer.
    [Fact]
    public async Task CopyAsync_UnknownStatus_Throws()
    {
        await using var rewind = new TempRewind();
        var nas = new FakeNas { Status = (NasStatus)99 };

        await Assert.ThrowsAsync<UnreachableException>(() => CopierFor(rewind, nas).CopyAsync(TestContext.Current.CancellationToken));
    }

    // The NAS is never blamed for a file of ours, so this throws, and the caller logs it (OBS-4). Another program has the
    // oldest backup open, and lets nobody else read it. The test holds that one from the moment it's made, so nothing else
    // on the PC, such as a virus scan, can have it open first. The two newer ones have gone by then.
    [Fact]
    public async Task CopyAsync_BackupTheRegisterCantRead_ThrowsAndLogsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        var nas = NasWithPlainPictures();
        var log = new ListLogger<NasCopier>();
        await using var held = new FileStream(OnRegister(rewind, "backups/rewind-2026-10-09-2215.db"), FileMode.CreateNew, FileAccess.Write, FileShare.None);

        await Assert.ThrowsAnyAsync<IOException>(() => CopierFor(rewind, nas, log).CopyAsync(ct));

        Assert.Equal([.. EveryCall[..4], "dispose"], nas.Calls);
        Assert.Empty(log.Entries);
    }

    // Such as on a register whose catalog could never be written. The backups go all the same, and what the NAS had for
    // the phones stays as it was.
    [Fact]
    public async Task CopyAsync_NoCatalogInTheOutbox_SendsTheBackupsAndThenThrows()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        File.Delete(OnRegister(rewind, "outbox/catalog.json"));
        var nas = NasWithPlainPictures();
        var log = new ListLogger<NasCopier>();

        await Assert.ThrowsAsync<FileNotFoundException>(() => CopierFor(rewind, nas, log).CopyAsync(ct));

        Assert.Equal([.. EveryCall[..4], "dispose"], nas.Calls);
        Assert.Empty(log.Entries);
    }

    // The same for one that isn't a catalog, such as one damaged by hand.
    [Fact]
    public async Task CopyAsync_OutboxCatalogIsDamaged_SendsTheBackupsAndThenThrows()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        await File.WriteAllTextAsync(OnRegister(rewind, "outbox/catalog.json"), "{", ct);
        var nas = NasWithPlainPictures();
        var log = new ListLogger<NasCopier>();

        await Assert.ThrowsAsync<JsonException>(() => CopierFor(rewind, nas, log).CopyAsync(ct));

        Assert.Equal([.. EveryCall[..4], "dispose"], nas.Calls);
        Assert.Empty(log.Entries);
    }

    // Such as one deleted from the outbox by hand. The catalog that names it never goes. The picture before it still does,
    // since each is looked at only once the one before it has gone, even with one of its name on the NAS to compare it with.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyAsync_NamedThumbnailNotInTheOutbox_ThrowsAndSendsNoCatalog(bool onTheNas)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        File.Delete(OnRegister(rewind, $"outbox/thumbs/{Jaws}"));
        var nas = NasWithPlainPictures();
        if (onTheNas)
        {
            nas.Files[$"catalog/thumbs/{Jaws}"] = [0x05];
        }

        await Assert.ThrowsAsync<FileNotFoundException>(() => CopierFor(rewind, nas).CopyAsync(ct));

        Assert.Equal([.. EveryCall[..6], "dispose"], nas.Calls);
    }

    // The same for one of the phone app's, here the first by name. Another program has had it open since it was made, as
    // with the backup above.
    [Fact]
    public async Task CopyAsync_AppFileTheRegisterCantRead_ThrowsAndSendsNoCatalog()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await FillAsync(rewind, ct);
        var nas = NasWithPlainPictures();
        var log = new ListLogger<NasCopier>();
        await using var held = new FileStream(OnRegister(rewind, "phone/98.css"), FileMode.CreateNew, FileAccess.Write, FileShare.None);

        await Assert.ThrowsAnyAsync<IOException>(() => CopierFor(rewind, nas, log).CopyAsync(ct));

        Assert.Equal([.. EveryCall[..7], "dispose"], nas.Calls);
        Assert.Empty(log.Entries);
    }

    // Two movie nights, with the backups and the catalog that Close Out makes, on a real SFTP server. It starts as Build
    // Plan 7.1 left our NAS, with a catalog put there by hand and plain pictures, and with a put of Jaws that was cut
    // short. By the second night Jaws has a new picture, Halloween's case is retired, and the phone app has a new version.
    // Each time, the NAS ends up with just what the register has, and nothing has gone wrong on the way.
    [Fact]
    public async Task CopyAsync_TwoNightsOnARealServer_LeavesItWithWhatTheRegisterHas()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await using var nas = await TestNas.StartAsync(rewind.Paths, ct);
        foreach (var path in new[] { "catalog.json", "thumbs/578.jpg", "thumbs/948.jpg", $"thumbs/{Jaws}.partial" })
        {
            await File.WriteAllBytesAsync(Path.Combine(nas.Files, "catalog", path), [0x53], ct);
        }

        await rewind.StartAsync(ct);
        await using (var db = rewind.OpenDb())
        {
            db.Cases.Add(new() { StoreLabel = "RV-00001", Movies = { new() { TmdbId = 578, Title = "Jaws" } } });
            db.Cases.Add(new() { StoreLabel = "RV-00002", Movies = { new() { TmdbId = 948, Title = "Halloween" } } });
            await db.SaveChangesAsync(ct);
        }

        await PutAsync(rewind, "data/thumbs/578.jpg", [0xFF, 0xD8, 0xFF, 0xE0, 0x05, 0x78], ct);
        await PutAsync(rewind, "data/thumbs/948.jpg", [0xFF, 0xD8, 0xFF, 0xE0, 0x09, 0x48], ct);
        await PutAppAsync(rewind, version: 1, ct);
        var catalog = CatalogFor(rewind, rewind.DbFactory);
        var log = new ListLogger<NasCopier>();
        var copier = CopierFor(rewind, RealNas(rewind, nas.Settings), log, catalog);

        await rewind.Backups.CreateAsync(ct);
        await catalog.WriteAsync(ct);
        var firstNight = await copier.CopyAsync(ct);
        var (hadFirst, hasFirst) = (UpToDate(rewind), FilesUnder(nas.Files));

        rewind.Time.Advance(TimeSpan.FromDays(7));
        await PutAsync(rewind, "data/thumbs/578.jpg", [0xFF, 0xD8, 0xFF, 0xE0, 0x05, 0x79], ct);
        await PutAppAsync(rewind, version: 2, ct);
        await using (var db = rewind.OpenDb())
        {
            await db.Cases.Where(c => c.StoreLabel == "RV-00002").ExecuteUpdateAsync(set => set.SetProperty(c => c.Status, CaseStatus.Retired), ct);
        }

        await rewind.Backups.CreateAsync(ct);
        await catalog.WriteAsync(ct);
        var secondNight = await copier.CopyAsync(ct);

        Assert.Equal((new(NasCopyStatus.Copied, 1, 2), new(NasCopyStatus.Copied, 1, 1)), (firstNight, secondNight));
        Assert.Equal(hadFirst, hasFirst);
        Assert.Equal(UpToDate(rewind), FilesUnder(nas.Files));
        Assert.All(log.Entries, entry => Assert.Equal(LogLevel.Information, entry.Level));
    }

    // The cable to a real SFTP server is pulled while tonight's backup is on its way, then the second picture, then
    // catalog.json. Each file is 300 KB, so what SSH adds can't move the cut into another one. Whatever the NAS's
    // catalog.json names is there and whole, and once the cable's back the next copy finishes the job.
    [Theory]
    [InlineData(150_000, 0, 0)]
    [InlineData(750_000, 1, 1)]
    [InlineData(1_050_000, 1, 2)]
    public async Task CopyAsync_CablePulledPartway_LeavesAWholeCatalogForTheNextToFinish(long sentFirst, int backups, int thumbs)
    {
        const int Length = 300_000;
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await using var nas = await TestNas.StartAsync(rewind.Paths, ct);
        var pictures = new Dictionary<string, byte[]> { ["578-9f86d081.jpg"] = Bytes(1, Length), [Halloween] = Bytes(2, Length), [Jaws] = Bytes(3, Length) };
        await File.WriteAllTextAsync(Path.Combine(nas.Files, "catalog", "catalog.json"), """{"movies":[{"title":"Jaws","thumb":"thumbs/578-9f86d081.jpg"}]}""", ct);
        await File.WriteAllBytesAsync(Path.Combine(nas.Files, "catalog", "thumbs", "578-9f86d081.jpg"), pictures["578-9f86d081.jpg"], ct);
        await PutAsync(rewind, $"backups/{Tonight}", Bytes(4, Length), ct);
        await PutAsync(rewind, $"outbox/thumbs/{Halloween}", pictures[Halloween], ct);
        await PutAsync(rewind, $"outbox/thumbs/{Jaws}", pictures[Jaws], ct);
        await PutAppAsync(rewind, version: 1, ct);
        await File.WriteAllTextAsync(OnRegister(rewind, "outbox/catalog.json"), Catalog.Replace("Home Movies", new string('x', Length), StringComparison.Ordinal), ct);
        var port = nas.Settings.Port;
        using var cable = new NasCable(nas.Settings);
        cable.Pull(after: sentFirst);

        var cutShort = await CopierFor(rewind, RealNas(rewind, nas.Settings, ShortWait)).CopyAsync(ct);
        var named = await NamedOnAsync(nas, ct);
        var there = named.Select(name => File.ReadAllBytes(Path.Combine(nas.Files, "catalog", "thumbs", name))).ToList();
        nas.Settings.Port = port;
        var next = await CopierFor(rewind, RealNas(rewind, nas.Settings)).CopyAsync(ct);

        Assert.Equal(new(NasCopyStatus.StoppedPartway, backups, thumbs), cutShort);
        Assert.Equal(named.Select(name => pictures[name]), there);
        Assert.Equal(new(NasCopyStatus.Copied, 1 - backups, 2 - thumbs), next);
        Assert.Equal(UpToDate(rewind), FilesUnder(nas.Files));
    }

    // Our own files as Close Out leaves them, with two backups and what Catalog names, and the phone app. The bytes are
    // stand-ins, since the copy opens none of them, and each has a length of its own.
    private static async Task FillAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        await PutAsync(rewind, $"backups/{LastWeek}", [0x53, 0x51, 0x4C, 0x69, 0x74, 0x65, 0x16, 0x16], cancellationToken);
        await PutAsync(rewind, $"backups/{Tonight}", [0x53, 0x51, 0x4C, 0x69, 0x74, 0x65, 0x23], cancellationToken);
        await PutAsync(rewind, $"outbox/thumbs/{Halloween}", [0xFF, 0xD8, 0xFF, 0xE0, 0x09, 0x48], cancellationToken);
        await PutAsync(rewind, $"outbox/thumbs/{Jaws}", [0xFF, 0xD8, 0xFF, 0xE0, 0x05], cancellationToken);
        await File.WriteAllTextAsync(OnRegister(rewind, "outbox/catalog.json"), Catalog, cancellationToken);
        await PutAppAsync(rewind, version: 1, cancellationToken);
    }

    // The phone app, in a folder of the test's own. By name, its sw.js isn't the last of these. Every version's files are
    // as long as the last one's.
    private static async Task PutAppAsync(TempRewind rewind, byte version, CancellationToken cancellationToken)
    {
        await PutAsync(rewind, "phone/index.html", [0x3C, 0x68, 0x74, version], cancellationToken);
        await PutAsync(rewind, "phone/sw.js", [0x2F, 0x2F, version], cancellationToken);
        await PutAsync(rewind, "phone/tmdb-logo.svg", [0x3C, version], cancellationToken);
    }

    // A file under the root folder, such as outbox/thumbs/948.jpg.
    private static async Task PutAsync(TempRewind rewind, string path, byte[] bytes, CancellationToken cancellationToken)
    {
        var file = new FileInfo(OnRegister(rewind, path));
        file.Directory?.Create();
        await File.WriteAllBytesAsync(file.FullName, bytes, cancellationToken);
    }

    private static string OnRegister(TempRewind rewind, string path) => Path.Combine([rewind.Paths.Root, .. path.Split('/')]);

    // What's on a NAS that has just what it should: our backups in backups, and our outbox and the phone app in catalog.
    private static SortedDictionary<string, byte[]> UpToDate(TempRewind rewind) =>
        new(FilesUnder(OnRegister(rewind, "backups"), "backups/")
            .Concat(FilesUnder(OnRegister(rewind, "outbox"), "catalog/"))
            .Concat(FilesUnder(OnRegister(rewind, "phone"), "catalog/"))
            .ToDictionary(), StringComparer.Ordinal);

    // The bytes of each file in a folder and below it, by its path from there, with something in front.
    private static SortedDictionary<string, byte[]> FilesUnder(string folder, string prefix = "") =>
        new(Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(file => prefix + Path.GetRelativePath(folder, file).Replace('\\', '/'), File.ReadAllBytes), StringComparer.Ordinal);

    // The file name of each picture that the catalog.json on a real server names.
    private static async Task<List<string>> NamedOnAsync(TestNas nas, CancellationToken cancellationToken)
    {
        using var catalog = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(nas.Files, "catalog", "catalog.json"), cancellationToken));
        return [.. catalog.RootElement.GetProperty("movies").EnumerateArray()
            .Select(movie => Path.GetFileName(movie.GetProperty("thumb").GetString()))
            .OfType<string>()];
    }

    // TEST-4: the same every run.
    private static byte[] Bytes(int seed, int length)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static FakeNas NasWithPlainPictures(int? failsAt = null, Action<int>? afterEach = null) => new()
    {
        FailsAt = failsAt,
        AfterEach = afterEach,
        Files = { ["catalog/catalog.json"] = [0x7B, 0x7D], ["catalog/thumbs/578.jpg"] = [0x05], ["catalog/thumbs/948.jpg"] = [0x09] },
    };

    private static SftpNas RealNas(TempRewind rewind, NasOptions settings, TimeSpan? waitLimit = null)
    {
        var (options, paths) = (Options.Create(settings), Options.Create(rewind.Paths));
        return waitLimit is { } limit
            ? new(options, paths, NullLogger<SftpNas>.Instance) { WaitLimit = limit }
            : new(options, paths, NullLogger<SftpNas>.Instance);
    }

    private static NasCopier CopierFor(TempRewind rewind, INas nas, ILogger<NasCopier>? logger = null, PhoneCatalog? catalog = null) =>
        new(
            rewind.Backups,
            catalog ?? CatalogFor(rewind, new NoDatabase("The copy to the NAS")),
            new PhoneApp(OnRegister(rewind, "phone")),
            nas,
            Options.Create(rewind.Paths),
            logger ?? NullLogger<NasCopier>.Instance);

    private static PhoneCatalog CatalogFor(TempRewind rewind, IDbContextFactory<RewindDb> dbFactory) =>
        new(dbFactory, Options.Create(rewind.Paths), rewind.Time, NullLogger<PhoneCatalog>.Instance);

    // The warning for a file that's longer on the NAS than here, word for word.
    private static (LogLevel Level, string Message) ShorterHere(string file, int here, int onNas) =>
        (LogLevel.Warning, $"{file} is {here} bytes on the register and {onNas} on the NAS, so one of the two isn't as Rewind made it. The longer one stays. If nobody has opened either, the register's disk may be failing");

    private static void CancelAt(int place, int call, CancellationTokenSource cancel)
    {
        if (call == place)
        {
            cancel.Cancel();
        }
    }
}
