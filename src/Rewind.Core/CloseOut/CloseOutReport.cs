using Rewind.Core.MovieNights;

namespace Rewind.Core.CloseOut;

/// <summary>
/// What a Close Out came to, for its checklist (Build Plan 3.5 and 7.2): whether there was a night to close, then the
/// backup, the phone catalog, the copy to the backup drive and the one to the NAS, each done or not, and when the last
/// full copy to the NAS was. A step that wasn't done has a warning in the log that says what went wrong, apart from the
/// copy to a NAS that isn't set up. Keeping the register's newest backups isn't on it: the log has what that did.
/// </summary>
/// <param name="Night">
/// Whether a night was closed, or none was open, as on a night of returns only or at a second Close Out the same night.
/// </param>
/// <param name="Backup">The backup's file name, such as rewind-2026-10-23-2215.db, or null when it wasn't saved.</param>
/// <param name="CatalogMovies">How many movies the phone catalog lists, or null when it wasn't written.</param>
/// <param name="Copy">
/// What the copy to the backup drive answered, or null when it stopped on a failure that wasn't a drive's, such as a
/// backup the register couldn't read. The newest goes first, so the backups copied before that are on the drive.
/// </param>
/// <param name="NasCopy">
/// What the copy to the NAS answered, or null when it stopped on a failure that wasn't the NAS's, such as a backup the
/// register couldn't read. The newest goes first here too.
/// </param>
/// <param name="LastNasCopy">
/// When the last copy that put everything on the NAS was, and whether that's late, read once tonight's was over. It's
/// tonight's when that one worked, unless its time couldn't be written down: then it's still the one before. Null when no
/// NAS is set up.
/// </param>
public sealed record CloseOutReport(
    BusinessDayClosingStatus Night,
    string? Backup,
    int? CatalogMovies,
    DriveCopy? Copy,
    NasCopy? NasCopy,
    NasCopyAge? LastNasCopy)
{
    /// <summary>
    /// Whether everything worked: the backup was saved, the phone catalog was written, the copy to the backup drive
    /// answered <see cref="DriveCopyStatus.Copied"/> or <see cref="DriveCopyStatus.NothingToCopy"/>, so each backup drive
    /// has every backup, and the one to the NAS answered <see cref="NasCopyStatus.Copied"/>, or
    /// <see cref="NasCopyStatus.NotSetUp"/> when there's no NAS to copy to. No backup drive, or one that couldn't be
    /// written to, counts as not. Whether a night was open counts neither way.
    /// </summary>
    public bool EverythingWorked =>
        Backup is not null
        && CatalogMovies is not null
        && Copy?.Status is DriveCopyStatus.Copied or DriveCopyStatus.NothingToCopy
        && NasCopy?.Status is NasCopyStatus.Copied or NasCopyStatus.NotSetUp;
}
