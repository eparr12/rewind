using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Rewind.Core.Catalog;
using Rewind.Core.Checkout;
using Rewind.Core.Data;
using Rewind.Core.LateFees;
using Rewind.Core.Members;
using Rewind.Core.MovieNights;
using Rewind.Core.Returns;
using Rewind.Core.StoreManager;
using Rewind.Core.Tests.Checkout;

namespace Rewind.Core.Tests.Returns;

public sealed class WatchHistoryTests
{
    private const string DadsCard = "MEM-001";
    private const string Label = "RV-00042";
    private const string OtherLabel = "RV-00043";
    private const int Cash = 1000;

    // A Clear card for each night a test has, so none of Dad's sales has a late fee on it.
    private const string ClearBag = "CC";

    // The nights on the register's calendar. TempRewind's clock starts at 10:15 PM on the first, when it's October 24
    // in UTC already, and NextNightAsync moves it on to 10:15 PM on the second.
    private static readonly DateOnly FirstNight = new(2026, 10, 23);
    private static readonly DateOnly SecondNight = new(2026, 10, 30);
    private static readonly TimeSpan AWeek = TimeSpan.FromDays(7);
    private static readonly TimeSpan AMinute = TimeSpan.FromMinutes(1);

    // From 10:15 PM, so a night's first sale completes on the next day's date by the register's clock too.
    private static readonly TimeSpan PastMidnight = TimeSpan.FromHours(2);

