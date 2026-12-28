// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using MaiForge.Simai;
using System.Text.Json;
using SkiaSharp;

internal partial class Program
{
    // A reference pair is ref-{project}-{seconds}.png and an optional pv-{project}-{seconds}.png.
    // Keep all chart data and frame grabs outside version control.
    private static void CompareAlphaFrames(string reference, string songs)
    {
        var frames = Directory.EnumerateFiles(reference, "ref-*.png")
            .Select(f => (File: f, Name: Path.GetFileNameWithoutExtension(f)[4..]))
            .Select(f => (f.File, f.Name, Folder: f.Name[..f.Name.LastIndexOf('-')],
                Time: double.Parse(f.Name[(f.Name.LastIndexOf('-') + 1)..], System.Globalization.CultureInfo.InvariantCulture)))
            .GroupBy(f => f.Folder).OrderBy(g => g.Key).ToArray();
        if (frames.Length == 0) throw new ArgumentException("No reference frames");
        using var art = new Artwork();
        art.LoadSkin(LocalMedia.StartupSkin());
        using var sheet = new SKBitmap(480 * 2 * frames.Max(g => g.Count()), 520 * frames.Length);
        using var output = new SKCanvas(sheet);
        using var labels = new Ink(output);
        output.Clear(new SKColor(0xff181a21));
        using var frame = new SKBitmap(480, 480);
        using var canvas = new SKCanvas(frame);
        using var ink = new Ink(canvas);
        int y = 0;
        foreach (var group in frames)
        {
            string root = Path.Combine(songs, group.Key);
            var doc = SimaiDocument.FromBytes(File.ReadAllBytes(Path.Combine(root, "maidata.txt")));
            var chart = doc.Difficulties.MaxBy(d => d.Notes.Count + d.Events.Count)!;
            var scene = new Scene(chart);
            string title = doc.Metadata.Title?.Trim() is { Length: > 0 } name ? name : group.Key;
            art.LoadAlpha(root, Artwork.AlphaPaths(chart));
            int x = 0;
            foreach (var sample in group.OrderBy(s => s.Time))
            {
                string video = Path.Combine(reference, "pv-" + sample.Name + ".png");
                art.LoadBackground(File.Exists(video) ? video : Directory.EnumerateFiles(root, "bg.*").FirstOrDefault());
                using var expected = SKBitmap.Decode(sample.File);
                Playfield.Compose(ink, 480, 480, scene, sample.Time, new Display(Brightness:40), art, art.Background);
                output.DrawBitmap(expected, SKRect.Create(x, y + 40, 480, 480));
                output.DrawBitmap(frame, x + 480, y + 40);
                labels.Label($"MajdataAlpha   {sample.Time:0.00} s", new(x + 240, y + 20), 22);
                labels.Label($"MaiForge   {title}", new(x + 720, y + 20), 20, 0xFFBA7C);
                x += 960;
            }
            y += 520;
        }
        using var png = sheet.Encode(SKEncodedImageFormat.Png, 100);
        Directory.CreateDirectory("artifacts/ui-check");
        File.WriteAllBytes("artifacts/ui-check/alpha-compare.png", png.ToArray());
    }

    // Compare against a frozen external reference, without a runtime or network dependency.
    private static void CheckAlphaAudit(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = json.RootElement;
        using var art = new Artwork();
        art.LoadSkin(LocalMedia.StartupSkin());
        using var frame = new SKBitmap(320, 320);
        using var canvas = new SKCanvas(frame);
        using var ink = new Ink(canvas);
        int errors = 0, commands = 0, examples = 0;
        void Compare(string id, string text, bool expected, string? command)
        {
            string body = "&inote_1=(120){4}" + text + (text.StartsWith('<') ? "1" : "") + ",E";
            try
            {
                var chart = SimaiDocument.Parse(body, majdataAlpha: true).Difficulties.Single();
                if (!expected || command != null && !chart.Events.Any(e => e.Name == command) ||
                    chart.Events.Any(e => e.Name == "EXTENDED") || chart.Notes.Count + chart.Events.Count == 0)
                    throw new InvalidOperationException(expected ? "Missing object" : "Unexpectedly accepted");
                var scene = new Scene(chart);
                if (scene.Alpha!.Unrendered.Length > 0) throw new InvalidOperationException(string.Join(",", scene.Alpha.Unrendered));
                Playfield.Compose(ink, 320, 320, scene, .08, new Display(), art, null);
            }
            catch (SimaiParseException) when (!expected) { }
            catch (Exception ex)
            {
                errors++;
                Console.WriteLine($"{id} {text} {ex.GetType().Name} {ex.Message}");
            }
        }
        foreach (var command in root.GetProperty("commands").EnumerateArray())
        {
            commands++;
            foreach (var example in command.GetProperty("examples").EnumerateArray())
            {
                examples++;
                Compare(command.GetProperty("id").GetString()!, example.GetString()!, true, command.GetProperty("name").GetString());
            }
        }
        Console.WriteLine($"Commands={commands} examples={examples} differences={errors}");
        foreach (var group in new[] { "notes", "boundaries" })
        {
            int before = errors, accepted = 0, rejected = 0;
            foreach (var entry in root.GetProperty(group).EnumerateArray())
            {
                bool expected = entry.GetProperty("reference").GetString() != "error";
                if (expected) accepted++; else rejected++;
                Compare(entry.GetProperty("id").GetString()!, entry.GetProperty("s").GetString()!, expected, null);
            }
            Console.WriteLine($"{group}: reference accepts={accepted} rejects={rejected} differences={errors-before}");
        }
        if (errors > 0) throw new Exception($"{errors} mismatches to review.");
    }
}
