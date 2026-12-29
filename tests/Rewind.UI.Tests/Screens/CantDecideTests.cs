using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Rewind.Core.Catalog;
using Rewind.Core.Shelves;
using Rewind.Core.Sounds;
using Rewind.UI.Screens;

namespace Rewind.UI.Tests.Screens;

// The box asks Core nothing and shows no dialog, so these tests give it the clock and the sounds alone: any other
// service it asked for would fail the render.
public sealed class CantDecideTests : BunitContext
{
    private const string BeforeASpin = "What'll it be tonight?";
    private const string GenreList = "#cant-decide-genre";
    private const string MinutesBox = "#cant-decide-minutes";
    private const string RatingList = "#cant-decide-rating";
    private const string ShelfList = "#cant-decide-shelf";
    private const string SpinButton = ".cant-decide button";

    private static readonly TimeSpan OneMillisecond = TimeSpan.FromMilliseconds(1);

    // Longer than any reel runs, so one that never gets to a tick fails its test instead of hanging it.
    private static readonly TimeSpan LongerThanAnyReel = TimeSpan.FromSeconds(10);

    // Core's order: a seasonal shelf, then each member's Staff Picks. Neither the names nor the Ids are in order by
    // themselves, so a list that sorted them would show it.
    private static readonly ShelfRow HalloweenShelf = new(4, "Halloween");
    private static readonly ShelfRow DadsPicks = new(2, "Dad's Staff Picks");
    private static readonly ShelfRow MomsPicks = new(7, "Mom's Staff Picks");

    private static readonly SpinPick Halloween = new(1, "Halloween", 1978, RuntimeMinutes: 91, "R", Poster: [0xFF, 0xD8, 0xFF, 0xE0]);

    // A whole reel that lands on Halloween. No title comes twice, so one out of its turn would show.
    private static readonly ReelTitle[] Reel =
    [
        new("The Birds", null), // DATA-3: an unknown year is left out, never 0
        .. Enumerable.Range(2, Spinner.ReelLength - 2).Select(n => new ReelTitle($"Movie {n}", 1980 + n)),
        new("Halloween", 1978),
    ];

    private readonly FakeTimeProvider _time = new();
    private readonly FakeSoundPlayer _sounds = new();
    private readonly CancellationTokenSource _cancel = new();
    private readonly List<CantDecide.Limits> _spins = [];
    private int _escapes;

    public CantDecideTests()
    {
        Services.AddSingleton<TimeProvider>(_time);
        Services.AddSingleton<ISoundPlayer>(_sounds);
    }

    protected override void Dispose(bool disposing)
    {
        _cancel.Dispose();
        base.Dispose(disposing);
    }

    // The box as the clerk reads it, with the limits in the order Tab takes them.
    [Fact]
    public void Render_GroupBox_IsNamedAndHasALabelForEachLimit()
    {
        var cut = RenderBox();

        Assert.Equal("Can't decide?", cut.Find("fieldset > legend").TextContent);
        Assert.Equal(
            [("Genre:", GenreList), ("Minutes, at most:", MinutesBox), ("Rating, at most:", RatingList), ("Shelf:", ShelfList)],
            cut.FindAll("form label").Select(label => (label.TextContent, $"#{label.GetAttribute("for")}")));
    }

    // Any is blank, which Core reads as any genre, then the genres in the order given.
    [Fact]
    public void Render_Genre_ListsAnyThenTheGenresGiven()
    {
        var cut = RenderBox();

        Assert.Equal([("", "Any"), ("Horror", "Horror"), ("Comedy", "Comedy")], Choices(cut, GenreList));
    }

    [Fact]
    public void Render_Rating_ListsAnyThenTheUsRatings()
    {
        var cut = RenderBox();

        Assert.Equal(
            [("", "Any"), ("G", "G"), ("PG", "PG"), ("PG-13", "PG-13"), ("R", "R"), ("NC-17", "NC-17")], Choices(cut, RatingList));
    }