    // Build Plan 4.4's Done when: a movie rated 5, 5 and skipped has an average of 5.0. Whoever gave no stars isn't in
    // the average (DATA-3), and is on the log all the same.
    [Fact]
    public async Task OfMovieAsync_DoneWhenRatings_AveragesOnlyTheStarsPeopleGave()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new(family.Dad, 5), new(family.Mom, 5), new(family.Ava, null));

        var log = await History(rewind).OfMovieAsync(halloween.Id, ct);

        Assert.Equal((5.0, 2), (log.AverageStars, log.TimesRated));
        Assert.Equal(
            [new MovieViewing(FirstNight, "Dad", 5), new MovieViewing(FirstNight, "Mom", 5), new MovieViewing(FirstNight, "ava", null)],
            log.Viewings);
    }

    [Fact]
    public async Task OfMovieAsync_FourAndFiveStars_AverageFourAndAHalf()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new(family.Dad, 4), new(family.Mom, 5));

        var log = await History(rewind).OfMovieAsync(halloween.Id, ct);

        Assert.Equal((4.5, 2), (log.AverageStars, log.TimesRated));
    }

    // DATA-3: with no stars at all, the average isn't known, so there's none, never a 0. Both people did watch it.
    [Fact]
    public async Task OfMovieAsync_EveryoneSkippedRating_HasTheirViewingsAndNoAverage()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new(family.Dad, null), new(family.Mom, null));

        var log = await History(rewind).OfMovieAsync(halloween.Id, ct);

        Assert.Equal((null, 0, 2), (log.AverageStars, log.TimesRated, log.Viewings.Count));
    }

    // Rented, and back, with who watched skipped, which saves nothing (ADR-0012).
    [Fact]
    public async Task OfMovieAsync_NobodyWatched_HasNoViewingsAndNoAverage()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        await RentAsync(rewind, ct, (Label, halloween));
        await Desk(rewind).CheckInAsync(Label, ct);

        var log = await History(rewind).OfMovieAsync(halloween.Id, ct);

        Assert.Equal((null, 0, 0), (log.AverageStars, log.TimesRated, log.Viewings.Count));
    }

    // Dad rated it on both nights, and both count: 5, 5 and 2 make 4.0. Dad's last rating alone would make it 3.5, and
    // one average for each person 4.25.
    [Fact]
    public async Task OfMovieAsync_RatedByOnePersonOnTwoNights_CountsBothRatings()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new(family.Dad, 5), new(family.Mom, 5));
        await NextNightAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new Watcher(family.Dad, 2));

        var log = await History(rewind).OfMovieAsync(halloween.Id, ct);

        Assert.Equal((4.0, 3), (log.AverageStars, log.TimesRated));
    }

    // ADR-0012: a watch log can be filled in later. Nobody answered when the first night's case came back, and its scan
    // a week on asks again, after the second night's log was saved.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfMovieAsync_OlderNightLoggedLast_ComesAfterTheNewerNight(bool readBackwards)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = Halloween();
        await AddCasesAsync(rewind, ct, (Label, [halloween]), (OtherLabel, [halloween]));
        await RentAsync(rewind, ct, (Label, halloween));
        await Desk(rewind).CheckInAsync(Label, ct);
        await NextNightAsync(rewind, ct);
        await WatchAsync(rewind, OtherLabel, halloween, ct, new Watcher(family.Dad, 4));
        await LogAsync(rewind, Label, ct, new Watcher(family.Mom, 5));

        var log = await History(rewind, readBackwards).OfMovieAsync(halloween.Id, ct);

        Assert.Equal([new MovieViewing(SecondNight, "Dad", 4), new MovieViewing(FirstNight, "Mom", 5)], log.Viewings);
    }

    // Three cases of Halloween: Dad's and Mom's went home in one sale, scanned in that order, and Ava's in a later one,
    // which came back first. So neither the order they came back in nor the one they were logged in is the rentals'.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfMovieAsync_TwoRentalsInOneNight_GivesTheLaterOneFirst(bool readBackwards)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = Halloween();
        await AddCasesAsync(rewind, ct, ("RV-00001", [halloween]), ("RV-00002", [halloween]), ("RV-00003", [halloween]));
        await RentAsync(rewind, ct, ("RV-00001", halloween), ("RV-00002", halloween));
        await RentAsync(rewind, ct, ("RV-00003", halloween));
        await LogAsync(rewind, "RV-00003", ct, new Watcher(family.Ava, null));
        await LogAsync(rewind, "RV-00001", ct, new Watcher(family.Dad, null));
        await LogAsync(rewind, "RV-00002", ct, new Watcher(family.Mom, null));

        var log = await History(rewind, readBackwards).OfMovieAsync(halloween.Id, ct);

        Assert.Equal(["ava", "Mom", "Dad"], log.Viewings.Select(viewing => viewing.Member));
    }

    // ReturnDesk saves the log itself, with everyone its check-in gave the Who watched? form, in the form's order: the
    // roster's, which ignores case. By Id the three run Dad, Mom, ava.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfMovieAsync_SeveralPeople_KeepsTheOrderTheFormHadThemIn(bool readBackwards)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = Halloween();
        var jaws = new Movie { Title = "Jaws", Year = 1975 };
        await AddCasesAsync(rewind, ct, (Label, [halloween]), (OtherLabel, [jaws]));
        await AddViewingsAsync(rewind, 20, jaws, family.Mom, ct);
        await RentAsync(rewind, ct, (Label, halloween));
        var rental = Assert.IsType<ReturnedRental>((await Desk(rewind).CheckInAsync(Label, ct)).Rental);
        await Desk(rewind).LogWhoWatchedAsync(rental.RentalItemId, [.. rental.People.Select(person => new Watcher(person.Id, null))], ct);
        await CountTheTablesAsync(rewind, ct);

        var log = await History(rewind, readBackwards).OfMovieAsync(halloween.Id, ct);

        Assert.Equal(["ava", "Dad", "Mom"], log.Viewings.Select(viewing => viewing.Member));
    }

    [Fact]
    public async Task OfMovieAsync_MovieInTwoCasesOneRetired_HasBothCasesViewings()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = Halloween();
        await AddCasesAsync(rewind, ct, (Label, [halloween]), (OtherLabel, [halloween]));
        await WatchAsync(rewind, Label, halloween, ct, new Watcher(family.Dad, 5));
        await WatchAsync(rewind, OtherLabel, halloween, ct, new Watcher(family.Mom, 4));
        await RetireAsync(rewind, Label, ct);

        var log = await History(rewind).OfMovieAsync(halloween.Id, ct);

        Assert.Equal(["Mom", "Dad"], log.Viewings.Select(viewing => viewing.Member));
    }

    // The sequel was the one picked from the box set, so its viewing is on its own log alone.
    [Fact]
    public async Task OfMovieAsync_BoxSetsOtherMoviePicked_HasNoneOfItsViewings()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = Halloween();
        var sequel = new Movie { Title = "Halloween II", Year = 1981 };
        await AddCasesAsync(rewind, ct, (Label, [halloween, sequel]));
        await WatchAsync(rewind, Label, sequel, ct, new Watcher(family.Dad, 3));

        var log = await History(rewind).OfMovieAsync(halloween.Id, ct);

        Assert.Empty(log.Viewings);
        Assert.Single((await History(rewind).OfMovieAsync(sequel.Id, ct)).Viewings);
    }

    [Fact]
    public async Task OfMovieAsync_MemberDeactivatedSince_IsStillThereAndTheirStarsCount()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new(family.Dad, 5), new(family.Mom, 4));
        await Roster(rewind).SetActiveAsync(family.Mom, isActive: false, ct);

        var log = await History(rewind).OfMovieAsync(halloween.Id, ct);

        Assert.Equal(["Dad", "Mom"], log.Viewings.Select(viewing => viewing.Member));
        Assert.Equal(4.5, log.AverageStars);
    }

    // Every field, and only Mom's, though Dad rents them all: Halloween on both nights, picked from a box set, and a home
    // movie, which has no year and which Mom gave no stars. Dad and Ava watched the home movie again without Mom, and its
    // case has been retired since.
    [Fact]
    public async Task OfMemberAsync_SeveralViewings_GivesEachOfTheirsAndNobodyElses()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = Halloween();
        var homeMovie = new Movie { Title = "Camping Trip" };
        await AddCasesAsync(rewind, ct, (Label, [new Movie { Title = "Halloween II", Year = 1981 }, halloween]), (OtherLabel, [homeMovie]));
        await WatchAsync(rewind, Label, halloween, ct, new(family.Dad, 5), new(family.Mom, 3));
        await WatchAsync(rewind, OtherLabel, homeMovie, ct, new Watcher(family.Mom, null));
        await NextNightAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new(family.Mom, 4), new(family.Ava, 5));
        await WatchAsync(rewind, OtherLabel, homeMovie, ct, new(family.Dad, 2), new(family.Ava, 1));
        await RetireAsync(rewind, OtherLabel, ct);

        var log = await History(rewind).OfMemberAsync(family.Mom, ct);

        Assert.Equal(
            [
                new MemberViewing(SecondNight, "Halloween", 1978, 4),
                new MemberViewing(FirstNight, "Camping Trip", null, null),
                new MemberViewing(FirstNight, "Halloween", 1978, 3),
            ],
            log);
    }

    // On the second night, Halloween and Jaws went home in one sale, scanned in that order, and Scream in a later one,
    // which came back first. Tommy Boy went home on the first night, and its log was filled in last.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfMemberAsync_SeveralRentals_GivesTheLatestFirst(bool readBackwards)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var tommyBoy = new Movie { Title = "Tommy Boy", Year = 1995 };
        var halloween = Halloween();
        var jaws = new Movie { Title = "Jaws", Year = 1975 };
        var scream = new Movie { Title = "Scream", Year = 1996 };
        await AddCasesAsync(rewind, ct, ("RV-00001", [tommyBoy]), ("RV-00002", [halloween]), ("RV-00003", [jaws]), ("RV-00004", [scream]));
        await RentAsync(rewind, ct, ("RV-00001", tommyBoy));
        await Desk(rewind).CheckInAsync("RV-00001", ct);
        await NextNightAsync(rewind, ct);
        await RentAsync(rewind, ct, ("RV-00002", halloween), ("RV-00003", jaws));
        await RentAsync(rewind, ct, ("RV-00004", scream));
        await LogAsync(rewind, "RV-00004", ct, new Watcher(family.Mom, null));
        await LogAsync(rewind, "RV-00002", ct, new Watcher(family.Mom, null));
        await LogAsync(rewind, "RV-00003", ct, new Watcher(family.Mom, null));
        await LogAsync(rewind, "RV-00001", ct, new Watcher(family.Mom, null));

        var log = await History(rewind, readBackwards).OfMemberAsync(family.Mom, ct);

        Assert.Equal(["Scream", "Jaws", "Halloween", "Tommy Boy"], log.Select(viewing => viewing.Title));
    }

    [Fact]
    public async Task OfMemberAsync_MemberDeactivatedSince_StillHasTheirs()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        await WatchAsync(rewind, Label, await AddHalloweenAsync(rewind, ct), ct, new Watcher(family.Mom, 4));
        await Roster(rewind).SetActiveAsync(family.Mom, isActive: false, ct);

        var log = await History(rewind).OfMemberAsync(family.Mom, ct);

        Assert.Equal([new MemberViewing(FirstNight, "Halloween", 1978, 4)], log);
    }

    // DATA-8, ADR-0012: the night opens at 10:15 PM on October 23, when it's October 24 in UTC already. The sale
    // completes past midnight, and the case comes back, and gets its watch log, a week later. It's still October 23's.
    [Theory]
    [InlineData("movie")]
    [InlineData("member")]
    public async Task EachLog_RentedPastMidnightAndLoggedAWeekLater_ShowsTheDayTheNightOpened(string log)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        await RentAsync(rewind, ct, (Label, halloween));
        rewind.Time.Advance(AWeek);
        await LogAsync(rewind, Label, ct, new Watcher(family.Mom, 5));

        var nights = await NightsAsync(History(rewind), log, halloween.Id, family.Mom, ct);

        Assert.Equal([FirstNight], nights);
    }

    // NET-8: the register's own calendar is its clock's time zone, not the PC's or UTC's. Eleven hours behind UTC, 10:15
    // PM on October 23 there is already October 24 in UTC, and on a PC two or more hours east of it, such as one on US
    // Eastern time.
    [Theory]
    [InlineData("movie")]
    [InlineData("member")]
    public async Task EachLog_RegisterElevenHoursBehindUtc_GoesByItsOwnCalendar(string log)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        var farWest = TimeSpan.FromHours(-11);
        rewind.Time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Far west", farWest, "Far west", "Far west"));
        await rewind.StartAsync(ct);
        rewind.Time.SetUtcNow(new DateTimeOffset(2026, 10, 23, 22, 15, 0, farWest));
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new Watcher(family.Mom, 5));

        var nights = await NightsAsync(History(rewind), log, halloween.Id, family.Mom, ct);

        Assert.Equal([FirstNight], nights);
    }

    // The newest night is the last one to open by the register's clock, not the last one saved. The clock was two weeks
    // ahead on the first night here, and was put right before the second.
    [Theory]
    [InlineData("movie")]
    [InlineData("member")]
    public async Task EachLog_NightsSavedOutOfOrder_GoesByWhenEachOpened(string log)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new Watcher(family.Mom, 5));
        await NextNightAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new Watcher(family.Mom, 5));
        await using (var db = rewind.OpenDb())
        {
            (await db.BusinessDays.OrderBy(night => night.Id).FirstAsync(ct)).OpenedAt += 2 * AWeek;
            await db.SaveChangesAsync(ct);
        }

        var nights = await NightsAsync(History(rewind), log, halloween.Id, family.Mom, ct);

        Assert.Equal([FirstNight.AddDays(14), SecondNight], nights);
    }

    // Nobody has rented Jaws, and Dad rented Halloween, but only Mom watched it.
    [Theory]
    [InlineData("movie")]
    [InlineData("member")]
    public async Task EachLog_NothingWatched_IsEmpty(string log)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = Halloween();
        var jaws = new Movie { Title = "Jaws", Year = 1975 };
        await AddCasesAsync(rewind, ct, (Label, [halloween]), (OtherLabel, [jaws]));
        await WatchAsync(rewind, Label, halloween, ct, new Watcher(family.Mom, 5));

        var nights = await NightsAsync(History(rewind), log, jaws.Id, family.Dad, ct);

        Assert.Empty(nights);
    }

    // Unlike a movie's shelves, which refuse an Id no movie has.
    [Theory]
    [InlineData("movie")]
    [InlineData("member")]
    public async Task EachLog_IdNobodyHas_IsEmpty(string log)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        await WatchAsync(rewind, Label, await AddHalloweenAsync(rewind, ct), ct, new Watcher(family.Mom, 5));

        var nights = await NightsAsync(History(rewind), log, SaleParts.NoSuchId, SaleParts.NoSuchId, ct);

        Assert.Empty(nights);
    }

    // A search stops at its first hits, and a log never does: it's years of movie nights. The rentals are written
    // straight to the database, as the counter and the desk save them, since that many sales would take a while.
    [Theory]
    [InlineData("movie")]
    [InlineData("member")]
    public async Task EachLog_MoreViewingsThanASearchGivesHits_GivesThemAll(string log)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        const int Count = CatalogSearch.MaxHits + 1;
        await AddViewingsAsync(rewind, Count, halloween, family.Mom, ct);

        var nights = await NightsAsync(History(rewind), log, halloween.Id, family.Mom, ct);

        Assert.Equal(Count, nights.Count);
    }

    // DATA-12: one statement, so a log comes from one moment.
    [Theory]
    [InlineData("movie")]
    [InlineData("member")]
    public async Task EachLog_Watched_AsksTheDatabaseOnce(string log)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new(family.Dad, 5), new(family.Mom, 4));
        var entries = new ListLoggerProvider();
        using var logged = new LoggedContexts(rewind, entries);

        await NightsAsync(History(rewind, logged), log, halloween.Id, family.Mom, ct);

        Assert.Single(entries.Entries, entry => entry.Message.StartsWith("Executed DbCommand", StringComparison.Ordinal));
    }

    // Each EF Core warning throws here, in contexts of their own, which compile the read afresh, since EF Core warns
    // about a query only as it compiles it.
    [Theory]
    [InlineData("movie")]
    [InlineData("member")]
    public async Task EachLog_Watched_TripsNoEfCoreWarning(string log)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new(family.Dad, 5), new(family.Mom, 4));
        var everyWarningThrows = rewind.ContextsWith(warnings: warnings => warnings.Default(WarningBehavior.Throw));

        var failure = await Record.ExceptionAsync(() => NightsAsync(History(rewind, everyWarningThrows), log, halloween.Id, family.Mom, ct));

        Assert.Null(failure);
    }

    // NET-7: a screen that closes stops the read before it sends the database anything. EF Core logs each command it
    // sends, and logs none here.
    [Theory]
    [InlineData("movie")]
    [InlineData("member")]
    public async Task EachLog_Cancelled_ThrowsBeforeAskingTheDatabase(string log)
    {
        await using var rewind = new TempRewind();
        await rewind.StartAsync(TestContext.Current.CancellationToken);
        var entries = new ListLoggerProvider();
        using var logged = new LoggedContexts(rewind, entries);
        using var leaving = new CancellationTokenSource();
        await leaving.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => NightsAsync(History(rewind, logged), log, SaleParts.NoSuchId, SaleParts.NoSuchId, leaving.Token));

        Assert.Contains(entries.Entries, entry => entry.Category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)); // the log is EF Core's
        Assert.DoesNotContain(entries.Entries, entry => entry.Message.StartsWith("Executed DbCommand", StringComparison.Ordinal));
    }

    // Once the log is in, nothing is left to cancel, so the call answers.
    [Theory]
    [InlineData("movie")]
    [InlineData("member")]
    public async Task EachLog_CancelledOnceTheLogIsIn_StillAnswers(string log)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var family = await AddFamilyAsync(rewind, ct);
        var halloween = await AddHalloweenAsync(rewind, ct);
        await WatchAsync(rewind, Label, halloween, ct, new Watcher(family.Mom, 5));
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var cancelAfterTheRead = rewind.ContextsWith(new CancelAfterTheRead(leaving));

        var nights = await NightsAsync(History(rewind, cancelAfterTheRead), log, halloween.Id, family.Mom, leaving.Token);

        Assert.Equal([FirstNight], nights);
        Assert.True(leaving.IsCancellationRequested); // the interceptor fired
    }

    private static WatchHistory History(TempRewind rewind, IDbContextFactory<RewindDb>? dbFactory = null) =>
        new(dbFactory ?? rewind.DbFactory, rewind.Time);

    // TEST-4: SQLite promises no order to a read that doesn't ask for one, so a test of the order reads once as usual,
    // and once with such reads given backwards.
    private static WatchHistory History(TempRewind rewind, bool readBackwards) =>
        History(rewind, readBackwards ? rewind.ContextsWith(new BackwardsReads(), pooled: false) : rewind.DbFactory);

    // The nights on one of the two logs, in its order: the movie's or the member's.
    private static async Task<List<DateOnly>> NightsAsync(WatchHistory history, string log, int movieId, int memberId, CancellationToken cancellationToken) =>
        log switch
        {
            "movie" => [.. (await history.OfMovieAsync(movieId, cancellationToken)).Viewings.Select(viewing => viewing.Night)],
            "member" => [.. (await history.OfMemberAsync(memberId, cancellationToken)).Select(viewing => viewing.Night)],
            _ => throw new ArgumentOutOfRangeException(nameof(log), log, "No such log."),
        };

    // One movie in one sale, then back, with who watched.
    private static async Task WatchAsync(TempRewind rewind, string label, Movie picked, CancellationToken cancellationToken, params Watcher[] watchers)
    {
        await RentAsync(rewind, cancellationToken, (label, picked));
        await LogAsync(rewind, label, cancellationToken, watchers);
    }

    // Dad rents the movies in one sale at the real counter, each from the case with its label. Dad's card opens the
    // night, unless one is open.
    private static async Task RentAsync(TempRewind rewind, CancellationToken cancellationToken, params (string Label, Movie Picked)[] cases)
    {
        var counter = Counter(rewind);
        var sale = Assert.IsType<OpenedSale>((await counter.StartAsync(DadsCard, cancellationToken)).Sale);
        var items = new List<TicketItem>();
        foreach (var (label, picked) in cases)
        {
            var found = Assert.IsType<CaseToRent>((await counter.ScanCaseAsync(label, cancellationToken)).Case);
            items.Add(new TicketItem(found.CaseId, label, picked.Id, picked.Title, picked.Year, sale.RentalPriceCents));
        }

        rewind.Time.Advance(PastMidnight);
        var result = await counter.CompleteAsync(new Ticket(sale.Draw.MemberId, sale.Draw.BusinessDayId, items, [], Cash), cancellationToken);
        Assert.Equal(SaleStatus.Completed, result.Status);
    }

    // The case's scan at the real desk, then who watched, saved in the order given. A case that's back already, with
    // nobody on its log yet, is asked about again (ADR-0012). A minute goes by first, so no two cases come back at once.
    private static async Task LogAsync(TempRewind rewind, string label, CancellationToken cancellationToken, params Watcher[] watchers)
    {
        rewind.Time.Advance(AMinute);
        var rental = Assert.IsType<ReturnedRental>((await Desk(rewind).CheckInAsync(label, cancellationToken)).Rental);
        Assert.Equal(WatchLogStatus.Logged, await Desk(rewind).LogWhoWatchedAsync(rental.RentalItemId, watchers, cancellationToken));
    }

    private static async Task RetireAsync(TempRewind rewind, string label, CancellationToken cancellationToken)
    {
        await using var db = rewind.OpenDb();
        (await db.Cases.SingleAsync(c => c.StoreLabel == label, cancellationToken)).Status = CaseStatus.Retired;
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task NextNightAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        var closed = Assert.IsType<BusinessDayRow>((await Days(rewind).CloseAsync(cancellationToken)).Day);
        rewind.Time.SetUtcNow(new DateTimeOffset(closed.OpenedAt + AWeek));
    }

    private static CheckoutCounter Counter(TempRewind rewind) =>
        new(
            rewind.DbFactory,
            Roster(rewind),
            new LateFeeDraws(rewind.DbFactory, Days(rewind), rewind.Time, rewind.Random, NullLogger<LateFeeDraws>.Instance),
            new StorePrices(rewind.DbFactory, NullLogger<StorePrices>.Instance),
            rewind.Time,
            NullLogger<CheckoutCounter>.Instance);

    private static ReturnDesk Desk(TempRewind rewind) => new(rewind.DbFactory, Roster(rewind), rewind.Time, NullLogger<ReturnDesk>.Instance);

    private static BusinessDays Days(TempRewind rewind) => new(rewind.DbFactory, rewind.Time, NullLogger<BusinessDays>.Instance);

    private static MemberRoster Roster(TempRewind rewind) => new(rewind.DbFactory, NullLogger<MemberRoster>.Instance);

    // Dad rents. By Id the family runs Dad, Mom, ava, and the roster, which ignores case, puts ava first.
    private static async Task<Family> AddFamilyAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        await using var db = rewind.OpenDb();
        var dad = new Member { Name = "Dad", CardBarcode = DadsCard, Bag = ClearBag };
        var mom = new Member { Name = "Mom", CardBarcode = "MEM-002" };
        var ava = new Member { Name = "ava", CardBarcode = "MEM-003" };
        db.Members.AddRange(dad, mom, ava);
        await db.SaveChangesAsync(cancellationToken);
        return new Family(dad.Id, mom.Id, ava.Id);
    }

    // A new one for each test, so each database gets a row of its own.
    private static Movie Halloween() => new() { Title = "Halloween", Year = 1978 };

    // Halloween, in one case of its own.
    private static async Task<Movie> AddHalloweenAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        var halloween = Halloween();
        await AddCasesAsync(rewind, cancellationToken, (Label, [halloween]));
        return halloween;
    }

    // One context saves them all, so a movie in two of them is one row.
    private static async Task AddCasesAsync(TempRewind rewind, CancellationToken cancellationToken, params (string Label, Movie[] Movies)[] cases)
    {
        await using var db = rewind.OpenDb();
        foreach (var (label, movies) in cases)
        {
            var shelved = new Case { StoreLabel = label };
            Array.ForEach(movies, shelved.Movies.Add);
            db.Cases.Add(shelved);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    // One night on which the member rented the movie and watched it that many times.
    private static async Task AddViewingsAsync(TempRewind rewind, int count, Movie movie, int memberId, CancellationToken cancellationToken)
    {
        var now = rewind.Time.GetUtcNow().UtcDateTime;
        await using var db = rewind.OpenDb();
        var night = new BusinessDay { OpenedAt = now };
        db.BusinessDays.Add(night);
        await db.SaveChangesAsync(cancellationToken);
        var caseId = await db.CaseMovies.Where(held => held.MovieId == movie.Id).Select(held => held.CaseId).SingleAsync(cancellationToken);
        var items = Enumerable.Range(0, count).Select(_ => new RentalItem { CaseId = caseId, MovieId = movie.Id, ReturnedAt = now }).ToList();
        db.Rentals.AddRange(items.Select(item => new Rental { MemberId = memberId, BusinessDayId = night.Id, RentedAt = now, Items = { item } }));
        await db.SaveChangesAsync(cancellationToken);
        db.WatchLog.AddRange(items.Select(item => new Viewing { RentalItemId = item.Id, MemberId = memberId }));
        await db.SaveChangesAsync(cancellationToken);
    }

    // TEST-4: with a few rentals in, and ANALYZE's count of them, SQLite finds a rental item's people through the watch
    // log's index, which has them by member. Otherwise it reads the whole log, in the order it was saved, so a read that
    // didn't ask for that order would get it by luck.
    private static async Task CountTheTablesAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        await using var db = rewind.OpenDb();
        await db.Database.ExecuteSqlRawAsync("ANALYZE;", cancellationToken);
    }

    private sealed record Family(int Dad, int Mom, int Ava);
}
