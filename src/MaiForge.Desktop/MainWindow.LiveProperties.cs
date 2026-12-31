// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private bool _applyingProperty, _stepping;
    private ComboBox? _openShapeBox;
    private (ComboBoxItem Option, SKPoint[][] Routes)? _shapePreview;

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

    private void ClearShapePreview()
    {
        if (_shapePreview == null) return;
        _shapePreview = null;
        Field.InvalidateVisual();
    }

    private SKPoint[] KeyPreview(int start, string path, int fan = 0) =>
        Doc.MajdataAlpha ? AlphaPreview(start + path, fan) : Route(start, path, fan);

    private void WireShapePreview(ComboBox box, string[] shapes, Func<string, int, SKPoint[]> route,
        Action<string>? validate = null, Func<(int Start, int End, int Turn)>? keys = null)
    {
        var choices = box.Items.Select(label => new ComboBoxItem { Content = label }).ToArray();
        int selected = box.SelectedIndex;
        box.ItemsSource = choices;
        box.SelectedIndex = selected;
        for (int i = 0; i < choices.Length; ++i)
        {
            string shape = shapes[i];
            var option = choices[i];
            void Show()
            {
                if (!box.IsDropDownOpen || !option.IsEnabled || _shapePreview?.Option == option) return;
                try
                {
                    SKPoint[][] routes = shape == "w" ? [route(shape, -1), route(shape, 0), route(shape, 1)] : [route(shape, 0)];
                    if (routes.Any(points => points.Length < 2)) { ClearShapePreview(); return; }
                    _shapePreview = (option, routes);
                    Field.InvalidateVisual();
                }
                catch (Exception ex) when (ex is ArgumentException or FormatException)
                {
                    ClearShapePreview();
                }
            }
            option.PointerEntered += (_, _) => Show();
            option.GotFocus += (_, _) => Show();
            option.PointerExited += (_, _) => { if (_shapePreview?.Option == option) ClearShapePreview(); };
        }
        void Close()
        {
            if (_openShapeBox != box) return;
            _openShapeBox = null;
            ClearShapePreview();
        }
        // A selected segment is immutable. Placement can reuse a picker after changing keys.
        (int, int, int)? validated = null;
        box.DropDownOpened += (_, _) =>
        {
            _openShapeBox = box;
            var value = keys?.Invoke() ?? default;
            if (validate == null || validated == value) return;
            validated = value;
            for (int i = 0; i < choices.Length; ++i)
            {
                string? reason = null;
                try { validate(shapes[i]); }
                catch (Exception ex) when (ex is ArgumentException or FormatException) { reason = ex.Message; }
                choices[i].IsEnabled = reason == null;
                ToolTip.SetTip(choices[i], reason);
            }
        };
        box.DropDownClosed += (_, _) => Close();
        box.DetachedFromVisualTree += (_, _) => Close();
        ToolTip.SetTip(box, Tr("悬停预览形状，单击确认"));
    }

    private void DrawShapePreview(Ink d, SKPoint[][] routes)
    {
        foreach (var route in routes)
        {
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
            DrawShapeEndpoints(d, route, 23, Playfield.Mint);
        }
    }

    private static void DrawShapeEndpoints(Ink d, ReadOnlySpan<SKPoint> route, float radius, uint color)
    {
        if (route.IsEmpty) return;
        var start = route[0];
        d.Ring(start, radius * 1.24f, 0x573B10);
        d.Ring(start, radius, 0xFFDA43);

        // A short chord is more stable than the last pair of samples at a join.
        int last = route.Length - 1;
        while (last > 0 && (route[last] - start).Length < radius * 1.8f) last--;
        var tip = route[last];
        for (int i = last - 1; i >= 0; i--)
        {
            var delta = tip - route[i];
            float length = delta.Length;
            if (length < radius && (i > 0 || length < .001f)) continue;
            float scale = radius / length;
            var dir = new SKPoint(delta.X * scale, delta.Y * scale);
            var back = tip - new SKPoint(dir.X * 1.65f, dir.Y * 1.65f);
            var side = new SKPoint(-dir.Y * 1.35f, dir.X * 1.35f);
            d.Line(back + side, tip, color, radius * .85f);
            d.Line(back - side, tip, color, radius * .85f);
            break;
        }
    }
}
