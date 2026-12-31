// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MaiForge.Desktop;
using MaiForge.Simai;
using NAudio.Wave;
using SkiaSharp;

internal partial class Program
{
    private static Button ExportTool(MainWindow window, string id) =>
        window.FindControl<Border>("MediaRail")!.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Tag as string == "export-" + id);

    private static ComboBox ExportWipes(Border pane) =>
        pane.GetVisualDescendants().OfType<ComboBox>().Single(b => b.Tag as string == "export-transition");

    private static async Task CheckExportUi(MainWindow w, Action<string, double> snapshot, double scale, string[] archives)
    {
        static void Click(Button b)
        {
            if (b is ToggleButton toggle) toggle.IsChecked = true;
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        CheckBoardLibrary();
        CheckLayerPacks();
        var pane = w.FindControl<Border>("ExportPane")!;
        string folder = Directory.CreateDirectory(Path.Combine(LocalMedia.Root, "Transitions")).FullName;
        if (archives.Length == 0)
        {
            string fixture = Path.Combine(folder, "Example.zip");
            await CheckTransitionPack(fixture);
            File.Copy(fixture, Path.Combine(folder, "FESTiVAL.zip"));
            if (TransitionPack.Presets().Single(p => Path.GetFileName(p) == "FESTiVAL.zip") !=
                Path.Combine(LocalMedia.Transitions, "FESTiVAL.zip")) throw new Exception("Preset priority");
        }
        else foreach (var path in archives) File.Copy(path, Path.Combine(folder, Path.GetFileName(path)));
        Click(w.FindControl<Button>("PrepareMode")!);
        await Task.Delay(90);
        Click(w.FindControl<Button>("Export")!);
        await Task.Delay(90);
        foreach (var id in new[] { "chart", "cover", "gif", "audio", "video" })
        {
            Click(ExportTool(w, id));
            await Task.Delay(60);
            if (!ExportTool(w, id).IsEffectivelyVisible || !pane.IsVisible) throw new Exception(id);
        }
        ToggleButton Tab(string title)
        {
            w.UpdateLayout();
            return pane.GetVisualDescendants().OfType<ToggleButton>()
                .Single(b => b.Content as string == title && b.IsEffectivelyVisible);
        }
        Click(Tab("片头"));
        await Task.Delay(80);
        snapshot("export-opening", scale);
        Click(Tab("经典片头"));
        await Task.Delay(90);
        var box = ExportWipes(pane);
        if (!box.IsEffectivelyVisible) throw new Exception("Hidden transition picker");
        foreach (var path in TransitionPack.Presets())
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var item = box.Items.OfType<string>().Single(x => x == name + "  ·  预设");
            box.SelectedItem = item;
            for (int i = 0; i < 160 && !box.IsEnabled; ++i) await Task.Delay(50);
            if (!box.IsEnabled || box.SelectedItem as string != item || File.Exists(TransitionPack.Target))
                throw new Exception("Preset selection failed: " + name);
            await Task.Delay(100);
            snapshot("export-preset-" + name, scale);
        }
        var header = w.FindControl<Border>("VideoHeader")!;
        Click(header.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "video-mix"));
        if (box.IsEffectivelyVisible) throw new Exception("Mixer navigation");
        Click(Tab("编码"));
        Click(Tab("码率"));
        var bitrate = pane.GetVisualDescendants().OfType<TextBox>().Single(t => t.Tag as string == "encoding-target");
        var unit = pane.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Tag as string == "encoding-unit");
        if (unit.Text != "kbps" || !unit.IsEffectivelyVisible) throw new Exception("Missing bitrate unit");
        var summary = pane.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Tag as string == "export-summary");
        bitrate.Text = "0";
        if (summary.Text?.Contains(" MB") == true) throw new Exception("Stale bitrate estimate");
        bitrate.Text = "6800";
        bitrate.Focus();
        Click(w.FindControl<Button>("Export")!);
        if (!bitrate.IsFocused || bitrate.Text != "6800" || !pane.IsVisible) throw new Exception("Repeated export lost input");
        var settings = (Task)typeof(MainWindow).GetMethod("StudioPreferences", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null)!;
        ((Action)typeof(MainWindow).GetField("_dismiss", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!)();
        await settings;
        if (!bitrate.IsFocused) throw new Exception("Settings did not restore export focus");
        if (summary.Text?.Contains("≈") != true) throw new Exception("Missing bitrate estimate");
        Click(Tab("体积上限"));
        if (unit.Text != "MB") throw new Exception("Missing size unit");
        bitrate.Text = "0.1";
        if (summary.Text?.Contains(" MB") == true) throw new Exception("Infeasible MP4 limit must clear the estimate");
        bitrate.Text = "20";
        if (summary.Text?.Contains("≤") != true || Tab("软件编码").IsChecked != true || Tab("软件编码").IsEffectivelyEnabled)
            throw new Exception("MB must show a cap and the actual two-pass encoder");
        await Task.Delay(60);
        snapshot("export-limit", scale);
        Click(Tab("混音"));
        var companion = pane.GetVisualDescendants().OfType<CheckBox>().Single(c =>
            Avalonia.Automation.AutomationProperties.GetName(c) == "同时输出 WAV");
        Click(companion);
        if (summary.Text?.Contains("MP4 + WAV") != true || ToolTip.GetTip(summary)?.ToString()?.Contains("MP4  ≤ 20 MB") != true)
            throw new Exception("Missing companion size or MP4 limit");
        await Task.Delay(60);
        snapshot("export-pair-limit", scale);
        companion.IsChecked = false;
        companion.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(Tab("编码"));
        Click(Tab("码率"));
        if (Tab("自动编码").IsChecked != true) throw new Exception("Lost automatic encoder selection");
        Click(Tab("画面"));
        Click(Tab("编码"));
        if (bitrate.Text != "6800" || !bitrate.IsEffectivelyVisible) throw new Exception("Lost encoder draft");
        Click(Tab("画质"));
        Click(Tab("画面"));
        Click(Tab("当前选区"));
        Click(Tab("片头"));
        if (box.IsEffectivelyVisible) throw new Exception("Excerpt shows intro");
        Click(Tab("画面"));
        Click(Tab("整曲"));
        Click(Tab("片头"));
        if (!box.IsEffectivelyVisible || box != ExportWipes(pane)) throw new Exception("Lost mounted intro");
        var card = pane.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Tag as string == "wipe-ForgeCircle");
        Click(card);
        if (!card.IsChecked.GetValueOrDefault() || box.SelectedItem as string != "MaiForge CiRCLE") throw new Exception("Card selection");
        foreach (var theme in new[] { Appearance.Mist, Appearance.Black, Appearance.Forge })
        {
            Palette.Apply(theme);
            box.IsDropDownOpen = true;
            await Task.Delay(180);
            snapshot("export-menu-" + theme, scale);
            box.IsDropDownOpen = false;
        }
        Click(ExportTool(w, "audio"));
        await Task.Delay(90);
        Click(ExportTool(w, "video"));
        await Task.Delay(90);
        if (ExportWipes(pane).SelectedItem as string != box.SelectedItem as string)
            throw new Exception("Lost preset on tab switch");
        ExportWipes(pane).SelectedItem = "MaiForge MAGiCAL";
        await Task.Delay(90);
        snapshot("export-rail", scale);
        Button BatchEntry() => pane.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "export-batch");
        Click(BatchEntry());
        await Task.Delay(100);
        Click(Tab("来源"));
        snapshot("export-batch-sources", scale);
        var action = w.FindControl<Button>("BatchAction")!;
        if (!action.IsEffectivelyVisible || w.FindControl<TextBlock>("BatchActionLabel")!.Text != "添加文件夹" ||
            w.FindControl<TextBlock>("OutputClock")!.Text != "" || w.FindControl<Button>("OutputPlay")!.IsEnabled ||
            pane.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "检查清单").IsEnabled)
            throw new Exception("Empty batch prompt");
        if (pane.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "batch-path").ContextMenu == null)
            throw new Exception("Missing batch path menu");
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var roots = (List<string>)typeof(MainWindow).GetField("_batchFolders", flags)!.GetValue(w)!;
        var testRoot = Directory.CreateDirectory(Path.Combine(LocalMedia.Root, "TestBatchSource")).FullName;
        roots.Add(testRoot);
        void Rebuild() => typeof(MainWindow).GetMethod("RebuildBatch", flags)!.Invoke(w, null);
        Rebuild();
        async Task WaitForPrompt(string message)
        {
            for (int i = 0; i < 100; i++)
            {
                if (action.IsEffectivelyVisible && w.FindControl<TextBlock>("BatchMessage")!.Text == message) return;
                await Task.Delay(20);
            }
            throw new Exception("Missing batch prompt " + message);
        }
        await WaitForPrompt("读取失败");
        File.WriteAllText(Path.Combine(testRoot, "maidata.txt"), "&title=Test\n&inote_5=(150){4}1,2,3,4,E");
        typeof(MainWindow).GetField("_batchAll", flags)!.SetValue(w, false);
        Click(action);
        await WaitForPrompt("没有匹配的难度。");
        Click(action);
        if (!Tab("来源").IsChecked.GetValueOrDefault()) throw new Exception("Could not reach difficulty filters");
        roots.Clear();
        typeof(MainWindow).GetField("_batchAll", flags)!.SetValue(w, true);
        Rebuild();
        Click(Tab("片头"));
        w.UpdateLayout();
        if (ExportWipes(pane).SelectedItem as string != "MaiForge MAGiCAL") throw new Exception("Batch intro mismatch");
        Click(BatchEntry());
        await Task.Delay(100);
        if (action.IsEffectivelyVisible) throw new Exception("Batch action leaked into single video");
        if (!ExportWipes(pane).IsEffectivelyVisible) throw new Exception("Did not restore single video group");
        w.Width = 920;
        w.Height = 580;
        foreach (var locale in new[] { "en-US", "ja-JP" })
        {
            typeof(MainWindow).GetMethod("ChangeLanguage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, [locale]);
            await Task.Delay(95);
            snapshot("export-compact-" + locale, scale);
            Click(Tab(MaiForge.Core.Messages.Tr("编码")));
            Click(Tab(MaiForge.Core.Messages.Tr("体积上限")));
            await Task.Delay(70);
            snapshot("encoding-compact-" + locale, scale);
            Click(Tab(MaiForge.Core.Messages.Tr("片头")));
        }
        Click(w.FindControl<Button>("EditMode")!);
        if (header.Child != null) throw new Exception("Video header leaked into editor");
        Console.WriteLine("Export rail, local archive loading and preset selection OK");
    }

    private static async Task CheckPublishing(MainWindow w, Action<string, double> snapshot, double scale)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        T Get<T>(string name) => (T)typeof(MainWindow).GetField(name, flags)!.GetValue(w)!;
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(w, args);
        static void Check(bool ok, string why) { if (!ok) throw new Exception("Publishing: " + why); }
        static void Click(Button b)
        {
            if (b is ToggleButton toggle) toggle.IsChecked = toggle.IsChecked != true;
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var pane = w.FindControl<Border>("ExportPane")!;
        var queue = QueueOf(w);
        var tools = Get<MediaComponents>("_components");
        await tools.Scan();
        var root = Directory.CreateTempSubdirectory("MaiForge-Publishing-").FullName;
        string At(string name) => Path.Combine(root, name);
        try
        {
            var doc = SimaiDocument.Parse("&title=狐雨\n&clock_count=4\n&artist=蒼い羽\n&des_5=天気雨\n&lv_5=13+\n&inote_5=(168){4}1/3,5,7,C,E");
            var editor = new SimaiDocumentEditor(doc);
            var pcm = new byte[48000 * 4 * 2];
            new Random(20).NextBytes(pcm);
            var audio = new AudioTrack(At("track.wav"), pcm, []);
            Call("ResetSong", editor, null, "Sample", audio, null);
            if (Environment.GetEnvironmentVariable("MAIFORGE_TEST_JACKET") is { } jacket)
                Get<Artwork>("_art").LoadBackground(jacket);
            Call("Seek", .35, true);
            CheckForgeWipes(MainWindow.MakeCard(CoverLayout.Default, doc, doc.Difficulties[0]));
            var legacy = new CoverLayout([new(CoverElement.Frame), new(CoverElement.Card)]);
            await new CoverPreset(legacy, 0, 1).Save(At("legacy.json"));
            Check(CoverPreset.Read(At("legacy.json"), 10).Layout.Layers is [{ Kind: CoverElement.Card }], "upgrade factory stack");
            legacy.Layers[1] = new(CoverElement.Card, X: 10);
            await new CoverPreset(legacy, 0, 1).Save(At("adjusted.json"));
            Check(CoverPreset.Read(At("adjusted.json"), 10).Layout.Layers.SequenceEqual(legacy.Layers), "keep user edits");
            var design = CoverLayout.Default with { Font = "Missing-font-45678" };
            Check(CoverRenderer.Missing(design.Font), "missing font");
            await new CoverPreset(design, 2).Save(At("cover.json"));
            var saved = CoverPreset.Read(At("cover.json"), 9);
            Check(saved.Size == 2 && saved.Layout.Layers.SequenceEqual(design.Layers), "preset");
            Call("SetCoverLayout", saved.Layout, false, false);
            Click(w.FindControl<Button>("Export")!);
            await Task.Delay(80);
            Click(ExportTool(w, "cover"));
            await Task.Delay(100);
            snapshot("publish-cover", scale);
            var font = pane.GetVisualDescendants().OfType<ComboBox>().Single(b => b.PlaceholderText == design.Font);
            var warning = pane.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "所选字体不可用，将使用系统字体。");
            Check(warning.IsVisible, "missing font warning");
            font.SelectedIndex = 0;
            Check(!warning.IsVisible && Get<CoverLayout>("_coverLayout").Font == "", "choose system font");
            var light = pane.GetVisualDescendants().OfType<Slider>().Single();
            light.Value = 64;
            Check(Get<CoverLayout>("_coverLayout").Brightness == 64, "live brightness");
            Click(pane.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "默认"));
            Check(Get<CoverLayout>("_coverLayout").Brightness == null && light.Value == 45, "restore brightness");
            Click(pane.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Content as string == "1 ∶ 1"));
            Check(Get<int>("_coverSize") == 2, "square card size");
            await Task.Delay(60);
            snapshot("publish-square", scale);
            Call("ShowLayerWindow");
            await Task.Delay(140);
            var layers = Get<Window>("_layerWindow");
            Button LayerButton(string label) => layers.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == label);
            Click(LayerButton("添加图层"));
            await Task.Delay(80);
            var text = layers.GetVisualDescendants().OfType<TextBox>().Single(b => b.MaxLength == 1024);
            text.Text = "Test";
            await Task.Delay(70);
            Check(text.IsAttachedToVisualTree() && Get<CoverLayout>("_coverLayout").Layers[^1].Text == "Test", "stable text editor");
            foreach (bool on in new[] { true, false })
            {
                Click(layers.GetVisualDescendants().OfType<CheckBox>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "锁定"));
                await Task.Delay(70);
                Check(Get<CoverLayout>("_coverLayout").Layers[^1].Locked == on && LayerButton("删除").IsEnabled != on, "layer lock");
            }
            Click(LayerButton("复制"));
            await Task.Delay(70);
            Check(Get<CoverLayout>("_coverLayout").Layers.Length == 3, "duplicate");
            layers.Close();
            Call("SetCoverLayout", CoverLayout.Default, true, false);
            await Task.Delay(90);
            void Choose(string name)
            {
                w.UpdateLayout();
                if (name is "MiaCode" or "MaiForge CiRCLE" or "MaiForge MAGiCAL")
                    ExportWipes(pane).SelectedItem = name;
                else Click(pane.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Content as string == name));
            }
            Click(ExportTool(w, "video"));
            await Task.Delay(90);
            Choose("片头");
            Choose("经典片头");
            foreach (var (name, at) in new[] { ("card", 1.2), ("transition", 4.7), ("countdown", IntroSequence.Classic + 1.6), ("main", IntroSequence.Classic + 2.25) })
            {
                Call("SeekOutput", at - IntroSequence.Classic - 2);
                await Task.Delay(80);
                snapshot("intro-" + name, scale);
            }
            Choose("MaiForge CiRCLE");
            Check(Get<WipeStyle>("_wipeStyle") == WipeStyle.Circle &&
                Math.Abs(Get<double>("_outputPosition") + 2 + IntroSequence.ForgeDuration - 1) < 1e-6, "preview assembled wipe");
            await Task.Delay(90);
            snapshot("intro-circle", scale);
            Call("SeekOutput", 4.9 - IntroSequence.Classic - 2);
            double cursor = Get<double>("_outputPosition");
            Choose("MiaCode");
            Check(Get<double>("_outputPosition") == cursor, "preserve wipe position");
            Choose("MaiForge MAGiCAL");
            Check(Get<WipeStyle>("_wipeStyle") == WipeStyle.Magical && Get<double>("_outputPosition") == cursor,
                "preview MAGiCAL on the same frame");
            await Task.Delay(90);
            snapshot("intro-magical", scale);
            Choose("无");
            Check(Get<IntroSound>("_introSound") == IntroSound.None, "mute intro");
            Choose("默认");
            Check(Get<IntroSound>("_introSound") == IntroSound.Default, "restore intro audio");
            Choose("MiaCode");
            Choose("无片头");
            Check(doc.ClockCount == 4, "read clock_count");
            var ticks = ClockCues.For(doc, doc.Difficulties[0]);
            Transport.WriteRange(At("ticks.wav"), null, doc.Difficulties[0], new(0, 2), ExportRange.Original, default,
                lead: LeadIn.Whole, cues: ticks);
            using (var reader = new WaveFileReader(At("ticks.wav")))
            {
                var data = new byte[reader.Length];
                reader.ReadExactly(data);
                var tick = System.Runtime.InteropServices.MemoryMarshal.AsBytes(LocalMedia.Clock).ToArray();
                Check(tick.Length == 36208 && tick.Any(b => b != 0), "stereo clock sample");
                var expected = new byte[4 * 192000];
                for (int i = 1; i <= 4; i++)
                    tick.CopyTo(expected, 384000 - (int)Math.Round(i * 60.0 / 168 * 48000) * 4);
                Check(data.AsSpan().SequenceEqual(expected), "count-in before zero only, including block boundaries");
                Check(ticks.Fitting(48000) == 2 && ticks.Fitting(0) == 0 &&
                    new ClockCues(4, 120).Fitting(96000) == 4, "fit beats without changing the lead length");

                var audition = new Transport.PreviewStream(null, doc.Difficulties[0], -2, 1, ExportRange.Original,
                    false, 0, 0, 0, MaiForge.Core.TimeSignature.CommonTime, ticks) { LeadSamples = 96000 };
                var auditionBytes = new byte[data.Length];
                for (int at = 0; at < auditionBytes.Length; at += 4092)
                    audition.Read(auditionBytes, at, Math.Min(4092, auditionBytes.Length - at));
                Check(auditionBytes.AsSpan().SequenceEqual(data), "live count-in matches WAV through song start");
                var seekTick = new Transport.PreviewStream(null, doc.Difficulties[0], -.33, 1, ExportRange.Original,
                    false, 0, 0, 0, MaiForge.Core.TimeSignature.CommonTime, ticks) { LeadSamples = 96000 };
                seekTick.Read(auditionBytes, 0, 8192);
                Check(auditionBytes.AsSpan(0, 8192).SequenceEqual(data.AsSpan(384000 - 15840 * 4, 8192)), "seek inside clock sample");
            }
            Transport.WriteRange(At("short.wav"), audio, doc.Difficulties[0], new(0, .5), ExportRange.Original, default,
                intro: IntroSequence.Classic, lead: new(.5, false), cues: ticks);
            using (var shortWave = new WaveFileReader(At("short.wav")))
            {
                shortWave.Position = shortWave.Length - 192000;
                var tail = new byte[192000];
                shortWave.ReadExactly(tail);
                var expected = new byte[192000];
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(LocalMedia.Clock).CopyTo(
                    expected.AsSpan(96000 - (int)Math.Round(60d / 168 * 48000) * 4));
                pcm.AsSpan(0, 96000).CopyTo(expected.AsSpan(96000));
                Check(tail.AsSpan().SequenceEqual(expected), "intro, one fitting tick, sample-exact start of original audio");
            }
            var card = MainWindow.MakeCard(design, doc, doc.Difficulties[0]);
            Check(card is { Deluxe: true, Designer: "天気雨", Bpm: "168", Level: "13+" }, "card metadata");
            var sd = SimaiDocument.Parse("&wholebpm=164.5\n&lv_5=15.0\n&inote_5=(174){4}1-5[4:1],E");
            var standard = MainWindow.MakeCard(design, sd, sd.Difficulties[0]);
            Check(standard is { Deluxe: false, Bpm: "164.5", Level: "15.0" }, "SD and whole BPM");
            Check(MainWindow.MakeCard(design with { Mode = "DX" }, sd, sd.Difficulties[0]).Deluxe &&
                !MainWindow.MakeCard(design with { Mode = "SD" }, doc, doc.Difficulties[0]).Deluxe, "mode override");
            await ExportAndWait(w, At("portrait.png"), new(ExportKind.Png, 832, 1288, Card: card));
            File.Copy(At("portrait.png"), "artifacts/ui-check/publish-card.png", true);
            await ExportAndWait(w, At("standard.png"), new(ExportKind.Png, 832, 1288, Card: standard));
            File.Copy(At("standard.png"), "artifacts/ui-check/publish-standard.png", true);
            await ExportAndWait(w, At("transparent.png"), new(ExportKind.Png, 540, 540,
                Card: card with { Layout = design with { Transparent = true } }));
            using (var png = SKBitmap.Decode(At("transparent.png")))
                Check(png.Width == 540 && png.Height == 540 && png.GetPixel(0, 0).Alpha == 0 && png.GetPixel(270, 355).Alpha == 255, "PNG alpha");
            await ExportAndWait(w, At("card.jpg"), new(ExportKind.Jpeg, 480, 360, Card: card));
            using (var jpg = SKBitmap.Decode(At("card.jpg")))
                Check(jpg.Width == 480 && jpg.Height == 360 && jpg.GetPixel(0, 0).Alpha == 255, "JPEG");
            foreach (bool trailer in new[] { false, true })
            {
                string name = trailer ? "trailer" : "classic";
                double length = trailer ? IntroSequence.Preview : IntroSequence.Classic;
                int bytes = (int)Math.Round((length + 2) * 48000) * 4;
                await ExportAndWait(w, At(name + ".mp4"), new(ExportKind.Mp4AndWav, 320, 180, 30,
                    Range: new(.25, .75), FrameSeconds: 1, Card: card, Overlay: true, Intro: length, Trailer: trailer, Lead: LeadIn.Whole));
                using var wav = new WaveFileReader(At(name + ".wav"));
                byte[] result = new byte[wav.Length];
                wav.ReadExactly(result);
                Check(result.Length == bytes + 96000 && result.AsSpan(bytes).SequenceEqual(pcm.AsSpan(48000, 96000)) &&
                    result.AsSpan(0, 96000).ContainsAnyExcept((byte)0) && !result.AsSpan(bytes - 384000, 384000).ContainsAnyExcept((byte)0), name + " WAV timeline");
                if (!trailer)
                {
                    var effect = LocalMedia.TrackStart.ToArray();
                    Check(effect.Length > 5 * AudioTrack.Rate * 2 && result.AsSpan(0, effect.Length * 2)
                        .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(effect.AsSpan())), "classic stereo effect");
                    var seek = new short[2048];
                    var intro = new IntroSequence(length, null);
                    intro.Audio([], seek, 96000, ExportRange.Original);
                    Check(seek.AsSpan().SequenceEqual(effect.AsSpan(192000, seek.Length)), "classic seek");
                    intro.Audio([], seek, 96000, ExportRange.Original with { Master = 0 });
                    Check(seek.All(sample => sample == 0), "classic mute");
                }
                using var process = tools.Tool.Start(["-nostdin", "-i", At(name + ".mp4"), "-f", "null", "-"]);
                var log = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                Check(process.ExitCode == 0 && (await log).Contains(trailer ? "Duration: 00:00:13.57" : "Duration: 00:00:08.32") && (await log).Contains("Audio: aac"), name + " duration " + await log);
            }
            foreach (float master in new[] { 0f, .5f })
            {
                var mix = ExportRange.Original with { Master = master, Music = .5f };
                Transport.WriteRange(At("gain.wav"), audio, doc.Difficulties[0], new(.25, .75), mix, default,
                    intro: .5, trailer: .25);
                using var wav = new WaveFileReader(At("gain.wav"));
                byte[] result = new byte[wav.Length];
                wav.ReadExactly(result);
                Check(result.AsSpan(16000, 20000).SequenceEqual(result.AsSpan(112000, 20000)) &&
                    !result.AsSpan(90000, 6000).ContainsAnyExcept((byte)0) && result.Any(b => b != 0) == (master > 0), "trailer follows main music and master gain");
            }
            foreach (var sound in new[] { IntroSound.None, IntroSound.Custom })
            {
                var custom = new IntroSettings(WipeStyle.Magical, sound, audio);
                var sequence = new IntroSequence(IntroSequence.Preview, .25, custom);
                var seek = new short[2048];
                sequence.Audio([], seek, 72000, ExportRange.Original);
                Transport.WriteRange(At("opening.wav"), audio, doc.Difficulties[0], new(0, .25), ExportRange.Original, default,
                    intro: IntroSequence.Preview, trailer: .25, opening: custom);
                using var wav = new WaveFileReader(At("opening.wav"));
                var output = new byte[wav.Length];
                wav.ReadExactly(output);
                int end = (int)Math.Round(IntroSequence.Preview * AudioTrack.Rate) * 4;
                Check(output.AsSpan(0, pcm.Length).SequenceEqual(sound == IntroSound.None ? new byte[pcm.Length] : pcm) &&
                    !output.AsSpan(pcm.Length, end - pcm.Length).ContainsAnyExcept((byte)0) &&
                    output.AsSpan(end).SequenceEqual(pcm.AsSpan(0, 48000)) &&
                    output.AsSpan(72000 * 4, seek.Length * 2).SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(seek.AsSpan())),
                    "intro source, seek, silence, main " + sound);
            }
            Console.WriteLine("Cover preset, layer editing, PNG alpha, JPEG, MP4/WAV intros and trailer gain OK");
            // Several saved folders and an unrelated unsaved live editor.
            void Set(string field, object value) => typeof(MainWindow).GetField(field, flags)!.SetValue(w, value);
            void Song(string dir)
            {
                Directory.CreateDirectory(At(dir + "/.maiforge"));
                File.WriteAllText(At(dir + "/maidata.txt"), "&title=Rain / Blue\n&lv_4=12\n&inote_4=(140){4}1,E\n&lv_5=13\n&inote_5=(140){4}2,E");
            }
            void Wave(string dir)
            {
                using var output = new WaveFileWriter(At(dir + "/track.wav"), new WaveFormat(48000, 16, 2));
                output.Write(pcm, 0, 48000);
            }
            foreach (string dir in new[] { "One", "Two", "Three" }) Song(dir);
            Wave("One"); Wave("Three");
            File.Move(At("One/track.wav"), At("One/custom.wav"));
            File.WriteAllText(At("One/.maiforge/project.json"), "{\"audioFile\":\"custom.wav\",\"videoTrack\":{\"clips\":[]}}");
            File.WriteAllText(At("One/pv.mp4"), "unbound");
            File.WriteAllText(At("Three/.maiforge/project.json"), "{\"videoFile\":\"missing.mp4\"}");
            Directory.CreateDirectory(At("out"));
            Get<List<string>>("_batchFolders").AddRange([At("One"), At("Two"), At("Three")]);
            Check(Path.GetDirectoryName(((BatchRequest)Call("BatchSettings")!).Output) == Path.Combine(Environment.CurrentDirectory, "outputs"),
                "default batch root");
            Set("_batchOutput", At("out"));
            Set("_batchTemplate", "{folder}-{difficulty}");
            Set("_alsoWave", true);
            Set("_batchCover", true);
            Set("_videoEncoder", ExportEncoder.Software);
            Set("_videoSize", 3);
            Set("_coverSize", 3);
            Set("_videoFps", 1);
            Call("SetCoverLayout", design with { Font = "" }, true, false);
            Check(!pane.GetVisualDescendants().OfType<ToggleButton>().Any(b => b.Content as string == "批量"), "no separate batch tab");
            Click(pane.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "export-batch"));
            await Task.Delay(100);
            Choose("画面");
            w.UpdateLayout();
            Check(Get<bool>("_batchMode") && pane.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "60 fps" && b.IsEffectivelyVisible),
                "batch video settings inline");
            Choose("来源");
            w.UpdateLayout();
            async Task WaitPreview()
            {
                for (int i = 0; i < 160 && (Get<object?>("_previewStop") != null || Get<object?>("_indexStop") != null); i++)
                    await Task.Delay(25);
                Check(Get<object?>("_batchPreview") != null, "preview loaded");
            }
            Button Named(string name) => pane.GetVisualDescendants().OfType<Button>().Single(b =>
                Avalonia.Automation.AutomationProperties.GetName(b) == name);
            ToggleButton Format(string label) => pane.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Content as string == label);
            var batchTitle = w.FindControl<TextBlock>("BatchTitle")!;
            await WaitPreview();
            Check(batchTitle.IsVisible && batchTitle.Text!.Contains("Rain / Blue") &&
                ((AudioTrack)Call("get_OutputTrack")!).Path == Path.GetFullPath(At("One/custom.wav")), "isolated song preview: " + batchTitle.Text + " / " + ((AudioTrack?)Call("get_OutputTrack"))?.Path);
            Click(Named("One  ·  MASTER  13"));
            Check(batchTitle.Text!.Contains("MASTER") && ((Scene)Call("get_OutputScene")!).Chart.Id == "5", "select chart");
            Click(Named("展开Two"));
            await Task.Delay(50);
            Click(Named("Two  ·  EXPERT  12"));
            await WaitPreview();
            Check(Call("get_OutputTrack") == null && ((Scene)Call("get_OutputScene")!).Chart.Id == "4", "no editor sound on missing audio");
            Click(Named("One  ·  MASTER  13"));
            Click(Named("Two  ·  MASTER  13"));
            Click(Named("One  ·  EXPERT  12"));
            await WaitPreview();
            Check(((AudioTrack)Call("get_OutputTrack")!).Path == Path.GetFullPath(At("One/custom.wav")) && batchTitle.Text!.Contains("EXPERT"),
                "superseded loads discarded");
            Click(Named("收起Two"));
            Click(Named("全部难度"));
            Check(Get<object?>("_batchPreview") == null && !w.FindControl<Button>("OutputPlay")!.IsEnabled, "empty filter");
            Click(Named("MASTER"));
            await WaitPreview();
            Check(!pane.GetVisualDescendants().OfType<Button>().Any(b => Avalonia.Automation.AutomationProperties.GetName(b) == "收起One") &&
                ((ToggleButton)Named("One  ·  MASTER  13")).IsChecked == true, "single match goes directly to chart");
            Click(Named("全部难度"));
            Click(Format("MP4"));
            Check(!Get<bool>("_batchVideo") && Format("WAV").IsChecked == true && Format("PNG").IsChecked == true,
                "independent format buttons");
            Click(Format("MP4"));
            await Task.Delay(75);
            snapshot("publish-sources", scale);
            Choose("片头");
            Choose("经典片头");
            Choose("MaiForge MAGiCAL");
            Choose("无");
            var formats = ((BatchRequest)Call("BatchSettings")!).Formats;
            Check(formats.Count(f => f.Opening == new IntroSettings(WipeStyle.Magical, IntroSound.None, null) &&
                f.Intro == IntroSequence.Classic) == 2, "batch MP4 and WAV inherit opening");
            Choose("默认");
            Choose("MiaCode");
            Choose("无片头");
            snapshot("publish-batch", scale);
            Choose("来源");
            w.UpdateLayout();
            var template = pane.GetVisualDescendants().OfType<TextBox>().Single(b => b.Text == "{folder}-{difficulty}");
            template.Text = "{title}";
            await Task.Delay(70);
            await (Task)Call("CheckBatch", false)!;
            List<BatchItem> Rows() => Get<List<BatchItem>>("_batchRows");
            string firstBatch = Get<BatchRequest>("_batchRequest").Output;
            Check(Path.GetDirectoryName(firstBatch) == At("out") && Path.GetFileName(firstBatch).StartsWith("批量导出-") &&
                Rows().Count == 18 && Rows().All(r => r.Conflict && Path.GetDirectoryName(r.Path) == firstBatch),
                "colliding and sanitized template");
            Call("ResetBatch");
            Set("_batchTemplate", "{folder}-{difficulty}");
            var secondBatch = ((BatchRequest)Call("BatchSettings")!).Output;
            Check(secondBatch != firstBatch, "each new batch has a dedicated directory");
            Directory.CreateDirectory(secondBatch);
            var existing = Path.Combine(secondBatch, "One-EXPERT.png");
            File.WriteAllText(existing, "original");
            await (Task)Call("CheckBatch", false)!;
            await Task.Delay(100);
            var items = Rows();
            Check(items.Count == 18 && items.Count(r => r.Existing != null) == 1 && items.Count(r => r.Ready) == 12 &&
                items.Count(r => r.Failed) == 6 && items.Where(r => r.Root == At("Three") && r.Kind == ExportKind.Wav).All(r => r.Ready),
                "per-format missing dependencies: " + string.Join(" / ", items.Select(r => r.Problem)));
            var manifest = pane.GetVisualDescendants().OfType<ListBox>().Single();
            Check(manifest.ItemCount == 18, "complete manifest");
            manifest.SelectedIndex = items.FindIndex(r => r.Root == At("One") && r.Id == "4");
            await WaitPreview();
            Check(batchTitle.Text!.Contains("EXPERT"), "manifest selection");
            snapshot("publish-check", scale);
            var bad = items.First(r => r.Ready && r.Kind == ExportKind.Wav);
            var protectedPath = bad.Path;
            File.WriteAllText(protectedPath, "raced");
            var live = Get<SimaiDocumentEditor>("_editor");
            var seconds = Get<double>("_seconds");
            var dirty = live.IsDirty;
            var confirmBatch = (Task)Call("QueueBatch")!;
            await Task.Delay(65);
            Click(w.FindControl<Grid>("ModalLayer")!.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "覆盖"));
            await confirmBatch;
            await queue.Idle.WaitAsync(TimeSpan.FromSeconds(30));
            Check(items.Count(r => r.Job?.State == ExportState.Completed) == 11 && new FileInfo(existing).Length > 100 &&
                File.ReadAllText(protectedPath) == "raced" && items.Count(r => r.Conflict) == 1, "independent queue and collision");
            var originalJobs = items.Where(r => r.Job != null).Select(r => r.Job!).ToArray();
            Wave("Two");
            File.WriteAllText(At("Three/.maiforge/project.json"), "{\"videoTrack\":{\"clips\":[]}}");
            await (Task)Call("CheckBatch", true)!;
            Check(Rows().Count(r => r.Ready) == 6, "rescan only repaired failures");
            await (Task)Call("QueueBatch")!;
            await queue.Idle.WaitAsync(TimeSpan.FromSeconds(30));
            await Task.Delay(100);
            Check(Rows().Count(r => r.Job?.State == ExportState.Completed) == 17 &&
                originalJobs.All(job => Rows().Any(r => r.Job == job)) && queue.Jobs.Count == 12, "summary beyond history limit");
            Check(Get<SimaiDocumentEditor>("_editor") == live && live.Document == doc && live.IsDirty == dirty &&
                Get<double>("_seconds") == seconds && !Directory.Exists(Path.Combine(secondBatch, ".maiforge")) &&
                Rows().All(r => Path.GetDirectoryName(r.Path) == secondBatch), "editor isolation");
            snapshot("publish-results", scale);
            Console.WriteLine("Batch: 3 folders, 2 difficulties, 18 items, 6 retried, one confirmed overwrite and one race protected, editor unchanged");
            Call("ResetBatch");
            // Make the first two renders fail after preflight. Both will roll
            // out of the 12-job flyout before the rest of the batch finishes.
            var folders = Get<List<string>>("_batchFolders");
            folders.Clear();
            for (int i = 0; i < 8; i++)
            {
                string dir = "Cover" + i;
                Song(dir);
                folders.Add(At(dir));
            }
            File.Copy(At("card.jpg"), At("Cover0/bg.jpg"));
            Set("_batchVideo", false);
            Set("_alsoWave", false);
            await (Task)Call("CheckBatch", false)!;
            Check(Rows().Count == 16 && Rows().All(r => r.Ready), "cover-only folders");
            File.Copy(At("transparent.png"), At("Cover0/bg.jpg"), true);
            await (Task)Call("QueueBatch")!;
            await queue.Idle.WaitAsync(TimeSpan.FromSeconds(15));
            Check(Rows().Count(r => r.Failed) == 2 && Rows().Take(2).All(r => r.Job is { Snapshot: null } &&
                !queue.Jobs.Contains(r.Job)) && queue.Jobs.All(j => j.State == ExportState.Completed), "old failures retained");
            await (Task)Call("CheckBatch", true)!;
            Check(Rows().Count(r => r.Ready) == 2, "only failed jobs eligible");
            await (Task)Call("QueueBatch")!;
            await queue.Idle.WaitAsync(TimeSpan.FromSeconds(15));
            Check(Rows().All(r => r.Job?.State == ExportState.Completed), "failed render retried after eviction");
            Call("ResetBatch");
            folders.Clear();
            Song("Broken");
            File.AppendAllText(At("Broken/maidata.txt"), "\n&inote_6=(120){4}1h[4:],E");
            folders.Add(At("Broken"));
            await (Task)Call("CheckBatch", false)!;
            Check(Rows().Count(r => r.Ready) == 2 && Rows().Single(r => r.Failed).Id == "6", "syntax errors isolated per difficulty");
            Call("ResetBatch");
            Set("_batchAll", false);
            Get<HashSet<string>>("_batchDifficulties").Add("5");
            await (Task)Call("CheckBatch", false)!;
            Check(Rows().Single().Id == "5", "difficulty filter");
            Call("ResetBatch");
            Console.WriteLine("Failed render recovery beyond the queue limit, syntax isolation and difficulty filters OK");
            foreach (string code in new[] { "en-US", "ja-JP" })
            {
                Call("ChangeLanguage", code);
                await Task.Delay(120);
                snapshot("publish-" + code, scale);
                Check(pane.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary")).Bounds.Height >= 26,
                    "batch action available in " + code);
            }
            Call("ChangeLanguage", "zh-CN");
            Call("CloseExport");
            Check(Get<object?>("_batchPreview") == null && ReferenceEquals(Call("get_OutputTrack"), audio) && Get<SimaiDocumentEditor>("_editor") == editor,
                "close restores editor output");
        }
        finally
        {
            await queue.Shutdown();
            Directory.Delete(root, true);
        }
    }
}
