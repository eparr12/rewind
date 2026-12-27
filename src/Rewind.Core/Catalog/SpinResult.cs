namespace Rewind.Core.Catalog;

/// <summary>What a spin of the Can't Decide spinner came to.</summary>
/// <param name="Status">Whether it landed on a movie, and if not, what to change.</param>
/// <param name="Pick">The movie it landed on. Null unless the status is <see cref="SpinStatus.Landed"/>.</param>
/// <param name="Reel">
/// The titles to show as it spins, in order, ending with the pick's: <see cref="Spinner.ReelLength"/> of them, or the
/// pick's alone when it's the only movie that fits. Each is a movie that fits, and no movie's title follows itself.
/// Empty unless the status is <see cref="SpinStatus.Landed"/>.
/// </param>
public sealed record SpinResult(SpinStatus Status, SpinPick? Pick, IReadOnlyList<ReelTitle> Reel);
