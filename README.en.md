<p align="center">
  <a href="README.md">简体中文</a>　·　<strong>English</strong>　·　<a href="README.ja.md">日本語</a>
</p>

<p align="center">
  <img src=".github/images/banner.png" width="100%" alt="MaiForge · maimai chart editor">
</p>

<p align="center">
  <strong>An open-source maimai chart editor for Windows and macOS</strong>
</p>

<p align="center">
  <a href="https://github.com/CutrelyAlex/MaiForge/releases/latest"><strong>Download for Windows / macOS</strong></a>　·　<a href="https://github.com/CutrelyAlex/MaiForge/issues">Report an issue</a>
</p>

![Selecting the slide from key 2 to key 6 in the timeline highlights the same note on the playfield, in Simai, and in Properties](.github/images/workspace-en.png)

## Quick start

- **Windows x64** — Extract the entire `-win-x64.zip` archive and run `MaiForge.Desktop.exe`.
- **macOS 15 or later (experimental)** — Choose `-macos-arm64.zip` for Apple silicon or `-macos-x64.zip` for Intel. Extract the archive and drag `MaiForge.app` to Applications. These builds have an ad hoc signature and lack Apple notarization. macOS may block the first launch.

Open the practice chart and press <kbd>Space</kbd> to hear the notes.

Audio import and MP4 export require FFmpeg. When prompted, select **Install** or **Choose local file**. MaiForge will then resume the operation automatically. You can skip installation if you only want to edit charts.

## From a blank chart to export

On Mac, use `⌘` in place of `Ctrl` in the table. Hold `⌘` for BREAK or `⌥` for EX. Use `⇧⌘Z` to redo and `⌃⌘F` for full-screen preview.

| Step | Action |
| --- | --- |
| **Start** | Press `Ctrl + N`, then choose **File → Import audio**. To open `maidata.txt`, a ZIP, or an ADX file, press `Ctrl + O`. |
| **Sync** | Set the BPM in **Project** and apply the change. Hold `Shift` and drag the waveform horizontally to align the first beat. |
| **Edit** | Choose `A` for Tap, `H` for Hold, or `Q` for Slide. Place notes on the playfield or timeline. Use `V` to select notes, or edit Simai directly. |
| **Preview** | Press `Space` to play or pause, `F11` for full screen, and `F8` to jump to the next syntax error or playability warning. |
| **Export** | Press `Ctrl + S` to save the project. Choose **Export** to share a chart as a folder, ZIP, ADX, or TXT, or render an MP4 video. |

<table>
  <tr>
    <td width="50%" valign="top">
      <img src=".github/images/draw.png" width="100%" alt="A freehand path from key 4 through the center to key 6 matches 4v6"><br>
      <strong>Draw a slide</strong><br>
      Hold <kbd>D</kbd> and drag from the outer ring. Release the mouse to match a standard path. This stroke becomes <code>4v6</code>.
    </td>
    <td width="50%" valign="top">
      <img src=".github/images/check-en.png" width="100%" alt="The callout on the playfield shows that A2 may be triggered 100 ms early"><br>
      <strong>Check playability</strong><br>
      Hover over a timeline marker to see the risk on the playfield. Here, A2 may trigger 100 ms early. Click the marker to jump to the note.
    </td>
  </tr>
</table>

Open the [playability example](examples/simai/无理谱/maidata.txt), select **Preview**, then **Checks → Issue list**. With the default settings, you’ll see 6 red risks, 4 yellow warnings and 4 blue technique tips.

See **Help → Controls and shortcuts** for more keys. Playability checks are estimates. Try the pattern yourself before changing it.

<details>
<summary>Run from source</summary>

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and run `dotnet run --project src/MaiForge.Desktop` from the repository root. On Windows, you can also double-click [MaiForge.cmd](MaiForge.cmd). The first run needs an internet connection to restore dependencies.

</details>

## Contributing

We welcome bug reports and suggestions on [GitHub Issues](https://github.com/CutrelyAlex/MaiForge/issues). If a chart parses or previews differently than you expect, please include the shortest Simai snippet that reproduces the problem, the BPM, the timestamp, and what you expected to happen.

---

**Acknowledgments** · [MajSimai](https://github.com/TeamMajdata/MajSimai) · [MiaCode](https://github.com/Team-MiaCode/MiaCode) · [MajdataEdit-NeoX](https://github.com/re-poem/MajdataEdit-NeoX) · [MaiMuriDX](https://github.com/Minepig/MaiMuriDX)

Original code is licensed under [GPL-3.0-only](LICENSE). Bundled skins and sounds are excluded. Their licensing terms are unverified. See the [asset notice](assets/NOTICE.md).
