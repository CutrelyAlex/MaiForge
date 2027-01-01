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
    // The rainbow fades last. Subsequent transparent emitter frames need no drawing.
    private const double Duration = 1.1;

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
        _ = Sprites.Stars;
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
        canvas.Scale(radius / 500);
        canvas.ClipPath(Sprites.Stage, SKClipOperation.Intersect, true);
        canvas.Translate(Center.X * 500 / radius, Center.Y * 500 / radius);
        using var paint = new SKPaint();
        float t = Age;
        float remaining = Math.Clamp(1 - t / (float)Duration, 0, 1);
        float expansion = 1 - MathF.Pow(Math.Max(0, 1 - t / .215f), 2.5f);
        float fade = Math.Clamp(remaining / .4f, 0, 1);
        // Advance the five colours one sector at a time without jumping the spokes.
        float rotation = 35 * t;
        Stamp(Sprites.Fan, 500 * expansion, rotation - 24 * MathF.Floor(t * 9),
            .82f * fade * Math.Min(1, t * 10));
        Stamp(Sprites.Ring, 370 + 130 * (1 - remaining * remaining), rotation,
            (MathF.Exp(-24 * t) + .26f * MathF.Sin(t * MathF.PI)) * fade);
        if (t < .35f)
        {
            Stamp(Sprites.Ring, 255 * (1 - MathF.Exp(-17 * t)), -rotation, Math.Min(1, 1.75f * MathF.Exp(-17 * t)));
            Stamp(Sprites.Flash, 65 + 155 * expansion, 0, MathF.Exp(-15 * t));
        }
        for (int i = 0; i < 5; ++i)
        {
            float age = t - Math.Max(0, i - 2) * .1f;
            if (age <= 0 || age > .85f) continue;
            float scale = age < .21f ? MathF.Pow(age / .21f, 1.65f) : MathF.Exp(-10 * (age - .21f));
            Stamp(Sprites.Rays, (213 + 14 * i) * scale, Phase + 71 * i + (i % 2 == 0 ? 43 : -43) * age,
                .9f * (1 - age) * fade);
        }
        canvas.RotateDegrees(Phase);
        foreach (var star in Sprites.Stars)
        {
            float age = (t - star.Birth) * 2;
            if (age is < 0 or >= 1) continue;
            float life = 1 - age;
            float size = 37.5f * life * life;
            if (size < .6f) continue;
            float distance = star.Start + star.Drift * (1 - life * life * life);
            var center = new SKPoint(star.Direction.X * distance, star.Direction.Y * distance);
            paint.Color = SKColors.White.WithAlpha((byte)(255 * Math.Min(1, life * 3)));
            canvas.DrawImage(star.Sprite, SKRect.Create(center.X - size, center.Y - size, 2 * size, 2 * size), Linear, paint);
        }

        void Stamp(SKImage image, float half, float degrees, float opacity)
        {
            if (half < .5f || opacity < 1f / 255) return;
            canvas.Save();
            canvas.RotateDegrees(degrees);
            paint.Color = SKColors.White.WithAlpha((byte)(255 * Math.Min(1, opacity)));
            canvas.DrawImage(image, new SKRect(-half, -half, half, half), Linear, paint);
            canvas.Restore();
        }
    }

    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);

    // One shared set of immutable procedural sprites for the GPU and export workers.
    private static class Sprites
    {
        internal readonly record struct Spark(float Birth, float Start, float Drift, SKPoint Direction, SKImage Sprite);
        public static readonly SKPath Stage = new();
        public static readonly SKImage Fan = Build(1024, DrawFan);
        public static readonly SKImage Ring = Build(768, DrawRing);
        public static readonly SKImage Rays = Build(512, DrawRays);
        public static readonly SKImage Flash = Build(128, (c, p) =>
        {
            using var flash = Gradient([0xFFFFFFFF, 0xFFFFF8CF, 0xAAFFD363, 0x00FF995A], [0, .12f, .37f, 1]);
            p.Shader = flash;
            c.DrawCircle(0, 0, 1, p);
        });
        public static readonly Spark[] Stars = new Spark[50];

        static Sprites()
        {
            Stage.AddCircle(0, 0, 500);
            SKImage[] sparkles = [Sparkle(0xFF85E9), Sparkle(0x86F6FF), Sparkle(0xFFBF67), Sparkle(0xADFF80)];
            for (int i = 0; i < Stars.Length; i++)
            {
                bool outer = i >= 25;
                int index = i % 25;
                float r = outer ? 400 : 200;
                Stars[i] = new(.02f + index * (outer ? .02f : .01f), r * (.95f + .05f * MathF.Sin(i * 17)),
                    26 + 12 * MathF.Cos(i * 5), Polar(i * 137.508 + 9 * Math.Sin(i), 1),
                    sparkles[(outer ? 2 : 0) + index % 2]);
            }
        }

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

        private static void DrawFan(SKCanvas c, SKPaint p)
        {
            uint[] palette = [0xFF5625, 0xFFCF16, 0xA9DB17, 0x009CFE, 0xFF3599];
            var bounds = new SKRect(-1, -1, 1, 1);
            for (int i = 0; i < palette.Length; i++)
            {
                uint rgb = palette[i];
                using var band = Gradient([0x00FFFFFF, 0xA0000000 | rgb, 0xFF000000 | rgb, 0xA0000000 | rgb, rgb],
                    [0, .22f, .56f, .83f, 1]);
                p.Shader = band;
                for (int j = 0; j < 3; j++) c.DrawArc(bounds, 120 * j + i * 24, 12.1f, true, p);
            }
            using var white = Gradient([0x00FFFFFF, 0x4AFFF3BD, 0x28F1FFFF, 0x82FFFFFF, 0x00FFFFFF],
                [0, .2f, .45f, .8f, 1]);
            p.Shader = white;
            for (int i = 0; i < 15; ++i) c.DrawArc(bounds, i * 24 + 12, 12, true, p);
            p.Shader = null;
            p.Color = new SKColor(0x72FFFFFF);
            for (int i = 0; i < 15; i++)
            {
                for (int j = 0; j < 23; j++)
                {
                    float r = .18f + .032f * j;
                    float dot = .009f * MathF.Sin(j * MathF.PI / 23);
                    for (float y = .013f; y < r * .20f; y += .026f) c.DrawCircle(r, y, dot, p);
                }
                c.RotateDegrees(24);
            }
        }

        private static void DrawRing(SKCanvas c, SKPaint p)
        {
            using var halo = Gradient([0x00FF79BC, 0x36FF95EC, 0x91FFB55B, 0xFFFFFFFF, 0x8BF4FF9F, 0x3466FFFD, 0x00B880FF],
                [0, .65f, .80f, .85f, .87f, .92f, 1]);
            p.Shader = halo;
            c.DrawCircle(0, 0, 1, p);
        }

        private static void DrawRays(SKCanvas c, SKPaint p)
        {
            using var sun = Gradient([0xFFFFFECB, 0xF3FFDF66, 0x88FF9959, 0x00FF6E38], [0, .18f, .54f, 1]);
            p.Shader = sun;
            using var ray = SKPath.ParseSvgPathData("M0 0 L.95 -.04 L1 0 L.95 .04 Z M0 0 L.68 .13 L.67 .155 Z");
            for (int i = 0; i < 12; ++i)
            {
                c.DrawPath(ray, p);
                c.RotateDegrees(30);
            }
        }

        private static SKImage Sparkle(uint rgb) => Build(96, (c, p) =>
        {
            using var glow = Gradient([0xFFFFFFFF, 0xDF000000 | rgb, rgb], [0, .16f, .90f]);
            p.Shader = glow;
            c.DrawCircle(0, 0, 1, p);
            p.Shader = null;
            using var star = SKPath.ParseSvgPathData("M0 -1 Q.075 -.075 .85 0 Q.075 .075 0 1 Q-.075 .075 -.85 0 Q-.075 -.075 0 -1Z");
            p.Color = new SKColor(0xFF000000 | rgb);
            c.DrawPath(star, p);
            c.Scale(.65f);
            p.Color = SKColors.White;
            c.DrawPath(star, p);
        });
    }
}
