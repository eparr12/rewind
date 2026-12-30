using System.Reflection;

namespace Rewind.UI;

/// <summary>Which build of Rewind this is, for the About box (GIT-7).</summary>
/// <param name="Version">Its version, such as 0.4.0, from Directory.Build.props.</param>
/// <param name="Commit">The full hash of the commit it was built from. Null for a build made outside Git.</param>
public sealed record BuildInfo(string Version, string? Commit)
{
#if DEBUG
    /// <summary>True in a Debug build, so developer tools never show on the register's Release build.</summary>
    public static bool IsDebug => true;
#else
    /// <summary>True in a Debug build, so developer tools never show on the register's Release build.</summary>
    public static bool IsDebug => false;
#endif

    /// <summary>The build that's running.</summary>
    public static BuildInfo Current
    {
        get
        {
            // Never null: the .NET SDK writes one into every assembly it builds.
            var built = typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!;
            return Parse(built.InformationalVersion);
        }
    }

    /// <summary>
    /// Reads an assembly's informational version. The .NET SDK writes it as the version, a plus sign and the commit's
    /// full hash, or as the version alone when it builds outside Git.
    /// </summary>
    public static BuildInfo Parse(string informationalVersion)
    {
        ArgumentNullException.ThrowIfNull(informationalVersion);

        return informationalVersion.Split('+') is [var version, var commit]
            ? new(version, commit)
            : new(informationalVersion, Commit: null);
    }
}
