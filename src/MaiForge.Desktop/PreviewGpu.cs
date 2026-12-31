// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Simai.Alpha;
using SkiaSharp;

namespace MaiForge.Desktop;

// All resources in this class live on the same device thread, including warm-up draws.
internal sealed class PreviewGpu : IDisposable
{
    private readonly PreviewDevice _device = new();
    private GRContext Context => _device.Context;
    internal bool Lost => Context.IsAbandoned;
    // Alpha's trail taps are defined in 60 Hz chart time, independent of the monitor.
    internal const int HistoryRate = 60;
    private SKSurface? _target, _glass;
    private SKBitmap? _pixels;
    private SKImageInfo _info;
    private readonly SKSurface?[] _history = new SKSurface[16];
    private readonly long?[] _tags = new long?[16];
    private FrameKey? _last;

    // Inputs shared by the current frame and its three samples. Dynamic backgrounds
    // are recomposed at the current timestamp, just like Playfield.Compose on export.
    internal sealed record FrameKey(Scene Scene, Display Display, float Width, float Height,
        object Skin, object Images, SKImage? Board, SKBitmap? Background, int Active, int Target,
        float Fade, MuriReport? Judgement, Delegate? Hidden, int Revision);

    private const int ProgramLimit = 256;
    private readonly Dictionary<uint, (SKRuntimeEffect Effect, long Stamp)> _programs = [];
    private long _stamp;

    private SKRuntimeEffect Program(ScreenFilters filter)
    {
        if (!_programs.TryGetValue(filter.Mask, out var entry))
        {
            if (_programs.Count >= ProgramLimit)
            {
                var oldest = _programs.MinBy(p => p.Value.Stamp);
                _programs.Remove(oldest.Key);
                oldest.Value.Effect.Dispose();
            }
            entry = (filter.Compile(), 0);
        }
        _programs[filter.Mask] = (entry.Effect, ++_stamp);
        return entry.Effect;
    }

    private SKSurface Surface(SKImageInfo info) => SKSurface.Create(Context, false, info)
        ?? throw new InvalidOperationException($"GPU surface {info.Width}×{info.Height}");

    private static void Render(SKSurface surface, SKImageInfo info, float w, float h, double time, Action<Ink, double> sample)
    {
        var canvas = surface.Canvas;
        using var save = new SKAutoCanvasRestore(canvas, true);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(info.Width / w, info.Height / h);
        using var ink = new Ink(canvas);
        sample(ink, time);
    }

    private SKSurface Target(SKImageInfo info)
    {
        if (Context.IsAbandoned) throw new InvalidOperationException("GPU context lost");
        if (_target == null || info != _info)
        {
            ReleaseFrames();
            _info = info;
            _pixels = new SKBitmap(info);
            _target = Surface(info);
        }
        return _target;
    }

    private SKBitmap ReadFrame(SKSurface target)
    {
        // The UI consumes the readback before another draw can be submitted.
        if (!target.ReadPixels(_info, _pixels!.GetPixels(), _pixels.RowBytes, 0, 0))
            throw new InvalidOperationException("GPU readback");
        return _pixels;
    }

    internal SKBitmap DrawTransition(SKImageInfo info, float width, float height, Action<Ink> draw)
    {
        var target = Target(info);
        target.Canvas.Clear(SKColors.Transparent);
        Overlay(target, info, width, height, draw);
        return ReadFrame(target);
    }

    private static void Overlay(SKSurface target, SKImageInfo info, float width, float height, Action<Ink> draw)
    {
        var canvas = target.Canvas;
        using var save = new SKAutoCanvasRestore(canvas, true);
        canvas.Scale(info.Width / width, info.Height / height);
        using var ink = new Ink(canvas);
        draw(ink);
    }

