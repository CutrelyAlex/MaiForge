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
    private void StreamChoice(int index, Action<int> apply, Beat? beat = null)
    {
        if (Chart.Layers.Count == 0 || index >= _streamStarts.Length) return;
        Button button = null!;
        button = Btn(StreamCaption(index) + "  ▾", () =>
            OpenStreamPicker(button, beat ?? CursorBeat, index, apply, beat == null));
        Add(RowOf(LocalizedAlpha("音符流", "Stream", "ストリーム"), button));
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
            LocateSource(n.Span)));
        Add(MarkerButtons(n));
        Button Flag(string name, char flag, bool on) => Btn(name, () => Edit(AlphaNotation.ToggleHead(token, flag)), on);
        var mine = Flag(OptionName("mine"), 'm', n.Mine);
        if (n.Kind == SimaiNoteKind.Tap)
            Add(Pair(mine, Flag("★ " + Tr("星星"), '$', flags.HasFlag(NoteFlags.Star))));
        else if (Notation.IsSlide(n))
            Add(Pair(mine, Btn(LocalizedAlpha("无头", "Headless", "始点なし"),
                () => Flags(NoteFlags.Headless), flags.HasFlag(NoteFlags.Headless))));
        else Add(mine);
        if (n.Kind == SimaiNoteKind.Tap) Add(Flag(Tr("烟花"), 'f', flags.HasFlag(NoteFlags.Firework)));
        StreamChoice(n.Stream, stream => Change([n], [n.Position() with { Stream = stream }], Tr("移动选区")), n.Beat);
        Add(PositionGrid(pos, true, v => Edit(v + token[pos.Length..])));
        AlphaInput(Tr("拍位"), Num(n.SlotBeat.ToDecimal()), v =>
            MoveNotes([n], [n.Position() with { Beat = Notation.Beats(Number(v)) }], Tr("移动选区")), true);
        AlphaHoldLength(n,Edit);
        AlphaAppearance(n,Edit);
    }

    private void AlphaHoldLength(SimaiNote n, Action<string> edit)
    {
        if (n.HoldLength is not { } hold || !NoteExpressionParser.TryParse(n.Token,out var expr,out _)) return;
        decimal bpm = Chart.Layer(n.Stream).Tempo.BpmAt(ChartEdit.LocalBeat(Chart,n.Stream,n.SlotBeat));
        Add(RowOf(Tr("时长"),TimeField(hold.Seconds,bpm,(seconds,unit) =>
        {
            string length = unit ? "[#" + Num(seconds) + "]" : Notation.Length(Notation.Beats(seconds * bpm/60));
            int idx = expr.duration == "" ? n.Token.Length : n.Token.IndexOf(expr.duration,StringComparison.Ordinal);
            edit(n.Token.Remove(idx,expr.duration.Length).Insert(idx,length));
        })));
    }

    private void AlphaAppearance(SimaiNote n, Action<string> Edit)
    {
        var info = n.Decoration!;
        string token = n.Token, pos = Notation.Zone(n);
        Add(Heading(AlphaLaneName(StyleLane)));
        if (n.Kind == SimaiNoteKind.Touch && !pos.StartsWith('C') && !n.Carrier)
        {
            var radius = System.Text.RegularExpressions.Regex.Match(token, @"~\[([0-9.]+)\]").Groups[1].Value;
            AlphaInput(LocalizedAlpha("半径", "Radius", "半径"), radius, value => Edit(AlphaNotation.Attachment(token, radius, value)));
        }
        void Skin(string path) => Edit(AlphaNotation.Attachment(token, info.Skin, path));
        AlphaInput(Tr("图片"), info.Skin, Skin);
        AlphaFile(info.Skin, [".png", ".jpg", ".jpeg"], Skin);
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

}
