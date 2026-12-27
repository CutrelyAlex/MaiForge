// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using MaiForge.Desktop;
using MaiForge.Core;
using MaiForge.Simai;
using System.IO.Compression;
using System.Reflection;
using SkiaSharp;

internal partial class Program
{
    private static async Task CheckVideoLane(MainWindow w, Action<string, double> snapshot, double scale,
        Action<string> choose, Action<Point, Point> drag)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        T Get<T>(string name) => (T)typeof(MainWindow).GetField(name, flags)!.GetValue(w)!;
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(w, args);
        float Height(string name) => (float)typeof(MainWindow).GetProperty(name, flags)!.GetValue(w)!;
        double X(double seconds) => (float)Call("X", seconds)!;
        static void Check(bool ok, string why) { if (!ok) throw new Exception("PV: " + why); }
        var root = Directory.CreateTempSubdirectory("MaiForge-VideoTest-");
        string At(string name) => Path.Combine(root.FullName, name);
        var tools = Get<MediaComponents>("_components");
        await tools.Scan();
        async Task Fixture(string source, string output)
        {
            using var p = tools.Tool.Start(["-v","error","-f","lavfi","-i",source,"-fps_mode","vfr","-threads","2",At(output)]);
            var errors = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            Check(p.ExitCode == 0, await errors);
        }
        try
        {
            await Fixture("color=red:s=320x180:r=10:d=2,drawbox=c=blue:t=fill:enable='gte(t,0.5)',select='eq(n,0)+eq(n,5)+gte(n,10)'", "pv.mp4");
            await Fixture("color=lime:s=160x160:r=20:d=1.5", "other.mp4");
            await Fixture("color=yellow:s=320x180:r=1:d=1", "bg.png");
            File.WriteAllText(At("maidata.txt"), "&title=Video lane\n&video=old.mp4\n&inote_5=(120){4}1,2,3,4,5,6,7,8,E");
            await (Task)Call("OpenFile", At("maidata.txt"))!;
            w.FindControl<Grid>("Layout")!.IsEnabled = true;
            var editor = Get<SimaiDocumentEditor>("_editor");
            var art = Get<Artwork>("_art");
            async Task Preview(double seconds, Func<SKColor, bool> match)
            {
                Call("Seek", seconds, false);
                for (int i = 0; i < 60; ++i)
                {
                    var frame = art.Video?.Current ?? art.Background;
                    if (frame != null && match(frame.GetPixel(frame.Width / 2, frame.Height / 2))) return;
                    await Task.Delay(40);
                }
                throw new Exception("PV preview " + seconds + " " + art.Video?.Current?.GetPixel(100,100) + " " + w.FindControl<TextBlock>("Status")!.Text);
            }
            Check(editor.Video.CanCopy && Height("VideoHeight") > 30, "legacy track");
            await Preview(.35, c => c.Red > 200 && c.Green < 50);
            await Preview(.51, c => c.Blue > 200);
            await Preview(3, c => c.Blue > 200);
            double y = Height("AudioBottom") + 10;
            void Move(double a, double b) => drag(new(X(a), y), new(X(b), y));
            void Button(double x) => drag(new(x,y), new(x,y));
            Button(111); Move(.3, .8);
            Check(editor.Video.Clips[0].StartMs == 0, "lock");
            Button(111); Button(15);
            Check(Height("VideoHeight") == 20, "collapse");
            Button(15); Move(.3, .8);
            Check(editor.Video.Clips[0].StartMs == 500, "move");
            Move(.51, .76); Move(2.49, 1.74);
            Check(editor.Video.Clips[0] is { StartMs:750, InMs:250, DurationMs:1000 }, "trim " + editor.Video.Clips[0]);
            Call("Seek", 1.25, false); Call("SplitVideo");
            Check(editor.Video.Clips.Length == 2 && editor.Video.Clips[1].InMs == 750, "split");
            Call("Copy", false); Call("Paste"); Check(editor.Video.Clips.Length == 3, "copy");
            Call("DeleteNotes"); Call("History", false); Check(editor.Video.Clips.Length == 3, "undo delete");
            Call("History", true); Check(editor.Video.Clips.Length == 2, "redo delete");
            Call("Seek", 2.5, false);
            choose(At("other.mp4"));
            await (Task)Call("BackgroundVideo")!;
            w.FindControl<Grid>("Layout")!.IsEnabled = true;
            var last = editor.Video.Clips[^1];
            var fit = last with { Sizing = VideoSizing.Fit, Tail = VideoTail.Black };
            Call("CommitVideo", editor.Video.Replace(last, fit), fit, false);
            await Preview(2.6, c => c.Green > 200 && c.Red < 50);
            Check(art.Video!.Current!.GetPixel(5, 5).Green < 20, "fit bars");
            await Task.Delay(650);
            snapshot("pv-track", scale);
            Button(88); Check(!editor.Video.Visible && art.Video == null, "hide");
            Button(88);
            await Preview(.85, c => c.Red > 200 && c.Green < 50);
            await Preview(1.2, c => c.Blue > 200);
            await Preview(2.1, c => c.Blue > 200);
            await Preview(4, c => c.Red < 30 && c.Green < 30 && c.Blue < 30);
            await Preview(.3, c => c.Green > 200 && c.Red > 200);
            await (Task)Call("WriteProject", At("saved"))!;
            var project = await MaiForgeProjectSession.OpenAsync(At("saved"));
            Check(project.ProjectFile.VideoTrack!.Clips.Select(c => c.Source).Distinct().Count() == 2 &&
                !File.ReadAllText(At("saved/.maiforge/project.json")).Contains(root.Name), "save paths");
            var pack = await Submit(w, At("song.zip"), new(ExportKind.Zip));
            await (Task)Call("OpenFile", At("saved/maidata.txt"))!;
            await ExportAndWait(w, At("render.mp4"), new(ExportKind.Mp4, 320, 180, 30, Range: new(.85, 3)));
            Check(pack.State == ExportState.Completed, "package " + pack.Error);
            using (var zip = ZipFile.OpenRead(pack.Target))
            {
                Check(zip.Entries.Count(e => e.Name.EndsWith(".mp4")) == 1, "flatten");
                zip.GetEntry("pv.mp4")!.ExtractToFile(At("baked.mp4"));
                using var text = new StreamReader(zip.GetEntry("maidata.txt")!.Open());
                Check(text.ReadToEnd().Contains("&video=pv.mp4"), "video link");
            }
            SKColor Sample(string file, double time)
            {
                using var decoder = new BackgroundReader(320, 180, 30, tools.Tool);
                using var frame = new SKBitmap(320, 180, SKColorType.Bgra8888, SKAlphaType.Opaque);
                decoder.Read(new(new(At(file), 5000, 0, 0, 5000), time), frame, default);
                return frame.GetPixel(85, 5);
            }
            foreach (double t in new[] { .85, 1.15, 2.15, 2.75 })
            {
                var pv = Sample("baked.mp4", t);
                var mp4 = Sample("render.mp4", t - .85);
                Console.WriteLine($"{t:F3}  PV {pv}  MP4 {mp4}");
                Check(t < 1 ? pv.Red > 200 && mp4.Red > 60 : t < 2.5 ? pv.Blue > 200 && mp4.Blue > 60 :
                    pv.Green > 200 && mp4.Green > 60, "saved frame time");
            }
            Check(Sample("baked.mp4", .3).Red > 200 && Sample("baked.mp4", 4.1).Blue < 30, "gap and black");
            Console.WriteLine("Video gestures, VFR, project, package and cropped render OK");
        }
        finally
        {
            var video = Get<Artwork>("_art").Video;
            Get<Artwork>("_art").SetVideo(null);
            Call("ClearThumbnails");
            if (video != null) await video.Completion;
            if (!QueueOf(w).Busy) root.Delete(true);
        }
    }
}
