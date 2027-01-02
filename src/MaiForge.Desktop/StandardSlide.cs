// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using MaiForge.Simai.Alpha;
using SkiaSharp;

namespace MaiForge.Desktop;

// The 41 ordinary templates are shared with Alpha. Wi-Fi has its own fan sprites.
// Cache only single key-to-key steps, never user-authored paths or complete chains.
internal sealed class StandardSlide
{
    internal readonly record struct Arrow(SKPoint At, float Direction);
    private static readonly ConcurrentDictionary<(int Start, string Path), StandardSlide?> Cache = new();
    internal Arrow[] Arrows { get; }
    private readonly SKPoint _start, _end;
    private readonly float _exitTurn;

    internal static StandardSlide? Get(int start, string path) =>
        Cache.GetOrAdd((start, path), static key =>
        {
            if (!AlphaRouteSource.TryGetSlideVisualRoute($"{key.Start}{key.Path}[4:1]", out var bars, out var prefab))
                return null;
            string name = SlideShapeResolver.NormalizePrefabKey(prefab);
            var angles = SlideAngles.For(name);
            if (bars.Count != angles.Length || bars.Count == 0) return null;
            bool mirror = prefab.StartsWith('-');
            float rotation = 45 * (mirror ? key.Start : key.Start - 1);
            var arrows = new Arrow[bars.Count];
            for (int i = 0; i < bars.Count; i++)
            {
                var point = bars[i];
                float angle = angles[i] / 100f;
                arrows[i] = new(new(point.X * 100, -point.Y * 100), rotation + (mirror ? 180 - angle : angle));
            }
            bool flip = mirror ^ (name is "pq1" or "pq2" or "pq3" or "pq4" or "pq5" or "pq6");
            return new StandardSlide(key.Start, key.Path[^1] - '0', arrows, flip);
        });

    private StandardSlide(int start, int end, Arrow[] arrows, bool flip)
    {
        _start = FieldGeometry.Key(start);
        _end = FieldGeometry.Key(end);
        Arrows = arrows;
        // SlideDrop extends the last bar's rotation to the key for curved tails.
        var last = arrows[^1].At;
        float dot = (last.X * _end.X + last.Y * _end.Y) / (last.Length * _end.Length);
        float angle = MathF.Acos(Math.Clamp(dot, -1, 1)) * 180 / MathF.PI;
        float UnityAngle(Arrow bar) => (198 - bar.Direction + (flip ? 180 : 0) + 720) % 360;
        _exitTurn = UnityAngle(arrows[^1]) < UnityAngle(arrows[^2]) ? angle : -angle;
    }

    // MajdataView advances through start, arrow centres and end, in that order.
    internal (SKPoint Position, float Rotation) Guide(double progress)
    {
        double step = Math.Clamp(progress, 0, 1) * (Arrows.Length + 1);
        int index = Math.Min((int)step, Arrows.Length);
        float t = (float)(step - index);
        var a = index == 0 ? _start : Arrows[index - 1].At;
        var b = index == Arrows.Length ? _end : Arrows[index].At;
        float direction = Arrows[Math.Min(index, Arrows.Length - 1)].Direction;
        if (index + 1 < Arrows.Length)
            direction += t * MathF.IEEERemainder(Arrows[index + 1].Direction - direction, 360);
        else
            direction += index == Arrows.Length ? _exitTurn : t * _exitTurn;
        // The arrow sprite faces left. The guiding star adds 18 degrees in Unity's Y-up plane.
        return (new(float.Lerp(a.X, b.X, t), float.Lerp(a.Y, b.Y, t)), direction + 180 - 18);
    }
}
