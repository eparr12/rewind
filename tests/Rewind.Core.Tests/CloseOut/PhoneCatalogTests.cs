using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rewind.Core.Catalog;
using Rewind.Core.Checkout;
using Rewind.Core.CloseOut;
using Rewind.Core.Data;
using Rewind.Core.Returns;
using Rewind.Core.Tests.Checkout;

namespace Rewind.Core.Tests.CloseOut;

public sealed class PhoneCatalogTests
{
    private const string JawsUpc = "012345678905";
    private const string JawsSecondEditionUpc = "085391163121";
    private const string HalloweenUpc = "043396012356";
    private const string BoxSetUpc = "036000291452";
    private const string EuropeanUpc = "4006381333931"; // an EAN-13 that doesn't start with 0, so it stays 13 digits

    // TMDB's IDs, which start the thumbnails' names (SEC-5).
    private const int JawsId = 578;
    private const int HalloweenId = 948;
    private const int ScreamId = 4232;

    // The same length, so only their bytes tell them apart. Each one's name in the outbox ends in the start of its
    // SHA-256 (ADR-0019).
    private static readonly byte[] JawsThumb = [0xFF, 0xD8, 0xFF, 0xE0, 0x05, 0x78]; // c5ff25bd...
    private static readonly byte[] OtherThumb = [0xFF, 0xD8, 0xFF, 0xE0, 0x09, 0x48]; // 2368c0e9...

