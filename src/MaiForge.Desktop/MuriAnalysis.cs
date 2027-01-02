// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal enum MuriKind { 外键, 撞尾, 叠键, 内屏, 多押, Mine, 噪域 }
internal enum HandWarning { None, TapRelease, SharedStart }

internal sealed record MuriIssue(MuriKind Kind, SimaiNote Target, SimaiNote Source, string Pad, double Expected,
    double? Candidate, double? Actual, string DetailText, int Hands = 0)
{
    public SimaiNote[] Participants { get; init; } = [];
    public SlideBrush? Brush { get; init; }
    public bool ReachRisk { get; init; }
    public HandWarning HandRisk { get; init; }
    public bool Severe { get; init; }
    public int? SwipeSpeed { get; init; }
    public string? SwipeRoute { get; init; }
    public SlideDetour? Detour { get; init; }
    public string? MovementRoute => Detour?.Route ?? SwipeRoute;
    public bool Informational { get; init; }
    public FormattableString? Hint { get; init; }
    public string? HandHint => Hint == null ? null : Fmt(Hint);
    public string Explanation => Brush is not { Pads.Length: > 0 } b ? HandHint ?? Reason :
        b.Marginal ? Fmt($"临界擦碰 {b.Pads}，{Target.Token} 提前 {Math.Round((Expected - Time) * 1000):0} ms 完成。") :
        Fmt($"极易蹭到 {b.Pads}，{Target.Token} 提前 {Math.Round((Expected - Time) * 1000):0} ms 完成。");
    public string Detail => Kind != MuriKind.内屏 ? DetailText : DetailText == "扇形三路提前完成"
        ? Tr("扇形三路提前完成") : DetailText.Replace("(跳过)", Tr("(跳过)"));
    public string KindLabel => Detour != null ? Tr("星星暂离") : Tr(Kind.ToString());
    public bool Caution => !Severe && !Informational && (Kind == MuriKind.撞尾 || Actual == null ||
        Hint != null || HandRisk != HandWarning.None || Brush is { Marginal: true });
    public string Severity => Informational ? Tr("手法提示") : Severe ? Tr("严重撞尾") : Caution ? Tr("警告") : Tr("高风险");
    public double Time => Kind == MuriKind.内屏 ? Actual!.Value : Expected;
    public string Evidence => Candidate.HasValue ? Actual.HasValue ? Tr("静态 + 动态") : Tr("静态候选") : Tr("动态模拟");
    public string Delta => Detour != null ? $"{Detour.Speed} mm/s" : SwipeSpeed.HasValue ? $"{SwipeSpeed} mm/s" :
        Informational && Kind == MuriKind.多押 ? (Target.Kind == SimaiNoteKind.Wifi ? Tr("扇形分推") : Tr("指尖保持")) :
        !Informational && Hint != null ? Tr("极限操作") : ReachRisk ? Tr("跨度过大") : Kind == MuriKind.多押 ? Fmt($"{Hands} 押") :
        $"{((Actual ?? Candidate) - Expected) * 1000:+0;-0;0} ms";
    public string Reason => Kind switch
    {
        MuriKind.Mine or MuriKind.噪域 => Detail,
        MuriKind.外键 when Informational => Tr("同头星星交替起滑"),
        MuriKind.外键 => Tr("起滑可能误触按键"),
        MuriKind.撞尾 => Tr("滑动途经按键"),
        MuriKind.叠键 => Tr("同区按键间隔过短"),
        MuriKind.内屏 when Brush is { Pads.Length: 0 } timing =>
            timing.Marginal ? Tr("临界擦碰导致星星提前完成") : Tr("滑动极易蹭到其他触区，星星提前完成"),
        MuriKind.内屏 when Brush is { Marginal: true } edge => Fmt($"临界擦碰 {edge.Pads}，星星提前完成"),
        MuriKind.内屏 when Brush is { } hit => Fmt($"极易蹭到 {hit.Pads}，星星提前完成"),
        MuriKind.内屏 => Tr("其他动作提前完成星星"),
        _ when Informational => MovementRoute ?? Delta,
        _ when HandRisk == HandWarning.TapRelease => Tr("点按松手期间短暂超过两手"),
        _ when HandRisk == HandWarning.SharedStart => Tr("同头滑轨分叉前需兼顾按键"),
        _ when Hint != null => Tr("需要同手兼顾触区"),
        _ when ReachRisk => Tr("超出设定的单手跨度"),
        _ => Tr("模拟占手超过两只")
    };
}

