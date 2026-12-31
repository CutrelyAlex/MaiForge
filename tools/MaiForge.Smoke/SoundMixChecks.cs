// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using MaiForge.Core;
using MaiForge.Desktop;
using MaiForge.Simai;
using WaveFileReader = NAudio.Wave.WaveFileReader;

internal partial class Program
{
    private static void CheckSoundMix()
    {
        static SimaiDifficulty Chart(string notes) =>
            SimaiDocument.Parse($"&inote_5=(120){{16}}{notes},E").Difficulties[0];
        static SoundMix Only(Cue cue)
        {
            var levels = new float[LocalMedia.Names.Length];
            levels[(int)cue] = 1;
            return new(1, 0, cue == Cue.Answer ? 0 : 1, cue == Cue.Answer ? 1 : 0, levels);
        }
        static byte[] Render(SimaiDifficulty chart, SoundMix mix, double start = 0, double loopEnd = 0, AudioTrack? track = null)
        {
            var stream = new Transport.PreviewStream(track, chart, start, 1, mix, false, 0,
                start, loopEnd, TimeSignature.CommonTime);
            var pcm = new byte[AudioTrack.Rate * 4 * 2];
            stream.Read(pcm, 0, pcm.Length);
            return pcm;
        }
        static (int peak, int clipped) Measure(byte[] audio)
        {
            int peak = 0, clipped = 0;
            foreach (short sample in MemoryMarshal.Cast<byte, short>(audio))
            {
                peak = Math.Max(peak, Math.Abs((int)sample));
                if (sample is short.MinValue or short.MaxValue) clipped++;
            }
            return (peak, clipped);
        }

        var hold = Only(Cue.TouchHold) with { Notes = .45f };
        var single = Render(Chart("Ch[4:4]"), hold);
        var overlap = Chart("A1h[4:1]/A2h[4:2]/A3h[4:3]/A4h[4:4],B1h[4:2],B2h[4:2]");
        var many = Render(overlap, hold);
        var burst = Chart(string.Join(',', Enumerable.Repeat("1bx/2bx/A1f/B2f/3b-7[4:1]b", 16)));
        var chord = Render(burst, SoundMix.Default);
        Console.WriteLine($"Peak / full-scale samples: single {Measure(single)}, overlapping {Measure(many)}, mixed {Measure(chord)}");
        if (Measure(single).peak == 0 || !single.SequenceEqual(many))
            throw new Exception("Overlapping risers must match one continuous TouchHold");
        var loop = Render(overlap, hold, .25, .75);
        for (int i = 0; i < 4; i++)
            if (!loop.AsSpan(i * 96000, 96000).SequenceEqual(single.AsSpan(48000, 96000)))
                throw new Exception("Seeking or looping restarted or stacked a riser");
        var maximum = SoundMix.Default with { Notes = 1, Answer = 1, Music = 1 };
        if (Measure(chord).clipped != 0 || Measure(chord).peak == 0 || Measure(Render(burst, maximum)).clipped != 0)
            throw new Exception("Mixed cues overloaded or muted the effects bus");

        var pulses = new byte[chord.Length];
        var signal = MemoryMarshal.Cast<byte, short>(pulses.AsSpan());
        for (int i = 0; i < signal.Length; i += 960) { signal[i] = 2000; signal[i + 1] = -2000; }
        var track = new AudioTrack("pulses", pulses, []);
        if (!Render(burst, ExportRange.Original, track: track).SequenceEqual(pulses) ||
            Measure(Render(burst, maximum with { Master = 0 }, track: track)).peak != 0)
            throw new Exception("Muted cues changed music or master mute leaked audio");
        var mixed = MemoryMarshal.Cast<byte, short>(Render(burst, SoundMix.Default with { Music = 1 }, track: track));
        var cues = MemoryMarshal.Cast<byte, short>(chord);
        for (int i = 0; i < signal.Length; i++)
            if (Math.Abs(mixed[i] - cues[i] - signal[i]) > 1) throw new Exception("Music gain changed during limiting");

        foreach (var (cue, note) in new[] { (Cue.Answer, "1"), (Cue.Tap, "1"), (Cue.Touch, "A1"),
            (Cue.Break, "1b"), (Cue.BreakAccent, "1b"), (Cue.Ex, "1x"), (Cue.Firework, "B2f"),
            (Cue.Slide, "1-5[4:1]"), (Cue.BreakSlideStart, "1-5[4:1]b"), (Cue.BreakSlideEnd, "1-5[4:1]b") })
        {
            var sample = MemoryMarshal.AsBytes(LocalMedia.Sample(cue).AsSpan());
            var repeated = Render(Chart($"{note},{note},{note}"), Only(cue));
            int offset = (cue switch { Cue.Slide or Cue.BreakSlideStart => 24000, Cue.BreakSlideEnd => 48000, _ => 0 }) + 12000;
            if (sample.Length == 0 || !repeated.AsSpan(offset * 4, 4800 * 4).SequenceEqual(sample[..(4800 * 4)]))
                throw new Exception($"Repeated {cue} should retain the new attack without summing old tails");
        }
        var path = Path.Combine(Path.GetTempPath(), $"maiforge-mix-{Guid.NewGuid():N}.wav");
        try
        {
            Transport.WriteMix(path, null, burst, 2, SoundMix.Default, default);
            using var reader = new WaveFileReader(path);
            var pcm = new byte[reader.Length];
            reader.ReadExactly(pcm);
            if (!pcm.SequenceEqual(chord)) throw new Exception("Export and preview PCM differ");
        }
        finally { File.Delete(path); }
    }
}
