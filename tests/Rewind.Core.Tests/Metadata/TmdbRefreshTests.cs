using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rewind.Core.Catalog;
using Rewind.Core.Checkout;
using Rewind.Core.Concessions;
using Rewind.Core.Data;
using Rewind.Core.Intake;
using Rewind.Core.Metadata;
using Rewind.Core.Returns;
using Rewind.Core.Shelves;
using Rewind.Core.StoreManager;

namespace Rewind.Core.Tests.Metadata;

// Each test gets its own Rewind folder and clock (TEST-7), over real SQLite and real poster files (TEST-3), and a fake
// TMDB (TEST-5). The clock starts at 2:15 AM on October 24, 2026, in UTC.
public sealed class TmdbRefreshTests : IAsyncLifetime
{
    private const int HalloweenId = TmdbJson.HalloweenId;
    private const int ScreamId = 4232;
    private const string DadsCard = "MEM-001";
    private const string Label = "RV-00001";

    // More of TMDB's genres, beside TmdbJson's Horror and Thriller.
    private const int ComedyId = 35;
    private const int CrimeId = 80;
    private const int MysteryId = 9648;

    // DATA-9: the tables that hold TMDB's data, the only ones a refresh may write to.
    private static readonly string[] TmdbsTables = ["Genres", "MovieCast", "MovieGenres", "Movies"];

    private static readonly DateTime HalfAYearAgo = new(2026, 4, 24, 2, 15, 0, DateTimeKind.Utc);
    private static readonly DateTime AMonthAgo = new(2026, 9, 24, 2, 15, 0, DateTimeKind.Utc);

    // Made-up JPEGs, one for each size, as an earlier fetch saved them and as TMDB has them now.
    private static readonly byte[] OldPoster = [0xFF, 0xD8, 0xFF, 0xE0, 0x03, 0x42];
    private static readonly byte[] OldThumb = [0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x54];
    private static readonly byte[] NewPoster = [0xFF, 0xD8, 0xFF, 0xE0, 0x13, 0x42];
    private static readonly byte[] NewThumb = [0xFF, 0xD8, 0xFF, 0xE0, 0x11, 0x54];

    // Real time, not fake: a run that never ends fails its test after this, instead of hanging it.
    private static readonly TimeSpan NeverEnds = TimeSpan.FromSeconds(10);

    private readonly TempRewind _rewind = new();
    private readonly FakeTmdb _tmdb = new();
    private readonly TmdbOptions _options = new() { AccessToken = "eyJ.test-token.signature" };
    private readonly ListLogger<TmdbRefresh> _log = new();
    private readonly HttpClient _http;

    // One for the whole test: it sets up its HttpClient, which can't change once it has sent a request.
    private readonly TmdbClient _client;

    public TmdbRefreshTests()
    {
        _http = new HttpClient(_tmdb);
        _client = new TmdbClient(_http, Options.Create(_options), NullLogger<TmdbClient>.Instance);
    }

