// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// Higher frequencies include every preceding trigger. Do not reorder persisted values.
internal enum CheckTiming { Manual, Save, PlayOrPreview, Edit }

internal sealed record StudioSettings(CheckTiming Static = CheckTiming.Edit, CheckTiming Dynamic = CheckTiming.PlayOrPreview,
    decimal MoveDelay = StudioSettings.DefaultMoveDelay, string Language = InterfaceLanguage.Default,
    bool SetupComplete = false, string? FfmpegPath = null,
    int TouchWarning = TouchLimits.DefaultWarning, int TouchRisk = TouchLimits.DefaultRisk,
    double TouchSwipeSpeed = TouchLimits.DefaultSwipeSpeed,
    double TailWarningSeconds = TouchLimits.DefaultTailWarningSeconds,
    double TailSevereSeconds = TouchLimits.DefaultTailSevereSeconds,
    bool AllowSlideDetour = false, double SlideDetourSpeed = TouchLimits.DefaultSlideDetourSpeed,
    bool AutoMergeSlideHeads = true, Appearance Appearance = Appearance.Forge,
    bool AutoSaveEnabled = true, int AutoSaveMinutes = StudioSettings.DefaultAutoSaveMinutes,
    int AutoSaveHistory = MaiForgeProjectSession.DefaultHistoryLimit,
    bool AutoAdvanceAfterPaste = true, bool PasteFromEnd = true, bool GpuComposition = false,
    bool IncrementalRendering = true, bool IdlePreRender = true, BeatEngine RhythmEngine = BeatEngine.Small,
    Dictionary<string, string>? Shortcuts = null,
    bool ConvertSimaiInput = true, bool CompleteSimai = true, bool BeatGuides = false, bool SkipSimplifyPrompt = false,
    int PreviewPercent = 100, bool IgnoreSharedHeadEx = false,
    bool AllowSharedSlide = false, int SharedSlideRange = TouchLimits.DefaultSharedSlideRange,
    int SlideRiskRadius = TouchLimits.DefaultSlideRiskRadius,
    int SlideWarningRadius = TouchLimits.DefaultSlideWarningRadius,
    bool ReverseTouchHold = false)
{
    internal static readonly int[] PreviewScales = [100, 75, 50];
    internal const int DefaultAutoSaveMinutes = 2, MaxAutoSaveMinutes = 999;
    internal TouchLimits Reach => new(TouchWarning, TouchRisk, TouchSwipeSpeed, TailWarningSeconds, TailSevereSeconds,
        AllowSlideDetour, SlideDetourSpeed, IgnoreSharedHeadEx, AllowSharedSlide, SharedSlideRange,
        SlideRiskRadius, SlideWarningRadius);
    internal const decimal DefaultMoveDelay = .4m, MinDelay = .1m, MaxDelay = 5m;
    private static string SettingsPath => Path.Combine(LocalMedia.Root, "settings.json");

    internal static StudioSettings Load()
    {
        if (!File.Exists(SettingsPath)) return new();
        var value = JsonSerializer.Deserialize<StudioSettings>(File.ReadAllText(SettingsPath)) ?? new();
        var reach = value.Reach;
        if (reach.SlideDetourSpeed is < TouchLimits.MinSwipeSpeed or > TouchLimits.MaxSwipeSpeed)
            reach = reach with { SlideDetourSpeed = TouchLimits.DefaultSlideDetourSpeed };
        if (!reach.ValidSharedSlideRange)
            reach = reach with { SharedSlideRange = TouchLimits.DefaultSharedSlideRange };
        if (!reach.ValidSlideRadii)
            reach = reach with { SlideRiskRadius = TouchLimits.DefaultSlideRiskRadius,
                SlideWarningRadius = TouchLimits.DefaultSlideWarningRadius };
        if (!reach.Valid) reach = new();
        return new(Enum.IsDefined(value.Static) ? value.Static : CheckTiming.Edit,
            Enum.IsDefined(value.Dynamic) ? value.Dynamic : CheckTiming.PlayOrPreview,
            value.MoveDelay is >= MinDelay and <= MaxDelay ? value.MoveDelay : DefaultMoveDelay,
            InterfaceLanguage.Normalize(value.Language), value.SetupComplete, value.FfmpegPath, reach.Warning, reach.Risk,
            reach.SwipeSpeed, reach.TailWarningSeconds, reach.TailSevereSeconds, reach.AllowSlideDetour, reach.SlideDetourSpeed,
            value.AutoMergeSlideHeads, Enum.IsDefined(value.Appearance) ? value.Appearance : Appearance.Forge,
            value.AutoSaveEnabled, value.AutoSaveMinutes is >= 1 and <= MaxAutoSaveMinutes ? value.AutoSaveMinutes : DefaultAutoSaveMinutes,
            value.AutoSaveHistory is >= 1 and <= MaiForgeProjectSession.MaxHistoryLimit ? value.AutoSaveHistory : MaiForgeProjectSession.DefaultHistoryLimit,
            value.AutoAdvanceAfterPaste, value.PasteFromEnd, value.GpuComposition, value.IncrementalRendering, value.IdlePreRender,
            Enum.IsDefined(value.RhythmEngine) ? value.RhythmEngine : BeatEngine.Small, value.Shortcuts,
            value.ConvertSimaiInput, value.CompleteSimai, value.BeatGuides, value.SkipSimplifyPrompt,
            PreviewScales.Contains(value.PreviewPercent) ? value.PreviewPercent : 100, reach.IgnoreSharedHeadEx,
            reach.AllowSharedSlide, reach.SharedSlideRange, reach.SlideRiskRadius, reach.SlideWarningRadius,
            value.ReverseTouchHold);
    }

    internal void Save()
    {
        Directory.CreateDirectory(LocalMedia.Root);
        string temporary = SettingsPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, SettingsPath, true);
        }
        finally { File.Delete(temporary); }
    }
}

