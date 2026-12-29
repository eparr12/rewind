using System.Diagnostics;
using System.Globalization;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Rewind.Core.Catalog;
using Rewind.Core.Devices;
using Rewind.Core.Members;
using Rewind.Core.Returns;
using Rewind.Core.Scans;
using Rewind.Core.Shelves;
using Rewind.Core.Sounds;
using Rewind.UI.Dialogs;
using Rewind.UI.Errors;
using Rewind.UI.Screens;

namespace Rewind.UI.Tests.Screens;

public sealed class AskTheClerkTests : BunitContext
{
    private const string BeforeASearch =
        "Type part of a title or a name, type a year, or pick a genre, a rating or a shelf, then press Enter. Can't decide? Press Spin.";
    private const string NotAYear = "The year is four digits, such as 1978, or blank.";
    private const string NotARating = "Pick a rating from the list, or Any.";
    private const string TickTheShelves = "Tick or untick a shelf with Space, then press Enter to save, or Esc to cancel.";
    private const string LookForBox = "#ask-the-clerk-text";
    private const string YearBox = "#ask-the-clerk-year";
    private const string ShelfList = "#ask-the-clerk-shelf";

    // A movie's shelves and its watch log, which open and close together, and the watch log in its place beside them.
    private const string EitherBox = ".movie-shelves, .movie-watch-log";
    private const string WatchLog = ".movie-shelves + .movie-watch-log";

    // The Can't Decide box, by itself in CantDecideTests and here as the screen runs it.
    private const string CantDecideBox = ".ask-the-clerk-prompt + .cant-decide"; // right under the line
    private const string MinutesBox = "#cant-decide-minutes";
    private const string NoMovie = "What'll it be tonight?";
    private const string Spinning = "Spinning... Press Esc to stop.";
    private const string LandedOnHook =
        "Tonight's movie: Hook (1991). It's on the shelf. Press F1 to check it out, or Enter to spin again.";

    // The names, right under that box, and a member's watch log, which opens right under them in the box's place.
    private const string Names = ".cant-decide + .ask-the-clerk-names";
    private const string MemberList = "#ask-the-clerk-member";
    private const string OpenLog = ".ask-the-clerk-names + .member-watch-log";
    private const string ReadingTheLog = "Reading the watch log...";
    private const string DadsLine = "Dad's watch log, newest first: 3 in all. Press Esc to go back.";

    // Longer than the reel holds any title, so each second brings one more.
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    private static readonly KeyboardEventArgs Escape = new() { Key = "Escape" };
    private static readonly KeyboardEventArgs Enter = new() { Key = "Enter" };

    // Jamie Lee Curtis's movies, as Core finds them by her name, some on the shelf and some checked out. Each has a
    // thumbnail of its own, so a list that kept another search's would show it.
    private static readonly MovieHit Halloween = new(1, "Halloween", 1978, "R", OnShelf: true, Thumb: [0xFF, 0xD8, 0xFF, 0xE0]);
    private static readonly MovieHit TradingPlaces = new(2, "Trading Places", 1983, "R", OnShelf: false, Thumb: [0xFF, 0xD8, 0xFF, 0xE1]);
    private static readonly MovieHit FreakyFriday = new(3, "Freaky Friday", 2003, "PG", OnShelf: true, Thumb: [0xFF, 0xD8, 0xFF, 0xE2]);
    private static readonly MovieHit TrueLies = new(4, "True Lies", 1994, "R", OnShelf: false, Thumb: [0xFF, 0xD8, 0xFF, 0xE3]);

    // Build Plan 4.2's movie, which goes on the Halloween and the Christmas shelves.
    private static readonly MovieHit Nightmare = new(5, "The Nightmare Before Christmas", 1993, "PG", OnShelf: true, Thumb: null);

    // The movies spins land on. Casper is what a school night's 100 minutes and PG let in, right at both limits.
    private static readonly SpinPick Hook = new(6, "Hook", 1991, RuntimeMinutes: 142, "PG", Poster: [0xFF, 0xD8, 0xFF, 0xE4]);
    private static readonly SpinPick Casper = new(7, "Casper", 1995, RuntimeMinutes: 100, "PG", Poster: null);

    // Tonight's shelves, as Core lists them: a seasonal shelf in season, then each member's Staff Picks. No Id is in
    // that order, so a list that sorted them would show it.
    private static readonly ShelfRow HalloweenShelf = new(4, "Halloween");
    private static readonly ShelfRow DadsPicks = new(2, "Dad's Staff Picks");
    private static readonly ShelfRow MomsPicks = new(7, "Mom's Staff Picks");

    // Every shelf a movie can go on, as Core reads them for its shelves: Christmas, out of season tonight, then
    // Halloween, then each member's Staff Picks. The movie sits on Halloween and Dad's Staff Picks.
    private static readonly MovieShelfRow ChristmasRow = new(9, "Christmas", new Season(12, 1, 12, 25), HasTheMovie: false);
    private static readonly MovieShelfRow HalloweenRow = new(4, "Halloween", new Season(10, 1, 10, 31), HasTheMovie: true);
    private static readonly MovieShelfRow DadsPicksRow = new(2, "Dad's Staff Picks", Season: null, HasTheMovie: true);
    private static readonly MovieShelfRow MomsPicksRow = new(7, "Mom's Staff Picks", Season: null, HasTheMovie: false);
    private static readonly MovieShelfRow[] ItsShelves = [ChristmasRow, HalloweenRow, DadsPicksRow, MomsPicksRow];

    // Its watch log, as Core reads it: Build Plan 4.4's movie, rated 5, 5 and skipped.
    private static readonly MovieHistory ItsWatchLog = new(
        [new(new(2026, 10, 23), "Dad", 5), new(new(2026, 10, 23), "Mom", 5), new(new(2026, 10, 23), "Sam", Stars: null)]);

    // The names, as Core lists them: by name, with the deactivated among them. No Id is in that order, so a list that
    // sorted them would show it.
    private static readonly MemberRow Dad = new(3, "Dad", "MEM-001", IsActive: true);
    private static readonly MemberRow GrandpaJoe = new(9, "Grandpa Joe", "MEM-002", IsActive: false);
    private static readonly MemberRow Mom = new(1, "Mom", "MEM-004", IsActive: true);
    private static readonly MemberRow Sam = new(5, "Sam", "MEM-003", IsActive: true); // hasn't watched anything

    // What each has watched, as Core reads it, the newest night first. Dad saw Halloween twice, and gave it no stars the
    // first time.
    private static readonly MemberViewing[] DadsLog =
    [
        new(new(2026, 10, 30), "Halloween", 1978, 5),
        new(new(2026, 10, 30), "Camping Trip", Year: null, 1),
        new(new(2026, 10, 23), "Halloween", 1978, Stars: null),
    ];
    private static readonly MemberViewing[] GrandpaJoesLog =
        [new(new(2026, 9, 11), "Hook", 1991, 5), new(new(2026, 9, 4), "Casper", 1995, 3)];
    private static readonly MemberViewing[] MomsLog = [new(new(2026, 10, 23), "Casper", 1995, 4)];

    private readonly FakeCatalogSearch _catalog = new();
    private readonly FakeDisplayShelves _shelves = new();
    private readonly FakeWatchHistory _history = new();
    private readonly FakeScanner _scanner = new();
    private readonly FakeSoundPlayer _sounds = new();
    private readonly FakeTimeProvider _time = new();
    private readonly DialogService _dialogs;
    private readonly ListLogger<AskTheClerk> _log = new();
    private readonly ListLogger<ErrorHub> _errorLog = new();
    private bool _crashed;

    public AskTheClerkTests()
    {
        var errors = new ErrorHub(_errorLog);
        errors.Crashed += () => _crashed = true;
        _dialogs = new DialogService(_sounds);
        _catalog.Choices = Task.FromResult(new SearchChoices(["Horror", "Comedy"], [HalloweenShelf, DadsPicks, MomsPicks], [Dad, GrandpaJoe, Mom, Sam]));
        _catalog.Opening = Opened(ItsShelves);
        _history.Members[Dad.Id] = DadsLog;
        _history.Members[GrandpaJoe.Id] = GrandpaJoesLog;
        _history.Members[Mom.Id] = MomsLog;
        Services.AddSingleton<ICatalogSearch>(_catalog);
        Services.AddSingleton<IDisplayShelves>(_shelves);
        Services.AddSingleton<IWatchHistory>(_history);
        Services.AddSingleton<IScanner>(_scanner);
        Services.AddSingleton<ISoundPlayer>(_sounds);
        Services.AddSingleton<TimeProvider>(_time);
        Services.AddSingleton(_dialogs);
        Services.AddSingleton<ILogger<AskTheClerk>>(_log);
        Services.AddSingleton(errors);
    }

    // UI-3: the clerk can type as soon as the screen opens.
    [Fact]
    public void Render_ScreenOpens_FocusesTheLookForBox()
    {
        var cut = Render<AskTheClerk>();

        AssertFocusedLast(ElementId(cut, LookForBox), focuses: 1);
    }

    // UI-6: before a search, the line says what can be typed and picked, and there's no list yet.
    [Fact]
    public void Render_ScreenOpens_SaysWhatCanBeTypedAndPicked()
    {
        var cut = Render<AskTheClerk>();

        Assert.Equal(BeforeASearch, Prompt(cut));
        Assert.Empty(cut.FindAll(".movie-hits-list"));
    }

    // Any is blank, which Core reads as any genre, then the genres in the order Core gave them.
    [Fact]
    public void Render_Genre_ListsAnyThenCoresGenres()
    {
        var cut = Render<AskTheClerk>();

        var options = cut.FindAll("#ask-the-clerk-genre option");

        Assert.Equal(["Any", "Horror", "Comedy"], options.Select(option => option.TextContent));
        Assert.Equal(["", "Horror", "Comedy"], options.Select(option => option.GetAttribute("value")));
    }

    // Any is blank, then the ratings Core takes.
    [Fact]
    public void Render_Rating_ListsAnyThenTheUsRatings()
    {
        var cut = Render<AskTheClerk>();

        var options = cut.FindAll("#ask-the-clerk-rating option");

        Assert.Equal(["Any", "G", "PG", "PG-13", "R", "NC-17"], options.Select(option => option.TextContent));
        Assert.Equal(["", "G", "PG", "PG-13", "R", "NC-17"], options.Select(option => option.GetAttribute("value")));
    }

    // UI-6: the loading state, as the screen opens, until the genres and the shelves are in, which one answer brings.
    [Fact]
    public async Task Render_ChoicesStillBeingRead_SaysSoUntilTheyAreIn()
    {
        var choices = new TaskCompletionSource<SearchChoices>();
        _catalog.Choices = choices.Task;
        var cut = Render<AskTheClerk>();
        Assert.Equal("Reading the genres and shelves...", Prompt(cut));
        Assert.Equal(["Any"], cut.FindAll("#ask-the-clerk-genre option").Select(option => option.TextContent));
        Assert.Equal(["Any"], cut.FindAll($"{ShelfList} option").Select(option => option.TextContent));

        await cut.InvokeAsync(() => choices.SetResult(new SearchChoices(["Horror", "Comedy"], [DadsPicks], [])));

        Assert.Equal(["Any", "Horror", "Comedy"], cut.FindAll("#ask-the-clerk-genre option").Select(option => option.TextContent));
        Assert.Equal(["Any", "Dad's Staff Picks"], cut.FindAll($"{ShelfList} option").Select(option => option.TextContent));
        Assert.Equal(BeforeASearch, Prompt(cut));
    }

