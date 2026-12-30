namespace Rewind.Core.Devices;

/// <summary>A file on the NAS.</summary>
/// <param name="Name">Its name, without its folder.</param>
/// <param name="Length">Its length in bytes.</param>
public sealed record NasFile(string Name, long Length);
