using System.Diagnostics;
using System.Globalization;
using Rewind.Core.CloseOut;
using Rewind.Core.MovieNights;
using Rewind.UI.Dialogs;
using Rewind.UI.Screens;

namespace Rewind.UI.Tests.Screens;

public sealed class CloseOutChecklistTests
{
    private const string NotEverythingWorked =
        "Close Out is done, but not everything worked. Each line without a tick says what to do.";

    // Such as the last NAS copy's day, with no-break spaces, so it never splits over two rows.
    private const string Friday = "Fri,\u00A0Dec\u00A018";

    private static readonly CloseOutReport EverythingWorked = FakeCloseOutRegister.EverythingWorked;

    private static readonly TimeZoneInfo Register = TimeZoneInfo.CreateCustomTimeZone("Register", TimeSpan.FromHours(-4), "Register", "Register");

    // 9:40 PM on Friday, December 18, on the register's clock. In UTC it's Saturday already.
    private static readonly DateTime FridayNight = new(2026, 12, 19, 1, 40, 0, DateTimeKind.Utc);

    // Build Plan 3.5: one line for each step, in order, each ticked, and Info, which plays nothing. With no NAS set up,
    // there's no line for one.
    [Fact]
    public void For_EverythingWorked_TicksEveryLineInOrder()
    {
        var checklist = ChecklistFor(EverythingWorked);

        Assert.Equal(
            (Store.Name, "Close Out is done, and everything worked.", DialogIcon.Info, false),
            (checklist.Title, checklist.Message, checklist.Icon, checklist.CanCancel));
        Assert.Equal(
            [
                new ChecklistLine("The movie night is closed.", Ticked: true),
                new ChecklistLine("The backup rewind-2026-10-23-2215.db is saved.", Ticked: true),
                new ChecklistLine("The phone catalog is written, with 120 movies.", Ticked: true),
                new ChecklistLine(@"Copied 1 backup to the backup drive E:\.", Ticked: true),
            ],
            checklist.Checklist);
    }

    // ADR-0013: a night of returns only, or a second Close Out the same night, has no night to close, and that's no
    // problem, so the line is ticked and the checklist stays Info.
    [Fact]
    public void For_NoNightOpen_TicksTheNightAndStaysInfo()
    {
        var checklist = ChecklistFor(EverythingWorked with { Night = BusinessDayClosingStatus.NothingOpen });

        Assert.Equal(new ChecklistLine("No movie night was open, so there was nothing to close.", Ticked: true), checklist.Checklist[0]);
        Assert.Equal(DialogIcon.Info, checklist.Icon);
    }

