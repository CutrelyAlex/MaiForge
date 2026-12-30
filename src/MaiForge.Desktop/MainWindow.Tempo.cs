// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Threading;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private Beat _tempoBeat;
    private void EditTempoAtCursor()
    {
        BeforeEdit();
        // Do not snap an existing tempo marker onto a different subdivision.
        var exact = _scene.TempoMarkers.FirstOrDefault(m => Math.Abs(m.Seconds - _seconds) < .00001);
        OpenTempo(exact.After > 0 ? exact.Beat : CursorBeat);
    }

    private void OpenTempo(Beat beat)
    {
        RequireAllLayers();
        if (_full) ToggleFull();
        if (!_showTimeline) { _showTimeline = true; ApplyPanels(); }
        _tempoBeat = beat;
        Seek(At(beat));
        RefreshTempoTitle();
        TempoValue.Text = Num(Chart.Tempo.BpmAt(beat));
        TempoError.IsVisible = false;
        TempoValue.Classes.Remove("invalidValue");
        TempoPopup.IsVisible = true;
        PositionTempo();
        Dispatcher.UIThread.Post(() =>
        {
            if (!TempoPopup.IsVisible) return;
            UpdateCursor();
            TempoValue.Focus();
            TempoValue.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    private void RefreshTempoTitle()
    {
        var exists = Chart.Tempo.Changes.Any(c => c.Beat == _tempoBeat);
        TempoTitle.Text = Fmt($"{(exists ? Tr("修改") : Tr("插入"))}变速点   ·   {Clock(At(_tempoBeat))}");
    }

    private void PositionTempo()
    {
        if (!TempoPopup.IsVisible) return;
        double x = X(At(_tempoBeat));
        TempoPopup.Margin = new Thickness(Math.Clamp(x - TempoPopup.Width / 2, Gutter + 2,
            Math.Max(Gutter + 2, Timeline.Bounds.Width - TempoPopup.Width - 4)), 24, 0, 0);
    }

    private void FinishTempo(bool apply)
    {
        if (!TempoPopup.IsVisible) return;
        if (apply)
        {
            try
            {
                var value = Number(TempoValue.Text);
                if (value <= 0 || value > 1000000 || Num(value) == "0") throw new ArgumentException(Tr("BPM 必须大于 0 且不超过 1000000"));
                if (value != Chart.Tempo.BpmAt(_tempoBeat))
                {
                    var text = ChartEdit.TempoAt(Doc, Chart, _tempoBeat, value);
                    ReplaceDocument(text, Tr("插入或修改变速点"));
                    Seek(At(_tempoBeat));
                }
            }
            catch (Exception ex)
            {
                TempoError.Text = ex.Message;
                TempoError.IsVisible = true;
                TempoValue.Classes.Set("invalidValue", true);
                TempoValue.Focus();
                return;
            }
        }
        TempoPopup.IsVisible = false;
        Timeline.Focus();
    }

    private void WireBpm()
    {
        ConfirmTempo.Click += (_, _) => FinishTempo(true);
        CancelTempo.Click += (_, _) => FinishTempo(false);
        TempoValue.TextChanging += (_, _) =>
        {
            TempoError.IsVisible = false;
            TempoValue.Classes.Remove("invalidValue");
        };
        Timeline.SizeChanged += (_, _) => PositionTempo();
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (TempoPopup.IsVisible && e.Source is Visual v && v != TempoPopup && !TempoPopup.IsVisualAncestorOf(v))
                TempoPopup.IsVisible = false;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Point down = default;
        Beat segment = default, cursor = default;
        decimal value = 0, original = 0;
        IPointer? pointer = null;
        void Commit(decimal tempo)
        {
            if (tempo is <= 0 or > 1000000) throw new ArgumentException(Tr("BPM 必须为有效正数。"));
            if (tempo == original) { UpdateCursor(false); return; }
            RequireAllLayers();
            ReplaceDocument(ChartEdit.TempoAt(Doc, Chart, segment, tempo), Tr("修改当前速度段 BPM"));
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
        var reading = Label("—   BPM", 36, Palette.Accent);
        reading.HorizontalAlignment = HorizontalAlignment.Center;
        var counter = Label(Tr("连续敲击至少两次，停顿三秒重新测量。"), 12);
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
            counter.Text = Fmt($"已敲击 {taps.Count} 次   ·   停顿 3 秒重新测量");
        }
        var button = Btn(Tr("敲击     Space"), Tap);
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
            if (await Sheet(Tr("敲击测速"), stack, [Tr("填入起始 BPM"), Tr("取消")], accept: choice => choice != 1 || tempo > 0) == 1)
                destination.Text = Num(tempo);
        }
        finally { RemoveHandler(KeyDownEvent, Down); _held.Remove(Key.Space); }
    }
}
