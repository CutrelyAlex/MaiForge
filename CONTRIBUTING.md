# 参与 MaiForge

能复现误判的谱面、更自然的翻译，或提高制谱效率的改进和新功能，都能帮到制谱作者。

[反馈问题或建议](https://github.com/CutrelyAlex/MaiForge/issues) · [查看已有改动](https://github.com/CutrelyAlex/MaiForge/pulls) · [返回 README](README.md)

## 语言政策

- **Issue 与 PR**　项目交流以中文为主，也欢迎用英文或日文提问和提交改动。回复者尽量用发起讨论者使用的语言回复。
- **提交与发布**　维护者可以用中文或英文撰写 Git 提交信息。Release 说明以中文为主。
- **开发文档**　README 提供[简体中文](README.md)、[英文](README.en.md)和[日文](README.ja.md)版本。欢迎补充或修订开发文档的译文。
- **界面翻译**　确有需求时，欢迎大家逐步补齐其他语言的翻译。

## 反馈问题

先搜索已有 Issue。如果有人遇到了相同的问题，直接在对应Issue下补充你的复现条件即可。新建 Issue 时，请写明 **MaiForge 版本、操作系统、复现步骤、实际结果和预期结果**。根据问题类型补充下面最相关的信息。

| 问题 | 最有帮助的信息 |
| --- | --- |
| Simai 解析或预览 | 能复现的最短谱面片段，保留 BPM、细分、变速和相关偏移。附上出现问题的时间点。 |
| 无理误报或漏报 | 标记颜色与提示原文、相关检测设置，以及你认为可行或无法完成的手法。 |
| 音画对齐或导出 | 素材格式、裁切或补黑屏的时长、导出参数，以及声音提前或滞后的时间。 |
| 界面或快捷键 | 窗口尺寸、系统缩放比例、当前工具和按键顺序，如果有截图或录屏会更好=v=。 |

提交前请遮住私人路径和个人信息。通常只需粘贴几行 Simai，无需上传整首歌曲、视频或完整工程。

## 提出功能建议

说说你在做什么、现在要经过哪些步骤，以及希望省掉哪一步。例如「我想把四拍节奏连续铺八次，现在每次粘贴后都得重新定位播放头」。如果涉及快捷键或默认行为，也欢迎说明哪些情况下希望保留原来的操作。

## 从源码运行

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，在仓库根目录运行以下命令。首次运行需要联网还原依赖。

```sh
dotnet run --project src/MaiForge.Desktop
```

Windows 也可双击 [MaiForge.cmd](MaiForge.cmd)。编辑谱面可以跳过 FFmpeg。需要验证音视频功能时，可在「配置 → MaiForge 设置 → 组件」选择本地 FFmpeg。

智能对拍可直接使用常规检测。开发时可在组件页下载 Beat This! 模型，或运行 `dotnet msbuild src/MaiForge.Desktop -target:PrepareBeatThis` 准备默认的 `small0`，再运行项目。发布时自动校验并仅随包分发 `small0`，`final0` 由用户在组件页选择下载。模型地址和 SHA-256 记录在 [BeatThis.xml](src/MaiForge.Desktop/BeatThis.xml)。

| 想修改的内容 | 从这里开始 |
| --- | --- |
| 拍位、变速、音符与视频轨道 | [MaiForge.Core](src/MaiForge.Core) |
| Simai 解析、谱面编辑与工程读写 | [MaiForge.Simai](src/MaiForge.Simai) |
| 界面、预览、无理检测与导出 | [MaiForge.Desktop](src/MaiForge.Desktop) |
| 英文和日文翻译 | [Locales](src/MaiForge.Desktop/Locales) |

界面翻译以中文原文为键。添加或修改译文时，请保留 `{0}` 等占位符，并检查译文在界面上能否完整显示。

## 提交改动

1. Fork 仓库，从 `main` 创建分支。涉及谱面格式、默认操作或大范围重构时，建议先开 Issue 讨论。
2. 每个 Pull Request 尽量解决一个问题。按功能或修复拆分提交，标题可参考 `制谱/修复：连续粘贴时避开长条尾部`。
3. 选择与改动相关的检查。修复解析或判定问题时，尽量把最短复现片段加入回归测试。
4. 向 `main` 提交 Pull Request，说明改动前后的行为、验证方式和未覆盖的平台。界面改动可附对比图，有对应 Issue 时请关联。

| 检查内容 | 在仓库根目录运行 |
| --- | --- |
| 谱面与工程测试 | `dotnet test --solution MaiForge.slnx` |
| [无理检测与多押边界](tools/MaiForge.Smoke/HandCounts.md) | `dotnet run --project tools/MaiForge.Smoke -- --muri` |
| 快捷键和连续粘贴 | `dotnet run --project tools/MaiForge.Smoke -- --platform` |
| 三语界面与设置 | `dotnet run --project tools/MaiForge.Smoke -- --languages` |
| 音视频预处理与对齐 | `dotnet run --project tools/MaiForge.Smoke -- --media-tools` |
| 对拍算法与模拟下载 | `dotnet run --project tools/MaiForge.Smoke -- --rhythm`。在仓库 `models/` 有对应文件时，可追加 `small0` 或 `final0` 验证本地推理。 |
| 对拍界面、应用与撤销 | `dotnet run --project tools/MaiForge.Smoke -- --rhythm-ui` |

界面测试需要图形桌面。音视频测试请优先使用本地生成的短素材。仅修改文档时，检查链接和示例即可。

## 代码与素材

MaiForge 原创代码采用 [GPL-3.0-only](LICENSE)。引用其他开源项目的实现时，请注明来源并保留相应许可和署名。新增图片、音效、字体或示例谱面时，请说明来源和允许再分发的依据。已有素材的说明见 [assets/NOTICE.md](assets/NOTICE.md)。
