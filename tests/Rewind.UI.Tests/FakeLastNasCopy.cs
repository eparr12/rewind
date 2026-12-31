using Rewind.Core.CloseOut;

namespace Rewind.UI.Tests;

/// <summary>
/// The last NAS copy as the status bar's tests set it up (TEST-5): what the bar's read answers, or throws, and the news
/// of a copy, which the test raises by hand.
/// </summary>
internal sealed class FakeLastNasCopy : ILastNasCopy
{
    public event Action? Copied;

    /// <summary>What a read answers: when the last copy was and whether it's late, or null with no NAS set up.</summary>
    public NasCopyAge? Age { get; set; }

    /// <summary>What a read throws instead of answering, such as a fault in Core.</summary>
    public Exception? Failure { get; set; }

    /// <summary>How many times it's been read.</summary>
    public int Reads { get; private set; }

    /// <summary>
    /// Whether it was ever read with nobody listening for copies. One recorded during such a read would never be shown.
    /// </summary>
    public bool WasReadUnheard { get; private set; }

    /// <summary>Whether anything still listens for copies, such as a status bar that never stopped.</summary>
    public bool IsListenedTo => Copied is not null;

    public NasCopyAge? Read()
    {
        Reads++;
        WasReadUnheard |= !IsListenedTo;
        return Failure is null ? Age : throw Failure;
    }

    /// <summary>Raises the news of a copy, as Close Out's would come once it's recorded.</summary>
    public void Copy() => Copied?.Invoke();

    /// <summary>
    /// Takes the listeners there are now, for news of a copy recorded just before one of them stopped listening, which
    /// reaches that listener after it stopped.
    /// </summary>
    public Action RaisedBeforeStopping()
    {
        var listeners = Copied;
        return () => listeners?.Invoke();
    }
}
