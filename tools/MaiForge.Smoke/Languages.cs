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
        var code = Find<AvaloniaEdit.TextEditor>("Code");
        var layout = Find<Menu>("Commands").Items.OfType<MenuItem>().Single(m => m.Header as string == "视图")
            .Items.OfType<MenuItem>().Single(m => m.Header as string == "布局");
        var panes = new[] { "CodePane", "InspectorPane", "Timeline" };
        for (int i = 0; i < panes.Length; ++i)
        {
            var pane = Find<Control>(panes[i]);
            var item = (MenuItem)layout.Items[i]!;
            var check = ((Grid)item.Header!).Children.OfType<TextBlock>().Single(t => t.Text == "✓");
            Require(item.StaysOpenOnClick && check.IsVisible && pane.IsVisible, "layout check on");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(!check.IsVisible && !pane.IsVisible, "layout check off");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(check.IsVisible && pane.IsVisible, "layout check restored");
        }
        code.TextArea.Focus();
        var settings = (Task)Call("ShowPreferences", 1)!;
        await Task.Delay(120);
        var delayField = modal.GetVisualDescendants().OfType<TextBox>().Single();
        delayField.Text = "0.7";
        delayField.Focus();
        var resetMenu = modal.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "settings-reset-menu");
        var resetAll = (MenuItem)resetMenu.ContextMenu!.Items[0]!;
        resetAll.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Require(modal.Children.Count == 2, "confirm reset all");
        ActionField("_dismiss");
        await Task.Delay(70);
        Require(delayField.IsFocused && delayField.Text == "0.7", "nested cancel returns focus and keeps draft");
        resetAll.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        ActionField("_acceptSheet");
        await Task.Delay(70);
        Require(delayField.Text == "0.4", "confirmed reset restores draft");
        ActionField("_dismiss");
        await settings;
        Require(code.IsKeyboardFocusWithin, "restore Simai focus");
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
            foreach (int index in new[] { 1, 2, 3, 4, 5, 0 })
            {
                tabs.SelectedIndex = index;
                await Task.Delay(110);
                CheckLabels();
                if (index > 0) snapshot($"settings-{lang}-{index}", scale);
                if (index == 2)
                {
                    var preview = modal.GetVisualDescendants().OfType<Grid>().Single(g => g.Tag as string == "preview-resolution");
                    Require(preview.Children.OfType<ToggleButton>().Select(b => b.Content as string).SequenceEqual(["100%", "75%", "50%"])
                        && ((ToggleButton)preview.Children[0]).IsChecked == true, "full preview resolution " + lang);
                    var gpu = modal.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "gpu-composition");
                    Require(gpu.IsChecked == false && ToolTip.GetTip(gpu) is string tip && tip.Contains("NVIDIA") &&
                        gpu.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == MaiForge.Core.Messages.Tr("GPU 合成")),
                        "GPU compositing defaults and translation " + lang);
                    gpu.IsChecked = true;
                    var incremental = modal.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "incremental-rendering");
                    var idle = modal.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "idle-pre-render");
                    Require(incremental.IsChecked == true && idle.IsChecked == true && idle.IsEnabled &&
                        idle.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == MaiForge.Core.Messages.Tr("空闲时预渲染")),
                        "incremental and idle rendering defaults " + lang);
                    incremental.IsChecked = false;
                    Require(!idle.IsEnabled && idle.IsChecked == true, "disable idle without losing its preference");
                }
                if (index == 4)
                {
                    ToggleButton Choice(string name) => modal.GetVisualDescendants().OfType<ToggleButton>()
                        .Single(button => (string?)button.Tag == name);
                    var hands = modal.GetVisualDescendants().OfType<Grid>().Single(g => g.Tag as string == "slide-hand-presets");
                    Slider Radius(string tag) => modal.GetVisualDescendants().OfType<Slider>().Single(s => s.Tag as string == tag);
                    var red = Radius("slide-risk-radius");
                    var yellow = Radius("slide-warning-radius");
                    Require(hands.Children.Count == 5 && red.Value == 50 && yellow.Value == 60 &&
                        ((ToggleButton)hands.Children[3]).IsChecked == true, "standard hand " + lang);
                    hands.GetVisualAncestors().OfType<Grid>().First(g => g.Tag as string == "slide-radii").BringIntoView();
                    await Task.Delay(100);
                    snapshot("slide-radii-" + lang, scale);
                    for (int i = 0; i < hands.Children.Count; i++)
                    {
                        var button = (ToggleButton)hands.Children[i];
                        button.IsChecked = true;
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var p = TouchLimits.SlidePresets[i];
                        Require(red.Value == p.Risk && yellow.Value == p.Warning, "hand preset " + p.Name);
                        if (lang == "zh-CN" && i is 0 or 1 or 4)
                        {
                            await Task.Delay(90);
                            snapshot($"slide-hand-{i}", scale);
                        }
                    }
                    yellow.Value = 27;
                    Require(red.Value == 27 && hands.Children.OfType<ToggleButton>().All(b => b.IsChecked == false),
                        "custom hand radius, move inner limit down");
                    red.Value = 39;
                    Require(yellow.Value == 39, "move outer limit up");
                    var detour = Choice("slide-detour");
                    var speed = modal.GetVisualDescendants().OfType<TextBox>().Single(t => t.Tag as string == "slide-detour-speed");
                    Require(detour.IsChecked == false && !speed.IsEffectivelyVisible && speed.Text == "1300",
                        "detour defaults and dependent speed");
                    detour.IsChecked = true;
                    await Task.Delay(90);
                    var glyph = detour.GetVisualDescendants().OfType<Border>().FirstOrDefault(b =>
                        b.Bounds.Width is >= 14 and <= 26 && b.Bounds.Height is >= 14 and <= 26);
                    if (lang == "zh-CN") snapshot("slide-detour-enabled", scale);
                    var right = speed.TranslatePoint(new Point(speed.Bounds.Width, 0), window)!.Value.X;
                    Require(glyph != null && Math.Abs(glyph.TranslatePoint(new Point(10, 10), window)!.Value.X - right) < 25,
                        $"detour checkbox on the right ({glyph?.Bounds}, {right})");
                    Require(speed.IsEffectivelyVisible && modal.GetVisualDescendants().OfType<TextBlock>()
                        .Any(t => t.Text == MaiForge.Core.Messages.Tr("实验功能") && t.FontSize < 14),
                        "localized experimental label");
                    CheckLabels();
                    Choice("warning-4").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(Choice("warning-4").IsChecked == true && Choice("risk-5").IsChecked == true,
                        "warning selection pushes red threshold");
                    if (lang == "zh-CN")
                    {
                        await Task.Delay(80);
                        snapshot("reach-adjusted", scale);
                    }
                    Choice("risk-1").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(Choice("warning-0").IsChecked == true && Choice("risk-1").IsChecked == true,
                        "red selection keeps ordered limits");
                    var shared = Choice("shared-slide");
                    var range = modal.GetVisualDescendants().OfType<Grid>().Single(g => g.Tag as string == "shared-slide-range");
                    Require(shared.IsChecked == false && !range.IsEffectivelyVisible && range.Children.Count == 6 &&
                        ((ToggleButton)range.Children[2]).IsChecked == true, "shared slide defaults " + lang);
                    shared.IsChecked = true;
                    await Task.Delay(150);
                    CheckLabels();
                    var scroller = range.GetVisualAncestors().OfType<ScrollViewer>().First();
                    double top = range.TranslatePoint(default, scroller)!.Value.Y;
                    Require(top >= -1 && top + range.Bounds.Height <= scroller.Bounds.Height + 1,
                        "opening the shared slide range scrolls the examples into view");
                    Require(range.IsEffectivelyVisible && range.GetVisualDescendants().OfType<StudioCanvas>()
                        .Count(c => c.Bounds.Width > 70) == 6, "six clickable slide diagrams " + lang);
                    if (lang == "zh-CN") snapshot("shared-slide-enabled", scale);
                    shared.IsChecked = false;
                    Require(!range.IsEffectivelyVisible, "hide range when shared slides are off");
                }
                if (index == 1)
                {
                    var merge = modal.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "auto-merge-slide-heads");
                    Require(merge.IsChecked == true && merge.Content is TextBlock text &&
                        text.Text == MaiForge.Core.Messages.Tr("自动合并同头星星") &&
                        ToolTip.GetTip(merge) is string tip && tip.Contains('*') && tip.Contains('/'), "merge setting " + lang);
                    merge.IsChecked = false;
                    var advance = modal.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "auto-advance-paste");
                    var anchors = modal.GetVisualDescendants().OfType<Grid>().Single(g => g.Tag as string == "paste-anchor");
                    Require(advance.IsChecked == true && anchors.IsEffectivelyVisible &&
                        ((ToggleButton)anchors.Children[0]).IsChecked == true, "default paste options");
                    advance.IsChecked = false;
                    Require(!anchors.IsEffectivelyVisible, "hide paste anchors when disabled");
                    var delay = modal.GetVisualDescendants().OfType<TextBox>().Single();
                    Require(delay.GetVisualAncestors().OfType<Grid>().Any(g => ToolTip.GetTip(g) is string tip &&
                        tip.Contains("0.4")), "default delay on hover");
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
            Require(StudioSettings.Load().Language == lang && InterfaceLanguage.Current == lang &&
                StudioSettings.Load() is { AutoMergeSlideHeads: true, AutoAdvanceAfterPaste: true, GpuComposition: false }, "cancel preferences");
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
            var warningNav = Find<Border>("WarningNav");
            bool wasVisible = warningNav.IsVisible;
            foreach (int width in new[] { 1280, 1130, 920 })
            foreach (bool show in new[] { true, false })
            {
                window.Width = width;
                warningNav.IsVisible = show;
                Call("FitWarningNav");
                window.UpdateLayout();
                if (width == 920 && show) snapshot("warnings-compact-" + next, scale);
                var answer = Find<ToggleButton>("Answer");
                var tick = Find<ToggleButton>("Tick");
                var speed = Find<ComboBox>("Speed");
                Control after = show ? warningNav : answer;
                Require(answer.IsEffectivelyVisible && tick.IsEffectivelyVisible && answer.Content is PathIcon &&
                    tick.Content is PathIcon && ToolTip.GetTip(tick) as string == MaiForge.Core.Messages.Tr("节拍器") &&
                    speed.TranslatePoint(new Point(speed.Bounds.Width, 0), window)!.Value.X <= after.TranslatePoint(default, window)!.Value.X,
                    $"compact transport {next}, warnings {show}");
            }
            warningNav.IsVisible = wasVisible;
            Call("FitWarningNav");
            var commands = Find<Menu>("Commands");
            var menuEnd = commands.TranslatePoint(new Point(commands.Bounds.Width, 0), window)!.Value.X;
            var songStart = Find<TextBlock>("SongName").TranslatePoint(default, window)!.Value.X;
            Require(menuEnd < songStart, $"menu overlaps title in {next}");
            var again = (Task)Call("StudioPreferences")!;
            await Task.Delay(140);
            Require(Language(next).IsChecked == true, "reopened " + next);
            CheckLabels();
            modal.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 4;
            await Task.Delay(90);
            CheckLabels();
            Require(modal.GetVisualDescendants().OfType<StudioCanvas>().Count(c => c.Bounds.Width > 70 && c.Tag as string != "slide-radius-preview") == 6,
                "all six reach examples fit at minimum width");
            modal.GetVisualDescendants().OfType<Grid>().Single(g => g.Tag as string == "slide-radii").BringIntoView();
            await Task.Delay(100);
            CheckLabels();
            if (next == "en-US") snapshot("compact-radii", scale);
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
        var pasteSheet = (Task)Call("ShowPreferences", 1)!;
        await Task.Delay(100);
        var anchorOptions = modal.GetVisualDescendants().OfType<Grid>().Single(g => g.Tag as string == "paste-anchor");
        var onset = (ToggleButton)anchorOptions.Children[1];
        onset.IsChecked = true;
        onset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        modal.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "auto-advance-paste").IsChecked = false;
        ActionField("_acceptSheet");
        await pasteSheet;
        Require(StudioSettings.Load() is { AutoAdvanceAfterPaste: false, PasteFromEnd: false }, "remember disabled paste and anchor");
        var performance = (Task)Call("ShowPreferences", 2)!;
        await Task.Delay(100);
        var resolution = modal.GetVisualDescendants().OfType<Grid>().Single(g => g.Tag as string == "preview-resolution");
        var half = (ToggleButton)resolution.Children[2];
        half.IsChecked = true;
        half.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        modal.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "gpu-composition").IsChecked = true;
        modal.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "idle-pre-render").IsChecked = false;
        ActionField("_acceptSheet");
        await performance;
        Require(StudioSettings.Load() is { PreviewPercent: 50, GpuComposition: true, IdlePreRender: false, IncrementalRendering: true },
            "remember GPU compositing and idle setting");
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
        // Changing only the reach limits refreshes a completed dynamic report and the Simai spans.
        code.Text = "(150){4}5/A1/A2,5/B1/B3,E";
        await Task.Delay(460);
        MuriIssue[] Issues() => (MuriIssue[])window.GetType().GetField("_warnings", flags)!.GetValue(window)!;
        Call("SetPreview", true);
        await Task.Delay(180);
        Call("SetPreview", false);
        Require(Issues() is [{ Informational: true, Pad: "B3" }], "default reach classification");
        Call("WarningList");
        var tips = (WarningWindow)window.GetType().GetField("_warningWindow", flags)!.GetValue(window)!;
        await Task.Delay(100);
        Require(tips.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "i" && t.IsEffectivelyVisible),
            "technique indicator in the issue list");
        tips.Close();
        var tipText = Find<TextBlock>("WarningDetail");
        Require(tipText.Text!.Contains("B1 → B3") && Regex.Matches(tipText.Text, "mm/s").Count == 1 &&
            !tipText.TextLayout.TextLines.Any(line => line.HasCollapsed), "compact swipe instructions");
        snapshot("technique-tips", scale);
        async Task AdjustReach(bool cancel, bool reset)
        {
            var sheet = (Task)Call("ShowPreferences", 4)!;
            await Task.Delay(100);
            var choice = reset
                ? modal.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "settings-reset-page")
                : modal.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Tag as string == "risk-1");
            choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ActionField(cancel ? "_dismiss" : "_acceptSheet");
            await sheet;
            await Task.Delay(150);
        }
        await AdjustReach(false, false);
        Require(StudioSettings.Load().Reach == new TouchLimits(0, 1) &&
            Issues() is [{ Informational: true, Pad: "A2" }, { Informational: true, Pad: "B3" }] &&
            ((SimaiPresenter)window.GetType().GetField("_presenter", flags)!.GetValue(window)!).Warnings.Length == 6,
            "apply reach settings and update current issues");
        await AdjustReach(true, true);
        Require(StudioSettings.Load().Reach == new TouchLimits(0, 1) && Issues().Length == 2, "cancel reach reset");
        await AdjustReach(false, true);
        Require(StudioSettings.Load() is { PreviewPercent: 50, AutoAdvanceAfterPaste: false, PasteFromEnd: false, GpuComposition: true, IncrementalRendering: true, IdlePreRender: false }, "page reset preserves other settings");
        Require(StudioSettings.Load().Reach == new TouchLimits() && Issues().Length == 1, "restore reach defaults");
        code.Text = "(150){16}1-5[4:1],,,,,,,,5,E";
        await Task.Delay(450);
        Require(Issues() is [{ Kind: MuriKind.撞尾, Severe: true, Actual: null }], "initial static tail candidate");
        var limitsSheet = (Task)Call("ShowPreferences", 4)!;
        await Task.Delay(130);
        var fields = modal.GetVisualDescendants().OfType<TextBox>().ToArray();
        fields[0].Text = "1400";
        fields[1].Text = "0.05";
        ActionField("_acceptSheet");
        Require(!limitsSheet.IsCompleted && fields[2].Classes.Contains("invalidValue"), "tail order validation");
        fields[2].Text = "0.04";
        ActionField("_acceptSheet");
        await limitsSheet;
        await Task.Delay(180);
        Require(StudioSettings.Load().Reach == new TouchLimits(1, 2, 1400, .05, .04) && Issues().Length == 0,
            "saved limits refresh completed static analysis");
        code.Text = "(150){16}1-5[4:5]" + new string(',', 16) + "2/7,E";
        await Task.Delay(460);
        Call("SetPreview", true);
        await Task.Delay(180);
        Call("SetPreview", false);
        Require(Issues() is [{ Hands: 3, Informational: false }], "original three-hand warning");
        var detourSheet = (Task)Call("ShowPreferences", 4)!;
        await Task.Delay(130);
        var ignoreEx = modal.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "ignore-shared-head-ex");
        Require(ignoreEx.IsChecked == false, "EX filter is disabled by default");
        ignoreEx.IsChecked = true;
        modal.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "shared-slide").IsChecked = true;
        var slideRanges = modal.GetVisualDescendants().OfType<Grid>().Single(g => g.Tag as string == "shared-slide-range");
        var rangeD = (ToggleButton)slideRanges.Children[3];
        rangeD.IsChecked = true;
        rangeD.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(((ToggleButton)slideRanges.Children[2]).IsChecked == false && rangeD.IsChecked == true &&
            modal.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "A–D"), "inclusive D range");
        modal.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "slide-detour").IsChecked = true;
        var detourLimit = modal.GetVisualDescendants().OfType<TextBox>().Single(b => b.Tag as string == "slide-detour-speed");
        detourLimit.Text = "5001";
        ActionField("_acceptSheet");
        Require(!detourSheet.IsCompleted && detourLimit.Classes.Contains("invalidValue"), "invalid detour limit");
        detourLimit.Text = "1310";
        ActionField("_acceptSheet");
        await detourSheet;
        await Task.Delay(200);
        Require(StudioSettings.Load().Reach is { IgnoreSharedHeadEx: true, AllowSharedSlide: true, SharedSlideRange: 3,
            AllowSlideDetour: true, SlideDetourSpeed: 1310, SwipeSpeed: 1400 } &&
            Issues() is [{ Informational: true, Detour.Speed: 1300 }] && tipText.Text!.Contains("星星暂离") &&
            tipText.Text.Contains("C → 7 → B5") && !tipText.Text.Contains("横扫"), "apply detour and update current report");
        await AdjustReach(false, true);
        Require(StudioSettings.Load().Reach == new TouchLimits() && Issues() is [{ Hands: 3, Detour: null }],
            "reset removes detour and restores original warning");
        code.Text = "(100){4}6h[8:1]/7>1[12:1]*-1[12:1],7/6,E";
        await Task.Delay(460);
        Call("SetPreview", true);
        await Task.Delay(180);
        Call("SetPreview", false);
        Require(Issues() is [{ Kind: MuriKind.多押, Hands: 3 }], "shared slide initially needs three hands");
        var sharedSheet = (Task)Call("ShowPreferences", 4)!;
        await Task.Delay(130);
        modal.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "shared-slide").IsChecked = true;
        ActionField("_acceptSheet");
        await sharedSheet;
        await Task.Delay(180);
        Require(Issues().Length == 0 && ((SimaiPresenter)window.GetType().GetField("_presenter", flags)!
            .GetValue(window)!).Warnings.Length == 0, "shared slide warning cleared in both report and Simai");
        await AdjustReach(false, true);
        Require(Issues() is [{ Kind: MuriKind.多押, Hands: 3 }], "reset restores the same shared slide warning");
        code.Text = "(100){8}1bp5[0.888##0.192],1q5[0.888##0.192],5-1[0.888##0.192],E";
        await Task.Delay(460);
        Call("SetPreview", true);
        await Task.Delay(180);
        Call("SetPreview", false);
        Require(Issues() is [{ Caution: false, Brush.Pads: "B5、B1" }] && tipText.Text!.Contains("极易蹭到"),
            "standard radius shows the cause of an early slide");
        async Task ApplyRadii(int high, int warn)
        {
            var sheet = (Task)Call("ShowPreferences", 4)!;
            await Task.Delay(130);
            Slider GetRadius(string tag) => modal.GetVisualDescendants().OfType<Slider>().Single(s => s.Tag as string == tag);
            var red = GetRadius("slide-risk-radius");
            var yellow = GetRadius("slide-warning-radius");
            var saved = StudioSettings.Load().Reach;
            Require(red.Value == saved.SlideRiskRadius && yellow.Value == saved.SlideWarningRadius, "reopen custom hand");
            red.Value = high;
            yellow.Value = warn;
            ActionField("_acceptSheet");
            await sheet;
            await Task.Delay(180);
            var applied = StudioSettings.Load().Reach;
            Require(applied == saved with { SlideRiskRadius = high, SlideWarningRadius = warn }, "persist hand radii");
        }
        await ApplyRadii(28, 29);
        Require(Issues() is [{ Caution: true, Brush.Marginal: true }] && tipText.Text!.Contains("临界擦碰"),
            "regrade the current report on hand change");
        await ApplyRadii(0, 0);
        Require(Issues().Length == 0, "point removes only brush-dependent early finishes");
        await AdjustReach(false, true);
        Require(Issues() is [{ Caution: false, Brush.Marginal: false }] && StudioSettings.Load().Reach == new TouchLimits(),
            "reset restores standard radii and recalculates");
        window.GetType().GetField("_closeAllowed", flags)!.SetValue(window, true);
        var path = Path.Combine(LocalMedia.Root, "settings.json");
        File.WriteAllText(path, """{"Static":0,"Dynamic":1,"MoveDelay":0.55}""");
        Require(StudioSettings.Load() == new StudioSettings(CheckTiming.Manual, CheckTiming.Save, .55m), "legacy settings");
        new StudioSettings(TouchSwipeSpeed: 1550, SlideDetourSpeed: 0).Save();
        Require(StudioSettings.Load().Reach is { SwipeSpeed: 1550, SlideDetourSpeed: 1300 }, "invalid detour speed fallback");
        new StudioSettings(AllowSharedSlide: true, SharedSlideRange: 6, TouchSwipeSpeed: 1550).Save();
        Require(StudioSettings.Load().Reach is { AllowSharedSlide: true, SharedSlideRange: 2, SwipeSpeed: 1550 },
            "invalid shared slide range resets only the range");
        new StudioSettings(TouchWarning: -1, TouchRisk: 90).Save();
        Require(StudioSettings.Load().Reach == new TouchLimits(), "invalid reach settings");
        new StudioSettings(SlideRiskRadius: 61, SlideWarningRadius: 31, TouchSwipeSpeed: 1550).Save();
        Require(StudioSettings.Load().Reach is { SlideRiskRadius: 50, SlideWarningRadius: 60, SwipeSpeed: 1550 },
            "invalid hand radii reset independently");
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
