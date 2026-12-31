// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Threading;
using MaiForge.Core;
using SkiaSharp;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// A single forward decoder serves all clips. Seek to the preceding keyframe and
// keep preroll timestamps until fps selects the last frame at or before time 0.
internal sealed class BackgroundReader(int width, int height, int fps, Ffmpeg tool) : IDisposable
{
    private Process? _decoder;
    private int _frame;
    private double _origin;
    private VideoClip? _clip;
    private byte[]? _pixels;
    private bool _cached;
    private Task<string>? _log;
    private bool _end;

    public static async Task<long> DurationMs(string path, Ffmpeg tool, CancellationToken token = default, bool audio = false)
    {
        using var p = tool.Start(["-hide_banner", "-nostdin", "-i", path, "-map", audio ? "0:a:0" : "0:V:0", "-c", "copy", "-t", "0", "-f", "null", "-"]);
        var errors = p.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var stop = timeout.Token.Register(() => Ffmpeg.Stop(p));
        await p.WaitForExitAsync();
        token.ThrowIfCancellationRequested();
        return ParseDuration(p.ExitCode == 0 ? await errors : "", path);
    }

    internal static long ParseDuration(string log, string path)
    {
        var match = Regex.Match(log, @"Duration:\s*(\d+):(\d+):(\d+\.\d+)");
        double Part(int i) => double.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture);
        if (match.Success && (Part(1) * 3600 + Part(2) * 60 + Part(3)) * 1000 is > 0 and <= int.MaxValue and var ms)
            return (long)Math.Round(ms);
        throw new IOException(Tr("无法读取背景视频时长。") + " " + Path.GetFileName(path));
    }

    internal static string Scale(VideoClip clip, int width, int height) => clip.Sizing == VideoSizing.Fit
        ? $"scale={width}:{height}:force_original_aspect_ratio=decrease,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:black"
        : $"scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height}";

    // Square decoding must fill from the source, before any output-aspect crop or letterbox.
    public static VideoSample Fill(VideoSample sample) => sample.Clip is { Sizing: VideoSizing.Fit } clip
        ? sample with { Clip = clip with { Sizing = VideoSizing.Fill } } : sample;

    public bool Read(VideoSample sample, SKBitmap bitmap, CancellationToken cancel, bool sequential = false)
    {
        cancel.ThrowIfCancellationRequested();
        if (sample.Clip is not { } clip)
        {
            if (_decoder != null) Dispose();
            if (sample.Black) bitmap.Erase(SKColors.Black);
            return sample.Black;
        }
        double position = (sample.SourceTime - _origin) * fps;
        int frame = (int)Math.Round(position);
        if (_decoder == null || _clip != clip || frame < _frame || frame > _frame + fps || Math.Abs(frame - position) > .0001 ||
            !_cached && (frame == _frame || _end))
        {
            Dispose();
            _origin = sample.SourceTime;
            _clip = clip;
            _end = false;
            _frame = -1;
            frame = 0;
            string threads = sequential && Environment.ProcessorCount >= 8 ? "4" : "2";
            _decoder = tool.Start(["-v", "error", "-nostdin", "-noaccurate_seek", "-ss", _origin.ToString("0.######", CultureInfo.InvariantCulture),
                "-threads", threads, "-filter_threads", threads, "-i", clip.Source, "-map", "0:V:0", "-an", "-vf",
                $"fps={fps}:start_time=0:round=up:eof_action=pass,{Scale(clip, width, height)}", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"]);
            _log = _decoder.StandardError.ReadToEndAsync();
        }
        using var stop = cancel.Register(() => Ffmpeg.Stop(_decoder));
        var target = bitmap.GetPixelSpan();
        while (!_end && _frame < frame)
        {
            cancel.ThrowIfCancellationRequested();
            // Decode moving export frames straight into the free render slot. A frozen
            // preview or a held last frame needs an unpainted copy for repeated reads.
            bool direct = sequential && frame == _frame + 1;
            Span<byte> pixels = direct ? target : _pixels ??= new byte[width * height * 4];
            int count = _decoder.StandardOutput.BaseStream.ReadAtLeast(pixels, pixels.Length, false);
            if (count != pixels.Length)
            {
                cancel.ThrowIfCancellationRequested();
                _decoder.WaitForExit();
                if (_decoder.ExitCode != 0 || count != 0) throw new IOException(Tr("背景视频解码失败 ") + _log!.GetAwaiter().GetResult());
                if (_frame < 0 || !_cached) ReadTail(clip, cancel);
                _cached = true;
                _end = true;
                break;
            }
            _cached = !direct;
            _frame++;
        }
        if (_end) _frame = frame;
        if (_cached) _pixels!.AsSpan().CopyTo(target);
        bitmap.NotifyPixelsChanged();
        if (sample.Light < 1)
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.DrawColor(new SKColor(0, 0, 0, (byte)Math.Round(255 * (1 - sample.Light))), SKBlendMode.SrcOver);
        }
        return true;
    }

    private void ReadTail(VideoClip clip, CancellationToken cancel)
    {
        using var tail = tool.Start(["-v", "error", "-nostdin", "-sseof", "-1", "-threads", "2", "-filter_threads", "2",
            "-i", clip.Source, "-map", "0:V:0", "-an", "-vf", Scale(clip, width, height), "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"]);
        using var kill = cancel.Register(() => Ffmpeg.Stop(tail));
        var errors = tail.StandardError.ReadToEndAsync();
        _pixels ??= new byte[width * height * 4];
        bool found = false;
        while (tail.StandardOutput.BaseStream.ReadAtLeast(_pixels, _pixels.Length, false) == _pixels.Length) found = true;
        tail.WaitForExit();
        cancel.ThrowIfCancellationRequested();
        if (!found || tail.ExitCode != 0) throw new IOException(Tr("背景视频解码失败 ") + errors.GetAwaiter().GetResult());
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

// Coalesce seeks. Never wait for a decoder on the UI thread.
internal sealed class BackgroundPreview : IDisposable
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly SemaphoreSlim _request = new(0, 1);
    private sealed record Request(VideoSample Sample, bool Playing, bool Square);
    private Request? _wanted;
    private bool _disposed;
    public Task Completion { get; }
    public SKBitmap? Current { get; private set; }
    public int Width { get; }

    public BackgroundPreview(Ffmpeg tool, Action redraw, Action<string> error, int width)
    {
        Width = width;
        Completion = Task.Run(async () =>
        {
            using var normal = new BackgroundReader(width, 540, 30, tool);
            using var square = new BackgroundReader(540, 540, 30, tool);
            var decoder = normal;
            try
            {
                while (!_cancel.IsCancellationRequested)
                {
                    await _request.WaitAsync(_cancel.Token);
                    var target = Volatile.Read(ref _wanted)!;
                    var next = target.Square ? square : normal;
                    if (decoder != next) decoder.Dispose();
                    decoder = next;
                    SKBitmap? frame = new(target.Square ? 540 : width, 540, SKColorType.Bgra8888, SKAlphaType.Opaque);
                    try
                    {
                        if (!decoder.Read(target.Sample, frame, _cancel.Token)) { frame.Dispose(); frame = null; }
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (_disposed || target != _wanted && (!target.Playing || _wanted?.Playing != true ||
                                target.Sample.Clip != _wanted.Sample.Clip || target.Square != _wanted.Square)) return;
                            Current?.Dispose();
                            Current = frame;
                            frame = null;
                            redraw();
                        }, DispatcherPriority.Normal, _cancel.Token);
                    }
                    catch (IOException e)
                    {
                        decoder.Dispose();
                        Dispatcher.UIThread.Post(() => { if (!_disposed) error(e.Message); });
                    }
                    finally { frame?.Dispose(); }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Dispatcher.UIThread.Post(() => { if (!_disposed) error(e.Message); }); }
        });
    }

    public void Seek(VideoTrack track, double seconds, bool playing, bool square = false)
    {
        Seek(track.Sample(playing ? Math.Floor(seconds * 30) / 30 : seconds), playing, square);
    }

    public void Seek(VideoSample sample, bool playing, bool square = false)
    {
        var target = new Request(square ? BackgroundReader.Fill(sample) : sample, playing, square);
        if (target == _wanted) return;
        if (_wanted == null || target.Sample.Clip != _wanted.Sample.Clip ||
            target.Sample.Black != _wanted.Sample.Black || square != _wanted.Square)
        {
            Current?.Dispose();
            Current = null;
        }
        Volatile.Write(ref _wanted, target);
        if (_request.CurrentCount == 0) _request.Release();
    }
    public void Dispose()
    {
        _disposed = true;
        _cancel.Cancel();
        Current?.Dispose();
        Current = null;
    }
}
