namespace Rewind.Core.Returns;

/// <summary>One viewing of a movie, as the movie's watch log shows it.</summary>
/// <param name="Night">The day its rental's night opened, on the register's own clock (DATA-8).</param>
/// <param name="Member">The name of the member who watched, as the register shows it, active or not.</param>
/// <param name="Stars">
/// From <see cref="Viewing.MinStars"/> to <see cref="Viewing.MaxStars"/>, or null when they gave no stars (DATA-3).
/// </param>
public sealed record MovieViewing(DateOnly Night, string Member, int? Stars);