    // Each choice holds its shelf's Id, which a spin takes.
    [Fact]
    public void Render_Shelf_ListsAnyThenTheShelvesGiven()
    {
        var cut = RenderBox();

        Assert.Equal(
            [("", "Any"), ("4", "Halloween"), ("2", "Dad's Staff Picks"), ("7", "Mom's Staff Picks")], Choices(cut, ShelfList));
    }

    // UI-10: a genre from TMDB and a shelf's name typed on F5 render as text, so markup in them shows as typed.
    [Fact]
    public void Render_NamesWithMarkup_ShowThemAsTyped()
    {
        const string Typed = "<i>Horror</i> & <b>Friends</b>";
        var cut = RenderBox([Typed], [HalloweenShelf with { Name = Typed }]);

        Assert.Equal([("", "Any"), (Typed, Typed)], Choices(cut, GenreList));
        Assert.Equal([("", "Any"), ("4", Typed)], Choices(cut, ShelfList));
        Assert.Empty(cut.FindAll("i, b"));
    }

    // SEC-5: the box takes no more than its longest answer, 600. Core does the real checking. A number box would take
    // more, and would hand over a slip such as 9O as blank, which is any length at all.
    [Fact]
    public void Render_MinutesBox_IsATextBoxThatTakesThreeCharacters()
    {
        var cut = RenderBox();

        var minutes = cut.Find(MinutesBox);

        Assert.Equal(("text", "3"), (minutes.GetAttribute("type"), minutes.GetAttribute("maxlength")));
    }

    // UI-3: Spin is the form's one submit button, which Enter in a limit presses. It isn't drawn as the default, since
    // F3's Search is, and a Windows 98 window has one.
    [Fact]
    public void Render_Buttons_SpinSubmitsButIsntDrawnAsTheDefault()
    {
        var cut = RenderBox();

        var spin = Assert.Single(cut.FindAll("button"));

        Assert.Equal(("Spin", "submit"), (spin.TextContent, spin.GetAttribute("type")));
        Assert.DoesNotContain("default", spin.ClassList);
    }

    // UI-2: the poster's place is there before there's a poster, so nothing moves when one comes.
    [Fact]
    public void Render_BeforeASpin_AsksWhatItWillBeBesideThePostersPlace()
    {
        var cut = RenderBox();

        AssertAsItBegan(cut);
        Assert.Single(cut.FindAll(".cant-decide-no-poster"));
    }

    // A text box submits its form by itself, and keyboard.js has Enter in a list submit the list's own form, so each
    // limit is in the one Spin submits. What's typed goes as it is, a slip such as 9O too, for Core to check.
    [Theory]
    [InlineData(GenreList)]
    [InlineData(MinutesBox)]
    [InlineData(RatingList)]
    [InlineData(ShelfList)]
    public async Task Submit_EnterInEachLimit_HandsTheFourOverOnce(string limit)
    {
        var cut = RenderBox();
        await SetLimitsAsync(cut, "Horror", "9O ", "PG-13", DadsPicks);
        var form = cut.Find(limit).Closest("form");
        Assert.NotNull(form);

        await form.SubmitAsync();

        Assert.Equal([new("Horror", "9O ", "PG-13", 2)], _spins);
    }

    [Fact]
    public async Task ClickSpin_LimitsSet_HandsTheFourOverOnce()
    {
        var cut = RenderBox();
        await SetLimitsAsync(cut, "Comedy", "100", "PG", MomsPicks);

        await cut.Find(SpinButton).ClickAsync(new MouseEventArgs());

        Assert.Equal([new("Comedy", "100", "PG", 7)], _spins);
    }

    [Fact]
    public async Task ClickSpin_NothingTypedOrPicked_HandsOverBlanksAndNoShelf()
    {
        var cut = RenderBox();

        await cut.Find(SpinButton).ClickAsync(new MouseEventArgs());

        Assert.Equal([new("", "", "", null)], _spins);
    }

