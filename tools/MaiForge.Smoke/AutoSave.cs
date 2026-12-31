// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MaiForge.Desktop;
using MaiForge.Simai;
using System.Reflection;

internal partial class Program
{
    private static async Task CheckAutoSave(MainWindow window, Action<string> pick, Func<PickerOptions?> request, Action snapshot)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        T Get<T>(string name) => (T)window.GetType().GetField(name, flags)!.GetValue(window)!;
        Task Call(string name) => (Task)window.GetType().GetMethod(name, flags)!.Invoke(window, null)!;
        T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
        var modal = Find<Panel>("ModalLayer");
        var timer = Get<DispatcherTimer>("_autosave");
        void Check(bool test, string reason)
        {
            if (!test) throw new Exception(reason + " " + Find<TextBlock>("Status").Text);
        }
        T Setting<T>(string tag) where T : Control => modal.GetVisualDescendants().OfType<T>().Single(c => c.Tag as string == tag);
        var root = Directory.CreateTempSubdirectory("MaiForge-AutoSave-");
        try
        {
            await Call("AutoSaveProject");
            Check(!timer.IsEnabled && request() == null, "unbound should not prompt");
            var file = Path.Combine(root.FullName, "maidata.txt");
            var history = Path.Combine(root.FullName, "auto-saves");
            var draft = Path.Combine(root.FullName, ".maiforge", "recovery.json");
            const string text = "&title=demo\n&inote_5=(150){4}1,E\n";
            await File.WriteAllTextAsync(file, text);
            pick(root.FullName);
            await Call("OpenFolder");
            Find<Control>("Layout").IsEnabled = true;
            var session = Get<MaiForgeProjectSession>("_session");
            Check(timer.IsEnabled && timer.Interval == TimeSpan.FromMinutes(2), "default timer");
            var preferences = Call("StudioPreferences");
            await Task.Delay(100);
            var toggle = Setting<CheckBox>("auto-save");
            var minutes = Setting<TextBox>("auto-save-minutes");
            var keep = Setting<TextBox>("auto-save-history");
            Check(toggle.IsChecked == true && minutes.Text == "2" && keep.Text == "15", "default options");
            snapshot();
            void Apply() => Get<Action>("_acceptSheet")();
            foreach (string invalid in new[] { "1.5", "0", "1000", "" })
            {
                minutes.Text = invalid;
                Apply();
                Check(!preferences.IsCompleted && minutes.Classes.Contains("invalidValue"), "invalid interval");
            }
            minutes.Text = "999";
            foreach (string invalid in new[] { "1.5", "0", "101", "" })
            {
                keep.Text = invalid;
                Apply();
                Check(!preferences.IsCompleted && keep.Classes.Contains("invalidValue"), "invalid retention");
            }
            keep.Text = "100";
            Apply();
            await preferences;
            Check(timer.Interval == TimeSpan.FromMinutes(999) && StudioSettings.Load() is
                { AutoSaveEnabled: true, AutoSaveMinutes: 999, AutoSaveHistory: 100 }, "max and persistence");
            preferences = Call("StudioPreferences");
            await Task.Delay(65);
            Setting<CheckBox>("auto-save").IsChecked = false;
            Check(!Setting<TextBox>("auto-save-minutes").IsEffectivelyEnabled, "disabled fields");
            Apply();
            await preferences;
            var code = Find<AvaloniaEdit.TextEditor>("Code");
            code.Text = "(150){4}2,E\n";
            window.GetType().GetMethod("FlushText", flags)!.Invoke(window, null);
            await Call("AutoSaveProject");
            Check(!StudioSettings.Load().AutoSaveEnabled && !timer.IsEnabled && !Directory.Exists(history) &&
                await File.ReadAllTextAsync(file) == text, "disabled keeps original");
            preferences = Call("StudioPreferences");
            await Task.Delay(65);
            Setting<CheckBox>("auto-save").IsChecked = true;
            Setting<TextBox>("auto-save-minutes").Text = "1";
            Setting<TextBox>("auto-save-history").Text = "1";
            Apply();
            await preferences;
            Check(timer.IsEnabled && timer.Interval == TimeSpan.FromMinutes(1), "min timer");
            // Accelerate exactly one real timer callback.
            timer.Interval = TimeSpan.FromMilliseconds(50);
            for (int i = 0; i < 150 && session.IsDirty; ++i) await Task.Delay(20);
            await Get<Task>("_autoWrite");
            Check(!session.IsDirty && !modal.IsVisible && timer.Interval == TimeSpan.FromMinutes(1) &&
                (await File.ReadAllTextAsync(file)).Contains("2,E") &&
                await File.ReadAllTextAsync(Path.Combine(Directory.GetDirectories(history).Single(), "maidata.txt")) == text,
                "timer saved with history");
            code.Text = "(150){4}3h[,E";
            window.GetType().GetMethod("FlushText", flags)!.Invoke(window, null);
            await Call("AutoSaveProject");
            Check(File.Exists(draft) && session.IsDirty && (await File.ReadAllTextAsync(file)).Contains("2,E"),
                "invalid text remains a recovery draft");
            code.Text = "(150){4}3,E\n";
            window.GetType().GetMethod("FlushText", flags)!.Invoke(window, null);
            await Call("AutoSaveProject");
            Check(!File.Exists(draft) && !session.IsDirty && (await File.ReadAllTextAsync(file)).Contains("3,E") &&
                (await File.ReadAllTextAsync(Path.Combine(Directory.GetDirectories(history).Single(), "maidata.txt"))).Contains("2,E"),
                "new value and retention");
            preferences = Call("StudioPreferences");
            await Task.Delay(65);
            modal.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "settings-reset-page")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Apply();
            await preferences;
            Check(StudioSettings.Load() is { AutoSaveEnabled: true, AutoSaveMinutes: 2, AutoSaveHistory: 15 } &&
                timer.Interval == TimeSpan.FromMinutes(2), "restore defaults");
            Console.WriteLine("Auto-save timer, settings, validation, drafts, history and defaults OK");
        }
        finally { root.Delete(true); }
    }
}
