// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed class Chain(Beat beat, string shape, decimal length, decimal wait)
    {
        public readonly Beat Beat = beat;
        public int Head, Hover, Turn;
        public string Shape = shape;
        public NoteFlags Flags;
        public readonly List<(string Path, Beat Length)> Steps = [];
        public readonly List<SKPoint[]> Routes = [];
        public int LastKey => Steps.Count == 0 ? Head : Steps[^1].Path[^1] - '0';
        public bool Shared;
        public readonly TextBox Length = new() { Text = Num(length) };
        public readonly TextBox Wait = new() { Text = Num(wait) };
        public readonly TextBlock Preview = Label("", 13, "#8EEBFA");
        public Button Done = null!, Undo = null!;
    }

    private Chain? _chain;

    private void StartChain()
    {
        if (_chain != null) return;
        BeforeEdit();
        SetTool(Tool.Slide);
        _chain = new(CursorBeat, _shape == "w" ? "-" : _shape, _length, _wait);
        var draft = _chain;
        draft.Length.TextChanged += (_, _) => { if (_chain == draft) UpdateChain(draft); };
        draft.Wait.TextChanged += (_, _) => { if (_chain == draft) UpdateChain(draft); };
        ToolLabel.Text = "◎   连续星星";
        RefreshInspector();
        Info("点击起点和各段终点　·　右键撤回一段　·　Enter 确认　·　Esc 取消");
    }

    private void ChainPanel(Chain chain)
    {
        var shapes = Enumerable.Range(0, Notation.Shapes.Length).Where(i => Notation.Shapes[i] != "w").ToArray();
        var path = Choice(shapes.Select(i => ShapeNames[i]).ToArray(), Array.FindIndex(shapes, i => Notation.Shapes[i] == chain.Shape));
        var turn = Choice(["自动", "1", "2", "3", "4", "5", "6", "7", "8"], chain.Turn);
        var turnRow = RowOf("V 折点", turn);
        turnRow.IsVisible = chain.Shape == "V";
        path.SelectionChanged += (_, _) =>
        {
            if (path.SelectedIndex < 0) return;
            chain.Shape = Notation.Shapes[shapes[path.SelectedIndex]];
            turnRow.IsVisible = chain.Shape == "V";
            Field.InvalidateVisual();
        };
        turn.SelectionChanged += (_, _) => chain.Turn = turn.SelectedIndex;
        var mode = Choice(["逐段计时", "共用总时长"], chain.Shared ? 1 : 0);
        var caption = Label(chain.Shared ? "总时长 / 拍" : "下一段 / 拍", 12);
        mode.SelectionChanged += (_, _) =>
        {
            chain.Shared = mode.SelectedIndex == 1;
            caption.Text = chain.Shared ? "总时长 / 拍" : "下一段 / 拍";
            UpdateChain(chain);
        };
        chain.Done = Btn("完成  Enter", FinishChain, true);
        chain.Undo = Btn("撤回末段", UndoChain);
        Add(Heading("连续星星"), RowOf("下一段", path), turnRow, RowOf("计时", mode),
            RowOf("等待 / 拍", chain.Wait), Pair(caption, chain.Length, "72,*"),
            chain.Preview, Label("右键撤回末段，Esc 取消。", 12),
            Pair(chain.Undo, Btn("取消", CancelGesture)), chain.Done);
        UpdateChain(chain);
    }

    private void UpdateChain(Chain chain)
    {
        chain.Done.IsEnabled = chain.Steps.Count > 0;
        chain.Undo.IsEnabled = chain.Head != 0;
        if (chain.Head == 0) chain.Preview.Text = "请选择起点";
        else if (chain.Steps.Count == 0) chain.Preview.Text = $"从 {chain.Head} 号键出发，选择终点";
        else
        {
            try { chain.Preview.Text = $"{chain.Steps.Count} 段　{ChainToken(chain)}"; }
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
        decimal wait = Number(chain.Wait.Text);
        if (wait is < 0 or > 1000) throw new ArgumentException("等待时间应在 0 到 1000 拍之间。");
        return SlideEditing.Compose(chain.Head, chain.Flags, chain.Steps,
            wait == 1 ? null : wait * 60 / Chart.Tempo.BpmAt(chain.Beat),
            chain.Shared ? Notation.Beats(Number(chain.Length.Text)) : null);
    }

    private void AddChainStep(Chain chain, int from, int to, bool drag, NoteFlags flags)
    {
        if (chain.Head == 0)
        {
            chain.Head = from;
            chain.Flags = flags;
            UpdateChain(chain);
            if (!drag) return;
        }
        if (drag && from != chain.LastKey)
            throw new ArgumentException($"请从 {chain.LastKey} 号键拖出，或直接点击下一个终点。");
        string path = Notation.Path(chain.LastKey, chain.Shape, to, chain.Turn);
        var length = Notation.Beats(Number(chain.Length.Text));
        if (length.CompareTo(default) <= 0) throw new ArgumentException("时长必须大于零。");
        chain.Routes.Add(Route(chain.LastKey, path));
        chain.Steps.Add((path, length));
        chain.Hover = 0;
        UpdateChain(chain);
        Info($"已画 {chain.Steps.Count} 段　·　从 {chain.LastKey} 号键继续　·　Enter 确认　·　右键撤回");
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
        Info("已撤回　·　继续绘制或按 Esc 取消");
    }

    private void FinishChain()
    {
        if (_chain is not { } chain) return;
        string token = ChainToken(chain);
        Change([], [new(chain.Beat, token)], $"绘制连续星星，共 {chain.Steps.Count} 段");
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
        for (int k = 1; k <= 8; k++)
        {
            var pad = Key(k, 534);
            d.Ring(pad, 24, 0x1B2B35);
            d.Label(k.ToString(), pad, 32, k == chain.LastKey ? Playfield.Mint : 0xD3E6F4);
        }
        int start = chain.LastKey;
        if (start == 0 && _gesture is { OnField: true } g) start = KeyAt(Local(g.From));
        if (start == 0) return;
        foreach (var route in chain.Routes) Paint(route, 0x258CB5);
        if (chain.Hover != 0)
        {
            try
            {
                var path = Notation.Path(start, chain.Shape, chain.Hover, chain.Turn);
                Paint(Route(start, path), Playfield.Mint);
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
