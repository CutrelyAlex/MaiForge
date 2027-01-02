// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;

namespace MaiForge.Desktop;

internal static class FieldGeometry
{
    public static float Angle(int key) => -67.5f + 45 * (key - 1);
    public static SKPoint Polar(double angle, double radius)
    {
        var a = angle * Math.PI / 180;
        return new((float)(Math.Cos(a) * radius), (float)(Math.Sin(a) * radius));
    }
    public static SKPoint Key(int key, float radius = 480) => Polar(Angle(key), radius);
    public static int KeyAt(SKPoint point) => Notation.Wrap(1 + (int)Math.Floor((Math.Atan2(point.Y, point.X) * 180 / Math.PI + 90) / 45));
    public static SKPoint AlphaPosition(string zone, float? radius = null)
    {
        if (string.IsNullOrEmpty(zone) || zone[0] == 'C') return default;
        bool key = char.IsAsciiDigit(zone[0]);
        float angle = Angle(zone[key ? 0 : 1] - '0');
        if (zone[0] is 'D' or 'E' || key && zone.EndsWith('d')) angle -= 22.5f;
        return Polar(angle, radius ?? (key ? 480 : zone[0] switch { 'B' => 230, 'E' => 300, _ => 410 }));
    }

    public static SKPoint TouchPosition(SimaiNote note) => note.Decoration is { } alpha
        ? AlphaPosition(Notation.Zone(note), alpha.Radius > 0 ? alpha.Radius * 100 : null)
        : Zone(Notation.Zone(note));

    public static SKPoint Zone(string zone)
    {
        if (zone[0] == 'C') return default;
        var angle = Angle(zone[1] - '0');
        return zone[0] switch
        {
            'B' => Polar(angle, 222),
            'D' => Polar(angle - 22.5, 434),
            'E' => Polar(angle - 22.5, 310),
            _ => Polar(angle, 397)
        };
    }

    public static readonly SKPath AreaD = SKPath.ParseSvgPathData("M-70 -475 A480 480 0 0 1 70 -475 L54 -345 L0 -399 L-54 -345Z");
    public static readonly SKPath AreaA = SKPath.ParseSvgPathData("M70 -475 A480 480 0 0 1 286.4 -385.3 L207 -281 L158 -281 L88 -310 L54 -345Z");
    public static readonly SKPath AreaB = SKPath.ParseSvgPathData("M6 -226 L61 -281 L156 -241 L156 -164 L128 -136 L57 -136 L6 -188Z");
    public static readonly SKPath AreaC = SKPath.ParseSvgPathData("M-51 -125 L51 -125 L125 -51 L125 51 L51 125 L-51 125 L-125 51 L-125 -51Z");
    public static readonly SKPath AreaE = SKPath.ParseSvgPathData("M0 -383 L73 -310 L0 -237 L-73 -310Z");
    public static readonly string[] Zones = ["C", .. "ABDE".SelectMany(c => Enumerable.Range(1, 8).Select(k => $"{c}{k}"))];

    public static string ZoneAt(SKPoint point)
    {
        if (AreaC.Contains(point.X, point.Y)) return "C";
        double angle = Math.Atan2(point.Y, point.X) * 180 / Math.PI;
        for (int k = 1; k <= 8; k++)
        {
            var p = Polar(angle - (k - 1) * 45, point.Length);
            if (AreaA.Contains(p.X, p.Y)) return "A" + k;
            if (AreaB.Contains(p.X, p.Y)) return "B" + k;
            if (AreaD.Contains(p.X, p.Y)) return "D" + k;
            if (AreaE.Contains(p.X, p.Y)) return "E" + k;
        }
        return Zones.MinBy(z => (Zone(z) - point).Length)!;
    }

    private static double Degrees(SKPoint p) => Math.Atan2(p.Y, p.X) * 180 / Math.PI;
    private static double Sweep(double angle, int sign)
    {
        double delta = (angle * sign % 360 + 360) % 360;
        return sign * (delta < .01 ? 360 : delta);
    }

