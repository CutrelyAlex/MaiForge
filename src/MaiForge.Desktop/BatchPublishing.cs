// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using System.Text.RegularExpressions;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed record BatchRequest(string[] Roots, string Output, string Template, string[]? Difficulties,
    ExportOptions[] Formats, CoverLayout Layout, Display Display);

internal sealed class BatchItem(string root, string id, ExportKind? kind, string path)
{
    public string Root => root;
    public string Id => id;
    public ExportKind? Kind => kind;
    public string Path => path;
    public ExportOptions? Options;
    public ExportSnapshot? Source;
    public ExportJob? Job;
    public string? Problem;
    public ExportFile? Existing;
    public bool Conflict;
    public bool NeedsTool;
    public bool Ready => Job == null && Problem == null && Source != null;
    public bool Failed => !Conflict && (Problem != null || Job?.State == ExportState.Failed);
    public bool Active => Job?.Active == true;
}

public sealed partial class MainWindow
{
    private static readonly Regex BatchToken = new(@"\{(title|artist|folder|id|difficulty|level|designer)\}",
        RegexOptions.CultureInvariant);

    internal static string BatchName(string template, string root, SimaiDocument doc, SimaiDifficulty chart, ExportKind kind)
    {
        if (BatchToken.Replace(template, "").IndexOfAny(['{', '}']) >= 0)
            throw new FormatException(Tr("命名模板包含未知字段。"));
        string raw = BatchToken.Replace(template, m => m.Groups[1].Value switch
        {
            "folder" => Path.GetFileName(root), "id" => chart.Id, "difficulty" => Difficulty(chart.Id),
            "level" => chart.Level ?? "", "artist" => doc.Metadata.Artist ?? "", "designer" => chart.Designer ?? "",
            _ => doc.Metadata.Title ?? Path.GetFileName(root)
        });
        // Treat values as file-name fragments on every platform, including Re:MASTER.
        string stem = FileStem(raw);
        if (stem.Length == 0 || Encoding.UTF8.GetByteCount(stem) > 250)
            throw new FormatException(Tr("文件名为空或过长。"));
        return stem + (kind switch { ExportKind.Mp4 => ".mp4", ExportKind.Wav => ".wav", ExportKind.Jpeg => ".jpg", _ => ".png" });
    }

