// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Input;
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private enum Drag { Noise, NoiseTail, Clip, AlphaEvent, AlphaNode, VideoMove, VideoLeft, VideoRight, InPoint, OutPoint, Audio, Marker, Scrub, Pan, Box, Place, Draw, Move, Stretch, Delete }
    private sealed record Gesture(Drag Mode, bool OnField, Point From, KeyModifiers Mods, NoteFlags Flags, Hit? Hit,
        double Origin, long Revision, IPointer Pointer, bool Right)
    {
        public Beat NoiseStart;
        public int NoiseStream;
        public bool CueBox;
        public double CueAnchor;
        public int CueEdge;
        public VideoClip? Video;
        public CodeHandle? Handle;
        public Point To = From;
        public bool Paint = Mods.HasFlag(KeyModifiers.Shift);
        public List<string> TouchZones { get; } = [];
        public int MarkerIndex = -1;
        public double MarkerStart;
        public bool MarkerMoved => Math.Abs(To.X - From.X) > 2;
        public double PixelsPerSecond;
        public double? TempoTarget;
        public double ScrubTime => TempoTarget is double time && Math.Abs(To.X - From.X) <= 2 ? time : ToTime(To.X);
        public List<SKPoint> Stroke { get; } = [];
        public double AudioShift => Math.Round((To.X - From.X) / PixelsPerSecond, 6);
        public double ToTime(double x) => Origin + (x - Gutter) / PixelsPerSecond;
    }
    private int ClosestMarker(double x)
    {
        int result = -1;
        double closest = 8;
        for (int i = 0; i < _marks.Count; i++)
        {
            double distance = Math.Abs(X(_marks[i]) - x);
            if (distance > closest) continue;
            result = i;
            closest = distance;
        }
        return result;
    }

    private double MovingMarkerTime(Gesture g) => !g.MarkerMoved ? g.MarkerStart :
        MarkerTime(g.MarkerStart + (g.To.X - g.From.X) / g.PixelsPerSecond);

    private Gesture? _gesture;
    private readonly Cursor _audioCursor = new(StandardCursorType.SizeWestEast);
    private bool _overAudio;
    private (int Key, Beat Beat, NoteFlags Flags)? _star;
    private SKPoint Local(Point p)
    {
        var w = (float)Field.Bounds.Width; var h = (float)Field.Bounds.Height;
        var frame = FieldFrame(w, h);
        float scale = _display.FieldScale(frame.Width, frame.Height, _scene.Alpha != null);
        var point = new SKPoint((float)(p.X - w / 2), (float)(p.Y - h / 2));
        if (_scene.Alpha is { } alpha)
        {
            var pose = alpha.Frame(_seconds);
            if (Playfield.Camera(pose, frame.Width, frame.Height, true).TryInvert(out var inverse))
                point = inverse.MapPoint(point);
        }
        return new(point.X / scale, point.Y / scale);
    }
    private void WireGestures()
    {
        Timeline.Draw = DrawTimeline;
        PlaybackCursor.Margin = new Thickness(Gutter, 0, 0, 0);
        PlaybackNeedle.RenderTransform = _playheadOffset;
        Field.Draw = (d, w, h) =>
        {
            _renderer.Begin(_transport.Running, _settings.PreviewPercent, _layers, _hidden,
                _affected.Count > 0 ? _affected : _selected);
            d.Preview = _renderer;
            var frame = FieldFrame(w, h);
            if (HasExportFrame)
            {
                d.C.Clear(new SKColor(0xFF101115));
                d.C.Save();
                d.C.Translate(frame.Left, frame.Top);
                w = frame.Width; h = frame.Height;
                d.C.ClipRect(SKRect.Create(w, h));
                DrawOutputPreview(d, w, h);
                d.C.Restore();
                return;
            }
            int active = _chain?.LastKey ?? _star?.Key ?? 0;
            var g = _gesture;
            if (g is { OnField: true, Handle: null } && _tool is not (Tool.Touch or Tool.TouchHold)) active = KeyAt(Local(g.To));
            Playfield.Draw(d, w, h, _scene, _seconds + (_transport.Running && _auditionEnd == null ? _offsetMs / 1000 : 0), _display, _art,
                _preview ? null : _affected.Count > 0 ? _affected : _selected, active, _preview ? null : _chain != null ? static _ => true :
                _shapePreview == null ? Hidden : n => Hidden(n) || _selected.Contains(n.Id),
                _pendingText ? null : _dynamicCheck.Report, _preview ? null : Selection.FirstOrDefault(),
                OutputView || _pendingText ? null : _filterPreview);
            var draft = CurrentHold();
            var handles = _shapePreview == null ? ActiveCodeHandles() : [];
            if (NoiseOverlay || handles.Length > 0 || g is { OnField: true } || _star.HasValue || _chain != null || draft != null || _shapePreview != null || _alphaStart != null)
            {
                d.C.Save();
                d.C.Translate(w / 2, h / 2);
                d.C.Scale(_display.FieldScale(w, h, _scene.Alpha != null));
                Playfield.TransformFrame(d.C, w, h, _display, _scene.Alpha?.Frame(_seconds), true);
                if (draft != null) DrawFieldHold(d, draft);
                if (_alphaStart != null) DrawAlphaDraft(d);
                if (handles.Length > 0) DrawCodeHandles(d, handles, g);
                if (_star is { } star) Playfield.Star(d, Key(star.Key), 45, Playfield.Ice);
                if (_chain != null) DrawChain(d, _chain);
                if (_shapePreview is { } preview) DrawShapePreview(d, preview.Routes);
                if (NoiseOverlay) DrawNoiseSelection(d);
                else if (g is { Mode: Drag.Draw }) DrawFreehand(d, g);
                else if (g is { OnField: true, Mode: Drag.Place } && _tool == Tool.Touch)
                {
                    foreach (var zone in TouchTargets(g))
                        Playfield.TouchIcon(d, _art, Zone(zone), false, false, 1, .65f);
                }
                else if (g is { OnField: true, Mode: Drag.Move, Hit.Note.Kind: SimaiNoteKind.Touch or SimaiNoteKind.TouchHold })
                    Playfield.TouchIcon(d, _art, Zone(ZoneAt(Local(g.To))), g.Hit.Value.Note.Kind == SimaiNoteKind.TouchHold, false, 1, .65f);
                else if (_chain == null && g is { OnField: true } && !(g.Mode == Drag.Place && _tool is Tool.Hold or Tool.TouchHold))
                {
                    var to = Local(g.To);
                    bool touch = _tool is Tool.Touch or Tool.TouchHold || g.Hit is { Note.Kind: SimaiNoteKind.Touch or SimaiNoteKind.TouchHold };
                    var at = touch ? Zone(ZoneAt(to)) : Key(KeyAt(to));
                    if (!touch) d.Line(Key(KeyAt(Local(g.From))), at, 0x8857EECC, 8);
                    d.Ring(at, 49, Playfield.Mint, 6);
                }
                d.C.Restore();
            }
            else DrawWarningCard(d, w, h);
        };
        foreach (var surface in new[] { Timeline, Field })
        {
            bool field = surface == Field;
            surface.PointerPressed += (_, e) => Guard(() => Press(surface, field, e));
            surface.PointerMoved += (_, e) =>
            {
                if (_noise is { } noise)
                {
                    var point = e.GetPosition(surface);
                    if (field || point.X >= Gutter && point.Y >= Top)
                    {
                        var updated = NoiseAtPointer(noise,field,point);
                        if (updated != noise) PreviewNoise(updated);
                    }
                    return;
                }
                if (_hold is { } draft)
                {
                    var pointer = e.GetPosition(surface);
                    if (field && draft.FieldX != null || !field && pointer.Y >= Top && pointer.X >= Gutter)
                    {
                        var next = HoldAt(draft, field, pointer);
                        if (next != draft) PreviewHold(next);
                    }
                    return;
                }
                if (field && _alphaStart != null && _gesture == null)
                {
                    _alphaHover = Local(e.GetPosition(surface));
                    Field.InvalidateVisual();
                    return;
                }
                if (field && _chain != null)
                {
                    var at = Local(e.GetPosition(surface));
                    int hover = !_held.Contains(Avalonia.Input.Key.D) && _gesture?.Mode != Drag.Draw &&
                        at.Length is >= 320 and <= 578 ? KeyAt(at) : 0;
                    if (_chain.Hover != hover) { _chain.Hover = hover; Field.InvalidateVisual(); }
                }
                if (_gesture is not { } g || g.OnField != field)
                {
                    if (!field)
                    {
                        var pos = e.GetPosition(surface);
                        HoverWarning(WarningAt(pos));
                        HoverVideo(pos);
                        HoverCue(pos);
                        SetRulerPointer(pos.X >= Gutter && pos.Y >= 0 && pos.Y < Ruler ? pos.X : null);
                        bool overAudio = _track != null && pos.X >= Gutter && pos.Y >= Ruler && pos.Y < AudioBottom;
                        surface.Cursor = VideoHit(pos).Mode is Drag.VideoLeft or Drag.VideoRight || OnRangeEdge(pos) ||
                            overAudio && e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? _audioCursor : null;
                        double? candidate = overAudio && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? HitOnset(pos)?.Seconds : null;
                        if (overAudio && (!_overAudio || candidate != _hoverOnset))
                            Info(candidate is { } at ? Clock(at) + "   ·   " + Tr("单击短线定位，右键保留为紫色标记。")
                                : Tr("原曲轨   ·   按住 Shift 横向拖动，调整所有难度的音频对齐"));
                        _hoverOnset = candidate;
                        _overAudio = overAudio;
                    }
                    return;
                }
                TrackGesture(g, e.GetPosition(surface), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                if (_pressDelay != null && double.Hypot(g.To.X - g.From.X, g.To.Y - g.From.Y) > 5) StopPressDelay();
                if (g.Mode == Drag.AlphaNode)
                {
                    Field.InvalidateVisual();
                    return;
                }
                if (g.Mode == Drag.Draw)
                {
                    AddStrokePoint(g, Local(g.To));
                    Field.InvalidateVisual();
                    return;
                }
                if (g.Mode is Drag.VideoMove or Drag.VideoLeft or Drag.VideoRight)
                {
                    var clip = DragVideo(g);
                    Info(Clock(clip.StartMs / 1000d) + "   —   " + Clock(clip.EndMs / 1000d) + "    ·    " + clip.DurationMs + " ms");
                }
                else if (g.Mode == Drag.Audio)
                    Info(Fmt($"原曲位移   {g.AudioShift * 1000:+0;-0;0} ms   ·   全谱首拍   {(double)(Doc.Metadata.FirstBeatSeconds ?? 0) - g.AudioShift:0.######} 秒   ·   Esc 取消"));
                else if (g.Mode == Drag.Marker)
                {
                    Info(Fmt($"标记   {Clock(MovingMarkerTime(g))}   ·   松手移动，再次右键移除"));
                }
                else if (g.Mode == Drag.Scrub) Seek(g.ScrubTime, false);
                else if (g.Mode == Drag.Pan) _origin = Math.Max(StartTime - 1, g.Origin - (g.To.X - g.From.X) / _pps);
                else
                {
                    string target = field ? _tool is Tool.Touch or Tool.TouchHold ? ZoneAt(Local(g.To)) : Fmt($"{KeyAt(Local(g.To))} 号键")
                        : Fmt($"拍位 {SnapAt(Time(g.To.X))}    轨道 {Row(g.To.Y)}");
                    if (_pressDelay == null)
                        Info(g.Mode == Drag.Place && PlacementTool(field, g.From.Y) is Tool.Hold or Tool.TouchHold
                            ? Tr("拖动调整起点   ·   松手后移动预览，再单击定尾   ·   Esc 取消") : Fmt($"{target}     ·     松手提交     Esc 取消"));
                }
                Redraw();
            };
            surface.PointerReleased += (_, e) =>
            {
                if (_gesture is not { } g || g.OnField != field) return;
                // Commit exactly the brush preview shown on the last movement, even if
                // Shift is released immediately before the mouse button.
                TrackGesture(g, e.GetPosition(surface), g.Paint);
                StopPressDelay();
                _gesture = null;
                e.Pointer.Capture(null);
                Guard(() => Release(g));
                Redraw();
                e.Handled = true;
            };
            surface.PointerExited += (_, _) =>
            {
                if (!field) { _overAudio = false; SetRulerPointer(null); HoverWarning(null); HoverCue(null); }
                else if (_chain != null) { _chain.Hover = 0; Field.InvalidateVisual(); }
            };
            surface.PointerCaptureLost += (_, _) =>
            {
                surface.Cursor = null;
                if (_gesture is { Mode: Drag.Draw } && field) { CancelStroke(); return; }
                if (_gesture?.OnField == field) { StopPressDelay(); _gesture = null; }
                Redraw();
            };
            surface.PointerWheelChanged += (_, e) =>
            {
                if (_gesture != null) { e.Handled = true; return; }
                if (OutputView)
                {
                    if (e.Delta.Y != 0) OutputKey(e.Delta.Y > 0 ? Avalonia.Input.Key.Left : Avalonia.Input.Key.Right);
                    e.Handled = true;
                    return;
                }
                // Horizontal gestures on a trackpad should not step the cursor or resize a hold.
                if (field && e.Delta.Y == 0) { e.Handled = true; return; }
                if (_hold is { } pending && field)
                {
                    var end = e.Delta.Y > 0 ? pending.End + Step : pending.End - Step;
                    var updated = pending with { End = end };
                    if (updated.Valid) PreviewHold(updated);
                    e.Handled = true;
                    return;
                }
                if (field && e.KeyModifiers.HasFlag(Primary)) ZoomField(e.Delta.Y > 0 ? .1f : -.1f);
                else if (field) StepCursor(e.Delta.Y > 0 ? -1 : 1);
                else if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
                {
                    SetLaneHeight(RowHeight * (float)Math.Pow(1.2, e.Delta.Y), e.GetPosition(surface).Y);
                    Info(Fmt($"轨道宽度  {RowHeight / DefaultLaneHeight:P0}   ·   Alt + 滚轮缩放   ·   Shift + 滚轮上下滚动"));
                }
                else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                    LaneScroll.Value -= (e.Delta.Y + e.Delta.X) * RowHeight * 2;
                else if (e.KeyModifiers.HasFlag(Primary))
                {
                    if (e.Delta.Y != 0)
                        ZoomTimeline(OperatingSystem.IsMacOS() ? Math.Pow(1.2, Math.Clamp(e.Delta.Y, -1, 1)) :
                            e.Delta.Y > 0 ? 1.2 : 1 / 1.2, e.GetPosition(surface).X);
                }
                else { _origin = Math.Max(StartTime - 1, _origin - (e.Delta.Y + e.Delta.X) * 100 / _pps); Redraw(); }
                e.Handled = true;
            };
        }
    }
    private SimaiNote[] HitNotes(Hit hit, bool field) =>
        !field && !hit.Tail && _touchGroups.TryGetValue(hit.Note.Id, out var group) ? group : [hit.Note];

    private Hit? Pick(Point point, bool field)
    {
        if (!field)
        {
            var endpoint = _hits.Where(h => Math.Abs(h.X - point.X) < Math.Clamp(RowHeight * .35, 10, 16)
                    && Math.Abs(h.Y - point.Y) < Math.Max(3, RowHeight * .5))
                .OrderBy(h => Math.Abs(h.X - point.X) + Math.Abs(h.Y - point.Y))
                .ThenByDescending(h => _selected.Contains(h.Note.Id)).Cast<Hit?>().FirstOrDefault();
            if (endpoint != null) return endpoint;
            return _holdBodies.Where(b => b.Head.X <= point.X && point.X <= b.End && Math.Abs(b.Head.Y - point.Y) < RowHeight * .5)
                .OrderBy(b => Math.Abs(b.Head.Y - point.Y)).ThenByDescending(b => _selected.Contains(b.Head.Note.Id))
                .Select(b => (Hit?)b.Head).FirstOrDefault();
        }
        var p = Local(point);
        Hit? nearest = null;
        double best = double.PositiveInfinity;
        foreach (var v in _scene.Visible(_seconds, _display))
        {
            var n = v.Note;
            if (Hidden(n)) continue;
            int key = Notation.Key(n);
            double lead = (double)n.TimeSeconds - _seconds;
            double approach = key == 0 ? _display.TouchApproach : _display.Approach;
            if (Math.Abs(lead) >= best || _seconds > (double)n.EndSeconds + .05) continue;
            if (n.Carrier)
            {
                if (Playfield.CarrierPose(v, _scene.Alpha!, _seconds, out var at, out _, out _) &&
                    (at - p).Length < 64)
                {
                    nearest = new Hit(n, at.X, at.Y, false);
                    best = Math.Abs(lead);
                }
                continue;
            }
            var motion = _scene.Alpha?.Motion(n, _seconds, (float)_display.Speed, (float)_display.TouchSpeed);
            if (motion == null && lead > approach) continue;
            var center = key == 0 ? TouchPosition(n) : Polar(Angle(key) - (n.IsDKey ? 22.5 : 0), motion?.Radius ?? _display.Radius(lead));
            var style = _scene.Alpha?.Style(n, AlphaArguments.Target(n), v.Flags.HasFlag(NoteFlags.Break),
                _seconds, motion!.Value.Appearance);
            var radius = style.HasValue ? 64 * Math.Max(Math.Abs(style.Value.X), Math.Abs(style.Value.Y)) : 64;
            if (motion is not { Scale: <= 0 } && style is not { Opacity: <= 0 } && (center - p).Length < radius && (n.Branches.Count == 0 || lead >= -.05))
            {
                nearest = new Hit(n, center.X, center.Y, false);
                best = Math.Abs(lead);
                continue;
            }
            if (n.Branches.Count == 0 || !_display.ShowSlide((double)n.TimeSeconds, _seconds)) continue;
            int index = 0;
            foreach (var segment in n.Branches.SelectMany(b => b.Segments))
            {
                if (_seconds <= (double)segment.EndSeconds && ((segment.Steps.Count > 0 ? FieldGeometry.AlphaPosition(segment.Steps[^1].End) : Key(segment.Path[^1] - '0')) - p).Length < 55)
                {
                    nearest = new Hit(n, 0, 0, true, index);
                    best = Math.Abs(lead);
                    break;
                }
                index++;
            }
        }
        return nearest;
    }

    private void Press(StudioCanvas surface, bool field, PointerPressedEventArgs e)
    {
        var p = e.GetPosition(surface);
        if (!field) SetRulerPointer(null);
        double origin = _origin;
        int marker = -1;
        double? tempoTarget = null;
        var buttons = e.GetCurrentPoint(surface).Properties;
        bool right = buttons.IsRightButtonPressed || (OperatingSystem.IsMacOS() &&
            buttons.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Control));
        bool left = buttons.IsLeftButtonPressed && !right;
        surface.Focus();
        CompleteEdit();
        e.Handled = true;
        if (RhythmView && field && left)
        {
            var frame = FieldFrame((float)Field.Bounds.Width, (float)Field.Bounds.Height);
            if (frame.Width > 0 && frame.Contains((float)p.X, (float)p.Y))
                SeekOutput(RhythmLeft + RhythmSpan * (p.X - frame.Left) / frame.Width);
            return;
        }
        if (OutputView) { if (left && (OutputBar.IsVisible || _full)) TogglePlay(); return; }
        if (_pickPath is { } pick && field && (left || right))
        {
            if (!right && Local(p).Length > 576) return;
            if (left) pick(Local(p));
            _pickPath = null;
            RefreshInspector();
            Redraw();
            return;
        }
        if (_noise is { } noise)
        {
            if (right) CancelGesture();
            else if (left && (field || p.X >= Gutter && p.Y >= Top)) CommitNoise(NoiseAtPointer(noise,field,p));
            return;
        }
        if (_gesture?.Mode == Drag.Noise)
        {
            if (right) CancelGesture();
            return;
        }
        if (_hold is { } draft)
        {
            if (right) { CancelGesture(); Info(Tr("已取消长条")); return; }
            if (left && (field && draft.FieldX != null || !field && p.Y >= Top && p.X >= Gutter))
                CommitHold(HoldAt(draft, field, p));
            return;
        }
        if (_gesture is { Mode: Drag.Draw })
        {
            if (right) CancelStroke();
            return;
        }
        if (_chain != null)
        {
            if (right && field) { UndoChain(); return; }
            if (!field) { Info(Tr("正在绘制连续星星，Enter 确认，Esc 取消")); return; }
            if (Local(p).Length is < 320 or > 578 || !left) return;
        }
        if (!field && InVideo(p) && (left || right) && !_preview && !ExportPane.IsVisible && (p.X < Gutter || _tool != Tool.Pan))
        {
            PressVideo(p, e, right);
            return;
        }
        if (Doc.MajdataAlpha && !_preview && !ExportPane.IsVisible && _chain == null && (left || right))
        {
            if (!field && left && p.X >= Gutter && p.Y < Ruler && _tool != Tool.Pan &&
                (p.Y < Ruler-9 || TempoMarkerAt(p.X) == null) && PressLayerFlag(p,e)) return;
            if (!field && _tool != Tool.Pan && PressAlphaLane(p, e, right)) return;
            if (field && _alphaTool != null && PressAlphaField(p, e, right)) return;
            if (field && left && PickNoise(p, e.KeyModifiers.HasFlag(Primary))) return;
            if (field && left && BeginNodeMove(surface, p, e)) return;
        }
        if (!field && (left || right) && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) && HitOnset(p) is { } onset)
        {
            if (right) KeepOnset(onset.Seconds);
            else { PauseAndUpdate(false); Seek(onset.Seconds, false); }
            return;
        }
        if (!field && right && ShareMenu(p)) return;
        if (!field && right && p.X >= Gutter && p.Y >= Ruler - 9 && p.Y < Ruler && TempoMarkerAt(p.X) is { } tempo)
        {
            BeforeEdit();
            OpenTempo(tempo.Beat);
            return;
        }
        if (!field && left && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) && WarningAt(p) is { } issue)
        {
            LocateWarning(issue);
            return;
        }
        if (field && !_preview && _held.Contains(Avalonia.Input.Key.D) && Record.IsChecked != true && left)
        {
            if (Local(p).Length is < 320 or > 578) { Error(Tr("请从外圈键位起笔。")); return; }
            BeforeEdit();
            _gesture = NewDrawGesture(p, e, origin);
            if (_chain != null) _chain.Hover = 0;
            e.Pointer.Capture(surface);
            Redraw();
            return;
        }
        if (field && Record.IsChecked == true && _transport.Running)
        {
            if (left && Local(p).Length <= 570)
                CaptureKey(_tool == Tool.Touch ? ZoneAt(Local(p)) : KeyAt(Local(p)).ToString(), e.KeyModifiers);
            return;
        }
        if (!field && p.X < Gutter)
        {
            if (InVideo(p)) return;
            if (p.Y < Ruler) return;
            int row = Row(p.Y);
            if (row > Rows) return;
            if (row == 0)
            {
                if (p.X > 100) ToggleMute();
                else if (p.X > 73) _waveform = !_waveform;
                else Run(Import);
            }
            else if (p.X > 73)
            {
                var list = p.X > 100 ? _locked : _hidden;
                int lane = _rows[row - 1];
                if (!list.Add(lane)) list.Remove(lane);
                if (list == _locked) RefreshBatch();
                if (lane >= EventLane)
                {
                    ClearProtectedCues();
                    RefreshWriteStream();
                }
                Info(list == _locked ? Tr("切换轨道锁定   ·   仅限制可视化编辑") : Tr("已切换轨道可见性"));
            }
            else SelectNotes(Chart.Notes.Where(n => !Hidden(n) && Occupies(n, row)));
            Redraw();
            return;
        }
        Drag mode;
        Hit? hit = null;
        if (!field && p.Y >= Ruler && p.Y < AudioBottom && _track != null && left
            && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            RequireAllLayers();
            PauseAndUpdate(false);
            BeforeEdit();
            surface.Cursor = _audioCursor;
            mode = Drag.Audio;
        }
        else if (buttons.IsMiddleButtonPressed || _tool == Tool.Pan) mode = Drag.Pan;
        else if (!field && p.Y < Ruler && left && TempoMarkerAt(p.X) is { } change &&
                 (p.Y >= Ruler - 9 || ClosestMarker(p.X) == -1))
        {
            PauseAndUpdate(false);
            tempoTarget = change.Seconds;
            Seek(change.Seconds, false);
            mode = Drag.Scrub;
            Info(Fmt($"变速   {change.Before:0.###} → {change.After:0.###} BPM   ·   {Clock(change.Seconds)}"));
        }
        else if (!field && p.Y < Ruler && (marker = ClosestMarker(p.X)) != -1)
        {
            if (right)
            {
                _marks.RemoveAt(marker);
                TimelineChanged(); Info(Tr("已移除标记")); return;
            }
            if (_transport.Running) PauseAndUpdate(false);
            mode = Drag.Marker;
        }
        else if (!field && p.Y < Ruler && (e.ClickCount >= 2 || right))
        {
            double time = MarkerTime(origin + (p.X - Gutter) / _pps);
            if (MarkerAt(time) >= 0) { Info(Tr("该位置已有标记")); return; }
            _marks.Add(time);
            TimelineChanged(); Info(Tr("拖动标记移动，再次右键移除")); return;
        }
        else if (!field && (p.Y < Top || _preview))
        {
            if (p.Y >= Ruler && p.Y < AudioBottom && _track == null) { Run(Import); return; }
            PauseAndUpdate(false); Seek(origin + (p.X - Gutter) / _pps, false); mode = Drag.Scrub;
        }
        else
        {
            if (_preview) { TogglePlay(); return; }
            if (!field && Row(p.Y) > Rows && _tool != Tool.Select) return;
            if (field && Local(p).Length > 578) return;
            if (_transport.Running) PauseAndUpdate(false);
            BeforeEdit();
            hit = _chain != null ? null : field && right && _tool is Tool.Touch or Tool.TouchHold
                ? PickTouch(p) : Pick(p, field);
            if (right && _star != null) { CancelGesture(); return; }
            if (_tool == Tool.Erase || right) mode = Drag.Delete;
            else if (_tool != Tool.Select)
            {
                var tool = PlacementTool(field, p.Y);
                mode = Drag.Place;
                if (!right && _star == null && _chain == null && hit is { } target)
                {
                    // Tail handles take priority, including an unselected note under its own drawing tool.
                    if (target.Tail && SameKind(tool, target.Note) &&
                        (!field || _selected.Contains(target.Note.Id) || !e.KeyModifiers.HasFlag(Primary)))
                    {
                        SelectNotes([target.Note]);
                        mode = Drag.Stretch;
                    }
                    else if (!SameKind(tool, target.Note) && _selected.Contains(target.Note.Id) &&
                        !(tool == Tool.Touch && e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
                        mode = target.Tail ? Drag.Stretch : Drag.Move;
                }
            }
            else if (hit.HasValue)
            {
                var n = hit.Value.Note;
                var picked = HitNotes(hit.Value, field);
                bool allSelected = picked.All(item => _selected.Contains(item.Id));
                if (e.KeyModifiers.HasFlag(Primary))
                {
                    SelectNotes(allSelected ? Selection.Except(picked) : Selection.Union(picked));
                    return;
                }
                if (!allSelected) SelectNotes(picked);
                if (picked.Length > 1) Info(Fmt($"同拍 {n.Kind} 共 {picked.Length} 个，框体或 Simai 可单独选择。"));
                mode = hit.Value.Tail && (_drawSlides || !Notation.IsSlide(n)) ? Drag.Stretch : Drag.Move;
            }
            else mode = Drag.Box;
        }
        _gesture = new Gesture(mode, field, p, e.KeyModifiers, Modifiers(e.KeyModifiers), hit, origin, _editor.Revision, e.Pointer, right)
        {
            TempoTarget = tempoTarget, MarkerIndex = marker, MarkerStart = marker < 0 ? 0 : _marks[marker], PixelsPerSecond = _pps
        };
        TrackGesture(_gesture, p, _gesture.Paint);
        e.Pointer.Capture(surface);
        ArmPressDelay(_gesture);
        Redraw();
    }

    private void Release(Gesture g)
    {
        if (g.Revision != _editor.Revision) throw new InvalidOperationException(Tr("谱面已更新，请重新操作。"));
        if (g.Mode is Drag.VideoMove or Drag.VideoLeft or Drag.VideoRight)
        {
            var nextClip = DragVideo(g);
            if (nextClip != g.Video) CommitVideo(_editor.Video.Replace(g.Video, nextClip), nextClip);
            return;
        }
        var a = g.From; var b = g.To;
        bool drag = Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) > 4;
        var area = new Rect(a, b).Normalize();
        int first = g.OnField ? KeyAt(Local(a)) : !Types && Row(a.Y) is >= 1 and <= 8 ? Row(a.Y) : _key;
        int end = g.OnField ? KeyAt(Local(b)) : !Types && Row(b.Y) is >= 1 and <= 8 ? Row(b.Y) : _endKey;
        var start = g.OnField ? CursorBeat : SnapAt(g.ToTime(a.X));
        var finish = g.OnField ? CursorBeat : SnapAt(g.ToTime(b.X));
        var note = g.Hit?.Note;
        switch (g.Mode)
        {
            case Drag.Noise: EndNoiseStroke(g); return;
            case Drag.NoiseTail: if (drag) ResizeNoise(finish); return;
            case Drag.Clip:
                if (drag && CueCount > 1) ChangeCueGroup(CueShift(g));
                else if (drag && _clipSelection != null) CommitClip(_clipSelection, DragClip(_clipSelection, g));
                return;
            case Drag.AlphaNode:
                if (drag && g.Handle != null) CommitCodeHandle(g.Handle, Local(b));
                return;
            case Drag.AlphaEvent:
                if (drag && g.CueEdge != 0 && _alphaSelection != null)
                    ResizeCue(CueOwner(_alphaSelection), g.CueEdge, g.CueAnchor + CueShift(g));
                else if (drag && (CueCount > 1 || _cueSet.Any(e => IntervalOf(e).Tail != null))) ChangeCueGroup(CueShift(g));
                else if (drag && _alphaSelection != null)
                    UpdateAlphaEvent(_alphaSelection, _alphaSelection.Value, BeatForCue(g.CueAnchor + CueShift(g)));
                return;
            case Drag.Pan: return;
            case Drag.Audio:
                if (g.AudioShift == 0) return;
                var adjusted = (Doc.Metadata.FirstBeatSeconds ?? 0) - (decimal)g.AudioShift;
                var next = Doc.Reparse(ChartEdit.Field(Doc.Text, "first", Num(adjusted)));
                if (_editor.Apply(next, _editor.Selected, Tr("校准原曲")))
                {
                    _draftRedo = null;
                    _origin = g.Origin - g.AudioShift;
                    _seconds = Math.Max(StartTime, _seconds - g.AudioShift);
                    Reload(followCursor: false);
                    Info(Fmt($"原曲位移   {g.AudioShift * 1000:+0;-0;0} ms   ·   全谱首拍   {Num(adjusted)} 秒") + ShortcutHint(Shortcut.Undo));
                }
                return;
            case Drag.Scrub: Seek(g.ScrubTime, false); return;
            case Drag.Marker:
                if (g.MarkerIndex < 0 || g.MarkerIndex >= _marks.Count || _marks[g.MarkerIndex] != g.MarkerStart) return;
                if (!g.MarkerMoved)
                {
                    if (!drag) Seek(g.MarkerStart, false);
                    return;
                }
                var target = MovingMarkerTime(g);
                if (target == g.MarkerStart) return;
                if (MarkerAt(target) >= 0)
                {
                    Info(Tr("该位置已有标记，已保留原位置"));
                    return;
                }
                _marks[g.MarkerIndex] = target;
                TimelineChanged();
                Info(Fmt($"标记   {Clock(target)}   ·   再次右键移除"));
                return;
            case Drag.Box when g.CueBox:
                if (drag) SelectCueBox(area, g.Mods.HasFlag(Primary));
                else
                {
                    if (!g.Mods.HasFlag(Primary)) SelectNotes([]);
                    Seek(At(start), false);
                }
                return;
            case Drag.Box:
            case Drag.Delete:
                var notes = drag && !g.OnField ? _hits.Where(h => area.Contains(new Point(h.X, h.Y)))
                    .Concat(_holdBodies.Where(b => b.Intersects(area)).Select(b => b.Head))
                    .SelectMany(h => HitNotes(h, false)).Distinct().ToArray()
                    : g.Hit is { } picked ? HitNotes(picked, g.OnField) : Array.Empty<SimaiNote>();
                if (g.Mode == Drag.Delete)
                {
                    if (notes.Length > 0) Change(notes, [], Tr("擦除音符"));
                }
                else
                {
                    SelectNotes(g.Mods.HasFlag(Primary) ? Selection.Concat(notes) : notes);
                    if (!drag && !g.OnField) Seek(At(start), false);
                    Info(Fmt($"选中 {_selected.Count} 个音符   ·   B 绝赞   ·   X 保护套   ·   Delete 删除"));
                }
                return;
            case Drag.Draw:
                AddStrokePoint(g, Local(b));
                ReleaseFreehand(g);
                return;
            case Drag.Place:
                if (_chain != null)
                {
                    if (Local(b).Length is >= 320 and <= 578) AddChainStep(_chain, first, end, drag, g.Flags);
                    return;
                }
                var tool = PlacementTool(g.OnField, a.Y);
                if (tool is Tool.Hold or Tool.TouchHold)
                {
                    PreviewHold(BeginHold(g, tool));
                    return;
                }
                bool slide = tool is Tool.Slide or Tool.Wifi;
                if (!g.OnField && !drag && g.Hit is { Tail: false, Note: var headNote } &&
                    SameKind(tool, headNote) && tool is Tool.Tap or Tool.Touch)
                {
                    // In type lanes a head can have a different key or zone from the last tool default.
                    Place(tool, headNote.SlotBeat, tool == Tool.Tap ? Notation.Key(headNote) : _key,
                        tool == Tool.Touch ? Notation.Zone(headNote) : _zone, g.Flags, _endKey, stagger: headNote.Stagger);
                    return;
                }
                if (g.OnField && tool == Tool.Touch)
                {
                    PlaceFieldTouches(g, start);
                    return;
                }
                if (g.OnField && tool == Tool.Tap)
                {
                    Place(tool, start, end, _zone, g.Flags, _endKey);
                    return;
                }
                if (!g.OnField && tool is Tool.Tap or Tool.Touch)
                {
                    var placements = TapTargets(g).ToArray();
                    if (placements.Length == 0) throw new ArgumentException(Tr("笔刷范围过长，请缩小选区。"));
                    if (placements.Length == 1)
                    {
                        var tap = placements[0];
                        Place(tool, tap.Beat, tap.Key, _zone, g.Flags, _endKey);
                    }
                    else
                    {
                        var run = placements.Select(t => new Placement(t.Beat,
                            Notation.SetFlags(tool == Tool.Touch ? _zone : t.Key.ToString(), g.Flags), Stream: WriteLayer));
                        Change([], run, Fmt($"连续放置 {placements.Length} 个音符"));
                        Seek(At(finish));
                    }
                    return;
                }
                if (g.OnField && slide)
                {
                    if (!drag && _star == null)
                    {
                        _star = (first, start, g.Flags);
                        Info(Tr("星星起点 ") + first + Tr("    ·    单击终点，Esc 取消"));
                        return;
                    }
                    if (_star is { } head)
                    {
                        Place(tool, head.Beat, head.Key, _zone, head.Flags, end);
                        _star = null;
                        return;
                    }
                }
                if (!drag && !g.OnField) end = tool == Tool.Wifi ? Notation.Wrap(first + 4) : _endKey;
                decimal? length = null;
                if (!g.OnField && drag && slide)
                {
                    var diff = ((decimal)At(finish) - (decimal)At(start)) * Chart.Tempo.BpmAt(start) / 60 - _wait.ToDecimal();
                    if (diff > 0) length = Math.Round(diff, 6);
                }
                Place(tool, start, first, _zone, g.Flags, end, length);
                return;
            case Drag.Move when note != null:
                if (!drag) { Seek((double)note.TimeSeconds); return; }
                var delta = finish - start;
                int shift = (Types || Row(b.Y) is 0 or > 8) && !g.OnField || Notation.Key(note) == 0 ? 0 : end - (g.OnField ? Notation.Key(note) : first);
                MoveSelection(n =>
                {
                    string text = n.Token;
                    if (Notation.Key(n) == 0 && g.OnField) text = ZoneAt(Local(b)) + n.Token[Notation.HeadSize(n.Token)..];
                    else if (shift != 0)
                    {
                        var temp = n;
                        for (int k = 0; k < Math.Abs(shift); k++)
                            temp = temp with { Token = Notation.Map(temp, shift > 0 ? Transform.Clockwise : Transform.Counterclockwise) };
                        text = temp.Token;
                    }
                    return new Placement(n.SlotBeat + delta, text, n.Stagger, n.Stream);
                }, Tr("移动选区"));
                Seek(At(note.SlotBeat + delta));
                return;
            case Drag.Stretch when note != null:
                string token = note.Token;
                if (note.Decoration?.Carrier is { } route)
                {
                    if (!drag || g.OnField) { Seek((double)note.EndSeconds); return; }
                    decimal seconds = Chart.Tempo.SecondsAt(finish) - route.Segments[^1].StartSeconds;
                    if (seconds <= 0) throw new ArgumentException(Tr("请将终点拖到等待或上段结束之后。"));
                    var path = new SlideStructure(note);
                    var localBeat = ChartEdit.LocalBeat(Chart,note.Stream,note.SlotBeat);
                    token = path.Retime(path.Count-1,Chart.Layer(note.Stream).Tempo.BpmAt(localBeat),duration:seconds,seconds:true);
                }
                else if (Notation.IsSlide(note))
                {
                    if (g.Hit is { SharedStep: >= 0 } join)
                    {
                        if (!drag) Seek(join.JoinTime);
                        if (!drag || Types || Row(b.Y) is < 1 or > 8 || Row(a.Y) == Row(b.Y))
                        {
                            Info(Tr("空心节点共用总时长，按路径长度定位。在按键位视图上下拖动可换键。"));
                            return;
                        }
                        if (note.Decoration != null)
                        {
                            var shared = AlphaNotation.Steps(note).ElementAt(join.SharedStep);
                            Change([note], [note.At(shared.Rewrite(token, end:end.ToString()))], Tr("调整连续星星中间键位"));
                            return;
                        }
                        var part = SlideEditing.Steps(token)[join.SharedStep];
                        token = SlideEditing.Edit(token, part, part.Shape, end, part.Turn, part.Suffix);
                        Change([note], [note.At(token)], Tr("调整连续星星中间键位"));
                        return;
                    }
                    int index = g.Hit!.Value.Segment;
                    var segment = note.Branches.SelectMany(b => b.Segments).ElementAt(index);
                    if (!drag) { Seek((double)segment.EndSeconds); return; }
                    if (note.Decoration != null)
                    {
                        var part = AlphaNotation.Steps(note).Where(x => x.Data.Duration.Length > 0).ElementAt(index);
                        string? alphaLength = null;
                        if (!g.OnField && Math.Abs(a.X - b.X) > 3)
                        {
                            decimal seconds = Chart.Tempo.SecondsAt(finish) - segment.StartSeconds;
                            if (seconds <= 0) throw new ArgumentException(Tr("请将终点拖到等待或上段结束之后。"));
                            var path = note.Branches[part.Branch];
                            alphaLength = "[" + (path.Segments[0] == segment ? Num(path.WaitSeconds) + "##" : "#") + Num(seconds) + "]";
                        }
                        string? alphaEnd = g.OnField ? Local(b).Length >= 392 ? end.ToString() : ZoneAt(Local(b))
                            : !Types && Row(b.Y) is >= 1 and <= 8 && Row(a.Y) != Row(b.Y) ? end.ToString() : null;
                        Change([note], [note.At(part.Rewrite(token, end:alphaEnd, time:alphaLength))], Tr("调整终点"));
                        return;
                    }
                    var step = SlideEditing.Steps(token).Where(s => s.Suffix.Contains('[')).ElementAt(index);
                    string time = step.Suffix;
                    if (!g.OnField && Math.Abs(a.X - b.X) > 3)
                    {
                        decimal duration = Chart.Tempo.SecondsAt(finish) - segment.StartSeconds;
                        if (duration <= 0) throw new ArgumentException(Tr("请将终点拖到等待或上段结束之后。"));
                        var branch = note.Branches[step.Branch];
                        var bpm = Chart.Tempo.BpmAt(note.Beat);
                        time = Notation.Length(Notation.Beats(duration * bpm / 60));
                        if (branch.Segments[0] == segment && Math.Abs(branch.WaitSeconds * bpm - 60) > .000001m)
                            time = "[" + Num(branch.WaitSeconds) + "##" + time[1..];
                        if (step.Suffix.Contains('b')) time += "b";
                    }
                    int key = g.OnField || !Types && Row(b.Y) is >= 1 and <= 8 ? end : step.End;
                    token = SlideEditing.Edit(token, step, step.Shape, key, step.Turn, time);
                }
                else if (!drag) { Seek((double)note.EndSeconds); return; }
                else if (!g.OnField)
                {
                    decimal beats = (Chart.Tempo.SecondsAt(finish) - note.TimeSeconds) * Chart.Tempo.BpmAt(note.Beat) / 60;
                    token = NoteActions.WithDuration(note, Math.Round(beats, 6));
                }
                Change([note], [note.At(token)], Tr("调整终点"));
                return;
        }
    }
    private bool BrowsingTimeline => _gesture is { Mode: Drag.Scrub or Drag.Pan };

    private void CancelGesture()
    {
        StopPressDelay();
        var active = _gesture;
        _gesture = null; _star = null; _hold = null; _noise = null;
        _alphaStart = null; _alphaNodes.Clear();
        if (_chain != null)
        {
            _chain = null;
            ToolLabel.Text = _names[(int)_tool];
            RefreshInspector();
        }
        active?.Pointer.Capture(null);
        Redraw();
    }
    private void StepCursor(int sign)
    {
        var beat = sign < 0 ? CursorBeat - Step : CursorBeat + Step;
        Seek(At(beat.CompareTo(default) < 0 ? default : beat));
    }
}
