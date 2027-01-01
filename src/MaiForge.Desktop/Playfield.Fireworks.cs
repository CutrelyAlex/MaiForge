// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

// Like MiaCode's standard effect, the latest visible trigger owns the layer.
// Everything is sampled from chart time, including when rendering out of order.
internal readonly record struct Firework(SKPoint Center, float Age, float Phase)
{
    private const double Duration = 4d / 3;

    public static Impact[] Index(SimaiDifficulty chart)
    {
        List<Impact> triggers = [];
        foreach (var n in chart.Notes)
        {
            if (!n.Token.Contains('f') || n.IsFakeHead || n.Mine || n.Carrier ||
                (Notation.Flags(n.Token) & (NoteFlags.Firework | NoteFlags.Headless)) != NoteFlags.Firework) continue;
            int key = Notation.Key(n);
            // Alpha also permits an f modifier on a key head.
            var point = key == 0 ? TouchPosition(n) : n.IsDKey ? Polar(Angle(key) - 22.5, 480) : Key(key);
            var time = key == 0 || n.HoldLength != null ? n.EndSeconds : n.TimeSeconds;
            triggers.Add(new((double)time, point, n));
        }
        if (triggers.Count == 0) return [];
        // Rasterise once during scene preparation, away from the first hit.
        _ = Sprites.Bloom;
        return triggers.OrderBy(h => h.Time).ToArray();
    }

    public static Firework? Sample(Impact[] triggers, double seconds, Func<SimaiNote, bool>? hidden)
    {
        int lo = 0, hi = triggers.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (triggers[mid].Time <= seconds) lo = mid + 1;
            else hi = mid;
        }
        for (int i = lo - 1; i >= 0; i--)
        {
            var hit = triggers[i];
            double age = seconds - hit.Time;
            if (age >= Duration) break;
            if (hidden?.Invoke(hit.Source) == true) continue;
            // Stable across edits that only change text offsets, IDs or stream numbers.
            float phase = (float)((hit.Time * 137.5 + hit.At.X * .41 + hit.At.Y * .73) % 360);
            return new(hit.At, (float)age, phase);
        }
        return null;
    }

    public void Draw(SKCanvas canvas, float radius)
    {
        // The stage clip stays centred even for an outer Touch.
        canvas.Scale(radius / 500);
        canvas.ClipPath(Sprites.Stage, SKClipOperation.Intersect, true);
        canvas.Translate(Center.X * 500 / radius, Center.Y * 500 / radius);
        using var paint = new SKPaint();
        float t = Age;

        // The two short colour pulses precede the main burst. Keep the centre
        // clear as the wave passes so approaching notes are easy to read.
        if (t < .89f)
        {
            float glow = .10f * (1 - Smooth(.167f, .883f, t)) + .55f * (1 - Smooth(.067f, .167f, t));
            Stamp(Sprites.Glow, 240 + 36 * Smooth(0, .3f, t), glow);
            Stamp(Sprites.Core, 48 + 72 * Smooth(0, .1f, t), .90f * (1 - Smooth(.1f, .27f, t)));
        }
        if (t <= .1f) return;

        // MajdataView's main sprite starts at 100 ms. Its expanding inner mask
        // passes the stage edge earlier for a centre note than an outer one.
        float fade = 1 - Smooth(.5f, (float)Duration, t);
        if (fade < .01f) return;
        float scale = t switch
        {
            < 4f / 30 => Hermite((t - .1f) * 30, 0, .6f, 0, .3125f),
            < 7f / 30 => Hermite((t - 4f / 30) * 10, .6f, 1.25f, .9375f, .217f),
            _ => Hermite((t - 7f / 30) / 1.1f, 1.25f, 5, 2.38f, 0)
        };
        float extent = 500 * scale / MathF.Sqrt(fade);
        float spin = Math.Max(0, t - 4f / 30) * 66.46f;
        canvas.RotateDegrees(spin + Phase % 24);
        if (extent * .17f < 500 + Center.Length * 500 / radius)
        {
            // Identical geometry in each sector lets the palette advance
            // every 400 ms without jumping the paths or the small sparks.
            canvas.Save();
            canvas.RotateDegrees(-24 * MathF.Floor(t * 2.5f));
            Stamp(Sprites.Bloom, extent, .56f * fade);
            canvas.Restore();
        }

        if (t >= .65f) return;
        float light = .56f * Smooth(.115f, .2f, t) * (1 - Smooth(.24f, .65f, t));
        float spread = 1 - MathF.Pow(1 - (t - .1f) / .55f, 3);
        for (int i = 0; i < Sprites.Sparks.Length; i++)
        {
            float size = (8 + 6 * MathF.Sin(13 * t + i * 7)) * (1 - Smooth(.38f, .65f, t));
            if (size < 1) continue;
            var p = Sprites.Sparks[i];
            float distance = 110 + spread * (300 + 55 * MathF.Cos(5 * i));
            paint.Color = SKColors.White.WithAlpha((byte)(255 * light));
            canvas.DrawImage(Sprites.Star, SKRect.Create(p.X * distance - size, p.Y * distance - size,
                2 * size, 2 * size), Linear, paint);
        }

        void Stamp(SKImage image, float half, float opacity)
        {
            if (half < .5f || opacity < 1f / 255) return;
            paint.Color = SKColors.White.WithAlpha((byte)(255 * opacity));
            canvas.DrawImage(image, new SKRect(-half, -half, half, half), Linear, paint);
        }
    }

    private static float Smooth(float start, float end, float t)
    {
        float u = Math.Clamp((t - start) / (end - start), 0, 1);
        return u * u * (3 - 2 * u);
    }

    private static float Hermite(float t, float start, float end, float incoming, float outgoing) =>
        float.Lerp(start, end, t * t * (3 - 2 * t)) + t * (1 - t) * float.Lerp(incoming, -outgoing, t);

    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);

    // Shared immutable textures. Bake the feathering and individual streaks
    // once, without per-frame filters or render targets.
    private static class Sprites
    {
        public static readonly SKPath Stage = new();
        public static readonly SKImage Bloom = Build(1024, DrawBloom);
        public static readonly SKImage Glow = Light(384, [0xD2FFE9F2, 0xA4FFBCF4, 0x507ABFFF, 0x2C72F7EF, 0x0072F7EF]);
        public static readonly SKImage Core = Light(192, [0xFFFFFFFF, 0xFCFFFDE3, 0xB8FFBE8E, 0x48FF87C9, 0x00FF87C9]);
        public static readonly SKImage Star = Build(64, (c, p) =>
        {
            using var star = SKPath.ParseSvgPathData("M0 -1 Q.075 -.075 .85 0 Q.075 .075 0 1 Q-.075 .075 -.85 0 Q-.075 -.075 0 -1Z");
            p.Color = SKColors.White;
            c.DrawPath(star, p);
        });
        public static readonly SKPoint[] Sparks = Enumerable.Range(0, 14)
            .Select(i => Polar(i * 137.508 + 9 * Math.Sin(i), 1)).ToArray();

        static Sprites() => Stage.AddCircle(0, 0, 500);

        private static SKImage Light(int size, uint[] colors) => Build(size, (c, p) =>
        {
            using var glow = Gradient(colors, [0, .16f, .38f, .66f, 1]);
            p.Shader = glow;
            c.DrawCircle(0, 0, 1, p);
        });

        private static SKImage Build(int size, Action<SKCanvas, SKPaint> render)
        {
            using var bitmap = new SKBitmap(size, size);
            using (var c = new SKCanvas(bitmap))
            using (var p = new SKPaint { IsAntialias = true })
            {
                c.Clear(SKColors.Transparent);
                c.Translate(size * .5f, size * .5f);
                c.Scale(size * .5f);
                render(c, p);
            }
            bitmap.SetImmutable();
            return SKImage.FromBitmap(bitmap);
        }

        private static SKShader Gradient(uint[] colors, float[] stops) =>
            SKShader.CreateRadialGradient(default, 1, Array.ConvertAll(colors, x => new SKColor(x)), stops, SKShaderTileMode.Clamp);

        private static void DrawBloom(SKCanvas c, SKPaint p)
        {
            // Five pastel tones, three cycles. Empty space between trails
            // preserves the background even at the peak of the burst.
            uint[] palette = [0xFF9295, 0xFFDC74, 0x81F7BE, 0x78C5FF, 0xE699FF];
            foreach (uint rgb in palette)
            {
                using var plume = Gradient([0xF0FFFFFF, 0xDD000000 | rgb, 0x65000000 | rgb, rgb],
                    [0, .13f, .45f, 1]);
                p.Shader = plume;
                for (int j = 0; j < 3; j++)
                {
                    c.Save();
                    c.RotateDegrees(j * 120);
                    Stroke(.52f, .33f, .087f, 0, 88);
                    Stroke(.55f, .29f, .021f, 0, 255);
                    Stroke(.46f, .24f, .013f, -5, 203);
                    Stroke(.59f, .18f, .016f, 5, 189);
                    Stroke(.42f, .20f, .009f, 9, 143);
                    Stroke(.70f, .094f, .012f, -9, 175);
                    Stroke(.79f, .027f, .017f, 0, 235);
                    Stroke(.67f, .021f, .015f, -5, 212);
                    Stroke(.76f, .017f, .013f, 5, 192);
                    c.Restore();
                }
                c.RotateDegrees(24);
            }

            void Stroke(float at, float length, float width, float degrees, byte alpha)
            {
                c.Save();
                c.RotateDegrees(degrees);
                c.Translate(at, 0);
                c.Scale(length, width);
                p.Color = SKColors.White.WithAlpha(alpha);
                c.DrawCircle(0, 0, 1, p);
                c.Restore();
            }
        }
    }
}
