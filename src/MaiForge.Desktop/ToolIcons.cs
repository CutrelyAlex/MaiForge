// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Media;
using SvgPath = Avalonia.Controls.Shapes.Path;

namespace MaiForge.Desktop;

internal static class ToolIcons
{
    public const string Break = "M12 1L14 8L21 6L17 12L22 17L15 16L12 23L9 16L2 17L7 12L3 6L10 8Z";
    public const string Firework = "M12 1V7 M12 17V23 M1 12H7 M17 12H23 M4 4L8 8 M16 16L20 20 M4 20L8 16 M16 8L20 4 "
        + "M12 9L13 11L15 12L13 13L12 15L11 13L9 12L11 11Z M7 2L8 4 M17 2L16 4 M2 17L4 16 M20 8L22 7 M7 22L8 20 M17 22L16 20 M2 7L4 8 M20 16L22 17";
    public const string Ex = "M12 1L21 5V12Q20 18 12 23Q4 18 3 12V5Z M12 6L7 8V12L12 18L17 12V8Z";

    public static Control Create(Tool tool, Artwork art)
    {
        if (tool == Tool.TouchHold)
            return new StudioCanvas
            {
                Width = 24, Height = 24, Focusable = false, IsHitTestVisible = false,
                Draw = (ink, w, h) =>
                {
                    ink.C.Clear(SkiaSharp.SKColors.Transparent);
                    Playfield.TouchIcon(ink, art, new(w / 2, h / 2), true, false, Math.Min(w, h) / 138);
                }
            };
        var canvas = new Canvas { Width = 24, Height = 24, IsHitTestVisible = false };
        const string white = "#EEF7FF", pink = "#FF4BA6", cyan = "#25C1FA", neutral = "#D4DBE8";
        void Draw(string path, string? fill, string stroke, double width)
        {
            canvas.Children.Add(new SvgPath
            {
                Data = Geometry.Parse(path), Fill = fill == null ? null : Brush.Parse(fill),
                Stroke = stroke == neutral ? Palette.Secondary : Brush.Parse(stroke), StrokeThickness = width, StrokeJoin = PenLineJoin.Round,
                Width = 24, Height = 24
            });
        }
        void Band(string path, string color, double width)
        {
            Draw(path, null, white, width + 1.7);
            Draw(path, null, color, width);
        }
        switch (tool)
        {
            case Tool.Select:
                Draw("M4 2L20 13L13 14L17 21L14 22L10 15L5 20Z", "#64768E", white, 1.5);
                break;
            case Tool.Tap:
                Band("M12 4.4A7.6 7.6 0 1 1 12 19.6A7.6 7.6 0 1 1 12 4.4Z", pink, 3.5);
                break;
            case Tool.Hold:
                Band("M12 2.6L18.1 6.2V17.8L12 21.4L5.9 17.8V6.2Z", pink, 2.7);
                break;
            case Tool.Slide:
                Band("M12 2.7L15 8.7L21.5 9.6L16.7 14.2L17.9 20.7L12 17.6L6.1 20.7L7.3 14.2L2.5 9.6L9 8.7Z", cyan, 2.7);
                break;
            case Tool.Wifi:
                Draw("M1.5 9L12 3L22.5 9L21.1 11.4L12 6.4L2.9 11.4Z", "#24D4EB", white, 1);
                Draw("M4.7 13.6L12 9.6L19.3 13.6L17.8 16L12 12.9L6.2 16Z", "#22BEE6", white, 1);
                Draw("M8 18.4L12 16L16 18.4L12 22Z", "#369EEC", white, 1);
                break;
            case Tool.Touch:
                Band("M7 2.5H17L12 8Z M21.5 7V17L16 12Z M7 21.5H17L12 16Z M2.5 7V17L8 12Z", "#00D4FF", 1.3);
                Draw("M12 10.8A1.2 1.2 0 1 1 12 13.2A1.2 1.2 0 1 1 12 10.8Z", cyan, white, .7);
                break;
            case Tool.Erase:
                Draw("M3 14L13.5 3.5Q15 2 16.5 3.5L21 8Q22.5 9.5 21 11L11 21H8Z", "#667A94", neutral, 1.6);
                Draw("M3 14L8 9L16 16L11 21H8Z M9 21H22", "#283340", neutral, 1.6);
                break;
            case Tool.Pan:
                Draw("M6.7 13.6V6Q8 3.6 9.8 6V11V3.5Q11.4 1 13 3.5V11V5Q14.5 2.6 16.1 5V11.7V7.5Q18 5.5 19.3 8V15Q19 18 17 21H9L3 12.8Q3 10 5.4 11.8Z",
                    "#475469", neutral, 1.5);
                break;
        }
        return canvas;
    }
}
