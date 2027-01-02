namespace Rewind.Core.CloseOut;

/// <summary>What copying the backups, the phone app and the phone catalog to the NAS came to.</summary>
/// <param name="Status">Whether the NAS has everything now, and if not, why.</param>
/// <param name="Backups">How many backups were sent, even by a copy that stopped partway.</param>
/// <param name="Thumbs">How many thumbnails were sent, in the same way.</param>
public sealed record NasCopy(NasCopyStatus Status, int Backups, int Thumbs);
