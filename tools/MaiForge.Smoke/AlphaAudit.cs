// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using MaiForge.Simai;
using System.Text.Json;
using SkiaSharp;

internal partial class Program
{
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
