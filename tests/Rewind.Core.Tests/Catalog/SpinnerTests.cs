using Rewind.Core.Catalog;

namespace Rewind.Core.Tests.Catalog;

public sealed class SpinnerTests
{
    private const int Seed = 42; // TEST-4: the seed fixes every shuffle, so nothing here passes by luck
    private const int Spins = 1_000;
    private const int Leeway = 50; // out of Spins: enough to tell an even share from a skewed one

    // Every movie that fits has the same chance, so each of four wins about a quarter of the spins.
    [Fact]
    public void Spin_ThousandSpins_LandOnEachMovieEvenly()
    {
        var random = new Random(Seed);
        var movies = Movies(4);

        var picks = Enumerable.Range(0, Spins).Select(_ => Spinner.Spin(movies, lastPickId: null, random).PickId).ToList();

        Assert.All(movies, movie => Assert.InRange(picks.Count(pick => pick == movie), 250 - Leeway, 250 + Leeway));
    }

    [Fact]
    public void Spin_ThousandSpinsEachToldTheLastPick_NeverLandOnOneMovieTwiceRunning()
    {
        var picks = SpinInARow(4).ConvertAll(spin => spin.PickId);

        Assert.DoesNotContain(picks.Zip(picks.Skip(1)), pair => pair.First == pair.Second);
    }

    // Leaving out the last pick favors no movie over the night.
    [Fact]
    public void Spin_ThousandSpinsEachToldTheLastPick_LandOnEachMovieEvenly()
    {
        var picks = SpinInARow(4).ConvertAll(spin => spin.PickId);

        Assert.All(Movies(4), movie => Assert.InRange(picks.Count(pick => pick == movie), 250 - Leeway, 250 + Leeway));
    }

    // Nor does it favor one on the next spin, such as the last pick's neighbor in the catalog: each of the other three
    // wins about a third.
    [Fact]
    public void Spin_AfterALastPick_LandsOnTheOthersEvenly()
    {
        var random = new Random(Seed);

        var picks = Enumerable.Range(0, Spins).Select(_ => Spinner.Spin([1, 2, 3, 4], lastPickId: 1, random).PickId).ToList();

        Assert.DoesNotContain(1, picks);
        Assert.All([2, 3, 4], movie => Assert.InRange(picks.Count(pick => pick == movie), 333 - Leeway, 333 + Leeway));
    }

    // Such as a movie checked out since the last spin landed on it.
    [Fact]
    public void Spin_LastPickThatIsntAmongThem_SpinsAsWithNone()
    {
        var withNone = Spinner.Spin([1, 2, 3, 4], lastPickId: null, new Random(Seed));

        var spin = Spinner.Spin([1, 2, 3, 4], lastPickId: 5, new Random(Seed));

        Assert.Equal(withNone.PickId, spin.PickId);
        Assert.Equal(withNone.ReelIds, spin.ReelIds);
    }

    // 22 spelled out, since the screen's clock is made for that many.
    [Theory]
    [InlineData(2)]
    [InlineData(21)]
    [InlineData(22)]
    [InlineData(23)]
    [InlineData(300)]
    public void Spin_TwoMoviesOrMore_ShowsTwentyTwo(int movies)
    {
        var (_, reel) = Spinner.Spin(Movies(movies), lastPickId: null, new Random(Seed));

        Assert.Equal(22, reel.Count);
    }

    // There's nothing else to show, and nothing else to land on, whether or not the last spin landed on it.
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public void Spin_OneMovie_LandsOnItAndShowsItOnce(int? lastPickId)
    {
        var (pick, reel) = Spinner.Spin([1], lastPickId, new Random(Seed));

        Assert.Equal(1, pick);
        Assert.Equal([1], reel);
    }

    // Each spin told the last pick, so it lands on the first of the shuffle some of the time and on the second the rest.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(22)]
    [InlineData(300)]
    public void Spin_TwoMoviesOrMore_EndsTheReelOnThePick(int movies)
    {
        var spins = SpinInARow(movies);

        Assert.All(spins, spin => Assert.Equal(spin.PickId, spin.ReelIds[^1]));
    }

    // The reel goes round them again and again, so with two they take turns.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(21)]
    public void Spin_FewerMoviesThanTheReelHolds_NeverShowsOneTwiceInARow(int movies)
    {
        var spins = SpinInARow(movies);

        Assert.All(spins, spin => Assert.DoesNotContain(spin.ReelIds.Zip(spin.ReelIds.Skip(1)), pair => pair.First == pair.Second));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(21)]
    public void Spin_FewerMoviesThanTheReelHolds_ShowsThemAll(int movies)
    {
        var spins = SpinInARow(movies);

        Assert.All(spins, spin => Assert.Equal(Movies(movies), spin.ReelIds.Distinct().Order()));
    }

    [Theory]
    [InlineData(22)]
    [InlineData(23)]
    [InlineData(300)]
    public void Spin_AsManyMoviesAsTheReelHoldsOrMore_ShowsNoneTwice(int movies)
    {
        var spins = SpinInARow(movies);

        Assert.All(spins, spin => Assert.Equal(22, spin.ReelIds.Distinct().Count()));
    }

    // A shuffle works in place, so it's done on a copy.
    [Fact]
    public void Spin_ListOfMovies_LeavesItInOrder()
    {
        var movies = Movies(22);

        Spinner.Spin(movies, lastPickId: null, new Random(Seed));

        Assert.Equal(Movies(22), movies);
    }

    // NET-12: a spin with nothing to land on says so before it gets here, so only a bug can, and a bug should be loud.
    [Fact]
    public void Spin_NoMovies_IsRefused()
    {
        Action spin = () => Spinner.Spin([], lastPickId: null, new Random(Seed));

        var refusal = Assert.Throws<ArgumentException>(spin);
        Assert.Equal("movieIds", refusal.ParamName);
    }

    [Fact]
    public void Spin_NullMovies_IsRefused()
    {
        // NET-1: null on purpose, past the compiler's check, since this tests what Spin does with one.
        Action spin = () => Spinner.Spin(null!, lastPickId: null, new Random(Seed));

        var refusal = Assert.Throws<ArgumentNullException>(spin);
        Assert.Equal("movieIds", refusal.ParamName);
    }

    [Fact]
    public void Spin_NullRandom_IsRefused()
    {
        // NET-1: null on purpose, past the compiler's check, since this tests what Spin does with one.
        Action spin = () => Spinner.Spin([1, 2], lastPickId: null, null!);

        var refusal = Assert.Throws<ArgumentNullException>(spin);
        Assert.Equal("random", refusal.ParamName);
    }

    // The Ids of that many movies that fit, in order.
    private static int[] Movies(int count) => [.. Enumerable.Range(1, count)];

    // Spin after spin over that many movies, each told where the last one landed.
    private static List<(int PickId, IReadOnlyList<int> ReelIds)> SpinInARow(int movies)
    {
        var random = new Random(Seed);
        var fits = Movies(movies);
        var spins = new List<(int PickId, IReadOnlyList<int> ReelIds)>(Spins);
        int? last = null;
        for (var i = 0; i < Spins; i++)
        {
            var spin = Spinner.Spin(fits, last, random);
            spins.Add(spin);
            last = spin.PickId;
        }

        return spins;
    }
}
