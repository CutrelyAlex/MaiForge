<p align="center">
  <strong>简体中文</strong>　·　<a href="README.en.md">English</a>　·　<a href="README.ja.md">日本語</a>
</p>

<p align="center">
  <img src=".github/images/banner.png" width="100%" alt="MaiForge · maimai 谱面编辑器">
</p>

<p align="center">
  <strong>面向 maimai 自制谱作者的开源编辑器 · Windows / macOS</strong>
</p>

<p align="center">
  <a href="https://github.com/CutrelyAlex/MaiForge/releases/latest"><strong>下载 Windows / macOS 版</strong></a>　·　<a href="https://github.com/CutrelyAlex/MaiForge/releases/tag/v0.6.4">v0.6.4 更新说明</a>　·　<a href="https://github.com/CutrelyAlex/MaiForge/issues">反馈问题</a>
</p>

![在时间轴选中 2 号键滑向 6 号键的星星，框体、Simai 和左侧属性同步定位](.github/images/workspace.png)

拖动面板上的六点手柄可以调整位置，拖到主窗口外可独立显示。排好后，选「视图 → 保存为启动布局」。在「配置 → MaiForge 设置 → 常规」可切换锻橙、曜黑和雾白三种外观。

## 快速开始

- **Windows x64**　完整解压 `-win-x64.zip`，双击 `MaiForge.Desktop.exe`。
- **macOS 15 及以上（实验版）**　Apple 芯片选 `-macos-arm64.zip`，Intel 选 `-macos-x64.zip`。解压后将 `MaiForge.app` 拖入「应用程序」。应用仅使用本地签名，未经 Apple 公证，首次打开可能被系统拦截。

完成或跳过首次引导后，MaiForge 默认打开**曲库**。点击「添加谱面」导入单份谱面，或点击左侧「文件夹」旁的 **＋** 扫描整个目录。双击曲目开始编辑。

想先试用，可以在「软件与帮助 → 使用向导」中选择「内置练习」，按 <kbd>空格</kbd> 试听音符。只编辑谱面可以跳过 FFmpeg。导入音乐、处理视频或导出 MP4 时，按提示安装或选择本地 FFmpeg。

MaiForge 启动时会在后台检查 GitHub 上的正式版。有适用于当前平台的新版时，右上角会出现版本按钮。点击可查看更新说明，确认后才会下载。

## 从空谱到保存

| 步骤 | 操作 |
| --- | --- |
| **开始** | `Ctrl + N` 新建空谱，选「文件 → 导入音频」。已有谱面可用 `Ctrl + O` 打开 `maidata.txt`、ZIP 或 ADX，也可选「文件 → 打开工程文件夹」。 |
| **对拍** | 在「预处理 → 对拍」点「推算 BPM 和首拍」，跟着节拍器试听，确认后点「应用节奏变化」。已知速度时可锁定 BPM，只推算首拍。 |
| **写谱** | `A` 选 Tap，`H` 选 Hold，`Q` 选星星。点击框体或时间轴放置，按 `V` 切回选择工具，也可直接编辑 Simai。按住 `Ctrl` 放绝赞，`Alt` 放保护套。 |
| **检查** | `空格` 播放或暂停，`F11` 全屏预览，`F8` 跳到下一处语法错误或无理提示。 |
| **保存** | `Ctrl + S` 保存全部难度。新建或从压缩包打开的工程首次保存时选择目录，之后直接保存到该目录。 |

Mac 上用 `⌘` 代替 `Ctrl`，用 `⌥` 代替 `Alt`，全屏预览用 `⌃⌘F`。

**自动保存**　选定工程目录后，默认每 2 分钟保存一次有改动的内容。旧版谱面和工程信息保存在工程内的 `auto-saves/`，默认保留 15 版，不含音视频和图片。可在「配置 → MaiForge 设置 → 常规」调整间隔和保留数量。

<table>
  <tr>
    <td width="50%" valign="top">
      <img src=".github/images/draw.png" width="100%" alt="从 4 号键经圆心画到 6 号键，匹配为 4v6"><br>
      <strong>手绘星星</strong><br>
      按住 <kbd>D</kbd> 从外圈拖到另一键位，松开鼠标即可识别路径。图中这一笔对应 <code>4v6</code>。同拍同键的星星在绘制或移动时默认合并为同头星星。
    </td>
    <td width="50%" valign="top">
      <img src=".github/images/check.png" width="100%" alt="框体上的引线指出 A2 区可能提前 100 毫秒触发"><br>
      <strong>无理检测</strong><br>
      将鼠标悬停在时间轴提示点上，框体会标出风险。图中 A2 可能提前 100 毫秒触发。点击提示点即可定位。
    </td>
  </tr>
</table>

打开[无理谱](examples/simai/无理谱/maidata.txt)，点「预览」，再看「无理 → 问题列表」。默认设置下有 6 处红色风险、4 处黄色警告和 4 处蓝色手法提示。

在「配置 → MaiForge 设置」中打开「快捷键」可搜索和改键，打开「Simai 编辑器」可设置输入转换和自动补全。正文上方的「谱面整理」可按小节排版或简化细分。无理检测结果供参考，请结合实际手法判断。

## 预处理与导出

选「工具 → 智能踩音 → 分析起音」，单击波形上的短线定位，右键将它保留为标记。需要分轨试听或识别鼓击时，可在「配置 → MaiForge 设置 → 组件 → 智能踩音」按需安装 Demucs 或 Dettato。

智能对拍默认使用随包附带的 Beat This! `small0`，音频只在本机处理。在「配置 → MaiForge 设置 → 组件 → 节拍检测」可切换到常规检测或下载 `final0`。变速曲请分段核对，应用对拍结果会保留后续变速点。

在「预处理」拖动裁切区间，试听淡入淡出，再将结果应用到工程。背景视频片段可在制谱时间轴上编辑。

![导出视频时试看 MaiForge CiRCLE 转场，底部时间轴显示片头、倒数与正片](.github/images/export.png)

- **分享谱面**　选「导出 → 谱面」，输出文件夹、ZIP、ADX 或 TXT。
- **制作视频**　选「导出 → 视频」，在「画面」调整圆框占比、拍号与 BPM、判定和中央数据，在「片头」设置转场与数拍，用下方时间轴试看成片。开启「批量模式」可一次导出多个工程和难度。
- **查找成品**　默认保存在工作目录的 `outputs/` 下，单次导出按工程名分文件夹，批量导出按时间戳分文件夹。也可单独导出 WAV、GIF 或封面。

<details>
<summary>从源码运行</summary>

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，在仓库根目录运行 `dotnet run --project src/MaiForge.Desktop`。Windows 也可双击 [MaiForge.cmd](MaiForge.cmd)。首次运行需联网还原依赖。

</details>

## 参与开发

欢迎在 [Issues](https://github.com/CutrelyAlex/MaiForge/issues) 提交问题或建议。遇到谱面解析或预览差异时，请附上能复现问题的最短 Simai 片段、BPM、出现时间和预期效果。

---

**致谢** · [MajSimai](https://github.com/TeamMajdata/MajSimai) · [MiaCode](https://github.com/Team-MiaCode/MiaCode) · [MajdataEdit-NeoX](https://github.com/re-poem/MajdataEdit-NeoX) · [MaiMuriDX](https://github.com/Minepig/MaiMuriDX) ·  [MajdataViewAlpha](https://github.com/Jian04/MajdataViewAlpha)


原创代码采用 [GPL-3.0-only](LICENSE)。部分皮肤、音效和封面素材的独立再分发许可尚未核实，不在代码许可范围内，详见[素材说明](assets/NOTICE.md)。
