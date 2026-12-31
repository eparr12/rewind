namespace Rewind.Core.Devices;

/// <summary>
/// Our NAS, which Close Out's files go to, so tests can stand in for one that's unplugged, isn't ours or refuses a file
/// (TEST-5). <see cref="SftpNas"/> is the real one.
/// </summary>
public interface INas
{
    /// <summary>
    /// Connects to the NAS, once it has proved it's ours (SEC-4). What can be expected is an answer, not an exception
    /// (NET-12, GEN-7): see <see cref="NasStatus"/>. The log has a warning with the reason for each answer but
    /// <see cref="NasStatus.Connected"/> and <see cref="NasStatus.NotSetUp"/>. A cancel throws, though it can take as
    /// long to be heard as the NAS has to answer.
    /// </summary>
    Task<NasAnswer> ConnectAsync(CancellationToken cancellationToken);
}
