// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed record HoldDraft(Tool Tool, Beat Start, int Key, string Zone, NoteFlags Flags,
        double? FieldX, Beat End)
    {
        public bool Valid => End.CompareTo(Start) > 0 || Tool == Tool.TouchHold && End == Start;
    }

    private HoldDraft? _hold;
    // A short TouchHold must not set the shared Slide travel time to zero.
    private bool _instantTouchHold;
    private Beat TouchHoldLength => _instantTouchHold ? default : _length;

    private HoldDraft? CurrentHold()
    {
        if (_gesture is not { Mode: Drag.Place } pending) return _hold;
        var tool = PlacementTool(pending.OnField, pending.From.Y);
        return tool is Tool.Hold or Tool.TouchHold ? BeginHold(pending, tool) : null;
    }

    private HoldDraft BeginHold(Gesture g, Tool tool)
    {
        int row = Row(g.To.Y);
        int key = g.OnField ? KeyAt(Local(g.To)) : !Types && row is >= 1 and <= 8 ? row : _key;
        var start = g.OnField ? CursorBeat : SnapAt(g.ToTime(g.To.X));
        var zone = g.OnField ? ZoneAt(Local(g.To)) : _zone;
        if (double.Hypot(g.To.X - g.From.X, g.To.Y - g.From.Y) <= 4 && g.Hit is { Tail: false } hit && SameKind(tool, hit.Note) &&
            (g.OnField || Math.Abs(hit.X - g.From.X) < 9))
        {
            if (tool == Tool.TouchHold) zone = Notation.Zone(hit.Note);
            else key = Notation.Key(hit.Note);
            start = hit.Note.SlotBeat;
        }
        return new(tool, start, key, zone, g.Flags, g.OnField ? g.To.X : null, start + InitialHoldLength(tool));
    }

    private Beat InitialHoldLength(Tool tool) =>
        tool == Tool.TouchHold ? TouchHoldLength : _length != default ? _length : Step;

    private HoldDraft HoldAt(HoldDraft draft, bool field, Point point)
    {
        if (!field) return draft with { End = SnapAt(Time(point.X)) };
        if (draft.FieldX is not double x || Math.Abs(point.X - x) < 4) return draft;
        return draft with { End = SnapAt(At(draft.Start) + (point.X - x) / _pps) };
    }

    private decimal HoldBeats(HoldDraft draft) => Math.Round(
        (Chart.Tempo.SecondsAt(draft.End) - Chart.Tempo.SecondsAt(draft.Start)) * WriteBpm(draft.Start) / 60, 6);

    private void PreviewHold(HoldDraft draft)
    {
        _hold = draft;
        var length = HoldBeats(draft);
        Info(draft.Valid ? Fmt($"长条  {length:0.###} 拍   ·   再次单击确定尾端   ·   右键或 Esc 取消")
            : Tr("请将尾端移至起点之后   ·   右键或 Esc 取消"), !draft.Valid);
        Redraw();
    }

    private void CommitHold(HoldDraft draft)
    {
        decimal length = HoldBeats(draft);
        if (!draft.Valid) { PreviewHold(draft); return; }
        Place(draft.Tool, draft.Start, draft.Key, draft.Zone, draft.Flags, _endKey, length);
        _hold = null;
        Redraw();
    }

    private void DrawHoldDraft(Ink ink, float radius)
    {
        var draft = CurrentHold();
        float x, end, y;
        bool touch;
        NoteFlags flags;
        if (draft != null)
        {
            touch = draft.Tool == Tool.TouchHold;
            int row = Types ? TargetRow(touch ? 15 : 12) : touch ? 10 : draft.Key;
            x = X(At(draft.Start)); end = X(At(draft.End)); y = Y(row);
            flags = draft.Flags;
        }
        else if (_gesture is { OnField: false, Mode: Drag.Stretch, Hit: { Note: { HoldLength: not null } n } hit } stretch)
        {
            touch = n.Kind == SimaiNoteKind.TouchHold;
            x = X((double)n.TimeSeconds); end = X(At(SnapAt(stretch.ToTime(stretch.To.X)))); y = hit.Y;
            flags = Notation.Flags(n.Token);
        }
        else return;
        if (end < x || end == x && !touch)
        {
            ink.Ring(new(x, y), radius + 1, 0xDDFF6C69, 2);
            ink.Line(new(end, y - radius), new(end, y + radius), 0xDDFF6C69, 2.5f);
            return;
        }
        if (touch) DrawTouchHoldBar(ink, x, end, y, radius, true);
        else Playfield.DrawHold(ink, _art, flags, false, 0, new(x, y), new(end, y), 2.1f * radius, 1, false, .62f);
    }

    private void DrawTouchHoldBar(Ink ink, float x, float end, float y, float radius, bool preview, uint? tint = null)
    {
        float stripe = Math.Clamp(MathF.Round(radius * .3f), 1, 4);
        float start = x + radius * .44f;
        if (end > start)
        {
            uint alpha = preview ? 0xA0000000u : 0xFF000000u;
            ReadOnlySpan<uint> colors = [0xF0490A, 0xFFF30A, 0x1CAA6A, 0x0F92F5];
            float top = MathF.Round(y - stripe * 2);
            for (int i = 0; i < colors.Length; i++)
                ink.Box(start, top + stripe * i, end - start, stripe, alpha | (tint ?? colors[i]));
        }
        Playfield.TouchIcon(ink, _art, new(x, y), true, false, radius * .016f, preview ? .68f : 1);
    }

    private void DrawFieldHold(Ink d, HoldDraft draft)
    {
        var p = draft.Tool == Tool.TouchHold ? Zone(draft.Zone) : Key(draft.Key);
        var length = HoldBeats(draft);
        if (!draft.Valid) d.Ring(p, 55, 0xCFFF7D72, 9);
        else if (draft.Tool == Tool.TouchHold) Playfield.TouchIcon(d, _art, p, true, false, 1, .68f);
        else Playfield.DrawHold(d, _art, draft.Flags, false, Angle(draft.Key), p,
            Key(draft.Key, _display.Radius(At(draft.End) - At(draft.Start))), 122, 1, false, .62f);
        var at = p.Length < 75 ? new SKPoint(0, 115) : new SKPoint(0, 0);
        d.Box(at.X - 114, at.Y - 28, 228, 56, 0xEE14202A, 8);
        d.Label(draft.Valid ? Fmt($"{length:0.###} 拍") : Tr("无效时长"), at, 38, 0xE4FBFF);
    }
}
