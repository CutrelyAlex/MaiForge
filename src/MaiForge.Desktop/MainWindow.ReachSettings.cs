// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private StudioCanvas ReachPreview(string first, string second)
    {
        var chart = SimaiDocument.Parse($"&inote_5=(120){{4}},,,,5/{first}/{second},,,,E").Difficulties[0];
        var scene = new Scene(chart);
        var display = new Display { Layers = new(Opacity: 75, Effects: false) };
        return new StudioCanvas
        {
            Height = 92, Focusable = false, IsHitTestVisible = false,
            Draw = (d, w, h) =>
            {
                // Use the editor skin without the current song's background or playback state.
                Playfield.DrawBase(d, w, h, display, null);
                Playfield.DrawNotes(d, w, h, scene, 1.989, display, _art);
                d.C.Save();
                d.C.Translate(w / 2, h / 2);
                d.C.Scale(display.FieldScale(w, h));
                var a = FieldGeometry.Zone(first);
                var b = FieldGeometry.Zone(second);
                var step = b - a;
                var inset = new SKPoint(66 * step.X / step.Length, 66 * step.Y / step.Length);
                d.Line(a + inset, b - inset, 0x58F8E1, 18);
                d.Ring(a, 67, 0x58F8E1, 14);
                d.Ring(b, 67, 0x58F8E1, 14);
                d.Ring(FieldGeometry.Key(5, display.Radius(.011)), 69, 0xFBA55A, 14);
                d.C.Restore();
            }
        };
    }

    private static StudioCanvas SharedSlidePreview(SharedSlideGeometry.Example example) => new()
    {
        Height = 84, Focusable = false, IsHitTestVisible = false,
        Draw = (d, w, h) =>
        {
            d.C.Save();
            d.C.Translate(w / 2, h / 2);
            d.C.Scale(Math.Min(w, h) / 1130);
            d.Ring(default, 480, 0x586170, 11);
            for (int i = 1; i <= 8; i++) d.Ring(FieldGeometry.Key(i), 22, 0x8792A1);
            void Trail(SKPoint[] points, uint color)
            {
                using var path = new SKPath();
                path.AddPoly(points, false);
                d.C.DrawPath(path, d.Color(color, 32));
            }
            Trail(example.Left, 0x58F8E1);
            Trail(example.Right, 0xFBA55A);
            d.Ring(example.Left[0], 48, 0xFFDE65);
            d.C.Restore();
        }
    };

    private const int ExampleGap = 29;
    private static Control SlideRadiusSettings(TouchLimits initial,
        out Func<(int Risk, int Warning)> read, out Action reset)
    {
        var presets = TouchLimits.SlidePresets;
        int risk = initial.SlideRiskRadius, warning = initial.SlideWarningRadius;
        bool updating = false;
        var title = SettingTitle(Tr("滑动接触范围"));
        var selection = Label("", 12, Palette.Accent);
        var preview = new StudioCanvas
        {
            Height = 120, Focusable = false, IsHitTestVisible = false, Tag = "slide-radius-preview",
            Draw = (d, w, h) => DrawSlideRadii(d, w, h, risk, warning)
        };
        var contact = Label("", 12);
        contact.HorizontalAlignment = HorizontalAlignment.Center;
        var diagram = Section(preview, contact);
        diagram.Spacing = 1;
        var example = new Border
        {
            Child = diagram, Background = Palette.Input, CornerRadius = new(7),
            Padding = new Thickness(4, 4, 4, 8), VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(example, Tr("普通星星示例。手心距 B5 边缘 29，红圈和黄圈分别表示两个接触半径。"));
        var red = Tr("高风险半径");
        var yellow = Tr("警告半径");
        Slider Radius(string tag, string name)
        {
            var slider = new Slider
            {
                Tag = tag, Minimum = 0, Maximum = TouchLimits.MaxSlideRadius, TickFrequency = 1,
                IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 5, MinWidth = 60,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(slider, name);
            return slider;
        }
        var inner = Radius("slide-risk-radius", red);
        var outer = Radius("slide-warning-radius", yellow);
        var innerValue = Label("", 14, Palette.Danger);
        var outerValue = Label("", 14, Palette.Warning);
        string PresetName(string name) => name == "点" && Language == "en-US" ? "Point" : Tr(name);
        var choices = Options(presets.Select(p => PresetName(p.Name)).ToArray(), -1, i =>
        {
            inner.Value = presets[i].Risk;
            outer.Value = presets[i].Warning;
        });
        choices.Tag = "slide-hand-presets";
        for (int i = 0; i < presets.Length; i++)
        {
            var p = presets[i];
            ToolTip.SetTip(choices.Children[i], $"{red}  {p.Risk}   ·   {yellow}  {p.Warning}");
        }

        void Set(int high, int warn)
        {
            updating = true;
            inner.Value = risk = high;
            outer.Value = warning = warn;
            innerValue.Text = risk.ToString();
            outerValue.Text = warning.ToString();
            int match = Array.FindIndex(presets, p => p.Risk == risk && p.Warning == warning);
            SelectOption(choices, match);
            selection.Text = match < 0 ? Tr("自定义") : PresetName(presets[match].Name);
            contact.Text = risk >= ExampleGap ? Tr("红圈触及 B5") :
                warning >= ExampleGap ? Tr("仅黄圈触及 B5") : Tr("未触及 B5");
            contact.Foreground = risk >= ExampleGap ? Palette.Danger :
                warning >= ExampleGap ? Palette.Warning : Palette.Secondary;
            ToolTip.SetTip(inner, Fmt($"普通星星 {risk}  ·  Wi-Fi {TouchLimits.WifiRadius(risk):0.#}"));
            ToolTip.SetTip(outer, Fmt($"普通星星 {warning}  ·  Wi-Fi {TouchLimits.WifiRadius(warning):0.#}"));
            preview.InvalidateVisual();
            updating = false;
        }
        inner.ValueChanged += (_, _) =>
        {
            if (updating) return;
            int value = (int)Math.Round(inner.Value);
            Set(value, Math.Max(value, warning));
        };
        outer.ValueChanged += (_, _) =>
        {
            if (updating) return;
            int value = (int)Math.Round(outer.Value);
            Set(Math.Min(risk, value), value);
        };
        Set(risk, warning);
        read = () => (risk, warning);
        reset = () => Set(TouchLimits.DefaultSlideRiskRadius, TouchLimits.DefaultSlideWarningRadius);
        Grid RadiusRow(string name, Slider slider, TextBlock number) =>
            Pair(Label(name, 13, number.Foreground), Pair(slider, number, "*,30"), "115,*");
        var controls = Section(Pair(title, selection, "*,Auto"), choices, RadiusRow(red, inner, innerValue),
            RadiusRow(yellow, outer, outerValue),
            Label(Tr("内圈就能让其他星星提前完成时标红，仅外圈能触发时标黄。点模式只检查轨迹中心线和按键。"), 12));
        controls.Spacing = 5;
        var row = Pair(controls, example, "*,222");
        row.Tag = "slide-radii";
        row.ColumnSpacing = 18;
        return row;
    }

    private static void DrawSlideRadii(Ink d, float w, float h, int risk, int warning)
    {
        d.C.Clear(SKColors.Transparent);
        d.C.Save();
        float scale = Math.Min(w / 290, h / 195);
        d.C.Translate(w / 2, h / 2);
        d.C.Scale(scale);
        // B pads have a radius of 75. The same centre and scale stay fixed while
        // editing, so both the reach and the overlap can be compared directly.
        var pad = new SKPoint(-60, 0);
        var hand = new SKPoint(pad.X + 75 + ExampleGap, 0);
        d.Ring(pad, 75, 0x402DBFBC);
        d.Ring(pad, 75, 0x67D7D3, 2);
        d.Label("B5", pad, 23, 0x99F2EA);
        if (warning > risk)
        {
            d.Ring(hand, warning, 0x40F9B64D);
            d.Ring(hand, warning, 0xFFC465, 2.6f);
        }
        if (risk > 0)
        {
            d.Ring(hand, risk, 0x72DD4058);
            d.Ring(hand, risk, 0xFF798B, 2.6f);
        }
        d.Line(hand + new SKPoint(0, -82), hand + new SKPoint(0, 82), 0x559FACCA, 1.5f);
        d.Ring(hand, 6, 0x202332);
        d.Ring(hand, 4, 0xF7F9FF);
        d.C.Restore();
    }

    private TabItem ReachPage(TouchLimits initial, out Func<TouchLimits> read, out Action reset, out Func<bool> validate)
    {
        var limits = initial;
        var examples = TouchLimits.Examples;
        int count = examples.Length;
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("104," + string.Join(",", Enumerable.Repeat("*", count))),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto"), ColumnSpacing = 6, RowSpacing = 8
        };
        void Place(Control item, int row, int column)
        {
            Grid.SetColumn(item, column);
            Grid.SetRow(item, row);
            grid.Children.Add(item);
        }
        IBrush yellow = Palette.Warning, red = Palette.Danger, quiet = Palette.Accent;
        var warnings = new ToggleButton[count];
        var risks = new ToggleButton[count];
        var grades = new TextBlock[count];
        void Refresh(TouchLimits next)
        {
            limits = next;
            for (int i = 0; i < count; ++i)
            {
                warnings[i].IsChecked = i == next.Warning;
                risks[i].IsChecked = i == next.Risk;
                grades[i].Text = i >= next.Risk ? Tr("高风险") : i >= next.Warning ? Tr("警告") : Tr("不提示");
                grades[i].Foreground = i >= next.Risk ? red : i >= next.Warning ? yellow : quiet;
            }
        }
        var warning = Tr("开始标黄");
        var risk = Tr("开始标红");
        Place(Label(Tr("跨度示例"), 13), 0, 0);
        Place(Label(warning, 13, yellow), 1, 0);
        Place(Label(risk, 13, red), 2, 0);
        ToggleButton Choice(int index, bool isRisk, string pads)
        {
            var letter = ((char)('A' + index)).ToString();
            bool enabled = isRisk ? index > 0 : index < count - 1;
            var button = new ToggleButton
            {
                Content = enabled ? letter : "—", IsEnabled = enabled, Height = 30,
                Tag = (isRisk ? "risk-" : "warning-") + index,
                HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 13
            };
            button.Classes.Add(isRisk ? "reachRisk" : "reachWarning");
            string title = $"{(isRisk ? risk : warning)}  {letter}  ·  {pads}";
            AutomationProperties.SetName(button, title);
            ToolTip.SetTip(button, title);
            button.Click += (_, _) => Refresh(isRisk
                ? new(Math.Min(limits.Warning, index - 1), index)
                : new(index, Math.Max(limits.Risk, index + 1)));
            return button;
        }
        for (int i = 0; i < count; i++)
        {
            var (a, b) = examples[i];
            var pads = $"{a} + {b}";
            var caption = Label(pads, 12, Palette.Text);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            var grade = grades[i] = Label("", 12);
            grade.HorizontalAlignment = HorizontalAlignment.Center;
            var panel = Section(caption, ReachPreview(a, b), grade);
            panel.Spacing = 3;
            Place(new Border
            {
                Background = Palette.Input, CornerRadius = new(6),
                Padding = new Thickness(0, 7), Child = panel
            }, 0, i + 1);
            Place(warnings[i] = Choice(i, false, pads), 1, i + 1);
            Place(risks[i] = Choice(i, true, pads), 2, i + 1);
        }
        Refresh(initial);
        var swipeSpeed = NumberBox(initial.SwipeSpeed);
        var tailWarning = NumberBox(initial.TailWarningSeconds);
        var tailSevere = NumberBox(initial.TailSevereSeconds);
        var shared = SettingCheck("shared-slide", Tr("忽略单手可完成的同头双轨多押"), initial.AllowSharedSlide);
        var rangeTip = Tr("所选档及更近的同头双轨，单手模拟通过后不提示。仍需两手划动的组合保留多押检测。");
        ToolTip.SetTip(shared, rangeTip);
        int boundary = initial.SharedSlideRange;
        var pairs = SharedSlideGeometry.Examples;
        var letters = pairs.Select((_, i) => Label(((char)('A' + i)).ToString(), 13)).ToArray();
        var included = Label("", 13, Palette.Accent);
        void UpdateRange(int index)
        {
            boundary = index;
            included.Text = index == 0 ? "A" : $"A–{letters[index].Text}";
            for (int i = 0; i < letters.Length; i++)
                letters[i].Foreground = i <= index ? Palette.Accent : Palette.Secondary;
        }
        var range = Options(letters.Select(l => l.Text!).ToArray(), boundary, UpdateRange);
        range.Tag = "shared-slide-range";
        for (int i = 0; i < pairs.Length; i++)
        {
            var pair = pairs[i];
            var label = $"{pair.Start}{pair.First} + {pair.Start}{pair.Second}";
            var caption = Label(label, 12, Palette.Text);
            caption.HorizontalAlignment = letters[i].HorizontalAlignment = HorizontalAlignment.Center;
            var card = Section(letters[i], SharedSlidePreview(pair), caption);
            card.Spacing = 1;
            var button = (ToggleButton)range.Children[i];
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(1, 5);
            button.Content = card;
            AutomationProperties.SetName(button, $"{letters[i].Text}  ·  {label}");
        }
        UpdateRange(boundary);
        var rangeTitle = Section(Label(Tr("宽容范围"), 13), included);
        rangeTitle.VerticalAlignment = VerticalAlignment.Center;
        var sharedRange = Pair(rangeTitle, range, "104,*");
        ToolTip.SetTip(sharedRange, rangeTip);
        sharedRange.IsVisible = shared.IsChecked == true;
        shared.IsCheckedChanged += (_, _) =>
        {
            sharedRange.IsVisible = shared.IsChecked == true;
            if (sharedRange.IsVisible)
                Dispatcher.UIThread.Post(() => sharedRange.BringIntoView(), DispatcherPriority.Loaded);
        };
        var ignoreEx = SettingCheck("ignore-shared-head-ex", Tr("忽略同头星星起滑蹭保护套 Note"), initial.IgnoreSharedHeadEx);
        ToolTip.SetTip(ignoreEx, Tr("仅忽略同键保护套音符的起滑误触候选。动态确认的提前触发、叠键和撞尾仍会提示。"));
        var detour = SettingCheck("slide-detour", Tr("允许暂时离开星星进行双押"), initial.AllowSlideDetour, experimental: true);
        ToolTip.SetTip(detour, Tr("动态检测时，尝试离开单路星星接两枚 Tap，再回到轨迹。仅在模拟通过后显示手法提示。"));
        var detourSpeed = NumberBox(initial.SlideDetourSpeed);
        detourSpeed.Tag = "slide-detour-speed";
        AutomationProperties.SetName(detourSpeed, Tr("最大处理速度（毫米/秒）"));
        ToolTip.SetTip(detourSpeed, Fmt($"范围 {TouchLimits.MinSwipeSpeed}–{TouchLimits.MaxSwipeSpeed} mm/s  ·  默认 {TouchLimits.DefaultSlideDetourSpeed} mm/s"));
        var detourRow = NumberRow(Tr("最大处理速度（毫米/秒）"), detourSpeed);
        AutomationProperties.SetName(swipeSpeed, Tr("最大速度（毫米/秒）"));
        AutomationProperties.SetName(tailWarning, Tr("撞尾阈值（秒）"));
        AutomationProperties.SetName(tailSevere, Tr("严重撞尾阈值（秒）"));
        var valuesHint = Label("", 12);
        bool ReadValue(TextBox box, double min, double max, out double value)
        {
            value = 0;
            bool valid = TryNumber(box.Text, out decimal parsed) && parsed >= (decimal)min && parsed <= (decimal)max;
            if (valid) value = (double)parsed;
            box.Classes.Set("invalidValue", !valid);
            return valid;
        }
        bool ValidateValues()
        {
            bool speedOk = ReadValue(swipeSpeed, TouchLimits.MinSwipeSpeed, TouchLimits.MaxSwipeSpeed, out _);
            detourRow.IsVisible = detour.IsChecked == true;
            bool detourOk = !detourRow.IsVisible || ReadValue(detourSpeed, TouchLimits.MinSwipeSpeed, TouchLimits.MaxSwipeSpeed, out _);
            bool warningOk = ReadValue(tailWarning, TouchLimits.MinTailThreshold, TouchLimits.MaxTailThreshold, out double warningValue);
            bool severeOk = ReadValue(tailSevere, TouchLimits.MinTailThreshold, TouchLimits.MaxTailThreshold, out double severeValue);
            bool orderOk = warningOk && severeOk && severeValue <= warningValue;
            if (warningOk && severeOk && !orderOk) tailSevere.Classes.Set("invalidValue", true);
            valuesHint.Text = !speedOk ? Tr("请输入 100 到 5000 毫米每秒之间的扫击速度。") :
                !warningOk || !severeOk ? Tr("撞尾阈值须在 0.02 到 0.4 秒之间。") :
                !orderOk ? Tr("严重撞尾阈值不能大于撞尾阈值。") :
                !detourOk ? Tr("最大处理速度须在 100 到 5000 毫米每秒之间。") : "";
            valuesHint.IsVisible = !(speedOk && orderOk && detourOk);
            valuesHint.Foreground = Palette.Danger;
            return speedOk && orderOk && detourOk;
        }
        validate = ValidateValues;
        swipeSpeed.TextChanging += (_, _) => ValidateValues();
        tailWarning.TextChanging += (_, _) => ValidateValues();
        tailSevere.TextChanging += (_, _) => ValidateValues();
        detour.IsCheckedChanged += (_, _) => ValidateValues();
        detourSpeed.TextChanging += (_, _) => ValidateValues();
        ValidateValues();
        ToolTip.SetTip(swipeSpeed, Tr("按触区几何距离与判定窗口估算移动速度。速度上限越高，可采用的快速手法越多。") +
            "\n" + Fmt($"范围 {TouchLimits.MinSwipeSpeed}–{TouchLimits.MaxSwipeSpeed} mm/s  ·  默认 {TouchLimits.DefaultSwipeSpeed} mm/s"));
        ToolTip.SetTip(tailWarning, Tr("撞尾阈值须在 0.02 到 0.4 秒之间。"));
        ToolTip.SetTip(tailSevere, Tr("严重撞尾阈值不能大于撞尾阈值。"));
        var tailRows = Section(NumberRow(Tr("撞尾阈值（秒）"), tailWarning), NumberRow(Tr("严重撞尾阈值（秒）"), tailSevere));
        tailRows.Spacing = 6;
        var radiusSettings = SlideRadiusSettings(initial, out var readRadii, out var resetRadii);
        var movement = Section(
            Pair(SettingTitle(Tr("Touch 快速横扫")), NumberRow(Tr("最大速度（毫米/秒）"), swipeSpeed), "186,*"),
            Rule(), Pair(SettingTitle(Tr("星星途经按键")), tailRows, "186,*"),
            Rule(), radiusSettings,
            Rule(), shared, sharedRange,
            Rule(), ignoreEx,
            Rule(), detour, detourRow,
            valuesHint);
        movement.Spacing = 7;
        // Leave the right-aligned checkboxes clear of the overlay scrollbar.
        grid.Margin = movement.Margin = new Thickness(0, 0, 14, 0);
        read = () =>
        {
            var radii = readRadii();
            return new(limits.Warning, limits.Risk,
                ReadValue(swipeSpeed, TouchLimits.MinSwipeSpeed, TouchLimits.MaxSwipeSpeed, out double speed) ? speed : TouchLimits.DefaultSwipeSpeed,
                ReadValue(tailWarning, TouchLimits.MinTailThreshold, TouchLimits.MaxTailThreshold, out double warning) ? warning : TouchLimits.DefaultTailWarningSeconds,
                ReadValue(tailSevere, TouchLimits.MinTailThreshold, TouchLimits.MaxTailThreshold, out double severe) ? severe : TouchLimits.DefaultTailSevereSeconds,
                detour.IsChecked == true,
                ReadValue(detourSpeed, TouchLimits.MinSwipeSpeed, TouchLimits.MaxSwipeSpeed, out double limit) ? limit : initial.SlideDetourSpeed,
                ignoreEx.IsChecked == true, shared.IsChecked == true, boundary, radii.Risk, radii.Warning);
        };
        reset = () =>
        {
            Refresh(new());
            swipeSpeed.Text = Num((decimal)TouchLimits.DefaultSwipeSpeed);
            tailWarning.Text = Num((decimal)TouchLimits.DefaultTailWarningSeconds);
            tailSevere.Text = Num((decimal)TouchLimits.DefaultTailSevereSeconds);
            resetRadii();
            shared.IsChecked = false;
            UpdateRange(TouchLimits.DefaultSharedSlideRange);
            SelectOption(range, boundary);
            ignoreEx.IsChecked = false;
            detour.IsChecked = false;
            detourSpeed.Text = Num((decimal)TouchLimits.DefaultSlideDetourSpeed);
            ValidateValues();
        };
        var title = SettingTitle(Tr("单手跨度"));
        ToolTip.SetTip(title, Tr("一手打 5 号键，另一手同时点中青色连线两端。选择下方字母设置分界，所选示例也计入该等级。"));
        return SettingPage(Tr("无理检测"), "M10,1 A9,9 0 1 1 9.99,1 M10,5 V11 M10,15 V15.5",
            title, grid, Rule(), movement);

        static Grid NumberRow(string name, TextBox input) => Pair(Label(name, 14, Palette.Text), input, "*,102");
        static TextBox NumberBox(double value) => new()
        {
            Text = Num((decimal)value), MinHeight = 32, Width = 102,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
    }
}
