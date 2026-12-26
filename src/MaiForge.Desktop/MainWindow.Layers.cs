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
    private static readonly IBrush EnabledLight = Brush.Parse("#60DFC0"), DisabledLight = Brush.Parse("#737C8C");
    private bool _syncLayers;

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
            var state = new LayerOptions(ZoneLabels.IsChecked == true, (int)ZoneOpacity.Value,
                GuideRings.IsChecked == true, GuideRays.IsChecked == true, HitEffects.IsChecked == true,
                FollowCode.IsChecked == true, Judgement.IsChecked == true, Guides.IsChecked == true);
            SetDisplay(_display with { Zones = state.Zones, Guides = state.Guides, Layers = state });
            TrackPlayback();
            save.Stop();
            save.Start();
        }
        foreach (ToggleButton control in new ToggleButton[] { Judgement, Guides, ZoneLabels, GuideRings, GuideRays, HitEffects, FollowCode })
            control.Click += (_, _) => ChangeLayers();
        ZoneOpacity.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty) ChangeLayers(); };
    }

    private void SyncLayers()
    {
        _syncLayers = true;
        var layers = _display.Layers;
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
