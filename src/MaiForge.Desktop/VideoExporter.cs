// SPDX-License-Identifier: GPL-3.0-only
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal static class VideoExporter
{
    // The editor's cursor and wall clock never enter this loop. Each frame is sampled independently.
    public static async Task Export(string file, Scene scene, Display display, Artwork art, AudioTrack? track,
        int width, int height, int fps, IProgress<int> progress, CancellationToken token, Ffmpeg tool, SoundMix? levels = null)
    {
        string temp = Path.Combine(Path.GetDirectoryName(file)!, $".render-{Guid.NewGuid():N}.mp4");
        double seconds = Math.Max(track?.Duration ?? 0, scene.End + 1);
        int frames = checked((int)Math.Ceiling(seconds * fps));
        // Limit automatic colour-conversion workers on high-core machines. x264 keeps its own threads.
        int filterThreads = Math.Min(4, Environment.ProcessorCount);
        List<string> args = ["-v", "error", "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{width}x{height}",
            "-framerate", fps.ToString(), "-filter_threads", filterThreads.ToString(), "-i", "pipe:0"];
        string? mix = levels != null ? Path.ChangeExtension(temp, ".wav") : null;
        if ((mix ?? track?.Path) is { } audio) args.AddRange(["-i", audio, "-map", "0:v:0", "-map", "1:a:0", "-c:a", "aac", "-b:a", "192k", "-af", "apad", "-shortest"]);
        args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p", "-movflags", "+faststart", temp]);
        try
        {
            token.ThrowIfCancellationRequested();
            if (mix != null) Transport.WriteMix(mix, track, scene.Chart, seconds, levels!, token);
            using var p = tool.Start(args.ToArray(), true);
            using var cancel = token.Register(() => Ffmpeg.Stop(p));
            var log = p.StandardError.ReadToEndAsync();
            try
            {
                using (var pipe = p.StandardInput.BaseStream)
                    await RenderFrames(pipe, scene, display, art, width, height, fps, frames, progress, token, tool);
                await p.WaitForExitAsync(token);
                if (p.ExitCode != 0) throw new IOException(await log);
            }
            catch (IOException error)
            {
                Ffmpeg.Stop(p);
                token.ThrowIfCancellationRequested();
                throw new IOException((Tr("视频编码失败 ") + await log + " " + error.Message).Trim(), error);
            }
            finally { Ffmpeg.Stop(p); }
            token.ThrowIfCancellationRequested();
            File.Move(temp, file, false);
        }
        finally
        {
            File.Delete(temp);
            if (mix != null) File.Delete(mix);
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

    private static async Task RenderFrames(Stream pipe, Scene scene, Display display, Artwork art, int width,
        int height, int fps, int count, IProgress<int> progress, CancellationToken token, Ffmpeg tool)
    {
        using var decoder = art.Video == null ? null : new BackgroundReader(art.Video.Path, width, height, fps, tool);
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
                if (decoder != null)
                {
                    // Decoder already outputs full-size BGRA. Composite directly onto this frame.
                    decoder.Read(i, frame.Bitmap, token);
                    Playfield.DrawBase(frame.Ink, width, height, display, null, videoReady: true);
                }
                else backdrop!.Bitmap.GetPixelSpan().CopyTo(frame.Bitmap.GetPixelSpan());
                Playfield.DrawNotes(frame.Ink, width, height, scene, (double)i / fps, display, art);
                frame.Ink.C.Flush();

                // One writer at a time. While it sends this frame, render into the other buffer.
                await pending;
                pending = Task.Run(() => pipe.Write(frame.Bitmap.GetPixelSpan()), token);
                int percent = (i + 1) * 100 / count;
                if (percent != last) progress.Report(last = percent);
            }
        }
        finally { await pending; }
    }
}
