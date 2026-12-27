using System.Globalization;

namespace Rewind.Core;

/// <summary>
/// Reads the numbers typed at the register, alike wherever they're typed (GEN-8): a movie's year and runtime at intake,
/// the year a search of the catalog asks for, the most minutes a spin allows, and the days of a seasonal shelf's season.
/// Blank is null, and the caller says what that means: at intake it's unknown (DATA-3), and in a search or a spin it's
/// no limit.
/// </summary>
internal static class TypedNumbers
{
    // The earliest year a typed year can be: Roundhay Garden Scene's, the oldest film that survives. An earlier year is
    // a slip.
    private const int FirstFilmYear = 1888;

    // The shortest and the longest runtime a typed one can be, in minutes. An unknown runtime is left blank, never 0
    // (DATA-3). Ten hours is longer than any movie on a DVD, so a slip such as 1100 for 110 is caught.
    private const int ShortestRuntimeMinutes = 1;
    private const int LongestRuntimeMinutes = 600;

    /// <summary>
    /// Reads a year in digits, from the oldest film's to next year on the register's own calendar. False when the text
    /// is neither blank nor such a year.
    /// </summary>
    public static bool TryReadYear(string? text, TimeProvider time, out int? year) =>
        TryReadWholeNumber(text, FirstFilmYear, time.GetLocalNow().Year + 1, out year); // NET-8

    /// <summary>
    /// Reads a runtime in whole minutes, in digits, from 1 to 600. False when the text is neither blank nor such a
    /// runtime.
    /// </summary>
    public static bool TryReadRuntime(string? text, out int? minutes) =>
        TryReadWholeNumber(text, ShortestRuntimeMinutes, LongestRuntimeMinutes, out minutes);

    /// <summary>
    /// Reads a whole number within its bounds. Spaces around it don't matter. NumberStyles.None takes the digits 0
    /// to 9 alone: no sign, separator or decimal point, and no other script's digits. False when the text is neither
    /// blank nor such a number.
    /// </summary>
    public static bool TryReadWholeNumber(string? text, int lowest, int highest, out int? number)
    {
        number = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            || value < lowest
            || value > highest)
        {
            return false;
        }

        number = value;
        return true;
    }
}
