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
        var modes = Options([Tr("默认模式"), Tr("MajdataAlpha 模式")], 0, i =>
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
        string from = Tr("默认模式"), to = Tr("MajdataAlpha 模式");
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
            if (await Dialog(title, [Label(Tr("无法无损转回默认模式。请先修改不兼容的 Simai 写法。")),
                Label(problem, 13, Palette.Warning)], Tr("定位到正文"), Tr("取消")) == 1)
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
        if (!_editor.ConvertMode(target)) return;
        _draftRedo = null;
        Reload();
        Info(to + Tr("   ·   Ctrl+Z 撤销"));
    }

    private void RevealAlpha(SourceSpan span)
    {
        if (ExportPane.IsVisible) CloseExport();
        _showCode = true;
        if (_preview) SetPreview(false);
        ApplyPanels();
        int at = Math.Clamp(span.Start - SourceChart.BodySpan.Start, 0, Body.Length);
        Code.CaretIndex = Code.SelectionStart = at;
        Code.SelectionEnd = Math.Min(Body.Length, at + span.Length);
        Dispatcher.UIThread.Post(() => { Code.Focus(); _presenter?.Reveal(at); }, DispatcherPriority.Loaded);
    }

    private void OpenAlphaTools()
    {
        FlushText();
        if (_transport.Running) Pause();
        if (!Doc.MajdataAlpha) return;
        var menu = new ContextMenu();
        void ActionItem(string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => Guard(action);
            menu.Items.Add(item);
        }
        ActionItem(_alphaStop != null ? Tr("取消校验") : Tr("原版校验"), () => StartAlpha(true, _seconds, Duration));
        ActionItem(Tr("原版预览"), () =>
        {
            var start = _seconds;
            SetPreview(true);
            SeekOutput(start);
            Run(Audition);
        });
        ActionItem(Tr("组件设置"), () => Run(() => ShowPreferences(3)));
        if (Drafts.ContainsKey(_id)) { menu.Open(AlphaTools); return; }
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = Tr("在播放头插入演出指令") + "   " + Clock(At(CursorBeat)), IsEnabled = false });
        void Add(string label, string command)
        {
            var item = new MenuItem { Header = label };
            ToolTip.SetTip(item, command);
            item.Click += (_, _) => Guard(() => InsertAlphaCommand(command));
            menu.Items.Add(item);
        }
        Add(Tr("字幕") + "   TEXT", "<TEXT*(\"" + Tr("字幕") + "\",2,origin=Center)>");
        Add(Tr("音符颜色") + "   COLOR", "<COLOR*00BBFF>");
        Add(Tr("颜色渐变") + "   COLORV", "<COLORV*(FF7737,00BBFF,4:1,linear)>");
        Add(Tr("音符大小") + "   SIZE", "<SIZE*1.25>");
        Add(Tr("不透明度") + "   ALPHA", "<ALPHA*0.5>");
        Add(Tr("音符旋转") + "   ANGLE", "<ANGLE*45>");
        Add("SV", "<SV*1.5>");
        Add("HS", "<HS*1.5>");
        Add("BOUNCE", "<BOUNCE*4:1>");
        Add("JLINE", "<JLINE*(00BBFF,8:1)>");
        Add(Tr("视觉音符") + "   FAKE", "<FAKE*True>");
        Add(Tr("恢复音符外观"), "<COLOR*NULL><COLORV*NULL><SIZE*NULL><ALPHA*NULL><ANGLE*NULL><FAKE*False><BOUNCE*NULL>");
        menu.Items.Add(new Separator());
        Add(Tr("镜头旋转") + "   ROTATE", "<ROTATE*(True,45,4:1)>");
        Add(Tr("镜头移动") + "   MOVE", "<MOVE*(True,0.1,0,4:1)>");
        Add(Tr("镜头缩放") + "   ZOOM", "<ZOOM*(True,0.2,4:1)>");
        Add(Tr("恢复镜头"), "<ROTATE*(False,4:1)><MOVE*(False,4:1)><ZOOM*(False,4:1)>");
        Add(Tr("叠加流") + "   @", "@*{8}1,2,*@");
        menu.Open(AlphaTools);
    }

    private void InsertAlphaCommand(string command)
    {
        BeforeEdit();
        var (next, index) = ChartEdit.InsertAlpha(Doc, SourceChart, CursorBeat, command);
        if (!_editor.Apply(next, [], Tr("插入演出指令"))) return;
        _draftRedo = null;
        Reload();
        RevealAlpha(new SourceSpan(index, command.Length));
    }

    private Dictionary<string, ExportFile> AlphaFiles()
    {
        var root = _session?.RootDirectory ?? _archiveRoot ?? Path.GetDirectoryName(_openedSource);
        return CaptureAlphaFiles(Doc, root, AudioPath, _background, VideoPath);
    }

    internal static Dictionary<string, ExportFile> CaptureAlphaFiles(SimaiDocument doc, string? root,
        string? audio, string? image, string? video)
    {
        var files = AlphaAssets.Collect(doc, root);
        foreach (var (stem, source) in new[] { ("track", audio), ("bg", image), ("pv", video) })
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
