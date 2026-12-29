namespace Rewind.Core.Returns;

/// <summary>
/// A movie's watch log, with the family's average. The average and the count come from the viewings themselves, so they
/// can't disagree with the list under them.
/// </summary>
/// <param name="Viewings">Every viewing of the movie, newest night first, in <see cref="IWatchHistory"/>'s order.</param>
public sealed record MovieHistory(IReadOnlyList<MovieViewing> Viewings)
{
    /// <summary>
    /// The average of the stars people gave, such as 4.5, or null when nobody gave any, never 0 (DATA-3). Someone who
    /// gave none doesn't count, and someone who rated the movie on two nights counts twice.
    /// </summary>
    public double? AverageStars => Viewings.Average(viewing => viewing.Stars);

    /// <summary>How many of the viewings have stars, which is how many ratings the average is of.</summary>
    public int TimesRated => Viewings.Count(viewing => viewing.Stars is not null);
}
