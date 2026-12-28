using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Rewind.Register.Sounds;

/// <summary>
/// One output to whichever speakers are the default. It plays what's mixed into it, and silence in
/// between, so the speakers stay awake. <see cref="NAudioPlayer"/> opens one as Rewind starts, and
/// another only when that one is over (ADR-0017).
/// </summary>
/// <remarks>
/// NAudio reads it about every 10 ms, on a thread of its own that must never wait: the speakers
/// have at most 50 ms in hand. Any thread may call the rest, but only one at a time may call
/// <see cref="TryAdd"/>, which <see cref="NAudioPlayer"/>'s lock sees to.
/// </remarks>
/// <param name="time">The clock that says how long it's been quiet (NET-8).</param>
/// <param name="played">Called on NAudio's thread each time a sound has played to its end.</param>
internal sealed class SoundOutput(TimeProvider time, Action played) : ISampleProvider, IAsyncDisposable
{
    // Windows mixes at this rate on most PCs, so it has nothing left to convert.
    private const int SampleRate = 48_000;
    private const int Channels = 2;

    // A sound waits behind whatever is already in the buffer, so NAudio's usual 200 would make
    // every sound that late.
    private const int BufferMilliseconds = 50;

    /// <summary>
    /// The one format sounds are mixed in. It's floating point, so loud ones can overlap without
    /// clipping.
    /// </summary>
    public static readonly WaveFormat Format = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);

    // A driver that hangs doesn't say so: it only stops asking for samples. Without a limit, one hang
    // could leave Rewind silent for the rest of the night, with nothing in the log. Until an output has
    // asked at all, it's still opening, and speakers that are only slow to wake need longer.
    private static readonly TimeSpan LongestQuiet = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestOpening = TimeSpan.FromSeconds(5);

    private readonly MixingSampleProvider _mixer = new(Format) { ReadFully = true }; // silence when there's nothing to mix

    // Done once this output is over: without an error when it was cancelled, and with one when it
    // couldn't open, stopped by itself or went quiet.
    private readonly TaskCompletionSource _over = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly HashSet<float[]> _waiting = []; // the sounds asked for before it opened; only TryAdd uses it
    private Task _opening = Task.CompletedTask;
    private WasapiPlayer? _player;
    private long _lastAsked = time.GetTimestamp(); // for samples, or when it started to open
    private bool _asked; // whether it ever has

    WaveFormat ISampleProvider.WaveFormat => Format;

    /// <summary>
    /// Opens the output and plays until it's cancelled. If it's over before that, this throws the
    /// reason, such as that there are no speakers.
    /// </summary>
    public async Task PlayAsync(CancellationToken cancellationToken)
    {
        using var cancelled = cancellationToken.Register(() => _over.TrySetResult());

        // On a thread it can keep: NAudio takes no token, and a driver can hang while it opens too.
        _opening = Task.Run(OpenAsync, CancellationToken.None);
        await _over.Task;
    }

    /// <summary>
    /// Mixes a sound in, to start with the next samples NAudio asks for. While the output is still
    /// opening, the sound waits for the first ones, and asking for it again adds nothing.
    /// </summary>
    /// <param name="clip">The sound's samples, in <see cref="Format"/>.</param>
    /// <param name="started">
    /// Called on NAudio's thread as the sound goes into the buffer, with how much is ahead of it there.
    /// </param>
    /// <returns>False when this output is over, so the sound needs another.</returns>
    public bool TryAdd(float[] clip, Action<TimeSpan> started)
    {
        // _asked first, because Read sets it last. The other way round, NAudio's first read could come
        // in between, and a slow opening would look like a hang.
        var asked = Volatile.Read(ref _asked);
        var quiet = time.GetElapsedTime(Volatile.Read(ref _lastAsked));
        if (quiet >= (asked ? LongestQuiet : LongestOpening))
        {
            _over.TrySetException(new TimeoutException($"The output hasn't asked for samples in {quiet.TotalSeconds:F1} seconds."));
        }

        if (_over.Task.IsCompleted)
        {
            return false;
        }

        // Whatever waits for it to open starts at the same instant, so each sound waits only once.
        // Otherwise a spin's ticks would pile up and all come out as one loud one.
        if (asked || _waiting.Add(clip))
        {
            _mixer.AddMixerInput(new PlayingClip(clip, () => started(_player?.CurrentLatency ?? TimeSpan.Zero)));
        }

        return true;
    }

    /// <summary>Lets go of the speakers. Whatever was mixed in and hasn't played yet never does.</summary>
    public async ValueTask DisposeAsync()
    {
        _mixer.RemoveAllMixerInputs();
        await _opening; // it never throws, and until it's done there may be a player still to come
        if (_player is not null)
        {
            await _player.DisposeAsync();
        }
    }

    int ISampleProvider.Read(Span<float> buffer)
    {
        // It hung and came back by itself, so whatever was asked for meanwhile is too late to play
        // now. One that was only slow to open still plays what waited for it.
        if (_asked && time.GetElapsedTime(_lastAsked) >= LongestQuiet)
        {
            _mixer.RemoveAllMixerInputs();
        }

        Volatile.Write(ref _lastAsked, time.GetTimestamp());
        Volatile.Write(ref _asked, true); // last: TryAdd says why
        return _mixer.Read(buffer);
    }

    private async Task OpenAsync()
    {
        try
        {
            _player = await new WasapiPlayerBuilder()
                .WithDefaultDeviceStreamRouting() // Windows moves it when other speakers become the default (HW-4)
                .WithLatency(BufferMilliseconds)
                .BuildAsync();
            _player.PlaybackStopped += (_, e) =>
                _over.TrySetException(e.Exception ?? new InvalidOperationException("The output stopped without saying why."));
            _mixer.MixerInputEnded += (_, _) => played();
            _player.Init(this);
            _player.Play();
        }
        catch (Exception e) // PlayAsync throws it on
        {
            _over.TrySetException(e);
        }
    }

    // One sound on its way through the mixer, which drops it once it has no more to give.
    private sealed class PlayingClip(float[] clip, Action started) : ISampleProvider
    {
        private int _position;

        public WaveFormat WaveFormat => Format;

        public int Read(Span<float> buffer)
        {
            if (_position == 0)
            {
                started();
            }

            var count = Math.Min(buffer.Length, clip.Length - _position);
            clip.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }
    }
}
