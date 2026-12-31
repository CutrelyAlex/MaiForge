// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private void WireSimaiTools()
    {
        FormatSimai.Content = LineIcon("M3 4H21 M3 10H13 M3 16H9 M14 21L20 15 17 12 11 18 11 21Z", size: 14);
        SimaiView.Content = LineIcon("M1 12Q12 -4 23 12 Q12 28 1 12Z M15.5 12A3.5 3.5 0 1 0 8.5 12A3.5 3.5 0 1 0 15.5 12", size: 16);
        FollowCode.Content = LineIcon("M3 8V3H8 M16 3H21V8 M3 16V21H8 M16 21H21V16 M10 8L16 12 10 16Z", size: 14);
        void Labels()
        {
            Describe(FormatSimai, Tr("谱面整理"));
            Describe(SimaiView, Tr("视图"));
        }
        Labels();
        _refreshLanguage += Labels;
        FormatSimai.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            void Add(bool simplify)
            {
                var item = new MenuItem { Header = simplify ? Tr("智能简化") : _shortcuts.Caption(Shortcut.ArrangeBars) };
                item.Click += (_, _) => Run(() => FormatBody(simplify));
                menu.Items.Add(item);
            }
            Add(false);
            Add(true);
            menu.Open(FormatSimai);
        };
        SimaiView.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            var item = CheckMenuItem(Tr("节拍辅助线"), out var check);
            check.IsVisible = _settings.BeatGuides;
            item.Click += (_, _) => Guard(() =>
            {
                Persist(_settings with { BeatGuides = !_settings.BeatGuides });
                check.IsVisible = _settings.BeatGuides;
                UpdateCaret();
            });
            menu.Items.Add(item);
            menu.Open(SimaiView);
        };
        Code.TextArea.SelectionChanged += (_, _) =>
        {
            if (!_sync && Code.IsKeyboardFocusWithin)
            {
                UpdateCaret();
                if (SimaiSearch.IsVisible) _matchSelection.IsEnabled = Code.SelectionLength > 0 || _scopeStart != null;
            }
        };
    }

    private async Task FormatBody(bool simplify)
    {
        BeforeEdit();
        string title = simplify ? Tr("智能简化") : Tr("小节整理");
        if (simplify && !_settings.SkipSimplifyPrompt)
        {
            var skip = SettingCheck("skip-simplify", Tr("下次不再确认"), false);
            if (await Dialog(title, [Label(Tr("合并完整小节内多余的空格位，保留音符和事件时间。可撤销。")), skip],
                Tr("简化"), Tr("取消")) != 1) return;
            if (skip.IsChecked == true) Persist(_settings with { SkipSimplifyPrompt = true });
        }
        var doc = Doc;
        string id = _id;
        var meter = _meter;
        var streams = _layers?.ToHashSet();
        var display = _display;
        bool types = Types;
        var selected = _selected.ToArray();
        int position = Code.CaretOffset + SourceChart.BodySpan.Start;
        var (part, slot) = SlotAt(SourceChart, position);
        int stream = ReferenceEquals(part, SourceChart) ? 0 :
            Enumerable.Range(1, SourceChart.Layers.Count).First(i => ReferenceEquals(part, SourceChart.Layer(i)));
        PrepareEdit(() =>
        {
            var next = SimaiFormat.Arrange(doc, id, meter, simplify, streams: streams);
            if (next.Text == doc.Text) return () => Info(Tr("无需整理"));
            var chart = next.Difficulties.Single(c => c.Id == id);
            var scene = PrepareScene(chart, display, types);
            var slots = chart.Layer(stream).Slots;
            int index = 0;
            while (index + 1 < slots.Count && slots[index + 1].Beat.CompareTo(slot.Beat) <= 0) index++;
            int at = Math.Max(0, slots[index].End - chart.BodySpan.Start - Math.Max(0, slot.End - position));
            if (index > 0) at = Math.Max(at, slots[index - 1].End + 1 - chart.BodySpan.Start);
            return () =>
            {
                if (_pendingText || !_editor.Apply(next, selected, title)) return;
                _draftRedo = null;
                Reload(prepared: scene, followCursor: false);
                if (selected.Length == 0)
                {
                    SelectSource(at, 0);
                    _presenter.Reveal(at);
                    UpdateCaret();
                }
                Info(title);
            };
        });
    }

    private void UpdateBeatStatus()
    {
        var chart = SourceChart;
        bool ready = !_pendingText && !Drafts.ContainsKey(_id) && Code.Document.TextLength == chart.BodySpan.Length;
        _presenter.SetGuides(ready && _settings.BeatGuides ? chart : null, _meter);
        if (!ready) { BeatStatus.Text = "—"; return; }
        int start = Code.SelectionStart + chart.BodySpan.Start;
        var (stream, first) = SlotAt(chart, start);
        var (bar, pulse) = _meter.Locate(first.Beat.ToDecimal());
        if (Code.SelectionLength == 0)
        {
            BeatStatus.Text = Fmt($"{bar} 小节 · {pulse:0.###} 拍") +
                $"  ·  {first.Division}  ·  {stream.Tempo.BpmAt(first.Beat):0.###} BPM";
            return;
        }
        int end = start + Code.SelectionLength;
        // Selecting a complete line also selects its newline. The next slot still
        // belongs to the next line.
        while (end > start + 1 && char.IsWhiteSpace(Doc.Text[end - 1])) end--;
        var (other, last) = SlotAt(chart, end - 1);
        int index = CountBefore(start);
        int count = CountBefore(end) - index;
        if (index > 0 && chart.Notes[index - 1].Span.End > start) count++;
        string notes = Fmt($"{count} 音符");
        if (!ReferenceEquals(stream, other) || ReferenceEquals(stream, chart) && chart.Layers.Any(l => l.BodySpan.Start >= start && l.BodySpan.Start < end))
        {
            BeatStatus.Text = Tr("多流选区") + "  ·  " + notes;
            return;
        }
        Beat stop = last.Beat;
        if (last.End < stream.BodySpan.End && Doc.Text[last.End] is ',' or '，') stop += last.Step;
        decimal duration = stream.Tempo.SecondsAt(stop) - stream.Tempo.SecondsAt(first.Beat);
        decimal pulses = (stop - first.Beat).ToDecimal() * _meter.Denominator / 4;
        BeatStatus.Text = Fmt($"{pulses:0.###} 拍") + $"  ·  {duration:0.###} s  ·  " + notes;

        int CountBefore(int offset)
        {
            int lo = 0, hi = chart.Notes.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (chart.Notes[mid].Span.Start < offset) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }
    }
}
