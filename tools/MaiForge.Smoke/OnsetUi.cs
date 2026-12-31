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
            for (int i = 0; i < 500 && (Get<object?>("_onsetJob") != null || Get<object?>("_stemJob") != null); i++)
                await Task.Delay(35);
            Check(Get<object?>("_onsetJob") == null && Get<object?>("_stemJob") == null &&
                Get<string?>("_onsetFailure") == null, "load " + Get<string?>("_onsetFailure"));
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
        T Tagged<T>(string tag) where T : Control => root.GetVisualDescendants().OfType<T>().Single(c => (string?)c.Tag == "onset-" + tag);
        void Choose(string tag, int i)
        {
            var b = (ToggleButton)Tagged<Grid>(tag).Children[i];
            b.IsChecked = true;
            Click(b);
        }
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
        Choose("listen", 2);
        Check(session.Solo == session.Selected!.Minus && session.Source == 3 && Get<double>("_seconds") == 4, "independent mix");
        if (TopLevel.GetTopLevel(root) is { } top && top.Bounds.Width > 0)
        {
            using var bmp = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(top.Bounds.Width * scale),
                (int)Math.Ceiling(top.Bounds.Height * scale)), new Vector(96 * scale, 96 * scale));
            bmp.Render(top);
            bmp.Save("artifacts/ui-check/onset-controls.png", new PngBitmapEncoderOptions());
        }
        Choose("listen", 0);
        Check(session.Solo == null && Get<AudioTrack>("_track") == audio, "restore playback");
        var show = Tagged<CheckBox>("show");
        show.IsChecked = false;
        Click(show);
        Check(Get<RhythmPulse[]>("_suggestions").Length == 0 && Get<List<double>>("_marks").Count == 1, "hide while retaining marks");
        show.IsChecked = true;
        Click(show);
        flyout.Hide();
        await Ready();
        var old = Get<RhythmPulse[]>("_suggestions");
        Check(old.Length > 0 && Get<AudioTrack>("_track") == audio, "restore from cache");
        if (inputs.Length == 3)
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
                Click(Tagged<Button>("import"));
                await Ready();
                Check(session.Stems.Count == 2 && session.Solo?.Path == file && session.Solo.Pcm.SequenceEqual(stem.Pcm)
                    && Get<AudioTrack>("_track") == audio, "import aligned audio without changing music");
                Get<Flyout?>("_onsetPopup")?.Hide();
            }
            finally { File.Delete(file); }
        }
        Call("ResetSong", new SimaiDocumentEditor(SimaiDocument.Parse(chart)), null, "New", Pulses(150, .12), null);
        Call("ResetSong", new SimaiDocumentEditor(SimaiDocument.Parse(chart)), null, "Blank", null, null);
        await Ready();
        Check(!menu.IsVisible && Get<RhythmPulse[]>("_suggestions").Length == 0 && Get<OnsetSession?>("_onsets") == null,
            "discard stale results");
        if (inputs.Length == 3)
        {
            var tool = Get<MediaComponents>("_components").Tool;
            var song = await AudioTrack.Load(inputs[1], tool);
            var doc = SimaiDocument.FromBytes(File.ReadAllBytes(inputs[2]));
            var original = new SimaiDocumentEditor(doc);
            Call("ResetSong", original, null, "Test", song, null);
            if (doc.Difficulties.FirstOrDefault(d => d.Level == "14.9") is { } level) Call("SelectDifficulty", level.Id);
            await Ready();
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