    public async ValueTask InitializeAsync() => await _rewind.StartAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _rewind.DisposeAsync();
    }

    // Build Plan 4.5's Done when: a refresh changes nothing the family entered, the shelves included (ADR-0015). Every
    // table has rows, written by the services that write them on a movie night, and afterwards every one but TMDB's four
    // reads the same, row for row. The tables come from EF Core's model, so one added later fails this until it has a
    // row here. The movie entered by hand is in one of the four, so its row is compared by itself.
    [Fact]
    public async Task RunAsync_RowsInEveryTable_ChangesOnlyTmdbsFour()
    {
        var ct = TestContext.Current.CancellationToken;
        var halloweenId = await FillEveryTableAsync(ct);
        var before = await EveryTableAsync(ct);
        Assert.Empty(before.Where(table => table.Value.Count == 0).Select(table => table.Key));
        _rewind.Time.Advance(TimeSpan.FromDays(180));
        _tmdb.AnswerJson(FakeTmdb.MovieFor(HalloweenId), TmdbJson.Movie(
            title: "Halloween: Restored",
            releaseDate: "1979-01-01",
            runtime: 101,
            overview: "Another story.",
            cast: [("Nick Castle", 0)],
            crew: [("Debra Hill", "Director")],
            releases: [("US", "PG-13")],
            genres: [(TmdbJson.HorrorId, "Terror"), (CrimeId, "Crime")]));

        var report = await Refresh().RunAsync(ct);

        var after = await EveryTableAsync(ct);
        Assert.Equal(new TmdbRefreshReport(1, 1), report);
        Assert.Equal(TmdbsTables, before.Keys.Where(table => !before[table].SequenceEqual(after[table])));
        Assert.Equal(before["Movies"].Where(IsTheHomeMovie), after["Movies"].Where(IsTheHomeMovie));
        await using var db = _rewind.OpenDb();
        var refreshed = await db.Movies.AsNoTracking().SingleAsync(m => m.Id == halloweenId, ct);
        Assert.Equal((HalloweenId, "Halloween: Restored"), (refreshed.TmdbId, refreshed.Title));

        static bool IsTheHomeMovie(string row) => row.Contains("Title=Camping Trip", StringComparison.Ordinal);
    }

    // Due once it's more than five months since TMDB answered, by the calendar. Five months from September 30 is
    // February 28, though SQLite's own months would make it March 2. Five months from February 28 is July 28, though
    // counting back from July 29 would reach February 28 again.
    [Theory]
    [InlineData("2026-05-23T02:15:00Z", "2026-10-24T02:15:00Z", true)] // a day past
    [InlineData("2026-05-24T02:14:59Z", "2026-10-24T02:15:00Z", true)] // a second past
    [InlineData("2026-05-24T02:15:00Z", "2026-10-24T02:15:00Z", false)] // five months to the second
    [InlineData("2026-05-25T02:15:00Z", "2026-10-24T02:15:00Z", false)] // a day short
    [InlineData("2026-09-30T22:00:00Z", "2027-02-28T21:59:00Z", false)]
    [InlineData("2026-09-30T22:00:00Z", "2027-02-28T22:01:00Z", true)]
    [InlineData("2026-09-30T22:00:00Z", "2027-03-01T22:00:00Z", true)]
    [InlineData("2027-02-28T22:00:00Z", "2027-07-28T21:59:00Z", false)]
    [InlineData("2027-02-28T22:00:00Z", "2027-07-29T21:00:00Z", true)]
    public async Task RunAsync_DetailsAboutFiveMonthsOld_AreDueOncePast(string fetchedAt, string now, bool isDue)
    {
        await AddHalloweenAsync(DateTimeOffset.Parse(fetchedAt, CultureInfo.InvariantCulture).UtcDateTime);
        AnswerHalloween();
        _rewind.Time.SetUtcNow(DateTimeOffset.Parse(now, CultureInfo.InvariantCulture));

        var report = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(isDue ? new TmdbRefreshReport(1, 1) : new TmdbRefreshReport(0, 0), report);
    }

    // TMDB's limit is on what Rewind keeps, and a retired case's movie is kept (DATA-4).
    [Fact]
    public async Task RunAsync_MovieInARetiredCaseOnly_IsRefreshed()
    {
        var ct = TestContext.Current.CancellationToken;
        await AddHalloweenAsync(HalfAYearAgo);
        await using (var db = _rewind.OpenDb())
        {
            var halloween = await db.Movies.SingleAsync(ct);
            db.Cases.Add(new Case { StoreLabel = Label, Status = CaseStatus.Retired, Movies = { halloween } });
            await db.SaveChangesAsync(ct);
        }

        AnswerHalloween();

        var report = await Refresh().RunAsync(ct);

        Assert.Equal(new TmdbRefreshReport(1, 1), report);
    }

    // It has no TMDB ID to ask by, and no fetch time either, which is what makes a movie from TMDB due.
    [Fact]
    public async Task RunAsync_MovieEnteredByHand_IsNeverDue()
    {
        await AddAsync(new Movie { Title = "Camping Trip", Year = 1999 });

        var report = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TmdbRefreshReport(0, 0), report);
        Assert.Empty(_tmdb.Requests);
    }

    // Such as after a restore on a new PC, since backups have no posters. The details come again too, so that everything
    // TMDB sent for the movie is one age.
    [Theory]
    [InlineData(PosterSize.Register)]
    [InlineData(PosterSize.Thumb)]
    public async Task RunAsync_FreshMovieMissingAPosterFile_FetchesAllOfItAgain(PosterSize missing)
    {
        await AddHalloweenAsync(AMonthAgo);
        File.Delete(PosterPath(missing));
        AnswerHalloween();

        var report = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        var after = await HalloweenAsync();
        Assert.Equal(new TmdbRefreshReport(1, 1), report);
        Assert.Equal((Hex(NewPoster), Hex(NewThumb)), (after.Poster, after.Thumb));
        Assert.Equal(("Halloween", Now), (after.Title, after.FetchedAt));
    }

    // TMDB had no poster for it when it was fetched, so none is missing.
    [Fact]
    public async Task RunAsync_FreshMovieWithNoPoster_IsNotDue()
    {
        await AddAsync(new Movie { TmdbId = HalloweenId, Title = "Halloween", TmdbFetchedAt = AMonthAgo });

        var report = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TmdbRefreshReport(0, 0), report);
    }

    // Nothing writes one today. Nobody could say how old its details are.
    [Fact]
    public async Task RunAsync_TmdbMovieWithNoFetchTime_IsRefreshed()
    {
        await AddHalloweenAsync(fetchedAt: null);
        AnswerHalloween();

        var report = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TmdbRefreshReport(1, 1), report);
        Assert.Equal(Now, (await HalloweenAsync()).FetchedAt);
    }

    // OBS-3: most runs find nothing due, and the log needn't say so after every start and every Close Out.
    [Fact]
    public async Task RunAsync_NothingDue_AsksNothingAndLogsNothing()
    {
        await AddHalloweenAsync(AMonthAgo);

        var report = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TmdbRefreshReport(0, 0), report);
        Assert.Empty(_tmdb.Requests);
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public async Task RunAsync_DueMovie_TakesEachDetail()
    {
        await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();

        await Refresh().RunAsync(TestContext.Current.CancellationToken);

        var after = await HalloweenAsync();
        Assert.Equal(
            ("Halloween", 1978, 91, "R", "John Carpenter", "A masked killer comes home to Haddonfield on Halloween night."),
            (after.Title, after.Year, after.RuntimeMinutes, after.Rating, after.Director, after.Overview));
    }

    // The new cast takes the old one's places in the billing, and another movie's cast stays.
    [Fact]
    public async Task RunAsync_DueMovie_ReplacesItsCast()
    {
        var ct = TestContext.Current.CancellationToken;
        await AddHalloweenAsync(HalfAYearAgo);
        await AddAsync(new Movie
        {
            TmdbId = ScreamId,
            Title = "Scream",
            TmdbFetchedAt = AMonthAgo,
            Cast = { new CastMember { Name = "Neve Campbell", BillingOrder = 0 } },
        });
        AnswerHalloween();

        await Refresh().RunAsync(ct);

        Assert.Equal(
            "0 Donald Pleasence, 1 Jamie Lee Curtis, 2 Nancy Kyes, 3 P. J. Soles, 4 Charles Cyphers",
            (await HalloweenAsync()).Cast);
        await using var db = _rewind.OpenDb();
        Assert.Equal(
            ["Neve Campbell"],
            await db.Movies.Where(m => m.TmdbId == ScreamId).SelectMany(m => m.Cast).Select(c => c.Name).ToListAsync(ct));
    }

    // Halloween was Horror, Comedy and Suspense, and Scream is Suspense and Mystery. TMDB now has Halloween as Horror
    // still, Suspense by its new name, Mystery, which we have, and Crime, which we don't. Scream's Suspense goes by the
    // new name too, and no genre is there twice.
    [Fact]
    public async Task RunAsync_GenresGoneNewKnownAndRenamed_TakesTmdbsGenres()
    {
        var ct = TestContext.Current.CancellationToken;
        var suspense = new Genre { TmdbId = TmdbJson.ThrillerId, Name = "Suspense" };
        var halloween = OldHalloween(HalfAYearAgo);
        halloween.Genres.Add(suspense);
        var scream = new Movie
        {
            TmdbId = ScreamId,
            Title = "Scream",
            TmdbFetchedAt = AMonthAgo,
            Genres = { suspense, new Genre { TmdbId = MysteryId, Name = "Mystery" } },
        };
        await AddAsync(halloween, scream);
        AnswerHalloween(TmdbJson.Movie(genres:
        [
            (TmdbJson.HorrorId, "Horror"),
            (TmdbJson.ThrillerId, "Thriller"),
            (MysteryId, "Mystery"),
            (CrimeId, "Crime"),
        ]));

        await Refresh().RunAsync(ct);

        Assert.Equal("Crime, Horror, Mystery, Thriller", (await HalloweenAsync()).Genres);
        await using var db = _rewind.OpenDb();
        Assert.Equal(
            ["Mystery", "Thriller"],
            await db.Movies.Where(m => m.TmdbId == ScreamId).SelectMany(m => m.Genres).Select(g => g.Name).Order().ToListAsync(ct));
        Assert.Equal(
            ["Comedy", "Crime", "Horror", "Mystery", "Thriller"],
            await db.Genres.Select(g => g.Name).Order().ToListAsync(ct));
    }

    [Fact]
    public async Task RunAsync_DueMovie_ReplacesBothPosters()
    {
        await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();

        await Refresh().RunAsync(TestContext.Current.CancellationToken);

        var after = await HalloweenAsync();
        Assert.Equal((Hex(NewPoster), Hex(NewThumb)), (after.Poster, after.Thumb));
    }

    [Fact]
    public async Task RunAsync_PosterNewAtTmdb_SavesItAndNamesIt()
    {
        await AddAsync(new Movie { TmdbId = HalloweenId, Title = "Halloween", TmdbFetchedAt = HalfAYearAgo });
        AnswerHalloween();

        await Refresh().RunAsync(TestContext.Current.CancellationToken);

        var after = await HalloweenAsync();
        Assert.Equal(("948.jpg", Hex(NewPoster), Hex(NewThumb)), (after.PosterFile, after.Poster, after.Thumb));
    }

    // NET-8, DATA-8: TMDB's months count from its answer, which here comes three seconds after the run asks, and a
    // minute before the posters are in.
    [Fact]
    public async Task RunAsync_SlowTmdb_KeepsWhenItAnswered()
    {
        await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();
        var asked = Now;
        _tmdb.AnswerLater(FakeTmdb.MovieFor(HalloweenId), () =>
        {
            _rewind.Time.Advance(TimeSpan.FromSeconds(3));
            return Task.FromResult(Json(TmdbJson.Movie()));
        });
        _tmdb.AnswerLater(FakeTmdb.PosterFor("w154", TmdbJson.HalloweenPoster), () =>
        {
            _rewind.Time.Advance(TimeSpan.FromMinutes(1));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(NewThumb) });
        });

        await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(asked.AddSeconds(3), (await HalloweenAsync()).FetchedAt);
    }

    // GEN-8: intake and the refresh fill a movie in with the same code, so it comes out the same from both. A second
    // register, new today, has intake save Halloween from the answer that refreshes it here.
    [Fact]
    public async Task RunAsync_DueMovie_ComesOutAsIntakeSavesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var newRegister = new TempRewind();
        await newRegister.StartAsync(ct);
        await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();
        await ShelveAsync(Intake(newRegister), Label, null, ct);

        await Refresh().RunAsync(ct);

        Assert.Equal(await HalloweenAsync(newRegister), await HalloweenAsync());
    }

    // TMDB is a wiki, and this may be one of its bad days. What the answer lacks, the movie keeps.
    [Fact]
    public async Task RunAsync_AnswerWithOnlyATitle_KeepsTheRest()
    {
        var before = await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween(TmdbJson.Movie(releaseDate: "", runtime: 0, overview: "", posterPath: null, cast: [], crew: [], releases: [], genres: []));

        var report = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TmdbRefreshReport(1, 1), report);
        Assert.Equal(before with { Title = "Halloween", FetchedAt = Now }, await HalloweenAsync());
    }

    // With PosterFile still naming a poster that nobody has, every run would find its file missing.
    [Theory]
    [InlineData(PosterSize.Register)]
    [InlineData(PosterSize.Thumb)]
    public async Task RunAsync_PosterMissingHereAndGoneFromTmdb_IsNotDueAgain(PosterSize missing)
    {
        var ct = TestContext.Current.CancellationToken;
        await AddHalloweenAsync(AMonthAgo);
        File.Delete(PosterPath(missing));
        AnswerHalloween(TmdbJson.Movie(posterPath: null));
        var refresh = Refresh();

        var first = await refresh.RunAsync(ct);
        var second = await refresh.RunAsync(ct);

        Assert.Equal((new TmdbRefreshReport(1, 1), new TmdbRefreshReport(0, 0)), (first, second));
        Assert.Null((await HalloweenAsync()).PosterFile);
    }

    // A movie's page at TMDB can be merged into another's or deleted, and the DVD is still on the shelf. The run goes on
    // to the next movie, and the next run asks for this one again.
    [Fact]
    public async Task RunAsync_MovieGoneFromTmdb_KeepsItAndGoesOn()
    {
        var ct = TestContext.Current.CancellationToken;
        var before = await AddHalloweenAsync(HalfAYearAgo);
        await AddDueAsync(1);
        AnswerMovies(1);
        var refresh = Refresh();

        var first = await refresh.RunAsync(ct);
        var second = await refresh.RunAsync(ct);

        Assert.Equal((new TmdbRefreshReport(2, 1), new TmdbRefreshReport(1, 0)), (first, second));
        Assert.Equal(before, await HalloweenAsync());
        Assert.Equal(HalloweenId, AskedFor()[^1]);
    }

    // Whole or not at all: both sizes download before either is saved, so even the size that came is left out.
    [Theory]
    [InlineData("w342")]
    [InlineData("w154")]
    public async Task RunAsync_OnePosterSizeWontDownload_ChangesNothing(string width)
    {
        var ct = TestContext.Current.CancellationToken;
        var before = await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();
        _tmdb.AnswerStatus(FakeTmdb.PosterFor(width, TmdbJson.HalloweenPoster), HttpStatusCode.ServiceUnavailable);
        var refresh = Refresh();

        var report = await refresh.RunAsync(ct);

        Assert.Equal(new TmdbRefreshReport(1, 0), report);
        Assert.Equal(before, await HalloweenAsync());
        AnswerHalloween();
        Assert.Equal(new TmdbRefreshReport(1, 1), await refresh.RunAsync(ct));
    }

    // The posters go first and the database last, so the row still says the movie is due. The other size may be in.
    [Theory]
    [InlineData(PosterSize.Register)]
    [InlineData(PosterSize.Thumb)]
    public async Task RunAsync_OnePosterSizeCantBeSaved_LeavesTheDatabaseAsItWas(PosterSize stuck)
    {
        var ct = TestContext.Current.CancellationToken;
        var before = await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();
        var inTheWay = BlockSaving(stuck);
        var refresh = Refresh();

        var report = await refresh.RunAsync(ct);

        Assert.Equal(new TmdbRefreshReport(1, 0), report);
        Assert.Equal(before, await HalloweenAsync() with { Poster = before.Poster, Thumb = before.Thumb });
        inTheWay.Delete();
        Assert.Equal(new TmdbRefreshReport(1, 1), await refresh.RunAsync(ct));
    }

    // With fresh details, the missing file is all that makes the movie due. If it were saved although the other size
    // couldn't be, nothing would bring the movie back.
    [Theory]
    [InlineData(PosterSize.Register, PosterSize.Thumb)]
    [InlineData(PosterSize.Thumb, PosterSize.Register)]
    public async Task RunAsync_OneSizeMissingAndTheOtherCantBeSaved_StaysDue(PosterSize missing, PosterSize stuck)
    {
        var ct = TestContext.Current.CancellationToken;
        await AddHalloweenAsync(AMonthAgo);
        File.Delete(PosterPath(missing));
        AnswerHalloween();
        var inTheWay = BlockSaving(stuck);
        var refresh = Refresh();

        var stopped = await refresh.RunAsync(ct);
        inTheWay.Delete();
        var next = await refresh.RunAsync(ct);

        Assert.Equal((new TmdbRefreshReport(1, 0), new TmdbRefreshReport(1, 1)), (stopped, next));
    }

    // Rewind closes just as the movie is being saved.
    [Fact]
    public async Task RunAsync_CancelledAsItSaves_ThrowsAndLeavesTheDatabaseAsItWas()
    {
        var ct = TestContext.Current.CancellationToken;
        var before = await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var closesFirst = _rewind.ContextsWith(new BeforeEachSave(_ => closing.CancelAsync()));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Refresh(dbFactory: closesFirst).RunAsync(closing.Token));

        Assert.Equal(before, await HalloweenAsync() with { Poster = before.Poster, Thumb = before.Thumb });
        Assert.Equal(new TmdbRefreshReport(1, 1), await Refresh().RunAsync(ct));
    }

    // NET-7: Rewind closes while TMDB is still answering, and the connection drops. That's a cancel, not a movie or a
    // poster TMDB couldn't give, so the run throws instead of going on.
    [Theory]
    [InlineData("details")]
    [InlineData("poster")]
    public async Task RunAsync_CancelledAsTmdbAnswers_ThrowsAndChangesNothing(string answer)
    {
        var before = await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();
        using var closing = new CancellationTokenSource();
        var path = answer == "details" ? FakeTmdb.MovieFor(HalloweenId) : FakeTmdb.PosterFor("w154", TmdbJson.HalloweenPoster);
        _tmdb.AnswerLater(path, async () =>
        {
            await closing.CancelAsync();
            throw new HttpRequestException("The connection was closed.");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Refresh().RunAsync(closing.Token));

        Assert.Equal(before, await HalloweenAsync());
        Assert.Empty(_log.Entries);
    }

    // One at a time, a second apart, and no wait after the last.
    [Fact]
    public async Task RunAsync_TwoMoviesDue_WaitsASecondBetweenThem()
    {
        var ct = TestContext.Current.CancellationToken;
        await AddDueAsync(1, 2);
        AnswerMovies(1, 2);
        var time = RunsOwnClock();

        var run = Refresh(time).RunAsync(ct);
        var pause = await time.NextTimerAsync(ct);
        var askedBefore = AskedFor().Count;
        time.Advance(pause);
        var report = await run.WaitAsync(NeverEnds, ct);

        Assert.Equal((TimeSpan.FromSeconds(1), 1), (pause, askedBefore));
        Assert.Equal(new TmdbRefreshReport(2, 2), report);
    }

    [Fact]
    public async Task RunAsync_CancelledBetweenTwoMovies_ThrowsAndKeepsTheFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        await AddDueAsync(1, 2);
        AnswerMovies(1, 2);
        var time = RunsOwnClock();
        using var closing = new CancellationTokenSource();
        var run = Refresh(time).RunAsync(closing.Token);
        await time.NextTimerAsync(ct); // the first movie is in, and the wait has begun

        await closing.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(NeverEnds, ct));
        Assert.Equal(AskedFor(), await RefreshedAsync(ct));
        Assert.Single(AskedFor());
    }

    [Fact]
    public async Task RunAsync_NoAnswerForOneMovie_RefreshesTheRest()
    {
        var ct = TestContext.Current.CancellationToken;
        await AddDueAsync(1, 2, 3);
        AnswerMovies(1, 3);
        _tmdb.Throw(FakeTmdb.MovieFor(2), new HttpRequestException("No such host is known."));

        var report = await Refresh().RunAsync(ct);

        Assert.Equal(new TmdbRefreshReport(3, 2), report);
        Assert.Equal([1, 3], await RefreshedAsync(ct));
    }

    // Offline, a run of 50 would otherwise wait out TmdbClient's ten seconds for each.
    [Fact]
    public async Task RunAsync_NoAnswerForTwoInARow_AsksNothingMore()
    {
        await AddDueAsync(1, 2, 3, 4);
        AnswerInTurn([1, 2, 3, 4], NoAnswer, NoAnswer, Movie, Movie);

        var report = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TmdbRefreshReport(4, 0), report);
        Assert.Equal(2, AskedFor().Count);
    }

    // The movie between the two misses isn't refreshed either, but TMDB answered for it: it has no such movie any more,
    // or its poster wouldn't download.
    [Theory]
    [InlineData("gone")]
    [InlineData("poster")]
    public async Task RunAsync_AnAnswerBetweenTwoMisses_GoesOn(string answer)
    {
        await AddDueAsync(1, 2, 3, 4);
        AnswerInTurn([1, 2, 3, 4], NoAnswer, answer == "gone" ? Gone : MovieWhosePosterWontDownload, NoAnswer, Movie);

        var report = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TmdbRefreshReport(4, 1), report);
        Assert.Equal(4, AskedFor().Count);
    }

    // SEC-1: the token isn't in the repo, so a register can be without one.
    [Fact]
    public async Task RunAsync_NoToken_AsksNothing()
    {
        await AddDueAsync(1, 2);
        AnswerMovies(1, 2);
        _options.AccessToken = "";

        var report = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TmdbRefreshReport(2, 0), report);
        Assert.Empty(_tmdb.Requests);
    }

    [Fact]
    public async Task RunAsync_TokenRefused_StopsAtTheFirstMovie()
    {
        await AddDueAsync(1, 2);
        AnswerInTurn([1, 2], () => new HttpResponseMessage(HttpStatusCode.Unauthorized), Movie);

        var report = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TmdbRefreshReport(2, 0), report);
        Assert.Single(AskedFor());
    }

    // Movies 1 and 2 are the oldest, and TMDB never answers for either. Going oldest first, every run would ask for
    // those two and stop.
    [Fact]
    public async Task RunAsync_TwoMoviesNeverAnswered_RefreshesTheOthersWithinAFewRuns()
    {
        var ct = TestContext.Current.CancellationToken;
        await AddDueAsync(1, 2, 3, 4);
        _tmdb.Throw(FakeTmdb.MovieFor(1), new HttpRequestException("No such host is known."));
        _tmdb.Throw(FakeTmdb.MovieFor(2), new HttpRequestException("No such host is known."));
        AnswerMovies(3, 4);
        var refresh = Refresh();

        for (var run = 0; run < 4; run++)
        {
            await refresh.RunAsync(ct);
        }

        Assert.Equal([3, 4], await RefreshedAsync(ct));
    }

    // TEST-4: the seed alone fixes the order, whatever order SQLite reads the movies in. TMDB has none of these, so both
    // runs find them all due.
    [Fact]
    public async Task RunAsync_SameSeedReadBackwards_AsksInTheSameOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var tmdbIds = Enumerable.Range(1, 10).ToArray();
        await AddDueAsync(tmdbIds);
        var backwards = _rewind.ContextsWith(new BackwardsReads(), pooled: false);

        await Refresh(random: new Random(7)).RunAsync(ct);
        await Refresh(random: new Random(7), dbFactory: backwards).RunAsync(ct);

        var asked = AskedFor();
        Assert.Equal(asked.Take(10), asked.Skip(10));
        Assert.Equal(tmdbIds, asked.Take(10).Order());
    }

    // DATA-7: intake adds Thriller just before the refresh begins its transaction. A refresh that had read the genres by
    // then would add it again, and Genres.TmdbId's unique index would refuse the save.
    [Fact]
    public async Task RunAsync_GenreAddedJustBeforeItSaves_LinksTheMovieToIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();
        var addsThriller = _rewind.ContextsWith(new BeforeEachTransaction(async token =>
        {
            await using var intake = _rewind.OpenDb();
            intake.Genres.Add(new Genre { TmdbId = TmdbJson.ThrillerId, Name = "Thriller" });
            await intake.SaveChangesAsync(token);
        }));

        var report = await Refresh(dbFactory: addsThriller).RunAsync(ct);

        Assert.Equal(new TmdbRefreshReport(1, 1), report);
        Assert.Equal("Horror, Thriller", (await HalloweenAsync()).Genres);
    }

    // Two runs can overlap, such as the one after Rewind starts and a Close Out's. Here the other one saves the same
    // movie just before this one begins its transaction. A run that had read the movie by then would try to delete a
    // cast that's gone.
    [Fact]
    public async Task RunAsync_AnotherRunSavesTheMovieFirst_SavesItAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();
        var otherRunFirst = _rewind.ContextsWith(new BeforeEachTransaction(token => Refresh().RunAsync(token)));

        var report = await Refresh(dbFactory: otherRunFirst).RunAsync(ct);

        Assert.Equal(new TmdbRefreshReport(1, 1), report);
        Assert.Equal(
            "0 Donald Pleasence, 1 Jamie Lee Curtis, 2 Nancy Kyes, 3 P. J. Soles, 4 Charles Cyphers",
            (await HalloweenAsync()).Cast);
    }

    // OBS-3: one line at Information for a run, whatever it came to.
    [Fact]
    public async Task RunAsync_Ended_LogsHowManyWereDueAndRefreshed()
    {
        await AddDueAsync(1, 2, 3);
        AnswerMovies(1, 3);
        _tmdb.Throw(FakeTmdb.MovieFor(2), new HttpRequestException("No such host is known."));

        await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal([(LogLevel.Information, "The TMDB refresh ended: movies due 3, refreshed 2", null)], _log.Entries);
    }

    // It also says so when it stopped early, after which the movies it never asked for are still due.
    [Theory]
    [InlineData("no token")]
    [InlineData("no answer")]
    public async Task RunAsync_StoppedEarly_LogsHowManyWereDueAndRefreshed(string why)
    {
        await AddDueAsync(1, 2, 3);
        AnswerInTurn([1, 2, 3], NoAnswer, NoAnswer, Movie);
        if (why == "no token")
        {
            _options.AccessToken = "";
        }

        await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal([(LogLevel.Information, "The TMDB refresh ended: movies due 3, refreshed 0", null)], _log.Entries);
    }

    [Fact]
    public async Task RunAsync_MovieGoneFromTmdb_WarnsWithItsTitle()
    {
        await AddHalloweenAsync(HalfAYearAgo);

        await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["TMDB has nothing for Haloween (TMDB movie 948) any more, so Rewind keeps what it has"], Warnings());
    }

    [Theory]
    [InlineData("w342", "Register")]
    [InlineData("w154", "Thumb")]
    public async Task RunAsync_PosterWontDownload_WarnsWithTheSizeAndTheTitle(string width, string size)
    {
        await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();
        _tmdb.AnswerStatus(FakeTmdb.PosterFor(width, TmdbJson.HalloweenPoster), HttpStatusCode.ServiceUnavailable);

        await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal([$"Couldn't download the {size} poster for Haloween (TMDB movie 948), so the movie wasn't refreshed"], Warnings());
    }

    // OBS-4: with the exception, which says why. A file that can't be written is one of two kinds of them, and a folder
    // that can't be made, here for a file that has its name, is the other.
    [Theory]
    [InlineData("file", typeof(UnauthorizedAccessException))]
    [InlineData("folder", typeof(IOException))]
    public async Task RunAsync_PosterCantBeSaved_WarnsWithTheSizeTheTitleAndTheReason(string stuck, Type reason)
    {
        await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();
        if (stuck == "file")
        {
            BlockSaving(PosterSize.Thumb);
        }
        else
        {
            Directory.Delete(_rewind.Paths.Thumbs, recursive: true);
            await File.WriteAllTextAsync(_rewind.Paths.Thumbs, "", TestContext.Current.CancellationToken);
        }

        await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["Couldn't save the Thumb poster for Haloween (TMDB movie 948), so the movie wasn't refreshed"], Warnings());
        Assert.IsType(reason, _log.Entries.Single(entry => entry.Level == LogLevel.Warning).Exception);
    }

    // Each EF Core warning throws here, in contexts of their own, which compile each query afresh, since EF Core warns
    // about a query only as it compiles it.
    [Fact]
    public async Task RunAsync_DueMovie_TripsNoEfCoreWarning()
    {
        await AddHalloweenAsync(HalfAYearAgo);
        AnswerHalloween();
        var everyWarningThrows = _rewind.ContextsWith(warnings: warnings => warnings.Default(WarningBehavior.Throw));

        var report = await Refresh(dbFactory: everyWarningThrows).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new TmdbRefreshReport(1, 1), report);
    }

    private DateTime Now => _rewind.Time.GetUtcNow().UtcDateTime;

    // For a test that moves the clock past each wait: one that hears only the run's timers, where the register's has
    // startup's too.
    private WatchedTimeProvider RunsOwnClock() => new(_rewind.Time.GetUtcNow());

    // Each wait is over as soon as it starts, unless a test hands in a clock of its own.
    private TmdbRefresh Refresh(TimeProvider? time = null, Random? random = null, IDbContextFactory<RewindDb>? dbFactory = null) =>
        new(
            _client,
            PostersOf(_rewind),
            dbFactory ?? _rewind.DbFactory,
            time ?? new NoWaiting(_rewind.Time),
            random ?? _rewind.Random,
            _log);

    private MovieIntake Intake(TempRewind rewind) =>
        new(_client, PostersOf(rewind), rewind.DbFactory, rewind.Time, NullLogger<MovieIntake>.Instance);

    private static Posters PostersOf(TempRewind rewind) => new(Options.Create(rewind.Paths), NullLogger<Posters>.Instance);

    private string PosterPath(PosterSize size) =>
        Path.Combine(size == PosterSize.Register ? _rewind.Paths.Posters : _rewind.Paths.Thumbs, "948.jpg");

    // A folder under the name a new file is written to until it's whole: the write is refused, on Windows and on Linux,
    // and the old file stays.
    private DirectoryInfo BlockSaving(PosterSize size) => Directory.CreateDirectory(PosterPath(size) + ".partial");

    // Halloween as an earlier fetch left it, with every detail different from TmdbJson's.
    private static Movie OldHalloween(DateTime? fetchedAt) => new()
    {
        TmdbId = HalloweenId,
        Title = "Haloween",
        Year = 1979,
        RuntimeMinutes = 90,
        Rating = "PG-13",
        Director = "J. Carpenter",
        Overview = "An older story.",
        PosterFile = "948.jpg",
        TmdbFetchedAt = fetchedAt,
        Cast = { new CastMember { Name = "Jamie Lee Curtis", BillingOrder = 0 }, new CastMember { Name = "Nick Castle", BillingOrder = 1 } },
        Genres = { new Genre { TmdbId = TmdbJson.HorrorId, Name = "Horror" }, new Genre { TmdbId = ComedyId, Name = "Comedy" } },
    };

    private async Task<Saved> AddHalloweenAsync(DateTime? fetchedAt)
    {
        await AddAsync(OldHalloween(fetchedAt));
        return await HalloweenAsync();
    }

    // Movies an earlier fetch saved, Halloween with both its posters.
    private async Task AddAsync(params Movie[] movies)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _rewind.OpenDb();
        db.Movies.AddRange(movies);
        await db.SaveChangesAsync(ct);
        if (movies.Any(movie => movie.PosterFile is not null))
        {
            await PostersOf(_rewind).SaveAsync(HalloweenId, PosterSize.Register, OldPoster, ct);
            await PostersOf(_rewind).SaveAsync(HalloweenId, PosterSize.Thumb, OldThumb, ct);
        }
    }

    // Movies whose details are half a year old, with no posters, for a test of the run itself.
    private Task AddDueAsync(params int[] tmdbIds) =>
        AddAsync([.. tmdbIds.Select(id => new Movie { TmdbId = id, Title = $"Movie {id}", TmdbFetchedAt = HalfAYearAgo })]);

    // TmdbJson's Halloween, or another answer for it, with its posters as they are now.
    private void AnswerHalloween(string? json = null)
    {
        _tmdb.AnswerJson(FakeTmdb.MovieFor(HalloweenId), json ?? TmdbJson.Movie());
        _tmdb.AnswerJpeg(FakeTmdb.PosterFor("w342", TmdbJson.HalloweenPoster), NewPoster);
        _tmdb.AnswerJpeg(FakeTmdb.PosterFor("w154", TmdbJson.HalloweenPoster), NewThumb);
    }

    private void AnswerMovies(params int[] tmdbIds) =>
        Array.ForEach(tmdbIds, id => _tmdb.AnswerJson(FakeTmdb.MovieFor(id), TmdbJson.Movie(posterPath: null)));

    // The first answer goes to whichever of the movies is asked for first, and so on, since the order is random.
    private void AnswerInTurn(int[] tmdbIds, params Func<HttpResponseMessage>[] answers)
    {
        var turn = 0;
        Array.ForEach(tmdbIds, id => _tmdb.AnswerLater(FakeTmdb.MovieFor(id), () => Task.FromResult(answers[turn++]())));
    }

    private static HttpResponseMessage NoAnswer() => throw new HttpRequestException("No such host is known.");

    private static HttpResponseMessage Gone() => new(HttpStatusCode.NotFound);

    private static HttpResponseMessage Movie() => Json(TmdbJson.Movie(posterPath: null));

    private static HttpResponseMessage MovieWhosePosterWontDownload() => Json(TmdbJson.Movie(posterPath: "/gone.jpg"));

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    // The movies TMDB was asked for, by their IDs there, in order.
    private List<int> AskedFor() =>
        [.. _tmdb.Requests
            .Where(request => request.Uri.Host == "api.themoviedb.org")
            .Select(request => int.Parse(request.Uri.Segments[^1], CultureInfo.InvariantCulture))];

    // The movies AddDueAsync added that aren't due any more.
    private async Task<List<int>> RefreshedAsync(CancellationToken cancellationToken)
    {
        await using var db = _rewind.OpenDb();
        return await db.Movies
            .Where(m => m.TmdbId != null && m.TmdbFetchedAt != HalfAYearAgo)
            .Select(m => m.TmdbId ?? 0)
            .Order()
            .ToListAsync(cancellationToken);
    }

    private IEnumerable<string> Warnings() =>
        _log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message);

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes);

    // Halloween as it's saved now, on this test's register or another.
    private async Task<Saved> HalloweenAsync(TempRewind? register = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var rewind = register ?? _rewind;
        await using var db = rewind.OpenDb();
        var movie = await db.Movies
            .AsNoTracking()
            .AsSingleQuery()
            .Include(m => m.Cast)
            .Include(m => m.Genres)
            .SingleAsync(m => m.TmdbId == HalloweenId, ct);
        var poster = await PostersOf(rewind).ReadAsync(HalloweenId, PosterSize.Register, ct);
        var thumb = await PostersOf(rewind).ReadAsync(HalloweenId, PosterSize.Thumb, ct);
        return new Saved(
            movie.Title,
            movie.Year,
            movie.RuntimeMinutes,
            movie.Rating,
            movie.Director,
            movie.Overview,
            movie.PosterFile,
            movie.TmdbFetchedAt,
            string.Join(", ", movie.Cast.OrderBy(actor => actor.BillingOrder).Select(actor => $"{actor.BillingOrder} {actor.Name}")),
            string.Join(", ", movie.Genres.Select(genre => genre.Name).Order(StringComparer.Ordinal)),
            poster is null ? null : Hex(poster),
            thumb is null ? null : Hex(thumb));
    }

    // Every table in EF Core's model, in order of name, each with its rows as text in the order they were added.
    private async Task<SortedDictionary<string, List<string>>> EveryTableAsync(CancellationToken cancellationToken)
    {
        await using var db = _rewind.OpenDb();
        await db.Database.OpenConnectionAsync(cancellationToken);
        var tables = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in db.Model.GetEntityTypes().Select(entity => entity.GetTableName()).OfType<string>().Distinct())
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"SELECT * FROM \"{table}\" ORDER BY rowid"; // the name is the model's own (DATA-13)
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var rows = new List<string>();
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(string.Join(", ", Enumerable.Range(0, reader.FieldCount)
                    .Select(column => $"{reader.GetName(column)}={(reader.IsDBNull(column) ? "NULL" : reader.GetValue(column))}")));
            }

            tables.Add(table, rows);
        }

        return tables;
    }

    // A movie night, through the services the register runs it with. The prices are set, Dad and Mom join, and popcorn
    // goes on sale. A factory barcode is looked up, Halloween goes on the shelf in two cases, and a home movie is
    // entered by hand. Halloween goes on both Staff Picks shelves and a seasonal one. Then Dad rents it, with popcorn,
    // brings it back and gives it 5 stars. Returns Halloween's Id.
    private async Task<int> FillEveryTableAsync(CancellationToken cancellationToken)
    {
        var contexts = _rewind.DbFactory;
        await new StorePrices(contexts, NullLogger<StorePrices>.Instance).SaveAsync("2.50", "1.25", cancellationToken);
        await _rewind.Roster().AddAsync("Dad", DadsCard, cancellationToken);
        await _rewind.Roster().AddAsync("Mom", "MEM-002", cancellationToken);
        var snackBar = new ConcessionBar(contexts, NullLogger<ConcessionBar>.Instance);
        var popcorn = Assert.IsType<ConcessionRow>((await snackBar.AddAsync("Popcorn", "CON-POPCORN", "1.00", cancellationToken)).Item);
        await LookUpABarcodeAsync(cancellationToken);

        AnswerHalloween();
        var intake = Intake(_rewind);
        await ShelveAsync(intake, Label, UpcJson.HalloweenUpc, cancellationToken);
        await ShelveAsync(intake, "RV-00002", null, cancellationToken);
        var homeMovie = Assert.IsType<CaseMovieEntry.ByHand>(intake.EnterByHand("Camping Trip", "1999", "42", "G").Entry);
        await intake.ShelveAsync("RV-00003", null, [homeMovie], cancellationToken);

        var counter = _rewind.Counter();
        var found = Assert.IsType<CaseToRent>((await counter.ScanCaseAsync(Label, cancellationToken)).Case);
        var halloween = Assert.Single(found.Movies);
        var shelves = new DisplayShelves(contexts, _rewind.Days(), _rewind.Time, NullLogger<DisplayShelves>.Instance);
        await shelves.AddAsync("Halloween", 10, "1", 10, "31", cancellationToken);
        var everyShelf = (await shelves.ListMovieShelvesAsync(halloween.MovieId, cancellationToken)).Select(shelf => shelf.Id).ToList();
        await shelves.SetMovieShelvesAsync(halloween.MovieId, everyShelf, cancellationToken);

        var sale = Assert.IsType<OpenedSale>((await counter.StartAsync(DadsCard, cancellationToken)).Sale);
        var ticket = new Ticket(
            sale.Draw.MemberId,
            sale.Draw.BusinessDayId,
            [new TicketItem(found.CaseId, Label, halloween.MovieId, halloween.Title, halloween.Year, sale.RentalPriceCents)],
            [new TicketLine(popcorn.Name, popcorn.PriceCents, popcorn.Id, null)],
            1000);
        await counter.CompleteAsync(ticket, cancellationToken);
        var rental = Assert.IsType<ReturnedRental>((await _rewind.Desk().CheckInAsync(Label, cancellationToken)).Rental);
        await _rewind.Desk().LogWhoWatchedAsync(rental.RentalItemId, [new Watcher(sale.Draw.MemberId, 5)], cancellationToken);
        return halloween.MovieId;
    }

    private async Task LookUpABarcodeAsync(CancellationToken cancellationToken)
    {
        using var upcItemDb = new FakeUpcItemDb();
        using var http = new HttpClient(upcItemDb);
        using var pacer = new UpcItemDbPacer(_rewind.Time, NullLogger<UpcItemDbPacer>.Instance);
        upcItemDb.AnswerLookup(UpcJson.HalloweenUpc, UpcJson.Items("Halloween (Widescreen DVD)"));
        var client = new UpcItemDbClient(http, Options.Create(new UpcItemDbOptions()), NullLogger<UpcItemDbClient>.Instance);
        var titles = new BarcodeTitles(client, pacer, _rewind.DbFactory, _rewind.Time, NullLogger<BarcodeTitles>.Instance);
        await titles.LookupAsync(UpcJson.HalloweenUpc, waiting: null, cancellationToken);
    }

    // Picks Halloween on the Intake screen, which joins the one already there after the first time, then scans the label.
    private static async Task ShelveAsync(MovieIntake intake, string label, string? factoryUpc, CancellationToken cancellationToken)
    {
        var picked = Assert.IsAssignableFrom<CaseMovieEntry>((await intake.PickAsync(HalloweenId, cancellationToken)).Entry);
        await intake.ShelveAsync(label, factoryUpc, [picked], cancellationToken);
    }

    // All that a refresh may change of Halloween, with its lists and its files as text, so that a test compares it whole.
    private sealed record Saved(
        string Title,
        int? Year,
        int? RuntimeMinutes,
        string? Rating,
        string? Director,
        string? Overview,
        string? PosterFile,
        DateTime? FetchedAt,
        string Cast,
        string Genres,
        string? Poster,
        string? Thumb);

    // The register's fake clock, with every wait over as soon as it starts, for a test that isn't about the waits.
    private sealed class NoWaiting(TimeProvider clock) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, TimeSpan.Zero, period);
    }
}
