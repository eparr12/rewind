using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Rewind.Core.Catalog;
using Rewind.Core.CloseOut;
using Rewind.Core.Metadata;

namespace Rewind.Core.Tests.Metadata;

// Each test starts Rewind.Core as Program.cs does, the database first and then intake, so the host, the database and
// every Close Out are real (TEST-3). Only the clock, the PC's drives and TMDB are fake (TEST-4, TEST-5). The database
// holds one movie, whose details are half a year old. TMDB has nothing for it unless a test says otherwise, so it stays
// due, and each run asks TMDB once and leaves one line in the log.
public sealed class TmdbRefreshScheduleTests : IAsyncLifetime
{
    // A schedule that never runs, or never stops, would hang the test instead of failing it. This is real time, and
    // plenty, since the first test here to run also waits for EF Core and the HTTP client to warm up.
    private const int TimeoutMilliseconds = 30_000;

    private const string RefreshedNone = "The TMDB refresh ended: movies due 1, refreshed 0";
    private const string RefreshedIt = "The TMDB refresh ended: movies due 1, refreshed 1";
    private const string Failed = "The TMDB refresh failed, so the movies it didn't refresh are still due; it runs again after the next Close Out, or once Rewind next starts";

    // Real time, not fake: how long a test waits for a Close Out that should be done by then.
    private static readonly TimeSpan NoHang = TimeSpan.FromSeconds(10);

    private readonly TempRewind _rewind = new();
    private readonly FakeTmdb _tmdb = new();
    private readonly ListLoggerProvider _log = new();

