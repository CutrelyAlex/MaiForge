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
  <a href="https://github.com/CutrelyAlex/MaiForge/releases/latest"><strong>Windows / macOS 版をダウンロード</strong></a>　·　<a href="https://github.com/CutrelyAlex/MaiForge/releases/tag/v0.6.3">v0.6.3 の変更点</a>　·　<a href="https://github.com/CutrelyAlex/MaiForge/issues">不具合を報告</a>
</p>

![タイムラインで 2 番から 6 番へのスライドを選ぶと、盤面、Simai、プロパティに同じノーツが表示される](.github/images/workspace-ja.png)

パネルの端にある 6 つの点をドラッグして配置を変えられます。メインウィンドウの外にドラッグすると別ウィンドウになります。「表示 → 起動時のレイアウトとして保存」で配置を保存できます。配色は「設定 → MaiForge 設定 → 一般」でフォージオレンジ、ブラック、ミストホワイトから選べます。

## クイックスタート

- **Windows x64**　`-win-x64.zip` をすべて展開し、`MaiForge.Desktop.exe` を起動します。
- **macOS 15 以降（試験版）**　Apple シリコン搭載 Mac は `-macos-arm64.zip`、Intel 搭載 Mac は `-macos-x64.zip` を選びます。展開後、`MaiForge.app` を「アプリケーション」に移動します。アドホック署名のみで Apple の公証を受けていないため、初回起動時にブロックされる場合があります。

初回セットアップを完了するかスキップすると、起動時に**楽曲ライブラリ**が開きます。「譜面を追加」で譜面を1つ追加するか、左側の「フォルダー」の横にある **＋** でフォルダー全体をスキャンします。曲をダブルクリックすると編集を始められます。

まずは「ソフトウェアとヘルプ → セットアップ → 練習用譜面」を選び、<kbd>スペース</kbd> を押してノーツの音を確認してみてください。譜面の編集だけなら FFmpeg は不要です。楽曲の読み込み、動画の加工、MP4 の書き出しの際は、画面の案内に従って FFmpeg をインストールするか、手元のファイルを選択してください。

## 譜面の作成と保存

| 手順 | 操作 |
| --- | --- |
| **作成** | `Ctrl + N` で新規譜面を作り、「ファイル → 楽曲を読み込む」を選びます。`maidata.txt`、ZIP、ADX は `Ctrl + O` で開けます。フォルダーの場合は「ファイル → プロジェクトフォルダーを開く」を選びます。 |
| **拍合わせ** | 「前処理 → 拍合わせ」で「BPM と先頭拍を検出」を押し、メトロノームで確認してから「リズム変更を適用」を押します。BPM が分かっている場合は、BPM を固定して先頭拍だけを検出できます。 |
| **編集** | `A` で TAP、`H` で HOLD、`Q` でスライドを選び、盤面やタイムラインに配置します。`Ctrl` を押しながら配置すると BREAK、`Alt` なら EX になります。`V` で選択ツールに戻ります。Simai の直接編集もできます。 |
| **確認** | `スペース` で再生・一時停止、`F11` で全画面プレビュー。`F8` で次の構文エラーや無理押しの指摘に移動します。 |
| **保存** | `Ctrl + S` で全難易度を保存します。新規作成した場合や圧縮ファイルから開いた場合は、初回保存時にフォルダーを選びます。次回から同じ場所に保存されます。 |

Mac では `Ctrl` の代わりに `⌘`、`Alt` の代わりに `⌥` を使います。全画面プレビューは `⌃⌘F` です。

**自動保存**　保存先が決まると、初期設定では 2 分ごとに変更を保存します。プロジェクト内の `auto-saves/` に譜面とプロジェクト情報の履歴を 15 件まで残します。音声・動画・画像は含みません。「設定 → MaiForge 設定 → 一般」で保存間隔と履歴の件数を変更できます。

