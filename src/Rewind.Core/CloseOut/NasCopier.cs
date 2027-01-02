using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rewind.Core.Data;
using Rewind.Core.Devices;

namespace Rewind.Core.CloseOut;

/// <summary>
/// Copies the register's backups, the phone catalog and the phone app to our NAS (Build Plan 7.2 and 7.3, ADR-0020,
/// ADR-0024). The backups and thumbnails that the NAS is missing are the queue: each copy lists what's there and sends
/// the rest, so a night the NAS was unplugged catches up by itself, with no list of retries to keep. The app's files
/// and catalog.json go every time. catalog.json goes last, since one that names a new picture has to come after it, and
/// one in a new format after the app that knows it. Then the thumbnails it doesn't name are deleted. Nothing else on
/// the NAS ever is, apart from the .partial of a put it refuses partway: it keeps every backup, and whatever else is in
/// its catalog folder.
/// </summary>
public sealed partial class NasCopier(
    Backups backups,
    PhoneCatalog catalog,
    PhoneApp phoneApp,
    INas nas,
    IOptions<RewindPaths> options,
    ILogger<NasCopier> logger)
{
    // The NAS's folders, from where Rewind's account lands. The catalog's is laid out as the outbox is, with the phone
    // app's files beside catalog.json.
    private const string BackupsFolder = "backups";
    private const string CatalogFolder = "catalog";
    private const string ThumbsFolder = $"{CatalogFolder}/{PhoneCatalog.ThumbsFolder}";

    private readonly RewindPaths _paths = options.Value;

    /// <summary>
    /// Sends the NAS each backup it doesn't have, newest first, then each thumbnail it doesn't have that the outbox's
    /// catalog.json names. The NAS has a file when it has one of that name that's no shorter than ours. So one that a
    /// power cut there left empty is sent again. One of ours that a failing disk has cut short never replaces the
    /// NAS's: the log has a warning each time instead, with both lengths (ADR-0022). Then come all of the phone app's
    /// files, sw.js last, and catalog.json after them, whatever the NAS has. When the app isn't here to send, the log
    /// has a warning, and the rest goes all the same (GEN-7, ADR-0024). Nothing else in the outbox is ever sent (SEC-2,
    /// ADR-0021). Each file goes up whole or not at all. Once catalog.json is up the copy is done: nothing hears a
    /// cancel from then on (NET-7), and each file in the NAS's thumbs folder that catalog.json doesn't name is deleted.
    /// The first that can't be is logged as a warning, and waits for the next copy with the rest. A NAS that isn't set
    /// up, can't be connected to or stops partway is an answer, not an exception (NET-12, GEN-7), and the log has a
    /// warning, except for one that isn't set up. The first failure ends the copy, since every call after it could wait
    /// just as long for the same one. A cancel before catalog.json is up throws. So does a file of ours that can't be
    /// read, such as a backup another program has open, or an outbox whose catalog.json isn't there or isn't a catalog,
    /// since that's no fault of the NAS's: the call throws what the read threw, such as an <see cref="IOException"/>,
    /// an <see cref="UnauthorizedAccessException"/> or a <see cref="JsonException"/>, and doesn't log it, so the caller
    /// logs it once (OBS-4).
    /// </summary>
    public async Task<NasCopy> CopyAsync(CancellationToken cancellationToken)
    {
        var answer = await nas.ConnectAsync(cancellationToken);
        await using var connection = answer.Connection;
        return connection is null
            ? new(WhyNot(answer.Status), 0, 0) // the NAS's own class has logged why (OBS-4)
            : await CopyOverAsync(connection, cancellationToken);
    }

    private async Task<NasCopy> CopyOverAsync(INasConnection connection, CancellationToken cancellationToken)
    {
        var backupsSent = 0;
        var thumbsSent = 0;
        IReadOnlyList<string> named;
        IReadOnlyList<string> appFiles;
        try
        {
            // Newest first: tonight's backup matters most, so a NAS that fills up or goes away partway has it.
            foreach (var backup in await MissingAsync(connection, BackupsFolder, backups.List().Reverse(), cancellationToken))
            {
                await PutAsync(connection, backup, BackupsFolder, cancellationToken);
                backupsSent++;
            }

            named = await catalog.ReadThumbNamesAsync(cancellationToken);
            var thumbs = named.Select(name => Path.Combine(_paths.Outbox, PhoneCatalog.ThumbsFolder, name));
            foreach (var thumb in await MissingAsync(connection, ThumbsFolder, thumbs, cancellationToken))
            {
                await PutAsync(connection, thumb, ThumbsFolder, cancellationToken);
                thumbsSent++;
            }

            appFiles = phoneApp.ListFiles();
            if (appFiles.Count == 0)
            {
                LogNoPhoneApp(logger, phoneApp.Folder);
            }

            // Every file goes, whatever the NAS has. Comparing lengths, as for a backup, would miss an edit that leaves
            // a file as long as it was, and a new stamp in sw.js always does. So a file that was spoiled on the NAS is
            // mended too (ADR-0024).
            foreach (var file in appFiles)
            {
                await PutAsync(connection, file, CatalogFolder, cancellationToken);
            }

            await PutAsync(connection, Path.Combine(_paths.Outbox, PhoneCatalog.CatalogFileName), CatalogFolder, cancellationToken);
        }
        catch (NasException e)
        {
            LogStopped(logger, e, backupsSent, thumbsSent);
            return new(NasCopyStatus.StoppedPartway, backupsSent, thumbsSent);
        }

        LogCopied(logger, backupsSent, thumbsSent, appFiles.Count);
        await DeleteUnnamedAsync(connection, named); // takes no token: the catalog is up, whatever happens next (NET-7)
        return new(NasCopyStatus.Copied, backupsSent, thumbsSent);
    }

    // Which of these files of ours a folder on the NAS doesn't have. Each is looked at only once the ones before it have
    // gone, so one that's missing here holds none of those back.
    private async Task<IEnumerable<string>> MissingAsync(
        INasConnection connection,
        string folder,
        IEnumerable<string> files,
        CancellationToken cancellationToken)
    {
        var there = (await connection.ListFilesAsync(folder, cancellationToken)).ToDictionary(file => file.Name, file => file.Length);
        return files.Where(file => !IsOnNas(file, there));
    }

    // The NAS has a file when it has one of that name that's no shorter than ours. Rewind never changes a backup once
    // it's made, and a thumbnail's name changes with its picture, so when two lengths differ, the shorter file has lost
    // something. If that's the NAS's, ours replaces it: SSH.NET can't ask the NAS to write through to its disk, so a
    // power cut there soon after a put can leave an empty file under the right name. If it's ours, as on a failing
    // disk, the NAS's may be the last good one, so it stays, and the log says so (ADR-0022).
    private bool IsOnNas(string file, Dictionary<string, long> there)
    {
        var name = Path.GetFileName(file);
        if (!there.TryGetValue(name, out var onNas))
        {
            return false;
        }

        var here = new FileInfo(file).Length;
        if (here < onNas)
        {
            LogShorterHere(logger, name, here, onNas);
        }

        return here <= onNas;
    }

    private static Task PutAsync(INasConnection connection, string file, string folder, CancellationToken cancellationToken) =>
        connection.PutAsync(file, $"{folder}/{Path.GetFileName(file)}", cancellationToken);

    // What catalog.json doesn't name in the NAS's thumbs folder: a picture that TMDB has replaced (ADR-0019), a retired
    // movie's, or the .partial of a put that was cut short. It lists the folder again, since the puts have changed it: a
    // .partial that was there before them can be a whole picture by now. Names compare by their exact letters, as the
    // NAS compares them. The copy is done by now, so a failure is logged, not answered.
    private async Task DeleteUnnamedAsync(INasConnection connection, IReadOnlyList<string> named)
    {
        var keep = named.ToHashSet(StringComparer.Ordinal);
        try
        {
            foreach (var file in await connection.ListFilesAsync(ThumbsFolder, CancellationToken.None))
            {
                if (!keep.Contains(file.Name))
                {
                    await connection.DeleteAsync($"{ThumbsFolder}/{file.Name}", CancellationToken.None);
                    LogDeleted(logger, file.Name);
                }
            }
        }
        catch (NasException e)
        {
            LogNotDeleted(logger, e);
        }
    }

    private static NasCopyStatus WhyNot(NasStatus status) => status switch
    {
        NasStatus.NotSetUp => NasCopyStatus.NotSetUp,
        NasStatus.NoAnswer => NasCopyStatus.NoAnswer,
        NasStatus.NotOurNas => NasCopyStatus.NotOurNas,
        NasStatus.NotLetIn => NasCopyStatus.NotLetIn,
        _ => throw new UnreachableException($"Connecting to the NAS came back {status}, with no connection."),
    };

    // Information (OBS-3): a Close Out step, and what went.
    [LoggerMessage(Level = LogLevel.Information, Message = "Copied to the NAS: backups {Backups}, thumbnails {Thumbs}, phone app files {AppFiles}, and catalog.json")]
    private static partial void LogCopied(ILogger logger, int backups, int thumbs, int appFiles);

    // Information (OBS-3), as for one deleted from the outbox, so the log says which went.
    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted the thumbnail {File} from the NAS, since catalog.json doesn't name it")]
    private static partial void LogDeleted(ILogger logger, string file);

    // Warnings (OBS-3): handled, and Rewind goes on, but the NAS is behind until a copy gets through.
    [LoggerMessage(Level = LogLevel.Warning, Message = "The copy to the NAS stopped partway: backups {Backups}, thumbnails {Thumbs}; the next copy sends whatever the NAS is still missing")]
    private static partial void LogStopped(ILogger logger, Exception exception, int backups, int thumbs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The copy to the NAS is done, but thumbnails that catalog.json doesn't name may still be there; the next copy tries to delete them again")]
    private static partial void LogNotDeleted(ILogger logger, Exception exception);

    // Warning (OBS-3): handled, since the rest goes, but the phones get no new version until the app is back.
    [LoggerMessage(Level = LogLevel.Warning, Message = "The phone app isn't in {Folder}, or its sw.js isn't, so none of it goes to the NAS, which keeps the app it has; a new build of Rewind puts it back there")]
    private static partial void LogNoPhoneApp(ILogger logger, string folder);

    // Warning (OBS-3): handled, since the longer one stays, but only a person can tell which of the two is whole.
    // BackupDrive has the same one for a drive.
    [LoggerMessage(Level = LogLevel.Warning, Message = "{File} is {Here} bytes on the register and {There} on the NAS, so one of the two isn't as Rewind made it. The longer one stays. If nobody has opened either, the register's disk may be failing")]
    private static partial void LogShorterHere(ILogger logger, string file, long here, long there);
}
