using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rewind.Core.Catalog;
using Rewind.Core.Checkout;
using Rewind.Core.CloseOut;
using Rewind.Core.Data;
using Rewind.Core.Devices;
using Rewind.Core.Members;
using Rewind.Core.Metadata;
using Rewind.Core.MovieNights;
using Rewind.Core.Returns;
using Rewind.Core.Tests.Devices;

namespace Rewind.Core.Tests.CloseOut;

public sealed class CloseOutRegisterTests
{
    private const string Label = "RV-00042";
    private const string Marker = "REWIND-BACKUP.txt";
    private const int RentalPriceCents = 200;

    // TempRewind's clock says 10:15 PM on October 23, 2026, so a backup made then has tonight's name.
    private const string Tonight = "rewind-2026-10-23-2215.db";
    private const string LastWeek = "rewind-2026-10-16-2215.db";

    // The warnings, word for word, so each test can say whose it is.
    private const string NoDriveWarning = "Found no backup drive: no drive has REWIND-BACKUP.txt in its top folder. The register's own disk never counts";
    private const string BackupWarning = "Close Out couldn't back up the database, so what's changed since the last backup is in none yet; the next Close Out makes a new one";
    private const string CatalogWarning = "Close Out couldn't write the phone catalog, so the outbox keeps the last one written; the next Close Out writes a new one";
    private const string CopyWarning = "Close Out couldn't copy the backups to the backup drive, such as when another program has one of them open on the register; the next Close Out copies whatever the drive is missing";
    private const string NasCopyWarning = "Close Out couldn't finish the copy to the NAS, such as when another program has a backup open on the register or there's no phone catalog yet; the next Close Out sends whatever the NAS is missing";
    private const string NotRecordedWarning = "Close Out copied everything to the NAS, but couldn't record when, so the status bar still shows the copy before it, if there was one; the next copy that works is recorded in its place";
    private const string KeepNewestWarning = "Close Out couldn't delete the backups past the newest 30; the next Close Out tries again";

    // A stand-in for an older backup: the copy goes by name and length, and never opens one.
    private static readonly byte[] OlderBackup = [0x53, 0x51, 0x4C, 0x69, 0x74, 0x65, 0x16];

    // Halloween's thumbnail before TMDB changed its poster and after. Each one's name in the outbox ends in the start of
    // its SHA-256 (ADR-0019).
    private static readonly byte[] OldThumb = [0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x54]; // 9f19ace9...
    private static readonly byte[] NewThumb = [0xFF, 0xD8, 0xFF, 0xE0, 0x11, 0x54]; // 1c4bae4d...

    // Real time, not fake: how long a test waits for a Close Out that should be done by then, so one stuck behind
    // another fails the test after 10 seconds instead of hanging the run.
    private static readonly TimeSpan NoHang = TimeSpan.FromSeconds(10);

    // Build Plan 3.5: the night closed, tonight's backup made and copied, and the catalog written with the one movie
    // on the shelf.
    [Fact]
    public async Task RunAsync_EverythingWorks_ReportsEachStepDone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddCaseAsync(rewind, ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        using var closeOut = CloseOutFor(rewind);

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((BusinessDayClosingStatus.Closed, Tonight, 1), (report.Night, report.Backup, report.CatalogMovies));
        Assert.Equal((DriveCopyStatus.Copied, 1), (report.Copy?.Status, report.Copy?.Files));
        Assert.True(report.EverythingWorked);
    }

    // Build Plan 3.5's Done when: two Close Outs in one night make two backups. The first closes the night, the
    // second finds none open, and the night keeps its first closing time.
    [Fact]
    public async Task RunAsync_TwiceInOneNight_MakesTwoBackupsAndClosesTheNightOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var night = await rewind.Days().OpenOrCurrentAsync(ct);
        using var closeOut = CloseOutFor(rewind);
        var first = await closeOut.RunAsync(ct);
        var closedAt = Now(rewind);
        rewind.Time.Advance(TimeSpan.FromMinutes(10));

        var second = await closeOut.RunAsync(ct).WaitAsync(NoHang, ct);

