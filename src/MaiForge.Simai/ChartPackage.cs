// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Text.Json;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

/// <summary>Read the portable Simai source for both ZIP and ADX song packages.</summary>
public static class ChartPackage
{
    private static readonly string[] Media = [".mp3", ".wav", ".flac", ".ogg", ".m4a", ".aac", ".opus",
        ".jpg", ".png", ".jpeg", ".webp", ".mp4", ".mkv", ".mov", ".webm", ".avi"];

    public static async Task<string> ExtractAsync(string package, string destination, CancellationToken token = default)
    {
        using var zip = ZipFile.OpenRead(package);
        var entries = zip.Entries.Select(e => (File: e, Name: e.FullName.Replace('\\', '/')))
            .Where(x => !x.Name.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)).ToArray();
        var charts = entries.Where(e => Path.GetFileName(e.Name).Equals("maidata.txt", StringComparison.OrdinalIgnoreCase)).ToList();
        if (charts.Count != 1) throw new FormatException(Tr("压缩包内需要且只能有一份 maidata.txt。"));
        string prefix = charts[0].Name[..^"maidata.txt".Length];
        if (prefix.StartsWith('/') || prefix.Contains(':') || prefix.Split('/').Contains("..")) throw new FormatException(Tr("谱面目录名无效。"));
        long total = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(destination);
        bool alpha = false;
        foreach (var (file, path) in entries.OrderByDescending(e => e.File == charts[0].File))
        {
            if (!path.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var name = path[prefix.Length..];
            if (name.Length == 0 || name.EndsWith('/') || !alpha && name.Contains('/')) continue;
            bool chart = name.Equals("maidata.txt", StringComparison.OrdinalIgnoreCase);
            if (!chart && !(alpha ? AlphaAssets.Supported(name) : Media.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))) continue;
            if (!names.Add(name)) throw new FormatException(Tr("素材名称无效或重复。"));
            total += file.Length;
            if (file.Length < 0 || chart && file.Length > 32L * 1024 * 1024 || total > 4L * 1024 * 1024 * 1024 || names.Count > 256)
                throw new IOException(Tr("压缩包内容超出工程读取上限。"));
            string output;
            try { output = AlphaAssets.LocalPath(destination, chart ? "maidata.txt" : name); }
            catch (InvalidDataException e) { throw new FormatException(e.Message, e); }
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            await using var source = file.Open();
            await using (var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await source.CopyToAsync(target, token);
                if (target.Length != file.Length) throw new InvalidDataException(Tr("素材长度校验失败。"));
            }
            if (chart) alpha = AlphaSyntax.Detect(await File.ReadAllTextAsync(output, token)) ||
                entries.Any(entry => entry.Name == prefix + AlphaAssets.Timeline);
        }
        return Path.Combine(destination, "maidata.txt");
    }

    public static byte[] AdxMetadata(SimaiDocument doc)
    {
        if (doc.MajdataAlpha) doc.ConvertMode(false);
        static object Time(Beat beat) => new { split = checked((long)(beat.Denominator * 4)), beat = checked((long)beat.Numerator) };
        object Difficulty(SimaiDifficulty chart)
        {
            var taps = new List<object>(); var holds = new List<object>(); var touches = new List<object>();
            var toucheHolds = new List<object>(); var slides = new List<object>();
            foreach (var n in chart.Notes)
            {
                var flags = Notation.Flags(n.Token);
                var data = new Dictionary<string, object>
                {
                    ["id"] = n.Id.Split(':')[1],
                    ["hitTime"] = Time(n.Beat),
                    ["isNoMulti"] = n.Stagger != 0,
                    ["button"] = Notation.Key(n) == 0 ? (n.Token[0] == 'C' ? "C" : Notation.Zone(n)) : Notation.Key(n)
                };
                if (Notation.Key(n) == 0) data["isFirework"] = flags.HasFlag(NoteFlags.Firework);
                else
                {
                    data["isBreak"] = flags.HasFlag(NoteFlags.Break);
                    data["isEx"] = flags.HasFlag(NoteFlags.Ex);
                    data["toStar"] = flags.HasFlag(NoteFlags.Star);
                }
                object Elapsed(decimal start, decimal end) =>
                    Time(Notation.Beats(chart.Tempo.BeatAtSeconds(end) - chart.Tempo.BeatAtSeconds(start)));
                if (n.HoldLength != null) data["holdTime"] = Elapsed(n.TimeSeconds, n.EndSeconds);
                if (Notation.IsSlide(n))
                {
                    data["hindHead"] = flags.HasFlag(NoteFlags.Headless);
                    data["toTap"] = n.Token.Contains('@');
                    var steps = SlideEditing.Steps(n.Token);
                    data["parts"] = n.Branches.Select((b, i) => new
                    {
                        prepareTime = Elapsed(n.TimeSeconds, b.Segments[0].StartSeconds),
                        isBreak = n.Token.Split('*')[i][(i == 0 ? steps[0].Offset : 0)..].Contains('b'),
                        moveTime = Elapsed(b.Segments[0].StartSeconds, b.Segments[^1].EndSeconds),
                        isWifi = b.Segments[0].Path.StartsWith('w'),
                        fragments = steps.Where(s => s.Branch == i).Select(s => new
                        {
                            type = s.Shape == "^" ? Notation.Top(s.Start) == ((s.End - s.Start + 8) % 8 < 4) ? ">" : "<" : s.Shape,
                            middleButton = s.Turn,
                            endButton = s.End
                        })
                    }).ToArray();
                }
                var collection = n.Kind switch
                {
                    SimaiNoteKind.Tap => taps,
                    SimaiNoteKind.Hold => holds,
                    SimaiNoteKind.Touch => touches,
                    SimaiNoteKind.TouchHold => toucheHolds,
                    _ => slides
                };
                collection.Add(data);
            }
            return new
            {
                difficulty = int.Parse(chart.Id) - 1,
                level = chart.Level ?? "",
                charter = chart.Designer ?? "",
                simaiText = doc.Text[chart.BodySpan.Start..chart.BodySpan.End],
                bpmList = new { keyframes = chart.Tempo.Changes.Select((t, i) => new { id = i.ToString(), time = Time(t.Beat), bpm = t.Bpm, type = 0 }) },
                timeSignatureList = new { keyframes = new[] { new { id = "0", time = Time(default), signature = new { split = 4, beat = 4 } } } },
                taps,
                holds,
                touches,
                toucheHolds,
                slides,
                notices = Array.Empty<object>(),
                isBigTouch = false
            };
        }
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            songName = doc.Metadata.Title ?? "",
            composer = doc.Metadata.Artist ?? "",
            offset = doc.Metadata.FirstBeatSeconds ?? 0,
            notes = doc.Difficulties.Select(Difficulty).ToArray()
        });
    }
}
