// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    // The scope selects source streams, independently of the effect on the rendered frame.
    private SortedSet<int>? _layers;
    private bool _autoLayer;
    private int[] _layerStarts = [];
    private SimaiNote[]? _layerPlayback;
    private IReadOnlySectionProvider? _fullText;
    private Flyout? _layerMenu;
    private string AllLayers => LocalizedAlpha("全部流","All layers","全レイヤー");
    private string LayerLabel => LocalizedAlpha("流图层","Stream layers","ストリームレイヤー");
    private bool InLayer(int id) => _layers == null || _layers.Contains(id);
    // The overlay wrapper belongs to the main stream but encloses another stream's text.
    // Protect it and chart directives even when the main stream is selected.
    private static bool StreamCue(AlphaEvent e) => !e.Name.StartsWith('@');
    private bool InLayerCue(AlphaEvent e) => _layers == null || InLayer(e.Stream) && StreamCue(e);
    private void RequireAllLayers()
    {
        if (_layers != null) throw new InvalidOperationException(LocalizedAlpha(
            "请切换至全部流，再修改共享内容。","Switch to all layers to edit shared items.","共有項目を編集するには全レイヤーに戻ってください。"));
    }

    private int FirstWritable(Beat at)
    {
        if (_layers == null || _layers.Count == 0 || _layers.Contains(0)) return 0;
        decimal time = Chart.Tempo.SecondsAt(at);
        foreach (int id in _layers)
            if (_streamStarts[id] <= time || CanWrite(id, at)) return id;
        return _layers.Min;
    }

    private void SetLayerScope(int[]? ids) => ApplyLayerScope(ids,false);

    private void SoloLayer(int id)
    {
        SetLayerScope([id]);
        Seek((double)_streamStarts[id]);
        if (_assigned.Count == 0 && Chart.Layer(id).Events.FirstOrDefault(e => e.Stream == id && StreamCue(e)) is { } first)
            RevealAlphaRow(RowOfCue(first));
    }

    private void ApplyLayerScope(int[]? ids,bool keepOpen,bool created = false)
    {
        if (!Chart.MajdataAlpha) return;
        FlushText();
        if (_transport.Running && _take.Count > 0) { Pause(); CompleteEdit(); }
        if (!created && _preparingCue != null) throw new InvalidOperationException(Tr("正在解析…"));
        if (ids is {Length: > 0} && (Drafts.ContainsKey(_id) || ids.Any(i => i < 0 || i >= _streamStarts.Length)))
            throw new InvalidOperationException(Tr("请先修正本难度的文本，或撤销草稿。"));
        using var update = new InspectorUpdate(this);
        CancelGesture();
        _streamPicker?.Hide();
        if (!keepOpen) _layerMenu?.Hide();
        TempoPopup.IsVisible = false;
        _layers = ids == null ? null : new(ids);
        if (_layers?.Count == _streamStarts.Length) _layers = null;
        _streamPinned = false;
        _autoLayer = true;
        _alphaStream = FirstWritable(CursorBeat);
        if (SimaiSearch.IsVisible) { _searchLayer = _alphaStream; QueueSearch(); }
        _editor.SelectMany(Selection.Where(n => InLayer(n.Stream)).Select(n => n.Id).ToArray());
        SyncSelection();
        ArrangeLanes();
        RefreshHeader();
        RefreshInspector();
        if (_layers is { Count: 1 } && _alphaStream != 0 && _showCode && Selection.Length == 0)
        {
            var span = Chart.Layer(_alphaStream).BodySpan;
            HighlightAlpha(new(span.Start, Math.Min(1,span.Length)));
        }
        Redraw();
    }

    private void UpdateLayers()
    {
        _fullText ??= Code.TextArea.ReadOnlySectionProvider;
        Code.TextArea.ReadOnlySectionProvider = _layers == null ? _fullText : new LayerText(Code.Document, Chart, _layers);
        _layerStarts = _layers == null ? _streamsByStart : _streamsByStart.Where(InLayer).ToArray();
        _layerPlayback = _layers == null ? null : _scene.PlaybackOrder.Where(n => InLayer(n.Stream)).ToArray();
        _layerFlags = _layerStarts.GroupBy(i=>_streamStarts[i]).Select(g=>new LayerFlag((double)g.Key,g.ToArray())).ToArray();
        _hits.Clear();
        _holdBodies.Clear();
        if (!Chart.MajdataAlpha) return;
        if (_layers != null && !InLayer(_alphaStream)) _alphaStream = FirstWritable(CursorBeat);
        if (_layers != null)
            foreach (var lane in _alphaEvents.Keys.ToArray())
                _alphaEvents[lane] = _alphaEvents[lane].Where(InLayerCue).ToArray();
        if (_alphaEvents.TryGetValue(EventLane,out var entries))
            _alphaEvents[EventLane] = entries.Where(e => e.Name != "@OVERLAY").ToArray();
    }

    // Anchors follow insertions during the debounce period. Deny a cross-boundary delete in full.
    private sealed class LayerText : IReadOnlySectionProvider
    {
        private readonly List<(TextAnchor Start, TextAnchor End)> _ranges = [];
        public LayerText(TextDocument doc, SimaiDifficulty chart, SortedSet<int> ids)
        {
            TextAnchor Anchor(int at, AnchorMovementType movement)
            {
                var a = doc.CreateAnchor(Math.Clamp(at-chart.BodySpan.Start,0,doc.TextLength));
                a.MovementType = movement;
                a.SurviveDeletion = true;
                return a;
            }
            void AddRange(int start, int end)
            {
                if (end >= start) _ranges.Add((Anchor(start,AnchorMovementType.BeforeInsertion),Anchor(end,AnchorMovementType.AfterInsertion)));
            }
            if (ids.Contains(0))
            {
                int start = chart.BodySpan.Start;
                foreach (var e in chart.Events.Where(e => e.Stream == 0 && !StreamCue(e)).OrderBy(e => e.Span.Start))
                {
                    AddRange(start,e.Span.Start);
                    start = e.Span.End;
                }
                AddRange(start,chart.BodySpan.End);
            }
            foreach (int id in ids)
            {
                if (id == 0) continue;
                var layer = chart.Layer(id);
                int start = layer.BodySpan.Start;
                foreach (var e in layer.Events.Where(e => !StreamCue(e)).OrderBy(e => e.Span.Start))
                {
                    AddRange(start,e.Span.Start);
                    start = e.Span.End;
                }
                AddRange(start,layer.BodySpan.End);
            }
        }
        public bool CanInsert(int offset) => _ranges.Any(r => offset >= r.Start.Offset && offset <= r.End.Offset);
        public IEnumerable<ISegment> GetDeletableSegments(ISegment s)
        {
            if (_ranges.Any(r => s.Offset >= r.Start.Offset && s.EndOffset <= r.End.Offset)) yield return s;
        }
    }

    private void LayerControls()
    {
        LayerFilter.Content = (_layers == null ? LocalizedAlpha("流图层","Layers","レイヤー") : _layers.Count == 1 ? _streamNames[_layers.Min] :
            LocalizedAlpha($"{_layers.Count} 条流",$"{_layers.Count} layers",$"{_layers.Count} 層")) + " ▾";
        ToolTip.SetTip(LayerFilter,LayerLabel + " · " + (_layers == null ? AllLayers : string.Join(" / ",_layers.Take(10).Select(i=>_streamNames[i]))));
        WriteStream.IsEnabled = _layers?.Count != 0;
        LayerFilter.Foreground = _layers == null ? Palette.Text : Palette.Accent;
        LayerClear.IsVisible = _layers != null;
        LayerFilter.Width = _layers == null ? 74 : 56;
        ToolTip.SetTip(LayerClear,AllLayers);
    }

    private void OpenLayerMenu(int[]? group = null)
    {
        FlushText();
        if (!Chart.MajdataAlpha) return;
        _layerMenu?.Hide();
        var chart = Chart;
        var selected = _layers == null ? Enumerable.Range(0,_streamStarts.Length).ToHashSet() : _layers.ToHashSet();
        var panel = new StackPanel { Width = 335, Spacing = 6 };
        var popup = _layerMenu = new Flyout { Content = panel, Placement = PlacementMode.TopEdgeAlignedLeft };
        void Choose(int id)
        {
            popup.Hide();
            if (!ReferenceEquals(chart,Chart)) return;
            SoloLayer(id);
        }
        var all = new CheckBox { Content = LocalizedAlpha("全选","Select all","すべて選択"),Tag="Layer.All" };
        var create = Btn(LocalizedAlpha("＋ 新建流","＋ New layer","＋ 新規レイヤー"),() =>
        {
            popup.Hide();
            if (ReferenceEquals(chart,Chart)) InsertAlphaCommand("@*{8},*@",CursorBeat,0);
        });
        create.IsEnabled = !LaneProtected(EventLane);
        panel.Children.Add(Pair(all,create));
        var search = new TextBox { PlaceholderText = LocalizedAlpha("流号、时间、音符、效果","Layer, time, note, effect","番号・時刻・ノーツ・効果") };
        panel.Children.Add(search);
        void SyncChecks()
        {
            all.IsChecked = selected.Count == 0 ? false : selected.Count == _streamStarts.Length ? true : null;
            foreach (var b in panel.GetVisualDescendants().OfType<CheckBox>())
                if (b.Tag is int id) b.IsChecked = selected.Contains(id);
        }
        void ChangeChecks(Action change)
        {
            if (!ReferenceEquals(chart,Chart)) { popup.Hide(); return; }
            Guard(() =>
            {
                change();
                ApplyLayerScope(selected.Count == _streamStarts.Length ? null : selected.ToArray(),true);
            });
            selected = _layers == null ? Enumerable.Range(0,_streamStarts.Length).ToHashSet() : _layers.ToHashSet();
            SyncChecks();
        }
        all.Click += (_,_) => ChangeChecks(() =>
        {
            if (selected.Count == _streamStarts.Length) selected.Clear();
            else selected.UnionWith(Enumerable.Range(0,_streamStarts.Length));
        });
        var notes = chart.Notes.ToLookup(n => n.Stream);
        var events = chart.Events.Where(StreamCue).ToLookup(e => e.Stream);
        var order = group ?? [0,.._streamsByStart];
        var captions = new Dictionary<int,(string Caption,string Search)>();
        (string Caption,string Search) Summary(int id)
        {
            if (captions.TryGetValue(id,out var text)) return text;
            int visual = notes[id].Count(PerformanceNote);
            var kinds = notes[id].Select(n => n.Kind.ToString()).Distinct().Concat(events[id].Select(e=>e.Name).Distinct().Select(CueName));
            string info = string.Join(" · ",kinds);
            string count = LocalizedAlpha($"{notes[id].Count()-visual} 可打 · {visual} 演出",$"{notes[id].Count()-visual} playable · {visual} visual",$"{notes[id].Count()-visual} 通常 · {visual} 演出");
            return captions[id] = (count + (info.Length == 0 ? "" : "    " + info),
                StreamCaption(id) + " " + info + " " + string.Join(" ",events[id].Select(e=>e.Name).Distinct()) + " " + string.Join(" ",notes[id].Select(Notation.Zone).Distinct()));
        }
        var list = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(()=>new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<int>((id,_) =>
            {
                var check = new CheckBox { IsChecked = selected.Contains(id),MinWidth = 25,Tag=id };
                check.AttachedToVisualTree += (_,_) => check.IsChecked = selected.Contains(id);
                check.Click += (_,_) => ChangeChecks(() => { if (check.IsChecked == true) selected.Add(id); else selected.Remove(id); });
                var detail = Summary(id).Caption;
                var title = Label(StreamCaption(id),13,Palette.Text);
                var sub = Label(detail,11);
                sub.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
                sub.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
                sub.MaxWidth = 260;
                var b = Btn("",() => Choose(id));
                b.Tag = "Layer." + id;
                b.Content = new StackPanel { Children = { title,sub } };
                b.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left;
                b.Height = 46;
                ToolTip.SetTip(b,detail);
                return Pair(check,b,"29,*");
            })
        };
        var scroll = new ScrollViewer {Content = list, MaxHeight = 270, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled};
        void Filter()
        {
            var term = search.Text?.Trim() ?? "";
            if (!ReferenceEquals(chart,Chart)) return;
            list.ItemsSource = term.Length == 0 ? order : order.Where(i=> Summary(i).Search.Contains(term,StringComparison.OrdinalIgnoreCase)).ToArray();
            scroll.Offset = default;
        }
        Filter();
        search.TextChanged += (_,_) => Filter();
        search.KeyDown += (_,e) => { if (e.Key == Key.Enter && list.ItemsSource?.Cast<int>().FirstOrDefault(-1) is >= 0 and int id) Guard(()=>Choose(id)); };
        panel.Children.Add(scroll);
        SyncChecks();
        popup.Closed += (_,_) => { if (_layerMenu == popup) _layerMenu = null; };
        popup.ShowAt(LayerFilter);
    }
}
