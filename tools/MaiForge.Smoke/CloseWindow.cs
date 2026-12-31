// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using MaiForge.Desktop;
using MaiForge.Simai;

internal partial class Program
{
    private static async Task CheckClose(MainWindow window, Action<string> pick, Func<PickerOptions?> request)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Call(string name, params object[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        T Get<T>(string name) => (T)typeof(MainWindow).GetField(name, flags)!.GetValue(window)!;
        T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
        var modal = Find<Panel>("ModalLayer");
        var layout = Find<Panel>("Layout");
        var code = Find<AvaloniaEdit.TextEditor>("Code");
        void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception($"Close: {reason} ({Find<TextBlock>("Status").Text})");
        }
        async Task Until(Func<bool> ready, string reason)
        {
            for (int i = 0; !ready() && i < 200; i++) await Task.Delay(15);
            Check(ready(), reason);
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Choose(string text) => Click(modal.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text));
        async Task Ask(bool native = false)
        {
            if (native || OperatingSystem.IsMacOS()) window.Close();
            else Click(Find<Button>("CloseWindow"));
            Check(window.IsVisible, "closed without asking");
            await Until(() => modal.IsVisible, "missing save prompt");
            window.UpdateLayout();
            Check(!layout.IsEffectivelyEnabled && modal.Children.Count == 1 &&
                modal.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "有未保存的修改"), "modal blocks workspace");
        }
        async Task Back()
        {
            await Until(() => !Get<bool>("_busy"), "close did not cancel");
            Check(window.IsVisible && layout.IsEnabled && !modal.IsVisible, "editor not restored");
        }
        TextBox[] Form()
        {
            Call("SelectTab", 2);
            window.UpdateLayout();
            return Find<StackPanel>("Inspector").GetVisualDescendants().OfType<TextBox>()
                .Where(box => box.FindAncestorOfType<ComboBox>() == null).ToArray();
        }
        var title = Form().First();
        Check(title.Focus(), "focus title");
        title.Text = "Close test";
        await Ask();
        Choose("取消");
        await Back();
        Check(Get<SimaiDocumentEditor>("_editor").Document.Metadata.Title == "Close test", "last field was lost");
        await Ask(true);
        Choose("保存");
        await Back();
        Check(request() is FolderPickerOpenOptions, "unbound save should ask for a folder");
        Call("History", false);
        var root = Directory.CreateTempSubdirectory("MaiForge-Close-");
        try
        {
            var file = Path.Combine(root.FullName, "maidata.txt");
            const string original = "&title=demo\n&inote_5=(150){4}1,E\n";
            await File.WriteAllTextAsync(file, original);
            pick(root.FullName);
            await (Task)Call("OpenFolder")!;
            var bpm = Form().Last();
            bpm.Text = "176";
            await Ask();
            Choose("取消");
            await Back();
            Check(bpm.Text == "176" && !Get<MaiForgeProjectSession>("_session").IsDirty, "cancel applied timing");
            bpm.Text = "-1";
            await Ask();
            Choose("保存");
            await Back();
            Check(bpm.Text == "-1" && await File.ReadAllTextAsync(file) == original, "invalid timing must block exit");
            bpm.Text = "150";
            code.TextArea.Focus();
            code.Text = "(150){4}3h[,E";
            await Ask();
            Choose("保存");
            await Back();
            Check(await File.ReadAllTextAsync(file) == original && code.Text.Contains("3h["), "invalid draft lost");
            code.Text = "(150){4}3,E";
            await Ask(true);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await Back();
            const string external = "&title=external\n&inote_5=(150){4}5,E\n";
            await File.WriteAllTextAsync(file, external);
            await Ask();
            Choose("保存");
            await Back();
            Check(await File.ReadAllTextAsync(file) == external && code.Text.Contains("3,E"), "failed save lost edits");
            await File.WriteAllTextAsync(file, original);
            Form().Last().Text = "176";
            await Ask();
            Choose("保存");
            await Until(() => !window.IsVisible, "saved project did not close");
            Check((await File.ReadAllTextAsync(file)).Contains("(176){4}3,E"), "latest notes or timing not saved");

            foreach (bool discard in new[] { false, true })
            {
                var other = new MainWindow(_ => Task.FromResult<string?>(null))
                {
                    Position = window.Position, WindowStartupLocation = WindowStartupLocation.Manual,
                    ShowActivated = false, ShowInTaskbar = false
                };
                other.Show();
                if (discard)
                {
                    typeof(MainWindow).GetMethod("HideLibrary", flags)!.Invoke(other, null);
                    other.FindControl<AvaloniaEdit.TextEditor>("Code")!.Text = "(120){4}8,E";
                }
                other.Close();
                var layer = other.FindControl<Panel>("ModalLayer")!;
                if (discard)
                {
                    await Until(() => layer.IsVisible, "missing discard choice");
                    other.UpdateLayout();
                    Click(layer.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "放弃修改"));
                }
                await Until(() => !other.IsVisible, "clean or discarded project did not close");
            }
        }
        finally { root.Delete(true); }
        Console.WriteLine("Close OK: focused field, timing, modal cancel, folder cancel, invalid draft, external conflict, save, discard and clean exit");
    }
}
