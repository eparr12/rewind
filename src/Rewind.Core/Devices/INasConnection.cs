namespace Rewind.Core.Devices;

/// <summary>
/// An open connection to our NAS. Every path starts from where Rewind's account lands, the top of its own folder, such
/// as backups or catalog/thumbs. A call throws a <see cref="NasException"/> when the NAS goes away, stops answering or
/// refuses it. After one, every later call may wait just as long for the same failure, so it's best to stop there.
/// </summary>
public interface INasConnection : IAsyncDisposable
{
    /// <summary>
    /// The files in a folder with their lengths, in no order, and none of the folders or links in it. A file whose name
    /// ends in .partial was cut short.
    /// </summary>
    Task<IReadOnlyList<NasFile>> ListFilesAsync(string folder, CancellationToken cancellationToken);

    /// <summary>
    /// Puts one of our files on the NAS, replacing any that's there, whole or not at all (ADR-0013): it goes up under
    /// its name with .partial on the end, then takes the old one's place. A put the NAS refuses partway takes its
    /// .partial away again. One that's cancelled, or whose NAS goes away, leaves it for the next put of that file to
    /// replace. When the file can't be read here, the call throws what the read threw, such as an
    /// <see cref="IOException"/> or an <see cref="UnauthorizedAccessException"/>, since that's no fault of the NAS's.
    /// </summary>
    /// <param name="file">Our file.</param>
    /// <param name="path">Where it goes on the NAS, such as backups/rewind-2026-10-23-2215.db. Its folder must be there.</param>
    /// <param name="cancellationToken">Cancels the put.</param>
    Task PutAsync(string file, string path, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a file on the NAS. One that isn't there is refused. For a link, the file it points to goes, wherever that
    /// is, so delete only what <see cref="ListFilesAsync"/> lists, which leaves links out.
    /// </summary>
    /// <param name="path">The file on the NAS, such as catalog/thumbs/948-9f86d081.jpg.</param>
    /// <param name="cancellationToken">Cancels the delete.</param>
    Task DeleteAsync(string path, CancellationToken cancellationToken);
}
