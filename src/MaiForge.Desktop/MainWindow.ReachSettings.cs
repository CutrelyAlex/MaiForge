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

    private TabItem ReachPage(TouchLimits initial, out Func<TouchLimits> read, out Action reset)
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
        read = () => limits;
        reset = () => Refresh(new());
        return SettingPage(Tr("无理检测"), "M10,1 A9,9 0 1 1 9.99,1 M10,5 V11 M10,15 V15.5",
            SettingTitle(Tr("单手跨度")),
            Label(Tr("一手打 5 号键，另一手同时点中青色连线两端。选择下方字母设置分界，所选示例也计入该等级。"), 12),
            grid, Rule(),
            Label(Tr("动态检测会给出黄色分手建议。达到红线时标为高风险。兼顾 TouchHold 时也按此分级。"), 12, "#AAB5C5"));
    }
}
