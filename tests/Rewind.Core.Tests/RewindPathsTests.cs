using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Rewind.Core.Tests;

public sealed class RewindPathsTests
{
    private const string NotAFullPath = "Paths:Root must be a full path, such as C:\\Rewind.";
    private const string SecondRewind = "Paths:Root can't be named Rewind unless it's C:\\Rewind, so a test's backups never mix with the store's on the backup drive. Use another name, such as C:\\RewindDev.";
    private const string WindowsOnly = @"Only to Windows is C:\Rewind a full path.";

    // A Debug build refuses the register's folder however Paths__Root spells it, so a capital
    // letter or a slash can't take a test to the store's real data.
    [Theory]
    [InlineData(@"C:\Rewind")]
    [InlineData(@"c:\rewind")]
    [InlineData(@"C:\Rewind\")]
    [InlineData("C:/Rewind/")]
    [InlineData(@"C:\\Rewind")]
    public void IsRegisterRoot_TheRegistersFolder_ReturnsTrue(string root) =>
        Assert.True(RewindPaths.IsRegisterRoot(root));

    // Any other folder is a test folder, even one whose name starts the same.
    [Theory]
    [InlineData(@"C:\RewindDev")]
    [InlineData(@"C:\Rewind\Dev")]
    [InlineData(@"D:\Rewind")]
    [InlineData(@"C:\")]
    public void IsRegisterRoot_AnyOtherFolder_ReturnsFalse(string root) =>
        Assert.False(RewindPaths.IsRegisterRoot(root));

    // Split would throw a NullReferenceException, which says nothing about whose null it was.
    [Fact]
    public void IsRegisterRoot_Null_IsRefused()
    {
        // NET-1: null on purpose, past the compiler's check, since this tests what IsRegisterRoot does with one.
        Action check = () => RewindPaths.IsRegisterRoot(null!);

        var refusal = Assert.Throws<ArgumentNullException>(check);
        Assert.Equal("root", refusal.ParamName);
    }

    // The register's folder, however it's written, and any folder with another name. In each test
    // from here on, only the setting is checked, as the host checks it when Rewind starts (NET-11),
    // and nothing under it is opened.
    [Theory]
    [InlineData(@"C:\Rewind")]
    [InlineData(@"c:\rewind\")]
    [InlineData("C:/REWIND")]
    [InlineData(@"C:\RewindDev")]
    [InlineData(@"C:\Rewind\Dev")]
    public void Start_RegistersFolderOrAnotherName_IsAllowed(string root)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);

        Assert.Empty(WhatStartingRefuses(root));
    }

    // ADR-0022: its folder on the backup drive would be the store's. The last two are the store's
    // own folder, written in ways that IsRegisterRoot doesn't know, so this is what keeps a Debug
    // build out of it by either.
    [Theory]
    [InlineData(@"D:\Rewind")]
    [InlineData(@"c:\old\rewind\")]
    [InlineData(@"C:\RewindDev\..\Rewind")]
    [InlineData(@"\\?\C:\Rewind")]
    public void Start_NamedRewindAnyOtherWay_IsRefused(string root)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);

        Assert.Equal([SecondRewind], WhatStartingRefuses(root));
    }

    // The same rule in the temp folder, which has a full path on Linux too, where CI runs.
    [Theory]
    [InlineData("RewindDev", false)]
    [InlineData("Rewind/Dev", false)]
    [InlineData("Rewind", true)]
    [InlineData("rewind/", true)]
    [InlineData("RewindDev/../REWIND", true)]
    [InlineData("Rewind/Dev/..", true)]
    public void Start_FolderInTheTempFolder_IsRefusedOnlyWhenItsNamedRewind(string folder, bool refused) =>
        Assert.Equal(refused ? [SecondRewind] : [], WhatStartingRefuses(Path.Combine(Path.GetTempPath(), folder)));

    // Even one named Rewind gets this message alone, and not the other as well.
    [Theory]
    [InlineData("")]
    [InlineData("Rewind")]
    [InlineData("C:Rewind")] // in whatever folder is C:'s current one
    public void Start_NotAFullPath_IsRefusedForThatAlone(string root) =>
        Assert.Equal([NotAFullPath], WhatStartingRefuses(root));

    // What Rewind says is wrong with its settings as it starts with this root folder. Empty when nothing is.
    private static IEnumerable<string> WhatStartingRefuses(string root)
    {
        var services = new ServiceCollection();
        services.AddRewindCore(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [$"{RewindPaths.SectionName}:Root"] = root })
            .Build());
        using var provider = services.BuildServiceProvider();

        var refusal = Record.Exception(provider.GetRequiredService<IStartupValidator>().Validate);

        return refusal is null ? [] : Assert.IsType<OptionsValidationException>(refusal).Failures;
    }
}