    // Any picked again after a shelf is no shelf, not the last one's Id.
    [Fact]
    public async Task ClickSpin_ShelfBackOnAny_HandsOverNoShelf()
    {
        var cut = RenderBox();
        await PickShelfAsync(cut, DadsPicks);
        await PickShelfAsync(cut, null);

        await cut.Find(SpinButton).ClickAsync(new MouseEventArgs());

        Assert.Null(Assert.Single(_spins).ShelfId);
    }

    // Every title the page ever shows is recorded, so one shown without its tick, or for no time at all, is there too.
    [Fact]
    public async Task RunReel_ManyTitles_ShowsEachInItsTurnWithOneTick()
    {
        var cut = RenderBox();
        var shown = RecordTitles(cut);
        var titlesByTick = new List<string>();

        var reel = StartReel(cut, Landed(Halloween, Reel));
        for (var ticks = 1; ticks <= Reel.Length; ticks++)
        {
            await RunToTickAsync(cut, ticks);
            titlesByTick.Add(Title(cut));
        }

        Assert.True(reel.IsCompletedSuccessfully);
        string[] expected = ["The Birds", .. Enumerable.Range(2, 20).Select(n => $"Movie {n} ({1980 + n})"), "Halloween (1978)"];
        Assert.Equal(expected, titlesByTick);
        Assert.Equal(expected, shown);
        Assert.Equal(Enumerable.Repeat(Sound.Tick, Spinner.ReelLength), _sounds.Played); // UI-7
    }

    // The pace ADR-0017 tested the sound player at.
    [Fact]
    public async Task RunReel_ManyTitles_NeverTicksFasterThanTenASecond()
    {
        var gaps = await GapsAsync(RenderBox());

        Assert.All(gaps, gap => Assert.True(gap >= TimeSpan.FromMilliseconds(100), $"A gap was {gap}."));
    }

    // From the very first: the speakers are always awake (ADR-0017), so the first title doesn't hold for them.
    [Fact]
    public async Task RunReel_ManyTitles_NoGapIsShorterThanTheOneBefore()
    {
        var gaps = await GapsAsync(RenderBox());

        Assert.All(gaps.Zip(gaps.Skip(1)), pair => Assert.True(pair.Second >= pair.First, $"{pair.Second} came after {pair.First}."));
    }

    // Build Plan 4.3: it slows down before it lands.
    [Fact]
    public async Task RunReel_LastTitles_SlowDownBeforeItLands()
    {
        var gaps = await GapsAsync(RenderBox());

        Assert.All(gaps[^4..^1].Zip(gaps[^3..]), pair => Assert.True(pair.Second > pair.First, $"{pair.Second} came after {pair.First}."));
    }

    [Fact]
    public async Task RunReel_ManyTitles_LandsInThreeToFiveSeconds()
    {
        var gaps = await GapsAsync(RenderBox());

        Assert.InRange(gaps.Sum(gap => gap.TotalSeconds), 3, 5);
    }

    // DATA-3: whatever isn't known is left out, and with nothing known there's no line of facts at all. A movie with no
    // poster keeps the poster's place, so nothing moves (UI-2).
    [Theory]
    [InlineData(true, 91, "R", "Rated R · 91 minutes")]
    [InlineData(false, 91, "R", "Rated R · 91 minutes")]
    [InlineData(true, null, "R", "Rated R")]
    [InlineData(true, 91, null, "91 minutes")]
    [InlineData(true, null, null, null)]
    public async Task RunReel_Lands_ShowsThePosterTheTitleAndTheFactsItKnows(bool hasPoster, int? minutes, string? rating, string? facts)
    {
        var cut = RenderBox();
        var pick = Halloween with { RuntimeMinutes = minutes, Rating = rating, Poster = hasPoster ? Halloween.Poster : null };

        var reel = StartReel(cut, Landed(pick, Reel));
        await RunToTickAsync(cut, Reel.Length);

        Assert.True(reel.IsCompletedSuccessfully);
        Assert.Equal(facts is null ? ["Halloween (1978)"] : ["Halloween (1978)", facts], Lines(cut));
        Assert.Equal(hasPoster ? ["data:image/jpeg;base64,/9j/4A=="] : [], cut.FindAll("img").Select(poster => poster.GetAttribute("src")));
        Assert.Equal(hasPoster ? 0 : 1, cut.FindAll(".cant-decide-no-poster").Count);
    }

