// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed partial class LibraryPage
    {
        private Button ChoiceButton(string label, bool selected, Action click, IBrush? dot = null)
        {
            var button = _owner.Btn("", click);
            button.Height = 30;
            button.Padding = new Thickness(4, 1);
            var text = Text(label, 12, selected ? Palette.Accent : Palette.Secondary, selected);
            button.Content = dot == null ? text : Inline(new Border
            {
                Background = dot, CornerRadius = new CornerRadius(5), BorderBrush = Palette.Edge,
                BorderThickness = new Thickness(.5), Width = 10, Height = 10
            }, text);
            if (selected) { button.Background = Palette.Tint; button.BorderBrush = Palette.Outline; }
            Describe(button, label);
            return button;
        }

        private Button FilterButton()
        {
            var filters = _query.Filters;
            var button = Icon(FilterIcon, Tr("筛选"), () => ToggleQueryMenu(true), filters.Active);
            string title = Online ? Tr("筛选") + " · " + Tr("当前页") : Tr("筛选");
            if (!filters.Active) { ToolTip.SetTip(button, title); return button; }

            var lines = new List<string>();
            void Add(string key, string value) => lines.Add(Tr(key) + "  ·  " + value);
            static string NamesOf(LibraryNames names) => names.Selected.Length > 0
                ? string.Join(", ", names.Selected) : names.Text;
            if (filters.Format != 0) Add("格式", filters.Format == 1 ? Tr("标准 Simai") : "MajdataAlpha");
            if (filters.Kinds != LibraryKind.Any)
            {
                var kinds = Enumerable.Range(2, 6).Select(n => n.ToString())
                    .Where(id => (filters.Kinds & LibraryFilters.Kind(id)) != 0)
                    .Select(id => id == "7" ? Tr("其他") : Difficulty(id));
                Add("谱面类型", string.Join(", ", kinds));
            }
            if (filters.HasRange) Add("难度", LibraryLevelRange.Describe(filters));
            if (filters.Designers.Active) Add("谱师", NamesOf(filters.Designers));
            if (filters.Artists.Active) Add("曲师", NamesOf(filters.Artists));

            button.Width = double.NaN;
            button.Content = Inline(LineIcon(FilterIcon, Palette.Accent, 15), Text(lines.Count.ToString(), 13, Palette.Accent, true));
            ToolTip.SetTip(button, title + Environment.NewLine + string.Join(Environment.NewLine, lines));
            var clear = new MenuItem { Header = Tr("清除筛选") };
            clear.Click += (_, _) =>
            {
                FilterBy(new());
                if (_queryMenu.IsVisible && _showingFilters) ShowQueryMenu();
            };
            button.ContextMenu = new ContextMenu { Items = { clear } };
            return button;
        }

        private Control FilterOptions()
        {
            var entries = Online ? _onlineItems : Index.Items.Where(_query.InScope).ToArray();
            var levels = entries.SelectMany(item => item.Metadata.Difficulties).ToArray();
            var body = new StackPanel { Spacing = 7 };
            if (!Online)
            {
                var formats = new Grid { ColumnDefinitions = new ColumnDefinitions("*,1.2*,1.2*"), ColumnSpacing = 5 };
                void FormatRow()
                {
                    formats.Children.Clear();
                    string[] labels = [Tr("全部格式"), Tr("标准 Simai"), "MajdataAlpha"];
                    foreach (var index in Enumerable.Range(0, labels.Length))
                        formats.Children.Add(At(ChoiceButton(labels[index], _query.Filters.Format == index, () =>
                        {
                            FilterBy(_query.Filters with { Format = index });
                            FormatRow();
                        }), index));
                }
                FormatRow();
                body.Children.Add(formats);
            }
            var kinds = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 5,
                RowDefinitions = new RowDefinitions("Auto,Auto"), RowSpacing = 5 };
            var kindLabel = Text("", 12, Palette.Muted);
            void KindRows()
            {
                kinds.Children.Clear();
                var selected = _query.Filters.Kinds;
                kindLabel.Text = selected == LibraryKind.Any ? Tr("全部类型") : "";
                foreach (var n in Enumerable.Range(0, 6))
                {
                    string id = (n + 2).ToString();
                    var kind = LibraryFilters.Kind(id);
                    var button = ChoiceButton(kind == LibraryKind.Other ? Tr("其他") : Difficulty(id),
                        (selected & kind) != 0, () =>
                        {
                            FilterBy(_query.Filters with { Kinds = _query.Filters.Kinds ^ kind });
                            KindRows();
                        }, kind == LibraryKind.Other ? Palette.Muted : LevelColor(id));
                    kinds.Children.Add(At(button, n % 3, n / 3));
                }
            }
            KindRows();
            body.Children.Add(Pair(Text(Tr("谱面类型"), 13, Palette.Text, true), kindLabel, "*,Auto"));
            body.Children.Add(kinds);
            var value = Text("", 13, Palette.Accent, true);
            var range = new LibraryLevelRange(levels, _query.Filters);
            value.Text = range.Caption;
            range.Changed += () =>
            {
                value.Text = range.Caption;
                FilterBy(_query.Filters with { Minimum = range.Minimum, Maximum = range.Maximum }, defer: true);
            };
            body.Children.Add(Pair(Text(Tr("难度"), 13, Palette.Text, true), value, "*,Auto"));
            body.Children.Add(range);
            body.Children.Add(Pair(Names(true, levels.Select(d => d.Designer)), Names(false, entries.Select(x => x.Artist))));
            return body;
        }

        private Control Names(bool designers, IEnumerable<string?> source)
        {
            var names = designers ? _query.Filters.Designers : _query.Filters.Artists;
            var chosen = names.Selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var options = source.OfType<string>().Where(x => !string.IsNullOrWhiteSpace(x)).Concat(chosen)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            var label = designers ? Tr("谱师") : Tr("曲师");
            var heading = Text(label, 13, Palette.Text, true);
            var field = new TextBox
            {
                PlaceholderText = designers ? Tr("搜索谱师") : Tr("搜索曲师"),
                Text = names.Text, FontSize = 13, MaxLength = 160, Height = 31,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            Describe(field, field.PlaceholderText);
            var clear = new Button { Content = Tr("清除"), FontSize = 12 };
            clear.Classes.Add("flat");
            var matches = new ItemsControl
            {
                ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel())
            };
            var scroll = new ScrollViewer { Content = matches, Height = _grid.Bounds.Height < 530 ? 83 : 112,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var empty = Text(Tr("无匹配项"), 12, Palette.Muted);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            var box = new Border { Background = Palette.Input, Padding = new Thickness(6, 4), CornerRadius = new CornerRadius(8),
                Child = new Grid { Children = { scroll, empty } } };
            string[] visible = [];
            clear.Click += (_, _) => { chosen.Clear(); field.Text = ""; Update(); };
            matches.ItemTemplate = new FuncDataTemplate<string>((name, _) =>
            {
                if (name == null) return null;
                var check = new CheckBox
                {
                    Content = Text(name, 12), IsChecked = chosen.Contains(name),
                    HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 27, Height = 27,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                Describe(check, name);
                check.IsCheckedChanged += (_, _) =>
                {
                    if (check.IsChecked == true) chosen.Add(name);
                    else chosen.Remove(name);
                    field.Text = "";
                    Update();
                };
                return check;
            });
            void Update(bool initial = false, bool defer = false)
            {
                string needle = field.Text?.Trim() ?? "";
                visible = options.Where(name => name.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(chosen.Contains).ToArray();
                matches.ItemsSource = visible;
                scroll.Offset = default;
                empty.IsVisible = visible.Length == 0;
                heading.Text = chosen.Count == 0 ? label : $"{label}  ·  {chosen.Count}";
                clear.IsVisible = chosen.Count > 0 || needle.Length > 0;
                if (initial) return;
                // With selections, the input searches for additional names; otherwise it filters by substring.
                var filter = new LibraryNames(chosen.Count == 0 ? needle : "", chosen.ToArray());
                FilterBy(designers ? _query.Filters with { Designers = filter } : _query.Filters with { Artists = filter }, defer);
            }
            Update(initial: true);
            var previous = field.Text;
            field.TextChanged += (_, _) =>
            {
                if (previous == field.Text || field.Parent == null || !_queryMenu.IsVisible) return;
                previous = field.Text;
                Update(defer: true);
            };
            field.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter || visible.Length == 0) return;
                chosen.Add(visible[0]);
                field.Text = "";
                Update();
                e.Handled = true;
            };
            var header = Pair(heading, clear, "*,Auto");
            header.Height = 26;
            return new StackPanel { Spacing = 4, Children = { header, field, box } };
        }
    }
}
