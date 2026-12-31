// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private readonly List<string> _batchFolders = [];
    private readonly HashSet<string> _batchDifficulties = [];
    private string? _batchOutput;
    private string? _batchFolderName;
    private string BatchDirectory => Path.Combine(_batchOutput ?? OutputDirectory,
        _batchFolderName ??= FormattableString.Invariant($"批量导出-{DateTime.Now:yyyyMMdd-HHmmss-fff}"));
    private string _batchTemplate = "{folder} - {difficulty}";
    private string _batchFrame = "0";
    private bool _batchMode, _batchAll = true, _batchVideo = true, _batchCover;
    private bool BatchVideo => ExportPane.IsVisible && _exportTab == 1 && _batchMode;
    private BatchRequest? _batchRequest;
    private Artwork? _batchSkin;
    private CancellationTokenSource? _batchStop;
    private List<BatchItem> _batchRows = [];
    private readonly HashSet<ExportJob> _batchJobs = [];
    private bool _batchStarted, _batchAdding;
    private Action? _refreshBatch;

    private async Task PickBatchFolders()
    {
        int before = _batchFolders.Count;
        var items = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            { Title = Tr("选择包含 maidata.txt 的工程文件夹"), AllowMultiple = true });
        try
        {
            foreach (var item in items)
            {
                if (item.TryGetLocalPath() is not { } path) continue;
                string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (!_batchFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) _batchFolders.Add(folder);
            }
        }
        finally { foreach (var item in items) item.Dispose(); }
        if (_batchFolders.Count == before) return;
        _sourcesOpen = true;
        RebuildBatch();
    }

    private void RebuildBatch()
    {
        if (BatchVideo) BuildExportPanel();
    }

    private BatchRequest BatchSettings()
    {
        if (_batchFolders.Count == 0)
            throw new InvalidOperationException(Tr("请先添加来源工程。"));
        if (!_batchAll && _batchDifficulties.Count == 0) throw new InvalidOperationException(Tr("请至少选择一个难度。"));
        if (!_batchVideo && !_batchCover && !_alsoWave) throw new InvalidOperationException(Tr("请至少选择一种格式。"));
        if (_batchVideo && _badRate) throw new InvalidOperationException(Tr("请检查输出码率或体积。"));
        double at = _batchCover ? ParseExportTime(_batchFrame) : 0;
        if (!double.IsFinite(at) || at is < 0 or > 86400) throw new ArgumentException(Tr("请输入秒数或 分:秒.毫秒。"));
        var mix = OutputMix is { } m ? m with { Detail = [.. m.Detail] } : null;
        var formats = new List<ExportOptions>();
        var (w, h) = Resolutions[_videoSize];
        if (_batchVideo) formats.Add(new(ExportKind.Mp4, w, h, VideoFps, mix, Encoder: _videoEncoder,
            Quality: _videoQuality, AudioKbps: _aacKbps, TargetMegabytes: _rateMode == 2 ? _videoTargetMB : null,
            VideoKbps: _rateMode == 1 ? _videoRate : null, FrameSeconds: _introSource ?? 0,
            Overlay: _videoOverlay, Intro: _introSeconds, Trailer: _introTrailer,
            Lead: WholeLead, CountBeats: CountInActive, CountIn: _countIn, Opening: Opening,
            GpuComposition: _settings.GpuComposition, Incremental: _settings.IncrementalRendering, Layers: _videoLayers));
        if (_alsoWave) formats.Add(new(ExportKind.Wav, Mix: mix, FrameSeconds: _introSource ?? 0,
            Intro: _batchVideo ? _introSeconds : 0, Trailer: _batchVideo && _introTrailer,
            Lead: _batchVideo ? WholeLead : default, CountBeats: _batchVideo && CountInActive, CountIn: _countIn, Opening: _batchVideo ? Opening : default));
        var (cw, ch) = CoverResolutions[_coverSize];
        if (_batchCover) formats.Add(new(_coverJpeg ? ExportKind.Jpeg : ExportKind.Png, cw, ch, FrameSeconds: at));
        return new([.. _batchFolders], BatchDirectory, _batchTemplate, _batchAll ? null : [.. _batchDifficulties],
            [.. formats], _coverLayout, _display);
    }

    // Only the last batch is retained. The rolling queue can safely discard
    // old jobs: failed items are checked again against the repaired files.
    private void ResetBatch()
    {
        if (_batchStop != null || _batchRows.Any(r => r.Active)) return;
        _batchSkin?.Dispose();
        _batchSkin = null;
        _batchRows = [];
        _batchRequest = null;
        _batchFolderName = null;
        _batchJobs.Clear();
        _batchStarted = false;
        RebuildBatch();
    }

    private async Task CheckBatch(bool retry)
    {
        if (_batchStop != null || _batchRows.Any(r => r.Active)) return;
        BatchRequest request;
        try { request = retry ? _batchRequest! : BatchSettings(); }
        catch (Exception ex) { Error(ex.Message); return; }
        var failed = _batchRows.Where(r => r.Failed).ToArray();
        if (retry) request = request with { Roots = failed.Select(r => r.Root).Distinct().ToArray() };
        using var artwork = retry ? null : _art.Snapshot(includeBackground: false);
        using var stop = _batchStop = new CancellationTokenSource();
        var token = stop.Token;
        _refreshBatch?.Invoke();
        try
        {
            if (!_components.Checked && !_components.Busy) await _components.Scan();
            token.ThrowIfCancellationRequested();
            var tool = _components.Active;
            var occupied = _exports.Jobs.Where(j => j.Active).SelectMany(j => j.Outputs).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var scanned = await Task.Run(() => ScanPublication(request, tool, occupied, token), token);
            token.ThrowIfCancellationRequested();
            if (retry)
            {
                foreach (var old in failed)
                {
                    var replacements = scanned.Where(r => r.Root == old.Root &&
                        (old.Id == "" || r.Id == old.Id && (old.Kind == null || old.Kind == r.Kind))).ToList();
                    if (replacements.Count == 0)
                    {
                        old.Problem = scanned.FirstOrDefault(r => r.Root == old.Root && r.Id == "")?.Problem ?? Tr("没有匹配的难度。");
                        continue;
                    }
                    int at = _batchRows.IndexOf(old);
                    _batchRows.RemoveAt(at);
                    _batchRows.InsertRange(at, replacements);
                    if (old.Job != null) _batchJobs.Remove(old.Job);
                }
            }
            else
            {
                _batchSkin?.Dispose();
                _batchSkin = artwork!.Snapshot();
                _batchRequest = request;
                _batchRows = scanned;
            }
            _batchStarted = !_batchRows.Any(r => r.Ready);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex.Message); }
        finally
        {
            _batchStop = null;
            if (!token.IsCancellationRequested) RebuildBatch();
            else _refreshBatch?.Invoke();
        }
    }

    private async Task QueueBatch()
    {
        if (_batchStop != null || _batchStarted || _batchSkin == null) return;
        await ConfirmOverwrite(_batchRows.Where(row => row.Ready && row.Existing != null).Select(row => row.Existing!).ToArray());
        _batchStarted = _batchAdding = true;
        try
        {
            foreach (var row in _batchRows.Where(r => r.Ready))
            {
                var options = row.Options!;
                var snapshot = row.Source! with { Art = options.Still || options.Video ? _batchSkin.Snapshot() : null };
                row.Source = null;
                try
                {
                    var job = new ExportJob(snapshot, options, row.Path)
                    {
                        Replacements = row.Existing == null ? [] : [row.Existing]
                    };
                    _exports.Add(job);
                    row.Job = job;
                    _batchJobs.Add(job);
                }
                catch (Exception ex)
                {
                    snapshot.Dispose();
                    row.Conflict = Path.Exists(row.Path) ||
                        _exports.Jobs.Any(j => j.Active && j.Paths.Contains(row.Path, StringComparer.OrdinalIgnoreCase));
                    row.Problem = row.Conflict ? Tr("输出名称冲突") : ex.Message;
                }
            }
        }
        finally { _batchAdding = false; }
        RefreshJobs();
        RebuildBatch();
        if (!_batchRows.Any(r => r.Active)) ReportBatch();
    }

    private void ReportBatch()
    {
        int ok = _batchRows.Count(r => r.Job?.State == ExportState.Completed);
        int failed = _batchRows.Count(r => r.Failed);
        int cancelled = _batchRows.Count(r => r.Job?.State == ExportState.Cancelled);
        Info(Tr("批量完成") + $"  {ok}   ·   " + Tr("失败") + $"  {failed}   ·   " + Tr("跳过") +
             $"  {_batchRows.Count(r => r.Conflict)}" + (cancelled == 0 ? "" : "   ·   " + Tr("已取消") + $"  {cancelled}"), failed > 0);
    }

    private void BuildBatchPanel(Grid layout, StackPanel body, ScrollViewer scroll)
    {
        void Footer(Control child)
        {
            var bottom = new Border { Child = child, BorderThickness = new(0, 1, 0, 0),
                BorderBrush = Palette.Line, Padding = new Thickness(12, 8) };
            Grid.SetRow(bottom, 2);
            layout.Children.Add(bottom);
        }
        if (_batchRequest != null)
        {
            layout.Children.Remove(scroll);
            var list = new ListBox
            {
                ItemsSource = _batchRows, Background = Brushes.Transparent, Margin = new Thickness(6, 2),
                ItemTemplate = new FuncDataTemplate<BatchItem>((row, _) => BatchLine(row))
            };
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedItem is BatchItem row) SelectBatchChart(row.Root, row.Id);
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            Grid.SetRow(list, 1);
            layout.Children.Add(list);
            var summary = Label("", 12);
            var back = Btn(Tr("返回设置"), ResetBatch);
            var add = Btn(Tr("导出"), () => Run(QueueBatch), true);
            var retry = Btn(Tr("仅重试失败"), () => _ = CheckBatch(true), true);
            var components = Btn(Tr("组件"), () => Run(() => OpenPreferences(3, ComponentCategory.Media)));
            components.IsVisible = _batchRows.Any(row => row.NeedsTool);
            var stop = Btn(Tr("取消批量"), () =>
            {
                if (_batchStop != null) { _batchStop.Cancel(); return; }
                _batchAdding = true;
                try
                {
                    foreach (var job in _batchJobs.Where(j => j.Active).ToArray()) _exports.Cancel(job);
                }
                finally { _batchAdding = false; }
                RefreshJobs();
                _refreshBatch?.Invoke();
            });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { components, stop, retry, add } };
            var destination = Label(_batchRequest.Output, 11);
            destination.TextWrapping = TextWrapping.NoWrap;
            destination.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(destination, _batchRequest.Output);
            Footer(Section(destination, summary, Pair(back, actions, "*,Auto")));
            _refreshBatch = () =>
            {
                int pending = _batchRows.Count(r => r.Active), failed = _batchRows.Count(r => r.Failed);
                int ready = _batchRows.Count(r => r.Ready), done = _batchRows.Count(r => r.Job?.State == ExportState.Completed);
                int cancelled = _batchRows.Count(r => r.Job?.State == ExportState.Cancelled);
                bool busy = pending > 0 || _batchStop != null;
                stop.IsVisible = busy;
                add.IsVisible = !busy && !_batchStarted;
                add.IsEnabled = ready > 0;
                back.IsEnabled = !busy;
                retry.IsVisible = !busy && _batchStarted && failed > 0;
                components.IsEnabled = !busy;
                summary.Text = _batchStop != null ? Tr("正在检查…") :
                    (ready > 0 ? Tr("已就绪") + " " + ready : Tr("已完成") + $" {done}/{_batchRows.Count}") +
                    "   ·   " + Tr("失败") + " " + failed + "   ·   " + Tr("跳过") + " " + _batchRows.Count(r => r.Conflict) +
                    (cancelled == 0 ? "" : "   ·   " + Tr("已取消") + " " + cancelled);
                foreach (var item in list.GetRealizedContainers().OfType<ListBoxItem>())
                    if (item.Content is BatchItem row && item.Presenter?.Child is StackPanel panel)
                        UpdateBatchLine(panel, row);
            };
            _refreshBatch();
            return;
        }

        body.Children.Add(BatchSources());
        void FilterChanged()
        {
            RefreshBatchSelection();
            _refreshExport?.Invoke();
        }
        var filters = new StackPanel { Spacing = 3, IsVisible = !_batchAll };
        var levels = new List<Control>();
        foreach (var id in Enumerable.Range(1, 7).Select(v => v.ToString()))
            levels.Add(CoverCheck(Difficulty(id), _batchDifficulties.Contains(id), on =>
            {
                if (on) _batchDifficulties.Add(id);
                else _batchDifficulties.Remove(id);
                FilterChanged();
            }));
        levels.Add(CoverCheck(Tr("其他难度"), _batchDifficulties.Contains("*"), on =>
        {
            if (on) _batchDifficulties.Add("*"); else _batchDifficulties.Remove("*");
            FilterChanged();
        }));
        for (int i = 0; i < levels.Count; i += 2) filters.Children.Add(Pair(levels[i], levels[i + 1]));
        body.Children.Add(CoverCheck(Tr("全部难度"), _batchAll, on =>
        {
            _batchAll = on;
            filters.IsVisible = !on;
            FilterChanged();
        }));
        body.Children.Add(filters);
        var formats = Heading(Tr("输出格式"));
        ToolTip.SetTip(formats, Tr("整曲输出，沿用视频、混音及封面页的设置。"));
        body.Children.Add(formats);
        var frame = new TextBox { Text = _batchFrame, PlaceholderText = "00:00.000" };
        frame.TextChanging += (_, _) => { _batchFrame = frame.Text ?? ""; _refreshBatch?.Invoke(); };
        var time = RowOf(Tr("取帧时间"), frame);
        ToolTip.SetTip(time, Tr("各曲共用的封面取帧时间，单位为秒。"));
        var formatsRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 5 };
        void Format(string label, bool enabled, Action<bool> change)
        {
            var toggle = new ToggleButton { Content = label, IsChecked = enabled, MinHeight = 30,
                HorizontalAlignment = HorizontalAlignment.Stretch };
            toggle.Click += (_, _) =>
            {
                change(toggle.IsChecked == true);
                _refreshExport?.Invoke();
            };
            Grid.SetColumn(toggle, formatsRow.Children.Count);
            formatsRow.Children.Add(toggle);
        }
        Format("MP4", _batchVideo, on => _batchVideo = on);
        Format("WAV", _alsoWave, on => _alsoWave = on);
        Format(_coverJpeg ? "JPEG" : "PNG", _batchCover, on => _batchCover = on);
        body.Children.Add(formatsRow);
        body.Children.Add(time);
        body.Children.Add(Heading(Tr("命名模板")));
        var name = new TextBox { Text = _batchTemplate, MaxLength = 180, FontSize = 12 };
        name.TextChanging += (_, _) => { _batchTemplate = name.Text ?? ""; _refreshBatch?.Invoke(); };
        ToolTip.SetTip(name, "{folder}   {title}   {artist}   {difficulty}   {level}   {designer}   {id}");
        body.Children.Add(name);
        var tokens = Choice(["{title}", "{artist}", "{difficulty}", "{level}", "{designer}", "{id}", "{folder}"]);
        var insert = Btn(Tr("插入字段"), () =>
        {
            int at = name.CaretIndex;
            string token = (string)tokens.SelectedItem!;
            name.Text = (name.Text ?? "").Insert(at, token);
            name.CaretIndex = at + token.Length;
            name.Focus();
        });
        body.Children.Add(Pair(tokens, insert, "*,Auto"));
        var output = PathPicker("batch-path", Tr("选择输出目录"), () => BatchDirectory, async () =>
        {
            var path = await ChooseFolder(Tr("选择输出目录"), _batchOutput ?? OutputDirectory);
            if (path == null) return;
            _batchOutput = Path.GetFullPath(path);
        }, out _);
        var scan = Btn(Tr("检查清单"), () => _ = CheckBatch(false), true);
        var cancel = Btn(Tr("取消"), () => _batchStop?.Cancel());
        var reason = Label("", 11, Palette.Warning);
        var batchMode = BatchEntry();
        Footer(Section(batchMode, Rule(), output, Pair(reason, new StackPanel
            { Orientation = Orientation.Horizontal, Children = { scan, cancel } }, "*,Auto")));
        _refreshBatch = () =>
        {
            bool busy = _batchStop != null;
            body.IsEnabled = output.IsEnabled = batchMode.IsEnabled = !busy;
            foreach (var page in layout.Children.OfType<ScrollViewer>()) page.IsEnabled = !busy;
            scan.IsVisible = !busy;
            cancel.IsVisible = busy;
            time.IsVisible = _batchCover;
            if (BatchVideo) RefreshBatchPrompt();
            if (_batchFolders.Count == 0)
            {
                reason.Text = "";
                scan.IsEnabled = false;
                return;
            }
            try
            {
                BatchSettings();
                reason.Text = busy ? Tr("正在检查…") : "";
                scan.IsEnabled = true;
            }
            catch (Exception e) { reason.Text = e.Message; scan.IsEnabled = false; }
        };
        _refreshBatch();
    }

    private static StackPanel BatchLine(BatchItem row)
    {
        var result = Section(Label("", 12, Palette.Text), Label("", 11));
        result.Spacing = 2;
        UpdateBatchLine(result, row);
        return result;
    }

    private static void UpdateBatchLine(StackPanel panel, BatchItem row)
    {
        var name = (TextBlock)panel.Children[0];
        var status = (TextBlock)panel.Children[1];
        name.Text = row.Path.Length == 0 ? Path.GetFileName(row.Root) + "  " + (row.Id.Length > 0 ? Difficulty(row.Id) : "") :
            Path.GetFileName(row.Path);
        name.TextWrapping = TextWrapping.Wrap;
        string? error = row.Problem ?? row.Job?.Error;
        string state = row.Conflict ? Tr("跳过") : row.Failed ? Tr("失败") : row.Job == null ?
            (row.Existing == null ? Tr("已就绪") : Tr("覆盖")) : JobText(row.Job);
        status.Text = state + "   ·   " + (error ?? Path.GetFileName(row.Root));
        status.MaxLines = 2;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        status.Foreground = row.Conflict ? Palette.Warning : row.Failed ? Palette.Danger : Palette.Accent;
        ToolTip.SetTip(panel, row.Root + Environment.NewLine + row.Path + (error == null ? "" : Environment.NewLine + error));
    }
}
