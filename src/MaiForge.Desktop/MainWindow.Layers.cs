// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private bool _syncLayers;

    private void WireLayers()
    {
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