    // Construct paths in a 480-unit field. Uniform distance sampling prevents acceleration at joins.
    public static SKPoint[] Route(int first, string path, int fan = 0, List<RoutePart>? parts = null)
    {
        var points = new List<SKPoint> { Key(first) };
        int key = first;
        double length = 0;
        foreach (System.Text.RegularExpressions.Match part in Notation.PathParts().Matches(path))
        {
            string shape = part.Groups[1].Value;
            int end = part.Value[^1] - '0';
            int from = points.Count;
            var a = Key(key);
            var b = Key(end + (shape == "w" ? fan : 0));
            switch (shape)
            {
                case "v": points.Add(default); break;
                case "V": points.Add(Key(part.Value[1] - '0')); break;
                case "^":
                case ">":
                case "<":
                    int sign = shape == "^" ? ((end - key + 8) % 8 < 4 ? 1 : -1) : (shape == ">" == Notation.Top(key) ? 1 : -1);
                    Arc(default, 480, Angle(key), Sweep(Angle(end) - Angle(key), sign));
                    break;
                case "s":
                case "z":
                    float turn = shape == "s" ? -90 : 90;
                    points.Add(Polar(Angle(key) + turn, 199));
                    points.Add(Polar(Angle(end) + turn, 199));
                    break;
                case "p":
                case "q":
                case "pp":
                case "qq":
                    int direction = shape[0] == 'p' ? -1 : 1;
                    float r = shape.Length == 1 ? 183.688f : 221.731f;
                    var center = shape.Length == 1 ? default : Polar(Angle(key) - 67.5 * direction, r);
                    double Tangent(SKPoint p, int d) => Degrees(p - center) + d * Math.Acos(Math.Min(1, r / (p - center).Length)) * 180 / Math.PI;
                    double start = Tangent(a, direction), finish = Tangent(b, -direction);
                    double arc = Sweep(finish - start, direction);
                    // Only ppqq4 and ppqq5 make an extra turn. The short ppqq3
                    // (1pp3, 8qq6, etc.) also sweeps less than 135 degrees.
                    int offset = ((key - end) * direction + 8) % 8;
                    if (shape.Length == 2 && offset is 3 or 4) arc += direction * 360;
                    Arc(center, r, start, arc);
                    break;
            }
            points.Add(b);
            if (parts != null)
            {
                // Keep segment durations proportional to the continuous path used by the editor and judgement.
                for (int i = from; i < points.Count; i++) length += (points[i] - points[i - 1]).Length;
                parts.Add(new(part.Value, end, length, shape == "w" ? null : StandardSlide.Get(key, part.Value)));
            }
            key = end;
        }
        if (parts != null)
            for (int i = 0; i < parts.Count; i++)
                parts[i] = parts[i] with { Fraction = length > 0 ? parts[i].Fraction / length : (i + 1d) / parts.Count };
        return Resample(points);

        void Arc(SKPoint center, float radius, double start, double sweep)
        {
            int count = (int)Math.Ceiling(Math.Abs(sweep) / 2);
            for (int i = 0; i <= count; i++) points.Add(center + Polar(start + sweep * i / count, radius));
        }
    }

    private static SKPoint[] Resample(List<SKPoint> points)
    {
        var result = new List<SKPoint> { points[0] };
        float remaining = 5;
        for (int i = 1; i < points.Count; ++i)
        {
            var v = points[i] - points[i - 1];
            var len = v.Length;
            while (remaining < len)
            {
                float f = remaining / len;
                result.Add(points[i - 1] + new SKPoint(f * v.X, f * v.Y));
                remaining += 5;
            }
            remaining -= len;
        }
        result.Add(points[^1]);
        return result.ToArray();
    }

    internal static SKPoint[] AlphaPreview(string expression, int fan = 0)
    {
        if (!SlidePathParser.TryParsePath(expression + "[4:1]", out var parsed)) return [];
        try
        {
            var points = AlphaPoints(parsed, fan).Select(point => new SKPoint(point.X * 100, -point.Y * 100)).ToList();
            return points.Count > 1 ? Resample(points) : [];
        }
        catch (FormatException) { return []; }
    }

