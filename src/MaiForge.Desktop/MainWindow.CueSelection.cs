// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private readonly HashSet<AlphaEvent> _cueSet = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<AlphaMediaClip> _clipSet = new(ReferenceEqualityComparer.Instance);
    private int CueCount => _cueSet.Count + _clipSet.Count;
    private string CueCountLabel => LocalizedAlpha($"已选 {CueCount} 项", $"{CueCount} selected", $"{CueCount} 件選択中");
    private bool LaneProtected(int lane) => _locked.Contains(lane) || _hidden.Contains(lane);
    private sealed record CueClipboard((double Time, int Stream, string Command)[] Events, AlphaMediaClip[] Clips, (int Head,int Tail)[] Pairs);
    private CueClipboard? _cueClipboard;

    private void SelectCues(IEnumerable<AlphaEvent> events, IEnumerable<AlphaMediaClip> clips)
    {
        var entries = events.Where(InLayerCue).Select(CueOwner).Distinct().OrderBy(e => e.Span.Start).ToArray();
        var tracks = clips.Distinct().OrderBy(c => c.Index).ToArray();
        if (entries.Length + tracks.Length == 1)
        {
            if (entries.Length == 1) SelectEvent(entries[0]);
            else SelectClip(tracks[0]);
            return;
        }
        _editor.SelectMany([]);
        SyncSelection();
        _alphaStart = _alphaTool = null;
        _alphaNodes.Clear();
        _cueSet.UnionWith(entries);
        _clipSet.UnionWith(tracks);
        _alphaSelection = entries.FirstOrDefault();
        _clipSelection = tracks.FirstOrDefault();
        SelectTab(0);
        RefreshHeader();
        Redraw();
    }

    private void ClearProtectedCues()
    {
        if (CueCount == 0) return;
        SelectCues(_cueSet.Where(e => !LaneProtected(AlphaLane(e.Name))), _clipSet.Where(c => !LaneProtected(ClipLane(c))));
    }

    private void SelectCueBox(Rect area, bool extend)
    {
        var rows = Enumerable.Range(1,Rows).Where(row => Y(row) >= area.Top - RowHeight/2 && Y(row) <= area.Bottom + RowHeight/2 &&
            _rows[row-1] >= EventLane && !LaneProtected(_rows[row-1])).ToHashSet();
        var cues = _cueAreas.Where(a=>rows.Contains(a.Row) && !a.Item.Name.StartsWith('@') &&
            a.Left <= area.Right && a.Right >= area.Left).Select(a=>a.Item);
        var clips = (_editor.Sheet?.Clips ?? []).Where(c => _layers == null && rows.Contains(_rows.IndexOf(ClipLane(c))+1) &&
            X(c.End) >= area.Left && X(c.TimelineStart) <= area.Right);
        SelectCues(extend ? _cueSet.Concat(cues) : cues, extend ? _clipSet.Concat(clips) : clips);
        Info(CueCountLabel);
    }

    private string CueCaption(AlphaEvent e) => (e.Name == "@OVERLAY" ? StreamCaption(OverlayIndex(e)) :
        _streamNames[e.Stream] + "   " + (e.Name == "NOISE" ? e.Value : CueName(e.Name) + "  " + e.Value))
        + "   ·   " + Clock((double)e.Seconds);

    private void CueSelectionPanel()
    {
        TitleRow(CueCountLabel);
        Add(Pair(Btn(Tr("复制"), () => Copy(false)), Btn(Tr("删除选区"), DeleteNotes)));
        foreach (var e in _cueSet.Take(16)) Add(Btn(CueCaption(e), () => SelectEvent(e)));
        foreach (var c in _clipSet.Take(16)) Add(Btn(Path.GetFileName(c.SourcePath) + "   ·   " + Clock(c.TimelineStart), () => SelectClip(c)));
    }

    private void PickCue(AlphaEvent? item, AlphaMediaClip? clip, bool extend)
    {
        if (item?.Name.StartsWith('@') == true) { RevealAlpha(item.Span); return; }
        if (!extend)
        {
            if (item != null) SelectEvent(item);
            else SelectClip(clip);
            return;
        }
        if (item != null && !_cueSet.Remove(item)) _cueSet.Add(item);
        if (clip != null && !_clipSet.Remove(clip)) _clipSet.Add(clip);
        SelectCues(_cueSet,_clipSet);
    }

    private void CueMenu(int lane, Beat at, AlphaEvent[] entries, AlphaMediaClip[] clips, bool right, bool extend, int? stream)
    {
        var doc = Doc;
        var revision = _editor.Revision;
        var id = _id;
        var menu = new ContextMenu();
        bool locked = LaneProtected(lane);
        void Option(string name, Action action, bool enabled = true)
        {
            var choice = new MenuItem { Header = name, IsEnabled = enabled };
            choice.Click += (_,_) => Guard(() =>
            {
                if (doc != Doc || _id != id || revision != _editor.Revision || LaneProtected(lane)) return;
                action();
            });
            menu.Items.Add(choice);
        }
        if (right)
        {
            Option(LocalizedAlpha("在此添加", "Add here", "ここに追加") + "   ·   " + Clock(At(at)), () =>
            {
                if (lane >= FirstClipLane) Run(() => AddClip(lane, At(at)));
                else OpenAlphaTools(lane, at, Timeline,stream);
            }, !locked);
            if (entries.Length + clips.Length != 0)
            {
                menu.Items.Add(new Separator());
                if (!locked && (entries.Any(_cueSet.Contains) || clips.Any(_clipSet.Contains)))
                {
                    Option(Tr("复制") + "   ·   " + CueCountLabel, () => Copy(false));
                    Option(Tr("删除选区") + "   ·   " + CueCountLabel, DeleteNotes);
                }
            }
        }
        if (!locked && (!right || entries.Length + clips.Length > 1 || entries.Any(e => e.Name.StartsWith('@'))))
        {
            foreach (var e in entries)
            {
                string caption = CueCaption(e);
                Option((_cueSet.Contains(e) ? "✓  " : "") + (caption.Length > 66 ? caption[..65] + "…" : caption) + "  #" + e.Span.Start,
                    () => PickCue(e, null, extend));
                if (e.Name == "@OVERLAY")
                    Option(LocalizedAlpha("写入此流", "Write here", "このストリームに書く") + "  " + StreamCaption(OverlayIndex(e)), () => SetWriteStream(OverlayIndex(e)));
            }
            foreach (var c in clips)
                Option((_clipSet.Contains(c) ? "✓  " : "") + Path.GetFileName(c.SourcePath) + "   ·   " + Clock(c.TimelineStart) + "  #" + (c.Index + 1),
                    () => PickCue(null, c, extend));
        }
        if (locked) menu.Items.Add(new MenuItem { Header = Tr("目标轨道已锁定。"), IsEnabled = false });
        menu.Open(Timeline);
    }

    private bool PressAlphaLane(Point p, PointerPressedEventArgs e, bool right)
    {
        int row = Row(p.Y);
        if (p.Y < Top || row < 1 || row > Rows || _rows[row - 1] is not (>= EventLane and <= LastClipLane)) return false;
        int lane = _rows[row - 1];
        if (p.X < Gutter)
        {
            if (p.X > 73) return false;
            if (!right && p.X < 21 && Expandable(lane) && _cueRows.TryGetValue(row,out var head) && head.Stream == null)
                ToggleTrack(lane);
            else if (!LaneProtected(lane) && !right)
                SelectCues((_cueRows.GetValueOrDefault(row)?.Items ?? []).Where(c=>!c.Name.StartsWith('@')),
                    (_editor.Sheet?.Clips ?? []).Where(c => ClipLane(c) == lane));
            return true;
        }
        BeforeEdit();
        Info(LocalizedAlpha("左键定位或框选  ·  右键添加  ·  Ctrl 增减选区",
            "Click to seek · Drag to select · Right-click to add", "クリックで移動 · ドラッグで選択 · 右クリックで追加"));
        var at = SnapAt(Time(p.X));
        bool extend = e.KeyModifiers.HasFlag(Primary);
        var entries = Array.Empty<AlphaEvent>();
        var clips = Array.Empty<AlphaMediaClip>();
        if (!LaneProtected(lane))
        {
            if (lane == NoiseLane && !right && BeginNoiseTail(p,e)) return true;
            if (lane >= FirstClipLane)
                clips = _editor.Sheet?.Clips.Where(c => ClipLane(c) == lane && p.X >= X(c.TimelineStart) - 1 &&
                    p.X <= Math.Max(X(c.TimelineStart) + 4, X(c.End))).ToArray() ?? [];
            else entries = CueHits(row,p.X);
        }
        if (!right && entries.Length > 1 && Expandable(lane) && !_openTracks.Contains(lane))
        {
            ToggleTrack(lane);
            return true;
        }
        var item = entries.FirstOrDefault();
        var clip = clips.FirstOrDefault();
        int count = entries.Length + clips.Length;
        bool selected = entries.Any(_cueSet.Contains) || clips.Any(_clipSet.Contains);
        if (right || count > 1 || item?.Name.StartsWith('@') == true)
        {
            if (right && count == 1 && !selected && item?.Name.StartsWith('@') != true) PickCue(item, clip, false);
            if (right && count > 1 && !selected && (clips.Length > 0 || entries.Any(c => !c.Name.StartsWith('@'))))
                SelectCues(entries.Where(c => !c.Name.StartsWith('@')),clips);
            CueMenu(lane, at, entries, clips, right, extend,_cueRows.GetValueOrDefault(row)?.Stream);
            return true;
        }
        if (count != 0)
        {
            if (!selected || extend) PickCue(item,clip,extend);
            if (extend) return true;
            if (_tool == Tool.Erase) { DeleteNotes(); return true; }
        }
        var mode = count == 0 ? Drag.Box : clip != null ? Drag.Clip : Drag.AlphaEvent;
        double anchor = clip?.TimelineStart ?? (double)(item?.Seconds ?? 0);
        int edge = 0;
        if (item != null && CueCount == 1 && IntervalOf(item) is { Tail: not null } span)
        {
            if (e.ClickCount == 2) { RevealAlpha(Math.Abs(X(span.End)-p.X) < 7 ? span.Tail.Span : item.Span); return true; }
            if (X(span.End) - X(anchor) >= 16)
            {
                if (Math.Abs(X(span.End)-p.X) <= 6) { edge = 1; anchor = span.End; }
                else if (Math.Abs(X(anchor)-p.X) <= 5) edge = -1;
            }
        }
        _gesture = new(mode, false, p, e.KeyModifiers, 0, null, _origin, _editor.Revision, e.Pointer, false)
            { PixelsPerSecond = _pps, CueBox = true, CueAnchor = anchor, CueEdge = edge };
        e.Pointer.Capture(Timeline);
        return true;
    }

    private double CueShift(Gesture g)
    {
        double raw = g.CueAnchor + (g.To.X - g.From.X) / g.PixelsPerSecond;
        return (g.Mods.HasFlag(KeyModifiers.Alt) && _cueSet.Count == 0 ? raw : At(SnapAt(raw))) - g.CueAnchor;
    }

    private AlphaEvent[] GroupCommands() => _cueSet.SelectMany(e => IntervalOf(e).Tail is { } tail
        ? new[] { e, tail } : [e]).Distinct().OrderBy(e=>e.Span.Start).ToArray();

    private void CopyCueGroup()
    {
        BeforeEdit();
        var entries = GroupCommands();
        _cueClipboard = new(entries.Select(e =>
            ((double)e.Seconds, e.Stream, Doc.Text[e.Span.Start..e.Span.End])).ToArray(), _clipSet.OrderBy(c => c.Index).ToArray(), CuePairs(entries));
        Info(Tr("复制") + "   ·   " + CueCountLabel);
    }
    private void PasteCueGroup()
    {
        BeforeEdit();
        if (_cueClipboard is not { } copy) return;
        double start = copy.Events.Select(e => e.Time).Concat(copy.Clips.Select(c => c.TimelineStart)).Min();
        bool oneStream = copy.Events.Select(e => e.Stream).Distinct().Count() == 1;
        double shift = At(CursorBeat) - start;
        var events = copy.Events.Select(e => new Placement(BeatForCue(e.Time + shift), e.Command, Stream:oneStream ? WriteLayer : e.Stream)).ToArray();
        var clips = copy.Clips.Select(c => c with { TimelineStart = c.TimelineStart + shift }).ToArray();
        ApplyCueGroup([], [], events, clips, Tr("粘贴选区"),copy.Pairs);
    }

    private Beat BeatForCue(double seconds)
    {
        decimal beat = Chart.Tempo.BeatAtSeconds((decimal)seconds);
        if (beat < -.00000051m) throw new ArgumentException(Tr("音符不能移到第 0 拍前。"));
        return Notation.Beats(Math.Max(0,beat));
    }

    private void ChangeCueGroup(double? shift)
    {
        BeforeEdit();
        if (shift == 0) return;
        var entries = GroupCommands();
        var clips = _clipSet.OrderBy(c => c.Index).ToArray();
        var events = shift is double delta ? entries.Select(e => new Placement(BeatForCue((double)e.Seconds + delta),
            Doc.Text[e.Span.Start..e.Span.End], Stream:e.Stream)).ToArray() : [];
        var moved = shift is double seconds ? clips.Select(c => c with { TimelineStart = c.TimelineStart + seconds }).ToArray() : [];
        ApplyCueGroup(entries,clips,events,moved,shift == null ? Tr("删除选区") : Tr("移动选区"));
    }

    private (int Head,int Tail)[] CuePairs(AlphaEvent[] entries)
    {
        var positions = entries.Select((e,i)=>(e,i)).ToDictionary(p=>p.e,p=>p.i);
        return entries.Select((e,i)=>(Head:i,Tail:IntervalOf(e).Tail))
            .Where(p=>p.Tail != null && positions.ContainsKey(p.Tail))
            .Select(p=>(p.Head,positions[p.Tail!])).ToArray();
    }

    private void ApplyCueGroup(AlphaEvent[] remove, AlphaMediaClip[] clips, Placement[] additions, AlphaMediaClip[] replacements,
        string description, (int Head,int Tail)[]? copiedPairs = null)
    {
        int[] lanes = remove.Select(e => AlphaLane(e.Name)).Concat(additions.Select(p => AlphaLaneNameOf(p.Token)))
            .Concat(clips.Concat(replacements).Select(ClipLane)).Distinct().ToArray();
        if (lanes.Length == 0) return;
        if (_layers != null && (clips.Length + replacements.Length != 0 || remove.Any(e => !InLayerCue(e)) ||
            additions.Any(p => p.Token.StartsWith('<') && !LocalCue(p.Token[1..p.Token.IndexOf('*')])))) RequireAllLayers();
        if (lanes.Any(LaneProtected)) throw new InvalidOperationException(Tr("目标轨道已锁定。"));
        foreach (var p in additions) CheckStream(p.Stream,p.Beat);
        var sheet = _editor.Sheet;
        if (clips.Length + replacements.Length > 0)
        {
            if (sheet == null || clips.Any(c => !sheet.Clips.Any(x => ReferenceEquals(x,c))))
                throw new InvalidOperationException(Tr("选区已变化，请重新选择。"));
            for (int i = clips.Length - 1; i >= 0; i--)
                sheet = sheet.Edit(sheet.Clips.Single(c => c.Index == clips[i].Index),replacements.Length == 0 ? null : replacements[i]);
            if (clips.Length == 0)
                foreach (var next in replacements) sheet = sheet.Edit(null,next);
        }
        if (remove.Length + additions.Length == 0)
        {
            if (_editor.ApplyCues(Doc,sheet,description))
            {
                _draftRedo = null;
                PrepareAlphaMedia();
                ArrangeLanes();
                if (replacements.Length == 0) SelectClip(null);
                else SelectCues([],clips.Length == 0 ? sheet!.Clips.TakeLast(replacements.Length) :
                    sheet!.Clips.Where(c => clips.Any(old => old.Index == c.Index)));
            }
            return;
        }
        var pairs = copiedPairs ?? (additions.Length == 0 ? [] : CuePairs(remove));
        EditCue((doc,chart) =>
        {
            var clean = ChartEdit.RewriteCues(doc,chart,remove).Document;
            var result = ChartEdit.PlaceCues(clean,clean.Difficulties.Single(d => d.Id == chart.Id),additions);
            if (pairs.Length > 0) VerifyIntervals(result.Document.Difficulties.Single(d=>d.Id==chart.Id),additions,pairs);
            return result;
        }, description,lanes[0],additions.Length > 0 ? At(additions[0].Beat) : (double)remove[0].Seconds,sheet,lanes);
    }
}
