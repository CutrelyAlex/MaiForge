// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;
using static MaiForge.Core.Messages;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private int _segment, _node, _target = 2;
    private bool _segmentsExpanded = true, _pathExtras, _showNodes;
    private (string Id, string Difficulty, int Stream, Beat Beat)? _segmentOwner;
    private Action<SKPoint>? _pickPath;
    private const int PageSize = 4;
    private static string BranchLetter(int b) => b < 26 ? ((char)('A' + b)).ToString() : (b + 1).ToString();
    private static string ShapeTitle(string shape) => shape switch
    {
        "SC" => LocalizedAlpha("自定义", "Custom", "カスタム"),
        "P" or "Q" => shape + LocalizedAlpha(" 指定绕点", " pivot", " 支点"),
        "rp" or "rq" => shape + LocalizedAlpha(" 反绕", " reverse loop", " 逆ループ"),
        ">>" or "<<" or ">>>" or "<<<" => shape + LocalizedAlpha(" 多圈", " turns", " 多周"),
        _ => Array.IndexOf(Notation.Shapes, shape) is int k && k >= 0 ? ShapeNames[k] : shape
    };

    private static Grid Inline(string caption, Control value, int width = 38) =>
        Pair(Label(caption, 12), value, width + ",*");

    private Control Pages(int index, int count, Action<int> change)
    {
        int page = index / PageSize;
        int pages = (count + PageSize - 1) / PageSize;
        var prev = SmallButton("‹", () => change((page - 1) * PageSize));
        var next = SmallButton("›", () => change((page + 1) * PageSize));
        prev.IsEnabled = page > 0;
        next.IsEnabled = page + 1 < pages;
        var p = Pair(Pair(prev, Label($"{page + 1}/{pages}",11), "23,*"),next,"*,23");
        p.IsVisible = pages > 1;
        return p;
    }

    private bool NarrowInspector => (Inspector.Bounds.Width > 0 ? Inspector.Bounds.Width : _leftWidth - 24) < 312;
    private void InspectorPair(Control first, Control second, string widths = "*,*")
    {
        if (NarrowInspector) Add(first,second);
        else Add(Pair(first,second,widths));
    }

    private void SegmentPanel(SimaiNote n)
    {
        SlideStructure model;
        try { model = new(n); }
        catch (FormatException)
        {
            Add(LocateSource(n.Span));
            return;
        }
        var owner = (n.Id, n.DifficultyId, n.Stream, n.SlotBeat);
        if (_segmentOwner != owner) { _segment = _node = 0; _target = 2; _showNodes = _pathExtras = false; }
        _segmentOwner = owner;
        int index = _segment = Math.Clamp(_segment, 0, model.Count - 1);
        var part = model.Parts[index];
        var data = part.Data;
        var path = model.Path(index);
        var bpm = Chart.Layer(n.Stream).Tempo.BpmAt(ChartEdit.LocalBeat(Chart, n.Stream, n.SlotBeat));
        var token = n.Token;
        void SelectPart(int next)
        {
            _node = 0;
            _target = 2;
            _segment = next;
            _showNodes = false;
            RefreshInspector();
        }
        void Edit(string next, int? select = null)
        {
            if (!ReferenceEquals(n, Selection.FirstOrDefault()) || next == token) return;
            int previous = _segment;
            _segment = select ?? index;
            try
            {
                if (Notation.Zone(n) != next[..Notation.HeadSize(next)] && !n.Carrier)
                    MoveNotes([n], [n.At(next)], Tr("修改属性"));
                else Change([n], [n.At(next)], Tr("修改属性"));
            }
            catch { _segment = previous; throw; }
        }
        string title = n.Carrier ? AlphaToolLabel("Carrier") : n.Kind.ToString();
        var source = LocateSource(n.Span);
        Add(Pair(Pair(ToolIcons.Create(NoteTool(n.Kind), _art), Label(title + "    " + Clock((double)n.TimeSeconds), 14, Palette.Text), "22,*"), source, "*,98"),
            MarkerButtons(n));
        if (n.Carrier) CarrierProperties(n,v => Edit(v));
        var beat = CommitBox(Num(n.SlotBeat.ToDecimal()), raw =>
            MoveNotes([n], [n.Position() with { Beat = Notation.Beats(Number(raw)) }], Tr("移动选区")));
        beat.Tag = "Slide.Beat";
        var position = Inline(Tr("拍位"), WithSteps(beat,Tr("拍位")), 32);
        Control wait = n.Carrier ? Label(LocalizedAlpha("立即启动", "Immediate", "即時開始"),12) :
            Inline(Tr("等待"), TimeField(new(null,path.WaitSeconds),bpm,t => Edit(model.Retime(index,bpm,wait:t.Seconds))),30);
        InspectorPair(position, wait, "4*,5*");

        var extra = SmallButton((_pathExtras ? "⌄ " : "› ") + (model.Extended
            ? LocalizedAlpha("修饰、图片与音符流","Style, images and stream","装飾・画像・ストリーム")
            : LocalizedAlpha("星头与方向","Head and direction","始点と方向")), () => { _pathExtras = !_pathExtras; _showNodes = false; RefreshInspector(); });
        extra.Tag = "Slide.Extras";
        extra.HorizontalContentAlignment = HorizontalAlignment.Left;
        extra.Classes.Add("flat");
        bool code = data.Shape == "SC";
        if (code)
        {
            var nodes = SmallButton((_showNodes ? "⌄ " : "› ") + LocalizedAlpha("编辑节点","Edit nodes","ノード編集"),
                () => { _showNodes = !_showNodes; _pathExtras = false; RefreshInspector(); });
            nodes.Tag = "Slide.Nodes";
            Add(Pair(extra,nodes,"*,94"));
        }
        else Add(extra);
        if (_pathExtras)
        {
            if (!n.Carrier)
                Add(Pair(SmallButton(Tr("切换无头星"), () => Flags(NoteFlags.Headless), Notation.Flags(token).HasFlag(NoteFlags.Headless)),
                    SmallButton(Tr("反向"), () => Map(MaiForge.Simai.Transform.Reverse))));
            if (model.Extended) SegmentExtras(n, part, v => Edit(v));
        }

        var more = SmallButton("＋", () => Edit(model.Insert(index, false), index + 1));
        ToolTip.SetTip(more, LocalizedAlpha("在当前段后增加一段","Insert after this segment","選択区間の後に挿入"));
        more.IsEnabled = !path.Segments.Any(s => s.Path.StartsWith('w'));
        var fork = SmallButton("＊", () => Edit(model.Insert(index, true), model.Count));
        fork.IsVisible = !n.Carrier;
        ToolTip.SetTip(fork, LocalizedAlpha("从共同星头增加分支","Add a shared-head branch","同じ始点から分岐を追加"));
        string range = (index + 1).ToString("00") + (index == model.Last(index) ? "" : " – " + (model.Last(index) + 1).ToString("00"));
        var less = SmallButton("−", () => Run(async () =>
        {
            string? result = model.Remove(index);
            string what = result == null ? LocalizedAlpha("整个音符","Entire note","ノーツ全体") :
                LocalizedAlpha("移除分段 ","Remove segments ","区間を削除 ") + range;
            if (await Dialog(Tr("删除"), [Label(what)], Tr("取消"),Tr("删除")) != 2 || !ReferenceEquals(n,Selection.FirstOrDefault())) return;
            if (result == null) Change([n], [], Tr("删除选区"));
            else Edit(result, Math.Max(0,index - 1));
        }));
        ToolTip.SetTip(less, Tr("删除") + " " + range);
        var actions = new UniformGrid { Rows = 1, Columns = n.Carrier ? 2 : 3 };
        actions.Children.Add(less);
        if (!n.Carrier) actions.Children.Add(fork);
        actions.Children.Add(more);
        var fold = SmallButton((_segmentsExpanded ? "⌄ " : "› ") +
            LocalizedAlpha("分段与分支", "Segments", "区間と分岐") + $"   {model.Count} · {model.Branch(model.Count-1)+1}",
            () => { _segmentsExpanded = !_segmentsExpanded; RefreshInspector(); });
        fold.HorizontalContentAlignment = HorizontalAlignment.Left;
        fold.Classes.Add("flat");
        if (!model.Extended || _pathExtras) Add(Rule());
        Add(Pair(Pair(fold, Pages(index,model.Count,SelectPart), model.Count > 4 ? "*,94" : "*,0"),actions,"*,92"));
        if (!_segmentsExpanded) return;
        if (_showNodes && data.Shape == "SC")
        {
            Add(SmallButton($"‹   {index+1:00}   {data.Start} → {data.End}    " + AlphaToolLabel("SlideCode"),
                () => { _showNodes = false; RefreshInspector(); }));
            CodePanel(n,part,next => Edit(next));
            return;
        }
        var rows = new StackPanel();
        rows.Children.Add(PartRow(null, "#", LocalizedAlpha("分支","Br.","枝"), Tr("形状"), LocalizedAlpha("路线","Route","経路"), Tr("时长")));
        for (int j = index / PageSize * PageSize; j < Math.Min(model.Count, (index / PageSize + 1) * PageSize); j++)
        {
            int id = j;
            var p = model.Parts[j];
            string route = p.Data.Start + " → " + (p.Data.Via == "" ? "" : p.Data.Via + " → ") + p.Data.End;
            string time = p.Data.Duration == "" ? LocalizedAlpha("共用","Shared","共通") :
                TimeEdit.At(model.Timing(j).Duration,bpm).Summary;
            string shape = p.Data.Shape is ">" or "<" && p.Data.Start == p.Data.End
                ? LocalizedAlpha("整圈","Loop","一周") : ShapeTitle(p.Data.Shape).Split(' ')[0];
            var row = SmallButton("", () => SelectPart(id));
            row.Content = PartRow(p.Data, (j+1).ToString("00"), BranchLetter(p.Branch), shape, route, time);
            row.Tag = "Slide.Part." + j;
            row.Padding = new Thickness(3, 0);
            row.Height = model.Extended ? 26 : 30;
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.Background = j == index ? Palette.Tint : Brushes.Transparent;
            row.BorderBrush = j == index ? Palette.Accent : Brushes.Transparent;
            ToolTip.SetTip(row, ShapeTitle(p.Data.Shape) + "  ·  " + route + "  ·  " + time);
            rows.Children.Add(row);
        }
        Add(new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
            Background = Palette.Input, Padding = new Thickness(2), Child = rows });

        var shapes = model.Extended ? (string[])[..Notation.Shapes, "rp","rq","P","Q",">>","<<",">>>","<<<","SC"] : Notation.Shapes;
        if (n.Carrier) shapes = shapes.Where(x => x != "w").ToArray();
        if (!shapes.Contains(data.Shape)) shapes = [..shapes, data.Shape];
        var pathBox = SelectOption(shapes.Select(ShapeTitle).ToArray(), Array.IndexOf(shapes,data.Shape),
            j => Edit(model.Modify(index,shape:shapes[j])));
        WireShapePreview(pathBox, shapes, (shape, fan) =>
        {
            if (model.Extended) return AlphaPreview(data.Start + part.PathSymbol(shape), fan);
            int start = int.Parse(data.Start);
            var tail = Notation.Path(start, shape, int.Parse(data.End), int.TryParse(data.Via, out int turn) ? turn : 0);
            return Route(start, tail, fan);
        }, shape => model.Modify(index, shape:shape));
        var tempo = LengthTempo(model.Parts[model.Owner(index)].Data.Duration,bpm);
        var length = TimeField(model.Timing(index).Duration,tempo,
            t => Edit(model.Retime(index,bpm,duration:t.Seconds,seconds:t.AsSeconds,exactBeats:t.Beats)), false);
        if (n.Carrier)
            Add(RowOf(Tr("形状"),pathBox),RowOf(model.Shared(index)
                ? LocalizedAlpha("路径总长","Total time","軌跡合計") : PathTimeLabel,length));
        else InspectorPair(Inline(Tr("形状"),pathBox,28), Inline(model.Shared(index) ? LocalizedAlpha("总长","Total","合計") : Tr("时长"),length,28),"4*,5*");
        if (!n.Carrier) SegmentLinks(model,index,(next,i) => Edit(next,i));
        bool turnable = data.Shape is "V" or "P" or "Q";
        if (!turnable && _target == 1) _target = 2;
        var targets = new UniformGrid { Rows = 1 };
        string[] labels = [Tr("起点"), Tr("折点"), Tr("终点")];
        string[] values = [data.Start, data.Via, data.End];
        for (int j = 0; j < 3; ++j)
        {
            if (j == 1 && !turnable) continue;
            int k = j;
            targets.Children.Add(SmallButton(labels[j] + "  " + values[j], () => { _target = k; RefreshInspector(); }, k == _target));
        }
        string current = values[_target];
        bool pivot = _target == 1 && data.Shape is "P" or "Q";
        string RewritePosition(string key) => _target switch
        {
            0 => model.SetOrigin(index,key),
            1 => model.Modify(index,via:key),
            _ => model.Modify(index,end:key)
        };
        bool Allowed(string key)
        {
            if (key == current) return true;
            try { RewritePosition(key); return true; }
            catch (ArgumentException) { return false; }
        }
        void Position(string key) => Edit(RewritePosition(key));
        Add(Pair(targets, PickButton(q => Position(pivot ? PivotAt(q) : PickPosition(q,current,model.Extended))),"*,36"));
        Add(PositionGrid(current,model.Extended,Position,pivot,Allowed));
    }

    private Grid PartRow(AlphaPathStep? p,string id,string branch,string shape,string route,string time)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(NarrowInspector ? "25,30,36,*,47" : "34,36,1.05*,1.35*,58"), Height = 25 };
        void Cell(Control cell)
        {
            Grid.SetColumn(cell,grid.Children.Count);
            grid.Children.Add(cell);
        }
        TextBlock Text(string s) => new() { Text = s, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = p == null ? Palette.Muted : Palette.Text, VerticalAlignment = VerticalAlignment.Center };
        Cell(Text(id)); Cell(Text(branch));
        if (p == null) Cell(Text(shape));
        else
        {
            var points = AlphaPreview(p.Shape == "SC" ? p.Code : p.Start + p.Shape + p.Via + p.End);
            const float size = 22;
            var center = new SKPoint(size / 2, size / 2);
            for (int k = 0; k < points.Length; k++)
                points[k] = center + new SKPoint(points[k].X * .019f, points[k].Y * .019f);
            var icon = new StudioCanvas { Width = size, Height = size, Draw = (d,_,_) =>
            {
                d.C.Clear(SKColors.Transparent);
                var color = Palette.Rgb(Palette.Text);
                d.Ring(center,9,Palette.Rgb(Palette.Muted),.5f);
                for (int k = 1; k < points.Length; k++)
                    d.Line(points[k - 1],points[k],color,1.3f);
                DrawShapeEndpoints(d, points, 2, color);
            }};
            Cell(NarrowInspector ? icon : Pair(icon, Text(shape), "22,*"));
        }
        Cell(Text(NarrowInspector ? route.Replace(" ", "") : route));
        var right = Text(time);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        Cell(right);
        return grid;
    }
}