    // The database, as an earlier night left it.
    public async ValueTask InitializeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await _rewind.StartAsync(ct);
        await _rewind.Time.NextTimerAsync(ct); // the migration's time limit, so the next timer is the schedule's
        await using var db = _rewind.OpenDb();
        db.Movies.Add(new Movie
        {
            TmdbId = TmdbJson.HalloweenId,
            Title = "Haloween",
            TmdbFetchedAt = new DateTime(2026, 4, 24, 2, 15, 0, DateTimeKind.Utc),
        });
        await db.SaveChangesAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _rewind.DisposeAsync();
        _tmdb.Dispose();
    }

    // Build Plan 4.5, the whole of it: nobody asks for a refresh, and a minute after Rewind starts the movie has TMDB's
    // details as they are now.
    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task StartAsync_StaleMovie_HasItsNewDetailsAMinuteLater()
    {
        var ct = TestContext.Current.CancellationToken;
        _tmdb.AnswerJson(FakeTmdb.MovieFor(TmdbJson.HalloweenId), TmdbJson.Movie(posterPath: null));
        await StartRewindAsync();

        await PassTheMinuteAsync();
        await _log.WaitForAsync(RefreshedIt, ct);

        await using var db = _rewind.OpenDb();
        var halloween = await db.Movies.AsNoTracking().SingleAsync(ct);
        Assert.Equal(
            ("Halloween", 1978, 91, _rewind.Time.GetUtcNow().UtcDateTime),
            (halloween.Title, halloween.Year, halloween.RuntimeMinutes, halloween.TmdbFetchedAt));
    }

    // By then the network is up, and the host has long started, so the run slows no start.
    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task StartAsync_HostStarted_RunsOnceTheMinuteIsUpAndNotBefore()
    {
        var ct = TestContext.Current.CancellationToken;
        await StartRewindAsync();
        var wait = await _rewind.Time.NextTimerAsync(ct);

        _rewind.Time.Advance(wait - TimeSpan.FromMilliseconds(1));
        var askedBefore = _tmdb.Requests.Count;
        _rewind.Time.Advance(TimeSpan.FromMilliseconds(1));
        await _log.WaitForAsync(RefreshedNone, ct);

        Assert.Equal((TimeSpan.FromMinutes(1), 0, 1), (wait, askedBefore, _tmdb.Requests.Count));
    }

    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task CloseOut_BetweenRuns_GetsARunEachTime()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = await StartAndRunOnceAsync();

        await CloseOutAsync(host);
        await _log.WaitForAsync(RefreshedNone, ct);
        await CloseOutAsync(host);
        await _log.WaitForAsync(RefreshedNone, ct);

        Assert.Equal(3, _tmdb.Requests.Count);
    }

    // One run at a time: none begins while the first is still waiting for TMDB. Whatever waits on an answer that's held
    // back runs as the test gives it, so once the second run has its answer, a third would have begun.
    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task CloseOut_TwiceDuringARun_GetsOneMoreRunForBoth()
    {
        var ct = TestContext.Current.CancellationToken;
        var runs = 0;
        var host = await StartRewindAsync(provider => () =>
        {
            runs++;
            return provider.GetRequiredService<TmdbRefresh>();
        });
        var first = HoldTmdbsAnswer();
        await PassTheMinuteAsync();
        await _tmdb.NextRequestAsync(ct);

        await CloseOutAsync(host);
        await CloseOutAsync(host);
        var runsMeanwhile = runs;
        var second = HoldTmdbsAnswer();
        first.SetResult(Nothing());
        await _tmdb.NextRequestAsync(ct);
        second.SetResult(Nothing());

        Assert.Equal((1, 2), (runsMeanwhile, runs));
    }

    // The first run comes after it, so it's that Close Out's run too.
    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task CloseOut_InTheFirstMinute_GetsNoRunButTheFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = await StartRewindAsync();
        var answer = HoldTmdbsAnswer();
        var minute = await _rewind.Time.NextTimerAsync(ct);
        await CloseOutAsync(host);

        _rewind.Time.Advance(minute);
        await _tmdb.NextRequestAsync(ct);
        answer.SetResult(Nothing()); // a second run would have asked by the time this returns, as above

        Assert.Single(_tmdb.Requests);
    }

    // ADR-0013, ADR-0018: the refresh is no step of Close Out. TMDB hasn't answered the first run yet, and never does.
    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task CloseOut_RunWaitingForTmdb_ReportsAllTheSame()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = await StartRewindAsync();
        HoldTmdbsAnswer();
        await PassTheMinuteAsync();
        await _tmdb.NextRequestAsync(ct);

        var report = await CloseOutAsync(host);

        Assert.NotNull(report.Backup);
        Assert.DoesNotContain(_log.Entries, entry => entry.Message == RefreshedNone);
    }

    // Close Out can be on the screen's own thread, so no part of its run may be. Here the run holds on to whichever
    // thread it asks TMDB from.
    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task CloseOut_BetweenRuns_LeavesItsRunToAnotherThread()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = await StartAndRunOnceAsync();
        using var letGo = new ManualResetEventSlim();
        _tmdb.AnswerLater(FakeTmdb.MovieFor(TmdbJson.HalloweenId), () =>
        {
            letGo.Wait(ct);
            return Task.FromResult(Nothing());
        });

        var report = await Task.Run(() => CloseOutAsync(host), ct).WaitAsync(NoHang, ct);
        letGo.Set();
        await _log.WaitForAsync(RefreshedNone, ct);

        Assert.NotNull(report.Backup);
    }

    // Each run's TmdbClient is new with it, so that the HTTP client factory can renew the connection between two runs.
    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task CloseOut_BetweenRuns_GetsARefreshOfItsOwn()
    {
        var ct = TestContext.Current.CancellationToken;
        var refreshes = new List<TmdbRefresh>();
        var host = await StartAndRunOnceAsync(provider => () =>
        {
            refreshes.Add(provider.GetRequiredService<TmdbRefresh>());
            return refreshes[^1];
        });

        await CloseOutAsync(host);
        await _log.WaitForAsync(RefreshedNone, ct);

        Assert.Equal(2, refreshes.Distinct().Count());
    }

    // GEN-7: what got out of the service would stop the host, and Rewind with it. The database can't be read for the
    // first run, and can for the next, which finds the movie still due.
    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task StartAsync_RunFails_LogsOneErrorAndRewindGoesOn()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = await StartRewindAsync();
        await RunSqlAsync("ALTER TABLE Movies RENAME TO Lost");
        await PassTheMinuteAsync();
        await _log.WaitForAsync(Failed, ct);
        await RunSqlAsync("ALTER TABLE Lost RENAME TO Movies");

        await CloseOutAsync(host);
        await _log.WaitForAsync(RefreshedNone, ct);

        var error = Assert.Single(RewindsErrors());
        Assert.Equal((typeof(TmdbRefreshSchedule).FullName, Failed), (error.Category, error.Message));
        Assert.IsType<SqliteException>(error.Exception); // OBS-4
        Assert.False(host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
    }

    // Only Shut Down's own cancel ends the schedule: one that nobody asked for is a failure like any other.
    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task StartAsync_RunCancelledByNobody_LogsItAndGoesOn()
    {
        var ct = TestContext.Current.CancellationToken;
        var runs = 0;
        var host = await StartRewindAsync(provider => () =>
            ++runs == 1 ? throw new OperationCanceledException() : provider.GetRequiredService<TmdbRefresh>());
        await PassTheMinuteAsync();
        await _log.WaitForAsync(Failed, ct);

        await CloseOutAsync(host);
        await _log.WaitForAsync(RefreshedNone, ct);

        Assert.Single(RewindsErrors());
    }

    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task StopAsync_DuringTheFirstMinute_Ends()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = await StartRewindAsync();
        await _rewind.Time.NextTimerAsync(ct);

        await host.StopAsync(ct);

        AssertEnded(host);
        Assert.Empty(_tmdb.Requests);
    }

    // Shut Down doesn't wait for TMDB's answer, which never comes here. A run that went on without it, or that took Shut
    // Down for a failure, would have said so in the log.
    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task StopAsync_RunWaitingForTmdb_EndsAtOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = await StartRewindAsync();
        HoldTmdbsAnswer();
        await PassTheMinuteAsync();
        await _tmdb.NextRequestAsync(ct);

        await host.StopAsync(ct);

        AssertEnded(host);
        Assert.DoesNotContain(_log.Entries, entry => entry.Category.StartsWith("Rewind.Core.Metadata.", StringComparison.Ordinal));
    }

    [Fact(Timeout = TimeoutMilliseconds)]
    public async Task StopAsync_BetweenRuns_Ends()
    {
        var host = await StartAndRunOnceAsync();

        await host.StopAsync(TestContext.Current.CancellationToken);

        AssertEnded(host);
    }

    // As Program.cs starts it, on the database an earlier night left, with the test's log and TMDB. A test about the
    // refreshes themselves hands in its own way to make one.
    private Task<IHost> StartRewindAsync(Func<IServiceProvider, Func<TmdbRefresh>>? refreshes = null) =>
        _rewind.StartAsync(
            builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [$"{TmdbOptions.SectionName}:AccessToken"] = "eyJ.test-token.signature",
                });
                builder.Logging.AddProvider(_log);
                builder.Services.AddRewindIntake(builder.Configuration);
                builder.Services.AddHttpClient<TmdbClient>().ConfigurePrimaryHttpMessageHandler(() => _tmdb);
                if (refreshes is not null)
                {
                    builder.Services.AddSingleton(refreshes);
                }
            },
            TestContext.Current.CancellationToken);

    // Rewind a minute and a bit after it starts, with its first run behind it.
    private async Task<IHost> StartAndRunOnceAsync(Func<IServiceProvider, Func<TmdbRefresh>>? refreshes = null)
    {
        var host = await StartRewindAsync(refreshes);
        await PassTheMinuteAsync();
        await _log.WaitForAsync(RefreshedNone, TestContext.Current.CancellationToken);
        return host;
    }

    private async Task PassTheMinuteAsync() =>
        _rewind.Time.Advance(await _rewind.Time.NextTimerAsync(TestContext.Current.CancellationToken));

    // The Close Out Register button's own call.
    private static Task<CloseOutReport> CloseOutAsync(IHost host) =>
        host.Services.GetRequiredService<ICloseOutRegister>().RunAsync(TestContext.Current.CancellationToken);

    private TaskCompletionSource<HttpResponseMessage> HoldTmdbsAnswer() => _tmdb.HoldAnswer(FakeTmdb.MovieFor(TmdbJson.HalloweenId));

    private static HttpResponseMessage Nothing() => new(HttpStatusCode.NotFound);

    private async Task RunSqlAsync(string sql)
    {
        await using var db = _rewind.OpenDb();
        await db.Database.ExecuteSqlRawAsync(sql, TestContext.Current.CancellationToken);
    }

    // Not EF Core's, which logs what a database refuses it as well.
    private IEnumerable<(string Category, LogLevel Level, string Message, Exception? Exception)> RewindsErrors() =>
        _log.Entries.Where(entry => entry.Level >= LogLevel.Error && entry.Category.StartsWith("Rewind.", StringComparison.Ordinal));

    // Neither failed nor cancelled. .NET takes a service that's cancelled for a failed one when Rewind closes without
    // Shut Down, as when Windows does, and says so in the log.
    private static void AssertEnded(IHost host)
    {
        var schedule = Assert.Single(host.Services.GetServices<IHostedService>().OfType<TmdbRefreshSchedule>());
        Assert.Equal(TaskStatus.RanToCompletion, schedule.ExecuteTask?.Status);
    }
}
