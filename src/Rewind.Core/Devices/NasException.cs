namespace Rewind.Core.Devices;

/// <summary>
/// A call that failed because the NAS went away, stopped answering or refused it, such as for a folder that isn't there
/// or a full disk. The inner exception has the reason. Whoever handles this logs it (OBS-4).
/// </summary>
public sealed class NasException(string message, Exception innerException) : Exception(message, innerException);