    // Until it lands, nothing on the page gives the pick away, hidden or not.
    [Fact]
    public async Task RunReel_OneGapBeforeItLands_ShowsNothingOfThePicks()
    {
        var cut = RenderBox();

        var reel = StartReel(cut, Landed(Halloween, Reel));
        await RunToTickAsync(cut, Reel.Length - 1);

        Assert.False(reel.IsCompleted);
        Assert.Equal(["Movie 21 (2001)"], Lines(cut));
        Assert.Single(cut.FindAll(".cant-decide-no-poster"));
        Assert.DoesNotContain("data:image", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("91 minutes", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Rated R", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Halloween (1978)", cut.Markup, StringComparison.Ordinal);
    }

    // The clock never moves here, so a reel that waited for anything wouldn't be done.
    [Fact]
    public void RunReel_OneTitle_LandsAtOnceWithOneTick()
    {
        var cut = RenderBox();

        var reel = StartReel(cut, Landed(Halloween, [new("Halloween", 1978)]));

        Assert.True(reel.IsCompletedSuccessfully);
        AssertShowsHalloween(cut);
        Assert.Equal([Sound.Tick], _sounds.Played);
    }

    // The reel can start on the last spin's movie, and always does when it's one of just two that fit. The title stays,
    // so only the poster and the facts going at once show the clerk that it started.
    [Fact]
    public void RunReel_StartsOnTheMovieShowing_ClearsItsPosterAndFactsAtOnce()
    {
        var cut = RenderBox();
        Land(cut);
        var firstTicks = _sounds.Played.Count;

        _ = StartReel(cut, Landed(Halloween with { MovieId = 2, Title = "Casper", Year = 1995 }, [new("Halloween", 1978), new("Casper", 1995)]));

        Assert.Equal(["Halloween (1978)"], Lines(cut));
        Assert.Empty(cut.FindAll("img"));
        Assert.Equal(firstTicks + 1, _sounds.Played.Count);
    }

    // UI-10: a title from TMDB renders as text, as it goes by and once it lands.
    [Fact]
    public async Task RunReel_TitlesWithMarkup_ShowThemAsTyped()
    {
        const string Typed = "<i>Halloween</i> & <b>Friends</b>";
        var cut = RenderBox();
        var shown = RecordTitles(cut);

        var reel = StartReel(cut, Landed(Halloween with { Title = Typed }, [new(Typed, 2018), new(Typed, 1978)]));
        await RunToTickAsync(cut, 2);

        Assert.True(reel.IsCompletedSuccessfully);
        Assert.Equal([$"{Typed} (2018)", $"{Typed} (1978)"], shown);
        Assert.Empty(cut.FindAll("i, b"));
    }

    // WhileBusyAsync turns the cancellation into no answer, so it has to go up to the screen.
    [Fact]
    public async Task RunReel_CancelledInTheMiddle_StopsAndPutsThePanelBack()
    {
        var cut = RenderBox();
        var reel = StartReel(cut, Landed(Halloween, Reel));
        await RunToTickAsync(cut, 5);

        await cut.InvokeAsync(_cancel.Cancel);

        await AdvanceAsync(cut, TimeSpan.Zero);
        Assert.True(reel.IsCanceled);
        AssertAsItBegan(cut);
        await AdvanceAsync(cut, LongerThanAnyReel);
        Assert.Equal(5, _sounds.Played.Count);
        AssertAsItBegan(cut);
    }

    // The gap's timer runs on a thread of its own, so it can be up while the renderer is busy with Esc. The next title
    // then waits its turn behind the cancel, and the gap's own wait has nothing left to cancel.
    [Fact]
    public async Task RunReel_CancelledJustAsAGapIsUp_ShowsNoOtherTitle()
    {
        var cut = RenderBox();
        var reel = StartReel(cut, Landed(Halloween, Reel));
        var shown = RecordTitles(cut);

        await cut.InvokeAsync(() =>
        {
            var timer = new Thread(() => _time.Advance(LongerThanAnyReel));
            timer.Start();
            timer.Join();
            _cancel.Cancel();
        });

        await AdvanceAsync(cut, TimeSpan.Zero);
        Assert.True(reel.IsCanceled);
        Assert.Equal([BeforeASpin], shown);
        Assert.Equal([Sound.Tick], _sounds.Played);
    }

    // Core can still answer a spin that was cancelled once its movies were read. On a second spin, the first one's movie
    // goes all the same.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunReel_CancelledBeforeItStarts_ShowsNoTitleAndPlaysNoTick(bool afterALanding)
    {
        var cut = RenderBox();
        if (afterALanding)
        {
            Land(cut);
        }

        var ticksBefore = _sounds.Played.Count;
        var shown = RecordTitles(cut);
        await _cancel.CancelAsync();

        var reel = StartReel(cut, Landed(Halloween, Reel));

        Assert.True(reel.IsCanceled);
        AssertAsItBegan(cut);
        Assert.All(shown, title => Assert.Equal(BeforeASpin, title));
        Assert.Equal(ticksBefore, _sounds.Played.Count);
    }

    // NET-12: the screen reads the status first, so a spin that didn't land gets here only through a bug.
    [Fact]
    public async Task RunReel_SpinThatDidntLand_IsRefused()
    {
        var cut = RenderBox();

        await Assert.ThrowsAsync<ArgumentException>(() => StartReel(cut, new SpinResult(SpinStatus.NothingFits, null, [])));
    }

    // Esc is the screen's to answer, so the box tells it from anywhere in it, a reel running or not, and the screen's
    // own Esc never hears it as well.
    [Theory]
    [InlineData(GenreList, false)]
    [InlineData(MinutesBox, false)]
    [InlineData(RatingList, false)]
    [InlineData(ShelfList, false)]
    [InlineData(SpinButton, false)]
    [InlineData(MinutesBox, true)]
    [InlineData(SpinButton, true)]
    public async Task KeyDownEscape_InTheScreen_TellsItOnceAndGoesNoFurther(string where, bool spinning)
    {
        var keysAtTheScreen = new List<string>();
        var screen = Render<ScreenAround>(parameters => parameters
            .Add(p => p.OnKeyDown, EventCallback.Factory.Create<KeyboardEventArgs>(this, e => keysAtTheScreen.Add(e.Key)))
            .AddChildContent<CantDecide>(box => box
                .Add(p => p.Genres, [])
                .Add(p => p.Shelves, [])
                .Add(p => p.OnEscape, EventCallback.Factory.Create(this, () => _escapes++))));
        if (spinning)
        {
            _ = StartReel(screen.FindComponent<CantDecide>(), Landed(Halloween, Reel));
        }

        await screen.Find(where).KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });

