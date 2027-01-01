// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using MaiForge.Simai;
using SkiaSharp;

internal partial class Program
{
    private static async Task CheckFireworks()
    {
        static Scene Parse(string notes, bool alpha = false) =>
            new(SimaiDocument.Parse("&inote_5=(120){4}" + notes + ",E", majdataAlpha: alpha).Difficulties.Single());
        static void Check(bool valid, string message)
        {
            if (!valid) throw new Exception("Firework: " + message);
        }

        var center = Parse("Cf");
        var hold = Parse("Chf[4:2]");
        Check(center.FireworkAt(-.001) == null && center.FireworkAt(0) is { Age: 0 } &&
            center.FireworkAt(1.34) == null, "Touch hit and decay");
        Check(hold.FireworkAt(.999) == null && hold.FireworkAt(1) is { Age: 0 } &&
            Parse("Chf[1:0]").FireworkAt(0) is { Age: 0 }, "TouchHold release");
        Check(Parse("C").FireworkAt(.1) == null && Parse("<FAKE*True>Cf", true).FireworkAt(.1) == null &&
            Parse("Cmf", true).FireworkAt(.1) == null, "plain, FAKE and Mine");
        var repeated = Parse("Cf,B2f");
        Check(repeated.FireworkAt(.6)?.Center == FieldGeometry.Zone("B2") &&
            repeated.FireworkAt(.6, n => n.Token == "B2f") == center.FireworkAt(.6), "latest visible trigger");
        Check(Parse("B2f/Cf").FireworkAt(.3) == center.FireworkAt(.3), "one burst per chord");

        using var art = new Artwork();
        var display = new Display(Zones: false) { Layers = new(Effects: false), Video = new() };
        using var bitmap = new SKBitmap(640, 640);
        using var canvas = new SKCanvas(bitmap);
        using var ink = new Ink(canvas);
        byte[] Draw(Scene scene, double time, bool hidden = false)
        {
            Playfield.Draw(ink, 640, 640, scene, time, display, art, hidden: hidden ? _ => true : null);
            return bitmap.Bytes;
        }
        var plain = Draw(center, 1.34);
        var bloom = Draw(center, .3);
        // The outer ring should contain translucent rays with clear gaps and no white sparks.
        int coloured = 0;
        for (int y = 100; y < 540; y++)
        for (int x = 100; x < 540; x++)
        {
            int distance = (x - 320) * (x - 320) + (y - 320) * (y - 320);
            if (distance is < 10000 or > 48400) continue;
            var pixel = bitmap.GetPixel(x, y);
            int peak = Math.Max(pixel.Green, Math.Max(pixel.Red, pixel.Blue));
            Check(peak <= 105, "translucent rays without bright particles");
            if (peak > 50) coloured++;
        }
        Check(coloured is > 20000 and < 65000, $"halftone rays and gaps ({coloured})");
        Check(!bloom.AsSpan().SequenceEqual(plain) && !Draw(center, .8).AsSpan().SequenceEqual(bloom) &&
            Draw(center, .3).AsSpan().SequenceEqual(bloom), "seek and fade");
        Check(Draw(center, .3, true).AsSpan().SequenceEqual(plain), "hidden stream");
        Draw(Parse("A1f"), .3);
        var edge = bitmap.Pixels;
        for (int y = 0; y < 640; y++)
            for (int x = 0; x < 640; x++)
                if ((x - 320) * (x - 320) + (y - 320) * (y - 320) > 308 * 308)
                    Check(edge[y * 640 + x] == edge[0], "stage clip");

        using (var skin = new SKBitmap(64, 64))
        {
            skin.Erase(SKColors.CornflowerBlue);
            using var frame = SKImage.FromBitmap(skin);
            Playfield.DrawBase(ink, 640, 640, display, null, frame: frame, firework: center.FireworkAt(.3));
            Check(bitmap.GetPixel(400, 310) == SKColors.CornflowerBlue, "opaque skin above burst");
        }
        var options = new ExportOptions(ExportKind.Mp4, 640, 640, 60, Layers: new(), Incremental: false);
        string Part(string token, int index) => VideoCache.Plan(Parse(",,,,,,," + token), display, art, null,
            options, new(0, 12), "libx264", false, new("", ToolSource.Managed, "", MediaFeature.All, 0, default), default)[index].Key;
        Check(Part("Cf", 1) != Part("C", 1) && Part("Cf", 1) != Part("B2f", 1) &&
            Part("Cf", 2) == Part("C", 2), "cross-part cache invalidation");

        var ring = Parse("Ch[4:2]");
        var initial = Draw(ring, 0);
        var quarter = Draw(ring, .25);
        var threeQuarters = Draw(ring, .75);
        int changed = 0;
        for (int i = 0; i < quarter.Length; i++)
            if (initial[i] != quarter[i])
            {
                Check(i / 4 % 640 >= 320 && i / 4 / 640 < 320, "first quarter fills clockwise from the top");
                changed++;
            }
        Check(changed > 100 && !quarter.AsSpan().SequenceEqual(threeQuarters), "growing Touch Hold ring");
        var key = Part("Ch[4:2]", 0);
        display = display with { ReverseTouchHold = true };
        Check(Draw(ring, .25).AsSpan().SequenceEqual(threeQuarters) &&
            Draw(ring, .75).AsSpan().SequenceEqual(quarter), "legacy Touch Hold ring drains");
        Check(key != Part("Ch[4:2]", 0), "Touch Hold animation invalidates rendered video");
        display = display with { ReverseTouchHold = false };

        string ffmpeg = Environment.GetEnvironmentVariable("MAIFORGE_FFMPEG") ?? Path.Combine(LocalMedia.Root, "tools", "ffmpeg.exe");
        if (File.Exists(ffmpeg))
        {
            var tool = await Ffmpeg.Probe(ffmpeg, ToolSource.Managed, default);
            var dir = Directory.CreateDirectory("artifacts/ui-check/fireworks").FullName;
            string video = Path.Combine(dir, "fireworks-arcade.mp4");
            string frame = Path.Combine(dir, "bloom-arcade.png");
            File.Delete(video);
            File.Delete(frame);
            art.LoadSkin(LocalMedia.Installed("默认"));
            var demo = Parse(",Cf,,1,5,B2f,,3,Chf[4:2],,,4/8,,A7f,,,");
            string wave = Path.Combine(dir, "fireworks-arcade.wav");
            try
            {
                Transport.WriteMix(wave, null, demo.Chart, 8, SoundMix.Default with { Answer = 0 }, default);
                await VideoExporter.Render(video, demo, display with { Layers = new() }, art, null, wave, options,
                    new(0, 8), _ => { }, default, tool);
            }
            finally { File.Delete(wave); }
            await MediaProcessing.Run(tool, ["-ss", "0.8", "-i", video, "-frames:v", "1", frame], default);
            using var encoded = SKBitmap.Decode(frame);
            int tinted = encoded.Pixels.Count(p => Math.Max(p.Red, p.Blue) - Math.Min(p.Red, p.Blue) > 24);
            Check(tinted is > 30000 and < 150000, $"translucent colour rays in exported frame ({tinted})");
            Console.WriteLine(video);
        }
        Console.WriteLine("Firework timing, layers, seek and cache OK");
    }
}
