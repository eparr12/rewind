namespace Rewind.Core.Devices;

/// <summary>What came of connecting to the NAS, and the open connection when it worked.</summary>
/// <param name="Status">What came of it.</param>
/// <param name="Connection">
/// The open connection, for the caller to dispose. Null unless the status is <see cref="NasStatus.Connected"/>.
/// </param>
public sealed record NasAnswer(NasStatus Status, INasConnection? Connection = null);