        Assert.Equal(1, _escapes);
        Assert.Empty(keysAtTheScreen);
    }

    // What Esc clears is the screen's to say, so the box clears nothing by itself.
    [Fact]
    public async Task KeyDownEscape_AfterALanding_LeavesTheMovieAndTheLimits()
    {
        var cut = RenderBox();
        await SetLimitsAsync(cut, "Horror", "100", "R", DadsPicks);
        Land(cut);

        await cut.Find(MinutesBox).KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });

        AssertShowsHalloween(cut);
        Assert.Equal(["Horror", "100", "R", "2"], LimitsShown(cut));
    }

    [Fact]
    public async Task KeyDown_AnyOtherKey_TellsTheScreenNothing()
    {
        var cut = RenderBox();

        await cut.Find(MinutesBox).KeyDownAsync(new KeyboardEventArgs { Key = "9" });

        Assert.Equal(0, _escapes);
        Assert.Empty(_spins);
    }

    // While the screen shows a member's watch log in its place, the box is out of sight but still in the page, so it's as
    // it was once it's shown again: the four limits, and the movie it landed on.
    [Fact]
    public async Task Render_HiddenThenShownAgain_KeepsTheLimitsAndTheMovie()
    {
        var cut = RenderBox();
        Assert.False(cut.Find(".cant-decide").HasAttribute("hidden")); // in sight unless the screen says otherwise
        await SetLimitsAsync(cut, "Horror", "100", "R", DadsPicks);
        Land(cut);

        cut.Render(parameters => parameters.Add(p => p.Hidden, true));

        Assert.True(cut.Find(".cant-decide").HasAttribute("hidden"));
        cut.Render(parameters => parameters.Add(p => p.Hidden, false));
        Assert.False(cut.Find(".cant-decide").HasAttribute("hidden"));
        AssertShowsHalloween(cut);
        Assert.Equal(["Horror", "100", "R", "2"], LimitsShown(cut));
    }

    // For a spin that doesn't land, so no movie sits beside a line that says nothing fits. The clerk changes a limit
    // and spins again, so the four stay.
    [Fact]
    public async Task ClearMovie_AfterALanding_PutsThePanelBackAndKeepsTheLimits()
    {
        var cut = RenderBox();
        await SetLimitsAsync(cut, "Horror", "100", "R", DadsPicks);
        Land(cut);

        await cut.InvokeAsync(cut.Instance.ClearMovie);

        AssertAsItBegan(cut);
        Assert.Equal(["Horror", "100", "R", "2"], LimitsShown(cut));
    }

    // For Esc, which starts over.
    [Fact]
    public async Task Clear_AfterALanding_PutsThePanelAndTheLimitsBack()
    {
        var cut = RenderBox();
        await SetLimitsAsync(cut, "Horror", "100", "R", DadsPicks);
        Land(cut);

        await cut.InvokeAsync(cut.Instance.Clear);

        AssertAsItBegan(cut);
        Assert.Equal(["", "", "", ""], LimitsShown(cut));
        await cut.Find(SpinButton).ClickAsync(new MouseEventArgs());
        Assert.Equal([new("", "", "", null)], _spins);
    }

    // UI-3: a slip in the minutes puts the cursor there. The box never takes the focus by itself, so this is the one
    // time anything has.
    [Fact]
    public async Task FocusMinutes_AfterASlip_PutsTheCursorInTheMinutesBox()
    {
        var cut = RenderBox();
        var minutes = cut.Find(MinutesBox).GetAttribute("blazor:elementreference"); // bUnit writes it on the first render only

        await cut.InvokeAsync(cut.Instance.FocusMinutesAsync);

        var focused = Assert.IsType<ElementReference>(JSInterop.VerifyFocusAsyncInvoke().Arguments[0]);
        Assert.Equal(minutes, focused.Id);
    }

    private IRenderedComponent<CantDecide> RenderBox() => RenderBox(["Horror", "Comedy"], [HalloweenShelf, DadsPicks, MomsPicks]);

    private IRenderedComponent<CantDecide> RenderBox(IReadOnlyList<string> genres, IReadOnlyList<ShelfRow> shelves) =>
        Render<CantDecide>(parameters => parameters
            .Add(p => p.Genres, genres)
            .Add(p => p.Shelves, shelves)
            .Add(p => p.OnSpin, EventCallback.Factory.Create<CantDecide.Limits>(this, _spins.Add))
            .Add(p => p.OnEscape, EventCallback.Factory.Create(this, () => _escapes++)));

    private static SpinResult Landed(SpinPick pick, IReadOnlyList<ReelTitle> reel) => new(SpinStatus.Landed, pick, reel);

    // Starts a reel as the screen does, on the renderer's thread. The first title is showing once this returns. The task
    // is the reel's own, done as soon as the reel is, where InvokeAsync's finishes a moment later on another thread.
    private Task StartReel(IRenderedComponent<CantDecide> cut, SpinResult landed)
    {
        Task? reel = null;
        _ = cut.InvokeAsync(() => { reel = cut.Instance.RunReelAsync(landed, _cancel.Token); });
        Assert.NotNull(reel);
        return reel;
    }

    // A spin that has landed on Halloween, for a test of what comes after one.
    private void Land(IRenderedComponent<CantDecide> cut)
    {
        var reel = StartReel(cut, Landed(Halloween, [new("Halloween", 1978)]));
        Assert.True(reel.IsCompletedSuccessfully);
        AssertShowsHalloween(cut);
    }

    // Moves the clock on, a millisecond at a time, until this many ticks have played in all.
    private async Task RunToTickAsync(IRenderedComponent<CantDecide> cut, int ticks)
    {
        var from = _time.GetUtcNow();
        while (_sounds.Played.Count < ticks)
        {
            Assert.True(_time.GetUtcNow() - from < LongerThanAnyReel, $"Tick {ticks} never came.");
            await AdvanceAsync(cut, OneMillisecond);
        }
    }

    // The end of a gap is posted to the renderer, so this waits for its turn. By then the next title is showing, and the
    // reel is waiting for the clock again.
    private async Task AdvanceAsync(IRenderedComponent<CantDecide> cut, TimeSpan by)
    {
        _time.Advance(by);
        await cut.InvokeAsync(() => { });
    }

    // How long each title of a whole reel held before the next one's tick, in order.
    private async Task<List<TimeSpan>> GapsAsync(IRenderedComponent<CantDecide> cut)
    {
        var gaps = new List<TimeSpan>();
        _ = StartReel(cut, Landed(Halloween, Reel));
        for (var ticks = 2; ticks <= Reel.Length; ticks++)
        {
            var from = _time.GetUtcNow();
            await RunToTickAsync(cut, ticks);
            gaps.Add(_time.GetUtcNow() - from);
        }

        return gaps;
    }

    // Every title the page shows from here on, however briefly.
    private static List<string> RecordTitles(IRenderedComponent<CantDecide> cut)
    {
        var titles = new List<string>();
        cut.OnMarkupUpdated += (_, _) => titles.Add(Title(cut));
        return titles;
    }

    private static async Task SetLimitsAsync(IRenderedComponent<CantDecide> cut, string genre, string minutes, string rating, ShelfRow shelf)
    {
        await cut.Find(GenreList).ChangeAsync(genre);
        await cut.Find(MinutesBox).InputAsync(minutes);
        await cut.Find(RatingList).ChangeAsync(rating);
        await PickShelfAsync(cut, shelf);
    }

    // Picks a shelf from the Shelf list, or Any for null.
    private static Task PickShelfAsync(IRenderedComponent<CantDecide> cut, ShelfRow? shelf) =>
        cut.Find(ShelfList).ChangeAsync(shelf is null ? "" : $"{shelf.Id}");

    // Each choice in a list: the value it holds, and the words it shows.
    private static IEnumerable<(string?, string)> Choices(IRenderedComponent<CantDecide> cut, string list) =>
        cut.FindAll($"{list} option").Select(option => (option.GetAttribute("value"), option.TextContent));

    // The four limits as the page has them, in order, each blank for nothing typed or picked.
    private static IEnumerable<string> LimitsShown(IRenderedComponent<CantDecide> cut) =>
        cut.FindAll("select, input").Select(limit => limit.GetAttribute("value") ?? "");

    private static string Title(IRenderedComponent<CantDecide> cut) => cut.Find(".cant-decide-title").TextContent;

    // Everything the panel says: the title, then the line of facts if it has one.
    private static IEnumerable<string> Lines(IRenderedComponent<CantDecide> cut) =>
        cut.FindAll(".cant-decide-panel p").Select(line => line.TextContent);

    private static void AssertAsItBegan(IRenderedComponent<CantDecide> cut)
    {
        Assert.Equal([BeforeASpin], Lines(cut));
        Assert.Empty(cut.FindAll("img"));
    }

    private static void AssertShowsHalloween(IRenderedComponent<CantDecide> cut)
    {
        Assert.Equal(["Halloween (1978)", "Rated R · 91 minutes"], Lines(cut));
        Assert.Single(cut.FindAll("img"));
    }
}
