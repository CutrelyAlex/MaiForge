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
        private const string Books = "M2 3H6V21H2Z M9 3H12V21H9Z M15 4L18 3L23 20L20 21Z";
        private const string Pin = "M7 3H17L15 6V10L20 14V16H4V14L9 10V6Z M12 16V23";
        private const string ClockIcon = "M12 2A10 10 0 1 0 12.01 2 M12 6V12L16 15";
        private const string Lost = "M5 2H15L20 7V22H5Z M15 2V7H20 M12 10V15 M12 18V19";
        private const string Globe = "M12 2A10 10 0 1 0 12.01 2 M2 12H22 M12 2C6 8 6 16 12 22C18 16 18 8 12 2";
        private const string Folder = "M2 5H9L12 8H22V20H2Z";
        private const string Tiles = "M3 3H10V10H3Z M14 3H21V10H14Z M3 14H10V21H3Z M14 14H21V21H14Z";
        private const string ListIcon = "M3 5H5 M9 5H22 M3 12H5 M9 12H22 M3 19H5 M9 19H22";
        private const string SearchIcon = "M10 2A8 8 0 1 0 10.01 2 M16 16L22 22";
        private const string SortIcon = "M5 3V21L2 18 M5 21L8 18 M11 5H22 M11 11H19 M11 17H16";
        private const string FilterIcon = "M2 5H22 M6 12H18 M10 19H14";
        private const string Plus = "M3 12H21 M12 3V21";
        private const string Unlink = "M12 2A10 10 0 1 0 12.01 2 M7 12H17";
        private const string Remove = "M4 4L20 20 M4 20L20 4";
        private const string RefreshIcon = "M21 10A9 9 0 0 0 5 6L3 9 M3 3V9H9 M3 14A9 9 0 0 0 19 18L21 15 M21 21V15H15";
        private const string DownloadIcon = "M12 2V16 M6 10L12 16L18 10 M3 15V21H21V15";
        private const string Link = "M8 12L14 6A5 5 0 1 1 21 13L16 18 M16 12L10 18A5 5 0 1 1 3 11L8 6";

        private static Control At(Control c, int col, int row = 0)
        {
            Grid.SetColumn(c, col); Grid.SetRow(c, row); return c;
        }

        private static Grid Rows(string heights, params Control[] controls)
        {
            var grid = new Grid { RowDefinitions = new RowDefinitions(heights) };
            for (int i = 0; i < controls.Length; i++) grid.Children.Add(At(controls[i], 0, i));
            return grid;
        }

        private static Border Surface(Control body) => new()
        {
            Child = body, Background = Palette.Panel, CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1), BorderBrush = Palette.Line, ClipToBounds = true
        };

        private static StackPanel Inline(params Control[] children)
        {
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
            foreach (var child in children) bar.Children.Add(child);
            return bar;
        }

        private static TextBlock Text(string value, double size = 13, IBrush? ink = null, bool bold = false)
        {
            var text = Label(value, size, ink ?? Palette.Text);
            text.TextWrapping = TextWrapping.NoWrap;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            if (bold) text.FontWeight = FontWeight.SemiBold;
            if (value.Length > 18) ToolTip.SetTip(text, value);
            return text;
        }

        private Button Icon(string icon, string hint, Action action, bool active = false, bool caption = false, bool primary = false)
        {
            var btn = _owner.Btn("", action, primary);
            var ink = primary ? Palette.OnPrimary : active ? Palette.Accent : Palette.Secondary;
            var glyph = LineIcon(icon, ink, 15);
            btn.Content = caption ? Inline(glyph, Text(hint, 13, ink, primary)) : glyph;
            btn.Height = 32;
            if (caption) btn.Padding = new Thickness(10, 2);
            else btn.Width = 32;
            if (!primary) btn.Classes.Add("flat");
            if (active) btn.Background = Palette.Tint;
            Describe(btn, hint);
            return btn;
        }

        private static Border Rule() => new() { Height = 1, Background = Palette.Line, Margin = new Thickness(0, 7) };
        private static string[] Sections => [Tr("全部曲目"), Tr("已置顶"), Tr("最近打开"), Tr("文件缺失"), Tr("分类"), Tr("文件夹"), "MajdataNet"];
        private static string FolderName(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } part ? part : path;
        private string SectionTitle => _query.Section == LibrarySection.Folder ? FolderName(_query.Scope!) :
            _query.Scope ?? Sections[(int)_query.Section];

        private bool _scanIndicator;
        private void Sidebar()
        {
            _scanIndicator = _scanning;
            var index = Index;
            var items = new StackPanel { Spacing = 4 };
            void Section(LibrarySection section, string icon, string? scope = null, IBrush? accent = null)
            {
                var filter = new LibraryQuery(section, scope);
                bool current = _query.Section == section && _query.Scope == scope;
                var name = section == LibrarySection.Folder ? FolderName(scope!) : scope ?? Sections[(int)section];
                var count = section == LibrarySection.Online ? "›" : index.Items.Count(filter.InScope).ToString();
                bool lost = section == LibrarySection.Missing && count != "0";
                var ink = lost ? Palette.Danger : current ? Palette.Accent : Palette.Secondary;
                var button = _owner.Btn("", () =>
                {
                    if (current) return;
                    Filter(filter);
                    if (Online) SearchOnline(0);
                });
                button.Classes.Add("flat");
                button.Height = 37;
                button.Padding = new Thickness(9, 0);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                if (current) button.Background = Palette.Tint;
                var symbol = icon.Length == 0 ? (Control)new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(5),
                    Background = accent, Margin = new Thickness(3) } : LineIcon(icon, accent ?? ink, 15);
                button.Content = Pair(Pair(symbol, Text(name, 13, ink, current), "Auto,*"), Text(count, 12, lost ? ink : Palette.Muted), "*,Auto");
                Describe(button, scope ?? name);
                items.Children.Add(button);
            }
            Section(LibrarySection.All, Books);
            Section(LibrarySection.Pinned, Pin);
            Section(LibrarySection.Recent, ClockIcon);
            Section(LibrarySection.Missing, Lost);
            Section(LibrarySection.Online, Globe, accent: Palette.Info);
            items.Children.Add(Rule());
            items.Children.Add(Pair(Text(Tr("分类"), 12, Palette.Muted), Icon(Plus, Tr("新增分类"), () => NewCategory(null)), "*,Auto"));
            IBrush[] colors = [Palette.Accent, Palette.Aqua, Palette.Violet, Palette.Info, Palette.Warning];
            for (int i = 0; i < index.Categories.Length; i++)
                Section(LibrarySection.Category, "", index.Categories[i], colors[i % colors.Length]);
            items.Children.Add(Rule());
            items.Children.Add(Pair(Text(Tr("文件夹"), 12, Palette.Muted), Icon(Plus, Tr("添加扫描文件夹"), () => _owner.Run(AddFolder)), "*,Auto"));
            foreach (var folder in index.Folders) Section(LibrarySection.Folder, Folder, folder.Path);
            var scan = Icon(RefreshIcon, Tr("立即扫描"), () => _ = Scan(true));
            scan.IsEnabled = !_scanning;
            var bottom = new StackPanel { Spacing = 7 };
            if (_scanning || _skipped > 0)
                bottom.Children.Add(Text(_scanning ? Tr("正在扫描…") : Fmt($"跳过 {_skipped} 项"), 12, Palette.Muted));
            bottom.Children.Add(Pair(_owner.Btn(Tr("扫描管理"), () => _owner.Run(ManageFolders)), scan, "*,Auto"));
            var head = Inline(LineIcon(Books, Palette.Accent, 19), Text(" " + Tr("曲库"), 19, Palette.Text, true));
            head.Margin = new Thickness(7, 7, 0, 15);
            var body = Rows("Auto,*,Auto", head, new ScrollViewer { Content = items }, bottom);
            body.Margin = new Thickness(Compact ? 7 : 12, 12);
            var old = (_sidebar.Child as Grid)?.Children.OfType<ScrollViewer>().FirstOrDefault();
            if (old != null) body.Children.OfType<ScrollViewer>().Single().Offset = old.Offset;
            _sidebar.Child = body;
        }

        private void Header()
        {
            _heading.Child = Compact ? null : new Border { MaxWidth = _owner.Bounds.Width > 1450 ? 230 : 130,
                Margin = new Thickness(0, 0, 10, 0), Child = Text(SectionTitle, 18, Palette.Text, true) };
            _search.PlaceholderText = Online ? Tr("搜索 MajdataNet") : Tr("曲名、曲师、谱师或 BPM");
            Describe(_search, _search.PlaceholderText + "   Ctrl+K");
            var bar = Inline();
            if (Online)
            {
                bar.Children.Add(Icon(SearchIcon, Tr("搜索"), () => SearchOnline(0), caption: !Compact, primary: true));
                bar.Children.Add(Icon(Folder, Tr("参考谱面目录"), () => _owner.Run(ChooseReferenceRoot)));
            }
            else
            {
                if (_query.Section == LibrarySection.Category)
                    bar.Children.Add(Icon(Remove, Tr("移除分类"), RemoveCategory));
                bar.Children.Add(Icon(FilterIcon, Tr("筛选"), () => _owner.Run(FilterOptions), _query.Format != 0 || _query.Difficulty != null));
                bar.Children.Add(Icon(SortIcon, Tr("排序"), () => _owner.Run(SortOptions), _query.Order != LibraryOrder.Recent));
                bar.Children.Add(Icon(Plus, Tr("添加谱面"), () => AddFile(null), caption: !Compact, primary: true));
            }
            var toggle = Inline(Icon(Tiles, Tr("封面墙"), () => View(false), !Index.List),
                Icon(ListIcon, Tr("列表视图"), () => View(true), Index.List));
            toggle.Spacing = 1;
            bar.Children.Add(new Border { Child = toggle, Background = Palette.Input, CornerRadius = new CornerRadius(8), Margin = new Thickness(4, 0, 0, 0) });
            _actions.Child = bar;
        }

        private void View(bool list)
        {
            if (Index.List != list) Change(index => index with { List = list });
        }

        private async Task FilterOptions()
        {
            var modes = Choice([Tr("全部格式"), Tr("标准 Simai"), "MajdataAlpha"], _query.Format);
            string[] ids = ["1", "2", "3", "4", "5", "6", "7", .. Index.Items.SelectMany(e => e.Metadata.Difficulties)
                .Select(d => d.Id).Distinct().Where(id => id.Length > 1 || id is "8" or "9")];
            var levels = Choice([Tr("全部难度"), .. ids.Select(Difficulty)], Array.IndexOf(ids, _query.Difficulty) + 1);
            int result = await _owner.Dialog(Tr("筛选"), [RowOf(Tr("格式"), modes), RowOf(Tr("难度"), levels)], Tr("应用"), Tr("重置"), Tr("取消"));
            if (result is 1 or 2) Filter(_query with { Format = result == 1 ? modes.SelectedIndex : 0,
                Difficulty = result == 1 && levels.SelectedIndex > 0 ? ids[levels.SelectedIndex - 1] : null });
        }

        private async Task SortOptions()
        {
            var order = Choice([Tr("最近打开"), Tr("曲名"), Tr("曲师"), Tr("谱师"), "BPM"], (int)_query.Order);
            if (await _owner.Dialog(Tr("排序"), [order], Tr("应用"), Tr("取消")) == 1)
                Filter(_query with { Order = (LibraryOrder)order.SelectedIndex });
        }
    }
}
