using System.Globalization;

namespace Rewind.UI;

/// <summary>How the screens and the printed menu write a date in full.</summary>
internal static class LongDate
{
    /// <summary>
    /// The date with its year, such as October 23, 2026, since a watch log goes back for years, and an old menu can still
    /// be on the counter. It reads the same whatever language the PC is set to.
    /// </summary>
    public static string Of(DateOnly date) => date.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
}
