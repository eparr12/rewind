using Rewind.UI.Dialogs;

namespace Rewind.UI.Tests;

public sealed class AboutBoxTests
{
    // Build Plan 4.5: the version and the first seven characters of the commit, then the board, which comes with Phase 5
    // (HW-10), then where a clerk who's stuck finds help. Info, which plays nothing, with OK alone.
    [Fact]
    public void For_BuildFromGit_SaysTheVersionTheBuildTheFirmwareAndTheHandbook()
    {
        var box = AboutBox.For(BuildInfo.Parse("0.4.0+3d1b985d2c0f4e6a8b1c3d5e7f9a0b2c4d6e8f01"));

        Assert.Equal(
            ("About Rewind Video", "Rewind Video", DialogIcon.Info, false),
            (box.Title, box.Heading, box.Icon, box.CanCancel));
        Assert.Equal(
            "Version 0.4.0, build 3d1b985\nCounter firmware: no board connected\n\nStuck? The clerk handbook has the steps.",
            box.Message);
    }

    // A build made outside Git, such as from a zip of the repo, has no commit to name.
    [Fact]
    public void For_BuildMadeOutsideGit_SaysTheVersionAlone()
    {
        var box = AboutBox.For(BuildInfo.Parse("0.4.0"));

        Assert.StartsWith("Version 0.4.0\n", box.Message, StringComparison.Ordinal);
    }
}
