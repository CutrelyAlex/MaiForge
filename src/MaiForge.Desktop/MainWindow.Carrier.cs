// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private SimaiNoteKind _carrierKind = SimaiNoteKind.Tap;
    private Beat _carrierBody = new(1,1);
    private static string BodyTimeLabel => LocalizedAlpha("本体时长","Body time","本体時間");
    private static string PathTimeLabel => LocalizedAlpha("路径时长","Path time","軌跡時間");

    private Control CarrierTypes(SimaiNoteKind selected, Action<SimaiNoteKind> change)
    {
        var grid = new UniformGrid { Columns = 2 };
        foreach (var kind in new[] { SimaiNoteKind.Tap, SimaiNoteKind.Hold, SimaiNoteKind.Touch, SimaiNoteKind.TouchHold })
        {
            var button = SmallButton("", () => { if (kind != selected) change(kind); }, kind == selected);
            button.Tag = "Carrier." + kind;
            Avalonia.Automation.AutomationProperties.SetName(button,kind.ToString());
            button.Margin = new Thickness(2);
            button.Height = 30;
            button.Content = Pair(ToolIcons.Create(NoteTool(kind), _art),new TextBlock
            {
                Text = kind.ToString(), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            },"24,*");
            grid.Children.Add(button);
        }
        return grid;
    }

    private void CarrierTool(decimal bpm)
    {
        Add(CarrierTypes(_carrierKind, kind =>
        {
            _carrierKind = kind;
            RefreshInspector();
            Field.InvalidateVisual();
        }));
        if (CarrierEditing.IsHold(_carrierKind))
            Add(RowOf(BodyTimeLabel,TimeField(BeatLength(_carrierBody,bpm),bpm,t => _carrierBody = t.Beats)));
    }

    private void CarrierProperties(SimaiNote note, Action<string> edit)
    {
        Add(CarrierTypes(note.Kind,kind => Run(async () =>
        {
            var next = CarrierEditing.ChangeType(note,kind,_carrierBody);
            var losses = new List<string>();
            var flags = Notation.Flags(note.Token);
            if (note.HoldLength != null && !CarrierEditing.IsHold(kind)) losses.Add(BodyTimeLabel);
            if (flags.HasFlag(NoteFlags.Firework) && !CarrierEditing.IsTouch(kind)) losses.Add(Tr("烟花"));
            if (flags.HasFlag(NoteFlags.Star)) losses.Add(LocalizedAlpha("星形 Tap","Star Tap","星形 Tap"));
            if (note.Decoration!.Radius > 0) losses.Add(LocalizedAlpha("半径","Radius","半径"));
            if (losses.Count > 0 && await Dialog(note.Kind + " → " + kind,
                [Label(LocalizedAlpha("转换后将移除","Will remove","変換で削除") + "  ·  " + string.Join(" / ",losses))],
                Tr("取消"),Tr("确定")) != 2) return;
            if (!ReferenceEquals(note,Selection.FirstOrDefault())) return;
            edit(next);
            _carrierKind = kind;
        })));
        AlphaHoldLength(note,edit);
    }

    private void DrawCarrierDraft(Ink d, SKPoint from, SKPoint to, bool valid)
    {
        if (_carrierKind == SimaiNoteKind.Hold)
        {
            var tail = from + new SKPoint(0,70);
            if (valid)
            {
                var delta = _draftPoints[Math.Min(6,_draftPoints.Length-1)] - from;
                if (delta.Length > .01f) tail = from - new SKPoint(delta.X*70/delta.Length,delta.Y*70/delta.Length);
            }
            Playfield.DrawHold(d,_art,NoteFlags.None,false,0,from,tail,85,1,false,.75f);
        }
        else if (CarrierEditing.IsTouch(_carrierKind))
            Playfield.TouchIcon(d,_art,from,_carrierKind == SimaiNoteKind.TouchHold,false,.7f,.85f);
        else if (!Playfield.Sprite(d,_art,"tap",from,.77f,opacity:.85f))
            d.Ring(from,38,Playfield.Ice,6);
        if (valid) DrawShapeEndpoints(d,_draftPoints,15,Playfield.Ice);
        else if ((to - from).Length > 1) d.Ring(to,30,0xFF8084u,5);
    }
}
