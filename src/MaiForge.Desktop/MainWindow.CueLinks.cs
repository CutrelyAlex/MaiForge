// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private readonly HashSet<string> _affected = [];
    private SimaiNote[] _linkedNotes = [];
    private bool _linksPending;
    private (AlphaTimeline Alpha, Display Display, int Stream, Task<ILookup<AlphaEvent,SimaiNote>> Task)? _linkIndex;
    private static bool HasNoteLinks(AlphaEvent e) => e.Name == "FAKE" || AlphaLane(e.Name) is StyleLane or MotionLane;
    private static AlphaEvent[] NoteSources(AlphaTimeline alpha, Display display, SimaiNote n) =>
        alpha.Sources(n,(float)display.Speed,(float)display.TouchSpeed,
            n.Kind == SimaiNoteKind.Wifi && display.StarLead == 0 ? 3 / display.Velocity : display.StarSeconds);

    private void LinkNotes(AlphaEvent item)
    {
        if (!HasNoteLinks(item) || _scene.Alpha is not { } alpha) return;
        var chart = Chart;
        var display = _display;
        var stream = item.Stream;
        ILookup<AlphaEvent,SimaiNote> Build() => chart.Notes.Where(n=>n.Stream == stream)
            .SelectMany(n=>NoteSources(alpha,display,n).Select(cue=>(cue,n)))
            .ToLookup(pair=>pair.cue,pair=>pair.n);
        if (_linkIndex is not { } saved || saved.Alpha != alpha || saved.Display != display || saved.Stream != stream)
            _linkIndex = (alpha,display,stream,chart.Notes.Count > 512 ? Task.Run(Build) : Task.FromResult(Build()));
        var pending = _linkIndex.Value.Task;
        void Show(ILookup<AlphaEvent,SimaiNote> map)
        {
            _linkedNotes = map[item].OrderBy(n=>n.TimeSeconds).ToArray();
            _affected.UnionWith(_linkedNotes.Select(n=>n.Id));
            _linksPending = false;
        }
        if (pending.IsCompletedSuccessfully) Show(pending.Result);
        else
        {
            _linksPending = true;
            _ = FinishAsync();
        }
        async Task FinishAsync()
        {
            bool Current() => ReferenceEquals(item,_alphaSelection) && _scene.Alpha == alpha && _linkIndex?.Task == pending && CueCount == 1;
            try
            {
                var map = await pending;
                if (!Current()) return;
                Show(map);
            }
            catch (Exception ex)
            {
                if (!Current()) return;
                _linkIndex = null;
                _linksPending = false;
                Error(ex.Message);
            }
            RefreshInspector();
            Redraw();
        }
    }

    private void LinkedNotePanel(AlphaEvent item)
    {
        if (AlphaLane(item.Name) is FilterLane or CameraLane)
        {
            Add(Label(LocalizedAlpha("整幅画面","Whole frame","画面全体"),12));
            return;
        }
        if (!HasNoteLinks(item)) return;
        if (_linksPending) { Add(Label(Tr("正在解析…"),12)); return; }
        var notes = _linkedNotes;
        var caption = LocalizedAlpha("受影响音符","Affected notes","対象ノーツ");
        Add(Heading(caption+"   "+notes.Length));
        if (notes.Length == 0) return;
        var list = new StackPanel { Spacing = 3 };
        Add(list);
        void Page(int offset)
        {
            list.Children.Clear();
            foreach (var note in notes.Skip(offset).Take(5))
            {
                var link = SmallButton(note.Kind+"  "+Notation.Zone(note)+"     "+Clock((double)note.TimeSeconds),() =>
                {
                    if (!ReferenceEquals(item,_alphaSelection)) return;
                    SelectNotes([note]);
                    RevealAlphaRow(Lane(note));
                    Seek((double)note.TimeSeconds);
                    InspectorScroll.Offset = default;
                });
                link.Tag = "Affected."+note.Id;
                ToolTip.SetTip(link,note.Token);
                list.Children.Add(link);
            }
            if (notes.Length <= 5) return;
            var prev = SmallButton("‹",()=>Page(offset-5));
            var next = SmallButton("›",()=>Page(offset+5));
            prev.IsEnabled = offset > 0;
            next.IsEnabled = offset+5 < notes.Length;
            list.Children.Add(Pair(prev,Pair(Label($"{offset/5+1} / {(notes.Length+4)/5}",12),next),"*,2*"));
        }
        Page(0);
    }

    private void LinkedSourcePanel(SimaiNote n)
    {
        if (_scene.Alpha is not { } alpha || !Chart.MajdataAlpha) return;
        var sources = NoteSources(alpha,_display,n);
        if (sources.Length == 0) return;
        Add(Heading(LocalizedAlpha("效果来源","Effect sources","効果の出典")+"   ·   "+_streamNames[n.Stream]));
        foreach (var item in sources)
        {
            var caption = CueName(item.Name)+"   "+item.Value;
            var link = SmallButton(caption.Length > 30 ? caption[..29]+"…" : caption, () =>
            {
                if (!ReferenceEquals(Selection.FirstOrDefault(),n)) return;
                SelectEvent(item);
                Seek((double)item.Seconds);
                InspectorScroll.Offset = default;
            });
            link.Tag = "Source."+item.Span.Start;
            ToolTip.SetTip(link,CueCaption(item));
            Add(link);
        }
    }
}
