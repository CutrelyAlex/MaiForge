// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MaiForge.Core;
using MaiForge.Desktop;
using MaiForge.Simai;

internal partial class Program
{
    private static async Task CheckOnsetUi(MainWindow w, Action<string, double> snapshot, double scale, string[] inputs, Action<string> pick)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        T Get<T>(string name) => (T)typeof(MainWindow).GetField(name, flags)!.GetValue(w)!;
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(w, args);
        static void Check(bool pass, string label) { if (!pass) throw new Exception("Onset UI: " + label); }
        async Task Ready()
        {
            bool Pending() => Get<bool>("_busy") || Get<object?>("_onsetJob") != null || Get<object?>("_stemJob") != null;
            for (int i = 0; i < 900 && Pending(); i++)
                await Task.Delay(35);
            string? error = Get<string?>("_stemError") ?? Get<string?>("_onsetFailure");
            Check(!Pending() && error == null, "load " + error);
            await Task.Delay(90);
        }
        var timeline = w.FindControl<Control>("Timeline")!;
        var menu = w.FindControl<Button>("OnsetMenu")!;
        void Press(Point point, bool right)
        {
            var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
            Point p = timeline.TranslatePoint(point, w)!.Value;
            var props = new PointerPointProperties(right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton,
                right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed);
            timeline.RaiseEvent(new PointerPressedEventArgs(timeline, pointer, w, p, 0, props, 0, 1));
            timeline.RaiseEvent(new PointerReleasedEventArgs(timeline, pointer, w, p, 1,
                new PointerPointProperties(0, right ? PointerUpdateKind.RightButtonReleased : PointerUpdateKind.LeftButtonReleased),
                0, right ? MouseButton.Right : MouseButton.Left));
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var audio = Pulses(600, .235, 8);
        const string chart = "&title=Test\n&inote_5=(150){16}1,2,,E";
        var editor = new SimaiDocumentEditor(SimaiDocument.Parse(chart));
        Call("ResetSong", editor, null, "Test", audio, null);
        await Ready();
        void CheckIdle(string reason) => Check(Get<OnsetSession>("_onsets").RegularVisible == null &&
            Get<object?>("_onsetJob") == null && Get<object?>("_onsetCurve") == null &&
            Get<RhythmPulse[]>("_suggestions").Length == 0, reason);
        async Task Analyze()
        {
            Click(menu);
            await Task.Delay(140);
            var popup = Get<Flyout>("_onsetPopup");
            var content = (Control)popup.Content!;
            var trigger = content.GetVisualDescendants().OfType<Button>().Single(c => (string?)c.Tag == "onset-analyze");
            Check(trigger.IsEffectivelyVisible, "manual analysis available");
            CheckIdle("opening the menu does not analyze");
            Click(trigger);
            await Ready();
            Check(!trigger.IsVisible, "analyze once per recording");
            popup.Hide();
            await Task.Delay(120);
        }
        CheckIdle("new recording starts idle");
        Call("ResetLayoutNow");
        CheckIdle("layout reset stays idle");
        snapshot("onset-idle", scale);
        await Analyze();
        var pulses = Get<RhythmPulse[]>("_suggestions");
        Check(menu.IsVisible && pulses.Length == 40 && !editor.IsDirty && Get<List<double>>("_marks").Count == 0, "advisory only");
        Check(menu.Content is StackPanel glyph && glyph.Children.OfType<Avalonia.Controls.Shapes.Path>()
            .Count(p => p.Data != null && p.Stroke != null) == 2 && ToolTip.GetTip(menu) is string { Length: > 0 },
            "waveform icon, dropdown and accessible hint");
        snapshot("onset-timeline", scale);
        var visible = Get<List<(float X, RhythmPulse Point)>>("_visibleOnsets");
        var target = visible[2];
        Press(new(target.X, 25), false);
        Check(Get<double>("_seconds") == target.Point.Seconds, "unsnapped seek");
        Press(new(target.X, 25), true);
        Press(new(target.X, 25), true);
        Check(Get<List<double>>("_marks").SequenceEqual([target.Point.Seconds]) && editor.Document.Text == chart, "exact mark once");
        Call("Seek", 1d, true);
        Call("SetLoop", true);
        Call("Seek", 4d, true);
        Call("SetLoop", false);
        Click(menu);
        await Task.Delay(160);
        var flyout = Get<Flyout>("_onsetPopup");
        var root = (Control)flyout.Content!;
        void PopupShot(string name)
        {
            if (TopLevel.GetTopLevel(root) is not { } top || top.Bounds.Width <= 0) return;
            using var bmp = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(top.Bounds.Width * scale),
                (int)Math.Ceiling(top.Bounds.Height * scale)), new Vector(96 * scale, 96 * scale));
            bmp.Render(top);
            bmp.Save($"artifacts/ui-check/{name}.png", new PngBitmapEncoderOptions());
        }
        T Tagged<T>(string tag) where T : Control => root.GetVisualDescendants().OfType<T>().Single(c => (string?)c.Tag == "onset-" + tag);
        void Choose(string tag, int i)
        {
            var b = (ToggleButton)Tagged<Grid>(tag).Children[i];
            b.IsChecked = true;
            Click(b);
        }
        Check(!Tagged<Grid>("local").IsEffectivelyVisible && Tagged<Button>("separate").IsEffectivelyVisible, "compact controls");
        PopupShot("onset-compact");
        Click(Tagged<Button>("more"));
        Choose("local", 3);
        var dense = Get<RhythmPulse[]>("_suggestions");
        bool Outside(RhythmPulse p) => p.Seconds < 1 || p.Seconds >= 4;
        Check(dense.Where(Outside).SequenceEqual(pulses.Where(Outside)) && dense.Count(p => !Outside(p)) == 24, "A/B density isolation");
        Click(Tagged<Button>("extract"));
        await Ready();
        var session = Get<OnsetSession>("_onsets");
        Check(session.Selected is { Extracted: true } && session.Listen == 1 && session.Solo != audio, "extract and solo");
        Choose("source", 3);
        await Ready();
        var subtract = Tagged<CheckBox>("subtract");
        subtract.IsChecked = true;
        Click(subtract);
        Check(session.Solo == session.Selected!.Minus && session.Source == 3 && Get<double>("_seconds") == 4, "independent mix");
        await Task.Delay(100);
        PopupShot("onset-controls");
        Choose("listen", 0);
        Check(session.Solo == null && Get<AudioTrack>("_track") == audio, "restore playback");
        var show = Tagged<CheckBox>("show");
        show.IsChecked = false;
        Click(show);
        Check(Get<RhythmPulse[]>("_suggestions").Length == 0 && Get<List<double>>("_marks").Count == 1, "hide while retaining marks");
        show.IsChecked = true;
        Click(show);
        Click(Tagged<Button>("separate"));
        await Task.Delay(220);
        Check(w.GetVisualDescendants().OfType<Button>().Any(b => (string?)b.Tag == "install-Demucs" && b.IsEffectivelyVisible),
            "missing model links to audio components");
        snapshot("onset-components", scale);
        Get<Action>("_dismiss")();
        await Task.Delay(180);
        await Ready();
        var old = Get<RhythmPulse[]>("_suggestions");
        Check(old.Length > 0 && Get<AudioTrack>("_track") == audio, "restore from cache");
        session.DrumHits = [new RhythmPulse(.1, .7)];
        Call("ActivateAudioModel", AudioModel.Dettato);
        Check(session.ShowDrums && Get<RhythmPulse[]>("_suggestions") == session.DrumHits, "drum view");
        Call("ActivateAudioModel", AudioModel.Dettato);
        await Ready();
        Check(Get<RhythmPulse[]>("_suggestions").SequenceEqual(old), "restore explicitly requested onsets");
        session.DrumHits = null;
        if (inputs.Length >= 3)
        {
            var components = Get<MediaComponents>("_components");
            await components.Select(Path.GetFullPath(inputs[0]));
            Check(components.Ready(MediaFeature.Audio), "local decoder");
            string file = Path.GetFullPath($"artifacts/ui-check/onset-{Guid.NewGuid():N}.wav");
            try
            {
                var stem = Pulses(150, .345, 8);
                Transport.WriteMix(file, stem, editor.Document.Difficulties[0], 8, ExportRange.Original, default);
                pick(file);
                Click(menu);
                await Task.Delay(100);
                root = (Control)Get<Flyout>("_onsetPopup").Content!;
                Click(Tagged<Button>("more"));
                Click(Tagged<Button>("import"));
                await Ready();
                Check(session.Stems.Count == 2 && session.Solo?.Path == file && session.Solo.Pcm.SequenceEqual(stem.Pcm)
                    && Get<AudioTrack>("_track") == audio, "import aligned audio without changing music");
                root = (Control)Get<Flyout>("_onsetPopup").Content!;
                Choose("listen", 1);
                await Ready();
                var blend = await session.Analyze(default);
                Check(session.Source == 3 && Get<RhythmPulse[]>("_suggestions").SequenceEqual(
                    blend.Select(0, 8, 5).Where(Outside).Concat(blend.Select(1, 4, 8)).OrderBy(p => p.Seconds)),
                    "switching stems refreshes blended onsets");
                Get<Flyout?>("_onsetPopup")?.Hide();
            }
            finally { File.Delete(file); }
        }
        Call("ResetSong", new SimaiDocumentEditor(SimaiDocument.Parse(chart)), null, "New", Pulses(150, .12), null);
        CheckIdle("switching recordings forgets analysis");
        Get<OnsetSession>("_onsets").DrumHits = [new RhythmPulse(.1, .7)];
        Call("ActivateAudioModel", AudioModel.Dettato);
        Call("ActivateAudioModel", AudioModel.Dettato);
        CheckIdle("drum toggle does not start regular analysis");
        Call("ResetSong", new SimaiDocumentEditor(SimaiDocument.Parse(chart)), null, "Blank", null, null);
        await Ready();
        Check(!menu.IsVisible && Get<RhythmPulse[]>("_suggestions").Length == 0 && Get<OnsetSession?>("_onsets") == null,
            "discard stale results");
        if (inputs.Length >= 3)
        {
            var tool = Get<MediaComponents>("_components").Tool;
            var song = await AudioTrack.Load(inputs[1], tool);
            var doc = SimaiDocument.FromBytes(File.ReadAllBytes(inputs[2]));
            if (inputs.Length == 6)
            {
                // Simulate installed files only inside the disposable settings directory.
                var ai = Get<AudioAi>("_audioAi");
                var sample = await AudioTrack.Load(inputs[1], tool, maxSeconds: 12);
                Call("ResetSong", new SimaiDocumentEditor(doc), null, "Test", sample, null);
                await Ready();
                try
                {
                    foreach (var id in Enum.GetValues<AudioModel>())
                    {
                        Directory.CreateDirectory(ai.Folder(id));
                        foreach (var item in ai.Models[id])
                            File.Copy(id == AudioModel.Demucs ? inputs[4] : Path.Combine(inputs[5], item.Entry),
                                Path.Combine(ai.Folder(id), item.Entry));
                    }
                    Click(menu);
                    await Task.Delay(130);
                    root = (Control)Get<Flyout>("_onsetPopup").Content!;
                    session = Get<OnsetSession>("_onsets");
                    Click(Tagged<Button>("separate"));
                    await Ready();
                    Check(session.Stems.Count == 4 && session.Selected?.Kind == OnsetSession.Part.Drums, "Demucs solo");
                    Choose("listen", 2);
                    await Ready();
                    Check(session.Selected?.Kind == OnsetSession.Part.Bass && session.Solo == session.Selected.Audio, "bass solo");
                    CheckIdle("separation and stem switch stay idle");
                    var ordinary = Get<RhythmPulse[]>("_suggestions");
                    Click(Tagged<ToggleButton>("drums"));
                    await Ready();
                    Check(session.ShowDrums && session.DrumHits?.Length > 0 &&
                        Get<RhythmPulse[]>("_suggestions") == session.DrumHits && Get<List<double>>("_marks").Count == 0,
                        "Dettato hit view, independent monitoring, no automatic edits");
                    PopupShot("onset-ai");
                    Click(Tagged<ToggleButton>("drums"));
                    await Ready();
                    Check(!session.ShowDrums && Get<RhythmPulse[]>("_suggestions").SequenceEqual(ordinary), "restore onsets");
                    Get<Flyout>("_onsetPopup").Hide();
                }
                finally
                {
                    foreach (var id in Enum.GetValues<AudioModel>())
                        foreach (var item in ai.Models[id]) File.Delete(Path.Combine(ai.Folder(id), item.Entry));
                }
            }
            var original = new SimaiDocumentEditor(doc);
            Call("ResetSong", original, null, "Test", song, null);
            if (doc.Difficulties.FirstOrDefault(d => d.Level == "14.9") is { } level) Call("SelectDifficulty", level.Id);
            await Ready();
            await Analyze();
            Call("Seek", 103d, true);
            Call("SetLoop", true);
            Call("Seek", 115d, true);
            Call("SetLoop", false);
            Call("Seek", 104d, true);
            await Task.Delay(160);
            snapshot("onset-example", scale);
            Check(!original.IsDirty && Get<RhythmPulse[]>("_suggestions").Length > 500, "sample audio");
        }
        Console.WriteLine("Onset UI OK: markers, seek, A/B density, solo, subtract, fusion, hide, original and cancellation");
    }
}
