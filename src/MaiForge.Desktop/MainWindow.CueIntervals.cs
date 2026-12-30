// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private void IntervalPanel(AlphaEvent item)
    {
        var head = CueOwner(item);
        var span = IntervalOf(head);
        if (span.Tail is { } tail)
        {
            var other = item == tail ? head : tail;
            string label = item == tail ? LocalizedAlpha("起点","Start","開始") : LocalizedAlpha("恢复","Reset","復帰");
            var jump = SmallButton(label+"   "+Clock((double)other.Seconds), () =>
            {
                SelectEvent(other);
                Seek((double)other.Seconds);
            });
            ToolTip.SetTip(jump,CueCaption(other));
            Add(Pair(jump,LocateSource(other.Span),"*,85"));
            if (item == head)
                AlphaInput(LocalizedAlpha("结束拍","End beat","終了拍"), Num(Chart.Tempo.BeatAtSeconds((decimal)span.End)),
                    s => ResizeCue(head,1,At(Notation.Beats(Number(s)))),true);
        }
        else if (span.Ending == AlphaEnding.Open && _scene.Alpha?.RestoreCommand(head) is { } command)
        {
            var restore = Btn(LocalizedAlpha("在播放头还原","Restore at playhead","再生位置で戻す"),()=>Run(async () =>
            {
                BeforeEdit();
                var beat = CursorBeat;
                var doc = Doc;
                if (At(beat) <= (double)item.Seconds || At(beat)+1e-6 < (double)item.Seconds+span.Attack)
                    throw new ArgumentException(LocalizedAlpha("请把播放头移到起点和渐入之后。","Move the playhead past the start and fade-in.","開始とフェードインの後に移動してください。"));
                if (await Dialog(CueName(item.Name)+"   ·   "+Clock(At(beat)),[Label(item.Value+"   →   "+command)],
                    Tr("确定"),Tr("取消")) != 1 || Doc != doc || !ReferenceEquals(item,_alphaSelection)) return;
                InsertAlphaCommand(command,beat,item.Stream);
            }));
            restore.Tag = "Cue.Restore";
            ToolTip.SetTip(restore,command);
            Add(restore);
        }
    }

    private void ResizeCue(AlphaEvent head,int edge,double time)
    {
        BeforeEdit();
        var span = IntervalOf(head);
        if (span.Tail is not { } tail) return;
        var nextHead = edge < 0 ? time : (double)head.Seconds;
        var nextTail = edge > 0 ? time-span.Release : (double)tail.Seconds;
        if (nextTail <= nextHead || nextTail+1e-6 < nextHead+span.Attack)
            throw new ArgumentException(LocalizedAlpha("结束点必须在起点和渐入之后。","End must follow the start and fade-in.","終了点は開始とフェードインの後に設定してください。"));
        if (Math.Abs(nextHead-(double)head.Seconds)+Math.Abs(nextTail-(double)tail.Seconds) < 1e-7) return;
        ApplyCueGroup([head,tail],[],
            [new(BeatForCue(nextHead),Doc.Text[head.Span.Start..head.Span.End],Stream:head.Stream),
             new(BeatForCue(nextTail),Doc.Text[tail.Span.Start..tail.Span.End],Stream:tail.Stream)],[],Tr("修改属性"));
    }

    // Check the parsed result before publishing any edit. A collision with an unrelated
    // state change must never turn a paired gesture into two independent instructions.
    private static void VerifyIntervals(SimaiDifficulty next, Placement[] additions, (int Head,int Tail)[] pairs)
    {
        if (pairs.Length == 0) return;
        var timeline = new AlphaTimeline(next);
        var lookup = next.Events.ToLookup(e=>(e.Stream,Token:"<"+e.Name+"*"+e.Value+">"));
        bool Matches(AlphaEvent point,Placement p) => point.Stream == p.Stream && p.Token == "<"+point.Name+"*"+point.Value+">" &&
            Math.Abs(point.Seconds-next.Tempo.SecondsAt(p.Beat)) < .00001m;
        foreach (var (a,b) in pairs)
        {
            var head = additions[a];
            if (!lookup[(head.Stream,head.Token)].Any(e=>Matches(e,head) &&
                timeline.Interval(e).Tail is { } tail && Matches(tail,additions[b])))
                throw new ArgumentException(LocalizedAlpha("区间与其他指令冲突，已取消修改。",
                    "Range conflicts with another command. Edit canceled.","他の指令と重なるため変更を取り消しました。"));
        }
    }
}
