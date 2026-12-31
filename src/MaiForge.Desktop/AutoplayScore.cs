// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

[Flags]
internal enum StatGroups { None = 0, Scores = 1, Notes = 2, Marks = 4 }
[Flags]
internal enum Judgements { None = 0, Regular = 1, SlideEnd = 2, Both = Regular | SlideEnd }
internal enum CounterPosition { TopLeft, TopRight, BottomLeft, BottomRight }
internal enum CenterCounter { Combo, Achievement, Maximum, DxScore, FromHundred, ClassicScore }

internal sealed record VideoLayers
{
    public bool ExtendBackground { get; init; } = true;
    public const int DefaultRingPercent = 85;
    public int? RingPercent { get; init; } = DefaultRingPercent;
    public bool Rhythm { get; init; }
    public bool RhythmRight { get; init; }
    public bool Timestamp { get; init; }
    public bool Credit { get; init; }
    public bool HasMetadata => Rhythm || Timestamp || Credit;
    public TimeSignature Meter { get; init; } = TimeSignature.CommonTime;
    public VideoLayers WithMeter(TimeSignature meter) =>
        !Rhythm || Meter == meter ? this : this with { Meter = meter.IsValid() ? meter : TimeSignature.CommonTime };
    public StatGroups Statistics { get; init; }
    public CounterPosition Corner { get; init; } = CounterPosition.BottomLeft;
    public CenterCounter? Center { get; init; }
    public uint Color { get; init; } = 0xF04583;
    public string Font { get; init; } = "";
    public Judgements Judgements { get; init; }
    public bool HasCounters => Center != null || Statistics != StatGroups.None;
    public bool MoveCardRight => Statistics != StatGroups.None && Corner == CounterPosition.TopLeft;

    // Turning off the whole group is separate from editing its enabled categories.
    public VideoLayers SetCategory(Judgements category, bool enabled)
    {
        var next = enabled ? Judgements | category : Judgements & ~category;
        return next == Judgements.None ? this : this with { Judgements = next };
    }
}

internal readonly record struct ScoreCounts(int Tap, int Hold, int Slide, int Touch, int TouchHold,
    int Break, int Ex, int Firework, long Base)
{
    public int Total => Tap + Hold + Slide + Touch + TouchHold;
    public int Dx => 3 * Total;
    public long Classic => Base + Break * 100L;

    public ScoreCounts Add(SimaiNoteKind kind, NoteFlags flags)
    {
        bool broken = (flags & NoteFlags.Break) != 0;
        int weight = kind switch
        {
            SimaiNoteKind.Hold or SimaiNoteKind.TouchHold => 1000,
            SimaiNoteKind.Slide => 1500,
            _ => 500
        };
        return new(Tap + (kind == SimaiNoteKind.Tap ? 1 : 0), Hold + (kind == SimaiNoteKind.Hold ? 1 : 0),
            Slide + (kind == SimaiNoteKind.Slide ? 1 : 0), Touch + (kind == SimaiNoteKind.Touch ? 1 : 0),
            TouchHold + (kind == SimaiNoteKind.TouchHold ? 1 : 0), Break + (broken ? 1 : 0),
            Ex + ((flags & NoteFlags.Ex) != 0 ? 1 : 0), Firework + ((flags & NoteFlags.Firework) != 0 ? 1 : 0),
            Base + (broken ? 2500 : weight));
    }
}

internal readonly record struct ScoreReading(ScoreCounts Current, ScoreCounts Full)
{
    private decimal Bonus => Full.Break == 0 ? 0 : (decimal)Current.Break / Full.Break;
    public decimal Achievement => Full.Base == 0 ? 0 : Current.Base * 100m / Full.Base + Bonus;
    public decimal Maximum => Full.Base == 0 ? 0 : Full.Break == 0 ? 100 : 101;
    public decimal FromHundred => Full.Base == 0 ? 0 : 100 + Bonus;
    public static string Percent(decimal value) =>
        FormattableString.Invariant($"{decimal.Truncate(value * 10000) / 10000:F4}%");
}

internal readonly record struct ScoreHit(double Time, SimaiNote Source, SimaiNoteKind Kind, NoteFlags Flags,
    SKPoint At, SlideRoute? Tail);

// Autoplay assumes a Critical Perfect at the scheduled completion of each scoring unit.
// One prefix per hit makes playback, seeks, concurrent frame workers and range starts identical.
internal sealed class AutoplayScore
{
    public const double Lifetime = .22;
    private readonly ScoreHit[] _hits;
    private readonly ScoreCounts[] _prefix;
    public ScoreCounts Full => _prefix[^1];

    public AutoplayScore(VisualNote[] notes)
    {
        List<ScoreHit> hits = [];
        foreach (var visual in notes)
        {
            var n = visual.Note;
            // Avoiding a playable Mine earns full credit. FAKE notes and visual carriers never score.
            if (!n.Carrier && !n.IsFakeHead && (visual.Flags & NoteFlags.Headless) == 0)
            {
                int key = Notation.Key(n);
                var point = key == 0 ? TouchPosition(n) : n.IsDKey ? Polar(Angle(key) - 22.5, 480) : Key(key);
                var kind = n.Kind is SimaiNoteKind.Slide or SimaiNoteKind.Wifi
                    ? (key == 0 ? SimaiNoteKind.Touch : SimaiNoteKind.Tap) : n.Kind;
                hits.Add(new((double)(n.TimeSeconds + (n.HoldLength?.Seconds ?? 0)), n, kind, visual.Flags, point, null));
            }
            // A branch ends once, even when its path is a chain or a three-lane Wi-Fi.
            foreach (var tail in visual.Routes)
                if (tail.JudgedTail)
                    hits.Add(new(tail.End, n, SimaiNoteKind.Slide, tail.IsBreak ? NoteFlags.Break : NoteFlags.None,
                        tail.Points[^1], tail));
        }
        _hits = [.. hits.OrderBy(h => h.Time)];
        _prefix = new ScoreCounts[_hits.Length + 1];
        for (int i = 0; i < _hits.Length; ++i)
            _prefix[i + 1] = _prefix[i].Add(_hits[i].Kind, _hits[i].Flags);
    }

    private int Through(double time)
    {
        int lo = 0, hi = _hits.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_hits[mid].Time <= time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    public ScoreReading At(double time) => new(_prefix[Through(time)], Full);
    public ReadOnlySpan<ScoreHit> Recent(double time) =>
        _hits.AsSpan(Through(time - Lifetime)..Through(time));
}
