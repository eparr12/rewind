using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Rewind.Core.Data;
using Rewind.Core.Members;
using Rewind.Core.Metadata;
using Rewind.Core.Returns;
using Rewind.Core.Shelves;

namespace Rewind.Core.Catalog;

/// <summary>
/// Searches the catalog for F3 Ask the Clerk (Build Plan 4.1), or one shelf of it (Build Plan 4.2), lists the genres,
/// tonight's shelves and the members for the clerk to pick from, spins for a movie when nobody can decide (Build Plan
/// 4.3), with its chance from <see cref="Spinner"/>, and opens a movie, for its shelves and its watch log (Build Plan
/// 4.4). The shelves, the members and the watch log come from the services that keep them. Each read has a context of
/// its own, and nothing is kept after it (DATA-6), not even which movie a spin landed on, so one serves every screen.
/// None of it is a key event, so it logs nothing of its own (OBS-3), though <see cref="Posters"/> logs a thumbnail or a
/// poster it can't read.
/// </summary>
public sealed class CatalogSearch(
    IDbContextFactory<RewindDb> dbFactory,
    IDisplayShelves shelves,
    IMemberRoster roster,
    IWatchHistory history,
    Posters posters,
    TimeProvider time,
    Random random) : ICatalogSearch
{
    /// <summary>
    /// The most hits a search gives: 50, about what the clerk can read down a list. A search that matches more says so,
    /// so the clerk can narrow it.
    /// </summary>
    public const int MaxHits = 50;

    // SQLite's collation that folds A to Z, as the other lists sort.
    private const string NoCase = "NOCASE";

    // LIKE's wildcards: % matches any text, and _ any one character. The escape character before either of them, or
    // before itself, makes that character match itself.
    private const string AnyText = "%";
    private const string AnyCharacter = "_";
    private const string LikeEscape = @"\";

    // What's listed, as the phone catalog lists it: a movie with at least one case that isn't retired. Each case is
    // looked at in a subquery, never a join, so a movie in two cases is still one row.
    private static readonly Expression<Func<Movie, bool>> Listed = m => m.Cases.Any(c => c.Status != CaseStatus.Retired);

    /// <inheritdoc />
    public async Task<SearchChoices> ChoicesAsync(CancellationToken cancellationToken)
    {
        // ADR-0015: what's in season tonight goes by the movie night, and the shelves' own service is the one place that
        // works it out, so the shelves come from there rather than from a query here. The members come from the roster,
        // so they're listed as the Store Manager lists them.
        var genres = await GenresAsync(cancellationToken);
        var tonights = await shelves.ListTonightsAsync(cancellationToken);
        return new SearchChoices(genres, tonights, await roster.ListAsync(cancellationToken));
    }

    /// <inheritdoc />
    public async Task<SearchResult> SearchAsync(
        string? text, string? genre, string? year, string? rating, int? shelfId, CancellationToken cancellationToken)
    {
        // Each checked before the database is asked, as EnterByHand checks a movie typed in by hand.
        if (!TypedNumbers.TryReadYear(year, time, out var knownYear))
        {
            return new SearchResult(SearchStatus.NotAYear, [], false);
        }

        if (!UsRatings.TryRead(rating, out var knownRating))
        {
            return new SearchResult(SearchStatus.NotARating, [], false);
        }

        var rows = await ReadRowsAsync(LikePatternFor(text), genre, knownYear, knownRating, shelfId, cancellationToken);
        var hits = new List<MovieHit>(Math.Min(rows.Count, MaxHits));
        foreach (var row in rows.Take(MaxHits))
        {
            var thumb = await PosterAsync(row.TmdbId, PosterSize.Thumb, cancellationToken);
            hits.Add(new MovieHit(row.MovieId, row.Title, row.Year, row.Rating, row.OnShelf, thumb));
        }

        return new SearchResult(SearchStatus.Searched, hits, MoreMatched: rows.Count > MaxHits);
    }

    /// <inheritdoc />
    public async Task<SpinResult> SpinAsync(
        string? genre, string? mostMinutes, string? highestRating, int? shelfId, int? lastPickId, CancellationToken cancellationToken)
    {
        // Each checked before the database is asked, as a search's year and rating are.
        if (!TypedNumbers.TryReadRuntime(mostMinutes, out var minutesCap))
        {
            return new SpinResult(SpinStatus.NotARuntime, null, []);
        }

        if (!UsRatings.TryRead(highestRating, out var ratingCap))
        {
            return new SpinResult(SpinStatus.NotARating, null, []);
        }

        var fits = await ReadFitsAsync(genre, minutesCap, ratingCap, shelfId, cancellationToken);
        if (fits.Count == 0)
        {
            return new SpinResult(SpinStatus.NothingFits, null, []);
        }

        var (pickId, reelIds) = Spinner.Spin([.. fits.Select(movie => movie.MovieId)], lastPickId, random);
        var byId = fits.ToDictionary(movie => movie.MovieId);
        var pick = byId[pickId];
        var poster = await PosterAsync(pick.TmdbId, PosterSize.Register, cancellationToken);
        return new SpinResult(
            SpinStatus.Landed,
            new SpinPick(pick.MovieId, pick.Title, pick.Year, pick.RuntimeMinutes, pick.Rating, poster),
            [.. reelIds.Select(id => new ReelTitle(byId[id].Title, byId[id].Year))]);
    }

    /// <inheritdoc />
    public async Task<OpenedMovie> OpenMovieAsync(int movieId, CancellationToken cancellationToken)
    {
        // The shelves first, since that read throws for a movie that isn't there. To the watch log, it's only a movie
        // nobody has watched.
        var movieShelves = await shelves.ListMovieShelvesAsync(movieId, cancellationToken);
        return new OpenedMovie(movieShelves, await history.OfMovieAsync(movieId, cancellationToken));
    }

    // DATA-12: the names alone, untracked. Two genres can share a name, since only their TMDB IDs are unique, and the
    // list shows it once. NOCASE, as the other lists sort, then by character code, for two names that differ only in
    // letter case.
    private async Task<List<string>> GenresAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Movies
            .AsNoTracking()
            .Where(Listed)
            .SelectMany(m => m.Genres.Select(g => g.Name))
            .Distinct()
            .OrderBy(name => EF.Functions.Collate(name, NoCase))
            .ThenBy(name => name)
            .ToListAsync(cancellationToken);
    }

    // Cleaned and capped as a title typed in by hand is (SEC-5), then found anywhere in the text. Each backslash, % and
    // _ the clerk typed gets the escape character before it, so it's matched as itself (DATA-13). Backslashes go first,
    // or the escapes put before % and _ would be doubled too. Null when nothing's left, so the text matches every movie.
    private static string? LikePatternFor(string? text) =>
        WebAnswers.Clean(text, TmdbClient.MaxNameLength) is { } typed
            ? AnyText
                + typed
                    .Replace(LikeEscape, LikeEscape + LikeEscape, StringComparison.Ordinal)
                    .Replace(AnyText, LikeEscape + AnyText, StringComparison.Ordinal)
                    .Replace(AnyCharacter, LikeEscape + AnyCharacter, StringComparison.Ordinal)
                + AnyText
            : null;

    // DATA-12: untracked, straight into rows, in one statement, so the hits and whether each is on the shelf come from
    // one moment. One row past MaxHits says whether more matched. NOCASE for the titles, as the other lists sort, then
    // the year, since remakes share titles, then the Id, so two movies with one title and year always read the same.
    private async Task<List<HitRow>> ReadRowsAsync(
        string? pattern, string? genre, int? year, string? rating, int? shelfId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var listed = db.Movies.AsNoTracking().Where(Listed);
        return await Filtered(listed, db.ShelfMovies, pattern, genre, year, rating, shelfId)
            .OrderBy(m => EF.Functions.Collate(m.Title, NoCase))
            .ThenBy(m => m.Year)
            .ThenBy(m => m.Id)
            .Take(MaxHits + 1)
            .Select(m => new HitRow(m.Id, m.TmdbId, m.Title, m.Year, m.Rating, m.Cases.Any(c => c.Status == CaseStatus.OnShelf)))
            .ToListAsync(cancellationToken);
    }

    // DATA-12: untracked, straight into rows, in one statement, so the pick and the titles that go by come from one
    // moment. What can win is a movie with at least one case on the shelf, looked at in a subquery, as what's listed
    // is, so a movie in two cases is still one row, no likelier than another. In order of Id, since SQLite promises no
    // order of its own, so a seeded Random always lands on the same movie (TEST-4).
    private async Task<List<FitRow>> ReadFitsAsync(
        string? genre, int? minutesCap, string? ratingCap, int? shelfId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var onShelf = db.Movies.AsNoTracking().Where(m => m.Cases.Any(c => c.Status == CaseStatus.OnShelf));
        var filtered = Filtered(onShelf, db.ShelfMovies, pattern: null, genre, year: null, rating: null, shelfId);
        return await Capped(filtered, minutesCap, ratingCap)
            .OrderBy(m => m.Id)
            .Select(m => new FitRow(m.Id, m.TmdbId, m.Title, m.Year, m.RuntimeMinutes, m.Rating))
            .ToListAsync(cancellationToken);
    }

    // The spin's own two limits, each taking in the one given. SQL's <= and IN never match a NULL, so a movie whose
    // runtime or rating is unknown never fits a cap on it, and still can when that cap isn't set (DATA-3).
    private static IQueryable<Movie> Capped(IQueryable<Movie> movies, int? minutesCap, string? ratingCap)
    {
        if (minutesCap is { } most)
        {
            movies = movies.Where(m => m.RuntimeMinutes <= most);
        }

        if (ratingCap is not null)
        {
            var ratings = UsRatings.UpTo(ratingCap);
            movies = movies.Where(m => ratings.Contains(m.Rating));
        }

        return movies;
    }

    // Each filter the clerk asked for, and only those, for a search and a spin alike. A blank genre is any genre. SQL's
    // = and LIKE never match a NULL, so a movie whose year, rating or director is unknown never matches it, and one
    // with no genres has none to match (DATA-3).
    private static IQueryable<Movie> Filtered(
        IQueryable<Movie> movies,
        IQueryable<ShelfMovie> onShelves,
        string? pattern,
        string? genre,
        int? year,
        string? rating,
        int? shelfId)
    {
        if (pattern is not null)
        {
            movies = movies.Where(m => EF.Functions.Like(m.Title, pattern, LikeEscape)
                || EF.Functions.Like(m.Director, pattern, LikeEscape)
                || m.Cast.Any(c => EF.Functions.Like(c.Name, pattern, LikeEscape)));
        }

        if (!string.IsNullOrWhiteSpace(genre))
        {
            movies = movies.Where(m => m.Genres.Any(g => g.Name == genre));
        }

        if (year is { } knownYear)
        {
            movies = movies.Where(m => m.Year == knownYear);
        }

        if (rating is not null)
        {
            movies = movies.Where(m => m.Rating == rating);
        }

        // ADR-0015: a movie is on a shelf while ShelfMovies has its row. Looked at in a subquery, as the cases are, so
        // it stays one statement, and an Id no shelf has finds nothing with no read of its own.
        if (shelfId is { } shelf)
        {
            movies = movies.Where(m => onShelves.Any(sm => sm.ShelfId == shelf && sm.MovieId == m.Id));
        }

        return movies;
    }

    // A movie entered by hand has no TMDB ID, and so no poster of either size. Posters answers null for one that's
    // missing or can't be read (GEN-7). A search reads its hits' one at a time: each thumbnail is a few kilobytes on the
    // register's own disk.
    private Task<byte[]?> PosterAsync(int? tmdbId, PosterSize size, CancellationToken cancellationToken) =>
        tmdbId is { } id ? posters.ReadAsync(id, size, cancellationToken) : Task.FromResult<byte[]?>(null);

    // What the read gives each hit, with the TMDB ID that names its thumbnail.
    private sealed record HitRow(int MovieId, int? TmdbId, string Title, int? Year, string? Rating, bool OnShelf);

    // What the read gives each movie a spin could land on, with the TMDB ID that names its poster.
    private sealed record FitRow(int MovieId, int? TmdbId, string Title, int? Year, int? RuntimeMinutes, string? Rating);
}
