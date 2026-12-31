// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private static string SizeMB(double mb) => mb switch
    {
        < .001 => "<0.001",
        < .1 => mb.ToString("0.###"),
        < 1 => mb.ToString("0.##"),
        _ => mb.ToString("0.#")
    };

    private (string Text, string Tip) MovieSize(ExportRange range)
    {
        var options = MovieOptions();
        int key = MovieEstimateKey(options, range);
        long? previous = _exports.Jobs.LastOrDefault(j => j.EstimateKey == key && j.State == ExportState.Completed)?.OutputBytes;
        long? cached = _idleCompleted == key ? _idleVideoBytes : null;
        var size = ExportSize.Estimate(options, range, _scene, OutputTrack != null || AudioPath != null,
            _editor.Video.Visible || _pendingVideo != null, cached, previous);
        string Format(double plus)
        {
            if (size.Limit) return $"≤ {Math.Ceiling((decimal)(size.High + plus) * 1000) / 1000:0.###} MB";
            string high = SizeMB(size.High + plus);
            if (size.High + plus < .001) return high + " MB";
            string low = size.Low + plus < .001 ? "0" : SizeMB(size.Low + plus);
            return low == high ? $"≈ {high} MB" : $"≈ {low}–{high} MB";
        }
        string tip = size.Limit ? Tr("上限仅适用于 MP4，包含内嵌音频。独立 WAV 另计。")
            : previous != null ? Tr("参考当前工程在相同设置下的上次导出。")
            : cached != null ? Tr("根据完整预渲染片段和音频码率估算。")
            : options.VideoKbps != null ? Tr("按目标码率估算，实际码率可能波动。")
            : Tr("按音符密度和画面设置估算。背景、特效和编码器会影响实际大小，可能超出范围。");
        if (options.WritesWave) tip = $"MP4  {Format(0)}\nWAV  {SizeMB(size.Wave)} MB\n" + tip;
        if (options.Intro + options.Lead.Duration > 0)
        {
            var parts = new List<string>();
            if (options.Intro > 0) parts.Add($"{Tr("片头")} {options.Intro:0.###} s");
            if (options.Lead.Duration > 0)
                parts.Add($"{(options.Lead.Frozen ? Tr("起点定格") : Tr("倒数"))} {options.Lead.Duration:0.###} s");
            parts.Add($"{Tr("正片")} {range.Duration:0.###} s");
            tip = string.Join("  +  ", parts) + "\n" + tip;
        }
        return (Format(size.Wave), tip);
    }

    private Control EncodingControls(Action changed)
    {

        int[] qualityValues = [18, 22, 26], audioRates = [128, 192, 256, 320];
        var quality = Options([Tr("高画质"), Tr("均衡"), Tr("小体积")], Array.IndexOf(qualityValues, _videoQuality),
            i => { _videoQuality = qualityValues[i]; changed(); });
        var encoder = Options([Tr("自动编码"), Tr("软件编码")], (int)_videoEncoder, i => { _videoEncoder = (ExportEncoder)i; changed(); });
        var aac = Options(audioRates.Select(v => v.ToString()).ToArray(), Array.IndexOf(audioRates, _aacKbps), i => { _aacKbps = audioRates[i]; changed(); });
        var target = new TextBox { Tag = "encoding-target" };
        var unit = Label("", 12);
        unit.Tag = "encoding-unit";
        var input = Pair(target, unit, "*,Auto");
        string rateDraft = (_videoRate ?? 8000).ToString();
        string sizeDraft = Num((decimal)(_videoTargetMB ?? 20));
        bool syncing = false;
        var control = new Grid { Children = { quality, input } };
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
            target.Classes.Set("invalidValue", _badRate);
        }
        void Sync()
        {
            quality.IsVisible = _rateMode == 0;
            input.IsVisible = _rateMode != 0;
            encoder.IsEnabled = _rateMode != 2;
            SelectOption(encoder, (int)(_rateMode == 2 ? ExportEncoder.Software : _videoEncoder));
            syncing = true;
            target.Text = _rateMode == 1 ? rateDraft : sizeDraft;
            syncing = false;
            unit.Text = _rateMode == 1 ? "kbps" : "MB";
            target.PlaceholderText = _rateMode == 1 ? "40 – 80000" : "0.1 – 4096";
            Describe(target, (_rateMode == 1 ? Tr("视频码率") : Tr("体积上限")) + " · " + target.PlaceholderText + " " + unit.Text);
            if (_rateMode == 2) ToolTip.SetTip(target, Tr("上限仅适用于 MP4，包含内嵌音频。独立 WAV 另计。") + "  " + target.PlaceholderText + " MB");
            Validate();
        }
        Sync();
        var mode = Options([Tr("画质"), Tr("码率"), Tr("体积上限")], _rateMode, i => { _rateMode = i; Sync(); changed(); });
        target.TextChanging += (_, _) =>
        {
            if (syncing) return;
            if (_rateMode == 1) rateDraft = target.Text ?? "";
            if (_rateMode == 2) sizeDraft = target.Text ?? "";
            Validate();
            changed();
        };
        ToolTip.SetTip(encoder, Tr("硬件编码不可用时自动回退到软件编码。两遍目标大小使用软件编码。"));
        return Section(mode, control, Heading(Tr("编码器")), encoder, Heading("AAC  ·  kbps"), aac);
    }
}
