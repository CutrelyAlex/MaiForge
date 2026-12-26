// SPDX-License-Identifier: GPL-3.0-only
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// Owned by the editor, not the sheet. All state changes and notifications run on the UI context.
internal sealed class MediaComponents(string root, string? selected, Action<string?> remember,
    ComponentInstaller? installer = null, Func<string, string?>? environment = null)
{
    private readonly Func<string, string?> _env = environment ?? Environment.GetEnvironmentVariable;
    private CancellationTokenSource? _cancel;
    private Task _work = Task.CompletedTask;
    public event Action? Changed;
    public string Target { get; } = Path.Combine(Path.GetFullPath(root), "tools", ComponentPackage.Executable);
    public Ffmpeg? Active { get; private set; }
    public Ffmpeg Tool => Active ?? throw new InvalidOperationException(Tr("需要音视频组件"));
    public string? Selected { get; private set; } = selected;
    public bool Busy => _cancel != null;
    public InstallProgress? Progress { get; private set; }
    public string? Message { get; private set; }
    public bool Failed { get; private set; }
    public bool Checked { get; private set; }
    public bool Ready(MediaFeature needs) => Active?.Supports(needs) == true && Active.Unchanged();

    private IEnumerable<(string File, ToolSource Source)> Candidates(string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred))
            yield return (preferred, string.Equals(preferred, Target, StringComparison.OrdinalIgnoreCase)
                ? ToolSource.Managed : ToolSource.Selected);
        if (_env("MAIFORGE_FFMPEG") is { Length: > 0 } configured)
            yield return (configured.Trim('"'), ToolSource.Environment);
        yield return (Target, ToolSource.Managed);
        // Finder-launched apps often have a minimal PATH. Prefer the native Homebrew prefix.
        if (OperatingSystem.IsMacOS() && environment == null)
        {
            bool arm = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64;
            yield return (arm ? "/opt/homebrew/bin/ffmpeg" : "/usr/local/bin/ffmpeg", ToolSource.System);
            yield return (arm ? "/usr/local/bin/ffmpeg" : "/opt/homebrew/bin/ffmpeg", ToolSource.System);
        }
        foreach (var item in (_env("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string folder = item.Trim().Trim('"');
            if (Path.IsPathFullyQualified(folder)) yield return (Path.Combine(folder, ComponentPackage.Executable), ToolSource.System);
        }
    }

    private async Task<(Ffmpeg? Tool, string? Warning)> Find(string? preferred, CancellationToken token)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? warning = null;
        foreach (var (file, source) in Candidates(preferred))
        {
            token.ThrowIfCancellationRequested();
            if (!visited.Add(file)) continue;
            if (!Path.IsPathFullyQualified(file) || !File.Exists(file))
            {
                if (file == preferred || source == ToolSource.Environment)
                    warning = Tr("指定的路径无效，已尝试自动查找。");
                continue;
            }
            try { return (await Ffmpeg.Probe(file, source, token), warning); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException or InvalidDataException)
            {
                warning ??= e.Message;
            }
        }
        return (null, warning);
    }

    private Task Start(Func<CancellationToken, Task> operation, bool download = false)
    {
        if (Busy) return _work;
        _cancel = new();
        Failed = false;
        Message = null;
        Progress = download ? new(InstallStage.Download) : null;
        _work = Run(operation, _cancel);
        Changed?.Invoke();
        return _work;
    }

    private async Task Run(Func<CancellationToken, Task> operation, CancellationTokenSource owner)
    {
        await Task.Yield();
        try { await operation(owner.Token); }
        catch (OperationCanceledException) when (owner.IsCancellationRequested) { Message = Tr("已取消"); }
        catch (OperationCanceledException) { Failed = true; Message = Tr("连接超时，请重试或选择本地文件。"); }
        catch (HttpRequestException e)
        {
            Failed = true;
            Message = Tr("下载失败，请检查网络后重试或选择本地文件。") + (e.StatusCode is { } status ? $" ({(int)status})" : "");
        }
        catch (Exception e) { Failed = true; Message = e.Message; }
        finally
        {
            _cancel = null;
            owner.Dispose();
            Progress = null;
            Changed?.Invoke();
        }
    }

    public Task Cancel()
    {
        _cancel?.Cancel();
        return _work;
    }

    public Task Scan(bool automatic = false, bool updates = false) => Start(async token =>
    {
        var result = await Task.Run(() => Find(automatic ? null : Selected, token), token);
        token.ThrowIfCancellationRequested();
        if (automatic) SaveChoice(null);
        Active = result.Tool;
        Checked = true;
        Message = result.Warning;
        if (updates && Message == null) Message = UpdateStatus(Active?.Version);
    });

    // Only offer builds with a digest pinned in this version of MaiForge.
    internal static string UpdateStatus(string? version)
    {
        var available = ComponentPackage.Current.Version;
        if (version == null) return Fmt($"可安装版本  {available}");
        if (!Version.TryParse(version.TrimStart('n').Split('-')[0], out var current))
            return Fmt($"无法比较版本。内置清单提供 {available}。");
        return current < Version.Parse(available) ? Fmt($"可更新到 {available}，点击安装即可更新。")
            : Fmt($"内置清单没有更新的版本（{available}）。");
    }

    private void SaveChoice(string? path)
    {
        if (Selected == path) return;
        remember(path);
        Selected = path;
    }

    public Task Select(string path) => Start(async token =>
    {
        var source = string.Equals(path, Target, StringComparison.OrdinalIgnoreCase) ? ToolSource.Managed : ToolSource.Selected;
        var result = await Task.Run(() => Ffmpeg.Probe(path, source, token), token);
        token.ThrowIfCancellationRequested();
        SaveChoice(result.Executable);
        Active = result;
        Checked = true;
    });

    public Task Install() => Start(async token =>
    {
        var progress = new Progress<InstallProgress>(value =>
        {
            if (_cancel?.Token != token) return;
            Progress = value;
            Changed?.Invoke();
        });
        var result = await Task.Run(() => (installer ?? ComponentInstaller.Default).Install(Target, progress, token), token);
        Active = result;
        Checked = true;
        SaveChoice(Target);
    }, download: true);
}
