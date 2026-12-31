using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace Rewind.Core.Devices;

/// <summary>
/// Our real NAS, over SFTP. Only this class knows SSH.NET, whose failures leave it as an answer or in a
/// <see cref="NasException"/>. It trusts one machine (SEC-4): the one whose Ed25519 host key has the fingerprint in
/// <see cref="NasOptions"/>, checked on every connection before the register's own key is offered. That key is the file
/// <see cref="KeyFileName"/> in the keys folder, read each time it's needed, so Rewind starts without one.
/// </summary>
public sealed partial class SftpNas(
    IOptions<NasOptions> options,
    IOptions<RewindPaths> paths,
    ILogger<SftpNas> logger) : INas
{
    /// <summary>The file in the keys folder with the register's private key for the NAS: C:\Rewind\keys\nas.</summary>
    public const string KeyFileName = "nas";

    private const string HostKeyAlgorithm = "ssh-ed25519";

    private readonly NasOptions _nas = options.Value;
    private readonly string _keyFile = Path.Combine(paths.Value.Keys, KeyFileName);

    /// <summary>
    /// How long any one wait for the NAS may last: 5 seconds, since a clerk is waiting for Close Out's checklist. The
    /// tests set a shorter one.
    /// </summary>
    public TimeSpan WaitLimit { get; init; } = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public Task<NasAnswer> ConnectAsync(CancellationToken cancellationToken) =>
        // On the thread pool: most of SSH.NET's connecting is synchronous, and the screens' thread would stop with it.
        Task.Run(() => SignInAsync(cancellationToken), cancellationToken);

    private async Task<NasAnswer> SignInAsync(CancellationToken cancellationToken)
    {
        if (!_nas.IsSetUp)
        {
            return new(NasStatus.NotSetUp);
        }

        using var key = ReadKey();
        if (key is null)
        {
            return new(NasStatus.NotLetIn);
        }

        var client = NewClient(key);
        string? shown = null; // the fingerprint of the host key the machine shows
        client.HostKeyReceived += (_, hostKey) =>
        {
            shown = hostKey.FingerPrintSHA256;
            hostKey.CanTrust = shown == _nas.HostKeySha256; // SEC-4. SSH.NET trusts any machine unless it's told not to.
        };

        try
        {
            await client.ConnectAsync(cancellationToken);
            return new(NasStatus.Connected, new Connection(client));
        }
        catch (Exception e) // GEN-7: any kind, since SSH.NET throws many for a machine that talks nonsense
        {
            client.Dispose();
            cancellationToken.ThrowIfCancellationRequested(); // once the caller has cancelled, a failure is its cancel
            return new(WhyNot(e, shown));
        }
    }

    // The register's private key, or null when there isn't one Rewind can use.
    private PrivateKeyFile? ReadKey()
    {
        try
        {
            return new(_keyFile);
        }
        catch (Exception e) // SSH.NET throws many kinds for a file that isn't a key, or is part of one
        {
            LogNoKey(logger, e, _keyFile);
            return null;
        }
    }

    private SftpClient NewClient(PrivateKeyFile key)
    {
        var client = new SftpClient(_nas.Host, _nas.Port, _nas.User, key) { OperationTimeout = WaitLimit };
        client.ConnectionInfo.Timeout = WaitLimit;

        // The NAS has RSA and ECDSA host keys too, each with a fingerprint of its own, and shows the one it's asked for.
        var hostKeys = client.ConnectionInfo.HostKeyAlgorithms;
        foreach (var other in hostKeys.Keys.Where(name => name != HostKeyAlgorithm).ToList())
        {
            hostKeys.Remove(other);
        }

        return client;
    }

    // Logs why Rewind isn't connected, and returns the answer for it.
    private NasStatus WhyNot(Exception failure, string? shown)
    {
        switch (failure)
        {
            case SshAuthenticationException:
                LogNotLetIn(logger, failure, _nas.Host, _nas.User, _keyFile);
                return NasStatus.NotLetIn;

            // SSH.NET has one reason for a host key we refuse and for none to refuse: the machine has no key of the one kind
            // it's asked for, shows a copy of one that it can't sign with, or no longer shares a way to connect with Rewind,
            // as our own NAS could after an upgrade.
            case SshConnectionException { DisconnectReason: DisconnectReason.KeyExchangeFailed } when shown is null:
                LogNoHostKey(logger, failure, _nas.Host);
                return NasStatus.NotOurNas;

            case SshConnectionException { DisconnectReason: DisconnectReason.KeyExchangeFailed }:
                LogNotOurNas(logger, failure, _nas.Host, shown, _nas.HostKeySha256);
                return NasStatus.NotOurNas;

            default:
                LogNoAnswer(logger, failure, _nas.Host, _nas.Port);
                return NasStatus.NoAnswer;
        }
    }

    // Warnings (OBS-3): handled, and Rewind goes on, but nothing reaches the NAS until someone sees to it.
    [LoggerMessage(Level = LogLevel.Warning, Message = "No answer from the NAS at {Host}, port {Port}")]
    private static partial void LogNoAnswer(ILogger logger, Exception exception, string host, int port);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The machine at {Host} isn't our NAS: its host key's fingerprint is {Shown}, and Nas:HostKeySha256 is {Ours}")]
    private static partial void LogNotOurNas(ILogger logger, Exception exception, string host, string shown, string ours);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The machine at {Host} didn't prove it's our NAS, so Rewind didn't sign in")]
    private static partial void LogNoHostKey(ILogger logger, Exception exception, string host);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The NAS at {Host} didn't let {User} in with the key in {KeyFile}")]
    private static partial void LogNotLetIn(ILogger logger, Exception exception, string host, string user, string keyFile);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't sign in to the NAS: {KeyFile} is missing, can't be read or isn't a private key")]
    private static partial void LogNoKey(ILogger logger, Exception exception, string keyFile);

    // An open connection. Its calls run on the thread pool, as connecting does.
    private sealed class Connection(SftpClient client) : INasConnection
    {
        public Task<IReadOnlyList<NasFile>> ListFilesAsync(string folder, CancellationToken cancellationToken) =>
            Task.Run(() => ListAsync(folder, cancellationToken), cancellationToken);

        public Task PutAsync(string file, string path, CancellationToken cancellationToken) =>
            Task.Run(() => ReadAndUploadAsync(file, path, cancellationToken), cancellationToken);

        public Task DeleteAsync(string path, CancellationToken cancellationToken) =>
            Task.Run(() => RemoveAsync(path, cancellationToken), cancellationToken);

        // SSH.NET says goodbye first, which takes a second with a NAS that no longer answers.
        public ValueTask DisposeAsync() => new(Task.Run(client.Dispose));

        private async Task<IReadOnlyList<NasFile>> ListAsync(string folder, CancellationToken cancellationToken)
        {
            try
            {
                return await client.ListDirectoryAsync(folder, cancellationToken)
                    .Where(entry => entry.IsRegularFile) // it lists . and .. too, and the folders
                    .Select(entry => new NasFile(entry.Name, entry.Length))
                    .ToListAsync(cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException) // SSH.NET throws more kinds than its own
            {
                throw new NasException($"The NAS didn't list {folder}.", e);
            }
        }

        private async Task ReadAndUploadAsync(string file, string path, CancellationToken cancellationToken)
        {
            // Read before the try: a file of ours that can't be read is no fault of the NAS's, so it throws.
            var bytes = await File.ReadAllBytesAsync(file, cancellationToken);
            try
            {
                await UploadAsync(bytes, path, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException) // as in ListAsync
            {
                throw new NasException($"The NAS didn't take {path}.", e);
            }
        }

        private async Task UploadAsync(byte[] bytes, string path, CancellationToken cancellationToken)
        {
            var partial = path + WholeFile.PartialExtension;
            var upload = await client.OpenAsync(partial, FileMode.Create, FileAccess.Write, cancellationToken);
            try
            {
                // This waits for the NAS's answer to each piece before it sends the next. SftpClient's UploadFile doesn't,
                // so a NAS that goes silent leaves it sending until the network takes no more, and that wait has no limit.
                await upload.WriteAsync(bytes, cancellationToken);

                // SSH.NET holds back the last piece, which is all of a file under 32 KB. Left for the close to send, it
                // would go with no token, and a silent NAS would be waited for twice: for the piece, then for the close.
                await upload.FlushAsync(cancellationToken);
                await upload.DisposeAsync(); // closes it. Not in a finally, where a silent NAS would be waited for twice more.
                client.RenameFile(partial, path, isPosix: true); // SFTP's own rename never replaces a file
            }
            catch (SftpException)
            {
                // The NAS said no, so it's still there to be asked. What went up is taken away again (ADR-0013), and a full
                // NAS has its room back once the connection closes.
                await client.DeleteFileAsync(partial, cancellationToken);
                throw;
            }
        }

        private async Task RemoveAsync(string path, CancellationToken cancellationToken)
        {
            try
            {
                await client.DeleteFileAsync(path, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException) // as in ListAsync
            {
                throw new NasException($"The NAS didn't delete {path}.", e);
            }
        }
    }
}
