// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Input;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// These names are the stable keys in the user's settings. Never persist translated labels.
internal enum Shortcut
{
    None, Select, Tap, Hold, Slide, Wifi, Touch, TouchHold, Erase, Pan,
    Chain, Endpoints, Quarter, Break, Ex, SlideBreak, Firework, Star, Unstar, Stagger,
    BreakLock, ExLock, Record, Earlier, Later, PreviousIssue, NextIssue, SplitVideo, LibrarySearch,
    Play, Fullscreen, Start, End, Previous, Next, LoopA, LoopB, Marker,
    Undo, Redo, SelectAll, Copy, Cut, Paste, Delete, Find, New, Open, Save, SaveAs,
    Replace, GoTo, ArrangeBars, CommentLine, DeleteLine, MoveLineUp, MoveLineDown, CopyLineUp, CopyLineDown,
    FindPrevious, FindNext
}

internal readonly record struct ShortcutKey(Key Symbol, KeyModifiers Mods = KeyModifiers.None)
{
    internal string Display
    {
        get
        {
            if (Symbol == Key.None) return "";
            bool mac = OperatingSystem.IsMacOS();
            string key = Symbol switch
            {
                Key.Left => "←", Key.Right => "→", Key.Up => "↑", Key.Down => "↓", Key.Space => Tr("空格"),
                Key.Back => mac ? "⌫" : "Backspace", Key.Delete => "Del",
                Key.OemOpenBrackets => "[", Key.OemCloseBrackets => "]", Key.OemComma => ",",
                Key.OemPeriod => ".", Key.OemMinus => "-", Key.OemPlus => "=",
                Key.OemQuestion => "/", Key.OemSemicolon => ";", Key.OemQuotes => "'",
                Key.OemBackslash or Key.OemPipe => "\\", Key.OemTilde => "`",
                >= Key.D0 and <= Key.D9 => (Symbol - Key.D0).ToString(),
                _ => Symbol.ToString()
            };
            var mods = Mods;
            string Part(KeyModifiers flag, string label) => mods.HasFlag(flag) ? label : "";
            return Part(KeyModifiers.Control, mac ? "⌃" : "Ctrl+") + Part(KeyModifiers.Alt, mac ? "⌥" : "Alt+") +
                   Part(KeyModifiers.Shift, mac ? "⇧" : "Shift+") + Part(KeyModifiers.Meta, "⌘") + key;
        }
    }

    internal bool Allowed
    {
        get
        {
            if ((Mods & ~(KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Meta)) != 0) return false;
            if (!OperatingSystem.IsMacOS() && Mods.HasFlag(KeyModifiers.Meta)) return false;
            if (OperatingSystem.IsMacOS() && Mods.HasFlag(KeyModifiers.Meta) &&
                Symbol is Key.W or Key.Q or Key.OemComma) return false;
            if (Symbol == Key.D && !Mods.HasFlag(ShortcutMap.Primary)) return false;
            if (Symbol == Key.F4 && Mods.HasFlag(KeyModifiers.Alt)) return false;
            if (Symbol == Key.Delete && Mods.HasFlag(KeyModifiers.Control | KeyModifiers.Alt)) return false;
            if (Symbol is Key.Up or Key.Down) return Mods is KeyModifiers.Alt or (KeyModifiers.Alt | KeyModifiers.Shift);
            // Esc, Tab, Enter and bare modifiers belong to navigation or placement.
            return Symbol is >= Key.A and <= Key.Z or >= Key.F1 and <= Key.F24 or >= Key.NumPad0 and <= Key.Divide
                or >= Key.D0 and <= Key.D9 or Key.Space or Key.Back or Key.Delete or Key.Insert or Key.Home or Key.End
                or Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.OemOpenBrackets or Key.OemCloseBrackets
                or Key.OemComma or Key.OemPeriod or Key.OemMinus or Key.OemPlus or Key.OemQuestion
                or Key.OemSemicolon or Key.OemQuotes or Key.OemPipe or Key.OemTilde;
        }
    }

    internal string Serialize() => Symbol == Key.None ? "" : Mods == 0 ? Symbol.ToString() :
        Mods.ToString().Replace(", ", "+") + "+" + Symbol;

    internal static bool TryRead(string? value, out ShortcutKey key)
    {
        key = default;
        if (value == "") return true;
        if (string.IsNullOrWhiteSpace(value)) return false;
        string[] parts = value.Split('+');
        if (!Enum.TryParse<Key>(parts[^1], out var symbol) || !Enum.IsDefined(symbol)) return false;
        KeyModifiers mods = 0;
        foreach (string part in parts[..^1])
        {
            if (!Enum.TryParse<KeyModifiers>(part, out var mod) || !Enum.IsDefined(mod) || mod == 0) return false;
            mods |= mod;
        }
        key = new(symbol, mods);
        return key.Allowed;
    }
}

