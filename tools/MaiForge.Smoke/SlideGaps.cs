// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using MaiForge.Simai;
using SkiaSharp;

internal partial class Program
{
    private static void CheckSlideGaps()
    {
        static Scene Parse(string token, bool alpha = false) =>
            new(SimaiDocument.Parse("&inote_5=(150){4}" + token + ",E", majdataAlpha: alpha).Difficulties.Single());
        var single = Parse("1>2[8:1]");
        var through = Parse("1>3[4:1]");
        var joined = Parse("1>2>3[4:1]");
        var timed = Parse("1>2[8:1]>3[8:1]");
        var triple = Parse("8>1>2>3[8:3]");
        var wifi = Parse("1w5[4:1]");
        // One pixel per field unit for both standard Simai and MajdataAlpha.
        const int size = 1200;
        var display = new Display { Layers = new(Effects: false), Video = new() { RingPercent = 80 } };
        using var art = new Artwork();
        using var bitmap = new SKBitmap(size, size);
        using var canvas = new SKCanvas(bitmap);
        using var ink = new Ink(canvas);
        foreach (string skin in new[] { "默认", "经典" })
        {
            art.LoadSkin(LocalMedia.Installed(skin) ?? throw new Exception("Missing skin " + skin));

            void Draw(Scene scene, double at = .2, MuriReport? judgement = null)
            {
                canvas.Clear(SKColors.Transparent);
                Playfield.DrawNotes(ink, size, size, scene, at, display, art, judgement: judgement);
            }

            // Sample just the note layer, without the board dot underneath the join.
            void Expect(SKPoint point, bool visible, string message)
            {
                int x = size / 2 + (int)Math.Round(point.X), y = size / 2 + (int)Math.Round(point.Y);
                for (int dy = -18; dy <= 18; dy++)
                for (int dx = -18; dx <= 18; dx++)
                    if (dx * dx + dy * dy <= 18 * 18 && bitmap.GetPixel(x + dx, y + dy).Alpha > 32)
                    {
                        if (!visible) throw new Exception($"{skin}: {message} covered");
                        return;
                    }
                if (visible) throw new Exception($"{skin}: {message} missing");
            }

            var first = FieldGeometry.Polar(-45, 480);
            var second = FieldGeometry.Polar(0, 480);
            Draw(single);
            Expect(first, true, "single short arc");
            Draw(through);
            Expect(FieldGeometry.Key(2), true, "unbroken arc");
            foreach (var chain in new[] { joined, timed, triple, Parse("3^2^1[4:1]"), Parse("1>2>3[4:1]", true) })
            {
                Draw(chain);
                Expect(first, true, "1–2");
                Expect(second, true, "2–3");
                Expect(FieldGeometry.Key(2), false, chain.Notes[0].Note.Token);
            }
            Draw(triple);
            Expect(FieldGeometry.Key(3), false, "end of chain");
            Expect(FieldGeometry.Key(1), false, "8–1–2");
            Expect(FieldGeometry.Polar(-90, 480), true, "8–1");
            Draw(joined, .6);
            Expect(first, false, "traversed arc");
            Expect(second, true, "remaining arc");
            var route = joined.Notes.Single().Routes.Single();
            Draw(joined, .2, new([], new() { [route] = [new("A2", .1, .5, false, null)] }));
            Expect(first, false, "early clear");
            Expect(second, true, "after early clear");
            Draw(wifi);
            Expect(new(1.7f, -11.3f), true, "Wi-Fi fan");
        }
        Console.WriteLine("Slide gaps, short arcs and arrow clearing OK");
    }
}
