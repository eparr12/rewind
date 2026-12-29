namespace Rewind.Core.Catalog;

/// <summary>
/// What F3 Ask the Clerk asks of Core about the catalog, one call per thing the clerk does (ARCH-5): what the screen's
/// lists hold, as it opens, each search, each spin of the Can't Decide spinner, and each movie the clerk opens. All four
/// only read. The genres and the hits come only from the listed movies: each one with at least one case that isn't
/// retired, as the phone catalog lists them. A spin picks only from the ones with a case on the shelf, ready to rent.
/// <see cref="CatalogSearch"/> does it, and the screen's tests use a fake (ADR-0003).
/// </summary>
public interface ICatalogSearch
{
    /// <summary>
    /// What the screen's lists hold: the listed movies' genres, tonight's shelves, and every member, to look up what each
    /// has watched. One call gives all three, since opening the screen is one thing the clerk does (ARCH-5). The shelves
    /// come from <see cref="Shelves.IDisplayShelves.ListTonightsAsync"/>, which alone says what's on show tonight
    /// (ADR-0015), and the members from <see cref="Members.IMemberRoster.ListAsync"/>.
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

    /// <summary>
    /// Spins the Can't Decide spinner: picks one movie with a case on the shelf, and gives the titles to show before it
    /// lands. The genre, the most minutes, the highest rating and the shelf each limit what can win, alone or together,
    /// and with none of them set, any movie on the shelf can. The most and the highest take in the one given: 100
    /// minutes lets in a 100-minute movie, and PG lets in G and PG. An unknown never fits a cap (DATA-3): with the
    /// minutes set, a movie with no runtime can't win, and with the rating set, one with no rating can't. A runtime or
    /// a rating that isn't one comes back as that status, and the database isn't asked. When nothing fits, that's the
    /// status too (NET-12).
    /// </summary>
    /// <remarks>
    /// Every movie that fits has the same chance (<see cref="Spinner"/>), except that a spin never lands on the movie
    /// the last one landed on while another fits. A movie in two cases is one movie, no likelier than another, and each
    /// movie in a box set on the shelf is one that can win. Only movies that fit go by, so a PG spin never shows an R
    /// movie's title. The pick and the titles come from one read, so from one moment, and nothing is saved.
    /// </remarks>
    /// <param name="genre">A genre's name as <see cref="ChoicesAsync"/> gives it, or null or blank for any genre.</param>
    /// <param name="mostMinutes">
    /// The longest the movie can run, as the clerk typed it: in whole minutes, in digits, from 1 to 600, or null or
    /// blank for any runtime, known or not.
    /// </param>
    /// <param name="highestRating">
    /// The strongest rating the movie can have, one of <see cref="UsRatings.All"/>, in any letter case, or null or blank
    /// for any rating, known or not.
    /// </param>
    /// <param name="shelfId">
    /// The Id of a shelf, a member's Staff Picks or a seasonal one, as <see cref="ChoicesAsync"/> gives it, for a movie
    /// on that shelf, or null for any movie, whether it sits on a shelf or not. Nothing fits an Id no shelf has.
    /// </param>
    /// <param name="lastPickId">
    /// The Id of the movie the last spin landed on, or null when there's no last spin. One that doesn't fit, such as a
    /// movie checked out since, changes nothing.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the spin, such as when the clerk leaves the screen, and the spin then throws (NET-7). A runtime or a
    /// rating that isn't one is answered first, before anything is read, so there's nothing to cancel.
    /// </param>
    Task<SpinResult> SpinAsync(
        string? genre, string? mostMinutes, string? highestRating, int? shelfId, int? lastPickId, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a movie, as Enter on one of a search's hits does: every shelf it can go on, and its watch log. One call
    /// gives both, since opening a movie is one thing the clerk does (ARCH-5). The shelves come from
    /// <see cref="Shelves.IDisplayShelves.ListMovieShelvesAsync"/>, and the watch log from
    /// <see cref="Returns.IWatchHistory.OfMovieAsync"/>.
    /// </summary>
    /// <param name="movieId">The movie's Id, as a search's hit gives it.</param>
    /// <param name="cancellationToken">
    /// Cancels the call, such as when the clerk leaves the screen before the answer is in, and the call then throws
    /// (NET-7).
    /// </param>
    /// <exception cref="InvalidOperationException">No movie has the Id.</exception>
    Task<OpenedMovie> OpenMovieAsync(int movieId, CancellationToken cancellationToken);
}