    // A drive left at home gets every backup it missed the next time (ADR-0013), so one drive can take several.
    [Fact]
    public void For_SeveralBackupsToOneDrive_SaysHowMany()
    {
        var copy = new DriveCopy(DriveCopyStatus.Copied, 3, [@"E:\"], []);

        var checklist = ChecklistFor(EverythingWorked with { Copy = copy });

        Assert.Equal(new ChecklistLine(@"Copied 3 backups to the backup drive E:\.", Ticked: true), checklist.Checklist[3]);
        Assert.Equal(DialogIcon.Info, checklist.Icon);
    }

    // Files counts each copy, so with more than one drive the number is a total: one backup to two drives is two.
    [Theory]
    [InlineData(2, @"Copied 2 backups in all to the backup drives E:\ and F:\.", @"E:\", @"F:\")]
    [InlineData(6, @"Copied 6 backups in all to the backup drives E:\, F:\ and G:\.", @"E:\", @"F:\", @"G:\")]
    public void For_BackupsToSeveralDrives_SaysHowManyInAll(int files, string line, params string[] drives)
    {
        var copy = new DriveCopy(DriveCopyStatus.Copied, files, drives, []);

        var checklist = ChecklistFor(EverythingWorked with { Copy = copy });

        Assert.Equal(new ChecklistLine(line, Ticked: true), checklist.Checklist[3]);
    }

    // Each drive had every backup already, so nothing was written, and that worked too: each has them all. Close Out
    // makes its backup before the copy, so this is rare, such as when the night's backup wasn't saved.
    [Theory]
    [InlineData(@"The backup drive E:\ already had every backup.", @"E:\")]
    [InlineData(@"The backup drives E:\ and F:\ already had every backup.", @"E:\", @"F:\")]
    public void For_DriveUpToDate_SaysItHadEveryBackup(string line, params string[] drives)
    {
        var copy = new DriveCopy(DriveCopyStatus.NothingToCopy, 0, drives, []);

        var checklist = ChecklistFor(EverythingWorked with { Copy = copy });

        Assert.Equal(new ChecklistLine(line, Ticked: true), checklist.Checklist[3]);
        Assert.Equal(DialogIcon.Info, checklist.Icon);
    }

    [Fact]
    public void For_BackupNotSaved_UnticksItAndSaysToTellTheStoreManager()
    {
        var checklist = ChecklistFor(EverythingWorked with { Backup = null });

        Assert.Equal(new ChecklistLine("The backup wasn't saved. Tell the Store Manager.", Ticked: false), checklist.Checklist[1]);
        Assert.Equal((NotEverythingWorked, DialogIcon.Warning), (checklist.Message, checklist.Icon));
    }

    [Fact]
    public void For_CatalogNotWritten_UnticksItAndSaysToTellTheStoreManager()
    {
        var checklist = ChecklistFor(EverythingWorked with { CatalogMovies = null });

        Assert.Equal(new ChecklistLine("The phone catalog wasn't written. Tell the Store Manager.", Ticked: false), checklist.Checklist[2]);
        Assert.Equal((NotEverythingWorked, DialogIcon.Warning), (checklist.Message, checklist.Icon));
    }

    // Done when (Build Plan 3.5): a missing drive is a warning, whose line says what a kid can do about it.
    [Fact]
    public void For_NoDrive_UnticksItAndSaysToPlugTheDriveIn()
    {
        var checklist = ChecklistFor(FakeCloseOutRegister.NoDrive);

        Assert.Equal(
            new ChecklistLine("No backup drive is plugged in. Plug the backup drive in, then press Close Out Register again.", Ticked: false),
            checklist.Checklist[3]);
        Assert.Equal((NotEverythingWorked, DialogIcon.Warning), (checklist.Message, checklist.Icon));
    }

    // Only the drive that couldn't be written to is named: the other was given what it was missing.
    [Fact]
    public void For_DriveUnwritable_NamesThatDriveAndSaysToTellTheStoreManager()
    {
        var copy = new DriveCopy(DriveCopyStatus.Unwritable, 2, [@"E:\", @"F:\"], [@"F:\"]);

        var checklist = ChecklistFor(EverythingWorked with { Copy = copy });

        Assert.Equal(new ChecklistLine(@"Rewind couldn't copy to the backup drive F:\. Tell the Store Manager.", Ticked: false), checklist.Checklist[3]);
        Assert.Equal((NotEverythingWorked, DialogIcon.Warning), (checklist.Message, checklist.Icon));
    }

    [Fact]
    public void For_TwoDrivesUnwritable_NamesBoth()
    {
        var copy = new DriveCopy(DriveCopyStatus.Unwritable, 0, [@"E:\", @"F:\"], [@"E:\", @"F:\"]);

        var checklist = ChecklistFor(EverythingWorked with { Copy = copy });

        Assert.Equal(new ChecklistLine(@"Rewind couldn't copy to the backup drives E:\ and F:\. Tell the Store Manager.", Ticked: false), checklist.Checklist[3]);
    }

    // A copy that stopped on a failure that wasn't a drive's. Tonight's backup goes first, so it may be on the drive:
    // the line says the copy stopped, never that nothing was copied.
    [Fact]
    public void For_CopyStoppedPartway_UnticksItAndSaysToTellTheStoreManager()
    {
        var checklist = ChecklistFor(EverythingWorked with { Copy = null });

        Assert.Equal(new ChecklistLine("Copying to the backup drive stopped partway. Tell the Store Manager.", Ticked: false), checklist.Checklist[3]);
        Assert.Equal((NotEverythingWorked, DialogIcon.Warning), (checklist.Message, checklist.Icon));
    }

    // Each line that didn't work says so on its own, and the rest stay ticked.
    [Fact]
    public void For_NothingAfterTheNightWorked_UnticksEachOfThem()
    {
        var checklist = ChecklistFor(new CloseOutReport(BusinessDayClosingStatus.Closed, null, null, null, null, new NasCopyAge(FridayNight, IsLate: false)));

        Assert.Equal([true, false, false, false, false], checklist.Checklist.Select(line => line.Ticked));
        Assert.Equal(DialogIcon.Warning, checklist.Icon);
    }

    // Build Plan 7.2: with a NAS set up, there's a fifth line. Ticked, it ends there, since the last copy is the one just
    // made. There's no backup to send when tonight's wasn't saved.
    [Theory]
    [InlineData(0, "Copied the phone catalog to the NAS, which already had every backup.")]
    [InlineData(1, "Copied 1 backup and the phone catalog to the NAS.")]
    [InlineData(30, "Copied 30 backups and the phone catalog to the NAS.")]
    public void For_CopiedToTheNas_TicksAFifthLine(int backups, string line)
    {
        var copy = new NasCopy(NasCopyStatus.Copied, backups, 2);

        var checklist = ChecklistFor(EverythingWorked with { NasCopy = copy, LastNasCopy = new(FridayNight, IsLate: false) });

        Assert.Equal((5, new ChecklistLine(line, Ticked: true)), (checklist.Checklist.Count, checklist.Checklist[^1]));
        Assert.Equal(DialogIcon.Info, checklist.Icon);
    }

    // The next Close Out catches up by itself after a NAS that was off or went away. One that isn't ours, or doesn't let
    // Rewind in, needs someone. No answer at all is a copy that threw. A night with the NAS off is a warning, as one
    // without the backup drive is.
    [Theory]
    [InlineData(NasCopyStatus.NoAnswer, $"The NAS didn't answer. The last full copy was {Friday}. There's nothing to do: the next Close Out catches up.")]
    [InlineData(NasCopyStatus.StoppedPartway, $"Copying to the NAS stopped partway. The last full copy was {Friday}. There's nothing to do: the next Close Out catches up.")]
    [InlineData(null, $"Copying to the NAS stopped partway. The last full copy was {Friday}. There's nothing to do: the next Close Out catches up.")]
    [InlineData(NasCopyStatus.NotOurNas, $"Rewind couldn't be sure it was our NAS, so it copied nothing. The last full copy was {Friday}. Tell the Store Manager.")]
    [InlineData(NasCopyStatus.NotLetIn, $"The NAS didn't let Rewind in. The last full copy was {Friday}. Tell the Store Manager.")]
    public void For_NasCopyNotDone_SaysWhenTheLastWasAndWhatToDo(NasCopyStatus? status, string line)
    {
        var report = EverythingWorked with { NasCopy = NasCopyThat(status), LastNasCopy = new(FridayNight, IsLate: false) };

        var checklist = ChecklistFor(report);

        Assert.Equal(new ChecklistLine(line, Ticked: false), checklist.Checklist[^1]);
        Assert.Equal((NotEverythingWorked, DialogIcon.Warning), (checklist.Message, checklist.Icon));
    }

    // Once the last copy is late, the next Close Out may well not catch up either, so someone should look, whatever went
    // wrong tonight, and the line is red.
    [Theory]
    [InlineData(NasCopyStatus.NoAnswer, $"The NAS didn't answer. The last full copy was {Friday}. Tell the Store Manager.")]
    [InlineData(NasCopyStatus.StoppedPartway, $"Copying to the NAS stopped partway. The last full copy was {Friday}. Tell the Store Manager.")]
    [InlineData(null, $"Copying to the NAS stopped partway. The last full copy was {Friday}. Tell the Store Manager.")]
    [InlineData(NasCopyStatus.NotOurNas, $"Rewind couldn't be sure it was our NAS, so it copied nothing. The last full copy was {Friday}. Tell the Store Manager.")]
    [InlineData(NasCopyStatus.NotLetIn, $"The NAS didn't let Rewind in. The last full copy was {Friday}. Tell the Store Manager.")]
    public void For_NasCopyNotDoneAndTheLastLate_IsRedAndSaysToTellTheStoreManager(NasCopyStatus? status, string line)
    {
        var checklist = ChecklistFor(EverythingWorked with { NasCopy = NasCopyThat(status), LastNasCopy = new(FridayNight, IsLate: true) });

        Assert.Equal(new ChecklistLine(line, Ticked: false, Late: true), checklist.Checklist[^1]);
    }

    // No copy yet is late too, as on the status bar.
    [Fact]
    public void For_NoNasCopyYet_SaysSoInRed()
    {
        var checklist = ChecklistFor(EverythingWorked with { NasCopy = NasCopyThat(NasCopyStatus.NoAnswer), LastNasCopy = new(DoneAt: null, IsLate: true) });

        Assert.Equal(
            new ChecklistLine("The NAS didn't answer. There's been no full copy yet. Tell the Store Manager.", Ticked: false, Late: true),
            checklist.Checklist[^1]);
    }

    // Tonight's copy worked, but its time couldn't be written down, so Core still goes by an older one, and the status bar
    // is red. The line is too, so the two agree, and it keeps its tick, since the NAS has everything.
    [Fact]
    public void For_CopiedToTheNasButStillLate_IsTickedAndRed()
    {
        var report = EverythingWorked with { NasCopy = new(NasCopyStatus.Copied, 1, 0), LastNasCopy = new(FridayNight, IsLate: true) };

        var checklist = ChecklistFor(report);

        Assert.Equal(new ChecklistLine("Copied 1 backup and the phone catalog to the NAS.", Ticked: true, Late: true), checklist.Checklist[^1]);
        Assert.Equal(DialogIcon.Info, checklist.Icon);
    }

    // DATA-8: the day is the register's, which is four hours behind UTC, so it turns at 4:00 in the morning there.
    [Theory]
    [InlineData(3, 59, Friday)]
    [InlineData(4, 0, "Sat,\u00A0Dec\u00A019")]
    public void For_LastNasCopyAfterMidnightUtc_GivesTheRegistersDay(int hour, int minute, string day)
    {
        var doneAt = new DateTime(2026, 12, 19, hour, minute, 0, DateTimeKind.Utc);

        var checklist = ChecklistFor(EverythingWorked with { NasCopy = NasCopyThat(NasCopyStatus.NoAnswer), LastNasCopy = new(doneAt, IsLate: false) });

        Assert.Contains($"The last full copy was {day}.", checklist.Checklist[^1].Words, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "The phone catalog is written, with 0 movies.")]
    [InlineData(1, "The phone catalog is written, with 1 movie.")]
    [InlineData(2, "The phone catalog is written, with 2 movies.")]
    [InlineData(1234, "The phone catalog is written, with 1,234 movies.")]
    public void For_CatalogWritten_SaysHowManyMovies(int movies, string line)
    {
        var checklist = ChecklistFor(EverythingWorked with { CatalogMovies = movies });

        Assert.Equal(new ChecklistLine(line, Ticked: true), checklist.Checklist[2]);
    }

    // The register's numbers read the same on any PC: France groups thousands with a space.
    [Fact]
    public void For_FrenchCulture_GroupsThousandsWithACommaStill()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        try
        {
            var checklist = ChecklistFor(EverythingWorked with { CatalogMovies = 1234 });

            Assert.Equal("The phone catalog is written, with 1,234 movies.", checklist.Checklist[2].Words);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    // And so does the last NAS copy's day: in France, December 18 is "ven. déc. 18".
    [Fact]
    public void For_FrenchCulture_GivesTheLastNasCopysDayInEnglishStill()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        try
        {
            var checklist = ChecklistFor(EverythingWorked with { NasCopy = NasCopyThat(NasCopyStatus.NotLetIn), LastNasCopy = new(FridayNight, IsLate: false) });

            Assert.Equal($"The NAS didn't let Rewind in. The last full copy was {Friday}. Tell the Store Manager.", checklist.Checklist[^1].Words);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    // NET-12, OBS-5: a status Core never answers is a bug, not a line.
    [Fact]
    public void For_UnknownNight_Throws()
    {
        Assert.Throws<UnreachableException>(() => ChecklistFor(EverythingWorked with { Night = (BusinessDayClosingStatus)99 }));
    }

    [Fact]
    public void For_UnknownCopyStatus_Throws()
    {
        var copy = new DriveCopy((DriveCopyStatus)99, 0, [], []);

        Assert.Throws<UnreachableException>(() => ChecklistFor(EverythingWorked with { Copy = copy }));
    }

    [Fact]
    public void For_UnknownNasCopyStatus_Throws()
    {
        var report = EverythingWorked with { NasCopy = NasCopyThat((NasCopyStatus)99), LastNasCopy = new(FridayNight, IsLate: false) };

        Assert.Throws<UnreachableException>(() => ChecklistFor(report));
    }

    // Core names every backup drive it copied to, so a copy that names none is a bug too.
    [Fact]
    public void For_CopiedToNoDrive_Throws()
    {
        var copy = new DriveCopy(DriveCopyStatus.Copied, 1, [], []);

        Assert.Throws<UnreachableException>(() => ChecklistFor(EverythingWorked with { Copy = copy }));
    }

    [Fact]
    public void For_NoReport_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => CloseOutChecklist.For(null!, Register)); // NET-1: null on purpose
    }

    [Fact]
    public void For_NoZone_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => CloseOutChecklist.For(EverythingWorked, null!)); // NET-1: null on purpose
    }

    private static Dialog ChecklistFor(CloseOutReport report) => CloseOutChecklist.For(report, Register);

    // What a copy that sent nothing answered, or null for one that threw.
    private static NasCopy? NasCopyThat(NasCopyStatus? status) => status is { } answered ? new(answered, 0, 0) : null;
}
