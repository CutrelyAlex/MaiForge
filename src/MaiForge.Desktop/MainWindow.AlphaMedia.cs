// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed partial class Artwork
{
    public AlphaMediaPlayback? Media { get; private set; }
    public void SetMedia(AlphaMediaPlayback? value)
    {
        if (Media == value) return;
        Media?.Dispose();
        Media = value;
    }
}

public sealed partial class MainWindow
{
    private CancellationTokenSource? _alphaMediaCancel;
    private Task _alphaMediaReady = Task.CompletedTask;
    private (string? Root, AudioTrack? Audio, Ffmpeg? Tool, string Id, AlphaMediaSheet? Sheet) _mediaIdentity;
    private (decimal Time, decimal Bpm, string Name, string Value)[] _mediaCues = [];
    private string? _alphaMediaError;

    private void PrepareAlphaMedia()
    {
        if (!Chart.MajdataAlpha && _art.Media == null && _alphaMediaCancel == null && _mediaIdentity == default && _alphaMediaError == null) return;
        string? root = Chart.MajdataAlpha ? AlphaRoot : null;
        var tool = _components.Active;
        var track = _track;
        var chart = Chart;
        var cues = chart.MajdataAlpha ? chart.Events.Where(e => e.Name is "PVOVERLAY" or "AUDIO")
            .Select(e => (e.Seconds, e.Bpm, e.Name, e.Value)).ToArray() : [];
        AlphaMediaSheet? sheet;
        try { sheet = chart.MajdataAlpha ? _editor.LoadSheet(root) : null; }
        catch (Exception ex)
        {
            _alphaMediaCancel?.Cancel();
            _art.SetMedia(null);
            _mediaIdentity = default;
            _alphaMediaReady = Task.CompletedTask;
            _alphaMediaError = ex.Message;
            Error(ex.Message);
            return;
        }
        var identity = (root, track, tool, chart.Id, sheet);
        if (identity == _mediaIdentity && cues.SequenceEqual(_mediaCues)) return;
        _mediaIdentity = chart.MajdataAlpha ? identity : default;
        _mediaCues = cues;
        _alphaMediaCancel?.Cancel();
        _art.SetMedia(null);
        _alphaMediaError = null;
        _alphaMediaReady = sheet?.Clips.Count is null or 0 && cues.Length == 0 ? Task.CompletedTask : Decode();

        async Task Decode()
        {
            using var stop = _alphaMediaCancel = new();
            var token = stop.Token;
            try
            {
                var result = await Task.Run(() => AlphaMediaPlayback.Load(AlphaMediaPlan.Read(chart, root, sheet),
                    root, track, tool, token), token);
                if (token.IsCancellationRequested) { result?.Dispose(); return; }
                result?.Preview(PreviewWidth, Field.InvalidateVisual, Error);
                _art.SetMedia(result);
                RefreshHeader();
                Redraw();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                _alphaMediaError = ex.Message;
                RefreshHeader();
                Error(ex.Message);
            }
            finally { if (_alphaMediaCancel == stop) _alphaMediaCancel = null; }
        }
    }

    private object? _pendingAlphaStart;
    private async Task WaitForAlphaPlayback()
    {
        var request = _pendingAlphaStart = new object();
        var work = _alphaMediaReady;
        await work;
        if (request != _pendingAlphaStart) return;
        _pendingAlphaStart = null;
        if (work == _alphaMediaReady && !_transport.Running && !OutputView) Start();
    }
}
