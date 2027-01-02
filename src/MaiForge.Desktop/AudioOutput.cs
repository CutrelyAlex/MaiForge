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
        if (OperatingSystem.IsLinux()) return new PulseAudioOutput(stream);
        throw new PlatformNotSupportedException();
    }
}

internal sealed class PulseAudioOutput : IAudioOutput
{
    private const string Library = "libpulse-simple.so.0";
    private const int ChunkBytes = 480 * 4;
    private const uint SampleS16LE = 3;
    private const int StreamPlayback = 1;
    private readonly IWaveProvider _source;
    private readonly Thread _writer;
    private nint _stream;
    private volatile bool _stopped;
    private long _playedBytes;

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec { public uint Format, Rate, Channels; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttr { public uint MaxLength, TargetLength, Prebuffer, MinRequest, FragmentSize; }

    [DllImport(Library, CharSet = CharSet.Ansi)]
    private static extern nint pa_simple_new(string? server, string name, int direction, string? device,
        string streamName, ref SampleSpec spec, nint channelMap, nint attributes, out int error);
    [DllImport(Library)] private static extern int pa_simple_write(nint stream, byte[] data, nuint length, out int error);
    [DllImport(Library)] private static extern int pa_simple_get_latency(nint stream, out int error);
    [DllImport(Library)] private static extern int pa_simple_drain(nint stream, out int error);
    [DllImport(Library)] private static extern void pa_simple_free(nint stream);
    [DllImport("libpulse.so.0", CharSet = CharSet.Ansi)] private static extern nint pa_strerror(int error);

    private static IOException Error(string operation, int code)
    {
        string detail = Marshal.PtrToStringAnsi(pa_strerror(code)) ?? $"PulseAudio error {code}";
        return new IOException($"{operation}: {detail}");
    }

    public PulseAudioOutput(IWaveProvider source)
    {
        _source = source;
        var spec = new SampleSpec { Format = SampleS16LE, Rate = AudioTrack.Rate, Channels = 2 };
        int error;
        _stream = pa_simple_new(null, "MaiForge", StreamPlayback, null, "Preview", ref spec, 0, 0, out error);
        if (_stream == 0) throw Error("PulseAudio connection failed", error);
        try
        {
            _writer = new Thread(Pump) { IsBackground = true, Name = "MaiForge audio" };
            _writer.Start();
        }
        catch { pa_simple_free(_stream); _stream = 0; throw; }
    }

    private void Pump()
    {
        var block = new byte[ChunkBytes];
        try
        {
            while (!_stopped)
            {
                int count = _source.Read(block, 0, block.Length);
                if (count == 0)
                {
                    int error;
                    if (pa_simple_drain(_stream, out error) < 0) throw Error("PulseAudio drain failed", error);
                    return;
                }
                if (count % 4 != 0) throw new InvalidDataException("Unaligned stereo PCM block");
                int writeError;
                if (pa_simple_write(_stream, block, (nuint)count, out writeError) < 0)
                    throw Error("PulseAudio write failed", writeError);
                Interlocked.Add(ref _playedBytes, count);
            }
        }
        catch (Exception ex)
        {
            if (!_stopped) System.Diagnostics.Trace.TraceWarning(ex.Message);
            _stopped = true;
        }
    }

    public double? PlayedSeconds
    {
        get
        {
            if (_stopped || _stream == 0) return null;
            int error;
            int latency = pa_simple_get_latency(_stream, out error);
            if (latency < 0) return null;
            long played = Math.Max(0, Interlocked.Read(ref _playedBytes) - (long)latency * (AudioTrack.Rate * 4) / 1_000_000);
            return played / (AudioTrack.Rate * 4d);
        }
    }

    public void Dispose()
    {
        _stopped = true;
        if (_stream == 0) return;
        if (_writer.IsAlive) _writer.Join(1000);
        var stream = Interlocked.Exchange(ref _stream, 0);
        if (stream != 0) pa_simple_free(stream);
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
