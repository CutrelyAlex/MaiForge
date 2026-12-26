<p align="center">
  <a href="README.md">简体中文</a>　·　<a href="README.en.md">English</a>　·　<strong>日本語</strong>
</p>

<p align="center">
  <img src=".github/images/banner.png" width="100%" alt="MaiForge · maimai 譜面エディター">
</p>

<p align="center">
  <strong>Windows・macOS 向けのオープンソース maimai 譜面エディター</strong>
</p>

<p align="center">
  <a href="https://github.com/CutrelyAlex/MaiForge/releases/latest"><strong>Windows / macOS 版をダウンロード</strong></a>　·　<a href="https://github.com/CutrelyAlex/MaiForge/issues">不具合を報告</a>
</p>

![タイムラインで 2 番から 6 番へのスライドを選ぶと、盤面、Simai、プロパティに同じノーツが表示される](.github/images/workspace-ja.png)

## クイックスタート

- **Windows x64**　`-win-x64.zip` をすべて展開し、`MaiForge.Desktop.exe` を起動します。
- **macOS 15 以降（試験版）**　Apple シリコン搭載 Mac は `-macos-arm64.zip`、Intel 搭載 Mac は `-macos-x64.zip` を選びます。展開後、`MaiForge.app` を「アプリケーション」に移動します。アドホック署名のみで Apple の公証を受けていないため、初回起動時にブロックされる場合があります。

練習用譜面を開き、<kbd>スペース</kbd> を押すとノーツの音を確認できます。

楽曲の読み込みと MP4 の書き出しには FFmpeg が必要です。案内が表示されたら「インストール」または「ファイルを選択」を選ぶと、準備が整い次第、処理が自動で再開します。譜面の編集だけならインストールはスキップできます。

## 譜面の作成から書き出しまで

Mac では表の `Ctrl` を `⌘` に読み替えてください。`⌘` を押しながら配置すると BREAK、`⌥` なら EX になります。やり直しは `⇧⌘Z`、全画面プレビューは `⌃⌘F` です。

| 手順 | 操作 |
| --- | --- |
| **作成** | `Ctrl + N` で新規譜面を作り、「ファイル → 楽曲を読み込む」を選びます。`maidata.txt`、ZIP、ADX は `Ctrl + O` で開けます。 |
| **調整** | 「譜面情報」で BPM を設定して適用します。`Shift` を押しながら波形を左右にドラッグして、最初の拍を合わせます。 |
| **編集** | `A` で TAP、`H` で HOLD、`Q` でスライドを選び、盤面やタイムラインに配置します。`V` で選択ツールに戻ります。左側の Simai も直接編集できます。 |
| **確認** | `スペース` で再生・一時停止、`F11` で全画面表示。`F8` で次の構文エラーや無理押しの警告に移動します。 |
| **出力** | `Ctrl + S` でプロジェクトを保存します。上部の「書き出し」から譜面をフォルダー、ZIP、ADX、TXT で、動画を MP4 で出力できます。 |

<table>
  <tr>
    <td width="50%" valign="top">
      <img src=".github/images/draw.png" width="100%" alt="4 番から中央を通って 6 番まで描いた線を 4v6 と認識"><br>
      <strong>スライドを手描きする</strong><br>
      <kbd>D</kbd> を押しながら外周からドラッグし、マウスを離すと軌道を認識します。図の軌道は <code>4v6</code> です。
    </td>
    <td width="50%" valign="top">
      <img src=".github/images/check-ja.png" width="100%" alt="A2 が 100 ミリ秒早く反応する可能性を盤面上に表示"><br>
      <strong>無理押しを確認する</strong><br>
      タイムラインの警告にカーソルを合わせると、盤面に原因が表示されます。図では A2 が 100 ミリ秒早く反応する可能性があります。警告をクリックすると該当箇所に移動します。
    </td>
  </tr>
</table>

[無理押しのサンプル譜面](examples/simai/无理谱/maidata.txt)を開き、「プレビュー」を選んでから「無理押し → 問題一覧」を開きます。初期設定では、赤の高リスクが6件、黄の警告が4件、青の操作のヒントが4件表示されます。

キー操作は「ヘルプ → 操作とショートカット」で確認できます。無理押しの判定は目安です。実際の運指でも確認してください。

<details>
<summary>ソースから起動する</summary>

[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) をインストールし、リポジトリ直下で `dotnet run --project src/MaiForge.Desktop` を実行します。Windows では [MaiForge.cmd](MaiForge.cmd) のダブルクリックでも起動できます。初回は依存関係の復元にインターネット接続が必要です。

</details>

## 開発に参加する

不具合の報告や機能の提案は [GitHub Issues](https://github.com/CutrelyAlex/MaiForge/issues) で受け付けています。譜面の解析結果やプレビューが想定と異なる場合は、問題を再現できる最小限の Simai コード、BPM、曲中の該当箇所（分・秒）、期待する動作をお知らせください。

---

**謝辞** · [MajSimai](https://github.com/TeamMajdata/MajSimai) · [MiaCode](https://github.com/Team-MiaCode/MiaCode) · [MajdataEdit-NeoX](https://github.com/re-poem/MajdataEdit-NeoX) · [MaiMuriDX](https://github.com/Minepig/MaiMuriDX)

独自のコードには [GPL-3.0-only](LICENSE) が適用されます。同梱のスキンと効果音は対象外で、利用条件は未確認です。[素材に関する注意事項](assets/NOTICE.md)をご覧ください。
