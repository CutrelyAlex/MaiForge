// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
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
        private readonly Dictionary<string, Border> _cards = new(StringComparer.OrdinalIgnoreCase);
        private static string Tempo(LibraryDifficulty level) => level.Bpm is decimal bpm ? Num(bpm) : "—";
        private static string LevelName(LibraryDifficulty d) => d.Level ?? "#" + d.Id;
        private static string FormatName(LibraryEntry item) => item.Metadata.Alpha ? "MajdataAlpha" : Tr("标准 Simai");
        private static string Location(LibraryEntry item) =>
            Path.GetFileName(item.File).Equals("maidata.txt", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(item.File)! : item.File;

        private static Border Badge(string text, IBrush? ink = null, IBrush? fill = null) => new()
        {
            Child = Text(text, 11, ink ?? Palette.Secondary, true), Background = fill ?? Palette.Input,
            CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 3), VerticalAlignment = VerticalAlignment.Center
        };

        private static IBrush LevelColor(string id) => Brush.Parse(id switch
        {
            "2" => "#77DF9C", "3" => "#FFDD83", "4" => "#FF8D91", "6" => "#F4F1FF", _ => "#D8B6FF"
        });

        private static StackPanel Levels(LibraryEntry item, int limit)
        {
            var levels = item.Metadata.Difficulties;
            var badges = Inline();
            badges.Spacing = 3;
            if (levels.Length > limit) badges.Children.Add(Badge("+" + (levels.Length - limit)));
            foreach (var d in levels.TakeLast(limit))
            {
                var badge = Badge(LevelName(d), LevelColor(d.Id), Brush.Parse("#E41B1922"));
                badge.MaxWidth = 55;
                badges.Children.Add(badge);
            }
            return badges;
        }

        private void Select(LibraryEntry item, string? level = null)
        {
            string? previous = Selected?.Group;
            _selected = item.File;
            _level = level;
            if (previous != null && _cards.TryGetValue(previous, out var before)) Highlight(before, false);
            if (_cards.TryGetValue(item.Group, out var card)) Highlight(card, true);
            Details();
        }

        private static void Highlight(Border card, bool active)
        {
            bool lost = card.Tag is true;
            card.BorderBrush = active ? Palette.Accent : lost ? Palette.Danger : Palette.Line;
            card.Background = lost ? Palette.DangerTint : active ? Palette.Tint : Palette.Raised;
        }

        private void RenderResults()
        {
            _cards.Clear();
            var body = new StackPanel { Margin = new Thickness(14, 12, 14, 16), Spacing = 10 };
            var groups = _groups.Skip(_page * PageSize).Take(PageSize).ToArray();
            if (groups.Length == 0)
            {
                string empty = Online ? _onlineStatus ?? Tr("没有匹配的曲目") :
                    Index.Items.Length == 0 ? Tr("添加谱面或扫描文件夹") : Tr("没有匹配的曲目");
                body.Margin = new Thickness(22, 65);
                body.HorizontalAlignment = HorizontalAlignment.Center;
                body.Children.Add(LineIcon(Online ? Globe : Books, Palette.Muted, 36));
                body.Children.Add(Label(empty, 16, Palette.Secondary));
                if (!Online && Index.Items.Length == 0)
                    body.Children.Add(Icon(Folder, Tr("添加扫描文件夹"), () => _owner.Run(AddFolder), caption: true, primary: true));
                else if (_query.Filters.Active)
                    body.Children.Add(_owner.Btn(Tr("清除筛选"), () => FilterBy(new())));
                else if (Online && !_remoteBusy)
                    body.Children.Add(_owner.Btn(Tr("重新搜索"), () => SearchOnline(0)));
            }
            else if (Index.List)
            {
                body.Spacing = 5;
                body.Children.Add(ListRow(null, 0));
                foreach (var group in groups) body.Children.Add(Card(group));
            }
            else
            {
                foreach (var section in groups.GroupBy(g => g.Any(x => x.Pinned)))
                {
                    if (section.Key || groups.Any(g => g.Any(x => x.Pinned)))
                    {
                        var heading = Inline(LineIcon(section.Key ? Pin : MusicIcon, Palette.Accent, 14),
                            Text(section.Key ? Tr("已置顶") : Tr("其他曲目"), 13, Palette.Secondary, true));
                        heading.Margin = new Thickness(2, 3);
                        body.Children.Add(heading);
                    }
                    foreach (var row in section.Chunk(_columns))
                    {
                        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(',', Enumerable.Repeat("*", _columns))),
                            ColumnSpacing = 11 };
                        for (int i = 0; i < row.Length; i++) grid.Children.Add(At(Card(row[i]), i));
                        body.Children.Add(grid);
                    }
                }
            }
            _results.Content = body;
            Footer();
        }

        private void Footer()
        {
            int page = Online ? _onlinePage : _page;
            int total = Math.Max(1, (_groups.Length + PageSize - 1) / PageSize);
            var actions = Inline();
            if (page > 0 || total > 1 || Online && _onlineItems.Length == MajdataLibrary.PageSize)
            {
                void Go(int number)
                {
                    if (Online) { SearchOnline(number); return; }
                    _page = number;
                    _selected = _groups[_page * PageSize][0].File;
                    _level = null;
                    _results.Offset = default;
                    Refresh();
                }
                var prev = _owner.Btn("‹", () => Go(page - 1));
                var next = _owner.Btn("›", () => Go(page + 1));
                prev.Width = next.Width = 31;
                Describe(prev, Tr("上一页")); Describe(next, Tr("下一页"));
                prev.IsEnabled = page > 0;
                next.IsEnabled = Online ? _onlineItems.Length == MajdataLibrary.PageSize : page + 1 < total;
                actions.Children.Add(Inline(prev, Text(Online ? $"{page + 1}" : $"{page + 1} / {total}"), next));
            }
            if (_removed != null && !Online) actions.Children.Add(_owner.Btn(Tr("撤销移除"), UndoRemove));
            if (Online && _remoteBusy) actions.Children.Add(_owner.Btn(Tr("取消"), CancelRemote));
            int count = _groups.Sum(g => g.Length);
            var stats = Fmt($"{_groups.Length} 首曲目  ·  {count} 份谱面");
            if (Online && (_query.Filters.Active || _query.Order != LibraryOrder.Recent)) stats = Tr("当前页") + "  ·  " + stats;
            Control content = Pair(Text(stats, 12, Palette.Muted), actions, "*,Auto");
            if (_download != null)
            {
                _transferLabel = Text(_transferStatus, 12, Palette.Accent);
                var cancel = _owner.Btn(Tr("取消下载"), CancelDownload);
                content = Rows("Auto,Auto", Pair(_transferLabel, cancel, "*,Auto"), content);
            }
            _footer.Child = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Palette.Line, Padding = new Thickness(14, 6),
                MinHeight = 35, Child = content
            };
        }

        private Border Card(LibraryEntry[] group)
        {
            var item = group[0];
            var card = new Border
            {
                BorderThickness = new Thickness(1.5), ClipToBounds = true, CornerRadius = new CornerRadius(10),
                Child = Index.List ? ListRow(item, group.Length) : Tile(group), Tag = group.Any(x => x.Missing),
                Cursor = new Cursor(StandardCursorType.Hand), Focusable = true
            };
            _cards[item.Group] = card;
            Highlight(card, group.Any(x => x.File == _selected));
            Describe(card, item.Title + "  ·  " + item.Artist);
            card.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
                card.Focus();
                if (Selected?.Group != item.Group) Select(item);
                if (e.ClickCount == 2 && Selected is { } chosen) Activate(chosen);
                e.Handled = true;
            };
            return card;
        }

        private Control Tile(LibraryEntry[] group)
        {
            var item = group[0];
            var cover = new Grid { ClipToBounds = true };
            cover.Children.Add(Jacket(item));
            var flags = Inline();
            if (group.Any(x => x.Pinned))
                flags.Children.Add(new Border { Child = LineIcon(Pin, Palette.Accent, 14), Background = Palette.Input,
                    CornerRadius = new CornerRadius(6), Padding = new Thickness(6) });
            if (group.Length > 1) flags.Children.Add(Badge(Fmt($"{group.Length} 份谱面"), Palette.Text));
            if (group.Any(x => x.Missing)) flags.Children.Add(Badge(Tr("文件缺失"), Palette.Danger, Palette.DangerTint));
            flags.VerticalAlignment = VerticalAlignment.Top;
            flags.Margin = new Thickness(8);
            cover.Children.Add(flags);
            var modes = Pair(item.Metadata.Alpha ? Badge("MajdataAlpha", Palette.Info, Palette.InfoTint) : new Border(),
                Levels(item, Compact || item.Metadata.Alpha ? 1 : 3), "*,Auto");
            modes.Children[0].HorizontalAlignment = HorizontalAlignment.Left;
            modes.VerticalAlignment = VerticalAlignment.Bottom;
            modes.Margin = new Thickness(8);
            cover.Children.Add(modes);
            var level = item.Level();
            var line = Pair(Text(item.Artist, 12, Palette.Secondary), Text(level.Bpm == null ? "" : Tempo(level) + " BPM", 11, Palette.Muted), "*,Auto");
            var below = Rows("Auto,Auto", Text(item.Title, 15, item.Missing ? Palette.Danger : Palette.Text, true), line);
            below.RowSpacing = 5;
            below.Margin = new Thickness(11, 9, 11, 10);
            return Rows("Auto,Auto", new SquareCover { Child = new Border { CornerRadius = new CornerRadius(9, 9, 0, 0),
                ClipToBounds = true, Child = cover } }, below);
        }

        private sealed class SquareCover : Decorator
        {
            protected override Size MeasureOverride(Size availableSize)
            {
                double side = double.IsFinite(availableSize.Width) ? availableSize.Width : 200;
                Child?.Measure(new Size(side, side));
                return new Size(side, side);
            }
        }

        private Control ListRow(LibraryEntry? item, int count)
        {
            bool wide = _owner.Bounds.Width >= 1450;
            var grid = new Grid
            {
                ColumnSpacing = 9, Margin = new Thickness(10, 4), Height = item == null ? 27 : 54,
                ColumnDefinitions = new ColumnDefinitions(Online
                    ? Compact ? "45,*,90" : wide ? "48,2*,1.2*,1.2*,145" : "48,2*,1.3*,108"
                    : Compact ? "45,*,62,75" : wide ? "48,2*,1.2*,68,1.2*,102,145" : "48,2*,68,1.3*,108")
            };
            int col = 0;
            void Add(Control cell) => grid.Children.Add(At(cell, col++));
            void Column(LibraryOrder order, string? value = null) =>
                Add(item == null ? ColumnButton(order) : Text(value ?? "—", 13, Palette.Secondary));
            if (item == null) { Add(new Border()); Column(LibraryOrder.Title); }
            else
            {
                Add(new Border { Child = Jacket(item), Height = 44, Width = 44, CornerRadius = new CornerRadius(6), ClipToBounds = true });
                var flags = Inline();
                if (item.Pinned) flags.Children.Add(LineIcon(Pin, Palette.Accent, 13));
                if (count > 1) flags.Children.Add(Badge("×" + count, Palette.Accent));
                if (item.Missing) flags.Children.Add(LineIcon(Lost, Palette.Danger, 14));
                var name = Pair(Text(item.Title, 14, item.Missing ? Palette.Danger : Palette.Text, true), flags, "*,Auto");
                var labels = Rows("Auto,Auto", name, Text((wide ? item.Category : item.Artist) ?? "—", 12, Palette.Muted));
                labels.VerticalAlignment = VerticalAlignment.Center;
                labels.RowSpacing = 4;
                Add(labels);
            }
            if (wide) Column(LibraryOrder.Artist, item?.Artist);
            if (!Online) Column(LibraryOrder.Tempo, item == null ? null : Tempo(item.Level()));
            if (!Compact) Column(LibraryOrder.Designer, item?.Level().Designer);
            if (wide && !Online) Column(LibraryOrder.Format, item == null ? null : FormatName(item));
            if (item == null) Column(LibraryOrder.Level);
            else Add(Levels(item, Compact ? 1 : wide ? 3 : 2));
            return grid;
        }
    }
}
