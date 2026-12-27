// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private CoverLayout _coverLayout = CoverLayout.Default;
    private CoverRenderer? _coverPreview;
    private bool _coverDirty;
    private const int PortraitSize = 9;
    private int _coverSize = PortraitSize, _coverLayerIndex;
    private bool _coverJpeg, _videoOverlay, _introTrailer;
    private double _introSeconds;
    private Window? _layerWindow;
    private StackPanel? _layerPanel;
    private static string CoverSettingsPath => Path.Combine(Path.GetDirectoryName(LayoutPath)!, "cover-layout.json");
    private bool TransparentCover => _coverLayout.Transparent && !_coverJpeg;
    private bool HasVisibleCover => _coverLayout.Layers.Any(l => l.Visible && l.Opacity > 0 &&
        (l.Kind != CoverElement.Frame || !TransparentCover) && (l.Kind != CoverElement.Jacket || _art.Background != null));

    internal static CoverCard MakeCard(CoverLayout layout, SimaiDocument document, SimaiDifficulty chart)
    {
        static bool RequiresDx(SimaiNote note)
        {
            if (note.Kind is SimaiNoteKind.Touch or SimaiNoteKind.TouchHold) return true;
            var flags = Notation.Flags(note.Token);
            return (flags & (NoteFlags.Ex | NoteFlags.SlideBreak)) != 0 ||
                note.Kind == SimaiNoteKind.Hold && flags.HasFlag(NoteFlags.Break) ||
                note.Branches.Any(b => b.Segments.Count > 1 || Notation.PathParts().Count(b.Segments[0].Path) > 1);
        }
        bool dx = layout.Mode switch { "DX" => true, "SD" => false, _ => chart.Notes.Any(RequiresDx) };
        return new(layout, document.Metadata.Title ?? "MaiForge", document.Metadata.Artist ?? "",
            Difficulty(chart.Id), chart.Level ?? "", chart.Designer ?? "", chart.Notes.Count,
            Num(document.WholeBpm ?? chart.Tempo.BpmAt(default)), dx);
    }

    private SimaiDifficulty? _cardChart;
    private CoverCard? _cardData;
    private CoverCard CoverData()
    {
        if (!ReferenceEquals(Chart, _cardChart) || _cardData == null || !ReferenceEquals(_coverLayout, _cardData.Layout))
        {
            _cardChart = Chart;
            _cardData = MakeCard(_coverLayout, Doc, Chart);
        }
        return _cardData;
    }

    private void LoadCoverSettings()
    {
        try
        {
            if (File.Exists(CoverSettingsPath))
            {
                var preset = CoverPreset.Read(CoverSettingsPath, CoverResolutions.Length);
                _coverPreview = new CoverRenderer(preset.Layout);
                _coverLayout = preset.Layout;
                _coverSize = preset.Size;
                _coverLayerIndex = Math.Min(1, _coverLayout.Layers.Length - 1);
            }
        }
        catch (Exception e) { Info(Tr("封面预设无效或过大。") + " " + e.Message, true); }
    }

    private void SetCoverLayout(CoverLayout layout, bool rebuild = false, bool layersChanged = false)
    {
        // Decode pictures once, never on the playback timer. Validate imports before swapping layouts.
        if (_coverPreview == null || layout.Font != _coverLayout.Font ||
            !layout.Layers.Select(l => l.Image).Where(x => x != null)
                .SequenceEqual(_coverLayout.Layers.Select(l => l.Image).Where(x => x != null)))
        {
            var next = new CoverRenderer(layout);
            _coverPreview?.Dispose();
            _coverPreview = next;
        }
        _coverLayout = layout;
        _coverLayerIndex = Math.Clamp(_coverLayerIndex, 0, layout.Layers.Length - 1);
        _exportError = null;
        _coverDirty = true;
        if (rebuild && ExportPane.IsVisible && _exportTab == 4) BuildExportPanel();
        else _refreshExport?.Invoke();
        if (rebuild || layersChanged) BuildLayerWindow();
        Redraw();
    }

    private void DrawOutputPreview(Ink ink, float width, float height)
    {
        bool cover = _exportTab == 4;
        bool overlay = _exportTab == 1 && _videoOverlay;
        var display = cover && _coverLayout.Brightness is int b
            ? _display with { Brightness = b } : _display;
        void SceneFrame() => Playfield.Draw(ink, width, height, _scene, _seconds, display, _art);
        if (!cover) SceneFrame();
        else if (TransparentCover)
        {
            ink.Box(0, 0, width, height, 0x242630);
            for (int i = 0; i < height; i += 14)
                for (int j = i / 14 % 2 * 14; j < width; j += 28)
                    ink.Box(j, i, 14, 14, 0x303340);
        }
        else ink.Box(0, 0, width, height, 0x131519);
        if (!cover && !overlay) return;
        _coverPreview ??= new CoverRenderer(_coverLayout);
        _coverPreview.Draw(ink, width, height, CoverData(), _seconds, _art.Background,
            cover && !TransparentCover ? SceneFrame : null, overlay);
    }

    private async Task SaveCoverPreset()
    {
        string? path = await ChooseOutput(SafeName() + "-cover.json", null);
        if (path == null) return;
        var preset = new CoverPreset(_coverLayout, _coverSize);
        await Task.Run(() => preset.Save(path));
        Info(Tr("已保存封面预设") + "   ·   " + path);
    }

    private async Task LoadCoverPreset()
    {
        string? path = await ChooseFile(Tr("导入封面预设"), [".json"]);
        if (path == null) return;
        var preset = await Task.Run(() => CoverPreset.Read(path, CoverResolutions.Length));
        SetCoverLayout(preset.Layout, layersChanged: true);
        _coverSize = preset.Size;
        _coverJpeg = false;
        if (ExportPane.IsVisible) BuildExportPanel();
        UpdatePreviewAspect();
    }

    private static Control CoverCheck(string name, bool value, Action<bool> onClick)
    {
        var check = new CheckBox { IsChecked = value, HorizontalAlignment = HorizontalAlignment.Right, MinHeight = 24 };
        Avalonia.Automation.AutomationProperties.SetName(check, name);
        check.Click += (_, _) => onClick(check.IsChecked == true);
        return Pair(Label(name), check, "*,Auto");
    }

    // Keep an editable preset for the next launch without encoding embedded
    // images on every keystroke. Explicitly exported presets never overwrite.
    private void SaveCoverSettings()
    {
        if (!_coverDirty) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CoverSettingsPath)!);
            new CoverPreset(_coverLayout, _coverSize).Save(CoverSettingsPath, replace: true).GetAwaiter().GetResult();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void ShowLayerWindow()
    {
        if (_layerWindow != null) { _layerWindow.Activate(); return; }
        _layerWindow = new Window
        {
            Title = Tr("封面图层"), Width = 390, Height = 535, MinWidth = 350, MinHeight = 330,
            Background = Brush.Parse("#191B23"), WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new PixelPoint(Position.X + (int)((Bounds.Width - 402) * RenderScaling),
                Position.Y + (int)(62 * RenderScaling))
        };
        _layerPanel = new StackPanel { Margin = new Thickness(16), Spacing = 9 };
        _layerWindow.Content = new ScrollViewer { Content = _layerPanel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _layerWindow.Closed += (_, _) => { _layerWindow = null; _layerPanel = null; };
        BuildLayerWindow();
        _layerWindow.Show(this);
    }

    private async Task<byte[]?> LayerPicture()
    {
        string? path = await ChooseFile(Tr("选择封面图层"), ImageExtensions);
        if (path == null) return null;
        if (new FileInfo(path).Length > CoverPreset.MaxImages) throw new IOException(Tr("封面预设无效或过大。"));
        return await File.ReadAllBytesAsync(path);
    }

    private void BuildLayerWindow()
    {
        if (_layerPanel is not { } panel || _layerWindow == null) return;
        _layerWindow.Title = Tr("封面图层");
        panel.Children.Clear();
        int index = _coverLayerIndex;
        var layer = _coverLayout.Layers[index];
        static string Name(CoverElement kind) => kind switch
        {
            CoverElement.Frame => Tr("谱面帧"), CoverElement.Card => Tr("难度卡"),
            CoverElement.Text => Tr("文字"), CoverElement.Image => Tr("图片"), _ => Tr("曲绘")
        };
        var selected = Choice(_coverLayout.Layers.Select((l, i) =>
            $"{i + 1}    {Name(l.Kind)}" + (!l.Visible ? "   ·   " + Tr("隐藏") : "") +
            (l.Locked ? "   ·   " + Tr("锁定") : "")).ToArray(), index);
        selected.SelectionChanged += (_, _) =>
        {
            if (selected.SelectedIndex < 0 || selected.SelectedIndex == index) return;
            _coverLayerIndex = selected.SelectedIndex;
            BuildLayerWindow();
        };
        void Edit(Func<CoverLayer, CoverLayer> update, bool refresh = false)
        {
            if (_coverLayerIndex != index || index >= _coverLayout.Layers.Length || !panel.Children.Contains(selected)) return;
            var layers = _coverLayout.Layers.ToArray();
            var value = update(layers[index]);
            if (value == layers[index]) return;
            layers[index] = value;
            SetCoverLayout(_coverLayout with { Layers = layers }, layersChanged: refresh);
        }
        void Insert(CoverLayer item)
        {
            var layers = _coverLayout.Layers.ToList();
            layers.Insert(index + 1, item);
            if (layers.Count > 32 || layers.Sum(l => l.Image?.LongLength ?? 0) > CoverPreset.MaxImages)
                throw new IOException(Tr("封面预设无效或过大。"));
            SetCoverLayout(_coverLayout with { Layers = [.. layers] });
            _coverLayerIndex = index + 1;
            BuildLayerWindow();
        }
        Button Move(int delta, string label)
        {
            int target = index + delta;
            var button = Btn(label, () =>
            {
                var layers = _coverLayout.Layers.ToArray();
                (layers[index], layers[target]) = (layers[target], layers[index]);
                _coverLayerIndex = target;
                SetCoverLayout(_coverLayout with { Layers = layers }, layersChanged: true);
            });
            button.IsEnabled = !layer.Locked && target >= 0 && target < _coverLayout.Layers.Length;
            return button;
        }
        var copy = Btn(Tr("复制"), () => Insert(_coverLayout.Layers[index] with { Locked = false }));
        copy.IsEnabled = _coverLayout.Layers.Length < 32;
        var delete = Btn(Tr("删除"), () => SetCoverLayout(_coverLayout with
            { Layers = [.. _coverLayout.Layers.Where((_, i) => i != index)] }, layersChanged: true));
        delete.IsEnabled = !layer.Locked && _coverLayout.Layers.Length > 1;
        panel.Children.Add(Heading(Tr("图层")));
        panel.Children.Add(selected);
        panel.Children.Add(Pair(Pair(Move(-1, Tr("后移")), Move(1, Tr("前移"))), Pair(copy, delete)));
        panel.Children.Add(Pair(CoverCheck(Tr("显示"), layer.Visible, v => Edit(l => l with { Visible = v }, true)),
            CoverCheck(Tr("锁定"), layer.Locked, v => Edit(l => l with { Locked = v }, true))));
        var fields = new StackPanel { Spacing = 7, IsEnabled = !layer.Locked };
        fields.Children.Add(Heading(Tr("变换")));
        Control NumberField(string title, int value, int min, int max, Func<CoverLayer, int, CoverLayer> change)
        {
            int last = value;
            var box = new TextBox { Text = value.ToString(), MinWidth = 51, MaxLength = 5 };
            ToolTip.SetTip(box, $"{min} … {max}");
            box.TextChanged += (_, _) =>
            {
                if (int.TryParse(box.Text, out int v) && v >= min && v <= max)
                {
                    last = v;
                    Edit(l => change(l, v));
                }
            };
            box.LostFocus += (_, _) => box.Text = last.ToString();
            return Pair(Label(title, 12), box, "*,64");
        }
        fields.Children.Add(Pair(NumberField("X  %", layer.X, -100, 100, (l,v) => l with { X = v }),
            NumberField("Y  %", layer.Y, -100, 100, (l,v) => l with { Y = v })));
        fields.Children.Add(Pair(NumberField(Tr("缩放") + " %", layer.Scale, 5, 300, (l,v) => l with { Scale = v }),
            NumberField(Tr("旋转") + " °", layer.Rotation, -180, 180, (l,v) => l with { Rotation = v })));
        fields.Children.Add(NumberField(Tr("不透明度") + " %", layer.Opacity, 0, 100, (l,v) => l with { Opacity = v }));
        if (layer.Kind == CoverElement.Text)
        {
            var text = new TextBox { Text = layer.Text, MaxLength = 1024, PlaceholderText = Tr("文字") };
            ToolTip.SetTip(text, "{title}   {artist}   {level}   {difficulty}   {designer}   {notes}   {time}");
            text.TextChanged += (_, _) => Edit(l => l with { Text = text.Text ?? "" });
            fields.Children.Add(text);
            var hex = new TextBox { Text = layer.Color, MaxLength = 6 };
            hex.TextChanged += (_, _) =>
            {
                if (hex.Text is { Length: 6 } color && color.All(Uri.IsHexDigit)) Edit(l => l with { Color = color });
            };
            hex.LostFocus += (_, _) =>
            {
                if (index < _coverLayout.Layers.Length) hex.Text = _coverLayout.Layers[index].Color;
            };
            fields.Children.Add(RowOf("RGB  #", hex));
        }
        if (layer.Kind is CoverElement.Text or CoverElement.Card)
            fields.Children.Add(CoverCheck(Tr("阴影"), layer.Shadow, v => Edit(l => l with { Shadow = v })));
        if (layer.Kind == CoverElement.Image)
            fields.Children.Add(Btn(Tr("更换图片"), () => Run(async () =>
            {
                if (await LayerPicture() is { } data) Edit(l => l with { Image = data });
            })));
        panel.Children.Add(fields);
        var kinds = Enum.GetValues<CoverElement>();
        var next = Choice(kinds.Select(Name).ToArray(), Array.IndexOf(kinds, CoverElement.Text));
        var add = Btn(Tr("添加图层"), () => Run(async () =>
        {
            var kind = kinds[next.SelectedIndex];
            if (kind == CoverElement.Image)
            {
                if (await LayerPicture() is { } data) Insert(new(kind, Image: data));
            }
            else Insert(new(kind, kind == CoverElement.Text ? "{title} · {difficulty} {level}" : ""));
        }));
        add.IsEnabled = _coverLayout.Layers.Length < 32;
        panel.Children.Add(Rule());
        panel.Children.Add(Pair(next, add, "*,Auto"));
    }

    private void BuildCoverPanel(StackPanel body, Action changed)
    {
        var size = Choice(CoverResolutions.Select(x => $"{x.Width} × {x.Height}").ToArray(), _coverSize);
        var format = Choice(["PNG", "JPEG"], _coverJpeg ? 1 : 0);
        size.SelectionChanged += (_, _) =>
        {
            if (size.SelectedIndex < 0) return;
            _coverSize = size.SelectedIndex;
            _coverDirty = true;
            UpdatePreviewAspect();
            changed();
        };
        var transparent = CoverCheck(Tr("透明背景"), _coverLayout.Transparent,
            value => SetCoverLayout(_coverLayout with { Transparent = value }));
        transparent.IsEnabled = !_coverJpeg;
        ToolTip.SetTip(transparent, Tr("透明 PNG 隐藏谱面帧，保留上方图层。"));
        format.SelectionChanged += (_, _) =>
        {
            _coverJpeg = format.SelectedIndex == 1;
            transparent.IsEnabled = !_coverJpeg;
            transparent.IsVisible = !_coverJpeg;
            changed();
        };
        body.Children.Add(Pair(Heading(Tr("封面")), Btn(Tr("编辑图层"), ShowLayerWindow), "*,Auto"));
        body.Children.Add(Pair(size, format, "*,90"));
        transparent.IsVisible = !_coverJpeg;
        body.Children.Add(transparent);
        if (_coverLayout.Layers is [{ Kind: CoverElement.Card or CoverElement.Frame, Locked: false } single])
        {
            var source = Choice([Tr("难度卡"), Tr("播放头取帧")], single.Kind == CoverElement.Card ? 0 : 1);
            source.SelectionChanged += (_, _) =>
            {
                if (source.SelectedIndex < 0) return;
                var kind = source.SelectedIndex == 0 ? CoverElement.Card : CoverElement.Frame;
                SetCoverLayout(_coverLayout with { Layers = [single with { Kind = kind }],
                    Transparent = kind != CoverElement.Frame && _coverLayout.Transparent }, true);
            };
            body.Children.Add(RowOf(Tr("图层"), source));
        }
        if (_coverLayout.UsesCard)
        {
            var mode = Choice([Tr("自动"), "DX", "SD"], _coverLayout.Mode switch { "DX" => 1, "SD" => 2, _ => 0 });
            mode.SelectionChanged += (_, _) => SetCoverLayout(_coverLayout with
                { Mode = mode.SelectedIndex switch { 1 => "DX", 2 => "SD", _ => "" } });
            body.Children.Add(RowOf(Tr("谱面类型"), mode));
        }
        var fonts = CoverRenderer.Fonts.Value;
        var font = Choice([Tr("系统默认"), .. fonts], Array.FindIndex(fonts,
            name => name.Equals(_coverLayout.Font, StringComparison.OrdinalIgnoreCase)) + 1);
        body.Children.Add(RowOf(Tr("字体"), font));
        if (CoverRenderer.Missing(_coverLayout.Font))
        {
            font.SelectedIndex = -1;
            font.PlaceholderText = _coverLayout.Font;
            var warning = Label(Tr("所选字体不可用，将使用系统字体。"), 12, "#FFC38A");
            body.Children.Add(warning);
            font.SelectionChanged += (_, _) => warning.IsVisible = font.SelectedIndex < 0;
        }
        font.SelectionChanged += (_, _) =>
        {
            if (font.SelectedIndex >= 0) SetCoverLayout(_coverLayout with { Font = font.SelectedIndex == 0 ? "" : fonts[font.SelectedIndex - 1] });
        };
        bool jacketBackground = _coverLayout.UsesCard && !_coverLayout.UsesFrame;
        if (jacketBackground)
            body.Children.Add(CoverCheck(Tr("模糊背景"), _coverLayout.Blur, v => SetCoverLayout(_coverLayout with { Blur = v })));
        int[] values = [.. new[] { 0, 15, 25, 35, 45, 50, 65, 80, 95, _coverLayout.Brightness ?? 0 }.Distinct().Order()];
        var light = Choice([jacketBackground ? Tr("默认") + " (45%)" : Tr("跟随预览"), .. values.Select(v => v + "%")],
            Array.IndexOf(values, _coverLayout.Brightness ?? -1) + 1);
        light.SelectionChanged += (_, _) => SetCoverLayout(_coverLayout with
            { Brightness = light.SelectedIndex <= 0 ? null : values[light.SelectedIndex - 1] });
        body.Children.Add(RowOf(Tr("背景亮度"), light));
        body.Children.Add(Heading(Tr("布局预设")));
        body.Children.Add(Pair(Btn(Tr("导入预设"), () => Run(LoadCoverPreset)), Btn(Tr("保存预设"), () => Run(SaveCoverPreset))));
        body.Children.Add(Btn(Tr("恢复默认"), () =>
        {
            _coverSize = PortraitSize;
            _coverJpeg = false;
            SetCoverLayout(CoverLayout.Default, true);
        }));
    }

    private void ConfigureVideoCover(StackPanel body, Action changed)
    {
        var panel = Section(CoverCheck(Tr("视频叠层"), _videoOverlay, value => { _videoOverlay = value; changed(); }));
        var kind = Choice([Tr("关闭"), Tr("静音倒数"), Tr("播放头预告")], _introSeconds == 0 ? 0 : _introTrailer ? 2 : 1);
        double[] durations = [1, 1.5, 2, 3, 4, 5, 6, 8, 10];
        var length = Choice(durations.Select(t => $"{t} s").ToArray(), Array.IndexOf(durations, _introSeconds == 0 ? 2 : _introSeconds));
        length.IsEnabled = _introSeconds > 0;
        void Sync()
        {
            length.IsEnabled = kind.SelectedIndex > 0;
            _introSeconds = length.IsEnabled ? durations[Math.Max(0, length.SelectedIndex)] : 0;
            _introTrailer = kind.SelectedIndex == 2;
            changed();
        }
        kind.SelectionChanged += (_, _) => Sync();
        length.SelectionChanged += (_, _) => Sync();
        ToolTip.SetTip(kind, Tr("片头使用封面布局。预告从加入队列时的播放头截取原曲和画面。"));
        panel.Children.Add(Pair(kind, length, "*,78"));
        body.Children.Add(new Expander { Header = Tr("封面与片头"), Content = panel, HorizontalAlignment = HorizontalAlignment.Stretch });
    }
}
