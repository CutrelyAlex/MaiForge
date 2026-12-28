// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private decimal[] _streamStarts = [0];
    private int[] _streamsByStart = [];
    private readonly List<int> _recentStreams = [];
    private bool _streamPinned;
    private (int Suggestion, bool Blocked) _lastHint;
    private SimaiDocumentEditor? _streamEditor;
    private Flyout? _streamPicker;
    private (SimaiDifficulty Chart, string Text)? _streamSource;

    // Overlay numbers are positions in the source. Deleting @01 also renumbers
    // every later stream, even when the selected number is still in range.
    private int RemapStream(int stream)
    {
        if (_streamSource is not { } old || _draftAnalysis != null || stream > old.Chart.Layers.Count) return 0;
        var source = old.Chart.Layer(stream);
        var span = source.BodySpan;
        var start = source.Tempo.SecondsAt(default);
        bool Same(SimaiDifficulty layer, string text) =>
            layer.BodySpan.Length == span.Length && layer.Tempo.SecondsAt(default) == start &&
            old.Text.AsSpan(span.Start, span.Length).SequenceEqual(text.AsSpan(layer.BodySpan.Start, span.Length));
        // A duplicate at the same time cannot be identified across a rewrite.
        if (old.Chart.Layers.Any(l => !ReferenceEquals(l, source) && Same(l, old.Text))) return 0;
        int match = 0;
        for (int i = 0; i < Chart.Layers.Count; i++)
        {
            if (!Same(Chart.Layers[i], Doc.Text)) continue;
            if (match != 0) return 0;
            match = i + 1;
        }
        return match;
    }

    private void IndexStreams()
    {
        if (!Chart.MajdataAlpha || _streamDifficulty != _id || _streamEditor != _editor)
        {
            _streamDifficulty = _id;
            _streamEditor = _editor;
            _alphaStream = 0;
            _streamPinned = false;
            _recentStreams.Clear();
        }
        else if (Chart.Layers.Count + 1 != _streamStarts.Length)
        {
            _recentStreams.Clear();
            if (_alphaStream != 0)
            {
                _alphaStream = RemapStream(_alphaStream);
                if (_alphaStream == 0)
                {
                    _streamPinned = false;
                    Info(LocalizedAlpha("写入流已移除或无法确认，已切换到主流。", "Stream removed or ambiguous. Writing to main.", "ストリームが削除されたか識別できないためメインに戻りました。"));
                }
                else _recentStreams.Add(_alphaStream);
            }
        }
        _streamSource = Chart.MajdataAlpha && _draftAnalysis == null ? (Chart, Doc.Text) : null;
        _streamStarts = [Chart.Tempo.SecondsAt(default), .. Chart.Layers.Select(l => l.Tempo.SecondsAt(default))];
        _streamsByStart = Enumerable.Range(1, _streamStarts.Length - 1).OrderBy(i => _streamStarts[i]).ToArray();
    }

    private bool CanWrite(int stream, Beat beat) => stream == 0 || stream > 0 && stream < _streamStarts.Length &&
        Chart.Layer(stream).Tempo.BeatAtSeconds(Chart.Tempo.SecondsAt(beat)) >= -0.00000051m;

    private int SuggestedStream(Beat beat)
    {
        var seconds = Chart.Tempo.SecondsAt(beat);
        int lo = 0, hi = _streamsByStart.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_streamStarts[_streamsByStart[mid]] <= seconds) lo = mid + 1;
            else hi = mid;
        }
        return lo == 0 ? 0 : _streamsByStart[lo - 1];
    }

    private string StreamCaption(int i) => i == 0 ? MainStreamLabel : $"@{i:00}  ·  {Clock((double)_streamStarts[i])}";
    private void UpdateStreamHint(bool force = false)
    {
        if (!Doc.MajdataAlpha || _streamNames.Length != _streamStarts.Length) return;
        var beat = _alphaStart == null ? CursorBeat : _alphaOrigin;
        bool blocked = !CanWrite(_alphaStream,beat);
        int suggestion = SuggestedStream(beat);
        if (!force && _lastHint == (suggestion, blocked)) return;
        _lastHint = (suggestion, blocked);
        WriteStream.Content = (_streamPinned ? "◆ " : "") + StreamCaption(_alphaStream) + " ▾";
        WriteStream.Foreground = blocked ? Palette.Warning : Palette.Text;
        ToolTip.SetTip(WriteStream, LocalizedAlpha("写入流", "Write stream", "書き込み先") + " · " +
            StreamCaption(_alphaStream) + (blocked ? "  " + Tr("目标位置早于叠加流起点。") : ""));
        SuggestStream.IsVisible = (!_streamPinned || blocked) && suggestion != _alphaStream;
        SuggestStream.Content = "→ " + _streamNames[suggestion];
        ToolTip.SetTip(SuggestStream, LocalizedAlpha("切换写入流", "Write to", "書き込み先を変更") + " · " + StreamCaption(suggestion));
    }

    private void CheckStream(int stream, Beat at)
    {
        if (CanWrite(stream, at)) return;
        if (stream < 0 || stream >= _streamStarts.Length)
            throw new ArgumentException(LocalizedAlpha("目标流已移除，请重新选择音符流。", "Target stream removed. Choose another stream.", "対象のストリームが削除されました。選び直してください。"));
        if (stream == _alphaStream && _streamPicker?.IsOpen != true) OpenWriteStreams(at);
        throw new ArgumentException($"{Clock(At(at))}  ·  {Tr("目标位置早于叠加流起点。")}  {StreamCaption(stream)}");
    }

    private void SetWriteStream(int stream)
    {
        if (!Doc.MajdataAlpha || stream < 0 || stream >= _streamStarts.Length) return;
        _alphaStream = stream;
        if (stream != 0)
        {
            _recentStreams.Remove(stream);
            _recentStreams.Insert(0, stream);
            if (_recentStreams.Count > 5) _recentStreams.RemoveAt(5);
        }
        RefreshWriteStream();
        RefreshInspector();
        Redraw();
    }

    private void OpenWriteStreams(Beat at) =>
        OpenStreamPicker(WriteStream, _alphaStart == null ? at : _alphaOrigin, _alphaStream, SetWriteStream, true);

    private void OpenStreamPicker(Control anchor, Beat at, int current, Action<int> choose, bool writing)
    {
        _streamPicker?.Hide();
        var document = Doc;
        var chart = Chart;
        var box = new StackPanel { Width = 285, Spacing = 5 };
        var popup = _streamPicker = new Flyout { Content = box, Placement = PlacementMode.BottomEdgeAlignedRight };
        void Pick(int id)
        {
            popup.Hide();
            if (document == Doc && chart == Chart) choose(id);
        }
        var recommended = SuggestedStream(at);
        var search = new TextBox { PlaceholderText = LocalizedAlpha("输入流编号或起点时间", "Stream number or start time", "番号または開始時刻") };
        box.Children.Add(Label(Clock(At(at)) + "   ·   " + StreamCaption(current), 12));
        box.Children.Add(search);
        var main = Btn(MainStreamLabel, () => Pick(0),current == 0);
        if (recommended > 0)
            box.Children.Add(Pair(main,Btn(LocalizedAlpha("最近", "Nearest", "直近") + $"  @{recommended:00}", () => Pick(recommended))));
        else box.Children.Add(main);
        var results = new StackPanel { Spacing = 2 };
        box.Children.Add(new ScrollViewer { Content = results, MaxHeight = 220 });
        int? first = null;
        void Filter()
        {
            results.Children.Clear();
            var input = search.Text?.Trim().TrimStart('@') ?? "";
            bool numbered = int.TryParse(input, out int number);
            var order = _recentStreams.Concat(_streamsByStart).Distinct();
            if (numbered && number > 0 && number < _streamStarts.Length) order = order.Prepend(number).Distinct();
            first = null;
            foreach (var id in order)
            {
                string caption = StreamCaption(id);
                if (input.Length > 0 && number != id && !caption.Contains(input, StringComparison.OrdinalIgnoreCase)) continue;
                bool available = CanWrite(id,at);
                var b = Btn(caption, () => Pick(id), current == id);
                b.IsEnabled = writing || available;
                if (!available) ToolTip.SetTip(b,Tr("目标位置早于叠加流起点。"));
                else if (!writing) ToolTip.SetTip(b,Clock(At(at)) + "  ·  " + ChartEdit.LocalBeat(chart,id,at));
                if (b.IsEnabled) first ??= id;
                results.Children.Add(b);
                if (results.Children.Count == 32 && _streamStarts.Length > 32)
                {
                    results.Children.Add(Label(LocalizedAlpha("输入编号查找其他流", "Enter a number to find more", "番号で他のストリームを検索"), 12));
                    break;
                }
            }
        }
        search.TextChanged += (_,_) => { if (chart == Chart) Filter(); };
        search.KeyDown += (_,e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (search.Text?.Trim().TrimStart('@') == "0") Pick(0);
            else if (first is { } id) Guard(() => Pick(id));
        };
        Filter();
        if (writing)
        {
            var pin = new CheckBox { Content = LocalizedAlpha("固定写入流", "Pin write stream", "書き込み先を固定"), IsChecked = _streamPinned };
            pin.Click += (_,_) => { _streamPinned = pin.IsChecked == true; UpdateStreamHint(true); };
            var jump = Btn(LocalizedAlpha("跳到流起点", "Go to start", "開始位置へ"), () =>
            {
                popup.Hide();
                if (chart == Chart) Seek((double)_streamStarts[current]);
            });
            box.Children.Add(Pair(pin,jump));
            var create = Btn(LocalizedAlpha("＋ 在此新建叠加流", "＋ New stream here", "＋ ここに追加"), () =>
            {
                popup.Hide();
                if (chart == Chart) InsertAlphaCommand("@*{8},*@",at,0);
            });
            create.IsEnabled = !LaneProtected(EventLane) && _alphaStart == null;
            box.Children.Add(create);
        }
        popup.Opened += (_,_) => search.Focus();
        popup.ShowAt(anchor);
    }
}
