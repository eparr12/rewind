namespace Rewind.Core.Catalog;

/// <summary>
/// The US ratings Rewind keeps for a movie, from TMDB or typed by hand. Anything else, such as
/// TMDB's NR ("No rating information") or a TV rating, is unknown, and so NULL (DATA-3). Movies'
/// CHECK on Rating is built from <see cref="All"/>, so the two are changed together, with a
/// migration (see <see cref="MovieConfiguration"/>).
/// </summary>
public static class UsRatings
{
    /// <summary>The ratings, mildest first: G, PG, PG-13, R and NC-17.</summary>
    public static IReadOnlyList<string> All { get; } = ["G", "PG", "PG-13", "R", "NC-17"];

    /// <summary>
    /// The rating some text names, in its usual form, such as PG for " pg ". Spaces around it and
    /// letter case don't matter. Null when the text is null or names none of <see cref="All"/>.
    /// </summary>
    public static string? Find(string? text)
    {
        var trimmed = text?.Trim();
        return All.FirstOrDefault(rating => string.Equals(rating, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Reads a rating the clerk typed or picked, as <see cref="Find"/> does, alike wherever it's asked for: a movie
    /// entered by hand, a search and a spin (GEN-8). Blank is null, for no rating typed or picked. False when the text
    /// is neither blank nor one of <see cref="All"/>.
    /// </summary>
    public static bool TryRead(string? text, out string? rating)
    {
        rating = Find(text);
        return rating is not null || string.IsNullOrWhiteSpace(text);
    }

    /// <summary>
    /// The ratings up to one, that one included, mildest first, such as G and PG for PG, for a spin that lets in
    /// nothing stronger. An unknown rating is none of them (DATA-3).
    /// </summary>
    /// <param name="highest">One of <see cref="All"/>, written as it is there, as <see cref="Find"/> gives it.</param>
    /// <exception cref="ArgumentException">The rating isn't one of <see cref="All"/>.</exception>
    public static IReadOnlyList<string> UpTo(string highest)
    {
        if (!All.Contains(highest))
        {
            // NET-12: what the clerk picked has been through TryRead, so only a bug gets here, and it should be loud,
            // not a school-night spin that lets in every rating.
            throw new ArgumentException($"\"{highest}\" isn't one of the US ratings Rewind keeps.", nameof(highest));
        }

        return [.. All.TakeWhile(rating => rating != highest), highest];
    }
}
