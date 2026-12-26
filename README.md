<p align="center">
  <img src=".github/images/banner.png" alt="MaiForge · maimai 谱面编辑器" width="100%">
</p>

<p align="center">
  <strong>在圆盘上落键，沿波形对拍，随时回到 Simai 精修。</strong><br>
  MaiForge 是一款面向 maimai 自制谱作者的开源 Windows 桌面编辑器。
</p>

<p align="center">
  <a href="#快速开始">快速开始</a> ·
  <a href="#写一段谱">写一段谱</a> ·
  <a href="#无理检测">无理检测</a> ·
  <a href="#预览与混音">预览与混音</a> ·
  <a href="#保存与导出">保存与导出</a> ·
  <a href="#参与开发">参与开发</a> ·
  <a href="https://github.com/CutrelyAlex/MaiForge/issues">反馈问题</a>
</p>

![MaiForge 工作区，同一条星星在左侧 Simai、中央圆盘与下方时间轴中同步选中，右侧显示起终点和时值](.github/images/workspace.png)

在时间轴点选一颗星星，圆盘会标出起点和终点，左侧会选中对应的 Simai 写法。你可以直接拖动终点，也可以在右侧输入精确的等待拍数和滑动时长。

左上角的数字按钮可切换难度，点击右侧的「＋」新增难度。在左侧工具栏底部，点击橙色绝赞或带保护套的 Tap 可锁定对应标记。边框亮起时，后续放置的音符会沿用标记。再次点击即可解除。

在「视图 → 布局」里可分别收起 Simai 编辑页、属性页和时间轴。收起时间轴后仍能控制播放和循环。调整好分栏宽度后，点「视图 → 保存为启动布局」，下次启动时会恢复这些设置。

## 快速开始

**界面语言（开发版）**　在「配置 → MaiForge 设置 → 常规」选择简体中文、English 或日本語，点击「应用」即可切换。语言偏好保存在本机，所有工程共用。已有谱面正文和曲目信息保持原样。

| English | 日本語 |
| --- | --- |
| Settings → MaiForge settings → General → English → Apply | 設定 → MaiForge 設定 → 一般 → 日本語 → 適用 |