    // An outbox file's time from long before any test runs, to tell whether a write touched it.
    private static readonly DateTime LongAgo = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // Build Plan 3.5: R6's format, parsed back. Close Out runs 17 hours and 7.5 seconds after TempRewind's movie
    // night, at 3:15 PM on the register, four hours behind UTC, so generatedAt is 19:15:07Z: in UTC, on a 24-hour
    // clock, and to the second.
    [Fact]
    public async Task WriteAsync_SmallCollection_WritesTheVersionTheTimeAndEachMovie()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var adventure = new Genre { TmdbId = 12, Name = "Adventure" };
        var horror = new Genre { TmdbId = 27, Name = "Horror" };
        var jaws = Jaws();
        jaws.Genres.Add(adventure);
        jaws.Genres.Add(horror);
        var halloween = Halloween();
        halloween.Genres.Add(horror);
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", FactoryUpc = JawsUpc, Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", FactoryUpc = HalloweenUpc, Movies = { halloween } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);
        rewind.Time.Advance(new TimeSpan(17, 0, 7) + TimeSpan.FromMilliseconds(500));

        var written = await CatalogFor(rewind).WriteAsync(ct);

        var catalog = await ReadCatalogAsync(rewind, ct);
        Assert.Equal(2, written);
        Assert.Equal((1, "2026-10-24T19:15:07Z"), (catalog.GetProperty("version").GetInt32(), catalog.GetProperty("generatedAt").GetString()));
        Assert.Equal(
            [
                """{"title":"Halloween","year":1978,"rating":"R","minutes":91,"genres":["Horror"],"thumb":null,"upcs":["043396012356"]}""",
                """{"title":"Jaws","year":1975,"rating":"PG","minutes":124,"genres":["Adventure","Horror"],"thumb":"thumbs/578-c5ff25bd.jpg","upcs":["012345678905"]}""",
            ],
            MoviesIn(catalog));
    }

    // DATA-3: unknown is null, and a list with nothing in it is empty, never null. A movie entered by hand has no
    // TMDB ID, and so no thumbnail, and its case came with no barcode.
    [Fact]
    public async Task WriteAsync_MovieWithNothingKnown_WritesNullsAndEmptyLists()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { new Movie { Title = "Home Movies" } } });

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(
            ["""{"title":"Home Movies","year":null,"rating":null,"minutes":null,"genres":[],"thumb":null,"upcs":[]}"""],
            MoviesIn(await ReadCatalogAsync(rewind, ct)));
    }

    // A UPC names an edition, and the catalog says "Already owned" for every edition we have.
    [Fact]
    public async Task WriteAsync_MovieInTwoEditions_ListsBothUpcs()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", FactoryUpc = JawsUpc, Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", FactoryUpc = JawsSecondEditionUpc, Movies = { jaws } });

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal([[JawsUpc, JawsSecondEditionUpc]], UpcsIn(await ReadCatalogAsync(rewind, ct)));
    }

    [Fact]
    public async Task WriteAsync_TwoCopiesOfOneEdition_ListsTheirUpcOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", FactoryUpc = JawsUpc, Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", FactoryUpc = JawsUpc, Movies = { jaws } });

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal([[JawsUpc]], UpcsIn(await ReadCatalogAsync(rewind, ct)));
    }

    // The movie is in a case that came with a barcode as well, so its list isn't empty for some other reason.
    [Fact]
    public async Task WriteAsync_CaseWithNoUpc_AddsNone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", FactoryUpc = JawsUpc, Movies = { jaws } });

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal([[JawsUpc]], UpcsIn(await ReadCatalogAsync(rewind, ct)));
    }

    // A scan of the box set in a thrift store should say we own it, whichever of its movies the phone shows.
    [Fact]
    public async Task WriteAsync_BoxSet_GivesEachMovieTheSetsUpc()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", FactoryUpc = BoxSetUpc, Movies = { Halloween(), new Movie { Title = "Halloween II", Year = 1981 } } });

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal([[BoxSetUpc], [BoxSetUpc]], UpcsIn(await ReadCatalogAsync(rewind, ct)));
    }

    // A movie whose only case is retired isn't ours any more, so it isn't listed, and its thumbnail isn't copied.
    [Fact]
    public async Task WriteAsync_MovieWhoseOnlyCaseIsRetired_LeavesItOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", FactoryUpc = JawsUpc, Status = CaseStatus.Retired, Movies = { Jaws() } },
            new Case { StoreLabel = "RV-00002", Movies = { Halloween() } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);

        var written = await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(1, written);
        Assert.Equal([("Halloween", 1978, "R")], TitlesIn(await ReadCatalogAsync(rewind, ct)));
        Assert.Empty(OutboxFiles(rewind, "thumbs"));
    }

    [Fact]
    public async Task WriteAsync_MovieWithARetiredCaseAndOneOnTheShelf_ListsItWithoutTheRetiredUpc()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", FactoryUpc = JawsUpc, Status = CaseStatus.Retired, Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", FactoryUpc = JawsSecondEditionUpc, Movies = { jaws } });

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal([[JawsSecondEditionUpc]], UpcsIn(await ReadCatalogAsync(rewind, ct)));
    }

    // A case that's out tonight is still ours, and so is its barcode.
    [Fact]
    public async Task WriteAsync_MovieWhoseCaseIsCheckedOut_ListsItWithItsUpc()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", FactoryUpc = JawsUpc, Status = CaseStatus.CheckedOut, Movies = { Jaws() } });

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal([[JawsUpc]], UpcsIn(await ReadCatalogAsync(rewind, ct)));
    }

    [Fact]
    public async Task WriteAsync_MovieInNoCase_LeavesItOut()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, Jaws(), new Case { StoreLabel = "RV-00001", Movies = { Halloween() } });

        var written = await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(1, written);
        Assert.Equal([("Halloween", 1978, "R")], TitlesIn(await ReadCatalogAsync(rewind, ct)));
    }

    // The Ids run against every part of the order: the titles, the years, and the two movies that share a title and
    // a year, which go in Id order. Unknown years go first, and character codes put capitals before lower case, so
    // "home movies" comes after Jaws.
    [Fact]
    public async Task WriteAsync_Movies_AreInOrderOfTitleThenYearThenId()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        var remake = new Movie { TmdbId = 424139, Title = "Halloween", Year = 2018, Rating = "R" };
        var original = Halloween();
        var originalByHand = new Movie { Title = "Halloween", Year = 1978 };
        var yearUnknown = new Movie { Title = "Halloween" };
        var homeMovies = new Movie { Title = "home movies" };
        await AddInOrderAsync(
            rewind,
            ct,
            jaws,
            remake,
            original,
            originalByHand,
            yearUnknown,
            homeMovies,
            new Case { StoreLabel = "RV-00001", Movies = { jaws, remake, original, originalByHand, yearUnknown, homeMovies } });

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(
            [
                ("Halloween", null, null),
                ("Halloween", 1978, "R"),
                ("Halloween", 1978, null),
                ("Halloween", 2018, "R"),
                ("Jaws", 1975, "PG"),
                ("home movies", null, null),
            ],
            TitlesIn(await ReadCatalogAsync(rewind, ct)));
    }

    // Saved in the reverse of their names' order, so their Ids run against it.
    [Fact]
    public async Task WriteAsync_MovieWithSeveralGenres_ListsThemInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var thriller = new Genre { TmdbId = 53, Name = "Thriller" };
        var horror = new Genre { TmdbId = 27, Name = "Horror" };
        var adventure = new Genre { TmdbId = 12, Name = "Adventure" };
        var jaws = Jaws();
        jaws.Genres.Add(horror);
        jaws.Genres.Add(thriller);
        jaws.Genres.Add(adventure);
        await AddInOrderAsync(rewind, ct, thriller, horror, adventure, new Case { StoreLabel = "RV-00001", Movies = { jaws } });

        await CatalogFor(rewind).WriteAsync(ct);

        var movie = Assert.Single((await ReadCatalogAsync(rewind, ct)).GetProperty("movies").EnumerateArray());
        Assert.Equal(["Adventure", "Horror", "Thriller"], movie.GetProperty("genres").EnumerateArray().Select(genre => genre.GetString()));
    }

    // The cases are saved in the reverse of their UPCs' order, so the case Ids run against it.
    [Fact]
    public async Task WriteAsync_MovieInSeveralEditions_ListsTheirUpcsInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var jaws = Jaws();
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", FactoryUpc = EuropeanUpc, Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", FactoryUpc = JawsSecondEditionUpc, Movies = { jaws } },
            new Case { StoreLabel = "RV-00003", FactoryUpc = JawsUpc, Movies = { jaws } });

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal([[JawsUpc, JawsSecondEditionUpc, EuropeanUpc]], UpcsIn(await ReadCatalogAsync(rewind, ct)));
    }

    // TEST-2: the single query gives this movie nine rows, each of its three genres with each of its three UPCs,
    // and EF Core gathers them back into one movie. A repeat could only show in the genres, since the SortedSet would
    // hide one among the UPCs. Both are saved out of order, as in the tests above, so the order counts too.
    [Fact]
    public async Task WriteAsync_ThreeGenresInThreeEditions_ListsEachGenreAndUpcOnceInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        var thriller = new Genre { TmdbId = 53, Name = "Thriller" };
        var horror = new Genre { TmdbId = 27, Name = "Horror" };
        var adventure = new Genre { TmdbId = 12, Name = "Adventure" };
        var jaws = Jaws();
        jaws.Genres.Add(horror);
        jaws.Genres.Add(thriller);
        jaws.Genres.Add(adventure);
        await AddInOrderAsync(
            rewind,
            ct,
            thriller,
            horror,
            adventure,
            new Case { StoreLabel = "RV-00001", FactoryUpc = EuropeanUpc, Movies = { jaws } },
            new Case { StoreLabel = "RV-00002", FactoryUpc = JawsSecondEditionUpc, Movies = { jaws } },
            new Case { StoreLabel = "RV-00003", FactoryUpc = JawsUpc, Movies = { jaws } });

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(
            ["""{"title":"Jaws","year":1975,"rating":"PG","minutes":124,"genres":["Adventure","Horror","Thriller"],"thumb":null,"upcs":["012345678905","085391163121","4006381333931"]}"""],
            MoviesIn(await ReadCatalogAsync(rewind, ct)));
    }

    // ADR-0019: the name is the movie's TMDB ID, a hyphen, and the first eight digits of the picture's SHA-256, in lower
    // case. The picture here is the four letters of "test", whose whole SHA-256, as sha256sum gives it, is
    // 9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08. The catalog names it with a forward slash,
    // since it's a web path from catalog.json. The register's own file keeps its name.
    [Fact]
    public async Task WriteAsync_ThumbnailTheOutboxLacks_CopiesItUnderItsIdAndHash()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        byte[] picture = [0x74, 0x65, 0x73, 0x74];
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween() } });
        await SaveThumbAsync(rewind, HalloweenId, picture, ct);

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(["catalog.json", "thumbs/948-9f86d081.jpg"], OutboxFiles(rewind));
        Assert.Equal(picture, await File.ReadAllBytesAsync(InOutbox(rewind, "thumbs", "948-9f86d081.jpg"), ct));
        Assert.Equal(["thumbs/948-9f86d081.jpg"], ThumbsIn(await ReadCatalogAsync(rewind, ct)));
        Assert.Equal(["948.jpg"], Directory.GetFiles(rewind.Paths.Thumbs).Select(file => Path.GetFileName(file)));
    }

    // Each Close Out would otherwise write every thumbnail again.
    [Fact]
    public async Task WriteAsync_SamePictureAtASecondCloseOut_KeepsTheNameAndDoesntWriteItAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);
        await CatalogFor(rewind).WriteAsync(ct);
        var copy = InOutbox(rewind, "thumbs", "578-c5ff25bd.jpg");
        File.SetLastWriteTimeUtc(copy, LongAgo);

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(LongAgo, File.GetLastWriteTimeUtc(copy));
        Assert.Equal(["catalog.json", "thumbs/578-c5ff25bd.jpg"], OutboxFiles(rewind));
        Assert.Equal(["thumbs/578-c5ff25bd.jpg"], ThumbsIn(await ReadCatalogAsync(rewind, ct)));
    }

    // A TMDB refresh can change a movie's picture (ADR-0018). The new one has the old one's length, so a check of the
    // length alone would miss it. The old one goes at the Close Out that names the new one, so it doesn't outlast TMDB's
    // six months in the outbox (ADR-0019).
    [Fact]
    public async Task WriteAsync_PictureChanged_NamesTheNewOneAndDeletesTheOld()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await SaveThumbAsync(rewind, JawsId, OtherThumb, ct);
        await CatalogFor(rewind).WriteAsync(ct);
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(["thumbs/578-c5ff25bd.jpg"], ThumbsIn(await ReadCatalogAsync(rewind, ct)));
        Assert.Equal(["catalog.json", "thumbs/578-c5ff25bd.jpg"], OutboxFiles(rewind));
        Assert.Equal(JawsThumb, await File.ReadAllBytesAsync(InOutbox(rewind, "thumbs", "578-c5ff25bd.jpg"), ct));
    }

    // TMDB is a wiki, so a picture can go back to an earlier one. Both files are here, as after a Close Out that copied the
    // new picture and then couldn't write catalog.json. The name follows the picture the register has now, not the newest
    // file, and the earlier one's file is still there, so it isn't written again.
    [Fact]
    public async Task WriteAsync_EarlierPictureBack_NamesItsOldFileAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        var earlier = await PutInOutboxAsync(rewind, "578-c5ff25bd.jpg", JawsThumb, LongAgo, ct);
        await PutInOutboxAsync(rewind, "578-2368c0e9.jpg", OtherThumb, LongAgo.AddDays(1), ct);
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(["thumbs/578-c5ff25bd.jpg"], ThumbsIn(await ReadCatalogAsync(rewind, ct)));
        Assert.Equal(LongAgo, File.GetLastWriteTimeUtc(earlier));
    }

    // ADR-0019: a thumbnail never changes under its name, so the name is all Close Out looks at. Even a file whose bytes
    // don't match its name, such as one cut short by hand, is left alone.
    [Fact]
    public async Task WriteAsync_OutboxHasOtherBytesUnderTheName_LeavesThemAlone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);
        var copy = await PutInOutboxAsync(rewind, "578-c5ff25bd.jpg", JawsThumb[..4], LongAgo, ct);

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(JawsThumb[..4], await File.ReadAllBytesAsync(copy, ct));
    }

    // The ID is in the name with the picture's hash, so neither movie takes the other's file. Halloween comes first.
    [Fact]
    public async Task WriteAsync_TwoMoviesWithTheSamePicture_HaveAFileEach()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws(), Halloween() } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);
        await SaveThumbAsync(rewind, HalloweenId, JawsThumb, ct);

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(["thumbs/948-c5ff25bd.jpg", "thumbs/578-c5ff25bd.jpg"], ThumbsIn(await ReadCatalogAsync(rewind, ct)));
        Assert.Equal(["catalog.json", "thumbs/578-c5ff25bd.jpg", "thumbs/948-c5ff25bd.jpg"], OutboxFiles(rewind));
    }

    // Such as a movie whose poster never downloaded.
    [Fact]
    public async Task WriteAsync_NoThumbnailInTheDataFolder_NamesNone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal([null], ThumbsIn(await ReadCatalogAsync(rewind, ct)));
        Assert.Empty(OutboxFiles(rewind, "thumbs"));
    }

    // Such as after a restore, before the posters download again. The outbox has two of the movie's pictures, as when a
    // Close Out couldn't delete the older, and the last one written is named, whichever name sorts first. It's made before
    // the other here, so going by when each was made would give the wrong one. The rest were written later still, and none
    // of them counts: a file a crash left unfinished, one from before the picture was in the name, and two other movies'.
    [Theory]
    [InlineData("578-c5ff25bd.jpg", "578-2368c0e9.jpg")]
    [InlineData("578-2368c0e9.jpg", "578-c5ff25bd.jpg")]
    public async Task WriteAsync_ThumbnailsOnlyInTheOutbox_NamesTheNewest(string newest, string older)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await PutInOutboxAsync(rewind, newest, JawsThumb, LongAgo.AddDays(1), ct);
        await PutInOutboxAsync(rewind, older, JawsThumb, LongAgo, ct);
        string[] others = ["578-9f86d081.jpg.partial", "578.jpg", "1578-9f86d081.jpg", "5780-9f86d081.jpg"];
        foreach (var other in others)
        {
            await PutInOutboxAsync(rewind, other, JawsThumb, LongAgo.AddDays(2), ct);
        }

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal([$"thumbs/{newest}"], ThumbsIn(await ReadCatalogAsync(rewind, ct)));
    }

    // The outbox's picture is all there is of it on the register, and catalog.json names it, so it stays as it was.
    [Fact]
    public async Task WriteAsync_OnlyPictureIsInTheOutbox_KeepsIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        var only = await PutInOutboxAsync(rewind, "578-c5ff25bd.jpg", JawsThumb, LongAgo, ct);

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(["thumbs/578-c5ff25bd.jpg"], ThumbsIn(await ReadCatalogAsync(rewind, ct)));
        Assert.Equal(["catalog.json", "thumbs/578-c5ff25bd.jpg"], OutboxFiles(rewind));
        Assert.Equal(LongAgo, File.GetLastWriteTimeUtc(only));
    }

    // With nothing else to name, the movie goes without until its poster downloads again.
    [Theory]
    [InlineData("578.jpg")]
    [InlineData("578-c5ff25bd.jpg.partial")]
    public async Task WriteAsync_OnlyAPlainOrUnfinishedFileInTheOutbox_NamesNone(string fileName)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await PutInOutboxAsync(rewind, fileName, JawsThumb, LongAgo, ct);

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal([null], ThumbsIn(await ReadCatalogAsync(rewind, ct)));
    }

    // A picture that's there but can't be read, such as while another program has it open, isn't a missing one. Naming the
    // outbox's for it would hide that, so it's for Close Out to report.
    [Fact]
    public async Task WriteAsync_PictureCantBeRead_ThrowsAndLeavesTheEarlierCatalog()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);
        await CatalogFor(rewind).WriteAsync(ct);
        var earlier = await File.ReadAllBytesAsync(InOutbox(rewind, "catalog.json"), ct);
        rewind.Time.Advance(TimeSpan.FromDays(7)); // so a catalog written now would have another date
        await using var held = new FileStream(Path.Combine(rewind.Paths.Thumbs, "578.jpg"), FileMode.Open, FileAccess.Read, FileShare.None);

        await Assert.ThrowsAsync<IOException>(() => CatalogFor(rewind).WriteAsync(ct));

        Assert.Equal(earlier, await File.ReadAllBytesAsync(InOutbox(rewind, "catalog.json"), ct));
    }

    // With no picture in the data folder, the outbox's have to be listed, and here they can't be, as after the folder's
    // permissions were changed by hand. That's for Close Out to report, instead of a catalog that says there's none.
    [Fact]
    public async Task WriteAsync_OutboxThumbnailsCantBeListed_ThrowsAndLeavesTheEarlierCatalog()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "Root lists any folder on Linux.");
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await PutInOutboxAsync(rewind, "578-c5ff25bd.jpg", JawsThumb, LongAgo, ct);
        await CatalogFor(rewind).WriteAsync(ct);
        var earlier = await File.ReadAllBytesAsync(InOutbox(rewind, "catalog.json"), ct);
        rewind.Time.Advance(TimeSpan.FromDays(7)); // so a catalog written now would have another date
        using var unlistable = Unlistable.Make(InOutbox(rewind, "thumbs"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CatalogFor(rewind).WriteAsync(ct));

        Assert.Equal(earlier, await File.ReadAllBytesAsync(InOutbox(rewind, "catalog.json"), ct));
    }

    // ADR-0019: the thumbs folder keeps only what catalog.json names. A retired movie's thumbnail goes, and so do one from
    // before the picture was in the name and one that a crash left unfinished. A folder in there stays, with what's in it,
    // and so does a file beside catalog.json.
    [Fact]
    public async Task WriteAsync_FilesTheCatalogDoesntName_GoFromTheThumbsFolderAlone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00001", Status = CaseStatus.Retired, Movies = { Jaws() } },
            new Case { StoreLabel = "RV-00002", Movies = { Halloween() } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);
        await SaveThumbAsync(rewind, HalloweenId, OtherThumb, ct);
        await PutInOutboxAsync(rewind, "578-c5ff25bd.jpg", JawsThumb, LongAgo, ct);
        await PutInOutboxAsync(rewind, "948.jpg", OtherThumb, LongAgo, ct);
        await PutInOutboxAsync(rewind, "948-9f86d081.jpg.partial", OtherThumb, LongAgo, ct);
        Directory.CreateDirectory(InOutbox(rewind, "thumbs", "kept"));
        await File.WriteAllBytesAsync(InOutbox(rewind, "thumbs", "kept", "948-9f86d081.jpg"), OtherThumb, ct);
        await File.WriteAllBytesAsync(InOutbox(rewind, "948-9f86d081.jpg"), OtherThumb, ct);

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(["thumbs/948-2368c0e9.jpg"], ThumbsIn(await ReadCatalogAsync(rewind, ct)));
        Assert.Equal(["948-9f86d081.jpg", "catalog.json", "thumbs/948-2368c0e9.jpg", "thumbs/kept/948-9f86d081.jpg"], OutboxFiles(rewind));
    }

    // To Windows, a file's name in other capitals is the same name, so a thumbnail renamed in them counts as there and
    // isn't copied again. It's the one catalog.json names, so it stays.
    [Fact]
    public async Task WriteAsync_ThumbnailRenamedInOtherCapitals_KeepsIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only to Windows is a file's name in other capitals the same name.");
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);
        await PutInOutboxAsync(rewind, "578-C5FF25BD.jpg", JawsThumb, LongAgo, ct);

        await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal(["thumbs/578-c5ff25bd.jpg"], ThumbsIn(await ReadCatalogAsync(rewind, ct)));
        Assert.Equal(["catalog.json", "thumbs/578-C5FF25BD.jpg"], OutboxFiles(rewind));
    }

    // Nothing goes until the new catalog.json is in place. Here it can't be written, on Windows or on Linux: a folder
    // stands where its new file goes until it's whole. The earlier one is still there, and so is the picture it names. So
    // is a plain one, which is what a catalog from before ADR-0019 names.
    [Fact]
    public async Task WriteAsync_CatalogCantBeWritten_DeletesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await SaveThumbAsync(rewind, JawsId, OtherThumb, ct);
        await CatalogFor(rewind).WriteAsync(ct);
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);
        await PutInOutboxAsync(rewind, "578.jpg", OtherThumb, LongAgo, ct);
        Directory.CreateDirectory(InOutbox(rewind, "catalog.json.partial"));

        var failure = await Record.ExceptionAsync(() => CatalogFor(rewind).WriteAsync(ct));

        Assert.True(failure is IOException or UnauthorizedAccessException, $"Expected the write to fail, but got {failure}");
        Assert.Equal(["thumbs/578-2368c0e9.jpg"], ThumbsIn(await ReadCatalogAsync(rewind, ct)));
        Assert.Equal(["catalog.json", "thumbs/578-2368c0e9.jpg", "thumbs/578-c5ff25bd.jpg", "thumbs/578.jpg"], OutboxFiles(rewind));
    }

    // GEN-7: one of three old files can't be deleted, so it gets a warning, with what was thrown (OBS-4), and the log
    // doesn't say that it went. The other two still go, and the count comes back, since the catalog is written. The test
    // lets go of the file once it has failed, and the next Close Out deletes it.
    [Fact]
    public async Task WriteAsync_OldFileCantBeDeleted_WarnsDeletesTheRestAndTriesAgainNextTime()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "Root deletes any file on Linux.");
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        string[] old = ["578.jpg", "948-2368c0e9.jpg", "4232-2368c0e9.jpg.partial"];
        foreach (var fileName in old.Append("578-c5ff25bd.jpg"))
        {
            await PutInOutboxAsync(rewind, fileName, JawsThumb, LongAgo, ct);
        }

        using var stuck = Undeletable.Make(InOutbox(rewind, "thumbs"), old[0]);
        var log = new ListLogger<PhoneCatalog>(level =>
        {
            if (level == LogLevel.Warning)
            {
                stuck.Dispose();
            }
        });

        var written = await CatalogFor(rewind, logger: log).WriteAsync(ct);

        var left = Assert.Single(old, fileName => File.Exists(InOutbox(rewind, "thumbs", fileName)));
        var warning = Assert.Single(log.Entries, entry => entry.Level >= LogLevel.Warning);
        Assert.Equal(
            (1, $"Couldn't delete {InOutbox(rewind, "thumbs", left)}, which catalog.json doesn't name, such as when another program has it open; the next Close Out tries again"),
            (written, warning.Message));
        Assert.True(warning.Exception is IOException or UnauthorizedAccessException, $"Expected what the delete threw, but got {warning.Exception}");
        Assert.Equal(2, log.Entries.Count(entry => entry.Message.StartsWith("Deleted ", StringComparison.Ordinal)));
        await CatalogFor(rewind).WriteAsync(ct);
        Assert.Equal(["catalog.json", "thumbs/578-c5ff25bd.jpg"], OutboxFiles(rewind));
    }

    // GEN-7: with its movie's picture there already, the thumbs folder isn't listed until catalog.json is in place, and
    // here it can't be, as after its permissions were changed by hand. The catalog is written all the same, so the count
    // comes back, and the one warning names the folder, with what was thrown (OBS-4).
    [Fact]
    public async Task WriteAsync_ThumbsCantBeListedOnceTheCatalogIsWritten_WarnsAndReturnsTheCount()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "Root lists any folder on Linux.");
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);
        await PutInOutboxAsync(rewind, "578-c5ff25bd.jpg", JawsThumb, LongAgo, ct);
        var log = new ListLogger<PhoneCatalog>();
        using var unlistable = Unlistable.Make(InOutbox(rewind, "thumbs"));

        var written = await CatalogFor(rewind, logger: log).WriteAsync(ct);

        var warning = Assert.Single(log.Entries, entry => entry.Level >= LogLevel.Warning);
        Assert.Equal(
            (1, $"Couldn't list the thumbnails in {InOutbox(rewind, "thumbs")}, such as after its permissions were changed by hand, so any that catalog.json doesn't name are still there; the next Close Out tries again"),
            (written, warning.Message));
        Assert.IsAssignableFrom<UnauthorizedAccessException>(warning.Exception);
    }

    // The same when the listing fails some other way: here the folder is gone by the time the log says the catalog is
    // written.
    [Fact]
    public async Task WriteAsync_ThumbsGoneOnceTheCatalogIsWritten_WarnsAndReturnsTheCount()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        var log = new ListLogger<PhoneCatalog>(level =>
        {
            if (level == LogLevel.Information)
            {
                Directory.Delete(InOutbox(rewind, "thumbs"));
            }
        });

        var written = await CatalogFor(rewind, logger: log).WriteAsync(ct);

        Assert.Equal(1, written);
        Assert.IsAssignableFrom<IOException>(Assert.Single(log.Entries, entry => entry.Level >= LogLevel.Warning).Exception);
    }

    // SEC-2: movies only. The family's names and card, the snack's name and code, the prices and the stars are all
    // saved, and none of them is written. Every field's name and value is pinned, so an eighth field, or a price in
    // a field that's there, fails this test: adding a field is a decision, and catalog-json.md says what it means.
    [Fact]
    public async Task WriteAsync_FamilyDataSaved_ListsMoviesOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddFamilyHistoryAsync(rewind, ct);

        await CatalogFor(rewind).WriteAsync(ct);

        var text = await File.ReadAllTextAsync(InOutbox(rewind, "catalog.json"), ct);
        var catalog = await ReadCatalogAsync(rewind, ct);
        Assert.Equal(["version", "generatedAt", "movies"], catalog.EnumerateObject().Select(field => field.Name));
        Assert.All(
            catalog.GetProperty("movies").EnumerateArray(),
            movie => Assert.Equal(["title", "year", "rating", "minutes", "genres", "thumb", "upcs"], movie.EnumerateObject().Select(field => field.Name)));
        Assert.Equal(
            [
                """{"title":"Halloween","year":1978,"rating":null,"minutes":null,"genres":[],"thumb":null,"upcs":[]}""",
                """{"title":"Halloween II","year":1981,"rating":null,"minutes":null,"genres":[],"thumb":null,"upcs":[]}""",
            ],
            MoviesIn(catalog));
        Assert.All(["Dad", "MEM-001", "Popcorn", "CON-POPCORN"], family => Assert.DoesNotContain(family, text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WriteAsync_SecondWrite_ReplacesTheFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await CatalogFor(rewind).WriteAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00002", Movies = { Halloween() } });
        rewind.Time.Advance(TimeSpan.FromDays(7));

        await CatalogFor(rewind).WriteAsync(ct);

        var catalog = await ReadCatalogAsync(rewind, ct);
        Assert.Equal("2026-10-31T02:15:00Z", catalog.GetProperty("generatedAt").GetString());
        Assert.Equal([("Halloween", 1978, "R"), ("Jaws", 1975, "PG")], TitlesIn(catalog));
        Assert.Equal(["catalog.json"], OutboxFiles(rewind)); // nothing left over from the write
    }

    // It fails at Scream's thumbnail, after Halloween's is copied, on Windows or on Linux: a folder stands where
    // Scream's goes, or where its new file is written until it's whole. The copied thumbnail stays, since nothing goes
    // until the new catalog.json is in place, and this one is still the one that doesn't name it.
    [Theory]
    [InlineData("4232-2368c0e9.jpg")]
    [InlineData("4232-2368c0e9.jpg.partial")]
    public async Task WriteAsync_FailsPartway_LeavesTheEarlierCatalogWholeAndNoStrayFile(string inTheWay)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);
        await CatalogFor(rewind).WriteAsync(ct);
        var earlier = await File.ReadAllBytesAsync(InOutbox(rewind, "catalog.json"), ct);
        await AddInOrderAsync(
            rewind,
            ct,
            new Case { StoreLabel = "RV-00002", Movies = { Halloween() } },
            new Case { StoreLabel = "RV-00003", Movies = { new Movie { TmdbId = ScreamId, Title = "Scream", Year = 1996 } } });
        await SaveThumbAsync(rewind, HalloweenId, OtherThumb, ct);
        await SaveThumbAsync(rewind, ScreamId, OtherThumb, ct);
        Directory.CreateDirectory(InOutbox(rewind, "thumbs", inTheWay));

        var failure = await Record.ExceptionAsync(() => CatalogFor(rewind).WriteAsync(ct));

        Assert.True(failure is IOException or UnauthorizedAccessException, $"Expected the write to fail, but got {failure}");
        Assert.Equal(earlier, await File.ReadAllBytesAsync(InOutbox(rewind, "catalog.json"), ct));
        Assert.Equal(["catalog.json", "thumbs/578-c5ff25bd.jpg", "thumbs/948-2368c0e9.jpg"], OutboxFiles(rewind));
    }

    // NET-7: a call cancelled before it starts doesn't even make the outbox.
    [Fact]
    public async Task WriteAsync_CancelledBeforeItStarts_WritesNothing()
    {
        await using var rewind = new TempRewind();
        await rewind.StartAsync(TestContext.Current.CancellationToken);
        await AddInOrderAsync(rewind, TestContext.Current.CancellationToken, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, TestContext.Current.CancellationToken);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CatalogFor(rewind).WriteAsync(cancelled.Token));

        Assert.False(Directory.Exists(InOutbox(rewind)));
    }

    // NET-7: cancelled once the read has every row, so the cancel lands on catalog.json's own write. Neither movie
    // has a thumbnail to copy, so nothing else hears it first.
    [Fact]
    public async Task WriteAsync_CancelledAfterTheRead_LeavesTheEarlierCatalogAsItWas()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await CatalogFor(rewind).WriteAsync(ct);
        var earlier = await File.ReadAllBytesAsync(InOutbox(rewind, "catalog.json"), ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00002", Movies = { new Movie { Title = "Home Movies" } } });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CatalogFor(rewind, rewind.ContextsWith(new CancelAfterTheRead(cancel))).WriteAsync(cancel.Token));

        Assert.Equal(earlier, await File.ReadAllBytesAsync(InOutbox(rewind, "catalog.json"), ct));
        Assert.Equal(["catalog.json"], OutboxFiles(rewind));
    }

    // NET-7: the movie's picture is only in the outbox, so catalog.json's own write is the first to hear this cancel. The
    // file from before the picture was in the name stays until a catalog is written.
    [Fact]
    public async Task WriteAsync_CancelledBeforeTheCatalogIsWritten_DeletesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await PutInOutboxAsync(rewind, "578-c5ff25bd.jpg", JawsThumb, LongAgo, ct);
        await PutInOutboxAsync(rewind, "578.jpg", JawsThumb, LongAgo, ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CatalogFor(rewind, rewind.ContextsWith(new CancelAfterTheRead(cancel))).WriteAsync(cancel.Token));

        Assert.Equal(["thumbs/578-c5ff25bd.jpg", "thumbs/578.jpg"], OutboxFiles(rewind));
    }

    // NET-7: the cancel comes as soon as the log says the catalog is written, with an old file still to delete. Nothing
    // hears it: the file goes, and the count comes back.
    [Fact]
    public async Task WriteAsync_CancelledOnceTheCatalogIsWritten_StillDeletesAndReturnsTheCount()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await PutInOutboxAsync(rewind, "578-c5ff25bd.jpg", JawsThumb, LongAgo, ct);
        await PutInOutboxAsync(rewind, "578.jpg", JawsThumb, LongAgo, ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var log = new ListLogger<PhoneCatalog>(_ => cancel.Cancel());

        var written = await CatalogFor(rewind, logger: log).WriteAsync(cancel.Token);

        Assert.Equal((1, true), (written, cancel.IsCancellationRequested));
        Assert.Equal(["catalog.json", "thumbs/578-c5ff25bd.jpg"], OutboxFiles(rewind));
    }

    // NET-7: a cancel once the read is done stops the thumbnails too, before the first one is copied.
    [Fact]
    public async Task WriteAsync_CancelledAfterTheRead_CopiesNoThumbnail()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CatalogFor(rewind, rewind.ContextsWith(new CancelAfterTheRead(cancel))).WriteAsync(cancel.Token));

        Assert.Empty(OutboxFiles(rewind));
    }

    // The log line says the catalog went out, so a write that stops short doesn't log it.
    [Fact]
    public async Task WriteAsync_CancelledAfterTheRead_LogsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        var log = new ListLogger<PhoneCatalog>();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CatalogFor(rewind, rewind.ContextsWith(new CancelAfterTheRead(cancel)), log).WriteAsync(cancel.Token));

        Assert.Empty(log.Entries);
    }

    // Information (OBS-3): a Close Out step, with how many movies the phones will know.
    [Fact]
    public async Task WriteAsync_Written_LogsHowManyMovies()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws(), Halloween() } });
        var log = new ListLogger<PhoneCatalog>();

        await CatalogFor(rewind, logger: log).WriteAsync(ct);

        Assert.Equal([(LogLevel.Information, "Wrote the phone catalog to the outbox: movies 2", (Exception?)null)], log.Entries);
    }

    // Information (OBS-3): the log says which file went, once it has said that the catalog is written.
    [Fact]
    public async Task WriteAsync_OldFileDeleted_LogsWhichOne()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Jaws() } });
        var old = await PutInOutboxAsync(rewind, "578.jpg", JawsThumb, LongAgo, ct);
        var log = new ListLogger<PhoneCatalog>();

        await CatalogFor(rewind, logger: log).WriteAsync(ct);

        Assert.Equal(
            [
                (LogLevel.Information, "Wrote the phone catalog to the outbox: movies 1", (Exception?)null),
                (LogLevel.Information, $"Deleted {old}, which catalog.json doesn't name", null),
            ],
            log.Entries);
    }

    // The register's log keeps Microsoft's warnings, and EF Core warns about a read of two lists per movie unless
    // it's told how to split it: a warning at every start's first Close Out, for nothing that's wrong. Here the
    // warning throws, in contexts that compile the read afresh (see SplitWarningThrows).
    [Fact]
    public async Task WriteAsync_ReadingTheCollection_TripsNoSplitWarning()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);

        var failure = await Record.ExceptionAsync(() => CatalogFor(rewind, SplitWarningThrows(rewind)).WriteAsync(ct));

        Assert.Null(failure);
    }

    // The outbox has the shape of the NAS's catalog folder from the first Close Out, whatever the collection holds.
    [Fact]
    public async Task WriteAsync_NoMovies_WritesAnEmptyCatalogBesideAThumbsFolder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);

        var written = await CatalogFor(rewind).WriteAsync(ct);

        Assert.Equal((0, 0), (written, (await ReadCatalogAsync(rewind, ct)).GetProperty("movies").GetArrayLength()));
        Assert.True(Directory.Exists(InOutbox(rewind, "thumbs")));
    }

    // The copy to the NAS sends these and no others. Home Movies was entered by hand, so it has no thumbnail and adds no
    // name, and the picture that no movie has isn't in the catalog.
    [Fact]
    public async Task ReadThumbNamesAsync_CatalogWritten_NamesEachMoviesThumbnail()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await AddInOrderAsync(rewind, ct, new Case { StoreLabel = "RV-00001", Movies = { Halloween(), new() { Title = "Home Movies" }, Jaws() } });
        await SaveThumbAsync(rewind, JawsId, JawsThumb, ct);
        await SaveThumbAsync(rewind, HalloweenId, OtherThumb, ct);
        await CatalogFor(rewind).WriteAsync(ct);
        await PutInOutboxAsync(rewind, "4232-2368c0e9.jpg", OtherThumb, LongAgo, ct);

        var names = await CatalogFor(rewind).ReadThumbNamesAsync(ct);

        Assert.Equal(["948-2368c0e9.jpg", "578-c5ff25bd.jpg"], names);
    }

    // Before the first Close Out, or when none could write it. An empty list would say that no thumbnail is named, and the
    // copy to the NAS deletes those.
    [Fact]
    public async Task ReadThumbNamesAsync_NoCatalog_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await PutInOutboxAsync(rewind, "578-c5ff25bd.jpg", JawsThumb, LongAgo, ct);

        await Assert.ThrowsAsync<FileNotFoundException>(() => CatalogFor(rewind).ReadThumbNamesAsync(ct));
    }

    // The same for a file that isn't a catalog, such as one damaged by hand.
    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"version":1,"movies":null}""")]
    [InlineData("""{"version":1,"movies":[{"title":"Jaws","thumb":"thumbs/578-c5ff25bd.jpg"}""")] // cut short
    public async Task ReadThumbNamesAsync_NotACatalog_Throws(string text)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        Directory.CreateDirectory(InOutbox(rewind));
        await File.WriteAllTextAsync(InOutbox(rewind, "catalog.json"), text, ct);

        await Assert.ThrowsAsync<JsonException>(() => CatalogFor(rewind).ReadThumbNamesAsync(ct));
    }

    // NET-7
    [Fact]
    public async Task ReadThumbNamesAsync_CancelledBeforeItStarts_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rewind = new TempRewind();
        await rewind.StartAsync(ct);
        await CatalogFor(rewind).WriteAsync(ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CatalogFor(rewind).ReadThumbNamesAsync(new CancellationToken(canceled: true)));
    }

    private static PhoneCatalog CatalogFor(TempRewind rewind, IDbContextFactory<RewindDb>? dbFactory = null, ILogger<PhoneCatalog>? logger = null) =>
        new(dbFactory ?? rewind.DbFactory, Options.Create(rewind.Paths), rewind.Time, logger ?? NullLogger<PhoneCatalog>.Instance);

    // A new Jaws and Halloween for each test, so each database gets rows of its own.
    private static Movie Jaws() => new() { TmdbId = JawsId, Title = "Jaws", Year = 1975, Rating = "PG", RuntimeMinutes = 124 };

    private static Movie Halloween() => new() { TmdbId = HalloweenId, Title = "Halloween", Year = 1978, Rating = "R", RuntimeMinutes = 91 };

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

    // SaleParts' double feature, rented by Dad with a snack on the bill, back, and in the watch log with his stars.
    private static async Task AddFamilyHistoryAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        await using var db = rewind.OpenDb();
        var parts = await SaleParts.AddAsync(db, cancellationToken);
        var rental = parts.NewRental(totalCents: 474, cashTenderedCents: 500);
        var item = new RentalItem { CaseId = parts.CaseId, MovieId = parts.MovieId, PriceCents = 299, ReturnedAt = rental.RentedAt.AddHours(1) };
        rental.Items.Add(item);
        rental.Lines.Add(new SaleLine { Name = "Popcorn", PriceCents = 175, ConcessionItemId = parts.SnackId });
        db.Rentals.Add(rental);
        await db.SaveChangesAsync(cancellationToken);
        db.WatchLog.Add(new Viewing { RentalItemId = item.Id, MemberId = parts.MemberId, Stars = 4 });
        await db.SaveChangesAsync(cancellationToken);
    }

    // The register's own poster folder, data\thumbs.
    private static async Task SaveThumbAsync(TempRewind rewind, int tmdbId, byte[] jpeg, CancellationToken cancellationToken)
    {
        var thumbs = Path.Combine(rewind.Paths.Root, "data", "thumbs");
        Directory.CreateDirectory(thumbs);
        await File.WriteAllBytesAsync(Path.Combine(thumbs, $"{tmdbId}.jpg"), jpeg, cancellationToken);
    }

    // A file an earlier Close Out left among the outbox's thumbnails, and when it was last written.
    private static async Task<string> PutInOutboxAsync(TempRewind rewind, string fileName, byte[] jpeg, DateTime writtenAt, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(InOutbox(rewind, "thumbs"));
        var copy = InOutbox(rewind, "thumbs", fileName);
        await File.WriteAllBytesAsync(copy, jpeg, cancellationToken);
        File.SetLastWriteTimeUtc(copy, writtenAt);
        return copy;
    }

    private static string InOutbox(TempRewind rewind, params string[] path) => Path.Combine([rewind.Paths.Root, "outbox", .. path]);

    // Every file in that folder of the outbox and below, as a path from it with forward slashes, in order.
    private static List<string> OutboxFiles(TempRewind rewind, params string[] folder)
    {
        var outbox = InOutbox(rewind, folder);
        return [.. Directory.GetFiles(outbox, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(outbox, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)];
    }

    private static async Task<JsonElement> ReadCatalogAsync(TempRewind rewind, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(InOutbox(rewind, "catalog.json"), cancellationToken));
        return document.RootElement.Clone();
    }

    // Each movie as JSON with no spaces, field for field as the file has them.
    private static List<string> MoviesIn(JsonElement catalog) =>
        [.. catalog.GetProperty("movies").EnumerateArray().Select(movie => JsonSerializer.Serialize(movie))];

    private static List<(string? Title, int? Year, string? Rating)> TitlesIn(JsonElement catalog) =>
        [.. catalog.GetProperty("movies").EnumerateArray().Select(movie => (
            movie.GetProperty("title").GetString(),
            movie.GetProperty("year").ValueKind == JsonValueKind.Null ? (int?)null : movie.GetProperty("year").GetInt32(),
            movie.GetProperty("rating").GetString()))];

    // Each movie's UPCs, as the file has them, nulls and all.
    private static List<List<string?>> UpcsIn(JsonElement catalog) =>
        [.. catalog.GetProperty("movies").EnumerateArray().Select(movie => movie.GetProperty("upcs").EnumerateArray().Select(upc => upc.GetString()).ToList())];

    private static List<string?> ThumbsIn(JsonElement catalog) =>
        [.. catalog.GetProperty("movies").EnumerateArray().Select(movie => movie.GetProperty("thumb").GetString())];

    // Contexts in which EF Core's warning about a query with two lists it wasn't told how to split throws, rather
    // than going to a log. EF Core compiles a query once for every context that shares its internal services, and
    // warns only then, so a read that another test compiled first would never warn in a test's own log. A warning set
    // to throw is part of what EF Core builds those services for, so these contexts get services of their own, and the
    // read compiles here, whichever test ran first.
    private static IDbContextFactory<RewindDb> SplitWarningThrows(TempRewind rewind) =>
        rewind.ContextsWith(warnings: warnings => warnings.Throw(RelationalEventId.MultipleCollectionIncludeWarning));
}
