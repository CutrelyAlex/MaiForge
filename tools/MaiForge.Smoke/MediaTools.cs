// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using MaiForge.Core;
using MaiForge.Simai;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Reflection;
using NAudio.Wave;
using SkiaSharp;

internal partial class Program
{
    private static async Task CheckMediaTools(MainWindow w, Action<string, double> snapshot, double scale,
        Action<string> pick, Action<Avalonia.Point, Avalonia.Point> drag)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(w, args);
        var tools = (MediaComponents)typeof(MainWindow).GetField("_components", flags)!.GetValue(w)!;
        await tools.Scan();
        var tool = tools.Tool;
        var root = Directory.CreateTempSubdirectory("MaiForge-MediaTest-");
        string At(string name) => Path.Combine(root.FullName, name);
        static void Check(bool ok, string why) { if (!ok) throw new Exception(why); }
        try
        {
            using (var wave = new WaveFileWriter(At("source.wav"), new WaveFormat(48000, 16, 1)))
            {
                var samples = new short[8 * 48000];
                for (int second = 1; second < 8; second++)
                {
                    var random = new Random(712 + second);
                    for (int i = 0; i < 48000; i++) samples[second * 48000 + i] = (short)random.Next(-12000, 12000);
                }
                var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
                wave.Write(bytes, 0, bytes.Length);
            }
            await MediaProcessing.Run(tool, ["-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=9", "-i", At("source.wav"),
                "-af", "adelay=460:all=1", "-c:a", "aac", "-c:v", "libx264", At("source.mp4")], default);
            var match = await MediaProcessing.Align(At("source.wav"), At("source.mp4"), tool, default);
            Console.WriteLine("Alignment " + match);
            Check(Math.Abs(match.OffsetMs + 460) < 15, "alignment");
            var waveJob = new MediaEdit(ExportFile.Capture(At("source.wav"))!, false, .5, 2, .25, -1, .1, .1, 44100, -16);
            await ExportAndWait(w, At("edit.wav"), new(ExportKind.Media, Edit: waveJob));
            using (var reader = new WaveFileReader(At("edit.wav")))
            {
                Check(reader.WaveFormat.SampleRate == 44100 && Math.Abs(reader.TotalTime.TotalSeconds - 1.75) < .001, "wave");
                var data = new byte[22000];
                reader.ReadExactly(data);
                Check(data.All(b => b == 0), "leading silence");
            }
            var movie = new MediaEdit(ExportFile.Capture(At("source.mp4"))!, true, .5, 2, .25, LimitMB:.15);
            await ExportAndWait(w, At("small.mp4"), new(ExportKind.Media, Edit: movie, Encoder: ExportEncoder.Automatic));
            Check(new FileInfo(At("small.mp4")).Length <= 150000 && QueueOf(w).Jobs[^1].Codec == "libx264",
                "a file size limit always uses two-pass software encoding");
            using var decoder = new BackgroundReader(320, 180, 30, tool);
            using var bitmap = new SKBitmap(320, 180, SKColorType.Bgra8888, SKAlphaType.Opaque);
            decoder.Read(new(new(At("small.mp4"), 1750, 0, 0, 1750), .05), bitmap, default);
            Check(bitmap.GetPixel(100,100).Red < 10, "black lead");
            try { await MediaProcessing.Align(At("source.wav"), At("small.mp4"), tool, default); throw new Exception("silent video accepted"); }
            catch (IOException) { }
            void Set(string name, object value) => typeof(MainWindow).GetField(name, flags)!.SetValue(w, value);
            T Get<T>(string name) => (T)typeof(MainWindow).GetField(name, flags)!.GetValue(w)!;
            var original = await AudioTrack.Load(At("source.wav"), tool);
            Set("_track", original);
            await (Task)Call("SetVideo", At("source.mp4"))!;
            w.FindControl<Button>("PrepareMode")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(120);
            var pane = w.FindControl<Border>("ExportPane")!;
            void SelectTool(string id) => w.FindControl<Border>("MediaRail")!.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Tag as string == "media-" + id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Click(string name) => pane.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == name)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            async Task Apply()
            {
                Click("应用到工程");
                for (int i = 0; i < 300 && Get<bool>("_applyingMedia"); i++) await Task.Delay(50);
                await Task.Delay(85);
            }
            Avalonia.Point AtSource(double t) => new((double)Call("SourceX", t)!, 76);
            drag(AtSource(0), AtSource(1));
            drag(AtSource(8), AtSource(5));
            drag(AtSource(3), AtSource(4));
            var cut = Get<TrimPreview>("_trim");
            Check(Math.Abs(cut.Range.Start - 2) < .01 && Math.Abs(cut.Range.End - 6) < .01, "move trim");
            var edits = pane.GetVisualDescendants().OfType<TextBox>().Where(t => !t.IsReadOnly).ToArray();
            edits[2].Text = "1";
            edits[3].Text = "1";
            edits[4].Text = ".5";
            cut = Get<TrimPreview>("_trim");
            Check(Math.Abs(Get<double>("_outputPosition") - cut.Range.Start + 1) < .001 &&
                cut.Level(cut.Range.Start - .1) == 0 && Math.Abs(cut.Level(cut.Range.Start + .5) - .5) < .001 &&
                Math.Abs(cut.Level(cut.Range.End - .25) - .5) < .001, "silence and fade preview");
            edits[5].Text = "-250";
            SelectTool("video");
            await Task.Delay(80);
            SelectTool("audio");
            await Task.Delay(80);
            edits = pane.GetVisualDescendants().OfType<TextBox>().Where(t => !t.IsReadOnly).ToArray();
            Check(edits[2].Text == "1" && edits[4].Text == ".5" && edits[5].Text == "-250" &&
                edits[5].Classes.Contains("invalidValue") && pane.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                    t.IsEffectivelyVisible && t.Text?.Contains("-96 – 24 dB") == true), "per-tool fields and inline gain validation");
            edits[5].Text = "0";
            Check(!edits[5].Classes.Contains("invalidValue") && Get<TrimPreview>("_trim").Range == cut.Range, "restore valid range");
            snapshot("media-tools", scale);
            edits[2].Text = edits[3].Text = edits[4].Text = "0";
            Click("重置裁切");
            Call("SeekOutput", 1d);
            Click("以播放头为起点");
            await Apply();
            var changed = Get<AudioTrack>("_track");
            Check(changed.Path != original.Path && Math.Abs(changed.Duration - 7) < .01 && File.Exists(original.Path),
                "apply new audio " + w.FindControl<TextBlock>("Status")!.Text);
            Click("恢复上一版原曲");
            Check(Get<AudioTrack>("_track") == original, "restore audio");
            await Task.Delay(80);
            SelectTool("video");
            await Task.Delay(110);
            snapshot("media-video", scale);
            Call("SeekOutput", 4d);
            Click("以播放头为终点");
            edits = pane.GetVisualDescendants().OfType<TextBox>().Where(t => !t.IsReadOnly).ToArray();
            edits[0].Text = "1";
            edits[2].Text = "0.2";
            var jobsBefore = Get<ExportQueue>("_exports").Jobs.Count;
            await Apply();
            var video = (string?)typeof(MainWindow).GetProperty("VideoPath", flags)!.GetValue(w);
            Check(video == At("source.mp4") && File.Exists(video) && Get<ExportQueue>("_exports").Jobs.Count == jobsBefore,
                "editing video does not enqueue a transcode");
            var editor = Get<SimaiDocumentEditor>("_editor");
            var edited = editor.Video.Clips.Single();
            Check(edited is { Origin: null, InMs: 1000, BlackLeadMs: 200, DurationMs: 3200 } &&
                editor.Video.Sample(.19).Black && editor.Video.Sample(.2).SourceTime == 1, "trim refers to source time");
            await Apply();
            Check(editor.Video.Clips.Single() == edited, "reapplying does not compound the edit");
            var muted = new VideoClip(At("small.mp4"), 1750, 0, 0, 1750) { Origin = new VideoOrigin(800, At("source.mp4")) };
            var repeated = new MediaEdit(ExportFile.Capture(muted.Source)!, true, .2, Prepend: .5);
            Check(repeated.OriginalFor(muted) == new VideoOrigin(500, At("source.mp4")), "compose trims");
            async Task<VideoClip> Reopen(string folder)
            {
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, "maidata.txt"), "&inote_5=(150){4}1,E");
                var session = await MaiForgeProjectSession.OpenAsync(folder);
                await (Task)Call("StageVideos", session, null, null, new Dictionary<string,string>())!;
                await session.SaveAsync();
                var saved = (await MaiForgeProjectSession.OpenAsync(folder)).ProjectFile;
                var track = (VideoTrack)typeof(MainWindow).GetMethod("ReadVideoTrack", BindingFlags.NonPublic | BindingFlags.Static)!
                    .Invoke(null, [folder, saved])!;
                return track.Clips.Single();
            }
            Check(await Reopen(root.FullName) == edited, "reload nondestructive video");
            var copied = await Reopen(At("copy"));
            Check(copied == edited with { Source = copied.Source } &&
                Directory.GetFiles(At("copy"), "*.mp4").Length == 1, "save as keeps one original");

            SelectTool("sync");
            await Task.Delay(100);
            Button ActionButton(string name) => pane.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == name);
            TextBox Correction() => pane.GetVisualDescendants().OfType<TextBox>().Single(b => b.Tag as string == "alignment-offset");
            async Task UseReference(string path)
            {
                pick(path);
                pane.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "alignment-path")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 80 && Get<bool>("_busy"); i++) await Task.Delay(25);
                await Task.Delay(50);
            }
            async Task Analyze()
            {
                Click("分析对齐");
                for (int i = 0; i < 120 && Get<bool>("_busy"); i++) await Task.Delay(25);
                await Task.Delay(50);
                Check(ActionButton("应用对齐").IsVisible, "reference audio match");
            }
            Check(Correction().Text == "0", "no additional offset for original file");
            await Analyze();
            snapshot("media-sync", scale);
            await UseReference(At("source.wav"));
            Check(!ActionButton("应用对齐").IsVisible, "switching track invalidates the pending match");
            await Analyze();
            Correction().Text = "bad";
            Check(!ActionButton("应用对齐").IsVisible && !ActionButton("分析对齐").IsEnabled, "bad compensation invalidates match");
            Click("使用片段音轨");
            await Task.Delay(80);
            Check(Correction().Text == "0", "restore original compensation");
            await UseReference(At("source.mp4"));
            await Analyze();
            Click("应用对齐");
            var aligned = editor.Video.Clips.Single();
            Check(Math.Abs(aligned.StartMs - 340) < 15 && aligned.Source == edited.Source && aligned.InMs == 1000,
                "compensate for trim and lead exactly once");
            Call("History", false);
            Check(editor.Video.Clips.Single() == edited, "undo alignment separately");
            Call("CloseExport");
            Call("History", false);
            Check(editor.Video.Clips.Single() is { BlackLeadMs: 0, InMs: 0, DurationMs: 9000 }, "undo video");
            var firstClip = editor.Video.Clips.Single() with { DurationMs = 250 };
            var secondClip = muted with { StartMs = 1200, InMs = 100, DurationMs = 1500, Origin = new VideoOrigin(800, null) };
            var reopened = new SimaiDocumentEditor(editor.Document);
            reopened.BindVideo(new([firstClip, secondClip]));
            Call("ResetSong", reopened, null, "sync", original, null);
            Call("OpenMediaTools");
            await Task.Delay(100);
            pane.GetVisualDescendants().OfType<ComboBox>().Single().SelectedIndex = 1;
            await Task.Delay(100);
            Check(!ActionButton("分析对齐").IsEnabled && Correction().Text == "800", "relink missing reference");
            await UseReference(At("source.mp4"));
            await Analyze();
            Click("应用对齐");
            Check(reopened.Video.Clips[0] == firstClip && Math.Abs(reopened.Video.Clips[1].StartMs - 440) < 15 &&
                reopened.Video.Clips[1].Source == secondClip.Source, "apply to chosen clip only, preserve in point");
            Call("ResetSong", new SimaiDocumentEditor(editor.Document), null, "sync", null, null);
            Call("OpenMediaTools");
            await Task.Delay(100);
            Check(!ActionButton("分析对齐").IsEnabled && ActionButton("导入音频").IsEnabled &&
                ActionButton("导入背景视频").IsEnabled, "empty project has actionable import controls");
            Call("CloseExport");
            Console.WriteLine("Media processing, original audio, alignment after trimming, relinking and undo OK");
        }
        finally
        {
            // Release the test clip even if a UI assertion fails before the last song reset.
            Call("ResetSong", new SimaiDocumentEditor(SimaiDocument.Parse("&inote_5=(120){4}1,E")), null, "sync", null, null);
            for (int attempt = 0; ; attempt++)
            {
                try { root.Delete(true); break; }
                catch (IOException) when (attempt < 8) { await Task.Delay(100); }
            }
        }
    }
}