[Flags]
internal enum ShortcutScope { Editor = 1, Library = 2, Both = Editor | Library }

internal sealed record ShortcutDefinition(Shortcut Id, string Group, string Title, ShortcutKey Default,
    ShortcutScope Scope = ShortcutScope.Editor, ShortcutKey Alternative = default);

internal sealed class ShortcutMap
{
    internal static readonly KeyModifiers Primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    private static readonly KeyModifiers ShiftPrimary = Primary | KeyModifiers.Shift;
    private static readonly bool Mac = OperatingSystem.IsMacOS();
    internal static readonly ShortcutDefinition[] Commands =
    [
        new(Shortcut.Select, "制谱工具", "选择", new(Key.V)),
        new(Shortcut.Tap, "制谱工具", "Tap", new(Key.A)),
        new(Shortcut.Hold, "制谱工具", "Hold", new(Key.H)),
        new(Shortcut.Slide, "制谱工具", "Slide", new(Key.Q)),
        new(Shortcut.Wifi, "制谱工具", "Wifi", new(Key.W)),
        new(Shortcut.Touch, "制谱工具", "Touch", new(Key.T)),
        new(Shortcut.TouchHold, "制谱工具", "Touch Hold", new(Key.R)),
        new(Shortcut.Erase, "制谱工具", "橡皮擦", new(Key.E)),
        new(Shortcut.Pan, "制谱工具", "平移", new(Key.G)),
        new(Shortcut.Chain, "制谱工具", "连续绘制星星", new(Key.C)),
        new(Shortcut.Endpoints, "制谱工具", "切换星星端点编辑", new(Key.L)),
        new(Shortcut.Quarter, "制谱工具", "星星等待 ¼ 拍", new(Key.O)),

        new(Shortcut.Break, "音符修饰", "切换绝赞", new(Key.B)),
        new(Shortcut.Ex, "音符修饰", "切换保护套", new(Key.X)),
        new(Shortcut.SlideBreak, "音符修饰", "切换星星绝赞", new(Key.S)),
        new(Shortcut.Firework, "音符修饰", "切换烟花", new(Key.F)),
        new(Shortcut.Star, "音符修饰", "添加星头标记", new(Key.J)),
        new(Shortcut.Unstar, "音符修饰", "移除星头标记", new(Key.K)),
        new(Shortcut.BreakLock, "音符修饰", "锁定绝赞", new(Key.B, Primary)),
        new(Shortcut.ExLock, "音符修饰", "锁定保护套", new(Key.E, Primary)),
        new(Shortcut.Stagger, "音符修饰", "切换伪双押", new(Key.M)),

        new(Shortcut.Record, "录入与时间轴", "实时录入", new(Key.R, Primary)),
        new(Shortcut.Marker, "录入与时间轴", "添加 / 删除标记", new(Key.P)),
        new(Shortcut.Earlier, "录入与时间轴", "选区前移一格", new(Key.Left, Primary)),
        new(Shortcut.Later, "录入与时间轴", "选区后移一格", new(Key.Right, Primary)),
        new(Shortcut.LoopA, "录入与时间轴", "设循环起点", new(Key.OemOpenBrackets)),
        new(Shortcut.LoopB, "录入与时间轴", "设循环终点", new(Key.OemCloseBrackets)),
        new(Shortcut.PreviousIssue, "检查与其他", "上一个问题", new(Key.F8, KeyModifiers.Shift)),
        new(Shortcut.NextIssue, "检查与其他", "下一个问题", new(Key.F8)),
        new(Shortcut.SplitVideo, "检查与其他", "分割视频片段", new(Key.K, Primary)),
        new(Shortcut.LibrarySearch, "检查与其他", "搜索曲库", new(Key.K, Primary), ShortcutScope.Library),

        new(Shortcut.Replace, "Simai 编辑器", "查找替换", Mac ? new(Key.F, Primary | KeyModifiers.Alt) : new(Key.H, Primary)),
        new(Shortcut.FindPrevious, "Simai 编辑器", "上一个匹配", new(Key.F3, KeyModifiers.Shift)),
        new(Shortcut.FindNext, "Simai 编辑器", "下一个匹配", new(Key.F3)),
        new(Shortcut.GoTo, "Simai 编辑器", "跳转到行或小节", new(Key.G, Primary)),
        new(Shortcut.ArrangeBars, "Simai 编辑器", "小节整理", new(Key.F, KeyModifiers.Alt | KeyModifiers.Shift)),
        new(Shortcut.CommentLine, "Simai 编辑器", "切换行注释", new(Key.OemQuestion, Primary)),
        new(Shortcut.DeleteLine, "Simai 编辑器", "删除行", new(Key.K, ShiftPrimary)),
        new(Shortcut.MoveLineUp, "Simai 编辑器", "上移行", new(Key.Up, KeyModifiers.Alt)),
        new(Shortcut.MoveLineDown, "Simai 编辑器", "下移行", new(Key.Down, KeyModifiers.Alt)),
        new(Shortcut.CopyLineUp, "Simai 编辑器", "向上复制行", new(Key.Up, KeyModifiers.Alt | KeyModifiers.Shift)),
        new(Shortcut.CopyLineDown, "Simai 编辑器", "向下复制行", new(Key.Down, KeyModifiers.Alt | KeyModifiers.Shift)),

        new(Shortcut.Play, "播放与定位", "播放或暂停", new(Key.Space)),
        new(Shortcut.Fullscreen, "播放与定位", "全屏预览",
            Mac ? new(Key.F, KeyModifiers.Control | KeyModifiers.Meta) : new(Key.F11),
            Alternative: Mac ? new(Key.F11) : default),
        new(Shortcut.Previous, "播放与定位", "播放头后退一格", new(Key.Left)),
        new(Shortcut.Next, "播放与定位", "播放头前进一格", new(Key.Right)),
        new(Shortcut.Start, "播放与定位", "跳至开头", new(Key.Home)),
        new(Shortcut.End, "播放与定位", "跳至结尾", new(Key.End)),

        new(Shortcut.Undo, "编辑", "撤销", new(Key.Z, Primary)),
        new(Shortcut.Redo, "编辑", "重做", new(Mac ? Key.Z : Key.Y, Mac ? ShiftPrimary : Primary),
            Alternative: new(Mac ? Key.Y : Key.Z, Mac ? Primary : ShiftPrimary)),
        new(Shortcut.SelectAll, "编辑", "全选", new(Key.A, Primary)),
        new(Shortcut.Delete, "编辑", "删除选区", new(Mac ? Key.Back : Key.Delete), Alternative: new(Mac ? Key.Delete : Key.Back)),
        new(Shortcut.Copy, "编辑", "复制", new(Key.C, Primary)),
        new(Shortcut.Cut, "编辑", "剪切", new(Key.X, Primary)),
        new(Shortcut.Paste, "编辑", "粘贴", new(Key.V, Primary)),
        new(Shortcut.Find, "编辑", "查找", new(Key.F, Primary)),
        new(Shortcut.New, "工程", "新建空谱", new(Key.N, Primary), ShortcutScope.Both),
        new(Shortcut.Open, "工程", "打开谱面或压缩包", new(Key.O, Primary), ShortcutScope.Both),
        new(Shortcut.Save, "工程", "保存工程", new(Key.S, Primary), ShortcutScope.Both),
        new(Shortcut.SaveAs, "工程", "另存为", new(Key.S, ShiftPrimary), ShortcutScope.Both)
    ];

