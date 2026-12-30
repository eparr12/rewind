using System.Net;
using System.Net.Sockets;
using Rewind.Core.Devices;

namespace Rewind.Core.Tests.Devices;

/// <summary>
/// The network cable between Rewind and a <see cref="TestNas"/>, which a test can pull. From then on nothing gets
/// through either way, and neither end is told, as with a real one, so Rewind can only wait. It takes one connection.
/// </summary>
internal sealed class NasCable : IDisposable
{
    private readonly TcpListener _rewindsEnd = new(IPAddress.Loopback, 0);
    private readonly TcpClient _nassEnd = new();
    private readonly TaskCompletionSource _pulled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _untilPulled;
    private long _lost;

    /// <param name="nas">The NAS's settings, whose port becomes this end of the cable.</param>
    /// <param name="pulledAfter">Pulls it once Rewind has sent this many bytes. Unless a test says, only <see cref="Pull"/> does.</param>
    public NasCable(NasOptions nas, long pulledAfter = long.MaxValue)
    {
        _untilPulled = pulledAfter;
        _rewindsEnd.Start();
        _ = PassAsync(nas.Port);
        nas.Port = ((IPEndPoint)_rewindsEnd.LocalEndpoint).Port;
    }

    /// <summary>Done once the cable is pulled and Rewind has sent something since.</summary>
    public Task Pulled => _pulled.Task;

    /// <summary>How many bytes Rewind has sent since it was pulled.</summary>
    public long Lost => Interlocked.Read(ref _lost);

    public void Pull() => Interlocked.Exchange(ref _untilPulled, -1);

    public void Dispose()
    {
        _rewindsEnd.Dispose();
        _nassEnd.Dispose();
    }

    private async Task PassAsync(int nasPort)
    {
        using var rewind = await _rewindsEnd.AcceptTcpClientAsync();
        await _nassEnd.ConnectAsync(IPAddress.Loopback, nasPort);

        // A piece of a file goes through in two writes, and Linux would hold each second one back for 40 ms.
        rewind.NoDelay = true;
        _nassEnd.NoDelay = true;
        await Task.WhenAny(
            PassAsync(rewind.GetStream(), _nassEnd.GetStream(), fromRewind: true),
            PassAsync(_nassEnd.GetStream(), rewind.GetStream(), fromRewind: false));
    }

    private async Task PassAsync(NetworkStream from, NetworkStream to, bool fromRewind)
    {
        var bytes = new byte[32 * 1024];
        int read;
        while ((read = await from.ReadAsync(bytes)) > 0)
        {
            if (Interlocked.Add(ref _untilPulled, fromRewind ? -read : 0) >= 0)
            {
                await to.WriteAsync(bytes.AsMemory(0, read));
            }
            else if (fromRewind)
            {
                Interlocked.Add(ref _lost, read);
                _pulled.TrySetResult();
            }
        }
    }
}
