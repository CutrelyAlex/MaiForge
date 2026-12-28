// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private void AlphaEventPanel(AlphaEvent item)
    {
        var name = item.Name;
        void Edit(string? value, Beat? beat = null, int? stream = null)
        {
            if (ReferenceEquals(item, _alphaSelection) && (value != item.Value || beat != null || stream != null))
                UpdateAlphaEvent(item, value, beat, stream);
        }
        Add(Pair(Label(CueName(name), 15, Palette.Text), Btn("AlphaSimai ↗", () => RevealAlpha(item.Span))));
        StreamChoice(item.Stream, i => Edit(item.Value, stream:i), Notation.Beats(Chart.Tempo.BeatAtSeconds(item.Seconds)));
        AlphaInput(Tr("拍位"), Num(Chart.Tempo.BeatAtSeconds(item.Seconds)),
            s => Edit(item.Value, Notation.Beats(Number(s))), true);
        if (name == "NOISE")
        {
            int start = item.Value.IndexOf('[');
            var zone = start < 0 ? item.Value[1..] : item.Value[1..start];
            string length = start < 0 ? "" : item.Value[start..];
            Add(RowOf(Tr("位置"), AlphaChoice(FieldGeometry.Zones, zone, z => Edit("X" + z + length))));
            AlphaInput(Tr("时长"), length.Trim('[',']'), v => Edit("X" + zone + "[" + v + "]"));
        }
        else if (AlphaCommandGrammar.TryFind(name, out var desc) && desc != null)
        {
            var header = Heading(AlphaLaneName(AlphaLane(name)));
            ToolTip.SetTip(header, CueHelp(name));
            Add(header);
            if (desc.SupportsTargets && item.Value.Contains('='))
            {
                var parts = AlphaArguments.Split(item.Value);
                for (int i = 0; i < parts.Length; i++)
                {
                    int at = i, eq = parts[i].IndexOf('=');
                    if (eq < 0) continue;
                    string target = parts[i][..eq], val = parts[i][(eq+1)..];
                    void ChangeTarget(string key, string x) => Edit(string.Join(",", parts.Select((p,j) => j == at ? key + "=" + x : p)));
                    Add(RowOf(LocalizedAlpha("对象", "Target", "対象"), AlphaChoice(desc.targets, target, v => ChangeTarget(v, val))));
                    AlphaParameters(item, desc, val, v => ChangeTarget(target, v));
                }
            }
            else AlphaParameters(item, desc, item.Value, v => Edit(v));
        }
        Add(Pair(Btn(Tr("复制"), () => Copy(false)), Btn(Tr("删除选区"), () => Edit(null))));
    }

    private void AlphaParameters(AlphaEvent item, AlphaCommandDescriptor desc, string value, Action<string> edit)
    {
        string name = item.Name;
        string[] args;
        try { args = AlphaArguments.Split(value); }
        catch (FormatException) { return; }
        if (args.Length == 0) return;
        string duration = Tr("时长"), angle = LocalizedAlpha("角度", "Angle", "角度"),
            amount = LocalizedAlpha("强度", "Strength", "強度"), color = LocalizedAlpha("颜色", "Color", "色"),
            mode = LocalizedAlpha("模式", "Mode", "モード"), param = LocalizedAlpha("数值", "Value", "値");
        bool curve = args.Length >= 4 && desc.scalar?.allowsTransition == true;
        bool off = args[0].Equals("False", StringComparison.OrdinalIgnoreCase);
        string[] labels = curve ? [LocalizedAlpha("起始值","From","開始値"), LocalizedAlpha("终止值","To","終了値"),
            duration, LocalizedAlpha("缓动","Easing","イージング"), LocalizedAlpha("幂次","Power","指数")] : name switch
        {
            "TEXT" => [LocalizedAlpha("内容","Text","内容"),duration,"X","Y",LocalizedAlpha("字号","Size","サイズ"),
                LocalizedAlpha("字体","Font","フォント"),LocalizedAlpha("通道","Channel","チャンネル"),mode,LocalizedAlpha("过渡","Transition","遷移"),color,
                LocalizedAlpha("锚点","Origin","原点")],
            "MOVE" when !off => [mode,"X","Y",duration,"PV"],
            "ROTATE" when !off => [mode,angle,duration,"PV"],
            "FLIP" when !off => [mode,angle,duration,LocalizedAlpha("仅音符","Notes only","音符のみ")],
            "SHAKE" when !off => [mode,amount,LocalizedAlpha("频率","Frequency","周波数"),angle,duration],
            "AUDIO" or "PVOVERLAY" when !off => [mode,Tr("文件"),duration],
            "ZOOM" when !off => [mode,LocalizedAlpha("倍率","Zoom","倍率"),duration],
            "JLINE" => [color,duration],
            "SIZE" or "SIZEV" => ["X","Y"],
            "COLOR" or "COLORV" => [color],
            "ANGLE" or "ANGLEV" => [angle],
            "SPAWN" or "DESTROY" => [LocalizedAlpha("半径","Radius","半径")],
            _ => off ? [mode,duration,"PV"] : [param]
        };
        float bpm = (float)item.Bpm;
        var form = AlphaParameterEditor.Match(desc, args, bpm);
        var modes = AlphaParameterEditor.Modes(desc, args, bpm);
        string[] textKeys = ["text", "duration", "x", "y", "size", "font", "index", "style", "transition", "color", "origin"];
        for (int i = 0; i < args.Length; i++)
        {
            int at = i;
            var spec = form?.slots.ElementAtOrDefault(i) ?? desc.scalar;
            string arg = args[i];
            bool named = name == "TEXT" && i > 0 && arg.Contains('=');
            string prefix = named ? arg[..(arg.IndexOf('=')+1)] : "";
            arg = arg[prefix.Length..];
            bool quoted = arg.Length >= 2 && arg.StartsWith('"') && arg.EndsWith('"');
            if (quoted) arg = arg[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
            void Replace(string text)
            {
                if (quoted) text = "\"" + text.Replace("\\", "\\\\").Replace("\"","\\\"") + "\"";
                string next = string.Join(",", args.Select((x,j) => j == at ? prefix + text : x));
                edit(value.TrimStart().StartsWith('(') ? "(" + next + ")" : next);
            }
            if (i == 0 && modes.Count > 1)
            {
                var selector = new Avalonia.Controls.Primitives.UniformGrid { Rows = 1 };
                foreach (var (key, result) in modes)
                {
                    string caption = key switch
                    {
                        "True" => LocalizedAlpha("启用", "On", "オン"),
                        "False" => LocalizedAlpha("关闭", "Off", "オフ"),
                        "Default" => LocalizedAlpha("默认", "Reset", "既定"),
                        _ => LocalizedAlpha("限时", "Timed", "時間指定")
                    };
                    bool selected = key.Equals(arg, StringComparison.OrdinalIgnoreCase);
                    var button = Btn(caption, () => { if (!selected) edit(result); }, selected);
                    button.Tag = "AlphaMode." + key;
                    selector.Children.Add(button);
                }
                Add(selector);
                continue;
            }
            int field = named ? Array.FindIndex(textKeys, key => key.Equals(prefix[..^1].Trim(), StringComparison.OrdinalIgnoreCase)) : i;
            string label = field >= 0 && field < labels.Length ? labels[field] : param + " " + (i+1);
            if (!curve && name != "TEXT")
            {
                if (spec?.kind == AlphaValueKind.Duration) label = duration;
                if (spec?.kind == AlphaValueKind.Color) label = color;
                if (i > 0 && spec?.kind == AlphaValueKind.Boolean)
                    label = name is "ROTATE" or "MOVE" ? "PV" : name == "FLIP"
                        ? LocalizedAlpha("仅音符","Notes only","音符のみ") : param + " " + (i+1);
            }
            bool time = spec?.kind == AlphaValueKind.Duration || curve && i == 2 ||
                name == "TEXT" && field is 1 or 8 || i == 1 && args[0] == "Default" && desc.SupportsDefaultReset;
            bool envelope = form?.kind == AlphaArgumentFormKind.Plain && desc.kind == AlphaCommandKind.Effect;
            if (time)
            {
                label = envelope && args.Length >= 4 ? i switch
                {
                    0 => LocalizedAlpha("渐入","Attack","フェードイン"), 1 => LocalizedAlpha("保持","Hold","維持"),
                    _ => LocalizedAlpha("渐出","Release","フェードアウト")
                } : name == "TEXT" && field == 8 || curve || !envelope && form?.kind is AlphaArgumentFormKind.StateOn or AlphaArgumentFormKind.StateOff && name != "FLIP"
                    ? LocalizedAlpha("过渡","Transition","遷移") : duration;
                if (AlphaCommandGrammar.TryParseDuration(arg, bpm, out float seconds) && seconds >= 0)
                {
                    Add(RowOf(label, TimeField((decimal)seconds, item.Bpm, (s, unit) => Replace(MusicalTime(s, item.Bpm, unit)))));
                    continue;
                }
            }
            else if (!curve && spec?.kind != AlphaValueKind.Boolean && spec?.kind != AlphaValueKind.Color)
            {
                int slot = envelope ? i - (args.Length < 4 ? 1 : 3) : i - 1;
                label = name switch
                {
                    "BRIGHTNESS" => LocalizedAlpha("亮度增量","Gain","明るさ増分"),
                    "MOVE" => slot == 0 ? "X →" : "Y ↑",
                    "ZOOM" => envelope ? LocalizedAlpha("缩放增量","Zoom gain","ズーム増分") : LocalizedAlpha("倍率","Zoom","倍率"),
                    "ROTATE" or "HUE" or "KALEIDOSCOPE" or "ANGLE" or "ANGLEV" => angle + " °",
                    "SHAKE" when slot == 1 => LocalizedAlpha("频率","Frequency","周波数") + " Hz",
                    "SHAKE" when slot == 2 => angle + " °",
                    "SV" or "HS" => LocalizedAlpha("倍率","Rate","倍率"),
                    "ALPHA" or "ALPHAV" => LocalizedAlpha("不透明度","Opacity","不透明度"),
                    "INNERBRIGHTNESS" or "OUTERBRIGHTNESS" => LocalizedAlpha("遮暗程度","Dim","暗さ"),
                    "SPAWNMODE" or "COMBODISPLAY" or "JUDGELINE" => mode,
                    _ when AlphaLane(name) == FilterLane => amount,
                    _ => label
                };
            }
            else if (name == "VIGNETTE" && i > 0) label = LocalizedAlpha("柔边","Soft edge","ぼかし");
            if (name == "BRIGHTNESS" && !time && decimal.TryParse(arg, System.Globalization.CultureInfo.InvariantCulture, out var gain))
                label = LocalizedAlpha("增亮", "Gain", "明るさ") + " ×" + Num(1 + Math.Max(0, gain));
            string[] choices = curve && i == 3 ? NoteValueTransition.Functions :
                name == "TEXT" && label == mode ? ["Fade","Typewriter"] :
                name == "TEXT" && field == 10 ? ["TopLeft","Center"] :
                name == "TEXT" && field == 5 ? ["Default","MicrosoftYaHei","NotoSansSC","SimSun","DengXian",
                    "NotoSerifSC","CascadiaMono","CascadiaCode","GlobalMonospace","Aileron","Allerta"] :
                spec?.keywords.Length > 0 ? spec.keywords :
                !quoted && bool.TryParse(arg, out _) && !(i == 0 && form != null && form.kind != AlphaArgumentFormKind.Plain)
                    ? ["True","False"] : [];
            if (name == "JUDGELINE" && i == 0 && arg is "0" or "1" or "2" or "3" or "Default")
                Add(RowOf(label, SelectOption([OptionName("False"),LocalizedAlpha("常规","Normal","通常"),Tr("判定区"),"Magical",OptionName("Default")],
                    arg == "Default" ? 4 : int.Parse(arg), n => Replace(n == 4 ? "Default" : n.ToString()))));
            else if (choices.Length > 0) Add(RowOf(label, AlphaChoice(choices, arg, Replace)));
            else
            {
                var input = AlphaInput(label, arg, Replace);
                ToolTip.SetTip(input, CueHelp(name));
            }
            if (name == "TEXT" && field == 5) AlphaFile(arg, [".ttf", ".otf", ".ttc"], Replace);
            if (label == color || curve && i < 2 && name.StartsWith("COLOR"))
                ColorButtons(Replace);
            if (i == 1 && !off && name is "AUDIO" or "PVOVERLAY")
                AlphaFile(arg, name == "AUDIO" ? [".wav",".ogg",".mp3"] : [".png",".jpg",".jpeg",".mp4"], Replace);
            if (curve && i == 3)
            {
                var transition = new NoteValueTransition { duration = 1, easing = arg,
                    parameter = args.Length > 4 && float.TryParse(args[4], System.Globalization.CultureInfo.InvariantCulture, out float f) ? f : 2 };
                Add(new StudioCanvas { Height = 72, Draw = (ink,w,h) =>
                {
                    for (int j = 1; j <= 96; j++)
                    {
                        SkiaSharp.SKPoint P(int n) => new(8 + (w-16)*n/96, h-12 - transition.Progress(n/96d)*(h-24));
                        ink.Line(P(j-1), P(j), Palette.Rgb(Palette.Accent), 2);
                    }
                } });
            }
        }
    }
}
