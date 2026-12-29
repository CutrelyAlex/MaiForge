// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed record NoiseDraft(Beat Start, int Stream, string[] Zones, double FieldX, Beat End, long Revision);
    private NoiseDraft? _noise;
    private AlphaEvent[] _noisePeers = [];
    private bool _addingNoise;
    private static string NoiseZone(AlphaEvent e)
    {
        var name = e.Value.Split('[')[0][1..].ToUpperInvariant();
        return name.StartsWith('C') ? "C" : name;
    }
    private static decimal NoiseSeconds(AlphaEvent e)
    {
        int index = e.Value.IndexOf('[');
        return index < 0 ? 0 : AlphaNotes.Length(e.Value[index..],e.Bpm).Seconds;
    }
    private AlphaEvent[] NoiseAt(decimal seconds)
    {
        if (!_alphaEvents.TryGetValue(NoiseLane,out var items)) return [];
        int i = EventIndex(items, (double)(seconds - .00000051m));
        int start = i;
        while (i < items.Length && items[i].Seconds <= seconds + .00000051m) i++;
        return items[start..i];
    }
    private void BeginNoise(Point p, PointerPressedEventArgs e)
    {
        if (LaneProtected(NoiseLane)) throw new InvalidOperationException(Tr("目标轨道已锁定。"));
        CheckStream(WriteLayer, CursorBeat);
        var g = _gesture = new(Drag.Noise, true, p, e.KeyModifiers, 0, null, _origin, _editor.Revision, e.Pointer, false)
            { PixelsPerSecond = _pps, NoiseStart = CursorBeat, NoiseStream = WriteLayer };
        TrackGesture(g,p,g.Paint);
        e.Pointer.Capture(Field);
        Redraw();
    }
    private void EndNoiseStroke(Gesture g)
    {
        var zones = TouchTargets(g);
        var existing = NoiseAt(Chart.Tempo.SecondsAt(g.NoiseStart)).Where(e => e.Stream == g.NoiseStream).ToArray();
        var newZones = zones.Except(existing.Select(NoiseZone)).ToArray();
        if (newZones.Length == 0)
        {
            SelectCues(existing.Where(e => zones.Contains(NoiseZone(e))),[]);
            return;
        }
        var end = g.NoiseStart + (_length > 0 ? Notation.Beats(_length) : Step);
        PreviewNoise(new(g.NoiseStart, g.NoiseStream, newZones,g.To.X,end,g.Revision));
    }
    private NoiseDraft NoiseAtPointer(NoiseDraft draft, bool field, Point p)
    {
        if (field && Math.Abs(p.X - draft.FieldX) < 4) return draft;
        double time = field ? At(draft.Start) + (p.X - draft.FieldX) / _pps : Time(p.X);
        return draft with { End = SnapAt(time) };
    }
    private decimal NoiseLength(NoiseDraft draft)
    {
        var start = Chart.Tempo.SecondsAt(draft.Start);
        var map = Chart.Layer(draft.Stream).Tempo;
        var bpm = map.BpmAt(ChartEdit.LocalBeat(Chart,draft.Stream,draft.Start));
        return Math.Round((Chart.Tempo.SecondsAt(draft.End) - start) * bpm / 60, 6);
    }
    private void PreviewNoise(NoiseDraft draft)
    {
        _noise = draft;
        decimal length = NoiseLength(draft);
        Info(length >= 0 ? $"{AlphaLaneName(NoiseLane)} ×{draft.Zones.Length}   ·   {Num(length)} {BeatUnit}   ·   " +
            LocalizedAlpha("单击定尾 · 右键或 Esc 取消", "Click to finish · Right-click or Esc to cancel", "クリックで確定 · 右クリックまたは Esc で取消")
            : Tr("请将尾端移至起点之后   ·   右键或 Esc 取消"),length < 0);
        Redraw();
    }
    private void CommitNoise(NoiseDraft draft)
    {
        if (_editor.Revision != draft.Revision) { CancelGesture(); throw new ArgumentException(Tr("选区已变化，请重新选择。")); }
        decimal length = NoiseLength(draft);
        if (length < 0) { PreviewNoise(draft); return; }
        string time = length == 0 ? "" : Notation.Length(Notation.Beats(length));
        InsertAlphaCommand(string.Join("/",draft.Zones.Select(z => "X" + z + time)),draft.Start,draft.Stream);
        _noise = null;
        Redraw();
    }
    private bool BeginNoiseTail(Point p, PointerPressedEventArgs e)
    {
        if (!NoiseSelection || _alphaSelection == null) return false;
        var hit = _cueSet.OrderBy(n => Math.Abs(X((double)(n.Seconds + NoiseSeconds(n))) - p.X)).First();
        if (Math.Abs(X((double)(hit.Seconds + NoiseSeconds(hit))) - p.X) > 5 || p.X - X((double)hit.Seconds) < 5) return false;
        _gesture = new(Drag.NoiseTail,false,p,e.KeyModifiers,0,null,_origin,_editor.Revision,e.Pointer,false)
            { PixelsPerSecond = _pps };
        e.Pointer.Capture(Timeline);
        return true;
    }

    private void DrawNoiseTails(Ink ink)
    {
        if (!NoiseSelection || LaneProtected(NoiseLane)) return;
        float y = Y(_rows.IndexOf(NoiseLane) + 1) + Math.Min(9, RowHeight / 2 - 2);
        foreach (var e in _cueSet)
        {
            float end = _gesture is { Mode:Drag.NoiseTail } g ? X(At(SnapAt(g.ToTime(g.To.X)))) :
                X((double)(e.Seconds + NoiseSeconds(e)));
            float start = X((double)e.Seconds);
            ink.Line(new(start,y),new(end,y),0xFFE3A9,2);
            ink.Box(end-2,y-10,4,12,0xFFE3A9,2);
        }
    }

    private void ResizeNoise(Beat end)
    {
        if (!NoiseSelection || _alphaSelection is not { } first || LaneProtected(NoiseLane)) return;
        decimal seconds = Chart.Tempo.SecondsAt(end) - first.Seconds;
        if (seconds < 0) throw new ArgumentException(Tr("请将尾端移至起点之后   ·   右键或 Esc 取消"));
        var items = _cueSet.ToArray();
        EditCue((doc,chart) => ChartEdit.RewriteCues(doc,chart,items,e => "X" + NoiseZone(e) +
            (seconds == 0 ? "" : Notation.Length(Notation.Beats(seconds * e.Bpm / 60)))),
            Tr("调整终点"),NoiseLane,(double)first.Seconds);
    }

    private bool NoiseSelection => _alphaSelection is { Name:"NOISE" } first && _clipSet.Count == 0 &&
        _cueSet.All(e => e.Name == "NOISE" && e.Seconds == first.Seconds);
    private bool NoiseOverlay => !_preview && !ExportPane.IsVisible &&
        (_noise != null || _gesture?.Mode == Drag.Noise || _noisePeers.Length > 0 && _tab == 0 && NoiseSelection);

    private void DrawNoiseSelection(Ink ink)
    {
        void Mark(string zone, bool selected)
        {
            var center = FieldGeometry.AlphaPosition(zone);
            ink.Ring(center, 43,selected ? 0xFFB4A1u : 0x88C2CEDBu,selected ? 7 : 3);
            ink.Label(zone,center,23,selected ? 0xFFFFFFu : 0xB8C3CEu);
        }
        if (_gesture is { Mode:Drag.Noise } g)
            foreach (string zone in TouchTargets(g)) Mark(zone,true);
        else if (_noise != null)
            foreach (string zone in _noise.Zones) Mark(zone,true);
        else
            foreach (var zone in _noisePeers.GroupBy(NoiseZone)) Mark(zone.Key,zone.Any(_cueSet.Contains));
    }

    private bool PickNoise(Point p, bool extend)
    {
        if (!NoiseOverlay || _tool != Tool.Select || _alphaTool != null || _alphaSelection == null ||
            _noisePeers.Length == 0 || LaneProtected(NoiseLane) || Local(p).Length > 576) return false;
        var zone = ZoneAt(Local(p));
        var hits = _noisePeers.Where(e => NoiseZone(e) == zone).OrderByDescending(e => e.Stream == _alphaSelection.Stream).ToArray();
        if (hits.Length > 0)
        {
            var i = Array.FindIndex(hits, e => ReferenceEquals(e,_alphaSelection));
            PickCue(hits[(i + 1) % hits.Length],null,extend);
            return true;
        }
        if (!_addingNoise) return false;
        AddNoiseZone(_alphaSelection,zone);
        return true;
    }

    private void AddNoiseZone(AlphaEvent first,string zone)
    {
        int suffix = first.Value.IndexOf('[');
        InsertAlphaCommand("X" + zone + (suffix >= 0 ? first.Value[suffix..] : ""),BeatForCue((double)first.Seconds),first.Stream);
    }

    private UniformGrid? _noisePositions;

    private UniformGrid BuildNoisePositions()
    {
        var grid = new UniformGrid { Columns = 8 };
        foreach (var zone in Zones)
            grid.Children.Add(SmallButton(zone, () =>
            {
                if (NoiseSelection && _addingNoise) AddNoiseZone(_alphaSelection!, zone);
            }));
        return grid;
    }

    private void NoisePanel(AlphaEvent first)
    {
        var all = _noisePeers = NoiseAt(first.Seconds);
        var pick = _cueSet.OrderBy(e => e.Span.Start).ToArray();
        TitleRow(AlphaLaneName(NoiseLane) + "   ·   " + pick.Length + " / " + all.Length + "     " + Clock((double)first.Seconds));
        Beat start = BeatForCue((double)first.Seconds);
        Add(RowOf(Tr("拍位"), CommitBox(Num(start.ToDecimal()), text =>
        {
            var beat = Notation.Beats(Number(text));
            if (beat != start) ChangeCueGroup(At(beat) - (double)first.Seconds);
        })));
        if (pick.Length == 1)
            StreamChoice(first.Stream, stream => UpdateAlphaEvent(first,first.Value,stream:stream),start);
        void Retime(decimal seconds,bool asSeconds)
        {
            BeforeEdit();
            if (LaneProtected(NoiseLane)) throw new InvalidOperationException(Tr("目标轨道已锁定。"));
            string suffix = seconds == 0 ? "" : asSeconds ? "[#" + Num(seconds) + "]" : Notation.Length(Notation.Beats(seconds * first.Bpm / 60));
            EditCue((doc,chart) => ChartEdit.RewriteCues(doc,chart,pick,e => "X" + NoiseZone(e) + suffix),
                Tr("修改属性"),NoiseLane,(double)first.Seconds);
        }
        bool mixed = pick.Select(NoiseSeconds).Distinct().Skip(1).Any();
        if (mixed)
        {
            var box = CommitBox("",text =>
            {
                bool s = text.EndsWith('s') || text.EndsWith('秒');
                decimal n = Number(text.TrimEnd('s','秒','拍','b'));
                if (n < 0 || n > 10000) throw new ArgumentException(Tr("请检查音符时长。"));
                Retime(s ? n : n * 60 / first.Bpm, s);
            });
            box.PlaceholderText = LocalizedAlpha("不同 · 输入拍数或秒数 s", "Mixed · enter beats or s", "混合 · 拍または秒 s を入力");
            Add(RowOf(Tr("时长"),box));
        }
        else Add(RowOf(Tr("时长"),TimeField(NoiseSeconds(first), first.Bpm,Retime)));
        var positions = new Border();
        Button add = null!;
        add = SmallButton("＋ " + Tr("位置"), () =>
        {
            _addingNoise = !_addingNoise;
            ShowPositions();
        });
        void ShowPositions()
        {
            add.Classes.Set("primary", _addingNoise);
            positions.IsVisible = _addingNoise;
            if (!_addingNoise || positions.Child != null) return;
            // Reuse the zone buttons, but always bind availability to this
            // selection. A collapsed inspector never attaches the whole grid.
            var grid = _noisePositions ??= BuildNoisePositions();
            if (grid.Parent is Border previous) previous.Child = null;
            var occupied = all.Where(e => e.Stream == first.Stream).Select(NoiseZone).ToHashSet();
            for (int i = 0; i < grid.Children.Count; i++)
                grid.Children[i].IsEnabled = !occupied.Contains(Zones[i]);
            positions.Child = grid;
        }
        ShowPositions();
        Add(Pair(SmallButton(LocalizedAlpha("全选同拍", "All here", "同時刻すべて"), () => SelectCues(all,[])), add), positions);
        foreach (var stream in all.GroupBy(e => e.Stream).OrderBy(g => g.Key))
        {
            Add(Pair(Label(StreamCaption(stream.Key),12),SmallButton(LocalizedAlpha("选中此流","Select stream","この列を選択"),
                () => SelectCues(stream,[])), "*,100"));
            var cells = new UniformGrid { Columns = 4 };
            foreach (var zone in stream)
            {
                var b = SmallButton(NoiseZone(zone) + "  " + Num(Math.Round(NoiseSeconds(zone) * zone.Bpm / 60,3)) + BeatUnit, () =>
                    PickCue(zone,null,_held.Any(PrimaryKey)),_cueSet.Contains(zone));
                ToolTip.SetTip(b,zone.Value + "  ·  " + Num(NoiseSeconds(zone)) + " s");
                cells.Children.Add(b);
            }
            Add(cells);
        }
        Add(Pair(Btn(Tr("复制"), () => Copy(false)),Btn(Tr("删除选区"),DeleteNotes)));
        Add(LocateSource(first.Span));
    }
}
