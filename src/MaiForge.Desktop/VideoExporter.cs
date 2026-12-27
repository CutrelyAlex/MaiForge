// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal static class VideoExporter
{
    // The editor's cursor and wall clock never enter this loop. Each frame is sampled independently.
    public static async Task Render(string file, Scene? scene, Display display, Artwork art, VideoTrack? video, string? wave,
        ExportOptions options, ExportRange range, Action<int> progress, CancellationToken token, Ffmpeg tool)
    {
        var (width, height, fps) = (options.Width, options.Height, options.Fps);
        string threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4).ToString();
        List<string> args = ["-v", "error", "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{width}x{height}",
            "-framerate", fps.ToString(), "-filter_threads", threads, "-filter_complex_threads", threads, "-i", "pipe:0"];
        if (options.Kind == ExportKind.Gif)
        {
            // A per-frame palette avoids buffering the entire song in the filter graph.
            args.AddRange(["-filter_complex", "[0:v]split[a][b];[a]palettegen=stats_mode=single[p];[b][p]paletteuse=new=1:dither=bayer",
                "-an", "-loop", "0", "-threads", threads, file]);
        }
        else
        {
            if (wave != null) args.AddRange(["-i", wave, "-map", "0:v:0", "-map", "1:a:0", "-c:a", "aac", "-b:a", "192k"]);
            args.AddRange(["-c:v", "libx264", "-threads", threads, "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p",
                "-movflags", "+faststart", "-movie_timescale", "48000"]);
            // A cut can land between frames. Timestamp the last packet on the
            // audio clock and shorten only its display time, keeping all samples.
            if (range.Samples * fps % AudioTrack.Rate != 0)
                args.AddRange(["-bf", "0", "-fps_mode", "passthrough", "-enc_time_base:v", "1:48000",
                    "-video_track_timescale", "48000", "-bsf:v", $"setts=duration=min(DURATION\\,{range.Samples}-PTS)"]);
            args.Add(file);
        }
        token.ThrowIfCancellationRequested();
        using var p = tool.Start(args.ToArray(), true);
        using var cancel = token.Register(() => Ffmpeg.Stop(p));
        var log = p.StandardError.ReadToEndAsync();
        try
        {
            using (var pipe = p.StandardInput.BaseStream)
                await RenderFrames(pipe, scene, display, art, video, width, height, fps, range, progress, token, tool);
            await p.WaitForExitAsync(token);
            if (p.ExitCode != 0) throw new IOException(await log);
        }
        catch (IOException error)
        {
            Ffmpeg.Stop(p);
            token.ThrowIfCancellationRequested();
            string detail = await log;
            throw new IOException((Tr("视频编码失败 ") + (detail.Length > 0 ? detail : error.Message)).Trim(), error);
        }
        finally
        {
            Ffmpeg.Stop(p);
            await p.WaitForExitAsync();
        }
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
