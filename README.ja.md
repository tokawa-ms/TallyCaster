# TallyCaster

[English](README.md)

TallyCaster（タリーキャスター）は、ローカルの動画素材を Microsoft Teams の RTMP-In に送出する Windows アプリです。素材を送出している間に、次の素材を試聴しながら開始位置を決めておき、「送出」を押すと映像と音声が一緒に切り替わります。すべての素材を会議への一つの接続で送るため、切り替えのたびに Teams へ接続し直したり、エンコーダーを起動し直したりすることはありません。

素材の復号と H.264／AAC の符号化には Windows の Media Foundation を使い、アプリ自体はコーデックを同梱しません。FFmpeg はデコーダーやソフトウェアエンコーダーを含めずにビルドした LGPL の共有ライブラリとして同梱しています。担当するのは、スケーリング、リサンプリング、Windows のエンコーダーの呼び出し、FLV への多重化、RTMP／RTMPS による送信です。

設計書は [plan/design-teams-rtmp-in-1.md](plan/design-teams-rtmp-in-1.md)、画面の見本は [plan/screens.html](plan/screens.html) にあります。

## 現在の状況

バージョン 0.1.0 は開発版で、アプリとして次の機能を備えています。

- ダッシュボード：メディアプール、試聴と開始位置の指定ができる送出キュー、オンエア表示・音声レベル・映像ビットレートの実測値を示す番組モニター
- 配信設定タブ：Teams のサーバー取り込み URL、ストリームのキー、送出品質
- 英語と日本語の画面（Windows の表示言語に従って切り替え）

出力は、ローカルの FLV への書き出しと、ループバックの RTMP 受信で確認しています。測定結果は [spikes/PlayoutProbe/README.md](spikes/PlayoutProbe/README.md) にまとめています。実際の Teams 会議への送出、正規の証明書を使った RTMPS の確認、ZIP と MSIX のパッケージ作成はまだ行っていません。インストーラーはなく、ビルド出力から起動します。

細かい模様や動きの多い素材では、映像の実際のビットレートが設定値を上回ることがあります。原因と測定値は PlayoutProbe の README に記載しています。

## 動作環境

TallyCaster の実行には次が必要です。

- Windows 11 x64。Media Foundation の H.264 エンコーダーが Windows Server では使えないため、Server は対象外です。
- .NET 10 Desktop Runtime。
- Windows に含まれる Media Foundation の H.264／AAC コンポーネント。N エディションでは Media Feature Pack が必要です。起動時に内蔵の短い素材を実際に復号・符号化し、失敗した場合は送出できないようにしています。

ソースからのビルドには、さらに次が必要です。

- .NET 10 SDK と PowerShell 7（`pwsh`）
- C++ によるデスクトップ開発のワークロードを入れた Visual Studio または Build Tools（MSVC x64 ツールと、付属の CMake・Ninja を使います）
- FFmpeg のクロスコンパイル用に、`Ubuntu` という名前のディストリビューションを入れた WSL。mingw-w64 と NASM のパッケージは `apt-get download` で取得するため、root 権限は不要です。
- GitHub から FFmpeg のソースを取得するためのインターネット接続

## ビルド

```powershell
pwsh -NoProfile -File eng\media\build.ps1
pwsh -NoProfile -File eng\build-native.ps1
dotnet build TallyCaster.sln
dotnet test tests\TallyCaster.Tests
```

1 行目は FFmpeg の DLL を `artifacts\media-runtime\win-x64` にビルドし、ソース、構成、ハッシュを `eng\media\runtime-lock.json` に記録します。再実行が必要なのは FFmpeg のバージョンや構成を変えたときだけです。`-Verify` を付けると、再ビルドせずに既存の DLL をロックファイルと照合します。2 行目はネイティブのメディアブリッジ `TallyCaster.MediaBridge.dll` を `artifacts\native\win-x64` にビルドします。どちらも .NET のビルドで、それを使うプロジェクトの出力フォルダーにコピーされます。

ネイティブブリッジをビルドしていない場合、Media の結合テストはスキップされます。

