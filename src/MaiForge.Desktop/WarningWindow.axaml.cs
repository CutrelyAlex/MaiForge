// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed partial class WarningWindow : Window
{
    private bool _sync;
    private MuriIssue[] _items = [];
    public event Action<MuriIssue>? Locate;
    public event Action<bool>? Check;

    public WarningWindow()
    {
        InitializeComponent();
        if (OperatingSystem.IsMacOS())
        {
            ExtendClientAreaToDecorationsHint = false;
            ExtendClientAreaTitleBarHeightHint = -1;
            CloseList.IsVisible = false;
        }
        CloseList.Click += (_, _) => Close();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape || OperatingSystem.IsMacOS() && e.Key == Key.W && e.KeyModifiers.HasFlag(KeyModifiers.Meta)) { e.Handled = true; Close(); }
            else if (e.Key == Key.Enter && Problems.SelectedItem is MuriIssue item)
            {
                e.Handled = true;
                Locate?.Invoke(item);
            }
        };
        Scan.Click += (_, _) => Check?.Invoke(false);
        Simulate.Click += (_, _) => Check?.Invoke(true);
        Problems.ItemTemplate = new FuncDataTemplate<MuriIssue>((item, _) =>
        {
            if (item == null) return null; // A virtualized row may lose its data while being recycled.
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("82,82,*,Auto"), ColumnSpacing = 5 };
            void Cell(string text, IBrush color, int column)
            {
                var label = new TextBlock
                {
                    Text = text, Foreground = color, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(label, column);
                grid.Children.Add(label);
            }
            if (item.Informational)
            {
                var icon = new Border
                {
                    Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left, Background = Brush.Parse("#69B7F0"), CornerRadius = new(8),
                    Child = new TextBlock
                    {
                        Text = "i", FontWeight = FontWeight.Bold, Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                };
                ToolTip.SetTip(icon, item.Severity);
                grid.Children.Add(icon);
            }
            else Cell(item.Severity, item.Caution ? Palette.Warning : Palette.Danger, 0);
            Cell(MainWindow.Clock(item.Time), Palette.Secondary, 1);
            Cell($"{item.KindLabel}    {item.Pad}", Palette.Text, 2);
            Cell(item.Delta, Palette.Secondary, 3);
            return grid;
        });
        Problems.SelectionChanged += (_, _) =>
        {
            if (!_sync && Problems.SelectedItem is MuriIssue item) Locate?.Invoke(item);
        };
        Problems.DoubleTapped += (_, _) =>
        {
            if (Problems.SelectedItem is MuriIssue item) Locate?.Invoke(item);
        };
    }

    internal void InvalidateLabels()
    {
        _sync = true;
        try { _items = []; Problems.ItemsSource = null; }
        finally { _sync = false; }
    }

    internal void Refresh(string difficulty, MuriIssue[] issues, MuriIssue? selected, string status, bool allowCheck)
    {
        _sync = true;
        try
        {
            Heading.Text = Fmt($"无理问题列表    ·    {difficulty}");
            Summary.Text = issues.Length == 0 ? Tr("当前难度") :
                $"{Tr("高风险")} {issues.Count(x => !x.Caution && !x.Informational)}     " +
                $"{Tr("警告")} {issues.Count(x => x.Caution)}     " +
                $"{Tr("手法提示")} {issues.Count(x => x.Informational)}";
            Empty.Text = status;
            Empty.IsVisible = issues.Length == 0;
            Scan.IsEnabled = Simulate.IsEnabled = allowCheck;
            if (_items != issues)
            {
                _items = issues;
                Problems.ItemsSource = issues;
            }
            Problems.SelectedItem = selected;
            if (selected != null)
            {
                Problems.ScrollIntoView(selected);
                var loc = selected.Target.Location;
                Reason.Text = selected.HandHint ?? selected.Reason;
                Reason.Foreground = selected.Informational ? Palette.Info : selected.Caution ? Palette.Warning : Palette.Danger;
                Involved.Text = selected.Detail;
                Evidence.Text = Fmt($"原谱 {loc.Line} 行 {loc.Column} 列   ·   {selected.Evidence}\n{MainWindow.EvidenceText(selected)}");
            }
            else
            {
                Reason.Foreground = Palette.Secondary;
                Reason.Text = issues.Length == 0 ? Tr("检测结果随当前难度更新") : Tr("点选问题可同步查看 Simai、圆盘和时间轴");
                Involved.Text = "";
                Evidence.Text = Tr("按双手操作估算，负值表示提前触发。");
            }
            Involved.IsVisible = selected != null;
        }
        finally { _sync = false; }
    }
}