    private static List<System.Numerics.Vector3> AlphaPoints(SlidePathData parsed, int fan)
    {
        var path = parsed.segments[0];
        if (fan != 0) path.end.position = Notation.Wrap(path.end.position + fan);
        return AlphaPathGeometry.Build(parsed);
    }

    public static SKPoint[] AlphaRoute(SlideSegment segment, int fan, List<RoutePart> parts)
    {
        var points = new List<SKPoint>();
        double length = 0;
        foreach (var step in segment.Steps)
        {
            string tail = step.Shape == "SC" ? step.Code[step.Start.Length..] : step.Shape + step.Via + step.End;
            var expression = step.Shape == "SC" ? step.Code : step.Start + tail;
            if (!SlidePathParser.TryParsePath(expression + "[4:1]", out var parsed))
                throw new FormatException(expression);
            var path = parsed.segments[0];
            foreach (var point in AlphaPoints(parsed, fan))
            {
                SKPoint xy = new(point.X * 100, -point.Y * 100);
                if (points.Count > 0) length += (xy - points[^1]).Length;
                points.Add(xy);
            }
            var layout = step.Start is [>= '1' and <= '8'] && step.End is [>= '1' and <= '8']
                && step.Via.Length <= 1 && step.Shape != "w" && Notation.Shapes.Contains(step.Shape)
                ? StandardSlide.Get(step.Start[0] - '0', tail) : null;
            parts.Add(new(tail, path.end.IsTouch ? 9 : path.end.position, length, layout));
        }
        for (int i = 0; i < parts.Count; i++)
            parts[i] = parts[i] with { Fraction = length > 0 ? parts[i].Fraction / length : (i + 1d) / parts.Count };
        return Resample(points);
    }
}

internal readonly record struct RoutePart(string Path, int Key, double Fraction, StandardSlide? Layout = null);
internal sealed record SlideRoute(double Start, double End, SKPoint[] Points, int StartKey, int Fan, bool First, bool IsBreak,
    IReadOnlyList<RoutePart> Parts, bool Mine = false, string Skin = "", bool JudgedTail = false, bool Continues = false);
internal sealed record VisualNote(SimaiNote Note, NoteFlags Flags, bool Each, bool SlideEach, List<SlideRoute> Routes)
{
    public bool DoubleStar { get; init; } = Note.Branches.Count > 1;
}
internal readonly record struct TempoMarker(double Seconds, decimal Before, decimal After, Beat Beat)
{
    public static TempoMarker[] Build(TempoMap tempo)
    {
        var changes = tempo.Changes;
        List<TempoMarker> markers = [];
        for (int i = 1; i < changes.Count; i++)
        {
            var change = changes[i];
            if (change.Bpm != changes[i - 1].Bpm)
                markers.Add(new((double)tempo.SecondsAt(change.Beat), changes[i - 1].Bpm, change.Bpm, change.Beat));
        }
        return markers.ToArray();
    }
}

