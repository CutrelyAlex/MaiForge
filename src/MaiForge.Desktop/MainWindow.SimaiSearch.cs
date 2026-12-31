// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private readonly TextBox _findText = SearchField(), _replacement = SearchField();
    private readonly TextBlock _findCount = Label("", 11, Palette.Muted);
    private readonly ToggleButton _matchRegex = SearchSwitch(".*"), _matchCase = SearchSwitch("Aa"),
        _matchSelection = SearchSwitch(""), _matchStream = SearchSwitch(""), _matchNotes = SearchSwitch(""),
        _jumpBar = SearchSwitch(""), _showReplace = SearchSwitch("");
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly record struct SearchHit(int Start, int Length, Match? Match);
    private readonly List<SearchHit> _found = [];
    private TextAnchor? _scopeStart, _scopeEnd;
    private int _searchLayer, _currentHit = -1;
    private bool _jumpMode, _buildingSearch, _revealSearch;
    private string _lastSearch = "";
    private Control _replaceRow = null!, _findOptions = null!;
    private Button _replaceOne = null!, _replaceAll = null!, _findBack = null!, _findForward = null!;

    private static TextBox SearchField() => new()
    {
        Height = 27, MinHeight = 0, MinWidth = 0, Padding = new(5, 1), FontSize = 12,
        VerticalContentAlignment = VerticalAlignment.Center
    };

    private static ToggleButton SearchSwitch(string text) => new()
    {
        Content = text, Height = 23, MinHeight = 0, MinWidth = 0, Width = 24,
        FontSize = 12, Padding = default, Classes = { "flat" }
    };

    private void WireSearch()
    {
        Button Icon(string path, Action click)
        {
            var button = Btn("", click);
            button.Content = LineIcon(path, size: 13);
            button.MinWidth = button.MinHeight = 0;
            button.Width = 21;
            button.Height = 25;
            button.Padding = default;
            button.Classes.Add("flat");
            return button;
        }
        _findBack = Icon("M3 15L12 6 21 15", () => FindMatch(-1));
        _findForward = Icon("M3 9L12 18 21 9", () => { if (_jumpMode) JumpToCode(); else FindMatch(1); });
        var close = Icon("M4 4L20 20 M4 20L20 4", () => CloseSearch());
        _replaceOne = Icon("M3 5H16Q22 5 22 11Q22 17 16 17H3 M9 11L3 17 9 23", () => ReplaceMatches(false));
        _replaceAll = Icon("M2 2H16Q22 2 22 8Q22 14 16 14H3 M9 8L3 14 9 20 M3 24H20", () => ReplaceMatches(true));
        _matchSelection.Content = LineIcon("M2 7V3H7 M17 3H22V7 M2 17V21H7 M17 21H22V17 M6 9H18 M6 15H14", size: 14);
        _matchStream.Content = LineIcon("M1 7L12 1 23 7 12 13Z M1 12L12 18 23 12 M1 17L12 23 23 17", size: 14);
        _matchNotes.Content = LineIcon("M8 17V5L20 2V14 M8 17A3.5 3 0 1 0 1 17A3.5 3 0 1 0 8 17 M20 14A3.5 3 0 1 0 13 14A3.5 3 0 1 0 20 14", size: 14);
        _findCount.TextWrapping = TextWrapping.NoWrap;
        _findCount.TextTrimming = TextTrimming.CharacterEllipsis;
        _findCount.HorizontalAlignment = HorizontalAlignment.Right;
        _jumpBar.Width = double.NaN;
        _jumpBar.Padding = new(6, 1);
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1,
            Children = { _matchRegex, _matchCase, _matchSelection, _matchStream, _matchNotes } };
        _findOptions = options;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Children = { _findBack, _findForward, close } };
        _replaceRow = Pair(_replacement, new StackPanel { Orientation = Orientation.Horizontal,
            Children = { _replaceOne, _replaceAll } }, "*,Auto");
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 2 };
        Grid.SetColumn(_findText, 1);
        Grid.SetColumn(actions, 2);
        header.Children.Add(_showReplace);
        header.Children.Add(_findText);
        header.Children.Add(actions);
        var modes = new Grid { Children = { options, _jumpBar } };
        SimaiSearch.Child = new StackPanel { Spacing = 3, Children = { header, _replaceRow, Pair(modes, _findCount, "Auto,*") } };
        void Labels()
        {
            Describe(_showReplace, Tr("查找替换"));
            Describe(close, Tr("关闭"));
            Describe(_findBack, Tr("上一个匹配"));
            Describe(_findForward, _jumpMode ? Tr("跳转") : Tr("下一个匹配"));
            Describe(_replaceOne, Tr("替换当前匹配"));
            Describe(_replaceAll, Tr("全部替换"));
            Describe(_matchCase, Tr("区分大小写"));
            Describe(_matchRegex, Tr("正则表达式"));
            Describe(_matchSelection, Tr("仅在选区内查找"));
            Describe(_matchStream, Tr("仅查找当前流"));
            Describe(_matchNotes, Tr("音符写法、类型或 ID"));
            _replacement.PlaceholderText = Tr("替换为");
            _jumpBar.Content = Tr("按小节跳转");
            SearchMode();
        }
        _refreshLanguage += Labels;
        Labels();
        _showReplace.IsCheckedChanged += (_, _) => SearchMode();
        foreach (var toggle in new[] { _matchCase, _matchRegex, _matchNotes, _matchStream, _matchSelection, _jumpBar })
            toggle.IsCheckedChanged += (_, _) =>
            {
                if (_buildingSearch) return;
                if (toggle == _matchRegex && _matchRegex.IsChecked == true) _matchNotes.IsChecked = false;
                if (toggle == _matchNotes && _matchNotes.IsChecked == true) _matchRegex.IsChecked = false;
                if (toggle == _matchSelection && toggle.IsChecked == true && Code.SelectionLength > 0 &&
                    (_scopeStart == null || _currentHit < 0 || _found[_currentHit].Start != Code.SelectionStart ||
                        _found[_currentHit].Length != Code.SelectionLength)) CaptureSelection();
                if (toggle == _matchStream && toggle.IsChecked == true) _searchLayer = _alphaStream;
                SearchMode();
                QueueSearch(true);
            };
        _findText.TextChanged += (_, _) => QueueSearch(true);
        _searchTimer.Tick += (_, _) => Guard(() => RefreshSearch(_revealSearch && SimaiSearch.IsKeyboardFocusWithin));
        Code.TextChanged += (_, _) => QueueSearch();
    }

    private void SearchMode()
    {
        _showReplace.Content = LineIcon(_showReplace.IsChecked == true ? "M3 9L12 18 21 9" : "M8 3L17 12 8 21", size: 11);
        _showReplace.IsVisible = _findBack.IsVisible = _findOptions.IsVisible = !_jumpMode;
        _jumpBar.IsVisible = _jumpMode;
        _replaceRow.IsVisible = !_jumpMode && _showReplace.IsChecked == true;
        _findText.PlaceholderText = _jumpMode ? _jumpBar.IsChecked == true ? Tr("小节号") : Tr("行号") :
            _matchNotes.IsChecked == true ? Tr("音符写法、类型或 ID") : Tr("查找");
        Describe(_findForward, _jumpMode ? Tr("跳转") : Tr("下一个匹配"));
    }

    private Task Search() { OpenSearch(); return Task.CompletedTask; }

    private void CaptureSelection()
    {
        _scopeStart = Code.Document.CreateAnchor(Code.SelectionStart);
        _scopeEnd = Code.Document.CreateAnchor(Code.SelectionStart + Code.SelectionLength);
        _scopeStart.MovementType = AnchorMovementType.BeforeInsertion;
        _scopeEnd.MovementType = AnchorMovementType.AfterInsertion;
        _scopeStart.SurviveDeletion = _scopeEnd.SurviveDeletion = true;
    }

    private void OpenSearch(bool replace = false, bool jump = false)
    {
        if (!CodePane.IsVisible) { _showCode = true; SetPreview(false); }
        CloseCompletion();
        _buildingSearch = true;
        if (!SimaiSearch.IsVisible || _jumpMode != jump)
        {
            if (_jumpMode) _findText.Text = _lastSearch;
            if (jump) { _lastSearch = _findText.Text ?? ""; _findText.Text = ""; }
            else if (Code.SelectionLength is > 0 and < 128 && !Code.SelectedText.Contains('\n') &&
                _matchRegex.IsChecked != true && _matchNotes.IsChecked != true)
                _findText.Text = Code.SelectedText;
            if (Code.SelectionLength > 0) CaptureSelection();
            _matchSelection.IsChecked = _matchStream.IsChecked = false;
        }
        _jumpMode = jump;
        _showReplace.IsChecked = replace;
        _searchLayer = _alphaStream;
        _matchStream.IsVisible = Doc.MajdataAlpha;
        _buildingSearch = false;
        SearchMode();
        SimaiSearch.IsVisible = true;
        RefreshSearch(false);
        _findText.Focus();
        _findText.SelectAll();
    }

    private void CloseSearch(bool focus = true)
    {
        SimaiSearch.IsVisible = false;
        _scopeStart = _scopeEnd = null;
        _searchTimer.Stop();
        _found.Clear();
        _presenter.SetMatches([]);
        if (focus) Code.TextArea.Focus();
    }

    private void QueueSearch(bool reveal = false)
    {
        if (!SimaiSearch.IsVisible || _buildingSearch) return;
        _revealSearch = reveal;
        _searchTimer.Stop();
        _searchTimer.Start();
        _replaceOne.IsEnabled = _replaceAll.IsEnabled = false;
        _presenter.SetMatches([]);
    }

    private void RefreshSearch(bool reveal)
    {
        _searchTimer.Stop();
        _found.Clear();
        _currentHit = -1;
        _presenter.SetMatches([]);
        _replaceOne.IsEnabled = _replaceAll.IsEnabled = false;
        _findCount.Text = "";
        _findCount.Foreground = Palette.Muted;
        _matchSelection.IsEnabled = _scopeStart != null || Code.SelectionLength > 0;
        _matchStream.IsVisible = Doc.MajdataAlpha;
        string query = _findText.Text ?? "";
        if (_jumpMode || query.Length == 0) return;
        if (_matchSelection.IsChecked != true && Code.SelectionLength > 0 && Code.IsKeyboardFocusWithin)
            CaptureSelection();
        bool notes = _matchNotes.IsChecked == true;
        bool oneStream = Doc.MajdataAlpha && _matchStream.IsChecked == true;
        if ((oneStream || notes) && (_pendingText || Drafts.ContainsKey(_id)))
        {
            _findCount.Text = _pendingText ? Tr("正在解析…") : Tr("草稿");
            return;
        }
        var chart = SourceChart;
        int origin = chart.BodySpan.Start;
        int from = 0, end = Code.Document.TextLength;
        if (_matchSelection.IsChecked == true)
        {
            if (_scopeStart == null || _scopeEnd == null) return;
            from = _scopeStart.Offset;
            end = _scopeEnd.Offset;
        }
        if (oneStream && (!InLayer(_searchLayer) || _searchLayer > chart.Layers.Count)) _searchLayer = _alphaStream;
        LayerText? stream = oneStream ? new(Code.Document, chart, [_searchLayer]) : null;
        bool Allowed(int start, int length) => start >= from && start + length <= end &&
            (_layers == null || Writable(start, length)) &&
            (stream == null || stream.GetDeletableSegments(new SimpleSegment(start, length)).Any());
        bool sensitive = _matchCase.IsChecked == true;
        try
        {
            if (notes)
            {
                var comparison = sensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                bool type = Enum.TryParse<SimaiNoteKind>(query, !sensitive, out var kind) &&
                    kind.ToString().Equals(query, comparison);
                foreach (var n in chart.Notes)
                {
                    if (type ? n.Kind != kind : query is "星星" or "スライド" ? !Notation.IsSlide(n) :
                        !n.Id.Equals(query, comparison) && !n.Token.Contains(query, comparison)) continue;
                    int at = n.Span.Start - origin;
                    if (Allowed(at, n.Span.Length)) _found.Add(new(at, n.Span.Length, null));
                }
            }
            else
            {
                bool regex = _matchRegex.IsChecked == true;
                var pattern = new Regex(regex ? query : Regex.Escape(query), RegexOptions.Multiline | RegexOptions.CultureInvariant |
                    (sensitive ? RegexOptions.None : RegexOptions.IgnoreCase), TimeSpan.FromMilliseconds(60));
                string text = Code.Text;
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                for (var m = pattern.Match(text, from, end - from); m.Success; m = m.NextMatch())
                {
                    if (elapsed.ElapsedMilliseconds > 160) throw new RegexMatchTimeoutException();
                    if (m.Length == 0 || !Allowed(m.Index, m.Length)) continue;
                    _found.Add(new(m.Index, m.Length, regex ? m : null));
                }
            }
        }
        catch (Exception ex) when (ex is RegexMatchTimeoutException or ArgumentException)
        {
            _found.Clear();
            _findCount.Text = ex is RegexMatchTimeoutException ? Tr("超时") : Tr("正则无效");
            _findCount.Foreground = Palette.Warning;
            return;
        }
        if (_found.Count == 0) { _findCount.Text = "0 / 0"; return; }
        _presenter.SetMatches(_found.Select(h => (h.Start, h.Length)).ToArray());
        _replaceOne.IsEnabled = _replaceAll.IsEnabled = true;
        _currentHit = Math.Max(0, _found.FindIndex(h => h.Start >= Code.SelectionStart));
        if (reveal) ShowMatch();
        else _findCount.Text = $"{_currentHit + 1} / {_found.Count}";
    }

    private void FindMatch(int direction)
    {
        if (_searchTimer.IsEnabled) RefreshSearch(false);
        if (_found.Count == 0) return;
        int index = direction > 0 ? _found.FindIndex(h => h.Start > Code.SelectionStart ||
            h.Start == Code.SelectionStart && Code.SelectionLength == 0) : _found.FindLastIndex(h => h.Start < Code.SelectionStart);
        _currentHit = index >= 0 ? index : direction > 0 ? 0 : _found.Count - 1;
        ShowMatch();
    }

    private void ShowMatch()
    {
        var hit = _found[_currentHit];
        _findCount.Text = $"{_currentHit + 1} / {_found.Count}";
        SelectSource(hit.Start, hit.Length);
        if (Code.IsKeyboardFocusWithin) _presenter.Reveal(hit.Start);
        UpdateCaret();
        if (!_pendingText && !Drafts.ContainsKey(_id) && !Code.IsKeyboardFocusWithin && hit.Length < 2048) FollowText();
    }

    private void ReplaceMatches(bool all)
    {
        FlushText();
        if (_searchTimer.IsEnabled) RefreshSearch(false);
        if (_found.Count == 0) return;
        var hit = _found[_currentHit];
        if (!all && (hit.Start != Code.SelectionStart || hit.Length != Code.SelectionLength))
        {
            ShowMatch();
            return;
        }
        string value = _replacement.Text ?? "";
        var edits = new List<(SearchHit Hit, string Text)>();
        long total = 0;
        foreach (var item in all ? _found : new List<SearchHit> { hit })
        {
            if (!Writable(item.Start, item.Length)) throw new InvalidOperationException(Tr("选区包含只读内容。"));
            string next = item.Match?.Result(value) ?? value;
            if ((total += next.Length) > 16 * 1024 * 1024) throw new InvalidOperationException(Tr("替换结果过长，请缩小选区。"));
            edits.Add((item, next));
        }
        using (Code.Document.RunUpdate())
            for (int i = edits.Count - 1; i >= 0; i--)
            {
                var (item, next) = edits[i];
                Code.Document.Replace(item.Start, item.Length, next);
            }
        Code.Select(edits[0].Hit.Start + edits[0].Text.Length, 0);
        BeginTextEdit();
        RefreshSearch(!all);
        Info(Fmt($"已替换 {edits.Count} 处"));
    }

    private void JumpToCode()
    {
        if (!int.TryParse(_findText.Text, out var target) || target < 1) { _findCount.Text = "—"; return; }
        int at;
        if (_jumpBar.IsChecked == true)
        {
            BeforeEdit();
            var stream = Chart.Layer(_alphaStream);
            Beat beat = _meter.AtPulse((target - 1L) * _meter.Numerator);
            int i = 0;
            while (i < stream.Slots.Count && stream.Slots[i].Beat.CompareTo(beat) < 0) i++;
            if (i == stream.Slots.Count) { _findCount.Text = "—"; return; }
            at = (i == 0 ? stream.BodySpan.Start : stream.Slots[i - 1].End + 1) - Chart.BodySpan.Start;
            while (at < Code.Document.TextLength && char.IsWhiteSpace(Code.Document.GetCharAt(at))) at++;
            Seek((double)stream.Tempo.SecondsAt(beat));
        }
        else
        {
            if (target > Code.Document.LineCount) { _findCount.Text = "—"; return; }
            at = Code.Document.GetLineByNumber(target).Offset;
        }
        CloseSearch();
        SelectSource(at, 0);
        _presenter.Reveal(at);
        UpdateCaret();
    }
}
