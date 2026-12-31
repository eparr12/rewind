namespace Rewind.Core.Devices;

/// <summary>
/// Which machine is our NAS, and how Rewind signs in to it (NET-11). None of these is a secret, but appsettings.json is
/// in a public repo, so the register keeps them in keys\secrets.json, beside TMDB's token. The register's private key
/// isn't a setting: it's the file <see cref="SftpNas.KeyFileName"/> in the keys folder.
/// </summary>
public sealed class NasOptions
{
    /// <summary>The settings section these options are read from.</summary>
    public const string SectionName = "Nas";

    // SHA-256's 32 bytes in base64, without the = that pads them to 44.
    private const int FingerprintLength = 43;

    /// <summary>
    /// The NAS's name or address, such as 192.0.2.10. Empty until the Store Manager sets it up, which is allowed: only
    /// the copy to the NAS needs one (GEN-7). With Paths:Root anywhere but C:\Rewind it has to be this PC, so a test never
    /// copies to the store's NAS (ADR-0020).
    /// </summary>
    public string Host { get; set; } = "";

    /// <summary>
    /// The fingerprint of the NAS's Ed25519 host key, which is how Rewind knows our NAS from any other machine (SEC-4):
    /// what ssh-keygen -l shows for it, without the "SHA256:" in front.
    /// </summary>
    public string HostKeySha256 { get; set; } = "";

    /// <summary>The port the NAS's SFTP server listens on.</summary>
    public int Port { get; set; } = 22;

    /// <summary>The NAS's account for Rewind, which is SFTP-only and locked into its own folder (SEC-3).</summary>
    public string User { get; set; } = "rewind-upload";

    /// <summary>Whether there's a NAS to connect to. The other settings only matter when there is.</summary>
    public bool IsSetUp => !string.IsNullOrWhiteSpace(Host);

    /// <summary>
    /// Whether the host is this PC, where tools/test-nas.sh runs a NAS to test against: 127.0.0.1, ::1 or localhost, and
    /// no other way of writing it.
    /// </summary>
    public bool IsThisPc => Host is "127.0.0.1" or "::1" || string.Equals(Host, "localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether this could be a host key's fingerprint: 43 characters of base64, with no "SHA256:" in front. Whether it's
    /// our NAS's, only connecting can say.
    /// </summary>
    public static bool IsFingerprint(string? fingerprint) =>
        fingerprint?.Length == FingerprintLength && fingerprint.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/');
}
