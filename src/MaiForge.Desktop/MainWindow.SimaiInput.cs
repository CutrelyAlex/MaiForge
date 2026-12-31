// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private SimaiTyping _typing = null!;
    private Popup? _completion;
    private SimaiTyping.Suggestions? _candidates;
    private int _candidateIndex, _inputVersion;
    private readonly StackPanel _choices = new();
    private readonly ScrollViewer _choiceScroll = new() { MaxHeight = 180, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    private bool Writable(int start, int length)
    {
        if (Code.IsReadOnly || start < 0 || length < 0 || start + length > Code.Document.TextLength) return false;
        var provider = Code.TextArea.ReadOnlySectionProvider;
        return provider.CanInsert(start) && (length == 0 || provider.GetDeletableSegments(new SimpleSegment(start, length))
            .Any(s => s.Offset == start && s.Length == length));
    }

    private void ReplaceCode(int start, int length, string text, int caret, int selected = 0)
    {
        if (!Writable(start, length)) throw new InvalidOperationException(Tr("选区包含只读内容。"));
        CloseCompletion();
        Code.Document.Replace(start, length, text);
        Code.Select(caret, selected);
        Code.TextArea.Caret.BringCaretToView();
    }

    private void WireSimaiInput()
    {
        _typing = new(Code.Document);
        _choiceScroll.Content = _choices;
        var area = Code.TextArea;
        area.Caret.PositionChanged += (_, _) => CloseCompletion();
        area.TextView.ScrollOffsetChanged += (_, _) => CloseCompletion();
        Code.LostFocus += (_, _) => CloseCompletion();
        Code.DetachedFromVisualTree += (_, _) => CloseCompletion();
        Code.TextChanged += (_, _) => CloseCompletion();
        area.TextEntering += (_, e) =>
        {
            if (_sync || e.Handled || e.Text is not { Length: > 0 } value ||
                !_settings.ConvertSimaiInput && !_settings.CompleteSimai) return;
            int at = Code.SelectionStart;
            var state = _typing.Before(Code.Document, at, Doc.MajdataAlpha);
            string input = _settings.ConvertSimaiInput ? SimaiTyping.Scan(value, state, Doc.MajdataAlpha, true).Text : value;
            if (_settings.CompleteSimai && (!state.Literal || state.Image && input == "]") &&
                !state.Command && input.Length == 1 && Code.SelectionLength == 0)
            {
                char ch = input[0];
                if (ch is ']' or ')' or '}' && at < Code.Document.TextLength && Code.Document.GetCharAt(at) == ch)
                {
                    e.Handled = true;
                    Code.CaretOffset = at + 1;
                    return;
                }
                char close = ch switch { '[' => ']', '(' => ')', '{' => '}', _ => '\0' };
                if (close != '\0' && Writable(at, 0))
                {
                    e.Handled = true;
                    bool paired = at < Code.Document.TextLength && Code.Document.GetCharAt(at) == close;
                    ReplaceCode(at, 0, paired ? input : input + close, at + 1);
                    QueueCompletion();
                    return;
                }
            }
            if (input != value)
            {
                e.Handled = true;
                if (Writable(at, Code.SelectionLength))
                {
                    ReplaceCode(at, Code.SelectionLength, input, at + input.Length);
                    if (input.Length == 1) QueueCompletion();
                }
            }
        };
        area.TextEntered += (_, e) =>
        {
            if (e.Text is { Length: 1 } && _settings.CompleteSimai) QueueCompletion();
        };
        area.TextPasted += (_, e) =>
        {
            if (!_settings.ConvertSimaiInput || e.Text is not { Length: > 0 } text || !text.Any(c => c >= '　')) return;
            int at = Code.CaretOffset - text.Length;
            if (!Writable(at, text.Length) || Code.Document.GetText(at, text.Length) != text) return;
            var state = _typing.Before(Code.Document, at, Doc.MajdataAlpha);
            string converted = SimaiTyping.Scan(text, state, Doc.MajdataAlpha, true).Text;
            if (converted != text) ReplaceCode(at, text.Length, converted, at + text.Length);
        };
    }

    private void QueueCompletion()
    {
        int version = ++_inputVersion;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _inputVersion || !Code.IsKeyboardFocusWithin || !_settings.CompleteSimai ||
                Code.SelectionLength != 0 || !Code.IsEffectivelyVisible) return;
            Guard(ShowCompletion);
        }, DispatcherPriority.Loaded);
    }

    private void ShowCompletion()
    {
        var doc = Code.Document;
        int at = Code.CaretOffset;
        if (at == 0 || !Writable(at, 0)) return;
        char last = doc.GetCharAt(at - 1);
        if (!char.IsAsciiLetterOrDigit(last) && last is not ('(' or '{' or '[' or ':' or '*' or '.' or '_' or '<' or '#')) return;
        var state = _typing.Before(doc, at, Doc.MajdataAlpha);
        if (state.Literal) return;
        int from = Math.Max(0, at - 960);
        var (stream, slot) = SlotAt(SourceChart, at + SourceChart.BodySpan.Start);
        var items = SimaiTyping.Suggest(doc.GetText(from, at - from), at,
            at < doc.TextLength ? doc.GetCharAt(at) : '\0', state, Doc.MajdataAlpha,
            stream.Tempo.BpmAt(slot.Beat), slot.Division ?? "{16}", CueName);
        if (items == null || !Writable(items.Start, items.Length)) return;
        if (at < doc.TextLength && char.IsAsciiDigit(doc.GetCharAt(at)) && items.Items[0].Insert[^1] is ']' or '}' or ')')
        {
            int end = at;
            while (end < doc.TextLength && (char.IsAsciiDigit(doc.GetCharAt(end)) || doc.GetCharAt(end) is ':' or '#' or '.')) end++;
            if (end < doc.TextLength && doc.GetCharAt(end) == items.Items[0].Insert[^1]) return;
        }
        _candidates = items;
        _candidateIndex = 0;
        _choices.Children.Clear();
        for (int i = 0; i < items.Items.Count; i++)
        {
            int index = i;
            var item = items.Items[i];
            var text = Label(item.Text, 12, Palette.Text);
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            text.TextWrapping = TextWrapping.NoWrap;
            var detail = Label(item.Detail, 11, Palette.Muted);
            detail.MaxWidth = 145;
            detail.TextWrapping = TextWrapping.NoWrap;
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            var b = Btn("", () => InsertCompletion(index));
            b.Focusable = false;
            b.Classes.Add("flat");
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Height = 29;
            b.MinHeight = 0;
            b.Content = Pair(text, detail, "*,Auto");
            b.PointerEntered += (_, _) => SelectCompletion(index);
            _choices.Children.Add(b);
        }
        var view = Code.TextArea.TextView;
        if (_completion == null)
        {
            _completion = new Popup
            {
                PlacementTarget = view, Placement = PlacementMode.BottomEdgeAlignedLeft,
                TakesFocusFromNativeControl = false, IsLightDismissEnabled = false,
                Child = new Border
                {
                    Background = Palette.Panel, BorderBrush = Palette.Edge, BorderThickness = new(1), CornerRadius = new(8),
                    Width = 270, Padding = new(4), Child = _choiceScroll
                }
            };
        }
        var rect = Code.TextArea.Caret.CalculateCaretRectangle().Translate(-view.ScrollOffset);
        _completion.PlacementRect = rect.Inflate(2);
        _completion.IsOpen = true;
        _choiceScroll.Offset = default;
        SelectCompletion(0);
    }

    private void SelectCompletion(int index)
    {
        if (_candidates == null) return;
        _candidateIndex = index;
        for (int i = 0; i < _choices.Children.Count; i++)
            ((Button)_choices.Children[i]).Background = i == index ? Palette.Tint : Brushes.Transparent;
        _choices.Children[index].BringIntoView();
    }

    private void InsertCompletion(int index)
    {
        if (_candidates is not { } list) return;
        var item = list.Items[index];
        int at = list.Start + item.Insert.Length - (item.Select > 0 ? item.Select + 1 : 0);
        ReplaceCode(list.Start, list.Length, item.Insert, at, item.Select);
        Code.TextArea.Focus();
    }

    private void CloseCompletion()
    {
        _inputVersion++;
        _candidates = null;
        if (_completion != null) _completion.IsOpen = false;
    }

    private bool CompletionKey(KeyEventArgs e)
    {
        int at = Code.CaretOffset;
        if (e.Key == Key.Back && e.KeyModifiers == 0 && _settings.CompleteSimai && Code.SelectionLength == 0 &&
            at > 0 && at < Code.Document.TextLength &&
            Code.Document.GetText(at - 1, 2) is "[]" or "{}" or "()" &&
            !_typing.Before(Code.Document, at, Doc.MajdataAlpha).Literal && Writable(at - 1, 2))
        {
            ReplaceCode(at - 1, 2, "", at - 1);
            return true;
        }
        if (_completion?.IsOpen != true || _candidates == null || e.KeyModifiers != 0) return false;
        int count = _candidates.Items.Count;
        switch (e.Key)
        {
            case Key.Escape: CloseCompletion(); return true;
            case Key.Tab: Guard(() => InsertCompletion(_candidateIndex)); return true;
            case Key.Up: SelectCompletion((_candidateIndex + count - 1) % count); return true;
            case Key.Down: SelectCompletion((_candidateIndex + 1) % count); return true;
            default: CloseCompletion(); return false;
        }
    }

    private static (SimaiDifficulty Stream, BeatSlot Slot) SlotAt(SimaiDifficulty chart, int offset)
    {
        int low = 0, high = chart.Layers.Count;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (chart.Layers[mid].BodySpan.Start <= offset) low = mid + 1;
            else high = mid;
        }
        if (low > 0 && chart.Layers[low - 1].BodySpan.End >= offset) chart = chart.Layers[low - 1];
        var slots = chart.Slots;
        low = 0;
        high = slots.Count;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (slots[mid].End < offset) low = mid + 1;
            else high = mid;
        }
        return (chart, slots.Count == 0 ? default : slots[Math.Min(low, slots.Count - 1)]);
    }
}