    private static readonly Dictionary<Shortcut, ShortcutDefinition> Definitions = Commands.ToDictionary(x => x.Id);
    private readonly Dictionary<Shortcut, ShortcutKey> _changed = [];
    private readonly Dictionary<(ShortcutScope, ShortcutKey), Shortcut> _lookup = [];

    internal ShortcutMap(Dictionary<string, string>? overrides = null)
    {
        foreach (var item in Commands)
            if (overrides?.TryGetValue(item.Id.ToString(), out string? text) == true &&
                ShortcutKey.TryRead(text, out var key) && key != item.Default) _changed[item.Id] = key;
        // Check the complete set together so valid key swaps survive a restart.
        while (!Rebuild(out var collision))
            if (!_changed.Remove(collision.Item1) && !_changed.Remove(collision.Item2))
                throw new InvalidOperationException("Duplicate default shortcuts");
    }

    internal ShortcutKey this[Shortcut id] => _changed.GetValueOrDefault(id, Definitions[id].Default);
    internal static string Title(Shortcut id) => Tr(Definitions[id].Title);
    internal static bool IsSimai(Shortcut id) => Definitions.TryGetValue(id, out var def) && def.Group == "Simai 编辑器";
    internal bool Customized(Shortcut id) => _changed.ContainsKey(id);
    internal string Keys(Shortcut id)
    {
        var alternate = Definitions[id].Alternative;
        return this[id].Display + (alternate != default && !Customized(id) ? " / " + alternate.Display : "");
    }
    internal string Caption(Shortcut id, string? title = null, string gap = "     ") =>
        (title ?? Title(id)) + (this[id] == default ? "" : gap + this[id].Display);

