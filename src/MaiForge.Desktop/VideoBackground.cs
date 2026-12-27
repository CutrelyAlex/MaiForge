// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Threading;
using SkiaSharp;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

/// <summary>Forward decoder for local background video. Seeks restart decoding at the requested frame.</summary>
internal sealed class BackgroundReader(string path, int width, int height, int fps, Ffmpeg tool, double origin = 0) : IDisposable
{
    private Process? _decoder;
    private int _frame = -1;
    private bool _end;
    private readonly byte[] _pixels = new byte[width * height * 4];
    private Task<string>? _log;
    private bool _hasFrame;
    public void Read(int frame, SKBitmap bitmap, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (origin < 0) frame = Math.Max(0, frame + (int)Math.Floor(origin * fps));
        if (_decoder == null || frame < _frame || frame > _frame + fps)
        {
            Dispose();
            _end = false;
            _hasFrame = false;
            _frame = frame - 1;
            decimal time = (decimal)Math.Max(0, origin) + (decimal)frame / fps;
            _decoder = tool.Start(["-v", "error", "-nostdin", "-ss", MaiForge.Simai.Notation.Decimal(Math.Max(0, time)),
                "-threads", "2", "-filter_threads", "2", "-i", path, "-an", "-vf", $"fps={fps}:round=up,scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height}",
                "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"]);
            _log = _decoder.StandardError.ReadToEndAsync();
        }
        using var stop = cancel.Register(() => Ffmpeg.Stop(_decoder));
        while (!_end && _frame < frame)
        {
            cancel.ThrowIfCancellationRequested();
            var stream = _decoder.StandardOutput.BaseStream;
            var count = stream.ReadAtLeast(_pixels, _pixels.Length, false);
            if (count != _pixels.Length)
            {
                cancel.ThrowIfCancellationRequested();
                _decoder.WaitForExit();
                if (_decoder.ExitCode != 0) throw new IOException(Tr("背景视频解码失败 ") + _log!.GetAwaiter().GetResult());
                // Seeking directly beyond a short PV must hold its last frame,
                // just like decoding continuously from the beginning.
                if (!_hasFrame)
                {
                    using var tail = tool.Start(["-v", "error", "-nostdin", "-sseof", "-1", "-threads", "2", "-filter_threads", "2",
                        "-i", path, "-an", "-vf", $"scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height}",
                        "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"]);
                    using var kill = cancel.Register(() => Ffmpeg.Stop(tail));
                    var errors = tail.StandardError.ReadToEndAsync();
                    while (tail.StandardOutput.BaseStream.ReadAtLeast(_pixels, _pixels.Length, false) == _pixels.Length)
                        _hasFrame = true;
                    tail.WaitForExit();
                    cancel.ThrowIfCancellationRequested();
                    if (!_hasFrame || tail.ExitCode != 0) throw new IOException(Tr("背景视频解码失败 ") + errors.GetAwaiter().GetResult());
                }
                _end = true;
                break;
            }
            _hasFrame = true;
            _frame++;
        }
        if (_end) _frame = frame;
        Marshal.Copy(_pixels, 0, bitmap.GetPixels(), _pixels.Length);
        bitmap.NotifyPixelsChanged();
    }
    public void Dispose()
    {
        if (_decoder == null) return;
        Ffmpeg.Stop(_decoder);
        _decoder.WaitForExit(1500);
        _decoder.Dispose();
        _decoder = null;
    }
}

/// <summary>One decoder and at most one pending preview request. Slow frames cannot block chart editing.</summary>
internal sealed class BackgroundPreview : IDisposable
{
    private readonly CancellationTokenSource _cancel = new();
    public Task Completion { get; }
    private readonly SemaphoreSlim _request = new(0, 1);
    private int _wanted = -1;
    private bool _disposed;
    public SKBitmap? Current { get; private set; }
    public string Path { get; }
    public bool Square { get; }
    public BackgroundPreview(string path, Ffmpeg tool, Action redraw, Action<string> error, bool square = false)
    {
        Path = path;
        Square = square;
        int width = square ? 540 : 960;
        Completion = Task.Run(async () =>
        {
            try
            {
                using var decoder = new BackgroundReader(path, width, 540, 30, tool);
                while (!_cancel.IsCancellationRequested)
                {
                    await _request.WaitAsync(_cancel.Token);
                    int target = Volatile.Read(ref _wanted);
                    SKBitmap? frame = new(width, 540, SKColorType.Bgra8888, SKAlphaType.Opaque);
                    try
                    {
                        decoder.Read(target, frame, _cancel.Token);
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (_disposed) return;
                            Current?.Dispose();
                            Current = frame;
                            frame = null;
                            redraw();
                        }, DispatcherPriority.Normal, _cancel.Token);
                    }
                    finally { frame?.Dispose(); }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Dispatcher.UIThread.Post(() => { if (!_disposed) error(e.Message); }); }
        });
    }
    public void Seek(double seconds)
    {
        int target = (int)Math.Max(0, Math.Floor(seconds * 30));
        if (Interlocked.Exchange(ref _wanted, target) != target && _request.CurrentCount == 0) _request.Release();
    }
    public void Dispose()
    {
        _disposed = true;
        _cancel.Cancel();
        Current?.Dispose();
        Current = null;
    }
}
