// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Net;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MaiForge.Desktop;
using MaiForge.Simai;

internal partial class Program
{
    // Replay a locally cached wheel through the real HTTP/validation path. No internet or user settings.
    private sealed class TestDownload(string? wheel) : HttpMessageHandler
    {
        public string? Fixture => wheel;
        public int Count;
        public bool Stall, Corrupt;
        public int Interruptions;
        private int _nextOffset;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri?.ToString() != ComponentPackage.Current.Url) throw new Exception("Unexpected request");
            Interlocked.Increment(ref Count);
            if (Stall) await Task.Delay(Timeout.Infinite, token);
            if (wheel == null) throw new HttpRequestException("Test offline");
            var bytes = await File.ReadAllBytesAsync(wheel, token);
            int start = _nextOffset;
            if ((request.Headers.Range?.Ranges.Single().From ?? 0) != start)
                throw new InvalidOperationException("Wrong resume position");
            if (Corrupt) bytes[0] ^= 1;
            int count = bytes.Length - start;
            if (Interruptions > 0)
            {
                Interruptions--;
                count = start == 0 ? 256_000 : 1024 * 1024;
                _nextOffset = start + count;
            }
            else _nextOffset = 0;
            var content = new StreamContent(new MemoryStream(bytes, start, count, false, true));
            content.Headers.ContentLength = bytes.Length - start;
            if (start > 0) content.Headers.ContentRange = new(start, bytes.Length - 1, bytes.Length);
            return new(start > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = content };
        }
    }

    private static async Task CheckSetup(MainWindow w, TestDownload downloads, Action<string> choose,
        Action<string, double> snapshot, double scale)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        T Field<T>(string name) => (T)typeof(MainWindow).GetField(name, flags)!.GetValue(w)!;
        Task Call(string name, params object?[] args) => (Task)typeof(MainWindow).GetMethod(name, flags)!.Invoke(w, args)!;
        var modal = w.FindControl<Grid>("ModalLayer")!;
        var tools = Field<MediaComponents>("_components");
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception("Setup: " + reason);
        }
        static async Task Until(Func<bool> predicate, string reason)
        {
            for (int i = 0; i < 220 && !predicate(); ++i) await Task.Delay(50);
            Check(predicate(), reason);
        }
        IEnumerable<Button> Buttons() => modal.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible);
        Button? ButtonFor(string text) => Buttons().FirstOrDefault(b => b.Content is string title && title.StartsWith(text, StringComparison.Ordinal));
        async Task Press(string text)
        {
            await Until(() => ButtonFor(text) != null, text);
            ButtonFor(text)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(130);
        }
        void Dismiss() => Field<Action>("_dismiss")();
        void CheckNavigation(string next)
        {
            var back = ButtonFor("上一步")!;
            var forward = ButtonFor(next)!;
            Check(back.Bounds.Right < forward.Bounds.Left && forward.Classes.Contains("primary")
                && !back.Classes.Contains("primary"), "back on left and primary action on right: " + next);
        }
        async Task Page(string name)
        {
            await Task.Delay(120);
            foreach (var text in modal.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible))
                Check(!text.TextLayout.TextLines.Any(l => l.HasCollapsed), "truncated " + text.Text);
            snapshot(name, scale);
        }
        Check(!StudioSettings.Load().SetupComplete && modal.IsVisible, "first launch");
        await Page("setup-welcome");
        foreach (string language in new[] { "ja-JP", "en-US", "zh-CN" })
        {
            var button = modal.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Tag as string == language);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => InterfaceLanguage.Current == language, language);
            Check(StudioSettings.Load().Language == language, "saved language");
            await Page("setup-" + language);
        }
        w.Width = 920;
        w.Height = 580;
        await Task.Delay(130);
        await Press("下一步");
        await Until(() => tools.Checked && !tools.Busy, "missing FFmpeg");
        Check(tools.Active == null && downloads.Count == 0, "no implicit network");
        await Page("setup-missing");
        CheckNavigation("下一步");
        await Press("上一步");
        await Press("跳过引导");
        w.Width = 1920 / scale;
        w.Height = 1080 / scale;
        Check(StudioSettings.Load().SetupComplete && !modal.IsVisible, "skipped");
        Check(w.FindControl<Border>("LibraryHost")!.IsVisible, "skip to library");
        var reopened = new MainWindow(null, environment: _ => null)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(-11000, -11000),
            ShowInTaskbar = false, ShowActivated = false
        };
        reopened.Show();
        await Task.Delay(160);
        Check(!reopened.FindControl<Grid>("ModalLayer")!.IsVisible, "do not repeat setup");
        Check(reopened.FindControl<Border>("LibraryHost")!.IsVisible, "reopen in library");
        reopened.Close();
        var help = w.FindControl<Menu>("Commands")!.Items.OfType<MenuItem>().Single(m => m.Header as string == "软件与帮助");
        help.Items.OfType<MenuItem>().Single(m => m.Header as string == "使用向导…")
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Press("下一步");
        downloads.Stall = true;
        await Press("下载安装");
        await Until(() => downloads.Count == 1, "started once");
        var shared = tools.Install();
        await Page("setup-install");
        await Press("下一步");
        await Page("setup-start");
        CheckNavigation("进入编辑器");
        await Press("上一步");
        await Press("下一步");
        Check(tools.Busy && downloads.Count == 1, "continues after leaving component page");
        Buttons().Single(b => b.Tag is 4).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => !Field<bool>("_busy"), "practice");
        Check(tools.Busy && Field<string>("_source") == "内置练习", "practice without media");
        Check(!w.FindControl<Border>("LibraryHost")!.IsVisible, "open practice in editor");
        var status = w.FindControl<Button>("ComponentStatus")!;
        Check(status.IsVisible, "background progress");
        status.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => modal.GetVisualDescendants().OfType<TabControl>().Any(t => t.SelectedIndex == 3), "open components from status");
        await Press("取消下载");
        Dismiss();
        await Until(() => !Field<bool>("_busy"), "dismiss settings");
        await shared;
        downloads.Stall = false;
        Check(!File.Exists(tools.Target), "cancel did not commit");
        string root = Path.Combine(LocalMedia.Root, "测试工程");
        Directory.CreateDirectory(root);
        var song = Path.Combine(root, "maidata.txt");
        File.WriteAllText(song, "&title=Test\n&inote_5=(120){4}1,E\n");
        var audio = Path.Combine(root, "track.wav");
        using (var file = new BinaryWriter(File.Create(audio)))
        {
            file.Write("RIFF"u8); file.Write(36 + 19200); file.Write("WAVEfmt "u8); file.Write(16);
            file.Write((short)1); file.Write((short)2); file.Write(48000); file.Write(192000);
            file.Write((short)4); file.Write((short)16); file.Write("data"u8); file.Write(19200); file.Write(new byte[19200]);
        }
        string video = Path.Combine(root, "pv.mp4");
        File.WriteAllText(video, "placeholder for offline copy");
        var open = Call("OpenFile", song);
        await Press("仅打开谱面");
        await open;
        Check(Field<AudioTrack?>("_track") == null && Field<string>("_pendingVideo") == video, "offline bindings");
        var copy = Path.Combine(LocalMedia.Root, "副本");
        await Call("WriteProject", copy);
        string zip = Path.Combine(root, "saved.zip");
        await ExportAndWait(w, zip, new(ExportKind.Zip));
        using (var archive = ZipFile.OpenRead(zip))
            Check(archive.GetEntry("track.wav")?.Length == 19244 && archive.GetEntry("pv.mp4") != null,
                "chart only save-as and ZIP keep media");
        Check(Field<string>("_pendingAudio") == Path.Combine(copy, "track.wav"), "rebound path");
        var adx = ExportAndWait(w, Path.Combine(root, "cancel.adx"), new(ExportKind.Adx));
        await Until(() => ButtonFor("下载安装") != null, "ADX requires Vorbis");
        Dismiss();
        try { await adx; throw new Exception("canceled ADX resumed"); } catch (OperationCanceledException) { }
        Check(!File.Exists(Path.Combine(root, "cancel.adx")), "no partial export");
        var newChart = Call("NewSong");
        await Press("创建");
        await newChart;
        choose(audio);
        var import = Call("Import");
        await Until(() => ButtonFor("下载安装") != null, "on demand");
        await Page("setup-demand");
        downloads.Corrupt = true;
        await Press("下载安装");
        await Until(() => !tools.Busy, "retry");
        Check(tools.Failed && !File.Exists(tools.Target) && !import.IsCompleted, "reject wrong digest or offline");
        await Page("setup-retry");
        if (downloads.Fixture != null)
        {
            downloads.Corrupt = false;
            // A third interruption can recover only if continued progress renews the retry budget.
            downloads.Interruptions = 3;
            int beforeRetry = downloads.Count;
            await Press("重试下载");
            await import.WaitAsync(TimeSpan.FromSeconds(30));
            Check(downloads.Count == beforeRetry + 4, "resumed after three interrupted transfers");
            Check(tools.Ready(MediaFeature.All) && Field<AudioTrack>("_track").Path == audio, "resume original import");
            Check(StudioSettings.Load().FfmpegPath == tools.Target, "selected path persisted");
            string executable = tools.Target;
            var original = File.GetLastWriteTimeUtc(executable);
            downloads.Corrupt = true;
            await tools.Install();
            Check(tools.Failed && tools.Ready(MediaFeature.All) && File.GetLastWriteTimeUtc(executable) == original, "failed reinstall keeps good copy");
            Check(Directory.GetFiles(Path.GetDirectoryName(executable)!).Length == 1, "staging cleaned up");
            await tools.Select(Path.Combine(root, "missing.exe"));
            Check(tools.Failed && tools.Ready(MediaFeature.All), "invalid manual selection");
            await tools.Scan(automatic: true);
            Check(tools.Active?.Source == ToolSource.Managed && StudioSettings.Load().FfmpegPath == null, "auto-discovery");
            await tools.Scan(updates: true);
            Check(tools.Message?.Contains("9.0.2") == true, "pinned update check");
            var feature = Ffmpeg.ParseFeatures(" A....D pcm_s16le  PCM\n V....D libx264rgb  RGB", " A....D pcm_s16le  PCM");
            Check(feature == MediaFeature.Audio, "partial build and exact encoder names");
            await ExportAndWait(w, Path.Combine(root, "success.adx"), new(ExportKind.Adx));
            Check(File.Exists(Path.Combine(root, "success.adx")), "ADX after install");
            var prefs = Call("StudioPreferences");
            await Task.Delay(150);
            modal.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 3;
            await Page("setup-installed");
            Dismiss();
            await prefs;

            // Move only the temporary installation. Each prompt below must resume its own call,
            // not request media/destination paths a second time.
            string external = Path.Combine(root, "local-ffmpeg.exe");
            File.Move(executable, external);
            async Task Forget()
            {
                await tools.Scan(automatic: true);
                Check(tools.Active == null && !File.Exists(tools.Target), "isolated environment");
            }
            async Task ProvideLocal(Task command)
            {
                await Until(() => ButtonFor("选择本地文件") != null, "local path prompt");
                choose(external);
                await Press("选择本地文件");
                await command.WaitAsync(TimeSpan.FromSeconds(15));
                Check(tools.Active?.Source == ToolSource.Selected && StudioSettings.Load().FfmpegPath == external,
                    "manual path retained");
            }
            await Forget();
            File.Delete(video); // Test placeholder, replaced below with a short generated video.
            await ProvideLocal(Call("OpenFile", song));
            Check(Field<AudioTrack>("_track").Path == audio, "open attached audio after selection");
            var manual = new MediaComponents(LocalMedia.Root, external, _ => { }, environment: _ => null);
            await manual.Scan();
            Check(manual.Ready(MediaFeature.All), "manual preference on subsequent launch");
            var fallback = new MediaComponents(LocalMedia.Root, executable, _ => { },
                environment: key => key == "MAIFORGE_FFMPEG" ? external : null);
            await fallback.Scan();
            Check(fallback.Active?.Source == ToolSource.Environment && fallback.Message != null, "stale path fallback");
            using (var buildVideo = tools.Tool.Start(["-v", "error", "-nostdin", "-f", "lavfi", "-i",
                "color=c=navy:size=320x180:duration=0.5", "-c:v", "libx264", video]))
            {
                await buildVideo.WaitForExitAsync();
                Check(buildVideo.ExitCode == 0, "video fixture");
            }
            await Forget();
            choose(video);
            await ProvideLocal(Call("BackgroundVideo"));
            var preview = Field<Artwork>("_art").Video!;
            await Until(() => preview.Current != null, "preview decodes after selection");
            await Forget();
            string mp4 = Path.Combine(root, "movie.mp4");
            await ProvideLocal(ExportAndWait(w, mp4, new(ExportKind.Mp4, 320, 180, 10)));
            Check(new FileInfo(mp4).Length > 0, "MP4 destination kept");
            await Forget();
            string adxFile = Path.Combine(root, "resume.adx");
            await ProvideLocal(ExportAndWait(w, adxFile, new(ExportKind.Adx)));
            using (var archive = ZipFile.OpenRead(adxFile))
                Check(archive.GetEntry("track.ogg") != null && archive.GetEntry("pv.mp4") != null, "ADX resumed transcode");
            Check(File.Exists(external) && !File.Exists(executable), "never overwritten user-specified tool");
            await Forget();
            var saved = Path.Combine(root, "without-decoder");
            await Call("WriteProject", saved);
            Check(Field<string>("_pendingVideo") == Path.Combine(saved, "pv.mp4") && File.Exists(Path.Combine(saved, "pv.mp4")),
                "save-as after losing FFmpeg preserves the video");
            await tools.Select(external);
            await Call("OpenFile", song);
            await preview.Completion;
            var reopenedVideo = Field<Artwork>("_art").Video!;
            Field<Artwork>("_art").SetVideo(null);
            await reopenedVideo.Completion;
            var wizard = Call("SetupWizard");
            await Press("下一步");
            await Page("setup-ready");
            await Press("下一步");
            await Press("进入编辑器");
            await wizard;
            Check(StudioSettings.Load().SetupComplete && StudioSettings.Load().FfmpegPath == external,
                "wizard preserves manual selection");
            File.Delete(external);
            // Closing an editor with an in-flight installer cancels the transfer before exit.
            await Forget();
            downloads.Stall = true;
            var inFlight = tools.Install();
            await Until(() => tools.Progress != null, "background download on close");
            w.Close();
            await Until(() => !w.IsVisible, "window closes after stopping the installer");
            await inFlight;
            Check(!tools.Busy && !File.Exists(executable), "close cleanup");
        }
        else
        {
            Dismiss();
            try { await import; throw new Exception("canceled import resumed"); } catch (OperationCanceledException) { }
        }
        await Until(() => !tools.Busy, "clean shutdown");
        typeof(MainWindow).GetField("_closeAllowed", flags)!.SetValue(w, true);
        if (w.IsVisible) w.Close();
        if (File.Exists(tools.Target)) File.Delete(tools.Target);
        Console.WriteLine("Setup, language, skip, help, offline media and cancellation OK");
        Console.WriteLine(downloads.Fixture == null
            ? "Simulated offline failure OK. Cached installer checks skipped."
            : "Cached package, integrity checks, retries, resume, media operations and close cleanup OK");
    }
}
