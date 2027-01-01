// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MaiForge.Core;
using MaiForge.Simai;
using Transform = MaiForge.Simai.Transform;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private static TextBlock Label(string text, double size = 13, IBrush? color = null) =>
        new()
        {
            Text = text,
            FontSize = size,
            Foreground = color ?? Palette.Secondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None
        };
    private Button Btn(string name, Action action, bool primary = false)
    {
        var btn = new Button { Content = name, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(5, 4) };
        if (primary) btn.Classes.Add("primary");
        btn.Click += (_, _) => Guard(action);
        return btn;
    }
    private static Grid Pair(Control left, Control right, string columns = "*,*")
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), ColumnSpacing = 6 };
        Grid.SetColumn(right, 1);
        row.Children.Add(left); row.Children.Add(right);
        return row;
    }
    private static Grid RowOf(string label, Control content) => Pair(Label(label), content, "72,*");
    private static string[] ShapeNames => [Tr("直线   −"), Tr("圆弧   >"), Tr("圆弧   <"), Tr("短弧   ^"), Tr("折线   v"), Tr("绕圈   p"), Tr("绕圈   q"),
            Tr("大绕圈   pp"), Tr("大绕圈   qq"), Tr("闪电   s"), Tr("闪电   z"), Tr("扇形   w"), Tr("折返   V")];
    private static ComboBox Choice(string[] values, int selected = 0)
    {
        var box = new ComboBox { ItemsSource = values, SelectedIndex = Math.Max(0, selected), HorizontalAlignment = HorizontalAlignment.Stretch };
        return box;
    }
    private void SelectTab(int index)
    {
        if (_chain != null && index != 0) CancelGesture();
        if (_preview) SetPreview(false);
        if (index == 2 && _tab == 2 && _projectInputs != null)
        {
            // Reselecting the open project tab must not discard pending inputs.
            Project.IsChecked = true;
            return;
        }
        _tab = index;
        Properties.IsChecked = index == 0; Batch.IsChecked = index == 1; Project.IsChecked = index == 2;
        InspectorScroll.Offset = default;
        RefreshInspector(index == 1);
    }
    private void Add(params Control[] controls)
    {
        foreach (var c in controls) Inspector.Children.Add(c);
    }
    private void TitleRow(string text) => Add(Label(text, 15, Palette.Text),
        new Border { Height = 1, Background = Palette.Line });
    private TextBox Input(string label, string? value, bool stepper = false, bool duration = false)
    {
        var box = new TextBox { Text = value ?? "" };
        Avalonia.Automation.AutomationProperties.SetName(box, label);
        Add(RowOf(label, stepper ? WithSteps(box, label, duration) : box));
        return box;
    }
    private int _inspectorDepth;
    private bool _inspectorPending, _batchRequested;

    // Commit the last tab and selection in the same input turn. Nested tool
    // changes and document loads must not build intermediate control trees.
    private readonly struct InspectorUpdate : IDisposable
    {
        private readonly MainWindow _owner;
        internal InspectorUpdate(MainWindow owner)
        {
            _owner = owner;
            owner._inspectorDepth++;
        }

        public void Dispose()
        {
            if (--_owner._inspectorDepth == 0) _owner.FlushInspector();
        }
    }

    private void FlushInspector()
    {
        if (_inspectorPending && _inspectorDepth == 0 && InspectorPane.IsVisible)
            RefreshInspector(_batchRequested);
    }

    private void RefreshInspector(bool explicitBatch = false)
    {
        // Keep the live drawing controls and their pending text when the active tab is reselected.
        if (_applyingProperty || _chain?.Preview.Parent != null) return;
        _batchRequested = explicitBatch;
        _inspectorPending = _inspectorDepth != 0 || !InspectorPane.IsVisible;
        if (_inspectorPending) return;
        _pickPath = null;
        ClearShapePreview();
        _projectInputs = null;
        _songSummary = null;
        _songArt = null;
        _updateVideoPanel = null;
        Inspector.Children.Clear();
        InspectorFooter.Child = null;
        InspectorFooter.IsVisible = false;
        Properties.IsVisible = _clipSelection != null || _alphaSelection != null || _alphaTool != null || _videoSelection != null || _selected.Count > 0 || _tool is not (Tool.Select or Tool.Pan or Tool.Erase);
        if (_chain != null) { ChainPanel(_chain); return; }
        if (!explicitBatch && !Properties.IsVisible)
        {
            if (_tab != 2) InspectorScroll.Offset = default;
            _tab = 2;
            Properties.IsChecked = Batch.IsChecked = false;
            Project.IsChecked = true;
        }
        if (_tab == 1) { BatchPanel(); return; }
        if (_tab == 2) { SongPanel(); return; }
        if (NoiseSelection) { NoisePanel(_alphaSelection!); return; }
        if (CueCount > 1) { CueSelectionPanel(); return; }
        if (_clipSelection is { } clip) { ClipPanel(clip); return; }
        if (_alphaSelection is { } selectedEvent) { AlphaEventPanel(selectedEvent); return; }
        if (_videoSelection is { } video) { VideoPanel(video); return; }
        var items = Selection;
        if (items.Length > 1)
        {
            BatchPanel();
            return;
        }
        var n = items.FirstOrDefault();
        if (Doc.MajdataAlpha && n == null && _alphaTool != null) { AlphaToolPanel(); return; }
        if (n != null && (Notation.IsSlide(n) || n.Carrier)) { SegmentPanel(n); LinkedSourcePanel(n); return; }
        if (n?.Decoration != null) { AlphaNotePanel(n); LinkedSourcePanel(n); return; }
        if (n != null)
        {
            Add(Pair(ToolIcons.Create(NoteTool(n.Kind), _art), Pair(Label(n.Kind.ToString(),15,Palette.Text),
                LocateSource(n.Span)), "24,*"), MarkerButtons(n));
            void Edit(string token) => Change([n], [n.At(token)], Tr("修改属性"));
            var zone = Notation.Zone(n);
            if (Notation.Key(n) == 0)
                Add(RowOf(Tr("触区"),SelectOption(FieldGeometry.Zones,Array.IndexOf(FieldGeometry.Zones,zone),
                    i => Edit(FieldGeometry.Zones[i] + n.Token[zone.Length..]))));
            else Add(RowOf(Tr("键位"), KeyGrid(Notation.Key(n), i => Edit(i + n.Token[1..]))));
            Add(RowOf(Tr("起拍"), CommitBox(Num(n.SlotBeat.ToDecimal()), text =>
                Change([n], [n.Position() with { Beat = ChartEdit.Snap(Number(text),Step) }], Tr("修改属性")))));
            if (n.HoldLength is { } hold)
            {
                decimal bpm = Chart.Tempo.BpmAt(n.Beat);
                int open = n.Token.IndexOf('[');
                string time = open < 0 ? "" : n.Token[open..(n.Token.IndexOf(']')+1)];
                Add(RowOf(Tr("时长"),HoldTime(n,hold,time,bpm,Edit)));
            }
            if (n.Kind == SimaiNoteKind.Tap) Add(Btn(Tr("切换星形 Tap"), () => Flags(NoteFlags.Star)));
            LinkedSourcePanel(n);
            return;
        }

        bool slide = _tool is Tool.Slide or Tool.Wifi;
        Add(Label(Tr("放置  ") + _names[(int)_tool], 15, Palette.Text), Rule());
        if (_tool == Tool.Slide)
        {
            var chain = Btn(_shortcuts.Caption(Shortcut.Chain, Tr("连续绘制"), "    "), StartChain);
            chain.Tag = Shortcut.Chain;
            Add(chain, Label(Tr("按住 D 在框体手绘形状。"), 11));
        }
        if (_tool is Tool.Touch or Tool.TouchHold)
            Add(RowOf(Tr("触区"), SelectOption(FieldGeometry.Zones, Array.IndexOf(FieldGeometry.Zones,_zone), i => _zone = FieldGeometry.Zones[i])));
        else Add(RowOf(slide ? Tr("起点") : Tr("键位"), KeyGrid(_key,i => _key = i)));
        var tempo = WriteBpm(CursorBeat);
        if (slide)
        {
            string shape = _tool == Tool.Wifi ? "w" : _shape;
            var path = Choice(ShapeNames, Array.IndexOf(Notation.Shapes,shape));
            int StartKey() => _star?.Key ?? _key;
            string Tail(string candidate) => Notation.Path(StartKey(), candidate, _endKey, _turn);
            WireShapePreview(path, Notation.Shapes, (candidate, fan) => KeyPreview(StartKey(), Tail(candidate), fan),
                candidate => Tail(candidate), () => (StartKey(), _endKey, _turn));
            var turn = RowOf(Tr("V 折点"),KeyGrid(_turn,i => _turn = i));
            turn.IsVisible = shape == "V";
            path.SelectionChanged += (_, _) =>
            {
                if (path.SelectedIndex < 0) return;
                _shape = Notation.Shapes[path.SelectedIndex];
                turn.IsVisible = _shape == "V";
                if (_tool == Tool.Wifi && _shape != "w") SetTool(Tool.Slide);
            };
            Add(RowOf(Tr("终点"), KeyGrid(_endKey,i => _endKey = i)),RowOf(Tr("形状"),path), turn,
                RowOf(Tr("等待"), TimeField(BeatLength(_wait,tempo),tempo,t => _wait = t.Beats)));
        }
        if (_tool == Tool.TouchHold)
            Add(RowOf(Tr("时长"),TimeField(BeatLength(TouchHoldLength,tempo),tempo,t =>
            {
                _instantTouchHold = t.Beats == default;
                if (!_instantTouchHold) _length = t.Beats;
            })));
        else if (slide || _tool == Tool.Hold)
            Add(RowOf(Tr("时长"),TimeField(BeatLength(_length,tempo),tempo,t => _length = t.Beats,!slide)));
        var advance = InstantSwitch("advance-grid", Tr("放置后前进一格"), _advance);
        if (_tool == Tool.Tap) Add(Label(Tr("拖动调整落点，按住 Shift 拖动可连续铺 Tap。"), 12));
        if (_tool == Tool.Touch) Add(Label(Tr("拖动调整落点，按住 Shift 拖动可连续铺 Touch。"), 12));
        advance.IsCheckedChanged += (_, _) => _advance = advance.IsChecked == true;
        Add(advance, Btn(Tr("在播放头放置"), () => Place(_tool, CursorBeat, _key, _zone, Modifiers(HeldModifiers), _endKey), true));
    }

    private Grid MarkerButtons(SimaiNote n)
    {
        bool slide = Notation.IsSlide(n);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(slide && Notation.Key(n) == 0 ? "*,*,*,*" : slide || Notation.Key(n) == 0 ? "*,*,*" : "*,*"), ColumnSpacing = 4 };
        void Icon(NoteFlags flag, string title, string path, string key, IBrush accent)
        {
            bool on = Notation.Flags(n.Token).HasFlag(flag);
            var color = on ? accent : Palette.Muted;
            var btn = Btn("", () => Flags(flag));
            btn.Padding = new Thickness(2, 4);
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Center };
            var icon = new Avalonia.Controls.Shapes.Path
            {
                Width = 17,
                Height = 17,
                Stretch = Stretch.Uniform,
                Stroke = color,
                StrokeThickness = 1.4,
                Fill = on ? color : Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                Data = Geometry.Parse(path)
            };
            content.Children.Add(icon);
            var caption = Label(title, 11, on ? accent : Palette.Secondary);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            content.Children.Add(caption);
            btn.Content = content;
            if (on) { btn.BorderBrush = color; btn.Background = Palette.Tint; }
            string hint = $"{title}   {key}    ·    {(on ? Tr("已启用，点击移除") : Tr("点击添加"))}";
            ToolTip.SetTip(btn, hint);
            Avalonia.Automation.AutomationProperties.SetName(btn, hint);
            Grid.SetColumn(btn, grid.Children.Count);
            grid.Children.Add(btn);
        }
        Icon(NoteFlags.Break, Tr("绝赞"), ToolIcons.Break, "B", Palette.Orange);
        Icon(NoteFlags.Ex, Tr("保护套"), ToolIcons.Ex, "X", Palette.Aqua);
        if (Notation.Key(n) == 0) Icon(NoteFlags.Firework, Tr("烟花"), ToolIcons.Firework, "F", Palette.Warning);
        if (slide) Icon(NoteFlags.SlideBreak, Tr("星星绝赞"), "M12 1L15 8L23 9L17 15L19 23L12 19L5 23L7 15L1 9L9 8Z", "S", Palette.Warning);
        return grid;
    }

    private int _batchGroup;

    private static Grid Heading(string title) => Pair(Label(title, 12, Palette.Accent),
        new Border { Background = Palette.Line, Height = 1, VerticalAlignment = VerticalAlignment.Center }, "Auto,*");

    private void BatchTabs(params (string Name, StackPanel Panel)[] groups)
    {
        var tabs = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 5 };
        Add(tabs);
        void Activate(int index)
        {
            _batchGroup = index;
            for (int i = 0; i < groups.Length; i++)
            {
                ((ToggleButton)tabs.Children[i]).IsChecked = i == index;
                groups[i].Panel.IsVisible = i == index;
            }
        }
        for (int i = 0; i < groups.Length; i++)
        {
            int index = i;
            var tab = new ToggleButton
            {
                Content = groups[i].Name, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12
            };
            tab.Classes.Add("category");
            tab.Click += (_, _) => { Activate(index); InspectorScroll.Offset = default; };
            Grid.SetColumn(tab, i);
            tabs.Children.Add(tab);
            Add(groups[i].Panel);
        }
        Activate(_batchGroup);
    }
    private static StackPanel Section(params Control[] children)
    {
        var panel = new StackPanel { Spacing = 6 };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }
    private void RefreshBatch()
    {
        if (_tab == 1 || _tab == 0 && _selected.Count > 1) RefreshInspector(true);
    }

    private static Tool NoteTool(SimaiNoteKind kind) => kind switch
    {
        SimaiNoteKind.Tap => Tool.Tap, SimaiNoteKind.Hold => Tool.Hold,
        SimaiNoteKind.Slide => Tool.Slide, SimaiNoteKind.Wifi => Tool.Wifi,
        SimaiNoteKind.Touch => Tool.Touch, SimaiNoteKind.TouchHold => Tool.TouchHold,
        _ => Tool.Select
    };

    private void BatchPanel()
    {
        var notes = Selection;
        bool locked = notes.Any(Locked);
        var summary = Label(Fmt($"已选 {notes.Length} 个音符"), 14, Palette.Text);
        summary.FontWeight = FontWeight.SemiBold;
        if (notes.Length > 0)
            ToolTip.SetTip(summary, $"{Clock((double)notes.Min(n => n.TimeSeconds))}   —   {Clock((double)notes.Max(n => n.EndSeconds))}");
        Add(summary);
        if (notes.Length > 1)
        {
            var counts = new WrapPanel();
            foreach (var group in notes.GroupBy(n => n.Kind).OrderBy(g => g.Key))
            {
                var icon = new Viewbox { Child = ToolIcons.Create(NoteTool(group.Key), _art), Width = 15, Height = 15 };
                var count = Pair(icon, Label(group.Count().ToString(), 12), "15,Auto");
                count.Margin = new Thickness(0, 0, 10, 0);
                ToolTip.SetTip(count, _names[(int)NoteTool(group.Key)]);
                counts.Children.Add(count);
            }
            Add(counts);
        }
        if (locked) Add(Label(Tr("选区含锁定轨道，请先解锁。"), 12, Palette.Warning));
        Button Operation(string name, Action action, bool available = true, string? hint = null)
        {
            var button = Btn(name, action);
            button.Classes.Add("operation");
            button.Padding = new Thickness(2, 3);
            button.IsEnabled = notes.Length > 0 && !locked && available;
            string? tip = locked ? Tr("请先解锁选中音符所在的轨道") : notes.Length == 0 ? Tr("请先选择音符") : hint;
            if (tip != null)
            {
                ToolTip.SetTip(button, tip);
                ToolTip.SetShowOnDisabled(button, true);
            }
            return button;
        }

        var markers = Section();
        markers.Spacing = 4;
        foreach (var (flag, title) in new[] { (NoteFlags.Break, Tr("绝赞")), (NoteFlags.Ex, Tr("保护套")), (NoteFlags.SlideBreak, Tr("星星绝赞")),
            (NoteFlags.Firework, Tr("烟花")), (NoteFlags.Star, Tr("星头")), (NoteFlags.Headless, Tr("无头星")) })
        {
            var eligible = notes.Where(n => NoteActions.Supports(n, flag)).ToArray();
            bool canAdd = eligible.Any(n => !NoteActions.FullyMarked(n, flag));
            bool canRemove = eligible.Any(n => Notation.Flags(n.Token).HasFlag(flag));
            string? reason = eligible.Length != 0 ? null : flag switch
            {
                NoteFlags.Star => Tr("仅适用于 Tap"),
                NoteFlags.Firework => Tr("仅适用于 Touch 和 Touch Hold"),
                _ => Tr("请选择星星")
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("62,*,*,*"), ColumnSpacing = 4 };
            row.Children.Add(Label(title, 12, eligible.Length == 0 ? Palette.Disabled : Palette.Secondary));
            void Mark(string verb, bool enabled, Action action, string tip)
            {
                var button = Operation(verb, action, enabled, reason ?? tip);
                button.FontSize = 12;
                Avalonia.Automation.AutomationProperties.SetName(button, title + verb);
                Grid.SetColumn(button, row.Children.Count);
                row.Children.Add(button);
            }
            Mark(Tr("标记"), canAdd, () => Flags(flag, true), canAdd ? Fmt($"统一标记{title}") : Tr("已全部标记"));
            Mark(Tr("还原"), canRemove, () => Flags(flag, false), canRemove ? Fmt($"清除{title}标记") : Tr("没有可还原的标记"));
            Mark(Tr("反向"), eligible.Length != 0, () => ApplyTo(n => NoteActions.Invert(n, flag), Fmt($"反向标记 · {title}")),
                Fmt($"逐个切换{title}，已标记的还原，未标记的加上"));
            markers.Children.Add(row);
        }
        ToolTip.SetTip(markers, Tr("反向会逐个切换选中音符的标记。"));

        bool directional = notes.Any(n => n.Token[0] != 'C');
        bool simultaneous = notes.Any(n => n.Stagger != 0) || notes.GroupBy(n => n.SlotBeat).Any(g => g.Count() > 1);
        Button MapButton(string name, Transform op) => Operation(name, () => Map(op), directional, Tr("中心触区不参与旋转和镜像"));
        var position = Section(
            Heading(Tr("旋转与镜像")),
            Pair(MapButton(Tr("逆时针 45°"), Transform.Counterclockwise), MapButton(Tr("顺时针 45°"), Transform.Clockwise)),
            Pair(MapButton(Tr("左右镜像"), Transform.MirrorHorizontal), MapButton(Tr("上下镜像"), Transform.MirrorVertical)),
            Heading(Tr("时间与对齐")),
            Pair(Operation(Tr("前移一格"), () => Move(-1), notes.All(n => n.SlotBeat.CompareTo(Step) >= 0), Tr("不能移到第 0 拍前")),
                Operation(Tr("后移一格"), () => Move(1))),
            Pair(Operation(Tr("吸附网格"), () => MoveSelection(n => n.Position() with { Beat = Chart.Tempo.NearestGridBeat(Chart.Tempo.SecondsAt(n.SlotBeat), Step) }, Tr("吸附网格")),
                    notes.Any(n => Chart.Tempo.NearestGridBeat(Chart.Tempo.SecondsAt(n.SlotBeat), Step) != n.SlotBeat), Tr("按当前细分对齐最近的网格")),
                Operation(Tr("对齐播放头"), () => MoveSelection(n => n.Position() with { Beat = CursorBeat }, Tr("对齐播放头")))),
            Heading(Tr("音符转换")),
            Pair(Operation(Tr("长按转连打"), Jacks, notes.Any(n => n.HoldLength != null), Tr("选择 Hold 或 Touch Hold")),
                Operation(Tr("伪双押"), Stagger, simultaneous, Tr("选择同拍音符，或还原已有伪双押"))));
        position.Spacing = 3;

        var slides = notes.Where(Notation.IsSlide).ToArray();
        bool onlySlides = slides.Length == notes.Length && slides.Length > 0;
        bool merge = onlySlides && slides.GroupBy(n => (n.Beat, Key: Notation.Key(n))).Any(g => g.Count() > 1);
        bool split = slides.Any(n => n.Branches.Count > 1);
        bool singlePath = slides.Length > 0 && slides.All(n => n.Branches.Count == 1);
        string? connectIssue = SlideEditing.ConnectionIssue(notes);
        var paths = Section(
            Heading(Tr("方向与等待")),
            Pair(Operation(Tr("反转星星"), () => Map(Transform.Reverse), singlePath, Tr("同头星需要先拆分")),
                Operation(Tr("等待 ¼ 拍"), Quarter, singlePath && slides.All(n => n.Branches[0].Segments.Count == 1), Tr("适用于只有一个时值的单分支星星"))),
            Heading(Tr("同头分支")),
            Pair(Operation(Tr("合并同头星"), () => Merge(false), merge, Tr("选择同拍、同起点的多条星星")),
                Operation(Tr("拆分同头星"), () => Merge(true), split, Tr("选择含多个分支的同头星"))),
            Heading(Tr("连续星星")),
            Operation(Tr("合成连续星星"), () => Run(ConnectSlides), connectIssue == null, connectIssue ?? Tr("合成 FESTiVAL 连续星星")));
        BatchTabs((Tr("标记"), markers), (Tr("变换"), position), (Tr("星星"), paths));
        Add(new Border { Height = 1, Background = Palette.Line }, Operation(Tr("删除选区"), DeleteNotes));
    }
    private Grid? _songSummary;
    private StudioCanvas? _songArt;

    private void DrawJacket(Ink ink, float width, float height)
    {
        ink.C.Clear(SkiaSharp.SKColors.Transparent);
        if (_art.Background is not { } art) return;
        ink.C.Save();
        using var clip = new SkiaSharp.SKRoundRect(SkiaSharp.SKRect.Create(width, height), width * .18f);
        ink.C.ClipRoundRect(clip, antialias: true);
        Playfield.DrawBackdrop(ink.C, width, height, art);
        ink.C.Restore();
    }

    private void RefreshJacket()
    {
        SongArt.IsVisible = _art.Background != null;
        SongArt.InvalidateVisual();
        if (_songSummary != null) _songSummary.IsVisible = SongArt.IsVisible;
        _songArt?.InvalidateVisual();
    }

    private sealed record TimingChange(Action Apply, string? Error);
    private sealed record ProjectInputs(TextBox[] Fields, ComboBox Count, ComboBox Unit)
    {
        public TimingChange? Timing { get; set; }
    }
    private ProjectInputs? _projectInputs;
    private TimingChange? PendingTiming => _inspectorPending ? null : _projectInputs?.Timing;

    private void SongPanel()
    {
        _songArt = new StudioCanvas { Width = 44, Height = 44, Draw = DrawJacket, Focusable = false };
        var titleCaption = Label(Doc.Metadata.Title ?? Tr("未命名"), 16, Palette.Text);
        titleCaption.FontWeight = FontWeight.SemiBold;
        var artistCaption = Label(Doc.Metadata.Artist ?? "", 12, Palette.Muted);
        foreach (var label in new[] { titleCaption, artistCaption })
        {
            label.TextWrapping = TextWrapping.NoWrap;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        _songSummary = Pair(_songArt, Section(titleCaption, artistCaption), "44,*");
        _songSummary.IsVisible = _art.Background != null;
        Add(_songSummary);
        var title = new TextBox { Text = Doc.Metadata.Title ?? "" };
        var artist = new TextBox { Text = Doc.Metadata.Artist ?? "" };
        var level = new TextBox { Text = Chart.Level ?? "" };
        var designer = new TextBox { Text = Chart.Designer ?? "" };
        var first = new TextBox { Text = Num(Doc.Metadata.FirstBeatSeconds ?? 0) };
        var bpm = new TextBox { Text = Num(Chart.Tempo.BpmAt(default)) };
        int[] denominators = [1, 2, 4, 8, 16, 32];
        var count = Choice(Enumerable.Range(1, 32).Select(n => n.ToString()).ToArray(), _meter.Numerator - 1);
        var unit = Choice(denominators.Select(n => n.ToString()).ToArray(), Array.IndexOf(denominators, _meter.Denominator));
        Avalonia.Automation.AutomationProperties.SetName(count, Tr("每小节拍数"));
        Avalonia.Automation.AutomationProperties.SetName(unit, Tr("拍号分母"));
        var signature = Pair(Label(Tr("拍号")), Pair(count, Pair(Label("/"), unit, "7,*"), "*,1.2*"), "48,*");
        ToolTip.SetTip(signature, Tr("每小节拍数 / 每拍音符时值。应用后调整网格与节拍器，保留原有音符时间。"));
        var song = Section(RowOf(Tr("曲名"), title), RowOf(Tr("曲师"), artist), RowOf(Tr("等级"), level), RowOf(Tr("谱师"), designer));
        var timing = Section(RowOf(Tr("首拍 / 秒"), first), RowOf(Tr("起始 BPM"), bpm), signature,
            Pair(Btn(Tr("此处设首拍"), () => first.Text = Num(Math.Round((decimal)_seconds, 6))), Btn(Tr("敲击测速"), () => Run(() => TapTempo(bpm)))),
            Btn(Tr("智能对拍"), OpenRhythm),
            Btn(Tr("插入或变化变速点"), EditTempoAtCursor));
        ToolTip.SetTip(first, Tr("Shift 拖动原曲可校准所有难度的首拍。"));
        var remove = Btn(Tr("删除当前难度"), () => Run(RemoveDifficulty));
        remove.Background = Brush.Parse("#25FF7884");
        remove.Foreground = Palette.Danger;
        remove.BorderBrush = Brush.Parse("#66FF7884");
        remove.IsEnabled = Doc.Difficulties.Count > 1;
        if (!remove.IsEnabled) ToolTip.SetTip(remove, Tr("请保留至少一个难度。"));
        var manage = Section(
            Pair(Btn(Tr("新建难度"), () => Run(() => AddDifficulty(false))), Btn(Tr("复制难度"), () => Run(() => AddDifficulty(true)))),
            remove, Btn(Tr("更换音频"), () => Run(Import)),
            Pair(Btn(Tr("背景图片"), () => Run(BackgroundImage)), Btn(Tr("背景视频"), () => Run(BackgroundVideo))));
        void Apply()
        {
            RequireAllLayers();
            var meter = new TimeSignature(count.SelectedIndex + 1, denominators[unit.SelectedIndex]);
            var text = Doc.Text;
            if (Number(bpm.Text) != Chart.Tempo.BpmAt(default))
                text = ChartEdit.TempoAt(Doc, Chart, default, Number(bpm.Text));
            if (Number(first.Text) != (Doc.Metadata.FirstBeatSeconds ?? 0))
                text = ChartEdit.Field(text, "first", Num(Number(first.Text)));
            if (text != Doc.Text) ReplaceDocument(text, Tr("应用节奏变化"));
            if (_meter == meter) return;
            SetGridMeter(meter);
            if (_session != null) _session.SetMeter(meter);
            else _mediaDirty = true;
            Restart();
            RefreshHeader();
            RefreshInspector();
            UpdateCursor(false);
            Info(Fmt($"已应用拍号 {meter}   ·   每小节 {meter.Numerator} 拍，原有音符时间不变"));
        }

        // Keep these controls alive when a focus change commits a single field.
        // Rebuilding the inspector here would also swallow the next click.
        void BindMetadata(TextBox box, string key, Func<string?> current)
        {
            void Commit()
            {
                if (_sync || _changingLanguage || _applyingProperty || _projectInputs?.Fields.Contains(box) != true) return;
                string value = box.Text?.Trim() ?? "";
                box.Text = value;
                CompleteEdit();
                if (value == (current() ?? "")) return;
                EditMetadata(key, value, () =>
                {
                    titleCaption.Text = Doc.Metadata.Title ?? Tr("未命名");
                    artistCaption.Text = Doc.Metadata.Artist ?? "";
                });
            }
            box.LostFocus += (_, _) => Guard(Commit);
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Avalonia.Input.Key.Enter) return;
                e.Handled = true;
                Field.Focus();
            };
        }
        BindMetadata(title, "title", () => Doc.Metadata.Title);
        BindMetadata(artist, "artist", () => Doc.Metadata.Artist);
        BindMetadata(level, "lv_" + _id, () => Chart.Level);
        BindMetadata(designer, "des_" + _id, () => Chart.Designer);
        var apply = Btn(Tr("应用节奏变化"), Apply, true);
        timing.Children.Insert(3, apply);
        decimal originalFirst = Number(first.Text), originalBpm = Number(bpm.Text);
        int originalCount = count.SelectedIndex, originalUnit = unit.SelectedIndex;
        var inputs = _projectInputs = new ProjectInputs([title, artist, level, designer, first, bpm], count, unit);
        void UpdatePending()
        {
            int changes = 0;
            void Mark(TemplatedControl input, bool changed, bool valid = true)
            {
                input.Classes.Set("pending", changed && valid);
                input.Classes.Set("invalidValue", !valid);
                if (changed) changes++;
            }
            bool validFirst = TryNumber(first.Text, out var seconds);
            bool validBpm = TryNumber(bpm.Text, out var tempo) && tempo is >= .001m and <= 1000000m;
            Mark(first, !validFirst || seconds != originalFirst, validFirst);
            Mark(bpm, !validBpm || tempo != originalBpm, validBpm);
            Mark(count, count.SelectedIndex != originalCount);
            Mark(unit, unit.SelectedIndex != originalUnit);
            string? problem = !validFirst ? Tr("请填写有效的首拍秒数") : !validBpm ? Tr("请检查起始 BPM") : null;
            inputs.Timing = changes > 0 ? new(Apply, problem) : null;
            apply.IsVisible = changes > 0;
            apply.IsEnabled = changes > 0 && problem == null;
            apply.Content = problem ?? Tr("应用节奏变化");
        }
        foreach (var box in new[] { first, bpm })
        {
            box.TextChanging += (_, _) => UpdatePending();
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Avalonia.Input.Key.Enter || !apply.IsEnabled) return;
                e.Handled = true;
                Guard(Apply);
            };
        }
        count.SelectionChanged += (_, _) => UpdatePending();
        unit.SelectionChanged += (_, _) => UpdatePending();
        UpdatePending();
        Add(Heading(Tr("曲目")), song, Heading(Tr("节奏")), timing, Heading(Tr("难度与媒体")), manage);
    }
}
