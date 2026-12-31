namespace Rewind.UI.Dialogs;

/// <summary>One line of a dialog's checklist: its words, beside a box that's ticked or not.</summary>
/// <param name="Words">What the line says.</param>
/// <param name="Ticked">Whether its box is ticked.</param>
/// <param name="Late">
/// Whether what it's about is late, such as the last NAS copy, so its words are dark red, as they are on the status bar.
/// </param>
public sealed record ChecklistLine(string Words, bool Ticked, bool Late = false);
