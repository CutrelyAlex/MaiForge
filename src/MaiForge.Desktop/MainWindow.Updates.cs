// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private readonly AppUpdates _updates;
    private CancellationTokenSource? _startupCheck;
    private AppRelease? _availableRelease;

    internal async Task CheckStartupUpdate()
    {
        if (_startupCheck != null) return;
        using var stop = _startupCheck = new CancellationTokenSource();
        try
        {
            var release = await Task.Run(() => _updates.Check(stop.Token), stop.Token);
            if (!stop.IsCancellationRequested) ShowUpdateButton(release);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // The manual check offers diagnostics and retry. Startup must stay silent.
            Trace.TraceWarning("Startup update check: {0}", ex.Message);
        }
        finally { _startupCheck = null; }
    }

    private void ShowUpdateButton(AppRelease release)
    {
        _availableRelease = release.Version > AppUpdates.Current && release.Package != null ? release : null;
        UpdateVersion.Text = _availableRelease == null ? null : $"v{release.Version}";
        UpdateAvailable.IsVisible = _availableRelease != null;
    }

    private Control VersionCard(Version version, string caption)
    {
        var mark = new Image { Source = BrandMark.Source, Width = 46, Height = 46 };
        var name = Label($"MaiForge  v{version}", 19, Palette.Text);
        name.FontWeight = FontWeight.SemiBold;
        var row = Pair(mark, Section(name, Label(caption)), "48,*");
        row.ColumnSpacing = 14;
        return row;
    }

    private Task CheckUpdates() => ShowUpdates(null);

    private async Task ShowUpdates(AppRelease? known)
    {
        _startupCheck?.Cancel();
        Pause();
        while (true)
        {
            try
            {
                var release = known ?? await UpdateProgress(null, (_, token) => _updates.Check(token));
                known = null;
                ShowUpdateButton(release);
                if (release.Version <= AppUpdates.Current)
                {
                    await Dialog(Tr("检查更新"), [VersionCard(AppUpdates.Current, Tr("当前已是最新版本。"))], Tr("关闭"));
                    return;
                }
                var link = Btn(Tr("查看发布说明") + " ↗", () =>
                    Process.Start(new ProcessStartInfo(release.Page) { UseShellExecute = true }));
                link.Classes.Add("flat");
                link.HorizontalAlignment = HorizontalAlignment.Left;
                var body = Section(VersionCard(release.Version, Fmt($"当前版本  v{AppUpdates.Current}")));
                var available = release.Package != null;
                if (!available) body.Children.Add(Label(Tr("当前平台的发行包尚未提供。")));
                int result = await Sheet(Tr("发现新版本"), body,
                    available ? [Tr("更新到新版本"), Tr("取消")] : [Tr("关闭")],
                    510, footer: link, reverseButtons: true);
                if (result != 1 || release.Package is not { } package) return;

                var parent = StagedUpdate.Installation;
                if (parent != null && !await ReadyToUpdate()) return;
                string size = $"{package.Bytes / 1048576d:0.00} MiB";
                var confirm = Section(VersionCard(release.Version, package.Entry), Rule(),
                    Pair(Label(Tr("下载大小")), Label(size, 17, Palette.Accent), "*,Auto"),
                    Label(parent == null ? Tr("将安装到单独的文件夹，保留当前开发环境。") :
                        Tr("下载并校验后，可选择重启安装。"), 12));
                confirm.Spacing = 12;
                if (await Sheet(Tr("下载更新"), confirm, [Tr("确认下载"), Tr("取消")], 490, reverseButtons: true) != 1) return;
                await InstallUpdate(package, parent);
                return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                var message = ex switch
                {
                    HttpRequestException or TimeoutException => Tr("无法连接到 GitHub，请检查网络后重试。"),
                    System.Text.Json.JsonException => Tr("无法识别正式版信息。"),
                    UnauthorizedAccessException => Tr("无法写入安装目录，请检查文件夹权限。"),
                    _ => ex.Message
                };
                if (await Dialog(Tr("更新失败"), [Label(message)], Tr("重试"), Tr("关闭")) != 1) return;
            }
        }
    }

    private async Task<T> UpdateProgress<T>(ComponentPackage? package,
        Func<IProgress<InstallProgress>, CancellationToken, Task<T>> run)
    {
        using var stop = new CancellationTokenSource();
        var bar = new ProgressBar { IsIndeterminate = package == null, Height = 5, Maximum = package?.Bytes ?? 1 };
        var status = Label(package == null ? Tr("正在检查…") : Tr("正在下载"), 13, Palette.Secondary);
        var progress = new Progress<InstallProgress>(p =>
        {
            bar.Value = p.Bytes;
            status.Text = p.Stage switch
            {
                InstallStage.Verify or InstallStage.Validate => Tr("校验并解压"),
                InstallStage.Reconnecting => Tr("正在重新连接…"),
                _ => $"{p.Bytes / bar.Maximum:P0}     {p.Bytes / 1048576d:0.0} / {bar.Maximum / 1048576d:0.0} MiB     {p.Rate / 1048576d:0.00} MiB/s"
            };
        });
        Action<int>? finish = null;
        var sheet = Sheet(package == null ? Tr("检查更新") : Tr("下载更新"), Section(status, bar),
            [package == null ? Tr("取消") : Tr("取消下载")], primaryFirst: false,
            onOpen: done => finish = done, accept: result =>
            {
                if (result != 2) stop.Cancel();
                return true;
            });
        try
        {
            var value = await run(progress, stop.Token);
            if (stop.IsCancellationRequested && value is IDisposable resource) resource.Dispose();
            stop.Token.ThrowIfCancellationRequested();
            return value;
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new TimeoutException(); }
        finally
        {
            finish?.Invoke(2);
            await sheet;
        }
    }

    private async Task<bool> ReadyToUpdate()
    {
        if (!_exports.Busy && _batchStop == null && !_applyingMedia && !_components.Busy &&
            _beatTransfer == null && _audioInstall == null && _activeModel == null && _libraryPage?.Downloading != true)
            return true;
        await Dialog(Tr("检查更新"), [Label(Tr("请在导出或下载任务结束后再更新。"))], Tr("关闭"));
        return false;
    }

    private async Task InstallUpdate(ComponentPackage package, string? parent)
    {
        string? target = parent ?? await ChooseFolder(Tr("选择新版本安装位置"));
        if (target == null) return;
        using var stage = await UpdateProgress(package, (progress, token) => _updates.Prepare(package, target, progress, token));
        if (parent == null)
        {
            var directory = stage.InstallSeparately();
            if (await Dialog(Tr("新版本已安装"), [Label(directory)], Tr("打开目录"), Tr("关闭")) == 1)
                Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? target : directory) { UseShellExecute = true });
            return;
        }
        if (await Sheet(Tr("更新已就绪"), VersionCard(Version.Parse(package.Version), Tr("重启后将自动安装新版本。")),
            [Tr("重启并更新"), Tr("取消")], reverseButtons: true) != 1) return;

        if (!await ReadyToUpdate()) return;
        Layout.IsEnabled = false;
        DeferPreRender();
        if (!await CanLeave(closing: true)) return;
        await _idleWork;
        Action<int>? finish = null;
        var waiting = Sheet(Tr("重启并更新"), new ProgressBar { Height = 5, IsIndeterminate = true }, [],
            accept: result => result == 1, onOpen: done => finish = done);
        try { await stage.HandOff(); }
        finally { finish?.Invoke(1); await waiting; }
        _closeAllowed = true;
        Close();
    }
}