internal readonly record struct AreaHit(string Pad, double Time, double Fraction, bool Skipped, string? Source);
internal sealed record MuriReport(MuriIssue[] Issues, Dictionary<SlideRoute, AreaHit[]> Progress)
{
    // Only arrow removal follows judgement. The guiding star always follows musical time.
    internal float Cleared(VisualNote note, SlideRoute route, double time)
    {
        float Fraction(SlideRoute lane)
        {
            if (Progress.TryGetValue(lane, out var hits))
                for (int i = hits.Length - 1; i >= 0; i--)
                    if (hits[i].Time <= time) return (float)hits[i].Fraction;
            return 0;
        }
        float cleared = Fraction(route);
        if (route.Fan == 0)
            foreach (var lane in note.Routes)
                if (lane.Fan is -1 or 1 && lane.Start == route.Start && lane.End == route.End)
                    cleared = Math.Min(cleared, Fraction(lane));
        return cleared;
    }
}

// All simulation times are seconds on the chart clock. Contacts and releases are quantized
// separately at 180 Hz. The path samples are shared with the editor, never copied from a skin.
internal sealed partial class MuriAnalysis(CancellationToken cancel, TouchLimits limits)
{
    private const double Tick = 1d / 180, Overlap = 6 * Tick, Window = .2, Available = .15;
    private const double Epsilon = 1e-7;
    private const float SlideHandRadius = TouchLimits.DefaultSlideWarningRadius;
    private static double Frame(double time) => Math.Ceiling((time - Epsilon) / Tick) * Tick;
    private sealed record Press(SimaiNote Note, string Pad, double Start, double End, bool Touch);
    private sealed record Region(string Pad, SKPoint Center, float Radius);
    private sealed record Visit(string Pad, double Enter, double Leave, double Closest, float Distance);
    private sealed record Stroke(SimaiNote Note, SlideRoute Route, SKPoint[] Motion, Visit[] Visits, Visit[] Areas, bool Last)
    {
        public double At(double fraction) => Route.Start + fraction * (Route.End - Route.Start);
    }
    private readonly Dictionary<string, List<Press>> _keys = [];
    private readonly List<Stroke> _strokes = [];
    private readonly List<MuriIssue> _issues = [];
    private readonly Dictionary<SlideRoute, AreaHit[]> _progress = [];
    private static readonly Region[] Pads = Zones.Select(z => new Region(z, z[0] switch
    {
        'A' => Key(z[1] - '0', 410),
        'B' => Key(z[1] - '0', 220),
        'D' => Polar(Angle(z[1] - '0') - 22.5, 440),
        _ => Zone(z)
    }, z[0] switch { 'A' => 100, 'B' => 75, 'C' => 105, 'D' => 65, _ => 60 })).ToArray();

    internal static MuriReport Run(Scene scene, bool scan, bool simulate, CancellationToken cancel = default,
        TouchLimits? limits = null)
    {
        var job = new MuriAnalysis(cancel, limits is { Valid: true } ? limits : new());
        job.Index(scene);
        if (scene.Alpha is { HasNoise: true } alpha) job._noise = alpha.Noise;
        job.CheckPresses(scan, simulate);
        if (simulate)
        {
            job.Simulate(scene);
            job.ResolveSharedSlides(scene);
            job.ResolveSlideDetours(scene);
        }
        if (scene.Alpha != null && (scan || simulate)) job.AlphaContacts(scene, scan, simulate);
        return new(job._issues.OrderBy(x => x.Time).ThenBy(x => x.Kind).ToArray(), job._progress);
    }

