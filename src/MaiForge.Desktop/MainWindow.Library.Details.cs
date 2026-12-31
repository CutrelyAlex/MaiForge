// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed partial class LibraryPage
    {
        private string? _detailGroup;
        private readonly ScrollViewer _inspector = new();
        private void Details()
        {
            SelectMedia(Selected?.Source);
            if (Selected is not { } item)
            {
                if (_details.Child is Grid old) old.Children.Remove(_inspector);
                _inspector.Content = null;
                _details.Child = new Border { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                    Child = Text(Tr("选择曲目查看详情"), 13, Palette.Muted) };
                return;
            }
            var group = SelectedGroup;
            var level = item.Level(_level);
            var top = Inline();
            if (!Online)
            {
                top.Children.Add(Icon(Pin, item.Pinned ? Tr("取消置顶") : Tr("置顶"),
                    () => Change(index => index.Edit(item.File, old => old with { Pinned = !old.Pinned })), item.Pinned));
                top.Children.Add(Icon(Unlink, Tr("从曲库移除"), () => RemoveFile(item)));
            }
            var heading = Pair(Text(Tr("谱面详情"), 15, Palette.Text, true), top, "*,Auto");
            heading.Margin = new Thickness(0, 0, 0, 8);
            double side = Math.Clamp(_owner.Bounds.Height * (group.Length > 1 ? .185 : .25), 96, Compact ? 166 : 252);
            var picture = new Border { Width = side, Height = side, CornerRadius = new CornerRadius(11),
                ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center, Child = Jacket(item) };
            var info = new StackPanel { Spacing = 9, Margin = new Thickness(0, 0, 3, 10) };
            info.Children.Add(picture);
            info.Children.Add(Label(item.Title, 19, item.Missing ? Palette.Danger : Palette.Text));
            info.Children.Add(Text(item.Artist, 14, Palette.Secondary));
            if (group.Length > 1)
            {
                info.Children.Add(Rule());
                info.Children.Add(Text(Fmt($"同曲谱面  ·  {group.Length}"), 13, Palette.Muted, true));
                foreach (var version in group)
                {
                    var chart = version.Level(_query.Difficulty);
                    bool current = item.File == version.File;
                    string source = Online ? version.File[..8] : FolderName(Location(version));
                    var designer = Text(chart.Designer ?? source, 13, version.Missing ? Palette.Danger : current ? Palette.Accent : Palette.Text, current);
                    var button = _owner.Btn("", () => Select(version));
                    button.Content = Pair(Rows("Auto,Auto", designer, Text((Online ? "" : FormatName(version) + "  ·  ") + source, 11, Palette.Muted)),
                        Badge(LevelName(chart), LevelColor(chart.Id), Brush.Parse("#E41B1922")), "*,Auto");
                    button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    button.Padding = new Thickness(8, 6);
                    button.Background = current ? Palette.Tint : Palette.Input;
                    button.BorderBrush = current ? Palette.Outline : Palette.Line;
                    Describe(button, VersionSource(version));
                    info.Children.Add(button);
                }
            }
            info.Children.Add(Rule());
            if (!Online) info.Children.Add(Data(Tr("格式"), Text(FormatName(item), 13, item.Metadata.Alpha ? Palette.Info : Palette.Text)));
            var choices = new WrapPanel();
            // The remote download always contains the entire chart, including every difficulty.
            var full = Online ? _onlineItems.FirstOrDefault(x => x.Source == item.Source) ?? item : item;
            foreach (var d in full.Metadata.Difficulties)
            {
                if (d.Id == "?") continue;
                if (Online)
                {
                    var badge = Badge(Difficulty(d.Id) + "  " + LevelName(d), LevelColor(d.Id), Brush.Parse("#272333"));
                    badge.Margin = new Thickness(0, 2, 5, 3);
                    choices.Children.Add(badge);
                    continue;
                }
                var button = _owner.Btn("", () => Select(item, d.Id));
                bool current = level.Id == d.Id;
                var ink = LevelColor(d.Id);
                button.Content = Text(Difficulty(d.Id) + "  " + LevelName(d), 11, current ? Brush.Parse("#201823") : ink, true);
                button.Margin = new Thickness(0, 2, 5, 3);
                button.Padding = new Thickness(6, 3);
                button.Background = current ? ink : Brush.Parse("#272333");
                button.BorderBrush = current ? ink : Palette.Edge;
                choices.Children.Add(button);
            }
            if (choices.Children.Count > 0) info.Children.Add(Data(Tr("难度"), choices));
            info.Children.Add(Data(Tr("谱师"), Label(level.Designer ?? "—", 13, Palette.Text)));
            if (level.Bpm.HasValue || !Online) info.Children.Add(Data("BPM", Text(Tempo(level))));
            if (!Online)
            {
                string[] categories = Index.Categories;
                var category = Choice([Tr("未分类"), .. categories], Array.IndexOf(categories, item.Category) + 1);
                category.SelectionChanged += (_, _) =>
                {
                    var name = category.SelectedIndex > 0 ? categories[category.SelectedIndex - 1] : null;
                    if (name != item.Category) Change(index => index.Edit(item.File, e => e with { Category = name }));
                };
                info.Children.Add(Data(Tr("分类"), Pair(category, Icon(Plus, Tr("新增分类"), () => NewCategory(item)), "*,Auto")));
                if (item.LastOpened != null) info.Children.Add(Data(Tr("最近打开"), Text(item.LastOpened.Value.ToLocalTime().ToString("g"), 12, Palette.Secondary)));
                if (item.Missing) info.Children.Add(Label(Tr("文件缺失"), 13, Palette.Danger));
            }
            if (item.Source != null)
            {
                var url = "https://majdata.net/song?id=" + item.Source.Value.ToString("D");
                var source = _owner.Btn(Tr("复制来源链接"), () => _owner.Run(async () =>
                {
                    if (_owner.Clipboard == null) return;
                    await _owner.Clipboard.SetTextAsync(url);
                    _owner.Info(Tr("已复制来源链接"));
                }));
                source.Classes.Add("flat");
                Describe(source, url);
                info.Children.Add(source);
            }

            var bottom = new StackPanel { Spacing = 8 };
            if (!Online)
            {
                string location = Location(item);
                var path = Text(location, 12, item.Missing ? Palette.Danger : Palette.Muted);
                ToolTip.SetTip(path, item.File);
                bottom.Children.Add(Pair(LineIcon(Folder, Palette.Muted, 13), path, "Auto,*"));
            }
            var local = Online ? LocalCopy(item) : item;
            if (item.Source != null && !item.Missing && (local == null ||
                Path.GetFileName(local.File).Equals("maidata.txt", StringComparison.OrdinalIgnoreCase)))
                bottom.Children.Add(MediaOptions(item, local));
            string action = Online ? local != null ? Tr("查看本地谱面") : Tr("下载参考谱面") :
                item.Missing ? Tr("重新定位") : Tr("打开制谱");
            var open = _owner.Btn(action, () => Activate(item), true);
            open.Height = 41;
            open.IsEnabled = !Online || !_remoteBusy && (_download == null || local != null);
            if (Online || item.Missing) bottom.Children.Add(open);
            else bottom.Children.Add(Pair(open, Icon(Link, Tr("重新定位"), () => AddFile(item)), "*,Auto"));
            if (_details.Child is Grid previous) previous.Children.Remove(_inspector);
            if (_detailGroup != item.Group) _inspector.Offset = default;
            _detailGroup = item.Group;
            _inspector.Content = info;
            var pane = Rows("Auto,*,Auto", heading, _inspector, bottom);
            pane.Margin = new Thickness(Compact ? 11 : 17, 11, Compact ? 11 : 17, 16);
            _details.Child = pane;
        }

        private static Grid Data(string title, Control value) => Pair(Text(title, 12, Palette.Muted), value, "65,*");
        private string VersionSource(LibraryEntry item) => Online ? $"https://majdata.net/song?id={item.Source}" : item.File;
    }
}
