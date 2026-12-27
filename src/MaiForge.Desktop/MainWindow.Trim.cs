// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using MaiForge.Core;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private bool Trimming => ExportPane.IsVisible && _exportTab == -1 && _mediaMode is 0 or 1;
    private TrimPreview? _trim;
    private AudioTrack? _trimAudio;
    private VideoTrack _trimVideo = VideoTrack.Empty;
    private BackgroundPreview? _trimFrames;
    private CancellationTokenSource? _trimLoad;
    private Action<double, double>? _moveCut;
    private double _trimDuration;

    private void ClearTrim()
    {
        _trimLoad?.Cancel();
        _trimLoad = null;
        _trimFrames?.Dispose();
        _trimFrames = null;
        _trimVideo = VideoTrack.Empty;
        _trimAudio = null;
        _trimDuration = 0;
        _moveCut = null;
        _trim = null;
        if (_peakKey.Track != _track) _peakKey = default;
    }

    private async Task LoadTrim(string? path, VideoClip? clip, Action refresh, Action<string> report)
    {
        StopAudition();
        ClearTrim();
        _band = null;
        UpdateOutput();
        if (path == null) return;
        using var load = _trimLoad = new CancellationTokenSource();
        var token = load.Token;
        try
        {
            bool video = _mediaMode == 1;
            if (!video && path == _track?.Path) _trimAudio = _track;
            else
            {
                var feature = video ? MediaFeature.Video : MediaFeature.Audio;
                if (!_components.Ready(feature))
                {
                    report(Tr("请先启用 FFmpeg 以预览素材。"));
                    return;
                }
                if (video)
                {
                    long ms = clip?.Source == path ? clip.SourceMs : await BackgroundReader.DurationMs(path, _components.Tool);
                    token.ThrowIfCancellationRequested();
                    _trimDuration = ms / 1000d;
                    _trimVideo = new([new(path, ms, 0, 0, ms, VideoTail.Hold, VideoSizing.Fit)]);
                    _trimFrames = new BackgroundPreview(_components.Tool, Field.InvalidateVisual, report, PreviewWidth);
                }
                else
                {
                    var decoded = await AudioTrack.Load(path, _components.Tool, token);
                    token.ThrowIfCancellationRequested();
                    _trimAudio = decoded;
                }
            }
            if (_trimAudio != null) _trimDuration = _trimAudio.Duration;
            refresh();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) report(ex.Message); }
        finally { if (_trimLoad == load) _trimLoad = null; }
    }

    private void DrawTrimPreview(Ink ink, float w, float h)
    {
        ink.Box(0, 0, w, h, Palette.Rgb(Palette.Input));
        if (_trim is not { } cut) return;
        if (_mediaMode == 1)
        {
            ink.Box(0, 0, w, h, 0x000000);
            if (_trimFrames?.Current is not { } frame || _outputPosition < cut.Range.Start) return;
            float scale = Math.Min(w / frame.Width, h / frame.Height);
            var target = SKRect.Create((w - frame.Width * scale) / 2, (h - frame.Height * scale) / 2,
                frame.Width * scale, frame.Height * scale);
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * cut.Level(_outputPosition))) };
            ink.C.DrawBitmap(frame, target, paint);
            return;
        }

        if (_trimAudio is not { } audio) return;
        double start = OutputStart, span = cut.Range.End - start;
        float width = w * .88f, left = w * .06f, center = h * .51f;
        float play = left + width * (float)((_outputPosition - start) / span);
        ink.Label(Clock(_outputPosition - start), new(w / 2, h * .18f), Math.Clamp(h * .07f, 14, 35), Palette.Rgb(Palette.Text));
        ink.Line(new(left, center), new(left + width, center), Palette.Rgb(Palette.Edge), 1);
        for (int i = 0; i < width; i += 3)
        {
            double time = start + span * i / width;
            if (time < cut.Range.Start) continue;
            float peak = Peak(audio, time, Math.Min(cut.Range.End, time + 3 * span / width));
            float extent = (float)Math.Min(1, peak * cut.Level(time)) * h * .23f;
            ink.Line(new(left + i, center - extent), new(left + i, center + extent),
                left + i <= play ? Palette.Rgb(Palette.Accent) : Palette.Rgb(Palette.Info), 2);
        }
        ink.Box(play - 1, center - h * .26f, 2, h * .52f, Palette.Rgb(Palette.Text));
        ink.Label(Clock(0), new(left, h * .84f), 12, Palette.Rgb(Palette.Secondary), SKTextAlign.Left);
        ink.Label(Clock(span), new(left + width, h * .84f), 12, Palette.Rgb(Palette.Secondary), SKTextAlign.Right);
    }

    private static float Peak(AudioTrack track, double start, double end)
    {
        int from = Math.Max(0, (int)(start * 200));
        int to = Math.Min(track.Peaks.Length, Math.Max(from + 1, (int)(end * 200)));
        float peak = 0;
        for (int j = from; j < to; j++) peak = Math.Max(peak, track.Peaks[j]);
        return peak;
    }
}