    private NoiseZoneTimeline? _noise;

    private void AlphaContacts(Scene scene, bool scan, bool simulate)
    {
        string Text(string zh, string en, string ja) => Language switch { "en-US" => en, "ja-JP" => ja, _ => zh };
        if (_noise != null)
        foreach (var (pad, presses) in _keys)
        foreach (var press in presses)
        {
            cancel.ThrowIfCancellationRequested();
            if (!_noise.TryGetOverlap(AlphaTimeline.Sensor(pad), press.Start,
                    Math.Max(press.End, Math.BitIncrement(press.Start)), out var from, out var until)) continue;
            bool body = from > press.Start;
            double at = Math.Max(press.Start, from);
            _issues.Add(new(MuriKind.噪域, press.Note, press.Note, pad, at, scan || body ? until : null,
                simulate && !body ? at : null, body
                    ? Text("噪域中断长按", "Noise interrupts the hold", "ノイズ領域でホールドが中断")
                    : Text("噪域封锁按键或触区", "Noise blocks this button or sensor", "ノイズ領域でボタンまたはセンサーが無効")));
        }
        foreach (var v in scene.Notes)
        {
            cancel.ThrowIfCancellationRequested();
            var n = v.Note;
            if (!n.Mine || n.IsFakeHead || v.Flags.HasFlag(NoteFlags.Headless)) continue;
            int key = Notation.Key(n);
            string pad = key == 0 ? n.Token[0] == 'C' ? "C" : Notation.Zone(n) : (n.IsDKey ? "D" : "A") + key;
            int sensor = AlphaTimeline.Sensor(pad);
            double start = (double)n.TimeSeconds;
            double first = start - (key == 0 ? .15 : .05), last = start + (key == 0 ? 0 : .05);
            double end = n.HoldLength == null ? start : (double)n.EndSeconds;
            // The head has a closed timing window. A safely passed hold remains dangerous until release.
            var hits = new Dictionary<string, (SimaiNote Source, double? Static, double? Dynamic)>();
            void Check(SimaiNote source, double down, double up, bool simulated)
            {
                double at = Math.Max(down, simulated ? Frame(first) : first);
                if (down > Math.Max(simulated ? Frame(last) : last, end) + Epsilon || at >= up) return;
                if (_noise != null && _noise.TryGetActiveSpan(sensor, at, out _, out double resume))
                    at = simulated ? Frame(resume) : resume;
                if (at >= up) return;
                float delta = (float)(simulated ? at - Frame(start) : at - start);
                bool head = !MineJudgment.HeadCleared(delta, key == 0) && MineJudgment.HeadCanHit(delta, key == 0);
                if (!head && (at < start || at >= end)) return;
                hits.TryGetValue(source.Id, out var prior);
                hits[source.Id] = (source, simulated ? prior.Static : prior.Static ?? at, simulated ? prior.Dynamic ?? at : prior.Dynamic);
            }
            if (scan)
            {
                if (_keys.TryGetValue(pad, out var keys))
                    foreach (var k in keys) Check(k.Note, k.Start, Math.BitIncrement(k.End), false);
                foreach (var stroke in _strokes)
                    if (stroke.Route.Fan != 0 && stroke.Route.Start <= Math.Max(last, end) && stroke.Route.End >= first)
                        foreach (var visit in stroke.Visits)
                            if (visit.Pad == pad) Check(stroke.Note, stroke.At(visit.Enter), Math.BitIncrement(stroke.At(visit.Leave)), false);
            }
            if (simulate && _contacts.TryGetValue(pad, out var contacts))
                foreach (var contact in contacts)
                {
                    if (contact.Down > Math.Max(Frame(last), end)) break;
                    if (contact.Physical) Check(contact.Source, contact.Down, contact.Up, true);
                }
            foreach (var (source, candidate, actual) in hits.Values)
            {
                bool body = (actual ?? candidate) > last + Epsilon;
                _issues.Add(new(MuriKind.Mine, n, source, pad, body ? (actual ?? candidate)!.Value : start, candidate, actual,
                    body ? Text("长按期间触发 Mine", "Mine contact during a hold", "ホールド中に Mine に接触")
                         : Text("操作可能触发 Mine", "Possible Mine contact", "Mine に接触する可能性")));
            }
        }
    }

