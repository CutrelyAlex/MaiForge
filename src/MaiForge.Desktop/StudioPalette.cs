// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace MaiForge.Desktop;

internal enum Appearance { Forge, Black, Mist }

// Share brush instances across the main window, docked editors and floating windows.
// Changing a theme updates live controls without rebuilding drafts or editor selections.
internal static class Palette
{
    private sealed record Entry(string Name, SolidColorBrush Brush, uint Forge, uint Black, uint Mist);
    private static readonly List<Entry> Entries = [];

    private static SolidColorBrush Register(string name, uint forge, uint black, uint mist)
    {
        var brush = new SolidColorBrush(Color.FromUInt32(0xff000000 | forge));
        Entries.Add(new(name, brush, forge, black, mist));
        return brush;
    }

    internal static SolidColorBrush Canvas { get; } = Register(nameof(Canvas), 0x131418, 0x08090B, 0xD5D9E0);
    internal static SolidColorBrush Panel { get; } = Register(nameof(Panel), 0x222327, 0x17181B, 0xEEF0F3);
    internal static SolidColorBrush Raised { get; } = Register(nameof(Raised), 0x303136, 0x24252A, 0xE3E6EC);
    internal static SolidColorBrush Input { get; } = Register(nameof(Input), 0x1B1C20, 0x101114, 0xE6E9EF);
    internal static SolidColorBrush Line { get; } = Register(nameof(Line), 0x38393E, 0x2B2C31, 0xCDD2DA);
    internal static SolidColorBrush Edge { get; } = Register(nameof(Edge), 0x45464D, 0x3B3C43, 0xBDC3CE);
    internal static SolidColorBrush Text { get; } = Register(nameof(Text), 0xF5F3F1, 0xF0F1F4, 0x202631);
    internal static SolidColorBrush Secondary { get; } = Register(nameof(Secondary), 0xC7C6CC, 0xCBCED6, 0x424C5E);
    internal static SolidColorBrush Muted { get; } = Register(nameof(Muted), 0xA6A7B2, 0x9EA3AD, 0x596478);
    internal static SolidColorBrush Disabled { get; } = Register(nameof(Disabled), 0x787A85, 0x727680, 0x767F8D);
    internal static SolidColorBrush Accent { get; } = Register(nameof(Accent), 0xFFAB6D, 0xE0E5EF, 0x9C4319);
    internal static SolidColorBrush Tint { get; } = Register(nameof(Tint), 0x513427, 0x373A42, 0xF2D8C7);
    internal static SolidColorBrush Outline { get; } = Register(nameof(Outline), 0xAA6943, 0x747B8C, 0xD2936F);
    internal static SolidColorBrush Primary { get; } = Register(nameof(Primary), 0xFF9B55, 0xE3E6EF, 0xB9501C);
    internal static SolidColorBrush OnPrimary { get; } = Register(nameof(OnPrimary), 0x2B170B, 0x15161A, 0xFFFFFF);
    internal static SolidColorBrush Selection { get; } = Register(nameof(Selection), 0x844823, 0x475169, 0xB2C6E4);
    internal static SolidColorBrush Info { get; } = Register(nameof(Info), 0x89CBFF, 0x90CAFF, 0x185EAA);
    internal static SolidColorBrush InfoTint { get; } = Register(nameof(InfoTint), 0x1C2D3F, 0x142335, 0xD5E5F4);
    internal static SolidColorBrush Danger { get; } = Register(nameof(Danger), 0xFF8896, 0xFF899C, 0xAA273D);
    internal static SolidColorBrush DangerTint { get; } = Register(nameof(DangerTint), 0x422830, 0x331E25, 0xF2DADF);
    internal static SolidColorBrush Warning { get; } = Register(nameof(Warning), 0xFFC679, 0xFFCA80, 0x8F5105);
    internal static SolidColorBrush WarningTint { get; } = Register(nameof(WarningTint), 0x403122, 0x32271A, 0xEEDFC5);
    internal static SolidColorBrush Aqua { get; } = Register(nameof(Aqua), 0x76DBE8, 0x83DEED, 0x096D7C);
    internal static SolidColorBrush Violet { get; } = Register(nameof(Violet), 0xCDB1FF, 0xC8ABFF, 0x6740AF);
    internal static SolidColorBrush Orange { get; } = Register(nameof(Orange), 0xFF9D64, 0xFFA571, 0xAC460F);

    internal static uint Rgb(SolidColorBrush brush) => brush.Color.ToUInt32() & 0xffffff;

    internal static void Apply(Appearance theme)
    {
        var app = Application.Current!;
        app.RequestedThemeVariant = theme == Appearance.Mist ? ThemeVariant.Light : ThemeVariant.Dark;
        foreach (var item in Entries)
        {
            uint rgb = theme switch { Appearance.Black => item.Black, Appearance.Mist => item.Mist, _ => item.Forge };
            item.Brush.Color = Color.FromUInt32(0xff000000 | rgb);
            app.Resources["Studio." + item.Name] = item.Brush;
        }

        // Keep Fluent's native check, keyboard focus and right-to-left layout.
        foreach (string state in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            var fill = state switch { "Disabled" => Disabled, "PointerOver" => Accent, "Pressed" => Outline, _ => Primary };
            foreach (string value in new[] { "Checked", "Indeterminate" })
            {
                app.Resources["CheckBoxCheckBackgroundFill" + value + state] = fill;
                app.Resources["CheckBoxCheckBackgroundStroke" + value + state] = fill;
                app.Resources["CheckBoxCheckGlyphForeground" + value + state] = state == "Disabled" ? Panel : OnPrimary;
            }
            app.Resources["SliderThumbBackground" + state] = fill;
            app.Resources["SliderTrackValueFill" + state] = fill;
        }
    }
}
