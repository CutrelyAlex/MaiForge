// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Threading;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private async Task<bool?> ChooseChartMode()
    {
        bool alpha = false;
        var hint = Label(Tr("使用标准 Simai 语法。"));
        var modes = Options([LocalizedAlpha("标准 Simai", "Standard Simai", "標準 Simai"), Tr("MajdataAlpha 模式")], 0, i =>
        {
            alpha = i == 1;
            hint.Text = alpha ? Tr("支持扩展指令和叠加流。仅当全部难度符合标准 Simai 时可转回。")
                : Tr("使用标准 Simai 语法。");
        });
        return await Dialog(Tr("新建空谱"), [modes, hint], Tr("创建"), Tr("取消")) == 1 ? alpha : null;
    }

    private async Task ConvertChartMode()
    {
        CheckDrafts();
        Pause();
        bool target = !Doc.MajdataAlpha;
        string title = Tr("工程转换");
        string from = LocalizedAlpha("标准 Simai", "Standard Simai", "標準 Simai"), to = Tr("MajdataAlpha 模式");
        if (!target) (from, to) = (to, from);
        try
        {
            if (!target) Doc.ConvertMode(false);
        }
        catch (SimaiParseException ex)
        {
            var chart = Doc.Difficulties.LastOrDefault(c => c.BodySpan.Start <= ex.Offset) ?? SourceChart;
            int local = Math.Clamp(ex.Offset - chart.BodySpan.Start, 0, chart.BodySpan.Length);
            var pos = SimaiDocument.LocateInBody(Doc.Text[chart.BodySpan.Start..chart.BodySpan.End], local);
            string problem = Fmt($"{Difficulty(chart.Id)} 正文第 {pos.Line} 行第 {pos.Column} 列　{ex.Reason}");
            if (await Dialog(title, [Label(LocalizedAlpha("无法无损转回标准 Simai。请先修改不兼容的写法。", "Resolve incompatible expressions before converting to standard Simai.", "標準 Simai へ変換するには、非対応の記法を修正してください。")),
                Label(problem, 13, Palette.Warning)], Tr("定位"), Tr("取消")) == 1)
            {
                SelectDifficulty(chart.Id);
                var span = chart.Events.FirstOrDefault(e => e.Span.Start <= ex.Offset && e.Span.End > ex.Offset)?.Span
                    ?? new SourceSpan(chart.BodySpan.Start + local, Math.Min(1, chart.BodySpan.Length - local));
                RevealAlpha(span);
            }
            return;
        }
        if (await Dialog(title, [Label(from + "   →   " + to, 16, Palette.Text),
                Label(target ? Tr("支持扩展指令和叠加流。仅当全部难度符合标准 Simai 时可转回。")
                    : Tr("全部难度均可用标准 Simai 解析，转换将保留原文。"))],
            Tr("转换"), Tr("取消")) != 1) return;
        if (!target && _editor.SheetDirty)
        {
            var message = LocalizedAlpha("切换前需保存媒体剪辑。标准 Simai 工程将保留文件，但不播放这些剪辑。",
                "Save the media edits first. Standard Simai keeps the files but skips these clips.",
                "先にメディアの編集を保存してください。標準 Simai ではファイルを保持し、クリップを再生しません。");
            if (await Dialog(title, [Label(message)], Tr("保存"), Tr("取消")) != 1 || !await SaveProject(false)) return;
        }
        if (!_editor.ConvertMode(target)) return;
        _draftRedo = null;
        Reload();
        Info(to + Tr("   ·   Ctrl+Z 撤销"));
    }

    private Button LocateSource(SourceSpan span)
    {
        var button = SmallButton(Tr("定位"), () => RevealAlpha(span));
        ToolTip.SetTip(button, Tr("定位到正文"));
        return button;
    }

    private void RevealAlpha(SourceSpan span)
    {
        if (ExportPane.IsVisible) CloseExport();
        _showCode = true;
        if (_preview) SetPreview(false);
        ApplyPanels();
        HighlightAlpha(span, true);
    }

    private void HighlightAlpha(SourceSpan span, bool focus = false)
    {
        int size = Code.Text?.Length ?? 0;
        int at = Math.Clamp(span.Start - SourceChart.BodySpan.Start, 0, size);
        if (!focus && MarkLargeSpan(at, Math.Min(size - at, span.Length))) return;
        _presenter?.Mark();
        bool syncing = _sync;
        _sync = true;
        try
        {
            Code.CaretIndex = Code.SelectionStart = at;
            Code.SelectionEnd = Math.Min(size, at + span.Length);
        }
        finally { _sync = syncing; }
        var doc = Doc;
        Dispatcher.UIThread.Post(() =>
        {
            if (doc != Doc || Code.SelectionStart != at) return;
            if (focus) Code.Focus();
            _presenter?.Reveal(at);
        }, DispatcherPriority.Loaded);
    }

    private Dictionary<string, ExportFile> AlphaFiles()
    {
        var root = _session?.RootDirectory ?? _archiveRoot ?? Path.GetDirectoryName(_openedSource);
        var files = AlphaAssets.Collect(Doc, root, CurrentSheet);
        foreach (var (stem, source) in new[] { ("track", AudioPath), ("bg", _background), ("pv", VideoPath) })
        {
            if (source == null) continue;
            var key = stem + Path.GetExtension(source);
            if (files.TryGetValue(key, out var path))
            {
                if (!path.Equals(source, StringComparison.OrdinalIgnoreCase))
                    throw new IOException(Tr("素材名称无效或重复。") + " " + path);
                files.Remove(key);
            }
        }
        return files.ToDictionary(p => p.Key, p => ExportFile.Capture(p.Value)!, StringComparer.OrdinalIgnoreCase);
    }

    internal static async Task CopyExtras(IReadOnlyDictionary<string, ExportFile>? files,
        string folder, CancellationToken token)
    {
        if (files == null) return;
        foreach (var (name, file) in files)
        {
            var target = AlphaAssets.LocalPath(folder, name);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            await Copy(file, target, token);
        }
    }

    private static async Task Copy(ExportFile file, string destination, CancellationToken token)
    {
        await using var stream = file.Open();
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        await stream.CopyToAsync(output, token);
    }
}
