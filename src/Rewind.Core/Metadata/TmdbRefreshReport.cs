namespace Rewind.Core.Metadata;

/// <summary>What a run of the TMDB refresh came to. When some weren't refreshed, the log says why.</summary>
/// <param name="Due">How many movies were due when the run began.</param>
/// <param name="Refreshed">How many of them were refreshed. The rest are still due, so the next run tries them again.</param>
public sealed record TmdbRefreshReport(int Due, int Refreshed);
