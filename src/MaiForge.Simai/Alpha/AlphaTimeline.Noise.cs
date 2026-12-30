// SPDX-License-Identifier: GPL-3.0-only
// Port of MajdataViewAlpha NoiseZoneController and JsonDataLoader.ResolveNoiseWarningProgress.
using MaiForge.Core;
using static MaiForge.Simai.Alpha.AlphaVisualTiming;

namespace MaiForge.Simai.Alpha;

public sealed partial class AlphaTimeline
{
    private sealed record Block(SimaiNote Source, int Sensor, ScrollPoint[] Scroll, double Target, float Hs);
    public readonly record struct BlockFrame(bool Active, float Warning, AlphaStyle Style);
    private readonly List<Block> _blocks = [];
    public NoiseZoneTimeline Noise { get; } = new();
    public bool HasNoise => _blocks.Count > 0;
    public double NoiseEnd { get; private set; }
    private void AddBlock(AlphaEvent e)
    {
        if (!NoteExpressionParser.TryParse(e.Value, out var expr, out _)) return;
        var sensor = NoiseZoneTimeline.SensorIndex(expr.position.area, expr.position.position);
        if (sensor < 0) return;
        var length = AlphaNotes.Length(expr.duration, e.Bpm);
        double time = (double)e.Seconds;
        var source = new SimaiNote("", "", e.Value, e.Span, default, SimaiNoteKind.Touch, default, e.Seconds, length, []) { Stream = e.Stream };
        var scroll = _scroll.GetValueOrDefault((e.Stream,"blockarea")) ?? _scroll.GetValueOrDefault((e.Stream,"")) ?? NormalScroll;
        var speed = Lookup(e.Stream, "HS", "blockarea", time) ?? Lookup(e.Stream, "HS", "", time);
        RecordTimed(e,(double)length.Seconds,0,0);
        _blocks.Add(new(source, sensor, scroll, GetCumulativeScroll(scroll, time), speed?.Value(0) ?? 1));
        NoiseEnd = Math.Max(NoiseEnd, (double)source.EndSeconds);
    }

    public static int Sensor(string pad) => NoiseZoneTimeline.SensorIndex(pad[0], pad.Length > 1 ? pad[1] - '0' : 0);
    public BlockFrame[] Blocks(double now, float touchSpeed, Func<SimaiNote,bool>? hidden = null)
    {
        var result = new BlockFrame[33];
        foreach (var b in _blocks)
        {
            if (hidden?.Invoke(b.Source) == true) continue;
            double at = (double)b.Source.TimeSeconds;
            if (now >= (double)b.Source.EndSeconds) continue;
            float speed = touchSpeed * b.Hs;
            bool active = now >= at;
            float progress = active ? 1 : GetTouchWarningProgress(b.Target, GetCumulativeScroll(b.Scroll, now), speed);
            if (progress < 0) continue;
            ref var prior = ref result[b.Sensor];
            if (!active && prior.Active) continue;
            float warning = active ? 0 : Math.Max(prior.Warning, 1f - .55f * progress);
            if (!active && prior.Warning > 0) { prior = prior with { Warning = warning }; continue; }
            double born = FindFirstTouchVisibleTime(b.Scroll, GameplayRevealTime, at, b.Target, speed);
            prior = new(active, warning, Style(b.Source, "blockarea", false, now, double.IsNaN(born) ? at : born));
        }
        return result;
    }
}
