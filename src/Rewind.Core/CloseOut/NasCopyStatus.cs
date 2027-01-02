namespace Rewind.Core.CloseOut;

/// <summary>Whether the NAS has every backup, the phone app and its catalog now, and if not, why (NET-12).</summary>
public enum NasCopyStatus
{
    /// <summary>
    /// The NAS was given what it was missing, and has every backup, the phone app and the whole phone catalog now. It
    /// may still have thumbnails that catalog.json doesn't name, when they couldn't be deleted, and the app it had
    /// before, when there was none here to send.
    /// </summary>
    Copied,

    /// <summary>The settings name no NAS, so there was nothing to copy to.</summary>
    NotSetUp,

    /// <summary>Nothing answered as an SFTP server in time, such as when the NAS is off or unplugged. Nothing was sent.</summary>
    NoAnswer,

    /// <summary>A machine answered, but it didn't prove that it's our NAS (SEC-4). Nothing was sent.</summary>
    NotOurNas,

    /// <summary>The NAS doesn't know the register's key, or there's no key to offer it. Nothing was sent.</summary>
    NotLetIn,

    /// <summary>
    /// The NAS went away, stopped answering or refused something before Rewind knew that catalog.json was up. What was
    /// sent by then stays there, and the next copy sends the rest. No thumbnail was deleted, so the catalog.json that's
    /// there still has every picture it names.
    /// </summary>
    StoppedPartway,
}
