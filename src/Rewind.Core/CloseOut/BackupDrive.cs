using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rewind.Core.Data;
using Rewind.Core.Devices;

namespace Rewind.Core.CloseOut;

/// <summary>
/// Copies the register's backups to the USB backup drive at Close Out (Build Plan 3.5), so the family's data has a
/// second home off the register. The backup drive is any drive with REWIND-BACKUP.txt in its top folder, so Rewind
/// never writes to a random flash drive. The register's own disk is never one, marker or not, since a copy there isn't
/// a second copy. The backup drive keeps every backup: nothing on it is ever deleted, apart from an unfinished copy of
/// Rewind's own, and a file with a backup's name is only ever replaced by that backup, and only by a longer one
/// (ADR-0022).
/// </summary>
public sealed partial class BackupDrive(
    Backups backups,
    IDrives drives,
    IOptions<RewindPaths> options,
    ILogger<BackupDrive> logger)
{
    /// <summary>The file in a drive's top folder that makes it a backup drive.</summary>
    public const string MarkerFileName = "REWIND-BACKUP.txt";

    private readonly RewindPaths _paths = options.Value;

    /// <summary>
    /// Copies each backup a backup drive doesn't have yet to its folder for the root folder: E:\Rewind\backups for the
    /// register's C:\Rewind, and E:\RewindDev\backups for a test folder such as C:\RewindDev, so a test's backups
    /// never sit among the store's. A drive has a backup when it has a file of its name that's no shorter than the
    /// register's. So one made on a night the drive wasn't plugged in goes the next time it is, and one that was cut
    /// short on the drive goes again. One of the register's that a failing disk has cut short never replaces the
    /// drive's: the log has a warning each time instead, with both lengths (ADR-0022). Each copy is written whole under
    /// another name and then renamed, so a drive pulled out partway through holds nothing that looks like a backup. With
    /// more than one backup drive, each gets what it's missing. A missing drive, or one that can't be written to, is an
    /// answer, not an exception (NET-12, GEN-7), and the log has a warning. A cancel throws. So does a backup that the
    /// register's own disk can't read, such as one another program has open, since that's no fault of a drive's: the
    /// call throws what the read threw, such as an <see cref="IOException"/> or an
    /// <see cref="UnauthorizedAccessException"/>, and doesn't log it, so the caller logs it once (OBS-4).
    /// </summary>
    public Task<DriveCopy> CopyAsync(CancellationToken cancellationToken) =>
        // On the thread pool: a USB hard drive that's asked whether it's ready can take seconds to spin up, and the
        // screens' thread would stop with it.
        Task.Run(() => CopyToEachAsync(cancellationToken), cancellationToken);

    private async Task<DriveCopy> CopyToEachAsync(CancellationToken cancellationToken)
    {
        var found = FindBackupDrives();
        if (found.Count == 0)
        {
            LogNoDrive(logger, MarkerFileName);
            return new(DriveCopyStatus.NoDrive, 0, [], []);
        }

        // Newest first: tonight's backup matters most, so a drive that fills up or is pulled out partway has it.
        var newestFirst = backups.List().Reverse().ToList();
        var files = 0;
        var unwritable = new List<string>();
        foreach (var drive in found)
        {
            var (copied, failure) = await CopyMissingAsync(drive, newestFirst, cancellationToken);
            files += copied;
            if (failure is not null)
            {
                unwritable.Add(drive);
            }

            LogOutcome(drive, copied, failure);
        }

        var status = unwritable.Count > 0 ? DriveCopyStatus.Unwritable
            : files > 0 ? DriveCopyStatus.Copied
            : DriveCopyStatus.NothingToCopy;
        return new(status, files, found, unwritable);
    }

    // The register's own disk is left out before anything on it is looked at.
    private List<string> FindBackupDrives() =>
        [.. drives.TopFolders()
            .Where(drive => !HoldsTheRoot(drive))
            .Where(drive => File.Exists(Path.Combine(drive, MarkerFileName)))];

    // Each backup the drive is missing, newest first, up to the first write that fails: a drive that's full, read-only
    // or gone would fail the rest the same way. Returns how many it copied, and the failure if there was one.
    private async Task<(int Copied, Exception? Failure)> CopyMissingAsync(
        string drive,
        List<string> newestFirst,
        CancellationToken cancellationToken)
    {
        var folder = FolderOn(drive);
        var copied = 0;
        foreach (var backup in newestFirst)
        {
            var copy = Path.Combine(folder, Path.GetFileName(backup));
            if (IsOnDrive(drive, backup, copy))
            {
                continue;
            }

            // Read before the try: a backup the register's own disk can't read is no fault of the drive's, so it throws.
            var bytes = await File.ReadAllBytesAsync(backup, cancellationToken);
            try
            {
                Directory.CreateDirectory(folder); // only once there's something to put in it
                await WholeFile.WriteAsync(copy, bytes, cancellationToken);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return (copied, e);
            }

            copied++;
        }

        return (copied, null);
    }

    // Whether the root folder is on this drive, as C:\Rewind is on C:\. A drive's top folder ends in a separator, so
    // only whole folder names match. Either slash, and any capitals, since Windows reads a path written either way.
    private bool HoldsTheRoot(string drive) =>
        Path.GetFullPath(_paths.Root).StartsWith(Path.GetFullPath(drive), StringComparison.OrdinalIgnoreCase);

    // The root folder's own name, then the backups folder's, as on the register: E:\Rewind\backups for C:\Rewind.
    private string FolderOn(string drive) =>
        Path.Combine(drive, _paths.RootName, Path.GetFileName(_paths.Backups));

    private void LogOutcome(string drive, int copied, Exception? failure)
    {
        if (copied > 0)
        {
            LogCopied(logger, drive, copied);
        }

        if (failure is not null)
        {
            LogUnwritable(logger, failure, drive);
        }
        else if (copied == 0)
        {
            LogHadEvery(logger, drive);
        }
    }

    // The drive has the backup when it has a file of the backup's name that's no shorter than the register's. Rewind
    // never changes a backup once it's made, so when two lengths differ, the shorter file has lost something. If that's
    // the drive's, such as a copy made by hand that a full drive cut short, the register's replaces it. If it's the
    // register's, as on a failing disk, the drive's may be the last good one, so it stays, and the log says so
    // (ADR-0022). A drive that's been pulled out answers that it hasn't, rather than throwing.
    private bool IsOnDrive(string drive, string backup, string copy)
    {
        var onDrive = new FileInfo(copy);
        if (!onDrive.Exists)
        {
            return false;
        }

        var here = new FileInfo(backup).Length;
        if (here < onDrive.Length)
        {
            LogShorterHere(logger, onDrive.Name, here, onDrive.Length, drive);
        }

        return here <= onDrive.Length;
    }

    // Information (OBS-3): a Close Out step, and where the backups went.
    [LoggerMessage(Level = LogLevel.Information, Message = "Copied to the backup drive {Drive}: backups {Copied}")]
    private static partial void LogCopied(ILogger logger, string drive, int copied);

    [LoggerMessage(Level = LogLevel.Information, Message = "The backup drive {Drive} had every backup already")]
    private static partial void LogHadEvery(ILogger logger, string drive);

    // Warnings (OBS-3): handled, and Close Out goes on, but the backups have no second copy until a drive takes them.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Found no backup drive: no drive has {Marker} in its top folder. The register's own disk never counts")]
    private static partial void LogNoDrive(ILogger logger, string marker);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't write to the backup drive {Drive}, which may be full, read-only or pulled out, so it may still be missing backups")]
    private static partial void LogUnwritable(ILogger logger, Exception exception, string drive);

    // Warning (OBS-3): handled, since the longer one stays, but only a person can tell which of the two is whole.
    // NasCopier has the same one for the NAS.
    [LoggerMessage(Level = LogLevel.Warning, Message = "{File} is {Here} bytes on the register and {There} on the backup drive {Drive}, so one of the two isn't as Rewind made it. The longer one stays. If nobody has opened either, the register's disk may be failing")]
    private static partial void LogShorterHere(ILogger logger, string file, long here, long there, string drive);
}
