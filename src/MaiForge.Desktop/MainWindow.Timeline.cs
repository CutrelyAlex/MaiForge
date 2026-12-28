// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private const float Gutter = 127;
    private const float Ruler = 21;
    private readonly record struct Hit(SimaiNote Note, float X, float Y, bool Tail, int Segment = -1, int SharedStep = -1, double JoinTime = 0);
    private readonly List<Hit> _hits = [];
    private readonly record struct HoldBody(Hit Head, float End)
    {
        public bool Intersects(Rect rect) => Head.Y >= rect.Top && Head.Y <= rect.Bottom && Head.X <= rect.Right && End >= rect.Left;
    }
    private readonly List<HoldBody> _holdBodies = [];
    private bool Types => ByType.IsChecked == true;
    private readonly List<int> _rows = [];
    private readonly Dictionary<string, int> _assigned = [];
    private readonly Dictionary<string, (int Order, int Count)> _stack = [];
    // Each simultaneous touch family has one visible head. The source notes remain independent.
    private readonly Dictionary<string, SimaiNote[]> _touchGroups = [];
    private int Rows => _rows.Count;
    private static readonly string[] LaneNames = ["原曲", "1","2","3","4","5","6","7","8","Touch","TouchHold",
        "Tap", "Hold", "Slide", "Touch", "TouchHold"];

    private void ArrangeLanes()
    {
        _rows.Clear(); _assigned.Clear(); _stack.Clear(); _touchGroups.Clear();
        for (int lane = Types ? 11 : 1; lane <= (Types ? 15 : 10); lane++)
        {
            int first = _rows.Count + 1;
            _rows.Add(lane);
            var notes = Chart.Notes.Where(n => !PerformanceNote(n) && (Types ? TypeLane(n) : KeyLane(n)) == lane);
            if (lane == 13)
            {
                // A type lane has no key axis. Reserve a row per concurrent path so branches remain readable.
                var freeAt = new List<decimal>();
                foreach (var n in notes.OrderBy(n => n.TimeSeconds))
                {
                    int row = 0;
                    // Both endpoints are hit targets, including a tail exactly on the next head.
                    for (int i = 0; i < freeAt.Count && i < row + n.Branches.Count; i++)
                        if (freeAt[i] >= n.TimeSeconds) row = i + 1;
                    _assigned[n.Id] = first + row;
                    foreach (var branch in n.Branches)
                    {
                        if (row == freeAt.Count) freeAt.Add(0);
                        freeAt[row++] = branch.Segments[^1].EndSeconds;
                    }
                }
                while (_rows.Count < first + freeAt.Count - 1) _rows.Add(lane);
                continue;
            }
            var groups = notes.GroupBy(n => n.TimeSeconds);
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
        ArrangeAlphaLanes();
        UpdateLaneScroll();
    }
    private static readonly SKPath Speaker = SKPath.ParseSvgPathData("M-8 -3H-5L0 -7V7L-5 3H-8Z");
    private static readonly SKPath SoundOn = SKPath.ParseSvgPathData("M3 -3Q6 0 3 3 M5 -6Q11 0 5 6");
    private static readonly SKPath SoundOff = SKPath.ParseSvgPathData("M3 -3L9 3 M9 -3L3 3");
    private double _previousVolume = 78;
    private void ToggleMute() => Volume.Value = Volume.Value > 0 ? 0 : _previousVolume;
    private float AudioHeight => (float)Math.Clamp(Timeline.Bounds.Height * .15, 20, 51);
    private float Top => AudioBottom + VideoHeight;
    private const float DefaultLaneHeight = 18, MinLaneHeight = 12, MaxLaneHeight = 64;
    private float RowHeight { get; set; } = DefaultLaneHeight;
    private float X(double seconds) => Gutter + (float)((seconds - _origin) * _pps);
    private double Time(double x) => _origin + (x - Gutter) / _pps;
    // The ruler and audio track stay pinned. All lane geometry shares this scroll offset.
    private float Y(int row) => Top + RowHeight * (row - .5f) - (float)LaneScroll.Value;
    private int Row(double y) => y < Top ? 0 : (int)((y - Top + LaneScroll.Value) / RowHeight) + 1;

    private void UpdateLaneScroll()
    {
        double viewport = Math.Max(0, Timeline.Bounds.Height - Top);
        LaneScroll.Margin = new Thickness(0, Top, 0, 0);
        LaneScroll.SmallChange = RowHeight;
        LaneScroll.LargeChange = Math.Max(RowHeight, viewport - RowHeight);
        LaneScroll.ViewportSize = viewport;
        LaneScroll.Maximum = Math.Max(0, Rows * RowHeight - viewport);
        LaneScroll.Value = Math.Min(LaneScroll.Maximum, LaneScroll.Value);
        LaneScroll.IsVisible = viewport > 0 && LaneScroll.Maximum > .01;
    }

    private void SetLaneHeight(float height, double anchorY)
    {
        double offset = Math.Max(0, anchorY - Top);
        double row = (LaneScroll.Value + offset) / RowHeight;
        RowHeight = Math.Clamp(height, MinLaneHeight, MaxLaneHeight);
        UpdateLaneScroll();
        LaneScroll.Value = Math.Clamp(row * RowHeight - offset, 0, LaneScroll.Maximum);
        _hits.Clear();
        _holdBodies.Clear();
        Timeline.InvalidateVisual();
    }

    private void ResetLaneHeight()
    {
        LaneScroll.Value = 0;
        SetLaneHeight(DefaultLaneHeight, Top);
    }

    private static int KeyLane(SimaiNote n) => n.Decoration != null && Notation.Key(n) == 0 && Notation.IsSlide(n) ? 9 : n.Kind switch { SimaiNoteKind.Touch => 9, SimaiNoteKind.TouchHold => 10, _ => Notation.Key(n) };
    private static int TypeLane(SimaiNote n) => n.Kind switch
    {
        SimaiNoteKind.Tap => 11,
        SimaiNoteKind.Hold => 12,
        SimaiNoteKind.Slide or SimaiNoteKind.Wifi => 13,
        SimaiNoteKind.Touch => 14,
        _ => 15
    };
    private int Lane(SimaiNote n) => _assigned.GetValueOrDefault(n.Id, 1);
    private bool Occupies(SimaiNote n, int row) => Lane(n) == row ||
        Types && row > Lane(n) && row < Lane(n) + n.Branches.Count;
    private bool Locked(SimaiNote n) => PerformanceNote(n) ? _locked.Contains(PerformanceLane) : _locked.Contains(KeyLane(n)) || _locked.Contains(TypeLane(n));
    private bool Hidden(SimaiNote n) => PerformanceNote(n) ? _hidden.Contains(PerformanceLane) : _hidden.Contains(KeyLane(n)) || _hidden.Contains(TypeLane(n));
    private bool IsLockedToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException(Tr("音符写法不能为空。"));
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
        _holdBodies.Clear();
        c.Clear(new SKColor(0xff000000 | Palette.Rgb(Palette.Panel)));
        var rh = RowHeight;
        var active = Selection;

        uint waveColor = Palette.Rgb(Palette.Muted);
        float font = Math.Clamp(rh * .66f, 9, 12);
        if (!Chart.MajdataAlpha)
            d.Label(Fmt($"轨道  {Rows + (VideoHeight > 0 ? 2 : 1)}"), new(14, Ruler / 2), 11, Palette.Rgb(Palette.Muted), SKTextAlign.Left);
        c.Save();
        for (int row = 0; row <= Rows; row++)
        {
            if (row == 1) c.ClipRect(new SKRect(0, Top, width, height));
            int lane = row == 0 ? 0 : _rows[row - 1];
            float h = row == 0 ? AudioHeight : rh;
            float y = row == 0 ? Ruler + h / 2 : Y(row);
            if (row > 0 && y + h / 2 <= Top) continue;
            if (y - h / 2 >= height) break;
            bool focus = row != 0 && (active.Any(n => Occupies(n, row)) ||
                _alphaSelection is { } item && AlphaLane(item.Name) == lane ||
                _clipSelection is { } clip && ClipLane(clip) == lane);
            d.Box(0, y - h / 2, width, h, focus ? Palette.Rgb(Palette.Tint) : row % 2 == 0 ? Palette.Rgb(Palette.Input) : Palette.Rgb(Palette.Panel));
            d.Line(new(0, y - h / 2), new(width, y - h / 2), Palette.Rgb(Palette.Line), .8f);
            if (!Types && row is >= 1 and <= 8) d.Box(12, y - font * .6f, 21, font * 1.22f, focus ? Palette.Rgb(Palette.Tint) : Palette.Rgb(Palette.Raised), 3);
            string label = lane >= PerformanceLane ? AlphaLaneName(lane) : Tr(LaneNames[lane]);
            if (Types && row != 0 && _rows.LastIndexOf(lane) > _rows.IndexOf(lane)) label += " " + (row - _rows.IndexOf(lane));
            d.Label(label, new(row is >= 1 and <= 8 && !Types ? 19 : 12, y), font, focus ? Palette.Rgb(Palette.Accent) : Palette.Rgb(Palette.Text), SKTextAlign.Left);
            bool off = row == 0 ? !_waveform : _hidden.Contains(lane);
            uint tone = off ? 0xEB9362u : Palette.Rgb(Palette.Muted);
            c.DrawOval(88, y, 6, 3.7f, d.Color(tone, 1.1f));
            d.Ring(new(88, y), 1.7f, tone);
            if (off) d.Line(new(83, y - 5), new(93, y + 5), tone, 1.5f);
            if (row == 0)
            {
                c.Save(); c.Translate(111, y); c.Scale(.83f);
                uint speaker = Volume.Value > 0 ? Palette.Rgb(Palette.Secondary) : 0xFC9F78u;
                c.DrawPath(Speaker, d.Color(speaker));
                c.DrawPath(Volume.Value > 0 ? SoundOn : SoundOff, d.Color(speaker, 1.7f));
                c.Restore();
            }
            else
            {
                bool locked = _locked.Contains(lane);
                uint col = locked ? 0xFFBF79u : Palette.Rgb(Palette.Muted);
                c.DrawRect(108, y - 1, 8, 6, d.Color(col, locked ? 0 : 1));
                c.DrawArc(SKRect.Create(109, y - 6, 6, 9), 180, locked ? 180 : 130, false, d.Color(col, 1.3f));
            }
        }
        c.Restore();
        d.Line(new(Gutter, 0), new(Gutter, height), Palette.Rgb(Palette.Edge), 1);
        c.Save();
        c.ClipRect(new SKRect(Gutter, 0, width, height));
        if (_loopB > _loopA) d.Box(X(_loopA), 0, X(_loopB) - X(_loopA), height, 0x1328CF9D);
        DrawGrid(d, width, height);
        foreach (var change in _scene.TempoMarkers)
        {
            float x = X(change.Seconds);
            if (x > width) break;
            if (x >= Gutter) d.Line(new(x, Ruler), new(x, height), 0x9565ACFF, 1.2f);
        }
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
                d.Line(new(x, y - h), new(x, y + h), waveColor, .92f);
            }
        }
        else if (_track == null) d.Label(Tr("＋   单击导入音频"), new(Gutter + 15, Ruler + AudioHeight / 2), 12, Palette.Rgb(Palette.Muted), SKTextAlign.Left);
        c.Restore();
        DrawVideoLane(d, width);
        c.Save();
        c.ClipRect(new SKRect(Gutter, 0, width, height));
        c.Save();
        c.ClipRect(new SKRect(Gutter, Top, width, height));
        if (Chart.MajdataAlpha)
        {
            if (_alphaStream > 0)
            {
                float x = X((double)_streamStarts[_alphaStream]);
                if (x > Gutter) d.Box(Gutter, Top, Math.Min(width,x) - Gutter, height - Top, 0x20000000);
                if (x >= Gutter && x < width) d.Line(new(x,Top),new(x,height),Palette.Rgb(Palette.Accent),1.5f);
            }
            DrawAlphaLanes(d, width, height);
        }
        float radius = Math.Min(14, rh * .31f);
        foreach (var v in _scene.Candidates(Time(Gutter - 21), Time(width + 21)))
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
            if (n.Branches.Count == 0 || PerformanceNote(n) || Types)
            {
                float lastRow = Types && !PerformanceNote(n) ? y + Math.Max(0, n.Branches.Count - 1) * rh : y;
                if (lastRow + rh < Top || y - rh > height) continue;
            }
            // A key-mode slide can cross rows even when its head is offscreen.
            else if (Y(Math.Max(9, Lane(n))) + rh < Top) continue;
            uint col = Playfield.Tint(v);
            bool selected = _selected.Contains(n.Id);
            if (_touchGroups.TryGetValue(n.Id, out var touches))
            {
                if (touches[0] != n) continue;
                selected = touches.Any(t => _selected.Contains(t.Id));
            }
            if (n.Branches.Count > 0) DrawSlideTracks(d, v, x, y, r, width, selected);
            var headStyle = _scene.Alpha == null ? MaiForge.Simai.Alpha.AlphaStyle.Normal :
                TrackStyle(n, AlphaArguments.Target(n), v.Flags.HasFlag(NoteFlags.Break), (double)n.TimeSeconds);
            using var tint = new Playfield.AlphaLayer(d, default, headStyle, single:true);
            col = headStyle.Rgb ?? col;
            if (n.HoldLength != null)
            {
                if (n.Kind == SimaiNoteKind.TouchHold)
                    DrawTouchHoldBar(d, x, end, y, r, false, headStyle.Rgb);
                else Playfield.Hold(d, _art, v, new(x, y), new(end, y), 2.1f * r);
                if (y >= Top && y < height) _holdBodies.Add(new(new(n, x, y, false), end));
                _hits.Add(new(n, end, y, true));
            }
            var center = new SKPoint(x, y);
            if (selected) d.Ring(center, r + 4, 0xC0F6FF, 1.4f);
            if (n.HoldLength == null)
            {
                bool star = !n.Carrier && v.Routes.Count > 0 && !n.Token.Contains('@') || v.Flags.HasFlag(NoteFlags.Star);
                string kind = star ? v.DoubleStar ? "star_double" : "star" : "tap";
                if (v.Flags.HasFlag(NoteFlags.Headless)) d.Label("×", center, font, col);
                else if (Notation.Key(n) == 0 && !star)
                    Playfield.TouchIcon(d, _art, center, false, v.Each, r * .012f, gap: r * .43f);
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
                else if (v.Routes.Count > 0) d.Label(Notation.Zone(n), new(x + r + 5, y - r * .7f), font * .8f, Palette.Rgb(Palette.Secondary), SKTextAlign.Left);
            }
            if (n.Decoration != null) DrawAlphaBadge(d, n, x, end, y, r);
            _hits.Add(new(n, x, y, false));
        }

        foreach (var take in _take)
        {
            bool touch = char.IsAsciiLetter(take.Token[0]);
            int row = Types ? _rows.IndexOf(touch ? 14 : 11) + 1 : touch ? 9 : take.Token[0] - '0';
            d.Ring(new(X(At(take.Beat)), Y(row)), radius, 0xF97665, 3);
        }
        if (_gesture is { Mode: Drag.Place, OnField: false } tap && PlacementTool(false, tap.From.Y) is Tool.Tap or Tool.Touch)
            DrawTapPreview(d, tap, radius);
        if (_gesture is { Mode: Drag.Move, OnField: false, Hit: { Note: var note, Y: var rowY } } move &&
            note.Kind is SimaiNoteKind.Touch or SimaiNoteKind.TouchHold)
        {
            var beat = note.SlotBeat + (SnapAt(move.ToTime(move.To.X)) - SnapAt(move.ToTime(move.From.X)));
            if (beat.CompareTo(default) >= 0)
            {
                float x = X(At(beat));
                if (note.HoldLength is { } hold)
                    DrawTouchHoldBar(d, x, X(At(beat) + (double)hold.Seconds), rowY, radius, true);
                else Playfield.TouchIcon(d, _art, new(x, rowY), false, false, radius * .012f, .62f);
            }
        }
        DrawHoldDraft(d, radius);
        c.Restore();
        float firstVisible = Top;
        _hits.RemoveAll(h => h.Y < firstVisible || h.Y >= height);
        if (!PlaybackCursor.IsVisible)
        {
            float cursor = X(_seconds);
            d.Line(new(cursor, 0), new(cursor, height), Palette.Rgb(Palette.Accent), 1.4f);
            d.Box(cursor - 5, 0, 10, 12, Palette.Rgb(Palette.Accent), 2);
        }
        for (int i = 0; i < _marks.Count; i++)
        {
            float mx = _gesture is { Mode: Drag.Marker } moving && moving.MarkerIndex == i ? X(MovingMarkerTime(moving)) : X(_marks[i]);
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
                int row = Row(g.To.Y);
                if (row > 0 && row <= Rows && Y(row) >= Top &&
                    !(g.Mode == Drag.Place && PlacementTool(false, g.From.Y) is Tool.Tap or Tool.Touch or Tool.Hold or Tool.TouchHold) &&
                    !(g.Mode == Drag.Stretch && g.Hit?.Note.HoldLength != null) &&
                    !(g.Mode == Drag.Move && g.Hit?.Note.Kind is SimaiNoteKind.Touch or SimaiNoteKind.TouchHold))
                    d.Ring(new(x, Y(row)), radius + 2, Playfield.Ice, 2);
            }
        }
        DrawWarnings(d, width);
        DrawTempoMarkers(d, width);
        c.Restore();
    }

    private double? _rulerPointer;

    private TempoMarker? TempoMarkerAt(double x)
    {
        TempoMarker? marker = null;
        double closest = 8;
        foreach (var change in _scene.TempoMarkers)
        {
            double delta = X(change.Seconds) - x;
            if (delta > closest) break;
            if (Math.Abs(delta) > closest) continue;
            closest = Math.Abs(delta);
            marker = change;
        }
        return marker;
    }

    private void SetRulerPointer(double? x)
    {
        if (_rulerPointer == x) return;
        var previous = _rulerPointer;
        _rulerPointer = x;
        if (previous.HasValue && TempoMarkerAt(previous.Value) != null || x.HasValue && TempoMarkerAt(x.Value) != null)
            Timeline.InvalidateVisual();
    }

    private void DrawTempoMarkers(Ink d, float width)
    {
        if (_scene.TempoMarkers.Length == 0) return;
        var hover = _rulerPointer is double pointer && !TempoPopup.IsVisible && _gesture == null ? TempoMarkerAt(pointer) : null;
        using var triangle = new SKPath();
        foreach (var change in _scene.TempoMarkers)
        {
            float x = X(change.Seconds);
            if (x > width + 7) break;
            if (x < Gutter - 7) continue;
            // Keep the lower edge of the ruler visible even under the playback handle or a manual flag.
            triangle.Rewind();
            triangle.AddPoly([new(x - 7, Ruler - 9), new(x + 7, Ruler - 9), new(x, Ruler)], true);
            d.C.DrawPath(triangle, d.Color(hover == change ? 0xB8DCFFu : 0x65ACFFu));
            d.C.DrawPath(triangle, d.Color(0x183958, 1));
        }
        if (hover is not { } mark) return;
        float w = InterfaceLanguage.Current == "en-US" ? 270 : 225;
        float left = Math.Clamp(X(mark.Seconds) - w / 2, Gutter + 3, Math.Max(Gutter + 3, width - w - 3));
        d.Box(left, Ruler + 3, w, 43, 0x101115, 5);
        d.Box(left + 1, Ruler + 4, w - 2, 41, 0x1D3046, 4);
        d.Label(Fmt($"变速   {mark.Before:0.###}  →  {mark.After:0.###} BPM"), new(left + w / 2, Ruler + 16), 12, 0x8FC5FF);
        d.Label(Fmt($"{Clock(mark.Seconds)}  ·  左键定位  右键修改"), new(left + w / 2, Ruler + 33), 11, 0xDBEAFB);
    }

    private void DrawGrid(Ink d, float width, float height)
    {
        int unit = _meter.Denominator;
        int division = Division > 0 ? Division : unit;
        int resolution = division * unit / (int)System.Numerics.BigInteger.GreatestCommonDivisor(unit, division);
        int perPulse = resolution / unit, perBar = perPulse * _meter.Numerator, perCell = resolution / division;
        double startTime = StartTime;
        var tempo = Chart.Tempo;
        long first = (long)Math.Floor(tempo.BeatAtSeconds((decimal)Math.Max(_origin, startTime)) * resolution / 4);
        long limit = (long)Math.Ceiling(tempo.BeatAtSeconds((decimal)Time(width)) * resolution / 4);
        // For dense grids, skip sub-pulses until the next pulse, then recheck the local tempo.
        double pulseWidth = _pps * 240 / (double)tempo.TempoAtSeconds((decimal)_origin).Bpm / unit;
        float last = -200;
        for (long i = first; i <= limit && i < first + 50000; i++)
        {
            bool bar = i % perBar == 0, pulse = i % perPulse == 0;
            if (!pulse && pulseWidth * unit / division < 8)
            {
                i += perPulse - (i % perPulse + perPulse) % perPulse - 1;
                continue;
            }
            if (!pulse && i % perCell != 0) continue;
            var beat = new Beat(i * 4, resolution);
            double time = At(beat);
            if (time < startTime) continue;
            float x = X(time);
            if (x > width) break;
            if (pulse) pulseWidth = _pps * 240 / (double)tempo.BpmAt(beat) / unit;
            if (!bar && pulse && pulseWidth < 4) continue;
            d.Line(new(x, pulse ? 4 : Ruler), new(x, height), bar ? Palette.Rgb(Palette.Disabled) : pulse ? Palette.Rgb(Palette.Edge) : Palette.Rgb(Palette.Line), bar ? 1.2f : .8f);
            if (!pulse || i < 0 || x <= last + 21) continue;
            if (bar || pulseWidth * (_meter.Numerator - i / perPulse % _meter.Numerator) > 21)
            {
                long number = bar ? i / perBar + 1 : i / perPulse % _meter.Numerator + 1;
                d.Label(number.ToString(), new(x + 5, 10), bar ? 12 : 10, bar ? Palette.Rgb(Palette.Text) : Palette.Rgb(Palette.Muted), SKTextAlign.Left);
                last = x;
            }
        }
    }
}
