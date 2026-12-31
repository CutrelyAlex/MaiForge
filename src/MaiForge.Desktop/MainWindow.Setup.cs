// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private static Grid SetupSteps(int step)
    {
        var steps = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 10 };
        string[] labels = [Tr("界面语言"), Tr("音视频组件"), Tr("快速开始")];
        for (int i = 0; i < labels.Length; i++)
        {
            var color = i == step ? Palette.Accent : i < step ? Palette.Accent : Palette.Muted;
            var part = Section(Label($"0{i + 1}    {labels[i]}", 12, color), new Border
            {
                Height = 3, CornerRadius = new CornerRadius(2),
                Background = i == step ? Palette.Accent : i < step ? Palette.Outline : Palette.Edge
            });
            Grid.SetColumn(part, i);
            steps.Children.Add(part);
        }
        return steps;
    }

    private Control Welcome(Action<string> select)
    {
        var mark = new Image { Source = BrandMark.Source, Width = 66, Height = 66 };
        var headline = Label(Tr("欢迎使用 MaiForge"), 24, Palette.Text);
        headline.FontWeight = FontWeight.SemiBold;
        var description = Label(Tr("在圆盘上落键，沿波形对拍，随时回到 Simai 精修。"), 13);
        var intro = Pair(mark, Section(headline, description), "82,*");
        intro.Margin = new Thickness(0, 18);
        var choices = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 9 };
        foreach (var (code, name) in InterfaceLanguage.Choices)
        {
            bool active = code == InterfaceLanguage.Current;
            var button = new ToggleButton
            {
                Content = name, IsChecked = active, Tag = code, Height = 45,
                CornerRadius = new CornerRadius(6), FontSize = 15, HorizontalAlignment = HorizontalAlignment.Stretch
            };
            button.Click += (_, _) =>
            {
                button.IsChecked = active;
                if (!active) select(code);
            };
            Grid.SetColumn(button, choices.Children.Count);
            choices.Children.Add(button);
        }
        return Section(intro, choices, Label(Tr("以后可以在「配置 → MaiForge 设置」中更改语言。"), 12, Palette.Muted));
    }

    private Control QuickStart(Action<int> finish)
    {
        Button Entry(int id, string geometry, string title, string note)
        {
            var icon = new Avalonia.Controls.Shapes.Path
            {
                Width = 21, Height = 21, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
                Data = Geometry.Parse(geometry), Stroke = Palette.Accent, StrokeThickness = 1.6
            };
            var name = Label(title, 15, Palette.Text);
            name.FontWeight = FontWeight.SemiBold;
            var button = Btn("", () => finish(id));
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(15, 11);
            button.Content = Pair(icon, Section(name, Label(note, 12, Palette.Secondary)), "31,*");
            button.Tag = id;
            AutomationProperties.SetName(button, title);
            return button;
        }
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto"),
            RowSpacing = 10, ColumnSpacing = 10 };
        Button[] actions =
        [
            Entry(3, "M3 1H14L20 7V23H3Z M14 1V7H20 M7 14H16 M11.5 9.5V18.5", Tr("新建空谱"), Tr("从空白工程开始")),
            Entry(4, "M2 2H22V22H2Z M8 8L16 12 8 16Z", Tr("内置练习"), Tr("无需下载，试试画星星")),
            Entry(5, "M3 2H21V22H3Z M7 7H17 M7 12H17 M7 17H13", Tr("打开谱面"), "maidata.txt  /  ZIP  /  ADX"),
            Entry(6, "M2 5H10L13 8H22V21H2Z M2 11H22", Tr("打开工程文件夹"), Tr("载入谱面和素材"))
        ];
        for (int i = 0; i < actions.Length; i++)
        {
            Grid.SetColumn(actions[i], i % 2);
            Grid.SetRow(actions[i], i / 2);
            grid.Children.Add(actions[i]);
        }
        return Section(grid, Label(Tr("按住 D 在圆盘手绘形状。") + ShortcutHint(Shortcut.Slide) + ShortcutHint(Shortcut.Play), 13));
    }

    private Control SetupComponents()
    {
        var hint = Label("", 12);
        void Refresh()
        {
            hint.Text = _components.Active?.Supports(MediaFeature.All) == true && !_components.Busy
                ? Tr("已找到可用组件，无需下载。")
                : Tr("可继续下一步。下载会在后台进行，也可以等首次使用时再安装。");
        }
        hint.AttachedToVisualTree += (_, _) => { _components.Changed += Refresh; Refresh(); };
        hint.DetachedFromVisualTree += (_, _) => _components.Changed -= Refresh;
        return Section(ComponentPanel(), hint);
    }

    private async Task SetupWizard()
    {
        Pause();
        bool firstRun = !_settings.SetupComplete;
        int step = 0;
        while (true)
        {
            Action<int>? close = null;
            string? language = null;
            var content = step switch
            {
                0 => Welcome(code => { language = code; close?.Invoke(7); }),
                1 => SetupComponents(),
                _ => QuickStart(action => close?.Invoke(action))
            };
            var body = Section(SetupSteps(step), content);
            body.Spacing = 20;
            var skip = Btn(Tr("跳过引导"), () => close?.Invoke(0));
            skip.Classes.Add("flat");
            skip.HorizontalAlignment = HorizontalAlignment.Left;
            int result = await Sheet(Tr("MaiForge 使用向导"), body, step switch
            {
                0 => [Tr("下一步")],
                1 => [Tr("下一步"), Tr("上一步")],
                _ => [firstRun ? Tr("进入曲库") : Tr("进入编辑器"), Tr("上一步")]
            }, 640, footer: step < 2 ? skip : null, onOpen: finish => close = finish, reverseButtons: true);
            if (language != null)
            {
                Persist(_settings with { Language = language });
                ChangeLanguage(language);
                continue;
            }
            if (result == 1 && step < 2) { step++; continue; }
            if (result == 2) { step--; continue; }
            if (firstRun) Persist(_settings with { SetupComplete = true });
            switch (result)
            {
                case 0 or 1 when firstRun: ShowLibrary(); break;
                case 3: await NewSong(); break;
                case 4: await Practice(); break;
                case 5: await Open(); break;
                case 6: await OpenFolder(); break;
            }
            return;
        }
    }

    private async Task Practice()
    {
        var path = LocalMedia.PracticeChart;
        var practice = SimaiDocument.FromBytes(await File.ReadAllBytesAsync(path));
        if (!await CanLeave()) return;
        ResetSong(new(practice), null, "内置练习", null, null);
        FocusPractice();
    }

    private void FocusPractice()
    {
        if (Chart.Notes.FirstOrDefault(Notation.IsSlide) is { } example)
        {
            SelectNotes([example]);
            Seek((double)example.TimeSeconds);
        }
        Info(Tr("从“文件”新建空谱或导入音频   ·   拖框多选   ·   Ctrl 绝赞   ·   Alt 保护套"));
    }
}
