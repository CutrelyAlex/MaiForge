// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private OnsetSession? _onsets;
    private OnsetAnalysis? _onsetCurve;
    private CancellationTokenSource? _onsetJob, _stemJob;
    private bool _clickOnsets;
    private int _density = 5, _rangeDensity, _stemPercent;
    private RhythmPulse[] _suggestions = [];
    private long[] _onsetFrames = [];
    private Flyout? _onsetPopup;
    private Action? _onsetRefresh, _onsetProgress;
    private string? _onsetFailure;
    private AudioModel? _activeModel;
    private string? _stemError;
    private string? _stemDevice;
    private ListeningGuide EditGuide => new(_onsets?.Solo, _onsets?.Showing == true && _clickOnsets ? _onsetFrames : []);
    private bool HasAudioLoop => _track != null && HasLoopRange && _loopB > 0 && _loopA < _track.Duration;
    private static readonly int[] Densities = [3, 5, 8];

    private void ClearOnsets()
    {
        _onsetPopup?.Hide();
        _onsetRefresh = _onsetProgress = null;
        _onsetJob?.Cancel();
        _stemJob?.Cancel();
        _onsetJob = _stemJob = null;
        _activeModel = null;
        _stemError = null;
        _onsets = null;
        _onsetCurve = null;
        _onsetFailure = null;
        _rangeDensity = 0;
        _clickOnsets = false;
        _visibleOnsets.Clear();
        _hoverOnset = null;
        _suggestions = [];
        _onsetFrames = [];
    }

    private void SyncOnsetAudio()
    {
        // Saving to a new path preserves the recording. Preprocessing and replacing it do not.
        if (_onsets?.Music.Pcm == _track?.Pcm) return;
        ClearOnsets();
        OnsetMenu.IsVisible = _track != null;
        if (_track != null) _onsets = new(_track);
        RefreshOnsets();
    }

    private void RefreshOnsets()
    {
        _onsetJob?.Cancel();
        _onsetJob = null;
        _onsetCurve = null;
        _onsetFailure = null;
        if (_onsets is { ShowDrums: false, RegularVisible: true }) _ = Analyze(_onsets);
        else SelectOnsets();

        async Task Analyze(OnsetSession session)
        {
            using var cancel = _onsetJob = new();
            try
            {
                var task = session.Analyze(cancel.Token);
                if (!task.IsCompleted) SelectOnsets();
                var result = await task;
                if (_onsetJob == cancel) _onsetCurve = result;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (_onsetJob == cancel)
                {
                    session.RegularVisible = null;
                    _onsetFailure = ex.Message;
                }
            }
            finally
            {
                if (_onsetJob == cancel)
                {
                    _onsetJob = null;
                    SelectOnsets();
                }
            }
        }
    }

    private void SelectOnsets()
    {
        _visibleOnsets.Clear();
        _suggestions = [];
        if (_onsets is { ShowDrums: true, DrumsVisible: true, DrumHits: { } hits })
            _suggestions = hits;
        else if (_onsetCurve != null && _track != null)
        {
            _suggestions = _onsetCurve.Select(0, _track.Duration, _density);
            if (_rangeDensity > 0 && HasAudioLoop)
            {
                // Only replace the inside of A/B. The rest of the track keeps its previous suggestions.
                double start = Math.Max(0, _loopA), end = Math.Min(_track.Duration, _loopB);
                var local = _onsetCurve.Select(start, end, _rangeDensity);
                _suggestions = [.._suggestions.TakeWhile(p => p.Seconds < start), ..local,
                    .._suggestions.Where(p => p.Seconds >= end)];
            }
        }
        _onsetFrames = _suggestions.Select(p => (long)Math.Round(p.Seconds * AudioTrack.Rate)).ToArray();
        UpdateListening();
    }

    private void UpdateListening()
    {
        _transport.SetGuide(EditGuide);
        OnsetMenu.Foreground = _onsets?.Solo != null ? Palette.Accent : _onsets?.Showing == true ? Palette.Aqua : Palette.Muted;
        Describe(OnsetMenu, Tr("智能踩音") + (_onsets?.Selected is { } stem && _onsets.Listen != 0
            ? "  ·  " + (_onsets.Listen == 1 ? Tr("独听") : Tr("去除此轨")) + "  " + StemName(stem) : ""));
        Timeline.InvalidateVisual();
        _onsetRefresh?.Invoke();
    }

    private static string StemName(OnsetSession.Stem stem) => stem.Kind switch
    {
        OnsetSession.Part.Drums => Tr("鼓组"), OnsetSession.Part.Vocals => Tr("人声"),
        OnsetSession.Part.Bass => Tr("贝斯"), OnsetSession.Part.Other => Tr("其他"),
        OnsetSession.Part.Percussion => Tr("打击声"), _ => Path.GetFileNameWithoutExtension(stem.Audio.Path)
    };

    private void ActivateAudioModel(AudioModel model)
    {
        if (_onsets is not { } session || _stemJob != null) return;
        if (model == AudioModel.Dettato && session.DrumHits != null)
        {
            session.ShowDrums = !session.ShowDrums || !session.DrumsVisible;
            session.DrumsVisible = true;
            if (session.Showing) _waveform = true;
            RefreshOnsets();
            return;
        }
        if (_audioInstall != null || !_audioAi.Ready(model))
        {
            _onsetPopup?.Hide();
            Run(() => OpenPreferences(3, ComponentCategory.AudioAi));
            return;
        }
        _ = AddListeningStem(null, model);
    }

    private async Task AddListeningStem(string? file, AudioModel? model = null)
    {
        if (_onsets is not { } session || _stemJob != null) return;
        if (file != null && string.Equals(file, _track?.Path, OperatingSystem.IsWindows() ?
            StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            Error(Tr("请选择与原曲不同的分轨文件。"));
            return;
        }
        if (model == null && session.Stems.FirstOrDefault(s => file == null ? s.Extracted : s.Audio.Path == file) is { } known)
        {
            session.Selected = known;
            session.Listen = 1;
            RefreshOnsets();
            return;
        }
        using var cancel = _stemJob = new();
        _activeModel = model;
        _stemError = null;
        _stemPercent = 0;
        _stemDevice = null;
        AudioStatusChanged?.Invoke();
        _onsetRefresh?.Invoke();
        try
        {
            var progress = new Progress<int>(n =>
            {
                if (_stemJob != cancel) return;
                _stemPercent = n;
                _onsetProgress?.Invoke();
            });
            OnsetSession.Stem stem;
            if (model is { } id)
            {
                var device = new Progress<string>(name =>
                {
                    if (_stemJob != cancel) return;
                    _stemDevice = name;
                    _onsetProgress?.Invoke();
                });
                var result = await Task.Run(() => _audioAi.Analyze(id, session, progress, cancel.Token, device), cancel.Token);
                if (_stemJob != cancel || _onsets != session || cancel.IsCancellationRequested) return;
                if (id == AudioModel.Dettato)
                {
                    if (result.Hits.Length == 0)
                    {
                        _stemError = Tr("未检测到鼓击，已保留当前提示。");
                        Info(_stemError);
                        return;
                    }
                    session.DrumHits = result.Hits;
                    session.ShowDrums = session.DrumsVisible = _waveform = true;
                    RefreshOnsets();
                    Info(Fmt($"已识别 {result.Hits.Length} 个鼓击位置"));
                    return;
                }
                foreach (var prior in session.Stems.Where(s => s.Separated).ToArray()) session.Remove(prior);
                session.Stems.AddRange(result.Stems);
                stem = result.Stems[0];
                session.Source = 0;
            }
            else
            {
                var input = file == null ? null : await AudioTrack.Load(file, _components.Tool, cancel.Token);
                stem = await Task.Run(() => session.Prepare(input, cancel.Token, progress), cancel.Token);
                if (_stemJob != cancel || _onsets != session || cancel.IsCancellationRequested) return;
                session.Stems.Add(stem);
            }
            session.Selected = stem;
            session.Listen = 1;
            RefreshOnsets();
            Info(Tr("正在独听") + "  ·  " + StemName(stem));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_stemJob == cancel && !cancel.IsCancellationRequested)
            {
                _stemError = ex.Message;
                Error(ex.Message);
            }
        }
        finally
        {
            if (_stemJob == cancel)
            {
                _stemJob = null;
                _activeModel = null;
                AudioStatusChanged?.Invoke();
                _onsetRefresh?.Invoke();
            }
        }
    }

    private async Task ImportListeningStem()
    {
        var session = _onsets;
        var file = await ChooseFile(Tr("导入分轨"), AudioExtensions);
        if (file == null || session == null || session != _onsets) return;
        await RequireMedia(MediaFeature.Audio);
        if (session != _onsets) return;
        _ = AddListeningStem(file);
        OpenOnsetMenu();
    }

    private int FirstOnset(double seconds)
    {
        int lo = 0, hi = _suggestions.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_suggestions[mid].Seconds < seconds) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private void StepOnset(int direction)
    {
        if (_suggestions.Length == 0) return;
        PauseAndUpdate(false);
        int index = direction < 0 ? FirstOnset(_seconds - .001) - 1 : FirstOnset(_seconds + .001);
        if (Repeat.IsChecked == true && HasAudioLoop)
        {
            int first = FirstOnset(_loopA), end = FirstOnset(_loopB);
            if (first == end) { Info(Tr("区间内没有候选")); return; }
            if (index < first || index >= end) index = direction < 0 ? end - 1 : first;
        }
        Seek(_suggestions[Math.Clamp(index, 0, _suggestions.Length - 1)].Seconds);
        _onsetRefresh?.Invoke();
    }

    private void KeepOnset(double seconds)
    {
        // Explicitly keep the measured audio time. A magnetic ruler would move it off the attack.
        if (MarkerAt(seconds) >= 0) { Info(Tr("该位置已有标记")); return; }
        _marks.Add(seconds);
        TimelineChanged();
        Info(Fmt($"已添加标记   {Clock(seconds)}   ·   右键标尺上的紫色标记可移除"));
    }

    private float OnsetBand => Math.Min(12, AudioHeight * .35f);
    private double? _hoverOnset;
    private readonly List<(float X, RhythmPulse Point)> _visibleOnsets = [];
    private void DrawOnsets(Ink ink, float width, double shift)
    {
        if (_suggestions.Length == 0) return;
        for (int i = FirstOnset(Time(Gutter) - shift); i < _suggestions.Length; i++)
        {
            var pulse = _suggestions[i];
            float x = X(pulse.Seconds + shift);
            if (x > width) break;
            if (_visibleOnsets.Count == 0 || x - _visibleOnsets[^1].X >= 5)
                _visibleOnsets.Add((x, pulse));
            else if (pulse.Strength > _visibleOnsets[^1].Point.Strength)
                _visibleOnsets[^1] = (x, pulse);
        }
        foreach (var (x, pulse) in _visibleOnsets)
        {
            float height = 3 + (OnsetBand - 5) * (float)Math.Min(1, pulse.Strength);
            ink.Box(x - 1.1f, Ruler + 1, 2.2f, height, Palette.Rgb(_onsets?.ShowDrums == true ? Palette.Accent : Palette.Aqua), 1);
        }
    }

    private RhythmPulse? HitOnset(Point p)
    {
        if (!_waveform || _onsets?.Showing != true || _suggestions.Length == 0 || p.X < Gutter || p.Y < Ruler ||
            p.Y >= Ruler + OnsetBand || _tool == Tool.Pan || WarningAt(p) != null) return null;
        if (_loopB > _loopA && (Math.Abs(p.X - X(_loopA)) < 7 || Math.Abs(p.X - X(_loopB)) < 7)) return null;
        double best = 5;
        RhythmPulse? hit = null;
        foreach (var (x, point) in _visibleOnsets)
        {
            if (x > p.X + best) break;
            double distance = Math.Abs(x - p.X);
            if (distance < best) { hit = point; best = distance; }
        }
        return hit;
    }
}
