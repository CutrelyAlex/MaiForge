// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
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

    private Button PathPicker(string tag, string action, Func<string?> readPath, Func<Task> choose,
        out Action refresh, string? hint = null)
    {
        var label = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.LeadingCharacterEllipsis };
        var folder = LineIcon("M3 6V4H10L12 7H21V10 M3 6V20H19L22 10H6L3 20", size: 16);
        var button = new Button { HorizontalAlignment = HorizontalAlignment.Stretch };
        button.Tag = tag;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Background = Palette.Input;
        button.Padding = new Thickness(9, 5);
        button.Content = Pair(Pair(folder, label, "Auto,*"), LineIcon("M9 6L15 12 9 18", size: 11), "*,Auto");
        var copy = new MenuItem { Header = Tr("复制") };
        copy.Click += (_, _) => Run(async () =>
        {
            if (Clipboard != null && readPath() is { Length: > 0 } full) await Clipboard.SetTextAsync(full);
        });
        button.ContextMenu = new ContextMenu { Items = { copy } };
        string? last = null;
        void Update()
        {
            string? full = readPath();
            if (last == full && !string.IsNullOrEmpty(label.Text)) return;
            last = full;
            copy.IsEnabled = !string.IsNullOrEmpty(full);
            if (string.IsNullOrEmpty(full)) label.Text = action;
            else
            {
                string file = Path.TrimEndingDirectorySeparator(full);
                var parent = Path.GetFileName(Path.GetDirectoryName(file));
                label.Text = string.IsNullOrEmpty(parent) ? file : parent + " / " + Path.GetFileName(file);
            }
            Describe(button, string.Join(Environment.NewLine, new[] { action, full, hint }.Where(s => !string.IsNullOrEmpty(s))));
        }
        button.Click += (_, _) => Run(async () => { await choose(); Update(); });
        refresh = Update;
        Update();
        return button;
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
        return ToolRail(tools, _mediaMode, "media-", 1, mode =>
        {
            _mediaMode = mode;
            BuildMediaPanel();
            ShowOutputHint();
        }, RhythmView ? ComponentCategory.Beats : ComponentCategory.Media, out title);
    }

    private Control ExportNavigation(out Control title)
    {
        return ToolRail([
            (0, "chart", Tr("谱面"), Tr("导出谱面"), "M4 3H15L20 8V21H4Z M14 3V9H20 M8 12H16 M8 16H14"),
            (1, "video", Tr("视频"), Tr("导出视频"), FilmIcon),
            (2, "audio", Tr("音频"), Tr("音频") + "  ·  WAV", MusicIcon),
            (3, "gif", "GIF", "GIF", "M4 5H20V19H4Z M9 8L15 12L9 16Z"),
            (4, "cover", Tr("封面"), Tr("封面"), "M3 4H21V20H3Z M3 16L9 10L14 15L17 12L21 16 M15 8H16")
        ], _exportTab, "export-", 3, index =>
        {
            StopAudition();
            _exportTab = index;
            _exportError = null;
            BuildExportPanel();
        }, _exportTab == 1 ? ComponentCategory.Transition : ComponentCategory.Media, out title);
    }

    private Control ToolRail((int Mode, string Id, string Text, string Title, string Icon)[] tools,
        int selected, string prefix, int separator, Action<int> switchTo, ComponentCategory category, out Control title)
    {
        var current = tools.Single(item => item.Mode == selected);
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
            button.Tag = prefix + id;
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
            if (tool.Mode == separator) items.Children.Add(Rule());
            items.Children.Add(Item(tool.Id, tool.Text, tool.Title, tool.Icon, tool.Mode == selected, () =>
            {
                if (selected != tool.Mode) switchTo(tool.Mode);
            }));
        }
        var settings = Item("components", Tr("组件"), Tr("组件"), PackageIcon, false,
            () => Run(() => OpenPreferences(3, category)));
        var rail = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(5, 8) };
        rail.Children.Add(new ScrollViewer { Content = items, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Grid.SetRow(settings, 1);
        rail.Children.Add(settings);
        return rail;
    }
}
