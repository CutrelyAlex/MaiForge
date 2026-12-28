// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private const int PerformanceLane = 16, EventLane = 17, MotionLane = 18, StyleLane = 19,
        CameraLane = 20, TextLane = 21, FilterLane = 22, NoiseLane = 23, MediaLane = 24;
    private readonly Dictionary<int, AlphaEvent[]> _alphaEvents = [];
    private AlphaEvent? _alphaSelection;
    private string? _alphaCopy;
    private int _alphaStream;
    private int WriteLayer => Doc.MajdataAlpha ? _alphaStream : 0;
    private string? _streamDifficulty;
    private string[] _streamNames = [];
    private bool _updatingStreams;
    private string MainStreamLabel => LocalizedAlpha("主流", "Main", "メイン");

    private decimal WriteBpm(Beat start)
    {
        if (WriteLayer == 0) return Chart.Tempo.BpmAt(start);
        var map = Chart.Layer(WriteLayer).Tempo;
        return map.BpmAt(Notation.Beats(Math.Max(0, map.BeatAtSeconds(Chart.Tempo.SecondsAt(start)))));
    }

    private void RefreshWriteStream()
    {
        AlphaLaneJumps.IsVisible = AlphaStreams.IsVisible = Doc.MajdataAlpha;
        if (!Doc.MajdataAlpha) return;
        JumpNotes.Content = LocalizedAlpha("↑ 音符", "↑ Notes", "↑ ノーツ");
        JumpCues.Content = LocalizedAlpha("↓ 演出", "↓ Cues", "↓ 演出");
        ToolTip.SetTip(JumpNotes, LocalizedAlpha("跳到音符轨道", "Jump to note tracks", "ノーツトラックへ移動"));
        ToolTip.SetTip(JumpCues, LocalizedAlpha("跳到演出轨道", "Jump to cue tracks", "演出トラックへ移動"));
        _updatingStreams = true;
        try
        {
            if (_streamNames.Length != Chart.Layers.Count + 1 || _streamNames[0] != MainStreamLabel)
            {
                _streamNames = [MainStreamLabel, ..Enumerable.Range(1, Chart.Layers.Count).Select(i => "@ " + i)];
                WriteStream.ItemsSource = _streamNames;
            }
            WriteStream.SelectedIndex = _alphaStream;
            ToolTip.SetTip(WriteStream, LocalizedAlpha("写入音符流", "Write to stream", "入力先ストリーム") +
                "  ·  " + _streamNames[_alphaStream] + "  ·  " + Clock((double)Chart.Layer(_alphaStream).Tempo.SecondsAt(default)));
            AddStream.IsEnabled = !_locked.Contains(EventLane);
            ToolTip.SetTip(AddStream, LocalizedAlpha("在播放头新建叠加流", "New overlay stream at playhead", "再生位置に重ねストリームを追加"));
        }
        finally { _updatingStreams = false; }
    }

    private void SetWriteStream(int stream)
    {
        if (!Doc.MajdataAlpha || stream < 0 || stream > Chart.Layers.Count || _alphaStream == stream) return;
        CancelGesture();
        _alphaStream = stream;
        RefreshWriteStream();
        RefreshInspector();
    }

    private int OverlayIndex(AlphaEvent item) => Chart.Layers.ToList()
        .FindIndex(l => l.BodySpan.Start > item.Span.Start && l.BodySpan.End <= item.Span.End) + 1;

    private static string LocalizedAlpha(string zh, string en, string ja) => Language switch
        { "en-US" or "en" => en, "ja-JP" or "ja" => ja, _ => zh };
    private static string AlphaLaneName(int lane) => lane switch
    {
        PerformanceLane => LocalizedAlpha("演出音符", "Visual", "演出ノーツ"),
        EventLane => LocalizedAlpha("事件", "Events", "イベント"),
        MotionLane => LocalizedAlpha("运动", "Motion", "モーション"),
        StyleLane => LocalizedAlpha("外观", "Style", "外観"),
        CameraLane => LocalizedAlpha("镜头", "Camera", "カメラ"),
        TextLane => LocalizedAlpha("字幕", "Text", "字幕"),
        FilterLane => LocalizedAlpha("滤镜", "Effects", "エフェクト"),
        NoiseLane => LocalizedAlpha("噪域", "Noise", "ノイズ"),
        >= FirstClipLane and <= LastClipLane => ClipName(lane),
        _ => LocalizedAlpha("媒体", "Media", "メディア")
    };
    private static int AlphaLane(string name) => name switch
    {
        "TEXT" => TextLane, "NOISE" => NoiseLane,
        "ZOOM" or "MOVE" or "ROTATE" or "FLIP" or "SHAKE" => CameraLane,
        "AUDIO" or "PVOVERLAY" => MediaLane,
        "SV" or "HS" or "SPAWN" or "SPAWNMODE" or "BOUNCE" or "DESTROY" => MotionLane,
        "COLOR" or "COLORV" or "ALPHA" or "ALPHAV" or "SIZE" or "SIZEV" or "ANGLE" or "ANGLEV" => StyleLane,
        _ => AlphaCommandGrammar.TryFind(name, out var command) &&
             command?.category == AlphaCommandCategory.Filter ? FilterLane : EventLane
    };
    private static uint LaneTint(int lane) => lane switch
    {
        EventLane => 0xB3A4F1, MotionLane => 0x79BAEF, StyleLane => 0xFAA878, CameraLane => 0x77D3C6,
        TextLane => 0xF5CE84, FilterLane => 0xC69DEB, NoiseLane => 0xF6949F, _ => 0x8ACEA5
    };
    private static bool PerformanceNote(SimaiNote n) => n.Decoration != null && (n.Carrier || n.IsFake);
    private void ArrangeAlphaLanes()
    {
        _alphaEvents.Clear();
        _alphaStart = null;
        if (_streamDifficulty != _id) { _streamDifficulty = _id; _alphaStream = 0; }
        if (!Chart.MajdataAlpha)
        {
            _clipSelection = _clipCopy = null;
            _alphaStream = 0;
            _alphaTool = _alphaCopy = null;
            return;
        }
        if (_alphaStream > Chart.Layers.Count) _alphaStream = 0;
        _rows.Add(PerformanceLane);
        foreach (var note in Chart.Notes.Where(PerformanceNote)) _assigned[note.Id] = _rows.Count;
        for (int lane = EventLane; lane <= MediaLane; lane++) _rows.Add(lane);
        if (_editor.Sheet is { } sheet)
            foreach (var lane in sheet.Clips.Select(ClipLane).Distinct().Order()) _rows.Add(lane);
        foreach (var group in Chart.Events.GroupBy(e => AlphaLane(e.Name)))
            _alphaEvents[group.Key] = group.OrderBy(e => e.Seconds).ToArray();
    }

    private static int LabelWidth(string label) => label.Sum(ch => ch > 127 ? 12 : 7);
    private static int EventIndex(AlphaEvent[] items, double time)
    {
        int lo = 0, hi = items.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if ((double)items[mid].Seconds < time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private void DrawAlphaLanes(Ink d, float width, float height)
    {
        DrawClips(d, width, height);
        if (_preparingCue is { } cue && !_hidden.Contains(cue.Lane))
        {
            float cx = X(cue.Time), cy = Y(_rows.IndexOf(cue.Lane) + 1);
            d.Box(cx - 2, cy - 9, 34, 18, 0xA0000000 | LaneTint(cue.Lane), 4);
            d.Label("…", new(cx + 12, cy), 12, 0xFFFFFF);
        }
        foreach (var (lane, items) in _alphaEvents)
        {
            if (_hidden.Contains(lane)) continue;
            float y = Y(_rows.IndexOf(lane) + 1);
            if (y + RowHeight / 2 < Top || y - RowHeight / 2 > height) continue;
            int i = EventIndex(items, Time(Gutter - 80));
            while (i < items.Length)
            {
                var item = items[i];
                float x = X((double)item.Seconds);
                if (x > width + 8) break;
                int first = i++;
                while (i < items.Length && items[i].Seconds == item.Seconds) i++;
                bool selected = _alphaSelection is { } sel && sel.Seconds == item.Seconds && AlphaLane(sel.Name) == lane;
                if (selected) item = _alphaSelection!;
                uint tint = selected ? 0xFFE3A9 : LaneTint(lane);
                if (selected && _gesture is { Mode: Drag.AlphaEvent } g && Math.Abs(g.To.X - g.From.X) > 4)
                {
                    float target = X(At(SnapAt(g.ToTime(g.To.X))));
                    d.Line(new(x, y), new(target, y), tint, 1.5f);
                    x = target;
                }
                float room = i == items.Length ? width - x : X((double)items[i].Seconds) - x - 4;
                string label = item.Name switch { "@OVERLAY" => "@", "@DIRECTIVE" => "#", "NOISE" => item.Value.Split('[')[0], _ => CueName(item.Name) };
                if (i - first > 1) label += " ×" + (i - first);
                float h = Math.Min(21, RowHeight - 3);
                if (room >= 25)
                {
                    float w = Math.Min(room, LabelWidth(label) + 17);
                    d.Box(x - 3, y - h / 2, w, h, selected ? tint : 0x65000000 | tint, 4);
                    d.C.Save();
                    d.C.ClipRect(new(x + 2, y - h / 2, x + w - 4, y + h / 2));
                    d.Label(label, new(x + 5, y), Math.Min(11, h - 1), selected ? 0x202327 : Palette.Rgb(Palette.Text), SKTextAlign.Left);
                    d.C.Restore();
                }
                d.Box(x - 2, y - h / 2, 4, h, tint, 1.5f);
            }
        }
    }

    private AlphaStyle TrackStyle(SimaiNote n, string type, bool broken, double at, bool branchMine = false)
    {
        if (n.Mine || branchMine) return AlphaStyle.Normal with { Rgb = 0x939393, Strength = 1 };
        if (_scene.Alpha is not { } alpha) return AlphaStyle.Normal;
        double appearance = type == "slide"
            ? alpha.SlideFade(n, at, _display.StarSeconds).Item1
            : alpha.Motion(n, at, (float)_display.Speed, (float)_display.TouchSpeed).Appearance;
        var value = alpha.Style(n, type, broken, at, appearance, false);
        return AlphaStyle.Normal with { Rgb = value.Rgb, Strength = value.Strength };
    }

    private static void DrawAlphaBadge(Ink d, SimaiNote note, float x, float end, float y, float r)
    {
        if (note.Carrier) d.Line(new(x, y), new(end, y), 0x94A6CE, 2.5f);
        if (note.IsDKey) d.Label("d", new(x + r + 5, y), 10, 0xF5C284);
        if (note.Decoration is { Skin.Length: > 0 }) d.Box(x-2, y-r-1, 4, 4, 0xA1E9DC, 1);
        if (note.IsFakeHead || note.IsFakeSlide)
            d.Ring(new(x, y), r + 2, 0xBBACF5, 1);
    }

    private bool PressAlphaLane(Point p, PointerPressedEventArgs e, bool right)
    {
        int row = Row(p.Y);
        if (p.Y < Top || row < 1 || row > Rows || _rows[row - 1] is not (>= EventLane and <= LastClipLane) ||
            p.X < Gutter && p.X > 73) return false;
        int lane = _rows[row - 1];
        if (lane >= FirstClipLane) return PressClipLane(lane, p, e, right);
        if (_locked.Contains(lane) || _hidden.Contains(lane)) return true;
        BeforeEdit();
        if (p.X >= Gutter && _alphaEvents.TryGetValue(lane, out var items))
        {
            int i = EventIndex(items, Time(p.X + 4)) - 1;
            if (i >= 0)
            {
                var item = items[i];
                float dist = (float)p.X - X((double)item.Seconds);
                if (dist < Math.Max(10, LabelWidth(CueName(item.Name)) + 14))
                {
                    int start = EventIndex(items, (double)item.Seconds);
                    if (_alphaSelection is { } current && current.Seconds == item.Seconds && AlphaLane(current.Name) == lane)
                    {
                        int next = Array.IndexOf(items, current, start, i - start + 1) + 1;
                        item = right ? current : items[next > i ? start : next];
                    }
                    else item = items[start];
                    if (item.Name.StartsWith('@'))
                    {
                        if (item.Name == "@OVERLAY")
                            SetWriteStream(OverlayIndex(item));
                        RevealAlpha(item.Span);
                        return true;
                    }
                    if (right || _tool == Tool.Erase) { UpdateAlphaEvent(item, null); return true; }
                    SelectEvent(item);
                    _gesture = new(Drag.AlphaEvent, false, p, e.KeyModifiers, 0, null, _origin, _editor.Revision, e.Pointer, false)
                        { PixelsPerSecond = _pps };
                    e.Pointer.Capture(Timeline);
                    return true;
                }
            }
        }
        if (!right) OpenAlphaTools(lane, p.X < Gutter ? CursorBeat : SnapAt(Time(p.X)), Timeline);
        return true;
    }

    private void RevealAlphaRow(int row)
    {
        if (row < 1 || row > Rows || !Timeline.IsVisible) return;
        double min = Top + RowHeight / 2, max = Timeline.Bounds.Height - RowHeight / 2;
        if (max < min) return;
        double y = Y(row);
        if (y >= min && y <= max) return;
        // Leave room around a selected cue for its adjacent tracks.
        LaneScroll.Value = Math.Clamp(LaneScroll.Value + y - (min + max) / 2, 0, LaneScroll.Maximum);
    }

    private void SelectEvent(AlphaEvent item) => FocusEvent(item, true);

    private void FocusEvent(AlphaEvent item, bool highlight)
    {
        _editor.SelectMany([]);
        SyncSelection();
        _alphaSelection = item;
        RevealAlphaRow(_rows.IndexOf(AlphaLane(item.Name)) + 1);
        _alphaTool = _alphaStart = null;
        SelectTab(0);
        RefreshHeader();
        Seek((double)item.Seconds, false);
        if (highlight && _showCode && !_pendingText && !Drafts.ContainsKey(_id))
            HighlightAlpha(item.Span);
        Redraw();
    }
    private (int Lane, double Time)? _preparingCue;
    private Action? _deferredCode;

    private void FlushDeferredCode(bool apply = true)
    {
        if (_deferredCode is not { } sync) return;
        _deferredCode = null;
        Code.IsReadOnly = false;
        if (apply) sync();
    }

    private void EditCue(Func<SimaiDocument, SimaiDifficulty, (SimaiDocument Document, int Index)> edit,
        string description, int lane, double time)
    {
        var doc = Doc;
        var chart = SourceChart;
        if (doc.Text.Length < 80000 && chart.Notes.Count < 2000 && chart.Events.Count < 500)
        {
            ApplyEvent(edit(doc, chart), description);
            return;
        }
        if (_preparingCue != null) throw new InvalidOperationException(Tr("正在解析…"));
        _preparingCue = (lane, time);
        Timeline.InvalidateVisual();
        Info(Tr("正在解析…"));
        var editor = _editor;
        var revision = editor.Revision;
        var display = _display;
        _ = Prepare();

        async Task Prepare()
        {
            try
            {
                var (result, scene, text) = await Task.Run(() =>
                {
                    var result = edit(doc, chart);
                    var target = result.Document.Difficulties.Single(c => c.Id == chart.Id);
                    var scene = new Scene(target);
                    scene.Visible(time, display);
                    return (result, scene, result.Document.Text[target.BodySpan.Start..target.BodySpan.End]);
                });
                if (editor != _editor || _id != chart.Id || !ReferenceEquals(doc, Doc) || editor.Revision != revision ||
                    _pendingText || Drafts.ContainsKey(_id) || _locked.Contains(lane) || _closeAllowed || _busy || _gesture != null)
                {
                    if (editor == _editor) Error(LocalizedAlpha("工程已变化，请重新放置。", "Project changed. Place again.", "譜面が変更されました。再配置してください。"));
                    return;
                }
                ApplyEvent(result, description, scene, text);
            }
            catch (Exception ex) { Error(ex.Message); }
            finally { _preparingCue = null; Timeline.InvalidateVisual(); }
        }
    }

    private void ApplyEvent((SimaiDocument Document, int Index) result, string description, Scene? prepared = null, string? text = null)
    {
        if (!_editor.Apply(result.Document, [], description)) return;
        _draftRedo = null;
        Reload(followCursor:false, prepared:prepared);
        var item = Chart.Events.FirstOrDefault(e => e.Span.Start == result.Index);
        if (item != null)
        {
            if (item.Name == "@OVERLAY") SetWriteStream(OverlayIndex(item));
            else if (!item.Name.StartsWith('@')) FocusEvent(item, prepared == null);
        }
        if (prepared != null)
        {
            // Let the new scene and cue paint before Avalonia reflows the text editor.
            Code.IsReadOnly = true;
            _deferredCode = () =>
            {
                if (!ReferenceEquals(Doc, result.Document) || SourceChart != prepared.Chart) return;
                _sync = true;
                try { Code.Text = text; }
                finally { _sync = false; }
                if (item != null && _alphaSelection == item && _showCode) HighlightAlpha(item.Span);
                else Highlight();
                UpdateCaret();
            };
            Avalonia.Threading.Dispatcher.UIThread.Post(() => FlushDeferredCode(), Avalonia.Threading.DispatcherPriority.Background);
        }
        Info(description);
    }
    private void UpdateAlphaEvent(AlphaEvent item, string? value, Beat? at = null, int? stream = null)
    {
        BeforeEdit();
        if (_locked.Contains(AlphaLane(item.Name))) throw new InvalidOperationException(Tr("目标轨道已锁定。"));
        EditCue((doc, chart) => ChartEdit.EditEvent(doc, chart, item, value, at, stream),
            value == null ? Tr("删除选区") : Tr("修改属性"), AlphaLane(item.Name), at is { } target ? At(target) : (double)item.Seconds);
    }
    private void InsertAlphaCommand(string command, Beat? at = null, int? stream = null)
    {
        BeforeEdit();
        Beat beat = at ?? CursorBeat;
        int layer = stream ?? _alphaStream;
        EditCue((doc, chart) => ChartEdit.InsertAlpha(doc, chart, beat, command, layer),
            Tr("插入演出指令"), AlphaLaneNameOf(command), At(beat));
    }
    private void OpenAlphaTools() => OpenAlphaTools(null, CursorBeat, AlphaTools);
    private void OpenAlphaTools(int? only, Beat at, Control anchor, int? preferredStream = null)
    {
        BeforeEdit();
        if (!Doc.MajdataAlpha) return;
        var menu = new ContextMenu();
        for (int lane = EventLane; lane <= MediaLane; lane++)
        {
            if (only != null && only != lane) continue;
            var group = new MenuItem { Header = AlphaLaneName(lane) };
            var list = only == null ? group.Items : menu.Items;
            void AddCommand(string label, string command, int? stream = null)
            {
                stream ??= preferredStream;
                var button = new MenuItem { Header = CueName(label), IsEnabled = !_locked.Contains(AlphaLaneNameOf(command)) };
                ToolTip.SetTip(button, command.StartsWith('<') ? CueHelp(label) + "\n" + command : command);
                if (label is "AUDIO" or "PVOVERLAY")
                    button.Click += (_, _) => Run(async () =>
                    {
                        var root = AlphaRoot ?? throw new InvalidOperationException(LocalizedAlpha("请先保存工程。", "Save the project first.", "先に保存してください。"));
                        var doc = Doc;
                        int target = stream ?? _alphaStream;
                        var path = await ChooseFile(Tr("选择文件…"), label == "AUDIO" ? [".wav",".ogg",".mp3"] : [".png",".jpg",".jpeg",".mp4"]);
                        if (path == null || doc != Doc || root != AlphaRoot) return;
                        var file = await AlphaAssets.ImportAsync(root, path);
                        if (doc == Doc && root == AlphaRoot)
                            InsertAlphaCommand($"<{label}*(True,{file})>", at, target);
                    });
                else button.Click += (_, _) => Guard(() => InsertAlphaCommand(command, at, stream));
                list.Add(button);
            }
            if (lane == EventLane) AddCommand(Tr("叠加流"), "@*{8},*@", 0);
            if (lane == MediaLane)
            {
                for (int id = FirstClipLane; id <= LastClipLane; ++id)
                {
                    int target = id;
                    var clip = new MenuItem { Header = "＋ " + ClipName(id), IsEnabled = !_locked.Contains(id) };
                    clip.Click += (_, _) => Run(() => AddClip(target, At(at)));
                    list.Add(clip);
                }
                list.Add(new Separator());
            }
            if (lane == NoiseLane) AddCommand(AlphaLaneName(lane), "XC[4:1]");
            foreach (var desc in AlphaCommandGrammar.Commands.Where(c => AlphaLane(c.name) == lane))
            {
                string command = AlphaCommandExamples.Examples(desc.name).Split(" / ")[0];
                if (command.Length > 0) AddCommand(desc.name, command);
            }
            if (only == null) menu.Items.Add(group);
        }
        menu.Open(anchor);
    }
    private static int AlphaLaneNameOf(string command) =>
        command.StartsWith('@') ? EventLane : command.StartsWith('X') ? NoiseLane : AlphaLane(command[1..command.IndexOf('*')]);
}
