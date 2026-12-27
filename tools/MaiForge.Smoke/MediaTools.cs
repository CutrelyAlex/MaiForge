// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Reflection;
using NAudio.Wave;
using SkiaSharp;

internal partial class Program
{
    private static async Task CheckMediaTools(MainWindow w, Action<string, double> snapshot, double scale, Action<Avalonia.Point, Avalonia.Point> drag)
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
            await ExportAndWait(w, At("small.mp4"), new(ExportKind.Media, Edit: movie));
            Check(new FileInfo(At("small.mp4")).Length <= 150000, "budget");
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
            Click("处理视频");
            Click("处理原曲");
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
            var videoMode = pane.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
                .Single(b => b.Content as string == "处理视频");
            videoMode.IsChecked = true;
            Click("处理视频");
            await Task.Delay(110);
            snapshot("media-video", scale);
            Call("SeekOutput", 4d);
            Click("以播放头为终点");
            await Apply();
            var video = (string?)typeof(MainWindow).GetProperty("VideoPath", flags)!.GetValue(w);
            Check(video != null && video != At("source.mp4") && File.Exists(At("source.mp4")) &&
                Math.Abs(await BackgroundReader.DurationMs(video, tool) - 4000) < 80, "apply video");
            Call("CloseExport");
            Call("History", false);
            Check((string?)typeof(MainWindow).GetProperty("VideoPath", flags)!.GetValue(w) == At("source.mp4"), "undo video");
            Console.WriteLine("Media processing, measured loudness, silence, black, two-pass and missing audio OK");
        }
        finally { root.Delete(true); }
    }
}
