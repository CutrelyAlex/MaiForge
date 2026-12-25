// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using MaiForge.Simai;

const string help = """
    MaiForge · Simai 谱面工具

    inspect <谱面目录> [--notes]                 检查每个难度，加 --notes 逐个列出音符
    move-tap <谱面目录> <音符 ID> <键位> <新目录>   移动一个 Tap 并只导出新 maidata.txt

    例：move-tap ./song 5:0 8 ./edited
    音符 ID 为「难度:序号」，序号从 0 开始。两个命令都不会写回原谱。
    """;

try
{
    switch (args)
    {
        case [] or ["--help"] or ["-h"]:
            Console.WriteLine(help);
            return 0;
        case ["inspect", _] or ["inspect", _, "--notes"]:
            var bytes = await File.ReadAllBytesAsync(Path.Combine(args[1], "maidata.txt"));
            bool hasErrors = false;
            var chart = SimaiDocument.FromBytes(bytes, (difficulty, error) =>
            {
                hasErrors = true;
                Console.Error.WriteLine($"难度 {difficulty} 无法解析。{error.Message}");
            });
            if (!chart.GetEncodedBytes().AsSpan().SequenceEqual(bytes))
                throw new IOException("原样往返校验失败。");
            Console.WriteLine($"{chart.Metadata.Title ?? "未命名"}  ·  首拍 {chart.Metadata.FirstBeatSeconds ?? 0}s");
            foreach (var difficulty in chart.Difficulties)
            {
                Console.WriteLine($"难度 {difficulty.Id}  Lv.{difficulty.Level ?? "?"}  {difficulty.Notes.Count} 个音符头");
                if (args.Length == 3)
                {
                    foreach (var note in difficulty.Notes)
                        Console.WriteLine($"{note.Id}\t{note.Beat} 拍\t{note.TimeSeconds:F6} s\t{note.Kind}\t{note.Token}\t行 {note.Location.Line} 列 {note.Location.Column}");
                }
            }
            return hasErrors ? 1 : 0;
        case ["move-tap", var input, var id, var value, var output] when int.TryParse(value, out int key):
            if (key is < 1 or > 8)
                throw new ArgumentException("目标键位应为 1 到 8。");
            var project = await MaiForgeProjectSession.OpenAsync(input);
            if (project.HasPendingRecovery)
                throw new InvalidOperationException("工程有未处理的恢复草稿，请先核对恢复内容。");
            var before = project.Editor.Document.FindNote(id);
            if (!project.Editor.MoveTap(id, key))
                throw new InvalidOperationException("该音符已在目标键位，无需导出。");
            await project.ExportAsync(output);
            Console.WriteLine($"{id}  {before.Token} → {project.Editor.Document.FindNote(id).Token}  已导出到 {output}");
            return 0;
        default:
            Console.Error.WriteLine(help);
            return 2;
    }
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or
    InvalidOperationException or ArgumentException or KeyNotFoundException or NotSupportedException or JsonException)
{
    Console.Error.WriteLine($"操作未完成。{ex.Message}");
    return 1;
}
