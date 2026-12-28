// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private static string[] AlphaPositions => [..Enumerable.Range(1, 8).Select(i => i.ToString()),
        ..Enumerable.Range(1, 8).Select(i => i + "d"), ..FieldGeometry.Zones];
    private string? AlphaRoot => _session?.RootDirectory ?? _archiveRoot ?? Path.GetDirectoryName(_openedSource);
    private TextBox AlphaInput(string label, string initial, Action<string> update, bool step = false)
    {
        var box = Input(label, initial, step);
        long revision = _editor.Revision;
        bool applying = false;
        void Commit()
        {
            var text = box.Text ?? "";
            if (_sync || applying || text == initial || revision != _editor.Revision || !Doc.MajdataAlpha) return;
            applying = true;
            try { update(text); initial = text; }
            catch (Exception ex) { box.BorderBrush = Palette.Warning; ToolTip.SetTip(box, ex.Message); Error(ex.Message); }
            finally { applying = false; }
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            if (e.Key == Key.Escape) { box.Text = initial; Field.Focus(); e.Handled = true; }
        };
        box.LostFocus += (_, _) => Commit();
        if (step) box.TextChanging += (_, _) => { if (_stepping) Commit(); };
        return box;
    }
    private ComboBox AlphaChoice(string[] choices, string current, Action<string> apply)
    {
        if (!choices.Contains(current)) choices = [current, ..choices];
        var box = Choice(choices.Select(OptionName).ToArray(), Array.IndexOf(choices, current));
        long revision = _editor.Revision;
        box.SelectionChanged += (_, _) =>
        {
            if (_sync || box.SelectedIndex < 0 || !Doc.MajdataAlpha || revision != _editor.Revision) return;
            string val = choices[box.SelectedIndex];
            if (val == current) return;
            try { apply(val); current = val; }
            catch (Exception ex) { box.SelectedIndex = Array.IndexOf(choices, current); Error(ex.Message); }
        };
        return box;
    }
    private void StreamChoice(int index, Action<int> apply)
    {
        if (Chart.Layers.Count == 0) return;
        var streams = _streamNames.Length == Chart.Layers.Count + 1 ? _streamNames
            : [MainStreamLabel, ..Enumerable.Range(1, Chart.Layers.Count).Select(i => "@ " + i)];
        Add(RowOf(LocalizedAlpha("音符流", "Stream", "ストリーム"), AlphaChoice(streams, streams[index], v => apply(Array.IndexOf(streams, v)))));
    }
    private void ColorButtons(Action<string> change)
    {
        var palette = new Avalonia.Controls.Primitives.UniformGrid { Rows = 1 };
        foreach (var rgb in new[] { "FF6878", "FFA048", "FFE16A", "79DF9D", "00BBFF", "9475FF", "EF92DE", "FFFFFF" })
        {
            var button = Btn("", () => change(rgb));
            button.Content = new Border { Background = SolidColorBrush.Parse("#" + rgb), Width = 16, Height = 16, CornerRadius = new(8) };
            button.Padding = new(1);
            button.Classes.Add("flat");
            ToolTip.SetTip(button, "#" + rgb);
            palette.Children.Add(button);
        }
        Add(palette);
    }

    private void AlphaFile(string value, string[] types, Action<string> set)
    {
        Add(Btn(Tr("选择文件…"), () => Run(async () =>
        {
            var document = Doc;
            var root = AlphaRoot ?? throw new InvalidOperationException(LocalizedAlpha("请先保存工程。", "Save the project first.", "先に保存してください。"));
            var file = await ChooseFile(Tr("选择文件…"), types);
            if (file == null || document != Doc) return;
            var relative = await AlphaAssets.ImportAsync(root, file);
            if (document == Doc && root == AlphaRoot) set(relative);
        })));
    }

    private void AlphaNotePanel(SimaiNote n)
    {
        var info = n.Decoration!;
        void Edit(string token)
        {
            if (token != n.Token && ReferenceEquals(Selection.FirstOrDefault(), n))
                Change([n], [n.At(token)], Tr("修改属性"));
        }
        string token = n.Token;
        string pos = Notation.Zone(n);
        var flags = Notation.Flags(token);
        Add(Pair(Label(n.Carrier ? AlphaToolLabel("Carrier") : n.Kind.ToString(), 15, Palette.Text),
            Btn("AlphaSimai ↗", () => RevealAlpha(n.Span))));
        Add(MarkerButtons(n));
        Button Flag(string name, char flag, bool on) => Btn(name, () => Edit(AlphaNotation.ToggleHead(token, flag)), on);
        Add(Pair(Flag(OptionName("mine"), 'm', n.Mine), n.Kind == SimaiNoteKind.Tap
            ? Flag("★ " + Tr("星星"), '$', flags.HasFlag(NoteFlags.Star))
            : Notation.IsSlide(n) ? Btn(LocalizedAlpha("无头", "Headless", "始点なし"), () => Flags(NoteFlags.Headless), flags.HasFlag(NoteFlags.Headless))
            : Btn(Tr("定位到正文"), () => RevealAlpha(n.Span))));
        if (n.Kind == SimaiNoteKind.Tap) Add(Flag(Tr("烟花"), 'f', flags.HasFlag(NoteFlags.Firework)));
        StreamChoice(n.Stream, stream => Change([n], [n.Position() with { Stream = stream }], Tr("移动选区")));
        Add(RowOf(Tr("位置"), AlphaChoice(AlphaPositions, pos, v => Edit(v + token[pos.Length..]))));
        AlphaInput(Tr("拍位"), Num(n.SlotBeat.ToDecimal()), v =>
            MoveNotes([n], [n.Position() with { Beat = Notation.Beats(Number(v)) }], Tr("移动选区")), true);
        decimal bpm = Chart.Layer(n.Stream).Tempo.BpmAt(ChartEdit.LocalBeat(Chart, n.Stream, n.SlotBeat));
        if (n.HoldLength is { } hold && NoteExpressionParser.TryParse(token, out var expr, out _))
        {
            AlphaInput(Tr("时长"), Num(hold.Seconds * bpm / 60), value =>
            {
                string length = Notation.Length(Notation.Beats(Number(value)));
                int idx = expr.duration == "" ? token.Length : token.IndexOf(expr.duration, StringComparison.Ordinal);
                Edit(token.Remove(idx, expr.duration.Length).Insert(idx, length));
            }, true);
        }
        if (n.Carrier || n.Branches.Count > 0) AlphaPathPanel(n, Edit);
        Add(Heading(AlphaLaneName(StyleLane)));
        if (n.Kind == SimaiNoteKind.Touch && !pos.StartsWith('C') && !n.Carrier)
        {
            var radius = System.Text.RegularExpressions.Regex.Match(token, @"~\[([0-9.]+)\]").Groups[1].Value;
            AlphaInput(LocalizedAlpha("半径", "Radius", "半径"), radius, value => Edit(AlphaNotation.Attachment(token, radius, value)));
        }
        void Skin(string path) => Edit(AlphaNotation.Attachment(token, info.Skin, path));
        AlphaInput(Tr("图片"), info.Skin, Skin);
        AlphaFile(info.Skin, [".png", ".jpg", ".jpeg", ".bmp", ".webp"], Skin);
        string type = AlphaArguments.Target(n);
        string Target(string command, string value) => $"<{command}*{type}={value}>";
        void Style(string name, string value) => InsertAlphaCommand(Target(name, value), n.SlotBeat, n.Stream);
        Add(Label(LocalizedAlpha("从本拍起", "From this beat", "この拍から") + "  ·  " + OptionName(type), 12, Palette.Muted));
        ColorButtons(color => Style("COLOR", color));
        Add(Pair(Btn(CueName("ALPHA"), () => Style("ALPHA", "0.5")), Btn(CueName("SIZE"), () => Style("SIZE", "1.2"))),
            Pair(Btn(CueName("FAKE"), () => Style("FAKE", n.IsFakeHead ? "False" : "True"), n.IsFakeHead),
                Btn(CueName("COLOR") + " ↺", () => Style("COLOR", "NULL"))));
        Add(Btn(Tr("插入演出指令"), () => OpenAlphaTools(null, n.SlotBeat, Inspector, n.Stream)));
    }

    private void AlphaPathPanel(SimaiNote note, Action<string> edit)
    {
        string token = note.Token;
        int index = 0;
        foreach (var part in AlphaNotation.Steps(note))
        {
            var step = part.Data;
            Add(Heading($"{(note.Carrier ? AlphaToolLabel("Carrier") : "Slide")} {part.Branch + 1}    ·    {++index}"));
            string[] shapes = [..Notation.Shapes, "rp", "rq", "P", "Q", ">>", "<<", ">>>", "<<<", "SC"];
            Add(Pair(AlphaChoice(shapes, step.Shape, s => edit(part.Rewrite(token, shape:s))),
                AlphaChoice(AlphaPositions, step.End, pos => edit(part.Rewrite(token, end:pos)))));
            if (step.Shape is "V" or "P" or "Q")
                Add(RowOf(Tr("折点"), AlphaChoice(step.Shape == "V" ? AlphaPositions : ["0", "9", ..AlphaPositions],
                    step.Via, s => edit(part.Rewrite(token, via:s)))));
            if (step.Shape == "SC" && SlideCodeParser.TryParse(step.Code, out var path, out _))
            {
                var nodes = path.instructions.Skip(1).SkipLast(1).Select(i => i.command == SlideCodeCommand.C
                    ? "C" : i.command.ToString() + i.parameter).ToList();
                void Replace(List<string> values) => edit(part.Rewrite(token, nodes:string.Concat(values)));
                string[] options = ["C", ..new[] { "A","B","P","Q" }.SelectMany(s =>
                    Enumerable.Range(s is "P" or "Q" ? 0 : 1, s is "P" or "Q" ? 10 : 8).Select(i => s+i))];
                for (int i = 0; i < nodes.Count; i++)
                {
                    int at = i;
                    var choice = AlphaChoice(options, nodes[i], v => { var next = nodes.ToList(); next[at] = v; Replace(next); });
                    Add(Pair(choice, Pair(Btn("+", () => { var next = nodes.ToList(); next.Insert(at, "C"); Replace(next); }),
                        Btn("−", () => Replace(nodes.Where((_, j) => j != at).ToList()))), "*,72"));
                }
                Add(Btn("＋ SlideCode", () => Replace([..nodes,"C"])));
            }
            if (step.Duration != "")
            {
                var branch = note.Decoration?.Carrier ?? note.Branches[part.Branch];
                var timing = branch.Segments.First(t => t.Steps.Any(s => ReferenceEquals(s, step)));
                bool first = !note.Carrier && timing == branch.Segments[0];
                if (first)
                    AlphaInput(Tr("等待") + " (s)", Num(branch.WaitSeconds), v =>
                        edit(part.Rewrite(token, time:"[" + Num(Number(v)) + "##" + Num(timing.Duration.Seconds) + "]")), true);
                AlphaInput(Tr("时长") + " (s)", Num(timing.Duration.Seconds), v =>
                    edit(part.Rewrite(token, time:"[" + (first ? Num(branch.WaitSeconds) + "##" : "#") + Num(Number(v)) + "]")), true);
                AlphaInput("Simai", step.Duration[1..^1], v => edit(part.Rewrite(token, time:"[" + v + "]")));
                var m = step.Modifiers;
                Button Toggle(char f, string title) => Btn(title, () => edit(part.Rewrite(token,
                    modifiers:m.Contains(f) ? m.Replace(f.ToString(), "") : m + f)), m.Contains(f));
                if (!note.Carrier) Add(Pair(Toggle('m', "Mine"), Toggle('b', Tr("星星绝赞"))));
            }
            if (!note.Carrier)
            {
                void Image(string path) => edit(part.Rewrite(token, skin:path));
                AlphaInput(Tr("图片"), step.Skin, Image);
                AlphaFile(step.Skin, [".png", ".jpg", ".jpeg", ".bmp", ".webp"], Image);
            }
        }
    }
}
