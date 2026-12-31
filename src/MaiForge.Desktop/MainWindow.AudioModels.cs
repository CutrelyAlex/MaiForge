// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private readonly AudioAi _audioAi = new();
    private CancellationTokenSource? _audioInstall;
    private string? _installingAudio;
    private string? _audioInstallError, _audioInstallStatus;
    private event Action? AudioStatusChanged;

    private void NotifyAudioComponents()
    {
        AudioStatusChanged?.Invoke();
        RefreshComponentStatus();
        if (_audioInstall == null) _onsetRefresh?.Invoke();
    }

    private async Task InstallAudioComponent(AudioModel? model, bool withCuda)
    {
        if (_audioInstall != null || _activeModel != null) return;
        using var stop = _audioInstall = new();
        _installingAudio = model?.ToString() ?? "CUDA";
        _audioInstallError = null;
        _audioInstallStatus = Tr("验证组件");
        NotifyAudioComponents();
        try
        {
            var progress = new Progress<string>(status =>
            {
                if (_audioInstall != stop || _audioInstallStatus == status) return;
                _audioInstallStatus = status;
                NotifyAudioComponents();
            });
            if (model is { } id)
                await Task.Run(() => _audioAi.Install(id, progress, stop.Token), stop.Token);
            if (withCuda)
            {
                _installingAudio = "CUDA";
                _audioInstallStatus = "CUDA  0%";
                NotifyAudioComponents();
                await Task.Run(() => _audioAi.InstallCuda(progress, stop.Token), stop.Token);
            }
            Info(_installingAudio + "  ·  " + Tr("已安装"));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _audioInstallError = _installingAudio + "  ·  " + ex.Message;
        }
        finally
        {
            _audioInstall = null;
            _installingAudio = null;
            _audioInstallStatus = null;
            NotifyAudioComponents();
        }
    }

    private Control AudioModelPanel(TextBlock summary, out Action unsubscribe)
    {
        var title = SettingTitle(Tr("智能踩音"));
        title.FontSize = 18;
        var panel = Section(title, Rule());
        panel.Spacing = 12;
        var updates = new List<Action>();
        var status = Label("", 12, Palette.Accent);
        bool offer = _audioAi.OfferCuda;
        string cudaLabel = $"NVIDIA CUDA  ·  {_audioAi.CudaBytes / 1073741824d:0.00} GiB";
        var includeCuda = SettingCheck("audio-include-cuda", Tr("同时下载 GPU 加速包") + "  ·  " + cudaLabel, offer);
        var installCuda = Btn("", () =>
        {
            if (_installingAudio == "CUDA") _audioInstall?.Cancel();
            else _ = InstallAudioComponent(null, true);
        });
        installCuda.Tag = "install-CUDA";
        installCuda.MinWidth = 92;
        var cudaRow = Pair(Label(cudaLabel, 13), installCuda, "*,Auto");
        string cudaHint = Tr("分音和鼓击提取优先使用 GPU，不可用时自动切换到 CPU。");
        Describe(includeCuda, cudaHint);
        Describe(installCuda, cudaHint);
        foreach (var model in Enum.GetValues<AudioModel>())
        {
            bool separate = model == AudioModel.Demucs;
            var caption = Label(separate ? Tr("分离鼓组、贝斯、人声和其他声部") : Tr("识别鼓击，在时间轴上标出落点"), 13);
            var name = SettingTitle(separate ? "Demucs" : "Dettato");
            var state = Label("", 12, Palette.Muted);
            var cardTitle = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { name, state } };
            var action = Btn("", () =>
            {
                if (_installingAudio == model.ToString()) _audioInstall?.Cancel();
                else _ = InstallAudioComponent(model, includeCuda.IsVisible && includeCuda.IsChecked == true);
            });
            action.MinWidth = 92;
            action.Tag = "install-" + model;
            action.Padding = new Thickness(10, 6);
            var link = Btn("↗", () =>
            {
                var url = _audioAi.Models[model][0].Url.Split("/resolve/")[0];
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            });
            Describe(link, Tr("查看模型说明与许可"));
            link.Classes.Add("flat");
            var heading = Pair(Section(cardTitle, caption), Pair(link, action, "30,Auto"), "*,Auto");
            panel.Children.Add(new Border
            {
                Child = heading, CornerRadius = new(10), Padding = new Thickness(13, 12),
                BorderBrush = Palette.Line, BorderThickness = new Thickness(1)
            });
            updates.Add(() =>
            {
                bool installed = _audioAi.Ready(model), busy = _installingAudio == model.ToString();
                action.IsEnabled = _audioAi.Supported && _activeModel == null && (busy || _audioInstall == null);
                action.Content = busy ? Tr("取消") : installed ? Tr("重新安装") : Tr("下载");
                action.Classes.Set("flat", installed && !busy);
                Describe(action, action.Content + "  " + model);
                state.Text = $"{_audioAi.ModelBytes(model) / 1048576d:0.0} MiB" + (installed ? "  ·  " + Tr("已安装") : "");
                state.Foreground = installed ? Palette.Accent : Palette.Muted;
            });
        }
        var runtime = Label("", 12, Palette.Muted);
        var offline = Label(Tr("下载后可离线使用，音频仅在本机处理。"), 12, Palette.Muted);
        panel.Children.AddRange([includeCuda, cudaRow, runtime, offline, status]);
        void Refresh()
        {
            foreach (var update in updates) update();
            summary.Text = _installingAudio ?? Fmt($"已安装 {Enum.GetValues<AudioModel>().Count(_audioAi.Ready)} / 2");
            bool ready = _audioAi.HasRuntime, cuda = _audioAi.HasCuda, busy = _installingAudio == "CUDA";
            includeCuda.IsVisible = offer && !ready && !cuda;
            includeCuda.IsEnabled = _audioInstall == null;
            cudaRow.IsVisible = busy || offer && ready && !cuda;
            installCuda.Content = busy ? Tr("取消") : Tr("下载");
            installCuda.IsEnabled = busy || _audioInstall == null && _activeModel == null;
            runtime.Text = !_audioAi.Supported ? Tr("当前平台不支持自动安装。") :
                ready ? Tr("运行环境") + "  ·  " + Tr("已就绪") + (cuda ? "  ·  CUDA" : "") :
                _audioAi.RuntimeBytes == 0 ? Tr("找不到指定的 Python 环境。") :
                Fmt($"首次下载另含共享依赖 {Math.Ceiling(_audioAi.RuntimeBytes / 1048576d)} MiB 和 Python。");
            status.Text = _audioInstallError ?? _audioInstallStatus ?? (_activeModel == null ? "" : Tr("音频分析中…"));
            status.Foreground = _audioInstallError == null ? Palette.Accent : Palette.Danger;
            status.IsVisible = status.Text != "";
        }
        AudioStatusChanged += Refresh;
        unsubscribe = () => AudioStatusChanged -= Refresh;
        Refresh();
        return panel;
    }
}
