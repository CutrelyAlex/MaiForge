// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

internal static class ChartFixture
{
    // Synthetic syntax coverage only. There is no media dependency.
    public const string Text = """
        &title=测试 = Demo
        &artist=MaiForge
        &first=-0.25
        &des=共同谱师
        &custom=保留此字段
        &lv_5=12+
        &inote_5=(120){4}1bx/8,2h[8:3], || (500){1}7,9,
        (60){8}A3/E4,Chf[#0.375],
        3-6[4:1]-1[8:1]*q4[0.25##1.5],1w5[4:1],
        E

        &other=preserve
        &lv_6=13
        &des_6=谱师二
        &inote_6=
        (180){12}12,3,4,5-8-3[2:1],E
        """;
    public static byte[] Bytes => [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(Text.ReplaceLineEndings("\r\n"))];
}
