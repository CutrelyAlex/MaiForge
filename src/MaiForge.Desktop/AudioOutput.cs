// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace MaiForge.Desktop;

// Both preview and one-shot audition use 48 kHz, stereo, signed 16-bit PCM.
// The timeline follows frames played by the device, not frames queued by the mixer.
internal interface IAudioOutput : IDisposable
{
    double? PlayedSeconds { get; }

    static IAudioOutput Start(IWaveProvider stream)
    {
        if (OperatingSystem.IsMacOS()) return new MacAudioOutput(stream);
        if (OperatingSystem.IsWindows()) return new WindowsAudioOutput(stream);
        throw new PlatformNotSupportedException();
    }
}

internal sealed class WindowsAudioOutput : IAudioOutput
{
    private readonly WaveOutEvent _player = new() { DesiredLatency = 70, NumberOfBuffers = 3 };

    public WindowsAudioOutput(IWaveProvider stream)
    {
        try { _player.Init(stream); _player.Play(); }
        catch { _player.Dispose(); throw; }
    }

    public double? PlayedSeconds => _player.PlaybackState == PlaybackState.Playing
        ? _player.GetPosition() / (4d * AudioTrack.Rate) : null;

    public void Dispose() => _player.Dispose();
}

// Audio Queue Services supplies its own callback thread. Only the output layer is native.
internal sealed class MacAudioOutput : IAudioOutput
{
    private const string Library = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const int Chunk = 1024 * 4;
    private readonly IWaveProvider _source;
    private readonly byte[] _pcm = new byte[Chunk];
    private readonly OutputCallback _callback;
    private nint _queue;
    private volatile bool _stopped;
    private double _played;

    [StructLayout(LayoutKind.Sequential)]
    private struct Format
    {
        public double SampleRate;
        public uint FormatId, Flags, BytesPerPacket, FramesPerPacket, BytesPerFrame, Channels, Bits, Reserved;
    }

    // Native AudioQueueBuffer header. Never write the capacity or the owned pointer.
    [StructLayout(LayoutKind.Sequential)]
    private struct BufferHeader { public uint Capacity; public nint Data; public uint Size; }
    private static readonly int SizeOffset = (int)Marshal.OffsetOf<BufferHeader>(nameof(BufferHeader.Size));

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct TimeStamp
    {
        [FieldOffset(0)] public double SampleTime;
        [FieldOffset(56)] public uint Flags;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void OutputCallback(nint user, nint queue, nint buffer);

    [DllImport(Library)] private static extern int AudioQueueNewOutput(ref Format format, OutputCallback callback,
        nint user, nint loop, nint mode, uint flags, out nint queue);
    [DllImport(Library)] private static extern int AudioQueueAllocateBuffer(nint queue, uint size, out nint buffer);
    [DllImport(Library)] private static extern int AudioQueueEnqueueBuffer(nint queue, nint buffer, uint packets, nint descriptions);
    [DllImport(Library)] private static extern int AudioQueueStart(nint queue, nint start);
    [DllImport(Library)] private static extern int AudioQueueGetCurrentTime(nint queue, nint timeline, out TimeStamp time, out byte discontinuity);
    [DllImport(Library)] private static extern int AudioQueueDispose(nint queue, byte immediate);

    private static void Check(int status)
    {
        if (status != 0) throw new IOException($"Core Audio (OSStatus {status})");
    }

    public MacAudioOutput(IWaveProvider source)
    {
        _source = source;
        _callback = Refill;
        var format = new Format
        {
            SampleRate = AudioTrack.Rate, FormatId = 0x6C70636D, // 'lpcm'
            Flags = 4 | 8, // signed integer, packed
            BytesPerPacket = 4, FramesPerPacket = 1, BytesPerFrame = 4, Channels = 2, Bits = 16
        };
        Check(AudioQueueNewOutput(ref format, _callback, 0, 0, 0, 0, out _queue));
        try
        {
            for (int i = 0; i < 3; ++i)
            {
                Check(AudioQueueAllocateBuffer(_queue, Chunk, out var buffer));
                if (!Fill(_queue, buffer)) break;
            }
            Check(AudioQueueStart(_queue, 0));
        }
        catch { Dispose(); throw; }
    }

    private bool Fill(nint queue, nint buffer)
    {
        int count = _source.Read(_pcm, 0, Chunk);
        if (count == 0 || _stopped) return false;
        var header = Marshal.PtrToStructure<BufferHeader>(buffer);
        if (count > header.Capacity || count % 4 != 0) throw new InvalidDataException();
        Marshal.Copy(_pcm, 0, header.Data, count);
        Marshal.WriteInt32(buffer, SizeOffset, count);
        Check(AudioQueueEnqueueBuffer(queue, buffer, 0, 0));
        return true;
    }

    private void Refill(nint user, nint queue, nint buffer)
    {
        if (_stopped) return;
        try { Fill(queue, buffer); }
        catch (Exception ex)
        {
            // Managed exceptions must never escape through the native callback boundary.
            _stopped = true;
            System.Diagnostics.Trace.TraceWarning(ex.Message);
        }
    }

    public double? PlayedSeconds
    {
        get
        {
            if (_stopped) return null;
            if (AudioQueueGetCurrentTime(_queue, 0, out var stamp, out _) != 0 ||
                (stamp.Flags & 1) == 0 || !double.IsFinite(stamp.SampleTime)) return null;
            return _played = Math.Max(_played, stamp.SampleTime / AudioTrack.Rate);
        }
    }

    public void Dispose()
    {
        _stopped = true;
        var queue = Interlocked.Exchange(ref _queue, 0);
        if (queue != 0) AudioQueueDispose(queue, 1);
        GC.KeepAlive(_callback);
    }
}
