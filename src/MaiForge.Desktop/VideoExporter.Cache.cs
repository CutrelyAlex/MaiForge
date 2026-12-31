// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using MaiForge.Core;

namespace MaiForge.Desktop;

internal static partial class VideoExporter
{
    // Idle work never publishes an output, touches the export queue or mixes audio.
    internal static async Task<long?> PreRender(Scene scene, Display display, Artwork art, VideoTrack? video,
        ExportOptions options, ExportRange range, CancellationToken token, Ffmpeg tool)
    {
        if (scene.Alpha != null || !VideoCache.Eligible(options) || !tool.Unchanged()) return null;
        display = display.ForVideo(options.Layers, options.Overlay);
        var timeline = options.Timeline(range);
        string codec = options.Encoder == ExportEncoder.Software ? "libx264" : await Probe(tool, options, token);
        var gpu = codec == "h264_nvenc" ? CudaComposition.Plan(video, options, timeline) : null;
        var result = await RenderCached(null, scene, display, art, video, null, options, timeline, gpu, codec, _ => { }, token, tool);
        return result.VideoBytes;
    }

    private static async Task<(int Reused, int Total, long? VideoBytes)> RenderCached(string? file, Scene scene, Display display,
        Artwork art, VideoTrack? video, string? wave, ExportOptions options, ExportRange timeline,
        CudaComposition? gpu, string codec, Action<int> progress, CancellationToken token, Ffmpeg tool)
    {
        await VideoCache.Gate.WaitAsync(token);
        string root = VideoCache.Root;
        string prefix = Path.Combine(root, "pending-" + Guid.NewGuid().ToString("N"));
        try
        {
            var parts = VideoCache.Plan(scene, display, art, video, options, timeline, codec, gpu != null, tool, token);
            int hits = VideoCache.Find(parts, token);
            int total = timeline.Frames(options.Fps);
            int completed = parts.Where(p => p.FileName != null).Sum(p => p.Count);
            bool allowCompact = true;
            for (int i = 0; i < parts.Length;)
            {
                token.ThrowIfCancellationRequested();
                if (parts[i].FileName != null) { i++; continue; }

                // One encoder per contiguous run. Bound idle runs so interaction
                // can interrupt pre-rendering without losing an entire song.
                if (file == null && !VideoCache.HasIdleSpace(parts)) break;
                int start = i;
                while (i < parts.Length && parts[i].FileName == null && (file != null || i - start < 3)) i++;
                int first = parts[start].First;
                int count = parts[i - 1].First + parts[i - 1].Count - first;
                var slice = gpu?.Slice(first, count, options.Fps);
                if (allowCompact) slice = slice?.ForTransfer(options, display, art, count);
                try
                {
                    var args = SegmentArguments(prefix, options, timeline, slice, codec, count);
                    await Encode(args, scene, display, art, video, options, timeline, slice,
                        value => progress((int)((completed * 95L + (long)value * count * 95 / 100) / total)),
                        token, tool, first, count);
                    ValidateRun(prefix, i - start, count, options.Fps);
                }
                catch (Exception ex) when (slice is { Compact: true } && ex is IOException or InvalidDataException)
                {
                    // Raw input dimensions are fixed for one encoder. Discard the
                    // entire unpublished run before retrying with the same GOPs.
                    token.ThrowIfCancellationRequested();
                    await RemovePending(root, Path.GetFileName(prefix));
                    allowCompact = false;
                    i = start;
                    continue;
                }
                for (int j = start; j < i; j++)
                {
                    token.ThrowIfCancellationRequested();
                    VideoCache.Store(parts[j], $"{prefix}-{j - start:D6}.mp4", token);
                }
                completed += count;
            }

            if (file != null)
            {
                token.ThrowIfCancellationRequested();
                progress(95);
                string list = prefix + ".ffconcat";
                await File.WriteAllLinesAsync(list, parts.Select(p => $"file '{p.FileName}'"), token);
                List<string> args = ["-v", "error", "-f", "concat", "-safe", "1", "-i", list];
                if (wave != null) args.AddRange(["-i", wave]);
                args.AddRange(["-map", "0:v:0", "-c:v", "copy", "-video_track_timescale", "48000"]);
                if (timeline.Samples * options.Fps % AudioTrack.Rate != 0)
                    args.AddRange(["-bsf:v", $"setts=duration=min(DURATION\\,{timeline.Samples}-PTS)"]);
                if (wave != null) args.AddRange(["-map", "1:a:0", "-c:a", "aac", "-b:a", options.AudioKbps + "k"]);
                // Reserve space for MP4 sample tables up front. Moving them to
                // the front afterwards rewrites the entire movie on a cache hit.
                long indexBytes = VideoCache.IndexBytes(timeline, options.Fps, wave != null);
                string staging = Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileName(prefix) + ".mp4");
                args.AddRange(["-moov_size", indexBytes.ToString(CultureInfo.InvariantCulture),
                    "-movie_timescale", "48000", staging]);
                try
                {
                    await MediaProcessing.Run(tool, [.. args], token);
                    token.ThrowIfCancellationRequested();
                    File.Move(staging, file);
                }
                finally { File.Delete(staging); }
                progress(100);
            }
            // A disk budget or cancellation can stop idle work part way through.
            // Never extrapolate from just the opening or the first few seconds.
            return (hits, parts.Length, file == null && completed == total ? parts.Sum(p => p.Bytes) : null);
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                {
                    await RemovePending(root, Path.GetFileName(prefix));
                    VideoCache.Prune();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Debug.WriteLine(ex); }
            finally { VideoCache.Gate.Release(); }
        }
    }

    private static async Task RemovePending(string root, string prefix)
    {
        // On Windows the hardware encoder can briefly hold an unfinished
        // segment open even after WaitForExitAsync. Never cancel cleanup.
        for (int retry = 0; ; retry++)
        {
            try
            {
                foreach (var path in Directory.GetFiles(root, prefix + "*")) File.Delete(path);
                return;
            }
            catch (Exception ex) when (retry < 6 && ex is IOException or UnauthorizedAccessException)
            { await Task.Delay(25 << retry); }
        }
    }

    // A timestamp cut can miss the first keyframe by one timebase tick.
    // Verify every boundary before publishing any part. B-frame encoders
    // can report a constant initial presentation delay in the CSV index.
    private static void ValidateRun(string prefix, int length, int count, int fps)
    {
        var lines = File.ReadAllLines(prefix + ".csv");
        File.Delete(prefix + ".csv");
        if (lines.Length != length) throw new InvalidDataException();
        double delay = 0;
        for (int j = 0; j < length; j++)
        {
            var row = lines[j].Split(',');
            double expected = Math.Min((j + 1) * VideoCache.Seconds, count / (double)fps);
            if (row.Length != 3 || !double.TryParse(row[2], CultureInfo.InvariantCulture, out double end) ||
                !double.IsFinite(end) || !File.Exists($"{prefix}-{j:D6}.mp4")) throw new InvalidDataException();
            if (j == 0) delay = end - expected;
            if (Math.Abs(delay) * fps > 4.01 || Math.Abs(end - expected - delay) * fps > .25)
                throw new InvalidDataException();
        }
    }

    private static List<string> SegmentArguments(string prefix, ExportOptions options, ExportRange timeline,
        CudaComposition? gpu, string codec, int count)
    {
        string threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4).ToString();
        List<string> args = ["-v", "error", "-n", "-nostats", "-progress", "pipe:2", "-filter_threads", threads, "-filter_complex_threads", threads];
        AddFrameInput(args, options, gpu);
        if (gpu != null)
        {
            gpu.AddInput(args);
            args.AddRange(["-filter_complex", gpu.Filter(options, count), "-map", "[v]"]);
        }
        else args.AddRange(["-map", "0:v:0", "-pix_fmt", "yuv420p"]);
        args.Add("-an");
        AddEncoder(args, codec, options, options.VideoKbps);
        // reset_timestamps keeps every part independently concatenable. The
        // output timescale is shared with the final partial-frame adjustment.
        if (timeline.Samples * options.Fps % AudioTrack.Rate != 0)
            args.AddRange(["-bf", "0", "-fps_mode", "passthrough", "-enc_time_base:v", "1:48000"]);
        if (codec is "h264_nvenc" or "libx264") args.AddRange(["-forced-idr", "1"]);
        int interval = VideoCache.Seconds * options.Fps;
        string cuts = string.Join(",", Enumerable.Range(1, Math.Max(1, (count - 1) / interval)).Select(i => i * interval));
        args.AddRange(["-flags", "+cgop", "-force_key_frames", $"expr:gte(n,n_forced*{VideoCache.Seconds * options.Fps})",
            "-f", "segment", "-segment_frames", cuts, "-segment_format", "mp4",
            "-segment_list_type", "csv", "-segment_list", prefix + ".csv",
            "-segment_format_options", "video_track_timescale=48000:movie_timescale=48000",
            "-reset_timestamps", "1", prefix.Replace("%", "%%") + "-%06d.mp4"]);
        return args;
    }
}
