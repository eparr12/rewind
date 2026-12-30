namespace Rewind.Core.CloseOut;

/// <summary>
/// Word of each Close Out, for whatever comes after one, such as the TMDB refresh (ADR-0018). It's apart from
/// <see cref="ICloseOutRegister"/>, since the Store Manager screen has no use for it. <see cref="CloseOutRegister"/> is
/// the one there is.
/// </summary>
public interface ICloseOutEvents
{
    /// <summary>
    /// Raised once at the end of each Close Out, after its last step and its line in the log, whatever its steps came
    /// to. A Close Out that's cancelled or fails before the night is closed raises nothing, since nothing has happened.
    /// It comes on the thread Close Out runs on, which can be the screen's, and the checklist waits for every listener.
    /// So a listener only takes note, and does its work on a thread of its own.
    /// </summary>
    event Action? ClosedOut;
}
