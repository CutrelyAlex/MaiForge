// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using MaiForge.Simai.Alpha;
using MaiForge.Core;
using System.Runtime.InteropServices;
using MaiForge.Simai;
using SkiaSharp;

internal partial class Program
{
    private static void CheckCommunity(string[] paths)
    {
        if (paths.Length == 0) throw new ArgumentException("Specify at least one maidata.txt");
        using var art = new Artwork();
        art.LoadSkin(LocalMedia.StartupSkin());
        using var bitmap = new SKBitmap(960, 540);
        using var canvas = new SKCanvas(bitmap);
        using var ink = new Ink(canvas);
        var failures = new List<string>();
        foreach (var file in paths)
        {
            var root = Path.GetDirectoryName(file)!;
            var bytes = File.ReadAllBytes(file);
            var doc = SimaiDocument.FromBytes(bytes);
            if (!doc.MajdataAlpha || !doc.GetEncodedBytes().SequenceEqual(bytes)) throw new Exception("Import mismatch " + file);
            foreach (var chart in doc.Difficulties.Where(c => c.Notes.Count + c.Events.Count > 0))
            {
                var scene = new Scene(chart);
                var plan = AlphaMediaPlan.Read(chart,root);
                art.LoadAlpha(root,Artwork.AlphaPaths(chart));
                var issues = scene.Alpha!.Unrendered.Concat(art.MissingAlpha).Distinct().ToArray();
                if (issues.Length > 0) failures.Add(string.Join(",", issues.Take(8)));
                int count = 0, before = failures.Count;
                foreach (var n in chart.Notes)
                {
                    if (n.Decoration == null) { failures.Add("Missing decoration " + n.Token); continue; }
                    try
                    {
                        foreach (var step in AlphaNotation.Steps(n))
                        {
                            var rebuilt = step.Rewrite(n.Token, end:step.Data.End);
                            if (rebuilt != n.Token) failures.Add(n.Token + " => " + rebuilt);
                            count++;
                        }
                    }
                    catch (Exception ex) { failures.Add(n.Token + " " + ex.Message); }
                }
                foreach (var e in chart.Events.Where(e => e.Name == "TEXT"))
                foreach (var caption in scene.Alpha.Captions((double)e.Seconds + .05))
                    if (Path.HasExtension(caption.Font) && !art.AlphaFonts.ContainsKey(caption.Font))
                        failures.Add("Missing font " + caption.Font);
                var busiest = chart.Events.GroupBy(e => (int)e.Seconds).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? 0;
                byte[]? firstFrame = null;
                foreach (double time in new[]{busiest+.25, 0, scene.End*.5, busiest+.25})
                {
                    Playfield.Compose(ink, bitmap.Width, bitmap.Height, scene, time, new Display(), art, null);
                    if (time != busiest + .25) continue;
                    firstFrame ??= bitmap.Bytes;
                    if (!firstFrame.SequenceEqual(bitmap.Bytes)) failures.Add($"Nondeterministic seek {file} {time}");
                }
                var editor = new SimaiDocumentEditor(doc);
                var target = chart.Notes.Where(n => !n.Carrier && n.Kind is SimaiNoteKind.Tap or SimaiNoteKind.Touch)
                    .OrderByDescending(n => n.Stream != 0).ThenBy(n => n.Token.Length).FirstOrDefault();
                if (target != null)
                {
                    string token = AlphaNotation.ToggleHead(target.Token, 'm');
                    editor.Retoken(target, token, "Mine");
                    var saved = SimaiDocument.FromBytes(editor.Document.GetEncodedBytes(), majdataAlpha: true);
                    var changed = saved.FindNote(target.Id);
                    if (changed.Mine == target.Mine || changed.Stream != target.Stream || changed.TimeSeconds != target.TimeSeconds ||
                        !editor.Undo() || !editor.Document.GetEncodedBytes().SequenceEqual(bytes) ||
                        !editor.Redo() || editor.Document.Text != saved.Text)
                        failures.Add($"Undo/reopen mismatch {file}");
                }
                var cue = ChartEdit.InsertAlpha(doc, chart, default, "<ROTATE*(True,15,4:1)>");
                if (cue.Document.Difficulties.Single(d => d.Id == chart.Id).Events.Count != chart.Events.Count + 1)
                    failures.Add($"Event insertion {file}");
                Console.WriteLine($"{Path.GetFileName(root)} {chart.Id} notes={chart.Notes.Count} cues={chart.Events.Count} steps={count} " +
                    $"editStream={target?.Stream} images={art.AlphaImages.Count} fonts={art.AlphaFonts.Count} clips={plan.Clips.Length} missing={issues.Length} editErrors={failures.Count - before}");
            }
        }
        if (failures.Count > 0) throw new Exception(string.Join(Environment.NewLine, failures.Distinct().Take(8)));
    }

