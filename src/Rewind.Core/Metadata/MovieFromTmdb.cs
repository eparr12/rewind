using Microsoft.EntityFrameworkCore;
using Rewind.Core.Catalog;
using Rewind.Core.Data;

namespace Rewind.Core.Metadata;

/// <summary>
/// What intake and the TMDB refresh both do with a movie from TMDB, in one place so that a movie comes out the same
/// whichever of the two saved it (ADR-0018): the sizes its poster is kept at, the download at both, and TMDB's
/// details, cast and genres on the movie.
/// </summary>
internal static class MovieFromTmdb
{
    /// <summary>The sizes a movie's poster is saved at: the register's screens and the phone catalog's.</summary>
    public static IReadOnlyList<PosterSize> PosterSizes { get; } = [PosterSize.Register, PosterSize.Thumb];

    /// <summary>
    /// Downloads a poster at both sizes at once, to hold in memory until they're saved. A size that won't download is
    /// left out, and the caller logs what that means for its movie.
    /// </summary>
    public static async Task<IReadOnlyDictionary<PosterSize, byte[]>> DownloadPosterAsync(
        TmdbClient tmdb,
        string posterPath,
        CancellationToken cancellationToken)
    {
        var downloads = await Task.WhenAll(PosterSizes.Select(async size =>
            (Size: size, Jpeg: await tmdb.GetPosterAsync(posterPath, size, cancellationToken))));
        var held = new Dictionary<PosterSize, byte[]>();
        foreach (var (size, jpeg) in downloads)
        {
            if (jpeg is not null)
            {
                held.Add(size, jpeg);
            }
        }

        return held;
    }

    /// <summary>
    /// The genres of some movies that the database has already, by their IDs at TMDB. Genres are shared, and
    /// Genres.TmdbId is unique, so a genre the database has is linked rather than added again. <see cref="FillIn"/>
    /// adds each new one to these as it makes it, so new movies saved together that share a new genre share one row.
    /// </summary>
    public static async Task<Dictionary<int, Genre>> KnownGenresAsync(
        RewindDb db,
        IEnumerable<TmdbMovie> movies,
        CancellationToken cancellationToken)
    {
        var genreIds = movies.SelectMany(movie => movie.Genres).Select(genre => genre.TmdbId).Distinct().ToList();
        return await db.Genres
            .Where(g => genreIds.Contains(g.TmdbId))
            .ToDictionaryAsync(g => g.TmdbId, cancellationToken);
    }

    /// <summary>
    /// Puts TMDB's details, cast and genres on a movie: a new one, or one read from the database with its cast and
    /// genres. What TMDB's answer lacks stays as the movie has it, so a movie never swaps something for nothing
    /// (ADR-0018), and on a new one it stays NULL (DATA-3).
    /// </summary>
    /// <param name="db">The context that saves the movie.</param>
    /// <param name="movie">The movie.</param>
    /// <param name="found">TMDB's answer for it.</param>
    /// <param name="fetchedAt">When TMDB answered, in UTC (DATA-8).</param>
    /// <param name="genres">From <see cref="KnownGenresAsync"/>.</param>
    public static void FillIn(RewindDb db, Movie movie, TmdbMovie found, DateTime fetchedAt, Dictionary<int, Genre> genres)
    {
        movie.Title = found.Title;
        movie.Year = found.Year ?? movie.Year;
        movie.RuntimeMinutes = found.RuntimeMinutes ?? movie.RuntimeMinutes;
        movie.Rating = found.Rating ?? movie.Rating;
        movie.Director = found.Director ?? movie.Director;
        movie.Overview = found.Overview ?? movie.Overview;
        movie.PosterFile = found.PosterPath is null ? movie.PosterFile : Posters.FileNameFor(found.TmdbId);
        movie.TmdbFetchedAt = fetchedAt;
        if (found.Cast.Count > 0)
        {
            // Every foreign key is Restrict (DATA-4), so a cast member only taken off Movie.Cast isn't deleted, and
            // the save would throw. The rows themselves go, and EF Core deletes them before it adds the new ones, so
            // the new cast can take the same places in the billing. A new movie has none to delete.
            db.MovieCast.RemoveRange(movie.Cast);
            for (var place = 0; place < found.Cast.Count; place++)
            {
                movie.Cast.Add(new CastMember { Name = found.Cast[place], BillingOrder = place });
            }
        }

        if (found.Genres.Count > 0)
        {
            // Taken off and put back in one go, a genre the movie keeps is no change to EF Core, which writes only the
            // links that came or went.
            movie.Genres.Clear();
            foreach (var genre in found.Genres)
            {
                if (!genres.TryGetValue(genre.TmdbId, out var known))
                {
                    known = new Genre { TmdbId = genre.TmdbId, Name = genre.Name };
                    genres.Add(genre.TmdbId, known);
                }

                movie.Genres.Add(known);
            }
        }
    }
}
