// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal static class VideoExporter
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Ffmpeg, int, int, int), string> Encoders = new();

    private static async Task<string> Probe(Ffmpeg tool, ExportOptions options, CancellationToken token)
    {
        var key = (tool, options.Width, options.Height, options.Fps);
        if (Encoders.TryGetValue(key, out var found)) return found;
        string[] candidates = OperatingSystem.IsMacOS() ? ["h264_videotoolbox"] : ["h264_nvenc", "h264_qsv", "h264_amf"];
        foreach (string name in candidates)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                await MediaProcessing.Run(tool, ["-f", "lavfi", "-i",
                    $"color=black:s={options.Width}x{options.Height}:r={options.Fps}", "-frames:v", "3",
                    "-c:v", name, "-pix_fmt", "yuv420p", "-f", "null", "-"], timeout.Token);
                return Encoders[key] = name;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { token.ThrowIfCancellationRequested(); }
        }
        return Encoders[key] = "libx264";
    }

    // The editor's cursor and wall clock never enter this loop.
    public static async Task<string> Render(string file, Scene? scene, Display display, Artwork art, VideoTrack? video, string? wave,
        ExportOptions options, ExportRange range, Action<int> progress, CancellationToken token, Ffmpeg tool)
    {
        var (width, height, fps) = (options.Width, options.Height, options.Fps);
        string threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4).ToString();
        int? rate = options.VideoKbps;
        bool gif = options.Kind == ExportKind.Gif;
        int passes = options.TargetMegabytes.HasValue ? 2 : 1;
        if (options.TargetMegabytes is { } mb)
        {
            double available = mb * 7800 / range.Duration - (wave == null ? 0 : options.AudioKbps);
            if (available < 40) throw new ArgumentException(Tr("目标体积不足以容纳输出音频。"));
            rate = (int)Math.Min(80000, available);
        }
        string codec = gif || passes == 2 || options.Encoder == ExportEncoder.Software
            ? "libx264" : await Probe(tool, options, token);
        for (int pass = 1; pass <= passes; ++pass)
        {
            token.ThrowIfCancellationRequested();
            bool first = pass < passes;
            List<string> args = ["-v", "error", "-n", "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{width}x{height}",
                "-framerate", fps.ToString(), "-filter_threads", threads, "-filter_complex_threads", threads, "-i", "pipe:0"];
            if (gif)
                args.AddRange(["-filter_complex", "[0:v]split[a][b];[a]palettegen=stats_mode=single[p];[b][p]paletteuse=new=1:dither=bayer",
                    "-an", "-loop", "0", "-threads", threads, file]);
            else
            {
                if (!first && wave != null)
                    args.AddRange(["-i", wave, "-map", "0:v:0", "-map", "1:a:0", "-c:a", "aac", "-b:a", options.AudioKbps + "k"]);
                args.AddRange(["-c:v", codec, "-threads", threads, "-pix_fmt", "yuv420p"]);
                if (codec == "libx264") args.AddRange(["-preset", "veryfast"]);
                if (rate != null) args.AddRange(["-b:v", rate + "k"]);
                else
                {
                    string q = options.Quality.ToString();
                    args.AddRange(codec switch
                    {
                        "h264_nvenc" => ["-preset", "p4", "-cq", q, "-b:v", "0"],
                        "h264_qsv" => ["-global_quality", q],
                        "h264_amf" => ["-rc", "cqp", "-qp_i", q, "-qp_p", q],
                        "h264_videotoolbox" => ["-q:v", (100 - options.Quality * 2).ToString()],
                        _ => ["-crf", q]
                    });
                }
                if (passes == 2) args.AddRange(["-pass", pass.ToString(), "-passlogfile", file + ".stats"]);
                bool partial = range.Samples * fps % AudioTrack.Rate != 0;
                if (partial) args.AddRange(["-bf", "0", "-fps_mode", "passthrough", "-enc_time_base:v", "1:48000"]);
                if (first) args.AddRange(["-an", "-f", "null", "-"]);
                else
                {
                    if (partial) args.AddRange(["-video_track_timescale", "48000", "-bsf:v",
                        $"setts=duration=min(DURATION\\,{range.Samples}-PTS)"]);
                    args.AddRange(["-movflags", "+faststart", "-movie_timescale", "48000", file]);
                }
            }
            try
            {
                await Encode(args, scene, display, art, video, options, range,
                    value => progress(((pass - 1) * 100 + value) / passes), token, tool);
            }
            catch (IOException) when (codec != "libx264")
            {
                token.ThrowIfCancellationRequested();
                Encoders[(tool, width, height, fps)] = codec = "libx264";
                File.Delete(file);
                --pass;
            }
        }
        if (options.TargetMegabytes is { } target && new FileInfo(file).Length > target * 1_000_000)
            throw new IOException(Tr("结果超过估算体积，请提高上限或缩短区间。"));
        return gif ? "GIF" : codec;
    }

    private static async Task Encode(List<string> args, Scene? scene, Display display, Artwork art, VideoTrack? video,
        ExportOptions options, ExportRange range, Action<int> progress, CancellationToken token, Ffmpeg tool)
    {
        token.ThrowIfCancellationRequested();
        using var process = tool.Start(args.ToArray(), true);
        using var cancel = token.Register(() => Ffmpeg.Stop(process));
        var log = process.StandardError.ReadToEndAsync();
        try
        {
            using (var pipe = process.StandardInput.BaseStream)
                await RenderFrames(pipe, scene, display, art, video, options.Width, options.Height, options.Fps, range,
                    progress, token, tool);
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0) throw new IOException(await log);
        }
        catch (IOException error)
        {
            Ffmpeg.Stop(process);
            token.ThrowIfCancellationRequested();
            string detail = await log;
            throw new IOException((Tr("视频编码失败 ") + (detail.Length > 0 ? detail : error.Message)).Trim(), error);
        }
        finally { Ffmpeg.Stop(process); await process.WaitForExitAsync(); }
    }

    public static async Task Cover(string file, SimaiDocument document, string difficulty, Display display, Artwork art,
        VideoTrack? video, double time, int width, int height, CancellationToken token, Ffmpeg? tool)
    {
        token.ThrowIfCancellationRequested();
        using var image = new Frame(width, height);
        using var decoder = video == null || tool == null ? null : new BackgroundReader(width, height, 30, tool);
        var sample = video?.Sample(time) ?? default;
        bool ready = decoder != null && decoder.Read(sample, image.Bitmap, token);
        if (ready) Playfield.DrawBase(image.Ink, width, height, display, null, videoReady: true);
        else if (sample.Black) image.Ink.C.Clear(SKColors.Black);
        else Playfield.DrawBase(image.Ink, width, height, display, art.Background);
        if (document.Difficulties.FirstOrDefault(d => d.Id == difficulty) is { } chart)
            Playfield.DrawNotes(image.Ink, width, height, new Scene(chart), time, display, art);
        using var shade = new SKPaint { Color = new SKColor(0xF00B0D13) };
        image.Ink.C.DrawRect(0, height - 164, width, 164, shade);
        string title = document.Metadata.Title ?? "MaiForge";
        string level = document.Difficulties.FirstOrDefault(d => d.Id == difficulty)?.Level ?? difficulty;
        string subtitle = difficulty switch
        {
            "1" => "EASY", "2" => "BASIC", "3" => "ADVANCED", "4" => "EXPERT", "5" => "MASTER",
            "6" => "Re:MASTER", "7" => "UTAGE", _ => Tr("难度") + " " + level
        } + "   ·   " + time.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " s";
        image.Ink.Label(title, new(width * .055f, height - 112), Math.Clamp(width / 32f, 25, 58), 0xF5F7FF, SKTextAlign.Left);
        image.Ink.Label(subtitle, new(width * .055f, height - 69), Math.Clamp(width / 105f, 15, 24), 0x77E1CB, SKTextAlign.Left);
        token.ThrowIfCancellationRequested();
        using var encoded = SKImage.FromBitmap(image.Bitmap).Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new IOException(Tr("封面图像编码失败。"));
        await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await encoded.AsStream().CopyToAsync(output, token);
    }

    private sealed class Frame : IDisposable
    {
        public SKBitmap Bitmap { get; }
        public Ink Ink { get; }

        public Frame(int width, int height)
        {
            Bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            Ink = new Ink(new SKCanvas(Bitmap));
        }

        public void Dispose()
        {
            Ink.Dispose();
            Ink.C.Dispose();
            Bitmap.Dispose();
        }
    }

    private static async Task RenderFrames(Stream pipe, Scene? scene, Display display, Artwork art, VideoTrack? video, int width,
        int height, int fps, ExportRange range, Action<int> progress, CancellationToken token, Ffmpeg tool)
    {
        int count = range.Frames(fps);
        using var decoder = video == null ? null : new BackgroundReader(width, height, fps, tool);
        using var backdrop = decoder == null ? new Frame(width, height) : null;
        if (backdrop != null)
        {
            Playfield.DrawBase(backdrop.Ink, width, height, display, art.Background);
            backdrop.Ink.C.Flush();
        }
        using var first = new Frame(width, height);
        using var second = new Frame(width, height);
        int last = -1;
        Task pending = Task.CompletedTask;
        try
        {
            for (int i = 0; i < count; ++i)
            {
                token.ThrowIfCancellationRequested();
                var frame = (i & 1) == 0 ? first : second;
                double time = range.FrameTime(i, fps);
                if (decoder != null)
                {
                    bool ready = decoder.Read(video!.Sample(time), frame.Bitmap, token);
                    // Packages contain only the clean PV. The receiving player applies its own board and dimming.
                    if (scene != null) Playfield.DrawBase(frame.Ink, width, height, display, ready ? null : art.Background, videoReady: ready);
                    else if (!ready) Playfield.DrawBackdrop(frame.Ink.C, width, height, art.Background);
                }
                else backdrop!.Bitmap.GetPixelSpan().CopyTo(frame.Bitmap.GetPixelSpan());
                if (scene != null) Playfield.DrawNotes(frame.Ink, width, height, scene, time, display, art);
                frame.Ink.C.Flush();

                // One writer at a time. While it sends this frame, render into the other buffer.
                await pending;
                pending = Task.Run(() => pipe.Write(frame.Bitmap.GetPixelSpan()), token);
                int percent = (int)((i + 1L) * 100 / count);
                if (percent != last) progress(last = percent);
            }
        }
        finally { await pending; }
    }
}
