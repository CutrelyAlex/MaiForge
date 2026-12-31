// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using MaiForge.Core;
using MaiForge.Desktop;
using MaiForge.Simai;

internal partial class Program
{
    private static OnsetAnalysis Detect(AudioTrack track, CancellationToken cancel = default) =>
        OnsetAnalysis.Analyze(MemoryMarshal.Cast<byte, short>(track.Pcm), cancel);

    private static async Task CheckOnsets(string[] files)
    {
        var a = Pulses(150, .235);
        var b = Pulses(150, .435);
        var first = Detect(a);
        var mix = first.Blend(Detect(b));
        if (OnsetAnalysis.Analyze(new short[96000]).Select(0, 1, 8).Length != 0 ||
            first.Select(0, 16, 3).Length > 48 || first.Select(0, 16, 8).Length < 40 ||
            first.Select(1, 3, 5).Any(p => p.Seconds < 1 || p.Seconds >= 3))
            throw new Exception("Unexpected silent or out-of-range markers");
        var hits = mix.Select(0, 16, 8);
        for (int i = 0; i < 78; i++)
            if (!hits.Any(p => Math.Abs(p.Seconds - (.235 + .2 * i)) <= .01000001))
                throw new Exception("Missing blended pulse " + i + " near " + string.Join(", ",
                    hits.Where(p => Math.Abs(p.Seconds - (.235 + .2 * i)) < .25)));
        if (hits.Zip(hits.Skip(1)).Any(pair => pair.Second.Seconds - pair.First.Seconds < .039999))
            throw new Exception("Overlapping peaks");
        try { Detect(a, new CancellationToken(true)); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        Console.WriteLine("Onsets OK: silence, pulse positions, density, bounds, fusion, spacing and cancellation");
        if (files.Length == 0) return;
        var ffmpeg = await Ffmpeg.Probe(files[0], ToolSource.Selected, default);
        var audio = await AudioTrack.Load(files[1], ffmpeg);
        var timer = Stopwatch.StartNew();
        var analysis = Detect(audio);
        Console.WriteLine($"Audio {audio.Duration:F2}s, onset analysis {timer.ElapsedMilliseconds}ms");
        var doc = SimaiDocument.FromBytes(File.ReadAllBytes(files[2]));
        foreach (var chart in doc.Difficulties.Where(c => c.Level is "14+" or "14.7" or "14.8" or "14.9"))
        {
            var heads = chart.Notes.Where(n => !n.Mine && !n.IsFakeHead && !Notation.Flags(n.Token).HasFlag(NoteFlags.Headless))
                .Select(n => (double)decimal.Round(n.TimeSeconds, 5)).Distinct().Order().ToArray();
            if (heads.Length < 2) continue;
            double lo = heads[0] + (heads[^1] - heads[0]) * .25;
            var target = heads.Where(t => t >= lo).ToArray();
            foreach (int rate in new[] { 5, 8 })
            {
                var peaks = analysis.Select(lo, heads[^1] + .025, rate);
                int count = 0, i = 0;
                foreach (var p in peaks)
                {
                    while (i < target.Length && p.Seconds > target[i] + .02500001) i++;
                    if (i < target.Length && p.Seconds >= target[i] - .02500001) { i++; count++; }
                }
                Console.WriteLine($"{chart.Level} {rate}/s: {count}/{target.Length} with {peaks.Length} peaks, F1 {200d * count / (target.Length + peaks.Length):F2}%");
            }
        }
    }
}
