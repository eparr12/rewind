using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rewind.Core.Devices;

namespace Rewind.Core.CloseOut;

/// <summary>
/// Remembers when the last copy that put everything on the NAS was done, in a file of its own, outbox\last-nas-copy.txt
/// (ADR-0021). The file holds that one time, in UTC to the second, such as 2026-10-24T02:15:00Z. Close Out records each
/// copy with <see cref="RecordAsync"/>, and the status bar reads the last as <see cref="ILastNasCopy"/>. The file never
/// leaves the register: of the outbox, only catalog.json and the thumbnails it names go to the NAS, and
/// <see cref="PhoneCatalog"/> tidies only the thumbs folder. Nothing records a copy until Close Out makes one (Build
/// Plan 7.2).
/// </summary>
public sealed partial class LastNasCopy(
    IOptions<NasOptions> nas,
    IOptions<RewindPaths> paths,
    TimeProvider time,
    ILogger<LastNasCopy> logger) : ILastNasCopy
{
    private const string FileName = "last-nas-copy.txt";

    // UTC to the second, ending in Z, as catalog.json's generatedAt is written.
    private const string DoneAtFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    // Longer ago than this is late (ADR-0021).
    private static readonly TimeSpan LateAfter = TimeSpan.FromDays(14);

    private readonly NasOptions _nas = nas.Value;
    private readonly string _outbox = paths.Value.Outbox;
    private readonly string _file = Path.Combine(paths.Value.Outbox, FileName);

    /// <inheritdoc />
    public event Action? Copied;

    /// <inheritdoc />
    public NasCopyAge? Read()
    {
        if (!_nas.IsSetUp)
        {
            return null;
        }

        // It goes by the register's clock, as ADR-0014's rule for a night does. So a copy from after now, such as when
        // the clock has been set back since, isn't late.
        var doneAt = ReadDoneAt();
        return new(doneAt, IsLate: doneAt is null || time.GetUtcNow().UtcDateTime - doneAt > LateAfter);
    }

    /// <summary>
    /// Records that a copy that put everything on the NAS is done, at the clock's time, in place of the one before it,
    /// and then raises <see cref="Copied"/>. A listener that throws is logged as an error, and neither fails the record
    /// nor keeps the news from the others. A file that can't be written throws, for the caller to log (OBS-4), and so
    /// does a cancel: the copy before is then still the last on record, and nothing is raised.
    /// </summary>
    public async Task RecordAsync(CancellationToken cancellationToken)
    {
        var doneAt = time.GetUtcNow().ToString(DoneAtFormat, CultureInfo.InvariantCulture); // NET-8
        Directory.CreateDirectory(_outbox);
        await WholeFile.WriteAsync(_file, Encoding.UTF8.GetBytes(doneAt), cancellationToken);
        RaiseCopied();
    }

    // When the last copy was done, or null for none on record.
    private DateTime? ReadDoneAt()
    {
        string text;
        try
        {
            text = File.ReadAllText(_file);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // No copy yet, so there's nothing to warn about. File.Exists wouldn't do instead: it says the same of a
            // file it isn't allowed to look at.
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogNotRead(logger, e, _file);
            return null;
        }

        // Trimmed, since a file written by hand usually ends in a line break.
        if (DateTime.TryParseExact(text.Trim(), DoneAtFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var doneAt))
        {
            return doneAt;
        }

        LogNoTime(logger, _file);
        return null;
    }

    // Each listener on its own, as Backups does. The copy is on the NAS and recorded by now, and a done outcome stays
    // done (NET-7's reasoning), so a listener that throws can't fail it.
    private void RaiseCopied()
    {
        foreach (var listener in Delegate.EnumerateInvocationList(Copied))
        {
            try
            {
                listener();
            }
            catch (Exception e) // GEN-7: the copy is recorded, whatever a listener does with the news
            {
                LogListenerFailed(logger, e);
            }
        }
    }

    // Warnings (OBS-3): handled, since the read answers no copy yet, but the NAS may well have one.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read {File}, such as when another program has it open, so Rewind says there's no NAS copy yet, though there may have been one")]
    private static partial void LogNotRead(ILogger logger, Exception exception, string file);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{File} doesn't hold a time such as 2026-10-24T02:15:00Z, so Rewind says there's no NAS copy yet, though there may have been one")]
    private static partial void LogNoTime(ILogger logger, string file);

    // Error (OBS-3): a listener with a bug needs looking at, though the copy is recorded.
    [LoggerMessage(Level = LogLevel.Error, Message = "A listener threw on hearing of the new NAS copy; its time is recorded all the same")]
    private static partial void LogListenerFailed(ILogger logger, Exception exception);
}