    internal Dictionary<string, string>? Save() => _changed.Count == 0 ? null :
        _changed.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value.Serialize());

    internal Shortcut Resolve(KeyEventArgs e, ShortcutScope scope = ShortcutScope.Editor) =>
        _lookup.GetValueOrDefault((scope, new(e.Key, e.KeyModifiers)));

    internal Shortcut Assign(Shortcut id, ShortcutKey key)
    {
        if (key != default && !key.Allowed) throw new ArgumentException(nameof(key));
        var before = this[id];
        Set(id, key);
        if (Rebuild(out var clash)) return Shortcut.None;
        Set(id, before);
        Rebuild(out _);
        return clash.Item1 == id ? clash.Item2 : clash.Item1;
    }

    private void Set(Shortcut id, ShortcutKey key)
    {
        if (key == Definitions[id].Default) _changed.Remove(id);
        else _changed[id] = key;
    }

    private bool Rebuild(out (Shortcut, Shortcut) collision)
    {
        _lookup.Clear();
        foreach (var def in Commands)
        {
            foreach (ShortcutScope scope in new[] { ShortcutScope.Editor, ShortcutScope.Library })
            {
                if ((scope & def.Scope) == 0) continue;
                if (!Add(this[def.Id], out collision)) return false;
                if (!Customized(def.Id) && !Add(def.Alternative, out collision)) return false;
                bool Add(ShortcutKey key, out (Shortcut, Shortcut) conflict)
                {
                    conflict = default;
                    if (key == default || _lookup.TryAdd((scope, key), def.Id)) return true;
                    conflict = (def.Id, _lookup[(scope, key)]);
                    return false;
                }
            }
        }
        collision = default;
        return true;
    }
}
