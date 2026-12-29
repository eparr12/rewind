using System.Globalization;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Rewind.Core.Returns;
using Rewind.UI.Screens;

namespace Rewind.UI.Tests.Screens;

// The box asks Core nothing and shows no dialog, so these tests give it no services: one it asked for would fail the
// render.
public sealed class MovieWatchLogTests : BunitContext
{
    private const string List = ".movie-watch-log-list";

    private static readonly DateOnly MovieNight = new(2026, 10, 23);

    private int _escapes;

    // Build Plan 4.4's Done when: a movie rated 5, 5 and skipped shows an average of 5.0, and the one who skipped is in
    // the list all the same.
    [Fact]
    public void Render_DoneWhen_ShowsAnAverageOfFiveAndAllThreeViewings()
    {
        var cut = RenderBox(new(MovieNight, "Dad", 5), new(MovieNight, "Mom", 5), new(MovieNight, "Sam", Stars: null));

        Assert.Equal("The family gives it 5.0 stars, from 2 ratings.", Line(cut));
        Assert.Equal(
            [["October 23, 2026", "Dad", "5 stars"], ["October 23, 2026", "Mom", "5 stars"], ["October 23, 2026", "Sam", "Didn't say"]],
            Rows(cut));
    }

    // The average always has one decimal place, so it never reads as one person's stars. A half goes up, as people round:
    // 4, 5, 5 and 3 average 4.25.
    [Theory]
    [InlineData("The family gives it 3.0 stars, from 1 rating.", 3)]
    [InlineData("The family gives it 1.0 stars, from 1 rating.", 1)]
    [InlineData("The family gives it 4.5 stars, from 2 ratings.", 4, 5)]
    [InlineData("The family gives it 4.7 stars, from 3 ratings.", 5, 5, 4)]
    [InlineData("The family gives it 4.3 stars, from 4 ratings.", 4, 5, 5, 3)]
    public void Render_SomeStars_SaysTheirAverageAndHowManyRatings(string line, params int[] stars)
    {
        var cut = RenderBox([.. stars.Select(given => new MovieViewing(MovieNight, "Dad", given))]);

        Assert.Equal(line, Line(cut));
    }

    // DATA-3: with no stars to average, the line says so and shows no 0, and whoever watched is in the list.
    [Fact]
    public void Render_ViewingsWithNoStars_SaysNobodyHasGivenAnyAndListsThem()
    {
        var cut = RenderBox(new(MovieNight, "Dad", Stars: null), new(MovieNight, "Mom", Stars: null));

        Assert.Equal("Nobody has given it stars yet.", Line(cut));
        Assert.Equal([["October 23, 2026", "Dad", "Didn't say"], ["October 23, 2026", "Mom", "Didn't say"]], Rows(cut));
    }

    // UI-6: nobody has watched it, so the box says so in words, with no empty list for Tab to stop at.
    [Fact]
    public void Render_NoViewings_SaysSoWithNoList()
    {
        var cut = RenderBox();

        Assert.Equal("Nobody is in its watch log yet.", Line(cut));
        Assert.Empty(cut.FindAll("table, .sunken-panel, [tabindex]"));
    }

    // The order is Core's to say. Neither the nights, the names nor the stars are in order by themselves here, so a box
    // that sorted them would show it. The last one looks just like the third: Dad watched it twice that night, and each
    // time has its row.
    [Fact]
    public void Render_Viewings_ListsEachInTheOrderGivenUnderItsHeadings()
    {
        var cut = RenderBox(
            new(new(2026, 10, 30), "Mom", 1),
            new(new(2027, 1, 3), "Ava", Stars: null),
            new(new(2026, 10, 30), "Dad", 5),
            new(new(2025, 12, 25), "Sam", 2),
            new(new(2026, 10, 30), "Dad", 5));

        Assert.Equal("Watch log", cut.Find("fieldset.movie-watch-log > legend").TextContent);
        Assert.Equal(["Night", "Who", "Stars"], cut.FindAll("thead th").Select(heading => heading.TextContent));
        Assert.Equal(
            [
                ["October 30, 2026", "Mom", "1 star"],
                ["January 3, 2027", "Ava", "Didn't say"],
                ["October 30, 2026", "Dad", "5 stars"],
                ["December 25, 2025", "Sam", "2 stars"],
                ["October 30, 2026", "Dad", "5 stars"],
            ],
            Rows(cut));
    }

