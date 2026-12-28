// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// Consume Edit's serialized Majson timingList. The editor's beat index cannot
// represent every trajectory, stream or noise zone accepted by the original.
internal sealed record AlphaTiming(int Count, double LastNote, SoundEvent[] Events)
{
    internal static async Task<AlphaTiming> Load(string file, string folder, int difficulty, CancellationToken token)
    {
        await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        using var json = await JsonDocument.ParseAsync(input, cancellationToken: token);
        var root = json.RootElement;
        if (root.GetProperty("diffNum").GetInt32() != difficulty ||
            !string.Equals(root.GetProperty("filePath").GetString(), Path.Combine(folder, "maidata.txt"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Tr("原版组件未打开当前谱面。"));
        return Parse(root, token);
    }

    internal static AlphaTiming Parse(JsonElement root, CancellationToken token)
    {
        var sounds = new HashSet<SoundEvent>();
        int count = 0;
        double last = 0;
        static long Frame(double t) => checked((long)Math.Round(t * AudioTrack.Rate));
        void Hit(Cue cue, double time) => sounds.Add(new(cue, Frame(time)));
        foreach (var group in root.GetProperty("timingList").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var start = group.GetProperty("time").GetDouble();
            last = Math.Max(last, start);
            foreach (var note in group.GetProperty("noteList").EnumerateArray())
            {
                bool Flag(string key) => note.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
                int kind = note.GetProperty("noteType").GetInt32();
                ++count;
                if (kind == 5 || Flag("isFake")) continue;
                bool carrier = Flag("isTrajectoryOnly");
                if (carrier) kind = note.GetProperty("trajectoryCarrierType").GetInt32();
                if (!Flag("isMineHead") && !Flag("isFakeHead") && (carrier || !Flag("isSlideNoHead")))
                {
                    bool touch = kind is 3 or 4 || Flag("isTouchSlide") && !carrier;
                    bool broken = Flag("isBreak");
                    Hit(Cue.Answer, start);
                    Hit(touch ? Cue.Touch : Cue.Tap, start);
                    if (Flag("isEx")) Hit(Cue.Ex, start);
                    if (broken) { Hit(Cue.Break, start); Hit(Cue.BreakAccent, start); }
                    var end = start;
                    if (kind is 2 or 4)
                    {
                        end += note.GetProperty("holdTime").GetDouble();
                        last = Math.Max(last, end);
                        if (kind == 4) sounds.Add(new(Cue.TouchHold, Frame(start), Frame(end)));
                        Hit(Cue.Answer, end);
                        Hit(touch ? Cue.Touch : broken ? Cue.Break : Cue.Tap, end);
                    }
                    if (Flag("isHanabi")) Hit(Cue.Firework, end);
                }
                if (kind != 1 || carrier || Flag("isFakeSlide") || Flag("isMineSlide")) continue;
                double slide = note.GetProperty("slideStartTime").GetDouble();
                last = Math.Max(last, slide + note.GetProperty("slideTime").GetDouble());
                if (Flag("isSlideBreak"))
                {
                    Hit(Cue.BreakSlideStart, slide);
                    Hit(Cue.BreakSlideEnd, slide + note.GetProperty("slideTime").GetDouble());
                }
                else Hit(Cue.Slide, slide);
            }
        }
        return new(count, last, sounds.OrderBy(e => e.Frame).ThenBy(e => e.Cue).ToArray());
    }
}
