using Rewind.Core.Catalog;
using Rewind.Core.Returns;

namespace Rewind.UI.Tests;

/// <summary>
/// The catalog search as Ask the Clerk's tests set it up (ADR-0003): it answers with whatever the test gives it, which
/// can be a task that hasn't finished, and keeps each search it's asked for, with the four boxes and the shelf as the
/// screen sent them, each spin, with its limits and the last pick, and each movie it's asked to open.
/// </summary>
internal sealed class FakeCatalogSearch : ICatalogSearch
{
    private readonly List<(string? Text, string? Genre, string? Year, string? Rating, int? ShelfId)> _searches = [];
    private readonly List<(string? Genre, string? MostMinutes, string? HighestRating, int? ShelfId, int? LastPickId)> _spins = [];
    private readonly List<int> _openings = [];

    /// <summary>What every read of the choices answers. No genres, shelves or members until a test says otherwise.</summary>
    public Task<SearchChoices> Choices { get; set; } = Task.FromResult(new SearchChoices([], [], []));

    /// <summary>What every search answers. Nothing found until a test says otherwise.</summary>
    public Task<SearchResult> Search { get; set; } = Task.FromResult(new SearchResult(SearchStatus.Searched, [], MoreMatched: false));

    /// <summary>What every spin answers. Nothing fits until a test says otherwise.</summary>
    public Task<SpinResult> Spin { get; set; } = Task.FromResult(new SpinResult(SpinStatus.NothingFits, null, []));

    /// <summary>What every movie opened answers. No shelves, and nobody has watched it, until a test says otherwise.</summary>
    public Task<OpenedMovie> Opening { get; set; } = Task.FromResult(new OpenedMovie([], new MovieHistory([])));

    /// <summary>How many times the choices were read.</summary>
    public int ChoicesReads { get; private set; }

    /// <summary>Each search the screen asked for, oldest first.</summary>
    public IReadOnlyList<(string? Text, string? Genre, string? Year, string? Rating, int? ShelfId)> Searches => _searches;

    /// <summary>Each spin the screen asked for, oldest first.</summary>
    public IReadOnlyList<(string? Genre, string? MostMinutes, string? HighestRating, int? ShelfId, int? LastPickId)> Spins => _spins;

    /// <summary>The Id of each movie the screen asked to open, oldest first.</summary>
    public IReadOnlyList<int> Openings => _openings;

    /// <summary>The token the last call was given.</summary>
    public CancellationToken LastToken { get; private set; }

    public Task<SearchChoices> ChoicesAsync(CancellationToken cancellationToken)
    {
        LastToken = cancellationToken;
        ChoicesReads++;
        return Choices;
    }

    public Task<SearchResult> SearchAsync(
        string? text, string? genre, string? year, string? rating, int? shelfId, CancellationToken cancellationToken)
    {
        LastToken = cancellationToken;
        _searches.Add((text, genre, year, rating, shelfId));
        return Search;
    }

    public Task<SpinResult> SpinAsync(
        string? genre, string? mostMinutes, string? highestRating, int? shelfId, int? lastPickId, CancellationToken cancellationToken)
    {
        LastToken = cancellationToken;
        _spins.Add((genre, mostMinutes, highestRating, shelfId, lastPickId));
        return Spin;
    }

    public Task<OpenedMovie> OpenMovieAsync(int movieId, CancellationToken cancellationToken)
    {
        LastToken = cancellationToken;
        _openings.Add(movieId);
        return Opening;
    }
}
