using Rewind.Core.Devices;

namespace Rewind.Core.CloseOut;

/// <summary>
/// The last NAS copy, as the status bar shows it (OBS-6): when it was, whether that's late, and word of each new one. A
/// small file in the outbox is the record of it (ADR-0021), so nothing here waits on the NAS. <see cref="LastNasCopy"/>
/// is the one there is.
/// </summary>
public interface ILastNasCopy
{
    /// <summary>
    /// When the last copy that put everything on the NAS was done, and whether it's late by now. Null when no NAS is
    /// set up (<see cref="NasOptions.IsSetUp"/>), so there's nothing to say about one. A record that can't be read, or
    /// that holds no time, counts as no copy yet and logs a warning, so whatever shows the answer never fails over it
    /// (GEN-7).
    /// </summary>
    NasCopyAge? Read();

    /// <summary>
    /// Raised each time a copy is recorded, once its time is in the file, so <see cref="Read"/> answers it from then
    /// on. It can come on any thread, so a component moves onto its own with InvokeAsync before touching its state
    /// (UI-11).
    /// </summary>
    event Action? Copied;
}