        Assert.Equal((BusinessDayClosingStatus.Closed, Tonight), (first.Night, first.Backup));
        Assert.Equal((BusinessDayClosingStatus.NothingOpen, "rewind-2026-10-23-2225.db"), (second.Night, second.Backup));
        Assert.Equal([Tonight, "rewind-2026-10-23-2225.db"], RegisterBackups(rewind));
        Assert.Equal([night with { ClosedAt = closedAt }], await SavedDaysAsync(rewind, ct));
    }

    // Build Plan 3.5's Done when: a missing USB drive shows a warning instead of an error. Nothing is thrown, the rest
    // is done, down to keeping the newest 30, and the copy's own warning is the only one.
    [Fact]
    public async Task RunAsync_NoBackupDrive_SaysSoWithOneWarningAndDoesTheRest()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        var oldest = await PutThirtyEarlierBackupsAsync(rewind, ct);
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs);

        var report = await closeOut.RunAsync(ct);

        Assert.Equal(DriveCopyStatus.NoDrive, report.Copy?.Status);
        Assert.False(report.EverythingWorked);
        Assert.Equal((BusinessDayClosingStatus.Closed, Tonight, 0), (report.Night, report.Backup, report.CatalogMovies));
        Assert.Equal((Backups.Kept, true, false), KeptOnTheRegister(rewind, oldest));
        Assert.Equal([(nameof(BackupDrive), LogLevel.Warning, NoDriveWarning)], logs.WarningsAndUp());
    }

    // A return opens no night, so a night of returns only has none to close, and its watch log needs backing up as much
    // as a rental does (ADR-0013). Halloween was rented last week, on a night that was closed out, and comes back
    // tonight through the real return desk.
    [Fact]
    public async Task RunAsync_NightOfReturnsOnly_BacksUpTheReturn()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await RentLastWeekAsync(rewind, ct);
        Assert.Equal(CheckInStatus.CheckedIn, (await rewind.Desk().CheckInAsync(Label, ct)).Status);
        using var closeOut = CloseOutFor(rewind);

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((BusinessDayClosingStatus.NothingOpen, Tonight), (report.Night, report.Backup));
        await using var backup = rewind.OpenDb(Path.Combine(rewind.Paths.Backups, Tonight));
        Assert.Equal(Now(rewind), (await backup.RentalItems.AsNoTracking().SingleAsync(ct)).ReturnedAt);
    }

    // The backup comes after closing, so it holds the night as closed, three hours after it opened.
    [Fact]
    public async Task RunAsync_NightOpen_BacksUpTheClosedNight()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var night = await rewind.Days().OpenOrCurrentAsync(ct);
        rewind.Time.Advance(TimeSpan.FromHours(3));
        using var closeOut = CloseOutFor(rewind);

        var report = await closeOut.RunAsync(ct);

        await using var backup = rewind.OpenDb(Path.Combine(rewind.Paths.Backups, Assert.IsType<string>(report.Backup)));
        var saved = await backup.BusinessDays.AsNoTracking().SingleAsync(ct);
        Assert.Equal((night.Id, Now(rewind)), (saved.Id, saved.ClosedAt));
    }

    // ADR-0014: nobody closed out last week's night, so tonight's first card ended it. Tonight's Close Out closes
    // tonight's night, and last week's keeps the time that card closed it.
    [Fact]
    public async Task RunAsync_AfterANightNobodyClosedOut_ClosesOnlyTonightsNight()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var lastWeek = await rewind.Days().OpenOrCurrentAsync(ct);
        rewind.Time.Advance(TimeSpan.FromDays(7));
        var tonight = await rewind.Days().OpenOrCurrentAsync(ct);
        var endedAt = Now(rewind);
        rewind.Time.Advance(TimeSpan.FromHours(3));
        using var closeOut = CloseOutFor(rewind);

        await closeOut.RunAsync(ct);

        Assert.Equal([lastWeek with { ClosedAt = endedAt }, tonight with { ClosedAt = Now(rewind) }], await SavedDaysAsync(rewind, ct));
    }

    // ADR-0018 and ADR-0019: Halloween's details are half a year old, so the TMDB refresh that comes after a Close Out
    // fetches it again, and TMDB has a new poster for it. The next Close Out's catalog names the new picture, and the old
    // one leaves the outbox.
    [Fact]
    public async Task RunAsync_AfterTheTmdbRefreshBroughtANewPoster_NamesTheNewPictureAndDeletesTheOld()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddStaleHalloweenAsync(rewind, ct);
        using var closeOut = CloseOutFor(rewind);
        await closeOut.RunAsync(ct);
        var before = await ThumbInTheCatalogAsync(rewind, ct);
        Assert.Equal(new TmdbRefreshReport(1, 1), await RefreshFromTmdbAsync(rewind, ct));

        await closeOut.RunAsync(ct);

        Assert.Equal(("thumbs/948-9f19ace9.jpg", "thumbs/948-1c4bae4d.jpg"), (before, await ThumbInTheCatalogAsync(rewind, ct)));
        Assert.Equal(["948-1c4bae4d.jpg"], Directory.GetFiles(Path.Combine(rewind.Paths.Outbox, "thumbs")).Select(file => Path.GetFileName(file)));
    }

    // GEN-7: a file stands where the backups folder goes, so the backup can't be made, on Windows or on Linux. The
    // catalog is still written, the copy finds no backup to copy, and the one warning is the backup's, with what was
    // thrown (OBS-4).
    [Fact]
    public async Task RunAsync_BackupFails_ReportsItAndDoesTheRest()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        await File.WriteAllTextAsync(rewind.Paths.Backups, "", ct);
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs);

        var report = await closeOut.RunAsync(ct);

        Assert.Null(report.Backup);
        Assert.Equal((BusinessDayClosingStatus.Closed, 0, DriveCopyStatus.NothingToCopy), (report.Night, report.CatalogMovies, report.Copy?.Status));
        Assert.False(report.EverythingWorked);
        Assert.Equal([(nameof(CloseOutRegister), LogLevel.Warning, BackupWarning)], logs.WarningsAndUp());
        Assert.IsAssignableFrom<IOException>(logs.WarningFromCloseOut().Exception);
    }

    // GEN-7: a file stands where the outbox goes, so the catalog can't be written. Tonight's backup is still made and
    // copied, with the 30 before it, the oldest of them is still deleted, and the one warning is the catalog's, with
    // what was thrown (OBS-4).
    [Fact]
    public async Task RunAsync_CatalogFails_ReportsItAndDoesTheRest()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        var oldest = await PutThirtyEarlierBackupsAsync(rewind, ct);
        await File.WriteAllTextAsync(rewind.Paths.Outbox, "", ct);
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs);

        var report = await closeOut.RunAsync(ct);

        Assert.Null(report.CatalogMovies);
        Assert.Equal((BusinessDayClosingStatus.Closed, Tonight, DriveCopyStatus.Copied), (report.Night, report.Backup, report.Copy?.Status));
        Assert.False(report.EverythingWorked);
        Assert.Equal((Backups.Kept, true, false), KeptOnTheRegister(rewind, oldest));
        Assert.Equal([(nameof(CloseOutRegister), LogLevel.Warning, CatalogWarning)], logs.WarningsAndUp());
        Assert.IsAssignableFrom<IOException>(logs.WarningFromCloseOut().Exception);
    }

    // GEN-7: another program has last week's backup open on the register, and lets nobody else read it, so the copy
    // stops there and throws, since the register's own disk failing is no fault of the drive's (ADR-0013). The newest
    // goes first, so tonight's is on the drive already, and last week's isn't. Tonight's backup and the catalog are
    // still done, and the oldest backup is still deleted. The one warning is Close Out's, with what was thrown, since
    // the copy doesn't log what it throws (OBS-4).
    [Fact]
    public async Task RunAsync_CopyThrows_ReportsItAndDoesTheRest()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        var drive = rewind.Drives.PlugInBackupDrive("E");
        var oldest = await PutThirtyEarlierBackupsAsync(rewind, ct);
        await using var held = new FileStream(Path.Combine(rewind.Paths.Backups, LastWeek), FileMode.Open, FileAccess.Read, FileShare.None);
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs);

        var report = await closeOut.RunAsync(ct);

        Assert.Null(report.Copy);
        Assert.Equal((true, false), (DriveFiles(rewind, drive).Contains(Tonight), DriveFiles(rewind, drive).Contains(LastWeek)));
        Assert.Equal((BusinessDayClosingStatus.Closed, Tonight, 0), (report.Night, report.Backup, report.CatalogMovies));
        Assert.False(report.EverythingWorked);
        Assert.Equal((Backups.Kept, true, false), KeptOnTheRegister(rewind, oldest));
        Assert.Equal([(nameof(CloseOutRegister), LogLevel.Warning, CopyWarning)], logs.WarningsAndUp());
        Assert.IsAssignableFrom<IOException>(logs.WarningFromCloseOut().Exception);
    }

    // GEN-7: a file stands where E's folder for this root goes, as on a drive that's read-only, so the copy answers that
    // it couldn't write there. The rest is done, down to deleting the oldest backup, and the copy's own warning is the
    // only one: Close Out doesn't log it again (OBS-4).
    [Fact]
    public async Task RunAsync_DriveCantBeWrittenTo_ReportsItWithTheCopysOwnWarning()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        var drive = rewind.Drives.PlugInBackupDrive("E");
        await File.WriteAllTextAsync(Path.Combine(drive, Path.GetFileName(rewind.Paths.Root)), "", ct);
        var oldest = await PutThirtyEarlierBackupsAsync(rewind, ct);
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs);

        var report = await closeOut.RunAsync(ct);

        Assert.Equal(DriveCopyStatus.Unwritable, report.Copy?.Status);
        Assert.Equal([drive], report.Copy?.Unwritable);
        Assert.Equal((BusinessDayClosingStatus.Closed, Tonight, 0), (report.Night, report.Backup, report.CatalogMovies));
        Assert.False(report.EverythingWorked);
        Assert.Equal((Backups.Kept, true, false), KeptOnTheRegister(rewind, oldest));
        Assert.Equal(
            [(nameof(BackupDrive), LogLevel.Warning, $"Couldn't write to the backup drive {drive}, which may be full, read-only or pulled out, so it may still be missing backups")],
            logs.WarningsAndUp());
    }

    // GEN-7: keeping the newest backups is tried like the other steps, and isn't on the report. The backups folder can't
    // be listed, as after its permissions were changed by hand, though a backup can still be made in it. With no backup
    // drive, the copy never lists the folder, so counting the backups is the only step that fails.
    [Fact]
    public async Task RunAsync_BackupsCantBeCounted_WarnsAndStillReports()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "Root lists any folder on Linux.");
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        Directory.CreateDirectory(rewind.Paths.Backups);
        using var unlistable = Unlistable.Make(rewind.Paths.Backups);
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs);

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((BusinessDayClosingStatus.Closed, Tonight, 0, DriveCopyStatus.NoDrive), (report.Night, report.Backup, report.CatalogMovies, report.Copy?.Status));
        Assert.Equal(
            [
                (nameof(BackupDrive), LogLevel.Warning, NoDriveWarning),
                (nameof(CloseOutRegister), LogLevel.Warning, KeepNewestWarning),
            ],
            logs.WarningsAndUp());
        Assert.IsAssignableFrom<UnauthorizedAccessException>(logs.WarningFromCloseOut().Exception);
    }

    // Only closing the night can fail a Close Out (ADR-0013): when it throws, so does the call, and nothing else has
    // happened. The night's save fails, as on a disk that's gone.
    [Fact]
    public async Task RunAsync_ClosingTheNightFails_ThrowsAndDoesNothingElse()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var night = await rewind.Days().OpenOrCurrentAsync(ct);
        var drive = rewind.Drives.PlugInBackupDrive("E");
        using var closeOut = CloseOutFor(rewind, rewind.ContextsWith(new BeforeEachSave(_ => throw new IOException("The disk is gone."))));

        var run = () => closeOut.RunAsync(ct);

        await Assert.ThrowsAsync<IOException>(run);
        Assert.Equal([night], await SavedDaysAsync(rewind, ct));
        Assert.Empty(rewind.BackupFiles());
        Assert.False(Path.Exists(rewind.Paths.Outbox));
        Assert.Equal([Marker], DriveEntries(drive));
    }

    // The register keeps its newest 30, counted after the copy (ADR-0013), so the oldest still reaches the drive before
    // it goes. Thirty earlier nights' backups are on the register, and the drive has none of them yet.
    [Fact]
    public async Task RunAsync_ThirtyFirstBackup_DeletesTheOldestOnceTheDriveHasIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        var drive = rewind.Drives.PlugInBackupDrive("E");
        var oldest = await PutThirtyEarlierBackupsAsync(rewind, ct);
        using var closeOut = CloseOutFor(rewind);

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((Backups.Kept, true, false), KeptOnTheRegister(rewind, oldest));
        Assert.Equal((Backups.Kept + 1, true), (DriveFiles(rewind, drive).Count, DriveFiles(rewind, drive).Contains(oldest)));
        Assert.Equal(Backups.Kept + 1, report.Copy?.Files);
    }

    // Build Plan 7.2: with a NAS set up, it gets tonight's backup and the catalog, and the copy goes on record at the
    // clock's time. So the report has tonight's as the last one, though none was ever recorded before.
    [Fact]
    public async Task RunAsync_NasSetUp_CopiesToItAndRecordsWhen()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddCaseAsync(rewind, ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        var nas = new FakeNas();
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs, nas: nas);

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((new NasCopy(NasCopyStatus.Copied, 1, 0), new NasCopyAge(Now(rewind), IsLate: false)), (report.NasCopy, report.LastNasCopy));
        Assert.True(report.EverythingWorked);
        Assert.Equal([$"backups/{Tonight}", "catalog/catalog.json", "catalog/sw.js"], nas.Files.Keys);
        Assert.Equal("2026-10-24T02:15:00Z", await File.ReadAllTextAsync(LastNasCopyFile(rewind), ct));
        Assert.Empty(logs.WarningsAndUp());
    }

    // The store's settings name no NAS until the Store Manager adds one. Until then nothing is sent or recorded, there's
    // nothing to warn about, and everything still worked.
    [Fact]
    public async Task RunAsync_NoNasSetUp_SendsAndRecordsNothingAndEverythingWorked()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        var nas = new FakeNas { Status = NasStatus.NotSetUp };
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs, nas: nas);

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((new NasCopy(NasCopyStatus.NotSetUp, 0, 0), null), (report.NasCopy, report.LastNasCopy));
        Assert.True(report.EverythingWorked);
        Assert.Equal(["connect"], nas.Calls);
        Assert.False(Path.Exists(LastNasCopyFile(rewind)));
        Assert.Empty(logs.WarningsAndUp());
    }

    // A NAS can hold the checklist up for 11 seconds (ADR-0020), so the backup drive goes first, and has tonight's backup
    // before Rewind even asks for the NAS.
    [Fact]
    public async Task RunAsync_BackupDriveAndNas_CopiesToTheDriveFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var drive = rewind.Drives.PlugInBackupDrive("E");
        List<string>? onTheDriveByThen = null;
        using var closeOut = CloseOutFor(rewind, nas: new FakeNas { AfterEach = _ => onTheDriveByThen ??= DriveFiles(rewind, drive) });

        await closeOut.RunAsync(ct);

        Assert.Equal([Tonight], onTheDriveByThen);
    }

    // The NAS keeps every backup too, so the oldest reaches it before the register deletes it, with no backup drive
    // plugged in to have it instead.
    [Fact]
    public async Task RunAsync_ThirtyFirstBackup_DeletesTheOldestOnceTheNasHasIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var oldest = await PutThirtyEarlierBackupsAsync(rewind, ct);
        var nas = new FakeNas();
        using var closeOut = CloseOutFor(rewind, nas: nas);

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((Backups.Kept, true, false), KeptOnTheRegister(rewind, oldest));
        Assert.Contains($"backups/{oldest}", nas.Files.Keys);
        Assert.Equal(new(NasCopyStatus.Copied, Backups.Kept + 1, 0), report.NasCopy);
    }

    // GEN-7: a NAS that's off, isn't ours or doesn't let Rewind in is on the report, beside last week's copy, which is
    // still the last on record. The rest is done, down to deleting the oldest backup. The connection logs why, which this
    // NAS doesn't, and Close Out never logs it again (OBS-4), so there's no warning here at all. Close Out's own line has
    // each copy's answer (OBS-3).
    [Theory]
    [InlineData(NasStatus.NoAnswer, NasCopyStatus.NoAnswer)]
    [InlineData(NasStatus.NotOurNas, NasCopyStatus.NotOurNas)]
    [InlineData(NasStatus.NotLetIn, NasCopyStatus.NotLetIn)]
    public async Task RunAsync_NasCantBeConnectedTo_ReportsItAndDoesTheRest(NasStatus status, NasCopyStatus answer)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        var oldest = await PutThirtyEarlierBackupsAsync(rewind, ct);
        var lastWeeks = await RecordNasCopyAsync(rewind, daysAgo: 7, ct);
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs, nas: new FakeNas { Status = status });

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((new NasCopy(answer, 0, 0), new NasCopyAge(lastWeeks, IsLate: false)), (report.NasCopy, report.LastNasCopy));
        Assert.False(report.EverythingWorked);
        Assert.Equal((Tonight, 0, DriveCopyStatus.Copied), (report.Backup, report.CatalogMovies, report.Copy?.Status));
        Assert.Equal((Backups.Kept, true, false), KeptOnTheRegister(rewind, oldest));
        Assert.Empty(logs.WarningsAndUp());
        Assert.EndsWith($", copy to the backup drive Copied, copy to the NAS {answer}", Assert.Single(logs.CloseOut.Entries).Message, StringComparison.Ordinal);
    }

    // GEN-7: the NAS goes away as soon as it's asked what it has. The copy's own warning is the only one, last week's copy
    // is still the last on record, and the oldest backup is still deleted.
    [Fact]
    public async Task RunAsync_NasGoesAwayPartway_ReportsItWithTheCopysOwnWarning()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        var oldest = await PutThirtyEarlierBackupsAsync(rewind, ct);
        var lastWeeks = await RecordNasCopyAsync(rewind, daysAgo: 7, ct);
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs, nas: new FakeNas { FailsAt = 1 });

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((new NasCopy(NasCopyStatus.StoppedPartway, 0, 0), new NasCopyAge(lastWeeks, IsLate: false)), (report.NasCopy, report.LastNasCopy));
        Assert.False(report.EverythingWorked);
        Assert.Equal((Backups.Kept, true, false), KeptOnTheRegister(rewind, oldest));
        Assert.Equal(
            [(nameof(NasCopier), LogLevel.Warning, "The copy to the NAS stopped partway: backups 0, thumbnails 0; the next copy sends whatever the NAS is still missing")],
            logs.WarningsAndUp());
    }

    // GEN-7: no catalog.json was ever written, since a folder stands where its unfinished file goes. The NAS isn't to
    // blame, so its copy throws (ADR-0020), once the backups are there. Close Out reports it as not done, with a warning
    // of its own after the catalog's and with what was thrown (OBS-4), and still deletes the oldest backup.
    [Fact]
    public async Task RunAsync_NasCopyThrows_ReportsItAndDoesTheRest()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        var oldest = await PutThirtyEarlierBackupsAsync(rewind, ct);
        Directory.CreateDirectory(Path.Combine(rewind.Paths.Outbox, "catalog.json.partial"));
        var nas = new FakeNas();
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs, nas: nas);

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((null, new NasCopyAge(DoneAt: null, IsLate: true)), (report.NasCopy, report.LastNasCopy));
        Assert.False(report.EverythingWorked);
        Assert.Contains($"backups/{Tonight}", nas.Files.Keys);
        Assert.Equal((Backups.Kept, true, false), KeptOnTheRegister(rewind, oldest));
        Assert.Equal(
            [(nameof(CloseOutRegister), LogLevel.Warning, CatalogWarning), (nameof(CloseOutRegister), LogLevel.Warning, NasCopyWarning)],
            logs.WarningsAndUp());
        Assert.IsType<FileNotFoundException>(logs.CloseOut.Entries.Single(entry => entry.Message == NasCopyWarning).Exception);
    }

    // ADR-0021: the NAS has everything, so a time that can't be written down doesn't undo the copy. A folder stands where
    // the file goes until it's whole, so the copy of 20 days ago is still the last on record, and that's late. The one
    // warning is Close Out's, with what was thrown (OBS-4).
    [Fact]
    public async Task RunAsync_NasCopyCantBeRecorded_StillCountsAsCopied()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        var before = await RecordNasCopyAsync(rewind, daysAgo: 20, ct);
        Directory.CreateDirectory(LastNasCopyFile(rewind) + ".partial");
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs, nas: new FakeNas());

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((new NasCopy(NasCopyStatus.Copied, 1, 0), new NasCopyAge(before, IsLate: true)), (report.NasCopy, report.LastNasCopy));
        Assert.True(report.EverythingWorked);
        Assert.Equal([(nameof(CloseOutRegister), LogLevel.Warning, NotRecordedWarning)], logs.WarningsAndUp());
        var failure = logs.WarningFromCloseOut().Exception;
        Assert.True(failure is IOException or UnauthorizedAccessException, $"Expected what the write threw, but got {failure}");
    }

    // ADR-0013: the NAS gets its copy whatever the steps before it came to. A folder stands in the way of each in turn, on
    // a register that has last week's backup and catalog, and the NAS has that backup too. So with no new backup there's
    // none to send, and with no new catalog, last week's goes again. The NAS has everything either way, so each of them
    // is recorded (ADR-0021).
    [Theory]
    [InlineData("backup", 0)]
    [InlineData("catalog", 1)]
    [InlineData("drive", 1)]
    public async Task RunAsync_EarlierStepFails_StillCopiesToTheNas(string step, int backups)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var drive = rewind.Drives.PlugInBackupDrive("E");
        await PutBackupAsync(rewind, LastWeek, ct);
        var catalog = Path.Combine(Directory.CreateDirectory(rewind.Paths.Outbox).FullName, "catalog.json");
        await File.WriteAllTextAsync(catalog, """{"version":1,"generatedAt":"2026-10-17T02:15:00Z","movies":[]}""", ct);
        Directory.CreateDirectory(step switch
        {
            "backup" => Path.Combine(rewind.Paths.Backups, Tonight),
            "catalog" => catalog + ".partial",
            _ => Path.Combine(drive, Path.GetFileName(rewind.Paths.Root), "backups", Tonight + ".partial"),
        });
        var nas = new FakeNas();
        nas.Files[$"backups/{LastWeek}"] = await File.ReadAllBytesAsync(Path.Combine(rewind.Paths.Backups, LastWeek), ct);
        using var closeOut = CloseOutFor(rewind, nas: nas);

        var report = await closeOut.RunAsync(ct);

        Assert.Equal(
            (step == "backup", step == "catalog", step == "drive"),
            (report.Backup is null, report.CatalogMovies is null, report.Copy?.Status == DriveCopyStatus.Unwritable));
        Assert.Equal((new NasCopy(NasCopyStatus.Copied, backups, 0), Now(rewind)), (report.NasCopy, report.LastNasCopy?.DoneAt));
        Assert.Equal([.. RegisterBackups(rewind).Select(backup => $"backups/{backup}"), "catalog/catalog.json", "catalog/sw.js"], nas.Files.Keys);
        Assert.Equal(await File.ReadAllBytesAsync(catalog, ct), nas.Files["catalog/catalog.json"]);
    }

    // ADR-0022: last week's backup reached the drive and the NAS, and has been emptied on the register since, as on a
    // failing disk. Both copies stay whole, with one warning from each, and neither has failed, so everything worked.
    [Fact]
    public async Task RunAsync_BackupDamagedOnTheRegister_KeepsBothCopiesWholeWithAWarningFromEach()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var drive = rewind.Drives.PlugInBackupDrive("E");
        var nas = new FakeNas();
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs, nas: nas);
        await PutBackupAsync(rewind, LastWeek, ct);
        await closeOut.RunAsync(ct);
        await File.WriteAllBytesAsync(Path.Combine(rewind.Paths.Backups, LastWeek), [], ct);

        var report = await closeOut.RunAsync(ct);

        Assert.Equal(OlderBackup, await File.ReadAllBytesAsync(Path.Combine(drive, Path.GetFileName(rewind.Paths.Root), "backups", LastWeek), ct));
        Assert.Equal(OlderBackup, nas.Files[$"backups/{LastWeek}"]);
        Assert.True(report.EverythingWorked);
        Assert.Equal(
            [
                (nameof(BackupDrive), LogLevel.Warning, $"{LastWeek} is 0 bytes on the register and 7 on the backup drive {drive}, so one of the two isn't as Rewind made it. The longer one stays. If nobody has opened either, the register's disk may be failing"),
                (nameof(NasCopier), LogLevel.Warning, $"{LastWeek} is 0 bytes on the register and 7 on the NAS, so one of the two isn't as Rewind made it. The longer one stays. If nobody has opened either, the register's disk may be failing"),
            ],
            logs.WarningsAndUp());
    }

    // Build Plan 7.2's Done when, with a real SFTP server: a Close Out with the NAS on, one with it unplugged, and one with
    // it back. The second says so and leaves the first as the last on record, and the third sends both nights' backups.
    [Fact]
    public async Task RunAsync_NasUnpluggedForANight_SendsBothNightsOnceItsBack()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await using var nas = await TestNas.StartAsync(rewind.Paths, ct);
        using var closeOut = CloseOutFor(rewind, nas: new SftpNas(Options.Create(nas.Settings), Options.Create(rewind.Paths), NullLogger<SftpNas>.Instance));
        var firstNight = Now(rewind);

        var on = await closeOut.RunAsync(ct);
        rewind.Time.Advance(TimeSpan.FromDays(7));
        await nas.StopAsync();
        var unplugged = await closeOut.RunAsync(ct);
        rewind.Time.Advance(TimeSpan.FromDays(7));
        await using var back = await TestNas.StartAsync(rewind.Paths, ct);
        nas.Settings.Port = back.Settings.Port; // the one thing about it that has changed
        var again = await closeOut.RunAsync(ct);

        Assert.Equal((new NasCopy(NasCopyStatus.Copied, 1, 0), firstNight), (on.NasCopy, on.LastNasCopy?.DoneAt));
        Assert.Equal((new NasCopy(NasCopyStatus.NoAnswer, 0, 0), firstNight), (unplugged.NasCopy, unplugged.LastNasCopy?.DoneAt));
        Assert.Equal((new NasCopy(NasCopyStatus.Copied, 2, 0), Now(rewind)), (again.NasCopy, again.LastNasCopy?.DoneAt));
        Assert.Equal([Tonight, "rewind-2026-10-30-2215.db", "rewind-2026-11-06-2215.db"], RegisterBackups(rewind));
        Assert.All(rewind.BackupFiles().Append(Path.Combine(rewind.Paths.Outbox, "catalog.json")), ours =>
            Assert.Equal(File.ReadAllBytes(ours), File.ReadAllBytes(OnTheNas(back, ours))));
    }

    // NET-7: the clerk leaves just before the night's save, so nothing is closed, and nothing is written: no backup, no
    // catalog and no copy.
    [Fact]
    public async Task RunAsync_CancelledBeforeTheNightCloses_ClosesAndWritesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var night = await rewind.Days().OpenOrCurrentAsync(ct);
        var drive = rewind.Drives.PlugInBackupDrive("E");
        using var leaving = new CancellationTokenSource();
        using var closeOut = CloseOutFor(rewind, rewind.ContextsWith(new BeforeEachSave(_ => leaving.CancelAsync())));

        var run = () => closeOut.RunAsync(leaving.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(run);
        Assert.Equal([night], await SavedDaysAsync(rewind, ct));
        Assert.Empty(rewind.BackupFiles());
        Assert.False(Path.Exists(rewind.Paths.Outbox));
        Assert.Equal([Marker], DriveEntries(drive));
    }

    // NET-7: a Close Out stopped before the night closed leaves the way clear, so the clerk can press it again, and the
    // second one closes the night.
    [Fact]
    public async Task RunAsync_AgainAfterOneWasCancelled_ClosesTheNight()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        using var leaving = new CancellationTokenSource();
        var saves = 0;
        using var closeOut = CloseOutFor(rewind, rewind.ContextsWith(new BeforeEachSave(_ => Interlocked.Increment(ref saves) == 1 ? leaving.CancelAsync() : Task.CompletedTask)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => closeOut.RunAsync(leaving.Token));

        var again = await closeOut.RunAsync(ct).WaitAsync(NoHang, ct);

        Assert.Equal((BusinessDayClosingStatus.Closed, Tonight), (again.Night, again.Backup));
    }

    // NET-7: the clerk leaves just as the night's close is saved. The night is closed whatever happens next, so the rest
    // runs, and the report comes back with the backup made and every step done, down to the copy to the NAS and its time.
    [Fact]
    public async Task RunAsync_CancelledJustAfterTheNightCloses_StillReportsWithTheBackupMade()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        using var leaving = new CancellationTokenSource();
        using var closeOut = CloseOutFor(rewind, rewind.ContextsWith(new AfterEachSave(_ => leaving.CancelAsync())), nas: new FakeNas());

        var report = await closeOut.RunAsync(leaving.Token);

        Assert.True(leaving.IsCancellationRequested); // the cancel came, once the night was closed
        Assert.Equal((BusinessDayClosingStatus.Closed, Tonight), (report.Night, report.Backup));
        Assert.Equal((new NasCopy(NasCopyStatus.Copied, 1, 0), Now(rewind)), (report.NasCopy, report.LastNasCopy?.DoneAt));
        Assert.True(report.EverythingWorked);
        Assert.Equal([Tonight], RegisterBackups(rewind));
    }

    // Two never overlap: a second Close Out waits until the first is done, steps and all, then runs, so it finds no night
    // open and makes a backup of its own. The first is held in its copy, with its night closed, while the second is
    // asked for. A second that didn't wait would ask for a context at once, to close the night.
    [Fact]
    public async Task RunAsync_TwoAtOnce_SecondWaitsUntilTheFirstIsDone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        var contexts = new CountedContexts(rewind.DbFactory);
        using var drives = new HeldDrives(rewind.Drives);
        using var closeOut = CloseOutFor(rewind, contexts, drives: drives);
        var first = closeOut.RunAsync(ct);
        await drives.Listing.WaitAsync(NoHang, ct);
        var madeBeforeTheSecond = contexts.Made;

        var second = closeOut.RunAsync(ct);
        var madeByTheSecondMeanwhile = contexts.Made - madeBeforeTheSecond;
        drives.LetGo();
        var reports = await Task.WhenAll(first, second).WaitAsync(NoHang, ct);

        Assert.Equal(0, madeByTheSecondMeanwhile);
        Assert.Equal([BusinessDayClosingStatus.Closed, BusinessDayClosingStatus.NothingOpen], reports.Select(report => report.Night));
        Assert.Equal([Tonight, "rewind-2026-10-23-2215-2.db"], reports.Select(report => report.Backup));
    }

    // NET-7: a Close Out waiting for another hasn't closed anything yet, so a cancel still stops it, at once, and it
    // makes no backup once the first is done.
    [Fact]
    public async Task RunAsync_CancelledWhileWaitingForAnother_ThrowsAndDoesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        var held = new TaskCompletionSource();
        using var closeOut = CloseOutFor(rewind, rewind.ContextsWith(new BeforeEachSave(_ => held.Task)));
        var first = closeOut.RunAsync(ct);
        using var leaving = new CancellationTokenSource();
        var second = closeOut.RunAsync(leaving.Token);

        await leaving.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(NoHang, ct));
        held.SetResult();
        Assert.Equal(Tonight, (await first.WaitAsync(NoHang, ct)).Backup);
        Assert.Equal([Tonight], RegisterBackups(rewind));
    }

    // OBS-3: one line for each Close Out, saying what it came to, at Information, as far down as the register's log
    // goes unless Log:MinimumLevel says otherwise.
    [Fact]
    public async Task RunAsync_EverythingWorks_LogsWhatItCameToAtInformation()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        var log = new ListLoggerProvider();
        using var loggers = LoggerFactory.Create(logging => logging.SetMinimumLevel(LogLevel.Information).AddProvider(log));
        using var closeOut = CloseOutFor(rewind, logger: loggers.CreateLogger<CloseOutRegister>(), nas: new FakeNas());

        await closeOut.RunAsync(ct);

        Assert.Equal(
            [(LogLevel.Information, $"Closed out the register: night Closed, backup {Tonight}, phone catalog written, copy to the backup drive Copied, copy to the NAS Copied")],
            log.Entries.Select(entry => (entry.Level, entry.Message)));
    }

    // OBS-3: a step that wasn't done is named in words, beside the warning that says why. No night is open, a folder
    // stands where tonight's backup goes, a file where the outbox goes, and another program has last week's backup open,
    // which stops both copies.
    [Fact]
    public async Task RunAsync_NothingWorks_LogsWhatWasntDone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        rewind.Drives.PlugInBackupDrive("E");
        Directory.CreateDirectory(Path.Combine(rewind.Paths.Backups, Tonight));
        await File.WriteAllTextAsync(rewind.Paths.Outbox, "", ct);
        await PutBackupAsync(rewind, LastWeek, ct);
        await using var held = new FileStream(Path.Combine(rewind.Paths.Backups, LastWeek), FileMode.Open, FileAccess.Read, FileShare.None);
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs, nas: new FakeNas());

        await closeOut.RunAsync(ct);

        Assert.Equal(
            "Closed out the register: night NothingOpen, backup not saved, phone catalog not written, copy to the backup drive failed, copy to the NAS failed",
            Assert.Single(logs.CloseOut.Entries, entry => entry.Level == LogLevel.Information).Message);
    }

    // ADR-0018: whatever comes after a Close Out hears of each one, once it's all done. By then the oldest backup is
    // gone, which is the last step, and the Close Out has its line in the log.
    [Fact]
    public async Task RunAsync_Twice_RaisesClosedOutAtTheEndOfEach()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var oldest = await PutThirtyEarlierBackupsAsync(rewind, ct);
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs);
        var heard = new List<((int Count, bool HasTonights, bool HasTheOldest) Kept, int Lines)>();
        closeOut.ClosedOut += () => heard.Add((KeptOnTheRegister(rewind, oldest), logs.CloseOut.Entries.Count));

        await closeOut.RunAsync(ct);
        await closeOut.RunAsync(ct);

        Assert.Equal([((Backups.Kept, true, false), 1), ((Backups.Kept, true, false), 2)], heard);
    }

    // Whatever its steps came to: here no backup is made, since a file stands where the backups folder goes.
    [Fact]
    public async Task RunAsync_BackupFails_StillRaisesClosedOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await File.WriteAllTextAsync(rewind.Paths.Backups, "", ct);
        using var closeOut = CloseOutFor(rewind);
        var heard = 0;
        closeOut.ClosedOut += () => heard++;

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((null, 1), (report.Backup, heard));
    }

    // The night is still open, so there's no Close Out to hear of: its save failed, as on a disk that's gone, or the
    // clerk left just before it.
    [Theory]
    [InlineData("fails")]
    [InlineData("is cancelled")]
    public async Task RunAsync_NightStaysOpen_RaisesNothing(string closing)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await rewind.Days().OpenOrCurrentAsync(ct);
        using var leaving = new CancellationTokenSource();
        using var closeOut = CloseOutFor(rewind, rewind.ContextsWith(new BeforeEachSave(_ =>
            closing == "fails" ? throw new IOException("The disk is gone.") : leaving.CancelAsync())));
        var heard = 0;
        closeOut.ClosedOut += () => heard++;

        await Assert.ThrowsAnyAsync<Exception>(() => closeOut.RunAsync(leaving.Token));

        Assert.Equal(0, heard);
    }

    // Close Out is done, so a listener that throws can't keep its report from the checklist, or the news from the
    // listener after it.
    [Fact]
    public async Task RunAsync_ListenerThrows_StillReportsAndTellsTheRest()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        using var closeOut = CloseOutFor(rewind);
        var heardAfter = 0;
        closeOut.ClosedOut += () => throw new InvalidOperationException("A listener's bug.");
        closeOut.ClosedOut += () => heardAfter++;

        var report = await closeOut.RunAsync(ct);

        Assert.Equal((Tonight, 1), (report.Backup, heardAfter));
    }

    // OBS-3: a listener with a bug needs looking at, so it's an error, with what it threw (OBS-4).
    [Fact]
    public async Task RunAsync_ListenerThrows_LogsAnError()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var logs = new Logs();
        using var closeOut = CloseOutFor(rewind, logs: logs);
        var bug = new InvalidOperationException("A listener's bug.");
        closeOut.ClosedOut += () => throw bug;

        await closeOut.RunAsync(ct);

        Assert.Equal(
            [(LogLevel.Error, "A listener threw on hearing that the register was closed out; Close Out is done all the same", (Exception?)bug)],
            logs.CloseOut.Entries.Where(entry => entry.Level >= LogLevel.Warning));
    }

    // The Close Out for the test's root folder, over the real business days, backups, phone catalog and copies, given the
    // test's clock and drives (TEST-4, TEST-5), or a stand-in wrapping those drives. The test's contexts stand in for
    // the database's when it gives some, and its own logger for Close Out's lines. No NAS is set up unless the test gives
    // one, and then the settings name it by an address that no machine has. The phone app that goes there is a sw.js alone.
    private static CloseOutRegister CloseOutFor(
        TempRewind rewind,
        IDbContextFactory<RewindDb>? dbFactory = null,
        Logs? logs = null,
        ILogger<CloseOutRegister>? logger = null,
        IDrives? drives = null,
        INas? nas = null)
    {
        var db = dbFactory ?? rewind.DbFactory;
        var log = logs ?? new Logs();
        var options = Options.Create(rewind.Paths);
        var backups = new Backups(options, rewind.Time, log.Backups);
        var catalog = new PhoneCatalog(db, options, rewind.Time, log.Catalog);
        nas ??= new FakeNas { Status = NasStatus.NotSetUp };
        var settings = nas is FakeNas { Status: NasStatus.NotSetUp } ? new NasOptions() : new NasOptions { Host = "192.0.2.10" };
        var app = Directory.CreateDirectory(Path.Combine(rewind.Paths.Root, "phone")).FullName;
        File.WriteAllText(Path.Combine(app, "sw.js"), "const stamp = '430ca56e';");
        return new(
            rewind.Days(db, log.Night),
            backups,
            catalog,
            new BackupDrive(backups, drives ?? rewind.Drives, options, log.Copy),
            new NasCopier(backups, catalog, new PhoneApp(app), nas, options, log.NasCopy),
            new LastNasCopy(Options.Create(settings), options, rewind.Time, log.LastNasCopy),
            logger ?? log.CloseOut);
    }

    private static DateTime Now(TempRewind rewind) => rewind.Time.GetUtcNow().UtcDateTime;

    // Halloween, in a case on the shelf, so the catalog lists one movie.
    private static async Task AddCaseAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        await using var db = rewind.OpenDb();
        db.Cases.Add(new Case { StoreLabel = Label, Movies = { new Movie { Title = "Halloween", Year = 1978 } } });
        await db.SaveChangesAsync(cancellationToken);
    }

    // Halloween in a case on the shelf, as a fetch half a year ago left it, with its poster at both sizes.
    private static async Task AddStaleHalloweenAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        var posters = PostersOf(rewind);
        await posters.SaveAsync(TmdbJson.HalloweenId, PosterSize.Register, [0xFF, 0xD8, 0xFF, 0xE0, 0x03, 0x42], cancellationToken);
        await posters.SaveAsync(TmdbJson.HalloweenId, PosterSize.Thumb, OldThumb, cancellationToken);
        var halloween = new Movie
        {
            TmdbId = TmdbJson.HalloweenId,
            Title = "Halloween",
            PosterFile = Posters.FileNameFor(TmdbJson.HalloweenId),
            TmdbFetchedAt = Now(rewind).AddMonths(-6),
        };
        await using var db = rewind.OpenDb();
        db.Cases.Add(new Case { StoreLabel = Label, Movies = { halloween } });
        await db.SaveChangesAsync(cancellationToken);
    }

    // One run of the TMDB refresh, where TMDB has a new poster for Halloween, at both sizes.
    private static async Task<TmdbRefreshReport> RefreshFromTmdbAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        using var tmdb = new FakeTmdb();
        tmdb.AnswerJson(FakeTmdb.MovieFor(TmdbJson.HalloweenId), TmdbJson.Movie());
        tmdb.AnswerJpeg(FakeTmdb.PosterFor("w342", TmdbJson.HalloweenPoster), [0xFF, 0xD8, 0xFF, 0xE0, 0x13, 0x42]);
        tmdb.AnswerJpeg(FakeTmdb.PosterFor("w154", TmdbJson.HalloweenPoster), NewThumb);
        using var http = new HttpClient(tmdb);
        var client = new TmdbClient(http, Options.Create(new TmdbOptions { AccessToken = "eyJ.test-token.signature" }), NullLogger<TmdbClient>.Instance);
        var refresh = new TmdbRefresh(client, PostersOf(rewind), rewind.DbFactory, rewind.Time, rewind.Random, NullLogger<TmdbRefresh>.Instance);
        return await refresh.RunAsync(cancellationToken);
    }

    private static Posters PostersOf(TempRewind rewind) => new(Options.Create(rewind.Paths), NullLogger<Posters>.Instance);

    // The thumbnail that catalog.json names for its one movie.
    private static async Task<string?> ThumbInTheCatalogAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        using var catalog = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(rewind.Paths.Outbox, "catalog.json"), cancellationToken));
        return Assert.Single(catalog.RootElement.GetProperty("movies").EnumerateArray()).GetProperty("thumb").GetString();
    }

    // Dad rented Halloween a week ago, on a night that was closed out, so no night is open now. Written straight to the
    // database, as the counter saves a sale: the rental, its item, and the case checked out.
    private static async Task RentLastWeekAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        var lastWeek = Now(rewind) - TimeSpan.FromDays(7);
        await using var db = rewind.OpenDb();
        var dad = new Member { Name = "Dad", CardBarcode = "MEM-001" };
        var halloween = new Movie { Title = "Halloween", Year = 1978 };
        var rented = new Case { StoreLabel = Label, Status = CaseStatus.CheckedOut, Movies = { halloween } };
        var night = new BusinessDay { OpenedAt = lastWeek, ClosedAt = lastWeek + TimeSpan.FromHours(3) };
        db.AddRange(dad, rented, night);
        await db.SaveChangesAsync(cancellationToken);
        db.Rentals.Add(new Rental
        {
            MemberId = dad.Id,
            BusinessDayId = night.Id,
            RentedAt = lastWeek,
            TotalCents = RentalPriceCents,
            CashTenderedCents = RentalPriceCents,
            Items = { new RentalItem { CaseId = rented.Id, MovieId = halloween.Id, PriceCents = RentalPriceCents } },
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    // The nights as the database holds them, oldest first.
    private static async Task<List<BusinessDayRow>> SavedDaysAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        await using var db = rewind.OpenDb();
        return await db.BusinessDays
            .AsNoTracking()
            .OrderBy(d => d.Id)
            .Select(d => new BusinessDayRow(d.Id, d.OpenedAt, d.ClosedAt))
            .ToListAsync(cancellationToken);
    }

    // An older backup on the register, written straight to the backups folder as a stand-in.
    private static async Task PutBackupAsync(TempRewind rewind, string name, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(rewind.Paths.Backups);
        await File.WriteAllBytesAsync(Path.Combine(rewind.Paths.Backups, name), OlderBackup, cancellationToken);
    }

    // The 30 nights before tonight, a backup each, last week's among them, so tonight's is the 31st and keeping the
    // newest 30 deletes the oldest. Returns the oldest's name.
    private static async Task<string> PutThirtyEarlierBackupsAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        var names = Enumerable.Range(1, Backups.Kept)
            .Select(nightsAgo => new DateOnly(2026, 10, 23).AddDays(-nightsAgo).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Select(night => $"rewind-{night}-2215.db")
            .ToList();
        foreach (var name in names)
        {
            await PutBackupAsync(rewind, name, cancellationToken);
        }

        return names[^1];
    }

    // Where one of the register's backups, or its catalog.json, goes on a NAS.
    private static string OnTheNas(TestNas nas, string file) =>
        Path.Combine(nas.Files, Path.GetExtension(file) == ".db" ? "backups" : "catalog", Path.GetFileName(file));

    private static string LastNasCopyFile(TempRewind rewind) => Path.Combine(rewind.Paths.Outbox, "last-nas-copy.txt");

    // An earlier copy to the NAS, put on record as Close Out leaves it (ADR-0021). Returns when it was.
    private static async Task<DateTime> RecordNasCopyAsync(TempRewind rewind, int daysAgo, CancellationToken cancellationToken)
    {
        var doneAt = Now(rewind).AddDays(-daysAgo);
        Directory.CreateDirectory(rewind.Paths.Outbox);
        await File.WriteAllTextAsync(LastNasCopyFile(rewind), doneAt.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), cancellationToken);
        return doneAt;
    }

    // How many backups the register has, whether tonight's is among them, and whether the oldest is still there.
    private static (int Count, bool HasTonights, bool HasTheOldest) KeptOnTheRegister(TempRewind rewind, string oldest)
    {
        var backups = RegisterBackups(rewind);
        return (backups.Count, backups.Contains(Tonight), backups.Contains(oldest));
    }

    // The name of each file in the register's backups folder, in order by character code.
    private static List<string> RegisterBackups(TempRewind rewind) =>
        [.. rewind.BackupFiles().Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal)];

    // The name of each file in the drive's folder for this root, E:\<the root folder's name>\backups, written out here
    // rather than taken from RewindPaths. Empty when there's no folder.
    private static List<string> DriveFiles(TempRewind rewind, string drive)
    {
        var folder = Path.Combine(drive, Path.GetFileName(rewind.Paths.Root), "backups");
        return Directory.Exists(folder)
            ? [.. Directory.GetFiles(folder).Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal)]
            : [];
    }

    // The name of everything in the drive's top folder.
    private static List<string> DriveEntries(string drive) =>
        [.. Directory.EnumerateFileSystemEntries(drive).Select(entry => Path.GetFileName(entry))];

    // Each piece's own log, so a test can tell whose a line is.
    private sealed class Logs
    {
        public ListLogger<BusinessDays> Night { get; } = new();

        public ListLogger<Backups> Backups { get; } = new();

        public ListLogger<PhoneCatalog> Catalog { get; } = new();

        public ListLogger<BackupDrive> Copy { get; } = new();

        public ListLogger<NasCopier> NasCopy { get; } = new();

        public ListLogger<LastNasCopy> LastNasCopy { get; } = new();

        public ListLogger<CloseOutRegister> CloseOut { get; } = new();

        // Every line at Warning or above, as whose it is and what it says: the steps' own, in the order Close Out runs
        // them, then Close Out's.
        public List<(string From, LogLevel Level, string Message)> WarningsAndUp() =>
        [
            .. WarningsAndUp(nameof(BusinessDays), Night.Entries),
            .. WarningsAndUp(nameof(Rewind.Core.Data.Backups), Backups.Entries),
            .. WarningsAndUp(nameof(PhoneCatalog), Catalog.Entries),
            .. WarningsAndUp(nameof(BackupDrive), Copy.Entries),
            .. WarningsAndUp(nameof(NasCopier), NasCopy.Entries),
            .. WarningsAndUp(nameof(Rewind.Core.CloseOut.LastNasCopy), LastNasCopy.Entries),
            .. WarningsAndUp(nameof(CloseOutRegister), CloseOut.Entries),
        ];

        // Close Out's one warning, with the exception it was logged with.
        public (LogLevel Level, string Message, Exception? Exception) WarningFromCloseOut() =>
            Assert.Single(CloseOut.Entries, entry => entry.Level == LogLevel.Warning);

        private static IEnumerable<(string From, LogLevel Level, string Message)> WarningsAndUp(
            string from,
            IReadOnlyList<(LogLevel Level, string Message, Exception? Exception)> entries) =>
            entries.Where(entry => entry.Level >= LogLevel.Warning).Select(entry => (from, entry.Level, entry.Message));
    }

    // The test's contexts, counted as they're made, so a test can tell whether a Close Out has started: closing the night
    // asks for one first.
    private sealed class CountedContexts(IDbContextFactory<RewindDb> contexts) : IDbContextFactory<RewindDb>
    {
        private int _made;

        public int Made => Volatile.Read(ref _made);

        public RewindDb CreateDbContext()
        {
            Interlocked.Increment(ref _made);
            return contexts.CreateDbContext();
        }
    }

    // The test's drives, which hold the copy that lists them until the test lets it go, and say when one is waiting. The
    // copy lists them on the thread pool, so holding it there keeps the test's own thread free.
    private sealed class HeldDrives(IDrives drives) : IDrives, IDisposable
    {
        private readonly ManualResetEventSlim _letGo = new();
        private readonly TaskCompletionSource _listing = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Listing => _listing.Task;

        public IReadOnlyList<string> TopFolders()
        {
            _listing.TrySetResult();
            _letGo.Wait(NoHang); // real time, not fake: a copy the test never lets go fails it instead of hanging the run
            return drives.TopFolders();
        }

        public void LetGo() => _letGo.Set();

        public void Dispose() => _letGo.Dispose();
    }
}
