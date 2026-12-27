// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Layout;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private bool HasAudioOutput => AudioPath != null || OutputMix != null || _alsoWave;
    private double EstimateMB(double seconds)
    {
        if (_rateMode == 2) return _videoTargetMB ?? 0;
        double rate = _rateMode == 1 ? _videoRate ?? 0 :
            8200 * Math.Pow(OutputSize.Width * OutputSize.Height / (1920d * 1080), .85) *
            Math.Pow(VideoFps / 60d, .75) * Math.Pow(2, (18 - _videoQuality) / 6d);
        return seconds * (rate + (HasAudioOutput ? _aacKbps : 0)) / 8000;
    }

    private Control EncodingControls(Action changed)
    {
        var mode = Choice([Tr("画质"), "kbps", "MB"], _rateMode);
        int[] qualityValues = [18, 22, 26], audioRates = [128, 192, 256, 320];
        var quality = Choice([Tr("高画质"), Tr("均衡"), Tr("小体积")], Array.IndexOf(qualityValues, _videoQuality));
        var encoder = Choice([Tr("自动硬件回退"), Tr("软件编码")], (int)_videoEncoder);
        var aac = Choice(audioRates.Select(v => v + " kbps").ToArray(), Array.IndexOf(audioRates, _aacKbps));
        var target = new TextBox();
        var control = new Grid();
        control.Children.Add(quality);
        control.Children.Add(target);
        void Validate()
        {
            _badRate = false;
            if (_rateMode == 1)
            {
                if (int.TryParse(target.Text, out var rate) && rate is >= 40 and <= 80000) _videoRate = rate;
                else _badRate = true;
            }
            else if (_rateMode == 2)
            {
                if (TryNumber(target.Text, out var mb) && mb is >= .1m and <= 4096m) _videoTargetMB = (double)mb;
                else _badRate = true;
            }
        }
        void Sync()
        {
            quality.IsVisible = _rateMode == 0;
            target.IsVisible = _rateMode != 0;
            encoder.IsEnabled = _rateMode != 2;
            target.Text = _rateMode == 1 ? (_videoRate ?? 8000).ToString() : Num((decimal)(_videoTargetMB ?? 20));
            target.PlaceholderText = _rateMode == 1 ? "40 – 80000 kbps" : "0.1 – 4096 MB";
            ToolTip.SetTip(target, _rateMode == 1 ? target.PlaceholderText : Tr("目标体积包含音频，使用两遍软件编码。"));
            Validate();
        }
        Sync();
        mode.SelectionChanged += (_, _) => { if (mode.SelectedIndex >= 0) { _rateMode = mode.SelectedIndex; Sync(); changed(); } };
        target.TextChanging += (_, _) => { Validate(); changed(); };
        quality.SelectionChanged += (_, _) => { if (quality.SelectedIndex >= 0) { _videoQuality = qualityValues[quality.SelectedIndex]; changed(); } };
        encoder.SelectionChanged += (_, _) => { if (encoder.SelectedIndex >= 0) { _videoEncoder = (ExportEncoder)encoder.SelectedIndex; changed(); } };
        aac.SelectionChanged += (_, _) => { if (aac.SelectedIndex >= 0) { _aacKbps = audioRates[aac.SelectedIndex]; changed(); } };
        ToolTip.SetTip(encoder, Tr("硬件编码不可用时自动回退到软件编码。两遍目标大小使用软件编码。"));
        return Section(Pair(mode, control, "92,*"), new Expander
        {
            Header = Tr("编码器") + "  /  AAC", HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = Section(RowOf(Tr("编码器"), encoder), RowOf(Tr("音频码率"), aac))
        });
    }
}