    private static string FileStem(string raw)
    {
        string stem = string.Concat(raw.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c))
            .Trim().TrimEnd('.', ' ').Normalize();
        if (Regex.IsMatch(stem, @"^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)", RegexOptions.IgnoreCase)) stem = "_" + stem;
        return stem;
    }

    private static ExportFile SongAudio(string root, MaiForgeProjectFile project)
    {
        string? path = ResolveMedia(root, project.AudioFile, AudioExtensions, "track", "music");
        if (path == null && project.AudioFile == null)
        {
            var choices = Directory.EnumerateFiles(root)
                .Where(f => AudioExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).Take(2).ToArray();
            if (choices.Length > 1) throw new IOException(Tr("存在多份音频，请在工程中指定原曲。"));
            path = choices.FirstOrDefault();
        }
        return ExportFile.Capture(path) ?? throw new FileNotFoundException(Tr("找不到工程音频，请重新导入。") + " " + project.AudioFile);
    }

    private static async Task<ExportVideo?> SongVideo(string root, MaiForgeProjectFile project, SimaiDocument doc,
        Ffmpeg? tool, CancellationToken token)
    {
        var track = ReadVideoTrack(root, project);
        if (track == null)
        {
            string? name = project.VideoFile;
            if (name == null)
            {
                var field = Regex.Match(doc.Text, @"(?im)^[ \t]*&video[ \t]*=[ \t]*([^\r\n]+)");
                if (field.Success && field.Groups[1].Value.Trim() is { Length: > 0 } pv) name = pv;
            }
            var legacy = ResolveMedia(root, name, VideoExtensions, "pv", "bg", "bga");
            if (legacy == null && name != null) throw new FileNotFoundException(Tr("缺少素材") + "  " + name);
            if (legacy == null) return null;
            if (tool?.Supports(MediaFeature.Video) != true) throw new NotSupportedException(Tr("需要音视频组件") + " · " + Tr("视频解码"));
            long ms = await BackgroundReader.DurationMs(legacy, tool, token);
            track = new([new VideoClip(legacy, ms, 0, 0, ms, VideoTail.Hold)]);
        }
        if (!track.Visible) return null;
        var missing = track.Clips.Where(c => !File.Exists(c.Source)).Select(c => Path.GetFileName(c.Source)).Distinct().ToArray();
        if (missing.Length != 0) throw new FileNotFoundException(Tr("缺少素材") + "  " + string.Join(", ", missing));
        return ExportVideo.Capture(track);
    }

    private static bool IncludesDifficulty(IReadOnlyCollection<string>? ids, string id) =>
        ids == null || ids.Contains(id) || ids.Contains("*") && (id.Length != 1 || id[0] is < '1' or > '7');

    private static async Task<List<BatchItem>> ScanPublication(BatchRequest request, Ffmpeg? tool,
        HashSet<string> occupied, CancellationToken token)
    {
        if (File.Exists(request.Output)) throw new IOException(Tr("输出路径已被文件占用。") + " " + request.Output);
        var rows = new List<BatchItem>();
        if (tool?.Unchanged() != true) tool = null;
        foreach (var root in request.Roots)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var broken = new Dictionary<string, string>();
                var (doc, project) = await MaiForgeProjectSession.ReadForExportAsync(root,
                    (id, error) => broken[id] = error.Message, token);
                bool Include(string id) => IncludesDifficulty(request.Difficulties, id);
                var charts = doc.Difficulties.Where(c => Include(c.Id)).ToList();
                foreach (var (id, reason) in broken.Where(x => Include(x.Key)))
                    rows.Add(new(root, id, null, "") { Problem = reason });
                if (charts.Count == 0)
                {
                    if (!broken.Keys.Any(Include)) rows.Add(new(root, "", null, "") { Problem = Tr("没有匹配的难度。") });
                    continue;
                }

                // Resolve once per song and only for the formats that consume this material.
                var audio = new Lazy<ExportFile>(() => SongAudio(root, project));
                var jacket = new Lazy<ExportFile?>(() =>
                {
                    string? path = ResolveMedia(root, project.BackgroundFile, ImageExtensions, "bg", "background", "jacket");
                    if (path == null && project.BackgroundFile != null)
                        throw new FileNotFoundException(Tr("缺少素材") + "  " + project.BackgroundFile);
                    return ExportFile.Capture(path);
                });
                var video = new Lazy<Task<ExportVideo?>>(() => SongVideo(root, project, doc, tool, token));
                foreach (var chart in charts)
                foreach (var format in request.Formats)
                {
                    token.ThrowIfCancellationRequested();
                    var row = new BatchItem(root, chart.Id, format.Kind, "");
                    try
                    {
                        var name = BatchName(request.Template, root, doc, chart, format.Kind);
                        row = new(root, chart.Id, format.Kind, Path.Combine(request.Output, name));
                        var options = format.Still || format.Overlay || format.Video && format.Intro > 0
                            ? format with { Card = MakeCard(request.Layout, doc, chart) } : format;
                        var problems = new List<string>();
                        ExportFile? sound = null, image = null;
                        ExportVideo? pv = null;
                        if (!options.Still)
                        {
                            try { sound = audio.Value; }
                            catch (Exception ex) { problems.Add(ex.Message); }
                        }
                        var native = AlphaComponent.ForExport(doc.MajdataAlpha, options);
                        if (options.UsesVideo || native != null)
                        {
                            try { pv = await video.Value; }
                            catch (OperationCanceledException) { throw; }
                            catch (NotSupportedException ex) { row.NeedsTool = true; problems.Add(ex.Message); }
                            catch (Exception ex) { problems.Add(ex.Message); }
                        }
                        bool hasJacket = (options.Still || options.Video && options.Intro > 0) && request.Layout.Layers.Any(l =>
                            l.Kind == CoverElement.Jacket && l.Visible && l.Opacity > 0);
                        if (options.UsesVideo || native != null || hasJacket || options.Still && request.Layout.UsesCard)
                        {
                            try
                            {
                                image = jacket.Value;
                                if (hasJacket && image == null) problems.Add(Tr("缺少素材") + "  " + Tr("曲绘"));
                            }
                            catch (Exception ex) { problems.Add(ex.Message); }
                        }
                        if (options.Still && !request.Layout.Layers.Any(l => l.Visible && l.Opacity > 0 &&
                            (l.Kind != CoverElement.Frame || options.UsesVideo))) problems.Add(Tr("请至少显示一个图层。"));
                        var needs = options.Needs(sound?.Path, sound != null, pv != null);
                        if (native != null && (options.Video || pv != null)) needs |= MediaFeature.Video;
                        if (native != null && pv is { Track.CanCopy: false }) needs |= MediaFeature.H264;
                        var missing = needs & ~(tool?.Features ?? MediaFeature.None);
                        row.NeedsTool |= missing != 0;
                        if (missing != 0) problems.Add(Tr("需要音视频组件") + "  " + Capabilities(missing));
                        if (problems.Count != 0) row.Problem = string.Join("  ·  ", problems);
                        else
                        {
                            var display = options.Still && options.Card?.Layout.Brightness is int b ? request.Display with { Brightness = b } : request.Display;
                            row.Options = options;
                            row.Source = new(doc, chart.Id, display, null, null, sound, image, null,
                                needs == MediaFeature.None ? null : tool, null, pv, 0,
                                native == null ? null : CaptureAlphaFiles(doc, root, sound?.Path, image?.Path, pv?.Files.FirstOrDefault()?.Path), native);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { row.Problem = ex.Message; }
                    rows.Add(row);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { rows.Add(new(root, "", null, "") { Problem = ex.Message }); }
        }
        // Never pick an arbitrary winner for a duplicate template.
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (row.Source?.Audio is { } audio) sources.Add(audio.Path);
            if (row.Source?.Image is { } image) sources.Add(image.Path);
            if (row.Source?.ExtraFiles is { } extra) sources.UnionWith(extra.Values.Select(f => f.Path));
            if (row.Source?.Composition is { } pv) sources.UnionWith(pv.Files.Select(file => file.Path));
        }
        foreach (var group in rows.Where(row => row.Path.Length != 0).GroupBy(row => row.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() == 1 && !occupied.Contains(group.Key) && !Directory.Exists(group.Key) && !sources.Contains(group.Key))
            {
                if (File.Exists(group.Key)) group.First().Existing = ExportFile.Capture(group.Key);
                continue;
            }
            foreach (var row in group)
            {
                row.Conflict = true;
                row.Problem = Tr("输出名称冲突") + (row.Problem == null ? "" : "  ·  " + row.Problem);
                row.Source = null;
            }
        }
        return rows;
    }
}
