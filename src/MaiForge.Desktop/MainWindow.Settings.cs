// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace MaiForge.Desktop;

// Higher frequencies include every preceding trigger. Do not reorder persisted values.
internal enum CheckTiming { Manual, Save, PlayOrPreview, Edit }

internal sealed record StudioSettings(CheckTiming Static = CheckTiming.Edit, CheckTiming Dynamic = CheckTiming.PlayOrPreview,
    decimal MoveDelay = StudioSettings.DefaultMoveDelay)
{
    internal const decimal DefaultMoveDelay = .4m, MinDelay = .1m, MaxDelay = 5m;
    private static string SettingsPath => Path.Combine(LocalMedia.Root, "settings.json");

    internal static StudioSettings Load()
    {
        if (!File.Exists(SettingsPath)) return new();
        var value = JsonSerializer.Deserialize<StudioSettings>(File.ReadAllText(SettingsPath)) ?? new();
        return new(Enum.IsDefined(value.Static) ? value.Static : CheckTiming.Edit,
            Enum.IsDefined(value.Dynamic) ? value.Dynamic : CheckTiming.PlayOrPreview,
            value.MoveDelay is >= MinDelay and <= MaxDelay ? value.MoveDelay : DefaultMoveDelay);
    }

    internal void Save()
    {
        Directory.CreateDirectory(LocalMedia.Root);
        string temporary = SettingsPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, SettingsPath, true);
        }
        finally { File.Delete(temporary); }
    }
}

public sealed partial class MainWindow
{
    private StudioSettings _settings = new();

    private async Task StudioPreferences()
    {
        string[] choices = ["仅手动", "保存时", "点击播放或预览时", "每次修改时"];
        string[] explanations = ["只在「无理」菜单中手动运行。",
            "手动运行或成功保存工程时检测。",
            "手动、保存、启动播放或进入预览时检测。",
            "包含前面所有时机，并在每次有效的谱面修改后检测。"];
        var performance = Section(Heading("无理检测"));
        performance.Spacing = 14;
        ComboBox Timing(string name, CheckTiming current)
        {
            var choice = Choice(choices, (int)current);
            AutomationProperties.SetName(choice, name);
            var detail = Label(explanations[(int)current], 12);
            choice.SelectionChanged += (_, _) =>
            {
                if (choice.SelectedIndex >= 0) detail.Text = explanations[choice.SelectedIndex];
            };
            performance.Children.Add(Section(Pair(Label(name, 14, "#EDF2F8"), choice, "*,218"), detail));
            return choice;
        }
        var staticTime = Timing("静态检测时机", _settings.Static);
        var dynamicTime = Timing("动态检测时机", _settings.Dynamic);
        performance.Children.Add(Label("越靠后的选项包含越多触发时机。检测在后台进行，拖动预览不会反复检测。", 12));

        var delay = new TextBox { Text = Num(_settings.MoveDelay), HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(delay, "长按转移动时间");
        var hint = Label("", 12);
        bool Valid()
        {
            bool ok = TryNumber(delay.Text, out decimal value) && value is >= StudioSettings.MinDelay and <= StudioSettings.MaxDelay;
            hint.Text = ok ? "按住同类音符，保持鼠标稳定至设定时间后即可拖动。短按叠放，选中时也适用。"
                : "请输入 0.1 到 5 秒之间的数值。";
            hint.Foreground = Brush.Parse(ok ? "#BBC0CB" : "#FF9A76");
            delay.Classes.Set("invalidValue", !ok);
            return ok;
        }
        delay.TextChanging += (_, _) => Valid();
        Valid();
        var editing = Section(Heading("鼠标操作"), Pair(Label("长按转移动时间（秒）", 14, "#EDF2F8"), delay, "*,116"),
            hint, Label($"默认 {Num(StudioSettings.DefaultMoveDelay)} 秒。选择工具与长条、星星的尾端均可直接拖动。", 12));
        editing.Spacing = 14;
        TabItem Page(string name, Control child) => new()
        {
            Header = name, FontSize = 15, Padding = new Thickness(14, 8),
            Content = new Border { Padding = new Thickness(4, 14, 4, 0), Child = child }
        };
        var tabs = new TabControl { Items = { Page("性能", performance), Page("制谱", editing) }, SelectedIndex = 0, MinHeight = 252 };
        var defaults = Btn("恢复默认值", () =>
        {
            var initial = new StudioSettings();
            staticTime.SelectedIndex = (int)initial.Static;
            dynamicTime.SelectedIndex = (int)initial.Dynamic;
            delay.Text = Num(initial.MoveDelay);
        });
        defaults.HorizontalAlignment = HorizontalAlignment.Right;
        var content = Section(tabs, Pair(Label("适用于本机的所有工程", 12), defaults, "*,Auto"));
        await Sheet("MaiForge 设置", content, ["应用", "取消"], 560, result =>
        {
            if (result != 1) return true;
            if (!Valid()) { tabs.SelectedIndex = 1; delay.Focus(); return false; }
            var next = new StudioSettings((CheckTiming)staticTime.SelectedIndex, (CheckTiming)dynamicTime.SelectedIndex, Number(delay.Text));
            next.Save();
            _settings = next;
            Info("MaiForge 设置已应用");
            return true;
        });
    }
}
