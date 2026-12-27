using Rewind.Core.Catalog;

namespace Rewind.Core.Tests.Catalog;

public sealed class UsRatingsTests
{
    // Trimmed, in any letter case, and given as Rewind keeps it. Blank is no rating, which is fine.
    [Theory]
    [InlineData("PG", "PG")]
    [InlineData(" pg-13 ", "PG-13")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    public void TryRead_RatingOrBlank_ReadsIt(string? text, string? expected)
    {
        var isRead = UsRatings.TryRead(text, out var rating);

        Assert.Equal((true, expected), (isRead, rating));
    }

    // DATA-3: NR is TMDB's "No rating information", which Rewind keeps as unknown.
    [Theory]
    [InlineData("NR")]
    [InlineData("PG13")]
    [InlineData("TV-14")]
    public void TryRead_NotARating_IsFalse(string text)
    {
        var isRead = UsRatings.TryRead(text, out var rating);

        Assert.Equal((false, null), (isRead, rating));
    }

    [Theory]
    [InlineData("G", new[] { "G" })]
    [InlineData("PG", new[] { "G", "PG" })]
    [InlineData("PG-13", new[] { "G", "PG", "PG-13" })]
    [InlineData("R", new[] { "G", "PG", "PG-13", "R" })]
    [InlineData("NC-17", new[] { "G", "PG", "PG-13", "R", "NC-17" })]
    public void UpTo_Rating_GivesItAndEachMilderOneMildestFirst(string highest, string[] expected)
    {
        var ratings = UsRatings.UpTo(highest);

        Assert.Equal(expected, ratings);
    }

    // NET-12: only a bug can hand over one of these, and a bug should be loud. Let through, it would let in every
    // rating there is.
    [Theory]
    [InlineData("NR")] // not a rating
    [InlineData("pg")] // not as All writes it
    [InlineData("")] // no rating
    public void UpTo_NotARating_IsRefused(string highest)
    {
        Action upTo = () => UsRatings.UpTo(highest);

        var refusal = Assert.Throws<ArgumentException>(upTo);
        Assert.Equal("highest", refusal.ParamName);
    }
}
