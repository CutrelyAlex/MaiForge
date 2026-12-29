// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private const string MusicIcon = "M2 10V14 M6 6V18 M10 2V22 M14 6V18 M18 8V16 M22 10V14";
    private const string RhythmIcon = "M2 12H6L9 3 14 21 17 12H22";
    private const string FilmIcon = "M3 4H21V20H3Z M7 4V20 M17 4V20 M3 9H7 M3 15H7 M17 9H21 M17 15H21 M7 12H17";
    private const string PackageIcon = "M3 7L12 2 21 7V17L12 22 3 17Z M3 7L12 12 21 7 M12 12V22 M8 4L17 9";

    private static Control LineIcon(string path, IBrush? color = null, double size = 16) =>
        new Avalonia.Controls.Shapes.Path
        {
            Width = size, Height = size, Data = Geometry.Parse(path), Stretch = Stretch.Uniform,
            StrokeThickness = 1.5, Stroke = color ?? Palette.Secondary, StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false
        };

    private static void Describe(Control item, string text)
    {
        AutomationProperties.SetName(item, text);
        ToolTip.SetTip(item, text);
    }

    private Control MediaNavigation(out Control title)
    {
        var tools = new (int Mode, string Id, string Text, string Title, string Icon)[]
        {
            (0, "audio", Tr("原曲"), Tr("处理原曲"), MusicIcon),
            (RhythmMode, "rhythm", Tr("对拍"), Tr("智能对拍"), RhythmIcon),
            (1, "video", Tr("视频"), Tr("处理视频"), FilmIcon),
            (3, "sync", Tr("对齐"), Tr("音画对齐"), "M3 8H18 M14 4L18 8 14 12 M21 16H6 M10 20L6 16 10 12"),
            (2, "compress", Tr("压缩"), Tr("批量压缩 PV"), "M3 7L12 3 21 7 12 11Z M3 12L12 16 21 12 M3 17L12 21 21 17")
        };
        var current = tools.Single(item => item.Mode == _mediaMode);
        var heading = Label(current.Title, 17, Palette.Accent);
        heading.FontWeight = FontWeight.SemiBold;
        title = Pair(heading, LineIcon(current.Icon, Palette.Accent), "*,24");

        Button Item(string id, string text, string tip, string path, bool active, Action click)
        {
            var color = active ? Palette.Accent : Palette.Secondary;
            var caption = Label(text, 11, color);
            caption.TextWrapping = TextWrapping.NoWrap;
            caption.TextAlignment = TextAlignment.Center;
            caption.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
            var button = Btn("", click);
            button.Tag = "media-" + id;
            button.Classes.Add("flat");
            button.Content = Section(LineIcon(path, color, 18),
                new Viewbox { Child = caption, StretchDirection = StretchDirection.DownOnly });
            button.Padding = new Thickness(1, 7);
            button.MinHeight = 58;
            if (active) button.Background = Palette.Tint;
            Describe(button, tip);
            return button;
        }

        var items = new StackPanel { Spacing = 5 };
        foreach (var tool in tools)
        {
            if (tool.Mode == 1) items.Children.Add(Rule());
            items.Children.Add(Item(tool.Id, tool.Text, tool.Title, tool.Icon, tool.Mode == _mediaMode, () =>
            {
                if (_mediaMode == tool.Mode) return;
                _mediaMode = tool.Mode;
                BuildMediaPanel();
                ShowOutputHint();
            }));
        }
        var settings = Item("components", Tr("组件"), Tr("组件"), PackageIcon, false,
            () => Run(() => OpenPreferences(3, RhythmView ? ComponentCategory.Beats : ComponentCategory.Media)));
        var rail = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(5, 8) };
        rail.Children.Add(new ScrollViewer { Content = items, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Grid.SetRow(settings, 1);
        rail.Children.Add(settings);
        return rail;
    }
}
