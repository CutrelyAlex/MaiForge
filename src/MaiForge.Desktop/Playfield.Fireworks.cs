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
        var origin = new SKPoint(Center.X * 500 / radius, Center.Y * 500 / radius);
        canvas.Translate(origin.X, origin.Y);
        using var paint = new SKPaint();
        float t = Age;

        // Keep the hit visible through the translucent spokes. Only the radial
        // envelope moves, so the screen dots don't spin or grow with the burst.
        if (t < .42f)
        {
            Stamp(Sprites.Glow, 155 + 102 * Smooth(0, .28f, t), .30f * (1 - Smooth(.05f, .42f, t)));
            Stamp(Sprites.Core, 42 + 74 * Smooth(0, .17f, t), .72f * (1 - Smooth(.14f, .38f, t)));
        }
        if (t <= .075f) return;

        float outer = Math.Min(1320, (t - .075f) * 3450);
        float inner = 1100 * Smooth(.20f, 1.24f, t);
        if (inner - 140 >= 500 + origin.Length || outer < 1) return;
        float opacity = .29f * Smooth(.075f, .16f, t) * (1 - Smooth(.52f, (float)Duration, t));
        if (opacity < 1f / 255) return;

        // Fade at the stage rim even when the firework is centred on an outer sensor.
        float rotation = Phase % 24;
        canvas.RotateDegrees(rotation);
        var stage = SKMatrix.CreateRotationDegrees(-rotation).MapPoint(new SKPoint(-origin.X, -origin.Y));
        using var edge = SKShader.CreateRadialGradient(stage, 500,
            [SKColors.White, SKColors.White, new SKColor(0x55FFFFFF), SKColors.Transparent],
            [0, .80f, .92f, 1], SKShaderTileMode.Clamp);
        using var envelope = SKShader.CreateRadialGradient(default, outer,
            [SKColors.Transparent, SKColors.White, SKColors.White, SKColors.Transparent],
            [Math.Max(0, (inner - 140) / outer), Math.Max(.001f, inner / outer), .86f, 1], SKShaderTileMode.Clamp);
        using var mask = SKShader.CreateCompose(envelope, edge, SKBlendMode.DstIn);
        using var rays = SKShader.CreateCompose(Sprites.Bloom, mask, SKBlendMode.DstIn);
        paint.Shader = rays;
        paint.Color = SKColors.White.WithAlpha((byte)(255 * opacity));
        canvas.DrawRect(new SKRect(-outer, -outer, outer, outer), paint);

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

    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);

    private static class Sprites
    {
        public static readonly SKPath Stage = new();
        public static readonly SKShader Bloom = BuildRays();
        public static readonly SKImage Glow = Light(384, [0xFFFFAE56, 0xD9FF7271, 0x89F55882, 0x495892EF, 0x005892EF]);
        public static readonly SKImage Core = Light(192, [0xFFFFF1BC, 0xEBFFD26B, 0x92FF993F, 0x32FF7933, 0x00FF7933]);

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

        private static SKShader BuildRays()
        {
            // A burst at the rim can reach the opposite side of the stage.
            const float radius = 1000;
            const int size = 1536;
            using var image = Build(size, (canvas, paint) =>
            {
                uint[] colors = [0xFFFF5D25, 0xFFFFCF28, 0xFF00B9FF, 0xFFFF3588, 0xFFD3F137];
                for (int i = 0; i < 15; i++)
                {
                    paint.Color = new SKColor(colors[i % colors.Length]);
                    canvas.DrawArc(new SKRect(-1, -1, 1, 1), i * 24 - 5.5f, 11, true, paint);
                }

                // Cut staggered holes in the colour, leaving the spaces between
                // spokes fully transparent. The pattern is baked once per process.
                paint.BlendMode = SKBlendMode.DstOut;
                paint.Color = SKColors.White;
                const float pitch = .012f;
                for (int row = -84; row <= 84; row++)
                for (int column = -84; column <= 84; column++)
                {
                    float x = (column + .5f * (row & 1)) * pitch, y = row * pitch;
                    float r = MathF.Sqrt(x * x + y * y);
                    float dot = Smooth(.14f, .275f, r) * (1 - Smooth(.275f, .40f, r))
                              + Smooth(.46f, .60f, r) * (1 - Smooth(.60f, .76f, r));
                    if (dot > .05f) canvas.DrawCircle(x, y, pitch * .47f * dot, paint);
                }
            });
            float scale = 2 * radius / size;
            return image.ToShader(SKShaderTileMode.Decal, SKShaderTileMode.Decal, Linear,
                SKMatrix.CreateScaleTranslation(scale, scale, -radius, -radius));
        }
    }
}
