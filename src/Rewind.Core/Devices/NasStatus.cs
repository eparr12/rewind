namespace Rewind.Core.Devices;

/// <summary>What came of connecting to the NAS.</summary>
public enum NasStatus
{
    /// <summary>It's our NAS, and it let Rewind in.</summary>
    Connected,

    /// <summary>The settings name no NAS, so there was nothing to connect to.</summary>
    NotSetUp,

    /// <summary>
    /// Nothing answered as an SFTP server in time: the NAS is off or unplugged, its address or port is wrong, or it went
    /// away while Rewind was connecting.
    /// </summary>
    NoAnswer,

    /// <summary>
    /// A machine answered, but it didn't prove that it has our NAS's Ed25519 host key, so Rewind didn't sign in. It's
    /// another machine, the NAS has been replaced, or our NAS and Rewind no longer share a way to connect, such as after
    /// an upgrade.
    /// </summary>
    NotOurNas,

    /// <summary>
    /// The NAS doesn't know the register's key, or there's no key to offer it: the key file is missing, can't be read or
    /// isn't a key.
    /// </summary>
    NotLetIn,
}
