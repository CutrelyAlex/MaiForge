// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Runtime.InteropServices;
using MaiForge.Core;

namespace MaiForge.Desktop;

// Only the moving background goes directly from FFmpeg to CUDA. Other frames
// (intro, countdown, black lead, held end) are complete, opaque editor frames.
internal sealed record CudaComposition(VideoClip Clip, int First, int Limit, double SourceTime)
{
    public static CudaComposition? Plan(VideoTrack? track, ExportOptions options, ExportRange timeline)
    {
        if (!options.GpuComposition || options.Layers is { ExtendBackground: false } || track is not { Visible: true, Clips: [var clip] }) return null;
        int fps = options.Fps;
        int At(long ms) => (int)Math.Ceiling((ms / 1000d - timeline.Start) * fps - 1e-8);
        int first = Math.Max((int)Math.Ceiling(options.Intro * fps),
            (int)Math.Ceiling((options.Intro + options.Lead.Duration - .000001) * fps));
        first = Math.Max(first, At(clip.StartMs + clip.BlackLeadMs));
        int limit = Math.Min(timeline.Frames(fps), At(clip.EndMs));
        if (first >= limit) return null;
        var sample = track.Sample(timeline.FrameTime(first, fps));
        return sample.Clip == null ? null : new(clip, first, limit, sample.SourceTime);
    }

    // The filter sees a local frame clock. Note drawing still receives
    // absolute timeline indices, even after skipping cached parts.
    public CudaComposition? Slice(int start, int count, int fps)
    {
        int lo = Math.Max(start, First), hi = Math.Min(start + count, Limit);
        return lo >= hi ? null : this with
        {
            First = lo - start, Limit = hi - start, SourceTime = SourceTime + (lo - First) / (double)fps
        };
    }

    // Keep the original Skia canvas and its pixel grid. Only a run consisting
    // entirely of moving, unadorned foregrounds can have a narrower raw input.
    // The tested 1080p path keeps the centre and both seams aligned to 64 px.
    internal const int Margin = 384;
    public bool Compact { get; init; }
    public int InputWidth(int width) => Compact ? width - 2 * Margin : width;

    public CudaComposition ForTransfer(ExportOptions options, Display display, Artwork art, int count)
    {
        bool compact = First == 0 && Limit == count && count >= options.Fps &&
            display.Video.Statistics == StatGroups.None && !display.Video.HasMetadata &&
            (display.Video.RingPercent == null || display.Video.RingPercent <= VideoLayers.DefaultRingPercent && !display.WideFrame) &&
            options is { Width: 1920, Height: 1080, Overlay: false } && BitConverter.IsLittleEndian &&
            display is { Brightness: 35, Zoom: <= 1 } && (art.BoardFrame?.Width != 1300 || display.WideFrame) &&
            Clip is { Brightness: 100, FadeInMs: 0, FadeOutMs: 0 };
        return this with { Compact = compact };
    }

    // Default 35% background tint in premultiplied BGRA and its exact Skia
    // straight-alpha counterpart. Any change in the painted side pixels,
    // including effects, must restart this run at full width.
    private const uint SidePixel = 0xA50A0B0F;
    private const string SideColor = "0x0F1117A5";

    internal static bool UniformSides(ReadOnlySpan<byte> pixels, int width)
    {
        var data = MemoryMarshal.Cast<byte, uint>(pixels);
        const int edge = Margin + 16; // leave a uniform guard for chroma sampling
        while (!data.IsEmpty)
        {
            var row = data[..width];
            if (row[..edge].ContainsAnyExcept(SidePixel) || row[^edge..].ContainsAnyExcept(SidePixel))
                return false;
            data = data[width..];
        }
        return true;
    }

    private string Foreground(ExportOptions options, int count)
    {
        if (!Compact) return "[0:v]format=yuva420p,";
        // 'pad' in YUVA rounds both alpha and chroma differently. Feed a
        // single full-size BGRA swatch through the original converter, retain
        // its two outer strips and join them to each changing centre.
        return $"color={SideColor}:s={options.Width}x{options.Height}:r={options.Fps},format=bgra," +
            $"format=yuva420p,trim=end_frame=1,loop=loop={count - 1}:size=1:start=0,split=2[sl][sr];" +
            $"[sl]crop={Margin}:ih:0:0[l];[sr]crop={Margin}:ih:iw-ow:0[r];" +
            "[0:v]format=yuva420p[c];[l][c][r]hstack=3:shortest=1,";
    }

    public void AddInput(List<string> args)
    {
        args.AddRange(["-noaccurate_seek", "-ss", SourceTime.ToString("0.######", CultureInfo.InvariantCulture),
            "-threads", "2", "-i", Clip.Source]);
    }

    public string Filter(ExportOptions options, int count)
    {
        // Match the CPU decoder's frame selection, scaling and BGRA colour conversion.
        // Limit the background even when the source outlasts the requested excerpt.
        // Padding is finite and always hidden by opaque frames outside [First, Limit).
        string scale = BackgroundReader.Scale(Clip, options.Width, options.Height);
        return $"[1:V:0]fps={options.Fps}:start_time=0:round=up:eof_action=pass,trim=end_frame={Limit - First}," +
            $"{scale},format=bgra,scale=out_color_matrix=bt601,format=yuv420p,setsar=1," +
            $"tpad=start={First}:start_mode=clone:stop={count}:stop_mode=clone,trim=end_frame={count},setpts=N," +
            "setparams=colorspace=smpte170m,hwupload[bg];" +
            Foreground(options, count) + "hwupload[fg];[bg][fg]overlay_cuda=shortest=1," +
            // The source tags no longer describe the composited frame. Match CPU output.
            "setparams=colorspace=unknown:color_primaries=unknown:color_trc=unknown[v]";
    }
}
