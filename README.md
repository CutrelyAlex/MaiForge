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
  <a href="https://github.com/CutrelyAlex/MaiForge/releases/latest"><strong>下载 Windows / macOS 版</strong></a>　·　<a href="https://github.com/CutrelyAlex/MaiForge/issues">反馈问题</a>
</p>

![在时间轴选中 2 号键滑向 6 号键的星星，圆盘、Simai 和右侧属性同步定位](.github/images/workspace.png)

## 快速开始

- **Windows x64**　下载 `-win-x64.zip`，完整解压后双击 `MaiForge.Desktop.exe`。
- **macOS 15 及以上（实验版）**　Apple 芯片选 `-macos-arm64.zip`，Intel 选 `-macos-x64.zip`。解压后将 `MaiForge.app` 拖入「应用程序」。此版仅使用本地签名，未经 Apple 公证，首次打开可能被系统拦截。

在内置练习中按 <kbd>空格</kbd> 即可试听音符。

导入音乐和导出 MP4 需要 FFmpeg。首次使用时，按提示选择「下载安装」或「选择本地文件」，完成后会自动继续。只编辑谱面可以跳过安装。

## 从空谱到导出

在 Mac 上，下表的 `Ctrl` 换成 `⌘`。按住 `⌘` 放绝赞，`⌥` 放保护套，`⇧⌘Z` 重做，`⌃⌘F` 全屏预览。

| 步骤 | 操作 |
| --- | --- |
| **开始** | 按 `Ctrl + N` 新建空谱，再选「文件 → 导入音频」。按 `Ctrl + O` 可打开 `maidata.txt`、ZIP 或 ADX。 |
| **对拍** | 在「工程」里设置 BPM 并应用。按住 `Shift` 左右拖动原曲波形，对齐第一拍。 |
| **写谱** | 按 `A` 选 Tap、`H` 选 Hold、`Q` 选星星，在圆盘或时间轴上放置。按 `V` 切回选择工具，也可直接编辑 Simai。 |
| **预览** | 按 `空格` 播放或暂停，`F11` 全屏预览。按 `F8` 跳到下一处语法错误或无理提示。 |
| **导出** | 按 `Ctrl + S` 保存工程。点击「导出」，将谱面存为文件夹、ZIP、ADX 或 TXT，也可导出 MP4 视频。 |

<table>
  <tr>
    <td width="50%" valign="top">
      <img src=".github/images/draw.png" width="100%" alt="从 4 号键经圆心画到 6 号键，匹配为 4v6"><br>
      <strong>手绘星星</strong><br>
      按住 <kbd>D</kbd> 从外圈拖到另一键位，松开鼠标即可识别路径。图中这一笔对应 <code>4v6</code>。
    </td>
    <td width="50%" valign="top">
      <img src=".github/images/check.png" width="100%" alt="圆盘上的引线指出 A2 区可能提前 100 毫秒触发"><br>
      <strong>无理检测</strong><br>
      将鼠标悬停在时间轴提示点上，圆盘会标出风险。图中 A2 可能提前 100 毫秒触发。点击提示点即可定位。
    </td>
  </tr>
</table>

打开[无理谱](examples/simai/无理谱/maidata.txt)，点「预览」，再看「无理 → 问题列表」。默认设置下有 6 处红色风险、4 处黄色警告和 4 处蓝色手法提示。

更多按键见「帮助 → 操作与快捷键」。无理检测结果供参考，请结合实际手法判断。

<details>
<summary>从源码运行</summary>

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，在仓库根目录运行 `dotnet run --project src/MaiForge.Desktop`。Windows 也可双击 [MaiForge.cmd](MaiForge.cmd)。首次运行需联网还原依赖。

</details>

## 参与开发

欢迎在 [Issues](https://github.com/CutrelyAlex/MaiForge/issues) 提交问题或建议。遇到谱面解析或预览差异时，请附上能复现问题的最短 Simai 片段、BPM、出现时间和预期效果。

---

**致谢** · [MajSimai](https://github.com/TeamMajdata/MajSimai) · [MiaCode](https://github.com/Team-MiaCode/MiaCode) · [MajdataEdit-NeoX](https://github.com/re-poem/MajdataEdit-NeoX) · [MaiMuriDX](https://github.com/Minepig/MaiMuriDX)

原创代码采用 [GPL-3.0-only](LICENSE)。内置皮肤和音效的授权尚未核实，不在代码许可范围内，详见[素材说明](assets/NOTICE.md)。
