// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MaiForge.Core;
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

    private enum TimeUnit { Beats, Seconds, Ratio }
    private static string RatioUnit => LocalizedAlpha("比例", "Ratio", "比率");
    private static string RatioHint => LocalizedAlpha("请输入细分:数量，例如 16:3。", "Enter division:count, e.g. 16:3.", "分割数:個数を入力してください（例 16:3）。");

    private readonly record struct TimeEdit(Beat Beats, decimal Seconds, TimeUnit Unit)
    {
        public bool AsSeconds => Unit == TimeUnit.Seconds;
        public string Code => AsSeconds ? Num(Seconds) : Notation.Ratio(Beats);
        public string Value => Unit == TimeUnit.Beats ? Num(Beats.ToDecimal()) : Code;
        public string Label => Unit switch { TimeUnit.Beats => BeatUnit, TimeUnit.Seconds => "s", _ => RatioUnit };
        public string Summary => Value + (Unit == TimeUnit.Ratio ? "" : Label);
        public string LengthToken(string original)
        {
            if (Seconds == 0) return "[4:0]";
            int hash = original.IndexOf('#');
            string prefix = hash > 1 ? original[1..(hash+1)] : "";
            return "[" + (AsSeconds ? "#" : prefix) + Code + "]";
        }
        public static TimeEdit At(NoteLength time, decimal bpm)
        {
            var beats = time.Beats ?? FromSeconds(time.Seconds, bpm);
            var unit = beats.Denominator.IsOne ? TimeUnit.Beats :
                Math.Abs(time.Seconds - Math.Round(time.Seconds)) < 1e-18m ? TimeUnit.Seconds : TimeUnit.Ratio;
            return new(beats, time.Seconds, unit);
        }

        private static Beat FromSeconds(decimal seconds, decimal bpm)
        {
            if (seconds == 0) return default;
            var exact = Beat.FromInterval(seconds, bpm);
            if (exact.Denominator <= 384) return exact;
            // Waits have no ratio syntax. Try continued fraction convergents
            // that reproduce the saved nine-decimal seconds token.
            var (a,b) = (exact.Numerator,exact.Denominator);
            var p = System.Numerics.BigInteger.One;
            var q = System.Numerics.BigInteger.Zero;
            var (prevP,prevQ) = (q,p);
            var saved = Num(seconds);
            while (!b.IsZero)
            {
                var digit = a / b;
                (prevP,p) = (p,digit*p + prevP);
                (prevQ,q) = (q,digit*q + prevQ);
                if (q > 100000) break;
                var candidate = new Beat(p,q);
                if (p > 0 && Num(candidate.ToDecimal() * 60 / bpm) == saved) return candidate;
                (a,b) = (b,a % b);
            }
            return exact;
        }

        public static TimeEdit Parse(string raw, TimeUnit unit, decimal bpm)
        {
            raw = raw.Replace('：', ':');
            if (raw == "0") return new(default, 0, unit);
            if (raw.Contains(':'))
            {
                if (!Notation.TryRatio(raw, out var ratio)) throw new ArgumentException(RatioHint);
                return new(ratio,ratio.ToDecimal() * 60 / bpm,TimeUnit.Ratio);
            }
            if (raw.EndsWith('s') || raw.EndsWith('S') || raw.EndsWith('秒')) unit = TimeUnit.Seconds;
            else if (raw.EndsWith('拍') || raw.EndsWith('b') || raw.EndsWith('B')) unit = TimeUnit.Beats;
            if (unit == TimeUnit.Ratio) throw new ArgumentException(RatioHint);
            decimal n = Number(raw.TrimEnd('s','S','秒','拍','b','B').Trim());
            if (n is < 0 or > 10000) throw new ArgumentException(Tr("请检查音符时长。"));
            return unit == TimeUnit.Seconds ? new(FromSeconds(n,bpm),n,unit) : new(Notation.Beats(n),n * 60 / bpm,unit);
        }
    }

    private static NoteLength BeatLength(Beat beats, decimal bpm) => new(beats, beats.ToDecimal() * 60 / bpm);

    private static decimal LengthTempo(string token, decimal bpm)
    {
        var body = token.Trim('[',']');
        int split = body.IndexOf("##",StringComparison.Ordinal);
        if (split >= 0) body = body[(split+2)..];
        int hash = body.IndexOf('#');
        return hash > 0 && TryNumber(body[..hash],out var local) && local > 0 ? local : bpm;
    }

    private Control HoldTime(SimaiNote n, NoteLength hold, string token, decimal bpm, Action<string> edit)
    {
        return TimeField(hold,LengthTempo(token,bpm),value =>
        {
            if (n.Carrier)
            {
                edit(CarrierEditing.BodyDuration(n,value.LengthToken(token)));
                return;
            }
            int idx = token.Length == 0 ? n.Token.Length : n.Token.IndexOf(token,StringComparison.Ordinal);
            var duration = n.Kind == SimaiNoteKind.TouchHold && value.Seconds == 0
                ? value.Unit == TimeUnit.Ratio ? "[1:0]" : ""
                : value.LengthToken(token);
            edit(n.Token.Remove(idx,token.Length).Insert(idx,duration));
        });
    }

    // Only a committed value writes to the document. Unit changes never round-trip through the text box.
    private Control TimeField(NoteLength length, decimal bpm, Action<TimeEdit> set, bool allowZero = true, bool mixed = false)
    {
        bpm = bpm > 0 ? bpm : 120;
        var current = TimeEdit.At(length,bpm);
        string Value() => mixed ? "" : current.Value;
        Button unit = null!;
        void Apply(TimeEdit next)
        {
            if (next.Seconds < 0 || !allowZero && next.Seconds == 0 ||
                !next.AsSeconds && (next.Beats.ToDecimal() > 10000 || !Notation.TryRatio(next.Code,out _)) ||
                next.AsSeconds && next.Seconds > 10000)
                throw new ArgumentException(Tr("请检查等待和时长，星星时长必须大于 0。"));
            if (mixed || (next.AsSeconds ? next.Seconds != current.Seconds : next.Beats != current.Beats))
                set(next);
            mixed = false;
            current = next;
            unit.Content = current.Label;
        }
        var box = CommitBox(Value(), text => Apply(TimeEdit.Parse(text,current.Unit,bpm)), Value);
        box.Tag = "Time.Value";
        if (mixed) box.PlaceholderText = LocalizedAlpha("不同","Mixed","混在");
        unit = SmallButton(current.Label, () =>
        {
            if (box.Text?.Trim() != Value()) Apply(TimeEdit.Parse(box.Text?.Trim() ?? "",current.Unit,bpm));
            current = current with { Unit = (TimeUnit)(((int)current.Unit + 1) % 3) };
            unit.Content = current.Label;
            box.Text = Value();
        });
        unit.Tag = "Time.Unit";
        unit.Focusable = false;
        ToolTip.SetTip(unit, LocalizedAlpha("切换拍、秒和比例。可输入 0.75拍、0.5s 或 16:3。","Switch beats, seconds and ratio. Enter 0.75b, 0.5s or 16:3.","拍・秒・比率を切替。0.75拍、0.5s、16:3。"));
        var field = Pair(box, unit, "*,Auto");
        unit.MinWidth = 26;
        field.ColumnSpacing = 2;
        if (mixed) return field;
        Button Delta(string text, int step)
        {
            var b = SmallButton(text, () =>
            {
                var from = box.Text?.Trim() == Value() ? current : TimeEdit.Parse(box.Text?.Trim() ?? "",current.Unit,bpm);
                var beats = from.Beats + new Beat(step,1);
                decimal seconds = from.AsSeconds ? from.Seconds + step : beats.ToDecimal() * 60 / bpm;
                if (seconds < 0 || !allowZero && seconds == 0) return;
                Apply(from.AsSeconds ? TimeEdit.At(new(null,seconds),bpm) with { Unit = TimeUnit.Seconds } :
                    new(beats,seconds,from.Unit));
                box.Text = Value();
            });
            b.Focusable = false;
            b.Classes.Add("flat");
            return b;
        }
        var buttons = Pair(Delta("−", -1), Delta("＋", 1));
        buttons.ColumnSpacing = 2;
        var group = Pair(field, buttons, "*,51");
        group.ColumnSpacing = 2;
        return group;
    }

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
