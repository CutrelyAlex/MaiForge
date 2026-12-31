// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using MaiForge.Simai;
using SkiaSharp;

internal partial class Program
{
    // Opt in on a machine with a physical GPU. No network, audio or project writes.
    private static void CheckPreviewGpu()
    {
        static void Check(bool ok, string test)
        {
            if (!ok) throw new Exception("Preview: " + test);
        }
        var scene = new Scene(SimaiDocument.Parse(
            "&inote_5=(120){4}<TRAIL*(True,0.6)><BLOOM*(True,0.25)><SHATTER*(True,0.45)>1,2,3,4,E",
            majdataAlpha: true).Difficulties.Single());
        Check(PreviewGpu.Plan(scene.Alpha!, 2, default).Any(f => f.Trail && f.Shatter), "filter plan");
        Check(PreviewGpu.Plan(scene.Alpha!, 2, new CancellationToken(true)).Length == 0, "cancelled planning");
        using var renderer = new PreviewRenderer();
        using var art = new Artwork();
        var display = new Display();
        using var target = new SKBitmap(320, 240);
        using var canvas = new SKCanvas(target);
        using var ink = new Ink(canvas) { Preview = renderer };
        HashSet<int> hidden = [];
        HashSet<string> selected = [];
        int samples = 0;
        byte[] Draw(double time, int percent = 100, bool playing = true)
        {
            renderer.Begin(playing, percent, null, hidden, selected);
            var at = renderer.SampleTime(time, scene);
            var filter = ScreenFilters.At(scene.Alpha, at);
            Check(filter is { Trail: true, Shatter: true }, "expected active effects");
            samples = 0;
            renderer.Draw(ink, 320, 240, scene, at, display, art, null, 0, 0, 0, null, null, filter, (d, t) =>
            {
                samples++;
                Check(Math.Abs(d.C.TotalMatrix.ScaleX - percent / 100f) < .0001f, "internal resolution");
                d.C.Clear(SKColors.DarkBlue);
                d.Ring(new SKPoint(80 + (float)t * 120, 140), 31, hidden.Count == 0 ? 0xFFAA22u : 0xFFDDFFu);
            });
            Check(renderer.Failure == null, renderer.Failure ?? "");
            return target.Bytes;
        }

        var initial = Draw(.5);
        Check(samples == 4 && initial.Distinct().Count() > 8, "four initial samples");
        for (int i = 31; i <= 46; i++) Draw(i / 60d);
        Check(samples == 1, "one new scene during continuous playback");
        Draw(1.6);
        Check(samples == 4, "seek fills missing history");
        Check(initial.SequenceEqual(Draw(.5)), "return to the exact frame");
        hidden.Add(3);
        Check(!initial.SequenceEqual(Draw(.5)) && samples == 4, "edit invalidates history");
        foreach (int percent in new[] { 75, 50, 100 })
        {
            Draw(.5, percent);
            Check(samples == 4, "resolution invalidates history");
        }
        Draw(.503, playing: false);
        Check(samples == 4 && renderer.SampleTime(.503, scene) == .503, "pause is not quantized");
        var standard = new Scene(SimaiDocument.Parse("&inote_5=(120){4}1,2,3,4,E").Difficulties.Single());
        Playfield.Draw(ink, 320, 240, standard, .2, display, art);
        Check(renderer.Failure == null && target.Bytes.Distinct().Count() > 8, "standard Simai");
        Console.WriteLine("GPU preview: trail reuse, shatter, seek, edit, manual scales, pause and standard Simai OK");
    }
}
