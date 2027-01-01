// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed class Chain(Beat beat, string shape, Beat length, Beat wait)
    {
        public readonly Beat Beat = beat;
        public int Head, Hover, Turn;
        public string Shape = shape;
        public NoteFlags Flags;
        public readonly List<(string Path, Beat Length)> Steps = [];
        public readonly List<SKPoint[]> Routes = [];
        public (int Start, string Path, SKPoint[] Points)? HoverRoute;
        public int LastKey => Steps.Count == 0 ? Head : Steps[^1].Path[^1] - '0';
        public bool Shared;
        public Beat Length = length, Wait = wait;
        public TextBlock Preview = Label("", 13, Palette.Aqua);
        public Button Done = null!, Undo = null!;
    }

    private Chain? _chain;

    private void StartChain()
    {
        if (_chain != null) return;
        BeforeEdit();
        SetTool(Tool.Slide);
        _chain = new(CursorBeat, _shape == "w" ? "-" : _shape, _length, _wait);
        RefreshPlacementHover();
        ToolLabel.Text = Tr("连续星星");
        RefreshInspector();
        Info(Tr("点击起点和各段终点　·　右键撤回一段　·　Enter 确认　·　Esc 取消"));
    }

    private void ChainPanel(Chain chain)
    {
        decimal bpm = WriteBpm(chain.Beat);
        var shapes = Notation.Shapes.Where(s => s != "w").ToArray();
        var path = Choice(shapes.Select(ShapeTitle).ToArray(), Array.IndexOf(shapes, chain.Shape));
        WireShapePreview(path, shapes, (shape, _) =>
        {
            // The next endpoint is still open. Show a legal example without adding a step.
            int start = chain.LastKey == 0 ? _key : chain.LastKey;
            int end = Notation.Wrap(start + (shape is "^" or "v" ? 3 : 4));
            return KeyPreview(start, Notation.Path(start, shape, end, chain.Turn));
        });
        var turn = Choice([Tr("自动"), "1", "2", "3", "4", "5", "6", "7", "8"], chain.Turn);
        var turnRow = RowOf(Tr("V 折点"), turn);
        turnRow.IsVisible = chain.Shape == "V";
        path.SelectionChanged += (_, _) =>
        {
            if (path.SelectedIndex < 0) return;
            chain.Shape = shapes[path.SelectedIndex];
            turnRow.IsVisible = chain.Shape == "V";
            Field.InvalidateVisual();
        };
        turn.SelectionChanged += (_, _) => chain.Turn = turn.SelectedIndex;
        var mode = Choice([Tr("逐段计时"), Tr("共用总时长")], chain.Shared ? 1 : 0);
        string Caption() => chain.Shared ? LocalizedAlpha("总时长","Total","合計") : Tr("下一段");
        var caption = Label(Caption(), 12);
        mode.SelectionChanged += (_, _) =>
        {
            chain.Shared = mode.SelectedIndex == 1;
            caption.Text = Caption();
            UpdateChain(chain);
        };
        chain.Done = Btn(Tr("完成  Enter"), FinishChain, true);
        chain.Undo = Btn(Tr("撤回末段"), UndoChain);
        Add(Heading(Tr("连续星星")), RowOf(Tr("下一段"), path), turnRow, RowOf(Tr("计时"), mode),
            RowOf(Tr("等待"), TimeField(BeatLength(chain.Wait,bpm),bpm,t => { chain.Wait = t.Beats; UpdateChain(chain); })),
            Pair(caption,TimeField(BeatLength(chain.Length,bpm),bpm,t => { chain.Length = t.Beats; UpdateChain(chain); },false),"72,*"),
            chain.Preview, Label(Tr("按住 D 手绘，右键撤回末段。"), 12),
            Pair(chain.Undo, Btn(Tr("取消"), CancelGesture)), chain.Done);
        UpdateChain(chain);
    }

    private void UpdateChain(Chain chain)
    {
        chain.Done.IsEnabled = chain.Steps.Count > 0;
        chain.Undo.IsEnabled = chain.Head != 0;
        if (chain.Head == 0) chain.Preview.Text = Tr("请选择起点");
        else if (chain.Steps.Count == 0) chain.Preview.Text = Fmt($"从 {chain.Head} 号键出发，选择终点");
        else
        {
            try { chain.Preview.Text = Fmt($"{chain.Steps.Count} 段　{ChainToken(chain)}"); }
            catch (Exception e) when (e is ArgumentException or FormatException)
            {
                chain.Preview.Text = e.Message;
                chain.Done.IsEnabled = false;
            }
        }
        Field.InvalidateVisual();
    }

    private string ChainToken(Chain chain)
    {
        decimal wait = chain.Wait.ToDecimal();
        if (wait is < 0 or > 1000) throw new ArgumentException(Tr("等待时间应在 0 到 1000 拍之间。"));
        return SlideEditing.Compose(chain.Head, chain.Flags, chain.Steps,
            wait == 1 ? null : wait * 60 / WriteBpm(chain.Beat),
            chain.Shared ? chain.Length : null);
    }

    private void AddChainStep(Chain chain, int from, int to, bool drag, NoteFlags flags, string? drawnPath = null)
    {
        if (chain.Head == 0)
        {
            chain.Head = from;
            chain.Flags = flags;
            UpdateChain(chain);
            if (!drag) return;
        }
        if (drag && from != chain.LastKey)
            throw new ArgumentException(Fmt($"请从 {chain.LastKey} 号键拖出，或直接点击下一个终点。"));
        string path = drawnPath ?? Notation.Path(chain.LastKey, chain.Shape, to, chain.Turn);
        var length = chain.Length;
        if (length.CompareTo(default) <= 0) throw new ArgumentException(Tr("时长必须大于零。"));
        chain.Routes.Add(KeyPreview(chain.LastKey, path));
        chain.Steps.Add((path, length));
        chain.Hover = 0;
        UpdateChain(chain);
        Info(Fmt($"已画 {chain.Steps.Count} 段　·　从 {chain.LastKey} 号键继续　·　Enter 确认　·　右键撤回"));
    }

    private void UndoChain()
    {
        if (_chain is not { } chain) return;
        if (chain.Steps.Count > 0)
        {
            chain.Steps.RemoveAt(chain.Steps.Count - 1);
            chain.Routes.RemoveAt(chain.Routes.Count - 1);
        }
        else chain.Head = 0;
        chain.Hover = 0;
        UpdateChain(chain);
        Info(Tr("已撤回　·　继续绘制或按 Esc 取消"));
    }

    private void FinishChain()
    {
        if (_chain is not { } chain) return;
        string token = ChainToken(chain);
        PlaceSlide(new(chain.Beat, token, Stream: WriteLayer), Fmt($"绘制连续星星，共 {chain.Steps.Count} 段"));
        SetTool(Tool.Select);
        Seek(At(_advance ? chain.Beat + Step : chain.Beat));
    }

    private void DrawChain(Ink d, Chain chain)
    {
        void Paint(SKPoint[] route, uint color)
        {
            using var path = new SKPath();
            path.AddPoly(route, false);
            d.C.DrawPath(path, d.Color(0xCB112936, 38));
            d.C.DrawPath(path, d.Color(color, 22));
            for (int i = 8; i < route.Length - 4; i += 14)
            {
                var delta = route[i] - route[i - 2];
                float angle = (float)(Math.Atan2(delta.Y, delta.X) * 180 / Math.PI) + 180;
                Playfield.Sprite(d, _art, "slide", route[i], .68f, angle);
            }
        }
        int start = chain.LastKey;
        if (start == 0 && _gesture is { OnField: true } g) start = KeyAt(Local(g.From));
        if (start == 0) return;
        foreach (var route in chain.Routes) Paint(route, 0x258CB5);
        if (_shapePreview == null && chain.Hover != 0 && _gesture is not { Mode: Drag.Draw })
        {
            try
            {
                var path = Notation.Path(start, chain.Shape, chain.Hover, chain.Turn);
                if (chain.HoverRoute is not { } hover || hover.Start != start || hover.Path != path)
                    chain.HoverRoute = (start, path, KeyPreview(start, path));
                Paint(chain.HoverRoute.Value.Points, Playfield.Mint);
            }
            catch (ArgumentException) { d.Ring(Key(chain.Hover), 43, Playfield.Coral, 6); }
        }
        foreach (var route in chain.Routes)
        {
            d.Ring(route[^1], 21, 0x162938);
            d.Ring(route[^1], 21, Playfield.Ice, 5);
        }
        Playfield.Star(d, Key(chain.Head == 0 ? start : chain.Head), 48,
            chain.Flags.HasFlag(NoteFlags.Break) ? Playfield.Coral : Playfield.Ice);
        d.Ring(Key(start), 57, Playfield.Mint, 5);
    }
}
