namespace Rewind.Core.CloseOut;

/// <summary>When the last NAS copy was, and whether that's too long ago.</summary>
/// <param name="DoneAt">
/// When the last copy that put everything on the NAS was done, in UTC (DATA-8). Null when there's been none yet, and
/// when the record of it can't be read.
/// </param>
/// <param name="IsLate">
/// Whether someone should look at the NAS: there's been no copy yet, or the last was more than 14 days ago. At exactly
/// 14 days it isn't late.
/// </param>
public sealed record NasCopyAge(DateTime? DoneAt, bool IsLate);
