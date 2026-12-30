using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Rewind.Core.Devices;

namespace Rewind.Core.Tests.Devices;

/// <summary>The Nas section of keys\secrets.json, checked the way the host checks it as Rewind starts (NET-11).</summary>
public sealed class NasOptionsTests
{
    // Made up, with each kind of character base64 has.
    private const string Fingerprint = "MadeUp+For/A+Test/And+Not/Any+Real/NAS+0123";

    // GEN-7: Rewind starts without a NAS, whatever else is in the section.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Start_NoHost_IsAllowedAndNotSetUp(string? host)
    {
        var nas = SettingsAfterStarting(new() { ["Host"] = host, ["HostKeySha256"] = "", ["Port"] = "0", ["User"] = "" });

        Assert.False(nas.IsSetUp);
    }

    [Fact]
    public void Start_HostAndFingerprint_IsSetUpWithTheOtherDefaults()
    {
        var nas = SettingsAfterStarting(new() { ["Host"] = "192.0.2.10", ["HostKeySha256"] = Fingerprint });

        Assert.True(nas.IsSetUp);
        Assert.Equal((22, "rewind-upload"), (nas.Port, nas.User));
    }

    [Fact]
    public void Start_EverySetting_IsRead()
    {
        var nas = SettingsAfterStarting(new() { ["Host"] = "nas.example", ["HostKeySha256"] = Fingerprint, ["Port"] = "65535", ["User"] = "someone" });

        Assert.Equal(("nas.example", Fingerprint, 65535, "someone"), (nas.Host, nas.HostKeySha256, nas.Port, nas.User));
    }

    // SEC-4: without the fingerprint, Rewind couldn't tell our NAS from another machine.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SHA256:" + Fingerprint)] // as ssh-keygen shows it
    [InlineData(Fingerprint + "=")] // padded, as base64 usually is
    [InlineData("MadeUp+For/A+Test/And+Not/Any+Real/NAS+012")] // a character short
    [InlineData(Fingerprint + "4")] // and one over
    [InlineData("MadeUp-For/A+Test/And+Not/Any+Real/NAS+0123")]
    [InlineData("MadeUp\u00e9For/A+Test/And+Not/Any+Real/NAS+0123")] // a letter, but not one base64 has
    public void Start_NotAFingerprint_IsRefused(string? fingerprint) =>
        AssertRefused(
            new() { ["Host"] = "192.0.2.10", ["HostKeySha256"] = fingerprint },
            "Nas:HostKeySha256 must be the fingerprint of the NAS's Ed25519 host key: 43 characters of base64, with no \"SHA256:\" in front.");

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    public void Start_NotAPort_IsRefused(string port) =>
        AssertRefused(
            new() { ["Host"] = "192.0.2.10", ["HostKeySha256"] = Fingerprint, ["Port"] = port },
            "Nas:Port must be a port number from 1 to 65535, such as 22.");

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Start_NoUser_IsRefused(string user) =>
        AssertRefused(
            new() { ["Host"] = "192.0.2.10", ["HostKeySha256"] = Fingerprint, ["User"] = user },
            "Nas:User must be the NAS's account for Rewind, such as rewind-upload.");

    private static NasOptions SettingsAfterStarting(Dictionary<string, string?> section)
    {
        using var provider = RewindWith(section);
        provider.GetRequiredService<IStartupValidator>().Validate();
        return provider.GetRequiredService<IOptions<NasOptions>>().Value;
    }

    private static void AssertRefused(Dictionary<string, string?> section, string message)
    {
        using var provider = RewindWith(section);

        // The host calls this before it starts anything.
        var refusal = Assert.Throws<OptionsValidationException>(provider.GetRequiredService<IStartupValidator>().Validate);

        Assert.Equal(message, refusal.Message);
    }

    private static ServiceProvider RewindWith(Dictionary<string, string?> section)
    {
        var settings = section.ToDictionary(setting => $"Nas:{setting.Key}", setting => setting.Value);
        settings[$"{RewindPaths.SectionName}:Root"] = Path.GetTempPath(); // a full path on Linux too
        var services = new ServiceCollection();
        services.AddRewindCore(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services.BuildServiceProvider();
    }
}