internal sealed class Scene(SimaiDifficulty chart)
{
    public SimaiDifficulty Chart { get; } = chart;
    public AlphaTimeline? Alpha { get; } = chart.MajdataAlpha ? new(chart) : null;
    public bool HasJudgeInfo { get; } = chart.MajdataAlpha && chart.Events.Any(e => e.Name == "SHOWJUDGEINFO");
    public double LookAhead(Display display) => Alpha is { ChangesMotion: true }
        ? Alpha.Approach((float)display.Speed, (float)display.TouchSpeed, display.StarSeconds) : display.LookAhead;
    public VisualNote[] Notes { get; } = Build(chart);
    private sealed record Visibility(double Ring, double Touch, double Star, Dictionary<int, VisualNote[]>? Buckets);
    private Visibility? _visibility;
    public ReadOnlySpan<VisualNote> Visible(double time, Display options)
    {
        if (Alpha == null || time < -10 || time > 86400 || Notes.Length < 100)
            return Candidates(time - .121, time + LookAhead(options) + .001);
        double lead = Math.Max(options.StarSeconds, options.StarLead == 0 ? 3 / options.Velocity : options.StarSeconds);
        var index = _visibility;
        if (index == null || index.Ring != options.Speed || index.Touch != options.TouchSpeed || index.Star != lead)
        {
            var buckets = new Dictionary<int, List<VisualNote>>();
            long count = 0;
            foreach (var v in Notes)
            {
                double first = Alpha.Earliest(v.Note, (float)options.Speed, (float)options.TouchSpeed, lead, -10);
                int a = (int)Math.Clamp(Math.Floor(first - .001), -10, 86401);
                int b = (int)Math.Clamp(Math.Floor((double)v.Note.EndSeconds + .121), -11, 86400);
                count += Math.Max(0, b - a + 1);
                if (count > 500000) break;
                for (int i = a; i <= b; i++)
                {
                    if (!buckets.TryGetValue(i, out var list)) buckets.Add(i, list = []);
                    list.Add(v);
                }
            }
            _visibility = index = new(options.Speed, options.TouchSpeed, lead,
                count > 500000 ? null : buckets.ToDictionary(p => p.Key, p => p.Value.ToArray()));
        }
        return index.Buckets == null ? Candidates(time - .121, time + LookAhead(options) + .001)
            : index.Buckets.GetValueOrDefault((int)Math.Floor(time));
    }
    public TempoMarker[] TempoMarkers { get; } = TempoMarker.Build(chart.Tempo);
    private readonly Lazy<(decimal Low, decimal High)> _bpmRange = new(() =>
    {
        var changes = chart.Tempo.Changes;
        return (changes.Min(t => t.Bpm), changes.Max(t => t.Bpm));
    });
    public (decimal Low, decimal High) BpmRange => _bpmRange.Value;
    // Editing and ordinary playback don't need a score index.
    public AutoplayScore Score => _autoplay ?? LazyInitializer.EnsureInitialized(ref _autoplay, CreateScore);
    private AutoplayScore? _autoplay;
    private AutoplayScore CreateScore() => new(Notes);
    public Impact[] Impacts { get; } = Impact.Build(chart);
    private readonly Impact[] _fireworks = Firework.Index(chart);
    public Firework? FireworkAt(double at, Func<SimaiNote, bool>? hidden = null) =>
        Firework.Sample(_fireworks, at, hidden);
    public SimaiNote[] PlaybackOrder { get; } = chart.Notes.OrderBy(n => n.TimeSeconds).ToArray();
    private readonly double _end = (double)chart.Notes.Select(n => n.EndSeconds).DefaultIfEmpty().Max();
    public double End => Alpha == null ? _end : Math.Max(_end, Math.Max(Math.Max(Alpha.NoiseEnd, Alpha.VisualEnd),
        Chart.Events.Count == 0 ? 0 : (double)Chart.Events[^1].Seconds));
    // Preserve source order even for staggered notes. Discard only prefixes
    // that have completely ended and suffixes that have yet to start.
    private readonly (double End, double Start)[] _bounds = Bounds(chart);

    private static (double, double)[] Bounds(SimaiDifficulty chart)
    {
        var notes = chart.Notes;
        var bounds = new (double End, double Start)[notes.Count];
        double end = double.NegativeInfinity, start = double.PositiveInfinity;
        for (int i = 0; i < notes.Count; i++)
        {
            int j = notes.Count - 1 - i;
            bounds[i].End = end = Math.Max(end, (double)notes[i].EndSeconds);
            bounds[j].Start = start = Math.Min(start, (double)notes[j].TimeSeconds);
        }
        return bounds;
    }

