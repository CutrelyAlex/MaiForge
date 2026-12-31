// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Microsoft.Win32.SafeHandles;

namespace MaiForge.Desktop;

// This only requests UI refreshes. Transport.Position remains authoritative for
// playback rate, looping, audio sync and seeking.
internal sealed class PlaybackClock(Action tick)
{
    internal const int FramesPerSecond = 60;
    private Session? _active;
    public bool IsEnabled => _active != null;
    public void SetDoubleRate(bool enabled)
    {
        if (_active != null) _active.DoubleRate = enabled;
    }
    public void Start()
    {
        if (_active != null) return;
        _active = new Session(tick);
        _active.Start();
    }

    public void Stop()
    {
        _active?.Stop();
        _active = null;
    }

    private sealed class Session(Action tick)
    {
        public volatile bool DoubleRate;
        private volatile bool _stopped;
        private int _pending;
        public void Start() => new Thread(Run) { IsBackground = true, Name = "MaiForge playback" }.Start();
        public void Stop() => _stopped = true;

        private void Run()
        {
            using var timer = OperatingSystem.IsWindows() ? CreateWaitableTimerExW(0, 0, 2, 0x00100002) : null;
            var clock = Stopwatch.StartNew();
            long frame = 0;
            int previousRate = 0;
            while (!_stopped)
            {
                // Always target the next absolute deadline. Missed frames are not replayed.
                double now = clock.Elapsed.TotalSeconds;
                int rate = DoubleRate ? FramesPerSecond * 2 : FramesPerSecond;
                if (rate != previousRate) { frame = 0; previousRate = rate; }
                frame = Math.Max(frame + 1, (long)(now * rate) + 1);
                double seconds = frame / (double)rate - now;
                long due = -Math.Max(1, (long)(seconds * TimeSpan.TicksPerSecond));
                if (timer is not { IsInvalid: false } || !SetWaitableTimer(timer, ref due, 0, 0, 0, false)
                    || WaitForSingleObject(timer, 100) != 0)
                    Thread.Sleep(Math.Max(1, (int)Math.Round(seconds * 1000)));
                if (_stopped || Interlocked.Exchange(ref _pending, 1) != 0) continue;
                Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Normal);
            }
        }

        private void Refresh()
        {
            try { if (!_stopped) tick(); }
            finally { Interlocked.Exchange(ref _pending, 0); }
        }
    }

    [DllImport("kernel32", ExactSpelling = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
    [DllImport("kernel32")]
    private static extern bool SetWaitableTimer(SafeWaitHandle handle, ref long due, int period, nint callback, nint state, bool resume);
    [DllImport("kernel32")]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint timeout);
}
