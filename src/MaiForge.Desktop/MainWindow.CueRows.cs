// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed record CueTrack(int Lane, int? Stream, string Label, AlphaEvent[] Items, double[] Ends);
    private readonly Dictionary<int,CueTrack> _cueRows = [];
    private readonly Dictionary<AlphaEvent,int> _cueRow = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<int> _openTracks = [];
    private readonly record struct CueArea(int Row, float Left, float Right, AlphaEvent Item, bool End);
    private readonly List<CueArea> _cueAreas = [];
    private readonly Dictionary<AlphaEvent,float> _cueNotches = new(ReferenceEqualityComparer.Instance);
    private (AlphaEvent Item,bool End,int Row,bool Heading)? _cueHover;
    private AlphaInterval IntervalOf(AlphaEvent e) => _scene.Alpha?.Interval(e) ?? default;
    private AlphaEvent CueOwner(AlphaEvent e) => _scene.Alpha?.Owner(e) ?? e;
    private int RowOfCue(AlphaEvent e) => _cueRow.TryGetValue(CueOwner(e),out int row) ? row : _rows.IndexOf(AlphaLane(e.Name))+1;
    private static string CueTarget(AlphaEvent e) => e.Value.Contains('=') &&
        AlphaCommandGrammar.TryFind(e.Name, out var spec) && spec is { SupportsTargets: true }
        ? string.Join("/", AlphaArguments.Targets(e.Value).Select(p => OptionName(p.Target))) : "";
    private static bool Expandable(int lane) => lane is >= EventLane and <= MediaLane && lane != NoiseLane;

    private void BuildCueRows()
    {
        _cueRow.Clear(); _cueRows.Clear(); _cueAreas.Clear(); _cueNotches.Clear(); _cueHover = null;
        if (!Chart.MajdataAlpha) { _openTracks.Clear(); return; }
        var layout = _rows.ToArray();
        _rows.Clear();
        foreach (int lane in layout)
        {
            _rows.Add(lane);
            if (lane < EventLane || !_alphaEvents.TryGetValue(lane,out var items)) continue;
            var heads = items.Where(e => ReferenceEquals(e,CueOwner(e))).ToArray();
            void Track(AlphaEvent[] cues,int? stream=null,string label="")
            {
                var ends = new double[cues.Length];
                double right = double.NegativeInfinity;
                for (int i=0;i<cues.Length;i++)
                {
                    var item = cues[i];
                    ends[i] = right = Math.Max(right,IntervalOf(item).End);
                    _cueRow[item] = _rows.Count;
                }
                _cueRows[_rows.Count] = new(lane,stream,label,cues,ends);
            }
            Track(heads);
            if (!_openTracks.Contains(lane)) continue;
            foreach (var group in heads.GroupBy(e=>(e.Stream,e.Name,Target:CueTarget(e))).OrderBy(g=>g.Key.Stream))
            {
                var tracks = new List<List<AlphaEvent>>();
                var free = new PriorityQueue<int,double>();
                foreach (var e in group)
                {
                    int index;
                    if (free.TryPeek(out _,out double end) && end <= (double)e.Seconds) index = free.Dequeue();
                    else { index = tracks.Count; tracks.Add([]); }
                    tracks[index].Add(e);
                    free.Enqueue(index,Math.Max((double)e.Seconds+.000001,IntervalOf(e).End));
                }
                foreach (var track in tracks)
                {
                    _rows.Add(lane);
                    Track(track.ToArray(),group.Key.Stream,CueName(group.Key.Name) + " " + group.Key.Target);
                }
            }
        }
    }

    private void ToggleTrack(int lane)
    {
        bool opening = _openTracks.Add(lane);
        if (!opening) _openTracks.Remove(lane);
        ArrangeLanes();
        int heading = _rows.IndexOf(lane) + 1;
        RevealAlphaRow(heading);
        if (opening && heading > 0 && LaneScroll.ViewportSize > 0)
        {
            // Show the new children without scrolling their heading out of view.
            double top = (heading - 1) * RowHeight;
            double bottom = (_rows.LastIndexOf(lane) + 1) * RowHeight;
            LaneScroll.Value = Math.Max(LaneScroll.Value, Math.Min(top, bottom - LaneScroll.ViewportSize));
        }
        Timeline.InvalidateVisual();
    }

    private bool DrawCueHeading(Ink d,int row,float y,float font,uint color)
    {
        if (!_cueRows.TryGetValue(row,out var track) || !Expandable(track.Lane) || track.Items.Length == 0) return false;
        d.C.Save();
        d.C.ClipRect(new(0,y-RowHeight/2,76,y+RowHeight/2));
        if (track.Stream is { } id)
        {
            d.Box(8,y-4,2,8,LaneTint(track.Lane));
            d.Label(_streamNames[id],new(14,y),Math.Min(font,10),LaneTint(track.Lane),SKTextAlign.Left);
            var name = track.Items[0].Name;
            var shortName = name switch
            {
                "COLOR" => LocalizedAlpha("染色","Color","色"),
                "COLORV" => LocalizedAlpha("实时色","Live","色変化"),
                "ALPHA" => LocalizedAlpha("透明度","Alpha","透明度"),
                "ALPHAV" => LocalizedAlpha("实时α","Live α","即時α"),
                _ => LabelWidth(CueName(name)) <= 39 ? CueName(name) : name
            };
            d.Label(shortName,new(41,y),Math.Min(font,10),color,SKTextAlign.Left);
        }
        else
        {
            bool open = _openTracks.Contains(track.Lane);
            using var path = new SKPath();
            path.AddPoly(open ? [new(5,y-2),new(13,y-2),new(9,y+3)] : [new(7,y-4),new(7,y+4),new(12,y)],true);
            d.C.DrawPath(path,d.Color(color));
            d.Label(AlphaLaneName(track.Lane),new(18,y),font,color,SKTextAlign.Left);
            if (LabelWidth(AlphaLaneName(track.Lane)) < 39) d.Label(track.Items.Length.ToString(),new(72,y),10,Palette.Rgb(Palette.Muted),SKTextAlign.Right);
        }
        d.C.Restore();
        return true;
    }

    private void DrawCueRows(Ink d,float width,float height)
    {
        _cueAreas.Clear();
        float songEnd=X(Duration);
        using var body = new SKPath();
        for (int row=Math.Max(1,Row(Top)); row<=Math.Min(Rows,Row(height)+1); row++)
        {
            if (!_cueRows.TryGetValue(row,out var track) || _hidden.Contains(track.Lane)) continue;
            _cueNotches.Clear();
            float y = Y(row), h = Math.Min(21,RowHeight-3);
            int lo=0,hi=track.Ends.Length;
            while (lo<hi)
            {
                int mid = (lo+hi)/2;
                if (track.Ends[mid] < Time(Gutter-112)) lo=mid+1; else hi=mid;
            }
            var items = track.Items;
            for (int i=lo;i<items.Length;)
            {
                int first=i++;
                var item=items[first];
                float x=X((double)item.Seconds);
                if (x>width+8) break;
                while (i<items.Length && items[i].Seconds==item.Seconds) i++;
                bool selected=false;
                for (int j=first;j<i && _cueSet.Count>0;j++)
                    if (_cueSet.Contains(items[j])) { item=items[j]; selected=true; break; }
                var span=IntervalOf(item);
                var end=span.End;
                if (selected && _gesture is { Mode:Drag.AlphaEvent } moving && Math.Abs(moving.To.X-moving.From.X)>4)
                {
                    double shift=CueShift(moving);
                    float target=moving.CueEdge==1 ? x : X((double)item.Seconds+shift);
                    d.Line(new(x,y),new(target,y),LaneTint(track.Lane),1);
                    x=target;
                    if (moving.CueEdge!=-1) end+=shift;
                }
                bool trigger=span.Ending==AlphaEnding.Trigger;
                bool open=span.Ending==AlphaEnding.Open;
                float limit=i==items.Length ? width : X((double)items[i].Seconds)-3;
                string summary=item.Name switch { "@DIRECTIVE"=>"#", "NOISE"=>item.Value.Split('[')[0], _=>CueName(item.Name) };
                if (track.Stream == null && item.Stream != 0 && _layers?.Count != 1) summary = _streamNames[item.Stream]+" "+summary;
                if (CueTarget(item) is {Length:>0} targetText) summary+=" · "+targetText;
                if (i-first>1) summary+=" ×"+(i-first);
                float triggerRight=Math.Min(limit,x+LabelWidth(summary)+16);
                float openRight=Math.Min(width-9,Math.Max(x+13,songEnd));
                float right=trigger ? triggerRight : open ? openRight : X(end);
                // Notes and effects sharing a start can end at different times. Keep hit
                // boxes independent and show a thin continuation for a longer sibling.
                float longest=right;
                for (int j=first;j<i;j++)
                {
                    var sibling=items[j];
                    var other=IntervalOf(sibling);
                    float until=ReferenceEquals(sibling,item) ? right : other.Ending switch
                    {
                        AlphaEnding.Open=>openRight, AlphaEnding.Trigger=>triggerRight, _=>X(other.End)
                    };
                    longest=Math.Max(longest,until);
                    if (until>=Gutter-6) _cueAreas.Add(new(row,x-4,Math.Max(x+5,until),sibling,
                        other.Ending!=AlphaEnding.Trigger && until<=width));
                }
                if (longest>right && longest>Gutter)
                {
                    float from=Math.Max(Gutter,right);
                    if (from < width) d.Box(from,y+h/2-2,Math.Min(width,longest)-from,2,0xAF000000|LaneTint(track.Lane),1);
                }
                if (right<Gutter-6) continue;
                float left=Math.Max(Gutter,x);
                float edge=Math.Min(width,right);
                uint tint=selected ? 0xFFE3A9u : LaneTint(track.Lane);
                if (!selected && item.Name is "COLOR" or "COLORV" &&
                    uint.TryParse(item.Value[(item.Value.LastIndexOf('=')+1)..].TrimStart('#'),System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture,out var rgb)) tint=rgb;
                float top=y-h/2;
                float tip=span.Ending==AlphaEnding.Replaced ? Math.Clamp((right-x)*.35f,0,Math.Min(9,h*.52f)) : 0;
                float notch=_cueNotches.GetValueOrDefault(item);
                if (x!=X((double)item.Seconds)) notch=0;
                if (span.NextValue is { } next && right==X((double)next.Seconds) && right<=width)
                    _cueNotches[next]=tip;
                if (trigger)
                {
                    using var diamond=new SKPath();
                    float r=Math.Min(h/2,5);
                    diamond.AddPoly([new(x-r,y),new(x,y-r),new(x+r,y),new(x,y+r)],true);
                    d.C.DrawPath(diamond,d.Color(tint));
                }
                else
                {
                    // The tip lies on the exact change time. Cut the same shape out
                    // of the following bar, leaving a narrow gap even for equal tints.
                    uint fill=(selected ? 0x62000000u : 0x39000000u)|tint;
                    if (tip>0 || notch>0)
                    {
                        float gap=Math.Min(3,Math.Min(notch,Math.Max(0,right-x-tip)*.4f));
                        float start=notch>0 ? x+gap : left;
                        float finish=tip>0 ? right : edge;
                        body.Rewind();
                        body.MoveTo(start-notch,top);
                        body.LineTo(finish-tip,top);
                        if (tip>0) body.LineTo(finish,y);
                        body.LineTo(finish-tip,top+h);
                        body.LineTo(start-notch,top+h);
                        if (notch>0) body.LineTo(start,y);
                        body.Close();
                        d.C.DrawPath(body,d.Color(fill));
                    }
                    else d.Box(left,top,Math.Max(1,edge-left),h,fill,2);
                    if (notch==0) d.Box(x-1,top,3,h,tint);
                    if (span.Attack>0 || span.Release>0)
                    {
                        float a=Math.Min(right-tip,x+(float)(span.Attack*_pps)),b=right-tip-(float)(span.Release*_pps);
                        if (a>x) d.Line(new(x,top+h-1),new(a,top+1),tint,1.25f);
                        if (b>a) d.Line(new(a,top+1),new(Math.Min(width,b),top+1),tint,1);
                        if (span.Release>0) d.Line(new(b,top+1),new(right,top+h-1),tint,1.25f);
                    }
                    switch (span.Ending)
                    {
                        case AlphaEnding.Open:
                            for (float t=Math.Max(left+2,right-44);t<right-8;t+=6)
                                d.Line(new(t,top+h-1),new(t+6,top+1),0x74000000|tint,1);
                            for (int k=0;k<2;k++)
                            {
                                float arrow=right-k*5;
                                d.Line(new(arrow-4,y-4),new(arrow,y),tint,1.6f);
                                d.Line(new(arrow-4,y+4),new(arrow,y),tint,1.6f);
                            }
                            break;
                        case AlphaEnding.Replaced:
                            d.Line(new(right-tip,top+.5f),new(right,y),tint,1.7f);
                            d.Line(new(right,y),new(right-tip,top+h-.5f),tint,1.7f);
                            break;
                        case AlphaEnding.Restore: d.Ring(new(right,y),Math.Min(4,h/2),tint); break;
                        default: d.Box(right-1,top,2,h,tint); break;
                    }
                }
                float labelEnd=Math.Min(edge-tip,limit);
                float room=labelEnd-left;
                if (room>19)
                {
                    if (i-first>1 && room<LabelWidth(summary)+10) summary="×"+(i-first);
                    d.C.Save();
                    d.C.ClipRect(new(left+2,top,labelEnd-3,top+h));
                    d.Label(summary,new(left+(trigger ? 8:5),y),Math.Min(h-1,11),Palette.Rgb(Palette.Text),SKTextAlign.Left);
                    d.C.Restore();
                }
            }
        }
    }

    private AlphaEvent[] CueHits(int row,double x)
    {
        var hits = _cueAreas.Where(a=>a.Row==row && x>=a.Left && x<=a.Right+(a.End ? 3 : 0))
            .OrderByDescending(a=>a.Item.Seconds).Select(a=>a.Item).ToArray();
        // Adjacent blocks share a few pixels of hit padding. Avoid opening an
        // overlap menu when dragging the start of the next block on a child row.
        if (hits.Length > 1 && _cueRows.GetValueOrDefault(row)?.Stream != null &&
            hits[0].Seconds != hits[1].Seconds)
            return [x >= X((double)hits[0].Seconds) ? hits[0] : hits[1]];
        return hits;
    }

    private bool OnRangeEdge(Point p)
    {
        if (p.Y<Top || p.X<Gutter || _cueHover is not { } hovered || hovered.Heading ||
            IntervalOf(hovered.Item) is not { Tail:not null } span || LaneProtected(AlphaLane(hovered.Item.Name))) return false;
        float left=X((double)hovered.Item.Seconds),right=X(span.End);
        return right-left >= 16 && (Math.Abs(p.X-left)<=5 || Math.Abs(p.X-right)<=6);
    }

    private void HoverCue(Point? point)
    {
        (AlphaEvent Item,bool End,int Row,bool Heading)? hover=null;
        if (point is { } header && header.X < 76 && header.Y >= Top &&
            _cueRows.TryGetValue(Row(header.Y),out var child) && child.Stream != null)
            hover=(child.Items[0],false,Row(header.Y),true);
        if (point is { } p && p.X>=Gutter && p.Y>=Top)
        {
            int row=Row(p.Y);
            for (int i=_cueAreas.Count-1;i>=0;i--)
            {
                var area=_cueAreas[i];
                if (area.Row!=row || p.X<area.Left || p.X>area.Right+3) continue;
                bool end=area.End && p.X>=area.Right-(IntervalOf(area.Item).Ending == AlphaEnding.Replaced ? 9 : 6);
                if (hover == null || end) hover=(area.Item,end,row,false);
                if (end) break;
            }
        }
        if (_cueHover == hover) return;
        _cueHover=hover;
        Timeline.InvalidateVisual();
    }

    private void DrawCueHint(Ink d,float width)
    {
        if (_cueHover is not { } hover || _gesture!=null) return;
        if (!_cueRows.TryGetValue(hover.Row,out var track)) return;
        bool heading = hover.Heading;
        var area=_cueAreas.LastOrDefault(a=>a.Row==hover.Row && ReferenceEquals(a.Item,hover.Item));
        if (!heading && area.Item==null) return;
        var span=IntervalOf(hover.Item);
        string text=heading ? _streamNames[hover.Item.Stream]+"  ·  "+track.Label : hover.End ? span.Ending switch
        {
            AlphaEnding.Open=>LocalizedAlpha("没有恢复 · 持续至曲末","No reset · through the end","復帰なし · 曲末まで"),
            AlphaEnding.Replaced=>LocalizedAlpha("另设新值","Replaced by a new value","別の値に変更"),
            _=>Clock(span.End)+"  ·  "+(span.End-(double)hover.Item.Seconds).ToString("0.###")+" s"
        } : CueCaption(hover.Item);
        if (text.Length>55) text=text[..54]+"…";
        float w=Math.Min(LabelWidth(text)+22,width-Gutter);
        if (w<30) return;
        float x=heading ? Gutter : Math.Clamp(hover.End ? area.Right-w : area.Left,Gutter,Math.Max(Gutter,width-w));
        float y=Y(hover.Row)-RowHeight/2-15;
        if (y<0) return;
        d.Box(x,y-12,w,24,Palette.Rgb(Palette.Panel),5);
        d.Label(text,new(x+8,y),11,Palette.Rgb(Palette.Text),SKTextAlign.Left);
    }
}
