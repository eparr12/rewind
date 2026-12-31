using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rewind.Core.CloseOut;
using Rewind.Core.Devices;

namespace Rewind.Core.Tests.CloseOut;

public sealed class LastNasCopyTests
{
    // TempRewind's clock, in UTC: 10:15 PM on October 23, 2026 on the register, which is four hours behind.
    private static readonly DateTime Tonight = new(2026, 10, 24, 2, 15, 0, DateTimeKind.Utc);

    // The store's settings name no NAS until the Store Manager sets one up. There's nothing to say about one then, so the
    // file isn't even looked at: this one would be worth a warning.
    [Fact]
    public async Task Read_NoNasSetUp_AnswersNothingAndDoesntLook()
    {
        await using var rewind = new TempRewind();
        await PutAsync(rewind, "not a time", TestContext.Current.CancellationToken);
        var log = new ListLogger<LastNasCopy>();

        var age = CopyFor(rewind, log, new NasOptions()).Read();

        Assert.Null(age);
        Assert.Empty(log.Entries);
    }

    // A NAS that was only just set up has no copy yet, so it's late. Nothing's wrong with a file that isn't there, so
    // there's no warning, whether Close Out has made the outbox yet or not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Read_NoCopyYet_AnswersNoneAndLateWithoutAWarning(bool outboxIsThere)
    {
        await using var rewind = new TempRewind();
        if (outboxIsThere)
        {
            Directory.CreateDirectory(rewind.Paths.Outbox);
        }

        var log = new ListLogger<LastNasCopy>();

        var age = CopyFor(rewind, log).Read();

        Assert.Equal(new NasCopyAge(DoneAt: null, IsLate: true), age);
        Assert.Empty(log.Entries);
    }

    // ADR-0021: the late rule's edge. The clock moves on from the night of the copy, and 14 days to the second isn't late.
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task Read_FourteenDaysAfterTheCopy_IsLateFromTheNextSecond(int seconds, bool isLate)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        var copy = CopyFor(rewind);
        await copy.RecordAsync(ct);
        rewind.Time.Advance(TimeSpan.FromDays(14) + TimeSpan.FromSeconds(seconds));

        var age = copy.Read();

