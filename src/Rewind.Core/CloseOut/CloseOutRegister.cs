using Microsoft.Extensions.Logging;
using Rewind.Core.Data;
using Rewind.Core.MovieNights;

namespace Rewind.Core.CloseOut;

/// <summary>
/// Closes out the register (Build Plan 3.5 and 7.2). Only closing the night can fail a Close Out, and each step after it
/// is tried and reported, whatever the one before came to (ADR-0013). The steps are the business days', the backups', the
/// phone catalog's, the backup drive's and the NAS copier's own calls, so this holds only their order, the guard around
/// each one, which copies to the NAS are recorded, the rule that one Close Out runs at a time, and the word that one is
/// done. It's a singleton, so that rule covers the whole register, and a listener hears of every Close Out.
/// </summary>
public sealed partial class CloseOutRegister(
    IBusinessDays days,
    Backups backups,
    PhoneCatalog catalog,
    BackupDrive drive,
    NasCopier nas,
    LastNasCopy lastNasCopy,
    ILogger<CloseOutRegister> logger) : ICloseOutRegister, ICloseOutEvents, IDisposable
{
    // What the Close Out's log line says for a step that wasn't done, and for a catalog that was (GEN-4).
    private const string NotSaved = "not saved";
    private const string Written = "written";
    private const string NotWritten = "not written";
    private const string Failed = "failed";

    // Two Close Outs at once would both find the night open, and race for one backup's name.
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    /// <inheritdoc />
    public event Action? ClosedOut;

    /// <inheritdoc />
    public async Task<CloseOutReport> RunAsync(CancellationToken cancellationToken)
    {
        await _oneAtATime.WaitAsync(cancellationToken);
        try
        {
            var closing = await days.CloseAsync(cancellationToken);
            return await RunTheRestAsync(closing.Status);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _oneAtATime.Dispose();

    // NET-7: the night is closed, so from here on nothing hears the token, and the report always comes back. Each step
    // is tried whatever the one before came to (GEN-7). The backup comes after closing, so it holds the closed night,
    // and the oldest backups are deleted after both copies, so one on its way out still reaches the drive and the NAS.
    private async Task<CloseOutReport> RunTheRestAsync(BusinessDayClosingStatus night)
    {
        var backup = await TryAsync(BackUpAsync, LogBackupFailed);
        var catalogMovies = await TryAsync<int?>(async () => await catalog.WriteAsync(CancellationToken.None), LogCatalogFailed);
        var copy = await TryAsync(() => drive.CopyAsync(CancellationToken.None), LogCopyFailed);
        var nasCopy = await CopyToTheNasAsync();
        await TryAsync(() => Task.FromResult(backups.KeepNewest()), (log, e) => LogKeepNewestFailed(log, e, Backups.Kept));

        var report = new CloseOutReport(night, backup, catalogMovies, copy, nasCopy, lastNasCopy.Read());
        LogWhatItCameTo(report);
        RaiseClosedOut();
        return report;
    }

    // The checklist names the backup by its file name. CreateAsync answers null only when there's no database yet,
    // which a running register always has, so that's reported as not saved too.
    private async Task<string?> BackUpAsync() =>
        await backups.CreateAsync(CancellationToken.None) is { } path ? Path.GetFileName(path) : null;

    // ADR-0021: only a copy that put everything on the NAS is recorded. The record has a guard of its own, so one that
    // can't be written doesn't undo the copy.
    private async Task<NasCopy?> CopyToTheNasAsync()
    {
        var copy = await TryAsync(() => nas.CopyAsync(CancellationToken.None), LogNasCopyFailed);
        if (copy?.Status == NasCopyStatus.Copied)
        {
            try
            {
                await lastNasCopy.RecordAsync(CancellationToken.None);
            }
            catch (Exception e) // GEN-7: the NAS has everything, whether or not its time can be written down
            {
                LogNasCopyNotRecorded(logger, e);
            }
        }

        return copy;
    }

    // GEN-7, OBS-4: whatever a step throws is logged here, once, as a warning with the exception, and the step comes
    // back as not done, so the next one still runs. What a step answers rather than throws, such as no backup drive,
    // is in the log already, from the step itself. No step hears a token, so nothing one throws is a cancel.
    private async Task<T?> TryAsync<T>(Func<Task<T>> step, Action<ILogger, Exception> logFailure)
    {
        try
        {
            return await step();
        }
        catch (Exception e) // GEN-7: whatever went wrong, Close Out goes on to the next step
        {
            logFailure(logger, e);
            return default;
        }
    }

    // A step that wasn't done is named in words, and formatted only for a line that's written (CA1873).
    private void LogWhatItCameTo(CloseOutReport report)
    {
        if (logger.IsEnabled(LogLevel.Information))
        {
            var copy = report.Copy?.Status.ToString() ?? Failed;
            var nasCopy = report.NasCopy?.Status.ToString() ?? Failed;
            LogClosedOut(logger, report.Night, report.Backup ?? NotSaved, report.CatalogMovies is null ? NotWritten : Written, copy, nasCopy);
        }
    }

    // Each listener on its own, as Backups does. Close Out is done by now, and a done outcome stays done (NET-7's
    // reasoning), so a listener that throws can't keep the report from the checklist.
    private void RaiseClosedOut()
    {
        foreach (var listener in Delegate.EnumerateInvocationList(ClosedOut))
        {
            try
            {
                listener();
            }
            catch (Exception e) // GEN-7: Close Out is done, whatever a listener does with the news
            {
                LogListenerFailed(logger, e);
            }
        }
    }

    // Information (OBS-3): a Close Out is a key event, and this is what it came to. A step that wasn't done has its
    // warning above, from the step itself or from TryAsync.
    [LoggerMessage(Level = LogLevel.Information, Message = "Closed out the register: night {Night}, backup {Backup}, phone catalog {Catalog}, copy to the backup drive {Copy}, copy to the NAS {NasCopy}")]
    private static partial void LogClosedOut(ILogger logger, BusinessDayClosingStatus night, string backup, string catalog, string copy, string nasCopy);

    // Warnings (OBS-3): handled, since Close Out goes on, but a step wasn't done.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Close Out couldn't back up the database, so what's changed since the last backup is in none yet; the next Close Out makes a new one")]
    private static partial void LogBackupFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Close Out couldn't write the phone catalog, so the outbox keeps the last one written; the next Close Out writes a new one")]
    private static partial void LogCatalogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Close Out couldn't copy the backups to the backup drive, such as when another program has one of them open on the register; the next Close Out copies whatever the drive is missing")]
    private static partial void LogCopyFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Close Out couldn't finish the copy to the NAS, such as when another program has a backup open on the register or there's no phone catalog yet; the next Close Out sends whatever the NAS is missing")]
    private static partial void LogNasCopyFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Close Out copied everything to the NAS, but couldn't record when, so the status bar still shows the copy before it, if there was one; the next copy that works is recorded in its place")]
    private static partial void LogNasCopyNotRecorded(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Close Out couldn't delete the backups past the newest {Kept}; the next Close Out tries again")]
    private static partial void LogKeepNewestFailed(ILogger logger, Exception exception, int kept);

    // Error (OBS-3): a listener with a bug needs looking at, though Close Out is done.
    [LoggerMessage(Level = LogLevel.Error, Message = "A listener threw on hearing that the register was closed out; Close Out is done all the same")]
    private static partial void LogListenerFailed(ILogger logger, Exception exception);
}
