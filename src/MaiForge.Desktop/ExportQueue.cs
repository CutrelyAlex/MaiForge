// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// Owners and borrowers are acquired and released on the UI thread. Only the
// immutable payload crosses to the render worker.
internal sealed class SharedAsset(Action release) : IDisposable
{
    private int _owners = 1;
    public SharedAsset Retain() { ++_owners; return this; }
    public void Dispose() { if (--_owners == 0) release(); }
}

internal enum ExportKind { Folder, Zip, Adx, Text, Mp4, Wav, Mp4AndWav, Gif, Media, Png, Jpeg }
internal enum ExportEncoder { Automatic, Software }
internal enum ExportState { Waiting, Running, Completed, Cancelled, Failed }
internal enum ExportStep { Prepare, Package, Mix, Render, Publish }

internal sealed record ExportOptions(ExportKind Kind, int Width = 1920, int Height = 1080, int Fps = 60,
    SoundMix? Mix = null, ExportRange? Range = null, bool CopyGif = false, MediaEdit? Edit = null,
    ExportEncoder Encoder = ExportEncoder.Software, int Quality = 18, int AudioKbps = 192, double? TargetMegabytes = null, double FrameSeconds = 0, int? VideoKbps = null,
    CoverCard? Card = null, bool Overlay = false, double Intro = 0, bool Trailer = false, LeadIn Lead = default, bool CountBeats = false,
    IntroSettings Opening = default, bool GpuComposition = false, bool Incremental = true,
    VideoLayers? Layers = null, CountInPlacement CountIn = CountInPlacement.Countdown)
{
    public bool Still => Kind is ExportKind.Png or ExportKind.Jpeg;
    public bool UsesVideo => Video || Still && (Card?.Layout.UsesFrame ?? true) && !(Kind == ExportKind.Png && Card?.Layout.Transparent == true);
    public bool Chart => Kind is ExportKind.Folder or ExportKind.Zip or ExportKind.Adx or ExportKind.Text;
    public bool Video => Kind is ExportKind.Mp4 or ExportKind.Mp4AndWav or ExportKind.Gif;
    public bool WritesWave => Kind is ExportKind.Wav or ExportKind.Mp4AndWav;
    public bool Package => Chart && Kind != ExportKind.Text;
    public bool IncludesAudio(bool hasTrack) => WritesWave || Kind == ExportKind.Mp4 &&
        (hasTrack || Mix != null || Intro > 0 || CountBeats);

    public ExportRange Timeline(ExportRange range) => Intro + Lead.Duration > 0
        ? new(range.Start - (Intro + Lead.Duration), range.End) : range;

    // Leave 2.5% for muxing and rate-control variation, as in the two-pass encoder.
    public int? VideoRate(double seconds, bool audio)
    {
        if (TargetMegabytes is not { } mb) return VideoKbps;
        double available = mb * 7800 / seconds - (audio ? AudioKbps : 0);
        if (available < 40) throw new ArgumentException(Tr("体积上限过小，请提高上限或缩短区间。"));
        return (int)Math.Min(80000, available);
    }

    public MediaFeature Needs(string? audio, bool pending, bool video)
    {
        if (Edit != null) return Edit.Video ? MediaFeature.Video | MediaFeature.H264 : MediaFeature.Audio;
        if (Chart) return Kind == ExportKind.Adx && audio != null &&
            Path.GetExtension(audio).ToLowerInvariant() is not (".mp3" or ".ogg") ? MediaFeature.Vorbis : MediaFeature.None;
        var needs = UsesVideo && video ? MediaFeature.Video : MediaFeature.None;
        if (Kind == ExportKind.Gif) return needs | MediaFeature.Gif;
        if (pending && !Still) needs |= MediaFeature.Audio;
        if (Video) needs |= MediaFeature.H264 | (IncludesAudio(audio != null) ? MediaFeature.Aac : MediaFeature.None);
        return needs;
    }
}

// External sources can change between enqueue and retry. Refuse a different
// file and hold a read lock for the duration of the copy or decoder session.
internal sealed record ExportFile(string Path, long Size, DateTime Modified)
{
    public static ExportFile? Capture(string? path)
    {
        if (path == null) return null;
        var file = new FileInfo(path);
        return new(file.FullName, file.Length, file.LastWriteTimeUtc);
    }
    public FileStream Open()
    {
        var input = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        try
        {
            if (input.Length == Size && File.GetLastWriteTimeUtc(Path) == Modified) return input;
            throw new IOException(Tr("素材已变化，请重新导出。") + " " + Path);
        }
        catch { input.Dispose(); throw; }
    }
}

