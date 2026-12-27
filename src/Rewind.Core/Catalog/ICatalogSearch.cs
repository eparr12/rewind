namespace Rewind.Core.Catalog;

/// <summary>
/// What F3 Ask the Clerk asks of Core to search the catalog, one call per thing the clerk does (ARCH-5): what the
/// screen's lists hold, as it opens, and each search. Both only read. The genres and the hits come only from the listed
/// movies: each one with at least one case that isn't retired, as the phone catalog lists them.
/// <see cref="CatalogSearch"/> does it, and the screen's tests use a fake (ADR-0003).
/// </summary>
public interface ICatalogSearch
{
    /// <summary>
    /// What the screen's Genre and Shelf lists hold: the listed movies' genres, and tonight's shelves. One call gives
    /// both, since opening the screen is one thing the clerk does (ARCH-5). The shelves come from
    /// <see cref="Shelves.IDisplayShelves.ListTonightsAsync"/>, which alone says what's on show tonight (ADR-0015).
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels the call, such as when the clerk leaves the screen before the answer is in, and the call then throws
    /// (NET-7).
    /// </param>
    Task<SearchChoices> ChoicesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Searches the listed movies for what the clerk typed and picked, as they typed and picked it. The text, the genre,
    /// the year, the rating and the shelf each narrow the search, alone or together, and nothing typed or picked lists
    /// the whole catalog. A filter never matches an unknown (DATA-3): a movie with no year isn't from 1978, one with no
    /// rating isn't rated R, and one with no genres has none of them. A year or a rating that isn't one comes back as
    /// that status (NET-12), and the database isn't asked.
    /// </summary>
    /// <remarks>
    /// The hits go by title, A to Z as the other lists sort, then by year, unknown first, then by Id, so the same search
    /// always reads the same. A movie in two cases is one hit. The answer holds the first
    /// <see cref="CatalogSearch.MaxHits"/>, and says when more matched. The text is matched by SQLite's LIKE, which
    /// ignores letter case for A to Z only and doesn't fold accents, so neither amelie nor AMÉLIE finds Amélie (#100).
    /// </remarks>
    /// <param name="text">
    /// What the clerk typed. It matches a movie whose title, director or cast member's name has it anywhere, such as
    /// curtis in Jamie Lee Curtis. It's cleaned and capped as a title typed in by hand is (SEC-5), and a %, an _ or a
    /// backslash in it is matched as itself, not as a wildcard (DATA-13). Null, blank or only white space matches every
    /// movie.
    /// </param>
    /// <param name="genre">A genre's name as <see cref="ChoicesAsync"/> gives it, or null or blank for any genre.</param>
    /// <param name="year">
    /// The year it came out, in digits, from 1888, the oldest film's, to next year, or null or blank for any year.
    /// </param>
    /// <param name="rating">One of <see cref="UsRatings.All"/>, in any letter case, or null or blank for any rating.</param>
    /// <param name="shelfId">
    /// The Id of a shelf, a member's Staff Picks or a seasonal one, as <see cref="ChoicesAsync"/> gives it, to find only
    /// the movies on that shelf, or null for every movie, whether it sits on a shelf or not. An Id no shelf has finds
    /// nothing.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the search, such as when the clerk leaves the screen, and the search then throws (NET-7). A year or a
    /// rating that isn't one is answered first, before anything is read, so there's nothing to cancel.
    /// </param>
    Task<SearchResult> SearchAsync(
        string? text, string? genre, string? year, string? rating, int? shelfId, CancellationToken cancellationToken);
}
