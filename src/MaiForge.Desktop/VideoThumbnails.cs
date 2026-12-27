// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using SkiaSharp;

namespace MaiForge.Desktop;

// Only the UI thread accesses the LRU and visible request list. A single worker
// decodes at most one image ahead, even when the user flings the timeline.
internal sealed class VideoThumbnails(Ffmpeg tool, Action redraw) : IDisposable
{
    private readonly record struct Key(string File, long Time);
    private const int Capacity = 64;
    private readonly Dictionary<Key, (SKBitmap? Image, long Tick)> _cache = [];
    private readonly List<Key> _wanted = [];
    private readonly CancellationTokenSource _stop = new();
    private bool _running;
    private long _tick;

    public void Begin() => _wanted.Clear();

    public SKBitmap? Frame(string file, long time, bool request)
    {
        var key = new Key(file, time);
        if (_cache.TryGetValue(key, out var entry))
        {
            _cache[key] = (entry.Image, ++_tick);
            return entry.Image;
        }
        if (request && _wanted.Count < Capacity) _wanted.Add(key);
        return null;
    }

    public async void Decode()
    {
        if (_running || _wanted.Count == 0) return;
        _running = true;
        var token = _stop.Token;
        try
        {
            while (!token.IsCancellationRequested && _wanted.Count != 0)
            {
                var key = _wanted[0];
                _wanted.RemoveAt(0);
                if (_cache.ContainsKey(key)) continue;
                var bitmap = await Task.Run(() =>
                {
                    using var reader = new BackgroundReader(144, 80, 10, tool);
                    var frame = new SKBitmap(144, 80, SKColorType.Bgra8888, SKAlphaType.Opaque);
                    try
                    {
                        reader.Read(new VideoSample(new(key.File, 1, 0, 0, 1), key.Time / 1000d), frame, token);
                        frame.SetImmutable();
                        return frame;
                    }
                    catch (Exception) { frame.Dispose(); return null; }
                }, token);
                if (token.IsCancellationRequested) { bitmap?.Dispose(); return; }
                if (_cache.Count == Capacity)
                {
                    var oldest = _cache.MinBy(entry => entry.Value.Tick);
                    oldest.Value.Image?.Dispose();
                    _cache.Remove(oldest.Key);
                }
                _cache[key] = (bitmap, ++_tick);
                redraw();
            }
        }
        catch (OperationCanceledException) { }
        finally { _running = false; }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _wanted.Clear();
        foreach (var entry in _cache.Values) entry.Image?.Dispose();
        _cache.Clear();
    }
}