    // ARCH-5: opening the screen is one call to Core, for the genres and the shelves together, and a search, a movie's
    // shelves and Esc make it no more.
    [Fact]
    public async Task Render_ScreenOpens_ReadsTheChoicesOnce()
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);
        await FormButton(cut, "Cancel").ClickAsync(new MouseEventArgs());

        await cut.Find(LookForBox).KeyDownAsync(Escape);

        Assert.Equal(1, _catalog.ChoicesReads);
    }

    // Any is blank, which Core reads as every movie, on a shelf or not, then tonight's shelves in the order Core gave
    // them, each choice its shelf's Id.
    [Fact]
    public void Render_Shelf_ListsAnyThenTonightsShelves()
    {
        var cut = Render<AskTheClerk>();

        var options = cut.FindAll($"{ShelfList} option");

        Assert.Equal(["Any", "Halloween", "Dad's Staff Picks", "Mom's Staff Picks"], options.Select(option => option.TextContent));
        Assert.Equal(["", "4", "2", "7"], options.Select(option => option.GetAttribute("value")));
        Assert.Equal("Any", Chosen(cut.Find(ShelfList)));
    }

    // UI-10: a name typed on F5, a shelf's or a member's, renders as text, so markup in it shows as typed and draws
    // nothing.
    [Fact]
    public void Render_ShelfNamesWithMarkup_ShowThemAsTyped()
    {
        const string Typed = "<i>Halloween</i> & <b>Friends</b>";
        _catalog.Choices = Task.FromResult(new SearchChoices([], [HalloweenShelf with { Name = Typed }], []));

        var cut = Render<AskTheClerk>();

        Assert.Equal(["Any", Typed], cut.FindAll($"{ShelfList} option").Select(option => option.TextContent));
        Assert.Empty(cut.FindAll("i, b"));
    }

    // SEC-5: each box takes no more than Core reads. Core does the real checking.
    [Fact]
    public void Render_Boxes_CapHowMuchFits()
    {
        var cut = Render<AskTheClerk>();

        var caps = cut.FindAll(".ask-the-clerk-search input").Select(box => (box.Id, box.GetAttribute("maxlength")));

        Assert.Equal([("ask-the-clerk-text", "200"), ("ask-the-clerk-year", "4")], caps);
    }

    // UI-3: Search is the default button, the form's one submit button, which Enter in a box or a list presses, drawn
    // with the dark border of a Windows 98 dialog's default. No other button is drawn so: Spin, in the Can't Decide box,
    // is a plain one.
    [Fact]
    public void Render_Buttons_SearchIsTheDefault()
    {
        var cut = Render<AskTheClerk>();

        var search = Assert.Single(cut.FindAll(".ask-the-clerk-search button"));

        Assert.Equal(("Search", "submit"), (search.TextContent, search.GetAttribute("type")));
        Assert.Contains("default", search.ClassList);
        Assert.Single(cut.FindAll("button.default"));
    }

    // ARCH-5: one call to Core for each search, with each box in its own place, and the shelf as Core gave its Id. A
    // text box submits its form by itself, and keyboard.js has Enter in a list submit the list's own form, so each box
    // and list is in the one Search submits.
    [Theory]
    [InlineData(LookForBox)]
    [InlineData("#ask-the-clerk-genre")]
    [InlineData(YearBox)]
    [InlineData("#ask-the-clerk-rating")]
    [InlineData(ShelfList)]
    public async Task Submit_EnterInEachBoxOrList_SearchesOnceWithEachBoxInItsPlace(string control)
    {
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, "curtis", "Horror", "1978", "R", DadsPicks);
        var form = cut.Find(control).Closest("form");
        Assert.NotNull(form);

        await form.SubmitAsync();

        Assert.Equal([("curtis", "Horror", "1978", "R", 2)], _catalog.Searches);
    }

    [Fact]
    public async Task ClickSearch_BoxesFilledIn_SearchesOnceWithEachBoxInItsPlace()
    {
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, "curtis", "Horror", "1978", "R", MomsPicks);

        await cut.Find("button").ClickAsync(new MouseEventArgs());

        Assert.Equal([("curtis", "Horror", "1978", "R", 7)], _catalog.Searches);
    }

    // Any is blank, and Core reads a blank box as nothing picked, so nothing typed or picked lists the whole catalog.
    [Fact]
    public async Task Submit_NothingTypedOrPicked_SendsEachBoxBlank()
    {
        var cut = Render<AskTheClerk>();

        await SubmitAsync(cut);

        Assert.Equal([("", "", "", "", null)], _catalog.Searches);
    }

    // SEC-5: the screen hands Core what was typed, spaces and all, and Core cleans it.
    [Fact]
    public async Task Submit_SpacesAroundWhatWasTyped_SendsItAsTyped()
    {
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, " Jamie Lee Curtis ", year: "1978 ");

        await SubmitAsync(cut);

        Assert.Equal([(" Jamie Lee Curtis ", "", "1978 ", "", null)], _catalog.Searches);
    }

    // UI-6: the loading state.
    [Fact]
    public void Submit_CoreStillSearching_SaysSo()
    {
        _catalog.Search = new TaskCompletionSource<SearchResult>().Task;
        var cut = Render<AskTheClerk>();

        _ = SubmitAsync(cut);

        Assert.Equal("Searching...", Prompt(cut));
    }

    // Each Enter submits again, and the first search's answer is on its way.
    [Fact]
    public async Task Submit_TwiceWhileSearching_SearchesOnce()
    {
        var searched = new TaskCompletionSource<SearchResult>();
        _catalog.Search = searched.Task;
        var cut = Render<AskTheClerk>();
        var first = SubmitAsync(cut);

        var second = SubmitAsync(cut);

        await cut.InvokeAsync(() => searched.SetResult(new SearchResult(SearchStatus.Searched, [Halloween], MoreMatched: false)));
        await first;
        await second;
        Assert.Single(_catalog.Searches);
    }

    // Build Plan 4.1's Done when, as the clerk sees it: an actor's name lists their movies, and each says whether a
    // case of it is on the shelf. Core's own tests pin the search itself.
    [Fact]
    public async Task Submit_DoneWhen_AnActorsNameListsTheirMoviesWithTheOnesOnTheShelfMarked()
    {
        _catalog.Search = Found(Halloween, TradingPlaces);
        var cut = Render<AskTheClerk>();

        await SearchForAsync(cut, "Jamie Lee Curtis");

        Assert.Equal("Jamie Lee Curtis", Assert.Single(_catalog.Searches).Text);
        Assert.Equal(
            [("Halloween", "On the shelf"), ("Trading Places", "Checked out")],
            Rows(cut).Select(row => (Title(row), row.Children[3].TextContent)));
    }

    // UI-3: the arrow keys work in the list at once.
    [Fact]
    public async Task Submit_Found_FocusesTheListsFirstRow()
    {
        _catalog.Search = Found(Halloween, TradingPlaces);
        var cut = Render<AskTheClerk>();

        await SubmitAsync(cut);

        AssertFocusedLast(ElementId(cut, ".movie-hits-list tbody tr"), focuses: 2);
    }

    // The list sets itself up once, as it opens, so each search has a list of its own: its own rows, with its own
    // thumbnails, and its first row focused.
    [Fact]
    public async Task Submit_SecondSearch_ShowsItsOwnRowsAndThumbsWithItsFirstRowFocused()
    {
        _catalog.Search = Found(Halloween, TradingPlaces);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        _catalog.Search = Found(FreakyFriday, TrueLies);

        await SubmitAsync(cut);

        var firstRow = ElementId(cut, ".movie-hits-list tbody tr");
        Assert.Equal(["Freaky Friday", "True Lies"], Rows(cut).Select(Title));
        Assert.Equal(
            ["data:image/jpeg;base64,/9j/4g==", "data:image/jpeg;base64,/9j/4w=="],
            cut.FindAll(".movie-hits-list img").Select(thumb => thumb.GetAttribute("src")));
        AssertFocusedLast(firstRow, focuses: 3);
    }

    // UI-6: how many came back, and how many of those are on the shelf.
    [Theory]
    [InlineData("3 movies. 2 are on the shelf.", true, false, true)]
    [InlineData("1 movie. 1 is on the shelf.", true)]
    [InlineData("2 movies. 0 are on the shelf.", false, false)]
    public async Task Submit_Found_SaysHowManyAndHowManyAreOnTheShelf(string line, params bool[] onShelf)
    {
        _catalog.Search = Found([.. onShelf.Select((on, i) => new MovieHit(i + 1, $"Movie {i + 1}", 1978, "R", on, Thumb: null))]);
        var cut = Render<AskTheClerk>();

        await SubmitAsync(cut);

        Assert.Equal(line, Prompt(cut));
    }

    // Core holds the first of them when more matched, and the number is how many came back.
    [Fact]
    public async Task Submit_MoreMatched_SaysTheseAreTheFirstAndToTypeMore()
    {
        _catalog.Search = Task.FromResult(new SearchResult(SearchStatus.Searched, [Halloween, TradingPlaces, FreakyFriday], MoreMatched: true));
        var cut = Render<AskTheClerk>();

        await SubmitAsync(cut);

        Assert.Equal("The first 3 movies. 2 are on the shelf. Type more to narrow it down.", Prompt(cut));
    }

    // UI-6: the empty state, for a search that asked for something.
    [Fact]
    public async Task Submit_NothingMatches_SaysToCheckTheSpelling()
    {
        var cut = Render<AskTheClerk>();

        await SearchForAsync(cut, "hallowen");

        Assert.Equal("Nothing in the store matches. Check the spelling, then press Enter.", Prompt(cut));
        Assert.Empty(cut.FindAll(".movie-hits-list"));
    }

    // Any one box asked for something, so finding nothing is about what was asked, not the store.
    [Theory]
    [InlineData("curtis", "", "", "")]
    [InlineData("", "Horror", "", "")]
    [InlineData("", "", "1978", "")]
    [InlineData("", "", "", "R")]
    public async Task Submit_OneBoxFilledInAndNothingFound_SaysToCheckTheSpelling(string text, string genre, string year, string rating)
    {
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, text, genre, year, rating);

        await SubmitAsync(cut);

        Assert.Equal("Nothing in the store matches. Check the spelling, then press Enter.", Prompt(cut));
    }

    // Nothing typed or picked asks for the whole catalog, so finding nothing means the store has nothing listed.
    [Fact]
    public async Task Submit_NothingAskedAndNothingFound_SaysTheStoreHasNoMoviesYet()
    {
        var cut = Render<AskTheClerk>();

        await SubmitAsync(cut);

        Assert.Equal("The store has no movies yet. Press F4 to add one.", Prompt(cut));
    }

    // Core reads a box of only spaces as blank, so that's nothing asked too.
    [Fact]
    public async Task Submit_OnlySpacesTypedAndNothingFound_SaysTheStoreHasNoMoviesYet()
    {
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, "   ", year: " ");

        await SubmitAsync(cut);

        Assert.Equal("The store has no movies yet. Press F4 to add one.", Prompt(cut));
    }

    // UI-6: a shelf alone asks for the movies on it, so finding nothing means nothing is on it yet, and the line says
    // how to put a movie there: Esc clears the search, shelf and all, for one that finds the movie.
    [Fact]
    public async Task Submit_OnlyAShelfPickedAndNothingFound_SaysNothingIsOnItYetAndHowToPutAMovieThere()
    {
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, "  ", shelf: DadsPicks);

        await SubmitAsync(cut);

        Assert.Equal(
            "Nothing is on Dad's Staff Picks yet. To put a movie there, press Esc, search for it, then press Enter on it.",
            Prompt(cut));
        Assert.Equal(("  ", "", "", "", 2), Assert.Single(_catalog.Searches));
    }

    // A shelf and any one box asked for something more, so finding nothing is about what was asked, as without a
    // shelf.
    [Theory]
    [InlineData("curtis", "", "", "")]
    [InlineData("", "Horror", "", "")]
    [InlineData("", "", "1978", "")]
    [InlineData("", "", "", "R")]
    public async Task Submit_AShelfAndAnotherBoxAndNothingFound_SaysToCheckTheSpelling(string text, string genre, string year, string rating)
    {
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, text, genre, year, rating, HalloweenShelf);

        await SubmitAsync(cut);

        Assert.Equal("Nothing in the store matches. Check the spelling, then press Enter.", Prompt(cut));
    }

    // The line is about the search that ran, so a shelf picked after it changes nothing until Enter.
    [Fact]
    public async Task Change_ShelfAfterASearchOfOneAlone_TheLineStillNamesTheOneSearched()
    {
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, shelf: HalloweenShelf);
        await SubmitAsync(cut);

        await PickShelfAsync(cut, MomsPicks);

        Assert.Equal(
            "Nothing is on Halloween yet. To put a movie there, press Esc, search for it, then press Enter on it.",
            Prompt(cut));
    }

    // A shelf with movies on it is a search like any other.
    [Fact]
    public async Task Submit_OnlyAShelfPickedAndFound_SaysHowManyAndHowManyAreOnTheShelf()
    {
        _catalog.Search = Found(Halloween, TradingPlaces);
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, shelf: HalloweenShelf);

        await SubmitAsync(cut);

        Assert.Equal("2 movies. 1 is on the shelf.", Prompt(cut));
        Assert.Equal(["Halloween", "Trading Places"], Rows(cut).Select(Title));
    }

    // NET-12: a year that isn't one is the clerk's to fix, so the line says how, in Intake's words, not a dialog, and
    // the cursor goes back to the Year box.
    [Fact]
    public async Task Submit_NotAYear_SaysTheYearIsFourDigitsAndPutsTheCursorInTheYearBox()
    {
        _catalog.Search = DidNotRun(SearchStatus.NotAYear);
        var cut = Render<AskTheClerk>();
        var yearBox = ElementId(cut, YearBox);
        await FillInAsync(cut, year: "78");

        await SubmitAsync(cut);

        Assert.Equal(NotAYear, Prompt(cut));
        AssertFocusedLast(yearBox, focuses: 2);
        Assert.Null(_dialogs.Current);
    }

    // The list can't send a rating that isn't one, but Core still says so if it did, as Intake's form does.
    [Fact]
    public async Task Submit_NotARating_SaysToPickOneFromTheList()
    {
        _catalog.Search = DidNotRun(SearchStatus.NotARating);
        var cut = Render<AskTheClerk>();

        await SubmitAsync(cut);

        Assert.Equal(NotARating, Prompt(cut));
        Assert.Null(_dialogs.Current);
    }

    // A search that didn't run found nothing, so the last search's hits go with it.
    [Theory]
    [InlineData(SearchStatus.NotAYear)]
    [InlineData(SearchStatus.NotARating)]
    public async Task Submit_DidNotRun_ClearsTheHitsItHad(SearchStatus status)
    {
        _catalog.Search = Found(Halloween);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        _catalog.Search = DidNotRun(status);

        await SubmitAsync(cut);

        Assert.Empty(cut.FindAll(".movie-hits-list"));
    }

    // UI-6: what's happening comes first, even over what was wrong with the last search.
    [Fact]
    public async Task Submit_AfterARefusal_SaysItsSearching()
    {
        _catalog.Search = DidNotRun(SearchStatus.NotAYear);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        _catalog.Search = new TaskCompletionSource<SearchResult>().Task;

        _ = SubmitAsync(cut);

        Assert.Equal("Searching...", Prompt(cut));
    }

    // Fixed and searched, the line stops saying what was wrong.
    [Fact]
    public async Task Submit_RanAfterARefusal_SaysWhatItFound()
    {
        _catalog.Search = DidNotRun(SearchStatus.NotAYear);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        _catalog.Search = Found(Halloween);

        await SubmitAsync(cut);

        Assert.Equal("1 movie. 1 is on the shelf.", Prompt(cut));
    }

    // OBS-5: a status the screen doesn't know, such as one Core gained later, is a bug, so it goes to the screen's
    // ErrorBoundary rather than doing nothing.
    [Fact]
    public async Task Submit_SearchAnswersAStatusTheScreenDoesNotKnow_Throws()
    {
        _catalog.Search = DidNotRun((SearchStatus)99);
        var cut = Render<AskTheClerk>();

        await Assert.ThrowsAsync<UnreachableException>(() => SubmitAsync(cut));
    }

    // While the screen is open, a failure goes to its ErrorBoundary, not to ErrorHub.
    [Fact]
    public async Task Submit_SearchFails_HandsItToTheErrorBoundary()
    {
        _catalog.Search = Task.FromException<SearchResult>(new InvalidOperationException("The search failed."));
        var cut = Render<AskTheClerk>();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => SubmitAsync(cut));

        Assert.Equal("The search failed.", thrown.Message);
        Assert.False(_crashed);
    }

    // The same for the read of the genres and the shelves, as the screen opens.
    [Fact]
    public async Task Render_ChoicesReadFails_HandsItToTheErrorBoundary()
    {
        var choices = new TaskCompletionSource<SearchChoices>();
        _catalog.Choices = choices.Task;
        _ = Render<AskTheClerk>();

        await Renderer.Dispatcher.InvokeAsync(() => choices.SetException(new InvalidOperationException("The read failed.")));

        Assert.True(Renderer.UnhandledException.IsCompleted);
        Assert.False(_crashed);
    }

    // UI-3: Esc in the search clears it, from any box, list or button: the text, the three lists back on Any, and the
    // hits.
    [Theory]
    [InlineData(LookForBox)]
    [InlineData("#ask-the-clerk-genre")]
    [InlineData(YearBox)]
    [InlineData("#ask-the-clerk-rating")]
    [InlineData(ShelfList)]
    [InlineData("button")]
    public async Task KeyDownEscape_InTheSearch_ClearsTheBoxesThePicksAndTheHits(string control)
    {
        _catalog.Search = Found(Halloween, TradingPlaces);
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, "curtis", "Horror", "1978", "R", DadsPicks);
        await SubmitAsync(cut);

        await cut.Find(control).KeyDownAsync(Escape);

        Assert.Equal(("", "", "", "", ""), Boxes(cut));
        Assert.Equal(["Any", "Any", "Any"], cut.FindAll(".ask-the-clerk-search select").Select(Chosen));
        Assert.Empty(cut.FindAll(".movie-hits-list"));
        Assert.Equal(BeforeASearch, Prompt(cut));
    }

    // The clerk can type the next search at once.
    [Fact]
    public async Task KeyDownEscape_InTheSearch_PutsTheCursorInTheLookForBox()
    {
        var cut = Render<AskTheClerk>();
        var lookFor = ElementId(cut, LookForBox);

        await cut.Find(YearBox).KeyDownAsync(Escape);

        AssertFocusedLast(lookFor, focuses: 2);
    }

    [Fact]
    public async Task KeyDownEscape_AfterARefusal_StopsSayingWhy()
    {
        _catalog.Search = DidNotRun(SearchStatus.NotAYear);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);

        await cut.Find(YearBox).KeyDownAsync(Escape);

        Assert.Equal(BeforeASearch, Prompt(cut));
    }

    // Not while Core answers: the answer would land on a search that had been cleared. It shows what it found for
    // what's still in the boxes.
    [Fact]
    public async Task KeyDownEscape_WhileSearching_ClearsNothing()
    {
        var searched = new TaskCompletionSource<SearchResult>();
        _catalog.Search = searched.Task;
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, "curtis", "Horror", "1978", "R", DadsPicks);
        var search = SubmitAsync(cut);

        await cut.Find(LookForBox).KeyDownAsync(Escape);

        await cut.InvokeAsync(() => searched.SetResult(new SearchResult(SearchStatus.Searched, [Halloween], MoreMatched: false)));
        await search;
        Assert.Equal(("curtis", "Horror", "1978", "R", "2"), Boxes(cut));
        Assert.Equal(["Halloween"], Rows(cut).Select(Title));
    }

    [Fact]
    public async Task KeyDown_AnyOtherKeyInTheSearch_ClearsNothing()
    {
        _catalog.Search = Found(Halloween);
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, "curtis", "Horror", "1978", "R", DadsPicks);
        await SubmitAsync(cut);

        await cut.Find(LookForBox).KeyDownAsync(new KeyboardEventArgs { Key = "a" });

        Assert.Equal(("curtis", "Horror", "1978", "R", "2"), Boxes(cut));
        Assert.Equal(["Halloween"], Rows(cut).Select(Title));
    }

    // UI-3: Esc on the list puts the cursor back in the Look for box. The box keeps what was typed, with the cursor
    // after it, so typing adds to it, and a second Esc starts over.
    [Fact]
    public async Task KeyDownEscape_OnTheList_PutsTheCursorInTheLookForBox()
    {
        _catalog.Search = Found(Halloween, TradingPlaces);
        var cut = Render<AskTheClerk>();
        var lookFor = ElementId(cut, LookForBox);
        await SubmitAsync(cut);

        await Rows(cut)[1].KeyDownAsync(Escape);

        AssertFocusedLast(lookFor, focuses: 3);
    }

    // The cursor moves once: the screen redraws as the clerk types or picks, and a redraw never pulls the cursor back
    // to the box from the list the clerk picked in.
    [Fact]
    public async Task Change_PickAfterEscOnTheList_LeavesTheCursorWhereTheClerkPutIt()
    {
        _catalog.Search = Found(Halloween, TradingPlaces);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await Rows(cut)[1].KeyDownAsync(Escape);

        await cut.Find("#ask-the-clerk-genre").ChangeAsync(new ChangeEventArgs { Value = "Horror" });

        JSInterop.VerifyFocusAsyncInvoke(3); // the box as the screen opened, the list's first row, then the box again
    }

    // And goes no further, as Which movie?'s Esc stops at its picker: the list sits outside the search, so the
    // search's own Esc, which would clear it, never hears it.
    [Fact]
    public async Task KeyDownEscape_OnTheList_LeavesTheSearchAndItsHits()
    {
        _catalog.Search = Found(Halloween, TradingPlaces);
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, "curtis", "Horror", "1978", "R", DadsPicks);
        await SubmitAsync(cut);

        await Rows(cut)[1].KeyDownAsync(Escape);

        Assert.Equal(("curtis", "Horror", "1978", "R", "2"), Boxes(cut));
        Assert.Equal(["Halloween", "Trading Places"], Rows(cut).Select(Title));
        Assert.Equal("2 movies. 1 is on the shelf.", Prompt(cut));
    }

    // Ask the Clerk takes no scans, so each kind says so, and where it goes.
    [Theory]
    [InlineData(ScanKind.StoreLabel, "RV-00042")]
    [InlineData(ScanKind.MemberCard, "MEM-001")]
    [InlineData(ScanKind.Concession, "CON-POPCORN")]
    [InlineData(ScanKind.Upc, "032429258373")]
    public async Task Scanned_AnyStoreBarcode_SaysWhichScreenTakesIt(ScanKind kind, string code)
    {
        var cut = Render<AskTheClerk>();

        await ScanAsync(cut, kind, code);

        var dialog = Assert.IsType<Dialog>(_dialogs.Current);
        Assert.Equal(
            ("Ask the Clerk doesn't take scans.\n\nPress F1 to check out, F2 to return a movie or F4 to add one, then scan again.", DialogIcon.Warning),
            (dialog.Message, dialog.Icon));
        Assert.Empty(_catalog.Searches);
    }

    // HW-5: ScannerHub logged it and played the chord, so the screen has nothing to add.
    [Fact]
    public async Task Scanned_UnknownBarcode_DoesNothing()
    {
        var cut = Render<AskTheClerk>();

        await ScanAsync(cut, ScanKind.Unknown, "WHAT-IS-THIS");

        Assert.Null(_dialogs.Current);
        Assert.Empty(_log.Entries);
    }

    // One thing at a time, as on Return.
    [Fact]
    public async Task Scanned_WhileSearching_IsIgnoredAndLogged()
    {
        _catalog.Search = new TaskCompletionSource<SearchResult>().Task;
        var cut = Render<AskTheClerk>();
        _ = SubmitAsync(cut);

        await ScanAsync(cut, ScanKind.StoreLabel, "RV-00042");

        Assert.Null(_dialogs.Current);
        AssertLoggedIgnored("Ignored the StoreLabel RV-00042: Ask the Clerk is still busy or a dialog is open");
    }

    // UI-5: as in Windows 98, an open dialog is answered first. A second dialog would replace it, with a second chord.
    [Fact]
    public async Task Scanned_WhileADialogIsOpen_IsIgnoredAndLogged()
    {
        var cut = Render<AskTheClerk>();
        await ScanAsync(cut, ScanKind.MemberCard, "MEM-001");

        await ScanAsync(cut, ScanKind.StoreLabel, "RV-00042");

        Assert.Equal([Sound.Error], _sounds.Played);
        AssertLoggedIgnored("Ignored the StoreLabel RV-00042: Ask the Clerk is still busy or a dialog is open");
    }

    // The scanner outlives the screen, so the screen stops listening when the clerk leaves it.
    [Fact]
    public async Task Dispose_ClerkLeavesTheScreen_StopsListeningForScans()
    {
        _ = Render<AskTheClerk>();

        await DisposeComponentsAsync();

        Assert.False(_scanner.IsListenedTo);
    }

    // A scan the scanner's thread raised just before the clerk left reaches the screen afterwards. The screen has
    // closed, so no dialog opens over the next one, and nothing is raised.
    [Fact]
    public async Task Dispose_ScanRaisedJustBefore_RaisesNothing()
    {
        _ = Render<AskTheClerk>();
        var raisedJustBefore = _scanner.RaisedBeforeStopping();
        await DisposeComponentsAsync();

        raisedJustBefore(new Scan(ScanKind.StoreLabel, "RV-00042"));
        await Renderer.Dispatcher.InvokeAsync(() => { }); // queued behind anything the scan started

        Assert.Null(_dialogs.Current);
        Assert.False(Renderer.UnhandledException.IsCompleted);
        Assert.False(_crashed);
    }

    [Fact]
    public async Task Dispose_WhileReadingTheChoices_CancelsTheRead()
    {
        _catalog.Choices = new TaskCompletionSource<SearchChoices>().Task;
        _ = Render<AskTheClerk>();

        await DisposeComponentsAsync();

        Assert.True(_catalog.LastToken.IsCancellationRequested);
    }

    [Fact]
    public async Task Dispose_WhileSearching_CancelsTheSearch()
    {
        _catalog.Search = new TaskCompletionSource<SearchResult>().Task;
        var cut = Render<AskTheClerk>();
        _ = SubmitAsync(cut);

        await DisposeComponentsAsync();

        Assert.True(_catalog.LastToken.IsCancellationRequested);
    }

    // ADR-0011: an answer that arrives after the clerk left, rather than being cancelled, draws nothing and moves no
    // cursor, since the screen has gone: hits, or a year that isn't one, whose cursor would go to the Year box.
    [Theory]
    [InlineData(SearchStatus.Searched)]
    [InlineData(SearchStatus.NotAYear)]
    public async Task Dispose_SearchAnswersAfterTheClerkLeft_ShowsNothing(SearchStatus status)
    {
        var searched = new TaskCompletionSource<SearchResult>();
        _catalog.Search = searched.Task;
        var cut = Render<AskTheClerk>();
        var search = SubmitAsync(cut);
        await DisposeComponentsAsync();

        searched.SetResult(new SearchResult(status, status == SearchStatus.Searched ? [Halloween, TradingPlaces] : [], MoreMatched: false));
        await Renderer.Dispatcher.InvokeAsync(() => { }); // queued behind the screen's own continuation
        await search;

        JSInterop.VerifyFocusAsyncInvoke(); // the Look for box's, as the screen opened, and no other
        Assert.Null(_dialogs.Current);
        Assert.False(Renderer.UnhandledException.IsCompleted);
    }

    // The cancellation leaving causes goes nowhere: WhileBusyAsync catches it.
    [Fact]
    public async Task Dispose_WhileSearching_RaisesNothingOnceCancelled()
    {
        var searched = new TaskCompletionSource<SearchResult>();
        _catalog.Search = searched.Task;
        var cut = Render<AskTheClerk>();
        var search = SubmitAsync(cut);
        await DisposeComponentsAsync();

        searched.SetCanceled(_catalog.LastToken); // as EF Core ends a query whose token was cancelled
        await search;

        Assert.False(Renderer.UnhandledException.IsCompleted);
        Assert.False(_crashed);
    }

    // #83's route: a search that fails after the clerk left has no screen to show it on, so it goes to ErrorHub, and
    // it's the exception the search threw, for the log to keep its details (OBS-4).
    [Fact]
    public async Task Dispose_WhileSearching_ReportsAFailureToErrorHub()
    {
        var searched = new TaskCompletionSource<SearchResult>();
        _catalog.Search = searched.Task;
        var cut = Render<AskTheClerk>();
        var search = SubmitAsync(cut);
        await DisposeComponentsAsync();
        var failure = new InvalidOperationException("The search failed.");

        searched.SetException(failure);
        await search;

        Assert.True(_crashed);
        Assert.Equal([(LogLevel.Error, "Unhandled exception from AskTheClerk; reported to the shell", (Exception?)failure)], _errorLog.Entries);
    }

    // The genres and the shelves wait in the busy line too, so a read of them that fails after the clerk left takes the
    // same route.
    [Fact]
    public async Task Dispose_WhileReadingTheChoices_ReportsAFailureToErrorHub()
    {
        var choices = new TaskCompletionSource<SearchChoices>();
        _catalog.Choices = choices.Task;
        _ = Render<AskTheClerk>();
        await DisposeComponentsAsync();
        var failure = new InvalidOperationException("The read failed.");

        await Renderer.Dispatcher.InvokeAsync(() => choices.SetException(failure));

        Assert.True(_crashed);
        Assert.Equal([(LogLevel.Error, "Unhandled exception from AskTheClerk; reported to the shell", (Exception?)failure)], _errorLog.Entries);
        Assert.False(Renderer.UnhandledException.IsCompleted);
    }

    // ARCH-5: Enter or a double-click on a movie asks Core once for every shelf it can go on and its watch log, then
    // opens them in the list's place, the form named for the movie, with the shelves it sits on ticked as Core read
    // them, and the watch log beside it.
    [Theory]
    [InlineData("Enter")]
    [InlineData("a double-click")]
    public async Task Pick_EnterOrADoubleClickOnAMovie_ReadsItOnceThenOpensItsShelvesAndItsWatchLog(string way)
    {
        _catalog.Search = Found(Halloween, Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);

        await (way == "Enter" ? Rows(cut)[1].KeyDownAsync(Enter) : Rows(cut)[1].DoubleClickAsync(new MouseEventArgs()));

        Assert.Equal([5], _catalog.Openings);
        Assert.Equal("Shelves for The Nightmare Before Christmas (1993)", Form(cut).QuerySelector("legend")?.TextContent);
        Assert.Equal([false, true, true, false], Checkboxes(cut).Select(checkbox => checkbox.HasAttribute("checked")));
        Assert.Single(cut.FindAll(WatchLog));
    }

    // Build Plan 4.4's Done when, as the clerk sees it: a movie rated 5, 5 and skipped shows an average of 5.0, and the
    // one who skipped is in the list all the same.
    [Fact]
    public async Task Pick_DoneWhen_ShowsAnAverageOfFiveBesideTheShelves()
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);

        await OpenShelvesAsync(cut);

        Assert.Equal("The family gives it 5.0 stars, from 2 ratings.", cut.Find($"{WatchLog} p").TextContent);
        Assert.Equal(3, cut.FindAll($"{WatchLog} tbody tr").Count);
    }

    // UI-3: the shelves come first, so the cursor starts on the first of them, or on OK when there are none, and never
    // in the watch log.
    [Theory]
    [InlineData(true, "#movie-shelves-9")]
    [InlineData(false, ".movie-shelves button")]
    public async Task Pick_WithShelvesOrWithout_PutsTheCursorInTheShelvesWithTheWatchLogBesideThem(bool hasShelves, string cursor)
    {
        _catalog.Search = Found(Nightmare);
        _catalog.Opening = Opened(hasShelves ? ItsShelves : []);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);

        await OpenShelvesAsync(cut);

        AssertFocusedLast(ElementId(cut, cursor), focuses: 3); // the box, the list's first row, then this
        Assert.Single(cut.FindAll(WatchLog));
    }

    // While the shelves are open, the list stays in the page out of sight, the same list with its rows, and the search
    // ignores the mouse and Tab, so Shift+Tab from the first checkbox can't land on Search.
    [Fact]
    public async Task Pick_ShelvesOpen_PutTheListOutOfSightAndTheSearchOutOfReach()
    {
        _catalog.Search = Found(Halloween, Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        var list = cut.FindComponent<MovieHits>().Instance;

        await OpenShelvesAsync(cut, row: 1);

        Assert.True(cut.Find(".movie-hits-list").HasAttribute("hidden"));
        Assert.Same(list, cut.FindComponent<MovieHits>().Instance);
        Assert.Equal(["Halloween", "The Nightmare Before Christmas"], Rows(cut).Select(Title));
        Assert.True(cut.Find(".ask-the-clerk-search").HasAttribute("inert"));
    }

    // Before a pick, the list is in sight and the search in reach.
    [Fact]
    public async Task Submit_Found_ShowsTheListWithTheSearchInReach()
    {
        _catalog.Search = Found(Halloween, Nightmare);
        var cut = Render<AskTheClerk>();

        await SubmitAsync(cut);

        Assert.False(cut.Find(".movie-hits-list").HasAttribute("hidden"));
        Assert.False(cut.Find(".ask-the-clerk-search").HasAttribute("inert"));
        Assert.Empty(cut.FindAll(EitherBox));
    }

    // UI-6: the loading state, until Core has read the movie's shelves and its watch log.
    [Fact]
    public async Task Pick_CoreStillReading_SaysSo()
    {
        _catalog.Search = Found(Nightmare);
        _catalog.Opening = new TaskCompletionSource<OpenedMovie>().Task;
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);

        _ = OpenShelvesAsync(cut);

        Assert.Equal("Reading the movie's shelves and watch log...", Prompt(cut));
        Assert.Empty(cut.FindAll(EitherBox));
    }

    // UI-6: the line says what Space, Enter and Esc do in the form.
    [Fact]
    public async Task Pick_ShelvesOpen_SayWhatSpaceEnterAndEscDo()
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);

        await OpenShelvesAsync(cut);

        Assert.Equal(TickTheShelves, Prompt(cut));
    }

    // Each Enter on a row asks to open its movie, and the first one's answer is on its way.
    [Fact]
    public async Task KeyDownEnter_TwiceWhileReading_ReadsOnce()
    {
        var reading = new TaskCompletionSource<OpenedMovie>();
        _catalog.Search = Found(Halloween, Nightmare);
        _catalog.Opening = reading.Task;
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        var first = OpenShelvesAsync(cut, row: 1);

        var second = OpenShelvesAsync(cut, row: 0);

        await cut.InvokeAsync(() => reading.SetResult(new(ItsShelves, ItsWatchLog)));
        await first;
        await second;
        Assert.Equal([5], _catalog.Openings);
        Assert.Single(cut.FindAll(".movie-shelves"));
    }

    // Build Plan 4.2's Done when, as the clerk does it: The Nightmare Before Christmas, ticked onto Christmas beside
    // Halloween, is saved on both, in one call to Core with the movie and the ticked shelves (ARCH-5), and the line
    // names them.
    [Fact]
    public async Task Save_DoneWhen_PutsTheNightmareBeforeChristmasOnHalloweenAndChristmas()
    {
        _catalog.Search = Found(Nightmare);
        _catalog.Opening = Opened([ChristmasRow, HalloweenRow]);
        _shelves.SettingMovieShelves = Task.FromResult<IReadOnlyList<MovieShelfRow>>([ChristmasRow with { HasTheMovie = true }, HalloweenRow]);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);
        await TickAsync(cut, ChristmasRow, ticked: true);

        await SaveAsync(cut);

        Assert.Equal(["SetMovieShelves 5 [9, 4]"], _shelves.Calls);
        Assert.Equal("Shelves for The Nightmare Before Christmas (1993): Christmas and Halloween.", Prompt(cut));
        Assert.Empty(cut.FindAll(EitherBox));
    }

    // UI-6: the line names each shelf the movie is on now, as Core saved them and in Core's order, or says it's on
    // none, with the movie's title and year, as the form's group box names it. An unknown year is left out (DATA-3).
    [Theory]
    [InlineData("several", "Shelves for The Nightmare Before Christmas (1993): Christmas, Halloween and Dad's Staff Picks.")]
    [InlineData("two", "Shelves for The Nightmare Before Christmas (1993): Halloween and Dad's Staff Picks.")]
    [InlineData("one", "Shelves for The Nightmare Before Christmas (1993): Mom's Staff Picks.")]
    [InlineData("none", "Shelves for The Nightmare Before Christmas (1993): none.")]
    [InlineData("none, with no year", "Shelves for The Nightmare Before Christmas: none.")]
    public async Task Save_Saved_NamesEachShelfTheMovieIsOnNow(string onShelves, string line)
    {
        _catalog.Search = Found(onShelves == "none, with no year" ? Nightmare with { Year = null } : Nightmare);
        _shelves.SettingMovieShelves = Task.FromResult<IReadOnlyList<MovieShelfRow>>(onShelves switch
        {
            "several" => [ChristmasRow with { HasTheMovie = true }, HalloweenRow, DadsPicksRow, MomsPicksRow],
            "two" => ItsShelves,
            "one" => [ChristmasRow, HalloweenRow with { HasTheMovie = false }, DadsPicksRow with { HasTheMovie = false }, MomsPicksRow with { HasTheMovie = true }],
            _ => [ChristmasRow, HalloweenRow with { HasTheMovie = false }, DadsPicksRow with { HasTheMovie = false }, MomsPicksRow],
        });
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);

        await SaveAsync(cut);

        Assert.Equal(line, Prompt(cut));
    }

    // Save hands Core every shelf that's ticked, changed or not, and none ticked takes the movie off every shelf.
    [Fact]
    public async Task Save_EverythingUnticked_SavesNoShelves()
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);
        await TickAsync(cut, HalloweenRow, ticked: false);
        await TickAsync(cut, DadsPicksRow, ticked: false);

        await SaveAsync(cut);

        Assert.Equal(["SetMovieShelves 5 []"], _shelves.Calls);
    }

    // UI-3: the cursor goes back to the movie's row, here the second of three, so the arrow keys and Enter go on from
    // there.
    [Fact]
    public async Task Save_Saved_PutsTheCursorBackOnTheMoviesRow()
    {
        _catalog.Search = Found(Halloween, Nightmare, TradingPlaces);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        var nightmaresRow = RowIds(cut)[1];
        await Rows(cut)[1].FocusAsync(new FocusEventArgs());
        await OpenShelvesAsync(cut, row: 1);

        await SaveAsync(cut);

        AssertFocusedLast(nightmaresRow, focuses: 4); // the box, the list's first row, the first checkbox, then the row
        Assert.Equal("The Nightmare Before Christmas", Title(cut.Find(".movie-hits-list tbody tr.highlighted")));
    }

    // Once the shelves close, the list is back as the search left it, and no search runs by itself, even for a movie
    // that has just come off the shelf that was searched.
    [Fact]
    public async Task Save_OffTheShelfThatWasSearched_LeavesTheListAsTheSearchLeftIt()
    {
        _catalog.Search = Found(Halloween, Nightmare);
        _shelves.SettingMovieShelves = Task.FromResult<IReadOnlyList<MovieShelfRow>>([ChristmasRow, HalloweenRow with { HasTheMovie = false }, DadsPicksRow, MomsPicksRow]);
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, shelf: HalloweenShelf);
        await SubmitAsync(cut);
        var list = cut.FindComponent<MovieHits>().Instance;
        await OpenShelvesAsync(cut, row: 1);
        await TickAsync(cut, HalloweenRow, ticked: false);

        await SaveAsync(cut);

        Assert.Single(_catalog.Searches);
        Assert.Same(list, cut.FindComponent<MovieHits>().Instance);
        Assert.Equal(["Halloween", "The Nightmare Before Christmas"], Rows(cut).Select(Title));
        Assert.False(cut.Find(".movie-hits-list").HasAttribute("hidden"));
        Assert.False(cut.Find(".ask-the-clerk-search").HasAttribute("inert"));
        Assert.Equal(("", "", "", "", "4"), Boxes(cut));
    }

    // UI-6: the saving state, until Core has saved them.
    [Fact]
    public async Task Save_CoreStillSaving_SaysSo()
    {
        _catalog.Search = Found(Nightmare);
        _shelves.SettingMovieShelves = new TaskCompletionSource<IReadOnlyList<MovieShelfRow>>().Task;
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);

        _ = SaveAsync(cut);

        Assert.Equal("Saving the movie's shelves...", Prompt(cut));
    }

    // Enter in a checkbox presses Save each time, and the first one's shelves are on their way.
    [Fact]
    public async Task Save_TwiceWhileSaving_SavesOnce()
    {
        var saving = new TaskCompletionSource<IReadOnlyList<MovieShelfRow>>();
        _catalog.Search = Found(Nightmare);
        _shelves.SettingMovieShelves = saving.Task;
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);
        var first = SaveAsync(cut);

        var second = SaveAsync(cut);

        await cut.InvokeAsync(() => saving.SetResult(ItsShelves));
        await first;
        await second;
        Assert.Equal(["SetMovieShelves 5 [4, 2]"], _shelves.Calls);
    }

    // Not while Core saves: the shelves it's saving are the ones that count, so both boxes stay until they're saved,
    // then close with the line naming them, as Return's Skip waits for its save.
    [Theory]
    [InlineData(".movie-shelves input")]
    [InlineData(".movie-watch-log-list")]
    public async Task Cancel_WhileSaving_ClosesNothingUntilSaved(string where)
    {
        var saving = new TaskCompletionSource<IReadOnlyList<MovieShelfRow>>();
        _catalog.Search = Found(Nightmare);
        _shelves.SettingMovieShelves = saving.Task;
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);
        var save = SaveAsync(cut);

        await cut.Find(where).KeyDownAsync(Escape);

        Assert.Single(cut.FindAll(WatchLog));
        await cut.InvokeAsync(() => saving.SetResult(ItsShelves));
        await save;
        Assert.Equal("Shelves for The Nightmare Before Christmas (1993): Halloween and Dad's Staff Picks.", Prompt(cut));
        Assert.Empty(cut.FindAll(EitherBox));
    }

    // Cancel, and Esc in either box, close both with nothing saved, whatever was ticked, and the cursor goes back to the
    // movie's row, here the second of three.
    [Theory]
    [InlineData("Cancel")]
    [InlineData("Esc in a checkbox")]
    [InlineData("Esc in the watch log")]
    public async Task Cancel_AfterATick_SavesNothingAndPutsTheCursorBackOnTheMoviesRow(string way)
    {
        _catalog.Search = Found(Halloween, Nightmare, TradingPlaces);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        var nightmaresRow = RowIds(cut)[1];
        await Rows(cut)[1].FocusAsync(new FocusEventArgs());
        await OpenShelvesAsync(cut, row: 1);
        await TickAsync(cut, ChristmasRow, ticked: true);

        await (way switch
        {
            "Cancel" => FormButton(cut, "Cancel").ClickAsync(new MouseEventArgs()),
            "Esc in a checkbox" => Checkboxes(cut)[0].KeyDownAsync(Escape),
            _ => cut.Find(".movie-watch-log-list").KeyDownAsync(Escape),
        });

        Assert.Empty(_shelves.Calls);
        Assert.Empty(cut.FindAll(EitherBox));
        AssertFocusedLast(nightmaresRow, focuses: 4); // the box, the list's first row, the first checkbox, then the row
        Assert.False(cut.Find(".movie-hits-list").HasAttribute("hidden"));
    }

    // Nothing changed, so the line says what the search found again.
    [Fact]
    public async Task Cancel_Closed_SaysWhatTheSearchFoundAgain()
    {
        _catalog.Search = Found(Halloween, Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut, row: 1);

        await FormButton(cut, "Cancel").ClickAsync(new MouseEventArgs());

        Assert.Equal("2 movies. 2 are on the shelf.", Prompt(cut));
    }

    // The cursor moves back once: a redraw as the clerk picks never pulls it back to the row from the list they picked
    // in.
    [Fact]
    public async Task Change_PickAfterTheShelvesClose_LeavesTheCursorWhereTheClerkPutIt()
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);
        await FormButton(cut, "Cancel").ClickAsync(new MouseEventArgs());

        await cut.Find("#ask-the-clerk-genre").ChangeAsync(new ChangeEventArgs { Value = "Horror" });

        JSInterop.VerifyFocusAsyncInvoke(4); // the box, the list's first row, the first checkbox, then the row
    }

    // UI-6: with no shelves to go on, the form says so itself, with OK alone, so the line says what Enter does there.
    [Fact]
    public async Task Pick_NoShelvesToGoOn_SaysEnterGoesBackToTheList()
    {
        _catalog.Search = Found(Nightmare);
        _catalog.Opening = Opened([]);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);

        await OpenShelvesAsync(cut);

        Assert.Equal("Press Enter to go back to the list.", Prompt(cut));
        Assert.Equal("No shelves yet. The Store Manager adds members and seasonal shelves at F5.", Form(cut).QuerySelector("p")?.TextContent);
    }

    // OK, which Enter presses, and Esc each close it as a cancel: nothing to save, and the cursor back on the row.
    [Theory]
    [InlineData("OK")]
    [InlineData("Esc on OK")]
    public async Task Ok_NoShelvesToGoOn_SavesNothingAndPutsTheCursorBackOnTheMoviesRow(string way)
    {
        _catalog.Search = Found(Halloween, Nightmare);
        _catalog.Opening = Opened([]);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        var nightmaresRow = RowIds(cut)[1];
        await Rows(cut)[1].FocusAsync(new FocusEventArgs());
        await OpenShelvesAsync(cut, row: 1);

        await (way == "OK" ? FormButton(cut, "OK").ClickAsync(new MouseEventArgs()) : FormButton(cut, "OK").KeyDownAsync(Escape));

        Assert.Empty(_shelves.Calls);
        Assert.Empty(cut.FindAll(EitherBox));
        AssertFocusedLast(nightmaresRow, focuses: 4); // the box, the list's first row, OK, then the row
        Assert.Equal("2 movies. 2 are on the shelf.", Prompt(cut));
    }

    // A save's line lasts until the next search, which says what it found.
    [Fact]
    public async Task Submit_AfterASave_SaysWhatItFound()
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);
        await SaveAsync(cut);
        _catalog.Search = Found(Halloween, TradingPlaces);

        await SubmitAsync(cut);

        Assert.Equal("2 movies. 1 is on the shelf.", Prompt(cut));
    }

    // Or until Esc in the search, which starts over.
    [Fact]
    public async Task KeyDownEscape_InTheSearchAfterASave_StartsOver()
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);
        await SaveAsync(cut);

        await cut.Find(LookForBox).KeyDownAsync(Escape);

        Assert.Equal(BeforeASearch, Prompt(cut));
    }

    // Or until the next movie's shelves open, so closing those with nothing saved doesn't name the last movie's.
    [Fact]
    public async Task Cancel_TheNextMoviesShelvesAfterASave_SaysWhatTheSearchFound()
    {
        _catalog.Search = Found(Halloween, Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut, row: 1);
        await SaveAsync(cut);
        await OpenShelvesAsync(cut, row: 0);

        await FormButton(cut, "Cancel").ClickAsync(new MouseEventArgs());

        Assert.Equal("2 movies. 2 are on the shelf.", Prompt(cut));
    }

    // Each opening gets a form of its own, which ticks what Core read, not what was ticked before.
    [Fact]
    public async Task Pick_AgainAfterACancel_TicksWhatCoreRead()
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);
        await TickAsync(cut, ChristmasRow, ticked: true);
        await FormButton(cut, "Cancel").ClickAsync(new MouseEventArgs());

        await OpenShelvesAsync(cut);

        Assert.Equal([false, true, true, false], Checkboxes(cut).Select(checkbox => checkbox.HasAttribute("checked")));
    }

    // Ask the Clerk takes no scans with the shelves open either, and its dialog leaves them open, as they were.
    [Fact]
    public async Task Scanned_WithTheShelvesOpen_SaysWhichScreenTakesItAndLeavesThemOpen()
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);
        await TickAsync(cut, ChristmasRow, ticked: true);

        await ScanAsync(cut, ScanKind.StoreLabel, "RV-00042");

        var dialog = Assert.IsType<Dialog>(_dialogs.Current);
        Assert.Equal(
            "Ask the Clerk doesn't take scans.\n\nPress F1 to check out, F2 to return a movie or F4 to add one, then scan again.",
            dialog.Message);
        await cut.InvokeAsync(() => _dialogs.Close(ok: true));
        Assert.Equal([true, true, true, false], Checkboxes(cut).Select(checkbox => checkbox.HasAttribute("checked")));
        Assert.Empty(_shelves.Calls);
        Assert.Equal(TickTheShelves, Prompt(cut));
    }

    // One thing at a time, as while searching: a scan while Core reads or saves a movie's shelves is dropped.
    [Theory]
    [InlineData("reading")]
    [InlineData("saving")]
    public async Task Scanned_WhileReadingOrSavingAMoviesShelves_IsIgnoredAndLogged(string busy)
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        if (busy == "reading")
        {
            _catalog.Opening = new TaskCompletionSource<OpenedMovie>().Task;
            _ = OpenShelvesAsync(cut);
        }
        else
        {
            _shelves.SettingMovieShelves = new TaskCompletionSource<IReadOnlyList<MovieShelfRow>>().Task;
            await OpenShelvesAsync(cut);
            _ = SaveAsync(cut);
        }

        await ScanAsync(cut, ScanKind.StoreLabel, "RV-00042");

        Assert.Null(_dialogs.Current);
        AssertLoggedIgnored("Ignored the StoreLabel RV-00042: Ask the Clerk is still busy or a dialog is open");
    }

    // While the screen is open, a failure goes to its ErrorBoundary, not to ErrorHub: a read of a movie's shelves, or a
    // save of them.
    [Theory]
    [InlineData("reading")]
    [InlineData("saving")]
    public async Task Pick_ReadOrSaveFails_HandsItToTheErrorBoundary(string failing)
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        var failure = new InvalidOperationException("The call failed.");
        if (failing == "reading")
        {
            _catalog.Opening = Task.FromException<OpenedMovie>(failure);
        }
        else
        {
            _shelves.SettingMovieShelves = Task.FromException<IReadOnlyList<MovieShelfRow>>(failure);
            await OpenShelvesAsync(cut);
        }

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => failing == "reading" ? OpenShelvesAsync(cut) : SaveAsync(cut));

        Assert.Equal("The call failed.", thrown.Message);
        Assert.False(_crashed);
    }

    // Leaving the screen with the shelves open loses what was ticked, and saves nothing.
    [Fact]
    public async Task Dispose_WithTheShelvesOpen_SavesNothing()
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);
        await TickAsync(cut, ChristmasRow, ticked: true);

        await DisposeComponentsAsync();

        Assert.Empty(_shelves.Calls);
    }

    // Each call to Core for a movie's shelves takes the token leaving cancels (NET-7): the read and the save.
    [Theory]
    [InlineData("reading")]
    [InlineData("saving")]
    public async Task Dispose_WhileReadingOrSavingAMoviesShelves_CancelsTheCall(string busy)
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        if (busy == "reading")
        {
            _catalog.Opening = new TaskCompletionSource<OpenedMovie>().Task;
            _ = OpenShelvesAsync(cut);
        }
        else
        {
            _shelves.SettingMovieShelves = new TaskCompletionSource<IReadOnlyList<MovieShelfRow>>().Task;
            await OpenShelvesAsync(cut);
            _ = SaveAsync(cut);
        }

        await DisposeComponentsAsync();

        Assert.True((busy == "reading" ? _catalog.LastToken : _shelves.LastToken).IsCancellationRequested);
    }

    // ADR-0011: a movie read after the clerk left, rather than cancelled, opens nothing and moves no cursor, since the
    // screen has gone.
    [Fact]
    public async Task Dispose_MoviesShelvesAnswerAfterTheClerkLeft_ShowNothing()
    {
        var reading = new TaskCompletionSource<OpenedMovie>();
        _catalog.Search = Found(Nightmare);
        _catalog.Opening = reading.Task;
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        var opening = OpenShelvesAsync(cut);
        await DisposeComponentsAsync();

        reading.SetResult(new(ItsShelves, ItsWatchLog));
        await Renderer.Dispatcher.InvokeAsync(() => { }); // queued behind the screen's own continuation
        await opening;

        JSInterop.VerifyFocusAsyncInvoke(2); // the box, as the screen opened, and the list's first row, and no checkbox
        Assert.Null(_dialogs.Current);
        Assert.False(Renderer.UnhandledException.IsCompleted);
    }

    // And shelves saved after the clerk left move no cursor back to a row that's gone.
    [Fact]
    public async Task Dispose_SaveAnswersAfterTheClerkLeft_ShowsNothing()
    {
        var saving = new TaskCompletionSource<IReadOnlyList<MovieShelfRow>>();
        _catalog.Search = Found(Nightmare);
        _shelves.SettingMovieShelves = saving.Task;
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        await OpenShelvesAsync(cut);
        var save = SaveAsync(cut);
        await DisposeComponentsAsync();

        saving.SetResult(ItsShelves);
        await Renderer.Dispatcher.InvokeAsync(() => { }); // queued behind the screen's own continuation
        await save;

        JSInterop.VerifyFocusAsyncInvoke(3); // the box, the list's first row and the first checkbox, and not the row again
        Assert.Null(_dialogs.Current);
        Assert.False(Renderer.UnhandledException.IsCompleted);
    }

    // #83's route: a read or a save of a movie's shelves that fails after the clerk left has no screen to show it on,
    // so it goes to ErrorHub, as the exception the call threw (OBS-4).
    [Theory]
    [InlineData("reading")]
    [InlineData("saving")]
    public async Task Dispose_WhileReadingOrSavingAMoviesShelves_ReportsAFailureToErrorHub(string busy)
    {
        _catalog.Search = Found(Nightmare);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        var failure = new InvalidOperationException("The call failed.");
        Task call;
        Action fail;
        if (busy == "reading")
        {
            var reading = new TaskCompletionSource<OpenedMovie>();
            _catalog.Opening = reading.Task;
            call = OpenShelvesAsync(cut);
            fail = () => reading.SetException(failure);
        }
        else
        {
            var saving = new TaskCompletionSource<IReadOnlyList<MovieShelfRow>>();
            _shelves.SettingMovieShelves = saving.Task;
            await OpenShelvesAsync(cut);
            call = SaveAsync(cut);
            fail = () => saving.SetException(failure);
        }

        await DisposeComponentsAsync();

        fail();
        await call;

        Assert.True(_crashed);
        Assert.Equal([(LogLevel.Error, "Unhandled exception from AskTheClerk; reported to the shell", (Exception?)failure)], _errorLog.Entries);
    }

    // Build Plan 4.3: the Can't Decide box opens with the screen, right under the line, for a clerk with nothing to look
    // for. The cursor still starts in the Look for box.
    [Fact]
    public void Render_ScreenOpens_ShowsTheCantDecideBoxWithTheCursorInTheLookForBox()
    {
        var cut = Render<AskTheClerk>();

        Assert.Single(cut.FindAll(CantDecideBox));
        Assert.Equal(NoMovie, MovieShown(cut));
        AssertFocusedLast(ElementId(cut, LookForBox), focuses: 1);
    }

    // ARCH-5: the box's lists hold what the one read brought, as the search's do, in the box the screen opens with and
    // in the one that comes back after a search.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Render_CantDecideBox_ListsTheGenresAndShelvesOfTheOneRead(bool afterASearch)
    {
        var cut = Render<AskTheClerk>();
        if (afterASearch)
        {
            await SubmitAsync(cut);
            await cut.Find(LookForBox).KeyDownAsync(Escape);
        }

        var genres = cut.FindAll("#cant-decide-genre option");
        var shelves = cut.FindAll("#cant-decide-shelf option");

        Assert.Equal(["Any", "Horror", "Comedy"], genres.Select(option => option.TextContent));
        Assert.Equal(["Any", "Halloween", "Dad's Staff Picks", "Mom's Staff Picks"], shelves.Select(option => option.TextContent));
        Assert.Equal(1, _catalog.ChoicesReads);
    }

    // ARCH-5, SEC-5: one call to Core for each spin, with each of the four in its own place, just as it was typed or
    // picked, a slip such as 9O too, for Core to check. Nothing has landed yet, so there's no last pick.
    [Fact]
    public async Task Spin_TheFourSet_AsksCoreOnceWithEachInItsPlace()
    {
        var cut = Render<AskTheClerk>();
        await SetTheFourAsync(cut, "Horror", "9O ", "PG-13", DadsPicks);

        await SpinAsync(cut);

        Assert.Equal([("Horror", "9O ", "PG-13", 2, null)], _catalog.Spins);
        Assert.Empty(_catalog.Searches);
    }

    // Build Plan 4.3's Done when, as the clerk does it: a school night's 100 minutes and PG go to Core as typed and
    // picked. Core's own tests pin that a movie whose runtime or rating is unknown never fits them.
    [Fact]
    public async Task Spin_DoneWhen_AHundredMinutesAndPgGoToCoreAsTypedAndPicked()
    {
        _catalog.Spin = Landed(Casper);
        var cut = Render<AskTheClerk>();
        await SetTheFourAsync(cut, minutes: "100", rating: "PG");

        await LandAsync(cut);

        Assert.Equal([("", "100", "PG", null, null)], _catalog.Spins);
        Assert.Equal("Casper (1995)", MovieShown(cut));
    }

    // Each spin hands Core the movie the last one landed on, for Core to pass over while another fits.
    [Fact]
    public async Task Spin_AfterALanding_HandsCoreTheMovieItLandedOn()
    {
        var cut = Render<AskTheClerk>();
        foreach (var pick in (SpinPick[])[Hook, Casper, Hook])
        {
            _catalog.Spin = Landed(pick);
            await LandAsync(cut);
        }

        Assert.Equal([null, Hook.MovieId, Casper.MovieId], _catalog.Spins.Select(spin => spin.LastPickId));
    }

    // Only a landing changes the last pick, for as long as the screen is open. A spin that Esc stopped was on its way to
    // Casper, and never got there.
    [Theory]
    [InlineData("a spin that Esc stopped")]
    [InlineData("a spin that nothing fit")]
    [InlineData("a slip in the minutes")]
    [InlineData("Esc in the box")]
    [InlineData("a search, then Esc in it")]
    public async Task Spin_NothingLandedSinceTheLastPick_HandsCoreTheSameOne(string between)
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        await LandAsync(cut);
        switch (between)
        {
            case "a spin that Esc stopped":
                _catalog.Spin = Landed(Casper);
                var stopped = SpinAsync(cut);
                await cut.Find(MinutesBox).KeyDownAsync(Escape);
                await RunToTheEndAsync(cut, stopped);
                break;
            case "a spin that nothing fit":
                _catalog.Spin = DidNotLand(SpinStatus.NothingFits);
                await SpinAsync(cut);
                break;
            case "a slip in the minutes":
                _catalog.Spin = DidNotLand(SpinStatus.NotARuntime);
                await SpinAsync(cut);
                break;
            case "Esc in the box":
                await cut.Find(MinutesBox).KeyDownAsync(Escape);
                break;
            default:
                await SubmitAsync(cut);
                await cut.Find(LookForBox).KeyDownAsync(Escape);
                break;
        }

        await LandAsync(cut);

        Assert.Equal(Hook.MovieId, _catalog.Spins[^1].LastPickId);
    }

    // UI-6: the busy line from the call until the movie shows, through every title that goes by, with the way out in it.
    [Fact]
    public async Task Spin_UntilItLands_SaysItsSpinningAndThatEscStopsIt()
    {
        var spun = new TaskCompletionSource<SpinResult>();
        _catalog.Spin = spun.Task;
        var cut = Render<AskTheClerk>();
        var spin = SpinAsync(cut);
        Assert.Equal((Spinning, NoMovie), (Prompt(cut), MovieShown(cut)));

        await cut.InvokeAsync(() => spun.SetResult(LandedResult(Hook)));

        for (var title = 1; title < Spinner.ReelLength; title++)
        {
            Assert.Equal((Spinning, $"Movie {title} ({1970 + title})"), (Prompt(cut), MovieShown(cut)));
            await AdvanceAsync(OneSecond);
        }

        Assert.Equal((LandedOnHook, "Hook (1991)"), (Prompt(cut), MovieShown(cut)));
        await spin;
        Assert.Equal(Enumerable.Repeat(Sound.Tick, Spinner.ReelLength), _sounds.Played); // UI-7
    }

    // Each Enter submits the box again, while Core answers and while the titles go by, and the first spin is still on
    // its way. It lands as if nothing had been pressed.
    [Theory]
    [InlineData("Core answers")]
    [InlineData("the titles go by")]
    public async Task Spin_EnterAgainWhileSpinning_SpinsOnce(string during)
    {
        var spun = new TaskCompletionSource<SpinResult>();
        _catalog.Spin = during == "Core answers" ? spun.Task : Landed(Hook);
        var cut = Render<AskTheClerk>();
        var first = SpinAsync(cut);

        var second = SpinAsync(cut);

        Assert.Single(_catalog.Spins);
        await cut.InvokeAsync(() => spun.SetResult(LandedResult(Hook)));
        await RunToTheEndAsync(cut, first);
        await second;
        Assert.Equal(LandedOnHook, Prompt(cut));
        Assert.Equal(Spinner.ReelLength, _sounds.Played.Count);
    }

    // Nothing else starts until it lands: a search in the middle asks Core nothing, and the spin lands all the same.
    [Fact]
    public async Task Submit_WhileSpinning_SearchesNothing()
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        var spin = SpinAsync(cut);

        var search = SubmitAsync(cut);

        Assert.Empty(_catalog.Searches);
        await RunToTheEndAsync(cut, spin);
        await search;
        Assert.Equal((LandedOnHook, "Hook (1991)"), (Prompt(cut), MovieShown(cut)));
    }

    // A scan in the middle is logged and dropped, as during a search, and the spin lands all the same.
    [Fact]
    public async Task Scanned_WhileSpinning_IsIgnoredAndLogged()
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        var spin = SpinAsync(cut);
        await AdvanceAsync(OneSecond);

        await ScanAsync(cut, ScanKind.StoreLabel, "RV-00042");

        Assert.Null(_dialogs.Current);
        AssertLoggedIgnored("Ignored the StoreLabel RV-00042: Ask the Clerk is still busy or a dialog is open");
        await RunToTheEndAsync(cut, spin);
        Assert.Equal((LandedOnHook, "Hook (1991)"), (Prompt(cut), MovieShown(cut)));
    }

    // Once it has landed, a scan gets the dialog every scan here gets, which leaves the line and the movie as they were.
    [Fact]
    public async Task Scanned_AfterALanding_SaysWhichScreenTakesItAndLeavesTheMovie()
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        await LandAsync(cut);

        await ScanAsync(cut, ScanKind.StoreLabel, "RV-00042");

        var dialog = Assert.IsType<Dialog>(_dialogs.Current);
        Assert.Equal(
            "Ask the Clerk doesn't take scans.\n\nPress F1 to check out, F2 to return a movie or F4 to add one, then scan again.",
            dialog.Message);
        await cut.InvokeAsync(() => _dialogs.Close(ok: true));
        Assert.Equal((LandedOnHook, "Hook (1991)"), (Prompt(cut), MovieShown(cut)));
    }

    // The other way round: Enter in the box starts nothing while Core answers a search, or reads the genres and the
    // shelves as the screen opens.
    [Theory]
    [InlineData("a search")]
    [InlineData("the genres and the shelves")]
    public async Task Spin_WhileCoreAnswersSomethingElse_SpinsNothing(string busy)
    {
        _catalog.Search = new TaskCompletionSource<SearchResult>().Task;
        if (busy == "the genres and the shelves")
        {
            _catalog.Choices = new TaskCompletionSource<SearchChoices>().Task;
        }

        var cut = Render<AskTheClerk>();
        if (busy == "a search")
        {
            _ = SubmitAsync(cut);
        }

        await SpinAsync(cut);

        Assert.Empty(_catalog.Spins);
    }

    // UI-6: the line names the movie and says what to do next. An unknown year is left out (DATA-3).
    [Theory]
    [InlineData(1991, LandedOnHook)]
    [InlineData(null, "Tonight's movie: Hook. It's on the shelf. Press F1 to check it out, or Enter to spin again.")]
    public async Task Spin_Landed_NamesTonightsMovieAndSaysWhatToPress(int? year, string line)
    {
        _catalog.Spin = Landed(Hook with { Year = year });
        var cut = Render<AskTheClerk>();

        await LandAsync(cut);

        Assert.Equal(line, Prompt(cut));
        Assert.Null(_dialogs.Current);
    }

    // A reel of one is Core's way of saying that only one movie fits, so spinning again would only land on it again.
    [Fact]
    public async Task Spin_OnlyOneMovieFits_SaysSoAndLeavesOutSpinningAgain()
    {
        _catalog.Spin = Task.FromResult(new SpinResult(SpinStatus.Landed, Hook, [new ReelTitle("Hook", 1991)]));
        var cut = Render<AskTheClerk>();

        await SpinAsync(cut);

        Assert.Equal("Only Hook (1991) fits. It's on the shelf. Press F1 to check it out.", Prompt(cut));
        Assert.Equal("Hook (1991)", MovieShown(cut));
    }

    // Any one of the four could be what nothing fits, so the line says to change one.
    [Theory]
    [InlineData("Horror", "", "", false)]
    [InlineData("", "30", "", false)]
    [InlineData("", "", "G", false)]
    [InlineData("", "", "", true)]
    public async Task Spin_NothingFits_SaysToChangeOneOfTheFour(string genre, string minutes, string rating, bool onAShelf)
    {
        _catalog.Spin = DidNotLand(SpinStatus.NothingFits);
        var cut = Render<AskTheClerk>();
        await SetTheFourAsync(cut, genre, minutes, rating, onAShelf ? DadsPicks : null);

        await SpinAsync(cut);

        Assert.Equal("Nothing on the shelf fits. Change one of the four, then press Enter.", Prompt(cut));
        Assert.Null(_dialogs.Current);
    }

    // With none of the four set, any movie on the shelf fits, so the shelf is empty. Core reads minutes of only spaces
    // as blank, so that's none set too.
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Spin_NothingFitsWithNoneOfTheFourSet_SaysTheShelfIsEmpty(string minutes)
    {
        _catalog.Spin = DidNotLand(SpinStatus.NothingFits);
        var cut = Render<AskTheClerk>();
        await SetTheFourAsync(cut, minutes: minutes);

        await SpinAsync(cut);

        Assert.Equal("The shelf is empty. Press F2 to return a movie, or F4 to add one.", Prompt(cut));
    }

    // NET-12: a slip in the minutes is the clerk's to fix, so the line says what they take, and the cursor goes there.
    [Fact]
    public async Task Spin_NotARuntime_SaysWhatTheMinutesTakeAndPutsTheCursorThere()
    {
        _catalog.Spin = DidNotLand(SpinStatus.NotARuntime);
        var cut = Render<AskTheClerk>();
        var minutes = ElementId(cut, MinutesBox);
        await SetTheFourAsync(cut, minutes: "9O");

        await SpinAsync(cut);

        Assert.Equal("The minutes go from 1 to 600, such as 100, or blank.", Prompt(cut));
        AssertFocusedLast(minutes, focuses: 2);
        Assert.Null(_dialogs.Current);
    }

    // The cursor moves once: a redraw as the clerk picks never pulls it back to the minutes from the list they picked in.
    [Fact]
    public async Task Change_PickAfterASlipInTheMinutes_LeavesTheCursorWhereTheClerkPutIt()
    {
        _catalog.Spin = DidNotLand(SpinStatus.NotARuntime);
        var cut = Render<AskTheClerk>();
        await SpinAsync(cut);

        await cut.Find("#ask-the-clerk-genre").ChangeAsync(new ChangeEventArgs { Value = "Horror" });

        JSInterop.VerifyFocusAsyncInvoke(2); // the Look for box as the screen opened, then the minutes
    }

    // The words a search has for it.
    [Fact]
    public async Task Spin_NotARating_SaysToPickOneFromTheList()
    {
        _catalog.Spin = DidNotLand(SpinStatus.NotARating);
        var cut = Render<AskTheClerk>();

        await SpinAsync(cut);

        Assert.Equal(NotARating, Prompt(cut));
        Assert.Null(_dialogs.Current);
    }

    // A spin that didn't land picked nothing, so the last one's movie goes, and never sits beside a line that says
    // nothing fits. The four stay, for the clerk to change one.
    [Theory]
    [InlineData(SpinStatus.NothingFits)]
    [InlineData(SpinStatus.NotARuntime)]
    [InlineData(SpinStatus.NotARating)]
    public async Task Spin_DidNotLand_ClearsTheLastMovieAndKeepsTheFour(SpinStatus status)
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        await SetTheFourAsync(cut, "Horror", "100", "PG", DadsPicks);
        await LandAsync(cut);
        _catalog.Spin = DidNotLand(status);

        await SpinAsync(cut);

        Assert.Equal(NoMovie, MovieShown(cut));
        Assert.Empty(cut.FindAll(".cant-decide img"));
        Assert.Equal(("Horror", "100", "PG", "2"), TheFour(cut));
    }

    // OBS-5: as for a search, a status the screen doesn't know is a bug, so it goes to the screen's ErrorBoundary rather
    // than doing nothing.
    [Fact]
    public async Task Spin_CoreAnswersAStatusTheScreenDoesNotKnow_Throws()
    {
        _catalog.Spin = DidNotLand((SpinStatus)99);
        var cut = Render<AskTheClerk>();

        await Assert.ThrowsAsync<UnreachableException>(() => SpinAsync(cut));
    }

    // UI-3: Esc stops a spin in the middle, from the box or the search. The titles and the ticks stop at once, and
    // nothing is picked: the line is back to where it started, not to what the spin before it landed on, whose movie is
    // gone too. Whatever was typed and picked stays, and so does the cursor.
    [Theory]
    [InlineData(MinutesBox)]
    [InlineData(".cant-decide button")]
    [InlineData(LookForBox)]
    public async Task KeyDownEscape_WhileTheTitlesGoBy_StopsThemWithNothingPicked(string where)
    {
        _catalog.Spin = Landed(Casper);
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, "curtis", "Horror", "1978", "R", DadsPicks);
        await SetTheFourAsync(cut, "Comedy", "100", "PG", MomsPicks);
        await LandAsync(cut);
        _catalog.Spin = Landed(Hook);
        var spin = SpinAsync(cut);
        await AdvanceAsync(OneSecond);
        Assert.Equal("Movie 2 (1972)", MovieShown(cut));
        var ticks = _sounds.Played.Count;

        await cut.Find(where).KeyDownAsync(Escape);

        Assert.Equal((BeforeASearch, NoMovie), (Prompt(cut), MovieShown(cut)));
        await RunToTheEndAsync(cut, spin);
        Assert.Equal((BeforeASearch, NoMovie), (Prompt(cut), MovieShown(cut)));
        Assert.Equal(ticks, _sounds.Played.Count);
        Assert.Equal(("curtis", "Horror", "1978", "R", "2"), Boxes(cut));
        Assert.Equal(("Comedy", "100", "PG", "7"), TheFour(cut));
        JSInterop.VerifyFocusAsyncInvoke(); // the Look for box's, as the screen opened, and no other
    }

    // Core can still answer a spin that Esc stopped, once its movies were read. Whatever it says, nothing is picked, the
    // line doesn't say it, and the last spin's movie goes all the same.
    [Theory]
    [InlineData(SpinStatus.Landed)]
    [InlineData(SpinStatus.NothingFits)]
    [InlineData(SpinStatus.NotARuntime)]
    public async Task KeyDownEscape_WhileCoreSpins_DropsTheAnswerThatStillComes(SpinStatus status)
    {
        _catalog.Spin = Landed(Casper);
        var cut = Render<AskTheClerk>();
        await LandAsync(cut);
        var ticks = _sounds.Played.Count;
        var spun = new TaskCompletionSource<SpinResult>();
        _catalog.Spin = spun.Task;
        var spin = SpinAsync(cut);

        await cut.Find(MinutesBox).KeyDownAsync(Escape);

        Assert.True(_catalog.LastToken.IsCancellationRequested);
        await cut.InvokeAsync(() => spun.SetResult(status == SpinStatus.Landed ? LandedResult(Hook) : new SpinResult(status, null, [])));
        await RunToTheEndAsync(cut, spin);
        Assert.Equal((BeforeASearch, NoMovie), (Prompt(cut), MovieShown(cut)));
        Assert.Equal(ticks, _sounds.Played.Count);
        JSInterop.VerifyFocusAsyncInvoke(); // the Look for box's, as the screen opened, and not the minutes'
    }

    // UI-3: with none running, Esc in the box clears the four and the movie, for the clerk to start over in the Look for
    // box. What's typed and picked in the search stays.
    [Fact]
    public async Task KeyDownEscape_InTheCantDecideBox_ClearsItAndPutsTheCursorInTheLookForBox()
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        var lookFor = ElementId(cut, LookForBox);
        await FillInAsync(cut, "curtis", "Horror", "1978", "R", DadsPicks);
        await SetTheFourAsync(cut, "Comedy", "100", "PG", MomsPicks);
        await LandAsync(cut);

        await cut.Find(MinutesBox).KeyDownAsync(Escape);

        Assert.Equal((BeforeASearch, NoMovie), (Prompt(cut), MovieShown(cut)));
        Assert.Equal(("", "", "", ""), TheFour(cut));
        Assert.Equal(("curtis", "Horror", "1978", "R", "2"), Boxes(cut));
        AssertFocusedLast(lookFor, focuses: 2);
    }

    // Esc in the search starts all of it over, the Can't Decide box too.
    [Fact]
    public async Task KeyDownEscape_InTheSearchAfterALanding_ClearsTheCantDecideBoxToo()
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        await FillInAsync(cut, "curtis", "Horror", "1978", "R", DadsPicks);
        await SetTheFourAsync(cut, "Comedy", "100", "PG", MomsPicks);
        await LandAsync(cut);

        await cut.Find(LookForBox).KeyDownAsync(Escape);

        Assert.Equal((BeforeASearch, NoMovie), (Prompt(cut), MovieShown(cut)));
        Assert.Equal(("", "", "", ""), TheFour(cut));
        Assert.Equal(("", "", "", "", ""), Boxes(cut));
    }

    // Not while Core answers a search, in the box as in the search, though a spin has been and gone: there's no spin to
    // stop, and the search's answer is on its way.
    [Theory]
    [InlineData(MinutesBox)]
    [InlineData(LookForBox)]
    public async Task KeyDownEscape_WhileSearchingAfterALanding_ClearsNothing(string where)
    {
        _catalog.Spin = Landed(Hook);
        _catalog.Search = new TaskCompletionSource<SearchResult>().Task;
        var cut = Render<AskTheClerk>();
        await SetTheFourAsync(cut, "Comedy", "100", "PG", MomsPicks);
        await LandAsync(cut);
        _ = SubmitAsync(cut);

        await cut.Find(where).KeyDownAsync(Escape);

        Assert.False(_catalog.LastToken.IsCancellationRequested);
        Assert.Equal(("Searching...", "Hook (1991)"), (Prompt(cut), MovieShown(cut)));
        Assert.Equal(("Comedy", "100", "PG", "7"), TheFour(cut));
    }

    // A search that ran takes the box's place, whatever it found. Once Esc clears that search, the box is back, with
    // nothing set and no movie in it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Submit_Searched_TakesTheCantDecideBoxsPlaceUntilEscClearsIt(bool found)
    {
        _catalog.Spin = Landed(Hook);
        _catalog.Search = found ? Found(Halloween) : Found();
        var cut = Render<AskTheClerk>();
        await SetTheFourAsync(cut, "Comedy", "100", "PG", MomsPicks);
        await LandAsync(cut);

        await SubmitAsync(cut);

        Assert.Empty(cut.FindAll(".cant-decide"));
        await cut.Find(LookForBox).KeyDownAsync(Escape);
        Assert.Single(cut.FindAll(CantDecideBox));
        Assert.Equal((BeforeASearch, NoMovie), (Prompt(cut), MovieShown(cut)));
        Assert.Equal(("", "", "", ""), TheFour(cut));
    }

    // A search that didn't run has no answer to show, so the box comes back in the hits' place.
    [Fact]
    public async Task Submit_DidNotRunAfterHits_BringsTheCantDecideBoxBack()
    {
        _catalog.Search = Found(Halloween);
        var cut = Render<AskTheClerk>();
        await SubmitAsync(cut);
        _catalog.Search = DidNotRun(SearchStatus.NotAYear);

        await SubmitAsync(cut);

        Assert.Single(cut.FindAll(CantDecideBox));
        Assert.Equal(NotAYear, Prompt(cut));
    }

    // And a box that's there already stays as it was, with tonight's movie in it: the slip was the search's.
    [Fact]
    public async Task Submit_DidNotRunAfterALanding_LeavesTheCantDecideBoxAsItWas()
    {
        _catalog.Spin = Landed(Hook);
        _catalog.Search = DidNotRun(SearchStatus.NotAYear);
        var cut = Render<AskTheClerk>();
        await SetTheFourAsync(cut, "Comedy", "100", "PG", MomsPicks);
        await LandAsync(cut);

        await SubmitAsync(cut);

        Assert.Equal((NotAYear, "Hook (1991)"), (Prompt(cut), MovieShown(cut)));
        Assert.Equal(("Comedy", "100", "PG", "7"), TheFour(cut));
    }

    // Leaving in the middle stops it: however long the clock runs on, no tick and no dialog comes after that, and
    // nothing is raised.
    [Fact]
    public async Task Dispose_WhileTheTitlesGoBy_StopsThem()
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        var spin = SpinAsync(cut);
        await AdvanceAsync(OneSecond);
        Assert.Equal(2, _sounds.Played.Count);

        await DisposeComponentsAsync();

        await RunOnAsync();
        Assert.Equal(2, _sounds.Played.Count);
        await spin;
        Assert.Null(_dialogs.Current);
        Assert.False(Renderer.UnhandledException.IsCompleted);
        Assert.False(_crashed);
    }

    [Fact]
    public async Task Dispose_WhileCoreSpins_CancelsTheSpin()
    {
        _catalog.Spin = new TaskCompletionSource<SpinResult>().Task;
        var cut = Render<AskTheClerk>();
        _ = SpinAsync(cut);

        await DisposeComponentsAsync();

        Assert.True(_catalog.LastToken.IsCancellationRequested);
    }

    // ADR-0011: an answer that comes after the clerk left, rather than being cancelled, starts no reel and moves no
    // cursor. Leaving stopped the spin, so its answer counts for nothing, a status the screen doesn't know among them.
    [Theory]
    [InlineData(SpinStatus.Landed)]
    [InlineData(SpinStatus.NotARuntime)]
    [InlineData((SpinStatus)99)]
    public async Task Dispose_SpinAnswersAfterTheClerkLeft_ShowsNothing(SpinStatus status)
    {
        var spun = new TaskCompletionSource<SpinResult>();
        _catalog.Spin = spun.Task;
        var cut = Render<AskTheClerk>();
        var spin = SpinAsync(cut);
        await DisposeComponentsAsync();

        await Renderer.Dispatcher.InvokeAsync(
            () => spun.SetResult(status == SpinStatus.Landed ? LandedResult(Hook) : new SpinResult(status, null, [])));
        await RunOnAsync();
        await spin;

        Assert.Empty(_sounds.Played);
        JSInterop.VerifyFocusAsyncInvoke(); // the Look for box's, as the screen opened, and no other
        Assert.Null(_dialogs.Current);
        Assert.False(Renderer.UnhandledException.IsCompleted);
    }

    // Build Plan 4.4: the names, right under the Can't Decide box, list everyone Core gives, in its order, the deactivated
    // too, each choice its member's Id. They start on the first, here someone deactivated. Neither the names, the Ids nor
    // the cards are in order by themselves, so a list that sorted them would show it.
    [Fact]
    public void Render_Names_ListEveryMemberInTheOrderGivenStartingOnTheFirst()
    {
        _catalog.Choices = Task.FromResult(new SearchChoices([], [], [GrandpaJoe, Mom, Dad]));

        var cut = Render<AskTheClerk>();

        var options = cut.FindAll($"{Names} option");
        Assert.Equal("Watch log for:", cut.Find($"{Names} label[for=ask-the-clerk-member]").TextContent);
        Assert.Equal(["Grandpa Joe", "Mom", "Dad"], options.Select(option => option.TextContent));
        Assert.Equal(["9", "1", "3"], options.Select(option => option.GetAttribute("value")));
        Assert.Equal("Grandpa Joe", Chosen(cut.Find(MemberList)));
    }

    // UI-3: the cursor still starts in the Look for box, with the names on the screen too.
    [Fact]
    public void Render_ScreenOpens_ShowsTheNamesWithTheCursorInTheLookForBox()
    {
        var cut = Render<AskTheClerk>();

        Assert.Single(cut.FindAll(Names));
        AssertFocusedLast(ElementId(cut, LookForBox), focuses: 1);
    }

    // With no members yet, there's nobody to pick, so there's no row, and the Can't Decide box is there without it.
    [Fact]
    public void Render_NoMembersYet_LeavesTheNamesOut()
    {
        _catalog.Choices = Task.FromResult(new SearchChoices(["Horror"], [HalloweenShelf], []));

        var cut = Render<AskTheClerk>();

        Assert.Single(cut.FindAll(CantDecideBox));
        Assert.Empty(cut.FindAll(".ask-the-clerk-names, .ask-the-clerk-names *"));
    }

    // UI-3: Show is the names' submit button, which Enter in their list presses. As with Spin, it isn't drawn as the
    // default button, since Search is.
    [Fact]
    public void Render_Show_SubmitsTheNamesButIsntDrawnAsTheDefault()
    {
        var cut = Render<AskTheClerk>();

        var show = Assert.Single(cut.FindAll($"{Names} button"));

        Assert.Equal(("Show", "submit"), (show.TextContent, show.GetAttribute("type")));
        Assert.False(show.ClassList.Contains("default"));
    }

    // The names come and go with the Can't Decide box: a search that ran takes their place too, whatever it found, and
    // Esc in that search brings them back, on whoever was picked.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Submit_Searched_TakesTheNamesPlaceUntilEscClearsIt(bool found)
    {
        _catalog.Search = found ? Found(Halloween) : Found();
        var cut = Render<AskTheClerk>();
        await PickMemberAsync(cut, Mom);

        await SubmitAsync(cut);

        Assert.Empty(cut.FindAll(".ask-the-clerk-names"));
        await cut.Find(LookForBox).KeyDownAsync(Escape);
        Assert.Single(cut.FindAll(Names));
        Assert.Equal("Mom", Chosen(cut.Find(MemberList)));
    }

    // ARCH-5: one call to Core for each Show, with the Id Core gave for whoever is picked, here someone deactivated, whose
    // history is the family's all the same (DATA-4). keyboard.js has Enter in a list submit the list's own form, so the
    // list is in the form Show submits.
    [Theory]
    [InlineData("Enter in the list")]
    [InlineData("the button")]
    public async Task Show_SomeonePicked_ReadsTheirWatchLogOnce(string way)
    {
        var cut = Render<AskTheClerk>();
        await PickMemberAsync(cut, GrandpaJoe);

        if (way == "the button")
        {
            await cut.Find($"{Names} button").ClickAsync(new MouseEventArgs());
        }
        else
        {
            var form = cut.Find(MemberList).Closest("form");
            Assert.NotNull(form);
            await form.SubmitAsync();
        }

        Assert.Equal([9], _history.MembersRead);
        Assert.Equal("Grandpa Joe's watch log, newest first: 2 in all. Press Esc to go back.", Prompt(cut));
    }

    // The names start on the first member, so Show works before anyone is picked.
    [Fact]
    public async Task Show_NobodyPickedYet_ReadsTheFirstMembersWatchLog()
    {
        var cut = Render<AskTheClerk>();

        await PressShowAsync(cut);

        Assert.Equal([3], _history.MembersRead);
        Assert.Equal(DadsLine, Prompt(cut));
    }

    // The watch log takes the Can't Decide box's place, right under the names, which stay for the next person. The box
    // stays in the page out of sight, the same box. Each viewing has its row, in the order Core gave them.
    [Fact]
    public async Task Show_WatchLog_OpensUnderTheNamesInTheCantDecideBoxsPlace()
    {
        var cut = Render<AskTheClerk>();
        var box = cut.FindComponent<CantDecide>().Instance;

        await ShowAsync(cut, Dad);

        Assert.Equal(
            [
                ["October 30, 2026", "Halloween (1978)", "5 stars"],
                ["October 30, 2026", "Camping Trip", "1 star"],
                ["October 23, 2026", "Halloween (1978)", "Didn't say"],
            ],
            LogRows(cut));
        Assert.False(BoxInSight(cut));
        Assert.Same(box, cut.FindComponent<CantDecide>().Instance);
        Assert.Single(cut.FindAll(Names));
    }

    // UI-3: the cursor goes into the log as it opens, so the arrow keys and Page Down scroll it at once.
    [Fact]
    public async Task Show_WatchLog_PutsTheCursorInIt()
    {
        var cut = Render<AskTheClerk>();

        await ShowAsync(cut, Dad);

        AssertFocusedLast(ElementId(cut, OpenLog), focuses: 2); // the Look for box, then this
    }

    // UI-6: the line says whose log it is and how many viewings are in it. It says in all, and not movies, since a movie
    // Dad watched twice is there twice. A big count is written as Close Out's checklist writes one.
    [Theory]
    [InlineData(1, "Dad's watch log, newest first: 1 in all. Press Esc to go back.")]
    [InlineData(42, "Dad's watch log, newest first: 42 in all. Press Esc to go back.")]
    [InlineData(1400, "Dad's watch log, newest first: 1,400 in all. Press Esc to go back.")]
    public async Task Show_WatchLog_SaysWhoseItIsAndHowManyAreInIt(int viewings, string line)
    {
        _history.Members[Dad.Id] = [.. Enumerable.Repeat(DadsLog[0], viewings)];
        var cut = Render<AskTheClerk>();

        await ShowAsync(cut, Dad);

        Assert.Equal(line, Prompt(cut));
    }

    // The count reads the same whatever language the PC is set to: France puts a space in it.
    [Fact]
    public async Task Show_PcSetToFrench_StillWritesTheCountInEnglish()
    {
        _history.Members[Dad.Id] = [.. Enumerable.Repeat(DadsLog[0], 1400)];
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        try
        {
            var cut = Render<AskTheClerk>();

            await ShowAsync(cut, Dad);

            Assert.Equal("Dad's watch log, newest first: 1,400 in all. Press Esc to go back.", Prompt(cut));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    // UI-10: a name typed on F5 renders as text, in the names and in the line, so markup in it shows as typed and draws
    // nothing.
    [Theory]
    [InlineData(true, "<i>Dad</i> & <b>Friends</b>'s watch log, newest first: 3 in all. Press Esc to go back.")]
    [InlineData(false, "<i>Dad</i> & <b>Friends</b> has no movies in the watch log yet. When one comes back at F2, say who watched it.")]
    public async Task Show_NameWithMarkup_ShowsItAsTyped(bool anythingLogged, string line)
    {
        const string Typed = "<i>Dad</i> & <b>Friends</b>";
        var typed = Dad with { Name = Typed };
        _catalog.Choices = Task.FromResult(new SearchChoices([], [], [typed]));
        _history.Members[Dad.Id] = anythingLogged ? DadsLog : [];
        var cut = Render<AskTheClerk>();

        await ShowAsync(cut, typed);

        Assert.Equal([Typed], cut.FindAll($"{MemberList} option").Select(option => option.TextContent));
        Assert.Equal(line, Prompt(cut));
        Assert.Empty(cut.FindAll("i, b"));
    }

    // UI-6: the loading state, until Core has read the log. Nothing else changes until then.
    [Fact]
    public async Task Show_CoreStillReading_SaysSo()
    {
        var reading = new TaskCompletionSource<IReadOnlyList<MemberViewing>>();
        _history.Reading = reading.Task;
        var cut = Render<AskTheClerk>();

        var show = PressShowAsync(cut);

        Assert.Equal(ReadingTheLog, Prompt(cut));
        Assert.True(BoxInSight(cut));
        Assert.Empty(cut.FindAll(".member-watch-log"));
        await cut.InvokeAsync(() => reading.SetResult(DadsLog));
        await show;
        Assert.Equal(DadsLine, Prompt(cut));
    }

    // Each Enter in the names asks again, and the first one's answer is on its way.
    [Fact]
    public async Task Show_TwiceWhileReading_ReadsOnce()
    {
        var reading = new TaskCompletionSource<IReadOnlyList<MemberViewing>>();
        _history.Reading = reading.Task;
        var cut = Render<AskTheClerk>();
        var first = PressShowAsync(cut);

        var second = PressShowAsync(cut);

        await cut.InvokeAsync(() => reading.SetResult(DadsLog));
        await first;
        await second;
        Assert.Equal([3], _history.MembersRead);
    }

    // Show does nothing while a spin runs, and the spin lands all the same.
    [Fact]
    public async Task Show_WhileSpinning_ReadsNothing()
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        var spin = SpinAsync(cut);
        await AdvanceAsync(OneSecond);

        var show = PressShowAsync(cut);

        Assert.Empty(_history.MembersRead);
        await RunToTheEndAsync(cut, spin);
        await show;
        Assert.Equal((LandedOnHook, "Hook (1991)"), (Prompt(cut), MovieShown(cut)));
        Assert.True(BoxInSight(cut));
    }

    // The names are there while Core answers the first search, and Show does nothing then either.
    [Fact]
    public async Task Show_WhileSearching_ReadsNothing()
    {
        _catalog.Search = new TaskCompletionSource<SearchResult>().Task;
        var cut = Render<AskTheClerk>();
        _ = SubmitAsync(cut);

        await PressShowAsync(cut);

        Assert.Empty(_history.MembersRead);
        Assert.Equal("Searching...", Prompt(cut));
    }

    // The other way round: a search or a spin asked for while Core reads a log starts nothing, and the log opens all the
    // same.
    [Theory]
    [InlineData("a search")]
    [InlineData("a spin")]
    public async Task Show_SomethingElseAskedForWhileReading_StartsNothing(string other)
    {
        var reading = new TaskCompletionSource<IReadOnlyList<MemberViewing>>();
        _history.Reading = reading.Task;
        var cut = Render<AskTheClerk>();
        var show = PressShowAsync(cut);

        await (other == "a search" ? SubmitAsync(cut) : SpinAsync(cut));

        Assert.Empty(_catalog.Searches);
        Assert.Empty(_catalog.Spins);
        await cut.InvokeAsync(() => reading.SetResult(DadsLog));
        await show;
        Assert.Equal(DadsLine, Prompt(cut));
    }

    // Someone else's log takes the place of the one that's open, and so does the same person's, read again. Each opens in
    // a list of its own, so it starts at the top with the cursor in it.
    [Theory]
    [InlineData("someone else's", "Mom's watch log, newest first: 1 in all. Press Esc to go back.", 1)]
    [InlineData("the same person's", DadsLine, 3)]
    public async Task Show_WithALogOpen_OpensAListOfItsOwnInItsPlace(string whose, string line, int rows)
    {
        var cut = Render<AskTheClerk>();
        await ShowAsync(cut, Dad);
        var first = cut.FindComponent<MemberWatchLog>().Instance;

        await ShowAsync(cut, whose == "someone else's" ? Mom : Dad);

        Assert.NotSame(first, cut.FindComponent<MemberWatchLog>().Instance);
        AssertFocusedLast(ElementId(cut, OpenLog), focuses: 3); // the Look for box, Dad's log, then this
        Assert.Equal((line, rows), (Prompt(cut), LogRows(cut).Count));
        Assert.False(BoxInSight(cut));
    }

    // UI-6: someone with nothing logged gets no empty list. The line says so, and where a watch log comes from. The Can't
    // Decide box stays, with tonight's movie, or comes back if someone else's log was open, and the cursor is in the
    // names, for the next person.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Show_NothingLogged_SaysSoWithTheBoxInSightAndTheCursorInTheNames(bool someoneElsesLogOpen)
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        var names = ElementId(cut, MemberList);
        await LandAsync(cut);
        if (someoneElsesLogOpen)
        {
            await ShowAsync(cut, Dad);
        }

        await ShowAsync(cut, Sam);

        Assert.Equal("Sam has no movies in the watch log yet. When one comes back at F2, say who watched it.", Prompt(cut));
        Assert.Empty(cut.FindAll(".member-watch-log"));
        Assert.True(BoxInSight(cut));
        Assert.Equal("Hook (1991)", MovieShown(cut));
        AssertFocusedLast(names, focuses: someoneElsesLogOpen ? 3 : 2);
    }

    // That line is only about who was looked up, so a spin says what it came to in its place.
    [Fact]
    public async Task Spin_AfterSomeoneWithNothingLogged_SaysWhatItLandedOn()
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        await ShowAsync(cut, Sam);

        await LandAsync(cut);

        Assert.Equal(LandedOnHook, Prompt(cut));
    }

    // And Esc in the box or in the search puts it away with the rest.
    [Theory]
    [InlineData(MinutesBox)]
    [InlineData(LookForBox)]
    public async Task KeyDownEscape_AfterSomeoneWithNothingLogged_StopsSayingSo(string where)
    {
        var cut = Render<AskTheClerk>();
        await ShowAsync(cut, Sam);

        await cut.Find(where).KeyDownAsync(Escape);

        Assert.Equal(BeforeASearch, Prompt(cut));
    }

    // UI-3: Esc in the log or the names closes the log, and the Can't Decide box is back just as it was, with its four and
    // the movie it landed on, under the line about that movie. The cursor goes to the names, still on Dad, for the next
    // person. It asked Core for nothing more.
    [Theory]
    [InlineData(OpenLog)]
    [InlineData(MemberList)]
    [InlineData(".ask-the-clerk-names button")]
    public async Task KeyDownEscape_WithALogOpen_ClosesItWithTheBoxAsItWasAndTheCursorInTheNames(string where)
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        var names = ElementId(cut, MemberList);
        await FillInAsync(cut, "curtis", "Horror", "1978", "R", DadsPicks);
        await SetTheFourAsync(cut, "Comedy", "100", "PG", MomsPicks);
        await LandAsync(cut);
        await ShowAsync(cut, Dad);

        await cut.Find(where).KeyDownAsync(Escape);

        Assert.Empty(cut.FindAll(".member-watch-log"));
        Assert.True(BoxInSight(cut));
        Assert.Equal((LandedOnHook, "Hook (1991)"), (Prompt(cut), MovieShown(cut)));
        Assert.Equal(("Comedy", "100", "PG", "7"), TheFour(cut));
        Assert.Equal(("curtis", "Horror", "1978", "R", "2"), Boxes(cut));
        Assert.Equal("Dad", Chosen(cut.Find(MemberList)));
        AssertFocusedLast(names, focuses: 3); // the Look for box, the log, then this
        Assert.Equal((1, 1), (_catalog.ChoicesReads, _history.MembersRead.Count));
    }

    // A second Esc, in the names with no log open, puts the cursor in the Look for box and clears nothing.
    [Fact]
    public async Task KeyDownEscape_InTheNamesWithNoLogOpen_PutsTheCursorInTheLookForBoxAndClearsNothing()
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        var lookFor = ElementId(cut, LookForBox);
        await FillInAsync(cut, "curtis", "Horror", "1978", "R", DadsPicks);
        await SetTheFourAsync(cut, "Comedy", "100", "PG", MomsPicks);
        await LandAsync(cut);
        await ShowAsync(cut, Dad);
        await cut.Find(OpenLog).KeyDownAsync(Escape);

        await cut.Find(MemberList).KeyDownAsync(Escape);

        AssertFocusedLast(lookFor, focuses: 4); // the Look for box, the log, the names, then this
        Assert.Equal((LandedOnHook, "Hook (1991)"), (Prompt(cut), MovieShown(cut)));
        Assert.Equal(("Comedy", "100", "PG", "7"), TheFour(cut));
        Assert.Equal(("curtis", "Horror", "1978", "R", "2"), Boxes(cut));
    }

    // Nor does it clear the line about someone with nothing logged, which says how to start their log.
    [Fact]
    public async Task KeyDownEscape_InTheNamesAfterSomeoneWithNothingLogged_LeavesTheLine()
    {
        var cut = Render<AskTheClerk>();
        await ShowAsync(cut, Sam);

        await cut.Find(MemberList).KeyDownAsync(Escape);

        Assert.Equal("Sam has no movies in the watch log yet. When one comes back at F2, say who watched it.", Prompt(cut));
    }

    // Once the log closes, the line says again what it said before: what F3 opened with, what was wrong with a search, or
    // what a spin came to.
    [Theory]
    [InlineData("F3 opened", BeforeASearch)]
    [InlineData("a search didn't run", NotAYear)]
    [InlineData("nothing fit a spin", "Nothing on the shelf fits. Change one of the four, then press Enter.")]
    public async Task KeyDownEscape_InTheLog_SaysAgainWhatTheLineSaidBefore(string before, string line)
    {
        _catalog.Search = DidNotRun(SearchStatus.NotAYear);
        _catalog.Spin = DidNotLand(SpinStatus.NothingFits);
        var cut = Render<AskTheClerk>();
        await SetTheFourAsync(cut, "Horror");
        if (before == "a search didn't run")
        {
            await SubmitAsync(cut);
        }
        else if (before == "nothing fit a spin")
        {
            await SpinAsync(cut);
        }

        await ShowAsync(cut, Dad);

        await cut.Find(OpenLog).KeyDownAsync(Escape);

        Assert.Equal(line, Prompt(cut));
    }

    // Looking up someone with nothing logged in between doesn't lose it: that line was only about them.
    [Fact]
    public async Task KeyDownEscape_InTheLogAfterSomeoneWithNothingLogged_SaysAgainWhatTheSpinLandedOn()
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        await LandAsync(cut);
        await ShowAsync(cut, Sam);
        await ShowAsync(cut, Dad);

        await cut.Find(OpenLog).KeyDownAsync(Escape);

        Assert.Equal(LandedOnHook, Prompt(cut));
    }

    // Not while Core reads the next person's log: it's on its way, and opens in the place of the one that's there.
    [Theory]
    [InlineData(OpenLog)]
    [InlineData(MemberList)]
    public async Task KeyDownEscape_WhileReadingTheNextLog_ClosesNothing(string where)
    {
        var cut = Render<AskTheClerk>();
        await ShowAsync(cut, Dad);
        var reading = new TaskCompletionSource<IReadOnlyList<MemberViewing>>();
        _history.Reading = reading.Task;
        var show = ShowAsync(cut, Mom);

        await cut.Find(where).KeyDownAsync(Escape);

        Assert.Equal((ReadingTheLog, 3), (Prompt(cut), LogRows(cut).Count));
        await cut.InvokeAsync(() => reading.SetResult(MomsLog));
        await show;
        Assert.Equal("Mom's watch log, newest first: 1 in all. Press Esc to go back.", Prompt(cut));
    }

    // Esc in the names stops a spin, as the line says Esc does, and moves no cursor.
    [Fact]
    public async Task KeyDownEscape_InTheNamesWhileTheTitlesGoBy_StopsTheSpin()
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        var spin = SpinAsync(cut);
        await AdvanceAsync(OneSecond);

        await cut.Find(MemberList).KeyDownAsync(Escape);

        Assert.Equal((BeforeASearch, NoMovie), (Prompt(cut), MovieShown(cut)));
        await RunToTheEndAsync(cut, spin);
        Assert.Equal((BeforeASearch, NoMovie), (Prompt(cut), MovieShown(cut)));
        JSInterop.VerifyFocusAsyncInvoke(); // the Look for box's, as the screen opened, and no other
    }

    // The arrow keys pick the next name with a log open. Until Show, the log and the line are still Dad's, and the cursor
    // stays in the names.
    [Fact]
    public async Task Change_NamePickedWithALogOpen_LeavesTheLogAndItsLine()
    {
        var cut = Render<AskTheClerk>();
        await ShowAsync(cut, Dad);

        await cut.Find(MemberList).KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" });
        await PickMemberAsync(cut, Mom);

        Assert.Equal((DadsLine, 3), (Prompt(cut), LogRows(cut).Count));
        Assert.Equal("Mom", Chosen(cut.Find(MemberList)));
        JSInterop.VerifyFocusAsyncInvoke(2); // the Look for box's, then the log's
    }

    // A search closes the log. It stays until Core answers, so nothing else shows there for a moment before the hits do.
    // The log is gone for good: going back from the hits, there's the Can't Decide box and the names.
    [Fact]
    public async Task Submit_SearchedWithALogOpen_ClosesItOnceCoreAnswers()
    {
        var searched = new TaskCompletionSource<SearchResult>();
        _catalog.Search = searched.Task;
        var cut = Render<AskTheClerk>();
        await ShowAsync(cut, Dad);

        var search = SubmitAsync(cut);

        Assert.Equal(("Searching...", 3), (Prompt(cut), LogRows(cut).Count));
        await cut.InvokeAsync(() => searched.SetResult(new SearchResult(SearchStatus.Searched, [Halloween], MoreMatched: false)));
        await search;
        Assert.Empty(cut.FindAll(".member-watch-log, .ask-the-clerk-names"));
        Assert.Equal("1 movie. 1 is on the shelf.", Prompt(cut));
        await Rows(cut)[0].KeyDownAsync(Escape);
        await cut.Find(LookForBox).KeyDownAsync(Escape);
        Assert.Empty(cut.FindAll(".member-watch-log"));
        Assert.Single(cut.FindAll(Names));
        Assert.True(BoxInSight(cut));
        Assert.Equal(BeforeASearch, Prompt(cut));
    }

    // One that didn't run closes it too, and the Can't Decide box is back as it was, under the line that says what to fix,
    // with the cursor in the Year box.
    [Fact]
    public async Task Submit_DidNotRunWithALogOpen_ClosesItWithTheBoxAsItWas()
    {
        _catalog.Spin = Landed(Hook);
        _catalog.Search = DidNotRun(SearchStatus.NotAYear);
        var cut = Render<AskTheClerk>();
        var yearBox = ElementId(cut, YearBox);
        await SetTheFourAsync(cut, "Comedy", "100", "PG", MomsPicks);
        await LandAsync(cut);
        await ShowAsync(cut, Dad);

        await SubmitAsync(cut);

        Assert.Empty(cut.FindAll(".member-watch-log"));
        Assert.Single(cut.FindAll(Names));
        Assert.True(BoxInSight(cut));
        Assert.Equal((NotAYear, "Hook (1991)"), (Prompt(cut), MovieShown(cut)));
        Assert.Equal(("Comedy", "100", "PG", "7"), TheFour(cut));
        AssertFocusedLast(yearBox, focuses: 3); // the Look for box, the log, then this
    }

    // Esc in the search starts over with a log open as without one: the log closes, the search and the Can't Decide box
    // are clear, and the cursor is in the Look for box.
    [Fact]
    public async Task KeyDownEscape_InTheSearchWithALogOpen_ClosesItAndStartsOver()
    {
        _catalog.Spin = Landed(Hook);
        var cut = Render<AskTheClerk>();
        var lookFor = ElementId(cut, LookForBox);
        await FillInAsync(cut, "curtis", "Horror", "1978", "R", DadsPicks);
        await SetTheFourAsync(cut, "Comedy", "100", "PG", MomsPicks);
        await LandAsync(cut);
        await ShowAsync(cut, Dad);

        await cut.Find(LookForBox).KeyDownAsync(Escape);

        Assert.Empty(cut.FindAll(".member-watch-log"));
        Assert.True(BoxInSight(cut));
        Assert.Equal((BeforeASearch, NoMovie), (Prompt(cut), MovieShown(cut)));
        Assert.Equal(("", "", "", ""), TheFour(cut));
        Assert.Equal(("", "", "", "", ""), Boxes(cut));
        AssertFocusedLast(lookFor, focuses: 3); // the Look for box, the log, then this
    }

    // Ask the Clerk takes no scans with a watch log open either, and its dialog leaves the log open, as it was.
    [Fact]
    public async Task Scanned_WithALogOpen_SaysWhichScreenTakesItAndLeavesItOpen()
    {
        var cut = Render<AskTheClerk>();
        await ShowAsync(cut, Dad);
        var log = cut.FindComponent<MemberWatchLog>().Instance;

        await ScanAsync(cut, ScanKind.MemberCard, "MEM-004");

        var dialog = Assert.IsType<Dialog>(_dialogs.Current);
        Assert.Equal(
            "Ask the Clerk doesn't take scans.\n\nPress F1 to check out, F2 to return a movie or F4 to add one, then scan again.",
            dialog.Message);
        await cut.InvokeAsync(() => _dialogs.Close(ok: true));
        Assert.Same(log, cut.FindComponent<MemberWatchLog>().Instance);
        Assert.Equal(DadsLine, Prompt(cut));
        Assert.Equal([3], _history.MembersRead);
    }

    // While the screen is open, a failure goes to its ErrorBoundary, not to ErrorHub.
    [Fact]
    public async Task Show_ReadFails_HandsItToTheErrorBoundary()
    {
        _history.Reading = Task.FromException<IReadOnlyList<MemberViewing>>(new InvalidOperationException("The read failed."));
        var cut = Render<AskTheClerk>();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => PressShowAsync(cut));

        Assert.Equal("The read failed.", thrown.Message);
        Assert.False(_crashed);
    }

    // The read takes the token leaving cancels (NET-7).
    [Fact]
    public async Task Dispose_WhileReadingAWatchLog_CancelsTheRead()
    {
        _history.Reading = new TaskCompletionSource<IReadOnlyList<MemberViewing>>().Task;
        var cut = Render<AskTheClerk>();
        _ = PressShowAsync(cut);

        await DisposeComponentsAsync();

        Assert.True(_history.LastToken.IsCancellationRequested);
    }

    // ADR-0011: a watch log read after the clerk left, rather than cancelled, opens nothing and moves no cursor, to the
    // log or, for someone with nothing logged, to the names.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Dispose_WatchLogAnswersAfterTheClerkLeft_ShowsNothing(bool anythingLogged)
    {
        var reading = new TaskCompletionSource<IReadOnlyList<MemberViewing>>();
        _history.Reading = reading.Task;
        var cut = Render<AskTheClerk>();
        var show = PressShowAsync(cut);
        await DisposeComponentsAsync();

        reading.SetResult(anythingLogged ? DadsLog : []);
        await Renderer.Dispatcher.InvokeAsync(() => { }); // queued behind the screen's own continuation
        await show;

        JSInterop.VerifyFocusAsyncInvoke(); // the Look for box's, as the screen opened, and no other
        Assert.Null(_dialogs.Current);
        Assert.False(Renderer.UnhandledException.IsCompleted);
    }

    // #83's route: a read that fails after the clerk left has no screen to show it on, so it goes to ErrorHub, as the
    // exception the read threw (OBS-4).
    [Fact]
    public async Task Dispose_WhileReadingAWatchLog_ReportsAFailureToErrorHub()
    {
        var reading = new TaskCompletionSource<IReadOnlyList<MemberViewing>>();
        _history.Reading = reading.Task;
        var cut = Render<AskTheClerk>();
        var show = PressShowAsync(cut);
        await DisposeComponentsAsync();
        var failure = new InvalidOperationException("The read failed.");

        reading.SetException(failure);
        await show;

        Assert.True(_crashed);
        Assert.Equal([(LogLevel.Error, "Unhandled exception from AskTheClerk; reported to the shell", (Exception?)failure)], _errorLog.Entries);
    }

    private static Task<SearchResult> Found(params MovieHit[] hits) =>
        Task.FromResult(new SearchResult(SearchStatus.Searched, hits, MoreMatched: false));

    // What Core reads of a movie the clerk opens: these shelves, and its watch log.
    private static Task<OpenedMovie> Opened(IReadOnlyList<MovieShelfRow> shelves) =>
        Task.FromResult(new OpenedMovie(shelves, ItsWatchLog));

    // A search Core didn't run, such as for a year that isn't one.
    private static Task<SearchResult> DidNotRun(SearchStatus status) =>
        Task.FromResult(new SearchResult(status, [], MoreMatched: false));

    // A spin that lands on this movie, after a whole reel of others, each title once, so there's a middle to stop in.
    private static Task<SpinResult> Landed(SpinPick pick) => Task.FromResult(LandedResult(pick));

    private static SpinResult LandedResult(SpinPick pick) => new(
        SpinStatus.Landed,
        pick,
        [.. Enumerable.Range(1, Spinner.ReelLength - 1).Select(n => new ReelTitle($"Movie {n}", 1970 + n)), new(pick.Title, pick.Year)]);

    // A spin that nothing fit, or that Core didn't run, such as for minutes that aren't.
    private static Task<SpinResult> DidNotLand(SpinStatus status) => Task.FromResult(new SpinResult(status, null, []));

    // Types and picks the Can't Decide box's four, as the clerk does.
    private static async Task SetTheFourAsync(
        IRenderedComponent<AskTheClerk> cut, string genre = "", string minutes = "", string rating = "", ShelfRow? shelf = null)
    {
        await cut.Find("#cant-decide-genre").ChangeAsync(new ChangeEventArgs { Value = genre });
        await cut.Find(MinutesBox).InputAsync(minutes);
        await cut.Find("#cant-decide-rating").ChangeAsync(new ChangeEventArgs { Value = rating });
        await cut.Find("#cant-decide-shelf").ChangeAsync(new ChangeEventArgs { Value = shelf?.Id.ToString(CultureInfo.InvariantCulture) ?? "" });
    }

    // Enter in the Can't Decide box. The task ends when the spin does: at once for one that doesn't land or a reel of one
    // title, and once the clock has run for a longer reel. Nothing here opens a dialog either.
    private Task SpinAsync(IRenderedComponent<AskTheClerk> cut)
    {
        var spin = cut.Find(".cant-decide form").SubmitAsync();
        Assert.Null(_dialogs.Current?.Message);
        return spin;
    }

    // A spin from Enter until it lands.
    private Task LandAsync(IRenderedComponent<AskTheClerk> cut) => RunToTheEndAsync(cut, SpinAsync(cut));

    // Runs the clock on until a spin that's under way has ended. One that never does fails its test here, rather than
    // hanging it.
    private async Task RunToTheEndAsync(IRenderedComponent<AskTheClerk> cut, Task spin)
    {
        await RunOnAsync();
        Assert.NotEqual(Spinning, Prompt(cut));
        await spin;
    }

    // Runs the clock on past the end of any reel.
    private async Task RunOnAsync()
    {
        for (var title = 1; title < Spinner.ReelLength; title++)
        {
            await AdvanceAsync(OneSecond);
        }
    }

    // The end of a gap is posted to the renderer, so this waits for its turn, as CantDecideTests' does. It asks the
    // renderer itself, which is still there once the clerk has left the screen.
    private async Task AdvanceAsync(TimeSpan by)
    {
        _time.Advance(by);
        await Renderer.Dispatcher.InvokeAsync(() => { });
    }

    // The title the Can't Decide box shows: one going by, the movie it landed on, or its question when there's none.
    private static string MovieShown(IRenderedComponent<AskTheClerk> cut) => cut.Find(".cant-decide-title").TextContent;

    // What the box's four hold, each blank for nothing typed or picked, and a shelf's Id for a shelf.
    private static (string? Genre, string? Minutes, string? Rating, string? Shelf) TheFour(IRenderedComponent<AskTheClerk> cut) =>
        (cut.Find("#cant-decide-genre").GetAttribute("value") ?? "",
            cut.Find(MinutesBox).GetAttribute("value") ?? "",
            cut.Find("#cant-decide-rating").GetAttribute("value") ?? "",
            cut.Find("#cant-decide-shelf").GetAttribute("value") ?? "");

    // Someone's watch log, as the clerk asks for it: their name, then Show.
    private async Task ShowAsync(IRenderedComponent<AskTheClerk> cut, MemberRow member)
    {
        await PickMemberAsync(cut, member);
        await PressShowAsync(cut);
    }

    private static Task PickMemberAsync(IRenderedComponent<AskTheClerk> cut, MemberRow member) =>
        cut.Find(MemberList).ChangeAsync(new ChangeEventArgs { Value = member.Id.ToString(CultureInfo.InvariantCulture) });

    // Enter in the names, or Show. Nothing here opens a dialog, so a dialog fails the test before it waits.
    private Task PressShowAsync(IRenderedComponent<AskTheClerk> cut)
    {
        var show = cut.Find(".ask-the-clerk-names").SubmitAsync();
        Assert.Null(_dialogs.Current?.Message);
        return show;
    }

    // Each row of the watch log that's open: the night, the movie and the stars.
    private static List<List<string>> LogRows(IRenderedComponent<AskTheClerk> cut) =>
        [.. cut.FindAll($"{OpenLog} tbody tr").Select(row => row.Children.Select(cell => cell.TextContent).ToList())];

    // Whether the clerk sees the Can't Decide box, which stays in the page while a watch log is open.
    private static bool BoxInSight(IRenderedComponent<AskTheClerk> cut) => !cut.Find(CantDecideBox).HasAttribute("hidden");

    // Types in each box and picks from each list, as the clerk does. A list takes its option's value, which is blank
    // for Any, and a shelf's Id for a shelf.
    private static async Task FillInAsync(
        IRenderedComponent<AskTheClerk> cut, string text = "", string genre = "", string year = "", string rating = "", ShelfRow? shelf = null)
    {
        await cut.Find(LookForBox).InputAsync(text);
        await cut.Find("#ask-the-clerk-genre").ChangeAsync(new ChangeEventArgs { Value = genre });
        await cut.Find(YearBox).InputAsync(year);
        await cut.Find("#ask-the-clerk-rating").ChangeAsync(new ChangeEventArgs { Value = rating });
        await PickShelfAsync(cut, shelf);
    }

    // Picks a shelf from the Shelf list, or Any for null.
    private static Task PickShelfAsync(IRenderedComponent<AskTheClerk> cut, ShelfRow? shelf) =>
        cut.Find(ShelfList).ChangeAsync(new ChangeEventArgs { Value = shelf?.Id.ToString(CultureInfo.InvariantCulture) ?? "" });

    // Enter in the search. Nothing here opens a dialog, which would wait for someone to close it, and the test with it,
    // so a dialog fails the test before it waits, as Return's SaveAsync does.
    private Task SubmitAsync(IRenderedComponent<AskTheClerk> cut)
    {
        var search = cut.Find(".ask-the-clerk-search").SubmitAsync();
        Assert.Null(_dialogs.Current?.Message);
        return search;
    }

    private async Task SearchForAsync(IRenderedComponent<AskTheClerk> cut, string text)
    {
        await cut.Find(LookForBox).InputAsync(text);
        await SubmitAsync(cut);
    }

    // Enter on a movie's row, here the first, which opens its shelves and its watch log once Core has read them. Nothing
    // here opens a dialog, so a dialog fails the test before it waits.
    private Task OpenShelvesAsync(IRenderedComponent<AskTheClerk> cut, int row = 0)
    {
        var opening = Rows(cut)[row].KeyDownAsync(Enter);
        Assert.Null(_dialogs.Current?.Message);
        return opening;
    }

    // Save in the movie's shelves, as Enter in a checkbox presses it. Nothing here opens a dialog either.
    private Task SaveAsync(IRenderedComponent<AskTheClerk> cut)
    {
        var save = FormButton(cut, "Save").ClickAsync(new MouseEventArgs());
        Assert.Null(_dialogs.Current?.Message);
        return save;
    }

    // Ticks or unticks a shelf's checkbox, as Space does in WebView2: the box changes, and Blazor hears it.
    private static Task TickAsync(IRenderedComponent<AskTheClerk> cut, MovieShelfRow shelf, bool ticked) =>
        cut.Find($"#movie-shelves-{shelf.Id}").ChangeAsync(new ChangeEventArgs { Value = ticked });

    private static IElement Form(IRenderedComponent<AskTheClerk> cut) => cut.Find("fieldset.movie-shelves");

    private static IElement FormButton(IRenderedComponent<AskTheClerk> cut, string text) =>
        cut.FindAll(".movie-shelves button").Single(button => button.TextContent == text);

    private static IReadOnlyList<IElement> Checkboxes(IRenderedComponent<AskTheClerk> cut) =>
        cut.FindAll(".movie-shelves input[type=checkbox]");

    // The ID of each row's @ref. bUnit writes it into the markup only on the list's first render, so a test reads them
    // straight after the search.
    private static List<string?> RowIds(IRenderedComponent<AskTheClerk> cut) =>
        [.. Rows(cut).Select(row => row.GetAttribute("blazor:elementreference"))];

    // A scan, as the scanner's thread raises it, then a turn of the screen's own thread, so the screen has handled it
    // before the test looks.
    private async Task ScanAsync(IRenderedComponent<AskTheClerk> cut, ScanKind kind, string code)
    {
        _scanner.Emit(new Scan(kind, code));
        await cut.InvokeAsync(() => { });
    }

    // The ID of an element's @ref. bUnit writes it into the markup only on the element's first render, so a test reads
    // it before anything redraws the element.
    private static string? ElementId(IRenderedComponent<AskTheClerk> cut, string selector) =>
        cut.Find(selector).GetAttribute("blazor:elementreference");

    // UI-3: the element focused last, from all the focus calls so far.
    private void AssertFocusedLast(string? elementId, int focuses)
    {
        var focused = Assert.IsType<ElementReference>(JSInterop.VerifyFocusAsyncInvoke(focuses)[^1].Arguments[0]);
        Assert.Equal(elementId, focused.Id);
    }

    // What the four boxes and the Shelf list hold: each text box's text, and each list's pick, which is blank for Any
    // and a shelf's Id for a shelf.
    private static (string? Text, string? Genre, string? Year, string? Rating, string? Shelf) Boxes(IRenderedComponent<AskTheClerk> cut) =>
        (cut.Find(LookForBox).GetAttribute("value"),
            cut.Find("#ask-the-clerk-genre").GetAttribute("value"),
            cut.Find(YearBox).GetAttribute("value"),
            cut.Find("#ask-the-clerk-rating").GetAttribute("value"),
            cut.Find(ShelfList).GetAttribute("value"));

    // The choice a list shows: the one whose value Blazor gave the list.
    private static string Chosen(IElement list) =>
        list.QuerySelectorAll("option").Single(option => option.GetAttribute("value") == list.GetAttribute("value")).TextContent;

    private static IReadOnlyList<IElement> Rows(IRenderedComponent<AskTheClerk> cut) => cut.FindAll(".movie-hits-list tbody tr");

    // The first cell holds the thumbnail and the title, which is its only text.
    private static string Title(IElement row) => row.Children[0].TextContent;

    private static string Prompt(IRenderedComponent<AskTheClerk> cut) => cut.Find(".ask-the-clerk-prompt").TextContent;

    private void AssertLoggedIgnored(string message) => Assert.Contains((LogLevel.Debug, message, (Exception?)null), _log.Entries);
}
