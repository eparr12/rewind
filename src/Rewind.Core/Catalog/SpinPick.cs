using Rewind.Core.Metadata;

namespace Rewind.Core.Catalog;

/// <summary>The movie a spin landed on.</summary>
/// <param name="MovieId">The database key, which the next spin takes as the last pick.</param>
/// <param name="Title">The title, such as Halloween.</param>
/// <param name="Year">The year it came out. Null when it isn't known (DATA-3).</param>
/// <param name="RuntimeMinutes">How long it runs, in minutes. Null when it isn't known (DATA-3).</param>
/// <param name="Rating">The US rating, one of <see cref="UsRatings.All"/>, such as PG. Null when it isn't known (DATA-3).</param>
/// <param name="Poster">
/// Its poster, as <see cref="Posters"/> saved it at <see cref="PosterSize.Register"/>. Null when it has none, such as a
/// movie entered by hand, or when it can't be read, so the screen shows the movie without it (GEN-7).
/// </param>
public sealed record SpinPick(int MovieId, string Title, int? Year, int? RuntimeMinutes, string? Rating, byte[]? Poster);