<table>
  <tr>
    <td width="50%" valign="top">
      <img src=".github/images/draw.png" width="100%" alt="4 番から中央を通って 6 番まで描いた線を 4v6 と認識"><br>
      <strong>スライドを手描きする</strong><br>
      <kbd>D</kbd> を押しながら外周からドラッグし、マウスを離すと軌道を認識します。図の軌道は <code>4v6</code> です。初期設定では、描画や移動で始点とタイミングが重なると、始点が 1 つにまとまります。
    </td>
    <td width="50%" valign="top">
      <img src=".github/images/check-ja.png" width="100%" alt="A2 が 100 ミリ秒早く反応する可能性を盤面上に表示"><br>
      <strong>無理押しを確認する</strong><br>
      タイムラインの警告にカーソルを合わせると、盤面に原因が表示されます。図では A2 が 100 ミリ秒早く反応する可能性があります。警告をクリックすると該当箇所に移動します。
    </td>
  </tr>
</table>

[無理押しのサンプル譜面](examples/simai/无理谱/maidata.txt)を開き、「プレビュー」を選んでから「無理押し → 問題一覧」を開きます。初期設定では、赤の高リスクが6件、黄の警告が4件、青の操作のヒントが4件表示されます。

「設定 → MaiForge 設定」の「ショートカット」でキーを検索・変更できます。「Simai エディター」では入力変換と入力補完を設定できます。本文上部の「譜面の整形」で小節ごとの整形や細分の簡略化ができます。無理押しの判定は目安です。実際の運指でも確認してください。

## 前処理と書き出し

「ツール → 採音アシスト → 発音タイミングを解析」を選びます。波形上の短い線をクリックするとその位置に移動し、右クリックするとマーカーとして残せます。パート別の試聴やドラムの検出には、「設定 → MaiForge 設定 → コンポーネント → 採音アシスト」から Demucs または Dettato をインストールしてください。

自動拍合わせには同梱の Beat This! `small0` を使用し、音声は端末内で処理します。「設定 → MaiForge 設定 → コンポーネント → ビート検出」で波形解析への切り替えや `final0` のダウンロードができます。変速曲は区間ごとに試聴してください。結果を適用しても曲中の BPM 変更は残ります。

「前処理」で切り出す範囲をドラッグして調整し、フェードイン・フェードアウトを試聴してからプロジェクトに適用できます。背景動画のクリップは譜面編集画面のタイムラインで編集できます。

![MaiForge CiRCLE のトランジションをプレビュー。下のタイムラインにはイントロ、カウントダウン、本編を表示](.github/images/export-ja.png)

- **譜面の共有**　「書き出し → 譜面」でフォルダー、ZIP、ADX、TXT から形式を選びます。
- **動画の作成**　「書き出し → 動画」でリング径、拍子と BPM、判定や中央表示を調整できます。イントロでトランジションと予備拍を設定し、下のタイムラインで仕上がりを確認します。「一括モード」では複数のプロジェクトや難易度をまとめて書き出せます。
- **保存先**　初期設定では作業ディレクトリの `outputs/` 内に、通常はプロジェクト名、一括モードでは日時を含むフォルダーが作られます。WAV、GIF、表紙画像も個別に書き出せます。

<details>
<summary>ソースから起動する</summary>

[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) をインストールし、リポジトリ直下で `dotnet run --project src/MaiForge.Desktop` を実行します。Windows では [MaiForge.cmd](MaiForge.cmd) のダブルクリックでも起動できます。初回は依存関係の復元にインターネット接続が必要です。

</details>

## 開発に参加する

不具合の報告や機能の提案は [GitHub Issues](https://github.com/CutrelyAlex/MaiForge/issues) で受け付けています。譜面の解析結果やプレビューが想定と異なる場合は、問題を再現できる最小限の Simai コード、BPM、曲中の該当箇所（分・秒）、期待する動作をお知らせください。

---

**謝辞** · [MajSimai](https://github.com/TeamMajdata/MajSimai) · [MiaCode](https://github.com/Team-MiaCode/MiaCode) · [MajdataEdit-NeoX](https://github.com/re-poem/MajdataEdit-NeoX) · [MaiMuriDX](https://github.com/Minepig/MaiMuriDX)

独自のコードには [GPL-3.0-only](LICENSE) が適用されます。同梱のスキン、効果音、表紙用の素材は対象外で、個別の再配布許諾は未確認です。[素材に関する注意事項](assets/NOTICE.md)をご覧ください。
