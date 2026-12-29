namespace Rewind.Core.Returns;

/// <summary>One viewing of a member's, as the member's own watch log shows it.</summary>
/// <param name="Night">The day its rental's night opened, on the register's own clock (DATA-8).</param>
/// <param name="Title">The title of the movie they watched, such as Halloween.</param>
/// <param name="Year">The year that movie came out. Null when it isn't known (DATA-3).</param>
/// <param name="Stars">
/// From <see cref="Viewing.MinStars"/> to <see cref="Viewing.MaxStars"/>, or null when they gave no stars (DATA-3).
/// </param>
public sealed record MemberViewing(DateOnly Night, string Title, int? Year, int? Stars);
