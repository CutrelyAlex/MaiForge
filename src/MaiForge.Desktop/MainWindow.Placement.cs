// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private Tool PlacementTool(bool field, double y) => field || Types ? _tool : Row(y) switch
    {
        9 => Tool.Touch,
        10 => Tool.TouchHold,
        _ => _tool
    };

    private int TargetRow(int lane) => Types ? _rows.IndexOf(lane) + 1 : lane;

    // Preview and commit use the very same snapped beats, including reverse strokes and BPM changes.
    private IEnumerable<(Beat Beat, int Key)> TapTargets(Gesture g, Tool tool)
    {
        var start = SnapAt(g.ToTime(g.From.X));
        var finish = SnapAt(g.ToTime(g.To.X));
        int from = Row(g.From.Y), to = Row(g.To.Y);
        int first = !Types && from is >= 1 and <= 8 ? from : _key;
        int last = !Types && to is >= 1 and <= 8 ? to : first;
        bool paint = tool == Tool.Tap ? g.PaintTap : _paintTouch;
        if (!paint || start == finish)
        {
            yield return tool == Tool.Touch ? (start, first) : (finish, last);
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
        var variant = gesture.Flags.HasFlag(NoteFlags.Break) ? "_break" : "";
        foreach (var (beat, key) in TapTargets(gesture, Tool.Tap))
        {
            var center = new SKPoint(X(At(beat)), Y(Types ? TargetRow(11) : key));
            if (!Playfield.Sprite(ink, _art, "tap" + variant, center, radius / 44, opacity: .62f))
                ink.Ring(center, radius, 0x995FEACF, 2);
            if (gesture.Flags.HasFlag(NoteFlags.Ex))
                Playfield.Sprite(ink, _art, "tap_ex", center, radius / 44, opacity: .62f,
                    tint: Playfield.ExTint(gesture.Flags));
        }
    }
}
