// SPDX-License-Identifier: GPL-3.0-only
using static MaiForge.Core.Messages;

namespace MaiForge.Core;

public readonly record struct TempoChange(Beat Beat, decimal Bpm);

/// <summary>Tempo changes apply on their beat. Seconds include the file offset exactly once.</summary>
public sealed class TempoMap
{
    private readonly List<Segment> _segments = [];
    private readonly record struct Segment(Beat Beat, decimal Seconds, decimal Bpm);

    public TempoMap(decimal offsetSeconds, IEnumerable<TempoChange> changes)
    {
        foreach (var change in changes)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(change.Bpm);
            if (_segments.Count == 0 && change.Beat != default ||
                _segments.Count > 0 && change.Beat.CompareTo(_segments[^1].Beat) <= 0)
                throw new ArgumentException(Tr("变速表必须从第 0 拍开始并严格递增。"), nameof(changes));

            var seconds = _segments.Count == 0 ? offsetSeconds : SecondsAt(change.Beat);
            _segments.Add(new Segment(change.Beat, seconds, change.Bpm));
        }
        if (_segments.Count == 0)
            throw new ArgumentException(Tr("缺少起始 BPM。"), nameof(changes));
    }

    private Segment At(Beat beat)
    {
        var low = 0;
        var high = _segments.Count;
        while (high - low > 1)
        {
            var mid = (low + high) / 2;
            if (_segments[mid].Beat.CompareTo(beat) <= 0)
                low = mid;
            else
                high = mid;
        }
        return _segments[low];
    }

    public decimal BpmAt(Beat beat) => At(beat).Bpm;
    public IReadOnlyList<TempoChange> Changes => _segments.Select(s => new TempoChange(s.Beat, s.Bpm)).ToArray();
    public Beat SegmentStart(Beat beat) => At(beat).Beat;

    public decimal SecondsAt(Beat beat)
    {
        var segment = At(beat);
        return segment.Seconds + (beat - segment.Beat).ToDecimal() * 60m / segment.Bpm;
    }

    private Segment AtSeconds(decimal seconds)
    {
        int low = 0, high = _segments.Count;
        while (high - low > 1)
        {
            int mid = (low + high) / 2;
            if (_segments[mid].Seconds <= seconds) low = mid;
            else high = mid;
        }
        return _segments[low];
    }
    public TempoChange TempoAtSeconds(decimal seconds)
    {
        var segment = AtSeconds(seconds);
        return new TempoChange(segment.Beat, segment.Bpm);
    }

    public decimal BeatAtSeconds(decimal seconds)
    {
        var segment = AtSeconds(seconds);
        return segment.Beat.ToDecimal() + (seconds - segment.Seconds) * segment.Bpm / 60m;
    }

    /// <summary>Compare on the audio timeline. A tempo change can fall inside a grid cell.</summary>
    public Beat NearestGridBeat(decimal seconds, Beat step, bool allowPickup = false)
    {
        if (step.Numerator.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(step));
        decimal position = BeatAtSeconds(seconds);
        if (position <= 0 && !allowPickup) return default;
        long cell = (long)Math.Floor(position * (decimal)step.Denominator / (decimal)step.Numerator);
        var left = new Beat(step.Numerator * cell, step.Denominator);
        var right = left + step;
        decimal from = SecondsAt(left), to = SecondsAt(right);
        if (from < Math.Min(0, _segments[0].Seconds)) return right;
        return seconds - from < to - seconds ? left : right;
    }

    public long SampleAt(Beat beat, int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        return checked((long)decimal.Round(SecondsAt(beat) * sampleRate, 0, MidpointRounding.AwayFromZero));
    }
}
