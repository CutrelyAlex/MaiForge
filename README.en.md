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
  <a href="https://github.com/CutrelyAlex/MaiForge/releases/latest"><strong>Download for Windows / macOS</strong></a>　·　<a href="https://github.com/CutrelyAlex/MaiForge/releases/tag/v0.6.4">What’s new in v0.6.4</a>　·　<a href="https://github.com/CutrelyAlex/MaiForge/issues">Report an issue</a>
</p>

![Selecting the slide from key 2 to key 6 in the timeline highlights the same note on the playfield, in Simai, and in Properties](.github/images/workspace-en.png)

Drag a panel’s six-dot handle to rearrange the workspace or pull it outside the main window to open it separately. Choose **View → Save as startup layout** to keep the arrangement. Switch between Forge Orange, Black and Mist White in **Settings → MaiForge settings → General**.

## Quick start

- **Windows x64** — Extract the entire `-win-x64.zip` archive and run `MaiForge.Desktop.exe`.
- **macOS 15 or later (experimental)** — Choose `-macos-arm64.zip` for Apple silicon or `-macos-x64.zip` for Intel. Extract the archive and drag `MaiForge.app` to Applications. These builds have an ad hoc signature and lack Apple notarization. macOS may block the first launch.

After you finish or skip setup, MaiForge opens the **Library** by default. Choose **Add chart** for a single chart or click **+** next to **Folder** to scan a directory. Double-click a song to start editing.

To try the editor, choose **App & Help → Setup wizard → Practice chart** and press <kbd>Space</kbd> to hear the notes. You can edit charts without FFmpeg. When you import music, process video or export MP4, follow the prompt to install FFmpeg or select a local copy.

At startup, MaiForge checks GitHub for stable releases in the background. When an update is available for your platform, click the version button in the upper right to review the release notes. The download starts only after you confirm.

## Create and save a chart

| Step | Action |
| --- | --- |
| **Start** | Press `Ctrl + N`, then choose **File → Import audio**. Use `Ctrl + O` for `maidata.txt`, ZIP or ADX, or choose **File → Open project folder**. |
| **Sync** | In **Prepare → Beats**, click **Detect BPM and first beat**. Listen with the metronome, then click **Apply timing changes**. If you know the BPM, lock it to detect just the first beat. |
| **Edit** | Choose `A` for Tap, `H` for Hold or `Q` for Slide. Place notes on the playfield or timeline, press `V` to select, or edit Simai directly. Hold `Ctrl` for BREAK or `Alt` for EX. |
| **Check** | Press `Space` to play or pause, `F11` for full-screen preview and `F8` to jump to the next syntax error or playability issue. |
| **Save** | `Ctrl + S` saves all difficulties. For a new project or an opened archive, choose a folder on the first save. Future saves go to that folder. |

On Mac, use `⌘` for `Ctrl`, `⌥` for `Alt` and `⌃⌘F` for full-screen preview.

**Auto-save**　Once the project has a folder, MaiForge saves changes every 2 minutes by default. The project’s `auto-saves/` folder keeps the last 15 versions of the chart and project data, excluding media files. Adjust the interval and history limit in **Settings → MaiForge settings → General**.

<table>
  <tr>
    <td width="50%" valign="top">
      <img src=".github/images/draw.png" width="100%" alt="A freehand path from key 4 through the center to key 6 matches 4v6"><br>
      <strong>Draw a slide</strong><br>
      Hold <kbd>D</kbd> and drag from the outer ring. Release the mouse to match a standard path. This stroke becomes <code>4v6</code>. By default, slides you draw or move to the same key and beat share a head.
    </td>
    <td width="50%" valign="top">
      <img src=".github/images/check-en.png" width="100%" alt="The callout on the playfield shows that A2 may be triggered 100 ms early"><br>
      <strong>Check playability</strong><br>
      Hover over a timeline marker to see the risk on the playfield. Here, A2 may trigger 100 ms early. Click the marker to jump to the note.
    </td>
  </tr>
</table>

Open the [playability example](examples/simai/无理谱/maidata.txt), select **Preview**, then **Checks → Issue list**. With the default settings, you’ll see 6 red risks, 4 yellow warnings and 4 blue technique tips.

In **Settings → MaiForge settings**, open **Shortcuts** to find and reassign commands or **Simai editor** to configure input conversion and autocomplete. Use **Format chart** above the text to arrange measures or simplify subdivisions. Playability checks are estimates. Try the pattern yourself before changing it.

## Prepare and export

Choose **Tools → Onset assistant → Analyze onsets**. Click a tick on the waveform to jump to it or right-click to save it as a marker. For separate stems or drum detection, install Demucs or Dettato under **Settings → MaiForge settings → Components → Onset assistant**.

Beat alignment runs locally with the bundled Beat This! `small0` model. Open **Settings → MaiForge settings → Components → Beat detection** to switch to signal analysis or download `final0`. For songs with tempo changes, check each section by ear. Applying the result preserves later BPM changes.

In **Prepare**, drag the trim handles, audition fades and apply the result to your project. Edit background video clips on the editor timeline.

![Previewing the MaiForge CiRCLE transition in Video export, above a timeline with the intro, countdown and main video](.github/images/export-en.png)

- **Share a chart** — Choose **Export → Chart** for a folder, ZIP, ADX or TXT.
- **Render a video** — In **Export → Video**, adjust the ring size and choose which counters, judgements and tempo information to show. Set the transition and count-in under **Intro**. Preview the result on the output timeline. Enable **Batch mode** to render multiple projects and difficulties together.
- **Find your files** — Look in `outputs/` in the working directory. Single exports use the project name for the subfolder, and batches use a timestamp. You can also export a WAV, GIF or cover image separately.

<details>
<summary>Run from source</summary>

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and run `dotnet run --project src/MaiForge.Desktop` from the repository root. On Windows, you can also double-click [MaiForge.cmd](MaiForge.cmd). The first run needs an internet connection to restore dependencies.

</details>

## Contributing

We welcome bug reports and suggestions on [GitHub Issues](https://github.com/CutrelyAlex/MaiForge/issues). If a chart parses or previews differently than you expect, please include the shortest Simai snippet that reproduces the problem, the BPM, the timestamp, and what you expected to happen.

---

**Acknowledgments** · [MajSimai](https://github.com/TeamMajdata/MajSimai) · [MiaCode](https://github.com/Team-MiaCode/MiaCode) · [MajdataEdit-NeoX](https://github.com/re-poem/MajdataEdit-NeoX) · [MaiMuriDX](https://github.com/Minepig/MaiMuriDX)

Original code is licensed under [GPL-3.0-only](LICENSE). The code license excludes third-party skins, sounds and cover assets. Separate redistribution rights have not been verified. See the [asset notice](assets/NOTICE.md).