internal sealed record ExportVideo(VideoTrack Track, ExportFile[] Files)
{
    public static ExportVideo Capture(VideoTrack track) =>
        new(track, track.Clips.Select(c => c.Source).Distinct().Select(p => ExportFile.Capture(p)!).ToArray());

    public IDisposable Open() => Open(Files);

    internal static IDisposable Open(IEnumerable<ExportFile> files)
    {
        List<FileStream> inputs = [];
        var lease = new SharedAsset(() => inputs.ForEach(input => input.Dispose()));
        try
        {
            foreach (var file in files) inputs.Add(file.Open());
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }
}

internal sealed record ExportAlpha(AlphaMediaPlan Plan, ExportFile[] Files, MediaFeature Needs)
{
    public static ExportAlpha? Capture(SimaiDifficulty chart, string? root, ExportOptions options, AlphaMediaSheet? sheet = null)
    {
        if (!chart.MajdataAlpha || options.Chart || options.Edit != null) return null;
        var plan = AlphaMediaPlan.Read(chart, root, sheet);
        var needs = MediaFeature.None;
        bool sound = !options.Still && options.Kind != ExportKind.Gif;
        if (plan.HasAudio && sound)
            needs |= MediaFeature.Audio | (options.Video ? MediaFeature.Aac : MediaFeature.None);
        if (options.UsesVideo && plan.Clips.Any(c => c.Track == 0 && !c.IsStillImage)) needs |= MediaFeature.Video;
        var paths = plan.Clips.Where(c => c.Track == 1 ? sound : options.UsesVideo).Select(c => c.SourcePath);
        if (options.UsesVideo) paths = paths.Concat(Artwork.AlphaPaths(chart));
        var files = paths.Distinct().Select(name => root == null
            ? throw new FileNotFoundException(Tr("缺少素材") + " " + name)
            : ExportFile.Capture(AlphaAssets.LocalPath(root, name))!).ToArray();
        return new(plan, files, needs);
    }
}

internal sealed record ExportSnapshot(SimaiDocument Document, string Difficulty, Display Display, Artwork? Art,
    AudioTrack? Track, ExportFile? Audio, ExportFile? Image, ExportFile? Video, Ffmpeg? Tool, SharedAsset? Archive,
    ExportVideo? Composition, double PackageEnd, IReadOnlyDictionary<string, ExportFile>? ExtraFiles = null, string? AlphaDirectory = null, ExportAlpha? Inputs = null,
    AlphaMediaSheet? PackageSheet = null) : IDisposable
{
    public void Dispose() { Art?.Dispose(); Archive?.Dispose(); }
}

internal readonly record struct ExportProgress(ExportStep Step, int Percent);

internal sealed class ExportJob(ExportSnapshot snapshot, ExportOptions options, string target)
{
    public string Title { get; } = snapshot.Document.Metadata.Title ?? Path.GetFileName(target);
    public string Difficulty { get; } = snapshot.Difficulty;
    public ExportOptions Options { get; private set; } = options;
    public string Target { get; } = target;
    public string[] Paths { get; } = options.Kind == ExportKind.Mp4AndWav ? [target, Path.ChangeExtension(target, ".wav")] : [target];
    public ExportState State { get; internal set; }
    public ExportProgress Progress { get; internal set; }
    public string? Codec { get; internal set; }
    public long OutputBytes { get; internal set; }
    internal int? EstimateKey { get; init; }
    public string? Error { get; internal set; }
    public bool Active => State is ExportState.Waiting or ExportState.Running;
    public ExportSnapshot? Snapshot { get; private set; } = snapshot;
    public bool CanRetry => !Active && Snapshot != null;
    internal CancellationTokenSource? Stop { get; set; }
    internal void Release()
    {
        Snapshot?.Dispose();
        Snapshot = null;
        // Completed history rows must not retain the decoded transition layers.
        // A failed job keeps its original pack until retry or removal.
        if (Options.Opening.Pack != null)
            Options = Options with { Opening = Options.Opening with { Pack = null } };
    }

    // A confirmation is tied to the specific files shown, including the WAV
    // companion. Never grant blanket permission for a directory or a retry.
    public ExportFile[] Replacements { get; set; } = [];
    private readonly string[]? _packagePaths = options.Kind == ExportKind.Folder ? PackagePaths(target, snapshot) : null;
    public string[] Outputs => _packagePaths ?? Paths;