    private static void CheckAlpha()
    {
        const string chart = """
            &title=MaiForge
            &first=0
            &lv_5=12
            &inote_5=(120){4}
            ,,<TEXT*("ALPHA",2,origin=Center,size=44,color=00BBFF)><COLOR*00BBFF><SIZE*1.5>1,2,<ALPHA*0.5>3,<COLOR*NULL><SIZE*NULL><ALPHA*NULL>4,
            <ROTATE*(True,45,4:1)>5,6,<ROTATE*(False,4:1)>7,8,,E
            """;
        var scene = new Scene(SimaiDocument.Parse(chart, majdataAlpha: true).Difficulties.Single());
        using var art = new Artwork();
        art.LoadSkin(LocalMedia.StartupSkin());
        var display = new Display(Speed: 7.5, TouchSpeed: 7.5);
        using var sheet = new SKBitmap(920, 690);
        using var output = new SKCanvas(sheet);
        using var bitmap = new SKBitmap(720, 720);
        using var canvas = new SKCanvas(bitmap);
        using var ink = new Ink(canvas);
        for (int i = 0; i < 12; i++)
        {
            double at = 14d / 60 + .5 * i;
            Playfield.Draw(ink, 720, 720, scene, at, display, art);
            if (i == 1 && !bitmap.Pixels.Any(c => c.Blue > 210 && c.Green > 125 && c.Red < 40))
                throw new Exception("Missing Alpha note color");
            var pixels = bitmap.Bytes;
            Playfield.Draw(ink, 720, 720, scene, 8, display, art);
            Playfield.DrawBase(ink, 720, 720, display, null, effect: scene.Alpha!.Frame(at));
            Playfield.DrawNotes(ink, 720, 720, scene, at, display, art);
            if (!pixels.SequenceEqual(bitmap.Bytes)) throw new Exception("Preview and export disagree after seek");
            output.DrawBitmap(bitmap, SKRect.Create(i % 4 * 230, i / 4 * 230, 230, 230));
        }
        Directory.CreateDirectory("artifacts/ui-check");
        using var png = sheet.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes("artifacts/ui-check/alpha.png", png.ToArray());
        CheckAlphaInputs();
        CheckAlphaPairs();
        CheckScreenFilters(art);
        CheckAlphaPackage().GetAwaiter().GetResult();
        Task.Run(CheckAlphaMedia).GetAwaiter().GetResult();
        Console.WriteLine("Alpha preview and export agree at 12 sample times. Nested ZIP and folder overwrite OK.");
    }

    private static Scene AlphaScene(string body) => new(SimaiDocument.Parse(
        "&inote_5=(120){4}" + body + ",E", majdataAlpha: true).Difficulties.Single());

