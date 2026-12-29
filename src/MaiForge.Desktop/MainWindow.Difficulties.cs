// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private void WireDifficultyBar()
    {
        NewLevel.Click += (_, _) => Run(() => AddDifficulty(false));
        void Scroll(double pixels) => LevelScroll.Offset = new Vector(LevelScroll.Offset.X + pixels, 0);
        EarlierLevels.Click += (_, _) => Scroll(-100);
        LaterLevels.Click += (_, _) => Scroll(100);
        LevelScroll.PointerWheelChanged += (_, e) =>
        {
            Scroll(-50 * (e.Delta.X + e.Delta.Y));
            e.Handled = true;
        };
        void UpdateOverflow()
        {
            bool overflow = Levels.Bounds.Width + NewLevel.Bounds.Width > LevelArea.Bounds.Width + .5;
            EarlierLevels.IsVisible = LaterLevels.IsVisible = overflow;
        }
        LevelArea.SizeChanged += (_, _) => UpdateOverflow();
        Levels.SizeChanged += (_, _) => UpdateOverflow();
        LevelScroll.ScrollChanged += (_, _) =>
        {
            EarlierLevels.IsEnabled = LevelScroll.Offset.X > 0;
            LaterLevels.IsEnabled = LevelScroll.Offset.X + LevelScroll.Viewport.Width < LevelScroll.Extent.Width - .5;
        };
    }

    private (string Id, string Language, Appearance Theme) _levelStyle;
    private (string Id, string? Level)[] _levelValues = [];

    private void RefreshDifficulties()
    {
        var style = (_id, InterfaceLanguage.Current, _settings.Appearance);
        var levels = Doc.Difficulties.Select(d => (d.Id, d.Level)).ToArray();
        if (_levelStyle == style && levels.AsSpan().SequenceEqual(_levelValues)) return;
        _levelStyle = style;
        _levelValues = levels;
        Levels.Children.Clear();
        foreach (var chart in Doc.Difficulties.OrderBy(d => d.Id.Length).ThenBy(d => d.Id, StringComparer.Ordinal))
        {
            string id = chart.Id;
            bool current = id == _id;
            // Simai reserves 2–6 for BASIC through Re:MASTER. Custom slots use purple.
            string accent = id switch
            {
                "2" => "#69DB95", "3" => "#FFD464", "4" => "#FF7780", "6" => "#F4F1FF", _ => "#C79AFF"
            };
            string ink = _settings.Appearance != Appearance.Mist ? accent : id switch
            {
                "2" => "#176B42", "3" => "#825900", "4" => "#A12736", "6" => "#584E81", _ => "#6C40AB"
            };
            var level = string.IsNullOrWhiteSpace(chart.Level) ? "#" + id : chart.Level.Trim();
            string hint = Fmt($"{Difficulty(id)}   {level}   ·   难度编号 {id}") + (current ? Tr("   ·   当前难度") : "");
            var button = new Button
            {
                Tag = id, Height = 26, MinWidth = 42, MaxWidth = 82,
                Padding = new Thickness(7, 0), FontWeight = FontWeight.SemiBold,
                Content = new TextBlock { Text = level, Foreground = Brush.Parse(current ? "#171820" : ink) },
                BorderBrush = Brush.Parse(current ? accent : "#65" + accent[1..]),
                Background = Brush.Parse(current ? accent : "#18" + accent[1..])
            };
            ToolTip.SetTip(button, hint);
            AutomationProperties.SetName(button, hint);
            button.Click += (_, _) => Guard(() => SelectDifficulty(id));
            Levels.Children.Add(button);
            if (current) Dispatcher.UIThread.Post(() => button.BringIntoView(), DispatcherPriority.Loaded);
        }
    }

    private void SelectDifficulty(string id)
    {
        if (_sync || id == _id) return;
        Pause();
        FlushText();
        _id = id;
        _session?.SelectDifficulty(id);
        _editor.Select(null);
        CancelGesture();
        Reload();
        Field.Focus();
        Info(Fmt($"已切换到 {Difficulty(id)}") + (Drafts.ContainsKey(id) ? Tr("   ·   有待修正的文本") : ""));
    }
}