    private void Index(Scene scene)
    {
        var cache = new Dictionary<(int, string, int, SKPoint[]?), (Visit[] Visits, Visit[] Areas)>();
        foreach (var v in scene.Notes.OrderBy(v => v.Note.TimeSeconds))
        {
            cancel.ThrowIfCancellationRequested();
            var n = v.Note;
            if (n.IsFake) continue;
            if (!n.Mine && !n.IsFakeHead && !v.Flags.HasFlag(NoteFlags.Headless))
            {
                int key = Notation.Key(n);
                string pad = key != 0 ? (n.IsDKey ? "D" : "A") + key : n.Token[0] == 'C' ? "C" : Notation.Zone(n);
                if (!_keys.TryGetValue(pad, out var list)) _keys.Add(pad, list = []);
                list.Add(new(n, pad, (double)n.TimeSeconds, (double)(n.HoldLength == null ? n.TimeSeconds : n.EndSeconds), key == 0));
            }
            if (n.IsFakeSlide) continue;
            for (int i = 0; i < v.Routes.Count; ++i)
            {
                var route = v.Routes[i];
                if (route.Mine) continue;
                var key = (route.StartKey, scene.Alpha == null ? string.Concat(route.Parts.Select(p => p.Path)) : "",
                    route.Fan, scene.Alpha == null ? null : route.Points);
                if (!cache.TryGetValue(key, out var data)) cache[key] = data = Sample(route);
                bool last = i == v.Routes.Count - 1 || v.Routes[i + 1].First || route.Fan != 2;
                var motion = route.Points;
                var visits = data.Visits;
                // The three guide paths define judgement order. Only the two hands
                // produce contacts, both for static checks and during playback.
                if (scene.Alpha == null && route.Fan != 2 && IsStraightFan(route))
                {
                    if (route.Fan == 0) visits = [];
                    else (motion, visits) = WifiHand(v.Routes[i - route.Fan], route.Fan);
                }
                _strokes.Add(new(n, route, motion, visits, data.Areas, last));
            }
        }
    }

    // Keep repeated visits on loops separate.
    private static Visit[] SampleVisits(SKPoint[] pts, float handRadius)
    {
        var visits = new List<Visit>();
        foreach (var pad in Pads)
        {
            float radius = pad.Radius + handRadius;
            int start = -1, nearest = 0;
            float min = float.MaxValue;
            for (int i = 0; i <= pts.Length; i++)
            {
                float distance = i < pts.Length ? (pts[i] - pad.Center).Length : float.MaxValue;
                if (distance <= radius)
                {
                    if (start < 0) start = i;
                    if (distance < min) { min = distance; nearest = i; }
                }
                else if (start >= 0)
                {
                    double scale = 1d / (pts.Length - 1);
                    visits.Add(new(pad.Pad, start * scale, (i - 1) * scale, nearest * scale, min));
                    start = -1;
                    min = float.MaxValue;
                }
            }
        }
        return visits.ToArray();
    }

    // D/E are physical contacts, but the ordered judgement sequence uses A/B/C.
    // At a short diagonal A and B are alternatives.
    private static (Visit[], Visit[]) Sample(SlideRoute route)
    {
        var pts = route.Points;
        var visits = SampleVisits(pts, route.Fan == 2 ? SlideHandRadius : 100);
        var areas = new List<Visit>();
        bool diagonal = route.Parts.Count == 1 && route.Parts[0].Path.StartsWith('-') &&
            Math.Abs(route.Parts[0].Key - route.StartKey) is 3 or 5;
        foreach (var v in visits.Where(x => x.Pad[0] is 'A' or 'B' or 'C').OrderBy(x => x.Closest))
        {
            if (diagonal && v.Pad[0] == 'B' && (v.Pad[1] - '0' == route.StartKey ||
                v.Pad[1] - '0' == route.Parts[0].Key)) continue;
            if (v.Distance > 124 && v.Enter > 0 && v.Leave < 1) continue;
            if (areas.Count > 0 && Math.Abs(areas[^1].Closest - v.Closest) * pts.Length < 2)
            {
                if (v.Distance < areas[^1].Distance) areas[^1] = v;
            }
            else areas.Add(v);
        }
        return (visits, areas.ToArray());
    }

