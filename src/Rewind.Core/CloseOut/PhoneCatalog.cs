using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rewind.Core.Catalog;
using Rewind.Core.Data;
using Rewind.Core.Metadata;

namespace Rewind.Core.CloseOut;

/// <summary>
/// Writes the phone catalog to the outbox at Close Out (Build Plan 3.5): each movie's thumbnail, then
/// catalog.json, in the format catalog-json.md beside this file sets out (DOC-7, ARCH-8). Then it deletes every
/// file in the thumbs folder that catalog.json doesn't name (ADR-0019), so the two are what the NAS's catalog
/// folder will hold beside the phone app once <see cref="NasCopier"/> has run. The catalog holds movies only,
/// never anything about the family (SEC-2).
/// </summary>
public sealed partial class PhoneCatalog(
    IDbContextFactory<RewindDb> dbFactory,
    IOptions<RewindPaths> options,
    TimeProvider time,
    ILogger<PhoneCatalog> logger)
{
    /// <summary>The catalog's file name, in the outbox and in the NAS's catalog folder.</summary>
    public const string CatalogFileName = "catalog.json";

    /// <summary>The folder beside it that holds its thumbnails, in the outbox and in the NAS's catalog folder.</summary>
    public const string ThumbsFolder = "thumbs";

    // catalog-json.md says when it changes. Adding a field never does.
    private const int FormatVersion = 1;

    // How much of a picture's hash goes in its thumbnail's name: enough to tell one movie's pictures apart,
    // and short enough to read (ADR-0019).
    private const int HashDigits = 8;

    // UTC to the second, ending in Z, such as 2026-10-24T02:15:00Z.
    private const string GeneratedAtFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    // camelCase, as catalog-json.md names the fields. Nulls are written, not left out, since a field that's
    // null says the value is unknown (DATA-3).
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly RewindPaths _paths = options.Value;

    /// <summary>
    /// Writes the outbox from the collection as it is now, and returns how many movies catalog.json lists. A
    /// movie is listed when at least one of its cases isn't retired, so one that's checked out still counts,
    /// with the factory UPCs of those cases. Each movie's thumbnail is copied from the data folder first, under
    /// a name that changes with its picture, and one that's there already is never written over (ADR-0019).
    /// catalog.json is written after them, so it never names a thumbnail that isn't there. Each file is written
    /// whole under another name and then moved into place. A file or folder that can't be read or written throws,
    /// and so does a cancel, and the last good catalog.json is left as it was, with every thumbnail it names.
    /// Once the new one is in place, every file in the thumbs folder that it doesn't name is deleted. From then
    /// on the catalog counts as written, so nothing hears a cancel (NET-7), and what can't be listed or deleted
    /// is logged as a warning, not thrown, and left for the next Close Out.
    /// </summary>
    public async Task<int> WriteAsync(CancellationToken cancellationToken)
    {
        var generatedAt = time.GetUtcNow(); // NET-8
        var movies = await ReadMoviesAsync(cancellationToken);
        var thumbs = Path.Combine(_paths.Outbox, ThumbsFolder);
        Directory.CreateDirectory(thumbs);

        // Thumbnails first and then catalog.json, the order NasCopier sends them in. A movie entered by hand has
        // no TMDB ID, and so no thumbnail.
        var listed = new List<ListedMovie>(movies.Count);
        foreach (var movie in movies)
        {
            var thumb = movie.TmdbId is { } tmdbId ? await CopyThumbAsync(tmdbId, thumbs, cancellationToken) : null;
            listed.Add(ToListed(movie, thumb));
        }

        var catalog = new CatalogFile(
            FormatVersion,
            generatedAt.ToString(GeneratedAtFormat, CultureInfo.InvariantCulture),
            listed);
        await WholeFile.WriteAsync(Path.Combine(_paths.Outbox, CatalogFileName), JsonSerializer.SerializeToUtf8Bytes(catalog, Json), cancellationToken);
        LogWritten(logger, catalog.Movies.Count);
        DeleteUnnamed(thumbs, catalog.Movies); // takes no token: the catalog is written, whatever happens next (NET-7)
        return catalog.Movies.Count;
    }

    /// <summary>
    /// The thumbnails that the outbox's catalog.json names, by their file names in its thumbs folder, such as
    /// 948-9f86d081.jpg. A movie with no picture adds none. A catalog.json that isn't there or can't be read throws
    /// what the read threw, and one that isn't a catalog throws a <see cref="JsonException"/>.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReadThumbNamesAsync(CancellationToken cancellationToken)
    {
        var json = await File.ReadAllBytesAsync(Path.Combine(_paths.Outbox, CatalogFileName), cancellationToken);
        var movies = JsonSerializer.Deserialize<CatalogFile>(json, Json)?.Movies
            ?? throw new JsonException($"The outbox's {CatalogFileName} has no list of movies.");
        return [.. movies.Select(movie => Path.GetFileName(movie.Thumb)).OfType<string>()];
    }

    // DATA-12. The catalog answers "do we already own this?", so a movie whose only case is retired isn't in
    // it, and neither is a retired case's UPC. Movies and genres sort as SQLite compares text, by character
    // code, and the Id settles two movies with one title and year, so the same collection always reads in the
    // same order. Each case's UPC comes back, so two copies of one edition give it twice: a DISTINCT in here
    // needs an APPLY, which SQLite can't run. One statement, so the read sees the collection at one moment,
    // and saying so keeps EF Core's warning about two collections in one query out of the log. A movie's
    // genres times its UPCs is a handful of rows.
    private async Task<List<MovieRow>> ReadMoviesAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Movies
            .AsNoTracking()
            .Where(m => m.Cases.Any(c => c.Status != CaseStatus.Retired))
            .OrderBy(m => m.Title)
            .ThenBy(m => m.Year)
            .ThenBy(m => m.Id)
            .Select(m => new MovieRow(
                m.TmdbId,
                m.Title,
                m.Year,
                m.Rating,
                m.RuntimeMinutes,
                m.Genres.Select(g => g.Name).OrderBy(name => name).ToList(),
                m.Cases
                    .Where(c => c.Status != CaseStatus.Retired && c.FactoryUpc != null)
                    .Select(c => c.FactoryUpc!) // NET-1: the Where above leaves out the cases with none
                    .ToList()))
            .AsSingleQuery()
            .ToListAsync(cancellationToken);
    }

    // Copies the movie's thumbnail to the outbox and returns its file name there, or null when it has none. The
    // name says which picture it is, so a file that has it already is the right one, and is never written over
    // (ADR-0019). The data folder's is read whole to name it: a thumbnail is about 15 KB.
    private async Task<string?> CopyThumbAsync(int tmdbId, string thumbs, CancellationToken cancellationToken)
    {
        var saved = Path.Combine(_paths.Thumbs, Posters.FileNameFor(tmdbId));
        if (!File.Exists(saved))
        {
            return NewestThumb(tmdbId, thumbs); // never downloaded, or not yet downloaded again after a restore
        }

        var jpeg = await File.ReadAllBytesAsync(saved, cancellationToken);
        var fileName = ThumbNameFor(tmdbId, Convert.ToHexStringLower(SHA256.HashData(jpeg))[..HashDigits]);
        var copy = Path.Combine(thumbs, fileName);
        if (!File.Exists(copy))
        {
            await WholeFile.WriteAsync(copy, jpeg, cancellationToken);
        }

        return fileName;
    }

    // The last thumbnail written to the outbox for a movie the data folder has none for, or null. There's more than
    // one only when a Close Out stopped partway, or couldn't delete the older one. Neither a file a crash left
    // unfinished, whose name ends in .partial, nor one from before ADR-0019, such as 948.jpg, matches.
    private static string? NewestThumb(int tmdbId, string thumbs) =>
        Path.GetFileName(Directory.EnumerateFiles(thumbs, ThumbNameFor(tmdbId, "*")).MaxBy(File.GetLastWriteTimeUtc));

    // A thumbnail's name in the outbox, such as 948-9f86d081.jpg: the movie's TMDB ID, never its title (SEC-5),
    // then the start of its picture's hash. With * for the picture, it's a pattern that matches all the movie's.
    private static string ThumbNameFor(int tmdbId, string picture) =>
        string.Create(CultureInfo.InvariantCulture, $"{tmdbId}-{picture}.jpg");

    // Each UPC is listed once, in order by character code, as SQLite sorts the titles.
    private static ListedMovie ToListed(MovieRow movie, string? thumb)
    {
        var path = thumb is null ? null : $"{ThumbsFolder}/{thumb}"; // a web path, so a forward slash on every OS
        var upcs = new SortedSet<string>(movie.CaseUpcs, StringComparer.Ordinal);
        return new ListedMovie(movie.Title, movie.Year, movie.Rating, movie.Minutes, movie.Genres, path, [.. upcs]);
    }

    // The thumbs folder keeps only what catalog.json names, so a picture that a TMDB refresh replaced doesn't outlast
    // TMDB's six months there (ADR-0018, ADR-0019). Only the files right in the folder go, so a folder in it stays,
    // with whatever it holds. Names compare without regard to case, as Windows compares them: a thumbnail renamed in
    // other capitals counted as there when CopyThumbAsync looked, so it's the one catalog.json names. The catalog is
    // written by now, so a folder that can't be listed is logged, not thrown.
    private void DeleteUnnamed(string thumbs, IReadOnlyList<ListedMovie> movies)
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(thumbs);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogNotListed(logger, e, thumbs);
            return;
        }

        var named = movies.Select(movie => Path.GetFileName(movie.Thumb)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.Where(file => !named.Contains(Path.GetFileName(file))))
        {
            TryDelete(file);
        }
    }

    // As Backups deletes an old backup: one that can't go is logged, and the rest still do (GEN-7).
    private void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogNotDeleted(logger, e, file);
            return;
        }

        LogDeleted(logger, file);
    }

    // Information (OBS-3): a Close Out step, and how many movies the phones will know.
    [LoggerMessage(Level = LogLevel.Information, Message = "Wrote the phone catalog to the outbox: movies {Movies}")]
    private static partial void LogWritten(ILogger logger, int movies);

    // Information (OBS-3), as for an old backup, so the log says which went.
    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {File}, which catalog.json doesn't name")]
    private static partial void LogDeleted(ILogger logger, string file);

    // Warnings (OBS-3): handled, since the catalog is written, but an old picture may still be there.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete {File}, which catalog.json doesn't name, such as when another program has it open; the next Close Out tries again")]
    private static partial void LogNotDeleted(ILogger logger, Exception exception, string file);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't list the thumbnails in {Folder}, such as after its permissions were changed by hand, so any that catalog.json doesn't name are still there; the next Close Out tries again")]
    private static partial void LogNotListed(ILogger logger, Exception exception, string folder);

    // What the read gives each movie: the TMDB ID that starts its thumbnail's name, what catalog.json lists, and
    // the UPC of each of its cases that has one and isn't retired, repeats and all.
    private sealed record MovieRow(int? TmdbId, string Title, int? Year, string? Rating, int? Minutes, List<string> Genres, List<string> CaseUpcs);

    // catalog.json, field for field, in catalog-json.md's order.
    private sealed record CatalogFile(int Version, string GeneratedAt, IReadOnlyList<ListedMovie> Movies);

    private sealed record ListedMovie(string Title, int? Year, string? Rating, int? Minutes, IReadOnlyList<string> Genres, string? Thumb, IReadOnlyList<string> Upcs);
}
