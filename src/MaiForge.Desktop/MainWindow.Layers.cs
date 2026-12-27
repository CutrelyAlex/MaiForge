// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Threading;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private static readonly IBrush EnabledLight = Palette.Accent, DisabledLight = Palette.Disabled;
    private bool _syncLayers;
    private readonly BoardThemes _boardThemes = new();
    private readonly List<(BoardSkin Skin, string? File, MenuItem Item, TextBlock Check)> _boardItems = [];
    private MenuItem _boardMenu = null!;

    private MenuItem BoardMenu()
    {
        _boardMenu = new MenuItem { Header = Tr("主题") };
        BuildBoardItems();
        return _boardMenu;
    }

    private void BuildBoardItems()
    {
        _boardMenu.Items.Clear();
        _boardItems.Clear();
        void Add(BoardSkin skin, string label, string? file = null)
        {
            var item = CheckMenuItem(label, out var check);
            item.Click += (_, _) => Guard(() => ChangeBoard(skin, file));
            _boardItems.Add((skin, file, item, check));
            _boardMenu.Items.Add(item);
        }
        Add(BoardSkin.None, Tr("无"));
        Add(BoardSkin.Dots, Tr("点"));
        Add(BoardSkin.DotsAndRing, Tr("线"));
        if (_boardThemes.Entries.Count > 0) _boardMenu.Items.Add(new Separator());
        foreach (var (name, file) in _boardThemes.Entries) Add(BoardSkin.Custom, name, file);
        Add(BoardSkin.Custom, Tr("自定义"));
        SyncBoardMenu();
    }

    private void SyncBoardMenu()
    {
        var layers = _display.Layers;
        bool listed = _boardThemes.Entries.Any(e => e.File == layers.FramePath);
        foreach (var (skin, file, item, check) in _boardItems)
        {
            bool custom = skin == BoardSkin.Custom && file == null;
            if (custom)
            {
                item.IsVisible = !listed && !string.IsNullOrWhiteSpace(layers.FramePath);
                ToolTip.SetTip(item, layers.FramePath);
            }
            check.IsVisible = skin == layers.Skin && (skin != BoardSkin.Custom || (custom ? !listed : file == layers.FramePath));
        }
    }

    private async Task ChooseBoardFrame()
    {
        var file = await ChooseFile(Tr("选择圆框图片（透明 PNG 或 WebP）"), [".png", ".webp"]);
        if (file == null) return;
        ChangeBoard(BoardSkin.Custom, file);
        if (_boardThemes.Discover(file)) BuildBoardItems();
    }

    private void ChangeBoard(BoardSkin skin, string? file = null)
    {
        var layers = _display.Layers with { Skin = skin, FramePath = file ?? _display.Layers.FramePath };
        SetDisplay(_display with { Layers = layers }, loadFrame: skin == BoardSkin.Custom);
        SavePreviewSettings();
    }

    private bool CloseLayerMenus()
    {
        if (ZoneMenu.IsChecked != true && GuideMenu.IsChecked != true) return false;
        ZoneMenu.IsChecked = GuideMenu.IsChecked = false;
        return true;
    }

    private void WireLayers()
    {
        Judgement.IsCheckedChanged += (_, _) => SetHint(ZoneMenu, Judgement);
        Guides.IsCheckedChanged += (_, _) => SetHint(GuideMenu, Guides);
        _refreshLanguage += () => { SetHint(ZoneMenu, Judgement); SetHint(GuideMenu, Guides); };
        SetHint(ZoneMenu, Judgement);
        SetHint(GuideMenu, Guides);
        static void SetHint(ToggleButton menu, ToggleButton toggle) =>
            ToolTip.SetTip(menu, toggle.IsChecked == true ? Tr("已启用 · 点击展开或收起设置") : Tr("未启用 · 点击展开或收起设置"));

        ZoneMenu.Click += (_, _) => GuideMenu.IsChecked = false;
        GuideMenu.Click += (_, _) => ZoneMenu.IsChecked = false;
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Source is Visual v && v != LayerMenus && !LayerMenus.IsVisualAncestorOf(v)) CloseLayerMenus();
        }, RoutingStrategies.Tunnel);

        var save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        void Commit()
        {
            save.Stop();
            Guard(SavePreviewSettings);
        }
        save.Tick += (_, _) => Commit();
        Closed += (_, _) => { if (save.IsEnabled) Commit(); };
        void ChangeLayers()
        {
            if (_syncLayers) return;
            var state = _display.Layers with
            {
                Labels = ZoneLabels.IsChecked == true, Opacity = (int)ZoneOpacity.Value,
                Rings = GuideRings.IsChecked == true, Rays = GuideRays.IsChecked == true,
                Effects = HitEffects.IsChecked == true, Follow = FollowCode.IsChecked == true,
                Zones = Judgement.IsChecked == true, Guides = Guides.IsChecked == true,
                KeyNumbers = KeyNumbers.IsChecked == true
            };
            SetDisplay(_display with { Zones = state.Zones, Guides = state.Guides, Layers = state });
            TrackPlayback();
            save.Stop();
            save.Start();
        }
        foreach (ToggleButton control in new ToggleButton[] { Judgement, Guides, ZoneLabels, KeyNumbers, GuideRings, GuideRays, HitEffects, FollowCode })
            control.Click += (_, _) => ChangeLayers();
        ZoneOpacity.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty) ChangeLayers(); };
    }

    private void SyncLayers()
    {
        _syncLayers = true;
        var layers = _display.Layers;
        SyncBoardMenu();
        KeyNumbers.IsChecked = layers.KeyNumbers;
        Judgement.IsChecked = layers.Zones;
        Guides.IsChecked = layers.Guides;
        ZoneLight.Fill = layers.Zones ? EnabledLight : DisabledLight;
        GuideLight.Fill = layers.Guides ? EnabledLight : DisabledLight;
        ZoneLabels.IsChecked = layers.Labels;
        ZoneOpacity.Value = layers.Opacity;
        ZonePercent.Text = $"{layers.Opacity}%";
        GuideRings.IsChecked = layers.Rings;
        GuideRays.IsChecked = layers.Rays;
        HitEffects.IsChecked = layers.Effects;
        FollowCode.IsChecked = layers.Follow;
        _syncLayers = false;
    }
}
