// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Simai;
using SkiaSharp;

namespace MaiForge.Desktop;

internal static class VideoExporter
{
    // The editor's cursor and wall clock never enter this loop. Each frame is sampled independently.
    public static async Task Export(string file, Scene scene, Display display, Artwork art, AudioTrack? track,
        int width, int height, int fps, IProgress<int> progress, CancellationToken token, SoundMix? levels = null)
    {
        string temp = Path.Combine(Path.GetDirectoryName(file)!, $".render-{Guid.NewGuid():N}.mp4");
        double seconds = Math.Max(track?.Duration ?? 0, scene.End + 1);
        int frames = checked((int)Math.Ceiling(seconds * fps));
        List<string> args = ["-v", "error", "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{width}x{height}",
            "-framerate", fps.ToString(), "-i", "pipe:0"];
        string? mix = levels != null ? Path.ChangeExtension(temp, ".wav") : null;
        if ((mix ?? track?.Path) is { } audio) args.AddRange(["-i", audio, "-map", "0:v:0", "-map", "1:a:0", "-c:a", "aac", "-b:a", "192k", "-af", "apad", "-shortest"]);
        args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p", "-movflags", "+faststart", temp]);
        try
        {
            token.ThrowIfCancellationRequested();
            if (mix != null) Transport.WriteMix(mix, track, scene.Chart, seconds, levels!, token);
            using var p = Ffmpeg.Start(args.ToArray(), true);
            using var cancel = token.Register(() => Ffmpeg.Stop(p));
            var log = p.StandardError.ReadToEndAsync();
            try
            {
                using var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
                using var canvas = new SKCanvas(bmp);
                using var brush = new Ink(canvas);
                using var decoder = art.Video == null ? null : new BackgroundReader(art.Video.Path, width, height, fps);
                using var frame = decoder == null ? null : new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                using (var pipe = p.StandardInput.BaseStream)
                {
                    int last = -1;
                    for (int i = 0; i < frames; ++i)
                    {
                        token.ThrowIfCancellationRequested();
                        decoder?.Read(i, frame!, token);
                        Playfield.Draw(brush, width, height, scene, (double)i / fps, display, art, videoFrame: frame);
                        canvas.Flush();
                        pipe.Write(bmp.GetPixelSpan());
                        int percent = (i + 1) * 100 / frames;
                        if (percent != last) progress.Report(last = percent);
                    }
                }
                await p.WaitForExitAsync(token);
                if (p.ExitCode != 0) throw new IOException(await log);
            }
            catch (IOException error)
            {
                Ffmpeg.Stop(p);
                token.ThrowIfCancellationRequested();
                throw new IOException(("视频编码失败 " + await log + " " + error.Message).Trim(), error);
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
}
