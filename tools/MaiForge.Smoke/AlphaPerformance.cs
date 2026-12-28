// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using MaiForge.Desktop;
using MaiForge.Simai;
using SkiaSharp;

internal partial class Program
{
    // This deliberately never opens a player, starts a download or runs the regression suite.
    private static void MeasureAlpha(string[] paths)
    {
        using var art = new Artwork();
        art.LoadSkin(LocalMedia.StartupSkin());
        using var bitmap = new SKBitmap(1920, 1080);
        using var canvas = new SKCanvas(bitmap);
        using var ink = new Ink(canvas);
        var display = new Display(Speed: 7.5, TouchSpeed: 7.5);
        void Run(byte[] bytes, string label, string? root = null)
        {
            var watch = Stopwatch.StartNew();
            var doc = SimaiDocument.FromBytes(bytes, majdataAlpha: true);
            var chart = doc.Difficulties.MaxBy(x => x.Events.Count + x.Notes.Count)!;
            double parse = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            var scene = new Scene(chart);
            double index = watch.Elapsed.TotalMilliseconds;
            art.LoadAlpha(root, Artwork.AlphaPaths(chart));
            if (art.MissingAlpha.Length != 0) Console.WriteLine("Missing: " + string.Join(",", art.MissingAlpha.Take(4)));
            var busiest = chart.Events.Where(e => !e.Name.StartsWith('@')).GroupBy(e => (int)e.Seconds)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault()?.Key ?? 0;
            void Frame(double at)
            {
                Playfield.Draw(ink, bitmap.Width, bitmap.Height, scene, at, display, art);
                canvas.Flush();
            }
            for (int i = 0; i < 6; i++) Frame(busiest + i / 60d);
            double[] frames = new double[60];
            long memory = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < frames.Length; i++)
            {
                watch.Restart();
                Frame(busiest + i / 60d);
                frames[i] = watch.Elapsed.TotalMilliseconds;
            }
            long allocations = (GC.GetAllocatedBytesForCurrentThread() - memory) / frames.Length;
            Array.Sort(frames);
            var random = new Random(2026);
            double[] jumps = new double[20];
            for (int i = 0; i < jumps.Length; i++)
            {
                watch.Restart();
                Frame(random.NextDouble() * scene.End);
                jumps[i] = watch.Elapsed.TotalMilliseconds;
            }
            Array.Sort(jumps);
            Console.WriteLine($"{label} {chart.Id} {chart.Notes.Count}n {chart.Events.Count}e " +
                $"parse={parse:F1} index={index:F1} t={busiest}s render P50={frames[29]:F2} P95={frames[56]:F2} max={frames[^1]:F2} " +
                $">16.7={frames.Count(x => x > 16.7)} alloc={allocations}B/frame seek95={jumps[18]:F2}ms");
        }
        Run("&inote_1=(120){4}<COLOR*FF9900>1,2,3,4,5,6,7,8,E"u8.ToArray(), "warmup");
        foreach (var file in paths) Run(File.ReadAllBytes(file), Path.GetFileName(Path.GetDirectoryName(file)) ?? "chart", Path.GetDirectoryName(file));
    }
}
