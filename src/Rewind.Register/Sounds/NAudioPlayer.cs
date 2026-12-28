using Microsoft.Extensions.Logging;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Rewind.Core.Sounds;

namespace Rewind.Register.Sounds;

/// <summary>
/// Plays the register's sounds with NAudio. Every sound is mixed into one output, which opens as
/// Rewind starts and stays open. So the speakers never fall asleep, a sound starts at once, and a
/// scan beep can start while the chime is still ringing (UI-7). The WAV files ship in the app's
/// Sounds folder, one per <see cref="Sound"/>, such as Chime.wav. ADR-0017 explains the choice.
/// </summary>
/// <remarks>
/// Play is called from the renderer's thread for a dialog and from the serial reader's for a scan,
/// so it only hands the clip to the mixer. Opening the output can take half a second or more when
/// the speakers have been asleep, so the thread pool does that. It writes the log's lines about
/// each sound too: they come up on NAudio's own thread, which has the speakers to keep fed.
/// </remarks>
internal sealed partial class NAudioPlayer : ISoundPlayer, IAsyncDisposable
{
    private const string SoundsFolder = "Sounds";

    // A sound starts at the first sample louder than this share of full volume. The silence a file
    // has before that would only make its sound late.
    private const float QuietestStart = 0.01f;

    // Closing the output takes about 150 ms. If the speakers' driver hangs, Rewind closes without it.
    private static readonly TimeSpan LongestClose = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _time;
    private readonly ILogger<NAudioPlayer> _logger;
    private readonly CancellationTokenSource _closing = new();

    // Read and converted once, so a scan never waits on the disk. After that they're only ever read.
    private readonly Dictionary<Sound, float[]> _clips;

    // Held while a sound is mixed in or one output takes over from another, never while one opens
    // or closes.
    private readonly Lock _gate = new();
    private SoundOutput _output;
    private Task _playing = Task.CompletedTask;

    // 1 from a failure until a sound plays to its end. Only the first failure is a warning, and
    // the rest are logged at Debug, so a night without speakers writes two lines at the usual
    // level instead of one per scan, and Debug still has every one.
    private int _failing;

    public NAudioPlayer(TimeProvider time, ILogger<NAudioPlayer> logger)
    {
        _time = time;
        _logger = logger;
        _clips = LoadClips(logger);
        _output = Open();
    }

    public void Play(Sound sound)
    {
        if (!_clips.TryGetValue(sound, out var clip))
        {
            return; // no file for this sound, which LoadClips logged
        }

        var asked = _time.GetTimestamp();
        lock (_gate)
        {
            if (_closing.IsCancellationRequested || TryAdd())
            {
                return;
            }

            // The output is over, such as because the speakers were unplugged. A new one opens
            // whichever speakers are the default by now, so speakers plugged in mid-evening need no
            // restart (GEN-7, HW-4). With still no speakers, this sound is dropped along with it.
            _output = Open();
            TryAdd();
        }

        bool TryAdd() => _output.TryAdd(clip, ahead => Started(sound, asked, ahead));
    }

    /// <summary>
    /// Closes the output. The host does this as Rewind ends, once the window is gone, so the clerk
    /// never waits for it.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _closing.Cancel();
        }

        // Main waits for this on the WinForms thread, so it can't need that thread to finish. Running
        // out of time would throw, but by then there's nothing left to do about a driver that hangs.
        await _playing.WaitAsync(LongestClose, _time).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _closing.Dispose();
    }

    private SoundOutput Open()
    {
        var output = new SoundOutput(_time, Played);
        _playing = Task.Run(() => PlayUntilOverAsync(output));
        return output;
    }

    // An output's whole life. An exception that got past this would fault a Task that nobody
    // awaits, unseen (OBS-4). GEN-7: a sound is never worth stopping a sale.
    private async Task PlayUntilOverAsync(SoundOutput output)
    {
        await using (output)
        {
            try
            {
                await output.PlayAsync(_closing.Token);
            }
            catch (Exception e)
            {
                Failed(e); // before it lets go of the speakers, which a driver that hangs may never do
            }
        }
    }

    // NAudio's thread calls this and Played.
    private void Started(Sound sound, long asked, TimeSpan ahead)
    {
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            var milliseconds = (long)(_time.GetElapsedTime(asked) + ahead).TotalMilliseconds;
            _ = Task.Run(() => LogStarted(_logger, sound, milliseconds));
        }
    }

    private void Played()
    {
        if (Interlocked.Exchange(ref _failing, 0) == 1)
        {
            _ = Task.Run(() => LogPlayingAgain(_logger));
        }
    }

    private void Failed(Exception exception)
    {
        var level = Interlocked.Exchange(ref _failing, 1) == 0 ? LogLevel.Warning : LogLevel.Debug;
        LogFailed(_logger, level, exception);
    }

    private static Dictionary<Sound, float[]> LoadClips(ILogger logger)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, SoundsFolder);
        var clips = new Dictionary<Sound, float[]>();
        foreach (var sound in Enum.GetValues<Sound>())
        {
            var file = Path.Combine(folder, $"{sound}.wav");
            if (!File.Exists(file))
            {
                LogMissing(logger, sound, file);
                continue;
            }

            try
            {
                clips[sound] = ReadClip(file);
            }
            catch (Exception e) // GEN-7: whatever a broken file makes NAudio throw, Rewind starts without its sound
            {
                LogUnreadable(logger, e, sound, file);
            }
        }

        return clips;
    }

    // Any plain PCM WAV will do, mono or stereo and at any rate: this converts it to the format
    // the output mixes in, and skips the silence it starts with.
    private static float[] ReadClip(string file)
    {
        using var reader = new WaveFileReader(file);
        var source = reader.ToSampleProvider();
        if (source.WaveFormat.Channels != SoundOutput.Format.Channels)
        {
            source = source.ToStereo();
        }

        if (source.WaveFormat.SampleRate != SoundOutput.Format.SampleRate)
        {
            source = new WdlResamplingSampleProvider(source, SoundOutput.Format.SampleRate);
        }

        var samples = new List<float>();
        var buffer = new float[SoundOutput.Format.SampleRate];
        while (source.Read(buffer) is var count and > 0)
        {
            samples.AddRange(buffer.AsSpan(0, count));
        }

        // On a whole frame, or left and right would swap. A file with nothing that loud stays whole.
        var start = Math.Max(0, samples.FindIndex(sample => Math.Abs(sample) > QuietestStart));
        start -= start % SoundOutput.Format.Channels;
        return [.. samples[start..]];
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Sound} sound is off: {File} is missing")]
    private static partial void LogMissing(ILogger logger, Sound sound, string file);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Sound} sound is off: {File} can't be read")]
    private static partial void LogUnreadable(ILogger logger, Exception exception, Sound sound, string file);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The {Sound} sound started {Milliseconds} ms after it was asked for")]
    private static partial void LogStarted(ILogger logger, Sound sound, long milliseconds);

    [LoggerMessage(Message = "Sounds are off: the output to the speakers couldn't open, or stopped. The next sound opens another; until one plays, failures are logged at Debug")]
    private static partial void LogFailed(ILogger logger, LogLevel level, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sounds are playing again")]
    private static partial void LogPlayingAgain(ILogger logger);
}
