namespace Rewind.Core.CloseOut;

/// <summary>
/// The phone app's own files, which every build and publish copies to a folder beside Rewind.Register.exe.
/// <see cref="NasCopier"/> sends them to the NAS at each Close Out (ADR-0024).
/// </summary>
/// <param name="folder">The folder they're in.</param>
public sealed class PhoneApp(string folder)
{
    /// <summary>The folder's name, in the repo and beside Rewind.Register.exe.</summary>
    public const string FolderName = "phone";

    // The app's service worker.
    private const string WorkerFileName = "sw.js";

    /// <summary>The folder they're in, whether or not it's there.</summary>
    public string Folder => folder;

    /// <summary>
    /// Each file right in the folder, by name, with sw.js after all the others. A phone looks for a new version only by
    /// whether sw.js has changed (ADR-0023), so when they're sent in this order, the rest of a new version is on the
    /// NAS before a phone can find it. With no such folder, or no sw.js in it, there are none to send, since part of an
    /// app would only spoil the one on the NAS. A folder that can't be listed throws.
    /// </summary>
    public IReadOnlyList<string> ListFiles()
    {
        var files = Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
        return files.Any(IsWorker) ? [.. files.OrderBy(IsWorker).ThenBy(file => file, StringComparer.Ordinal)] : [];
    }

    private static bool IsWorker(string file) => Path.GetFileName(file) == WorkerFileName;
}
