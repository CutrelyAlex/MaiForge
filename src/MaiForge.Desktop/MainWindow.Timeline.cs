// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private const float Gutter = 127;
    private const float Ruler = 21;
    private readonly record struct Hit(SimaiNote Note, float X, float Y, bool Tail, int Segment = -1);
    private readonly List<Hit> _hits = [];
    private bool Types => ByType.IsChecked == true;
    private readonly List<int> _rows = [];
    private readonly Dictionary<string, int> _assigned = [];
    private readonly Dictionary<string, (int Order, int Count)> _stack = [];
    // Each simultaneous touch family has one visible head. The source notes remain independent.
    private readonly Dictionary<string, SimaiNote[]> _touchGroups = [];
    private int Rows => _rows.Count;
    private static readonly string[] LaneNames = ["原曲", "1","2","3","4","5","6","7","8","Touch","TouchHold",
        "Tap", "Hold", "星星", "Touch", "TouchHold"];

    private void ArrangeLanes()
    {
        _rows.Clear(); _assigned.Clear(); _stack.Clear(); _touchGroups.Clear();
        for (int lane = Types ? 11 : 1; lane <= (Types ? 15 : 10); lane++)
        {
            int first = _rows.Count + 1;
            _rows.Add(lane);
            var groups = Chart.Notes.Where(n => (Types ? TypeLane(n) : KeyLane(n)) == lane).GroupBy(n => n.TimeSeconds);
            foreach (var group in groups)
            {
                int i = 0, total = group.Count();
                if (lane is 9 or 10 or 14 or 15)
                {
                    // Draw the longest hold so that shorter tails never obscure the common attack.
                    var touches = group.OrderByDescending(n => n.EndSeconds).ToArray();
                    foreach (var n in touches)
                    {
                        _assigned[n.Id] = first;
                        if (total > 1) _touchGroups[n.Id] = touches;
                    }
                    continue;
                }
                foreach (var n in group)
                {
                    if (Types && first + i > _rows.Count) _rows.Add(lane);
                    _assigned[n.Id] = first + (Types ? i : 0);
                    if (!Types && total > 1) _stack[n.Id] = (i, total);
                    i++;
                }
            }
        }
    }
    private static readonly SKPath Speaker = SKPath.ParseSvgPathData("M-8 -3H-5L0 -7V7L-5 3H-8Z");
    private static readonly SKPath SoundOn = SKPath.ParseSvgPathData("M3 -3Q6 0 3 3 M5 -6Q11 0 5 6");
    private static readonly SKPath SoundOff = SKPath.ParseSvgPathData("M3 -3L9 3 M9 -3L3 3");
    private double _previousVolume = 78;
    private void ToggleMute() => Volume.Value = Volume.Value > 0 ? 0 : _previousVolume;
    private float AudioHeight => (float)Math.Clamp(Timeline.Bounds.Height * .15, 20, 51);
    private float Top => AudioHeight + Ruler;
    private float RowHeight => Math.Max(1, ((float)Timeline.Bounds.Height - Top) / Math.Max(1, Rows));
    private float X(double seconds) => Gutter + (float)((seconds - _origin) * _pps);
    private double Time(double x) => _origin + (x - Gutter) / _pps;
    private float Y(int row) => Top + RowHeight * (row - .5f);
    private int Row(double y) => y < Top ? 0 : Math.Clamp((int)((y - Top) / RowHeight) + 1, 1, Rows);

    private static int KeyLane(SimaiNote n) => n.Kind switch { SimaiNoteKind.Touch => 9, SimaiNoteKind.TouchHold => 10, _ => Notation.Key(n) };
    private static int TypeLane(SimaiNote n) => n.Kind switch
    {
        SimaiNoteKind.Tap => 11,
        SimaiNoteKind.Hold => 12,
        SimaiNoteKind.Slide or SimaiNoteKind.Wifi => 13,
        SimaiNoteKind.Touch => 14,
        _ => 15
    };
    private int Lane(SimaiNote n) => _assigned.GetValueOrDefault(n.Id, 1);
    private bool Locked(SimaiNote n) => _locked.Contains(KeyLane(n)) || _locked.Contains(TypeLane(n));
    private bool Hidden(SimaiNote n) => _hidden.Contains(KeyLane(n)) || _hidden.Contains(TypeLane(n));
    private bool IsLockedToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("音符写法不能为空。");
        bool touch = char.IsAsciiLetter(token[0]), hold = token.Contains('h');
        int k = touch ? hold ? 10 : 9 : token[0] - '0';
        int t = touch ? k + 5 : hold ? 12 : Notation.PathParts().IsMatch(token) ? 13 : 11;
        return _locked.Contains(k) || _locked.Contains(t);
    }
    private void ZoomTimeline(double factor, double? x = null)
    {
        double anchor = x ?? Math.Clamp(X(_seconds), Gutter, Math.Max(Gutter, Timeline.Bounds.Width));
        double time = Time(anchor);
        _pps = Math.Clamp(_pps * factor, 20, 2000);
        _origin = time - (anchor - Gutter) / _pps;
        Redraw();
    }

    private void DrawTimeline(Ink d, float width, float height)
    {
        var c = d.C;
        _hits.Clear();
        c.Clear(new SKColor(0xFF191B20));
        var rh = RowHeight;
        var active = Selection;

        float font = Math.Clamp(rh * .66f, 9, 12);
        d.Label($"轨道  {Rows + 1}", new(14, Ruler / 2), 11, 0x9DA5B6, SKTextAlign.Left);
        for (int row = 0; row <= Rows; row++)
        {
            int lane = row == 0 ? 0 : _rows[row - 1];
            float h = row == 0 ? AudioHeight : rh;
            float y = row == 0 ? Ruler + h / 2 : Y(row);
            bool focus = row != 0 && active.Any(n => Lane(n) == row);
            d.Box(0, y - h / 2, width, h, focus ? 0x20333Bu : row % 2 == 0 ? 0x1D1F25u : 0x191B20u);
            d.Line(new(0, y - h / 2), new(width, y - h / 2), 0x33353E, .8f);
            if (!Types && row is >= 1 and <= 8) d.Box(12, y - font * .6f, 21, font * 1.22f, focus ? 0x355866u : 0x30343E, 3);
            string label = LaneNames[lane];
            if (Types && row != 0 && _rows.LastIndexOf(lane) > _rows.IndexOf(lane)) label += " " + (row - _rows.IndexOf(lane));
            d.Label(label, new(row is >= 1 and <= 8 && !Types ? 19 : 12, y), font, focus ? 0x8FE7F6u : 0xD0D4DF, SKTextAlign.Left);
            bool off = row == 0 ? !_waveform : _hidden.Contains(lane);
            uint tone = off ? 0xEB9362u : 0x9199AB;
            c.DrawOval(88, y, 6, 3.7f, d.Color(tone, 1.1f));
            d.Ring(new(88, y), 1.7f, tone);
            if (off) d.Line(new(83, y - 5), new(93, y + 5), tone, 1.5f);
            if (row == 0)
            {
                c.Save(); c.Translate(111, y); c.Scale(.83f);
                uint speaker = Volume.Value > 0 ? 0xC0CDDFu : 0xFC9F78u;
                c.DrawPath(Speaker, d.Color(speaker));
                c.DrawPath(Volume.Value > 0 ? SoundOn : SoundOff, d.Color(speaker, 1.7f));
                c.Restore();
            }
            else
            {
                bool locked = _locked.Contains(lane);
                uint col = locked ? 0xFFBF79u : 0x959EAE;
                c.DrawRect(108, y - 1, 8, 6, d.Color(col, locked ? 0 : 1));
                c.DrawArc(SKRect.Create(109, y - 6, 6, 9), 180, locked ? 180 : 130, false, d.Color(col, 1.3f));
            }
        }
        d.Line(new(Gutter, 0), new(Gutter, height), 0x484C59, 1);
        c.Save();
        c.ClipRect(new SKRect(Gutter, 0, width, height));
        if (_loopB > _loopA) d.Box(X(_loopA), 0, X(_loopB) - X(_loopA), height, 0x1328CF9D);
        DrawGrid(d, width, height);
        if (_track is { } audio && _waveform)
        {
            float y = Ruler + AudioHeight / 2;
            var peaks = audio.Peaks;
            double shift = _gesture is { Mode: Drag.Audio } movingAudio ? movingAudio.AudioShift : 0;
            for (int x = (int)Gutter; x < width; ++x)
            {
                int i = (int)Math.Floor((Time(x) - shift) * 200);
                if (i < 0 || i >= peaks.Length) continue;
                float value = peaks[i];
                for (int j = i + 1; j < Math.Min(peaks.Length, (int)((Time(x + 1) - shift) * 200)); ++j) value = Math.Max(value, peaks[j]);
                float h = Math.Max(.45f, MathF.Sqrt(value) * AudioHeight * .47f);
                d.Line(new(x, y - h), new(x, y + h), 0x88A3C3, .92f);
            }
        }
        else if (_track == null) d.Label("＋   单击导入音频", new(Gutter + 15, Ruler + AudioHeight / 2), 12, 0x98A5BD, SKTextAlign.Left);
        float radius = Math.Min(8, rh * .31f);
        foreach (var v in _scene.Notes)
        {
            var n = v.Note;
            float x = X((double)n.TimeSeconds), end = X((double)n.EndSeconds);
            if (end < Gutter - 20 || x > width + 20 || Hidden(n)) continue;
            float y = Y(Lane(n));
            float r = radius;
            if (_stack.TryGetValue(n.Id, out var slot))
            {
                y += ((slot.Order + .5f) / slot.Count - .5f) * rh;
                r = Math.Min(r, rh * .4f / slot.Count);
            }
            uint col = Playfield.Tint(v);
            bool selected = _selected.Contains(n.Id);
            if (_touchGroups.TryGetValue(n.Id, out var touches))
            {
                if (touches[0] != n) continue;
                selected = touches.Any(t => _selected.Contains(t.Id));
            }
            if (n.HoldLength != null)
            {
                Playfield.Hold(d, _art, v, new(x, y), new(end, y), 2.1f * r);
                Tail(end, y, col);
            }
            int segmentIndex = 0, routeIndex = 0;
            foreach (var branch in n.Branches)
            {
                float sx = X((double)branch.Segments[0].StartSeconds), sy = y;
                string variant = Playfield.PathVariant(v, v.Routes[routeIndex]);
                uint path = variant == "_break" ? Playfield.Coral : variant == "_each" ? 0xFFDD55u : Playfield.Ice;
                if (n.Branches.Count == 1 && !_stack.ContainsKey(n.Id))
                    for (float t = Math.Max(x, Gutter); t < Math.Min(width, sx); t += 5)
                        d.Ring(new(t, y), 1, path);
                foreach (var segment in branch.Segments)
                {
                    routeIndex += segment.Path.Contains('w') ? 3 : 1;
                    float ex = X((double)segment.EndSeconds);
                    int key = segment.Path[^1] - '0';
                    float ey = Types ? y : Y(key);
                    d.Line(new(sx, sy), new(ex, ey), 0x104557, r * 1.7f);
                    float length = Math.Max(.1f, MathF.Sqrt(MathF.Pow(ex - sx, 2) + MathF.Pow(ey - sy, 2)));
                    float dx = (ex - sx) / length, dy = (ey - sy) / length;
                    for (float t = Math.Max(4, Gutter - sx - 5); t < Math.Min(length, width - sx + height); t += 11)
                    {
                        float px = sx + t * dx, py = sy + t * dy;
                        if (!Playfield.Sprite(d, _art, "slide" + variant, new(px, py), r * .02f,
                            (float)(Math.Atan2(dy, dx) * 180 / Math.PI) + 180))
                        {
                            d.Line(new(px - dx * 3 + dy * 3, py - dy * 3 - dx * 3), new(px, py), path, 2.4f);
                            d.Line(new(px - dx * 3 - dy * 3, py - dy * 3 + dx * 3), new(px, py), path, 2.4f);
                        }
                    }
                    Tail(ex, ey, path, segmentIndex++);
                    if (Types) d.Label(key.ToString(), new(ex + r + 4, ey), font, 0xB4E6F9, SKTextAlign.Left);
                    (sx, sy) = (ex, ey);
                }
            }
            var center = new SKPoint(x, y);
            if (selected) d.Ring(center, r + 4, 0xC0F6FF, 1.4f);
            if (n.HoldLength == null || Notation.Key(n) == 0)
            {
                bool star = v.Routes.Count > 0 && !n.Token.Contains('@') || v.Flags.HasFlag(NoteFlags.Star);
                string kind = star ? n.Branches.Count > 1 ? "star_double" : "star" : "tap";
                if (v.Flags.HasFlag(NoteFlags.Headless)) d.Label("×", center, font, col);
                else if (Notation.Key(n) == 0)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        string touch = n.HoldLength == null ? v.Each ? "touch_each" : "touch" : "touchhold_" + j;
                        if (!Playfield.Sprite(d, _art, touch, center + FieldGeometry.Polar(j * 90 - 90, r * .7), r * .012f, 180 + 90 * j))
                            d.Line(center + FieldGeometry.Polar(45 + j * 90, r), center + FieldGeometry.Polar(45 + j * 90, r * .5), col, 2.9f);
                    }
                }
                else
                {
                    if (!Playfield.Sprite(d, _art, kind + Playfield.Variant(v), center, r / 44))
                    {
                        if (star) Playfield.Star(d, center, r * 1.14f, col);
                        else d.Ring(center, r, col, 2);
                    }
                    if (v.Flags.HasFlag(NoteFlags.Ex) && !Playfield.Sprite(d, _art, kind + "_ex", center, r / 44, tint: Playfield.ExTint(v)))
                        d.Ring(center, r + 2, 0xFFE3A1, 1.6f);
                }
            }
            if (Types && Notation.Key(n) != 0 && n.HoldLength == null && !v.Flags.HasFlag(NoteFlags.Headless))
            {
                if (v.Routes.Count == 0 && r >= 6) d.Label(Notation.Zone(n), center, Math.Min(10, r), 0xF2FAFF);
                else if (v.Routes.Count > 0) d.Label(Notation.Zone(n), new(x + r + 5, y - r * .7f), font * .8f, 0xBAD7E9, SKTextAlign.Left);
            }
            _hits.Add(new(n, x, y, false));
            void Tail(float tx, float ty, uint color, int segment = -1)
            {
                if (n.HoldLength == null) d.Box(tx - 2, ty - r * .75f, 4, r * 1.5f, color);
                _hits.Add(new(n, tx, ty, true, segment));
            }
        }

        foreach (var take in _take)
        {
            bool touch = char.IsAsciiLetter(take.Token[0]);
            int row = Types ? _rows.IndexOf(touch ? 14 : 11) + 1 : touch ? 9 : take.Token[0] - '0';
            d.Ring(new(X(At(take.Beat)), Y(row)), radius, 0xF97665, 3);
        }
        float cursor = X(_seconds);
        d.Line(new(cursor, 0), new(cursor, height), Playfield.Mint, 1.4f);
        d.Box(cursor - 5, 0, 10, 12, Playfield.Mint, 2);
        for (int i = 0; i < _marks.Count; i++)
        {
            float mx = _gesture is { Mode: Drag.Marker } moving && moving.MarkerIndex == i ? (float)moving.To.X : X(_marks[i]);
            d.Line(new(mx, Ruler), new(mx, height), 0x889D84DE, 1);
            using var flag = new SKPath();
            flag.AddPoly([new(mx - 6, 2), new(mx + 6, 2), new(mx + 6, 12), new(mx, 18), new(mx - 6, 12)], true);
            c.DrawPath(flag, d.Color(0xCBABFF));
            c.DrawPath(flag, d.Color(0x402E62, 1));
        }
        if (_loopB > _loopA)
        {
            d.Line(new(X(_loopA), Ruler - 1), new(X(_loopB), Ruler - 1), Playfield.Mint, 2);
            foreach (var (time, name) in new[] { (_loopA, "A"), (_loopB, "B") })
            {
                float tx = X(time);
                d.Box(tx - 7, Ruler, 14, 15, 0x23524A, 2);
                d.Label(name, new(tx, Ruler + 7), 10, Playfield.Mint);
            }
        }
        if (_gesture is { OnField: false } g)
        {
            if (g.Mode == Drag.Audio)
            {
                float x = Math.Clamp((float)g.To.X, Gutter + 53, width - 53);
                d.Box(x - 50, Ruler + 2, 100, AudioHeight - 4, 0x153A38, 4);
                d.Label($"{g.AudioShift * 1000:+0;-0;0} ms", new(x, Ruler + AudioHeight / 2), 13, Playfield.Mint);
            }
            else if (g.Mode == Drag.Box)
            {
                var rect = new Rect(g.From, g.To).Normalize();
                c.DrawRect(SKRect.Create((float)rect.X, (float)rect.Y, (float)rect.Width, (float)rect.Height), d.Color(0x356FE1CA));
            }
            else if (g.Mode is Drag.Move or Drag.Stretch or Drag.Place)
            {
                float x = X(At(SnapAt(Time(g.To.X))));
                d.Line(new(x, 0), new(x, height), 0xBDEEFF, 1);
                d.Ring(new(x, Y(Math.Max(1, Row(g.To.Y)))), radius + 2, Playfield.Ice, 2);
            }
        }
        c.Restore();
    }

    private void DrawGrid(Ink d, float width, float height)
    {
        int resolution = Division / (int)System.Numerics.BigInteger.GreatestCommonDivisor(4, Division);
        int first = (int)Math.Max(0, Math.Floor(Chart.Tempo.BeatAtSeconds((decimal)_origin) * resolution));
        float last = -200;
        for (int i = first; i < first + 12000; i++)
        {
            var beat = new Beat(i, resolution);
            float x = X(At(beat));
            if (x > width) break;
            bool bar = i % (4 * resolution) == 0, quarter = i % resolution == 0;
            if (!quarter && (i * (long)Division % (4 * resolution) != 0 || _pps * 240 / (double)Chart.Tempo.BpmAt(beat) / Division < 8)) continue;
            d.Line(new(x, quarter ? 4 : Ruler), new(x, height), bar ? 0x515661u : quarter ? 0x393D48u : 0x282B32u, bar ? 1.2f : .8f);
            if (quarter && x > last + 21)
            {
                d.Label((bar ? i / resolution / 4 + 1 : i / resolution % 4 + 1).ToString(), new(x + 5, 10), bar ? 12 : 10,
                    bar ? 0xD3DBEAu : 0x8A95ABu, SKTextAlign.Left);
                last = x;
            }
        }
    }
}
