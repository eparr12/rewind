using Rewind.UI.Dialogs;

namespace Rewind.UI;

/// <summary>
/// The box Help opens, About Rewind Video (Build Plan 4.5): the version and the build, the counter board's firmware,
/// where a clerk who's stuck finds help, and TMDB's credit. It's Info, so it opens without a sound.
/// </summary>
public static class AboutBox
{
    // Phase 5 puts the board's own version here (HW-10).
    private const string Firmware = "Counter firmware: no board connected";

    private const string Stuck = "Stuck? The clerk handbook has the steps.";

    // As much of a commit's hash as GitHub shows, which is enough for Git to find it by.
    private const int ShortHashLength = 7;

    /// <summary>The About box for a build of Rewind.</summary>
    public static Dialog For(BuildInfo build)
    {
        ArgumentNullException.ThrowIfNull(build);

        return new($"About {Store.Name}", $"{Version(build)}\n{Firmware}\n\n{Stuck}")
        {
            Heading = Store.Name,
            Details = builder =>
            {
                builder.OpenComponent<TmdbCredit>(0);
                builder.CloseComponent();
            },
        };
    }

    // Such as "Version 0.4.0, build 3d1b985", or "Version 0.4.0" for a build made outside Git.
    private static string Version(BuildInfo build) => build.Commit is { } commit
        ? $"Version {build.Version}, build {commit[..ShortHashLength]}"
        : $"Version {build.Version}";
}