アプリは次のコマンドで起動します。

```powershell
dotnet run --project src\TallyCaster.App
```

## 使い方

1. Teams で開催者が会議の RTMP-In を有効にします。会議に参加したら、Teams に表示されるサーバー取り込み URL とストリームのキーをコピーします。
2. 「配信設定」タブに二つの値を貼り付けて「適用」を押します。「適用」は入力を検査するだけで、「送出」を押すまで何も送信しません。Teams が暗号化されていない `rtmp://` の URL を発行した場合は確認を求めます。RTMPS で失敗しても、自動で RTMP に切り替えることはありません。
3. 「送出品質」で映像のビットレート（500～3,000 kbps、既定 2,000）と音声のビットレート（96～192 kbps、既定 128）を選びます。選んだ値は次に「送出」で始めるセッションから使われ、接続中や送出中は変更できません。
4. 「ダッシュボード」で「ファイルを追加…」を押すか、メディアプールに MP4 ファイルをドロップします。メディアプールには素材ごとに尺、形式、音声の有無、利用できるかどうかが表示されます。
5. 素材を選んで「キューへ」を押します。送出キューで試聴映像を再生・一時停止・シークし、「この位置を開始点にする」を押すか、開始位置を `分:秒` で入力して「設定」を押します。すでに待機中の素材がある場合は、置き換える前に確認を求めます。
6. 「送出」を押します。最初の「送出」で接続し、指定した位置から送出を始めます。以降の「送出」は同じ接続のまま待機中の素材に切り替え、送出キューを空けます。番組モニターの赤枠と ON AIR の表示は、映像を実際に送り始めてから点灯します。
7. 素材が最後まで進むと、黒画面と無音を送りながら待機中であることを表示します。次の素材を自動で送出することはありません。
8. セッションを終えるときは「配信停止」を押します。接続が切れた場合は、最後に送信した位置を表示し、「この位置をキューへ」で頭出しし直せるようにします。自動で再接続することはありません。

受け付ける素材は、H.264（Baseline、Main、High、Level 5.1 以下、8-bit 4:2:0、SDR）の映像と、AAC-LC の音声または音声なしのローカル MP4 ファイルです。送出は 1280×720・30 fps、H.264 Main・固定ビットレート、2 秒ごとのキーフレーム、B フレームなしで、音声は AAC-LC・48 kHz・ステレオです。縦横比が異なる素材は余白を黒で埋め、モノラルの音声は左右両方に送ります。

## 設定と機密情報

サーバー取り込み URL とストリームのキーはメモリ上にだけ保持し、ディスクには保存しません。ネイティブブリッジは FFmpeg のログの本文を破棄するため、キーがログに残ることもありません。保存するのは選択したビットレートだけで、保存先は `%LOCALAPPDATA%\TallyCaster\settings.json` です。

## リポジトリの構成

| パス | 内容 |
|---|---|
| `src/TallyCaster.Core` | ドメインモデル、入力検査、設定、送出の状態遷移（`PlayoutController`）。Windows に依存しない |
| `src/TallyCaster.Media` | メディアエンジンの .NET 側。ネイティブブリッジの呼び出し、送出セッション、試聴、ビットレート計測 |
| `src/TallyCaster.App` | WPF アプリ（MVVM）と英語・日本語のリソース |
| `native/media_bridge` | Media Foundation と FFmpeg をつなぐ C／C++ のブリッジ。小さな C ABI で公開する |
| `eng` | FFmpeg とブリッジのビルドスクリプト、`runtime-lock.json` |
| `spikes/PlayoutProbe` | 出力の試験に使うコマンドラインのプローブ、試験素材の生成スクリプト、解析スクリプト |
| `tests/TallyCaster.Tests` | Core、Media、App の xUnit テスト |
| `plan` | 設計書と画面の見本 |
| `licenses` | サードパーティ コンポーネントのライセンス文 |

## サードパーティ ソフトウェア

FFmpeg は LGPL 2.1 以降のライセンスで配布しています。バージョン、ビルド構成、ライセンス文は [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) に記載しています。
