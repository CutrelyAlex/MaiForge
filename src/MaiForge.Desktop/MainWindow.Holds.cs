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
        double? FieldX, bool Advance, Beat End);

    private HoldDraft? _hold;

    private HoldDraft BeginHold(Gesture g, Tool tool)
    {
        int row = Row(g.From.Y);
        int key = g.OnField ? KeyAt(Local(g.From)) : !Types && row is >= 1 and <= 8 ? row : _key;
        var start = g.OnField ? CursorBeat : SnapAt(g.ToTime(g.From.X));
        var zone = g.OnField ? ZoneAt(Local(g.From)) : _zone;
        if (g.Hit is { Tail: false } hit && SameKind(tool, hit.Note) && (g.OnField || Math.Abs(hit.X - g.From.X) < 9))
        {
            if (tool == Tool.TouchHold) zone = Notation.Zone(hit.Note);
            else key = Notation.Key(hit.Note);
            start = hit.Note.SlotBeat;
        }
        var draft = new HoldDraft(tool, start, key, zone, g.Flags, g.OnField ? g.From.X : null,
            g.Right, start + (_length > 0 ? Notation.Beats(_length) : Step));
        return Math.Abs(g.To.X - g.From.X) > 4 ? HoldAt(draft, g.OnField, g.To) : draft;
    }

    private HoldDraft HoldAt(HoldDraft draft, bool field, Point point)
    {
        if (!field) return draft with { End = SnapAt(Time(point.X)) };
        if (draft.FieldX is not double x || Math.Abs(point.X - x) < 4) return draft;
        return draft with { End = SnapAt(At(draft.Start) + (point.X - x) / _pps) };
    }

    private decimal HoldBeats(HoldDraft draft) => Math.Round(
        (Chart.Tempo.SecondsAt(draft.End) - Chart.Tempo.SecondsAt(draft.Start)) * Chart.Tempo.BpmAt(draft.Start) / 60, 6);

    private void PreviewHold(HoldDraft draft)
    {
        _hold = draft;
        var length = HoldBeats(draft);
        Info(length > 0 ? Fmt($"长条  {length:0.###} 拍   ·   再次单击确定尾端   ·   右键或 Esc 取消")
            : Tr("请将尾端移至起点之后   ·   右键或 Esc 取消"), length <= 0);
        Redraw();
    }

    private void CommitHold(HoldDraft draft)
    {
        decimal length = HoldBeats(draft);
        if (length <= 0) { PreviewHold(draft); return; }
        Place(draft.Tool, draft.Start, draft.Key, draft.Zone, draft.Flags, _endKey, length, draft.Advance);
        _hold = null;
        Redraw();
    }

    private void DrawHoldDraft(Ink ink, float radius)
    {
        var draft = _hold;
        if (_gesture is { Mode: Drag.Place } pending && PlacementTool(pending.OnField, pending.From.Y) is Tool.Hold or Tool.TouchHold)
            draft = BeginHold(pending, PlacementTool(pending.OnField, pending.From.Y));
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
        uint tint = end <= x ? 0xDDFF6C69u : flags.HasFlag(NoteFlags.Break) ? 0xDDFFA65Du : 0xCC6FF2DCu;
        float h = touch ? Math.Clamp(radius * .86f, 3, 8) : radius * 1.7f;
        ink.Line(new(x, y), new(end, y), tint, h);
        ink.Ring(new(x, y), radius + 1, tint, 2);
        ink.Line(new(end, y - radius - 2), new(end, y + radius + 2), tint, 2.5f);
        if (flags.HasFlag(NoteFlags.Ex) && !touch)
            ink.Box(Math.Min(x, end), y - h / 2 - 2, Math.Abs(end - x), 1.5f, 0xDEFFBDED);
    }

    private void DrawFieldHold(Ink d, HoldDraft draft)
    {
        var p = draft.Tool == Tool.TouchHold ? Zone(draft.Zone) : Key(draft.Key);
        var length = HoldBeats(draft);
        d.Ring(p, 55, length > 0 ? 0xCF70F5DBu : 0xCFFF7D72u, 9);
        var at = new SKPoint(p.X * .62f, p.Y * .62f + (p.Length < 75 ? 95 : 0));
        d.Box(at.X - 114, at.Y - 28, 228, 56, 0xEE14202A, 8);
        d.Label(length > 0 ? Fmt($"{length:0.###} 拍") : Tr("无效时长"), at, 38, 0xE4FBFF);
    }
}
