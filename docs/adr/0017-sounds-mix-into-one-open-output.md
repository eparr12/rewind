# ADR-0017: Sounds mix into one output that stays open

- **Status:** Accepted
- **Date:** 2026-12-27
- **Author:** Ethan

## Context

[ADR-0004](0004-wasapi-for-sounds.md) gave each sound its own player. It named a mixer as the next design if a player per sound ever crashed, failed the spinner's pace or made the clerk wait for a beep. It now fails the spinner's pace, on the development PC that is the register until the mini PC arrives. The speakers fall asleep when nothing plays, and each sound has to wake them for itself.

- **The Can't Decide box's ticks bunched (#125).** The box asks for one every 100 ms. In 7 of 12 spins, two to four of the first five started only 33 to 48 ms apart. After 20 seconds of quiet, the speakers took 364 to 776 ms to wake. They also dozed off inside a spin, while the first title held for 600 ms and in the long gaps before the landing, so in 10 of the 12 the last tick came 0.26 to 0.4 seconds after its movie showed. With a silent stream held open by another program, 8 more spins kept time.
- **A scan beep after a quiet stretch comes late,** for the same reason. Build Plan 3.3 puts the wait at about 600 ms once the speakers have been quiet for 15 seconds, long enough for a clerk to scan again. After 20 seconds of quiet, a loopback recording of what the speakers were sent has the beep 704 to 1,053 ms after it was asked for.

## Decision

Rewind keeps one output open and mixes every sound into it. It's still WASAPI in shared mode, through NAudio's `WasapiPlayer`, for ADR-0004's reasons.

1. **One output,** opened as Rewind starts and kept open until it closes. With nothing to play it plays silence, so the speakers stay awake.
2. **Every sound is mixed into it,** with NAudio's `MixingSampleProvider`. The five clips are read and converted once, as Rewind starts, to the mixer's one format: 48 kHz stereo in floating point. Any plain PCM WAV works, mono or stereo and at any rate.
3. **It follows the default speakers.** `WithDefaultDeviceStreamRouting` has Windows move the open output when the default changes, which answers ADR-0004's doubt about this design.
4. **Its buffer is 50 ms.** A sound waits behind whatever is already in the buffer, so NAudio's default of 200 would make every sound that late.
5. **When the output stops or can't open,** such as with no speakers at all, Rewind logs it and carries on (GEN-7), and the next sound opens a new one. An output that hasn't asked for samples in a second counts as stopped too, counting from when it starts to open. Otherwise one fault could leave Rewind silent for the rest of the night, with nothing in the log.
6. **A sound asked for while there are no speakers is skipped,** and never saved up to play later.

What callers see doesn't change: `Play` returns at once, from any thread, and never throws. In the Can't Decide box, the first title no longer holds for the speakers, so its 22 titles go by in about 3.8 seconds.

## Alternatives

- **A player per sound, with one silent output held open beside it.** It's the smaller change, and 8 spins passed with another program holding one open. But every tick would still open the speakers for itself, and there'd be two kinds of output to look after. It's the next thing to try if the mixer disappoints.
- **Another clock for the reel.** A shorter hold meets speakers that are still waking, a longer one lets them doze, and the gaps before the landing are longer than the tick.
- **Opening the output only for F3, or closing it after a quiet spell.** The first scan after a quiet stretch would still beep late.

## Consequences

Measured on the development PC with the real sound files, from a loopback recording of what its speakers were sent:

- **The spinner's ticks keep time.** In 12 spins, six after 20 seconds of quiet and six straight after another, no two of the 264 ticks came less than 100 ms apart. Each came 98 to 109 ms after the box asked for it, the first and the landing's too. Rewind's buffer is 40 to 50 ms of that, and the rest is Windows and the speakers' driver.
- **A scan beep after 20 seconds of quiet** comes 102 to 105 ms after it's asked for, where it took 704 to 1,053.
- **Silence at the start of a file comes on top.** `Tick.wav` has 122 ms of it before the click, and `Scan.wav` 55 before the beep. Trimming a file gains more than a smaller buffer would.
- **ADR-0004's stress tests pass,** all 15 processes at once: 32 clips together for 10 rounds, in 5 processes with simultaneous starts and 5 with staggered ones, and ten ticks a second for ten seconds in 5 more. Nothing crashed or stalled, and every sound finished. `Play` returned in at most 1.2 ms, after a process's first, which took up to 5 while .NET compiled it.
- **Speakers can go away and come back without a restart.** With the only ones turned off, each sound tried to open an output, failed and was skipped. The first sound after they came back began 0.4 to 0.6 seconds later, and the next ones at once. This PC has no second output, so check by ear that Rewind follows a change of speakers (TEST-9).
- **One fault now stops every sound, until the next one opens a new output.** That took 0.2 to 1 second here. With a player per sound, a fault cost only its own sound.
- **While Rewind is open, the speakers never sleep, so Windows doesn't go to sleep by itself either.** The register never sleeps anyway (the Overview's "Power"). With nothing playing, Rewind uses about half a percent more of one processor, and Windows' audio engine 2.5%.
- Wall sheet R2 is still out of date. It shows one `WaveOut` per sound.
