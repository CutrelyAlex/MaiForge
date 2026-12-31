// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    // Retain only labels and clocks for the list. Decoded media belongs to the selected song.
    private sealed record SourceLevel(string Id, string? Level, ClockCues Clock)
    {
        public string Label => (Difficulty(Id) + "  " + Level).TrimEnd();
    }
    private sealed record SourceEntry(SourceLevel[] Levels, string? Problem);
    private sealed record BatchPreview(string Root, SimaiDocument Document, Scene Scene, Artwork Art,
        AudioTrack? Audio, VideoTrack Video, TimeSignature Meter, string? Warning);
    private readonly Dictionary<string, SourceEntry> _sourceIndex = [];
    private readonly HashSet<string> _expandedSources = [];
    private bool _sourcesOpen = true;
    private Action? _refreshSources;
    private CancellationTokenSource? _indexStop, _previewStop;
    private (string Root, string Id)? _batchSelection;
    private BatchPreview? _batchPreview;
    private ClockCues _batchClock;

    private Scene OutputScene => _batchPreview?.Scene ?? _scene;
    private SimaiDocument OutputDocument => _batchPreview?.Document ?? Doc;
    private AudioTrack? OutputTrack => OutputArt.Media?.Mix ?? (BatchVideo ? _batchPreview?.Audio : _track);
    private Artwork OutputArt => _batchPreview?.Art ?? _art;
    private double OutputDuration => BatchVideo ? ExportRange.WholeEnd(_batchPreview?.Scene.End ?? 0, OutputTrack, OutputArt.Media?.End ?? 0) : Duration;
    private string? _batchReadError;
    private string? BatchReadError => _batchReadError ?? _sourceIndex.Values
        .FirstOrDefault(entry => entry is { Levels.Length: 0, Problem: not null })?.Problem;

    private void RefreshBatchPrompt()
    {
        BatchPrompt.IsVisible = _batchPreview == null;
        if (!BatchPrompt.IsVisible) return;
        bool empty = _batchFolders.Count == 0;
        bool loading = _previewStop != null || _indexStop != null;
        string? error = loading || empty ? null : BatchReadError;
        BatchMessage.IsVisible = !empty;
        BatchMessage.Text = loading ? Tr("正在读取…") : error != null ? Tr("读取失败") : Tr("没有匹配的难度。");
        ToolTip.SetTip(BatchMessage, error);
        BatchAction.IsVisible = !loading && _batchRequest == null && _batchStop == null;
        BatchFolderIcon.IsVisible = empty;
        string command = empty ? Tr("添加文件夹") : error != null ? Tr("重试") : Tr("选择难度");
        BatchActionLabel.Text = command;
        Describe(BatchAction, command);
        ToolTip.SetTip(BatchAction, empty ? Tr("选择包含 maidata.txt 的工程文件夹") : error ?? command);
    }

    private void BatchPromptClick()
    {
        if (!BatchVideo || _batchRequest != null || _batchStop != null) return;
        if (_batchFolders.Count == 0) { Run(PickBatchFolders); return; }
        if (BatchReadError != null)
        {
            foreach (var root in _batchFolders)
                if (_sourceIndex.GetValueOrDefault(root) is { Levels.Length: 0, Problem: not null })
                    _sourceIndex.Remove(root);
            LoadBatchIndex();
            return;
        }
        _batchVideoPage = 4;
        _sourcesOpen = true;
        RebuildBatch();
    }

    private void CloseBatchPreview()
    {
        _refreshSources = null;
        _indexStop?.Cancel();
        _indexStop = null;
        _sourceIndex.Clear();
        _batchClock = default;
        ClearBatchMedia();
    }

    private void ClearBatchMedia()
    {
        _batchReadError = null;
        _previewStop?.Cancel();
        _previewStop = null;
        if (_batchPreview == null) return;
        _batchPreview.Art.Dispose();
        _batchPreview = null;
        _peakKey = default;
    }

    private void LoadBatchIndex()
    {
        _indexStop?.Cancel();
        _indexStop = null;
        var roots = _batchFolders.ToHashSet();
        foreach (string old in _sourceIndex.Keys.Where(root => !roots.Contains(root)).ToArray())
        {
            _sourceIndex.Remove(old);
            _expandedSources.Remove(old);
        }
        var missing = _batchFolders.Where(root => !_sourceIndex.ContainsKey(root)).ToArray();
        if (missing.Length == 0) { RefreshBatchSelection(); return; }
        _ = ReadSources(missing);
    }

    private async Task ReadSources(string[] roots)
    {
        using var stop = _indexStop = new CancellationTokenSource();
        var token = stop.Token;
        RefreshBatchSelection();
        try
        {
            var entries = await Task.Run(async () =>
            {
                var entries = new Dictionary<string, SourceEntry>();
                foreach (string root in roots)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        string? problem = null;
                        var (doc, _) = await MaiForgeProjectSession.ReadForExportAsync(root, (_, ex) => problem ??= ex.Message, token);
                        entries[root] = new([.. doc.Difficulties.Select(d => new SourceLevel(d.Id, d.Level, ClockCues.For(doc, d)))], problem);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { entries[root] = new([], ex.Message); }
                }
                return entries;
            }, token);
            if (!token.IsCancellationRequested)
                foreach (var (root, entry) in entries) _sourceIndex[root] = entry;
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_indexStop == stop)
            {
                _indexStop = null;
                RefreshBatchSelection();
                _refreshExport?.Invoke();
            }
        }
    }

    private SourceLevel[] SourceLevels(string root) => _sourceIndex.TryGetValue(root, out var entry)
        ? [.. entry.Levels.Where(level => IncludesDifficulty(_batchAll ? null : _batchDifficulties, level.Id))] : [];

    private void RefreshBatchSelection()
    {
        var charts = _batchFolders.SelectMany(root => SourceLevels(root).Select(level => (root, level))).ToArray();
        _batchClock = charts.Select(x => x.level.Clock).DefaultIfEmpty().MaxBy(c => c.MinimumSeconds);
        if (_batchSelection is { } current && charts.Any(x => x.root == current.Root && x.level.Id == current.Id))
            SelectBatchChart(current.Root, current.Id);
        else if (charts.Length > 0)
        {
            var (root, level) = charts[0];
            _expandedSources.Add(root);
            SelectBatchChart(root, level.Id);
        }
        else
        {
            StopAudition();
            ClearBatchMedia();
            if (_indexStop == null) _batchSelection = null;
            BatchTitle.Text = "";
            ToolTip.SetTip(BatchTitle, null);
            ResetOutput();
        }
        _refreshSources?.Invoke();
    }

    private void SelectBatchChart(string root, string id)
    {
        if (_batchSelection == (root, id) && (_previewStop != null || _batchPreview != null))
        {
            ShowBatchTitle();
            return;
        }
        StopAudition();
        _batchSelection = (root, id);
        if (_batchPreview is { } current && current.Root == root && !current.Document.MajdataAlpha &&
            current.Document.Difficulties.FirstOrDefault(d => d.Id == id) is { } chart)
        {
            _batchPreview = current with { Scene = new Scene(chart) };
            ShowBatchTitle();
            ResetOutput();
            _refreshExport?.Invoke();
            return;
        }
        ClearBatchMedia();
        _ = LoadBatchPreview(root, id);
    }

    private void ShowBatchTitle()
    {
        if (_batchPreview is not { } preview) return;
        var chart = preview.Scene.Chart;
        var name = preview.Document.Metadata.Title ?? Path.GetFileName(preview.Root);
        BatchTitle.Text = (preview.Warning == null ? "" : "⚠  ") + name + "   ·   " + Difficulty(chart.Id) + "  " + chart.Level;
        ToolTip.SetTip(BatchTitle, preview.Root + (preview.Warning == null ? "" : Environment.NewLine + preview.Warning));
    }

    private async Task LoadBatchPreview(string root, string id)
    {
        using var stop = _previewStop = new CancellationTokenSource();
        var token = stop.Token;
        BatchTitle.Text = Path.GetFileName(root) + "   ·   " + Difficulty(id);
        ToolTip.SetTip(BatchTitle, root);
        ResetOutput();
        var art = _art.Snapshot(includeBackground: false);
        var tool = _components.Active;
        try
        {
            var preview = await Task.Run(async () =>
            {
                var (doc, project) = await MaiForgeProjectSession.ReadForExportAsync(root, (_, _) => { }, token);
                var chart = doc.Difficulties.FirstOrDefault(c => c.Id == id) ?? throw new FormatException(Tr("没有匹配的难度。"));
                var scene = new Scene(chart);
                if (chart.MajdataAlpha) art.LoadAlpha(root, Artwork.AlphaPaths(chart), token);
                var problems = new List<string>();
                AudioTrack? audio = null;
                VideoTrack video = VideoTrack.Empty;
                try
                {
                    var image = ResolveMedia(root, project.BackgroundFile, ImageExtensions, "bg", "background", "jacket");
                    if (image == null && project.BackgroundFile != null) problems.Add(Tr("缺少素材") + "  " + project.BackgroundFile);
                    art.LoadBackground(image);
                }
                catch (Exception ex) { problems.Add(ex.Message); }
                token.ThrowIfCancellationRequested();
                if (tool == null) problems.Add(Tr("请先启用 FFmpeg 以预览素材。"));
                else
                {
                    try
                    {
                        if (SongAudio(root, project, doc) is { } original)
                            audio = await AudioTrack.Load(original.Path, tool, token);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { problems.Add(ex.Message); }
                    token.ThrowIfCancellationRequested();
                    try { video = (await SongVideo(root, project, doc, tool, token))?.Track ?? VideoTrack.Empty; }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { problems.Add(ex.Message); }
                }
                if (chart.MajdataAlpha)
                    art.SetMedia(await AlphaMediaPlayback.Load(AlphaMediaPlan.Read(chart, root), root, audio, tool, token));
                return new BatchPreview(root, doc, scene, art, audio, video, project.Meter, problems.Count == 0 ? null : string.Join(Environment.NewLine, problems));
            }, token);
            token.ThrowIfCancellationRequested();
            art.ShareBoardFrame(_art);
            art.Media?.Preview(PreviewWidth, Field.InvalidateVisual, Error);
            _batchPreview = preview;
            ShowBatchTitle();
            UpdatePreviewAspect();
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (!token.IsCancellationRequested)
            {
                _batchReadError = e.Message;
                BatchTitle.Text = "⚠  " + Path.GetFileName(root) + "   ·   " + Difficulty(id);
                ToolTip.SetTip(BatchTitle, e.Message);
            }
        }
        finally
        {
            if (_batchPreview?.Art != art) art.Dispose();
            if (_previewStop == stop)
            {
                _previewStop = null;
                ResetOutput();
                _refreshExport?.Invoke();
            }
        }
    }

    private Control BatchSources()
    {
        var buttons = new List<ToggleButton>();
        var list = new StackPanel { Spacing = 3 };
        var scroll = new ScrollViewer { Content = list, MaxHeight = 164, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var header = Btn("", () => { _sourcesOpen = !_sourcesOpen; _refreshSources?.Invoke(); });
        header.Classes.Add("flat");
        header.HorizontalContentAlignment = HorizontalAlignment.Left;
        var pick = Btn(Tr("添加文件夹"), () => Run(PickBatchFolders));
        ToolTip.SetTip(pick, Tr("选择包含 maidata.txt 的工程文件夹"));
        var panel = Section(Pair(header, pick, "*,Auto"), scroll);
        panel.Spacing = 4;

        Control ChartButton(string root, SourceLevel level, bool single)
        {
            var button = new ToggleButton { HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(7, 3),
                IsChecked = _batchSelection == (root, level.Id), FontSize = 12 };
            button.Classes.Add("flat");
            if (single)
            {
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Content = Pair(ShortName(root), Label(level.Label, 12), "*,Auto");
            }
            else
            {
                button.Content = level.Label;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Margin = new Thickness(20, 0, 0, 0);
            }
            var title = Path.GetFileName(root) + "  ·  " + level.Label;
            Avalonia.Automation.AutomationProperties.SetName(button, title);
            ToolTip.SetTip(button, root + Environment.NewLine + level.Label);
            button.Click += (_, _) =>
            {
                SelectBatchChart(root, level.Id);
                foreach (var item in buttons) item.IsChecked = item == button;
            };
            buttons.Add(button);
            return button;
        }
        static TextBlock ShortName(string path)
        {
            var text = Label(Path.GetFileName(path), 12, Palette.Text);
            text.TextWrapping = TextWrapping.NoWrap;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            return text;
        }

        _refreshSources = () =>
        {
            header.Content = (_sourcesOpen ? "⌄  " : "›  ") + Tr("来源工程") + "  " + _batchFolders.Count;
            scroll.IsVisible = _sourcesOpen && _batchFolders.Count > 0;
            buttons.Clear();
            list.Children.Clear();
            if (!scroll.IsVisible) return;
            foreach (string root in _batchFolders)
            {
                var levels = SourceLevels(root);
                bool expanded = _expandedSources.Contains(root);
                var group = new StackPanel { Spacing = 2 };
                Control main;
                if (levels.Length == 1) main = ChartButton(root, levels[0], true);
                else
                {
                    var toggle = Btn("", () =>
                    {
                        if (!_expandedSources.Add(root)) _expandedSources.Remove(root);
                        _refreshSources?.Invoke();
                    });
                    toggle.Classes.Add("flat");
                    toggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    var text = ShortName(root);
                    var entry = _sourceIndex.GetValueOrDefault(root);
                    var detail = levels.Length > 0 ? levels.Length + Tr(" 个难度") : entry == null ? Tr("正在读取…") :
                        entry.Problem != null ? Tr("读取失败") : Tr("没有匹配的难度。");
                    toggle.Content = Pair(Pair(Label(levels.Length == 0 ? "" : expanded ? "⌄" : "›"), text, "12,*"),
                        Label(detail, 11), "*,Auto");
                    toggle.IsEnabled = levels.Length != 0;
                    Avalonia.Automation.AutomationProperties.SetName(toggle, (expanded ? Tr("收起") : Tr("展开")) + Path.GetFileName(root));
                    ToolTip.SetTip(toggle, root + (entry?.Problem is { } error ? Environment.NewLine + error : ""));
                    main = toggle;
                }
                var remove = Btn("×", () => { _batchFolders.Remove(root); RebuildBatch(); });
                remove.Classes.Add("flat");
                ToolTip.SetTip(remove, Tr("移除") + "  " + root);
                group.Children.Add(Pair(main, remove, "*,26"));
                if (expanded && levels.Length > 1)
                    foreach (var level in levels) group.Children.Add(ChartButton(root, level, false));
                if (list.Children.Count > 0) list.Children.Add(Rule());
                list.Children.Add(group);
            }
        };
        return new Border { Child = panel, BorderBrush = Palette.Line, BorderThickness = new Thickness(1),
            Background = Palette.Input, CornerRadius = new CornerRadius(9), Padding = new Thickness(6) };
    }
}
