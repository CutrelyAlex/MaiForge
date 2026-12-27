// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// Transport runs on source time. Padding precedes the cut, fades start at the cut.
internal readonly record struct TrimPreview(ExportRange Range, double Padding, double FadeIn, double FadeOut, double Gain)
{
    public double Level(double time)
    {
        if (time < Range.Start || time >= Range.End) return 0;
        double level = Gain;
        if (FadeIn > 0) level *= Math.Min(1, (time - Range.Start) / FadeIn);
        if (FadeOut > 0) level *= Math.Min(1, (Range.End - time) / FadeOut);
        return level;
    }
}

internal sealed record MediaEdit(ExportFile Source, bool Video, double Start = 0, double? End = null,
    double Prepend = 0, double Gain = 0, double FadeIn = 0, double FadeOut = 0, int Rate = 48000,
    double? Loudness = null, double? LimitMB = null)
{
    public VideoOrigin OriginalFor(VideoClip? clip)
    {
        var input = Source.Path;
        var previous = clip?.Source == input ? clip.Origin : null;
        return new((previous?.OffsetMs ?? 0) + (long)Math.Round((Start - Prepend) * 1000),
            previous == null ? input : previous.Source);
    }

    public static string N(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    public VideoClip ApplyTo(VideoClip? current, long sourceMs)
    {
        static long Ms(double seconds) => checked((long)Math.Round(seconds * 1000));
        var start = Ms(Start);
        var end = End.HasValue ? Ms(End.Value) : sourceMs;
        var pad = Ms(Prepend);
        if (start < 0 || end <= start || end > sourceMs || pad < 0)
            throw new ArgumentException(Tr("请检查裁切范围、淡入淡出和输出参数。"));
        var clip = current ?? new VideoClip(Source.Path, sourceMs, 0, 0, sourceMs, VideoTail.Hold);
        return clip with
        {
            Source = Source.Path, SourceMs = sourceMs, InMs = start,
            DurationMs = end - start + pad, BlackLeadMs = pad,
            FadeInMs = Ms(FadeIn), FadeOutMs = Ms(FadeOut),
            FadeInElapsedMs = 0, FadeOutRemainingMs = 0,
            Origin = clip.Source == Source.Path ? clip.Origin : null
        };
    }

    public async Task<string?> Write(string path, Ffmpeg tool, ExportOptions options, IProgress<ExportProgress> progress, CancellationToken token)
    {
        using var input = Source.Open();
        double end = End ?? await MediaProcessing.Duration(input.Name, tool, token);
        double length = end - Start;
        if (Start < 0 || length <= 0 || FadeOut < 0 || FadeIn < 0 || Math.Max(FadeIn, FadeOut) > length ||
            Prepend < 0 || Prepend > 3600 || length > 86400 || Rate is not (44100 or 48000) ||
            Gain is < -96 or > 24 || Loudness is < -70 or > -5 || LimitMB is < .1 or > 4096)
            throw new ArgumentException(Tr("请检查裁切范围、淡入淡出和输出参数。"));
        var args = new List<string> { "-ss", N(Start), "-t", N(length), "-i", input.Name };
        var filters = new List<string>();
        if (!Video)
        {
            args.AddRange(["-map", "0:a:0", "-vn"]);
            if (Loudness != null)
            {
                string stats = await MediaProcessing.Run(tool, [.. args, "-af", "loudnorm=print_format=json", "-f", "null", "-"], token);
                var values = MediaProcessing.Meter(stats);
                double adjust = Math.Min(Loudness.Value - values.Lufs, -1 - values.Peak);
                filters.Add("volume=" + N(adjust) + "dB");
            }
            if (Gain != 0) filters.Add("volume=" + N(Gain) + "dB");
            if (FadeIn > 0) filters.Add($"afade=t=in:d={N(FadeIn)}");
            if (FadeOut > 0) filters.Add($"afade=t=out:st={N(length - FadeOut)}:d={N(FadeOut)}");
            filters.Add("aresample=" + Rate);
            if (Prepend > 0) filters.Add($"adelay={Math.Round(Prepend * Rate)}S:all=1");
            args.AddRange(["-af", string.Join(',', filters), "-ar", Rate.ToString(), "-c:a", "pcm_s16le", path]);
            await MediaProcessing.Run(tool, [.. args], token, progress, length + Prepend);
            return null;
        }
        filters.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2");
        if (FadeIn > 0) filters.Add($"fade=t=in:d={N(FadeIn)}");
        if (FadeOut > 0) filters.Add($"fade=t=out:st={N(length - FadeOut)}:d={N(FadeOut)}");
        if (Prepend > 0) filters.Add($"tpad=start_mode=add:start_duration={N(Prepend)}:color=black");
        args.AddRange(["-map", "0:V:0", "-an", "-vf", string.Join(',', filters), "-pix_fmt", "yuv420p"]);
        if (LimitMB == null && options.Encoder == ExportEncoder.Automatic &&
            await VideoExporter.Probe(tool, options, token) == "h264_nvenc")
        {
            // Keep frame-accurate cuts and filters. Hardware support for this
            // particular source codec and profile is only known after opening it.
            try
            {
                await MediaProcessing.Run(tool, ["-abort_on", "empty_output_stream", "-hwaccel", "cuda", .. args,
                    "-c:v", "h264_nvenc", "-preset", "p5", "-cq", "22", "-b:v", "0", "-movflags", "+faststart", path],
                    token, progress, length + Prepend);
                return "h264_nvenc";
            }
            catch (IOException)
            {
                token.ThrowIfCancellationRequested();
                File.Delete(path); // private staging file owned by ExportWriter
            }
        }
        args.AddRange(["-c:v", "libx264", "-preset", "fast", "-threads", "4"]);
        if (LimitMB is not { } budget)
        {
            await MediaProcessing.Run(tool, [.. args, "-crf", "18", "-movflags", "+faststart", path], token, progress, length + Prepend);
            return "libx264";
        }
        long max = (long)(budget * 1_000_000);
        int bitrate = (int)Math.Min(80000, max * .0078 / (length + Prepend));
        for (int attempt = 0; attempt < 2 && bitrate >= 40; ++attempt)
        {
            string[] encode = [.. args, "-b:v", bitrate + "k", "-passlogfile", path + ".stats"];
            await MediaProcessing.Run(tool, [.. encode, "-pass", "1", "-f", "null", "-"], token, progress, length + Prepend, 0, 45);
            await MediaProcessing.Run(tool, [.. encode, "-pass", "2", "-movflags", "+faststart", path], token, progress, length + Prepend, 45, 54);
            long size = new FileInfo(path).Length;
            if (size <= max) return "libx264";
            File.Delete(path);
            bitrate = (int)(bitrate * .94 * max / size);
        }
        throw new IOException(Tr("无法达到目标体积，请提高上限或缩短片段。"));
    }
}

internal static class MediaProcessing
{
    public static async Task<string> Run(Ffmpeg tool, string[] args, CancellationToken token,
        IProgress<ExportProgress>? progress = null, double length = 1, int start = 0, int span = 99)
    {
        token.ThrowIfCancellationRequested();
        using var p = tool.Start(["-hide_banner", "-nostdin", "-n", "-nostats", "-progress", "pipe:1",
            "-filter_threads", "2", .. args]);
        using var kill = token.Register(() => Ffmpeg.Stop(p));
        var errors = p.StandardError.ReadToEndAsync();
        try
        {
            while (await p.StandardOutput.ReadLineAsync(token) is { } line)
                if (line.StartsWith("out_time_us=") && long.TryParse(line.AsSpan(12), out var time))
                    progress?.Report(new(ExportStep.Render, start + (int)(span * Math.Clamp(time / 1e6 / length, 0, 1))));
            await p.WaitForExitAsync(token);
            token.ThrowIfCancellationRequested();
            var log = await errors;
            if (p.ExitCode != 0) throw new IOException(log.Length > 700 ? log[^700..] : log);
            return log;
        }
        finally { Ffmpeg.Stop(p); await p.WaitForExitAsync(); }
    }

    public static async Task<double> Duration(string path, Ffmpeg tool, CancellationToken token)
    {
        var log = await Run(tool, ["-i", path, "-t", "0", "-c", "copy", "-f", "null", "-"], token);
        return BackgroundReader.ParseDuration(log, path) / 1000d;
    }

    public static (double Lufs, double Peak) Meter(string log)
    {
        int begin = log.LastIndexOf('{'), end = log.LastIndexOf('}');
        if (begin < 0 || end <= begin) throw new IOException(Tr("无法测量响度。"));
        using var data = JsonDocument.Parse(log[begin..(end + 1)]);
        double Read(string key) => double.TryParse(data.RootElement.GetProperty(key).GetString(), CultureInfo.InvariantCulture,
            out var n) && double.IsFinite(n) ? n : throw new IOException(Tr("无法测量响度。"));
        return (Read("input_i"), Read("input_tp"));
    }

    private static async Task<double[]> Envelope(string source, Ffmpeg tool, CancellationToken token)
    {
        using var p = tool.Start(["-v", "error", "-nostdin", "-i", source, "-map", "0:a:0", "-vn", "-t", "1800",
            "-ac", "1", "-ar", "8000", "-f", "s16le", "pipe:1"]);
        using var stop = token.Register(() => Ffmpeg.Stop(p));
        var log = p.StandardError.ReadToEndAsync();
        var result = new List<double>();
        var block = new byte[320];
        double last = 0;
        try
        {
            while (await p.StandardOutput.BaseStream.ReadAtLeastAsync(block, block.Length, false, token) == block.Length)
            {
                double energy = 0;
                foreach (double sample in MemoryMarshal.Cast<byte, short>(block)) energy += sample * sample;
                double level = Math.Log(1 + Math.Sqrt(energy / 160));
                result.Add(Math.Max(0, level - last));
                last = level;
            }
            await p.WaitForExitAsync(token);
            if (p.ExitCode != 0 || result.Count < 50) throw new IOException(Tr("未找到可匹配的声音。请检查原曲或选择带原声的对齐文件。"));
            result[0] = 0;
            return result.ToArray();
        }
        finally { Ffmpeg.Stop(p); await p.WaitForExitAsync(); }
    }

    // Positive values mean the video must start later. Reject ambiguous repeated patterns.
    public static async Task<(int OffsetMs, double Confidence)> Align(string song, string video, Ffmpeg tool, CancellationToken token)
    {
        var a = await Envelope(song, tool, token);
        var b = await Envelope(video, tool, token);
        int overlap = Math.Min(150, Math.Max(50, Math.Min(a.Length, b.Length) / 2));
        var scores = new Dictionary<int, double>();
        for (int lag = -750; lag <= 750; lag++)
        {
            token.ThrowIfCancellationRequested();
            int from = Math.Max(0, -lag), to = Math.Min(a.Length - lag, b.Length);
            if (to - from < overlap) continue;
            double xy = 0, xx = 0, yy = 0;
            for (int j = from; j < to; j++)
            {
                double x = a[j + lag], y = b[j];
                xy += x * y;
                xx += x * x;
                yy += y * y;
            }
            if (xx * yy > 1e-6) scores[lag] = xy / Math.Sqrt(xx * yy);
        }
        if (scores.Count == 0) throw new IOException(Tr("未找到可匹配的声音。请检查原曲或选择带原声的对齐文件。"));
        var (best, score) = scores.MaxBy(pair => pair.Value);
        double second = scores.Where(p => Math.Abs(p.Key - best) > 4).Select(p => p.Value).DefaultIfEmpty().Max();
        if (score < .38 || score - second < .06) throw new IOException(Tr("匹配不确定，请手动对齐。"));
        double l = scores.GetValueOrDefault(best - 1), r = scores.GetValueOrDefault(best + 1);
        double refine = l == 0 || r == 0 || l + r == 2 * score ? 0 : .5 * (l - r) / (l + r - 2 * score);
        return ((int)Math.Round(20 * (best + refine)), score);
    }
}
