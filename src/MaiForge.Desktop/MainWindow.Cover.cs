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
        if (!ReferenceEquals(OutputScene.Chart, _cardChart) || _cardData == null || !ReferenceEquals(_coverLayout, _cardData.Layout))
        {
            _cardChart = OutputScene.Chart;
            _cardData = MakeCard(_coverLayout, OutputDocument, OutputScene.Chart);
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
        rebuild |= _coverLayout.Transparent != layout.Transparent || _coverLayout.UsesCard != layout.UsesCard ||
            _coverLayout.UsesFrame != layout.UsesFrame || _coverLayout.Layers.Length != layout.Layers.Length ||
            layout.Layers.Length == 1 && layout.Layers[0].Locked != _coverLayout.Layers[0].Locked;
        _coverLayout = layout;
        _coverLayerIndex = Math.Clamp(_coverLayerIndex, 0, layout.Layers.Length - 1);
        _exportError = null;
        _coverDirty = true;
        if (rebuild && ExportPane.IsVisible && _exportTab == 4) RefreshCoverPanel();
        else { _refreshExport?.Invoke(); if (_exportTab == 4 && ExportPane.IsVisible) ApplyPanels(); }
        if (rebuild || layersChanged) BuildLayerWindow();
        Redraw();
    }

    private void RefreshCoverPanel()
    {
        double at = _outputPosition;
        BuildExportPanel();
        SeekOutput(at);
    }

    private void DrawOutputPreview(Ink ink, float width, float height)
    {
        if (Trimming)
        {
            DrawTrimPreview(ink, width, height);
            return;
        }
        if (RhythmView) { DrawRhythm(ink, width, height); return; }
        if (ExportPane.IsVisible && _exportTab == -1 && _mediaMode > 0)
        {
            Playfield.DrawBackdrop(ink.C, width, height, _art.Video?.Current ?? _art.Background);
            return;
        }
        if (BatchVideo && _batchPreview == null)
        {
            ink.Label(BatchPlaceholder, new(width / 2, height / 2), 14, Palette.Rgb(Palette.Secondary));
            return;
        }
        var art = OutputArt;
        var scene = OutputScene;
        if (art.Media != null) art.Media.Playing = _transport.Running;
        bool cover = ExportPane.IsVisible && _exportTab == 4;
        bool overlay = MovieView && _videoOverlay;
        var display = MovieView ? _display.ForVideo(OutputLayers, overlay) : _display;
        bool cardRight = display.Video.MoveCardRight(scene.Chart.MajdataAlpha);
        if (MovieView && _band.HasValue && _outputPosition < AfterIntro && OutputIntro.Duration > 0)
        {
            _coverPreview ??= new CoverRenderer(_coverLayout);
            double elapsed = _outputPosition - OutputStart;
            using var composite = OutputIntro.IsPreview && OutputIntro.ShowingCard(elapsed) && scene.Alpha != null
                ? art.Media?.Composite(art.Video?.Current ?? art.Background, Math.Max(1, (int)Math.Ceiling(width)),
                    Math.Max(1, (int)Math.Ceiling(height)), OutputVideoTime, _transport.Running) : null;
            _coverPreview.DrawIntro(ink, width, height, CoverData(), art.Background, OutputIntro,
                elapsed, composite ?? art.Video?.Current, () =>
                {
                    Playfield.Compose(ink, width, height, scene, AfterIntro, display, art, null);
                });
            return;
        }
        if (MovieView && _band is { } r && _outputPosition < r.Start && OutputLead.Duration > 0)
        {
            double at = OutputVideoTime, remaining = r.Start - _outputPosition;
            OutputLead.Draw(ink, width, height, scene, display, art, art.Video?.Current ?? art.Background, at, remaining);
            if (overlay)
            {
                _coverPreview ??= new CoverRenderer(_coverLayout);
                _coverPreview.Draw(ink, width, height, CoverData(), at, art.Background, overlay: true, cardRight: cardRight);
            }
            OutputLead.DrawFreezeIndicator(ink, width, height);
            return;
        }
        if (cover && _coverLayout.Brightness is int b) display = display with { Brightness = b };
        void SceneFrame() => Playfield.Draw(ink, width, height, scene, _outputPosition, display, art);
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
        _coverPreview.Draw(ink, width, height, CoverData(), _outputPosition, art.Background,
            cover && !TransparentCover ? SceneFrame : null, overlay, cardRight);
    }

    private async Task SaveCoverPreset()
    {
        string? path = await ChooseOutput(SafeName() + "-cover.json", null);
        if (path == null) return;
        var preset = new CoverPreset(_coverLayout, _coverSize);
        bool replace = File.Exists(path);
        if (replace) await ConfirmOverwrite([ExportFile.Capture(path)!]);
        await Task.Run(() => preset.Save(path, replace));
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
        if (ExportPane.IsVisible) RefreshCoverPanel();
        UpdatePreviewAspect();
    }

    private static Grid CoverCheck(string name, bool value, Action<bool> onClick)
    {
        var check = new CheckBox { IsChecked = value, HorizontalAlignment = HorizontalAlignment.Right, MinHeight = 24 };
        Avalonia.Automation.AutomationProperties.SetName(check, name);
        check.Click += (_, _) => onClick(check.IsChecked == true);
        var label = Label(name);
        var row = Pair(label, check, "*,Auto");
        row.Background = Brushes.Transparent;
        row.PointerReleased += (_, e) =>
        {
            if (e.Handled || e.InitialPressMouseButton != Avalonia.Input.MouseButton.Left ||
                e.GetPosition(row).X >= check.Bounds.Left || !row.IsEffectivelyEnabled) return;
            check.IsChecked = check.IsChecked != true;
            onClick(check.IsChecked == true);
            e.Handled = true;
        };
        return row;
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
            Background = Palette.Panel, WindowStartupLocation = WindowStartupLocation.Manual,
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
        var size = ResolutionPicker(_coverSize, true, i =>
        {
            _coverSize = i;
            _coverDirty = true;
            UpdatePreviewAspect();
            changed();
        });
        var transparent = CoverCheck(Tr("透明背景"), _coverLayout.Transparent,
            value => SetCoverLayout(_coverLayout with { Transparent = value }));
        transparent.IsEnabled = !_coverJpeg;
        ToolTip.SetTip(transparent, Tr("透明 PNG 隐藏谱面帧，保留上方图层。"));
        var format = Options(["PNG", "JPEG"], _coverJpeg ? 1 : 0, i => { _coverJpeg = i == 1; RefreshCoverPanel(); });
        body.Children.Add(Pair(Heading(Tr("封面")), Btn(Tr("编辑图层"), ShowLayerWindow), "*,Auto"));
        body.Children.Add(size);
        body.Children.Add(RowOf(Tr("格式"), format));
        transparent.IsVisible = !_coverJpeg;
        body.Children.Add(transparent);
        if (_coverLayout.Layers is [{ Kind: CoverElement.Card or CoverElement.Frame, Locked: false } single])
        {
            var source = Options([Tr("难度卡"), Tr("播放头取帧")], single.Kind == CoverElement.Card ? 0 : 1, i =>
            {
                var kind = i == 0 ? CoverElement.Card : CoverElement.Frame;
                SetCoverLayout(_coverLayout with { Layers = [_coverLayout.Layers[0] with { Kind = kind }],
                    Transparent = kind != CoverElement.Frame && _coverLayout.Transparent }, true);
            });
            body.Children.Add(RowOf(Tr("图层"), source));
        }
        if (_coverLayout.UsesCard)
        {
            var mode = Options([Tr("自动"), "DX", "SD"], _coverLayout.Mode switch { "DX" => 1, "SD" => 2, _ => 0 },
                i => SetCoverLayout(_coverLayout with { Mode = i switch { 1 => "DX", 2 => "SD", _ => "" } }));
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
            var warning = Label(Tr("所选字体不可用，将使用系统字体。"), 12, Palette.Warning);
            body.Children.Add(warning);
            font.SelectionChanged += (_, _) => warning.IsVisible = font.SelectedIndex < 0;
        }
        font.SelectionChanged += (_, _) =>
        {
            if (font.SelectedIndex >= 0) SetCoverLayout(_coverLayout with { Font = font.SelectedIndex == 0 ? "" : fonts[font.SelectedIndex - 1] });
        };
        bool jacketBackground = _coverLayout.UsesCard && !_coverLayout.UsesFrame;
        if (jacketBackground && !TransparentCover)
            body.Children.Add(CoverCheck(Tr("模糊背景"), _coverLayout.Blur, v => SetCoverLayout(_coverLayout with { Blur = v })));
        if (!TransparentCover)
        {
            int fallback = jacketBackground ? 45 : _display.Brightness;
            var light = new Slider
            {
                Minimum = 0, Maximum = 95, TickFrequency = 1, IsSnapToTickEnabled = true,
                Value = _coverLayout.Brightness ?? fallback, MinWidth = 48
            };
            Avalonia.Automation.AutomationProperties.SetName(light, Tr("背景亮度"));
            var value = Label($"{light.Value:0}%", 12);
            bool resetting = false;
            var reset = new Button
            {
                Content = jacketBackground ? Tr("默认") : Tr("跟随预览"),
                IsEnabled = _coverLayout.Brightness.HasValue, Padding = new Thickness(6, 2)
            };
            reset.Click += (_, _) =>
            {
                resetting = true;
                light.Value = fallback;
                resetting = false;
                reset.IsEnabled = false;
                SetCoverLayout(_coverLayout with { Brightness = null });
            };
            light.ValueChanged += (_, _) =>
            {
                int level = (int)Math.Round(light.Value);
                value.Text = $"{level}%";
                if (resetting) return;
                reset.IsEnabled = true;
                SetCoverLayout(_coverLayout with { Brightness = level });
            };
            body.Children.Add(RowOf(Tr("背景亮度"), Pair(Pair(light, value, "*,34"), reset, "*,Auto")));
        }
        body.Children.Add(Heading(Tr("布局预设")));
        body.Children.Add(Pair(Btn(Tr("导入预设"), () => Run(LoadCoverPreset)), Btn(Tr("保存预设"), () => Run(SaveCoverPreset))));
        body.Children.Add(Btn(Tr("恢复默认"), () =>
        {
            _coverSize = PortraitSize;
            _coverJpeg = false;
            SetCoverLayout(CoverLayout.Default, true);
        }));
    }

    private Action ConfigureVideoCover(StackPanel body, Action changed, Action showRange)
    {
        var title = Heading(Tr("片头类型"));
        body.Children.Add(title);
        var source = new TextBox { Text = RangeTime(TrailerStart), PlaceholderText = Tr("起点") };
        var row = Pair(RowOf(Tr("预告起点"), source), Btn(Tr("取播放头"), () =>
        {
            _introSource = Math.Clamp(OutputVideoTime, 0, OutputDuration - .001);
            source.Text = RangeTime(TrailerStart);
            ResetOutput();
            changed();
        }), "*,Auto");

        source.LostFocus += (_, _) =>
        {
            try
            {
                double t = ParseExportTime(source.Text ?? "");
                if (t < 0 || t >= OutputDuration) throw new ArgumentException(Tr("区间超出工程时长。"));
                if (t != TrailerStart) { _introSource = t; ResetOutput(); changed(); }
            }
            catch (ArgumentException ex) { Error(ex.Message); }
            source.Text = RangeTime(TrailerStart);
        };
        source.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) Field.Focus(); };
        void UpdateOpening()
        {
            ResetOutput();
            changed();
        }
        var opening = new StackPanel { Spacing = body.Spacing };
        body.Children.Add(opening);
        var intro = Options([Tr("关闭"), Tr("经典片头"), Tr("PV 预告")], _introSeconds == 0 ? 0 : _introTrailer ? 2 : 1, i =>
        {
            _introTrailer = i == 2;
            _introSeconds = i switch { 1 => IntroSequence.Classic, 2 => IntroSequence.Preview, _ => 0 };
            if (_introTrailer) _introSource ??= TrailerStart;
            UpdateOpening();
        });
        opening.Children.Add(intro);
        opening.Children.Add(row);
        var wipes = WipePicker(out var thumbnails, out var syncWipe);
        var transition = Section(Heading(Tr("转场")), wipes, thumbnails);
        transition.Spacing = 8;
        if (body.Parent is ScrollViewer viewport)
            viewport.SizeChanged += (_, _) =>
            {
                bool compact = viewport.Bounds.Height < 345;
                body.Spacing = opening.Spacing = compact ? 4 : 9;
                transition.Spacing = compact ? 4 : 8;
            };
        opening.Children.Add(transition);
        var packName = Label("", 12);
        packName.TextWrapping = TextWrapping.NoWrap;
        packName.TextTrimming = TextTrimming.CharacterEllipsis;
        var packRow = Pair(packName, Btn(Tr("更换转场"), () => Run(async () =>
        {
            StopAudition();
            if (await InstallWipe()) ChangeWipe(WipeStyle.External);
        })), "*,Auto");
        opening.Children.Add(packRow);
        var music = Options([Tr("无"), Tr("默认"), Tr("自定义")], _introSound switch
            { IntroSound.None => 0, IntroSound.Custom => 2, _ => 1 }, SelectSound);
        Avalonia.Automation.AutomationProperties.SetName(music.Children[2], Tr("转场音乐") + " · " + Tr("自定义"));
        var musicRow = RowOf(Tr("转场音乐"), music);
        ToolTip.SetTip(musicRow, Tr("默认使用经典片头音效或 PV 原声。自定义音频从片头开始播放。"));
        opening.Children.Add(musicRow);
        var file = Label("", 12);
        file.TextWrapping = TextWrapping.NoWrap;
        file.TextTrimming = TextTrimming.CharacterEllipsis;
        var custom = Pair(file, Btn(Tr("选择"), () => Run(PickSound)), "*,Auto");
        opening.Children.Add(custom);
        void SelectSound(int i)
        {
            if (i == 2 && _customIntro == null)
            {
                changed();
                Run(PickSound);
                return;
            }
            _introSound = i switch { 0 => IntroSound.None, 2 => IntroSound.Custom, _ => IntroSound.Default };
            UpdateOpening();
        }
        async Task PickSound()
        {
            var path = await ChooseFile(Tr("转场音乐"), AudioExtensions);
            if (path == null) return;
            await RequireMedia(MediaFeature.Audio);
            var sound = await AudioTrack.Load(path, _components.Tool, maxSeconds: IntroSequence.Preview);
            if (!body.IsEffectivelyVisible || _introSeconds <= 0 || !ExportPane.IsVisible || _exportTab != 1) return;
            _customIntro = sound;
            _introSound = IntroSound.Custom;
            UpdateOpening();
        }

        var seconds = new TextBox { Text = RangeTime(_countdown), Width = 63, MinHeight = 26, Padding = new Thickness(5, 2) };
        Avalonia.Automation.AutomationProperties.SetName(seconds, Tr("倒数时长"));
        ToolTip.SetTip(seconds, "0.01 – 60 s");
        seconds.LostFocus += (_, _) =>
        {
            if (TryNumber(seconds.Text ?? "", out var value) && value is >= .01m and <= 60m)
            {
                if (_countdown != (double)value)
                {
                    _countdown = Math.Round((double)value * AudioTrack.Rate) / AudioTrack.Rate;
                    UpdateOpening();
                }
            }
            else Error(Tr("倒数时长") + "   0.01 – 60 s");
            seconds.Text = RangeTime(_countdown);
        };
        seconds.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) Field.Focus(); };
        var lead = VideoSwitch(Tr("倒数"), _leadIn, v =>
        {
            _leadIn = v;
            if (!v && _countBeats && _countIn == CountInPlacement.Countdown) _countIn = CountInPlacement.FillIntoSong;
            UpdateOpening();
        });
        var timing = Pair(lead, Pair(seconds, Label("s"), "Auto,Auto"), "*,Auto");
        var freeze = VideoSwitch(Tr("起点定格") + "  1.5 s", _freezeStart, v => { _freezeStart = v; UpdateOpening(); });
        var excerpt = Section(Heading(Tr("起点定格")), freeze,
            Btn(Tr("设置整曲范围以使用片头"), showRange));
        var clock = VideoSwitch(Tr("开场数拍"), _countBeats, value =>
        {
            _countBeats = value;
            if (value && !_leadIn && _countIn == CountInPlacement.Countdown) _countIn = CountInPlacement.FillIntoSong;
            UpdateOpening();
        });
        var placement = Choice([Tr("仅倒数"), Tr("不足时补入正片"), Tr("全部放在正片")], (int)_countIn);
        placement.Classes.Add("transitionPicker");
        var placementRow = RowOf(Tr("数拍位置"), placement);
        placement.SelectionChanged += (_, _) =>
        {
            if (placement.SelectedIndex < 0 || (int)_countIn == placement.SelectedIndex) return;
            _countIn = (CountInPlacement)placement.SelectedIndex;
            UpdateOpening();
        };
        var warning = Label("", 12, Palette.Warning);
        warning.Name = "ClockWarning";
        clock.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        Grid.SetColumn(clock.Children[1], 2);
        Grid.SetColumn(warning, 1);
        clock.Children.Add(warning);
        ToolTip.SetTip(clock, Tr("按初始 BPM 数拍，默认四拍。"));
        var rule = Rule();
        body.Children.Add(rule);
        body.Children.Add(timing);
        body.Children.Add(clock);
        body.Children.Add(placementRow);
        body.Children.Add(excerpt);
        return () =>
        {
            bool whole = BatchVideo || _rangeMode == 0;
            bool active = whole && _introSeconds > 0;
            opening.IsVisible = title.IsVisible = timing.IsVisible = clock.IsVisible = rule.IsVisible = whole;
            transition.IsVisible = musicRow.IsVisible = active;
            syncWipe();
            packRow.IsVisible = active && _wipeStyle == WipeStyle.External && _presetWipe == null;
            packName.Text = _transitionPack?.Name;
            ToolTip.SetTip(packName, _transitionPack?.Name);
            row.IsVisible = active && _introTrailer;
            seconds.IsEnabled = _leadIn;
            SelectOption(music, _introSound switch { IntroSound.None => 0, IntroSound.Custom => 2, _ => 1 });
            custom.IsVisible = active && _introSound == IntroSound.Custom;
            file.Text = Path.GetFileName(_customIntro?.Path);
            ToolTip.SetTip(file, _customIntro?.Path);
            excerpt.IsVisible = !whole;
            if (BatchVideo && !source.IsFocused) source.Text = RangeTime(TrailerStart);
            var cues = BatchVideo ? _batchClock : ClockCues.For(Doc, Chart);
            int fits = _countIn == CountInPlacement.Countdown
                ? cues.Fitting((long)Math.Round(WholeLead.Duration * AudioTrack.Rate)) : cues.Count;
            clock.IsEnabled = BatchVideo || cues.Count > 0;
            placementRow.IsVisible = whole && _countBeats && clock.IsEnabled;
            placement.SelectedIndex = (int)_countIn;
            warning.IsVisible = _countBeats && (!BatchVideo || _batchVideo) && fits < cues.Count;
            warning.Text = warning.IsVisible ? "⚠  " + Fmt($"至少 {cues.MinimumSeconds:0.###} 秒") : "";
            ((CheckBox)clock.Children[1]).IsChecked = _countBeats && clock.IsEnabled;
            string count = fits == cues.Count ? $"{fits}" : $"{fits}/{cues.Count}";
            ((TextBlock)clock.Children[0]).Text = Tr("开场数拍") +
                (BatchVideo || !_countBeats || warning.IsVisible ? "" : $"  {count}  ·  {cues.Bpm:0.##} BPM");
        };
    }
}
