// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Threading;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed class PreviewRenderer : IDisposable
{
    internal const int WarmupMilliseconds = 4000;
    private readonly BlockingCollection<Action> _jobs = new();
    private readonly CancellationTokenSource _shutdown = new();
    private Thread? _thread;
    private PreviewGpu? _gpu;
    private Task _warming = Task.CompletedTask;
    private readonly HashSet<string> _selected = [];
    private readonly HashSet<int> _hidden = [];
    private object? _layers;
    private int _revision;
    private int _percent = 100;
    private bool _playing;
    private bool _disposed;
    private Scene? _failedScene;
    internal string? Failure { get; private set; }

    // Only this window's Field gets a renderer. Export frames, timeline drawings
    // and auxiliary overlays have separate Ink instances.
    internal void Begin(bool playing, int percent, object? layers, HashSet<int> hidden, HashSet<string> selected)
    {
        if (_percent != percent || _playing != playing) Failure = null;
        if (_playing != playing || _percent != percent || _layers != layers || !_hidden.SetEquals(hidden)
            || !_selected.SetEquals(selected))
        {
            _revision++;
            _layers = layers;
            _hidden.Clear(); _hidden.UnionWith(hidden);
            _selected.Clear(); _selected.UnionWith(selected);
        }
        _playing = playing;
        _percent = percent;
    }

    private Task<T> Submit<T>(Func<PreviewGpu, T> work)
    {
        if (_thread == null)
        {
            _thread = new Thread(() =>
            {
                try { foreach (var run in _jobs.GetConsumingEnumerable()) run(); }
                finally { _gpu?.Dispose(); _jobs.Dispose(); }
            }) { Name = "MaiForge preview", IsBackground = true };
            _thread.Start();
        }
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _jobs.Add(() =>
        {
            try
            {
                using var pool = PreviewDevice.AutoreleasePool();
                done.SetResult(work(_gpu ??= new PreviewGpu()));
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
                if (_gpu?.Lost == true) { _gpu.Dispose(); _gpu = null; }
            }
        });
        return done.Task;
    }

    internal async Task WarmAsync(Scene scene, Action<int> progress, Action repaint)
    {
        if (_shutdown.IsCancellationRequested) return;
        Failure = null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        // Leave time for timer granularity and the next UI pass to hide the sheet.
        budget.CancelAfter(WarmupMilliseconds - 100);
        var stop = budget.Token;
        var task = _warming = Submit(gpu =>
        {
            gpu.Warm(scene, p => Dispatcher.UIThread.Post(() =>
            {
                if (!stop.IsCancellationRequested) progress(p);
            }), stop);
            return true;
        });
        try { await task.WaitAsync(stop); if (!stop.IsCancellationRequested) progress(100); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // A driver call already in flight cannot be interrupted. Never queue
            // a blocking UI draw behind it after the opening deadline expires.
            _ = FinishWarmup(task, repaint);
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        finally { budget.Cancel(); }
    }

    private async Task FinishWarmup(Task task, Action repaint)
    {
        try { await task; }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        if (!_shutdown.IsCancellationRequested && task == _warming) repaint();
    }

    internal double SampleTime(double seconds, Scene scene) =>
        _playing && scene.Alpha?.HasHistory == true ? Math.Round(seconds * PreviewGpu.HistoryRate) / PreviewGpu.HistoryRate : seconds;

    internal void DrawTransition(Ink ink, float width, float height, Action<Ink> draw) =>
        DrawFrame(ink, width, height, null, (gpu, info) => gpu.DrawTransition(info, width, height, draw));

    internal void Draw(Ink ink, float width, float height, Scene scene, double seconds, Display display,
        Artwork art, SKBitmap? background, int active, int target, float fade, MuriReport? judgement,
        Delegate? hidden, ScreenFilters? filter, Action<Ink, double> sample, Action<Ink>? overlay = null)
    {
        var key = new PreviewGpu.FrameKey(scene, display, width, height, art.Skin, art.AlphaImages,
            art.BoardFrame, background, active, target, fade, judgement, hidden, _revision);
        // A new background invalidates all previous trail samples.
        bool reuse = _playing && filter?.Trail == true && scene.Alpha?.HasHistory == true;
        DrawFrame(ink, width, height, scene, (gpu, info) => gpu.Draw(key, info, filter, seconds, reuse, sample, overlay));
    }

    private void DrawFrame(Ink ink, float width, float height, Scene? scene, Func<PreviewGpu, SKImageInfo, SKBitmap> draw)
    {
        if (_shutdown.IsCancellationRequested) return;
        var bounds = SKRect.Create(width, height);
        if (!_warming.IsCompleted)
        {
            ink.Box(0, 0, width, height, 0x131519);
            return;
        }
        if (Failure == null || scene != _failedScene)
        {
            var matrix = ink.C.TotalMatrix;
            int Pixels(float size, float scale) => Math.Max(1, (int)Math.Round(size * Math.Abs(scale) * _percent / 100d));
            var info = new SKImageInfo(Pixels(width, matrix.ScaleX), Pixels(height, matrix.ScaleY),
                SKColorType.Bgra8888, SKAlphaType.Premul);
            try
            {
                // Keep sample's scene and media leases valid until the device has
                // finished. No UI controls are accessed by the sampling callback.
                var frame = Submit(gpu => draw(gpu, info)).GetAwaiter().GetResult();
                using var image = SKImage.FromPixels(info, frame.GetPixels(), frame.RowBytes);
                ink.C.DrawImage(image, bounds, new SKSamplingOptions(SKFilterMode.Linear));
                _failedScene = null;
                Failure = null;
                return;
            }
            catch (Exception ex)
            {
                _failedScene = scene;
                Failure = ex.Message;
                Trace.TraceError(ex.ToString());
            }
        }
        ink.Box(0, 0, width, height, 0x131519);
        ink.Label(Tr("GPU 预览不可用，请检查显卡驱动。"), new(width / 2, height / 2), 14, 0xFFAE9A);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdown.Cancel();
        if (_thread == null) _jobs.Dispose();
        else _jobs.CompleteAdding();
        _shutdown.Dispose();
    }
}
