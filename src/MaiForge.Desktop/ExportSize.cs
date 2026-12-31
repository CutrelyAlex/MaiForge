// SPDX-License-Identifier: GPL-3.0-only
namespace MaiForge.Desktop;

// Decimal MB throughout the sidebar and job history. The separate PCM file
// and the AAC stream muxed into the MP4 are two different outputs.
internal readonly record struct ExportSize(double Low, double High, double Wave, bool Limit = false)
{
    internal static long WaveBytes(ExportRange range, double intro = 0, double lead = 0) =>
        46 + 4 * (range.Samples + (long)Math.Round(intro * AudioTrack.Rate) + (long)Math.Round(lead * AudioTrack.Rate));

    internal static ExportSize Estimate(ExportOptions options, ExportRange range, Scene scene,
        bool hasTrack, bool movingBackground, long? renderedBytes = null, long? previousTotal = null)
    {
        var timeline = options.Timeline(range);
        bool audio = options.IncludesAudio(hasTrack);
        int? rate = options.VideoRate(timeline.Duration, audio);
        double wav = options.WritesWave ? WaveBytes(range, options.Intro, options.Lead.Duration) / 1e6 : 0;
        if (options.TargetMegabytes is { } cap) return new(cap, cap, wav, true);
        if (previousTotal is > 0)
        {
            double mp4 = Math.Max(0, previousTotal.Value / 1e6 - wav);
            return new(mp4, mp4, wav);
        }

        double mbPerKbps = timeline.Duration / 8000;
        double extra = audio ? mbPerKbps * options.AudioKbps : 0;
        if (scene.Alpha == null && VideoCache.Eligible(options))
        {
            extra += VideoCache.IndexBytes(timeline, options.Fps, audio) / 1e6;
            if (renderedBytes is > 0)
            {
                double measured = renderedBytes.Value / 1e6 + extra;
                return new(measured, measured, wav);
            }
        }
        if (rate is { } kbps)
        {
            double mb = kbps * mbPerKbps + extra;
            return new(mb, mb, wav);
        }

        // Cold-start reference band, not encoder limits. At 720p60 Q18 the
        // practice chart measured 1.48 Mbps (x264) and 4.71 Mbps (NVENC).
        // Use the selected interval's density, never a scan or encode on input.
        double density = Math.Min(20, scene.Candidates(range.Start, range.End).Length / range.Duration);
        double low = 50 + 180 * density;
        double high = 400 + (options.Encoder == ExportEncoder.Software ? 360 : 950) * density;
        if (movingBackground || scene.Alpha != null) high += 6500;
        double scale = Math.Pow(options.Width * options.Height / (1280d * 720), .85)
            * Math.Pow(options.Fps / 60d, .75) * Math.Pow(2, (18 - options.Quality) / 6d);
        double opening = options.Intro + options.Lead.Duration;
        return new(extra + scale * (low * range.Duration + 100 * opening) / 8000,
            extra + scale * (high * range.Duration + 4000 * opening) / 8000, wav);
    }
}
