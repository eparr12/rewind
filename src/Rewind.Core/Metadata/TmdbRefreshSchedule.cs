using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Rewind.Core.CloseOut;

namespace Rewind.Core.Metadata;

/// <summary>
/// Runs the TMDB refresh in the background for as long as Rewind runs (Build Plan 4.5, ADR-0018): a minute after Rewind
/// starts, then once after each Close Out. It runs one at a time, and nothing waits for it. A run that fails is logged
/// and never stops Rewind (GEN-7): the movies it didn't refresh are still due, so the next run tries them again.
/// </summary>
public sealed partial class TmdbRefreshSchedule(
    ICloseOutEvents closeOuts,
    Func<TmdbRefresh> newRefresh,
    TimeProvider time,
    ILogger<TmdbRefreshSchedule> logger) : BackgroundService
{
    // So the network is up by the first run, and the run doesn't slow the start.
    private static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(1);

    // Holds one at most, so a run is followed by one more, however many Close Outs came while it ran. Writing to it
    // never waits, and never runs the refresh on Close Out's own thread, which can be the screen's.
    private readonly Channel<bool> _closedOut = Channel.CreateBounded<bool>(1);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, time, stoppingToken);

            // Only from here on: the first run comes after any Close Out in the first minute, so it does for that one
            // too. Close Out lives as long as this does, so there's never a need to stop listening.
            closeOuts.ClosedOut += () => _closedOut.Writer.TryWrite(true);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunAsync(stoppingToken);
                await _closedOut.Reader.ReadAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shut Down. The service ends here rather than as cancelled, since .NET logs a cancelled one as failed when
            // Rewind closes without Shut Down, as it does when Windows shuts down.
        }
    }

    // GEN-7: if what a run throws got out of the service, .NET would stop the whole host, and Rewind would close in the
    // middle of movie night. So it's logged here, once (OBS-4). Each run gets a refresh of its own, and with it a
    // TmdbClient of its own, so that the HTTP client factory can renew its connection.
    private async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            await newRefresh().RunAsync(stoppingToken);
        }
        catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            LogFailed(logger, e);
        }
    }

    // Error (OBS-3): TMDB not answering is no exception, so this is something else, such as a database that can't be
    // read or written.
    [LoggerMessage(Level = LogLevel.Error, Message = "The TMDB refresh failed, so the movies it didn't refresh are still due; it runs again after the next Close Out, or once Rewind next starts")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
