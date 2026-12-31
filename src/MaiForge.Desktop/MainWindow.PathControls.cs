// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;
using static MaiForge.Core.Messages;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private void SegmentLinks(SlideStructure model, int at, Action<string,int> change)
    {
        int first = model.First(at);
        string Id(int i) => i < 0 ? LocalizedAlpha("星头","Head","始点") :
            $"{i + 1:00}  {model.Parts[i].Data.Start}→{model.Parts[i].Data.End}";
        // A star can only share the head. The branch reference orders siblings,
        // the predecessor selector moves a suffix to a different free tip.
        var roots = Enumerable.Range(0,model.Count).Where(i => model.First(i) == i).ToArray();
        var heads = SelectOption(roots.Select(Id).ToArray(), Array.IndexOf(roots, first), index =>
        {
            int other = roots[index];
            int lo = Math.Min(first, other), hi = Math.Max(first, other);
            var parts = model.Parts;
            string text = model.Token;
            int a = parts[lo].Offset, b = parts[model.Last(lo)].Offset + parts[model.Last(lo)].Length;
            int c = parts[hi].Offset, e = parts[model.Last(hi)].Offset + parts[model.Last(hi)].Length;
            string next = text[..a] + text[c..e] + text[b..c] + text[a..b] + text[e..];
            int selected = first == hi ? lo + at - first : model.Last(hi) - model.Last(lo) + at;
            change(next,selected);
        });
        heads.IsEnabled = roots.Length > 1;
        ToolTip.SetTip(heads,LocalizedAlpha("共用同一星头。选择另一分支可交换顺序。","Shared head. Select another branch to swap order.","同じ始点の分岐を入れ替えます。"));
        var parents = new List<int> { at == first ? -1 : at-1 };
        if (!model.Shared(at))
        {
            if (at != first) parents.Add(-1);
            foreach (var root in roots)
            {
                int parent = model.Last(root);
                if (root == first || model.Shared(root)) continue;
                try { model.Attach(at,parent); parents.Add(parent); }
                catch (ArgumentException) { }
            }
        }
        var prev = SelectOption(parents.Select(Id).ToArray(), 0, k =>
        {
            int p = parents[k];
            int size = model.Last(at) - at + 1;
            change(model.Attach(at,p), p < 0 ? model.Count - size : p < at ? p + 1 : p + 1 - size);
        });
        prev.IsEnabled = parents.Count > 1;
        InspectorPair(Inline(LocalizedAlpha("同头参照","Head","同始点"), heads,54),
            Inline(LocalizedAlpha("上一段","After","直前"),prev,46));
    }

    private static string PivotAt(SKPoint point) => point.Length >= 375 ? "9" : point.Length < 100 ? "0" : DKeyAt(point).ToString();
    private static string PickPosition(SKPoint point,string value,bool extended)
    {
        if (!extended) return KeyAt(point).ToString();
        if (value.EndsWith('d')) return DKeyAt(point) + "d";
        return char.IsAsciiLetter(value[0]) || point.Length < 345 ? ZoneAt(point) : KeyAt(point).ToString();
    }

    private Button PickButton(Action<SKPoint> apply)
    {
        Button? button = null;
        button = SmallButton("◎", () =>
        {
            if (_pickPath != null) { _pickPath = null; RefreshInspector(); return; }
            _pickPath = apply;
            button!.Classes.Set("primary",true);
            Info(LocalizedAlpha("在框体上点选位置，Esc 取消","Pick a point on the playfield. Esc cancels.","盤面で選択、Esc でキャンセル"));
        });
        button.Content = new Avalonia.Controls.Shapes.Path
        {
            Data = Avalonia.Media.Geometry.Parse("M12 2V8M12 16V22M2 12H8M16 12H22M4 12A8 8 0 1 1 20 12A8 8 0 1 1 4 12Z"),
            Width = 16, Height = 16, Stretch = Avalonia.Media.Stretch.Uniform, Stroke = Palette.Text, StrokeThickness = 1.4
        };
        ToolTip.SetTip(button,LocalizedAlpha("从框体拾取","Pick on playfield","盤面から選択"));
        return button;
    }

    private Control PositionGrid(string value, bool extended, Action<string> apply, bool pivot = false, Func<string,bool>? allowed = null,
        bool? touchOnly = null)
    {
        string group = value.EndsWith('d') ? "d" : char.IsAsciiLetter(value[0]) ? value[..1] : "";
        int current = int.TryParse(value.TrimEnd('d').TrimStart('A','B','C','D','E'),out var num) ? num : 0;
        string Value(int i) => group == "d" ? i+"d" : group+i;
        var keys = KeyGrid(current,i => apply(Value(i)),i => allowed?.Invoke(Value(i)) ?? true);
        if (!extended) return keys;
        var panel = new StackPanel { Spacing = 2 };
        var modes = new UniformGrid { Rows = 1 };
        if (pivot)
        {
            modes.Children.Add(SmallButton("0", () => apply("0"),value == "0"));
            modes.Children.Add(SmallButton("9", () => apply("9"),value == "9"));
        }
        else
        {
            foreach (var area in new[] { "", "d", "A", "B", "C", "D", "E" })
            {
                if (touchOnly.HasValue && touchOnly.Value != (area is not ("" or "d"))) continue;
                string caption = area switch { "" => "1–8", "d" => "1d", "D" => "D1", _ => area };
                modes.Children.Add(SmallButton(caption, () =>
                {
                    if (area == group) return;
                    if (area == "C") { apply("C"); return; }
                    var choices = Enumerable.Range(1,8).OrderBy(i => i != current)
                        .Select(i => area == "d" ? i + "d" : area + i).ToArray();
                    apply(choices.FirstOrDefault(v => allowed?.Invoke(v) ?? true) ?? choices[0]);
                },group == area));
            }
        }
        panel.Children.Add(modes);
        if (group != "C") panel.Children.Add(keys);
        return panel;
    }

    private void SegmentExtras(SimaiNote n, AlphaNotation.Step part, Action<string> edit)
    {
        StreamChoice(n.Stream, stream => Change([n], [n.Position() with { Stream = stream }], Tr("移动选区")), n.Beat);
        if (!n.Carrier)
        {
            var mods = part.Data.Modifiers;
            var toggle = SmallButton(LocalizedAlpha("假轨迹","Mine path","マイン軌跡"), () =>
                edit(part.Rewrite(n.Token,modifiers:mods.Contains('m') ? mods.Replace("m","") : mods + "m")), mods.Contains('m'));
            Add(Pair(SmallButton(OptionName("mine"), () => edit(AlphaNotation.ToggleHead(n.Token,'m')), n.Mine),toggle));
            void Skin(string path) => edit(part.Rewrite(n.Token,skin:path));
            AlphaInput(LocalizedAlpha("段图片","Path image","区間画像"),part.Data.Skin,Skin);
            AlphaFile(part.Data.Skin, [".png",".jpg",".jpeg"], Skin);
        }
        else
        {
            string zone = Notation.Zone(n);
            Add(Heading(LocalizedAlpha("载体位置","Carrier","キャリア位置")));
            Add(PositionGrid(zone,true,key => edit(key + n.Token[zone.Length..]),touchOnly:CarrierEditing.IsTouch(n.Kind)));
        }
        AlphaAppearance(n,edit);
    }

    private void CodePanel(SimaiNote note, AlphaNotation.Step part, Action<string> edit)
    {
        if (!SlideCodeParser.TryParse(part.Data.Code,out var code,out _)) return;
        var nodes = code.instructions.Skip(1).SkipLast(1).Select(i => i.command == SlideCodeCommand.C
            ? "C" : i.command.ToString() + i.parameter).ToList();
        int selected = _node = Math.Clamp(_node,0,Math.Max(0,nodes.Count - 1));
        void Select(int i) { _node = i; RefreshInspector(); }
        void Update(int index, string? text, bool insert = false)
        {
            var next = nodes.ToList();
            if (text == null) next.RemoveAt(index);
            else if (insert) next.Insert(index,text);
            else next[index] = text;
            Commit(next,index);
        }
        void Commit(List<string> next, int index)
        {
            string token = part.Rewrite(note.Token,nodes:string.Concat(next));
            int previous = _node;
            _node = index;
            try { edit(token); }
            catch { _node = previous; throw; }
        }
        Button MoveNode(int offset)
        {
            int target = selected + offset;
            var b = SmallButton(offset < 0 ? "↑" : "↓",() =>
            {
                var next = nodes.ToList();
                (next[selected],next[target]) = (next[target],next[selected]);
                Commit(next,target);
            });
            b.IsEnabled = target >= 0 && target < nodes.Count;
            return b;
        }
        var remove = SmallButton("−",() => Update(selected,null));
        remove.IsEnabled = nodes.Count > 0;
        var add = SmallButton("＋",() =>
        {
            var at = Math.Min(nodes.Count,selected + 1);
            foreach (string candidate in new[] { "C","A1","B3","A5","B7","A2","A4","A6","A8" })
            {
                var next = nodes.ToList();
                next.Insert(at,candidate);
                if (AlphaPreview(part.Data.Start + string.Concat(next) + "K" + part.Data.End).Length < 2) continue;
                Commit(next,at);
                return;
            }
            throw new ArgumentException(Tr("该路径不能连接这两个键位。"));
        });
        Add(Pair(Pair(Label(LocalizedAlpha("节点","Nodes","ノード") + "  " + nodes.Count), Pages(selected,nodes.Count,Select),"*,94"),
            Pair(Pair(MoveNode(-1),MoveNode(1)),Pair(remove,add)),"*,124"));
        static string Name(char op) => op switch
        {
            'A' => LocalizedAlpha("外圈控制点","Outer point","外側の点"),
            'B' => LocalizedAlpha("内圈控制点","Inner point","内側の点"),
            'C' => LocalizedAlpha("圆心","Center","中心"),
            'P' => LocalizedAlpha("逆时针切入","Counterclockwise","反時計回り"),
            _ => LocalizedAlpha("顺时针切入","Clockwise","時計回り")
        };
        if (nodes.Count == 0) return;
        for (int j = selected / PageSize * PageSize; j < Math.Min(nodes.Count, (selected/PageSize + 1)*PageSize); j++)
        {
            int k = j;
            var row = SmallButton($"{k+1:00}       {nodes[k]}        {Name(nodes[k][0])}", () => Select(k), k == selected);
            row.HorizontalContentAlignment = HorizontalAlignment.Left;
            Add(row);
        }
        string value = nodes[selected];
        string[] types = ["A","B","C","P","Q"];
        var type = SelectOption(types.Select(x => x + " · " + Name(x[0])).ToArray(),Array.IndexOf(types,value[..1]),
            k => Update(selected,types[k] == "C" ? "C" : types[k] + (value.Length > 1 && value[1] is >= '1' and <= '8' ? value[1] : '1')));
        bool pivot = value[0] is 'P' or 'Q';
        Add(Pair(type,PickButton(p => Update(selected,pivot ? value[..1]+PivotAt(p) : NodeAt(p))),"*,36"));
        if (value.Length > 1) Add(PositionGrid(value[1..],pivot,pos => Update(selected,value[..1]+pos),pivot));
    }
}
