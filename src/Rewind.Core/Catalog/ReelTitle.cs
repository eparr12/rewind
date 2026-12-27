namespace Rewind.Core.Catalog;

/// <summary>A title to show as the Can't Decide spinner spins.</summary>
/// <param name="Title">The title, such as Halloween.</param>
/// <param name="Year">The year it came out, since remakes share titles. Null when it isn't known (DATA-3).</param>
public sealed record ReelTitle(string Title, int? Year);
