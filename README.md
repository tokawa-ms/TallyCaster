![TallyCaster](docs/assets/banner.svg)

![バージョン 0.2.0、Windows 11 x64、.NET 10、RTMP／RTMPS](docs/assets/badges.svg)

日本語 · [English](README-en.md) · [画面で見る操作ガイド（v0.2.4）](docs/README.md)

TallyCaster は、手元の MP4 動画を Microsoft Teams 会議の RTMP-In に送出する Windows アプリです。例えば、開会前の案内、本編、休憩映像を番組順に並べ、それぞれ指定した位置から再生できます。素材が切り替わっても会議への接続とエンコーダーは維持されます。実際の Teams 会議で、RTMP-In への取り込みと会議内での受信を確認しています。

## 最初の配信

1. 開催者が Teams 会議で RTMP-In を有効にします。会議に表示されたサーバー取り込み URL とストリームのキーを、TallyCaster の「配信設定」に貼り付けて「適用」を押します。この時点では送信しません。
2. 右下の「メディアプール」に MP4 をドロップします。素材をダブルクリックするか、選択して「キューに追加」を押すと、左下の「送出キュー」の末尾に入ります。同じファイルを複数回追加することもできます。
3. キューの先頭が左上の「素材プレビュー」に自動で表示されます。途中から使うときは、映像を見ながら「この位置を開始点にする」を押すか、開始位置を `分:秒` で入力して「設定」を押します。この開始位置はキューのその項目に保存されます。「上へ」「下へ」で先頭を変更すると、プレビューも切り替わります。
4. プレビューの「送出」またはキューの「先頭を送出」を押します。素材がオンエアになった時点でその項目がキューから外れ、次の素材がプレビューに入ります。接続や送出に失敗した場合、先頭の項目は残ります。
5. 「再生終了時に次を自動送出」をオンにすると、配信中の素材が正常に終わるたびに次の素材を送出します。オフでも次の素材はプレビューに準備されるため、任意のタイミングで手動送出できます。

### 配信中にできること

| 操作 | 視聴者に届く映像と音声 |
| --- | --- |
| プレビューの再生・頭出し、キューの並べ替え | 配信中の素材には影響しません。 |
| 配信中の映像を操作 | 「映像コントロール」をオンにすると、再生・一時停止・10 秒戻し・10 秒送りができます。一時停止中は静止画と無音を送り、素材が切り替わるとコントロールはオフに戻ります。 |
| 素材が終了 | 自動送出がオフ、またはキューが空なら、黒画面と無音で接続を維持します。読み取りエラーでは自動で次へ進みません。 |
| 配信停止 | 確認後に接続を閉じます。通信障害でも勝手に再接続しません。最後に送信できた位置をプレビューに戻して再開できます。 |

「ログ」タブには映像ビットレートの警告や送出エラーが時刻付きで直近 300 件まで残ります。ビットレートの警告には、その時点の設定値と実測値も記録されます。トラブルの報告には、必要な行を選んで `Ctrl+C` でコピーします。履歴はアプリを閉じると消えます。

## 動作環境とビルド

実行環境は Windows 11 x64 と .NET 10 Desktop Runtime です。Windows N では Media Feature Pack も必要です。起動時に内蔵素材で Media Foundation の復号・符号化を確認し、使えないときは送出を無効にします。

ソースからビルドするには、.NET 10 SDK、PowerShell 7、Visual Studio の「C++ によるデスクトップ開発」（MSVC x64、CMake、Ninja）、および `Ubuntu` という名前の WSL ディストリビューションを用意します。初回の FFmpeg ビルドはソースとツールチェーンをダウンロードします。

```powershell
pwsh -NoProfile -File eng\media\build.ps1
pwsh -NoProfile -File eng\build-native.ps1
dotnet build TallyCaster.sln
dotnet test tests\TallyCaster.Tests
dotnet run --project src\TallyCaster.App
```

ネイティブ DLL のビルド済み出力は `artifacts` 以下に置かれ、.NET ビルド時にアプリへコピーされます。ネイティブブリッジがない場合、メディア結合テストはスキップされます。

## 対応形式と保存先

| 項目 | 内容 |
| --- | --- |
| 入力 | ローカルの MP4。映像は H.264 Baseline／Main／High、Level 5.1 以下、8-bit 4:2:0、SDR。音声は AAC-LC または音声なし。 |
| 出力 | 1280×720・30 fps の H.264 と、48 kHz ステレオの AAC-LC。映像は 500～3,000 kbps（既定 2,000）、音声は 96～192 kbps（既定 128）。 |
| ローカル保存 | `%LOCALAPPDATA%\TallyCaster` の `settings.json` にビットレート、`playlist.json` に未送出の素材のパス・順序・開始位置を保存します。素材本体はコピーしません。再起動時に自動送出はオフです。 |
| 接続情報 | 取り込み URL とストリームのキーはメモリ上だけで扱います。平文の `rtmp://` には確認が必要で、RTMPS から自動的に切り替えることはありません。 |

動きの激しい素材では実測ビットレートが設定を上回る場合があります。[ローカル FLV・ループバック RTMP の検証記録](spikes/PlayoutProbe/README.md)に測定条件と結果があります。メディア処理の構成は[初期設計書](plan/design-teams-rtmp-in-1.md)を参照してください。

## 操作ガイドのプレビュー

GitHub では [操作ガイド](docs/README.md) から各章を読めます。検索と画像拡大を使うには、Python 3 がある PC でリポジトリのルートから次のコマンドを実行し、[ローカルのガイド](http://127.0.0.1:8000/) を開きます。終了するには `Ctrl+C` を押します。

```powershell
python -m http.server 8000 --bind 127.0.0.1 --directory docs
```

Docsify とプラグインは `docs` に同梱しています。GitHub Pages を利用できる場合は、公開元にガイドを含むブランチの `/docs` を指定します。ビルドは不要です。

## ライセンス

TallyCaster のソースコードは [MIT License](LICENSE) で公開しています。同梱する FFmpeg などのコンポーネントには、それぞれのライセンスが適用されます。対象と条件は[サードパーティ表記](THIRD-PARTY-NOTICES.md)にまとめています。

TallyCaster は [FFmpeg](https://ffmpeg.org/) のライブラリを [LGPL 2.1 以降](licenses/FFmpeg/COPYING.LGPLv2.1)で使用しています。[v0.2.4 の配布物](https://github.com/tokawa-ms/TallyCaster/releases/tag/v0.2.4)には、アプリのフォルダー内の `sources\FFmpeg-n8.1.3.tar.gz` に対応する FFmpeg のソース、`eng\media` にビルド設定・スクリプトを同梱しています。互換性のある FFmpeg DLL への差し替えは制限していません。

操作ガイドに同梱する Docsify とプラグインについては、[Docsify のライセンス](docs/vendor/docsify-5.1.0/LICENSE)と[内包ライブラリの表記](docs/vendor/docsify-5.1.0/THIRD-PARTY-NOTICES.md)を参照してください。
