// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using MaiForge.Desktop;
using MaiForge.Simai;
using SkiaSharp;

internal partial class Program
{
    private static void CheckFrameRanges()
    {
        var chart = SimaiDocument.Parse("&inote_5=(150){16}1h[4:4],2,3,4,5-8[4:4],6,7,8,D1f,E").Difficulties[0];
        var notes = chart.Notes.ToArray();
        (notes[1], notes[6]) = (notes[6], notes[1]);
        foreach (var sequence in new[] { notes, Array.Empty<MaiForge.Core.SimaiNote>() })
        {
            var scene = new Scene(chart with { Notes = sequence });
            for (int i = 25; i >= -5; i--)
            {
                double start = i / 10d;
                foreach (double end in new[] { start, start + .3, start + 5 })
                {
                    var expected = sequence.Where(n => (double)n.TimeSeconds <= end && (double)n.EndSeconds >= start);
                    var actual = scene.Candidates(start, end).ToArray().Select(v => v.Note)
                        .Where(n => (double)n.TimeSeconds <= end && (double)n.EndSeconds >= start);
                    if (!actual.SequenceEqual(expected)) throw new Exception("Clipped or reordered note on seek");
                }
            }
        }
    }

    // Offline raster benchmark. Compare identical samples across builds, not monitor FPS.
    private static void BenchmarkFrames(string file)
    {
        var doc = SimaiDocument.FromBytes(File.ReadAllBytes(file), (_, ex) => throw ex);
        var chart = doc.Difficulties.MaxBy(d => d.Notes.Count)!;
        var scene = new Scene(chart);
        var report = MuriAnalysis.Run(scene, true, true);
        using var art = new Artwork();
        art.LoadSkin(LocalMedia.Installed("默认"));
        using var bitmap = new SKBitmap(600, 600);
        using var canvas = new SKCanvas(bitmap);
        using var ink = new Ink(canvas);
        Display[] displays = [new(), new(Speed: 1, TouchSpeed: 1, StarLead: 3), new(StarLead: -1)];
        void Draw(int frame)
        {
            canvas.Clear();
            Playfield.DrawNotes(ink, 600, 600, scene, scene.End * (frame % 300) / 300,
                displays[frame % 3], art, hidden: n => n.Token == "1x", judgement: report);
            canvas.Flush();
        }

        for (int i = 0; i < 300; i++) Draw(i);
        long[] ticks = new long[900];
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < ticks.Length; i++)
        {
            long then = Stopwatch.GetTimestamp();
            Draw(i);
            ticks[i] = Stopwatch.GetTimestamp() - then;
        }
        long bytes = (GC.GetAllocatedBytesForCurrentThread() - start) / ticks.Length;
        Array.Sort(ticks);
        uint check = 0;
        for (int i = 0; i < 300; i++)
        {
            Draw(i);
            foreach (var b in bitmap.GetPixelSpan()) check = unchecked(check * 31 + b);
        }
        Console.WriteLine($"{chart.Notes.Count} notes, 900 frames, median {ticks[450] * 1000d / Stopwatch.Frequency:F3} ms, " +
            $"p95 {ticks[855] * 1000d / Stopwatch.Frequency:F3} ms, {bytes} bytes/frame, pixels {check:X8}");
    }
}
