// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Input;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private static string FreehandHint => Tr("手绘星星   ·   按住 D 从框体外圈拖到终点   ·   松开鼠标识别");

    private void ClearFreehandHint()
    {
        if (Status.Text == FreehandHint)
            Info(_chain == null ? Fmt($"当前工具   ·   {_names[(int)_tool]}") : Tr("连续绘制中   ·   Enter 确认   ·   Esc 取消"));
    }

    private Gesture NewDrawGesture(Point point, PointerPressedEventArgs e, double origin)
    {
        var gesture = new Gesture(Drag.Draw, true, point, e.KeyModifiers, Modifiers(e.KeyModifiers), null,
            origin, _editor.Revision, e.Pointer, false);
        int key = FieldGeometry.KeyAt(Local(point));
        int? required = _chain is { LastKey: > 0 } chain ? chain.LastKey : _star?.Key;
        if (required.HasValue && key != required)
            throw new ArgumentException(Fmt($"请从 {required} 号键开始绘制。"));
        gesture.Stroke.Add(Local(point));
        return gesture;
    }

    private void CancelStroke()
    {
        var active = _gesture;
        _gesture = null;
        if (_chain != null) _chain.Hover = 0;
        if (active != null && active.Pointer.Captured == Field) active.Pointer.Capture(null);
        Info(Tr("已取消本次手绘"));
        Redraw();
    }

    private static void AddStrokePoint(Gesture gesture, SKPoint point)
    {
        if (gesture.Stroke.Count == 0 || (point - gesture.Stroke[^1]).Length >= 3)
            gesture.Stroke.Add(point);
    }

    private void DrawFreehand(Ink ink, Gesture gesture)
    {
        if (gesture.Stroke.Count == 0) return;
        var stroke = gesture.Stroke.ToArray();
        using var raw = new SKPath();
        raw.AddPoly(stroke, false);
        ink.C.DrawPath(raw, ink.Color(0xB8C8FF, 12));
        if (MatchStroke(stroke) is not { } result) return;
        int spread = result.Path[0] == 'w' ? 1 : 0;
        for (int fan = -spread; fan <= spread; fan++)
        {
            using var preview = new SKPath();
            preview.AddPoly(FieldGeometry.Route(result.Start, result.Path, fan), false);
            ink.C.DrawPath(preview, ink.Color(0x6BE7C6, 8));
        }
        ink.Label(result.Start + result.Path, new SKPoint(0, -370), 46, Playfield.Mint);
    }

    private FreehandRecognizer.Result? MatchStroke(IReadOnlyList<SKPoint> points)
    {
        var result = FreehandRecognizer.Recognize(points);
        if (result is { } line && _chain == null && (_tool == Tool.Wifi || _tool == Tool.Slide && _shape == "w") &&
            line.Path[0] == '-' && Math.Abs(line.Start - line.End) == 4)
            return line with { Path = "w" + line.End };
        return result;
    }

    private void ReleaseFreehand(Gesture gesture)
    {
        var result = MatchStroke(gesture.Stroke)
            ?? throw new ArgumentException(Tr("未识别到标准路径，请从外圈键位起笔并在外圈收笔。"));
        if (_chain is { } chain)
        {
            AddChainStep(chain, result.Start, result.End, true, gesture.Flags, result.Path);
            return;
        }
        Place(Tool.Slide, _star?.Beat ?? CursorBeat, result.Start, _zone, gesture.Flags | (_star?.Flags ?? 0),
            result.End, drawnPath: result.Path);
        _star = null;
        Info(Fmt($"已识别星星 {result.Start}{result.Path}") + ShortcutHint(Shortcut.Undo));
    }
}
