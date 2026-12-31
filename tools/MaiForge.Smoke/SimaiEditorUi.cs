// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using MaiForge.Core;
using MaiForge.Desktop;
using MaiForge.Simai;

internal partial class Program
{
    private static async Task CheckSimaiUi(MainWindow w, Action<string> capture, IEnumerable<string> samples)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        T Get<T>(string field) => (T)typeof(MainWindow).GetField(field, flags)!.GetValue(w)!;
        object? Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(w, args);
        T Find<T>(string name) where T : Control => w.FindControl<T>(name)!;
        var code = Find<AvaloniaEdit.TextEditor>("Code");
        void Require(bool ok, string reason)
        {
            if (!ok) throw new Exception($"Simai: {reason} / {Find<TextBlock>("Status").Text} / caret={code.CaretOffset} / {code.Text}");
        }
        void Reset(string body, bool alpha = false)
        {
            var editor = new SimaiDocumentEditor(SimaiDocument.Parse("&inote_5=" + body, majdataAlpha: alpha));
            Call("ResetSong", editor, null, "Simai", null, null);
            code.TextArea.Focus();
            w.UpdateLayout();
        }
        void Send(Key key, KeyModifiers mods = 0)
        {
            var ev = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods };
            w.RaiseEvent(ev);
            Require(ev.Handled, "unhandled " + key);
        }
        var primary = ShortcutMap.Primary;
        string Normalize(string text) => SimaiTyping.Scan(text, default, true, true).Text;
        Require(Normalize("（１２０）｛８｝１，２，|| 全角，３\n４，") == "(120){8}1,2,|| 全角，３\n4,", "normalize comments");
        Require(Normalize("＜ＴＥＸＴ＊（“字幕，２！”，２）＞１，") == "<TEXT*(\"字幕，２！\",2)>1,", "quoted content");
        Require(Normalize("＜ＡＵＤＩＯ＊（Ｔｒｕｅ，音声１.ogg）＞１，") == "<AUDIO*(True,音声１.ogg)>1,", "media file");
        Require(Normalize("１～【画像２.png】，｜＊例，\n２＊*|３，") == "1~[画像２.png],|*例，\n２＊*|3,", "images and block comments");
        Require(SimaiTyping.Suggest("1-5[4:1]*", 9, ',', default, false, 150, "{4}", x => x)?.Items.Count > 2, "branches");
        Require(SimaiTyping.Suggest("<BRI", 4, ',', default, false, 150, "{4}", x => x) == null, "standard mode");
        var modal = Find<Grid>("ModalLayer");
        var settings = (Task)Call("ShowPreferences", 6)!;
        await Task.Delay(135);
        var checks = modal.GetVisualDescendants().OfType<CheckBox>().ToArray();
        CheckBox Check(string tag) => checks.Single(c => c.Tag as string == "simai-" + tag);
        Require(Check("complete").IsChecked == true && Check("confirm").IsChecked == true &&
            Check("guides").IsChecked == false, "default Simai options");
        Check("guides").IsChecked = true;
        capture("simai-preferences");
        Get<Action>("_acceptSheet")();
        await settings;
        Require(StudioSettings.Load().BeatGuides, "guides persisted");
        var preferences = Get<StudioSettings>("_settings");
        Call("Persist", preferences with { ConvertSimaiInput = false, CompleteSimai = false });
        Reset("(120){4}1,E");
        code.Select(8, 0);
        code.TextArea.PerformTextInput("１，");
        code.TextArea.PerformTextInput("[");
        Require(code.Text.Contains("１，[1") && Get<Popup?>("_completion")?.IsOpen != true, "keep input and disable completion");
        Call("FlushText");
        Call("Persist", preferences);
        const string simple = "(150){16}1,,,,2,,,,3,,,,4,,,,E";
        Reset(simple);
        code.Select(9, 5);
        Call("UpdateCaret");
        Require(Find<TextBlock>("BeatStatus").Text!.Contains("0.4 s"), "selected duration");
        var format = (Task)Call("FormatBody", true)!;
        await Task.Delay(100);
        modal.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "skip-simplify").IsChecked = true;
        Get<Action>("_acceptSheet")();
        await format;
        Require(StudioSettings.Load().SkipSimplifyPrompt && code.Text.Contains("{4}\n1,2,3,4,"), "simplify");
        Call("History", false);
        Require(code.Text == simple, "undo simplify");
        await (Task)Call("FormatBody", false)!;
        Require(code.Text.Contains("1,,,, 2,,,,"), "layout");
        Reset("(120){4}1,2,3,E");
        code.Select(8, 0);
        code.TextArea.PerformTextInput("１ｈ");
        code.TextArea.PerformTextInput("【");
        await Task.Delay(80);
        Require(Get<Popup?>("_completion")?.IsOpen == true, "duration popup / focus=" + code.IsKeyboardFocusWithin);
        Send(Key.Tab);
        Require(code.Text.Contains("1h[4:1]1"), "Tab completion");
        code.TextArea.PerformTextInput("，");
        code.TextArea.PerformTextInput("|| 注释，");
        Require(code.Text.Contains("1h[4:1],|| 注释，"), "fullwidth input and comments");
        Call("FlushText");
        Reset("(120){4},E");
        code.Select(8, 0);
        code.TextArea.PerformTextInput("1-");
        code.TextArea.PerformTextInput("5");
        await Task.Delay(65);
        Send(Key.Tab);
        Require(code.Text == "(120){4}1-5[4:1],E", "automatic duration");
        Call("FlushText");
        Reset("(120){4}1,2,3,E", true);
        code.Select(8, 0);
        foreach (char c in "<BRI") code.TextArea.PerformTextInput(c.ToString());
        await Task.Delay(80);
        Require(Get<Popup?>("_completion")?.IsOpen == true, "Alpha command popup");
        Send(Key.Tab);
        Require(code.Text.Contains("<BRIGHTNESS*") && code.SelectionLength > 0, "Alpha command parameters");
        Call("FlushText");
        Require(Find<TextBlock>("Syntax").Text!.Contains("正常"), "accepted Alpha syntax");
        Reset("(150){8}\r\n1,,2,,3,,4,,\r\n5,,6,,7,,8,,\r\nE");
        code.Select(10, 0);
        Send(Key.OemQuestion, primary);
        Require(code.Text.Contains("\r\n|| 1,,"), "comment");
        Send(Key.OemQuestion, primary);
        Send(Key.Down, KeyModifiers.Alt);
        Require(code.Text.Contains("8,,\r\n1,,"), "move block down");
        Send(Key.Up, KeyModifiers.Shift | KeyModifiers.Alt);
        Require(code.Text.Contains("4,,\r\n1,,"), "duplicate");
        Send(Key.K, primary | KeyModifiers.Shift);
        Require(!code.Text.Contains("4,,\r\n1,,"), "delete line");
        Call("FlushText");
        Send(Key.G, primary);
        var query = Get<TextBox>("_findText");
        query.Text = "2";
        Get<ToggleButton>("_jumpBar").IsChecked = true;
        Send(Key.Enter);
        Require(code.CaretOffset == code.Text.IndexOf("1,,", StringComparison.Ordinal), "bar 2");
        code.Select(0, 0);
        Send(Key.H, primary);
        query.Text = "([13]),";
        Get<ToggleButton>("_matchRegex").IsChecked = true;
        Get<TextBox>("_replacement").Text = "$1b,";
        await Task.Delay(210);
        Require(Get<TextBlock>("_findCount").Text!.Contains("/ 2"), "regex matches");
        Call("ReplaceMatches", true);
        Require(code.Text.Contains("1b,,2,,3b,,"), "replace all groups");
        Call("History", false);
        Require(!code.Text.Contains("1b,"), "single undo");
        Call("CloseSearch", true);
        Reset("(150){8}\n1,,2,,3,,4,,\n@*{8}1,,2,,3,,4,,*@\n1h[4:1],,2,,3,,4,,\nE", true);
        Call("SetLayerScope", new[] { 1 });
        Send(Key.H, primary);
        Get<ToggleButton>("_matchRegex").IsChecked = false;
        query.Text = "1";
        Get<TextBox>("_replacement").Text = "8";
        await Task.Delay(240);
        capture("simai-search");
        Call("ReplaceMatches", true);
        Require(code.Text.Contains("@*{8}8,,") && code.Text.StartsWith("(150){8}\n1,,") && code.Text.Contains("1h[4:1]"), "layer isolation");
        Call("CloseSearch", true);
        Call("SetLayerScope", (object?)null);
        code.Select(code.Text.IndexOf("1h", StringComparison.Ordinal), 7);
        Send(Key.F, primary);
        Get<ToggleButton>("_matchSelection").IsChecked = true;
        Get<ToggleButton>("_matchNotes").IsChecked = true;
        query.Text = "Hold";
        await Task.Delay(210);
        Require(code.SelectedText == "1h[4:1]", "type in selection");
        Call("CloseSearch", true);
        Reset("(120){4}1,2,3,E");
        code.Select(8, 0);
        Send(Key.F, primary);
        Get<ToggleButton>("_matchNotes").IsChecked = false;
        query.Text = "3";
        await Task.Delay(170);
        code.TextArea.Focus();
        code.Select(8, 0);
        code.TextArea.PerformTextInput("4,");
        await Task.Delay(390);
        Require(code.CaretOffset == 10 && code.SelectionLength == 0, "typing with search open");
        code.TextArea.PerformTextInput("bad");
        Call("FlushText");
        Send(Key.H, primary);
        query.Text = "bad";
        Get<TextBox>("_replacement").Text = "";
        await Task.Delay(200);
        Call("ReplaceMatches", true);
        Require(code.Text == "(120){4}4,1,2,3,E" && Find<TextBlock>("Syntax").Text!.Contains("正常"), "fix invalid draft using find");
        Call("CloseSearch", true);
        Reset("(120){4}1,2,E");
        foreach (string language in new[] { "en-US", "ja-JP", "zh-CN" })
        {
            Call("ChangeLanguage", language);
            Require(Get<TextBox>("_findText").PlaceholderText == Messages.Tr("查找"), "localized search");
            Require(ToolTip.GetTip(Find<Button>("FormatSimai")) as string == Messages.Tr("谱面整理"), "localized format button");
            if (language != "zh-CN") Require(Messages.Tr("操作设置") != "操作设置" &&
                !Find<TextBlock>("BeatStatus").Text!.Contains("小节"), "localized status");
        }
        // Check the compact toolbar and status on the regular practice chart as well.
        await (Task)Call("Practice")!;
        await Task.Delay(80);
        capture("simai-editor");
        Console.WriteLine("Simai input, settings, completion, undo, line editing, search and scope OK");
        foreach (string path in samples)
        {
            var doc = SimaiDocument.FromBytes(File.ReadAllBytes(path));
            foreach (var c in doc.Difficulties.Where(c => c.Notes.Count > 0))
            {
                var next = SimaiFormat.Arrange(doc, c.Id, TimeSignature.CommonTime, true);
                var again = SimaiFormat.Arrange(next, c.Id, TimeSignature.CommonTime, true);
                Require(next.Text == again.Text, $"format twice {path} / {c.Id}");
                Console.WriteLine($"{doc.Metadata.Title} / {c.Id} / {c.Notes.Count} notes OK");
            }
        }
    }
}