    internal SKBitmap Draw(FrameKey key, SKImageInfo info, ScreenFilters? filter, double seconds,
        bool reuse, Action<Ink, double> sample, Action<Ink>? overlay = null)
    {
        var target = Target(info);
        if (_last != key || !reuse) Array.Clear(_tags);
        if (_last?.Scene != key.Scene && key.Scene.Alpha?.HasHistory != true) ReleaseHistory();
        _last = key;
        var frame = (long)Math.Round(seconds * HistoryRate);
        SKImage Source(int delay)
        {
            long id = frame - delay;
            int slot = reuse ? (int)(id & 15) : delay / 5;
            var buffer = _history[slot] ??= Surface(info);
            if (_tags[slot] != id)
            {
                _tags[slot] = null;
                Render(buffer, info, key.Width, key.Height,
                    reuse ? id / (double)HistoryRate : seconds - delay / (double)HistoryRate, sample);
                if (reuse) _tags[slot] = id;
            }
            return buffer.Snapshot();
        }
        if (filter == null)
            Render(target, info, key.Width, key.Height, seconds, sample);
        else
        {
            if (filter.Shatter) _glass ??= Surface(info.WithColorType(SKColorType.RgbaF16));
            filter.DrawPreview(target.Canvas, info.Width, info.Height, Program(filter), Source, _glass);
        }
        if (overlay != null) Overlay(target, info, key.Width, key.Height, overlay);
        return ReadFrame(target);
    }

    // Sample at playback cadence for normal songs. Bound scanning work even for
    // charts with extremely long tails. The intro and common variants go first.
    internal static ScreenFilters[] Plan(AlphaTimeline score, double duration, CancellationToken stop)
    {
        const int limit = 360 * HistoryRate, intro = 5 * HistoryRate;
        int count = (int)Math.Clamp(Math.Ceiling(duration * HistoryRate), 1, limit);
        var masks = new Dictionary<uint, (ScreenFilters Filter, int Count, double First)>();
        for (int i = 0; i < count; i++)
        {
            if ((i & 31) == 0 && stop.IsCancellationRequested) return [];
            double at = i < intro || count < limit ? i / (double)HistoryRate : 5 + (i - intro) * (duration - 5) / (count - intro);
            if (ScreenFilters.At(score, at) is not { } filter) continue;
            masks[filter.Mask] = masks.TryGetValue(filter.Mask, out var old)
                ? (old.Filter, old.Count + 1, old.First) : (filter, 1, at);
        }
        return masks.Values.OrderBy(e => e.First < 5 ? e.First : 5)
            .ThenByDescending(e => e.Count).ThenBy(e => e.First)
            .Take(ProgramLimit).Select(e => e.Filter).ToArray();
    }

    internal void Warm(Scene scene, Action<int> progress, CancellationToken stop)
    {
        if (scene.Alpha is not { HasFilters: true } score) return;
        var plan = Plan(score, scene.End, stop).Where(p => !_programs.ContainsKey(p.Mask)).ToArray();
        if (stop.IsCancellationRequested || plan.Length == 0) return;
        progress(5);
        var info = new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var source = Surface(info);
        using var result = Surface(info);
        using var glass = plan.Any(p => p.Shatter) ? Surface(info.WithColorType(SKColorType.RgbaF16)) : null;
        source.Canvas.Clear(SKColors.White);
        int last = 5;
        for (int i = 0; i < plan.Length && !stop.IsCancellationRequested; i++)
        {
            var filter = plan[i];
            // Compiling SkSL alone does not create a driver pipeline. Exercise
            // the same surface formats, inputs and shader as a real frame.
            var program = Program(filter);
            filter.DrawPreview(result.Canvas, info.Width, info.Height, program, _ => source.Snapshot(), glass);
            Context.Flush();
            int percent = 5 + (i + 1) * 95 / plan.Length;
            if (percent != last) progress(last = percent);
        }
    }

    private void ReleaseHistory()
    {
        foreach (var surface in _history) surface?.Dispose();
        Array.Clear(_history);
        Array.Clear(_tags);
        _glass?.Dispose();
        _glass = null;
    }

    private void ReleaseFrames()
    {
        ReleaseHistory();
        _target?.Dispose();
        _target = null;
        _pixels?.Dispose();
        _pixels = null;
        _last = null;
    }

    public void Dispose()
    {
        ReleaseFrames();
        foreach (var entry in _programs.Values) entry.Effect.Dispose();
        _device.Dispose();
    }
}
