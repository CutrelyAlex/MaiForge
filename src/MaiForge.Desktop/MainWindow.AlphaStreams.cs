// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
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
    private readonly record struct PickerState(Beat At, int Current, bool Pinned, bool CanCreate,
        string Language, Appearance Theme, TopLevel? Window);
    private (PickerState State, Flyout Popup, ScrollViewer Scroll)? _writePicker;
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

    private void IndexStreams(TimelineIndex index)
    {
        _writePicker = null;
        if (!Chart.MajdataAlpha || _streamDifficulty != _id || _streamEditor != _editor)
        {
            _layers = null;
            _autoLayer = false;
            _openTracks.Clear();
            _streamDifficulty = _id;
            _streamEditor = _editor;
            _alphaStream = 0;
            _streamPinned = false;
            _recentStreams.Clear();
        }
        else if (Chart.Layers.Count + 1 != _streamStarts.Length)
        {
            _layers = null;
            _autoLayer = false;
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
        if (_layers != null && _draftAnalysis != null) { _layers = null; _alphaStream = 0; _autoLayer = false; }
        _streamSource = Chart.MajdataAlpha && _draftAnalysis == null ? (Chart, Doc.Text) : null;
        _streamStarts = index.Starts;
        _streamsByStart = index.Streams;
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

    private static string OverlayCaption(int id, decimal start) => $"@{id:00}  ·  {Clock((double)start)}";
    private string StreamCaption(int i) => i == 0 ? MainStreamLabel : OverlayCaption(i, _streamStarts[i]);
    private void UpdateStreamHint(bool force = false)
    {
        if (!Doc.MajdataAlpha || _streamNames.Length != _streamStarts.Length) return;
        var beat = _alphaStart == null ? CursorBeat : _alphaOrigin;
        if (_autoLayer && _layers is {Count: > 1} && !_streamPinned)
        {
            int current = FirstWritable(beat);
            if (current != _alphaStream) { _alphaStream = current; force = true; }
        }
        bool blocked = !CanWrite(_alphaStream,beat);
        int suggestion = SuggestedStream(beat);
        if (!force && _lastHint == (suggestion, blocked)) return;
        _lastHint = (suggestion, blocked);
        WriteStream.Content = _layers?.Count == 0 ? LocalizedAlpha("未选流","No layer","未選択") :
            (_streamPinned ? "◆ " : "") + StreamCaption(_alphaStream) + " ▾";
        WriteStream.Foreground = blocked ? Palette.Warning : Palette.Text;
        ToolTip.SetTip(WriteStream, LocalizedAlpha("写入流", "Write stream", "書き込み先") + " · " +
            StreamCaption(_alphaStream) + (blocked ? "  " + Tr("目标位置早于叠加流起点。") : ""));
        SuggestStream.IsVisible = _layers == null && (!_streamPinned || blocked) && suggestion != _alphaStream;
        SuggestStream.Content = "→ " + _streamNames[suggestion];
        ToolTip.SetTip(SuggestStream, LocalizedAlpha("切换写入流", "Write to", "書き込み先を変更") + " · " + StreamCaption(suggestion));
    }

    private void CheckStream(int stream, Beat at)
    {
        if (_layers?.Count == 0) throw new InvalidOperationException(LocalizedAlpha("请先选择流图层。","Select a stream layer first.","先にレイヤーを選択してください。"));
        if (!InLayer(stream)) RequireAllLayers();
        if (CanWrite(stream, at)) return;
        if (stream < 0 || stream >= _streamStarts.Length)
            throw new ArgumentException(LocalizedAlpha("目标流已移除，请重新选择音符流。", "Target stream removed. Choose another stream.", "対象のストリームが削除されました。選び直してください。"));
        if (stream == _alphaStream && _streamPicker?.IsOpen != true) OpenWriteStreams(at);
        throw new ArgumentException($"{Clock(At(at))}  ·  {Tr("目标位置早于叠加流起点。")}  {StreamCaption(stream)}");
    }

    private void SetWriteStream(int stream)
    {
        if (!Doc.MajdataAlpha || stream < 0 || stream >= _streamStarts.Length) return;
        if (!InLayer(stream)) SetLayerScope([stream]);
        _autoLayer = false;
        _writePicker = null;
        _alphaStream = stream;
        if (SimaiSearch.IsVisible && _matchStream.IsChecked == true) { _searchLayer = stream; QueueSearch(); }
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
        var owner = TopLevel.GetTopLevel(anchor);
        bool overlay = owner is { Bounds: { Width: >= 360, Height: >= 530 } };
        bool reusable = overlay && anchor == WriteStream;
        var state = new PickerState(at, current, _streamPinned, !LaneProtected(EventLane) && _alphaStart == null,
            InterfaceLanguage.Current, _settings.Appearance, owner);
        // Only the fixed toolbar has a stable target. Inspector callbacks
        // refer to a particular selection and must not outlive that selection.
        if (reusable && _writePicker is { } cached && cached.State == state)
        {
            _streamPicker = cached.Popup;
            cached.Scroll.Offset = default;
            cached.Popup.ShowAt(anchor);
            return;
        }
        var document = Doc;
        var chart = Chart;
        var box = new StackPanel { Width = 285, Spacing = 5 };
        var popup = _streamPicker = new Flyout { Content = box, Placement = PlacementMode.BottomEdgeAlignedRight };
        // A small floating inspector may need a native popup beyond the window.
        if (overlay) popup.Popup.ShouldUseOverlayLayer = true;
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
        main.IsVisible = InLayer(0);
        if (recommended > 0 && InLayer(recommended) && InLayer(0))
            box.Children.Add(Pair(main,Btn(LocalizedAlpha("最近", "Nearest", "直近") + $"  @{recommended:00}", () => Pick(recommended))));
        else box.Children.Add(main);
        // Only the visible entries need controls, time labels and local beats.
        var layers = _layerStarts;
        var starts = _streamStarts;
        string Caption(int id) => OverlayCaption(id, starts[id]);
        bool Available(int id) => chart == Chart && document == Doc && CanWrite(id, at);
        var results = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<int>((id, _) =>
            {
                var b = Btn(Caption(id), () => Pick(id), current == id);
                b.Tag = id;
                bool available = Available(id);
                b.IsEnabled = writing || available;
                if (!available) ToolTip.SetTip(b, Tr("目标位置早于叠加流起点。"));
                else if (!writing) ToolTip.SetTip(b, Clock(At(at)) + "  ·  " + ChartEdit.LocalBeat(chart, id, at));
                return b;
            })
        };
        var scroll = new ScrollViewer { Content = results, MaxHeight = 220, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        box.Children.Add(scroll);
        var order = _recentStreams.Count == 0 ? layers : _recentStreams.Where(InLayer).Concat(layers).Distinct().ToArray();
        var matches = order;
        string? previous = null;
        string?[]? captions = null;
        void Filter()
        {
            var input = search.Text?.Trim().TrimStart('@') ?? "";
            if (input == previous || chart != Chart || document != Doc) return;
            previous = input;
            matches = order;
            if (input.Length > 0)
            {
                captions ??= new string?[starts.Length];
                var found = new List<int>();
                bool exact = int.TryParse(input, out int n) && n > 0 && n < starts.Length && InLayer(n);
                if (exact) found.Add(n);
                foreach (var id in order)
                {
                    if (exact && n == id) continue;
                    if ((captions[id] ??= Caption(id)).Contains(input, StringComparison.OrdinalIgnoreCase)) found.Add(id);
                }
                matches = found.ToArray();
            }
            scroll.Offset = default;
            results.ItemsSource = matches;
        }
        search.TextChanged += (_,_) => Filter();
        search.KeyDown += (_,e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Filter();
            if (previous == "0" && InLayer(0)) Pick(0);
            else if (matches.FirstOrDefault(id => writing || Available(id)) is > 0 and var id) Guard(() => Pick(id));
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
            create.IsEnabled = state.CanCreate;
            box.Children.Add(create);
        }
        popup.Opened += (_,_) => search.Focus();
        if (reusable)
        {
            _writePicker = (state, popup, scroll);
            // Even a cleared search can still have an undo history.
            search.TextChanging += (_,_) => { if (_writePicker?.Popup == popup) _writePicker = null; };
        }
        popup.Closed += (_,_) => { if (_streamPicker == popup) _streamPicker = null; };
        popup.ShowAt(anchor);
    }
}
