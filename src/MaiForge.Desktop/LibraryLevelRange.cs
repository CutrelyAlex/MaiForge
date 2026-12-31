// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// Both thumbs share the same track. Keep a stop for each custom numeric level in the library.
internal sealed class LibraryLevelRange : Panel
{
    private const double Inset = 11;
    private readonly decimal[] _steps;
    private readonly HashSet<decimal> _plus = [];
    private readonly Border _track = new() { Background = Palette.Edge, CornerRadius = new CornerRadius(2) };
    private readonly Border _fill = new() { Background = Palette.Primary, CornerRadius = new CornerRadius(2) };
    private readonly Border _low, _high;
    private int _left, _right;
    private bool? _movingLeft;
    private IPointer? _pointer;
    private double _origin;
    internal event Action? Changed;
    internal decimal? Minimum => _left == 0 ? null : _steps[_left];
    internal decimal? Maximum => _right == _steps.Length - 1 ? null : _steps[_right];
    internal string Caption => $"{Label(_left)}  –  {Label(_right)}";

    internal LibraryLevelRange(IEnumerable<LibraryDifficulty> levels, LibraryFilters filters)
    {
        var values = Enumerable.Range(1, 15).Select(i => (decimal)i).ToHashSet();
        for (int i = 7; i <= 15; i++) _plus.Add(i + .6m);
        values.UnionWith(_plus);
        foreach (var d in levels)
        {
            if (LibraryFilters.Rating(d.Level) is not decimal n) continue;
            values.Add(n);
            if (d.Level!.TrimEnd()[^1] is '+' or '＋') _plus.Add(n);
        }
        if (filters.Minimum.HasValue) values.Add(filters.Minimum.Value);
        if (filters.Maximum.HasValue) values.Add(filters.Maximum.Value);
        _steps = values.Order().ToArray();
        _left = filters.Minimum is decimal min ? Array.IndexOf(_steps, min) : 0;
        _right = filters.Maximum is decimal max ? Array.IndexOf(_steps, max) : _steps.Length - 1;
        Background = Brushes.Transparent;
        Height = 28;
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
        Children.Add(_track);
        Children.Add(_fill);
        _low = Thumb(true);
        _high = Thumb(false);
        UpdateLabels();
    }

    internal static string Describe(LibraryFilters filters)
    {
        static string Level(decimal n) => n is >= 7 and <= 15.6m && n % 1 == .6m
            ? (n - .6m).ToString("G29", CultureInfo.InvariantCulture) + "+"
            : n.ToString("G29", CultureInfo.InvariantCulture);
        return (filters.Minimum, filters.Maximum) switch
        {
            (decimal min, decimal max) => Level(min) + " – " + Level(max),
            (decimal min, _) => "≥ " + Level(min),
            (_, decimal max) => "≤ " + Level(max),
            _ => ""
        };
    }

    private string Label(int index)
    {
        decimal n = _steps[index];
        return _plus.Contains(n) ? (n - .6m).ToString("G29", CultureInfo.InvariantCulture) + "+" :
            n.ToString("G29", CultureInfo.InvariantCulture);
    }

    private Border Thumb(bool left)
    {
        var thumb = new Border { Focusable = true, Background = Palette.Text, BorderBrush = Palette.Primary,
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(3) };
        thumb.GotFocus += (_, _) => thumb.BorderThickness = new Thickness(5);
        thumb.LostFocus += (_, _) => thumb.BorderThickness = new Thickness(3);
        thumb.KeyDown += (_, e) =>
        {
            int current = left ? _left : _right;
            int? step = e.Key switch
            {
                Key.Left or Key.Down => current - 1,
                Key.Right or Key.Up => current + 1,
                Key.Home => 0,
                Key.End => _steps.Length - 1,
                _ => null
            };
            if (step == null) return;
            Move(left, step.Value);
            e.Handled = true;
        };
        Children.Add(thumb);
        return thumb;
    }

    private void UpdateLabels()
    {
        AutomationProperties.SetName(_low, Tr("难度下限") + " " + Label(_left));
        AutomationProperties.SetName(_high, Tr("难度上限") + " " + Label(_right));
    }

    private double WidthOfTrack => Math.Max(1, Bounds.Width - 2 * Inset);
    private double Position(int index) => Inset + WidthOfTrack * index / (_steps.Length - 1);

    protected override Size ArrangeOverride(Size size)
    {
        double width = Math.Max(1, size.Width - 2 * Inset);
        double x1 = Inset + width * _left / (_steps.Length - 1);
        double x2 = Inset + width * _right / (_steps.Length - 1);
        double y = size.Height / 2;
        _track.Arrange(new Rect(Inset, y - 2, width, 4));
        _fill.Arrange(new Rect(x1, y - 2, x2 - x1, 4));
        _low.Arrange(new Rect(x1 - 9, y - 9, 18, 18));
        _high.Arrange(new Rect(x2 - 9, y - 9, 18, 18));
        return size;
    }

    private void Move(bool left, int step)
    {
        int next = left ? Math.Clamp(step, 0, _right) : Math.Clamp(step, _left, _steps.Length - 1);
        if (next == (left ? _left : _right)) return;
        if (left) _left = next;
        else _right = next;
        UpdateLabels();
        InvalidateArrange();
        Changed?.Invoke();
    }

    private void Drag(double x)
    {
        if (_movingLeft == null)
        {
            if (Math.Abs(x - _origin) < 2) return;
            _movingLeft = x < _origin;
            (_movingLeft.Value ? _low : _high).Focus();
        }
        Move(_movingLeft.Value, (int)Math.Round((x - Inset) / WidthOfTrack * (_steps.Length - 1)));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (_pointer != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pointer = e.Pointer;
        _origin = e.GetPosition(this).X;
        double middle = (Position(_left) + Position(_right)) / 2;
        // If both values coincide, the first movement chooses the handle to pull apart.
        _movingLeft = _left == _right && Math.Abs(_origin - middle) < 10 ? null : _origin < middle;
        if (_movingLeft is bool left) (left ? _low : _high).Focus();
        e.Pointer.Capture(this);
        Drag(_origin);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_pointer == e.Pointer) Drag(e.GetPosition(this).X);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_pointer != e.Pointer) return;
        Drag(e.GetPosition(this).X);
        e.Pointer.Capture(null);
        _pointer = null;
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _pointer = null;
        base.OnPointerCaptureLost(e);
    }
}
