// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private const int IdleDelayMs = 15_000;
    private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Task _idleWork = Task.CompletedTask;
    private CancellationTokenSource? _idleStop;
    private long _idleDue;
    private int? _idleCompleted;
    private long? _idleVideoBytes;
    private bool _idleCleared;

    // In-memory estimate only. The actual cache still verifies media, pixels and
    // chart contents independently. Do not retain the artwork in job history.
    private int MovieEstimateKey(ExportOptions options, ExportRange range) =>
        HashCode.Combine(_scene, _display, _art.BoardFrame, _art.Background, _art.Skin,
            _editor.Video, options with { Range = range },
            HashCode.Combine(_track, _art.Media, _art.AlphaImages, InterfaceLanguage.Current, _components.Active));

    [StructLayout(LayoutKind.Sequential, Size = 12)]
    private struct PowerStatus { public byte ACLineStatus; }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    private void WirePreRender()
    {
        Opened += (_, _) => _idleTimer.Start();
        Closed += (_, _) => _idleTimer.Stop();
        _exports.Changed += () => { if (_exports.Busy) DeferPreRender(); };
        _components.Changed += DeferPreRender;
        _idleTimer.Tick += (_, _) =>
        {
            if (_idleStop == null && Environment.TickCount64 < _idleDue) return;
            bool battery = OperatingSystem.IsWindows() && GetSystemPowerStatus(out var power) && power.ACLineStatus == 0;
            CheckPreRender(Environment.TickCount64, battery);
        };
    }

    // All scheduling and shared-asset ownership stays on the UI thread.
    // Never wait for the encoder in an input handler.
    private void DeferPreRender()
    {
        _idleDue = Environment.TickCount64 + IdleDelayMs;
        if (_idleStop is { IsCancellationRequested: false } stop) _ = stop.CancelAsync();
    }

    private void CheckPreRender(long now, bool battery)
    {
        if (LibraryHost.IsVisible || Doc.MajdataAlpha || !_settings.IdlePreRender || !_settings.IncrementalRendering || _idleCleared ||
            _closeAllowed || _source == "内置练习" && !Dirty || _scene.Notes.Length == 0 ||
            _rateMode == 2 || _badRate || BatchVideo || _batchPreview != null ||
            ExportPane.IsVisible && _exportTab != 1 || _pendingAudio != null || _pendingVideo != null ||
            _pendingText || Drafts.Count != 0)
        {
            DeferPreRender();
            return;
        }
        if (battery || _timer.IsEnabled || _transport.Running || _auditionEnd.HasValue ||
            _busy || _dismiss != null || _exports.Busy || _components.Busy || _applyingMedia ||
            !_autoWrite.IsCompleted || _take.Count != 0 || _gesture != null || _hold != null ||
            _star != null || _chain != null || !Layout.IsEnabled)
        {
            DeferPreRender();
            return;
        }
        if (now < _idleDue || !_idleWork.IsCompleted) return;
        _idleDue = long.MaxValue; // no polling the disk again until the next interaction
        if (!_components.Checked)
        {
            // Discover local binaries only. Do not open a sheet or install anything.
            _ = _components.Scan();
            return;
        }
        _idleWork = RunPreRender();
    }

    private async Task RunPreRender()
    {
        using var stop = new CancellationTokenSource();
        _idleStop = stop;
        try
        {
            var options = MovieOptions();
            var range = options.Range ?? new ExportRange(0, Duration);
            var track = _editor.Video.Visible ? _editor.Video : null;
            if (!VideoCache.Eligible(options) ||
                !_components.Ready(MediaFeature.H264 | (track == null ? MediaFeature.None : MediaFeature.Video))) return;

            var tool = _components.Tool;
            var scene = _scene;
            var display = _display;
            // This cheap check only suppresses duplicate background work. Foreground
            // exports always verify actual pixels, file contents and rendered notes.
            int request = MovieEstimateKey(options, range);
            if (_idleCompleted == request) return;
            using var archive = _archive?.Retain();
            if (!_alphaReady.IsCompleted) return;
            using var art = _art.Snapshot();
            var token = stop.Token;
            var bytes = await Task.Run(async () =>
            {
                using var files = track == null ? null : ExportVideo.Capture(track).Open();
                return await VideoExporter.PreRender(scene, display, art, track, options, range, token, tool);
            }, token);
            if (!token.IsCancellationRequested)
            {
                _idleCompleted = request;
                _idleVideoBytes = bytes;
                if (bytes != null && !BatchVideo && _exportTab == 1) _refreshExport?.Invoke();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // An incomplete range, missing asset or unavailable codec should not
            // interrupt editing. Normal export keeps its own validation and fallback.
            System.Diagnostics.Debug.WriteLine(ex);
        }
        finally { _idleStop = null; }
    }
}
