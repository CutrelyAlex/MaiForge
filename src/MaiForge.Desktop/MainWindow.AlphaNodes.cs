// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Input;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed record CodeHandle(SimaiNote Note, AlphaNotation.Step Step, string[] Nodes, int Index, SKPoint At)
    {
        public string Value => Nodes[Index];
        private string? _next;
        public string? Token { get; private set; }
        public SKPoint[]? Preview { get; private set; }
        public SKPoint Position { get; private set; } = At;
        public string Caption => _next ?? Value;

        public void Move(SKPoint point)
        {
            string next = Value[0] is 'P' or 'Q'
                ? Value[..1] + (point.Length >= 375 ? 9 : point.Length < 100 ? 0 : DKeyAt(point))
                : NodeAt(point);
            if ((point - At).Length < 32) next = Value;
            if (next == _next) return;
            _next = next;
            Token = null;
            Preview = null;
            Position = At;
            if (next == Value) return;
            string nodes = string.Concat(Nodes.Select((node, i) => i == Index ? next : node));
            string expression = Step.Data.Start + nodes + "K" + Step.Data.End;
            Preview = AlphaPreview(expression);
            if (Preview.Length < 2 || !SlideCodeParser.TryParse(expression, out var code, out _))
            {
                Position = point;
                return;
            }
            Position = HandlePosition(code.instructions[Index + 1]);
            Token = Step.Rewrite(Note.Token, nodes: nodes);
        }
    }

    private SimaiNote? _handleNote;
    private CodeHandle[] _codeHandles = [];
    private SKPoint[][] _selectedCodePaths = [];
    private static string NodeAt(SKPoint point) => point.Length < 100 ? "C" : (point.Length > 330 ? "A" : "B") + KeyAt(point);

    private static SKPoint HandlePosition(SlideCodeInstruction instruction)
    {
        var p = SlideCodePathGeometry.Handle(instruction);
        return new(p.X * 100, -p.Y * 100);
    }

    private CodeHandle[] ActiveCodeHandles()
    {
        if (!Doc.MajdataAlpha || _preview || _transport.Running || _pendingText || _tool != Tool.Select ||
            _alphaTool != null || Selection.Length != 1 || Hidden(Selection[0]) || Locked(Selection[0])) return [];
        var note = Selection[0];
        if (ReferenceEquals(note, _handleNote)) return _codeHandles;
        _handleNote = note;
        _codeHandles = [];
        if (!note.Token.Contains('K') || !note.Carrier && note.Branches.Count == 0) return [];
        List<CodeHandle> handles = [];
        List<SKPoint[]> paths = [];
        foreach (var step in AlphaNotation.Steps(note))
        {
            if (step.Data.Shape != "SC" || !SlideCodeParser.TryParse(step.Data.Code, out var path, out _)) continue;
            paths.Add(AlphaPreview(step.Data.Code));
            var inner = path.instructions.Skip(1).SkipLast(1).ToArray();
            var nodes = inner.Select(i => i.command == SlideCodeCommand.C ? "C" : i.command.ToString() + i.parameter).ToArray();
            for (int i = 0; i < inner.Length; i++)
                handles.Add(new(note, step, nodes, i, HandlePosition(inner[i])));
        }
        _selectedCodePaths = paths.ToArray();
        return _codeHandles = handles.ToArray();
    }

    private bool BeginNodeMove(StudioCanvas surface, Point at, PointerPressedEventArgs e)
    {
        if (_gesture != null || e.KeyModifiers != KeyModifiers.None) return false;
        var handles = ActiveCodeHandles();
        if (handles.Length == 0) return false;
        var pos = Local(at);
        var hit = handles.MinBy(h => (h.At - pos).Length);
        if (hit == null || (hit.At - pos).Length > 48) return false;
        BeforeEdit();
        hit.Move(hit.At);
        _gesture = new Gesture(Drag.AlphaNode, true, at, e.KeyModifiers, NoteFlags.None, null, _origin,
            _editor.Revision, e.Pointer, false) { Handle = hit };
        e.Pointer.Capture(surface);
        Field.InvalidateVisual();
        return true;
    }

    private void CommitCodeHandle(CodeHandle handle, SKPoint point)
    {
        if (!ActiveCodeHandles().Contains(handle)) return;
        handle.Move(point);
        if (handle.Token != null)
            Change([handle.Note], [handle.Note.At(handle.Token)], LocalizedAlpha("移动 SlideCode 节点", "Move SlideCode node", "SlideCode ノードを移動"));
        else if (handle.Preview != null)
            Info(LocalizedAlpha("该位置无法连接，已保留原轨迹。", "No valid connection. Path unchanged.", "接続できないため軌道を保持しました。"));
    }

    private static void DrawAlphaPath(Ink d, SKPoint[] points, uint color = 0xC086DAFE)
    {
        if (points.Length < 2) return;
        using var path = new SKPath();
        path.AddPoly(points, false);
        d.C.DrawPath(path, d.Color(color, 7));
    }

    private void DrawCodeHandles(Ink d, CodeHandle[] handles, Gesture? gesture)
    {
        var active = gesture?.Handle;
        foreach (var path in _selectedCodePaths) DrawAlphaPath(d, path, active == null ? 0x9A86DAFEu : 0x5086DAFEu);
        if (active != null)
        {
            active.Move(Local(gesture!.To));
            if (active.Preview is { } points) DrawAlphaPath(d, points);
        }
        foreach (var handle in handles)
        {
            bool moving = ReferenceEquals(handle, active);
            var at = moving ? handle.Position : handle.At;
            uint color = moving ? handle.Preview is { Length: 0 } ? 0xFF8084u : Playfield.Ice : 0xFFD28Au;
            d.Ring(at, 31, 0xEB1F2430);
            d.Ring(at, 31, color, 4);
            d.Label(moving ? handle.Caption : handle.Value, at, 27, color);
        }
    }
}
