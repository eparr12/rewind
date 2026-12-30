using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Rewind.Core.Data;

namespace Rewind.Core.Metadata;

/// <summary>
/// Fetches a movie again from TMDB, its details and then its poster at both sizes (Build Plan 4.5, ADR-0018). A movie
/// is due once its details are more than <see cref="MonthsKept"/> months old, since TMDB's terms let nothing of theirs
/// be kept longer than six, or when either of its poster's files is missing, as they all are after a restore on a new
/// PC. A movie entered by hand has no TMDB ID, and is never touched. Each movie is refreshed whole or not at all, and
/// never swaps something for nothing: what TMDB's answer lacks, the movie keeps. The refresh writes only TMDB's data,
/// in Movies, MovieCast, Genres and MovieGenres (DATA-9), and the poster files.
/// </summary>
public sealed partial class TmdbRefresh(
    TmdbClient tmdb,
    Posters posters,
    IDbContextFactory<RewindDb> dbFactory,
    TimeProvider time,
    Random random,
    ILogger<TmdbRefresh> logger)
{
    /// <summary>How many months Rewind keeps a movie's details before it fetches them again. TMDB's terms allow six.</summary>
    public const int MonthsKept = 5;

    /// <summary>The wait between two movies, so that a run of 50 is no burden on TMDB.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

    // Once TMDB hasn't answered for this many movies in a row, it won't for the rest either, such as when the register
    // is offline.
    private const int MostUnanswered = 2;

    /// <summary>
    /// Refreshes every movie that's due, one at a time in a random order, with a <see cref="Pause"/> between two, and
    /// returns how many were due and how many it refreshed. The rest are still due, so the next run tries them again.
    /// It stops early when TMDB doesn't answer for two movies in a row, and at once when Rewind has no token for TMDB
    /// or TMDB refuses it. With nothing due, it asks TMDB nothing. A cancel throws, as does a database that can't be
    /// read or written, and the movies already refreshed stay refreshed.
    /// </summary>
    public async Task<TmdbRefreshReport> RunAsync(CancellationToken cancellationToken)
    {
        var due = await DueAsync(cancellationToken);
        if (due.Length == 0)
        {
            return new TmdbRefreshReport(0, 0);
        }

        // NET-8. Oldest first would keep the movies TMDB never answers for at the front for good, and two of them would
        // stop every run before it reached the others.
        random.Shuffle(due);
        var refreshed = 0;
        var unanswered = 0; // in a row
        for (var next = 0; next < due.Length && unanswered < MostUnanswered; next++)
        {
            if (next > 0)
            {
                await Task.Delay(Pause, time, cancellationToken);
            }

            var movie = due[next];
            var details = await tmdb.GetMovieAsync(movie.TmdbId, cancellationToken);
            var answeredAt = time.GetUtcNow().UtcDateTime; // NET-8, DATA-8
            if (details.Status == TmdbStatus.NotSetUp)
            {
                break; // no other movie would fare better
            }

            // TmdbClient has logged an answer that didn't come. A poster that won't download doesn't count, since TMDB
            // answered for its movie.
            unanswered = details.Status == TmdbStatus.TryLater ? unanswered + 1 : 0;
            if (details.Status == TmdbStatus.NotFound)
            {
                LogGone(logger, movie.Title, movie.TmdbId);
            }

            if (details.Movie is { } found && await RefreshAsync(movie, found, answeredAt, cancellationToken))
            {
                refreshed++;
            }
        }

        LogEnded(logger, due.Length, refreshed);
        return new TmdbRefreshReport(due.Length, refreshed);
    }

    // DATA-12. In order of Id, so that a seeded Random always shuffles the same list (TEST-4). Whether a movie is due
    // is worked out here and not in SQL, which can't see the poster files, and whose months run past the end of a short
    // one: five months after September 30 is February 28 to .NET, and March 2 to SQLite. A movie's cases aren't looked
    // at, since TMDB's limit is on what Rewind keeps, on the shelf or retired.
    private async Task<DueMovie[]> DueAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var movies = await db.Movies
            .AsNoTracking()
            .Where(m => m.TmdbId != null)
            .OrderBy(m => m.Id)
            .Select(m => new DueMovie(
                m.Id,
                m.TmdbId!.Value, // NET-1: the Where above leaves out the movies entered by hand
                m.Title,
                m.PosterFile != null,
                m.TmdbFetchedAt))
            .ToListAsync(cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        return [.. movies.Where(movie => IsDue(movie, now))];
    }

    // Nothing writes a TMDB movie without its fetch time today. One would be due, since nobody could say how old it is.
    private bool IsDue(DueMovie movie, DateTime now) =>
        movie.FetchedAt is not { } fetchedAt
        || fetchedAt.AddMonths(MonthsKept) < now
        || (movie.HasPoster && IsPosterMissing(movie.TmdbId));

    private bool IsPosterMissing(int tmdbId) => MovieFromTmdb.PosterSizes.Any(size => !posters.Has(tmdbId, size));

    // Whole or not at all: the posters are saved first and the database last, so whatever fails before the end leaves
    // the movie due. That's the other way round from intake, whose movie isn't in the database yet (ADR-0005). True
    // once it's all saved.
    private async Task<bool> RefreshAsync(DueMovie due, TmdbMovie found, DateTime answeredAt, CancellationToken cancellationToken)
    {
        if (found.PosterPath is { } posterPath && !await ReplacePosterAsync(due, posterPath, cancellationToken))
        {
            return false;
        }

        await SaveDetailsAsync(due, found, answeredAt, cancellationToken);
        return true;
    }

    // Neither size is saved until both have downloaded. A file that's missing is saved last, because its being missing
    // may be all that makes the movie due: saved first, it would hide that the other size then failed. False when a
    // size won't download or can't be saved, such as when the data folder's permissions are wrong, or when antivirus is
    // still reading the new file as it's renamed.
    private async Task<bool> ReplacePosterAsync(DueMovie due, string posterPath, CancellationToken cancellationToken)
    {
        var held = await MovieFromTmdb.DownloadPosterAsync(tmdb, posterPath, cancellationToken);
        foreach (var size in MovieFromTmdb.PosterSizes.Except(held.Keys))
        {
            LogPosterMissing(logger, size, due.Title, due.TmdbId);
        }

        if (held.Count < MovieFromTmdb.PosterSizes.Count)
        {
            return false;
        }

        foreach (var (size, jpeg) in held.OrderByDescending(poster => posters.Has(due.TmdbId, poster.Key)))
        {
            try
            {
                await posters.SaveAsync(due.TmdbId, size, jpeg, cancellationToken);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                LogPosterNotSaved(logger, e, size, due.Title, due.TmdbId);
                return false;
            }
        }

        return true;
    }

    // DATA-7: one transaction, for the details, the cast, the genres and the new fetch time. EF Core begins it as BEGIN
    // IMMEDIATE, which takes the write lock, so it begins before the movie is read: otherwise intake could add a genre
    // that's new to both between the read and the save, and Genres.TmdbId's unique index would refuse the save.
    private async Task SaveDetailsAsync(DueMovie due, TmdbMovie found, DateTime answeredAt, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // One query, said out loud, as intake's read of a movie is: five actors times a few genres is few rows.
        var movie = await db.Movies
            .AsSingleQuery()
            .Include(m => m.Cast)
            .Include(m => m.Genres)
            .SingleAsync(m => m.Id == due.Id, cancellationToken);
        var genres = await MovieFromTmdb.KnownGenresAsync(db, [found], cancellationToken);
        foreach (var genre in found.Genres)
        {
            // Every movie in a genre shares its row, so a name TMDB has changed changes for them all.
            if (genres.TryGetValue(genre.TmdbId, out var known))
            {
                known.Name = genre.Name;
            }
        }

        MovieFromTmdb.FillIn(db, movie, found, answeredAt, genres);
        if (found.PosterPath is null && IsPosterMissing(due.TmdbId))
        {
            movie.PosterFile = null; // there's none to download any more, so the movie would be due for good
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // Information (OBS-3): how a run ended, one that stopped early too.
    [LoggerMessage(Level = LogLevel.Information, Message = "The TMDB refresh ended: movies due {Due}, refreshed {Refreshed}")]
    private static partial void LogEnded(ILogger logger, int due, int refreshed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "TMDB has nothing for {Title} (TMDB movie {TmdbId}) any more, so Rewind keeps what it has")]
    private static partial void LogGone(ILogger logger, string title, int tmdbId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't download the {Size} poster for {Title} (TMDB movie {TmdbId}), so the movie wasn't refreshed")]
    private static partial void LogPosterMissing(ILogger logger, PosterSize size, string title, int tmdbId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't save the {Size} poster for {Title} (TMDB movie {TmdbId}), so the movie wasn't refreshed")]
    private static partial void LogPosterNotSaved(ILogger logger, Exception exception, PosterSize size, string title, int tmdbId);

    // What the run needs to know of a movie. FetchedAt is null when nobody knows when its details came.
    private sealed record DueMovie(int Id, int TmdbId, string Title, bool HasPoster, DateTime? FetchedAt);
}
