// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private void ChangeWipe(WipeStyle style, (string Path, TransitionPack Pack)? preset = null)
    {
        if (MovieView) StopAudition();
        _presetWipe = preset;
        _wipeStyle = style;
        _coverPreview?.ClearWipe();
        if (MovieView && OutputIntro.Duration > 0 && OutputIntro.PreviewCue(_outputPosition - OutputStart) is { } at)
            SeekOutput(OutputStart + at);
        _exportError = null;
        _refreshExport?.Invoke();
        Redraw();
    }

    // Tiny preview frames are shared by the list and the shortcuts. Never decode a pack to open a menu.
    private static readonly Dictionary<string, Bitmap> WipeArt = [];

    private static Border WipeImage(string id, double height, double width = double.NaN)
    {
        if (!WipeArt.TryGetValue(id, out var art))
        {
            var path = Path.Combine(LocalMedia.Transitions, "Previews", id + ".png");
            if (File.Exists(path))
            {
                try { WipeArt[id] = art = new Bitmap(path); }
                catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }
            }
        }
        return new Border
        {
            Height = height, Width = width, ClipToBounds = true, CornerRadius = new(5),
            Background = Palette.Input, Child = art == null ? LineIcon(FilmIcon, size: 13) :
                new Image { Source = art, Stretch = Stretch.UniformToFill }
        };
    }

    private ComboBox WipePicker(out Control thumbnails, out Action sync)
    {
        var presets = TransitionPack.Presets().ToList();
        if (_presetWipe is { } saved && !presets.Contains(saved.Path)) presets.Add(saved.Path);
        var choices = new List<(string Name, WipeStyle Style, string? Path)>
        {
            ("MiaCode", WipeStyle.MiaCode, null),
            ("MaiForge CiRCLE", WipeStyle.Circle, null),
            ("MaiForge MAGiCAL", WipeStyle.Magical, null)
        };
        foreach (string path in presets)
            choices.Add((Path.GetFileNameWithoutExtension(path) + "  ·  " + Tr("预设"), WipeStyle.External, path));
        choices.Add((Tr("外置转场") + "…", WipeStyle.External, null));

        int Active() => choices.FindIndex(c => c.Style == _wipeStyle && c.Path == _presetWipe?.Path);
        var box = Choice(choices.Select(c => c.Name).ToArray(), Active());
        box.Tag = "export-transition";
        box.Classes.Add("transitionPicker");
        box.MinHeight = 34;
        box.MaxDropDownHeight = 324;
        box.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Describe(box, Tr("转场"));
        var cards = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*"), ColumnSpacing = 5 };
        thumbnails = cards;
        var art = new Dictionary<string, string> { ["MiaCode"] = "MiaCode" };
        void Card(int index, string id)
        {
            if (index < 0) return;
            var name = choices[index].Name;
            art[name] = id;
            var button = new ToggleButton
            {
                Content = WipeImage(id, 36), Padding = new Thickness(2), Tag = "wipe-" + id,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                BorderThickness = new Thickness(2), CornerRadius = new(9), Background = Brushes.Transparent
            };
            button.Classes.Add("wipeCard");
            Describe(button, name);
            button.Click += (_, _) =>
            {
                button.IsChecked = index == Active();
                box.SelectedIndex = index;
            };
            Grid.SetColumn(button, cards.Children.Count);
            cards.Children.Add(button);
        }
        foreach (string id in new[] { "FESTiVAL", "MAGiCAL" })
            Card(choices.FindIndex(c => c.Path == Path.Combine(LocalMedia.Transitions, id + ".zip")), id);
        Card(choices.FindIndex(c => c.Style == WipeStyle.Circle), "ForgeCircle");
        Card(choices.FindIndex(c => c.Style == WipeStyle.Magical), "ForgeMagical");
        box.ItemTemplate = new FuncDataTemplate<string>((name, _) =>
        {
            var text = new TextBlock { Text = name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(text, name);
            return Pair(art.TryGetValue(name, out var id) ? WipeImage(id, 20, 36) : LineIcon(PackageIcon),
                text, "36,*");
        });
        bool updating = false;
        void Refresh()
        {
            updating = true;
            try
            {
                box.SelectedIndex = Active();
                foreach (ToggleButton card in cards.Children)
                    card.IsChecked = card.Tag as string == "wipe-" + art.GetValueOrDefault(box.SelectedItem as string ?? "");
            }
            finally { updating = false; }
        }
        sync = Refresh;
        box.SelectionChanged += (_, _) =>
        {
            if (updating || box.SelectedIndex < 0 || box.SelectedIndex == Active()) return;
            var selected = choices[box.SelectedIndex];
            if (selected.Style != WipeStyle.External) { ChangeWipe(selected.Style); return; }
            // Keep the last valid selection on cancel or a corrupt archive.
            Refresh();
            if (selected.Path is not { } path) { Run(SelectExternalWipe); return; }
            StopAudition();
            Run(async () =>
            {
                box.IsEnabled = cards.IsEnabled = false;
                using var cancel = new CancellationTokenSource();
                void Cancel(object? sender, Avalonia.VisualTreeAttachmentEventArgs args) => cancel.Cancel();
                box.DetachedFromVisualTree += Cancel;
                try
                {
                    var pack = await Task.Run(() => TransitionPack.Read(path, cancel.Token));
                    if (!cancel.IsCancellationRequested) ChangeWipe(WipeStyle.External, (path, pack));
                }
                finally
                {
                    box.DetachedFromVisualTree -= Cancel;
                    box.IsEnabled = cards.IsEnabled = true;
                }
            });
        };
        return box;
    }

    private async Task SelectExternalWipe()
    {
        StopAudition();
        Layout.IsEnabled = false;
        string? error = null;
        if (_transitionPack == null && File.Exists(TransitionPack.Target))
        {
            try { _transitionPack = await Task.Run(() => TransitionPack.Read(TransitionPack.Target, default)); }
            catch (Exception e) { error = e.Message; }
        }
        if (_transitionPack == null && !await InstallWipe(error)) return;
        ChangeWipe(WipeStyle.External);
    }

    private async Task<bool> InstallWipe(string? issue = null)
    {
        using var stop = new CancellationTokenSource();
        var url = new TextBox { PlaceholderText = Tr("GitHub Release 的 ZIP 附件链接"), MaxLength = 2048 };
        var online = new Button { Content = Tr("下载安装"), IsEnabled = false };
        var local = new Button { Content = Tr("选择本地文件…") };
        var message = Label(issue ?? "", 12, Palette.Warning);
        message.IsVisible = issue != null;
        var progress = new ProgressBar { IsIndeterminate = true, Height = 4, IsVisible = false };
        var sources = Section(Pair(url, online, "*,Auto"), local);
        var content = Section(Label(Tr("支持 PNG 帧序列或分层转场 ZIP。仅安装有权使用的素材。"), 13),
            sources, progress, message);
        url.TextChanged += (_, _) => online.IsEnabled = !string.IsNullOrWhiteSpace(url.Text);
        Action<int>? finish = null;
        bool installing = false;
        async Task Start(bool download)
        {
            if (installing) return;
            installing = true;
            sources.IsEnabled = false;
            try
            {
                string? source = download ? url.Text?.Trim() : await ChooseFile(Tr("外置转场"), [".zip"]);
                stop.Token.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(source)) return;
                progress.IsVisible = message.IsVisible = true;
                message.Foreground = Palette.Secondary;
                message.Text = download ? Tr("正在下载") : Tr("验证组件");
                var pack = await Task.Run(() => TransitionPack.Install(source, download, stop.Token));
                _transitionPack = pack;
                finish?.Invoke(2);
            }
            catch (Exception e)
            {
                if (stop.IsCancellationRequested) { finish?.Invoke(3); return; }
                message.Text = e switch
                {
                    OperationCanceledException => Tr("连接超时，请重试或选择本地文件。"),
                    HttpRequestException => Tr("下载失败，请检查网络后重试或选择本地文件。"),
                    _ => e.Message
                };
                message.Foreground = Palette.Warning;
                message.IsVisible = true;
            }
            finally
            {
                installing = progress.IsVisible = false;
                sources.IsEnabled = true;
            }
        }
        online.Click += async (_, _) => await Start(true);
        local.Click += async (_, _) => await Start(false);
        return await Sheet(Tr("外置转场"), content, [Tr("取消")], 540, code =>
        {
            if (code > 1 || !installing) return true;
            stop.Cancel();
            message.Text = Tr("正在取消");
            return false;
        }, onOpen: action => finish = action, primaryFirst: false) == 2;
    }

    private Control TransitionPanel(TextBlock summary)
    {
        var state = Label("", 13, Palette.Accent);
        state.TextWrapping = TextWrapping.NoWrap;
        state.TextTrimming = TextTrimming.CharacterEllipsis;
        var choose = new Button();
        var remove = new Button { Content = Tr("移除") };
        void Refresh()
        {
            bool installed = File.Exists(TransitionPack.Target);
            summary.Text = installed ? Tr("已安装") : Tr("未安装");
            state.Text = installed ? _transitionPack?.Name ?? Tr("已安装") : Tr("未安装");
            state.Foreground = installed ? Palette.Accent : Palette.Muted;
            ToolTip.SetTip(state, installed ? TransitionPack.Target : null);
            remove.IsVisible = installed;
            choose.Content = installed ? Tr("更换转场") : Tr("安装转场");
        }
        choose.Click += async (_, _) =>
        {
            if (!await InstallWipe()) return;
            if (_wipeStyle == WipeStyle.External && _presetWipe == null) ChangeWipe(WipeStyle.External);
            Refresh();
        };
        remove.Click += async (_, _) =>
        {
            if (await Dialog(Tr("外置转场"), [Label(Tr("移除已安装的转场？原始 ZIP 和已排队的任务不受影响。"))],
                Tr("移除"), Tr("取消")) != 1) return;
            Guard(() =>
            {
                File.Delete(TransitionPack.Target);
                _transitionPack = null;
                if (_wipeStyle == WipeStyle.External && _presetWipe == null) ChangeWipe(WipeStyle.MiaCode);
                Refresh();
            });
        };
        Refresh();
        var actions = new WrapPanel { Children = { choose, remove } };
        choose.Margin = new Thickness(0, 0, 8, 0);
        var title = SettingTitle(Tr("外置转场"));
        title.FontSize = 18;
        var pack = Section(state, Label(Tr("支持 PNG 帧序列或分层转场 ZIP。仅安装有权使用的素材。"), 12, Palette.Muted));
        var content = Section(title, Rule(), new Border
        {
            Child = pack, Padding = new Thickness(14), CornerRadius = new(8), Background = Palette.Input
        }, actions);
        content.Spacing = 14;
        return content;
    }
}