**Windows x64 免安装版**　从 [最新发布页](https://github.com/CutrelyAlex/MaiForge/releases/latest) 下载以 `-win-x64.zip` 结尾的压缩包，完整解压后双击 `MaiForge.Desktop.exe`。压缩包已包含 .NET 运行时。

**从源码启动**　首次启动需要联网还原 NuGet 依赖。完成后，基本制谱流程可以离线使用。

1. 安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，选择与系统匹配的 Windows SDK 安装程序。
2. [下载源码 ZIP](https://github.com/CutrelyAlex/MaiForge/archive/refs/heads/main.zip) 并完整解压，或用 Git 克隆本仓库。
3. 双击根目录的 [`MaiForge.cmd`](MaiForge.cmd)。在使用向导里选择语言和音视频组件，再新建空谱、打开谱面或文件夹，或体验[《折光练习》](examples/simai/工作区示例/maidata.txt)。按 <kbd>空格</kbd> 试听音符，按 <kbd>F11</kbd> 全屏预览。

### 首次使用与 FFmpeg（开发版）

向导可随时跳过。完成或跳过后，下次启动直接进入编辑器。需要时从「帮助 → 使用向导」重新打开。**内置练习和纯谱面编辑离线可用。**

导入音乐、预览背景视频、导出 MP4 和部分 ADX 音频转码需要 FFmpeg。已安装的用户可以直接使用。缺少组件或所需编码器时，可在软件内点击「下载安装」或「选择本地文件」。准备好后，软件会继续刚才的操作，保留选好的文件和导出参数。

- **后台安装**　Windows x64 下载约 37.1 MiB，安装后约 100.5 MiB。来源为 PyPI 的 `imageio-ffmpeg` 0.8.2。软件验证 SHA-256 并试运行 FFmpeg 9.0.2 后才替换旧文件。下载中断时自动重试两次，服务器支持时从中断处继续。可点击底部状态栏查看或取消下载。
- **仅打开谱面**　跳过音视频解码并保留素材绑定，另存和打包时仍会复制已有素材。安装完成后可从「文件 → 重新载入音视频」恢复播放。
- **组件管理**　「配置 → MaiForge 设置 → 组件」可查看版本、来源、路径、占用与编解码能力，重新检测或更换程序。操作立即生效。「检查更新」仅对比本版 MaiForge 内置的已校验版本清单。
- **查找顺序**　优先使用上次选定或由软件安装的 FFmpeg。「自动查找」可清除指定路径，依次检查 `MAIFORGE_FFMPEG`、`%LOCALAPPDATA%\MaiForge\tools\ffmpeg.exe` 和系统 `PATH`。手选时请使用可信来源的可执行文件。

<details>
<summary><strong>已发布的 v0.2.0</strong> · Windows x64</summary>

该版本尚无使用向导。可将 FFmpeg 加入 `PATH`，或在解压目录打开 PowerShell 运行[安装脚本](tools/setup-ffmpeg.ps1)。

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\setup-ffmpeg.ps1
```

</details>

## 写一段谱

**1　对齐第一拍**<br>
点击「文件 → 导入音频」，在 Windows 文件对话框中选取原曲。在「工程」页的「节奏」区敲击测速、选择拍号。橙色边框标明待应用的修改，点击底部亮起的「应用工程信息」或在输入框中按 <kbd>Enter</kbd> 生效。按住 <kbd>Shift</kbd> 横向拖动原曲波形，松手后更新所有难度的首拍。向右拖 200 毫秒，`&first` 就会减少 0.2 秒。原音频保持不变。

拍号默认 4/4，按工程保存。顶部「吸附」可选整拍、整小节或具体音符时值。以 6/8 为例，整拍是八分音符，选 1/16 时每小节有 12 格。改变拍号会更新小节线、拍位和节拍器，已有音符的播放时间保持不变。

选择工具可以直接点击或框选长条中段。放置工具下，短按同类音符可叠放，选中时也适用。保持鼠标稳定 0.4 秒后可拖动该音符，在「配置 → MaiForge 设置 → 制谱」中可调整长按时间。

Hold 与 TouchHold 第一次点击定头，移动鼠标预览，再次点击定尾。圆盘上可用滚轮调节时长，也可以到时间轴上选择尾端。按 `Esc` 或右键取消。使用同类放置工具拖动长条或星星尾端可直接调整。

**2　画出星星**<br>
单个音符的属性直接生效。数字输入稍停、按回车或移开焦点都会更新，支持撤销。在形状菜单悬停预览，单击确认，灰色选项表示当前起终点不适用。等待和时长旁的加减按钮每次调整一拍，保留小数部分。Touch 与 TouchHold 可用右侧的烟花图标或 <kbd>F</kbd> 切换烟花。

按 <kbd>Q</kbd> 选择星星工具，从 2 号键拖到 6 号键。在右侧选择直线，等待 1 拍、滑动 1.5 拍，对应示例里的 `2-6[8:3]`。按 <kbd>V</kbd> 切回选择工具，拖动尾端微调。

按住 `D`，用左键在圆盘外圈起笔，沿希望的路径拖到终点。松开鼠标会匹配标准 Simai 形状。普通模式下一笔放一颗星星，连续绘制时一笔接一段。要画扇形，请用 `W` 明确指定 Wifi。

按 `C` 开始连续绘制。依次点击起点和各段终点，按需更换路径和时长。右键或退格撤回末段，`Enter` 写入整条星星，`Esc` 取消。时间轴的实心菱形可拖动调时，空心菱形按路径长度分配共用时长，在按键位视图上下拖动可改中间键位。

**3　反复听这一小节**<br>
在起点按 <kbd>[</kbd>，终点按 <kbd>]</kbd>，开启时间轴上的循环按钮。打开左侧「追踪」，播放时会滚动并高亮对应音符，原有的文本选区会保留。

<details>
<summary><strong>常用快捷键</strong> · 放置、批量转换与时间轴</summary>

点击圆盘或时间轴后使用下列快捷键。输入框有焦点时优先编辑文字。

| 操作 | 按键或手势 |
| --- | --- |
| 选择、擦除、平移 | `V`、`E`、`G` |
| Tap、Hold、星星、Wifi | `A`、`H`、`Q`、`W` |
| 在圆盘手绘星星（普通或连续） | 按住 `D` 并用左键拖动 |
| Touch、Touch Hold | `T`、`R` |
| 拖动调整 Tap 落点、按网格铺 Tap | 松手放置单个 Tap，按住 `Shift` 拖动连续铺设并预览，`Esc` 取消 |
| 锁定或解锁绝赞、保护套 | `Ctrl + B`、`Ctrl + E` |
| 放置绝赞、保护套、两者叠加 | `Ctrl`、`Alt`、`Ctrl + Alt` 配合左键 |
| 下一个、上一个 Simai 错误或无理提示 | `F8`、`Shift + F8` |
| 转换选中音符的绝赞、保护套、星星绝赞 | `B`、`X`、`S` |
| 拖框多选、增减选区 | 在空白轨道拖动、`Ctrl` 加单击 |
| 蓝色变速点 | 左键定位，右键直接修改 BPM。在「工程 → 节奏」或「谱面」选择「插入或变化变速点」，可在播放头处编辑。按回车确认，按 Esc 取消 |
| 紫色标记 | 右键或双击空白标尺添加，拖动旗标移动，再次右键移除。按 `P` 在播放头处切换标记 |
| 标记吸附 | 录入与 A 之间的紫色磁铁默认开启。关闭后可自由定位，切换开关保留已有标记 |
| 调整音符轨宽度、上下滚动轨道 | 时间轴上 `Alt` 加滚轮、`Shift` 加滚轮或拖右侧滚动条。标尺与波形固定，可从「视图」恢复默认轨道宽度 |
| 缩放时间轴、取消拖动、撤销 | `Ctrl` 加滚轮、`Esc`、`Ctrl + Z` |

Simai 有误时，顶部会显示当前难度正文中的行列和原因。点击提示可回到错误处，红线标明缺失或错误的字符。点击箭头或计数可收起详情，保留跳转按钮和正文下划线。语法错误和无理提示分别记住本次打开软件时的展开状态。草稿预览会跳过不完整的音符、估算缺失的分隔，修正后才能保存和导出。

「批量」按标记、变换和星星分组。用「标记」统一添加，用「还原」统一清除。「反向」逐个切换，例如选中一个普通 Tap 和一个绝赞 Tap，反向后两者交换绝赞状态。悬停在灰色按钮上可查看适用条件。

</details>

## 无理检测

在「无理」菜单中手动检查当前难度。Simai 上方显示当前问题的行列、原因和严重程度，正文下划线标出参与判定的音符。悬停波形下沿的提示点可在圆盘查看对应触区，单击即可定位。

- **橙色警告** 表示静态候选或存在合手可能的多押。例如 C 区长按与 B3、B6 同时起手时，可以尝试一手覆盖 C 与 B3、另一手按 B6，再保持 C 区长按。
- **红色高风险** 表示动态模拟检测到冲突，当前模型未找到可行的合手方案。

点击正解音左侧「无理」两旁的箭头可前后跳转，点击中间的计数打开独立问题窗口。选中一行可同步定位到 Simai、圆盘和时间轴，窗口保持打开。「无理 → 显示 / 隐藏提示」右侧的勾表示提示已开启。

![外键提示，波形下沿显示红点，圆盘引线指向 A2 区域并标出提前 100 毫秒](.github/images/analysis.png)

| 检查 | 提示内容 | 默认触发时机 |
| --- | --- | --- |
| 静态 | 外键、撞尾、叠键候选 | 有效修改、保存、开始播放或进入预览 |
| 动态 | 模拟触区按下与释放，检查误触、内屏提前完成和多押 | 保存、开始播放或进入预览 |

在「配置 → MaiForge 设置 → 性能」分别选择「仅手动」「保存时」「点击播放或预览时」「每次修改时」。每档包含前面各档的触发时机。存在语法错误的难度会暂停检测，修正后按设置继续。

同一风险的静态与动态证据会合并。负时间差表示提前触发。动态检测完成后，圆盘中的箭头可以随判定提前消失，引导星仍按谱面时值移动。检测基于双手和 180 Hz 触区模拟，复杂路径及手型可能产生漏报或误报。检查提示不会写入谱面或导出视频。

## 预览与混音

<table>
  <tr>
    <td width="50%"><img src=".github/images/layers.png" alt="圆盘展示判定区标志、同心圆与黄色命中特效"></td>
    <td width="50%"><img src=".github/images/mix.png" alt="音量设置包含四项总控、十项音符音分项和试听按钮"></td>
  </tr>
  <tr>
    <td valign="top"><strong>看清落点</strong><br>在圆盘右上角分别展开「判定区」或「参考线」，亮点代表已启用。判定区默认隐藏标志，不透明度为 50%。同心圆、径向线和黄色命中特效均可单独开关。</td>
    <td valign="top"><strong>听清每种音符</strong><br>在「配置 → 音量设置」调整总音量、音乐、音符音和正解音。要检查星星起滑的时机，可以降低音乐音量，单独试听星星滑动音。</td>
  </tr>
</table>

「配置 → 预览设置」可分别调整按键流速、触摸流速、星星提前显示时间、画面延迟和正解音延迟。星星提前显示支持 −3 到 3 秒的小数，正数提前，负数延后，0 随流速自动计算。延后出现的星星从当时的滑动进度开始显示，判定时间保持不变。如果延后到整条路径结束之后，该路径就不会出现。画面和正解音延迟只影响实时预览。皮肤可选默认、经典或自定义目录。

## 保存与导出

点击顶部中央「预览」右侧的「导出」，选择谱面或视频，再通过系统对话框指定输出位置。

![导出视频页面，左侧预览圆盘，右侧选择分辨率、帧率和混入的音效](.github/images/export.png)

| 目标 | 操作 |
| --- | --- |
| 继续编辑已有工程 | 从「文件」打开工程文件夹，或按 `Ctrl + O` 选择 `maidata.txt`、ZIP、ADX。压缩包需要包含 `maidata.txt`。 |
| 保留所有难度和编辑状态 | 按 `Ctrl + S` 确认保存位置。压缩包首次保存会另选文件夹，原包保持不变。工程标记、循环区间等信息保存在 `.maiforge`。 |
| 分享谱面 | 选择「导出谱面」，输出文件夹、ZIP、ADX 或纯文本。只需要 Simai 时选 TXT。 |
| 分享演示视频 | 选择「导出视频」，将当前难度输出为 30 或 60 fps 的 MP4，支持 1080p 和正方形画面。音符音和正解音可分别混入。 |

## 参与开发

欢迎在 [Issues](https://github.com/CutrelyAlex/MaiForge/issues) 提交问题或建议。遇到谱面解析或预览差异时，请附上能复现问题的最短 Simai 片段、BPM、出现时间和预期效果。

**后续计划**　完善复杂路径和手顺的检测，探索音源分离辅助与 AI 编辑建议。

<details>
<summary><strong>从源码构建、运行测试与检查示例谱面</strong></summary>

在仓库根目录打开 PowerShell。编译前请先关闭正在使用同一输出目录的编辑器。

```powershell
.\dev.cmd restore MaiForge.slnx --locked-mode
.\dev.cmd build MaiForge.slnx -c Release --no-restore
.\dev.cmd test --solution MaiForge.slnx -c Release --no-build
.\dev.cmd run --project src/MaiForge.Cli -c Release --no-build -- inspect "./examples/simai/工作区示例" --notes
.\dev.cmd run --project src/MaiForge.Desktop -c Release --no-build
```

`dev.cmd` 优先使用 `%USERPROFILE%\.dotnet` 下的 .NET 10 SDK。依赖版本集中在 [Directory.Packages.props](Directory.Packages.props)。更新依赖时，请一并提交相应锁文件。

| 模块 | 职责 |
| --- | --- |
| [Desktop](src/MaiForge.Desktop) | Avalonia 工作区、SkiaSharp 绘制、音频播放和视频导出 |
| [Simai](src/MaiForge.Simai) | 解析、源码定位、谱面变换、工程读写与音效调度 |
| [Core](src/MaiForge.Core) | 拍位、速度映射、音符与工程数据模型 |
| [CLI](src/MaiForge.Cli) | 命令行检查、单键修改与导出 |
| [Tests](tests/MaiForge.Tests) · [Smoke](tools/MaiForge.Smoke) | 单元测试、Windows 实窗交互和导出验证 |

</details>

## 致谢与许可

谱面解析参考 [MajSimai](https://github.com/TeamMajdata/MajSimai)，批量编辑、时间轴、视频导出和无理检测参考 [MiaCode](https://github.com/Team-MiaCode/MiaCode)。音频处理参考 [MajdataEdit-NeoX](https://github.com/re-poem/MajdataEdit-NeoX)。路径分类和无理检测结果对照 [MaiMuriDX](https://github.com/Minepig/MaiMuriDX)。各项目保留原有权利。

MaiForge 的原创代码采用 [GNU GPL v3.0](LICENSE)（`GPL-3.0-only`）。内置皮肤和音效为网络素材，具体出处和授权条款尚未核实，未纳入代码许可。使用或再分发前请阅读[素材说明](assets/NOTICE.md)。

Copyright © 2026 MaiForge contributors
