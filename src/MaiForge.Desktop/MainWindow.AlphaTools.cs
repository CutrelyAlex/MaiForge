// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;
using static MaiForge.Core.Messages;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private readonly StackPanel _alphaRail = new() { Spacing = 1, IsVisible = false };
    private string? _alphaTool, _alphaStart;
    private SKPoint _alphaHover;
    private Beat _alphaOrigin;
    private long _alphaDraftRevision;
    private readonly List<string> _alphaNodes = [];
    private static readonly string[] AlphaToolNames = ["D", "Mine", "Touch Slide", "SlideCode", "Carrier", "Noise"];
    private static readonly string[] AlphaIcons =
    [
        "M3 12 A9 9 0 1 0 12 3 M12 12 L5 5 M5 2 A3 3 0 1 0 5 8 A3 3 0 1 0 5 2",
        "M12 4 A8 8 0 1 0 12 20 A8 8 0 1 0 12 4 M9 9 L15 15 M9 15 L15 9 M12 1 V4 M1 12 H4 M12 20 V23 M20 12 H23",
        "M3 16 L7 12 L11 16 L7 20 Z M10 13 Q11 5 16 7 M18 2 L19 6 L23 7 L20 9 L20 13 L17 11 L14 13 L15 9 L12 7 L16 6Z",
        "M3 16 H8 V21 H3 Z M16 3 H21 V8 H16 Z M5 16 C4 1 20 24 18 8 M10 10 L14 10 L14 14 L10 14 Z",
        "M4 18 C4 5 20 19 20 6 M4 15 A3 3 0 1 0 4 21 A3 3 0 1 0 4 15 M20 3 A3 3 0 1 0 20 9 A3 3 0 1 0 20 3",
        "M12 2 L21 7 V17 L12 22 L3 17 V7 Z M7 9 L10 14 L13 9 L16 14 L18 10"
    ];

    private void BuildAlphaTools()
    {
        Rail.Children.Add(_alphaRail);
        for (int i = 0; i < AlphaToolNames.Length; i++)
        {
            string name = AlphaToolNames[i];
            var button = new ToggleButton
            {
                Width = 36, Height = 28, Padding = default, Tag = name,
                Content = new Avalonia.Controls.Shapes.Path
                {
                    Width = 19, Height = 19, Data = Geometry.Parse(AlphaIcons[i]),
                    Stretch = Stretch.Uniform, StrokeThickness = 1.6, Stroke = Palette.Secondary,
                    StrokeLineCap = PenLineCap.Round
                }
            };
            button.Classes.Add("flat");
            button.Click += (_, _) => Guard(() =>
            {
                if (!Doc.MajdataAlpha) return;
                using var update = new InspectorUpdate(this);
                bool active = _alphaTool == name;
                SetTool(Tool.Select);
                if (active) return;
                SelectNotes([]);
                _alphaTool = name;
                _alphaNodes.Clear();
                RefreshAlphaTools();
                SelectTab(0);
                Field.Focus();
            });
            _alphaRail.Children.Add(button);
        }
    }
    private static string AlphaToolLabel(string name) => name switch
    {
        "Noise" => AlphaLaneName(NoiseLane), "Carrier" => LocalizedAlpha("轨迹继承", "Carrier", "軌跡継承"),
        "Mine" => OptionName("mine"),
        "Touch Slide" => LocalizedAlpha("触区星星","Touch slide","タッチスライド"),
        "SlideCode" => LocalizedAlpha("自定义轨迹（SlideCode）","Custom path (SlideCode)","カスタム軌跡（SlideCode）"),
        "D" => LocalizedAlpha("D 键", "D key", "D キー"), _ => name
    };
    private void RefreshAlphaTools()
    {
        if (_alphaRail.IsVisible != Doc.MajdataAlpha)
        {
            _alphaRail.IsVisible = Doc.MajdataAlpha;
            FitTools();
        }
        if (!_alphaRail.IsVisible)
        {
            _alphaSelection = null;
            _alphaStart = _alphaTool = null;
            _alphaNodes.Clear();
            return;
        }
        foreach (var button in _alphaRail.Children.OfType<ToggleButton>())
        {
            string key = (string)button.Tag!;
            button.IsChecked = _alphaTool == key;
            ((Avalonia.Controls.Shapes.Path)button.Content!).Stroke = button.IsChecked == true ? Palette.Accent : Palette.Secondary;
            ToolTip.SetTip(button, AlphaToolLabel(key));
            Avalonia.Automation.AutomationProperties.SetName(button, AlphaToolLabel(key));
        }
        if (_alphaTool != null)
        {
            _buttons[0].IsChecked = false;
            ToolLabel.Text = AlphaToolLabel(_alphaTool);
        }
    }

    private void AlphaToolPanel()
    {
        TitleRow(AlphaToolLabel(_alphaTool!));
        StreamChoice(_alphaStream, SetWriteStream);
        if (_alphaTool is "Touch Slide" or "SlideCode" or "Carrier" or "Noise")
        {
            decimal bpm = WriteBpm(_alphaStart == null ? CursorBeat : _alphaOrigin);
            if (_alphaTool == "Carrier") CarrierTool(bpm);
            Add(RowOf(_alphaTool == "Carrier" ? PathTimeLabel : Tr("时长"),
                TimeField(BeatLength(_length,bpm),bpm,t => _length = t.Beats,false)));
        }
        if (_alphaTool is "SlideCode" or "Carrier")
            Add(Label(LocalizedAlpha("点击起点，按 Shift 添加节点，再点击终点。", "Pick a start, Shift-click nodes, then pick an end.",
                "始点を選択し、Shift でノードを追加してから終点を選択。"), 12));
    }

    private static int DKeyAt(SKPoint p) => Notation.Wrap(1 + (int)Math.Round((Math.Atan2(p.Y, p.X) * 180 / Math.PI + 90) / 45));
    private string AlphaPosition(SKPoint point) => _alphaTool switch
    {
        "D" => DKeyAt(point) + "d", "Noise" or "Touch Slide" => ZoneAt(point),
        _ => point.Length >= 392 ? KeyAt(point).ToString() : ZoneAt(point)
    };

    private string DraftPath(string end) =>
        _alphaStart + (_alphaTool == "SlideCode" || _alphaTool == "Carrier" && _alphaNodes.Count > 0
            ? string.Concat(_alphaNodes) + "K" : "-") + end;

    private static bool ValidCarrierPath(string path) =>
        SlidePathParser.TryParsePath(path + "[4:1]",out var parsed) && SlideSyntaxValidator.TryValidate(parsed,out _);

    private bool PressAlphaField(Point p, PointerPressedEventArgs e, bool right)
    {
        if (right)
        {
            if (_alphaNodes.Count > 0) _alphaNodes.RemoveAt(_alphaNodes.Count - 1);
            else if (_alphaStart != null) _alphaStart = null;
            UpdateStreamHint(true);
            Redraw();
            return true;
        }
        BeforeEdit();
        var point = Local(p);
        if (point.Length > 576) return true;
        string zone = AlphaPosition(point);
        Beat origin = _alphaStart != null ? _alphaOrigin : CursorBeat;
        string time = DurationCode(null, origin, false);
        if (_alphaTool == "Noise")
        {
            BeginNoise(p,e);
            return true;
        }
        string token = zone;
        if (_alphaTool == "Mine") token += "m";
        else if (_alphaTool != "D")
        {
            if (_alphaStart == null)
            {
                if (_alphaTool == "Carrier" && Selection.Length > 0) SelectNotes([],false);
                _alphaStart = zone;
                _draftExpression = null;
                _alphaOrigin = origin;
                _alphaDraftRevision = _editor.Revision;
                Info(LocalizedAlpha("点击终点 · 右键退一步 · Esc 取消", "Click end · Right click to step back · Esc to cancel", "終点を選択 · 右クリックで戻る · Esc で取消"));
                _alphaHover = point;
                _alphaNodes.Clear();
                Redraw();
                return true;
            }
            if (_alphaDraftRevision != _editor.Revision)
            {
                CancelGesture();
                throw new InvalidOperationException(LocalizedAlpha("谱面已改变，请重选起点。", "Chart changed. Pick a new start.", "譜面が変更されました。始点を選び直してください。"));
            }
            if (_alphaTool is "SlideCode" or "Carrier" && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                _alphaNodes.Add(NodeAt(point));
                _alphaHover = point;
                Redraw();
                return true;
            }
            _alphaHover = point;
            Redraw();
            CheckStream(_alphaStream, origin);
            var path = DraftPath(zone);
            if (_alphaTool == "Carrier" && !ValidCarrierPath(path) ||
                _alphaTool is "SlideCode" or "Carrier" && AlphaPreview(path).Length < 2)
                throw new ArgumentException(LocalizedAlpha("无法连接终点，请换一个位置或右键撤回上一节点。",
                    "Cannot reach the end. Pick another position or right-click to undo a node.",
                    "終点に接続できません。別の位置を選ぶか右クリックで戻ってください。"));
            token = _alphaTool == "Carrier"
                ? CarrierEditing.Create(_carrierKind,path + time,_carrierBody,Modifiers(e.KeyModifiers))
                : path + time;
        }
        if (_alphaTool is not ("Mine" or "Carrier")) token = Notation.SetFlags(token, Modifiers(e.KeyModifiers));
        if (_alphaTool == "SlideCode" && (!NoteExpressionParser.TryParse(token, out var parsed, out var error) ||
            parsed.kind != NoteExpressionKind.Slide)) throw new ArgumentException(error ?? Tr("该路径不能连接这两个键位。"));
        if (!Change([], [new(origin, token, Stream: _alphaStream)], Tr("放置 ") + token)) return true;
        _alphaStart = null;
        _alphaNodes.Clear();
        if (_advance) Seek(At(origin + Step));
        return true;
    }

    private string? _draftExpression;
    private SKPoint[] _draftPoints = [];

    private void DrawAlphaDraft(Ink d)
    {
        if (_alphaStart == null) return;
        string zone = AlphaPosition(_alphaHover);
        string expression = DraftPath(zone);
        if (expression != _draftExpression)
        {
            _draftExpression = expression;
            _draftPoints = _alphaTool == "Carrier" && !ValidCarrierPath(expression) ? [] : AlphaPreview(expression);
        }
        bool valid = _draftPoints.Length >= 2;
        var from = valid ? _draftPoints[0] : FieldGeometry.AlphaPosition(_alphaStart);
        var to = valid ? _draftPoints[^1] : FieldGeometry.AlphaPosition(zone);
        if (valid) DrawAlphaPath(d, _draftPoints);
        if (_alphaTool == "Carrier") DrawCarrierDraft(d,from,to,valid);
        else d.Ring(from, 42, Playfield.Ice, 6);
        if (_alphaTool == "Carrier" && !valid && zone != _alphaStart)
        {
            var reason = _alphaNodes.Count == 0
                ? LocalizedAlpha("直线无法连接  ·  换个终点或 Shift 加节点", "No straight path  ·  Pick another end or Shift-click a node", "直線で接続できません  ·  終点を変更するか Shift で点を追加")
                : LocalizedAlpha("节点无法连接终点  ·  右键退一步", "Unreachable end  ·  Right-click to step back", "終点に接続できません  ·  右クリックで戻る");
            d.Label(reason,new(0,502),21,0xFF8084u);
        }
        else d.Label(_alphaTool is "SlideCode" or "Carrier"
                ? LocalizedAlpha("单击终点  ·  Shift 加节点", "Click end  ·  Shift adds a node", "終点を選択  ·  Shift で点を追加")
                : LocalizedAlpha("单击终点", "Click end", "終点を選択"), new(0, 502), 21, Playfield.Ice);
        if (_alphaNodes.Count > 0 && SlideCodeParser.TryParse(expression, out var code, out _))
            foreach (var instruction in code.instructions.Skip(1).SkipLast(1))
                d.Ring(HandlePosition(instruction), 18, 0xFFD28A, 6);
        if (_alphaTool != "Carrier") Playfield.Star(d, to, 40, valid ? Playfield.Ice : 0xFF8084u);
    }
}
