using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rewind.Core.Catalog;
using Rewind.Core.Checkout;
using Rewind.Core.Data;
using Rewind.Core.Members;
using Rewind.Core.Metadata;
using Rewind.Core.MovieNights;
using Rewind.Core.Returns;
using Rewind.Core.Shelves;

namespace Rewind.Core.Tests.Catalog;

public sealed class CatalogSearchTests
{
    // TMDB's IDs, which name the thumbnails (SEC-5).
    private const int HalloweenId = 948;
    private const int JawsId = 578;
    private const int TrueLiesId = 36955;

    // An Id no shelf has: each test has a shelf or two.
    private const int NoSuchShelf = 999;

    // And an Id no movie has.
    private const int NoSuchMovie = 999;

    // TEST-4: the seed fixes every spin, so nothing here passes by luck.
    private const int Seed = 42;

    // Enough for each of a few movies that fit to win many times.
    private const int Spins = 300;

    // The same length, so only their bytes tell them apart.
    private static readonly byte[] HalloweenThumb = [0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x54];
    private static readonly byte[] HalloweenPoster = [0xFF, 0xD8, 0xFF, 0xE0, 0x03, 0x42];

    // Build Plan 4.1's Done when. True Lies is out tonight, so it's found but not on the shelf.
    [Fact]
    public async Task SearchAsync_ActorsName_FindsTheirMoviesWithTheOneOnTheShelfMarked()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", Movies = { Halloween() } },
            new Case { StoreLabel = "RV-00002", Status = CaseStatus.CheckedOut, Movies = { TrueLies() } },
            new Case { StoreLabel = "RV-00003", Movies = { Jaws() } });

        var found = await SearchFor(rewind).SearchAsync("Jamie Lee Curtis", null, null, null, null, ct);

        Assert.Equal(SearchStatus.Searched, found.Status);
        Assert.Equal([("Halloween", true), ("True Lies", false)], found.Hits.Select(hit => (hit.Title, hit.OnShelf)));
    }

    // Every field of the hit. Jaws is saved first, so Halloween's Id isn't 1, and it has no thumbnail saved.
    [Fact]
    public async Task SearchAsync_Movie_GivesItsIdTitleYearRatingAndShelf()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var halloween = Halloween();
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } }, new Case { StoreLabel = "RV-00002", Movies = { halloween } });

        var found = await SearchFor(rewind).SearchAsync("Halloween", null, null, null, null, ct);

        Assert.Equal(new MovieHit(halloween.Id, "Halloween", 1978, "R", OnShelf: true, Thumb: null), Assert.Single(found.Hits));
    }

    // Part of a word from the middle, so a match only at the start or the end isn't enough, and in capitals, so an
    // exact match of letter case isn't either: of Halloween's title, its director's name and a cast member's.
    [Theory]
    [InlineData("ALLOWE")]
    [InlineData("CARPENT")]
    [InlineData("PLEAS")]
    public async Task SearchAsync_PartOfATitleADirectorOrACastMember_FindsTheMovie(string text)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws(), Halloween(), TrueLies() } });

        var found = await SearchFor(rewind).SearchAsync(text, null, null, null, null, ct);

        Assert.Equal(["Halloween (1978)"], TitlesOf(found));
    }

    // Null, blank or only white space in every box is nothing typed or picked.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public async Task SearchAsync_NothingTypedOrPicked_ListsTheWholeCatalog(string? blank)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var horror = new Genre { TmdbId = 27, Name = "Horror" };
        var halloween = Halloween();
        halloween.Genres.Add(horror);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { TrueLies(), Jaws(), halloween } });

        var found = await SearchFor(rewind).SearchAsync(blank, blank, blank, blank, null, ct);

        Assert.Equal(["Halloween (1978)", "Jaws (1975)", "True Lies (1994)"], TitlesOf(found));
    }

    // Cleaned as a title typed in by hand is: a line break, such as one pasted in, is a space between the words.
    [Fact]
    public async Task SearchAsync_TextWithALineBreak_ReadsItAsASpace()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws(), Halloween(), TrueLies() } });

        var found = await SearchFor(rewind).SearchAsync("Jamie\nLee", null, null, null, null, ct);

        Assert.Equal(["Halloween (1978)", "True Lies (1994)"], TitlesOf(found));
    }

    // SEC-5: capped as a title typed in by hand is, so what's typed past the cap isn't looked for.
    [Fact]
    public async Task SearchAsync_TextPastTheCap_IsntLookedFor()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var longest = new string('A', TmdbClient.MaxNameLength);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { new Movie { Title = longest } } });

        var found = await SearchFor(rewind).SearchAsync(longest + " and more", null, null, null, null, ct);

        Assert.Equal([longest], found.Hits.Select(hit => hit.Title));
    }

    // DATA-13: each is matched as itself. As wildcards, 100% would find 1001 Nights too, and e_N File Name too. A
    // backslash left as the escape character would escape the pattern's closing %, and find only titles ending in %.
    [Theory]
    [InlineData("100%", "100% Wolf")]
    [InlineData("e_N", "File_Name")]
    [InlineData(@"\", @"Back\Slash")]
    public async Task SearchAsync_TypedWildcard_IsMatchedAsItself(string text, string title)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(
            rewind,
            ct,
            new Case
            {
                StoreLabel = "RV-00001",
                Movies =
                {
                    new Movie { Title = "100% Wolf" },
                    new Movie { Title = "1001 Nights" },
                    new Movie { Title = "File_Name" },
                    new Movie { Title = "File Name" },
                    new Movie { Title = @"Back\Slash" },
                },
            });

        var found = await SearchFor(rewind).SearchAsync(text, null, null, null, null, ct);

        Assert.Equal([title], found.Hits.Select(hit => hit.Title));
    }

    // The known limit, #100: SQLite's LIKE folds letter case for A to Z only, and never folds an accent. So Amélie is
    // found only when its é is typed as it is: the case of its other letters doesn't matter, but e and É aren't é.
    [Theory]
    [InlineData("amélie", true)]
    [InlineData("amelie", false)]
    [InlineData("AMÉLIE", false)]
    public async Task SearchAsync_AccentedTitle_IsFoundOnlyWithTheAccentInItsOwnCase(string text, bool isFound)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { new Movie { Title = "Amélie", Year = 2001 } } });

        var found = await SearchFor(rewind).SearchAsync(text, null, null, null, null, ct);

        string[] expected = isFound ? ["Amélie (2001)"] : [];
        Assert.Equal(expected, TitlesOf(found));
    }

    // Each filter alone narrows the whole catalog. The rating is read as a typed one is, so " pg " is PG.
    [Theory]
    [InlineData("Comedy", null, null, new[] { "Goosebumps 2: Haunted Halloween (2018)", "Halloween at the Hotel (2018)" })]
    [InlineData(null, "1978", null, new[] { "Halloween (1978)" })]
    [InlineData(null, null, " pg ", new[] { "Goosebumps 2: Haunted Halloween (2018)" })]
    public async Task SearchAsync_OneFilter_FindsWhatMatchesIt(string? genre, string? year, string? rating, string[] expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddHalloweenNightAsync(rewind, ct);

        var found = await SearchFor(rewind).SearchAsync(null, genre, year, rating, null, ct);

        Assert.Equal(expected, TitlesOf(found));
    }

    // The text alone finds four of the five, and each filter narrows those.
    [Theory]
    [InlineData("Horror", null, null, new[] { "Goosebumps 2: Haunted Halloween (2018)", "Halloween (1978)", "Halloween (2018)" })]
    [InlineData(null, "2018", null, new[] { "Goosebumps 2: Haunted Halloween (2018)", "Halloween (2018)", "Halloween at the Hotel (2018)" })]
    [InlineData(null, null, "R", new[] { "Halloween (1978)", "Halloween (2018)", "Halloween at the Hotel (2018)" })]
    public async Task SearchAsync_OneFilterAndText_FindsWhatMatchesBoth(string? genre, string? year, string? rating, string[] expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddHalloweenNightAsync(rewind, ct);

        var found = await SearchFor(rewind).SearchAsync("Halloween", genre, year, rating, null, ct);

        Assert.Equal(expected, TitlesOf(found));
    }

    // Each of the others misses just one of the text, the genre, the year and the rating, so a search that left any
    // one of them out would find that movie too.
    [Fact]
    public async Task SearchAsync_EveryFilterAndText_FindsWhatMatchesThemAll()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddHalloweenNightAsync(rewind, ct);

        var found = await SearchFor(rewind).SearchAsync("Halloween", "Horror", "2018", "R", null, ct);

        Assert.Equal(["Halloween (2018)"], TitlesOf(found));
    }

    // DATA-3: Home Movies' year, rating and genres are all unknown, so no filter matches it, and each still finds
    // Halloween.
    [Theory]
    [InlineData("Horror", null, null)]
    [InlineData(null, "1978", null)]
    [InlineData(null, null, "R")]
    public async Task SearchAsync_FilterOnWhatsUnknown_NeverMatchesIt(string? genre, string? year, string? rating)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var halloween = Halloween();
        halloween.Genres.Add(new Genre { TmdbId = 27, Name = "Horror" });
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { new Movie { Title = "Home Movies" }, halloween } });

        var found = await SearchFor(rewind).SearchAsync(null, genre, year, rating, null, ct);

        Assert.Equal(["Halloween (1978)"], TitlesOf(found));
    }

    // Read as EnterByHand reads a year, before the database is asked: NoDatabase throws if it's opened. Next year on
    // the register's calendar is 2027, so 2028 is a slip.
    [Theory]
    [InlineData("nineteen seventy-eight")]
    [InlineData("78")]
    [InlineData("2028")]
    public async Task SearchAsync_YearThatIsntOne_SaysSoAndAsksTheDatabaseNothing(string year)
    {
        await using var rewind = new TempRewind();

        var found = await SearchFor(rewind, new NoDatabase("The catalog search"))
            .SearchAsync("Halloween", null, year, null, null, TestContext.Current.CancellationToken);

        Assert.Equal((SearchStatus.NotAYear, 0, false), (found.Status, found.Hits.Count, found.MoreMatched));
    }

    // DATA-3: NR is TMDB's "No rating information", which Rewind keeps as unknown, so no movie is rated NR.
    [Theory]
    [InlineData("NR")]
    [InlineData("PG13")]
    [InlineData("TV-14")]
    public async Task SearchAsync_RatingThatIsntOne_SaysSoAndAsksTheDatabaseNothing(string rating)
    {
        await using var rewind = new TempRewind();

        var found = await SearchFor(rewind, new NoDatabase("The catalog search"))
            .SearchAsync("Halloween", null, null, rating, null, TestContext.Current.CancellationToken);

        Assert.Equal((SearchStatus.NotARating, 0, false), (found.Status, found.Hits.Count, found.MoreMatched));
    }

    // A movie whose only case is retired isn't ours any more.
    [Fact]
    public async Task SearchAsync_MovieWhoseOnlyCaseIsRetired_LeavesItOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", Status = CaseStatus.Retired, Movies = { Jaws() } },
            new Case { StoreLabel = "RV-00002", Movies = { Halloween() } });

        var found = await SearchFor(rewind).SearchAsync(null, null, null, null, null, ct);

        Assert.Equal(["Halloween (1978)"], TitlesOf(found));
    }

    [Fact]
    public async Task SearchAsync_MovieInNoCase_LeavesItOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, Jaws(), new Case { StoreLabel = "RV-00001", Movies = { Halloween() } });

        var found = await SearchFor(rewind).SearchAsync(null, null, null, null, null, ct);

        Assert.Equal(["Halloween (1978)"], TitlesOf(found));
    }

    [Fact]
    public async Task SearchAsync_MovieWithARetiredCaseAndOneOnTheShelf_IsOnTheShelf()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", Status = CaseStatus.Retired, Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", Movies = { jaws } });

        var found = await SearchFor(rewind).SearchAsync("Jaws", null, null, null, null, ct);

        Assert.True(Assert.Single(found.Hits).OnShelf);
    }

    // Such as two editions, one of them out tonight.
    [Fact]
    public async Task SearchAsync_MovieInTwoCases_IsOneHit()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", Status = CaseStatus.CheckedOut, Movies = { jaws } });

        var found = await SearchFor(rewind).SearchAsync("Jaws", null, null, null, null, ct);

        Assert.Equal(["Jaws (1975)"], TitlesOf(found));
    }

    // Arnold Schwarzenegger and Tom Arnold are both in True Lies.
    [Fact]
    public async Task SearchAsync_TextInTwoCastMembersNames_FindsTheirMovieOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { TrueLies() } });

        var found = await SearchFor(rewind).SearchAsync("Arnold", null, null, null, null, ct);

        Assert.Equal(["True Lies (1994)"], TitlesOf(found));
    }

    [Fact]
    public async Task SearchAsync_NothingTyped_ListsByTitleThenYearThenId()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var inOrder = await AddSixToSortAsync(rewind, ct);

        var found = await SearchFor(rewind).SearchAsync(null, null, null, null, null, ct);

        Assert.Equal(inOrder, found.Hits.Select(hit => hit.MovieId));
    }

    // TEST-4: SQLite never promised the order it reads rows in, so these contexts read them backwards, which SQLite does
    // only for a read with no ORDER BY. So this catches an order the code puts on the rows after the read, such as a
    // sort without the Id, which would give the two movies that share a title and a year the wrong way round. SQLite's
    // own ORDER BY gives tied rows in the order it reads them, Id order, either way, so no test here can show the Id
    // left out of it.
    [Fact]
    public async Task SearchAsync_NothingTypedReadBackwards_ListsInTheSameOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var inOrder = await AddSixToSortAsync(rewind, ct);

        var found = await SearchFor(rewind, rewind.ContextsWith(new BackwardsReads(), pooled: false)).SearchAsync(null, null, null, null, null, ct);

        Assert.Equal(inOrder, found.Hits.Select(hit => hit.MovieId));
    }

    // NET-12: the clerk sees the first in order, and is told more matched, so they can narrow the search.
    [Fact]
    public async Task SearchAsync_MoreMatchesThanItGives_GivesTheFirstAndSaysMoreMatched()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddNumberedAsync(rewind, CatalogSearch.MaxHits + 1, ct);

        var found = await SearchFor(rewind).SearchAsync(null, null, null, null, null, ct);

        Assert.Equal(NumberedTitles(CatalogSearch.MaxHits), found.Hits.Select(hit => hit.Title));
        Assert.True(found.MoreMatched);
    }

    [Fact]
    public async Task SearchAsync_AsManyMatchesAsItGives_GivesThemAllAndSaysNoMoreMatched()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddNumberedAsync(rewind, CatalogSearch.MaxHits, ct);

        var found = await SearchFor(rewind).SearchAsync(null, null, null, null, null, ct);

        Assert.Equal(NumberedTitles(CatalogSearch.MaxHits), found.Hits.Select(hit => hit.Title));
        Assert.False(found.MoreMatched);
    }

    // The thumbnail, not the register's bigger poster, which is saved too.
    [Fact]
    public async Task SearchAsync_MovieWithASavedThumbnail_GivesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween() } });
        await SaveAsync(rewind.Paths.Thumbs, HalloweenId, HalloweenThumb, ct);
        await SaveAsync(rewind.Paths.Posters, HalloweenId, HalloweenPoster, ct);

        var found = await SearchFor(rewind).SearchAsync("Halloween", null, null, null, null, ct);

        Assert.Equal(HalloweenThumb, Assert.Single(found.Hits).Thumb);
    }

    // GEN-7: such as a movie whose poster never downloaded, or one not downloaded again since a restore.
    [Fact]
    public async Task SearchAsync_MovieWithNoSavedThumbnail_GivesItWithoutOne()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween() } });

        var found = await SearchFor(rewind).SearchAsync("Halloween", null, null, null, null, ct);

        Assert.Null(Assert.Single(found.Hits).Thumb);
    }

    // GEN-7: a folder where the thumbnail should be can't be read, on Windows or on Linux. Posters says why in the log
    // (OBS-4).
    [Fact]
    public async Task SearchAsync_ThumbnailThatCantBeRead_GivesTheMovieWithoutItAndWarns()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween() } });
        Directory.CreateDirectory(Path.Combine(rewind.Paths.Thumbs, $"{HalloweenId}.jpg"));
        var log = new ListLogger<Posters>();

        var found = await SearchFor(rewind, postersLog: log).SearchAsync("Halloween", null, null, null, null, ct);

        Assert.Null(Assert.Single(found.Hits).Thumb);
        Assert.Equal(LogLevel.Warning, Assert.Single(log.Entries).Level);
    }

    // A movie entered by hand has no TMDB ID to name a thumbnail.
    [Fact]
    public async Task SearchAsync_MovieEnteredByHand_GivesItWithoutAThumbnail()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { new Movie { Title = "Home Movies" } } });

        var found = await SearchFor(rewind).SearchAsync("Home Movies", null, null, null, null, ct);

        Assert.Null(Assert.Single(found.Hits).Thumb);
    }

    // NET-7.
    [Fact]
    public async Task SearchAsync_Cancelled_Throws()
    {
        await using var rewind = new TempRewind();
        await rewind.StartAsync(TestContext.Current.CancellationToken);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SearchFor(rewind).SearchAsync("Halloween", null, null, null, null, cancelled.Token));
    }

    // NET-7: cancelled once the database has answered, so the thumbnail's read is what hears it.
    [Fact]
    public async Task SearchAsync_CancelledOnceTheDatabaseAnswered_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween() } });
        await SaveAsync(rewind.Paths.Thumbs, HalloweenId, HalloweenThumb, ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SearchFor(rewind, rewind.ContextsWith(new CancelAfterTheRead(cancel))).SearchAsync("Halloween", null, null, null, null, cancel.Token));

        Assert.True(cancel.IsCancellationRequested); // the interceptor fired
    }

    // The register's log keeps Microsoft's warnings, so a warning EF Core gave for the search would land in it after
    // every start, for nothing that's wrong. Here each warning throws, in contexts that compile the read afresh (see
    // EveryWarningThrows).
    [Fact]
    public async Task SearchAsync_EveryFilterAndText_TripsNoEfCoreWarning()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddHalloweenNightAsync(rewind, ct);

        var failure = await Record.ExceptionAsync(() => SearchFor(rewind, EveryWarningThrows(rewind)).SearchAsync("Halloween", "Horror", "2018", "R", null, ct));

        Assert.Null(failure);
    }

    // DATA-12: one statement, so the hits, whether each is on the shelf and whether more matched all come from one
    // moment. EF Core logs each command it runs.
    [Fact]
    public async Task SearchAsync_EveryFilterAndText_AsksTheDatabaseOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddHalloweenNightAsync(rewind, ct);
        var log = new ListLoggerProvider();
        using var logged = new LoggedContexts(rewind, log);

        await SearchFor(rewind, logged).SearchAsync("Halloween", "Horror", "2018", "R", null, ct);

        Assert.Single(log.Entries, entry => entry.Message.StartsWith("Executed DbCommand", StringComparison.Ordinal));
    }

    // A Staff Picks or seasonal shelf alone narrows the whole catalog to the movies on it. Halloween (2018) is on
    // another shelf, so a search that looked on every shelf, or on none, would find it too.
    [Fact]
    public async Task SearchAsync_ShelfAlone_FindsWhatsOnIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var spooky = await AddHalloweenNightOnShelvesAsync(rewind, ct);

        var found = await SearchFor(rewind).SearchAsync(null, null, null, null, spooky, ct);

        Assert.Equal(["Goosebumps 2: Haunted Halloween (2018)", "Halloween (1978)", "Halloween at the Hotel (2018)", "Hereditary (2018)"], TitlesOf(found));
    }

    // The text narrows what's on the shelf: Hereditary has no Halloween in its title. Halloween (2018) has, but it's on
    // another shelf.
    [Fact]
    public async Task SearchAsync_ShelfAndText_FindsWhatsOnItAndMatches()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var spooky = await AddHalloweenNightOnShelvesAsync(rewind, ct);

        var found = await SearchFor(rewind).SearchAsync("Halloween", null, null, null, spooky, ct);

        Assert.Equal(["Goosebumps 2: Haunted Halloween (2018)", "Halloween (1978)", "Halloween at the Hotel (2018)"], TitlesOf(found));
    }

    // Each filter narrows what's on the shelf by one of its four, and Halloween (2018) matches each filter, but it's on
    // another shelf.
    [Theory]
    [InlineData("Horror", null, null, new[] { "Goosebumps 2: Haunted Halloween (2018)", "Halloween (1978)", "Hereditary (2018)" })]
    [InlineData(null, "2018", null, new[] { "Goosebumps 2: Haunted Halloween (2018)", "Halloween at the Hotel (2018)", "Hereditary (2018)" })]
    [InlineData(null, null, "R", new[] { "Halloween (1978)", "Halloween at the Hotel (2018)", "Hereditary (2018)" })]
    public async Task SearchAsync_ShelfAndOneFilter_FindsWhatsOnItAndMatches(string? genre, string? year, string? rating, string[] expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var spooky = await AddHalloweenNightOnShelvesAsync(rewind, ct);

        var found = await SearchFor(rewind).SearchAsync(null, genre, year, rating, spooky, ct);

        Assert.Equal(expected, TitlesOf(found));
    }

    // Build Plan 4.2's Done when, as a search: The Nightmare Before Christmas sits on both the Halloween and the
    // Christmas shelves, so a search of either finds it, once, beside what's on that shelf alone.
    [Theory]
    [InlineData("Halloween", new[] { "Hocus Pocus (1993)", "The Nightmare Before Christmas (1993)" })]
    [InlineData("Christmas", new[] { "Elf (2003)", "The Nightmare Before Christmas (1993)" })]
    public async Task SearchAsync_MovieOnTwoShelves_IsFoundOnceOnEach(string shelf, string[] expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var nightmare = new Movie { Title = "The Nightmare Before Christmas", Year = 1993 };
        var hocusPocus = new Movie { Title = "Hocus Pocus", Year = 1993 };
        var elf = new Movie { Title = "Elf", Year = 2003 };
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { nightmare, hocusPocus, elf } });
        var halloween = await AddShelfAsync(rewind, "Halloween", ct, nightmare, hocusPocus);
        var christmas = await AddShelfAsync(rewind, "Christmas", ct, nightmare, elf);

        var found = await SearchFor(rewind).SearchAsync(null, null, null, null, shelf == "Halloween" ? halloween : christmas, ct);

        Assert.Equal(expected, TitlesOf(found));
    }

    // ADR-0015: a movie whose cases are all retired stays on its shelves, and no list shows it, as the search lists
    // only a movie with a case that isn't retired.
    [Fact]
    public async Task SearchAsync_ShelfWithAMovieWhoseOnlyCaseIsRetired_LeavesThatMovieOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        var halloween = Halloween();
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", Status = CaseStatus.Retired, Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", Movies = { halloween } });
        var scary = await AddShelfAsync(rewind, "Scary", ct, jaws, halloween);

        var found = await SearchFor(rewind).SearchAsync(null, null, null, null, scary, ct);

        Assert.Equal(["Halloween (1978)"], TitlesOf(found));
    }

    // A shelf is listed with nothing on it, such as a member's Staff Picks before their first pick, and a search of it
    // finds nothing, though the catalog has a movie.
    [Fact]
    public async Task SearchAsync_ShelfWithNothingOnIt_FindsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween() } });
        var empty = await AddShelfAsync(rewind, "Empty", ct);

        var found = await SearchFor(rewind).SearchAsync(null, null, null, null, empty, ct);

        Assert.Equal((SearchStatus.Searched, 0, false), (found.Status, found.Hits.Count, found.MoreMatched));
    }

    // NET-12: no movie is on a shelf that isn't there, so an Id no shelf has is searched as any shelf is, and finds
    // nothing, with no status and no read of its own. The catalog's one shelf has a movie on it.
    [Fact]
    public async Task SearchAsync_ShelfIdNoShelfHas_FindsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var halloween = Halloween();
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { halloween } });
        await AddShelfAsync(rewind, "Scary", ct, halloween);

        var found = await SearchFor(rewind).SearchAsync(null, null, null, null, NoSuchShelf, ct);

        Assert.Equal((SearchStatus.Searched, 0, false), (found.Status, found.Hits.Count, found.MoreMatched));
    }

    // As for the search with no shelf: each EF Core warning throws here, in contexts that compile the read afresh.
    [Fact]
    public async Task SearchAsync_EveryFilterTextAndShelf_TripsNoEfCoreWarning()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var spooky = await AddHalloweenNightOnShelvesAsync(rewind, ct);

        var failure = await Record.ExceptionAsync(() => SearchFor(rewind, EveryWarningThrows(rewind)).SearchAsync("Halloween", "Horror", "2018", "R", spooky, ct));

        Assert.Null(failure);
    }

    // DATA-12: the shelf is one more subquery of the one statement, as the genre is, with no read of its own.
    [Fact]
    public async Task SearchAsync_EveryFilterTextAndShelf_AsksTheDatabaseOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var spooky = await AddHalloweenNightOnShelvesAsync(rewind, ct);
        var log = new ListLoggerProvider();
        using var logged = new LoggedContexts(rewind, log);

        await SearchFor(rewind, logged).SearchAsync("Halloween", "Horror", "2018", "R", spooky, ct);

        Assert.Single(log.Entries, entry => entry.Message.StartsWith("Executed DbCommand", StringComparison.Ordinal));
    }

    // Only a listed movie's genres. True Lies is out tonight, so it's listed, but Tombstone's only case is retired,
    // Rocky is in no case, and no movie is a comedy. Halloween and Jaws are both horror, which is listed once.
    [Fact]
    public async Task ChoicesAsync_Collection_ListsEachListedMoviesGenresOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var horror = new Genre { TmdbId = 27, Name = "Horror" };
        var halloween = Halloween();
        halloween.Genres.Add(horror);
        var jaws = Jaws();
        jaws.Genres.Add(horror);
        jaws.Genres.Add(new Genre { TmdbId = 53, Name = "Thriller" });
        var trueLies = TrueLies();
        trueLies.Genres.Add(new Genre { TmdbId = 28, Name = "Action" });
        await AddInOrderAsync(
            rewind,
            ct,
            new Genre { TmdbId = 35, Name = "Comedy" },
            new Movie { Title = "Rocky", Year = 1976, Genres = { new Genre { TmdbId = 18, Name = "Drama" } } },
            new Case { StoreLabel = "RV-00001", Movies = { halloween } },
            new Case { StoreLabel = "RV-00002", Movies = { jaws } },
            new Case { StoreLabel = "RV-00003", Status = CaseStatus.CheckedOut, Movies = { trueLies } },
            new Case
            {
                StoreLabel = "RV-00004",
                Status = CaseStatus.Retired,
                Movies = { new Movie { Title = "Tombstone", Year = 1993, Genres = { new Genre { TmdbId = 37, Name = "Western" } } } },
            });

        var choices = await SearchFor(rewind).ChoicesAsync(ct);

        Assert.Equal(["Action", "Horror", "Thriller"], choices.Genres);
    }

    // Saved in the reverse of their order, so their Ids run against it. By character code, TV Movie would come before
    // Thriller.
    [Fact]
    public async Task ChoicesAsync_SeveralGenres_ListsThemAToZ()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        jaws.Genres.Add(new Genre { TmdbId = 10770, Name = "TV Movie" });
        jaws.Genres.Add(new Genre { TmdbId = 53, Name = "Thriller" });
        jaws.Genres.Add(new Genre { TmdbId = 878, Name = "Science Fiction" });
        jaws.Genres.Add(new Genre { TmdbId = 27, Name = "Horror" });
        jaws.Genres.Add(new Genre { TmdbId = 28, Name = "Action" });
        await AddInOrderAsync(rewind, ct, [.. jaws.Genres, new Case { StoreLabel = "RV-00001", Movies = { jaws } }]);

        var choices = await SearchFor(rewind).ChoicesAsync(ct);

        Assert.Equal(["Action", "Horror", "Science Fiction", "Thriller", "TV Movie"], choices.Genres);
    }

    // Only their TMDB IDs are unique, so two genres can have one name but for its letter case. Saved in the reverse of
    // their order by character code, so their Ids run against it.
    [Fact]
    public async Task ChoicesAsync_GenresThatDifferOnlyInLetterCase_ListsThemByCharacterCode()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var lowerCase = new Genre { TmdbId = 99, Name = "horror" };
        var capital = new Genre { TmdbId = 27, Name = "Horror" };
        var jaws = Jaws();
        jaws.Genres.Add(lowerCase);
        jaws.Genres.Add(capital);
        await AddInOrderAsync(rewind, ct, lowerCase, capital, new Case { StoreLabel = "RV-00001", Movies = { jaws } });

        var choices = await SearchFor(rewind).ChoicesAsync(ct);

        Assert.Equal(["Horror", "horror"], choices.Genres);
    }

    // The shelves are the ones ListTonightsAsync gives, in its order: the seasonal shelves in season on TempRewind's
    // October 23, by name, so not Christmas, then the members' Staff Picks. Saved in the reverse of that order, so their
    // Ids run against it, and a sort of the names alone would mix the two kinds.
    [Fact]
    public async Task ChoicesAsync_SeveralShelves_GivesTonightsInTheirOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(
            rewind,
            ct,
            new Shelf { Member = new Member { Name = "Mom", CardBarcode = "MEM-002" } },
            new Shelf { Member = new Member { Name = "Dad", CardBarcode = "MEM-001" } },
            new Shelf { Name = "Spooky Season", FromMonth = 10, FromDay = 1, ToMonth = 11, ToDay = 2 },
            new Shelf { Name = "Halloween", FromMonth = 10, FromDay = 1, ToMonth = 10, ToDay = 31 },
            new Shelf { Name = "Christmas", FromMonth = 12, FromDay = 1, ToMonth = 12, ToDay = 25 });

        var choices = await SearchFor(rewind).ChoicesAsync(ct);

        Assert.Equal(["Halloween", "Spooky Season", "Dad's Staff Picks", "Mom's Staff Picks"], choices.Shelves.Select(shelf => shelf.Name));
        Assert.Equal(await ShelvesFor(rewind, rewind.DbFactory).ListTonightsAsync(ct), choices.Shelves);
    }

    // The members are the ones ListAsync gives, in its order: by name, whatever its letter case, so ava is first.
    // Grandpa has been deactivated, and is there all the same, since what Grandpa watched is still the family's history.
    // Saved in another order, so their Ids run against it.
    [Fact]
    public async Task ChoicesAsync_SeveralMembers_GivesThemAllInTheRostersOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(
            rewind,
            ct,
            new Member { Name = "Mom", CardBarcode = "MEM-002" },
            new Member { Name = "Grandpa", CardBarcode = "MEM-004", IsActive = false },
            new Member { Name = "Dad", CardBarcode = "MEM-001" },
            new Member { Name = "ava", CardBarcode = "MEM-003" });

        var choices = await SearchFor(rewind).ChoicesAsync(ct);

        Assert.Equal([("ava", true), ("Dad", true), ("Grandpa", false), ("Mom", true)], choices.Members.Select(member => (member.Name, member.IsActive)));
        Assert.Equal(await RosterFor(rewind.DbFactory).ListAsync(ct), choices.Members);
    }

    // NET-7: the call hands its token on to its first read, the genres', so a screen that closes stops it before it sends
    // the database anything. The shelves' read would throw too, but by then the genres would have been read. EF Core logs
    // each command it sends, and logs none here.
    [Fact]
    public async Task ChoicesAsync_Cancelled_ThrowsBeforeAskingTheDatabase()
    {
        await using var rewind = new TempRewind();
        await rewind.StartAsync(TestContext.Current.CancellationToken);
        var log = new ListLoggerProvider();
        using var logged = new LoggedContexts(rewind, log);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SearchFor(rewind, logged).ChoicesAsync(cancelled.Token));

        Assert.Contains(log.Entries, entry => entry.Category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)); // the log is EF Core's
        Assert.DoesNotContain(log.Entries, entry => entry.Message.StartsWith("Executed DbCommand", StringComparison.Ordinal));
    }

    // NET-7: tonight's shelves hear the token too, so a screen that closes once the genres are in still stops the call. The
    // roster's read would throw too, but by then the shelves would have been read.
    [Fact]
    public async Task ChoicesAsync_CancelledOnceTheGenresAreIn_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var cancelAfterTheGenres = new CancelAfterTheRead(cancel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SearchFor(rewind, rewind.ContextsWith(cancelAfterTheGenres)).ChoicesAsync(cancel.Token));

        Assert.True(cancel.IsCancellationRequested); // the interceptor fired
        Assert.Equal(1, cancelAfterTheGenres.ReadsDone); // the genres' alone
    }

    // NET-7: and so does the roster. Four reads come before its own: the genres, the open night, the seasonal shelves and
    // the Staff Picks.
    [Fact]
    public async Task ChoicesAsync_CancelledOnceTheShelvesAreIn_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var cancelAfterTheShelves = rewind.ContextsWith(new CancelAfterTheRead(cancel, reads: 4));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SearchFor(rewind, cancelAfterTheShelves).ChoicesAsync(cancel.Token));

        Assert.True(cancel.IsCancellationRequested); // the interceptor fired
    }

    // As for the search: each EF Core warning throws here, in contexts that compile the genres' read, the shelves' and the
    // roster's afresh.
    [Fact]
    public async Task ChoicesAsync_Collection_TripsNoEfCoreWarning()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddHalloweenNightAsync(rewind, ct);

        var failure = await Record.ExceptionAsync(() => SearchFor(rewind, EveryWarningThrows(rewind)).ChoicesAsync(ct));

        Assert.Null(failure);
    }

    // Build Plan 4.3's Done when, over many spins. Casper runs exactly 100 minutes. The Sandlot runs a minute more,
    // Clueless is PG-13, and nobody knows Flubber's runtime or School Play's rating (DATA-3), so none of those four
    // ever wins, and none of their titles goes by.
    [Fact]
    public async Task SpinAsync_SchoolNight_LandsOnEveryMovieThatFitsAndShowsNoOther()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddSchoolNightAsync(rewind, ct);
        var search = SearchFor(rewind);

        var spins = await SpinManyAsync(() => search.SpinAsync(null, "100", "PG", null, null, ct));

        string[] fits = ["Casper (1995)", "Hocus Pocus (1993)", "The Lion King (1994)"];
        Assert.All(spins, spin => Assert.Equal(SpinStatus.Landed, spin.Status));
        Assert.Equal(fits, PicksOf(spins));
        Assert.Equal(fits, ShownIn(spins));
    }

    // Each limit alone. The reel goes round and round the movies that fit when they're fewer than it holds, so one spin
    // shows every movie that could win. The minutes and the rating are read as typed ones are, so " pg " is PG.
    [Theory]
    [InlineData("Comedy", null, null, new[] { "Casper (1995)", "Clueless (1995)", "Flubber (1997)", "Hocus Pocus (1993)", "School Play", "The Sandlot (1993)" })]
    [InlineData(null, " 100 ", null, new[] { "Casper (1995)", "Clueless (1995)", "Hocus Pocus (1993)", "School Play", "The Lion King (1994)" })]
    [InlineData(null, null, " pg ", new[] { "Casper (1995)", "Flubber (1997)", "Hocus Pocus (1993)", "The Lion King (1994)", "The Sandlot (1993)" })]
    public async Task SpinAsync_OneLimit_ShowsWhatFitsIt(string? genre, string? mostMinutes, string? highestRating, string[] expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddSchoolNightAsync(rewind, ct);

        var spin = await SearchFor(rewind).SpinAsync(genre, mostMinutes, highestRating, null, null, ct);

        Assert.Equal(expected, ShownIn([spin]));
    }

    // Hocus Pocus is on another shelf, so a spin that looked on every shelf, or on none, would show it too.
    [Fact]
    public async Task SpinAsync_ShelfAlone_ShowsWhatsOnIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var schoolNight = await AddSchoolNightAsync(rewind, ct);

        var spin = await SearchFor(rewind).SpinAsync(null, null, null, schoolNight, null, ct);

        Assert.Equal(["Casper (1995)", "Clueless (1995)", "Flubber (1997)", "School Play", "The Lion King (1994)", "The Sandlot (1993)"], ShownIn([spin]));
    }

    // Each of the others misses just one of the genre, the minutes, the rating and the shelf, so a spin that left any
    // one of them out would show that movie too. Only Casper fits them all, so its title is the only one.
    [Fact]
    public async Task SpinAsync_EveryLimit_LandsOnTheOneMovieThatFitsThemAll()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var schoolNight = await AddSchoolNightAsync(rewind, ct);

        var spin = await SearchFor(rewind).SpinAsync("Comedy", "100", "PG", schoolNight, null, ct);

        Assert.Equal(("Casper", 1995), (spin.Pick?.Title, spin.Pick?.Year));
        Assert.Equal([new ReelTitle("Casper", 1995)], spin.Reel);
    }

    // Null, blank or only white space in every box is no limit, so every movie on the shelf goes by, with those whose
    // runtime or rating isn't known among them (DATA-3).
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SpinAsync_NoLimit_ShowsEveryMovieOnTheShelf(string? blank)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddSchoolNightAsync(rewind, ct);

        var spin = await SearchFor(rewind).SpinAsync(blank, blank, blank, null, null, ct);

        Assert.Equal(
            ["Casper (1995)", "Clueless (1995)", "Flubber (1997)", "Hocus Pocus (1993)", "School Play", "The Lion King (1994)", "The Sandlot (1993)"],
            ShownIn([spin]));
    }

    // DATA-3: an unknown is out only while there's a cap on it. This one was typed in by hand with nothing but a title.
    [Fact]
    public async Task SpinAsync_NoCap_CanLandOnAMovieWithNoRuntimeAndNoRating()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var homeMovies = new Movie { Title = "Home Movies" };
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { homeMovies } });

        var spin = await SearchFor(rewind).SpinAsync(null, null, null, null, null, ct);

        Assert.Equal(new SpinPick(homeMovies.Id, "Home Movies", Year: null, RuntimeMinutes: null, Rating: null, Poster: null), spin.Pick);
    }

    // Every field of the pick. Jaws is saved first, so Halloween's Id isn't 1, and it's out tonight, so it can't win.
    [Fact]
    public async Task SpinAsync_Movie_GivesItsIdTitleYearRuntimeAndRating()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var halloween = Halloween();
        halloween.RuntimeMinutes = 91;
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", Status = CaseStatus.CheckedOut, Movies = { Jaws() } },
            new Case { StoreLabel = "RV-00002", Movies = { halloween } });

        var spin = await SearchFor(rewind).SpinAsync(null, null, null, null, null, ct);

        Assert.Equal(new SpinPick(halloween.Id, "Halloween", 1978, 91, "R", Poster: null), spin.Pick);
    }

    // Two movies' titles take turns until the reel is full, and with more movies than it holds, some don't go by.
    [Theory]
    [InlineData(2)]
    [InlineData(Spinner.ReelLength + 1)]
    public async Task SpinAsync_TwoMoviesOrMore_FillsTheReelAndEndsWithThePick(int movies)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddNumberedAsync(rewind, movies, ct);

        var spin = await SearchFor(rewind).SpinAsync(null, null, null, null, null, ct);

        Assert.Equal(Spinner.ReelLength, spin.Reel.Count);
        Assert.Equal(spin.Pick?.Title, spin.Reel[^1].Title);
    }

    // A search stops at its first 50 hits, but a spin takes in every movie that fits, or the rest could never win.
    [Fact]
    public async Task SpinAsync_MoreMoviesThanASearchGives_LeavesNoneOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var movies = CatalogSearch.MaxHits + 2;
        await AddNumberedAsync(rewind, movies, ct);
        var search = SearchFor(rewind);

        var spins = await SpinManyAsync(() => search.SpinAsync(null, null, null, null, null, ct));

        Assert.Equal(NumberedTitles(movies), ShownIn(spins));
    }

    // Only a movie with a case on the shelf can win, and Jaws' one case isn't there.
    [Theory]
    [InlineData(CaseStatus.CheckedOut)]
    [InlineData(CaseStatus.Retired)]
    public async Task SpinAsync_MovieWhoseOnlyCaseIsOutOrRetired_LeavesItOut(CaseStatus status)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", Status = status, Movies = { Jaws() } },
            new Case { StoreLabel = "RV-00002", Movies = { Halloween() } });

        var spin = await SearchFor(rewind).SpinAsync(null, null, null, null, null, ct);

        Assert.Equal(["Halloween (1978)"], ShownIn([spin]));
    }

    [Fact]
    public async Task SpinAsync_MovieInNoCase_LeavesItOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, Jaws(), new Case { StoreLabel = "RV-00001", Movies = { Halloween() } });

        var spin = await SearchFor(rewind).SpinAsync(null, null, null, null, null, ct);

        Assert.Equal(["Halloween (1978)"], ShownIn([spin]));
    }

    // One copy is still there to rent.
    [Theory]
    [InlineData(CaseStatus.CheckedOut)]
    [InlineData(CaseStatus.Retired)]
    public async Task SpinAsync_MovieWithOneCaseOutOrRetiredAndOneOnTheShelf_CanLandOnIt(CaseStatus status)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", Status = status, Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", Movies = { jaws } });

        var spin = await SearchFor(rewind).SpinAsync(null, null, null, null, null, ct);

        Assert.Equal("Jaws", spin.Pick?.Title);
    }

    // Two copies of one movie are still one movie, so each of these two wins about half the time. Counted once a case,
    // Jaws would win two spins in three, 200 of them.
    [Fact]
    public async Task SpinAsync_MovieInTwoCasesOnTheShelf_IsNoLikelierThanAnother()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", Movies = { jaws } },
            new Case { StoreLabel = "RV-00003", Movies = { Halloween() } });
        var search = SearchFor(rewind);

        var spins = await SpinManyAsync(() => search.SpinAsync(null, null, null, null, null, ct));

        Assert.InRange(spins.Count(spin => spin.Pick?.Title == "Jaws"), 120, 180);
    }

    // A box set is one case, and any of its movies can win.
    [Fact]
    public async Task SpinAsync_BoxSetOnTheShelf_CanLandOnEachOfItsMovies()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween(), Jaws(), TrueLies() } });
        var search = SearchFor(rewind);

        var spins = await SpinManyAsync(() => search.SpinAsync(null, null, null, null, null, ct));

        Assert.Equal(["Halloween (1978)", "Jaws (1975)", "True Lies (1994)"], PicksOf(spins));
    }

    // NET-12: an answer, not a failure, so the clerk can loosen a limit. No movie here is known to run a minute or less.
    [Fact]
    public async Task SpinAsync_NothingFits_SaysSoWithNoPickAndNoReel()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddSchoolNightAsync(rewind, ct);

        var spin = await SearchFor(rewind).SpinAsync(null, "1", null, null, null, ct);

        Assert.Equal((SpinStatus.NothingFits, null, 0), (spin.Status, spin.Pick, spin.Reel.Count));
    }

    // NET-12: no movie is on a shelf that isn't there, though both of the shelves there are have movies.
    [Fact]
    public async Task SpinAsync_ShelfIdNoShelfHas_SaysNothingFits()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddSchoolNightAsync(rewind, ct);

        var spin = await SearchFor(rewind).SpinAsync(null, null, null, NoSuchShelf, null, ct);

        Assert.Equal((SpinStatus.NothingFits, null, 0), (spin.Status, spin.Pick, spin.Reel.Count));
    }

    // Read as EnterByHand reads a runtime, before the database is asked: NoDatabase throws if it's opened.
    [Theory]
    [InlineData("0")]
    [InlineData("601")]
    [InlineData("1h")]
    [InlineData("9.5")]
    [InlineData("-5")]
    public async Task SpinAsync_MinutesThatArentARuntime_SaysSoAndAsksTheDatabaseNothing(string mostMinutes)
    {
        await using var rewind = new TempRewind();

        var spin = await SearchFor(rewind, new NoDatabase("The catalog search"))
            .SpinAsync(null, mostMinutes, null, null, null, TestContext.Current.CancellationToken);

        Assert.Equal((SpinStatus.NotARuntime, null, 0), (spin.Status, spin.Pick, spin.Reel.Count));
    }

    // Read as a search's rating is. DATA-3: no movie is rated NR, and a cap that isn't a rating mustn't let everything
    // in.
    [Theory]
    [InlineData("NR")]
    [InlineData("PG13")]
    [InlineData("TV-14")]
    public async Task SpinAsync_RatingThatIsntOne_SaysSoAndAsksTheDatabaseNothing(string highestRating)
    {
        await using var rewind = new TempRewind();

        var spin = await SearchFor(rewind, new NoDatabase("The catalog search"))
            .SpinAsync(null, null, highestRating, null, null, TestContext.Current.CancellationToken);

        Assert.Equal((SpinStatus.NotARating, null, 0), (spin.Status, spin.Pick, spin.Reel.Count));
    }

    // Spin after spin, each told where the last one landed, as the clerk presses it again and again. With two movies
    // that fit, each spin lands on the other one.
    [Fact]
    public async Task SpinAsync_ToldTheLastPick_NeverLandsOnItWhileAnotherFits()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween(), Jaws() } });
        var search = SearchFor(rewind);
        int? lastPick = null;

        var spins = await SpinManyAsync(async () =>
        {
            var spin = await search.SpinAsync(null, null, null, null, lastPick, ct);
            lastPick = spin.Pick?.MovieId;
            return spin;
        });

        var picks = spins.ConvertAll(spin => spin.Pick?.Title);
        Assert.DoesNotContain(picks.Zip(picks.Skip(1)), pair => pair.First == pair.Second);
    }

    [Fact]
    public async Task SpinAsync_LastPickIsTheOnlyMovieThatFits_LandsOnItAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var halloween = Halloween();
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { halloween } });

        var spin = await SearchFor(rewind).SpinAsync(null, null, null, null, halloween.Id, ct);

        Assert.Equal((SpinStatus.Landed, halloween.Id), (spin.Status, spin.Pick?.MovieId));
    }

    // Jaws was checked out after the last spin landed on it, so it can't win anyway, and the spin goes just as it would
    // with no last pick.
    [Fact]
    public async Task SpinAsync_LastPickThatNoLongerFits_ChangesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", Status = CaseStatus.CheckedOut, Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", Movies = { Halloween(), TrueLies() } });
        var withNoLastPick = await SearchFor(rewind, random: new Random(Seed)).SpinAsync(null, null, null, null, null, ct);

        var spin = await SearchFor(rewind, random: new Random(Seed)).SpinAsync(null, null, null, null, jaws.Id, ct);

        Assert.Equal(withNoLastPick.Pick, spin.Pick);
        Assert.Equal(withNoLastPick.Reel, spin.Reel);
    }

    // The register's size, not the smaller thumbnail, which is saved too.
    [Fact]
    public async Task SpinAsync_MovieWithASavedPoster_GivesItAtTheRegistersSize()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween() } });
        await SaveAsync(rewind.Paths.Posters, HalloweenId, HalloweenPoster, ct);
        await SaveAsync(rewind.Paths.Thumbs, HalloweenId, HalloweenThumb, ct);

        var spin = await SearchFor(rewind).SpinAsync(null, null, null, null, null, ct);

        Assert.Equal(HalloweenPoster, spin.Pick?.Poster);
    }

    // GEN-7: such as when only the thumbnail downloaded, which is too small to stand in for it.
    [Fact]
    public async Task SpinAsync_MovieWithNoSavedPoster_LandsOnItWithoutOne()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween() } });
        await SaveAsync(rewind.Paths.Thumbs, HalloweenId, HalloweenThumb, ct);

        var spin = await SearchFor(rewind).SpinAsync(null, null, null, null, null, ct);

        Assert.Equal(("Halloween", null), (spin.Pick?.Title, spin.Pick?.Poster));
    }

    // GEN-7: a folder where each poster should be can't be read, on Windows or on Linux, and Posters says so in the log
    // (OBS-4). Three movies fit, and there's one warning, since the pick's poster is the only one read.
    [Fact]
    public async Task SpinAsync_PosterThatCantBeRead_LandsWithoutItAndWarnsOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween(), Jaws(), TrueLies() } });
        foreach (var tmdbId in new[] { HalloweenId, JawsId, TrueLiesId })
        {
            Directory.CreateDirectory(Path.Combine(rewind.Paths.Posters, $"{tmdbId}.jpg"));
        }

        var log = new ListLogger<Posters>();

        var spin = await SearchFor(rewind, postersLog: log).SpinAsync(null, null, null, null, null, ct);

        Assert.Equal((SpinStatus.Landed, null), (spin.Status, spin.Pick?.Poster));
        Assert.Equal(LogLevel.Warning, Assert.Single(log.Entries).Level);
    }

    // TEST-4: a seeded Random spins the same way every time, since the movies are read in order of their Ids. SQLite
    // promises no order to a read that doesn't ask for one, so in one of these the second spin's contexts give such a
    // read backwards.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpinAsync_SameSeed_GivesTheSameSpin(bool readBackwards)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddNumberedAsync(rewind, Spinner.ReelLength + 1, ct);
        var contexts = readBackwards ? rewind.ContextsWith(new BackwardsReads(), pooled: false) : rewind.DbFactory;
        var first = await SearchFor(rewind, random: new Random(Seed)).SpinAsync(null, null, null, null, null, ct);

        var again = await SearchFor(rewind, contexts, random: new Random(Seed)).SpinAsync(null, null, null, null, null, ct);

        Assert.Equal(first.Pick, again.Pick);
        Assert.Equal(first.Reel, again.Reel);
    }

    // DATA-12: one statement, so the pick and the titles that go by come from one moment, and nothing is written.
    [Fact]
    public async Task SpinAsync_EveryLimit_AsksTheDatabaseOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var schoolNight = await AddSchoolNightAsync(rewind, ct);
        var log = new ListLoggerProvider();
        using var logged = new LoggedContexts(rewind, log);

        await SearchFor(rewind, logged).SpinAsync("Comedy", "100", "PG", schoolNight, null, ct);

        Assert.Single(log.Entries, entry => entry.Message.StartsWith("Executed DbCommand", StringComparison.Ordinal));
    }

    // As for the search: each EF Core warning throws here, in contexts that compile the read afresh.
    [Fact]
    public async Task SpinAsync_EveryLimit_TripsNoEfCoreWarning()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var schoolNight = await AddSchoolNightAsync(rewind, ct);

        var failure = await Record.ExceptionAsync(() => SearchFor(rewind, EveryWarningThrows(rewind)).SpinAsync("Comedy", "100", "PG", schoolNight, null, ct));

        Assert.Null(failure);
    }

    // NET-7: a screen that closes stops the spin before it sends the database anything. EF Core logs each command it
    // sends, and logs none here.
    [Fact]
    public async Task SpinAsync_Cancelled_ThrowsBeforeAskingTheDatabase()
    {
        await using var rewind = new TempRewind();
        await rewind.StartAsync(TestContext.Current.CancellationToken);
        var log = new ListLoggerProvider();
        using var logged = new LoggedContexts(rewind, log);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SearchFor(rewind, logged).SpinAsync(null, null, null, null, null, cancelled.Token));

        Assert.Contains(log.Entries, entry => entry.Category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)); // the log is EF Core's
        Assert.DoesNotContain(log.Entries, entry => entry.Message.StartsWith("Executed DbCommand", StringComparison.Ordinal));
    }

    // NET-7: cancelled once the database has answered, so the poster's read is what hears it.
    [Fact]
    public async Task SpinAsync_CancelledOnceTheDatabaseAnswered_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween() } });
        await SaveAsync(rewind.Paths.Posters, HalloweenId, HalloweenPoster, ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SearchFor(rewind, rewind.ContextsWith(new CancelAfterTheRead(cancel))).SpinAsync(null, null, null, null, null, cancel.Token));

        Assert.True(cancel.IsCancellationRequested); // the interceptor fired
    }

    // The shelves are the ones ListMovieShelvesAsync gives, and the watch log is the one OfMovieAsync gives. Dad rented
    // Halloween and gave it 5 stars, and it sits on the Halloween shelf and not on Dad's. Jaws is saved first, so
    // Halloween's Id isn't 1.
    [Fact]
    public async Task OpenMovieAsync_MovieOnAShelfAndWatched_GivesItsShelvesAndItsWatchLog()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var now = rewind.Time.GetUtcNow().UtcDateTime;
        var halloween = Halloween();
        var rented = new Case { StoreLabel = "RV-00002", Movies = { halloween } };
        var dad = new Member { Name = "Dad", CardBarcode = "MEM-001" };
        var night = new BusinessDay { OpenedAt = now };
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } }, rented, new Shelf { Member = dad }, night);
        await AddShelfAsync(rewind, "Halloween", ct, halloween);
        var item = new RentalItem { CaseId = rented.Id, MovieId = halloween.Id, ReturnedAt = now };
        await AddInOrderAsync(rewind, ct, new Rental { MemberId = dad.Id, BusinessDayId = night.Id, RentedAt = now, Items = { item } });
        await AddInOrderAsync(rewind, ct, new Viewing { RentalItemId = item.Id, MemberId = dad.Id, Stars = 5 });

        var opened = await SearchFor(rewind).OpenMovieAsync(halloween.Id, ct);

        Assert.Equal([("Halloween", true), ("Dad's Staff Picks", false)], opened.Shelves.Select(shelf => (shelf.Name, shelf.HasTheMovie)));
        Assert.Equal(await ShelvesFor(rewind, rewind.DbFactory).ListMovieShelvesAsync(halloween.Id, ct), opened.Shelves);
        Assert.Equal([("Dad", 5)], opened.History.Viewings.Select(viewing => (viewing.Member, viewing.Stars)));
        Assert.Equal((await HistoryFor(rewind, rewind.DbFactory).OfMovieAsync(halloween.Id, ct)).Viewings, opened.History.Viewings);
    }

    // Rewind never deletes a movie, so an Id no movie has is a bug, and the shelves' read refuses it. To the watch log
    // alone, it's only a movie nobody has watched.
    [Fact]
    public async Task OpenMovieAsync_MovieThatIsntThere_IsABug()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);

        var bug = await Assert.ThrowsAsync<InvalidOperationException>(() => SearchFor(rewind).OpenMovieAsync(NoSuchMovie, ct));

        Assert.StartsWith("No movie has Id 999,", bug.Message, StringComparison.Ordinal);
    }

    // NET-7: a screen that closes stops the call before it sends the database anything. EF Core logs each command it
    // sends, and logs none here.
    [Fact]
    public async Task OpenMovieAsync_Cancelled_ThrowsBeforeAskingTheDatabase()
    {
        await using var rewind = new TempRewind();
        await rewind.StartAsync(TestContext.Current.CancellationToken);
        var log = new ListLoggerProvider();
        using var logged = new LoggedContexts(rewind, log);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SearchFor(rewind, logged).OpenMovieAsync(NoSuchMovie, cancelled.Token));

        Assert.Contains(log.Entries, entry => entry.Category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)); // the log is EF Core's
        Assert.DoesNotContain(log.Entries, entry => entry.Message.StartsWith("Executed DbCommand", StringComparison.Ordinal));
    }

    // NET-7: the watch log hears the token too. Three reads come before its own: the movie, the seasonal shelves and the
    // Staff Picks.
    [Fact]
    public async Task OpenMovieAsync_CancelledOnceTheShelvesAreIn_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var halloween = Halloween();
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { halloween } });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var cancelAfterTheShelves = rewind.ContextsWith(new CancelAfterTheRead(cancel, reads: 3));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SearchFor(rewind, cancelAfterTheShelves).OpenMovieAsync(halloween.Id, cancel.Token));

        Assert.True(cancel.IsCancellationRequested); // the interceptor fired
    }

    // The shelves, the roster and the watch history read the same contexts as the search, so what a test gives those, such
    // as a log, covers them all. A test that compares two spins gives each a new Random with the same seed.
    private static CatalogSearch SearchFor(
        TempRewind rewind, IDbContextFactory<RewindDb>? dbFactory = null, ILogger<Posters>? postersLog = null, Random? random = null)
    {
        var contexts = dbFactory ?? rewind.DbFactory;
        var posters = new Posters(Options.Create(rewind.Paths), postersLog ?? NullLogger<Posters>.Instance);
        return new(
            contexts,
            ShelvesFor(rewind, contexts),
            RosterFor(contexts),
            HistoryFor(rewind, contexts),
            posters,
            rewind.Time,
            random ?? rewind.Random);
    }

    private static DisplayShelves ShelvesFor(TempRewind rewind, IDbContextFactory<RewindDb> contexts) =>
        new(contexts, new BusinessDays(contexts, rewind.Time, NullLogger<BusinessDays>.Instance), rewind.Time, NullLogger<DisplayShelves>.Instance);

    private static MemberRoster RosterFor(IDbContextFactory<RewindDb> contexts) => new(contexts, NullLogger<MemberRoster>.Instance);

    private static WatchHistory HistoryFor(TempRewind rewind, IDbContextFactory<RewindDb> contexts) => new(contexts, rewind.Time);

    // A new one for each test, so each database gets rows of its own.
    private static Movie Halloween() => new()
    {
        TmdbId = HalloweenId,
        Title = "Halloween",
        Year = 1978,
        Rating = "R",
        Director = "John Carpenter",
        Cast = { Actor("Donald Pleasence", 0), Actor("Jamie Lee Curtis", 1) },
    };

    private static Movie Jaws() => new()
    {
        TmdbId = JawsId,
        Title = "Jaws",
        Year = 1975,
        Rating = "PG",
        Director = "Steven Spielberg",
        Cast = { Actor("Roy Scheider", 0), Actor("Robert Shaw", 1) },
    };

    private static Movie TrueLies() => new()
    {
        TmdbId = TrueLiesId,
        Title = "True Lies",
        Year = 1994,
        Rating = "R",
        Director = "James Cameron",
        Cast = { Actor("Arnold Schwarzenegger", 0), Actor("Jamie Lee Curtis", 1), Actor("Tom Arnold", 2) },
    };

    private static CastMember Actor(string name, int billingOrder) => new() { Name = name, BillingOrder = billingOrder };

    // Halloween (2018) is the only one of these that has Halloween in its title, is a horror movie, came out in 2018
    // and is rated R. Each of the others misses just one of those.
    private static async Task AddHalloweenNightAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        var horror = new Genre { TmdbId = 27, Name = "Horror" };
        var comedy = new Genre { TmdbId = 35, Name = "Comedy" };
        await AddInOrderAsync(
            rewind,
            cancellationToken,
            new Case
            {
                StoreLabel = "RV-00001",
                Movies =
                {
                    Titled("Halloween", 2018, "R", horror),
                    Titled("Hereditary", 2018, "R", horror),
                    Titled("Halloween at the Hotel", 2018, "R", comedy),
                    Titled("Halloween", 1978, "R", horror),
                    Titled("Goosebumps 2: Haunted Halloween", 2018, "PG", comedy, horror),
                },
            });
    }

    private static Movie Titled(string title, int year, string rating, params Genre[] genres)
    {
        var movie = new Movie { Title = title, Year = year, Rating = rating };
        foreach (var genre in genres)
        {
            movie.Genres.Add(genre);
        }

        return movie;
    }

    // Saved in the reverse of the order they're listed in, so the Ids run against every part of it: the titles, read A
    // to Z whatever their letter case, so home movies comes between Halloween and Jaws; the years, unknown first; and
    // the two that share a title and a year. Returns their Ids in the order they're listed in.
    private static async Task<int[]> AddSixToSortAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        var jaws = Jaws();
        var homeMovies = new Movie { Title = "home movies" };
        var remake = new Movie { Title = "Halloween", Year = 2018 };
        var original = Halloween();
        var originalByHand = new Movie { Title = "Halloween", Year = 1978 };
        var yearUnknown = new Movie { Title = "Halloween" };
        await AddInOrderAsync(
            rewind,
            cancellationToken,
            jaws,
            homeMovies,
            remake,
            original,
            originalByHand,
            yearUnknown,
            new Case { StoreLabel = "RV-00001", Movies = { jaws, homeMovies, remake, original, originalByHand, yearUnknown } });
        return [yearUnknown.Id, original.Id, originalByHand.Id, remake.Id, homeMovies.Id, jaws.Id];
    }

    // Halloween night's five movies, four of them on a Spooky shelf: all but Halloween (2018), which is on a Slashers
    // shelf of its own. Returns the Spooky shelf's Id.
    private static async Task<int> AddHalloweenNightOnShelvesAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        await AddHalloweenNightAsync(rewind, cancellationToken);
        await using var db = rewind.OpenDb();
        var movies = await db.Movies.AsNoTracking().ToListAsync(cancellationToken);
        var remake = movies.Single(movie => movie.Title == "Halloween" && movie.Year == 2018);
        var spooky = await AddShelfAsync(rewind, "Spooky", cancellationToken, [.. movies.Where(movie => movie != remake)]);
        await AddShelfAsync(rewind, "Slashers", cancellationToken, remake);
        return spooky;
    }

    // Casper is the only one of these that's a comedy, runs 100 minutes or less, is rated PG or lower and is on the
    // School Night shelf. Each of the others misses just one of those, two of them because nobody knows: Flubber's
    // runtime and School Play's rating. Returns the School Night shelf's Id.
    private static async Task<int> AddSchoolNightAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        var comedy = new Genre { TmdbId = 35, Name = "Comedy" };
        var animation = new Genre { TmdbId = 16, Name = "Animation" };
        var casper = new Movie { Title = "Casper", Year = 1995, RuntimeMinutes = 100, Rating = "PG", Genres = { comedy } };
        var lionKing = new Movie { Title = "The Lion King", Year = 1994, RuntimeMinutes = 89, Rating = "G", Genres = { animation } };
        var sandlot = new Movie { Title = "The Sandlot", Year = 1993, RuntimeMinutes = 101, Rating = "PG", Genres = { comedy } };
        var clueless = new Movie { Title = "Clueless", Year = 1995, RuntimeMinutes = 97, Rating = "PG-13", Genres = { comedy } };
        var hocusPocus = new Movie { Title = "Hocus Pocus", Year = 1993, RuntimeMinutes = 96, Rating = "PG", Genres = { comedy } };
        var flubber = new Movie { Title = "Flubber", Year = 1997, Rating = "PG", Genres = { comedy } };
        var schoolPlay = new Movie { Title = "School Play", RuntimeMinutes = 60, Genres = { comedy } };
        await AddInOrderAsync(
            rewind,
            cancellationToken,
            new Case { StoreLabel = "RV-00001", Movies = { casper, lionKing, sandlot, clueless, hocusPocus, flubber, schoolPlay } });
        await AddShelfAsync(rewind, "Spooky", cancellationToken, hocusPocus);
        return await AddShelfAsync(rewind, "School Night", cancellationToken, casper, lionKing, sandlot, clueless, flubber, schoolPlay);
    }

    // A seasonal shelf saved straight to the database, with the movies given on it, each saved already. Its season is
    // October's, though neither a search nor a spin ever asks. Returns its Id.
    private static async Task<int> AddShelfAsync(TempRewind rewind, string name, CancellationToken cancellationToken, params Movie[] movies)
    {
        await using var db = rewind.OpenDb();
        var shelf = new Shelf { Name = name, FromMonth = 10, FromDay = 1, ToMonth = 10, ToDay = 31 };
        db.Shelves.Add(shelf);
        await db.SaveChangesAsync(cancellationToken);
        db.ShelfMovies.AddRange(movies.Select(movie => new ShelfMovie { ShelfId = shelf.Id, MovieId = movie.Id }));
        await db.SaveChangesAsync(cancellationToken);
        return shelf.Id;
    }

    // A box set of Movie 01, Movie 02 and on, which sort as they're numbered.
    private static async Task AddNumberedAsync(TempRewind rewind, int count, CancellationToken cancellationToken)
    {
        var boxSet = new Case { StoreLabel = "RV-00001" };
        foreach (var title in NumberedTitles(count))
        {
            boxSet.Movies.Add(new Movie { Title = title });
        }

        await AddInOrderAsync(rewind, cancellationToken, boxSet);
    }

    private static List<string> NumberedTitles(int count) =>
        [.. Enumerable.Range(1, count).Select(number => "Movie " + number.ToString("D2", CultureInfo.InvariantCulture))];

    // Saves each row in a save of its own, in the order given, so their Ids come in that order too. One context saves
    // them all, so a movie or a genre in two of them is one row.
    private static async Task AddInOrderAsync(TempRewind rewind, CancellationToken cancellationToken, params object[] rows)
    {
        await using var db = rewind.OpenDb();
        foreach (var row in rows)
        {
            db.Add(row);
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    // A poster or a thumbnail where Posters saves it, named for the movie's TMDB ID.
    private static async Task SaveAsync(string folder, int tmdbId, byte[] jpeg, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, $"{tmdbId}.jpg"), jpeg, cancellationToken);
    }

    // Each hit as the screens show a movie, such as "Halloween (1978)".
    private static List<string> TitlesOf(SearchResult found) => [.. found.Hits.Select(hit => Movie.TitleWithYear(hit.Title, hit.Year))];

    // One spin after another.
    private static async Task<List<SpinResult>> SpinManyAsync(Func<Task<SpinResult>> spin)
    {
        var spins = new List<SpinResult>(Spins);
        for (var i = 0; i < Spins; i++)
        {
            spins.Add(await spin());
        }

        return spins;
    }

    // Each movie the spins landed on, once, A to Z.
    private static List<string> PicksOf(IEnumerable<SpinResult> spins) =>
        [.. spins.Select(spin => spin.Pick is { } pick ? Movie.TitleWithYear(pick.Title, pick.Year) : "no pick").Distinct().Order(StringComparer.Ordinal)];

    // Each title the spins showed, the picks' among them, once, A to Z.
    private static List<string> ShownIn(IEnumerable<SpinResult> spins) =>
        [.. spins.SelectMany(spin => spin.Reel).Select(title => Movie.TitleWithYear(title.Title, title.Year)).Distinct().Order(StringComparer.Ordinal)];

    // Contexts in which every EF Core warning throws, rather than going to a log. EF Core compiles a query once for
    // every context that shares its internal services, and warns only then, so a read that another test compiled first
    // would never warn in a test's own log. Warnings set to throw are part of what EF Core builds those services for, so
    // these contexts get services of their own, and the read compiles here, whichever test ran first.
    private static IDbContextFactory<RewindDb> EveryWarningThrows(TempRewind rewind) =>
        rewind.ContextsWith(warnings: warnings => warnings.Default(WarningBehavior.Throw));
}
