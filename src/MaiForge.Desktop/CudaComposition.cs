// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using MaiForge.Core;

namespace MaiForge.Desktop;

// Only the moving background goes directly from FFmpeg to CUDA. Other frames
// (intro, countdown, black lead, held end) are complete, opaque editor frames.
internal sealed record CudaComposition(VideoClip Clip, int First, int Limit, double SourceTime)
{
    public static CudaComposition? Plan(VideoTrack? track, ExportOptions options, ExportRange timeline)
    {
        if (!options.GpuComposition || track is not { Visible: true, Clips: [var clip] }) return null;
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
            "[0:v]format=yuva420p,hwupload[fg];[bg][fg]overlay_cuda=shortest=1," +
            // The source tags no longer describe the composited frame. Match CPU output.
            "setparams=colorspace=unknown:color_primaries=unknown:color_trc=unknown[v]";
    }
}
