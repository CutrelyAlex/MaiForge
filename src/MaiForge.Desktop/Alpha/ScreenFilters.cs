// SPDX-License-Identifier: GPL-3.0-only
// MajdataViewAlpha v0.6.2 ScreenEffectController. Each renderer owns its images.
// No mutable frame history is shared by the editor and parallel export workers.
using MaiForge.Simai.Alpha;
using SkiaSharp;

namespace MaiForge.Desktop;

internal sealed class ScreenFilters
{
    private static readonly string[] Names = ["Blur", "Neon", "Trail", "Flash", "Brightness", "Saturation", "Contrast",
        "Rainbow", "Vignette", "Glitch", "TVNoise", "Hue", "Shatter", "RadialBlur", "Ripple", "Pixelate", "LensDistort",
        "Split", "Kaleidoscope", "Bloom", "Invert", "Posterize", "KaleidoscopeAngle", "OffsetX", "OffsetY",
        "ShatterPhase", "RipplePhase", "VignetteGradient"];
    private static readonly string[] Keys = Names.Select(name => name == "Blur" ? "GAUSSIAN" : name.ToUpperInvariant()).ToArray();
    private static readonly string[] Slots = Names.Select(name => "_" + name).ToArray();
    private static readonly Dictionary<uint, SKRuntimeEffect> Programs = [];
    private static readonly Lazy<string> Source = new(() =>
    {
        using var stream = typeof(ScreenFilters).Assembly.GetManifestResourceStream("MaiForge.Alpha.Screen")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    private readonly float[] _values = new float[Names.Length];
    private readonly float[] _tint = new float[4];
    private readonly float _time;
    private readonly double _sampleTime;
    private readonly uint _active;

    private ScreenFilters(AlphaTimeline score, double time)
    {
        _sampleTime = time;
        _time = (float)time;
        for (int i = 0; i < 22; ++i)
        {
            var item = score.Filter(Keys[i], time);
            _values[i] = i switch
            {
                0 or 1 or 4 or 6 => Math.Max(0, item.Value),
                3 or 16 => Math.Clamp(item.Value, -1, 1),
                11 => item.Value * MathF.PI / 180,
                18 => Math.Clamp(score.Filter("KALEIDOAMOUNT", time).Value, 0, 1),
                19 => Math.Clamp(item.Value, 0, 4),
                _ => Math.Clamp(item.Value, 0, 1)
            };
            if (i == 18) _values[22] = item.Value * MathF.PI / 180;
            if (i == 12 && _values[i] > 0) _values[25] = _time - item.Since;
            if (i == 14 && _values[i] > 0) _values[26] = _time - item.Since;
            if (i == 8 && _values[i] > 0 && item.Flag) _values[27] = 1;
        }
        var shake = score.Filter("SHAKE", time);
        if (shake.Value != 0)
        {
            float phase = _time * (shake.A > 0 ? shake.A : 18), angle = shake.B * MathF.PI / 180;
            float delta = Noise(phase, .37f) * shake.Value * .05f;
            _values[23] = shake.Flag ? MathF.Cos(angle) * delta : delta;
            _values[24] = shake.Flag ? MathF.Sin(angle) * delta : Noise(.71f, phase) * shake.Value * .05f;
        }
        var tint = score.Filter("TINT", time);
        _tint = [((tint.Color >> 16) & 255) / 255f, ((tint.Color >> 8) & 255) / 255f, (tint.Color & 255) / 255f, Math.Clamp(tint.Value, 0, 1)];
        for (int i = 0; i < _values.Length; ++i)
            if (Math.Abs(_values[i]) > .0001f) _active |= 1u << i;
    }

    private static float Noise(float x, float y)
    {
        static float Grad(int a, int b, float u, float v)
        {
            int h = unchecked((a * 374761393 + b * 668265263) * 1274126177);
            return ((h & 16) == 0 ? u : -u) + ((h & 256) == 0 ? v : -v);
        }
        static float Smooth(float t) => t * t * t * (t * (6 * t - 15) + 10);
        int i = (int)MathF.Floor(x), j = (int)MathF.Floor(y);
        x -= i; y -= j;
        return float.Lerp(float.Lerp(Grad(i, j, x, y), Grad(i + 1, j, x - 1, y), Smooth(x)),
            float.Lerp(Grad(i, j + 1, x, y - 1), Grad(i + 1, j + 1, x - 1, y - 1), Smooth(x)), Smooth(y));
    }

    public static ScreenFilters? At(AlphaTimeline? score, double time)
    {
        if (score?.HasFilters != true) return null;
        var filters = new ScreenFilters(score, time);
        return filters._active != 0 || filters._tint[3] > 0 ? filters : null;
    }

    private static SKRuntimeEffect Program(uint active, out bool temporary)
    {
        lock (Programs)
        {
            temporary = false;
            if (Programs.TryGetValue(active, out var program)) return program;
            string header = string.Join('\n', Slots.Select((slot, i) =>
                (active & (1u << i)) != 0 ? $"uniform float {slot};" : $"const float {slot} = 0.0;"));
            program = SKRuntimeEffect.CreateShader(header + "\n" + Source.Value, out string error)
                ?? throw new InvalidOperationException(error);
            temporary = Programs.Count >= 48;
            if (!temporary) Programs[active] = program;
            return program;
        }
    }

    public void Draw(Ink destination, float w, float h, Action<Ink, double> sample)
    {
        var matrix = destination.C.TotalMatrix;
        int width = Math.Clamp((int)Math.Round(w * Math.Abs(matrix.ScaleX)), 1, 8192);
        int height = Math.Clamp((int)Math.Round(h * Math.Abs(matrix.ScaleY)), 1, 8192);
        SKBitmap SourceAt(double time)
        {
            var bitmap = new SKBitmap(width, height);
            try
            {
                using var canvas = new SKCanvas(bitmap);
                using var ink = new Ink(canvas);
                canvas.Scale(width / w, height / h);
                sample(ink, time);
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
        using var current = SourceAt(_sampleTime);
        // Five 60 Hz frames between taps. Resampling keeps backward seeks and
        // independent export chunks deterministic.
        using var first = _values[2] > 0 ? SourceAt(_sampleTime - 5d / 60) : null;
        using var second = _values[2] > 0 ? SourceAt(_sampleTime - 10d / 60) : null;
        using var third = _values[2] > 0 ? SourceAt(_sampleTime - 15d / 60) : null;
        using var glass = _values[12] > 0 ? AlphaGlass.Map(width, height, _values[12], _values[25]) : null;
        var program = Program(_active, out bool temporary);
        using var cleanup = temporary ? program : null;
        var uniforms = new SKRuntimeEffectUniforms(program)
        {
            ["dimensions"] = new float[] { width, height }, ["_TintColor"] = _tint, ["_EffectTime"] = _time
        };
        for (int i = 0; i < _values.Length; ++i)
            if ((_active & (1u << i)) != 0) uniforms[Slots[i]] = _values[i];
        static SKShader Image(SKBitmap image) => image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp,
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        using var main = Image(current);
        using var a = first == null ? null : Image(first);
        using var b = second == null ? null : Image(second);
        using var c = third == null ? null : Image(third);
        using var map = glass?.ToShader();
        var inputs = new SKRuntimeEffectChildren(program)
        {
            ["_MainTex"] = main, ["_HistoryTex"] = a ?? main, ["_HistoryTex2"] = b ?? main,
            ["_HistoryTex3"] = c ?? main, ["_AlphaGlassMap"] = map ?? main
        };
        using var shader = program.ToShader(uniforms, inputs);
        using var paint = new SKPaint { Shader = shader };
        // CPU Skia evaluates a RuntimeEffect on one core. Partition the output,
        // keeping original device coordinates for neighbours and the radial filters.
        if (width * height < 120000 || height < 20 || Environment.ProcessorCount < 4)
        {
            destination.C.Save();
            destination.C.Scale(w / width, h / height);
            destination.C.DrawRect(0, 0, width, height, paint);
            destination.C.Restore();
            return;
        }
        using var result = new SKBitmap(width, height);
        var pixels = result.GetPixels();
        int stride = result.RowBytes;
        int count = Math.Min(Environment.ProcessorCount * 2, height / 10);
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount - 2, 24) }, i =>
        {
            int y = i * height / count, rows = (i + 1) * height / count - y;
            using var surface = SKSurface.Create(new SKImageInfo(width, rows, result.ColorType, SKAlphaType.Premul),
                pixels + y * stride, stride);
            var canvas = surface.Canvas;
            canvas.Translate(0, -y);
            canvas.DrawRect(0, y, width, rows, paint);
        });
        destination.C.DrawBitmap(result, SKRect.Create(w, h));
    }
}