    private static string[] PackagePaths(string folder, ExportSnapshot source)
    {
        List<string> names = ["maidata.txt"];
        if (source.Audio != null) names.Add("track" + Path.GetExtension(source.Audio.Path).ToLowerInvariant());
        if (source.Image != null) names.Add("bg" + Path.GetExtension(source.Image.Path).ToLowerInvariant());
        if (source.Composition != null) names.Add("pv.mp4");
        else if (source.Video != null) names.Add("pv" + Path.GetExtension(source.Video.Path).ToLowerInvariant());
        if (source.ExtraFiles != null) names.AddRange(source.ExtraFiles.Keys);
        if (source.PackageSheet != null) names.Add(AlphaAssets.Timeline);
        return names.Select(name => AlphaAssets.LocalPath(folder, name)).ToArray();
    }

    public void CheckDestination()
    {
        if (Options.Kind == ExportKind.Folder && File.Exists(Target)) throw new IOException(Tr("输出路径已被文件占用。") + " " + Target);
        foreach (var path in Outputs)
        {
            if (Options.Kind == ExportKind.Folder) AlphaAssets.LocalPath(Target, Path.GetRelativePath(Target, path));
            if (Directory.Exists(path) || File.Exists(path) && !Replacements.Contains(ExportFile.Capture(path)))
                throw new IOException(Tr("目标已变化，请重新导出。") + " " + path);
        }
    }
}

// One FIFO consumer per window. All queue state and callbacks stay on the UI
// thread. Closing the flyout or switching projects never cancels the worker.
internal sealed class ExportQueue
{
    private readonly List<ExportJob> _jobs = [];
    public IReadOnlyList<ExportJob> Jobs => _jobs;
    public bool Busy => _jobs.Any(j => j.Active);
    public event Action? Changed;
    public event Action<ExportJob>? Finished;
    public Task Idle { get; private set; } = Task.CompletedTask;
    private bool _running, _closing;

    public void Add(ExportJob job)
    {
        if (_closing) throw new OperationCanceledException();
        if (job.Snapshot == null || _jobs.Contains(job) && job.Active) throw new InvalidOperationException();
        job.CheckDestination();
        if (_jobs.Any(j => j.Active && j.Outputs.Intersect(job.Outputs, StringComparer.OrdinalIgnoreCase).Any()))
            throw new IOException(Tr("此位置已有排队任务，请更换名称。"));
        _jobs.Remove(job);
        job.State = ExportState.Waiting;
        job.Progress = default;
        job.Codec = job.Error = null;
        job.OutputBytes = 0;
        _jobs.Add(job);
        Changed?.Invoke();
        if (!_running) Idle = Process();
    }

    public async Task WaitFor(ExportJob job)
    {
        if (!job.Active) return;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Refresh() { if (!job.Active) done.TrySetResult(); }
        Changed += Refresh;
        try { await done.Task; }
        finally { Changed -= Refresh; }
    }

    public void Cancel(ExportJob job)
    {
        if (job.State == ExportState.Running) job.Stop?.Cancel();
        else if (job.State == ExportState.Waiting)
        {
            job.State = ExportState.Cancelled;
            if (!_closing) Finished?.Invoke(job);
        }
        Trim();
        Changed?.Invoke();
    }

    public void Clear()
    {
        foreach (var job in _jobs.Where(j => !j.Active)) job.Release();
        _jobs.RemoveAll(j => !j.Active);
        Changed?.Invoke();
    }

    private void Trim()
    {
        // Only the most recent interrupted jobs keep retry data, never live
        // decoders, output streams or partial files.
        foreach (var old in _jobs.Where(j => !j.Active).Reverse().Skip(12).ToArray())
        { old.Release(); _jobs.Remove(old); }
    }

    public async Task Shutdown()
    {
        _closing = true;
        foreach (var job in _jobs.Where(j => j.Active).ToArray()) Cancel(job);
        await Idle;
        Clear();
    }

    private async Task Process()
    {
        _running = true;
        try
        {
            while (_jobs.FirstOrDefault(j => j.State == ExportState.Waiting) is { } job)
            {
                using var stop = job.Stop = new CancellationTokenSource();
                job.State = ExportState.Running;
                Changed?.Invoke();
                var progress = new Progress<ExportProgress>(p =>
                {
                    if (job.Stop != stop) return;
                    job.Progress = p;
                    Changed?.Invoke();
                });
                try
                {
                    await Task.Run(() => ExportWriter.Write(job, progress, stop.Token));
                    job.State = ExportState.Completed;
                    job.Release();
                }
                catch (Exception e)
                {
                    job.State = stop.IsCancellationRequested ? ExportState.Cancelled : ExportState.Failed;
                    if (job.State == ExportState.Failed) job.Error = e.Message;
                }
                finally { job.Stop = null; }
                Trim();
                Changed?.Invoke();
                if (!_closing) Finished?.Invoke(job);
            }
        }
        finally { _running = false; }
    }
}
