using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using Rewind.Core.Devices;

namespace Rewind.Core.Tests.Devices;

/// <summary>
/// A NAS for one test (TEST-5): tools/test-nas.sh, which is OpenSSH's own server for this PC alone, so no test ever
/// reaches our NAS. Windows has no such server, so the tests that start one skip there, and run on CI and in WSL.
/// </summary>
internal sealed class TestNas : IAsyncDisposable
{
    /// <summary>A limit: no file can grow past 4 KB, and a write that would take one there is refused, as on a full disk.</summary>
    public const string NoRoom = "trap '' XFSZ; ulimit -f 8";

    /// <summary>A limit: a connection can have at most 32 files open, counting the few that the server needs itself.</summary>
    public const string FewOpenFiles = "ulimit -n 32";

    private const string Sshd = "/usr/sbin/sshd";
    private const int PortsToTry = 5;

    // Far longer than a server on this PC takes to log a line.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly Process _script;

    private TestNas(Process script, NasOptions settings, string files)
    {
        _script = script;
        Settings = settings;
        Files = files;
    }

    /// <summary>The settings the script printed, for the test to use or change.</summary>
    public NasOptions Settings { get; }

    /// <summary>The folder the account lands in.</summary>
    public string Files { get; }

    /// <summary>
    /// Starts one that lets the register's key in. The key is made for it, where Rewind looks for it. The host key is an
    /// Ed25519 one, as our NAS's is, unless the test asks for a server with an RSA key alone. A limit is
    /// <see cref="NoRoom"/> or <see cref="FewOpenFiles"/>. Started again once it's stopped, it's the same NAS plugged back
    /// in, with the same keys and files, but on another port.
    /// </summary>
    public static async Task<TestNas> StartAsync(RewindPaths paths, CancellationToken cancellationToken, bool rsaOnly = false, string? limit = null)
    {
        SkipWithoutAServer();
        var folder = Path.Combine(paths.Root, "nas");
        await MakeKeyAsync("ed25519", paths.Keys, SftpNas.KeyFileName, cancellationToken);
        if (rsaOnly)
        {
            await MakeKeyAsync("rsa", Path.Combine(folder, "etc"), "host_ed25519", cancellationToken); // the script keeps it
        }

        for (var tries = 1; ; tries++)
        {
            var nas = await RunScriptAsync(folder, Path.Combine(paths.Keys, SftpNas.KeyFileName + ".pub"), limit, cancellationToken);
            var log = await nas.LogUpToAsync("Server listening on", cancellationToken);
            if (!nas._script.HasExited)
            {
                return nas;
            }

            // Another program can take the port between FreePort and sshd.
            await nas.DisposeAsync();
            Assert.True(tries < PortsToTry, log);
        }
    }

    /// <summary>The server's log from where the last call left off, up to a line with this in it, or its end.</summary>
    public async Task<string> LogUpToAsync(string text, CancellationToken cancellationToken)
    {
        var log = new StringBuilder();
        try
        {
            while (await _script.StandardError.ReadLineAsync(cancellationToken).AsTask().WaitAsync(Patience, cancellationToken) is { } line)
            {
                log.AppendLine(line);
                if (line.Contains(text, StringComparison.Ordinal))
                {
                    return log.ToString();
                }
            }
        }
        catch (TimeoutException)
        {
            Assert.Fail($"The server never logged \"{text}\", only: {log}");
        }

        await _script.WaitForExitAsync(cancellationToken);
        return log.ToString();
    }

    /// <summary>Stops it the way Ctrl+C does, which cuts off any connection that's open too.</summary>
    public async Task StopAsync()
    {
        using var kill = Process.Start("kill", [$"{_script.Id}"]);

        // The server and every connection's process can write to its log, so it ends once the last of them is gone.
        await _script.StandardError.ReadToEndAsync().WaitAsync(Patience);
    }

    public async ValueTask DisposeAsync()
    {
        _script.Kill(entireProcessTree: true);
        await _script.WaitForExitAsync();
        _script.Dispose();
    }

    private static void SkipWithoutAServer()
    {
        if (File.Exists(Sshd))
        {
            return;
        }

        // On CI a skip would hide it if these ever stopped running, so there they fail.
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")), $"CI has no {Sshd}, so nothing tested the NAS connection.");
        Assert.Skip($"Needs OpenSSH's server, {Sshd}, which Windows doesn't have. CI runs this one, and so does WSL with openssh-server.");
    }

    private static async Task MakeKeyAsync(string type, string folder, string name, CancellationToken cancellationToken)
    {
        if (File.Exists(Path.Combine(folder, name)))
        {
            return; // made when this NAS was first started
        }

        Directory.CreateDirectory(folder);
        using var keygen = Process.Start("ssh-keygen", ["-q", "-t", type, "-N", "", "-f", Path.Combine(folder, name)]);
        await keygen.WaitForExitAsync(cancellationToken);
        Assert.Equal(0, keygen.ExitCode);
    }

    private static async Task<TestNas> RunScriptAsync(string folder, string publicKey, string? limit, CancellationToken cancellationToken)
    {
        string[] command = [ScriptFile(), folder, $"{FreePort()}", publicKey];
        var script = Process.Start(new ProcessStartInfo("sh", limit is null ? command : ["-c", $"{limit}; exec sh \"$@\"", "sh", .. command])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        }) ?? throw new InvalidOperationException("sh didn't start.");

        // The Nas section, in the braces that secrets.json has around it.
        var section = new StringBuilder("{");
        string? line;
        do
        {
            line = await script.StandardOutput.ReadLineAsync(cancellationToken);
            section.AppendLine(line);
        }
        while (line is not (null or "}"));

        using var secrets = new MemoryStream(Encoding.UTF8.GetBytes(section.Append('}').ToString()));
        var settings = new ConfigurationBuilder().AddJsonStream(secrets).Build().GetSection(NasOptions.SectionName).Get<NasOptions>();
        return new(script, settings ?? new(), Path.Combine(folder, "files"));
    }

    // The folder the solution is in, up from the one the tests were built into.
    private static string ScriptFile()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "Rewind.slnx")))
        {
            folder = Path.GetDirectoryName(folder) ?? throw new DirectoryNotFoundException("The tests aren't inside the repo.");
        }

        return Path.Combine(folder, "tools", "test-nas.sh");
    }

    // A port that nothing on this PC is using.
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