    private static void CheckAlphaPairs()
    {
        foreach (var path in new[] { "1Q8K5", "1B2CK5", "A1-B4", "5-7" })
        {
            var preview = FieldGeometry.AlphaPreview(path);
            var drawn = AlphaScene(path + "[4:1]").Notes.Single().Routes.Single().Points;
            if (preview.Length < 2 || !preview.SequenceEqual(drawn)) throw new Exception("Path preview mismatch " + path);
        }
        var shared = AlphaScene("1-5[8:1]*-3[8:1]").Notes.Single();
        var pair = AlphaScene("1-5[8:1]/1-3[8:1]").Notes;
        if (shared.Each || !shared.SlideEach || !shared.DoubleStar || pair.Any(v => !v.Each || !v.SlideEach || !v.DoubleStar))
            throw new Exception("Shared heads and stacked slides require different head counts");
        foreach (var text in new[] { "1m/2", "1-5m[4:1]/2", "1?-5[4:1]/2" })
            if (AlphaScene(text).Notes.Any(n => n.Each)) throw new Exception("Invalid each " + text);
        var other = AlphaScene("@*{8}2,*@<COLOR*each=FF0000>1");
        var main = other.Notes.Single(v => v.Note.Stream == 0);
        if (other.Notes.Any(n => !n.Each) || other.Alpha!.Style(main.Note, "tap", false, 0, -1).Rgb != null)
            throw new Exception("Each drawing is global, each modifiers are local");
        var local = AlphaScene("<COLOR*each=FF0000>1/2");
        if (local.Alpha!.Style(local.Notes[0].Note, "tap", false, 0, -1).Rgb != 0xff0000)
            throw new Exception("Missing each modifier");
    }

    private static void CheckAlphaInputs()
    {
        static void Check(string body, MuriKind kind, int expected)
        {
            var scene = AlphaScene(body);
            foreach (var (scan, simulate) in new[] { (true, false), (false, true), (true, true) })
            {
                var hits = MuriAnalysis.Run(scene, scan, simulate).Issues.Where(i => i.Kind == kind).ToArray();
                if (hits.Length != expected || hits.Any(i => i.Candidate == null && i.Actual == null))
                    throw new Exception($"{body} scan={scan} simulate={simulate} {kind} got {hits.Length}, expected {expected}");
            }
        }
        Check("XA1[4:1]/1", MuriKind.噪域, 1);
        Check("XA1[4:1],1", MuriKind.噪域, 0);
        Check("1h[4:2],XA1[4:1]", MuriKind.噪域, 1);
        Check("XA1[4:1]/1m/1", MuriKind.Mine, 0);
        Check("1m/1", MuriKind.Mine, 1);
        Check("1mh[4:2],1", MuriKind.Mine, 1);
        Check("Cmh[4:2],C", MuriKind.Mine, 1);
        Check("1mh[4:1],1", MuriKind.Mine, 0);
        Check("1m-5[4:2],1", MuriKind.Mine, 0);
    }

    private static void CheckScreenFilters(Artwork art)
    {
        using var target = new SKBitmap(512, 288);
        using var canvas = new SKCanvas(target);
        using var ink = new Ink(canvas);
        foreach (var code in new[] { "<INVERT*(True,1)>", "<SHAKE*(True,1,20,45)><GLITCH*(True,0.8)><TVNOISE*(True,1)>",
            "<VIGNETTE*(True,0.2)><HUE*(True,5)><TINT*(True,FF00AA,0.4)>",
            "<NEON*(True,1)><GAUSSIAN*(True,2)><TRAIL*(True,0.4)><SHATTER*(True,0.5)>",
            "<BLOOM*(True,0.4)><KALEIDOSCOPE*(True,45)><RADIALBLUR*(True,0.6)><RIPPLE*(True,0.3)>",
            "<FLASH*(True,0.3)><SATURATION*(True,0.5)><BRIGHTNESS*(True,0.2)><CONTRAST*(True,0.5)><RAINBOW*(True,0.8)>",
            "<PIXELATE*(True,0.3)><LENSDISTORT*(True,-0.1)><SPLIT*(True,0.8)><POSTERIZE*(True,0.5)>" })
        {
            var scene = new Scene(SimaiDocument.Parse("&inote_5=(120){4}" + code + "1,2,3,4,E", majdataAlpha: true).Difficulties.Single());
            if (scene.Alpha!.Unrendered.Length != 0 || ScreenFilters.At(scene.Alpha, .4) == null) throw new Exception(code);
            Playfield.Draw(ink, 512, 288, scene, .4, new Display(), art);
            var pixels = target.Bytes;
            if (code.StartsWith("<INVERT") && target.GetPixel(0, 0).Red < 225) throw new Exception("Expected inversion");
            Playfield.Draw(ink, 512, 288, scene, 1.8, new Display(), art);
            Playfield.Compose(ink, 512, 288, scene, .4, new Display(), art, null);
            if (!pixels.SequenceEqual(target.Bytes)) throw new Exception("Seek mismatch: " + code);
        }
    }