public sealed partial class MainWindow
{
    private StudioSettings _settings = new();

    private static Border Rule() => new() { Height = 1, Background = Palette.Line };

    private static TextBlock SettingTitle(string title) =>
        new() { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text };

    private static TabItem SettingPage(string title, string icon, params Control[] children)
    {
        var content = Section(children);
        content.Spacing = 12;
        return SettingTab(title, icon, new ScrollViewer { Content = content,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
    }

    private static TabItem SettingTab(string title, string icon, Control content)
    {
        var glyph = new Avalonia.Controls.Shapes.Path
        {
            Width = 16, Height = 16, Data = Geometry.Parse(icon), Stretch = Stretch.Uniform,
            StrokeThickness = 1.4, Stroke = Palette.Secondary, VerticalAlignment = VerticalAlignment.Center
        };
        var header = Pair(glyph, new TextBlock { Text = title, Margin = new Thickness(2, 0),
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, "16,*");
        var tab = new TabItem
        {
            Header = header, Padding = new Thickness(8, 10), Margin = new Thickness(0, 2, 10, 2),
            Width = 136, FontSize = 13, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new Border
            {
                Padding = new Thickness(18, 6, 0, 4), BorderThickness = new Thickness(1, 0, 0, 0),
                BorderBrush = Palette.Line, Child = content
            }
        };
        AutomationProperties.SetName(tab, title);
        return tab;
    }

    private Task StudioPreferences() => ShowPreferences(0);

    private static CheckBox InstantSwitch(string tag, string title, bool enabled)
    {
        var check = new CheckBox
        {
            Tag = tag, Content = title, IsChecked = enabled,
            HorizontalAlignment = HorizontalAlignment.Stretch, Classes = { "instantSwitch" }
        };
        AutomationProperties.SetName(check, title);
        return check;
    }

    private static CheckBox SettingCheck(string tag, string title, bool enabled, bool experimental = false)
    {
        var label = Label(title, 14, Palette.Text);
        label.FlowDirection = FlowDirection.LeftToRight;
        var check = new CheckBox
        {
            Tag = tag, IsChecked = enabled,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            FlowDirection = FlowDirection.RightToLeft,
            Content = !experimental ? label : new StackPanel
            {
                FlowDirection = FlowDirection.LeftToRight, Orientation = Orientation.Horizontal, Spacing = 9,
                Children = { label, Label(Tr("实验功能"), 11, Palette.Info) }
            }
        };
        AutomationProperties.SetName(check, title);
        return check;
    }

    private Task ShowPreferences(int page) => OpenPreferences(page, ComponentCategory.Beats);

    private async Task OpenPreferences(int page, ComponentCategory category)
    {
        var original = _settings;
        string language = _settings.Language;
        var languages = new StackPanel { Spacing = 7 };
        var options = new List<(string Code, ToggleButton Button, TextBlock Check)>();
        void SelectLanguage(string code)
        {
            language = code;
            foreach (var item in options)
            {
                item.Button.IsChecked = item.Code == code;
                item.Check.IsVisible = item.Code == code;
            }
        }
        foreach (var (code, name) in InterfaceLanguage.Choices)
        {
            var check = Label("✓", 16, Palette.Accent);
            var label = new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeight.Medium };
            var row = new ToggleButton
            {
                Tag = code, Height = 46, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = Pair(label, Pair(Label(code, 12, Palette.Muted), check, "56,18"), "*,Auto")
            };
            AutomationProperties.SetName(row, name);
            row.Click += (_, _) => SelectLanguage(code);
            languages.Children.Add(row);
            options.Add((code, row, check));
        }
        SelectLanguage(language);
        var appearance = original.Appearance;
        string[] names = [Tr("锻橙"), Tr("曜黑"), Tr("雾白")];
        var themes = Options(names, (int)appearance, index => appearance = (Appearance)index);
        string[] samples = ["#FF9B55", "#0B0C10", "#E3E6EC"];
        for (int i = 0; i < names.Length; i++)
        {
            var theme = (ToggleButton)themes.Children[i];
            theme.MinHeight = 40;
            theme.Tag = "appearance-" + i;
            AutomationProperties.SetName(theme, names[i]);
            var swatch = new Border { Background = Brush.Parse(samples[i]), BorderBrush = Palette.Edge,
                Width = 17, Height = 17, CornerRadius = new(9), BorderThickness = new(1) };
            theme.Content = Pair(swatch, Label(names[i], 13, Palette.Text), "Auto,Auto");
        }
        var saveTitle = SettingTitle(Tr("自动保存"));
        saveTitle.FlowDirection = FlowDirection.LeftToRight;
        var autoSave = new CheckBox
        {
            Tag = "auto-save", IsChecked = original.AutoSaveEnabled, Content = saveTitle,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            FlowDirection = FlowDirection.RightToLeft
        };
        AutomationProperties.SetName(autoSave, saveTitle.Text);
        ToolTip.SetTip(autoSave, Tr("已选定工程目录后，自动保存前会将旧版谱面和工程信息存入 auto-saves，不复制音视频和图片。"));
        static TextBox CountBox(string tag, string label, int value, string range)
        {
            var box = new TextBox
            {
                Tag = tag, Text = Num(value), MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            AutomationProperties.SetName(box, label);
            ToolTip.SetTip(box, range);
            return box;
        }
        var minutes = CountBox("auto-save-minutes", Tr("保存间隔（分钟）"), original.AutoSaveMinutes, Tr("请输入 1–999 的整数。"));
        var history = CountBox("auto-save-history", Tr("保留历史版本数"), original.AutoSaveHistory, Tr("请输入 1–100 的整数。"));
        var saveOptions = Pair(Pair(Label(Tr("保存间隔（分钟）")), minutes, "*,74"),
            Pair(Label(Tr("保留历史版本数")), history, "*,74"));
        saveOptions.ColumnSpacing = 30;
        var saveError = Label("", 12, Palette.Danger);
        static int CountValue(TextBox box, int max) =>
            int.TryParse(box.Text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                out var value) && value >= 1 && value <= max ? value : 0;
        bool ValidateSaving()
        {
            bool enabled = saveOptions.IsEnabled = autoSave.IsChecked == true;
            bool badMinutes = enabled && CountValue(minutes, StudioSettings.MaxAutoSaveMinutes) == 0;
            bool badHistory = enabled && CountValue(history, MaiForgeProjectSession.MaxHistoryLimit) == 0;
            minutes.Classes.Set("invalidValue", badMinutes);
            history.Classes.Set("invalidValue", badHistory);
            saveError.IsVisible = badMinutes || badHistory;
            saveError.Text = badMinutes ? Tr("保存间隔须为 1–999 的整数。") : Tr("历史版本数须为 1–100 的整数。");
            return !saveError.IsVisible;
        }
        autoSave.IsCheckedChanged += (_, _) => ValidateSaving();
        minutes.TextChanging += (_, _) => ValidateSaving();
        history.TextChanging += (_, _) => ValidateSaving();
        ValidateSaving();
        var general = SettingPage(Tr("常规"), "M10,1 A9,9 0 1 1 9.99,1 M1,10 H19 M10,1 C4,5 4,15 10,19 C16,15 16,5 10,1",
            SettingTitle(Tr("界面语言")), languages, Rule(), SettingTitle(Tr("外观")), themes,
            Rule(), autoSave, saveOptions, saveError);

        var delay = new TextBox
        {
            Text = Num(_settings.MoveDelay), HorizontalContentAlignment = HorizontalAlignment.Center,
            MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(delay, Tr("长按转移动时间"));
        var hint = Label(Tr("请输入 0.1 到 5 秒之间的数值。"), 12, Palette.Danger);
        bool Valid()
        {
            bool ok = TryNumber(delay.Text, out decimal value) && value is >= StudioSettings.MinDelay and <= StudioSettings.MaxDelay;
            hint.IsVisible = !ok;
            delay.Classes.Set("invalidValue", !ok);
            return ok;
        }
        delay.TextChanging += (_, _) => Valid();
        Valid();
        Button StepDelay(int direction)
        {
            var button = Btn(direction < 0 ? "−" : "+", () =>
            {
                decimal value = TryNumber(delay.Text, out var n) ? Math.Clamp(n, StudioSettings.MinDelay, StudioSettings.MaxDelay) : StudioSettings.DefaultMoveDelay;
                delay.Text = Num(Math.Clamp(value + direction * .1m, StudioSettings.MinDelay, StudioSettings.MaxDelay));
            });
            button.Height = 32;
            button.FontSize = 16;
            AutomationProperties.SetName(button, direction < 0 ? Tr("减少 0.1 秒") : Tr("增加 0.1 秒"));
            return button;
        }
        var decrease = StepDelay(-1);
        var increase = StepDelay(1);
        void UpdateSteps()
        {
            bool parsed = TryNumber(delay.Text, out var value);
            decrease.IsEnabled = !parsed || value > StudioSettings.MinDelay;
            increase.IsEnabled = !parsed || value < StudioSettings.MaxDelay;
        }
        delay.TextChanging += (_, _) => UpdateSteps();
        UpdateSteps();
        var stepper = Pair(decrease, Pair(delay, increase, "76,32"), "32,Auto");
        var delayRow = Pair(Label(Tr("长按转移动时间（秒）"), 14, Palette.Text), stepper, "*,Auto");
        ToolTip.SetTip(delayRow, Fmt($"范围 0.1–5 秒  ·  默认 {Num(StudioSettings.DefaultMoveDelay)} 秒") + "\n" +
            Tr("短按同类音符可叠放。按住并保持鼠标稳定，到达设定时间后即可拖动。"));
        var mergeHeads = SettingCheck("auto-merge-slide-heads", Tr("自动合并同头星星"), original.AutoMergeSlideHeads);
        ToolTip.SetTip(mergeHeads, Tr("绘制或移动星星到同拍同键时，用 * 合并分支。关闭后用 / 分开放置。"));
        var advancePaste = SettingCheck("auto-advance-paste", Tr("粘贴后自动跳转"), original.AutoAdvanceAfterPaste);
        bool pasteFromEnd = original.PasteFromEnd;
        var pasteOptions = Options([Tr("末拍的下一拍"), Tr("首拍的下一拍")], pasteFromEnd ? 0 : 1, i => pasteFromEnd = i == 0);
        pasteOptions.Tag = "paste-anchor";
        ToolTip.SetTip(pasteOptions.Children[0], Tr("跳到所有粘贴音符结束后的第一格，包含长条和星星的尾部。"));
        ToolTip.SetTip(pasteOptions.Children[1], Tr("跳到最后一个音符起始位置的下一格，允许长条和星星重叠。"));
        var pasteRow = Pair(Label(Tr("粘贴后跳转到"), 14, Palette.Text), pasteOptions, "*,294");
        pasteRow.IsVisible = original.AutoAdvanceAfterPaste;
        advancePaste.IsCheckedChanged += (_, _) => pasteRow.IsVisible = advancePaste.IsChecked == true;
        var editing = SettingPage(Tr("操作设置"), "M3,8 A7,7 0 0 1 17,8 V12 A7,7 0 0 1 3,12 Z M3,8 H17 M10,1 V8",
            SettingTitle(Tr("鼠标操作")), delayRow, hint, Rule(), mergeHeads, Rule(), advancePaste, pasteRow);
        bool convert = original.ConvertSimaiInput;
        var widthMode = Options([Tr("自动转换"), Tr("保持原样")], convert ? 0 : 1, i => convert = i == 0);
        widthMode.Tag = "simai-width";
        var complete = SettingCheck("simai-complete", Tr("自动补全"), original.CompleteSimai);
        ToolTip.SetTip(complete, Tr("补全括号、时值、细分和 AlphaSimai 指令。Tab 接受，Esc 收起。"));
        var guides = SettingCheck("simai-guides", Tr("节拍辅助线"), original.BeatGuides);
        var confirm = SettingCheck("simai-confirm", Tr("智能简化前确认"), !original.SkipSimplifyPrompt);
        var simai = SettingPage(Tr("Simai 编辑器"), "M7 5L1 11L7 17 M17 5L23 11L17 17 M14 2L10 20",
            SettingTitle(Tr("输入")), Pair(Label(Tr("全角字符"), 14, Palette.Text), widthMode, "*,270"), complete,
            Rule(), SettingTitle(Tr("显示与整理")), guides, confirm);

        string[] choices = [Tr("仅手动"), Tr("保存时"), Tr("播放或预览时"), Tr("每次修改时")];
        string[] explanations = [Tr("仅从「无理」菜单启动检测。"), Tr("手动检测，或在成功保存工程后检测。"),
            Tr("手动、保存、启动播放或进入预览时检测。"), Tr("包含前面所有时机，并在每次有效的谱面修改后检测。")];
        Grid Timing(string name, CheckTiming current, out ComboBox choice)
        {
            var box = choice = Choice(choices, (int)current);
            AutomationProperties.SetName(box, name);
            var row = Pair(Label(name, 14, Palette.Text), box, "*,214");
            ToolTip.SetTip(row, explanations[(int)current]);
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedIndex >= 0) ToolTip.SetTip(row, explanations[box.SelectedIndex]);
            };
            return row;
        }
        var scales = StudioSettings.PreviewScales;
        int previewPercent = original.PreviewPercent;
        var resolution = Options(scales.Select(x => x + "%").ToArray(), Array.IndexOf(scales, previewPercent),
            i => previewPercent = scales[i]);
        resolution.Tag = "preview-resolution";
        var resolutionRow = Pair(Label(Tr("预览分辨率"), 14, Palette.Text), resolution, "*,270");
        ToolTip.SetTip(resolutionRow, Tr("仅调整实时预览的渲染分辨率，不影响导出。"));
        var gpu = SettingCheck("gpu-composition", Tr("GPU 合成"), original.GpuComposition, experimental: true);
        ToolTip.SetTip(gpu, Tr("自动编码时，使用 NVIDIA 显卡合成单段背景视频与谱面。不支持时自动切回 CPU 合成。"));
        var incremental = SettingCheck("incremental-rendering", Tr("增量渲染"), original.IncrementalRendering);
        ToolTip.SetTip(incremental, Tr("MP4 导出复用未变化的画面。限体积导出除外。缓存最多保留 3 GiB。"));
        var idle = SettingCheck("idle-pre-render", Tr("空闲时预渲染"), original.IdlePreRender);
        ToolTip.SetTip(idle, Tr("空闲 15 秒后按当前视频设置生成缓存。编辑、播放或导出时暂停。"));
        idle.IsEnabled = incremental.IsChecked == true;
        incremental.IsCheckedChanged += (_, _) => idle.IsEnabled = incremental.IsChecked == true;
        var clearCache = new Button { Content = Tr("清空视频缓存"), Padding = new Thickness(5, 4) };
        clearCache.Classes.Add("flat");
        clearCache.IsEnabled = !_exports.Busy;
        clearCache.Click += async (_, _) =>
        {
            DeferPreRender();
            _idleCleared = true;
            clearCache.IsEnabled = false;
            try
            {
                await VideoCache.Gate.WaitAsync();
                try { await Task.Run(() => VideoCache.Prune(clear: true)); }
                finally { VideoCache.Gate.Release(); }
                clearCache.Content = Tr("已清空");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                clearCache.IsEnabled = true;
                Error(ex.Message);
            }
        };
        var performance = SettingPage(Tr("性能"), "M1,16 V11 H5 V16 Z M8,16 V6 H12 V16 Z M15,16 V1 H19 V16 Z",
            SettingTitle(Tr("实时预览")), resolutionRow, Rule(),
            SettingTitle(Tr("无理检测")),
            Timing(Tr("静态检测时机"), _settings.Static, out var staticTime), Rule(),
            Timing(Tr("动态检测时机"), _settings.Dynamic, out var dynamicTime), Rule(),
            Pair(SettingTitle(Tr("视频导出")), clearCache, "*,Auto"), gpu, incremental, idle);
        var reach = ReachPage(original.Reach, out var readReach, out var resetReach, out var validateReach);
        var components = ComponentSettings(category, original.RhythmEngine, out var readEngine, out var resetEngine, out var unsubscribeBeats);
        var shortcuts = ShortcutPage(original.Shortcuts, out var readShortcuts, out var resetShortcuts, out var endCapture);
        var componentPage = SettingPage(Tr("组件"), PackageIcon, components);
        var reverseTouchHold = SettingCheck("reverse-touch-hold", Tr("Touch Hold 反转"), original.ReverseTouchHold);
        ToolTip.SetTip(reverseTouchHold, Tr("让进度环从满圈开始逆时针收回。"));
        var extras = SettingPage(Tr("彩蛋设置"),
            "M10 1 C6 1 2 9 2 13 A8 8 0 0 0 18 13 C18 9 14 1 10 1 Z M3 10 L6 12 L10 9 L14 12 L17 10",
            reverseTouchHold);
        var tabs = new TabControl
        {
            TabStripPlacement = Dock.Left, Items = { general, editing, performance,
                componentPage, reach, shortcuts, simai, extras }, SelectedIndex = page,
            Padding = default, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
        tabs.Classes.Add("preferences");
        tabs.SelectionChanged += (_, _) => { if (tabs.SelectedItem != shortcuts) endCapture(); };
        var initial = new StudioSettings();
        var resets = new Dictionary<TabItem, Action>
        {
            [general] = () =>
            {
                autoSave.IsChecked = initial.AutoSaveEnabled;
                minutes.Text = Num(initial.AutoSaveMinutes);
                history.Text = Num(initial.AutoSaveHistory);
                SelectLanguage(initial.Language);
                appearance = initial.Appearance;
                SelectOption(themes, (int)appearance);
            },
            [editing] = () =>
            {
                delay.Text = Num(initial.MoveDelay);
                mergeHeads.IsChecked = initial.AutoMergeSlideHeads;
                advancePaste.IsChecked = initial.AutoAdvanceAfterPaste;
                pasteFromEnd = initial.PasteFromEnd;
                SelectOption(pasteOptions, pasteFromEnd ? 0 : 1);
            },
            [performance] = () =>
            {
                staticTime.SelectedIndex = (int)initial.Static;
                dynamicTime.SelectedIndex = (int)initial.Dynamic;
                previewPercent = initial.PreviewPercent;
                SelectOption(resolution, Array.IndexOf(scales, previewPercent));
                gpu.IsChecked = initial.GpuComposition;
                incremental.IsChecked = initial.IncrementalRendering;
                idle.IsChecked = initial.IdlePreRender;
            },
            [componentPage] = resetEngine,
            [reach] = resetReach,
            [shortcuts] = resetShortcuts,
            [extras] = () => reverseTouchHold.IsChecked = initial.ReverseTouchHold,
            [simai] = () =>
            {
                convert = initial.ConvertSimaiInput;
                SelectOption(widthMode, convert ? 0 : 1);
                complete.IsChecked = initial.CompleteSimai;
                guides.IsChecked = initial.BeatGuides;
                confirm.IsChecked = !initial.SkipSimplifyPrompt;
            }
        };
        var defaults = Btn(Tr("恢复本页默认值"), () =>
        {
            if (tabs.SelectedItem is TabItem current) resets[current]();
        });
        defaults.Tag = "settings-reset-page";
        defaults.Classes.Add("flat");
        var all = new MenuItem { Header = Tr("恢复全部设置…") };
        var more = new Button
        {
            Tag = "settings-reset-menu", Width = 30, Padding = default,
            Content = LineIcon("M2 6L8 12L14 6", size: 12),
            ContextMenu = new ContextMenu { Items = { all }, Placement = PlacementMode.Top }
        };
        more.Classes.Add("flat");
        Describe(more, Tr("更多选项"));
        more.Click += (_, _) => more.ContextMenu.Open(more);
        all.Click += async (_, _) =>
        {
            endCapture();
            if (await Dialog(Tr("恢复全部设置"), [new TextBlock { Text = Tr("恢复所有设置的默认值，保留已安装的组件。"),
                TextWrapping = TextWrapping.Wrap }], Tr("重置"), Tr("取消")) == 1)
                foreach (var reset in resets.Values) reset();
        };
        var resetBar = new StackPanel { Orientation = Orientation.Horizontal, Children = { defaults, more } };
        var content = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 14 };
        var bottomRule = Rule();
        Grid.SetRow(tabs, 1);
        Grid.SetRow(bottomRule, 2);
        content.Children.Add(Rule());
        content.Children.Add(tabs);
        content.Children.Add(bottomRule);
        StudioSettings? saved = null;
        await Sheet(Tr("MaiForge 设置"), content, [Tr("应用"), Tr("取消")], 1232, result =>
        {
            endCapture();
            if (result != 1) { unsubscribeBeats(); return true; }
            if (!ValidateSaving())
            {
                tabs.SelectedIndex = 0;
                (minutes.Classes.Contains("invalidValue") ? minutes : history).Focus();
                return false;
            }
            if (!Valid()) { tabs.SelectedIndex = 1; delay.Focus(); return false; }
            if (!validateReach()) { tabs.SelectedIndex = 4; return false; }
            var chosen = readReach();
            int interval = CountValue(minutes, StudioSettings.MaxAutoSaveMinutes);
            int keep = CountValue(history, MaiForgeProjectSession.MaxHistoryLimit);
            var next = _settings with
            {
                AutoSaveEnabled = autoSave.IsChecked == true,
                AutoSaveMinutes = interval > 0 ? interval : original.AutoSaveMinutes,
                AutoSaveHistory = keep > 0 ? keep : original.AutoSaveHistory,
                Static = (CheckTiming)staticTime.SelectedIndex, Dynamic = (CheckTiming)dynamicTime.SelectedIndex,
                GpuComposition = gpu.IsChecked == true, IncrementalRendering = incremental.IsChecked == true,
                IdlePreRender = idle.IsChecked == true,
                PreviewPercent = previewPercent,
                ReverseTouchHold = reverseTouchHold.IsChecked == true,
                RhythmEngine = readEngine(),
                Shortcuts = readShortcuts().Save(),
                ConvertSimaiInput = convert, CompleteSimai = complete.IsChecked == true,
                BeatGuides = guides.IsChecked == true, SkipSimplifyPrompt = confirm.IsChecked != true,
                Appearance = appearance, MoveDelay = Number(delay.Text), AutoMergeSlideHeads = mergeHeads.IsChecked == true, Language = language,
                AutoAdvanceAfterPaste = advancePaste.IsChecked == true, PasteFromEnd = pasteFromEnd,
                TouchWarning = chosen.Warning, TouchRisk = chosen.Risk,
                TouchSwipeSpeed = chosen.SwipeSpeed,
                TailWarningSeconds = chosen.TailWarningSeconds,
                TailSevereSeconds = chosen.TailSevereSeconds,
                AllowSlideDetour = chosen.AllowSlideDetour, SlideDetourSpeed = chosen.SlideDetourSpeed,
                IgnoreSharedHeadEx = chosen.IgnoreSharedHeadEx,
                AllowSharedSlide = chosen.AllowSharedSlide, SharedSlideRange = chosen.SharedSlideRange,
                SlideRiskRadius = chosen.SlideRiskRadius, SlideWarningRadius = chosen.SlideWarningRadius
            };
            try { Persist(next); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Error(e.Message);
                return false;
            }
            saved = next;
            unsubscribeBeats();
            return true;
        }, footer: resetBar, reverseButtons: true, pageHeight: 672);
        if (saved == null) return;
        if (saved.ReverseTouchHold != original.ReverseTouchHold) SetDisplay(_display);
        if (saved.PreviewPercent != original.PreviewPercent) Field.InvalidateVisual();
        if (!saved.CompleteSimai) CloseCompletion();
        if (saved.BeatGuides != original.BeatGuides) UpdateCaret();
        if (saved.RhythmEngine != original.RhythmEngine) ForgetRhythm(keepTempoLock: true);
        if (saved.IdlePreRender != original.IdlePreRender || saved.IncrementalRendering != original.IncrementalRendering)
        {
            _idleCleared = false;
            _idleCompleted = null;
            DeferPreRender();
        }
        if (saved.AutoSaveEnabled != original.AutoSaveEnabled || saved.AutoSaveMinutes != original.AutoSaveMinutes)
            ConfigureAutoSave();
        if (saved.Appearance != original.Appearance)
        {
            Palette.Apply(saved.Appearance);
            RefreshDifficulties();
            Redraw();
            OutputTimeline.InvalidateVisual();
        }
        _shortcuts = readShortcuts();
        if (saved.Language != InterfaceLanguage.Current) ChangeLanguage(saved.Language);
        else if (saved.Shortcuts != null || original.Shortcuts != null)
        {
            RefreshCommandLabels();
            foreach (var button in Inspector.Children.OfType<Button>().Where(b => b.Tag is Shortcut.Chain))
                button.Content = _shortcuts.Caption(Shortcut.Chain, Tr("连续绘制"), "    ");
        }
        if (RhythmView && saved.RhythmEngine != original.RhythmEngine && saved.Language == original.Language)
            BuildMediaPanel();
        if (saved.Reach != original.Reach) RefreshAnalysisLimits();
        Info(Tr("MaiForge 设置已应用"));
    }
}
