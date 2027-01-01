// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Text.Json;
using MaiForge.Core;
using SkiaSharp;

namespace MaiForge.Desktop;

// Each part starts at a closed GOP. Only video goes into the cache. Mixing and
// final muxing always use the current job, including its exact 48 kHz end time.
internal static class VideoCache
{
    internal const int Seconds = 4;
    private const long Budget = 3L * 1024 * 1024 * 1024;
    internal static string Root => Path.Combine(LocalMedia.Root, "cache", "video");
    internal static readonly SemaphoreSlim Gate = new(1, 1);
    internal sealed record Part(int First, int Count, string Key)
    {
        public string? FileName { get; set; }
        public long Bytes { get; set; }
    }

    internal static long IndexBytes(ExportRange timeline, int fps, bool audio) =>
        16384 + 40L * timeline.Frames(fps) + (audio ? 32 * (timeline.Samples / 1024 + 2) : 0);

    internal static bool Eligible(ExportOptions options) =>
        options.Incremental && options.Kind is ExportKind.Mp4 or ExportKind.Mp4AndWav &&
        options.TargetMegabytes == null && options.Fps is 30 or 60 or 120;

    internal static bool HasIdleSpace(Part[] parts)
    {
        long used = parts.Sum(p => p.Bytes);
        if (used >= Budget) return false;
        var volume = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Root))!);
        return volume.AvailableFreeSpace >= 1024L * 1024 * 1024;
    }

    private static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static string FileDigest(string path, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer = stackalloc byte[32768];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer[..read]);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // Fingerprint the actual immutable pixels. A skin can be reloaded under
    // the same filename, or the on-disk files can change after enqueue.
    private static string ImageKey(SKImage? image)
    {
        if (image == null) return "";
        using var pixels = image.PeekPixels() ?? throw new InvalidDataException();
        return $"{image.Width}/{image.Height}/{image.ColorType}/{image.AlphaType}/{Digest(pixels.GetPixelSpan())}";
    }

    private static string Key<T>(T data) => Digest(JsonSerializer.SerializeToUtf8Bytes(data));

    internal static Part[] Plan(Scene scene, Display display, Artwork art, VideoTrack? video,
        ExportOptions options, ExportRange timeline, string codec, bool cuda, Ffmpeg tool, CancellationToken token)
    {
        display = display.ForVideo(options.Layers, options.Overlay);
        var fps = options.Fps;
        var frames = timeline.Frames(fps);
        var media = video?.Clips.Select(c => c.Source).Distinct()
            .Select(p => FileDigest(p, token)).ToArray();
        var skin = art.Skin.OrderBy(item => item.Key, StringComparer.Ordinal)
            .Select(item => new { item.Key, Pixels = ImageKey(item.Value) }).ToArray();
        using var background = art.Background == null ? null : SKImage.FromBitmap(art.Background);
        var common = Key(new
        {
            typeof(VideoCache).Module.ModuleVersionId, tool, codec, cuda,
            options.Width, options.Height, fps, options.Quality, options.VideoKbps,
            Partial = timeline.Samples * fps % AudioTrack.Rate != 0,
            timeline.First, display, display.WideFrame, display.ReverseTouchHold, skin, Board = ImageKey(art.BoardFrame),
            Tempo = display.Video.Rhythm ? scene.Chart.Tempo.Changes.Select(t =>
                new { t.Bpm, Time = scene.Chart.Tempo.SecondsAt(t.Beat) }) : null,
            Typeface = display.Video.HasMetadata || display.Video.HasCounters || display.Video.Judgements != Judgements.None
                ? OverlayAssets.Font(display.Video).FamilyName : null,
            Background = ImageKey(background), video, media, InterfaceLanguage.Current,
            // An Alpha change can affect notes before the command or long after it.
            Alpha = scene.Alpha == null ? null : new
            {
                scene.Chart.Events,
                Images = art.AlphaImages.Select(kv => new { kv.Key, Pixels = ImageKey(kv.Value) }),
                Fonts = art.AlphaFonts.Select(kv => new { kv.Key, kv.Value.FamilyName }),
                Notes = scene.Chart.Notes.Select(n => new { n.Token, n.Stream, n.TimeSeconds, n.EndSeconds })
            }
        });
        var card = options.Card;
        if (card != null && !card.Layout.Layers.Any(l => l.Kind == CoverElement.Text && l.Text.Contains("{notes}")))
            card = card with { Notes = 0 };
        var cardKey = card == null ? null : Key(card);
        var intro = Key(new
        {
            options.Intro, options.Trailer, Source = options.Trailer ? options.FrameSeconds : 0,
            options.Opening.Style, options.Opening.Pack?.Fps, options.Opening.Pack?.CutFrame,
            options.Opening.Pack?.Stage.Width, options.Opening.Pack?.Stage.Height,
            Pack = options.Opening.Pack?.CacheInputs.Select(f => Digest(f)).ToArray()
        });
        double afterIntro = timeline.Start + options.Intro;
        double main = afterIntro + options.Lead.Duration;
        List<Part> parts = [];
        for (int first = 0; first < frames; first += Seconds * fps)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(Seconds * fps, frames - first);
            double from = timeline.FrameTime(first, fps), to = timeline.FrameTime(first + count, fps);
            bool opening = first < Math.Ceiling(options.Intro * fps);
            bool lead = options.Lead.Duration > 0 && to >= afterIntro && from < main;
            // The intro shows a fixed preview. A frozen lead may show the
            // first chart frame well before it would enter a moving window.
            if (opening) to = Math.Max(to, afterIntro);
            if (lead && options.Lead.Frozen) to = Math.Max(to, main);
            double slack = .01 + Math.Max(Math.Abs(from), Math.Abs(to)) * 2e-7;
            // A burst can start in the previous part and outlive the short hit effects.
            var firework = scene.FireworkAt(from);
            from -= .23 + slack;
            to += display.LookAhead + slack;
            var notes = new List<object>();
            foreach (var v in scene.Candidates(from, to))
            {
                var n = v.Note;
                if ((double)n.TimeSeconds > to || (double)n.EndSeconds < from) continue;
                // Text offsets and IDs change when inserting an unrelated
                // earlier note. Use rendered timing, shape and chord state.
                notes.Add(new { n.Token, n.Kind, n.TimeSeconds, n.EndSeconds, v.Flags, v.Each, v.SlideEach,
                    Routes = v.Routes.Select(r => new { r.Start, r.End, r.First, r.IsBreak }) });
            }
            parts.Add(new(first, count, Key(new
            {
                common, first, count, notes, firework, options.Overlay,
                // Distant edits can change both the running prefix and the denominators.
                Score = display.Video.HasCounters ? scene.Score.At(from) : default,
                Card = opening || options.Overlay ? cardKey : null,
                Intro = opening ? intro : null,
                Lead = lead ? options.Lead : default, Main = lead ? main : 0
            })));
        }
        return [.. parts];
    }

    private static IEnumerable<FileInfo> Files() =>
        new DirectoryInfo(Root).EnumerateFiles("*.mp4").Where(f =>
            f.Name.Length == 133 && f.Name[64] == '-' && f.Name[..64].All(char.IsAsciiHexDigit) &&
            f.Name[65..129].All(char.IsAsciiHexDigit) && (f.Attributes & FileAttributes.ReparsePoint) == 0);

    internal static int Find(Part[] parts, CancellationToken token)
    {
        Directory.CreateDirectory(Root);
        var wanted = parts.ToDictionary(p => p.Key);
        foreach (var file in Files())
        {
            token.ThrowIfCancellationRequested();
            if (!wanted.TryGetValue(file.Name[..64], out var part)) continue;
            if (file.Length <= 0 || FileDigest(file.FullName, token) != file.Name[65..129])
            {
                file.Delete();
                continue;
            }
            file.LastWriteTimeUtc = DateTime.UtcNow;
            part.FileName = file.Name;
            part.Bytes = file.Length;
        }
        return parts.Count(p => p.FileName != null);
    }

    internal static void Store(Part part, string path, CancellationToken token)
    {
        long bytes = new FileInfo(path).Length;
        if (bytes == 0) throw new InvalidDataException();
        var name = $"{part.Key}-{FileDigest(path, token)}.mp4";
        File.Move(path, Path.Combine(Root, name), true);
        part.FileName = name;
        part.Bytes = bytes;
    }

    internal static void Prune(bool clear = false)
    {
        if (!Directory.Exists(Root)) return;
        // Only collect abandoned runs created by this cache. Another app
        // instance may still be producing a recent run.
        var cutoff = DateTime.UtcNow.AddDays(-1);
        foreach (var file in new DirectoryInfo(Root).EnumerateFiles("pending-*"))
        {
            if (file.LastWriteTimeUtc < cutoff && file.Name.Length > 40 &&
                Guid.TryParseExact(file.Name.AsSpan(8, 32), "N", out _) &&
                file.Extension is ".mp4" or ".csv" or ".ffconcat" && (file.Attributes & FileAttributes.ReparsePoint) == 0)
                file.Delete();
        }
        long bytes = 0;
        foreach (var file in Files().OrderByDescending(f => f.LastWriteTimeUtc))
        {
            bytes += file.Length;
            if (clear || bytes > Budget) file.Delete();
        }
    }
}
