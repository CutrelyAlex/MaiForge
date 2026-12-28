// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// MajdataViewAlpha v0.6.2: Collaboration/GroupControl.cs, RoomProtocol.cs and
// MajdataEdit/{ChartListPlayback,MultiWindowControl}.cs. Edit parses maidata
// and owns the paired Unity View, audio clock and recorder. No Majson synthesis.
internal sealed class AlphaPlayer : IAsyncDisposable
{
    internal sealed record Command(string Action, string Batch, string Session, long ProcessStart,
        string ChartDirectory = "", int Difficulty = 4, double Seconds = -1, long StartUtc = 0,
        int Width = 1080, int Height = 1080, int Fps = 60, double IntroDuration = 0,
        string FileName = "out.mp4", bool IncludeMusic = true, int X = 0, int Y = 0);
    internal sealed record Reply(bool Ok, string Message, bool Ready, bool Playing, bool Recording,
        bool Ended, double Position, double Duration, double IntroDuration, string ChartDirectory = "", string Title = "",
        int X = 0, int Y = 0);

    internal static string? FindEditor(string? root)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root)) return null;
        var editor = Path.Combine(root, "App", "MajdataEdit", "MajdataEdit.exe");
        var view = Path.Combine(root, "App", "MajdataView", "MajdataView.exe");
        return File.Exists(editor) && File.Exists(view) ? editor : null;
    }

    private readonly Process _edit;
    private readonly string _sessions;
    private readonly long _start;
    private readonly string _batch = Guid.NewGuid().ToString("N");
    private string? _id;
    private string _folder = "";
    private int _difficulty;
    internal Task<AlphaTiming> ReadTiming(CancellationToken token) =>
        AlphaTiming.Load(Path.Combine(_sessions, _id!, "ChartWork", "majdata-" + _id + ".json"),
            _folder, _difficulty, token);
    private string RecordingRoot => Path.Combine(_sessions, "RecordBatches", _batch);
    internal AlphaPlayer(string root)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException(Tr("原版 MajdataViewAlpha 仅支持 Windows。"));
        var file = FindEditor(root) ?? throw new FileNotFoundException(Tr("请选择包含 App 目录的 MajdataAlpha 完整发行包。"));
        _sessions = Path.Combine(Path.GetDirectoryName(file)!, "Cache", "Sessions");
        // Let the original AlphaSession allocate ports and register its own process.
        var start = new ProcessStartInfo(file, "--batch-worker")
        {
            WorkingDirectory = Path.GetDirectoryName(file)!, UseShellExecute = false,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        start.Environment.Remove("MAJDATA_PLAYBACK_VIEW_SESSION");
        start.Environment.Remove("MAJDATA_STARTUP_ORIGIN");
        _edit = Process.Start(start) ?? throw new IOException(Tr("无法启动 MajdataViewAlpha。"));
        _start = _edit.StartTime.ToUniversalTime().Ticks;
    }

    private string? Session()
    {
        if (!Directory.Exists(_sessions)) return null;
        foreach (string folder in Directory.EnumerateDirectories(_sessions))
        {
            var id = Path.GetFileName(folder);
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            try
            {
                var data = File.ReadAllLines(Path.Combine(folder, "session.txt"));
                if (data.Length == 10 && data[9] == "1" && int.TryParse(data[4], out var pid) && pid == _edit.Id &&
                    long.TryParse(data[5], out var start) && start == _start) return id;
            }
            catch (IOException) { } // The registry is updated atomically on startup.
        }
        return null;
    }

    internal static async Task<Reply> Exchange(Stream pipe, Command command, CancellationToken token)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(command);
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, payload.Length);
        await pipe.WriteAsync(length, token);
        await pipe.WriteAsync(payload, token);
        await pipe.ReadExactlyAsync(length, token);
        int size = BinaryPrimitives.ReadInt32BigEndian(length);
        if (size is < 1 or > 16_000_000) throw new InvalidDataException();
        var result = new byte[size];
        await pipe.ReadExactlyAsync(result, token);
        return JsonSerializer.Deserialize<Reply>(result) ?? throw new InvalidDataException();
    }

    private Command Request(string action) => new(action, _batch, _id!, _start);

    private async Task<Reply> Send(Command command, CancellationToken token, bool require = true)
    {
        if (_edit.HasExited) throw new IOException(Tr("MajdataViewAlpha 已退出。"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(command.Action is "prepare-play" or "prepare-record" or "batch-open" or "commit-record" ? 180 : 12));
        try
        {
            await using var pipe = new NamedPipeClientStream(".", "MajdataAlpha.GroupControl." + _edit.Id,
                PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(2500, timeout.Token);
            var result = await Exchange(pipe, command, timeout.Token);
            if (require && !result.Ok) throw new IOException("MajdataViewAlpha · " + result.Message);
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException(Tr("MajdataViewAlpha 连接超时。")); }
    }

    internal async Task<Reply> Open(string folder, string difficulty, CancellationToken token)
    {
        if (!int.TryParse(difficulty, out int level) || level is < 1 or > 7)
            throw new InvalidOperationException(Tr("原版预览只支持难度 1–7。"));
        var deadline = DateTime.UtcNow.AddSeconds(120);
        Reply? last = null;
        bool opened = false;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            if (_edit.HasExited) throw new IOException(Tr("MajdataViewAlpha 已退出。"));
            _id ??= Session();
            if (_id != null)
            {
                try
                {
                    last = opened ? await Status(token) :
                        await Send(Request("batch-open") with { ChartDirectory = folder, Difficulty = level - 1 }, token, false);
                    opened = last.Ok;
                    if (opened && last.Ready)
                    {
                        if (!Path.GetFullPath(last.ChartDirectory).Equals(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
                            throw new IOException(Tr("原版组件未打开当前谱面。"));
                        _folder = folder;
                        _difficulty = level - 1;
                        return last;
                    }
                    if (!last.Ok && !last.Message.Contains("启动") && !last.Message.Contains("未确认停止"))
                        throw new IOException("MajdataViewAlpha · " + last.Message);
                }
                catch (TimeoutException) when (!opened && last == null) { }
            }
            await Task.Delay(300, token);
        }
        throw new TimeoutException(Tr("MajdataViewAlpha 连接超时。") + last?.Message);
    }

    internal Task<Reply> Status(CancellationToken token) => Send(Request("status"), token);
    internal Task<Reply> Stop(CancellationToken token) => Send(Request("stop"), token);
    private async Task<Reply> WhenReady(Command command, CancellationToken token)
    {
        var until = DateTime.UtcNow.AddSeconds(40);
        while (true)
        {
            // Edit refreshes the View heartbeat between preparation and commit.
            // Recompute the UTC start for each attempt, and only retry a rejected
            // precondition. Never replay a command after an ambiguous timeout.
            if (command.Action is "commit-play" or "commit-record")
                command = command with { StartUtc = DateTime.UtcNow.AddMilliseconds(
                    command.Action == "commit-play" ? 450 : 300).Ticks };
            var reply = await Send(command, token, false);
            if (reply.Ok || !reply.Message.Contains("配对 View") || DateTime.UtcNow > until)
                return reply;
            await Task.Delay(400, token);
        }
    }

    internal async Task<Reply> Prepare(double position, CancellationToken token)
    {
        var result = await WhenReady(Request("prepare-play") with { Seconds = Math.Max(0, position) }, token);
        if (!result.Ok) throw new IOException("MajdataViewAlpha · " + result.Message);
        return result;
    }

    internal async Task<Reply> Play(double position, CancellationToken token)
    {
        await Prepare(position, token);
        var result = await WhenReady(Request("commit-play"), token);
        if (!result.Ok) throw new IOException("MajdataViewAlpha · " + result.Message);
        return result;
    }

    internal sealed class StartupFailure(string message) : IOException(message);

    // Keep only the native video stream. The final pass adds MaiForge's intro,
    // count-in, soundtrack and overlays.

    internal async Task Record(string destination, int width, int height, int fps, CancellationToken token)
    {
        // Match View's client area before recording. In 0.6.2 a late window
        // restore after a ready-state race otherwise aborts the very first frame.
        var window = await Status(token);
        await Send(Request("layout") with { X = window.X, Y = window.Y, Width = width, Height = height }, token, false);
        await Task.Delay(650, token);
        var request = Request("prepare-record") with
        {
            Width = width, Height = height, Fps = fps <= 60 ? 60 : 120, IncludeMusic = false, IntroDuration = 0
        };
        var path = Path.Combine(RecordingRoot, request.FileName);
        var ready = await WhenReady(request, token);

        // In v0.6.2 Edit can sample the old "not recording" flag immediately
        // before View posts its ready receipt. Only the fresh receipt for this
        // process's private batch can confirm that the recorder actually started.
        if (!ready.Ok && ready.Message.Contains("录制准备未完成"))
        {
            for (int i = 0; i < 150 && !File.Exists(path + ".ready"); i++) await Task.Delay(100, token);
            if (!File.Exists(path + ".ready")) throw new StartupFailure("MajdataViewAlpha · " + ready.Message);
            // This batch has a single View. Use an immediate UTC start so the
            // recorder only needs one read of the completion gate.
            var gate = path + ".start";
            await File.WriteAllTextAsync(gate + ".tmp", DateTime.UtcNow.Ticks.ToString(
                System.Globalization.CultureInfo.InvariantCulture), token);
            File.Move(gate + ".tmp", gate);
        }
        else
        {
            if (!ready.Ok) throw new IOException("MajdataViewAlpha · " + ready.Message);
            if (!File.Exists(path + ".ready")) throw new IOException(Tr("原版录制未就绪。"));
            var committed = await WhenReady(request with { Action = "commit-record" }, token);
            if (!committed.Ok) throw new IOException("MajdataViewAlpha · " + committed.Message);
        }
        var firstFrameDeadline = DateTime.UtcNow.AddSeconds(25);
        var deadline = DateTime.UtcNow.AddHours(2);
        DateTime? inactive = null;
        while (!File.Exists(path + ".done"))
        {
            await Task.Delay(700, token);
            // A View which fails while reading the gate can still report
            // Recording indefinitely. No MP4 is created until frames arrive.
            if (DateTime.UtcNow > firstFrameDeadline && (!File.Exists(path) || new FileInfo(path).Length == 0))
                throw new StartupFailure(Tr("原版录制未就绪。"));
            var state = await Status(token);
            if (state.Recording) inactive = null;
            else inactive ??= DateTime.UtcNow;
            // The status heartbeat can go stale during initial loading and MP4 finalization.
            if ((DateTime.UtcNow - inactive > TimeSpan.FromSeconds(35) || DateTime.UtcNow > deadline)
                && !File.Exists(path + ".done"))
                throw new IOException(Tr("原版录制中断。") + state.Message);
        }
        await using var input = File.OpenRead(path);
        if (input.Length == 0) throw new InvalidDataException(Tr("原版录制中断。"));
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
        await input.CopyToAsync(output, token);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            if (!_edit.HasExited && (_id ??= Session()) != null)
                await Send(Request("batch-close"), stop.Token);
            await _edit.WaitForExitAsync(stop.Token);
        }
        catch (Exception)
        {
            // Only terminate the private worker we launched, never another editor.
            try { if (!_edit.HasExited) _edit.Kill(entireProcessTree: true); }
            catch (Exception e) { Debug.WriteLine(e); }
        }
        finally
        {
            _edit.Dispose();
            try { if (Directory.Exists(RecordingRoot)) Directory.Delete(RecordingRoot, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Debug.WriteLine(e); }
        }
    }
}
