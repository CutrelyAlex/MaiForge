// SPDX-License-Identifier: GPL-3.0-only
// Adapted from MajdataPlayAlpha AlphaMediaTimeline and MajdataViewAlpha
// MediaTimelineController. A project clip replaces the corresponding base
// track. Chart AUDIO/PVOVERLAY clips always play above it.
using System.Runtime.InteropServices;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed class AlphaMediaPlayback : IDisposable
{
    public AlphaMediaPlan Plan { get; }
    public AudioTrack? Mix { get; private set; }
    public double End { get; private set; }
    public bool Playing { get; set; }
    public bool HasVideo => _layers.Length > 0;
    private readonly Dictionary<string, SKBitmap> _images = [];
    private readonly Layer[] _layers;
    private readonly bool _projectVideo;
    private readonly Ffmpeg? _tool;
    private readonly CancellationToken _stop;
    private sealed record Layer(AlphaMediaClip Clip, VideoClip? Video);
    private sealed class Channel : IDisposable
    {
        public BackgroundPreview? Preview;
        public BackgroundReader? Reader;
        public SKBitmap? Buffer;
        public VideoSample? Last;
        public void Dispose() { Preview?.Dispose(); Reader?.Dispose(); Buffer?.Dispose(); }
    }
    private readonly Channel[] _channels = [new(), new(), new(), new()];
    private Action? _redraw;
    private Action<string>? _error;
    private int _previewWidth;
    private int _fps = 60;

    private AlphaMediaPlayback(AlphaMediaPlan plan, Layer[] layers, Ffmpeg? tool, CancellationToken stop)
    {
        Plan = plan;
        _layers = layers;
        _projectVideo = layers.Any(l => !l.Clip.Overlay);
        End = layers.Where(l => double.IsFinite(l.Clip.End)).Select(l => l.Clip.End).DefaultIfEmpty(0).Max();
        _tool = tool;
        _stop = stop;
    }

    public static async Task<AlphaMediaPlayback?> Load(AlphaMediaPlan plan, string? root, AudioTrack? original, Ffmpeg? tool,
        CancellationToken token, bool video = true, bool audio = true)
    {
        if (!(plan.HasVideo && video || plan.HasAudio && audio)) return null;
        string FileFor(string name)
        {
            var file = root == null ? null : AlphaAssets.LocalPath(root, name);
            return File.Exists(file) ? file : throw new FileNotFoundException(Tr("缺少素材") + " " + name);
        }
        Ffmpeg Tool() => tool ?? throw new InvalidOperationException(Tr("需要音视频组件"));
        List<Layer> layers = [];
        Dictionary<string, long> lengths = [];
        if (video)
        {
            foreach (var clip in plan.Clips.Where(c => c.Track == 0))
            {
                token.ThrowIfCancellationRequested();
                var file = FileFor(clip.SourcePath);
                if (clip.IsStillImage) { layers.Add(new(clip, null)); continue; }
                if (!lengths.TryGetValue(file, out var ms))
                    lengths[file] = ms = await BackgroundReader.DurationMs(file, Tool(), token).ConfigureAwait(false);
                double length = Math.Min(clip.Duration, ms / 1000d - clip.SourceOffset);
                if (length <= 0) continue;
                var source = new VideoClip(file, ms, (long)Math.Round(clip.TimelineStart * 1000),
                    (long)Math.Round(clip.SourceOffset * 1000), (long)Math.Round(length * 1000));
                // A natural end does not move a later fade envelope earlier.
                layers.Add(new(clip with { Duration = length, FadeOut = length < clip.Duration ? 0 : clip.FadeOut }, source));
            }
        }
        var value = new AlphaMediaPlayback(plan, [..layers], tool, token);
        try
        {
            long budget = 256L * 1024 * 1024;
            foreach (var name in layers.Where(l => l.Video == null).Select(l => l.Clip.SourcePath).Distinct())
            {
                token.ThrowIfCancellationRequested();
                using var stream = File.OpenRead(FileFor(name));
                using var codec = SKCodec.Create(stream);
                if (codec == null || (budget -= (long)codec.Info.Width * codec.Info.Height * 4) < 0)
                    throw new IOException(Tr("工程的素材路径或类型无效。") + " " + name);
                value._images[name] = SKBitmap.Decode(codec) ?? throw new IOException(name);
            }
            if (audio && plan.HasAudio)
            {
                Dictionary<string, AudioTrack> sounds = [];
                long remaining = 512L * 1024 * 1024;
                foreach (var name in plan.Clips.Where(c => c.Track == 1).Select(c => c.SourcePath).Distinct())
                {
                    string file = FileFor(name);
                    var source = original != null && !string.IsNullOrWhiteSpace(original.Path) && Path.GetFullPath(original.Path) == file ? original :
                        await AudioTrack.Load(file, Tool(), token).ConfigureAwait(false);
                    if ((remaining -= source.Pcm.Length) < 0) throw new IOException(Tr("解码后超过 512 MiB，请截取所需片段。"));
                    sounds.Add(name, source);
                }
                value.Mix = MixTrack(original, plan, sounds, token);
                value.End = Math.Max(value.End, value.Mix?.Duration ?? 0);
            }
            return value;
        }
        catch { value.Dispose(); throw; }
    }

    internal static AudioTrack? MixTrack(AudioTrack? original, AlphaMediaPlan plan,
        IReadOnlyDictionary<string, AudioTrack> sounds, CancellationToken token)
    {
        const int rate = AudioTrack.Rate;
        var audio = plan.Clips.Where(c => c.Track == 1).ToArray();
        if (audio.Length == 0) return original;
        bool replace = audio.Any(c => !c.Overlay);
        double end = replace ? 0 : original?.Duration ?? 0;
        foreach (var c in audio)
            end = Math.Max(end, c.TimelineStart + Math.Min(c.Duration, Math.Max(0, sounds[c.SourcePath].Duration - c.SourceOffset)));
        if (end > 512L * 1024 * 1024 / (4d * rate)) throw new IOException(Tr("解码后超过 512 MiB，请截取所需片段。"));
        if (audio is [{ Overlay: false, TimelineStart: 0, SourceOffset: 0, Volume: 1, FadeIn: 0, FadeOut: 0 } only]
            && only.Duration >= sounds[only.SourcePath].Duration - .5 / rate) return sounds[only.SourcePath];
        var bytes = new byte[(int)Math.Ceiling(Math.Max(0, end) * rate) * 4];
        var output = MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
        if (!replace && original != null) original.Pcm.AsSpan().CopyTo(bytes);
        // Accumulate all voices before saturation, in short blocks to bound working memory.
        const int size = 4096;
        var block = new float[size * 2];
        for (int head = 0; head < bytes.Length / 4; head += size)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(size, bytes.Length / 4 - head);
            for (int j = 0; j < count * 2; ++j) block[j] = output[head * 2 + j];
            foreach (var c in audio)
            {
                if (c.End * rate <= head || c.TimelineStart * rate >= head + count || c.SourceOffset >= sounds[c.SourcePath].Duration) continue;
                var input = MemoryMarshal.Cast<byte, short>(sounds[c.SourcePath].Pcm);
                int start = (int)Math.Round(c.TimelineStart * rate), offset = (int)Math.Round(c.SourceOffset * rate);
                int stop = Math.Min(count, input.Length / 2 - offset + start - head);
                for (int i = Math.Max(0, start - head); i < stop; ++i)
                {
                    int at = (offset + head + i - start) * 2;
                    float gain = (float)(c.Gain((head + i) / (double)rate) * c.Volume);
                    block[i * 2] += input[at] * gain;
                    block[i * 2 + 1] += input[at + 1] * gain;
                }
            }
            for (int i = 0; i < count * 2; ++i)
                output[head * 2 + i] = (short)Math.Clamp(MathF.Round(block[i]), short.MinValue, short.MaxValue);
        }
        return new(original?.Path ?? sounds.First().Value.Path, bytes, AudioTrack.BuildPeaks(bytes));
    }

    public void Preview(int width, Action redraw, Action<string> error)
    {
        _previewWidth = width; _redraw = redraw; _error = error;
    }

    public void Export(int fps) => _fps = Math.Max(1, fps);

    public SKBitmap? Composite(SKBitmap? background, int width, int height, double time, bool playing, bool square = false)
    {
        if (!HasVideo) return null;
        if (square) width = height = Math.Min(width, height);
        SKBitmap? result = null;
        SKCanvas? canvas = null;
        int active = 0;
        try
        {
            void Begin()
            {
                if (canvas != null) return;
                result = new SKBitmap(width, height);
                canvas = new SKCanvas(result);
                Playfield.DrawBackdrop(canvas, width, height, _projectVideo ? null : background);
            }
            if (_projectVideo) Begin();
            foreach (var layer in _layers)
            {
                var c = layer.Clip;
                if (time < c.TimelineStart || time >= c.End) continue;
                SKBitmap? image;
                if (layer.Video is { } video)
                {
                    active |= 1 << c.TrackIndex;
                    var channel = _channels[c.TrackIndex];
                    double source = c.SourceOffset + time - c.TimelineStart;
                    var sample = new VideoSample(video, source);
                    if (_redraw != null)
                    {
                        channel.Preview ??= new BackgroundPreview(_tool!, _redraw, _error!, _previewWidth);
                        channel.Preview.Seek(playing ? sample with { SourceTime = Math.Floor(source * 30) / 30 } : sample, playing, square);
                        image = channel.Preview.Current;
                    }
                    else
                    {
                        if (square) sample = BackgroundReader.Fill(sample);
                        if (channel.Buffer is { } buffer && (buffer.Width != width || buffer.Height != height))
                        {
                            channel.Reader?.Dispose();
                            buffer.Dispose();
                            channel.Reader = null;
                            channel.Buffer = null;
                            channel.Last = null;
                        }
                        channel.Reader ??= new BackgroundReader(width, height, _fps, _tool!);
                        channel.Buffer ??= new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                        if (channel.Last != sample && !channel.Reader.Read(sample, channel.Buffer, _stop)) continue;
                        channel.Last = sample;
                        image = channel.Buffer;
                    }
                }
                else image = _images[c.SourcePath];
                if (image == null) continue;
                Begin();
                float light = (float)c.Brightness;
                float factor = 1 + light;
                using var color = light == 0 ? null : SKColorFilter.CreateColorMatrix(
                    [factor,0,0,0,0, 0,factor,0,0,0, 0,0,factor,0,0, 0,0,0,1,0]);
                using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(255 * c.Opacity * c.Gain(time))), ColorFilter = color };
                float scale = Math.Max((float)width / image.Width, (float)height / image.Height);
                float w = image.Width * scale, h = image.Height * scale;
                canvas!.DrawBitmap(image, SKRect.Create((width - w) / 2, (height - h) / 2, w, h), paint);
            }
            for (int i = 0; i < _channels.Length; ++i)
                if ((active & (1 << i)) == 0 && _channels[i].Preview != null)
                {
                    _channels[i].Dispose();
                    _channels[i] = new();
                }
            return result;
        }
        catch { result?.Dispose(); throw; }
        finally { canvas?.Dispose(); }
    }

    private bool _disposed;
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var image in _images.Values) image.Dispose();
        foreach (var channel in _channels) channel.Dispose();
    }
}