        Assert.Equal(new NasCopyAge(Tonight, isLate), age);
    }

    // ADR-0021: the rule trusts the register's clock. Set back a year since the copy, it reads earlier than the copy, and
    // the copy isn't late. A fake clock can't go backwards, so the copy is put a year ahead of it instead.
    [Fact]
    public async Task Read_ClockSetBackSinceTheCopy_IsntLate()
    {
        await using var rewind = new TempRewind();
        await PutAsync(rewind, "2027-10-24T02:15:00Z", TestContext.Current.CancellationToken);

        var age = CopyFor(rewind).Read();

        Assert.Equal(new NasCopyAge(Tonight.AddYears(1), IsLate: false), age);
    }

    // The Store Manager can put the file right by hand, and PowerShell's Set-Content ends it with a line break.
    [Fact]
    public async Task Read_LineBreakAfterTheTime_AnswersTheTimeWithoutAWarning()
    {
        await using var rewind = new TempRewind();
        await PutAsync(rewind, "2026-10-24T02:15:00Z\r\n", TestContext.Current.CancellationToken);
        var log = new ListLogger<LastNasCopy>();

        var age = CopyFor(rewind, log).Read();

        Assert.Equal(new NasCopyAge(Tonight, IsLate: false), age);
        Assert.Empty(log.Entries);
    }

    // GEN-7: the read answers no copy yet rather than throw, so the status bar never fails over it, and its one warning
    // names the file and shows how a time is written there. Nothing else counts as one: a looser read would take the last
    // three, and have to guess at the hour or the zone they leave out.
    [Theory]
    [InlineData("")]
    [InlineData("\r\n")]
    [InlineData("not a time")]
    [InlineData("2026-13-24T02:15:00Z")]
    [InlineData("2026-10-24")]
    [InlineData("2026-10-24T02:15:00")]
    [InlineData("10/24/2026 2:15:00 AM")]
    public async Task Read_FileHoldsNoTime_AnswersNoneWithOneWarning(string text)
    {
        await using var rewind = new TempRewind();
        var file = await PutAsync(rewind, text, TestContext.Current.CancellationToken);
        var log = new ListLogger<LastNasCopy>();

        var age = CopyFor(rewind, log).Read();

        Assert.Equal(new NasCopyAge(DoneAt: null, IsLate: true), age);
        Assert.Equal(
            [(LogLevel.Warning, $"{file} doesn't hold a time such as 2026-10-24T02:15:00Z, so Rewind says there's no NAS copy yet, though there may have been one", (Exception?)null)],
            log.Entries);
    }

    // GEN-7, as above, with what was thrown (OBS-4): another program has the file open and shares it with nobody. It's
    // held from the moment it's made, because once a file is closed, something else on the PC, such as a virus scan, can
    // have it open for a moment, and then the test can't hold it.
    [Fact]
    public async Task Read_FileHeldByAnotherProgram_AnswersNoneWithOneWarning()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        Directory.CreateDirectory(rewind.Paths.Outbox);
        var file = Path.Combine(rewind.Paths.Outbox, "last-nas-copy.txt");
        var log = new ListLogger<LastNasCopy>();
        NasCopyAge? age;

        await using (var held = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await held.WriteAsync("2026-10-24T02:15:00Z"u8.ToArray(), ct);
            await held.FlushAsync(ct);
            age = CopyFor(rewind, log).Read();
        }

        Assert.Equal(new NasCopyAge(DoneAt: null, IsLate: true), age);
        AssertOneNotReadWarning<IOException>(file, log);
    }

    // GEN-7, as above. A folder stands where the file goes, which is refused the way a file is that the register isn't
    // allowed to read. File.Exists says there's no such file, so a read that asked it first would warn of nothing.
    [Fact]
    public async Task Read_NotAllowedToReadIt_AnswersNoneWithOneWarning()
    {
        await using var rewind = new TempRewind();
        var inItsPlace = Path.Combine(rewind.Paths.Outbox, "last-nas-copy.txt");
        Directory.CreateDirectory(inItsPlace);
        var log = new ListLogger<LastNasCopy>();

        var age = CopyFor(rewind, log).Read();

        Assert.Equal(new NasCopyAge(DoneAt: null, IsLate: true), age);
        AssertOneNotReadWarning<UnauthorizedAccessException>(inItsPlace, log);
    }

    // As catalog.json's generatedAt is written: a copy done 17 hours and 7.5 seconds after TempRewind's movie night, at
    // 3:15 PM on the register, is at 19:15:07Z, in UTC, on a 24-hour clock and to the second. The outbox isn't there yet,
    // and the file is all it holds afterwards.
    [Fact]
    public async Task RecordAsync_CopyDone_WritesItsTimeInUtcToTheSecond()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        rewind.Time.Advance(new TimeSpan(17, 0, 7) + TimeSpan.FromMilliseconds(500));

        await CopyFor(rewind).RecordAsync(ct);

        var file = Path.Combine(rewind.Paths.Root, "outbox", "last-nas-copy.txt");
        Assert.Equal([file], Directory.EnumerateFileSystemEntries(rewind.Paths.Outbox));
        Assert.Equal("2026-10-24T19:15:07Z", await File.ReadAllTextAsync(file, ct));
    }

    // The file is the record, so Rewind still knows after a restart. The time comes back marked as UTC, which is what
    // turning it into the register's own time goes by.
    [Fact]
    public async Task RecordAsync_CopyDone_IsReadBackByANewInstance()
    {
        await using var rewind = new TempRewind();
        await CopyFor(rewind).RecordAsync(TestContext.Current.CancellationToken);
        var log = new ListLogger<LastNasCopy>();

        var age = CopyFor(rewind, log).Read();

        Assert.Equal(new NasCopyAge(Tonight, IsLate: false), age);
        Assert.Equal(DateTimeKind.Utc, age?.DoneAt?.Kind);
        Assert.Empty(log.Entries);
    }

    // Three weeks without a copy, so it's late until tonight's.
    [Fact]
    public async Task RecordAsync_OlderCopyOnRecord_ReplacesItsTime()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await PutAsync(rewind, "2026-10-03T02:15:00Z", ct);
        var copy = CopyFor(rewind);
        var before = copy.Read();

        await copy.RecordAsync(ct);

        Assert.Equal(
            (new NasCopyAge(Tonight.AddDays(-21), IsLate: true), new NasCopyAge(Tonight, IsLate: false)),
            (before, copy.Read()));
    }

    // The status bar reads the file again when it hears of a copy, so by then the copy's time is in it. Each copy is heard
    // of once: tonight's, then one a week later, each read back as it's heard of.
    [Fact]
    public async Task RecordAsync_EachCopy_IsHeardOfOnceItsTimeIsThere()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        var copy = CopyFor(rewind);
        var heard = new List<NasCopyAge?>();
        copy.Copied += () => heard.Add(copy.Read());

        await copy.RecordAsync(ct);
        rewind.Time.Advance(TimeSpan.FromDays(7));
        await copy.RecordAsync(ct);

        Assert.Equal([new(Tonight, IsLate: false), new(Tonight.AddDays(7), IsLate: false)], heard);
    }

    // The copy is on the NAS and its time is on record, so a listener that throws can't fail it: Close Out would take it
    // for a copy that didn't work. The listener after it still hears.
    [Fact]
    public async Task RecordAsync_ListenerThrows_StillRecordsAndTellsTheRest()
    {
        await using var rewind = new TempRewind();
        var copy = CopyFor(rewind);
        var heardAfter = 0;
        copy.Copied += () => throw new InvalidOperationException("A listener's bug.");
        copy.Copied += () => heardAfter++;

        await copy.RecordAsync(TestContext.Current.CancellationToken);

        Assert.Equal((new NasCopyAge(Tonight, IsLate: false), 1), (copy.Read(), heardAfter));
    }

    // OBS-3: a listener with a bug needs looking at, so it's an error, with what it threw (OBS-4).
    [Fact]
    public async Task RecordAsync_ListenerThrows_LogsAnError()
    {
        await using var rewind = new TempRewind();
        var log = new ListLogger<LastNasCopy>();
        var copy = CopyFor(rewind, log);
        var bug = new InvalidOperationException("A listener's bug.");
        copy.Copied += () => throw bug;

        await copy.RecordAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [(LogLevel.Error, "A listener threw on hearing of the new NAS copy; its time is recorded all the same", (Exception?)bug)],
            log.Entries);
    }

    // A folder stands where the new file is written before it takes its name, so the write fails. The caller hears of it
    // and logs it (OBS-4), so nothing is logged here. The copy before is still the last on record, and there's no news.
    [Fact]
    public async Task RecordAsync_CantBeWritten_ThrowsAndKeepsTheOlderTime()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        var file = await PutAsync(rewind, "2026-10-17T02:15:00Z", ct);
        Directory.CreateDirectory(file + ".partial");
        var log = new ListLogger<LastNasCopy>();
        var copy = CopyFor(rewind, log);
        var heard = 0;
        copy.Copied += () => heard++;

        var failure = await Record.ExceptionAsync(() => copy.RecordAsync(ct));

        Assert.True(failure is IOException or UnauthorizedAccessException, $"Expected the write to fail, but got {failure}");
        Assert.Equal((new NasCopyAge(Tonight.AddDays(-7), IsLate: false), 0), (copy.Read(), heard));
        Assert.Empty(log.Entries);
    }

    // NET-7: a cancel before the time is in the file throws, and leaves the copy before as the last on record.
    [Fact]
    public async Task RecordAsync_Cancelled_ThrowsAndKeepsTheOlderTime()
    {
        await using var rewind = new TempRewind();
        await PutAsync(rewind, "2026-10-17T02:15:00Z", TestContext.Current.CancellationToken);
        var copy = CopyFor(rewind);
        var heard = 0;
        copy.Copied += () => heard++;
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy.RecordAsync(cancelled.Token));

        Assert.Equal((new NasCopyAge(Tonight.AddDays(-7), IsLate: false), 0), (copy.Read(), heard));
    }

    // Over this test's outbox and the fake clock, with a NAS set up unless a test says otherwise. Its address is one that
    // no machine has, and nothing here connects to it.
    private static LastNasCopy CopyFor(TempRewind rewind, ILogger<LastNasCopy>? logger = null, NasOptions? nas = null) =>
        new(
            Options.Create(nas ?? new NasOptions { Host = "192.0.2.10" }),
            Options.Create(rewind.Paths),
            rewind.Time,
            logger ?? NullLogger<LastNasCopy>.Instance);

    // The file as it stands in the outbox, written straight there as a stand-in.
    private static async Task<string> PutAsync(TempRewind rewind, string text, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(rewind.Paths.Outbox);
        var file = Path.Combine(rewind.Paths.Outbox, "last-nas-copy.txt");
        await File.WriteAllTextAsync(file, text, cancellationToken);
        return file;
    }

    private static void AssertOneNotReadWarning<TException>(string file, ListLogger<LastNasCopy> log)
        where TException : Exception
    {
        var warning = Assert.Single(log.Entries);
        Assert.Equal(
            (LogLevel.Warning, $"Couldn't read {file}, such as when another program has it open, so Rewind says there's no NAS copy yet, though there may have been one"),
            (warning.Level, warning.Message));
        Assert.IsAssignableFrom<TException>(warning.Exception);
    }
}