    // The night and the average read the same whatever language the PC is set to: France writes 4,5 and octobre.
    [Fact]
    public void Render_PcSetToFrench_StillWritesTheNightAndTheAverageInEnglish()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        try
        {
            var cut = RenderBox(new(MovieNight, "Dad", 5), new(MovieNight, "Mom", 4));

            Assert.Equal("The family gives it 4.5 stars, from 2 ratings.", Line(cut));
            Assert.Equal(["October 23, 2026", "Dad", "5 stars"], Rows(cut)[0]);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    // UI-10: a name typed on F5 renders as text, so markup in it shows as typed and draws nothing.
    [Fact]
    public void Render_NameWithMarkup_ShowsItAsTyped()
    {
        const string Typed = "<i>Dad</i> & <b>Friends</b>";

        var cut = RenderBox(new MovieViewing(MovieNight, Typed, 5));

        Assert.Equal(Typed, Rows(cut)[0][1]);
        Assert.Empty(cut.FindAll("i, b"));
    }

    // It's only for reading: Tab stops at the list and not at a row, so the arrow keys scroll it. A row that could be
    // picked would have a stop of its own, a highlight, and keyboard.js moving between it and the next, which it does in
    // an interactive table.
    [Fact]
    public void Render_Viewings_TabStopsAtTheListAloneAndNoRowIsPicked()
    {
        var cut = RenderBox(new(MovieNight, "Dad", 5), new(MovieNight, "Mom", 4));

        var stop = Assert.Single(cut.FindAll("[tabindex], a, button, input, select"));

        Assert.True(stop.Matches(List));
        Assert.Equal("0", stop.GetAttribute("tabindex"));
        Assert.Empty(cut.FindAll(".interactive, .highlighted, [aria-selected]"));
    }

    // UI-3: Esc stops at the box and tells the screen, which closes it, so the screen's own Esc never hears it.
    [Fact]
    public async Task KeyDownEscape_InTheScreen_TellsItOnceAndGoesNoFurther()
    {
        var keysAtTheScreen = new List<string>();
        var screen = Render<ScreenAround>(parameters => parameters
            .Add(p => p.OnKeyDown, EventCallback.Factory.Create<KeyboardEventArgs>(this, e => keysAtTheScreen.Add(e.Key)))
            .AddChildContent<MovieWatchLog>(box => box
                .Add(p => p.History, new MovieHistory([new(MovieNight, "Dad", 5)]))
                .Add(p => p.OnEscape, EventCallback.Factory.Create(this, () => _escapes++))));

        await screen.Find(List).KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });

        Assert.Equal(1, _escapes);
        Assert.Empty(keysAtTheScreen);
    }

    // Enter in the list does nothing, and the keys that scroll it are the browser's to answer.
    [Theory]
    [InlineData("Enter")]
    [InlineData(" ")]
    [InlineData("ArrowDown")]
    public async Task KeyDown_AnyOtherKey_DoesNothing(string key)
    {
        var cut = RenderBox(new(MovieNight, "Dad", 5), new(MovieNight, "Mom", 4));
        var before = Rows(cut);

        await cut.Find(List).KeyDownAsync(new KeyboardEventArgs { Key = key });

        Assert.Equal(0, _escapes);
        Assert.Equal(before, Rows(cut));
        Assert.Empty(cut.FindAll(".highlighted"));
    }

    private IRenderedComponent<MovieWatchLog> RenderBox(params MovieViewing[] viewings) =>
        Render<MovieWatchLog>(parameters => parameters
            .Add(p => p.History, new MovieHistory(viewings))
            .Add(p => p.OnEscape, EventCallback.Factory.Create(this, () => _escapes++)));

    // The line at the top: the average, or why there's none.
    private static string Line(IRenderedComponent<MovieWatchLog> cut) => cut.Find("legend + p").TextContent;

    // Each row's cells: the night, who watched and their stars.
    private static List<List<string>> Rows(IRenderedComponent<MovieWatchLog> cut) =>
        [.. cut.FindAll($"{List} tbody tr").Select(row => row.Children.Select(cell => cell.TextContent).ToList())];
}
