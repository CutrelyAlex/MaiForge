// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MaiForge.Desktop;
using MaiForge.Simai;

internal partial class Program
{
    private static async Task CheckLanguages(MainWindow window, Action<string, double> snapshot, double scale)
    {
        static void Require(bool ok, string reason)
        {
            if (!ok) throw new Exception("Language check: " + reason);
        }
        var en = InterfaceLanguage.Catalog("en-US");
        var ja = InterfaceLanguage.Catalog("ja-JP");
        Require(en.Keys.ToHashSet().SetEquals(ja.Keys), "catalog keys differ");
        static string Slots(string s) => string.Join(" ", Regex.Matches(s, @"\{\d+[^}]*\}").Select(m => m.Value).Order());
        foreach (var (key, translation) in en.Concat(ja))
        {
            Require(translation.Length > 0 && Slots(translation) == Slots(key), key);
            if (key.StartsWith('#')) Require(translation.StartsWith('#'), "menu group " + key);
        }
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Call(string method, params object[] args) => window.GetType().GetMethod(method, flags)!.Invoke(window, args);
        void ActionField(string field) => ((Action)window.GetType().GetField(field, flags)!.GetValue(window)!)();
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        var modal = Find<Grid>("ModalLayer");
        var code = Find<TextBox>("Code");
        var initialSize = window.Bounds.Size;
        var original = code.Text;
        var grid = Find<ComboBox>("GridSize");
        grid.SelectedIndex = 3;
        Call("SelectTab", 2);
        await Task.Delay(100);
        TextBox Title() => Find<StackPanel>("Inspector").GetVisualDescendants().OfType<TextBox>().First();
        const string unsaved = "工程 · Draft 日本語 {0}";
        Title().Text = unsaved;
        foreach (var (lang, next, edit, file) in new[]
        {
            ("zh-CN", "en-US", "Edit", "File"),
            ("en-US", "ja-JP", "編集", "ファイル"),
            ("ja-JP", "zh-CN", "制谱", "文件")
        })
        {
            var task = (Task)Call("StudioPreferences")!;
            await Task.Delay(140);
            var tabs = modal.GetVisualDescendants().OfType<TabControl>().Single();
            void CheckLabels()
            {
                foreach (var label in modal.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible))
                    Require(!label.TextLayout.TextLines.Any(line => line.HasCollapsed), $"truncated {lang} / {label.Text}");
            }
            CheckLabels();
            ToggleButton Language(string choice) => modal.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Tag as string == choice);
            Require(Language(lang).IsChecked == true, "initial choice " + lang);
            snapshot("settings-" + lang, scale);
            foreach (int index in new[] { 1, 2, 3, 0 })
            {
                tabs.SelectedIndex = index;
                await Task.Delay(110);
                CheckLabels();
                if (index > 0) snapshot($"settings-{lang}-{index}", scale);
                if (index == 1)
                {
                    var delay = modal.GetVisualDescendants().OfType<TextBox>().Single();
                    var buttons = modal.GetVisualDescendants().OfType<Button>();
                    var minus = buttons.Single(b => b.Content as string == "−");
                    var plus = buttons.Single(b => b.Content as string == "+");
                    plus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(delay.Text == "0.5", "increase delay");
                    delay.Text = "5";
                    Require(!plus.IsEnabled && minus.IsEnabled, "upper bound");
                    delay.Text = "0.1";
                    Require(!minus.IsEnabled && plus.IsEnabled, "lower bound");
                }
            }
            Language(next).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(Language(next).IsChecked == true && Language(lang).IsChecked == false && InterfaceLanguage.Current == lang, "pending language");
            ActionField("_dismiss");
            await task;
            Require(StudioSettings.Load().Language == lang && InterfaceLanguage.Current == lang, "cancel");
            task = (Task)Call("StudioPreferences")!;
            await Task.Delay(100);
            Language(next).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ActionField("_acceptSheet");
            await task;
            await Task.Delay(150);
            snapshot("editor-" + next, scale);
            Require(InterfaceLanguage.Current == next && StudioSettings.Load().Language == next, "persisted choice");
            Require(Find<ToggleButton>("EditMode").Content as string == edit, "XAML label " + Find<ToggleButton>("EditMode").Content);
            Require(Find<Menu>("Commands").Items[0] is MenuItem first && (string?)first.Header == file, "menu");
            Require(ToolTip.GetTip(Find<Button>("Play")) as string == MaiForge.Core.Messages.Tr("播放 / 暂停   空格"), "transport tooltip");
            Require(Title().Text == unsaved && code.Text == original && grid.SelectedIndex == 3, "unsaved input, chart and grid");
            var report = SimaiDocument.Parse("&inote_5=(150){16}1,E").AnalyzeBody("5", "(150){16}1/,E");
            Require(report.Errors.Count > 0 && report.Errors.First().Message == MaiForge.Core.Messages.Tr("同押分隔符后缺少音符。"), "parser " + report.Errors.FirstOrDefault()?.Message);
            window.Width = 920;
            window.Height = 580;
            await Task.Delay(180);
            snapshot("compact-" + next, scale);
            var commands = Find<Menu>("Commands");
            var menuEnd = commands.TranslatePoint(new Point(commands.Bounds.Width, 0), window)!.Value.X;
            var songStart = Find<TextBlock>("SongName").TranslatePoint(default, window)!.Value.X;
            Require(menuEnd < songStart, $"menu overlaps title in {next}");
            var again = (Task)Call("StudioPreferences")!;
            await Task.Delay(140);
            Require(Language(next).IsChecked == true, "reopened " + next);
            CheckLabels();
            ActionField("_dismiss");
            await again;
            window.Width = initialSize.Width;
            window.Height = initialSize.Height;
            await Task.Delay(120);
        }
        Call("SelectTab", 0);
        Call("StartChain");
        Call("ChangeLanguage", "ja-JP");
        Require(Find<TextBlock>("ToolLabel").Text!.Contains("連結"), "in-progress slide chain");
        Call("CancelGesture");
        Call("ChangeLanguage", "zh-CN");
        code.Text = "(150){16}1/,E";
        await Task.Delay(500);
        Require(Find<Border>("ErrorPanel").IsVisible, "error panel");
        Call("ChangeLanguage", "en-US");
        Require(Find<TextBlock>("ErrorDetail").Text!.Contains("Missing note") && code.Text == "(150){16}1/,E", "live draft translation");
        Call("ChangeLanguage", "zh-CN");
        code.Text = original;
        await Task.Delay(500);
        Call("WarningList");
        var list = (WarningWindow)window.GetType().GetField("_warningWindow", flags)!.GetValue(window)!;
        Call("ChangeLanguage", "ja-JP");
        await Task.Delay(150);
        Require(list.Title == "無理押しの問題一覧" && list.FindControl<Button>("Scan")!.Content as string == "静的チェック",
            "open issue list follows language");
        list.Close();
        Call("ChangeLanguage", "zh-CN");
        window.GetType().GetField("_closeAllowed", flags)!.SetValue(window, true);
        var path = Path.Combine(LocalMedia.Root, "settings.json");
        File.WriteAllText(path, """{"Static":0,"Dynamic":1,"MoveDelay":0.55}""");
        Require(StudioSettings.Load() == new StudioSettings(CheckTiming.Manual, CheckTiming.Save, .55m), "legacy settings");
        new StudioSettings(Language: "xx").Save();
        Require(StudioSettings.Load().Language == "zh-CN", "unknown language");
        new StudioSettings(MoveDelay: .55m, Language: "en-US", SetupComplete: true).Save();
        var reopened = new MainWindow
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(-11000, -11000),
            ShowInTaskbar = false, ShowActivated = false
        };
        reopened.Show();
        await Task.Delay(300);
        Require(reopened.FindControl<Button>("Export")!.Content as string == "Export" &&
            ((StudioSettings)reopened.GetType().GetField("_settings", flags)!.GetValue(reopened)!).MoveDelay == .55m,
            "language and custom delay restored on startup");
        reopened.Close();
        Console.WriteLine($"Three languages, {en.Count} messages, draft inputs, Simai and persistence OK");
    }
}
