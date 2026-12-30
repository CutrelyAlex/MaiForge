// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private int _videoPage, _batchVideoPage = 4;

    private static Grid VideoSwitch(string name, bool value, Action<bool> change)
    {
        var row = CoverCheck(name, value, change);
        row.Children[1].Classes.Add("videoSwitch");
        row.MinHeight = 30;
        return row;
    }

    private Button BatchEntry()
    {
        bool batch = BatchVideo;
        var button = Btn("", () =>
        {
            StopAudition();
            _batchMode = !batch;
            _batchVideoPage = 4;
            BuildExportPanel();
        });
        button.Tag = "export-batch";
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Background = batch ? Palette.Tint : Palette.Input;
        button.Padding = new Thickness(10, 7);
        string action = batch ? Tr("返回单曲") : Tr("打开");
        var icon = LineIcon("M3 7L12 3 21 7 12 11Z M3 12L12 16 21 12 M3 17L12 21 21 17", Palette.Accent);
        button.Content = Pair(Pair(icon, Label(Tr("批量模式"), 13, Palette.Text), "Auto,*"),
            Pair(Label(action, 12), LineIcon("M9 6L15 12 9 18", size: 10), "Auto,Auto"), "*,Auto");
        Describe(button, batch ? action : Tr("批量模式"));
        return button;
    }

    private Button VideoDestination(out Action<string> update)
    {
        var path = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        var folder = LineIcon("M3 6V4H10L12 7H21V10 M3 6V20H19L22 10H6L3 20", size: 15);
        var button = Btn("", () => Run(PickExportPath));
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Background = Palette.Input;
        button.Padding = new Thickness(9, 5);
        button.Content = Pair(Pair(folder, path, "Auto,*"), LineIcon("M9 6L15 12 9 18", size: 11), "*,Auto");
        var copy = new MenuItem { Header = Tr("复制") };
        copy.Click += (_, _) => Run(async () =>
        {
            if (Clipboard != null) await Clipboard.SetTextAsync(Destination(OutputKind));
        });
        button.ContextMenu = new ContextMenu { Items = { copy } };
        string? last = null;
        update = full =>
        {
            if (last == full) return;
            last = full;
            string relative = Path.GetRelativePath(OutputDirectory, full);
            path.Text = Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                ? full : "outputs / " + relative.Replace(Path.DirectorySeparatorChar.ToString(), " / ");
            Describe(button, Tr("选择位置") + "  ·  " + full);
        };
        return button;
    }

    // Each group owns a scroll viewer. Switching groups never rebuilds the controls or resets playback.
    private Action VideoPages(Grid layout, StackPanel top, ScrollViewer first, StackPanel[] pages, out Action<int> navigate)
    {
        bool batch = BatchVideo;
        string[] labels = [Tr("画面"), Tr("片头"), Tr("混音"), Tr("编码"), Tr("来源")];
        int[] order = batch ? [4, 0, 1, 2, 3] : [0, 1, 2, 3];
        var views = new List<ScrollViewer>();
        foreach (int page in order)
        {
            var body = pages[page];
            body.Margin = new Thickness(2, 6, 14, 12);
            body.Spacing = page == 4 ? 5 : 9;
            var scroll = first;
            if (first.Content != body)
            {
                scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                Grid.SetRow(scroll, 1);
                layout.Children.Add(scroll);
            }
            views.Add(scroll);
        }

        void Activate(int index)
        {
            if (batch) _batchVideoPage = order[index]; else _videoPage = order[index];
            for (int i = 0; i < views.Count; i++) views[i].IsVisible = i == index;
        }
        var tabs = Options(order.Select(i => labels[i]).ToArray(), -1, Activate);
        void Show(int page)
        {
            int selected = Array.IndexOf(order, page);
            SelectOption(tabs, selected);
            Activate(selected);
        }
        foreach (ToggleButton tab in tabs.Children)
        {
            tab.Classes.Add("category");
            if (tab.Content is string label && label.Length > 5) tab.FontSize = batch ? 10 : 11;
        }
        top.Children.Add(new Border
        {
            Child = tabs, CornerRadius = new(9), Background = Palette.Input,
            Margin = new Thickness(2, 0, 14, 6), Padding = new Thickness(3)
        });

        var name = new TextBlock { FontSize = 13, Foreground = Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis };
        var identity = Pair(LineIcon(FilmIcon), name, "Auto,*");
        var shortcuts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button Link(int page, string id, string hint)
        {
            var button = Btn("", () => Show(page));
            button.Tag = "video-" + id;
            button.Padding = new Thickness(8, 4);
            button.FontSize = 12;
            button.CornerRadius = new(6);
            Describe(button, hint);
            shortcuts.Children.Add(button);
            return button;
        }
        var range = Link(batch ? 4 : 0, "range", batch ? labels[4] : Tr("范围"));
        var format = Link(0, "format", labels[0]);
        var opening = Link(1, "intro", labels[1]);
        var mix = Link(2, "mix", labels[2]);
        var encoder = Link(3, "encoder", labels[3]);
        var fit = new Viewbox { Child = shortcuts, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Right };
        var bar = Pair(identity, fit, "*,Auto");
        bar.Margin = new Thickness(12, 7);
        bar.SizeChanged += (_, _) =>
        {
            identity.IsVisible = bar.Bounds.Width >= 625;
            fit.MaxWidth = Math.Max(1, bar.Bounds.Width - (identity.IsVisible ? 144 : 8));
        };
        VideoHeader.Child = bar;
        navigate = Show;
        Show(batch ? _batchVideoPage : _videoPage);
        return () =>
        {
            name.Text = batch ? BatchTitle.Text : (Doc.Metadata.Title ?? Tr("未命名")) + "     " + Difficulty(_id) + "  " + Chart.Level;
            ToolTip.SetTip(name, name.Text);
            range.Content = batch ? Tr("批量模式") : _rangeMode switch
            {
                1 => Tr("当前选区"), 2 => Tr("A/B 区间"), 3 => Tr("自定义"), _ => Tr("整曲")
            };
            format.Content = $"{OutputSize.Height}p · {VideoFps} fps";
            ToolTip.SetTip(format, $"{OutputSize.Width} × {OutputSize.Height}  ·  {VideoFps} fps");
            opening.Content = !WholeMovie ? (_freezeStart ? Tr("起点定格") : Tr("无片头")) :
                _introSeconds > 0 ? (_introTrailer ? Tr("PV 预告") : Tr("经典片头")) : _leadIn ? Tr("倒数") : Tr("无片头");
            mix.Content = (_mixAnswer, _mixNotes) switch
            {
                (true, true) => Tr("正解音") + " + " + Tr("音符音"), (true, false) => Tr("正解音"),
                (false, true) => Tr("音符音"), _ => Tr("原曲")
            };
            encoder.Content = _badRate ? "⚠ " + Tr("编码") :
                _videoEncoder == ExportEncoder.Automatic && _rateMode != 2 ? Tr("自动编码") : Tr("软件编码");
        };
    }
}