    public ReadOnlySpan<VisualNote> Candidates(double from, double to)
    {
        int lo = 0, hi = Notes.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_bounds[mid].End < from) lo = mid + 1;
            else hi = mid;
        }
        int first = lo;
        hi = Notes.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_bounds[mid].Start <= to) lo = mid + 1;
            else hi = mid;
        }
        return Notes.AsSpan(first, lo - first);
    }

    private static VisualNote[] Build(SimaiDifficulty chart)
    {
        var groups = chart.MajdataAlpha ? null : chart.Notes.ToLookup(n => n.Beat);
        var heads = chart.MajdataAlpha ? chart.Notes.Where(AlphaTimeline.CountsHead)
            .GroupBy(AlphaTimeline.BeatTime).Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet() : null;
        var trails = chart.MajdataAlpha ? chart.Notes.Where(n => n.Branches.Count > 0)
            .ToLookup(n => (n.Stream, AlphaTimeline.BeatTime(n))) : null;
        Dictionary<(string Start, string Path, int Fan), (SKPoint[] Points, List<RoutePart> Parts)> geometries = [];
        return chart.Notes.Select(n =>
        {
            List<SlideRoute> routes = [];
            var flags = Notation.Flags(n.Token);
            var branches = n.Branches.Count == 0 || chart.MajdataAlpha ? [] : n.Token.Split('*');
            int index = 0;
            foreach (var branch in n.Decoration?.Carrier is { } carrier ? [carrier] : n.Branches)
            {
                bool broken = chart.MajdataAlpha ? branch.Broken : branches[index][(index == 0 ? Notation.PathParts().Match(n.Token).Index : 0)..].Contains('b');
                index++;
                int first = Notation.Key(n);
                foreach (var segment in branch.Segments)
                {
                    int spread = segment.Path.Contains('w') ? 1 : 0;
                    for (int f = -spread; f <= spread; f++)
                    {
                        List<RoutePart> parts = [];
                        SKPoint[] points;
                        if (segment.Steps.Count == 0) points = FieldGeometry.Route(first, segment.Path, f, parts);
                        else
                        {
                            var step = segment.Steps[0];
                            first = char.IsAsciiDigit(step.Start[0]) ? step.Start[0] - '0' : 0;
                            var key = (step.Start, segment.Path, f);
                            if (!geometries.TryGetValue(key, out var path))
                                geometries[key] = path = (FieldGeometry.AlphaRoute(segment, f, parts), parts);
                            (points, parts) = path;
                        }
                        bool last = ReferenceEquals(segment, branch.Segments[^1]);
                        routes.Add(new((double)segment.StartSeconds, (double)segment.EndSeconds, points, first,
                            spread == 0 ? 2 : f, ReferenceEquals(segment, branch.Segments[0]), broken, parts, branch.Mine,
                            segment.Steps.LastOrDefault()?.Skin ?? "",
                            JudgedTail: !n.Carrier && !n.IsFakeSlide && f == 0 && last, Continues: !last));
                    }
                    first = segment.Path[^1] - '0';
                }
            }
            if (heads != null && trails != null)
            {
                var time = AlphaTimeline.BeatTime(n);
                bool yellow = heads.Contains(time) && AlphaTimeline.CountsHead(n);
                int moving = 0, sameStart = 0;
                if (n.Branches.Count > 0)
                foreach (var other in trails[(n.Stream, time)])
                {
                    int paths = other.Branches.Count(b => !b.Mine);
                    moving += paths;
                    if (other.IsDKey == n.IsDKey && Notation.Zone(other) == Notation.Zone(n)) sameStart += paths;
                }
                return new VisualNote(n, flags, yellow, moving > 1, routes) { DoubleStar = !n.Mine && sameStart > 1 };
            }
            var simultaneous = groups![n.Beat].Where(x => x.Stagger == n.Stagger && x.Id != n.Id && x.IsFake == n.IsFake && !x.Mine && !x.Carrier);
            bool each = !n.Mine && !n.Carrier && n.Stagger == 0 && !flags.HasFlag(NoteFlags.Headless) &&
                simultaneous.Any(x => Notation.Zone(x) != Notation.Zone(n) && !Notation.Flags(x.Token).HasFlag(NoteFlags.Headless));
            // A shared head is one press with multiple trails. A chain's segments
            // and a single Wi-Fi's three lanes still form just one trail.
            bool slideEach = n.Branches.Count > 1 || n.Branches.Count == 1 && simultaneous.Any(Notation.IsSlide);
            return new VisualNote(n, flags, each, slideEach, routes);
        }).ToArray();
    }
}