    private static async Task CheckAlphaMedia()
    {
        var temp = Directory.CreateTempSubdirectory("MaiForge-AlphaMedia-");
        try
        {
            string FileAt(string name) => Path.Combine(temp.FullName, name);
            var doc = SimaiDocument.Parse("&inote_5=(120){4}1,<AUDIO*(True,fx.wav)><PVOVERLAY*(True,red.png)>2," +
                "<AUDIO*(False)><PVOVERLAY*(False)>3,E", majdataAlpha: true);
            var timeline = FileAt(AlphaAssets.Timeline);
            File.WriteAllText(timeline, """{"Clips":[{"Track":1,"SourcePath":"track.wav","Duration":1.5}]}""");
            var audioPlan = AlphaMediaPlan.Read(doc.Difficulties.Single(), temp.FullName);
            var track = new AudioTrack(FileAt("track.wav"), new byte[AudioTrack.Rate * 6], []);
            MemoryMarshal.Cast<byte, short>(track.Pcm.AsSpan()).Fill(1000);
            var sounds = new Dictionary<string, AudioTrack> { ["track.wav"] = track, ["fx.wav"] = track };
            var mix = AlphaMediaPlayback.MixTrack(track, audioPlan, sounds, default)!;
            short Sample(int frame) => BitConverter.ToInt16(mix.Pcm, frame * 4);
            if (Sample(0) != 1000 || Sample(23999) != 1000 || Sample(24000) != 2000 ||
                Sample(47999) != 2000 || Sample(48000) != 1000) throw new Exception("Alpha audio boundaries");
            var single = AlphaMediaPlan.Read(SimaiDocument.Parse("&inote_5=(120)1,E", majdataAlpha:true).Difficulties.Single(), temp.FullName);
            if (!ReferenceEquals(track, AlphaMediaPlayback.MixTrack(track, single, sounds, default))) throw new Exception("Doubled main track");
            File.WriteAllText(timeline, """{"Clips":[{"Track":1,"SourcePath":"track.wav","Duration":1.485}]}""");
            var trimmed = AlphaMediaPlan.Read(SimaiDocument.Parse("&inote_5=(120)1,E", majdataAlpha:true).Difficulties.Single(), temp.FullName);
            if (AlphaMediaPlayback.MixTrack(track, trimmed, sounds, default)?.Pcm.Length != 71280 * 4)
                throw new Exception("Ignored 15 ms trim");
            if (ExportRange.Whole(1, track, 3.5).End != 3.5) throw new Exception("Media end padded twice");
            using var red = new SKBitmap(32, 18);
            red.Erase(SKColors.Red);
            using var png = red.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(FileAt("red.png"), png.ToArray());
            var file = new FileInfo(Environment.GetEnvironmentVariable("MAIFORGE_FFMPEG") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaiForge", "tools", "ffmpeg.exe"));
            if (!file.Exists) { Console.WriteLine("No local FFmpeg, skipping movie test"); return; }
            var tool = new Ffmpeg(file.FullName, ToolSource.Managed, "test", MediaFeature.All, file.Length, file.LastWriteTimeUtc);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            using var proc = tool.Start(["-nostdin","-v","error","-f","lavfi","-i","color=blue:s=320x180:r=30:d=1.5",
                "-f","lavfi","-i","anullsrc=r=48000:cl=stereo:d=0.6","-map","0:v","-c:v","libx264",FileAt("blue.mp4"),"-map","1:a",FileAt("fx.wav")]);
            using var kill = stop.Token.Register(() => Ffmpeg.Stop(proc));
            var errors = await proc.StandardError.ReadToEndAsync(stop.Token);
            await proc.WaitForExitAsync(stop.Token);
            if (proc.ExitCode != 0) throw new Exception(errors);
            File.WriteAllText(timeline, """{"Clips":[{"Track":0,"SourcePath":"blue.mp4","Duration":1.5}]}""");
            if (MainWindow.SongAudioCandidates(temp.FullName, doc).Any()) throw new Exception("AUDIO picked as main track");
            var plan = AlphaMediaPlan.Read(doc.Difficulties.Single(), temp.FullName);
            using var playback = await AlphaMediaPlayback.Load(plan, temp.FullName, track, tool, stop.Token);
            foreach (double time in new[] { .2, .75, 1.25, .7, .15 })
            {
                using var image = playback!.Composite(null, 320, 180, time, false)!;
                var pixel = image.GetPixel(2, 2);
                if (time is >= .5 and < 1 ? pixel.Red < 220 : pixel.Blue < 220)
                    throw new Exception($"Alpha composite {time}={pixel}");
            }
            using var art = new Artwork();
            art.LoadSkin(LocalMedia.StartupSkin());
            using var snapshot = new ExportSnapshot(doc, "5", new Display(Brightness:100), art, track, null, null, null,
                tool, null, null, 0, AlphaDirectory:temp.FullName);
            var job = new ExportJob(snapshot, new(ExportKind.Mp4AndWav, 320, 180, 30, Range:new(.25, 1.25),
                Lead:new(.1, true), CountBeats:true, Incremental:false), FileAt("out.mp4"));
            await ExportWriter.Write(job, new Progress<ExportProgress>(), stop.Token);
            var length = await BackgroundReader.DurationMs(job.Target, tool, stop.Token);
            if (Math.Abs(length - 1100) > 55 || !File.Exists(FileAt("out.wav"))) throw new Exception($"Wrong export length {length}");
            using var decoder = new BackgroundReader(320,180,30,tool);
            using var frame = new SKBitmap(320,180,SKColorType.Bgra8888,SKAlphaType.Premul);
            foreach (double t in new[] { .2, .6, .95 })
            {
                if (!decoder.Read(new VideoSample(new(job.Target, length, 0, 0, length), t), frame, stop.Token)) throw new Exception("Missing frame");
                var pixel = frame.GetPixel(7,7);
                if (t == .6 ? pixel.Red < pixel.Blue + 20 : pixel.Blue < pixel.Red + 20) throw new Exception($"Wrong frame {t}={pixel}");
            }
            var card = MainWindow.MakeCard(CoverLayout.Default, doc, doc.Difficulties.Single());
            var opening = new IntroSettings(WipeStyle.Magical, IntroSound.None, null);
            var full = new ExportJob(snapshot, new(ExportKind.Mp4AndWav, 320, 180, 30,
                Card:card, Intro:IntroSequence.Classic, Opening:opening, Lead:LeadIn.Whole, CountBeats:true), FileAt("theme.mp4"));
            await ExportWriter.Write(full, new Progress<ExportProgress>(), stop.Token);
            double start = IntroSequence.Classic + LeadIn.Whole.Duration;
            var duration = await BackgroundReader.DurationMs(full.Target, tool, stop.Token);
            if (Math.Abs(duration - (start + 2) * 1000) > 55) throw new Exception($"Opening offset {duration}");
            using var wave = new NAudio.Wave.WaveFileReader(FileAt("theme.wav"));
            var data = new byte[wave.Length];
            wave.ReadExactly(data);
            int before = (int)(IntroSequence.Classic * AudioTrack.Rate) * 4, main = (int)(start * AudioTrack.Rate) * 4;
            if (data.Length != main + 2 * AudioTrack.Rate * 4 || data.AsSpan(0, before).ContainsAnyExcept((byte)0) ||
                !data.AsSpan(before, main - before).ContainsAnyExcept((byte)0) || BitConverter.ToInt16(data, main) != 1000)
                throw new Exception("Wrong count-in or soundtrack offset");
            using var film = new BackgroundReader(320,180,30,tool);
            foreach (double t in new[] { IntroSequence.Classic - IntroSequence.ForgeDuration + 1, start + .2, start + .7, start + 1.25 })
            {
                if (!film.Read(new VideoSample(new(full.Target, duration, 0, 0, duration), t), frame, stop.Token))
                    throw new Exception("Missing themed frame");
                var pixel = frame.GetPixel(7,7);
                if (t < start ? frame.GetPixel(160,90).Green < 140 :
                    t - start is > .5 and < 1 ? pixel.Red < pixel.Blue + 20 : pixel.Blue < pixel.Red + 20)
                    throw new Exception($"Wrong themed frame {t}={pixel}");
            }
            Console.WriteLine("Alpha track, overlay, seek, movie + wave, frozen lead, MAGiCAL intro and count-in OK");
        }
        finally { temp.Delete(true); }
    }

    private static async Task CheckAlphaPackage()
    {
        var temp = Directory.CreateTempSubdirectory("MaiForge-AlphaExport-");
        try
        {
            var root = temp.FullName;
            var doc = SimaiDocument.Parse("&inote_1=(120){4}1~[art/a.png],2~[alt/a.png],E", majdataAlpha: true);
            foreach (var folder in new[] { "art", "alt" })
            {
                Directory.CreateDirectory(Path.Combine(root, folder));
                await File.WriteAllTextAsync(Path.Combine(root, folder, "a.png"), folder).ConfigureAwait(false);
            }
            var extras = AlphaAssets.Collect(doc, root).ToDictionary(f => f.Key, f => ExportFile.Capture(f.Value)!);
            using var snapshot = new ExportSnapshot(doc, "1", new(), null, null, null, null, null, null, null, null, 0, extras);
            var output = Path.Combine(root, "folder");
            Directory.CreateDirectory(Path.Combine(output, "art"));
            File.WriteAllText(Path.Combine(output, "art", "a.png"), "old");
            try
            {
                ChartPackage.AdxMetadata(doc);
                throw new Exception("ADX must not silently discard AlphaSimai data");
            }
            catch (SimaiParseException) { }
            foreach (var kind in new[] { ExportKind.Folder, ExportKind.Zip })
            {
                var target = kind == ExportKind.Folder ? output : Path.Combine(root, "song.zip");
                var job = new ExportJob(snapshot, new(kind), target);
                job.Replacements = job.Outputs.Where(File.Exists).Select(f => ExportFile.Capture(f)!).ToArray();
                await ExportWriter.Write(job, new Progress<ExportProgress>(), default).ConfigureAwait(false);
                if (kind == ExportKind.Zip)
                {
                    target = Path.Combine(root, "unpacked");
                    await ChartPackage.ExtractAsync(job.Target, target).ConfigureAwait(false);
                }
                foreach (string folder in new[] { "art", "alt" })
                    if (File.ReadAllText(Path.Combine(target, folder, "a.png")) != folder)
                        throw new Exception("Lost nested asset");
                if (File.ReadAllText(Path.Combine(target, "maidata.txt")) != doc.Text)
                    throw new Exception("Alpha source changed in package");
            }
        }
        finally { temp.Delete(true); }
    }
}
