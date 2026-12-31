// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Text;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal static class ExportWriter
{
    public static async Task Write(ExportJob job, IProgress<ExportProgress> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var source = job.Snapshot!;
        if (source.Tool is { } tool && !tool.Unchanged())
            throw new IOException(Tr("FFmpeg 已变化，请重新导出。"));
        job.CheckDestination();
        var options = job.Options;
        string staging = Path.Combine(Path.GetDirectoryName(job.Target)!, ".maiforge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var files = job.Paths.Select(path => Path.Combine(staging, Path.GetFileName(path))).ToArray();
            using var videos = source.Composition?.Open();
            using var leases = source.Inputs == null ? null : ExportVideo.Open(source.Inputs.Files);
            // Folder batches bind the selected skin but decode their own jacket
            // only while this item occupies the queue's single worker.
            if (!options.Chart && source.Image != null && source.Art != null)
            {
                using var background = source.Image.Open();
                source.Art.LoadBackground(background.Name);
            }
            if (options.UsesVideo && source.Document.MajdataAlpha && source.AlphaDirectory != null)
            {
                var chart = source.Document.Difficulties.Single(d => d.Id == source.Difficulty);
                source.Art!.LoadAlpha(source.AlphaDirectory, Artwork.AlphaPaths(chart), token);
                if (source.Art.MissingAlpha.Length > 0) throw new IOException(Tr("缺少素材") + " " + source.Art.MissingAlpha[0]);
            }
            if (options.Still && options.UsesVideo && source.Document.MajdataAlpha)
            {
                var chart = source.Document.Difficulties.Single(d => d.Id == source.Difficulty);
                source.Art!.SetMedia(await AlphaMediaPlayback.Load(source.Inputs?.Plan ?? AlphaMediaPlan.Read(chart, source.AlphaDirectory),
                    source.AlphaDirectory, null, source.Tool, token, audio: false));
            }
            if (options.Still)
                await VideoExporter.Cover(files[0], source.Document, source.Difficulty, source.Display, source.Art!,
                    source.Composition?.Track, options, token, source.Tool);
            else if (options.Edit is { } edit)
                job.Codec = await edit.Write(files[0], source.Tool!, options, progress, token);
            else if (options.Chart)
            {
                if (source.Composition is { } composition)
                {
                    string path = Path.Combine(staging, "rendered.mp4");
                    job.Codec = await VideoExporter.Render(path, null, source.Display, source.Art!, composition.Track, null,
                        new(ExportKind.Mp4, 1280, 720, 60), new(0, source.PackageEnd),
                        percent => progress.Report(new(ExportStep.Render, percent * 90 / 100)), token, source.Tool!);
                    source = source with { Video = ExportFile.Capture(path) };
                }
                await Package(source, options.Kind, options.Kind == ExportKind.Folder ? staging : files[0], progress, token);
                if (source.Composition != null) File.Delete(source.Video!.Path);
            }
            else
            {
                using var audio = source.Audio?.Open();
                var track = source.Track;
                if (audio != null) track = await AudioTrack.Load(audio.Name, source.Tool!, token);
                var chart = source.Document.Difficulties.Single(d => d.Id == source.Difficulty);
                using var media = !chart.MajdataAlpha ? null : await AlphaMediaPlayback.Load(
                    source.Inputs?.Plan ?? AlphaMediaPlan.Read(chart, source.AlphaDirectory), source.AlphaDirectory, track, source.Tool, token,
                    video: options.Video, audio: options.Kind != ExportKind.Gif);
                track = media?.Mix ?? track;
                if (options.Video) source.Art!.SetMedia(media);
                var scene = options.Video || options.Range == null && chart.MajdataAlpha ? new Scene(chart) : null;
                var range = options.Range ?? ExportRange.Whole(scene?.End ??
                    (double)chart.Notes.Select(n => n.EndSeconds).DefaultIfEmpty().Max(), track, media?.End ?? 0);
                string? wave = options.WritesWave ? files[^1] :
                    options.Kind == ExportKind.Mp4 && (track != null || options.Mix != null || options.Intro > 0 || options.CountBeats) ? Path.Combine(staging, "mix.wav") : null;
                if (wave != null)
                {
                    int weight = options.Video ? 10 : 99;
                    Transport.WriteRange(wave, track, chart, range, options.Mix ?? ExportRange.Original, token,
                        value => progress.Report(new(ExportStep.Mix, value * weight / 100)), options.Intro,
                        options.Trailer ? options.FrameSeconds : null, options.Lead,
                        options.CountBeats ? ClockCues.For(source.Document, chart, options.CountIn) : default, options.Opening);
                }
                if (options.Video)
                {
                    int start = wave == null ? 0 : 10;
                    token.ThrowIfCancellationRequested();
                    job.Codec = await VideoExporter.Render(files[0], scene!, source.Display, source.Art!, source.Composition?.Track,
                        wave, options, range, value => progress.Report(new(ExportStep.Render, start + value * (99 - start) / 100)),
                        token, source.Tool!);
                }
            }
            token.ThrowIfCancellationRequested();
            job.CheckDestination();
            progress.Report(new(ExportStep.Publish, 99));
            // The renderer only touches staging. Publish the complete set together.
            if (options.Kind == ExportKind.Folder) files = Directory.GetFiles(staging, "*", SearchOption.AllDirectories);
            job.OutputBytes = files.Sum(file => new FileInfo(file).Length);
            if (options.Kind == ExportKind.Folder && !Directory.Exists(job.Target))
                Directory.Move(staging, job.Target);
            else
                Publish(job, files, staging);
        }
        finally
        {
            if (source.Document.MajdataAlpha && options.UsesVideo) source.Art?.SetMedia(null);
            if (!options.Chart && source.Image != null) source.Art?.LoadBackground(null);
            // A Windows hardware encoder can retain an output handle briefly after process exit.
            for (int retry = 0; Directory.Exists(staging); retry++)
            {
                try { Directory.Delete(staging, true); break; }
                catch (Exception e) when (retry < 7 && e is IOException or UnauthorizedAccessException)
                { await Task.Delay(25 << retry); }
            }
        }
    }

    private static void Publish(ExportJob job, string[] files, string staging)
    {
        // Keep rollback copies outside staging so a failed restore never deletes the originals.
        var backup = staging + "-backup";
        var written = new Stack<(string Target, string? Previous)>();
        try
        {
            foreach (string file in files)
            {
                string relative = Path.GetRelativePath(staging, file);
                string target = job.Options.Kind == ExportKind.Folder
                    ? AlphaAssets.LocalPath(job.Target, relative) : job.Outputs.Single(path => Path.GetFileName(path) == relative);
                if (!job.Outputs.Contains(target, StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException(relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string? previous = null;
                if (File.Exists(target))
                {
                    if (!job.Replacements.Contains(ExportFile.Capture(target)))
                        throw new IOException(Tr("目标已变化，请重新导出。") + " " + target);
                    previous = Path.Combine(backup, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(previous)!);
                    File.Replace(file, target, previous);
                }
                else File.Move(file, target);
                written.Push((target, previous));
            }
        }
        catch
        {
            while (written.TryPop(out var item))
            {
                if (item.Previous == null) File.Delete(item.Target);
                else File.Move(item.Previous, item.Target, overwrite: true);
            }
            throw;
        }
        finally
        {
            if (Directory.Exists(backup) && !Directory.EnumerateFileSystemEntries(backup).Any()) Directory.Delete(backup);
        }
        if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
    }

    private static async Task Package(ExportSnapshot source, ExportKind kind, string destination,
        IProgress<ExportProgress> progress, CancellationToken token)
    {
        int start = source.Composition != null ? 90 : 0;
        progress.Report(new(ExportStep.Package, start));
        var document = source.Document;
        if (kind != ExportKind.Text && ChartEdit.HasField(document.Text, "video"))
        {
            var name = source.Video == null ? "" : "pv" + Path.GetExtension(source.Video.Path).ToLowerInvariant();
            document = document.Reparse(ChartEdit.Field(document.Text, "video", name));
        }
        var bytes = document.GetEncodedBytes();
        if (kind == ExportKind.Text)
        {
            await File.WriteAllBytesAsync(destination, bytes, token);
            return;
        }
        bool adx = kind == ExportKind.Adx;
        await using var zip = kind == ExportKind.Folder ? null : ZipFile.Open(destination, ZipArchiveMode.Create, Encoding.UTF8);
        Stream Create(string name, bool compress = false) => zip == null ?
            new FileStream(Path.Combine(destination, name), FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true) :
            zip.CreateEntry(name, compress ? CompressionLevel.Optimal : CompressionLevel.NoCompression).Open();

        await using (var text = Create("maidata.txt", true)) await text.WriteAsync(bytes, token);
        if (source.PackageSheet != null)
        {
            await using var timeline = Create(AlphaAssets.Timeline, true);
            await timeline.WriteAsync(source.PackageSheet.Encode(), token);
        }
        if (adx)
        {
            await using var metadata = Create("chart.json", true);
            await metadata.WriteAsync(ChartPackage.AdxMetadata(source.Document), token);
        }
        var buffer = new byte[131072];
        long total = (source.Audio?.Size ?? 0) + (source.Image?.Size ?? 0) + (source.Video?.Size ?? 0);
        if (source.ExtraFiles != null) total += source.ExtraFiles.Values.Sum(f => f.Size);
        long written = 0;
        int last = 0;
        foreach (var (media, stem) in new[] { (source.Audio, "track"), (source.Image, "bg"), (source.Video, "pv") })
        {
            if (media == null) continue;
            token.ThrowIfCancellationRequested();
            await using var input = media.Open();
            var ext = Path.GetExtension(input.Name).ToLowerInvariant();
            if (adx && stem == "track" && ext is not (".mp3" or ".ogg"))
            {
                await using var ogg = Create("track.ogg");
                using var encoder = source.Tool!.Start(["-v", "error", "-nostdin", "-i", input.Name, "-map", "0:a:0",
                    "-ac", "2", "-ar", "48000", "-c:a", "libvorbis", "-q:a", "8", "-f", "ogg", "pipe:1"]);
                using var stop = token.Register(() => Ffmpeg.Stop(encoder));
                var log = encoder.StandardError.ReadToEndAsync();
                try
                {
                    await encoder.StandardOutput.BaseStream.CopyToAsync(ogg, token);
                    await encoder.WaitForExitAsync(token);
                    if (encoder.ExitCode != 0) throw new IOException(Tr("ADX 音频转换失败  ") + await log);
                }
                finally { Ffmpeg.Stop(encoder); }
                written += media.Size;
                continue;
            }
            await Copy(input, stem + ext);
        }
        if (source.ExtraFiles != null)
            foreach (var (name, media) in source.ExtraFiles)
            {
                await using var input = media.Open();
                await Copy(input, name);
            }

        async Task Copy(Stream input, string name)
        {
            if (zip == null) Directory.CreateDirectory(Path.GetDirectoryName(AlphaAssets.LocalPath(destination, name))!);
            await using var output = Create(name);
            int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, count), token);
                written += count;
                int percent = start + (int)(written * (99d - start) / total);
                if (percent != last) progress.Report(new(ExportStep.Package, last = percent));
            }
        }
    }
}
