// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MaiForge.Desktop;
using MaiForge.Simai;
using NAudio.Wave;

internal partial class Program
{
    private static ExportQueue QueueOf(MainWindow w) =>
        (ExportQueue)typeof(MainWindow).GetField("_exports", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;

    private static Task<ExportJob> Submit(MainWindow w, string path, ExportOptions options) =>
        (Task<ExportJob>)typeof(MainWindow).GetMethod("SubmitExport", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(w, [path, options])!;

    private static async Task ExportAndWait(MainWindow w, string path, ExportOptions options)
    {
        var job = await Submit(w, path, options);
        await QueueOf(w).Idle;
        if (job.State != ExportState.Completed) throw new Exception(job.Error ?? job.State.ToString());
    }

    private static async Task CheckCancelledExport(MainWindow w, string path)
    {
        var queue = QueueOf(w);
        var job = await Submit(w, path, new(ExportKind.Mp4, 640, 360, 30, SoundMix.Default, new(0, 12), Encoder: ExportEncoder.Automatic));
        void Interrupt()
        {
            if (job.Progress.Step == ExportStep.Render && job.Progress.Percent >= 15 && job.Stop?.IsCancellationRequested == false)
                queue.Cancel(job);
        }
        queue.Changed += Interrupt;
        try { await queue.Idle.WaitAsync(TimeSpan.FromSeconds(15)); }
        finally { queue.Changed -= Interrupt; }
        if (job.State != ExportState.Cancelled || File.Exists(path) ||
            Directory.EnumerateDirectories(Path.GetDirectoryName(path)!, ".maiforge-*").Any() ||
            Directory.Exists(VideoCache.Root) && Directory.EnumerateFiles(VideoCache.Root, "pending-*").Any())
            throw new Exception("Partial output on cancellation " + job.Error);
        queue.Clear();
    }

    private static async Task CheckExports(MainWindow w, Action<string, double> snapshot, double scale, Action<string> choose, Action<Point, Point> drag)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        T Get<T>(string name) => (T)typeof(MainWindow).GetField(name, flags)!.GetValue(w)!;
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(w, args);
        T Find<T>(string name) where T : Control => w.FindControl<T>(name)!;
        static void Check(bool ok, string why) { if (!ok) throw new Exception("Export: " + why); }
        static void Click(Button b)
        {
            if (b is ToggleButton toggle) toggle.IsChecked = toggle.IsChecked != true;
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var pane = Find<Border>("ExportPane");
        Button PanelButton(string name) => pane.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Content as string == name);
        var queue = QueueOf(w);
        string root = Directory.CreateTempSubdirectory("MaiForge-ExportTest-").FullName;
        string FileAt(string name) => Path.Combine(root, name);
        var tools = Get<MediaComponents>("_components");
        await tools.Scan();
        Check(tools.Ready(MediaFeature.All | MediaFeature.Gif), "local FFmpeg missing");
        async Task<string> Tool(params string[] args)
        {
            using var p = tools.Tool.Start(args);
            var report = p.StandardError.ReadToEndAsync();
            await p.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            await p.WaitForExitAsync();
            if (p.ExitCode != 0) throw new IOException(await report);
            return await report;
        }
        try
        {
            const string text = "&title=Snapshot\n&lv_5=13+\n&inote_5=(120){4}1h[4:4]/Ch[4:4]/2-6[4:3],,,5,E";
            var doc = SimaiDocument.Parse(text);
            var chart = doc.Difficulties[0];
            var sample = new ExportRange(.75, 1.25);
            Check(ExportRange.Selection(chart.Notes, 3).End == 2.25 && sample.Frames(24) == 12, "selection tails");
            var sceneForSize = new Scene(chart);
            var both = new ExportOptions(ExportKind.Mp4AndWav, Intro: 1.5, Lead: new(2, false),
                VideoKbps: 8000, AudioKbps: 192, Incremental: false);
            var sized = ExportSize.Estimate(both, sample, sceneForSize, false, false);
            Check(sized is { Low: 4.096, High: 4.096, Wave: .768046, Limit: false },
                "four seconds of MP4 with AAC plus separate stereo PCM including intro and countdown");
            var capped = ExportSize.Estimate(both with { VideoKbps = null, TargetMegabytes = 5 },
                sample, sceneForSize, false, false);
            Check(capped is { Limit: true, High: 5, Wave: .768046 }, "size cap applies to MP4 alone");
            var silent = both with { Kind = ExportKind.Mp4, Intro = 0, Lead = default };
            Check(ExportSize.Estimate(silent, sample, sceneForSize, false, false).High == .5 &&
                ExportSize.Estimate(silent, sample, sceneForSize, true, false).High == .512, "AAC only with audio");
            var quality = silent with { VideoKbps = null };
            var cold = ExportSize.Estimate(quality, sample, sceneForSize, false, false);
            Check(cold.Low < cold.High && !cold.Limit, "cold quality is a range");
            Check(ExportSize.Estimate(quality, sample, sceneForSize, false, false, previousTotal: 300000)
                is { Low: .3, High: .3 }, "matching completed export");
            // Frame planning only. No driver, device or benchmark is needed.
            var clip = new MaiForge.Core.VideoClip("pv.mp4", 5000, 100, 200, 1500, MaiForge.Core.VideoTail.Hold) { BlackLeadMs = 100 };
            var single = new MaiForge.Core.VideoTrack([clip]);
            var automatic = new ExportOptions(ExportKind.Mp4, 320, 180, 30, Encoder: ExportEncoder.Automatic,
                Intro: .5, Lead: new LeadIn(.5, false), GpuComposition: true);
            var timeline = new ExportRange(-1, 2);
            Check(CudaComposition.Plan(single, automatic, timeline) is { First: 36, Limit: 78, SourceTime: .2 },
                "exclude intro, lead-in, black padding and held tail");
            Check(CudaComposition.Plan(single, automatic, new(-.25, 1.25)) is { First: 30, Limit: 45, SourceTime: .75 },
                "seek into the moving source after the countdown");
            Check(CudaComposition.Plan(single, automatic with { GpuComposition = false }, timeline) == null &&
                CudaComposition.Plan(single with { Hidden = true }, automatic, timeline) == null &&
                CudaComposition.Plan(single.Replace(clip, clip, clip with { StartMs = 1600 }), automatic, timeline) == null &&
                CudaComposition.Plan(single, automatic, new(1, 3)) == null, "CPU-only compositions");
            using var emptyArt = new Artwork();
            var wide = automatic with { Width = 1920, Height = 1080, Intro = 0, Lead = default };
            var moving = CudaComposition.Plan(single, wide, new(.25, 1.25))!;
            var compact = moving.ForTransfer(wide, new(), emptyArt, 30);
            Check(compact.Compact && compact.InputWidth(wide.Width) == 1152 &&
                compact.Filter(wide, 30).Contains("hstack=3") && !moving.Compact, "lossless foreground strips");
            Check(!moving.ForTransfer(wide with { Overlay = true }, new(), emptyArt, 30).Compact &&
                !moving.ForTransfer(wide, new(Brightness: 50), emptyArt, 30).Compact &&
                !moving.ForTransfer(wide, new(Zoom: 1.2f), emptyArt, 30).Compact &&
                !moving.ForTransfer(automatic, new(), emptyArt, 30).Compact &&
                !(moving with { First = 1 }).ForTransfer(wide, new(), emptyArt, 30).Compact &&
                !(moving with { Limit = 29 }).ForTransfer(wide, new(), emptyArt, 30).Compact &&
                !(moving with { Clip = clip with { FadeOutMs = 250 } }).ForTransfer(wide, new(), emptyArt, 30).Compact,
                "mixed and nonstandard runs stay full width");
            using (var board = new SkiaSharp.SKBitmap(1920, 1080, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
            using (var canvas = new SkiaSharp.SKCanvas(board))
            using (var ink = new Ink(canvas))
            {
                canvas.Clear(SkiaSharp.SKColors.Transparent);
                Playfield.DrawBase(ink, 1920, 1080, new(), null, videoReady: true);
                canvas.Flush();
                Check(CudaComposition.UniformSides(board.GetPixelSpan(), 1920), "default foreground margins");
                var bytes = board.GetPixelSpan().ToArray();
                foreach (int pos in new[] { 0, (1920 + CudaComposition.Margin - 1) * 4, bytes.Length - 1 })
                {
                    bytes[pos] ^= 1;
                    Check(!CudaComposition.UniformSides(bytes, 1920), "one changed edge channel requires full frames");
                    bytes[pos] ^= 1;
                }
            }
            string[] Keys(Scene scene, ExportOptions options) => VideoCache.Plan(scene, new(), emptyArt, null,
                options, new(0, 12), "libx264", false, tools.Tool, default).Select(p => p.Key).ToArray();
            var cacheOptions = new ExportOptions(ExportKind.Mp4, 320, 180, 30);
            var scene = new Scene(chart);
            var keys = Keys(scene, cacheOptions);
            Check(keys.Length == 3 && keys.SequenceEqual(Keys(scene, cacheOptions with { Mix = SoundMix.Default, AudioKbps = 128 })) &&
                !keys.Intersect(Keys(scene, cacheOptions with { Quality = 24 })).Any(), "cache separates audio and visuals");
            var moved = chart.Notes[^1] with { TimeSeconds = 7.95m };
            var changed = Keys(new Scene(chart with { Notes = [.. chart.Notes, moved] }), cacheOptions);
            Check(keys[0] == changed[0] && keys[1] != changed[1] && keys[2] != changed[2], "impact crosses cache boundary");
            Check(!VideoCache.Eligible(cacheOptions with { TargetMegabytes = 10 }) &&
                !VideoCache.Eligible(cacheOptions with { Incremental = false }) &&
                !VideoCache.Eligible(cacheOptions with { Kind = ExportKind.Gif }), "uncached export paths");
            Transport.WriteMix(FileAt("full.wav"), null, chart, 3, SoundMix.Default, default);
            using (var silence = new WaveFileWriter(FileAt("track.wav"), new WaveFormat(48000, 16, 2)))
                silence.Write(new byte[48000 * 4 * 3], 0, 48000 * 4 * 3);
            await Tool("-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24:duration=1.5",
                "-threads", "2", "-c:v", "libx264", FileAt("pv.mp4"));
            File.WriteAllText(FileAt("maidata.txt"), text);
            using (var zip = ZipFile.Open(FileAt("input.zip"), ZipArchiveMode.Create))
                foreach (var file in new[] { "track.wav", "pv.mp4", "maidata.txt" }) zip.CreateEntryFromFile(FileAt(file), file);
            await (Task)Call("ImportProject", FileAt("input.zip"))!;
            Find<Grid>("Layout").IsEnabled = true;
            var archiveRoot = Get<string>("_archiveRoot");
            void Assign(string name, object value) => typeof(MainWindow).GetField(name, flags)!.SetValue(w, value);
            void Idle(bool battery = false) => Call("CheckPreRender", Environment.TickCount64 + 16000, battery);
            var setting = Get<StudioSettings>("_settings");
            var previous = Get<Task>("_idleWork");
            Assign("_settings", setting with { IdlePreRender = false });
            Idle();
            Assign("_settings", setting);
            Idle(battery: true);
            Call("CheckPreRender", Environment.TickCount64, false);
            Check(previous == Get<Task>("_idleWork"), "disabled, battery and recent activity suppress idle work");
            Assign("_videoEncoder", ExportEncoder.Software);
            Assign("_videoFps", 1);
            Assign("_videoSize", 7);
            var expected = (ExportOptions)Call("MovieOptions")!;
            Check(expected.Lead.Duration == 2 && expected.Fps == 30, "editing keeps the movie countdown and rate");
            await VideoCache.Gate.WaitAsync();
            try
            {
                Idle();
                Check(Get<CancellationTokenSource>("_idleStop") != null, "idle scheduled");
                Call("DeferPreRender");
                await Get<Task>("_idleWork").WaitAsync(TimeSpan.FromSeconds(5));
                Check(Get<CancellationTokenSource>("_idleStop") == null && !queue.Busy, "input cancels idle work");
            }
            finally { VideoCache.Gate.Release(); }
            Idle();
            await Get<Task>("_idleWork").WaitAsync(TimeSpan.FromSeconds(15));
            var primed = Get<Task>("_idleWork");
            Call("DeferPreRender");
            Idle();
            Check(Get<Task>("_idleWork") == primed || Get<Task>("_idleWork").IsCompleted,
                "no duplicate work after idle completion");
            Check(queue.Jobs.Count == 0 && !Directory.EnumerateFiles(root, "*.mp4").Except([FileAt("pv.mp4")]).Any(),
                "background work never enqueues or publishes a movie");
            await ExportAndWait(w, FileAt("primed.mp4"), expected);
            Check(queue.Jobs[^1].Codec?.EndsWith("2/2") == true, "normal export uses the editor pre-render");
            var reference = queue.Jobs[^1];
            var measured = Get<long?>("_idleVideoBytes");
            Check(measured > 0 && reference.EstimateKey == Get<int?>("_idleCompleted"), "idle estimate matches submitted options");
            var predicted = ExportSize.Estimate(expected, reference.Options.Range!.Value, Get<Scene>("_scene"),
                true, true, measured);
            Check(predicted.Low == predicted.High && Math.Abs(predicted.High * 1e6 - reference.OutputBytes) < 150000,
                "primed estimate within AAC budget and container overhead");
            Console.WriteLine($"Pre-render estimate {predicted.High:0.###} MB, actual {reference.OutputBytes / 1e6:0.###} MB");
            var repeatSize = ((string Text, string Tip))Call("MovieSize", reference.Options.Range.Value)!;
            Check(repeatSize.Tip.Contains("上次导出"), "prefer the completed export over the idle cache");
            Assign("_videoSize", 0);
            var changedSize = ((string Text, string Tip))Call("MovieSize", reference.Options.Range.Value)!;
            Check(!changedSize.Tip.Contains("上次导出") && changedSize.Text.Contains('–'), "new dimensions invalidate measured sizes");
            queue.Clear();
            Assign("_videoEncoder", ExportEncoder.Automatic);
            Assign("_videoFps", 0);
            await ExportAndWait(w, FileAt("whole.mp4"), new(ExportKind.Mp4, 320, 180, 30, GpuComposition: true));
            Check(queue.Jobs[^1].Codec?.StartsWith("libx264") == true && queue.Jobs[^1].OutputBytes == new FileInfo(FileAt("whole.mp4")).Length,
                "actual codec and size");
            await ExportAndWait(w, FileAt("remix.mp4"), new(ExportKind.Mp4, 320, 180, 30, SoundMix.Default, GpuComposition: true));
            Check(queue.Jobs[^1].Codec?.EndsWith("1/1") == true, "reuse video when only changing the mix");
            var entire = await Tool("-nostdin", "-i", FileAt("whole.mp4"), "-f", "null", "-");
            Check(entire.Contains("Duration: 00:00:03.00") && entire.Contains("Audio: aac"), "full song video");
            await ExportAndWait(w, FileAt("tail.mp4"), new(ExportKind.Mp4, 320, 180, 30, Range: new(2.5, 2.7)));
            Check(new FileInfo(FileAt("tail.mp4")).Length > 1000, "clip starting past last PV frame");
            await ExportAndWait(w, FileAt("cover.png"), new(ExportKind.Png, FrameSeconds: .75));
            Check(File.ReadAllBytes(FileAt("cover.png")) is [0x89, 0x50, 0x4e, 0x47, ..], "PNG cover");
            await ExportAndWait(w, FileAt("target.mp4"), new(ExportKind.Mp4, 320, 180, 24,
                Range: new(0, .5), Encoder: ExportEncoder.Software, TargetMegabytes: .3));
            Check(new FileInfo(FileAt("target.mp4")).Length < 324000, "two pass target");

            var editor = Get<SimaiDocumentEditor>("_editor");
            Call("SelectNotes", Array.Empty<MaiForge.Core.SimaiNote>(), false);
            var repeat = Find<ToggleButton>("Repeat");
            repeat.IsChecked = true;
            var workspace = Find<Grid>("Workspace");
            var width = workspace.ColumnDefinitions[5].Width;
            Click(Find<Button>("Export"));
            await Task.Delay(90);
            Check(pane.IsVisible && !Find<Grid>("ModalLayer").IsVisible && !Get<bool>("_busy"), "nonmodal sidebar");
            snapshot("export-chart", scale);
            Click(ExportTool(w, "video"));
            await Task.Delay(90);
            Click(PanelButton("当前选区"));
            Check(!PanelButton("A/B 区间").IsEnabled && ((ExportRange)Call("ResolveRange")!).Start == 0, "empty selection defaults to full song");
            var rangeButton = Find<Border>("VideoHeader").GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "video-range");
            Check(rangeButton.Content as string == "全曲范围", "label full range fallback");
            Call("SelectNotes", editor.Document.Difficulties[0].Notes.Take(3).ToArray(), true);
            Call("Seek", .2, true); Call("SetLoop", true); Call("Seek", .6, true); Call("SetLoop", false);
            Get<Action>("_refreshExport")();
            Check(rangeButton.Content as string == "当前选区" && PanelButton("A/B 区间").IsEnabled &&
                ((ExportRange)Call("ResolveRange")!).End == 2.25, "UI selection");
            Click(PanelButton("A/B 区间"));
            Check(((ExportRange)Call("ResolveRange")!).Start == .2, "A/B import");
            Click(PanelButton("自定义"));
            var inputs = pane.GetVisualDescendants().OfType<TextBox>().Where(t => !t.IsReadOnly).ToArray();
            inputs.Single(t => t.PlaceholderText == "开始").Text = "00:00.750";
            inputs.Single(t => t.PlaceholderText == "结束").Text = "1.25";
            Check((ExportRange)Call("ResolveRange")! == sample, "manual seconds and timecode");
            Point Handle(double t) => new((double)Call("SourceX", t)!, 76);
            drag(Handle(.75), Handle(.85));
            Check(Math.Abs(((ExportRange)Call("ResolveRange")!).Start - .85) < .001, "drag start");
            drag(Handle(1.25), Handle(1.5));
            Check(Math.Abs(((ExportRange)Call("ResolveRange")!).End - 1.5) < .001, "drag end");
            Call("SetExportRange", sample.Start, sample.End);
            double cursor = Get<double>("_seconds");
            Check(!Find<Grid>("TimelinePane").IsVisible && Find<Control>("OutputTimeline").IsVisible, "output transport");
            await Task.Delay(100);
            Check(!Find<Grid>("Overlay").IsVisible, "clean frame hides overlays");
            snapshot("export-range", scale);
            string? Hint(double x, double y = 37) => (string?)Call("LeadHint", new Point(x, y));
            Check(Get<double>("_outputPosition") == sample.Start - 1.5 && Hint(110) == "定格 1.5 s" &&
                Hint(110, 75) == null && Hint(Find<Control>("OutputTimeline").Bounds.Width - 30) == null, "excerpt freeze");
            Click(PanelButton("片头"));
            w.UpdateLayout();
            var freeze = pane.GetVisualDescendants().OfType<CheckBox>().Single(b =>
                Avalonia.Automation.AutomationProperties.GetName(b)?.StartsWith("起点定格") == true);
            Click(freeze);
            Check(Get<double>("_outputPosition") == sample.Start && Hint(110) == null, "disable freeze");
            Click(Find<Button>("OutputPlay"));
            await Task.Delay(740);
            Check(!Get<Transport>("_transport").Running && repeat.IsChecked == true &&
                Get<double>("_loopA") == .2 && Get<double>("_loopB") == .6, "audition stops without touching loop");
            Check(Get<double>("_seconds") == cursor, "editor cursor preserved");
            Click(PanelButton("画面"));
            Click(PanelButton("整曲"));
            Click(PanelButton("片头"));
            Check(Get<double>("_outputPosition") == -2 && Hint(110) == "倒数 2 s", "full song countdown");
            var count = pane.GetVisualDescendants().OfType<CheckBox>().Single(b =>
                Avalonia.Automation.AutomationProperties.GetName(b) == "开场数拍");
            Check(count.IsEffectivelyEnabled && ClockCues.For(editor.Document, editor.Document.Difficulties[0]).Count == 4,
                "fallback clock with no clock_count");
            Click(count);
            var warning = pane.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ClockWarning");
            Check(Get<bool>("_countBeats") && !warning.IsVisible, "complete clock");
            void Countdown(double seconds)
            {
                typeof(MainWindow).GetField("_countdown", flags)!.SetValue(w, seconds);
                Get<Action>("_refreshExport")();
            }
            Countdown(.1);
            Check(count.IsEffectivelyEnabled && warning.IsVisible && warning.Text!.Contains("至少 2 秒"), "short clock warning");
            Click(count);
            Check(!warning.IsVisible, "disabled clock hides warning");
            Countdown(2);
            var fractional = new ClockCues(4, 137.4);
            Check(fractional.Fitting((long)Math.Round(fractional.MinimumSeconds * AudioTrack.Rate)) == 4, "rounded clock minimum");
            Click(PanelButton("经典片头"));
            Check(Math.Abs(Get<double>("_outputPosition") - (-2 - IntroSequence.Classic)) < .0001, "classic");
            Click(Find<Button>("OutputMain"));
            Check(Get<double>("_outputPosition") == 0, "skip intro and countdown");
            Click(PanelButton("PV 预告"));
            string zipPack = FileAt("wipe.zip");
            await CheckTransitionPack(zipPack);
            var modal = Find<Grid>("ModalLayer");
            Button InDialog(string name) => modal.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == name);
            var wipes = ExportWipes(pane);
            wipes.SelectedIndex = wipes.ItemCount - 1;
            await Task.Delay(60);
            snapshot("transition-install", scale);
            Click(InDialog("取消"));
            await Task.Delay(50);
            Check(!Get<bool>("_busy") && Get<WipeStyle>("_wipeStyle") == WipeStyle.MiaCode, "cancel keeps previous wipe");
            Check(wipes.SelectedItem as string == "MiaCode", "cancel restores the dropdown");
            wipes.SelectedIndex = wipes.ItemCount - 1;
            await Task.Delay(40);
            choose(zipPack);
            Click(InDialog("选择本地文件…"));
            for (int i = 0; i < 80 && Get<bool>("_busy"); ++i) await Task.Delay(25);
            Check(!modal.IsVisible && Get<WipeStyle>("_wipeStyle") == WipeStyle.External &&
                Get<TransitionPack>("_transitionPack").Name == "Test wipe" && File.Exists(TransitionPack.Target),
                "first-use install, select and persist");
            wipes.SelectedItem = "MiaCode";
            File.Delete(TransitionPack.Target);
            var pickAudio = pane.GetVisualDescendants().OfType<ToggleButton>().Single(b =>
                Avalonia.Automation.AutomationProperties.GetName(b) == "转场音乐 · 自定义");
            Click(pickAudio);
            await Task.Delay(50);
            Check(!Get<bool>("_busy") && pickAudio.IsChecked == false && Get<IntroSound>("_introSound") == IntroSound.Default,
                "cancel keeps previous intro audio");
            choose(FileAt("track.wav"));
            Click(pickAudio);
            for (int i = 0; i < 80 && Get<bool>("_busy"); ++i) await Task.Delay(25);
            Check(Get<IntroSound>("_introSound") == IntroSound.Custom && pickAudio.IsChecked == true &&
                Get<AudioTrack>("_customIntro").Duration == 3, "load intro audio from file picker");
            Click(PanelButton("默认"));
            var source = Get<double>("_introSource");
            Call("SeekOutput", -3d);
            Check(source == Get<double>("_introSource"), "trailer source locked");
            Call("SeekOutput", -2 - IntroSequence.Preview + .4);
            Click(PanelButton("取播放头"));
            Check(Math.Abs(Get<double>("_introSource") - source - .4) < .0001, "use visible PV frame as source");
            Click(PanelButton("无片头"));
            Click(PanelButton("画面"));
            Click(PanelButton("自定义"));
            Click(ExportTool(w, "audio"));
            await Task.Delay(80);
            var destination = pane.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "export-path");
            Check(ToolTip.GetTip(destination) is string hint && hint.Contains(
                Path.Combine(Environment.CurrentDirectory, "outputs", "Snapshot", "Snapshot.wav")) &&
                destination.ContextMenu?.Items.Count == 1, "default destination and copy command");
            Check((string)Call("Destination", ExportKind.Folder)! == Path.Combine(Environment.CurrentDirectory, "outputs", "Snapshot"),
                "folder export does not repeat project name");
            choose(FileAt("alone.wav"));
            Click(destination);
            await Task.Delay(60);
            Click(PanelButton("导出"));
            await Task.Delay(70);
            await queue.Idle;
            Check(File.Exists(FileAt("alone.wav")), "standalone WAV via sidebar");
            async Task Confirm(string action)
            {
                await Task.Delay(60);
                Click(Find<Grid>("ModalLayer").GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == action));
                await Task.Delay(70);
            }
            File.WriteAllText(FileAt("alone.wav"), "old");
            Click(PanelButton("导出"));
            await Confirm("取消");
            Check(File.ReadAllText(FileAt("alone.wav")) == "old", "cancel preserves original");
            Click(PanelButton("导出"));
            await Confirm("覆盖");
            await queue.Idle;
            Check(new FileInfo(FileAt("alone.wav")).Length > 100 &&
                Directory.GetFiles(root, "alone*.wav").Length == 1, "reuse destination without suffix");
            var directory = Directory.CreateDirectory(FileAt("replace")).FullName;
            File.WriteAllText(Path.Combine(directory, "maidata.txt"), "old");
            File.WriteAllText(Path.Combine(directory, "keep.txt"), "keep");
            var overwrite = Submit(w, directory, new(ExportKind.Folder));
            await Confirm("覆盖");
            var repeated = await overwrite;
            await queue.Idle;
            Check(repeated.State == ExportState.Completed && File.ReadAllText(Path.Combine(directory, "maidata.txt")) == text &&
                File.ReadAllText(Path.Combine(directory, "keep.txt")) == "keep", "replace package files only");
            File.WriteAllText(FileAt("pair.wav"), "old");
            File.WriteAllText(FileAt("pair.mp4"), "old");
            var pair = Submit(w, FileAt("pair.mp4"), new(ExportKind.Mp4AndWav, 320, 180, 24, Range: sample));
            await Confirm("覆盖");
            var pairJob = await pair;
            await queue.Idle;
            Check(pairJob.State == ExportState.Completed && pairJob.Outputs.All(p => new FileInfo(p).Length > 100), "replace MP4 and WAV together");
            Check(new FileInfo(FileAt("pair.wav")).Length == ExportSize.WaveBytes(sample) &&
                pairJob.OutputBytes == pairJob.Outputs.Sum(p => new FileInfo(p).Length), "WAV header and pair totals");
            Click(ExportTool(w, "video"));
            await Task.Delay(60);
            snapshot("export-sidebar", scale);
            var previousPage = pane.Child;
            Click(Find<Button>("Export"));
            Check(pane.IsVisible && pane.Child == previousPage && Find<ToggleButton>("Export").IsChecked == true,
                "repeat navigation preserves export sidebar");
            Click(Find<Button>("EditMode"));
            Check(width == workspace.ColumnDefinitions[5].Width && editor.Selected.Count == 3, "restore layout and selection");
            Check(!pane.IsVisible && Find<Border>("InspectorPane").IsVisible, "restore inspector");
            Click(Find<Button>("ViewMode"));
            Check(Find<Control>("OutputTimeline").IsVisible && !Find<Grid>("Overlay").IsVisible &&
                Get<double>("_outputPosition") == sample.Start, "preview uses video range");
            Click(Find<Button>("EditMode"));
            Check(Find<Grid>("Overlay").IsVisible && Get<double>("_seconds") == cursor, "exit preview");
            await CheckCancelledExport(w, FileAt("cancel.mp4"));
            var mix = SoundMix.Default;
            var main = await Submit(w, FileAt("dual.mp4"), new(ExportKind.Mp4AndWav, 320, 180, 24, mix, sample));
            mix.Detail[10] = 0;
            var bundle = await Submit(w, FileAt("out.zip"), new(ExportKind.Zip));
            var adx = await Submit(w, FileAt("out.adx"), new(ExportKind.Adx));
            var folder = await Submit(w, FileAt("folder"), new(ExportKind.Folder));
            var gif = await Submit(w, FileAt("out.gif"), new(ExportKind.Gif, 480, 270, 24, Range: sample));
            var queued = await Submit(w, FileAt("out.txt"), new(ExportKind.Text));
            Check(main.State == ExportState.Running && queued.State == ExportState.Waiting, "FIFO");
            queue.Cancel(queued);
            Check(queued.CanRetry && !File.Exists(queued.Target), "cancel queued task");
            queue.Add(queued);
            var conflict = await Submit(w, FileAt("conflict.mp4"), new(ExportKind.Mp4AndWav, 320, 180, 24, Range: sample));
            File.WriteAllText(FileAt("conflict.wav"), "existing");
            var after = await Submit(w, FileAt("after.txt"), new(ExportKind.Text));
            Click(Find<Button>("ExportStatus"));
            editor.Apply(SimaiDocument.Parse("&inote_5=(180){4}3,E"), [], "change");
            Call("ApplySkin", LocalMedia.ClassicSkin());
            Call("ResetSong", new SimaiDocumentEditor(SimaiDocument.Parse("&title=Other\n&inote_5=(150){4}3,E")),
                null, "Other", null, null);
            Check(Directory.Exists(archiveRoot), "extracted sources retained");
            await Task.Delay(100);
            w.UpdateLayout();
            snapshot("export-queue", scale);
            await queue.Idle.WaitAsync(TimeSpan.FromSeconds(20));
            foreach (var job in new[] { main, bundle, adx, folder, gif, queued, after })
                Check(job.State == ExportState.Completed, job.Target + " " + job.Error);
            Check(conflict.State == ExportState.Failed && !File.Exists(conflict.Target) &&
                File.ReadAllText(FileAt("conflict.wav")) == "existing", "sibling output protected");
            Check(File.ReadAllText(queued.Target) == text && File.ReadAllText(Path.Combine(folder.Target, "maidata.txt")) == text, "frozen source");
            using (var packed = ZipFile.OpenRead(bundle.Target))
                Check(packed.GetEntry("track.wav") != null && packed.GetEntry("pv.mp4") != null, "ZIP media");
            using (var packed = ZipFile.OpenRead(adx.Target))
                Check(packed.GetEntry("track.ogg") != null && packed.GetEntry("chart.json") != null, "ADX media");
            static byte[] Pcm(string path)
            {
                using var reader = new WaveFileReader(path);
                var data = new byte[reader.Length];
                reader.ReadExactly(data);
                return data;
            }
            var probe = new AudioTrack("probe", [1, 2, 3, 4, 5, 6, 7, 8], []);
            Transport.WriteRange(FileAt("padded.wav"), probe, chart, new(-1d / 48000, 3d / 48000), ExportRange.Original, default);
            Check(Pcm(FileAt("padded.wav")).SequenceEqual(new byte[] { 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 0, 0, 0, 0 }),
                "unmixed audio is sample-exact with padding on both sides");
            var slice = Pcm(FileAt("dual.wav"));
            Check(slice.Length == 96000 && slice.Any(x => x != 0) &&
                slice.AsSpan().SequenceEqual(Pcm(FileAt("full.wav")).AsSpan(144000, 96000)), "mid-hold PCM");
            var log = await Tool("-nostdin", "-i", main.Target, "-f", "null", "-");
            Check(log.Contains("00:00:00.50") && log.Contains("Audio: aac") && log.Contains("320x180"), "MP4 timing");
            log = await Tool("-nostdin", "-i", gif.Target, "-f", "null", "-");
            Check(log.Contains("480x270") && log.Contains("00:00:00.50"), "GIF format");
            await Task.Delay(70);
            Check(Find<StackPanel>("JobList").Children.Count == queue.Jobs.Count, "queue entries visible");
            snapshot("export-finished", scale);
            File.Move(FileAt("conflict.wav"), FileAt("preserved.wav"));
            queue.Add(conflict);
            await queue.Idle;
            Check(conflict.State == ExportState.Completed, "retry after conflict");
            queue.Clear();
            var cut = new ExportRange(.241, .754);
            await ExportAndWait(w, FileAt("partial.mp4"), new(ExportKind.Mp4AndWav, 320, 180, 24, SoundMix.Default, cut));
            log = await Tool("-nostdin", "-i", FileAt("partial.mp4"), "-f", "null", "-");
            Check(log.Contains("Duration: 00:00:00.51") && Pcm(FileAt("partial.wav")).Length == 24624 * 4, "partial final frame");
            for (int i = 0; i < 20 && Directory.Exists(archiveRoot); ++i) await Task.Delay(100);
            Check(!Directory.Exists(archiveRoot), "extraction cleanup");
            var menus = Find<Menu>("Commands");
            var layout = menus.Items.OfType<MenuItem>().Single(m => m.Header as string == "视图")
                .Items.OfType<MenuItem>().Single(m => m.Header as string == "布局");
            var hide = (MenuItem)layout.Items[1]!;
            hide.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Click(Find<Button>("Export"));
            Click(Find<Button>("EditMode"));
            Check(!Find<Border>("InspectorPane").IsVisible && width == workspace.ColumnDefinitions[5].Width,
                "opening export does not turn a hidden inspector back on");
            hide.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Click(Find<Button>("Export"));
            await Task.Delay(70);
            w.Width = 920; w.Height = 610;
            foreach (string code in new[] { "en-US", "ja-JP" })
            {
                Call("ChangeLanguage", code);
                await Task.Delay(130);
                snapshot("export-" + code, scale);
                Check(pane.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary")).Bounds.Height >= 26,
                    "primary action available in compact mode");
            }
            Call("ChangeLanguage", "zh-CN");
            Call("CloseExport");
            var active = await Submit(w, FileAt("stopped.mp4"), new(ExportKind.Mp4, 640, 360, 30, Range: new(0, 30)));
            var waiting = await Submit(w, FileAt("waiting.txt"), new(ExportKind.Text));
            await queue.Shutdown();
            Check(!queue.Busy && queue.Jobs.Count == 0 && !File.Exists(active.Target) && !File.Exists(waiting.Target)
                && !Directory.EnumerateDirectories(root, ".maiforge-*").Any(), "shutdown cancels active and pending exports");
            Console.WriteLine("Export queue, ZIP lifetime, retry, cancellation, WAV samples, MP4/GIF decode, sidebar and languages OK");
        }
        finally
        {
            await queue.Shutdown();
            for (int attempt = 0; Directory.Exists(root) && attempt < 12; attempt++)
                try { Directory.Delete(root, true); }
                catch (IOException) when (attempt < 11) { await Task.Delay(60 << Math.Min(attempt, 4)); }
                catch (UnauthorizedAccessException) when (attempt < 11) { await Task.Delay(60 << Math.Min(attempt, 4)); }
        }
    }
}
