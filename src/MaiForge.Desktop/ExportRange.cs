// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// Half-open project time, quantized once on the shared 48 kHz clock.
internal readonly record struct ExportRange
{
    private const int Rate = AudioTrack.Rate;
    public long First { get; }
    public long Limit { get; }
    public long Samples => Limit - First;
    public double Start => (double)First / Rate;
    public double End => (double)Limit / Rate;
    public double Duration => (double)Samples / Rate;
    public double FrameTime(int frame, int fps) => Start + (double)frame / fps;
    public int Frames(int fps) => checked((int)((Samples * fps + Rate - 1) / Rate));
    public static SoundMix Original => new(1, 1, 0, 0, SoundMix.Default.Detail);
    public ExportRange(double start, double end)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end) || Math.Abs(start) > long.MaxValue / Rate || Math.Abs(end) > long.MaxValue / Rate ||
            (end - start) * Rate * 4 + 64 > uint.MaxValue)
            throw new ArgumentException(Tr("区间无效或超出 WAV 文件大小限制。"));
        First = (long)Math.Round(start * Rate);
        Limit = (long)Math.Round(end * Rate);
        if (Limit <= First) throw new ArgumentException(Tr("结束时间需晚于开始时间。"));
    }
    public static ExportRange Whole(Scene scene, AudioTrack? track) => Whole(scene.End, track);

    public static double WholeEnd(double lastNote, AudioTrack? track, double mediaEnd = 0) =>
        Math.Max(Math.Max(mediaEnd, track?.Duration ?? 0), Math.Max(1, lastNote + 1));

    public static ExportRange Whole(double lastNote, AudioTrack? track, double mediaEnd = 0) =>
        new(0, WholeEnd(lastNote, track, mediaEnd));

    public static ExportRange Selection(IReadOnlyList<SimaiNote> notes, double duration)
    {
        if (notes.Count == 0) throw new InvalidOperationException(Tr("请先选择音符。"));
        double start = (double)notes.Min(n => n.TimeSeconds);
        // Leave room to hear the last judgement, including an isolated Tap.
        double end = (double)notes.Max(n => n.EndSeconds);
        return new(start, Math.Min(duration, end + .25));
    }
}
