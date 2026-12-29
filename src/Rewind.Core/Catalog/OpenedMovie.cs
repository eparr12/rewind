using Rewind.Core.Returns;
using Rewind.Core.Shelves;

namespace Rewind.Core.Catalog;

/// <summary>What Ask the Clerk shows of a movie the clerk opens: the shelves it can go on, and its watch log.</summary>
/// <param name="Shelves">
/// Every shelf the movie can go on, each saying whether it sits on it, as
/// <see cref="IDisplayShelves.ListMovieShelvesAsync"/> gives them and in its order.
/// </param>
/// <param name="History">
/// Who watched it, when, and everyone's stars, with the family's average, as <see cref="IWatchHistory.OfMovieAsync"/>
/// gives them.
/// </param>
public sealed record OpenedMovie(IReadOnlyList<MovieShelfRow> Shelves, MovieHistory History);