    private IEnumerable<Press> Range(string pad, double from, double to)
    {
        if (!_keys.TryGetValue(pad, out var keys)) yield break;
        int lo = 0, hi = keys.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (keys[mid].Start < from - Epsilon) lo = mid + 1;
            else hi = mid;
        }
        for (; lo < keys.Count && keys[lo].Start <= to + Epsilon; lo++) yield return keys[lo];
    }

    private void CheckPresses(bool scan, bool simulate)
    {
        foreach (var keys in _keys.Values)
        {
            for (int i = 0; i < keys.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var a = keys[i];
                for (int j = i + 1; j < keys.Count && keys[j].Start <= a.End + Overlap + Epsilon; j++)
                {
                    var b = keys[j];
                    var stillDown = Frame(b.Start) < Frame(a.End) + 3 * Tick - Epsilon;
                    if (!scan && !stillDown) continue;
                    _issues.Add(new(MuriKind.叠键, b.Note, a.Note, a.Pad, b.Start, scan ? a.End : null,
                        simulate && stillDown ? Frame(a.End) : null, $"{a.Note.Token} → {b.Note.Token}"));
                }
            }
        }
        var seen = new HashSet<(string, string, long)>();
        foreach (var s in _strokes)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var v in s.Visits.Where(x => x.Pad[0] == 'A'))
            {
                bool head = v.Enter == 0 && s.Route.First;
                double enter = s.At(v.Enter);
                double begin = Math.Max(s.Route.Start + Tick, enter - .05);
                double end = enter + (head ? Window : limits.TailWarningSeconds);
                foreach (var key in Range(v.Pad, begin, end))
                {
                    if (key.Touch || key.Note == s.Note || !seen.Add((s.Note.Id, key.Note.Id, (long)Math.Round(enter / Tick)))) continue;
                    double down = Frame(enter);
                    bool early = down >= key.Start - Available - Epsilon && down < key.Start - 3 * Tick - Epsilon;
                    bool hit = simulate && early;
                    double gap = Math.Abs(key.Start - enter);
                    if (!head && gap > limits.TailWarningSeconds + Epsilon) continue;
                    if (!scan && !hit) continue;
                    // Only suppress an unconfirmed start on the same EX button.
                    // Use early, not hit, so scanning separately keeps dynamic evidence.
                    if (limits.IgnoreSharedHeadEx && head && !early && s.Note.Branches.Count > 1 &&
                        Notation.Key(key.Note) == s.Route.StartKey && Notation.Flags(key.Note.Token).HasFlag(NoteFlags.Ex)) continue;
                    // A second slide leaving the same pad on this beat can take the
                    // next press. An isolated early start is still an outer-key risk.
                    bool technique = head && gap <= Available + Epsilon && _strokes.Any(next =>
                        next.Note != s.Note && next.Route.First && next.Route.StartKey == s.Route.StartKey &&
                        Math.Abs(next.Route.Start - key.Start) <= Tick && s.Route.End <= key.Start + Tick);
                    _issues.Add(new(head ? MuriKind.外键 : MuriKind.撞尾, key.Note, s.Note, v.Pad, key.Start,
                        scan ? enter : null, hit ? down : null, $"{s.Note.Token} → {key.Note.Token}")
                    {
                        Severe = !head && early && gap <= limits.TailSevereSeconds + Epsilon,
                        Informational = technique,
                        Hint = technique ? (FormattableString)$"同头星星交替起滑，间隔 {Math.Round(gap * 1000):0} ms" : null
                    });
                }
            }
        }
    }
}
