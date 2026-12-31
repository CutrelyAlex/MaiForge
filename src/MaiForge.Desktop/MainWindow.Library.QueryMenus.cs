// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed partial class LibraryPage
    {
        private readonly Border _queryMenu = new()
        {
            IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(1), BorderBrush = Palette.Edge, Background = Palette.Panel,
            CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 13),
            BoxShadow = BoxShadows.Parse("0 6 20 0 #65000000")
        };
        private Button? _filterButton, _sortButton;
        private bool _showingFilters;
        private readonly DispatcherTimer _filterDelay = new() { Interval = TimeSpan.FromMilliseconds(130) };

        // A sibling of the results, so a live filter never tears down the focused search field
        // or a captured slider thumb. Outside clicks still reach the target on the first press.
        private void WireQueryMenus()
        {
            Grid.SetColumnSpan(_queryMenu, 3);
            _grid.Children.Add(_queryMenu);
            _filterDelay.Tick += (_, _) => Refresh(firstPage: true);
            _owner.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                if (!_queryMenu.IsVisible || e.Source is not Visual source) return;
                static bool Within(Visual? root, Visual v) => root == v || root?.IsVisualAncestorOf(v) == true;
                if (!Within(_queryMenu, source) && !Within(_filterButton, source) && !Within(_sortButton, source))
                    CloseQueryMenu();
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            _grid.SizeChanged += (_, _) => PositionQueryMenu();
        }

        private void CloseQueryMenu()
        {
            _queryMenu.IsVisible = false;
            _queryMenu.Child = null;
        }

        private void PositionQueryMenu()
        {
            if (!_queryMenu.IsVisible) return;
            var anchor = _showingFilters ? _filterButton : _sortButton;
            if (anchor == null || anchor.TranslatePoint(new Point(anchor.Bounds.Width, anchor.Bounds.Height), _grid) is not { } edge) return;
            double y = edge.Y + 7;
            double left = _results.TranslatePoint(default, _grid)?.X ?? 0;
            double x = Math.Clamp(Math.Max(left + 6, edge.X - _queryMenu.Width + 18), 6,
                Math.Max(6, _grid.Bounds.Width - _queryMenu.Width - 6));
            _queryMenu.Margin = new Thickness(x, y, 0, 0);
            _queryMenu.MaxHeight = Math.Max(100, _grid.Bounds.Height - y - 7);
        }

        private void ToggleQueryMenu(bool filters)
        {
            if (_queryMenu.IsVisible && _showingFilters == filters) { CloseQueryMenu(); return; }
            _showingFilters = filters;
            _queryMenu.Width = filters ? 420 : 235;
            _queryMenu.IsVisible = true;
            ShowQueryMenu();
            PositionQueryMenu();
            Dispatcher.UIThread.Post(PositionQueryMenu, DispatcherPriority.Loaded);
        }

        private void ShowQueryMenu()
        {
            string title = _showingFilters ? Tr("筛选") : Tr("排序");
            var tools = Inline();
            if (_showingFilters)
            {
                var reset = _owner.Btn(Tr("重置"), () => { FilterBy(new()); ShowQueryMenu(); });
                reset.Classes.Add("flat");
                tools.Children.Add(reset);
            }
            tools.Children.Add(Icon(Remove, Tr("关闭"), CloseQueryMenu));
            var heading = Inline(Text(title, 15, Palette.Text, true));
            if (Online) heading.Children.Add(Badge(Tr("当前页")));
            var content = new ScrollViewer
            {
                Content = _showingFilters ? FilterOptions() : SortOptions(),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var layout = Rows("Auto,*", Pair(heading, tools, "*,Auto"), content);
            layout.RowSpacing = 7;
            _queryMenu.Child = layout;
        }

        private void FilterBy(LibraryFilters filters, bool defer = false)
        {
            _query = _query with { Filters = filters };
            _filterDelay.Stop();
            if (defer) _filterDelay.Start();
            else Refresh(firstPage: true);
        }

        private string SortLabel(LibraryOrder order) => order switch
        {
            LibraryOrder.Title => Tr("曲名"),
            LibraryOrder.Artist => Tr("曲师"),
            LibraryOrder.Designer => Tr("谱师"),
            LibraryOrder.Tempo => "BPM",
            LibraryOrder.Level => Tr("难度"),
            LibraryOrder.Format => Tr("格式"),
            _ => Online ? Tr("默认排序") : Tr("最近打开")
        };

        private void SortBy(LibraryQuery query)
        {
            _query = query;
            Refresh(firstPage: true);
            if (_queryMenu.IsVisible && !_showingFilters) ShowQueryMenu();
        }

        private Button ColumnButton(LibraryOrder order)
        {
            var button = _owner.Btn("", () => SortBy(_query.Sort(order)));
            bool current = _query.Order == order;
            var color = current ? Palette.Accent : Palette.Muted;
            var label = SortLabel(order);
            var arrow = !current ? "M5 9L12 2L19 9 M5 15L12 22L19 15" :
                _query.Descending ? "M12 2V22 M4 14L12 22L20 14" : "M12 22V2 M4 10L12 2L20 10";
            button.Content = Inline(Text(label, 12, color, current), LineIcon(arrow, color, 10));
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Classes.Add("flat");
            button.Padding = new Thickness(0);
            button.Tag = order;
            Describe(button, label + (current ? " · " + (_query.Descending ? Tr("降序") : Tr("升序")) : ""));
            if (order == LibraryOrder.Level) ToolTip.SetTip(button, Tr("按筛选结果中的最高难度排序"));
            return button;
        }

        private Control SortOptions()
        {
            var body = new StackPanel { Spacing = 3 };
            foreach (var key in Enum.GetValues<LibraryOrder>())
            {
                if (Online && key is LibraryOrder.Tempo or LibraryOrder.Format) continue;
                bool current = _query.Order == key;
                string name = SortLabel(key);
                var row = _owner.Btn("", () =>
                {
                    if (current) return;
                    SortBy(_query.Sort(key));
                });
                row.Classes.Add("flat");
                row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                row.Height = 32;
                var caption = Text(name, 13, current ? Palette.Accent : Palette.Text, current);
                row.Content = current ? Pair(caption, LineIcon("M4 12L10 18L21 5", Palette.Accent, 13), "*,Auto") : caption;
                if (current) row.Background = Palette.Tint;
                Describe(row, name);
                body.Children.Add(row);
            }
            if (!Online || _query.Order != LibraryOrder.Recent)
            {
                body.Children.Add(Rule());
                Button Direction(bool descending) => ChoiceButton(descending ? Tr("降序") : Tr("升序"),
                    _query.Descending == descending, () => SortBy(_query with { Descending = descending }));
                body.Children.Add(Pair(Direction(false), Direction(true)));
            }
            return body;
        }
    }
}
