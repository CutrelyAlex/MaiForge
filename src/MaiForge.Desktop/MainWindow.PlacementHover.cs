// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Input;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    // Store drawing coordinates only. The overlay never enters the scene, hit list or undo history.
    private readonly record struct PlacementImage(Tool Tool, NoteFlags Flags, SKPoint Head, float Radius,
        SKPoint Tail = default, float? SlideStart = null);
    private Point? _timelinePointer;
    private KeyModifiers _timelineMods;
    private PlacementImage? _placementImage;
    private (int Key, string Shape, int End, int Turn) _hoverPath;
    private bool _hoverPathValid;
    private int _hoverKey;
    private float TimelineRadius => Math.Min(14, RowHeight * .31f);

    private void SetTimelinePointer(Point? point, KeyModifiers mods = default)
    {
        _timelinePointer = point;
        _timelineMods = mods;
        RefreshPlacementHover();
    }

    private void RefreshPlacementHover()
    {
        var drag = _gesture is { OnField: false, Mode: Drag.Place } g ? g : null;
        var pointer = drag?.To ?? _timelinePointer;
        if (pointer == null && _placementImage == null && _hoverKey == 0) return;
        int key = 0;
        PlacementImage? image = null;
        if (pointer is { } p && p.X >= Gutter && p.X < Timeline.Bounds.Width &&
            p.Y >= Top && p.Y < Timeline.Bounds.Height && Timeline.IsVisible && !_preview && !OutputView &&
            _tool is not (Tool.Select or Tool.Erase or Tool.Pan) && _chain == null && _noise == null &&
            !_busy && _dismiss == null && _preparingCue == null && !_pendingText && !Drafts.ContainsKey(_id))
        {
            int row = Row(p.Y);
            if (row > 0 && row <= Rows && _rows[row - 1] < PerformanceLane)
            {
                if (!Types && row <= 8) key = row;
                // Brush strokes and two-click holds already have dedicated drag previews.
                if (_gesture == null && _hold == null)
                    image = PlacementAt(p, key);
                else if (drag != null && PlacementTool(false, drag.From.Y) is Tool.Slide or Tool.Wifi)
                    image = PlacementAt(drag.From, Types ? 0 : Row(drag.From.Y), drag);
            }
        }
        if (_hoverKey != key)
        {
            _hoverKey = key;
            Field.InvalidateVisual();
        }
        if (_placementImage == image) return;
        _placementImage = image;
        PlacementOverlay.IsVisible = image.HasValue;
        if (image.HasValue) PlacementOverlay.InvalidateVisual();
    }

    private PlacementImage? PlacementAt(Point point, int laneKey, Gesture? drag = null)
    {
        var tool = PlacementTool(false, point.Y);
        var hit = drag == null ? PickTimeline(point) : null;
        if (PlacementDrag(tool, false, hit, _timelineMods) != Drag.Place) return null;
        int key = laneKey == 0 ? _key : laneKey;
        var beat = SnapAt(drag?.ToTime(point.X) ?? Time(point.X));
        float x = X(At(beat));
        // Short clicks stack on the actual head, including off-grid and staggered notes.
        if (hit is { Tail: false } head && SameKind(tool, head.Note))
        {
            if (tool is Tool.Tap or Tool.Touch)
            {
                beat = head.Note.SlotBeat;
                x = head.X;
                if (tool == Tool.Tap) key = Notation.Key(head.Note);
            }
            else if (tool is Tool.Hold or Tool.TouchHold && Math.Abs(head.X - point.X) < 9)
            {
                beat = head.Note.SlotBeat;
                x = X(At(beat));
                if (tool == Tool.Hold) key = Notation.Key(head.Note);
            }
        }
        int lane = tool switch { Tool.Touch => 9, Tool.TouchHold => 10, _ => key };
        int type = tool switch { Tool.Tap => 11, Tool.Hold => 12, Tool.Slide or Tool.Wifi => 13, _ => lane + 5 };
        if (LaneProtected(lane) || LaneProtected(type) || !InLayer(WriteLayer) || !CanWrite(WriteLayer, beat)) return null;
        float y = Y(Types ? TargetRow(type) : lane);
        var flags = drag?.Flags ?? Modifiers(_timelineMods);
        var image = new PlacementImage(tool, flags, new(x, y), TimelineRadius);
        if (tool is Tool.Hold or Tool.TouchHold)
            return image with { Tail = new(X(At(beat + InitialHoldLength(tool))), y) };
        if (tool is not (Tool.Slide or Tool.Wifi)) return image;

        var (end, length) = TimelineSlide(tool, key, beat, drag);
        // Validate only on a change of geometry. A disallowed endpoint still leaves a usable head.
        var shape = tool == Tool.Wifi ? "w" : _shape;
        if (_hoverPath != (key, shape, end, _turn))
        {
            _hoverPath = (key, shape, end, _turn);
            try { Notation.Path(key, shape, end, _turn); _hoverPathValid = true; }
            catch (ArgumentException) { _hoverPathValid = false; }
        }
        if (!_hoverPathValid) return image;
        double unit = 60 / (double)WriteBpm(beat);
        double start = At(beat) + (double)_wait.ToDecimal() * unit;
        double finish = start + (double)(length ?? _length.ToDecimal()) * unit;
        return image with { SlideStart = X(start), Tail = new(X(finish), Types ? y : Y(end)) };
    }

    private void DrawPlacementHover(Ink d, float width, float height)
    {
        d.C.Clear(SKColors.Transparent);
        if (_placementImage is not { } image) return;
        d.C.ClipRect(new SKRect(Gutter, Top, width, height));
        var (tool, flags, head, r, tail, start) = image;
        if (tool == Tool.Hold)
            Playfield.DrawHold(d, _art, flags, false, 0, head, tail, 2.1f * r, 1, false, 1);
        else if (tool == Tool.TouchHold)
            DrawTouchHoldBar(d, head.X, tail.X, head.Y, r, false);
        else
        {
            if (start is float sx)
            {
                DrawSlideWait(d, head.X, head.Y, sx, r, width, Playfield.Ice);
                DrawTrackStrip(d, new(sx, head.Y), tail, r, width, Playfield.Ice, "", false);
                DrawSlideTail(d, tail.X, tail.Y, Math.Clamp(r * .97f, 3.5f, 7), Playfield.Ice);
            }
            DrawPlacementHead(d, tool, head, r, flags, 1);
        }
    }

    private void DrawHoverKey(Ink d, float width, float height, double seconds)
    {
        d.C.Save();
        d.C.Translate(width / 2, height / 2);
        d.C.Scale(_display.FieldScale(width, height, _scene.Alpha != null));
        var pose = _scene.Alpha?.Frame(_renderer.SampleTime(seconds, _scene));
        Playfield.TransformFrame(d.C, width, height, _display, pose, false);
        var center = Key(_hoverKey);
        d.Ring(center, 22, 0x505CDDFB);
        d.Ring(center, 21, 0xAC91ECFF, 3);
        d.C.Restore();
    }
}
