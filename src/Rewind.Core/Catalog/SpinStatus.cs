namespace Rewind.Core.Catalog;

/// <summary>Whether a spin landed on a movie, and if not, what to change (NET-12).</summary>
public enum SpinStatus
{
    /// <summary>It landed on a movie.</summary>
    Landed,

    /// <summary>No movie with a case on the shelf fits the limits, so there was nothing to land on.</summary>
    NothingFits,

    /// <summary>The most minutes isn't a whole number in digits, from 1 to 600, so nothing was spun.</summary>
    NotARuntime,

    /// <summary>The highest rating isn't one of the US ratings Rewind keeps, such as PG-13, so nothing was spun.</summary>
    NotARating,
}
