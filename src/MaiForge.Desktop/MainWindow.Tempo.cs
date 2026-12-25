// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MaiForge.Core;
using MaiForge.Simai;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private void WireBpm()
    {
        Point down = default;
        Beat segment = default, cursor = default;
        decimal value = 0, original = 0;
        IPointer? pointer = null;
        void Commit(decimal tempo)
        {
            if (tempo is <= 0 or > 1000000) throw new ArgumentException("BPM 必须为有效正数。");
            if (tempo == original) { UpdateCursor(false); return; }
            ReplaceDocument(ChartEdit.TempoAt(Doc, Chart, segment, tempo), "修改当前速度段 BPM");
            Seek(At(cursor));
        }
        BpmHandle.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(BpmHandle).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            Guard(() =>
            {
                BeforeEdit();
                cursor = CursorBeat;
                var current = Chart.Tempo.TempoAtSeconds((decimal)_seconds);
                segment = current.Beat;
                original = value = current.Bpm;
                if (e.ClickCount >= 2)
                {
                    BpmInput.Text = Num(value);
                    BpmInput.IsVisible = true;
                    BpmHandle.IsVisible = false;
                    BpmInput.Focus();
                    BpmInput.SelectAll();
                    return;
                }
                down = e.GetPosition(this);
                pointer = e.Pointer;
                pointer.Capture(BpmHandle);
            });
        };
        BpmHandle.PointerMoved += (_, e) =>
        {
            if (pointer != e.Pointer) return;
            var delta = e.GetPosition(this) - down;
            value = Math.Clamp(original + (decimal)Math.Truncate((delta.X - delta.Y) / 5), 1, 1000000);
            Bpm.Text = Num(value) + " BPM";
        };
        BpmHandle.PointerReleased += (_, e) =>
        {
            if (pointer != e.Pointer) return;
            pointer = null;
            e.Pointer.Capture(null);
            Guard(() => Commit(value));
        };
        BpmHandle.PointerCaptureLost += (_, _) => { pointer = null; UpdateCursor(false); };
        void Finish(bool apply)
        {
            if (!BpmInput.IsVisible) return;
            BpmInput.IsVisible = false;
            BpmHandle.IsVisible = true;
            if (apply) Guard(() => Commit(Number(BpmInput.Text)));
            UpdateCursor(false);
        }
        BpmInput.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            Finish(e.Key == Key.Enter);
            Field.Focus(); e.Handled = true;
        };
        BpmInput.LostFocus += (_, _) => Finish(true);
    }

    private async Task TapTempo(TextBox destination)
    {
        var taps = new Queue<long>();
        var reading = Label("—   BPM", 36, "#7BE6D1");
        reading.HorizontalAlignment = HorizontalAlignment.Center;
        var counter = Label("连续敲击至少两次，停顿三秒重新测量。", 12);
        decimal tempo = 0;
        void Tap()
        {
            long now = Stopwatch.GetTimestamp();
            if (taps.Count > 0 && Stopwatch.GetElapsedTime(taps.Last(), now).TotalSeconds > 3) taps.Clear();
            taps.Enqueue(now);
            if (taps.Count > 16) taps.Dequeue();
            double seconds = Stopwatch.GetElapsedTime(taps.Peek(), now).TotalSeconds;
            tempo = taps.Count < 2 || seconds <= 0 ? 0 : Math.Round((decimal)(60 * (taps.Count - 1) / seconds), 2);
            reading.Text = tempo > 0 ? Num(tempo) + "  BPM" : "—   BPM";
            counter.Text = $"已敲击 {taps.Count} 次   ·   停顿 3 秒重新测量";
        }
        var button = Btn("敲击     Space", Tap);
        button.Height = 96;
        button.FontSize = 18;
        var stack = new StackPanel { Spacing = 14 };
        stack.Children.Add(reading); stack.Children.Add(button); stack.Children.Add(counter);
        void Down(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Space) return;
            e.Handled = true;
            if (_held.Add(Key.Space)) Tap();
        }
        AddHandler(KeyDownEvent, Down, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        try
        {
            if (await Sheet("敲击测速", stack, ["填入起始 BPM", "取消"], accept: choice => choice != 1 || tempo > 0) == 1)
                destination.Text = Num(tempo);
        }
        finally { RemoveHandler(KeyDownEvent, Down); _held.Remove(Key.Space); }
    }
}
