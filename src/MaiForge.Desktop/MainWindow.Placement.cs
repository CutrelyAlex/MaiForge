// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Input;
using Avalonia.Threading;
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Core.Messages;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private Tool PlacementTool(bool field, double y) => field || Types ? _tool : Row(y) switch
    {
        9 => Tool.Touch,
        10 => Tool.TouchHold,
        _ => _tool
    };

    private static bool SameKind(Tool tool, SimaiNote n) => tool switch
    {
        Tool.Tap => n.Kind == SimaiNoteKind.Tap,
        Tool.Hold => n.Kind == SimaiNoteKind.Hold,
        Tool.Touch => n.Kind == SimaiNoteKind.Touch,
        Tool.TouchHold => n.Kind == SimaiNoteKind.TouchHold,
        Tool.Slide or Tool.Wifi => Notation.IsSlide(n),
        _ => false
    };

    // The hover and the following press must agree on whether the user is editing an existing note.
    private Drag PlacementDrag(Tool tool, bool field, Hit? hit, KeyModifiers mods)
    {
        if (_star != null || _chain != null || hit is not { } target) return Drag.Place;
        bool selected = _selected.Contains(target.Note.Id);
        if (SameKind(tool, target.Note))
            return target.Tail && (!field || selected || !mods.HasFlag(Primary)) ? Drag.Stretch : Drag.Place;
        if (!selected || tool == Tool.Touch && mods.HasFlag(KeyModifiers.Shift)) return Drag.Place;
        return target.Tail ? Drag.Stretch : Drag.Move;
    }

    // This also runs during pointer motion. Keep hit testing allocation-free and prefer
    // selected endpoints on a tie, then consider the bodies of long notes.
    private Hit? PickTimeline(Point point)
    {
        Hit? nearest = null;
        double best = double.PositiveInfinity;
        double dx = Math.Clamp(RowHeight * .35, 10, 16), dy = RowHeight * .5;
        void Consider(Hit hit, double distance)
        {
            if (distance > best || distance == best && nearest is { } prior &&
                (_selected.Contains(prior.Note.Id) || !_selected.Contains(hit.Note.Id))) return;
            best = distance;
            nearest = hit;
        }
        foreach (var hit in _hits)
        {
            double x = Math.Abs(hit.X - point.X), y = Math.Abs(hit.Y - point.Y);
            if (x < dx && y < dy) Consider(hit, x + y);
        }
        if (nearest != null) return nearest;
        foreach (var body in _holdBodies)
            if (body.Head.X <= point.X && point.X <= body.End && Math.Abs(body.Head.Y - point.Y) < dy)
                Consider(body.Head, Math.Abs(body.Head.Y - point.Y));
        return nearest;
    }

    private Hit? PickTouch(Point point)
    {
        var at = Local(point);
        string zone = ZoneAt(at);
        Hit? hit = null;
        double best = double.PositiveInfinity;
        foreach (var v in _scene.Candidates(_seconds - .05, _seconds + _display.TouchApproach))
        {
            var n = v.Note;
            if (n.Kind is not (SimaiNoteKind.Touch or SimaiNoteKind.TouchHold) || Hidden(n) ||
                Notation.Zone(n) != zone || (double)n.EndSeconds < _seconds - .05) continue;
            double distance = Math.Abs((double)n.TimeSeconds - _seconds);
            if (distance >= best || (double)n.TimeSeconds - _seconds >= _display.TouchApproach) continue;
            hit = new(n, at.X, at.Y, false);
            best = distance;
        }
        return hit;
    }

    private void TrackGesture(Gesture g, Point to, bool paint)
    {
        var from = g.To;
        g.To = to;
        if (g.Mode is not (Drag.Place or Drag.Noise)) return;
        paint |= g.Mode == Drag.Noise && g.Paint;
        g.Paint = paint;
        if (!g.OnField || _tool != Tool.Touch && g.Mode != Drag.Noise) return;
        if (!paint) { g.TouchZones.Clear(); return; }
        StopPressDelay();
        // Sample between pointer events so fast strokes still cross the inner sensors.
        var a = Local(from);
        var b = Local(to);
        int steps = Math.Clamp((int)Math.Ceiling((b - a).Length / 16), 1, 128);
        for (int i = 0; i <= steps; i++)
        {
            var p = new SKPoint(a.X + (b.X - a.X) * i / steps, a.Y + (b.Y - a.Y) * i / steps);
            if (p.Length > 578) continue;
            string zone = ZoneAt(p);
            if (!g.TouchZones.Contains(zone)) g.TouchZones.Add(zone);
        }
    }

    private IReadOnlyList<string> TouchTargets(Gesture g) =>
        g.Paint ? g.TouchZones : [ZoneAt(Local(g.To))];

    private void PlaceFieldTouches(Gesture g, Beat start)
    {
        var targets = TouchTargets(g);
        if (!g.Paint)
        {
            Place(Tool.Touch, start, _key, targets[0], g.Flags, _endKey);
            return;
        }
        var occupied = Chart.Notes.Where(n => n.Stream == WriteLayer && n.Kind == SimaiNoteKind.Touch && n.SlotBeat == start && n.Stagger == 0)
            .Select(Notation.Zone).ToHashSet();
        var run = targets.Where(z => !occupied.Contains(z))
            .Select(z => new Placement(start, Notation.SetFlags(z, g.Flags), Stream: WriteLayer)).ToArray();
        if (run.Length == 0) return;
        _zone = targets[^1];
        Change([], run, Fmt($"连续放置 {run.Length} 个音符"));
        Seek(At(_advance ? start + Step : start));
    }

    private IDisposable? _pressDelay;
    private void StopPressDelay()
    {
        _pressDelay?.Dispose();
        _pressDelay = null;
    }

    private void ArmPressDelay(Gesture g)
    {
        if (g is not { Mode: Drag.Place, Right: false, Hit: { Tail: false } hit } ||
            g.Paint && PlacementTool(g.OnField, g.From.Y) is Tool.Touch or Tool.Tap ||
            _star != null || _chain != null || !SameKind(PlacementTool(g.OnField, g.From.Y), hit.Note)) return;
        StopPressDelay();
        Info(Fmt($"短按叠放   ·   保持 {_settings.MoveDelay:0.###} 秒后可移动"));
        _pressDelay = DispatcherTimer.RunOnce(() =>
        {
            _pressDelay = null;
            if (!ReferenceEquals(_gesture, g) || g.Revision != _editor.Revision || _busy) return;
            _gesture = g with { Mode = Drag.Move };
            SelectNotes([hit.Note]);
            Info(Tr("已选中音符   ·   拖动移动，松手确认   ·   Esc 取消"));
        }, TimeSpan.FromSeconds((double)_settings.MoveDelay));
    }

    private int TargetRow(int lane) => Types ? _rows.IndexOf(lane) + 1 : lane;

    private (int End, decimal? Length) TimelineSlide(Tool tool, int first, Beat start, Gesture? gesture)
    {
        if (gesture is not { Dragged: true } g)
            return (tool == Tool.Wifi ? Notation.Wrap(first + 4) : _endKey, null);
        int row = Row(g.To.Y);
        var finish = SnapAt(g.ToTime(g.To.X));
        var length = ((decimal)At(finish) - (decimal)At(start)) * Chart.Tempo.BpmAt(start) / 60 - _wait.ToDecimal();
        return (!Types && row is >= 1 and <= 8 ? row : _endKey, length > 0 ? Math.Round(length, 6) : null);
    }

    // Preview and commit use the very same snapped beats, including reverse strokes and BPM changes.
    private IEnumerable<(Beat Beat, int Key)> TapTargets(Gesture g)
    {
        var start = SnapAt(g.ToTime(g.From.X));
        var finish = SnapAt(g.ToTime(g.To.X));
        int from = Row(g.From.Y), to = Row(g.To.Y);
        int first = !Types && from is >= 1 and <= 8 ? from : _key;
        int last = !Types && to is >= 1 and <= 8 ? to : first;
        if (!g.Paint || start == finish)
        {
            yield return (finish, last);
            yield break;
        }
        decimal distance = Math.Round(Math.Abs((finish - start).ToDecimal()) / Step.ToDecimal());
        if (distance is < 1 or > 4096) yield break;
        int count = (int)distance;
        var at = start;
        for (int i = 0; i <= count; i++)
        {
            yield return (at, (int)Math.Round(first + (last - first) * (double)i / count));
            at = finish.CompareTo(start) > 0 ? at + Step : at - Step;
        }
    }

    private void DrawTapPreview(Ink ink, Gesture gesture, float radius)
    {
        var tool = PlacementTool(false, gesture.From.Y);
        foreach (var (beat, key) in TapTargets(gesture))
        {
            var row = tool == Tool.Touch ? Types ? TargetRow(14) : 9 : Types ? TargetRow(11) : key;
            DrawPlacementHead(ink, tool, new(X(At(beat)), Y(row)), radius, gesture.Flags, .62f);
        }
    }

    private void DrawPlacementHead(Ink ink, Tool tool, SKPoint center, float radius, NoteFlags flags, float opacity)
    {
        if (tool == Tool.Touch)
        {
            Playfield.TouchIcon(ink, _art, center, false, false, radius * .012f, opacity, gap: radius * .43f);
            return;
        }
        bool slide = tool is Tool.Slide or Tool.Wifi;
        string kind = slide ? "star" : "tap";
        var variant = flags.HasFlag(NoteFlags.Break) ? "_break" : "";
        if (!Playfield.Sprite(ink, _art, kind + variant, center, radius / 44, opacity: opacity))
        {
            if (slide) Playfield.Star(ink, center, radius * 1.14f, Playfield.Ice);
            else ink.Ring(center, radius, 0x995FEACF, 2);
        }
        if (flags.HasFlag(NoteFlags.Ex))
            Playfield.Sprite(ink, _art, kind + "_ex", center, radius / 44, opacity: opacity,
                tint: Playfield.ExTint(flags, slide: slide));
    }
}
