using System.Globalization;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Rewind.Core.Returns;
using Rewind.UI.Screens;

namespace Rewind.UI.Tests.Screens;

// The list asks Core nothing and shows no dialog, so these tests give it no services: one it asked for would fail the
// render.
public sealed class MemberWatchLogTests : BunitContext
{
    private const string List = ".member-watch-log";

    private static readonly MemberViewing Halloween = new(new(2026, 10, 23), "Halloween", 1978, 5);
    private static readonly MemberViewing Casper = new(new(2026, 10, 16), "Casper", 1995, 4);

    private int _escapes;

    // The order is Core's to say. Neither the nights, the titles, the years nor the stars are in order by themselves
    // here, so a list that sorted them would show it. The last one looks just like the first: they watched it twice that
    // night, and each time has its row. A year that isn't known is left out, and someone who gave no stars is there all
    // the same (DATA-3).
    [Fact]
    public void Render_Viewings_ListsEachInTheOrderGivenUnderItsHeadings()
    {
        var cut = RenderList(
            new(new(2026, 10, 30), "Halloween", 1978, 1),
            new(new(2027, 1, 3), "Camping Trip", Year: null, 5),
            new(new(2026, 10, 30), "Hook", 1991, Stars: null),
            new(new(2025, 12, 25), "Casper", 1995, 2),
            new(new(2026, 10, 30), "Halloween", 1978, 1));

        Assert.Equal(["Night", "Movie", "Stars"], cut.FindAll("thead th").Select(heading => heading.TextContent));
        Assert.Equal(
            [
                ["October 30, 2026", "Halloween (1978)", "1 star"],
                ["January 3, 2027", "Camping Trip", "5 stars"],
                ["October 30, 2026", "Hook (1991)", "Didn't say"],
                ["December 25, 2025", "Casper (1995)", "2 stars"],
                ["October 30, 2026", "Halloween (1978)", "1 star"],
            ],
            Rows(cut));
    }

    // The night reads the same whatever language the PC is set to: France writes octobre.
    [Fact]
    public void Render_PcSetToFrench_StillWritesTheNightInEnglish()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        try
        {
            var cut = RenderList(Halloween);

            Assert.Equal([["October 23, 2026", "Halloween (1978)", "5 stars"]], Rows(cut));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    // UI-10: a title from TMDB, or typed by hand, renders as text, so markup in it shows as typed and draws nothing.
    [Fact]
    public void Render_TitleWithMarkup_ShowsItAsTyped()
    {
        const string Typed = "<i>Halloween</i> & <b>Friends</b>";

        var cut = RenderList(Halloween with { Title = Typed });

        Assert.Equal($"{Typed} (1978)", Rows(cut)[0][1]);
        Assert.Empty(cut.FindAll("i, b"));
    }

    // It's only for reading, as a movie's watch log is: Tab stops at the list and not at a row, so the arrow keys scroll
    // it. A row that could be picked would have a stop of its own, a highlight, and keyboard.js moving between it and the
    // next, which it does in an interactive table.
    [Fact]
    public void Render_Viewings_TabStopsAtTheListAloneAndNoRowIsPicked()
    {
        var cut = RenderList(Halloween, Casper);

        var stop = Assert.Single(cut.FindAll("[tabindex], a, button, input, select"));

        Assert.True(stop.Matches(List));
        Assert.Equal("0", stop.GetAttribute("tabindex"));
        Assert.Empty(cut.FindAll(".interactive, .highlighted, [aria-selected]"));
    }

    // UI-3: the cursor is in the list as it opens, so the keys that scroll it work at once. It goes there once: the screen
    // redraws as the clerk types in its search, and a redraw never pulls the cursor back from the box they're typing in.
    [Fact]
    public void Render_Opens_FocusesTheListOnce()
    {
        var cut = RenderList(Halloween, Casper);
        var list = cut.Find(List).GetAttribute("blazor:elementreference"); // bUnit writes it on the first render only

        cut.Render();

        var focused = Assert.IsType<ElementReference>(JSInterop.VerifyFocusAsyncInvoke().Arguments[0]);
        Assert.Equal(list, focused.Id);
    }

    // UI-3: Esc stops at the list and tells the screen, which closes it, so the screen's own Esc never hears it.
    [Fact]
    public async Task KeyDownEscape_InTheScreen_TellsItOnceAndGoesNoFurther()
    {
        var keysAtTheScreen = new List<string>();
        var screen = Render<ScreenAround>(parameters => parameters
            .Add(p => p.OnKeyDown, EventCallback.Factory.Create<KeyboardEventArgs>(this, e => keysAtTheScreen.Add(e.Key)))
            .AddChildContent<MemberWatchLog>(list => list
                .Add(p => p.Viewings, [Halloween])
                .Add(p => p.OnEscape, EventCallback.Factory.Create(this, () => _escapes++))));

        await screen.Find(List).KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });

        Assert.Equal(1, _escapes);
        Assert.Empty(keysAtTheScreen);
    }

    // Enter in the list does nothing, and the keys that scroll it are the browser's to answer.
    [Theory]
    [InlineData("Enter")]
    [InlineData("ArrowDown")]
    [InlineData("PageDown")]
    public async Task KeyDown_AnyOtherKey_DoesNothing(string key)
    {
        var cut = RenderList(Halloween, Casper);
        var before = Rows(cut);

        await cut.Find(List).KeyDownAsync(new KeyboardEventArgs { Key = key });

        Assert.Equal(0, _escapes);
        Assert.Equal(before, Rows(cut));
        Assert.Empty(cut.FindAll(".highlighted"));
    }

    private IRenderedComponent<MemberWatchLog> RenderList(params MemberViewing[] viewings) =>
        Render<MemberWatchLog>(parameters => parameters
            .Add(p => p.Viewings, viewings)
            .Add(p => p.OnEscape, EventCallback.Factory.Create(this, () => _escapes++)));

    // Each row's cells: the night, the movie and their stars.
    private static List<List<string>> Rows(IRenderedComponent<MemberWatchLog> cut) =>
        [.. cut.FindAll($"{List} tbody tr").Select(row => row.Children.Select(cell => cell.TextContent).ToList())];
}
