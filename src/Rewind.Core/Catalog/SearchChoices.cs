using Rewind.Core.Shelves;

namespace Rewind.Core.Catalog;

/// <summary>What the clerk can pick from in Ask the Clerk's Genre and Shelf lists.</summary>
/// <param name="Genres">
/// The name of each genre a listed movie has, A to Z as the other lists sort. A name two genres share, which only their
/// TMDB IDs keep apart, is listed once, and a genre that only movies that aren't listed have is left out. Two names that
/// differ only in letter case go in order by character code, so the list always reads the same.
/// </param>
/// <param name="Shelves">
/// Tonight's shelves, as <see cref="IDisplayShelves.ListTonightsAsync"/> gives them and in its order, whether or not
/// anything is on them.
/// </param>
public sealed record SearchChoices(IReadOnlyList<string> Genres, IReadOnlyList<ShelfRow> Shelves);
