namespace Rewind.UI;

/// <summary>How the screens write the stars someone gave a movie.</summary>
internal static class Stars
{
    /// <summary>
    /// The stars in words, such as 1 star or 5 stars, and not star characters, which the pixel font may not have. The
    /// number goes first, since it's the key that picks it in Who watched?'s lists. What to say for someone who gave
    /// none is each screen's own.
    /// </summary>
    public static string InWords(int stars) => stars == 1 ? "1 star" : $"{stars} stars";
}
