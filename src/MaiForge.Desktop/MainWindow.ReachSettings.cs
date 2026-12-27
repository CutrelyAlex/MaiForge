// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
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
                d.C.Scale(Playfield.Scale(w, h, display.Zoom));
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
        const string yellow = "#FFBD5E", red = "#FF8896", quiet = "#8ADBC8";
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
                grades[i].Foreground = Brush.Parse(i >= next.Risk ? red : i >= next.Warning ? yellow : quiet);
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
            var caption = Label(pads, 12, "#E1E6EE");
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            var grade = grades[i] = Label("", 12);
            grade.HorizontalAlignment = HorizontalAlignment.Center;
            var panel = Section(caption, ReachPreview(a, b), grade);
            panel.Spacing = 3;
            Place(new Border
            {
                Background = Brush.Parse("#131519"), CornerRadius = new(6),
                Padding = new Thickness(0, 7), Child = panel
            }, 0, i + 1);
            Place(warnings[i] = Choice(i, false, pads), 1, i + 1);
            Place(risks[i] = Choice(i, true, pads), 2, i + 1);
        }
        Refresh(initial);
        var swipeSpeed = NumberBox(initial.SwipeSpeed);
        var tailWarning = NumberBox(initial.TailWarningSeconds);
        var tailSevere = NumberBox(initial.TailSevereSeconds);
        var detour = new CheckBox
        {
            IsChecked = initial.AllowSlideDetour, Tag = "slide-detour",
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            FlowDirection = FlowDirection.RightToLeft,
            Content = new StackPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                Orientation = Orientation.Horizontal, Spacing = 9, Children =
                {
                    Label(Tr("允许暂时离开星星进行双押"), 14, "#EDF2F8"),
                    Label(Tr("实验功能"), 11, "#91C9F6")
                }
            }
        };
        AutomationProperties.SetName(detour, Tr("允许暂时离开星星进行双押"));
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
            valuesHint.Foreground = Brush.Parse("#FF9A76");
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
        var movement = Section(
            Pair(SettingTitle(Tr("Touch 快速横扫")), NumberRow(Tr("最大速度（毫米/秒）"), swipeSpeed), "186,*"),
            Rule(), Pair(SettingTitle(Tr("星星途经按键")), tailRows, "186,*"),
            Rule(), detour, detourRow,
            valuesHint);
        movement.Spacing = 7;
        read = () => new(limits.Warning, limits.Risk,
            ReadValue(swipeSpeed, TouchLimits.MinSwipeSpeed, TouchLimits.MaxSwipeSpeed, out double speed) ? speed : TouchLimits.DefaultSwipeSpeed,
            ReadValue(tailWarning, TouchLimits.MinTailThreshold, TouchLimits.MaxTailThreshold, out double warning) ? warning : TouchLimits.DefaultTailWarningSeconds,
            ReadValue(tailSevere, TouchLimits.MinTailThreshold, TouchLimits.MaxTailThreshold, out double severe) ? severe : TouchLimits.DefaultTailSevereSeconds,
            detour.IsChecked == true,
            ReadValue(detourSpeed, TouchLimits.MinSwipeSpeed, TouchLimits.MaxSwipeSpeed, out double limit) ? limit : initial.SlideDetourSpeed);
        reset = () =>
        {
            Refresh(new());
            swipeSpeed.Text = Num((decimal)TouchLimits.DefaultSwipeSpeed);
            tailWarning.Text = Num((decimal)TouchLimits.DefaultTailWarningSeconds);
            tailSevere.Text = Num((decimal)TouchLimits.DefaultTailSevereSeconds);
            detour.IsChecked = false;
            detourSpeed.Text = Num((decimal)TouchLimits.DefaultSlideDetourSpeed);
            ValidateValues();
        };
        var title = SettingTitle(Tr("单手跨度"));
        ToolTip.SetTip(title, Tr("一手打 5 号键，另一手同时点中青色连线两端。选择下方字母设置分界，所选示例也计入该等级。"));
        return SettingPage(Tr("无理检测"), "M10,1 A9,9 0 1 1 9.99,1 M10,5 V11 M10,15 V15.5",
            title, grid, Rule(), movement);

        static Grid NumberRow(string name, TextBox input) => Pair(Label(name, 14, "#EDF2F8"), input, "*,102");
        static TextBox NumberBox(double value) => new()
        {
            Text = Num((decimal)value), MinHeight = 32, Width = 102,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
    }
}
