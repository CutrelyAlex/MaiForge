// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private static string BeatUnit => LocalizedAlpha("拍","b","拍");

    private Button SmallButton(string name, Action action, bool active = false)
    {
        var b = Btn(name, action, active);
        b.FontSize = 12;
        b.Padding = new Thickness(3, 1);
        b.MinHeight = 0;
        b.Height = 26;
        return b;
    }

    private static T Compact<T>(T c) where T : TemplatedControl
    {
        c.FontSize = 12;
        c.MinHeight = 0;
        c.Height = 28;
        c.Padding = new Thickness(5, 2);
        return c;
    }

    private TextBox CommitBox(string value, Action<string> change, Func<string>? current = null)
    {
        var box = Compact(new TextBox { Text = value, MinWidth = 0, VerticalContentAlignment = VerticalAlignment.Center });
        long revision = _editor.Revision;
        bool saving = false;
        void Commit()
        {
            string text = box.Text?.Trim() ?? "";
            if (_sync || saving || revision != _editor.Revision || text == (current?.Invoke() ?? value) || box.Parent == null) return;
            saving = true;
            try
            {
                change(text);
                value = text;
                box.ClearValue(TemplatedControl.BorderBrushProperty);
            }
            catch (Exception ex)
            {
                box.BorderBrush = Palette.Warning;
                ToolTip.SetTip(box, ex.Message);
                Error(ex.Message);
            }
            finally { saving = false; }
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            if (e.Key == Key.Escape) { box.Text = current?.Invoke() ?? value; box.ClearValue(TemplatedControl.BorderBrushProperty); Field.Focus(); e.Handled = true; }
        };
        box.TextChanging += (_, _) => { if (_stepping) Commit(); };
        box.LostFocus += (_, _) => Commit();
        return box;
    }

    // The stored unit is changed only by a real edit. Toggling the unit never
    // normalizes source syntax, in particular explicit local BPM or zero waits.
    private Control TimeField(decimal seconds, decimal bpm, Action<decimal, bool> set, bool allowZero = true, bool steps = true)
    {
        bpm = bpm > 0 ? bpm : 120;
        bool inSeconds = false;
        decimal DisplayValue() => Math.Round(inSeconds ? seconds : seconds * bpm / 60, 6);
        string Value() => Num(DisplayValue());
        Button? unit = null;
        void Apply(string raw)
        {
            bool s = raw.EndsWith('s') || raw.EndsWith('S') || raw.EndsWith('秒') ||
                inSeconds && !raw.EndsWith('拍') && !raw.EndsWith('b');
            decimal value = Number(raw.TrimEnd('s','S','秒','拍','b').Trim());
            if (value < 0 || value > 10000 || !allowZero && value == 0)
                throw new ArgumentException(Tr("请检查等待和时长，星星时长必须大于 0。"));
            var next = s ? value : value * 60 / bpm;
            if (Math.Abs(next - seconds) > .00000001m) set(next, s);
            seconds = next;
            inSeconds = s;
            unit!.Content = s ? "s" : BeatUnit;
        }
        var box = CommitBox(Value(), Apply, Value);
        unit = SmallButton(BeatUnit, () => { inSeconds = !inSeconds; unit!.Content = inSeconds ? "s" : BeatUnit; box.Text = Value(); });
        unit.Focusable = false;
        ToolTip.SetTip(unit, LocalizedAlpha("切换拍和秒。可输入 1.5拍 或 0.6s","Switch units. Enter 1.5b or 0.6s","拍と秒を切替。1.5拍 / 0.6s"));
        var field = Pair(box, unit, "*,26");
        field.ColumnSpacing = 2;
        if (!steps) return field;
        Button Delta(string text, int step)
        {
            var b = SmallButton(text, () =>
            {
                var n = DisplayValue() + step;
                if (n < 0 || !allowZero && n == 0) return;
                Apply(Num(n));
                box.Text = Value();
            });
            b.Classes.Add("flat");
            return b;
        }
        var buttons = Pair(Delta("−", -1), Delta("＋", 1));
        buttons.ColumnSpacing = 2;
        var group = Pair(field, buttons, "*,51");
        group.ColumnSpacing = 2;
        return group;
    }

    private static string MusicalTime(decimal seconds, decimal bpm, bool secondsMode) =>
        secondsMode ? Num(seconds) : Notation.Length(Notation.Beats(seconds * bpm / 60))[1..^1];

    private Control KeyGrid(int active, Action<int> apply, Func<int, bool>? allowed = null)
    {
        var grid = new UniformGrid { Columns = 4, Rows = 2 };
        var buttons = new List<Button>();
        for (int key = 1; key <= 8; key++)
        {
            int number = key;
            var button = SmallButton(number.ToString(), () =>
            {
                apply(number);
                for (int i = 0; i < buttons.Count; i++) buttons[i].Classes.Set("primary", number == i + 1);
            }, number == active);
            button.IsEnabled = allowed == null || allowed(number);
            button.Margin = new Thickness(2,1);
            buttons.Add(button);
            grid.Children.Add(button);
        }
        return grid;
    }

    private ComboBox SelectOption(string[] labels, int index, Action<int> change)
    {
        var box = Compact(Choice(labels, index));
        bool changing = false;
        var revision = _editor.Revision;
        box.SelectionChanged += (_, _) =>
        {
            int next = box.SelectedIndex;
            if (next < 0 || next == index || _sync || changing || revision != _editor.Revision) return;
            changing = true;
            try { change(next); index = next; }
            catch (Exception ex) { box.SelectedIndex = index; Error(ex.Message); }
            finally { changing = false; }
        };
        return box;
    }
}
