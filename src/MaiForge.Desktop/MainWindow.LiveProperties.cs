// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private bool _applyingProperty, _stepping;
    private (int Start, string Path)? _shapePreview;

    private Grid WithSteps(TextBox box, string label, bool duration = false)
    {
        Button Stepper(int direction)
        {
            var button = Btn(direction < 0 ? "−" : "+", () =>
            {
                decimal next = Number(box.Text) + direction;
                if (next < 0 || next == 0 && duration) return;
                _stepping = true;
                try { box.Text = Num(next); }
                finally { _stepping = false; }
            });
            void Enable()
            {
                bool valid = TryNumber(box.Text, out var value);
                button.IsEnabled = valid && (direction < 0 ? (duration ? value > 1 : value >= 1) : value < 10000);
            }
            box.TextChanging += (_, _) => Enable();
            Enable();
            button.Padding = default;
            button.Focusable = false;
            button.FontSize = 16;
            button.Classes.Add("flat");
            string tip = label.Split(' ')[0] + (direction > 0 ? Tr("增加一拍") : Tr("减少一拍"));
            AutomationProperties.SetName(button, tip);
            ToolTip.SetTip(button, tip);
            return button;
        }
        var row = Pair(box, Pair(Stepper(-1), Stepper(1)), "*,50");
        row.ColumnSpacing = 2;
        return row;
    }

    private void LiveNumber(TextBox box, Func<decimal> current, Action<decimal> apply)
    {
        box.Classes.Add("noteInput");
        bool sync = false;
        IDisposable? pending = null;
        void Restore()
        {
            sync = true;
            try { box.Text = Num(current()); box.Classes.Remove("invalidValue"); }
            finally { sync = false; }
        }
        void Commit(bool normalize)
        {
            pending?.Dispose();
            pending = null;
            if (sync || _applyingProperty || !box.IsAttachedToVisualTree()) return;
            try
            {
                decimal number = Number(box.Text);
                if (number != current()) apply(number);
                box.Classes.Remove("invalidValue");
                if (normalize) Restore();
            }
            catch (Exception e)
            {
                box.Classes.Set("invalidValue", true);
                Error(e.Message);
            }
        }
        box.TextChanging += (_, _) =>
        {
            if (sync || _applyingProperty) return;
            pending?.Dispose();
            if (box.IsFocused && !_stepping)
                pending = DispatcherTimer.RunOnce(() => Commit(false), TimeSpan.FromMilliseconds(260));
            else Commit(true);
        };
        box.LostFocus += (_, _) => Commit(true);
        box.DetachedFromVisualTree += (_, _) => pending?.Dispose();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) { Commit(true); e.Handled = true; }
            if (e.Key == Avalonia.Input.Key.Escape) { pending?.Dispose(); Restore(); Field.Focus(); e.Handled = true; }
        };
    }

    private void ClearShapePreview()
    {
        if (_shapePreview == null) return;
        _shapePreview = null;
        Field.InvalidateVisual();
    }

    private void WireShapePreview(ComboBox box, Func<(int Start, int End, int Turn)> read)
    {
        var choices = ShapeNames.Select(name => new ComboBoxItem { Content = name }).ToArray();
        int selected = box.SelectedIndex;
        box.ItemsSource = choices;
        box.SelectedIndex = selected;
        for (int i = 0; i < choices.Length; ++i)
        {
            string shape = Notation.Shapes[i];
            var option = choices[i];
            void Show()
            {
                if (!box.IsDropDownOpen) return;
                var (start, end, turn) = read();
                try
                {
                    _shapePreview = (start, Notation.Path(start, shape, end, turn));
                    Field.InvalidateVisual();
                }
                catch (ArgumentException ex)
                {
                    ClearShapePreview();
                    Info(ex.Message, true);
                }
            }
            option.PointerEntered += (_, _) => Show();
            option.GotFocus += (_, _) => Show();
            option.PointerExited += (_, _) => ClearShapePreview();
        }
        box.DropDownOpened += (_, _) =>
        {
            var (start, end, turn) = read();
            for (int i = 0; i < choices.Length; ++i)
            {
                try
                {
                    Notation.Path(start, Notation.Shapes[i], end, turn);
                    choices[i].IsEnabled = true;
                    ToolTip.SetTip(choices[i], null);
                }
                catch (ArgumentException e)
                {
                    choices[i].IsEnabled = false;
                    ToolTip.SetTip(choices[i], e.Message);
                }
            }
        };
        box.DropDownClosed += (_, _) => ClearShapePreview();
        box.DetachedFromVisualTree += (_, _) => ClearShapePreview();
        ToolTip.SetTip(box, Tr("悬停预览形状，单击确认"));
    }

    private void DrawShapePreview(Ink d, int first, string shape)
    {
        int spread = shape.Contains('w') ? 1 : 0;
        for (int fan = -spread; fan <= spread; fan++)
        {
            var route = Route(first, shape, fan);
            using var path = new SKPath();
            path.AddPoly(route, false);
            d.C.DrawPath(path, d.Color(0xDF13212B, 44));
            d.C.DrawPath(path, d.Color(0xC55DF3CE, 22));
            for (int i = 7; i < route.Length - 4; i += 11)
            {
                var delta = route[i] - route[i - 2];
                var angle = (float)(Math.Atan2(delta.Y, delta.X) * 180 / Math.PI) + 180;
                Playfield.Sprite(d, _art, "slide", route[i], .78f, angle);
            }
            d.Ring(route[^1], 47, Playfield.Mint, 8);
        }
        Playfield.Star(d, Key(first), 47, Playfield.Mint);
    }
}
