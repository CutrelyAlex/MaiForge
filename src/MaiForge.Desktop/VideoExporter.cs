// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal static partial class VideoExporter
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Ffmpeg, int, int, int), string> Encoders = new();

    internal static async Task<string> Probe(Ffmpeg tool, ExportOptions options, CancellationToken token)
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
        display = display.ForVideo(options.Layers, options.Overlay);
        var (width, height, fps) = (options.Width, options.Height, options.Fps);
        string threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4).ToString();
        var timeline = options.Timeline(range);
        int? rate = options.VideoRate(timeline.Duration, wave != null);
        bool gif = options.Kind == ExportKind.Gif;
        int passes = options.TargetMegabytes.HasValue ? 2 : 1;
        string codec = gif || passes == 2 || options.Encoder == ExportEncoder.Software
            ? "libx264" : await Probe(tool, options, token);
        var gpu = codec == "h264_nvenc" && scene != null && scene.Alpha?.TransformsBackground != true && art.Media?.HasVideo != true ? CudaComposition.Plan(video, options, timeline) : null;
        if (scene != null && scene.Alpha == null && VideoCache.Eligible(options))
        {
            try
            {
                var hits = await RenderCached(file, scene, display, art, video, wave, options, timeline, gpu,
                    codec, progress, token, tool);
                return (gpu == null ? codec : codec + " · CUDA") + $" · {Tr("缓存")} {hits.Reused}/{hits.Total}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Cache, segment muxer and forced keyframe support are optional.
                token.ThrowIfCancellationRequested();
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }
        int count = timeline.Frames(fps);
        gpu = gpu?.ForTransfer(options, display, art, count);
        for (int pass = 1; pass <= passes; ++pass)
        {
            token.ThrowIfCancellationRequested();
            bool first = pass < passes;
            List<string> args = ["-v", "error", "-n", "-filter_threads", threads, "-filter_complex_threads", threads];
            if (gpu is { Compact: true }) args.AddRange(["-nostats", "-progress", "pipe:2"]);
            AddFrameInput(args, options, gpu);
            if (gif)
                args.AddRange(["-filter_complex", "[0:v]split[a][b];[a]palettegen=stats_mode=single[p];[b][p]paletteuse=new=1:dither=bayer",
                    "-an", "-loop", "0", "-threads", threads, file]);
            else
            {
                gpu?.AddInput(args);
                if (!first && wave != null) args.AddRange(["-i", wave]);
                if (gpu != null)
                    args.AddRange(["-filter_complex", gpu.Filter(options, count), "-map", "[v]"]);
                else args.AddRange(["-map", "0:v:0", "-pix_fmt", "yuv420p"]);
                if (!first && wave != null)
                    args.AddRange(["-map", gpu == null ? "1:a:0" : "2:a:0", "-c:a", "aac", "-b:a", options.AudioKbps + "k"]);
                else args.Add("-an");
                AddEncoder(args, codec, options, rate);
                if (passes == 2) args.AddRange(["-pass", pass.ToString(), "-passlogfile", file + ".stats"]);
                bool partial = timeline.Samples * fps % AudioTrack.Rate != 0;
                if (partial) args.AddRange(["-bf", "0", "-fps_mode", "passthrough", "-enc_time_base:v", "1:48000"]);
                if (first) args.AddRange(["-f", "null", "-"]);
                else
                {
                    if (partial) args.AddRange(["-video_track_timescale", "48000", "-bsf:v",
                        $"setts=duration=min(DURATION\\,{timeline.Samples}-PTS)"]);
                    args.AddRange(["-movflags", "+faststart", "-movie_timescale", "48000", file]);
                }
            }
            try
            {
                await Encode(args, scene, display, art, video, options, timeline, gpu,
                    value => progress(((pass - 1) * 100 + value) / passes), token, tool);
            }
            catch (Exception ex) when (gpu is { Compact: true } && ex is IOException or InvalidDataException)
            {
                token.ThrowIfCancellationRequested();
                gpu = gpu with { Compact = false };
                File.Delete(file);
                --pass;
            }
            catch (IOException) when (gpu != null)
            {
                // Missing CUDA filters or a driver error need not disable NVENC.
                token.ThrowIfCancellationRequested();
                gpu = null;
                File.Delete(file);
                --pass;
            }
            catch (IOException) when (codec != "libx264")
            {
                token.ThrowIfCancellationRequested();
                // A busy or disconnected device should only demote this job.
                Encoders.TryRemove((tool, width, height, fps), out _);
                codec = "libx264";
                File.Delete(file);
                --pass;
            }
        }
        if (options.TargetMegabytes is { } target && new FileInfo(file).Length > target * 1_000_000)
            throw new IOException(Tr("MP4 超出体积上限，请提高上限或缩短区间。"));
        return gif ? "GIF" : gpu != null ? codec + " · CUDA" : codec;
    }

    private static void AddFrameInput(List<string> args, ExportOptions options, CudaComposition? gpu)
    {
        if (gpu != null)
            args.AddRange(["-init_hw_device", "cuda=gpu", "-filter_hw_device", "gpu", "-abort_on", "empty_output_stream"]);
        int width = gpu?.InputWidth(options.Width) ?? options.Width;
        args.AddRange(["-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{width}x{options.Height}",
            "-framerate", options.Fps.ToString(), "-i", "pipe:0"]);
    }

    private static void AddEncoder(List<string> args, string codec, ExportOptions options, int? rate)
    {
        string threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4).ToString();
        args.AddRange(["-c:v", codec, "-threads", threads]);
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
    }

    private static async Task Encode(List<string> args, Scene? scene, Display display, Artwork art, VideoTrack? video,
        ExportOptions options, ExportRange range, CudaComposition? gpu, Action<int> progress, CancellationToken token, Ffmpeg tool, int firstFrame = 0, int? frameCount = null)
    {
        token.ThrowIfCancellationRequested();
        using var process = tool.Start(args.ToArray(), true);
        using var cancel = token.Register(() => Ffmpeg.Stop(process));
        var log = process.StandardError.ReadToEndAsync();
        try
        {
            using (var pipe = process.StandardInput.BaseStream)
                await RenderFrames(pipe, scene, display, art, video, options, range, gpu,
                    progress, token, tool, firstFrame, frameCount);
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0) throw new IOException(await log);
            if (frameCount.HasValue || gpu is { Compact: true })
            {
                int expected = frameCount ?? range.Frames(options.Fps);
                string? last = (await log).Split('\n').LastOrDefault(l => l.StartsWith("frame=", StringComparison.Ordinal));
                if (last == null || !int.TryParse(last.AsSpan(6), out int frames) || frames != expected)
                    throw new InvalidDataException();
            }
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
        VideoTrack? video, ExportOptions options, CancellationToken token, Ffmpeg? tool)
    {
        token.ThrowIfCancellationRequested();
        var (width, height, time) = (options.Width, options.Height, options.FrameSeconds);
        var chart = document.Difficulties.Single(d => d.Id == difficulty);
        var scene = new Scene(chart);
        var card = options.Card ?? MainWindow.MakeCard(CoverLayout.FrameOnly, document, chart);
        using var renderer = new CoverRenderer(card.Layout);
        using var image = new Frame(width, height);
        using var decoder = video == null || tool == null ? null : new BackgroundReader(width, height, 30, tool);
        using var pv = decoder == null ? null : new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var backdrop = decoder != null && decoder.Read(video!.Sample(time), pv!, token) ? pv : art.Background;
        image.Ink.C.Clear(card.Layout.Transparent && options.Kind == ExportKind.Png ? SKColors.Transparent : new SKColor(0xff131519));
        renderer.Draw(image.Ink, width, height, card, time, art.Background,
            card.Layout.Transparent && options.Kind == ExportKind.Png ? null : () =>
            {
                Playfield.Compose(image.Ink, width, height, scene, time, display, art, backdrop);
            });
        token.ThrowIfCancellationRequested();
        using var source = SKImage.FromBitmap(image.Bitmap);
        using var encoded = source.Encode(options.Kind == ExportKind.Png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 95)
            ?? throw new IOException(Tr("封面图像编码失败。"));
        await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await encoded.AsStream().CopyToAsync(output, token);
    }

    private sealed class Frame : IDisposable
    {
        public SKBitmap Bitmap { get; }
        public Ink Ink { get; }
        public Task Sent { get; set; } = Task.CompletedTask;
        private SKBitmap? _straight, _square;
        public SKBitmap Square(int side) => _square ??= new SKBitmap(side, side, SKColorType.Bgra8888, SKAlphaType.Premul);

        // Skia draws premultiplied pixels. overlay_cuda expects straight alpha.
        public SKBitmap StraightAlpha(bool compact)
        {
            int x = compact ? CudaComposition.Margin : 0;
            if (compact && !CudaComposition.UniformSides(Bitmap.GetPixelSpan(), Bitmap.Width))
                throw new InvalidDataException("Non-uniform foreground margins");
            _straight ??= new SKBitmap(Bitmap.Width - 2 * x, Bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            using var pixels = Bitmap.PeekPixels();
            if (!pixels.ReadPixels(_straight.Info, _straight.GetPixels(), _straight.RowBytes, x, 0))
                throw new IOException("BGRA premultiplied → straight alpha");
            return _straight;
        }

        public Frame(int width, int height)
        {
            Bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            Ink = new Ink(new SKCanvas(Bitmap));
        }

        public void Dispose()
        {
            _straight?.Dispose();
            _square?.Dispose();
            Ink.Dispose();
            Ink.C.Dispose();
            Bitmap.Dispose();
        }
    }

    // Decode on one producer. Draw independent frames in parallel and let only
    // the next completed frame write to the encoder. A slot cannot be reused
    // until its write completes, including on cancellation or a broken pipe.
    private sealed class FrameQueue(Stream pipe, int width, int height, int count, CudaComposition? gpu, Action<int> progress,
        CancellationToken token) : IAsyncDisposable
    {
        private readonly Frame?[] _slots = new Frame?[Math.Clamp(Math.Min(Environment.ProcessorCount,
            48 * 1024 * 1024 / (width * height * (gpu != null ? 8 : 4))), 2, 4)];
        private Task _tail = Task.CompletedTask;
        private int _last = -1;

        public async ValueTask<Frame> Acquire(int index)
        {
            var frame = _slots[index % _slots.Length] ??= new Frame(width, height);
            await frame.Sent;
            token.ThrowIfCancellationRequested();
            return frame;
        }

        public void Send(int index, Frame frame, Action? draw = null, bool transparent = false)
        {
            var previous = _tail;
            frame.Sent = _tail = Task.Run(async () =>
            {
                var output = frame.Bitmap;
                try
                {
                    token.ThrowIfCancellationRequested();
                    draw?.Invoke();
                    frame.Ink.C.Flush();
                    if (transparent) output = frame.StraightAlpha(gpu is { Compact: true });
                    else if (gpu is { Compact: true }) throw new InvalidDataException("Opaque foreground frame");
                }
                finally { await previous; }
                token.ThrowIfCancellationRequested();
                pipe.Write(output.GetPixelSpan());
                int percent = (int)((index + 1L) * 100 / count);
                if (percent != _last) progress(_last = percent);
            });
        }

        public async ValueTask DisposeAsync()
        {
            try { await _tail; }
            finally { foreach (var slot in _slots) slot?.Dispose(); }
        }
    }

    private static async Task RenderFrames(Stream pipe, Scene? scene, Display display, Artwork art, VideoTrack? video,
        ExportOptions options, ExportRange range, CudaComposition? gpu, Action<int> progress, CancellationToken token, Ffmpeg tool, int firstFrame, int? frameCount)
    {
        var (width, height, fps) = (options.Width, options.Height, options.Fps);
        int count = frameCount ?? range.Frames(fps);
        var card = options.Card;
        bool cardRight = display.Video.MoveCardRight;
        using var renderer = card == null ? null : new CoverRenderer(card.Layout);
        var intro = new IntroSequence(options.Intro, options.Trailer ? options.FrameSeconds : null, options.Opening);
        int introFrames = (int)Math.Ceiling(options.Intro * fps);
        var lead = options.Lead;
        double main = range.Start + options.Intro + lead.Duration;
        bool square = scene != null && !display.Video.ExtendBackground;
        int side = Math.Min(width, height);
        using var introPv = video == null || (lead.Duration == 0 && (!options.Trailer || introFrames == 0)) ? null : new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var decoder = video == null ? null : new BackgroundReader(width, height, fps, tool);
        using var cropped = square && video != null ? new BackgroundReader(side, side, fps, tool) : null;
        bool media = art.Media?.HasVideo == true && scene?.Alpha != null;
        bool animatedBoard = scene?.Alpha?.ChangesFrame == true || media || cropped != null;
        if (media) art.Media!.Export(fps);
        using var backdrop = decoder == null && !animatedBoard ? new Frame(width, height) : null;
        if (backdrop != null)
        {
            Playfield.DrawBase(backdrop.Ink, width, height, display, art.Background, frame: art.BoardFrame, effect: scene?.Alpha?.Frame(0));
            backdrop.Ink.C.Flush();
        }
        using var board = decoder != null && scene != null && !animatedBoard ? new Frame(width, height) : null;
        if (board != null)
        {
            board.Ink.C.Clear(SKColors.Transparent);
            Playfield.DrawBase(board.Ink, width, height, display, null, videoReady: true, frame: art.BoardFrame, effect: scene?.Alpha?.Frame(0));
            board.Ink.C.Flush();
            board.Bitmap.SetImmutable();
        }
        await using var queue = new FrameQueue(pipe, width, height, count, gpu, progress, token);
        for (int local = 0; local < count; ++local)
        {
            int i = firstFrame + local;
            var frame = await queue.Acquire(local);
            double time = range.FrameTime(i, fps);
            if (i < introFrames && card != null)
            {
                double elapsed = (double)i / fps;
                bool showPv = intro.IsPreview && intro.ShowingCard(elapsed) && decoder != null &&
                    decoder.Read(video!.Sample(intro.MediaTime(elapsed)), introPv!, token);
                using var composite = media && intro.IsPreview && intro.ShowingCard(elapsed)
                    ? art.Media!.Composite(showPv ? introPv : art.Background, width, height, intro.MediaTime(elapsed), false) : null;
                renderer!.DrawMovieIntro(frame.Ink, width, height, card, intro, elapsed,
                    composite ?? (showPv ? introPv : null), scene!, range.Start + options.Intro, display, art);
            }
            else if (lead.Duration > 0 && time < main - .000001 && scene != null)
            {
                double at = lead.Frozen ? main : time;
                var pv = cropped == null ? introPv : frame.Square(side);
                bool ready = cropped != null ? cropped.Read(BackgroundReader.Fill(video!.Sample(at)), pv!, token)
                    : decoder != null && decoder.Read(video!.Sample(at), pv!, token);
                lead.Draw(frame.Ink, width, height, scene, display, art, ready ? pv : art.Background, at, main - time);
                if (options.Overlay && card != null) renderer!.Draw(frame.Ink, width, height, card, at, art.Background, overlay: true, cardRight: cardRight);
                lead.DrawFreezeIndicator(frame.Ink, width, height);
            }
            else
            {
                var sample = video?.Sample(time) ?? default;
                bool transparent = gpu != null && local >= gpu.First && local < gpu.Limit;
                bool ready = !transparent && decoder != null && (cropped ?? decoder).Read(
                    cropped == null ? sample : BackgroundReader.Fill(sample), cropped == null ? frame.Bitmap : frame.Square(side), token,
                    sequential: sample.Clip is { } clip && time * 1000 < clip.EndMs);
                void DrawFrame()
                {
                    if (cropped != null)
                        Playfield.Compose(frame.Ink, width, height, scene!, time, display, art,
                            ready ? frame.Square(side) : art.Background);
                    else if (animatedBoard)
                    {
                        if (transparent) frame.Ink.C.Clear(SKColors.Black.WithAlpha((byte)Math.Round(255 * (1 - sample.Light))));
                        var pose = scene!.Alpha!.Frame(time);
                        bool transform = pose.PvRotation != 0 || pose.PvX != 0 || pose.PvY != 0 || pose.FullFlip != null;
                        bool copy = ready && (media || transform || ScreenFilters.At(scene.Alpha, time) != null);
                        using var source = copy ? frame.Bitmap.Copy() : null;
                        Playfield.Compose(frame.Ink, width, height, scene, time, display, art,
                            ready || transparent ? source : art.Background, videoReady: (ready || transparent) && !copy);
                    }
                    else if (scene?.FireworkAt(time) is { } burst)
                    {
                        // Only active bursts need a fresh layer between the background and the skin.
                        if (transparent) frame.Ink.C.Clear(SKColors.Black.WithAlpha((byte)Math.Round(255 * (1 - sample.Light))));
                        Playfield.DrawBase(frame.Ink, width, height, display, ready || transparent ? null : art.Background,
                            videoReady: ready || transparent, frame: art.BoardFrame, effect: scene.Alpha?.Frame(time), firework: burst);
                    }
                    else if (transparent)
                    {
                        if (sample.Light >= 1) board!.Bitmap.GetPixelSpan().CopyTo(frame.Bitmap.GetPixelSpan());
                        else
                        {
                            frame.Ink.C.Clear(SKColors.Black.WithAlpha((byte)Math.Round(255 * (1 - sample.Light))));
                            frame.Ink.C.DrawBitmap(board!.Bitmap, 0, 0);
                        }
                    }
                    else if (backdrop != null) backdrop.Bitmap.GetPixelSpan().CopyTo(frame.Bitmap.GetPixelSpan());
                    else if (scene == null)
                    {
                        // Packaged PVs never include the editor's board.
                        if (!ready) Playfield.DrawBackdrop(frame.Ink.C, width, height, art.Background);
                    }
                    else if (ready) frame.Ink.C.DrawBitmap(board!.Bitmap, 0, 0);
                    else Playfield.DrawBase(frame.Ink, width, height, display, art.Background, frame: art.BoardFrame, effect: scene.Alpha?.Frame(time));

                    if (!animatedBoard && scene != null)
                    {
                        Playfield.DrawNotes(frame.Ink, width, height, scene, time, display, art);
                        Playfield.DrawMetadata(frame.Ink, width, height, scene, time, display);
                    }
                    // The cover renderer owns mutable font and paint objects.
                    if (options.Overlay && card != null)
                        lock (renderer!) renderer.Draw(frame.Ink, width, height, card, time, art.Background, overlay: true, cardRight: cardRight);
                }
                // Overlay decoders are ordered producers, never accessed by frame workers.
                if (media) { DrawFrame(); queue.Send(local, frame); }
                else queue.Send(local, frame, DrawFrame, transparent);
                continue;
            }
            queue.Send(local, frame);
        }
    }
}
