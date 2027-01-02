namespace Rewind.Core;

/// <summary>
/// Where Rewind keeps its files. Everything lives under one root folder, C:\Rewind on the
/// register, and the Paths:Root setting can move it (NET-11).
/// </summary>
public sealed class RewindPaths
{
    /// <summary>The settings section these paths are read from.</summary>
    public const string SectionName = "Paths";

    /// <summary>
    /// The name of the root folder on the register. No other root folder can have it, in any capitals
    /// (ADR-0022).
    /// </summary>
    public const string DefaultRootName = "Rewind";

    /// <summary>The root folder on the register.</summary>
    public const string DefaultRoot = $@"C:\{DefaultRootName}";

    // Both, whatever the OS: the register's paths are Windows paths, and CI runs on Linux.
    private static readonly char[] FolderSeparators = ['\\', '/'];

    /// <summary>
    /// The folder everything else lives under. It must be a full path, and only the register's can be
    /// named Rewind (ADR-0022).
    /// </summary>
    public string Root { get; set; } = DefaultRoot;

    /// <summary>
    /// The root folder's own name, such as RewindDev for C:\RewindDev, and for C:\RewindDev\ too. Its
    /// folder on the backup drive has the same name. Only for a root that's a full path.
    /// </summary>
    public string RootName => Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root)));

    /// <summary>The folder that holds the database.</summary>
    public string Data => Path.Combine(Root, "data");

    /// <summary>The folder that holds the backups.</summary>
    public string Backups => Path.Combine(Root, "backups");

    /// <summary>
    /// The folder Close Out writes the phone catalog to: catalog.json and its thumbs folder, laid out
    /// as they are in the NAS's catalog folder. It also has last-nas-copy.txt, which stays on the
    /// register (ADR-0021).
    /// </summary>
    public string Outbox => Path.Combine(Root, "outbox");

    /// <summary>The folder that holds the log files (OBS-2).</summary>
    public string Logs => Path.Combine(Root, "logs");

    /// <summary>
    /// The folder that holds the secrets, such as TMDB's token. On the register, only the Counter
    /// account can read it (SEC-1).
    /// </summary>
    public string Keys => Path.Combine(Root, "keys");

    /// <summary>The live database file.</summary>
    public string Database => Path.Combine(Data, "rewind.db");

    /// <summary>The folder that holds each movie's poster at the size the register shows.</summary>
    public string Posters => Path.Combine(Data, "posters");

    /// <summary>The folder that holds each movie's small poster, for the phone catalog.</summary>
    public string Thumbs => Path.Combine(Data, "thumbs");

    /// <summary>
    /// Whether <paramref name="root"/> is the register's root folder, <see cref="DefaultRoot"/>,
    /// written any way a person would: in any capitals, with either slash, and with slashes doubled
    /// or at the end. It doesn't follow links, or resolve . and .. folders.
    /// </summary>
    public static bool IsRegisterRoot(string root)
    {
        ArgumentNullException.ThrowIfNull(root);

        return string.Equals(
            string.Join('\\', root.Split(FolderSeparators, StringSplitOptions.RemoveEmptyEntries)),
            DefaultRoot,
            StringComparison.OrdinalIgnoreCase);
    }
}
