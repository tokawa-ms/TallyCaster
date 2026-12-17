---
goal: 'TallyCaster：Teams RTMP-In 向け Windows 素材送出アプリの設計と実装計画'
version: '1.0'
date_created: '2026-11-27'
last_updated: '2026-12-08'
owner: 'TallyCaster 開発チーム'
status: 'Planned'
tags: [design, windows, csharp, teams, rtmp, media]
---

# Introduction

![Status: Planned](https://img.shields.io/badge/status-Planned-blue)

**2026-12-18 追記。** 本書の表示言語とパッケージに関する記述は初期設計時のものです。v0.3.1 では保存済みの表示言語を優先し、未設定なら Windows の表示言語が日本語のときは日本語、それ以外では英語で起動します。アプリ内で切り替えた言語は次回も使われます。`Strings.resx` が日本語、`Strings.en.resx` が英語で、MSI・ZIP の両方に `en\TallyCaster.resources.dll` を同梱します。現行の手順は[操作ガイド](../docs/README.md)を参照してください。

**2026-12-08 追記。** 実際の Teams 会議で、TallyCaster から RTMP-In への取り込みと会議内での受信を確認した。本書の Teams に関する試験計画（TASK-003、TEST-008）と 6章の測定結果は、設計時点のものである。

## TallyCaster：Teams RTMP-In 向け Windows 素材送出アプリ

TallyCaster（タリーキャスター）は、ローカルの動画素材を Microsoft Teams の RTMP-In に送出する Windows アプリである。オペレーターが次の素材の頭出しをしている間も、現在の素材はそのまま Teams に流れる。「送出」を押したときにだけ映像と音声を一緒に切り替える。素材ごとにエンコーダーを起動するのではなく、会議に対する一つの送出接続に、選択した素材を供給する。映像・音声の復号と符号化には Windows の Media Foundation を使い、配布物にはコーデックの実装を含めない。

[画面設計見本](./screens.html)はローカルで開ける。「送出ダッシュボード」と「配信設定」の2タブで構成し、表示例を変えるとオンエアと切断時の違いを確認できる。英語・日本語を切り替えて比較できるが、ネットワーク接続、素材の再生・送出は行わない。

## 1. Requirements & Constraints

### 操作と画面

| ID | 画面 | 操作と結果 |
|---|---|---|
| REQ-001 | 配信設定 | Teams の「サーバー取り込み URL」「ストリームのキー」を別々に貼り付ける。「適用」は入力検査のみで送信しない。キーはマスク表示。接続中から切断完了までは編集不可。同じタブの「送出品質」で映像・音声のビットレートを選ぶ（REQ-009）。 |
| REQ-002 | ダッシュボード下段：メディアプール | ファイル選択またはドロップで複数のローカル素材を登録する。素材名・尺・映像形式・音声の有無・利用可否を表示。選択や「キューへ」は左上にだけ反映し、番組は変えない。 |
| REQ-003 | ダッシュボード左上：送出キュー | 待機枠は **1件**。「キューへ」で選択素材を用意する。既存の待機素材があれば置換確認し、キャンセル時は維持する。同じ素材を異なる位置でもう一度用意できる。 |
| REQ-004 | 左上：頭出し | 待機映像を再生・一時停止・シークしながら、右上で番組を監視できる。「この位置を開始点にする」か `分:秒` の直接入力で開始点を指定する。試聴位置と確定済み開始点は別。指定を変えると再準備し、準備中は「送出」不可。 |
| REQ-005 | 左上：送出 | 初回の「送出」で接続し、準備済みの位置から再生する。配信中の「送出」は接続を張り直さずにカットする。切替が成立した時点で待機枠を空ける。連打で二度送らない。 |
| REQ-006 | ダッシュボード右上：配信中 | 左と同じ大きさの映像面にエンコード直前の番組を表示し、素材名、素材内時刻、残り、送信状態、音声レベル、ビットレートの設定値と映像の実測値（REQ-009）を併記。素材ファイルの別再生ではない。両モニターは常に左右に固定し、素材が増えたときは下段の一覧だけスクロールする。 |
| REQ-007 | オンエア表示・共通状態 | **赤枠は右の映像面だけ**。最初の素材パケット書込成功後の `Live`、および黒画面・無音を実送出している `Holding` のとき「● ON AIR」を併記。`Idle / Connecting / Stopping / Faulted` は非赤枠と状態名。接続成功だけでは点灯せず、障害検知時は即時消灯する。設定タブに移動しても送出は続く。「配信停止」と配信中のアプリ終了は確認を要する。 |

**運用例。** 右上で開会映像 A の赤枠を確認しながら、下段から素材 B を選び、左上で `2:35` に頭出しする。この間、右上の映像も音声も A のままである。「送出」を押すと右上が B の 2 分 35 秒に切り替わる。B を監視しながら、空いた左上の枠に A を入れ直せる。

### UI 言語とリソース

- **REQ-008**: 英語を基準言語とする。起動時、最初のウィンドウや ViewModel を作る前に Windows のユーザー表示言語に対応する `CultureInfo.CurrentUICulture` を取得する。`ja-JP` と `ja` は日本語、`en-US` と `en-GB` は英語、未対応の `fr-FR` は英語。入力キーボードや地域の書式 (`CurrentCulture`) から UI 言語を決めない。UI 言語変更は OS 設定変更後の次回起動で反映する。
- **PAT-001**: WPF プロジェクトは `<NeutralLanguage>en</NeutralLanguage>` とする。`Resources\Strings.resx`（完全な英語辞書）はメインアセンブリに埋め込み、`Resources\Strings.ja.resx` はサテライトにする。`ResourceManager.GetString(key, uiCulture)` が特定カルチャー → 親（`ja-JP → ja`）→ 中立英語の順に解決する。個別キー欠落も英語へ戻し、英語自体のキー欠落はビルドエラーにする。
- **PAT-002**: ボタン・タブ・状態・入力エラー・確認ダイアログ・ツールチップ・読み上げ名を意味の安定したキーで取得する。例：`Action_Take` は `Take`／`送出`、`Status_Disconnected` は `Disconnected`／`切断`。Core はメッセージを組み立てず状態コードと引数を返す。訳文は番号付き引数で文全体を整形し、ファイル名、URL、キー、プロトコル値は翻訳しない。時刻の `m:ss` は言語非依存とする。
- **PAT-003**: 言語追加は `Strings.<BCP-47>.resx` と MSIX の表示名・説明用リソース、サポート言語宣言を追加するだけとし、言語ごとの C# 分岐や別画面は作らない。ZIP と MSIX に `ja\TallyCaster.resources.dll` を含め、英語を既定とする。例：`fr` を追加すれば `fr-CA → fr`。幅を固定したラベルや文字入り画像を避け、長い訳文・画面拡大・読み上げを試験する。

**開始位置の契約。** 直接入力は半角 `m:ss`（分は0以上、秒は00～59）。`0:00` は先頭、`2:35` は155秒。プレビュー指定はフレームの表示時刻を保持し、表示上はミリ秒も示す。負値、秒の桁違い、尺以上、指定点以降に映像フレームがない場合は理由を表示する。素材の最初の表示時刻を0とし、指定位置以前のキーフレームにシークしてデコードし、指定位置以上の最初の表示フレームを採用する。音声もその表示時刻までトリムする。Media Foundation の `SetCurrentPosition` は正確な位置を保証せず、通常は直前のキーフレームから出力するため、指定位置までの破棄はアプリ側で行う。時刻の基準は後述の「時刻の補正」に従う。シークできない素材はキューに入れない。

**初版の運用方針。** 素材末尾で次の素材を勝手に送らない。黒画面・無音を同じ接続で送って「待機映像を送出中」と表示する。「送出」で待機素材へ移り、「配信停止」でのみ通常切断する。回線障害時は時刻を進めず、最後に送信処理が成功した素材位置を復旧候補として提示する。これは視聴者が見た最終位置ではない。自動再接続・自動再生はせず、操作者が頭出しを確認して再送する。

### Teams 側の前提と出力形式

- **CON-001**: Teams の会議に外部の映像を取り込む方式には、RTMP-In と **SRT-In** がある。本設計は RTMP-In を対象とし、[RTMP-In の管理](https://learn.microsoft.com/ja-jp/microsoftteams/meetings-rtmp-in) と [エンコーダーの設定](https://learn.microsoft.com/ja-jp/microsoftteams/teams-encoder-setup) に従う。SRT-In の URL を RTMP の URL に変換して使わない。
- **CON-002**: 開催者のライセンス・会議ポリシーが RTMP 入力を許可し、対象会議のオプションで RTMP-In が有効であること。会議参加後、Teams が発行した URL とキーの組を使用する。必要なら開催者が Teams でフィードをステージに上げる。アプリによる送信、Teams での受信、参加者への公開は別の状態である。
- **CON-003**: 公式の映像条件は H.264/AVC、720p は CBR、1080p は CBR または VBR、29.97/30 fps 以上、正方画素。ホスト・ポートは発行値を優先する。公式資料は旧単一ストリームの 1935/1936 と新系統の 50118/50119、2026年末までの移行を記載している。ポートやドメインを旧値に固定しない。

**初版の固定プリセット。** 映像・音声のビットレート（REQ-009）を除き、次の値は初版で固定する。Teams の必須値（CON-003）とは区別する。

- **映像**: 1280×720、プログレッシブ、30 fps 固定、SAR 1:1、H.264 Main、CBR（ビットレートは REQ-009）、GOP 最大60フレーム（2秒）、Bフレームなし。縦横比を保ち余白を黒で埋める。
- **音声**: AAC-LC、48 kHz、ステレオ（ビットレートは REQ-009）。モノは左右へ、音声なしは無音。待機側の試聴音や PC のシステム音は送出音声に混ぜない。
- **転送**: FLV に多重化し RTMPS を優先。Teams が平文の RTMP URL を発行した場合は警告と明示確認を経て使用する。RTMPS 失敗時に平文へ降格しない。
- **入力範囲**: 初版の保証はローカルの MP4、H.264/AVC（Baseline・Main・High、Level 5.1 以下、8-bit 4:2:0）、SDR、AAC-LC または音声なし。復号は Windows の Media Foundation が行うため、OS で NV12／PCM に復号できない素材は受け付けない。最初の映像と既定の音声1本（既定がなければ最初）を使う。可変フレームレートは表示時刻で30 fpsに変換。HDR、DRM、非対応コーデック、ネットワーク URL、空でない編集を2つ以上持つ MP4 は受付時に理由を示す。HEVC などの有料の OS 拡張の導入は案内しない。

### 送出品質

- **REQ-009**: 「配信設定」タブの「送出品質」で、映像と音声のビットレートをドロップダウンから選ぶ。自由入力は設けない。選択肢と既定値は次のとおり。

| 項目 | 選択肢（kbps） | 既定 |
|---|---|---|
| 映像（H.264、CBR） | 500、750、1,000、1,500、2,000、2,500、3,000 | 2,000 |
| 音声（AAC-LC、48 kHz・ステレオ） | 96、128、160、192 | 128 |

**選択肢の根拠。** 映像の上限 3,000 kbps は、過去の試験で 3 Mbps を超えると映像のコマ落ちや音声の乱れが出たことに基づく運用上の上限である。原因が上り回線、端末の負荷、Teams 側のいずれにあるかは切り分けていない。Teams のエンコーダー構成の資料（旧ライブイベント向け）は 720p で 5,000 kbps までを認める一方、上り帯域は送出ビットレートの2倍を確保するよう勧めており、3,000＋192 kbps では約 6.4 Mbps が必要になる。刻みは 2,000 kbps 以上を 500 kbps、それ未満を約1.3～1.5倍とした。1,000 kbps 以下はスライドや動きの少ない素材を想定している。細かい模様や動きの多い素材ではエンコーダーが設定値まで下げきれず、実際の値が設定を上回る（6章「ビットレートの測定」）。音声の4値は、Media Foundation の AAC Encoder が AAC-LC で受け付けるビットレートそのものである。`aac_mf` はそれ以外の値を近い対応値に丸め、64 kbps では HE-AAC に切り替えるため、選択肢に含めない。同じ資料は音声に 192 kbps を推奨しているが、既定は 128 kbps とし、音楽が主体の素材では 192 kbps を選ぶ。

**変更できる時期と保存。** 数値は `CurrentCulture` の桁区切りで表示し、単位の `kbps` は翻訳しない。既定の項目には「（既定）」／「 (default)」を付ける。選択欄を操作できるのは `Idle` と `Faulted` のときだけで、`Connecting`、`Live`、`Holding`、`Stopping` の間は無効にして理由を表示する。Teams の資料も、送出開始後にエンコーダーの設定を変えないよう求めている。障害で切れた後は、ビットレートを下げてから送出し直せる。選んだ値は次に「送出」で始めるセッションから使い、セッションの途中では変えない。選択欄の下には、映像と音声の合計の2倍を上り帯域の目安として表示する。選択は `%LOCALAPPDATA%\TallyCaster\settings.json` に映像と音声のビットレートだけを保存して次回起動時に復元し、保存値が選択肢にない場合は既定に戻す。URL とキーは保存しない（SEC-001）。MSIX 版がこのファイルを新しく作った場合、Windows はパッケージごとの領域に書き込み、アンインストール時に削除する。

**出力の確認と表示。** FFmpeg の `aac_mf` は、Media Foundation が実際に選んだビットレートを呼び出し側に返さない。そこで選択肢を AAC Encoder の対応値に限り、要求と出力を一致させる（TEST-004 で実測）。符号化器を開いた後、FLV ヘッダーを書く前に extradata（AudioSpecificConfig）を読み、AAC-LC・48 kHz・2ch でなければ送出せず `Faulted` にする。`h264_mf` には `hw_encoding` を指定せず、Windows 付属のソフトウェア MFT を使う（ALT-004）。送出中は番組モニターの詳細欄（REQ-006）に設定値と映像の実測値を表示する。表示例は「720p · 30 fps · 2,000 / 128 kbps · 映像実測 2,020 kbps」。実測値は直近10秒に多重化した映像パケットのバイト数から求め、送出開始から10秒間は「計測中」と表示する。実測値が設定値の115%を超えたときは注意を表示するが、状態も設定も自動では変えない。静止画のように設定値を大きく下回るのは正常であり、注意の対象にしない。

### C# とメディアエンジンの境界

Windows 11 x64、.NET 10 LTS、WPF / MVVM を採用する。画面、状態遷移、送出の時計は C# が担当する。素材の読み取りと復号は Windows の Media Foundation（Source Reader）で行い、H.264／AAC の符号化も Media Foundation のエンコーダーで行う。ネイティブブリッジは、Media Foundation の COM 呼び出し（C++）と、同梱の LGPL 共有 DLL（スケーリング、リサンプリング、OS エンコーダーの呼び出し、FLV、RTMP(S)）への動的リンクを担う。FFmpeg の構造体を C# 側に複製せず、小さな C ABI を `LibraryImport` と `SafeHandle` で呼ぶ。OS の PATH にある `ffmpeg.exe` は起動しない。

```text
プール → 待機デコーダー → 頭出し・先読み ─┐
                    待機プレビューは別読取  │
                                         ↓「送出」で選択
現在のデコーダー ──────────────────→ 番組クロック（映像＋音声）
                                         ├→ 番組モニター（ローカル）
                                         └→ H.264 MF ＋ AAC MF → FLV → RTMP(S) → Teams
```

| 境界 | データと責任 |
|---|---|
| 素材 | `MediaAsset(Id, Path, Duration, VideoTrack, AudioTrack, FileStamp)`。実体はコピーしない。登録時と準備時に長さ・更新時刻とストリーム情報を検査。削除・差替えは現在の出力を変更しない。 |
| 待機 | `PreparedCue(Revision, AssetId, RequestedIn, EffectiveIn, Reader)`。確定位置から映像3フレームと対応音声まで先読み（末尾は残量分）。試聴は独立した読み取り位置を持ち、待機バッファを消費しない。準備失敗は待機側に表示。古い準備完了通知は `Revision` で破棄。 |
| 時計・切替 | 1セッションにつき映像・音声エンコーダー、FLV muxer、publish 接続を各1個保持する。メディアスレッド1本で `Take(expectedRevision)` を直列処理し、次の映像境界で映像と音声の供給元をまとめて交換。新しい素材の先頭でキーフレームを要求するが、新しい FLV ヘッダーは書かない。 |
| 時刻・同期 | 単調時計で実時間にペーシング。番組の第 `n` フレームの PTS は `n/30` 秒、音声は1区間1,600サンプル/チャンネル。AAC は連続 FIFO から通常1,024サンプル単位で符号化し、切替で残量を捨てない。音声 PTS は累積サンプル数/48,000。各パケットを出力ストリームの time base に変換して多重化する。素材の PTS を番組時計へそのまま流さない。 |
| モニター | 番組クロックが選択したエンコード直前のフレームから、最新の1枚だけを UI に渡す。遅い描画は間引き、メディアスレッドは UI を待たない。素材内時刻は選択フレーム由来。「ローカル送出映像」と明記し、書き込み停止時は古い画像の上に「切断」を表示する。 |
| 宛先 | `IngestTarget(ServerUrl, StreamKey)`。ホストのある絶対 `rtmps` / `rtmp` URI のみ。ユーザー情報・フラグメント・改行・空キーは拒否。サーバー URL のパス・ポート・クエリを維持し、キーは不透明な publish 名として扱う。`rtmp_app`、`rtmp_tcurl`、`rtmp_playpath` を明示し、文字列全体を再エスケープしたりキーをクエリ末尾に足したりしない。Teams が発行した URL とキーをこの方法で組み立て、実際の会議への取り込みを確認した。 |

**Media Foundation による読み取り。** 素材ごとに `MFCreateSourceReaderFromURL` で Source Reader を作り、登録時の検査、待機の準備、試聴、番組で別のインスタンスを使う。映像は NV12、音声は PCM を要求し、`SetCurrentMediaType` の成功だけで判断せず、`GetCurrentMediaType` で実際の形式を確認する。最初のサンプルの前に `MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED` が届くため、そのたびに形式を取り直す。1080p の H.264 は 1920×1088 で出力され、表示領域は `MF_MT_MINIMUM_DISPLAY_APERTURE` が示す 1920×1080 である。UV 面の位置は `IMF2DBuffer` の pitch と符号化上の高さから求め、表示領域で切り出す。Source Reader は音声のリサンプリングとチャンネル変換を行わないため、48 kHz・ステレオへの変換は `swresample` で行う。

**時刻の補正。** Source Reader は MP4 の edit list（`elst`）を適用しないことがある。そのまま使うと、B フレームの遅延分だけ映像が遅れ、AAC のプライミング分だけ音声も遅れるため、両者の差が音ずれになる。登録時に C# で `moov/trak` の `mdhd` と `edts/elst` を読み、ストリームごとの開始オフセットを求める。これはコンテナ情報の読み取りであり、復号ではない。位置0から読んだ最初のサンプル時刻と照合し、Source Reader がすでに補正している場合は二重に引かない。素材時刻は「Source Reader の時刻 − そのストリームのオフセット − 補正後の最初の映像表示時刻」とし、負の時刻になる音声は捨てる。

**状態遷移。** 配信状態と待機枠は別々に管理する。たとえば `Live + Preparing` は正常で、次の素材を準備中でも現在の配信を止めない。

| イベント | 前提 | 結果 |
|---|---|---|
| 準備・開始点変更 | キュー操作可能 | `Empty/Ready/Invalid → Preparing → Ready`。失敗は `Invalid`。既存の番組は維持。 |
| 初回送出 | `Idle + Ready`、設定有効 | `Connecting`。publish とヘッダー書込が成功するまで待機素材を消費しない。最初の素材パケット書込成功で `Live + Empty`。失敗は `Faulted`、キー・URLを含めず原因を表示。 |
| 配信中の送出 | `Live/Holding + Ready` | 旧素材の最後の区間に続けて新素材を出す。成功は `Live + Empty`。切替前の準備エラーなら現在素材を維持。 |
| 素材末尾／読取不能 | `Live` | `Holding`。読取不能は素材名と理由を通知。待機枠は消費しない。 |
| 送信不能 | `Connecting/Live/Holding` | `Faulted`。書込の中断・資源解放、送出停止を共通バーに反映。待機素材は残し、復旧候補をキューに戻す際も置換確認を行う。 |
| 停止／再開 | 操作者の確認 | 通常停止は `Stopping → Idle`、待機枠は保持。障害復旧は設定とキューを確認後、新規セッションを「送出」で開始する。 |

### 資格情報と再配布

- **SEC-001**: 初版は URL とキーをセッションのメモリにのみ保持する。設定ファイル・履歴・テレメトリ・例外・プロセス引数には出さない。ネイティブログも生文字列を転送せず、段階・エラーコード・ホスト名のみを許可する。TLS の証明書チェーンと接続先ホスト名を検証する。
- **CON-004**: Teams に必要なのは **H.264 のビットストリーム**であり、**x264 はそのエンコーダー実装の一つ**。**配布物にはコーデックの実装を含めない。** 素材の復号は Media Foundation の Source Reader（MPEG-4 File Source、H.264 Video Decoder、AAC Decoder）で行い、符号化は Media Foundation の H.264 Video Encoder と AAC Encoder を FFmpeg の `h264_mf`／`aac_mf` から呼ぶ。いずれも Windows に含まれるコンポーネントであり、アプリはコーデックの DLL を同梱しない。起動時に短い素材の復号と符号化を実際に行い、Media Foundation が使えない端末（N エディションでメディア機能が未導入の場合など）や失敗時は理由を表示し、送出を禁止する。
- **CON-005**: FFmpeg は **LGPL-2.1-or-later で、コーデックを含まない構成**を採用する。`--disable-everything` から始め、有効にするのは `h264_mf`／`aac_mf` エンコーダー（OS のエンコーダーを呼ぶラッパー）、`h264_metadata` などヘッダーを書き換えるビットストリームフィルター、`flv` muxer、`rtmp`／`rtmps`／`tls` プロトコル（Schannel）、`swscale`、`swresample` に限る。デコーダー、demuxer、parser、FFmpeg 内蔵のエンコーダーは含めない。共有ビルド、GPL・nonfree・version3 無効、`libx264` と `libfdk_aac` 不使用。自社 C# コードのライセンスを FFmpeg と混同しない。自作部分は MIT License で公開する（リポジトリ直下の `LICENSE`）。第三者 DLL の条件はそのまま残る。
- **CON-006**: 配布物ごとに DLL の出所・ハッシュ・ビルド設定・依存ライブラリ・ライセンスを記録し、ライセンス本文、著作権表示、対応する正確なソース・パッチ・再ビルド手順を提供する。DLL を互換版に差し替えられるようにする。ライセンス表示・入手先をアプリと配布ページに設け、EULA が LGPL の認める変更・デバッグを禁じないよう確認する。H.264/AAC の特許は OSS ライセンスとは別に、地域・配布形態を前提に法務確認する。

### 名称と識別子

- **CON-007**: 製品名は英語・日本語とも英字1語の `TallyCaster` とする。日本語の説明文では初出に「TallyCaster（タリーキャスター）」と読みを添えるが、画面・ウィンドウ・Store の表示名はカタカナにしない。製品名は翻訳しない固有名として扱い、全言語のリソースで同じ値にする。製品名、アイコン、スクリーンショットに Microsoft・Teams の名称やロゴを含めない。Teams との関係は説明文で「Microsoft Teams の RTMP-In に送出できる」と事実として書くにとどめ、Microsoft の提携・推奨を示唆しない。

| 対象 | 値 |
|---|---|
| 表示名 | `TallyCaster`（英日共通）。ウィンドウタイトル、MSIX の `DisplayName`、Store の製品名で揃える。 |
| ソリューション・プロジェクト | `TallyCaster.sln`、`src\TallyCaster.App`、`src\TallyCaster.Core`、`src\TallyCaster.Media`、`tests\TallyCaster.Tests`。ルート名前空間はプロジェクト名と同じにする。 |
| 実行ファイル・サテライト | `TallyCaster.App` に `<AssemblyName>TallyCaster</AssemblyName>` を指定し、`TallyCaster.exe` と `ja\TallyCaster.resources.dll` を出力する。 |
| リリース資産 | `TallyCaster-<version>-win-x64.zip`、`TallyCaster-<version>-win-x64.msix`、`TallyCaster-<version>-relink-kit.zip` |
| MSIX identity | GitHub 用は発行者の接頭辞を付けた `Name`（例：`Contoso.TallyCaster`）。Store 用は Partner Center が割り当てる `Name`／`Publisher` をそのまま使う。どちらも表示名は `TallyCaster`。 |
| Store 説明の書き出し（案） | 英語：「Cue local video files and cut between them live on Microsoft Teams RTMP-In.」　日本語：「ローカルの動画素材を頭出しし、Microsoft Teams の RTMP-In へ切り替えながら送出します。」 |

### GitHub Releases と Microsoft Store での配布

**ZIP とサイドロード用 MSIX は条件付きで配布可能。Store も候補にできるが、署名済みパッケージ内の DLL を直接書き換えることは前提にしない。** Microsoft Store 開発者契約 §4(c) は FOSS を一律禁止せず、ライセンス順守・ソース提供・Microsoft が配布できる権利の確保を発行者の責任としている。タグを公開しただけで条件を満たすわけではなく、Store の認定も別途必要になる。

| チャネル | 配布物と利用方法 | 公開前の判定 |
|---|---|---|
| GitHub Releases：ZIP | `TallyCaster-<version>-win-x64.zip`。展開して起動する自己完結型 .NET 配布。FFmpeg はコーデックを含まない構成（CON-005）とし、単一 EXE に埋め込まず相対位置の共有 DLL とする。Media Foundation は Windows のものを使用し、Microsoft のコーデック DLL は再配布しない。 | 空のフォルダーに展開して非管理者で起動し、互換 FFmpeg DLL に差し替えても動作すること。出荷時のハッシュ検査は CI 用で、ユーザー版 DLL の起動禁止には使わない。 |
| GitHub Releases：サイドロード | `TallyCaster-<version>-win-x64.msix`。同じアプリ本体に専用の package identity を付け、マニフェストの Publisher と一致する信頼済みコード署名証明書で署名し、タイムスタンプを付ける。 | 配布先のサイドロードポリシーと証明書チェーンを確認。公開配布は信頼された発行者で署名し、自己署名は管理された検証機に限定する。インストール・更新・削除を試す。秘密鍵や PFX は公開しない。 |
| Microsoft Store：将来 | Partner Center で開発者確認・製品名予約後、Store 専用の Name、Publisher、PublisherDisplayName で Release x64 パッケージを作成。提出用 `.msixupload` と GitHub 用署名済み `.msix` は別成果物。ユーザーに届く Store パッケージは Store が署名する。 | WACK、制限付き機能 `runFullTrust` の用途（WPF／ローカルメディア処理）の説明、年齢区分、プライバシーポリシー URL、英日リスト・スクリーンショット、審査用操作手順を用意し、限定フライト後に公開する。 |

**ソース提供と再リンク。** 各リリースに `THIRD-PARTY-NOTICES`、ライセンス本文、SBOM、`SHA256SUMS`、`TallyCaster-<version>-relink-kit.zip` を付ける。再リンクキットには、その版に対応する FFmpeg の全ソース・変更・構成、ブリッジとアプリのソース（非公開とする部分があれば再リンク可能なオブジェクト）、ビルド・パッケージ再作成手順を含める。GitHub が自動生成する「Source code (zip)」や FFmpeg のトップページだけでは代用しない。FFmpeg 以外の .NET ランタイム・ネイティブ依存・画像・フォント・サンプル素材の再配布条件も記録する。

ZIP は LGPL 2.1 §6(b) の互換共有ライブラリ方式を検証する。署名済み MSIX ではインストール先を改変せず、§6(a) の再リンク方式を候補とし、**両 MSIX に再リンクキットを同梱して「ライセンス」画面から取り出せる**ようにする。利用者自身の互換 DLL で再ビルドし、別のローカル identity と利用者のテスト証明書で再パッケージ・インストールできることを試す。発行者・Store の秘密鍵を配布せず、Store DRM や外部からの DLL ダウンロードを解決策にしない。ZIP の併売だけで MSIX も適合するとはみなさない。これで対象の配布契約、EULA、LGPL、コーデック特許の要件を満たせるか法務が確認できなければ、そのチャネルでの公開を保留する。

**更新と移行。** GitHub 用と Store 用は初めから別 identity とし、Store がサイドロード版を上書き更新できるとは案内しない。同一チャネルでは4要素のパッケージバージョンを単調に上げる（Store 提出の末尾は `0`）。チャネル変更は配信停止後に Store 版を新規インストールし、URL とキーを再入力して受信を確認後、旧版を削除する。Store 版は Store で更新し、GitHub から実行コードを自己更新しない。

## 2. Implementation Steps

### Implementation Phase 1

- GOAL-001: UI を実装する前に、出荷候補の LGPL バイナリで「指定位置でのカット、単一の接続、Teams 側での再生」を検証する。実会議の承認・資格情報がなければ Teams 試験は未検証とし、互換性確認済みとはしない。

| Task | Description | Completed | Date |
|---|---|---|---|
| TASK-001 | `eng\media\build.ps1` の `Build-MediaRuntime` で安定版 FFmpeg のソース・コミットとツールチェーンを固定し、CON-005 のコーデックを含まない構成でビルドする。共有 DLL と検証用 CLI を同一ソースから作成し、`eng\media\runtime-lock.json` に構成・依存・SHA-256 を記録する。TEST-001 が合格条件。 | | |
| TASK-002 | TASK-001 後、`spikes\PlayoutProbe\Program.cs` の `RunCutProbe`、`native\media_bridge\mf_reader.cpp`、`native\media_bridge\bridge.c` で、番号・音マーカーの異なる A/B（B フレームと edit list を含む MP4）を用意し、A の途中から B の指定点へ切替。ローカル FLV とループバック RTMP 受信記録で TEST-002～004 を満たす。 | | |
| TASK-003 | TASK-002 後、`tests\manual\teams-ingest.md` に TEST-008 の結果を記録。検証会議で RTMPS に1回接続し、初回送出・途中切替・待機映像・復旧を開催者と別の参加者で確認する。URL・キー・会議 ID は記録しない。 | | |

### Implementation Phase 2

- GOAL-002: Phase 1 の送出経路を製品用サービスに移し、待機側の失敗と番組側の失敗を独立して扱える状態にする。前提は TASK-002 合格。Teams 互換性の判定は TASK-003 が完了するまで保留する。

| Task | Description | Completed | Date |
|---|---|---|---|
| TASK-004 | `src\TallyCaster.Core\PlayoutController.cs` に `PrepareAsync`, `SetInPointAsync`, `TakeAsync`, `StopAsync` を実装。世代番号と排他制御を適用し、`tests\TallyCaster.Tests\PlayoutControllerTests.cs` で TEST-005 を満たす。 | | |
| TASK-005 | `src\TallyCaster.Media\MediaEngine.cs` と `src\TallyCaster.Media\Mp4EditList.cs`（`elst` による時刻の補正）を実装する。`native\media_bridge\mf_reader.cpp` に Source Reader による `OpenAsset`, `SeekAndPreroll`、`native\media_bridge\bridge.c` に `OpenPublisher`, `WriteInterval`, `ClosePublisher` を実装。ブロッキング I/O は UI 外で行い、割込みコールバックでキャンセルまたは5秒の通信無進捗を検知。TEST-002～004、006 を通す。 | | |
| TASK-006 | `src\TallyCaster.Core\IngestTarget.cs` に `TryCreate`、`src\TallyCaster.Core\OutputQuality.cs` に REQ-009 の選択肢・既定値と保存値を検査する `TryRestore`、`src\TallyCaster.Media\PublisherOptions.cs` に `BuildOptions` を実装し、接続直前のみ宛先とビットレートを組み立てる。`native\media_bridge\bridge.c` の `OpenPublisher` で AudioSpecificConfig を検査し、`src\TallyCaster.Media\BitrateMeter.cs` で直近10秒の映像の実測値を求める。TEST-007 と TEST-014 で通常・異常系を確認する。 | | |

### Implementation Phase 3

- GOAL-003: 二つのモニターと素材一覧を一画面にまとめ、英語・日本語で頭出しから切替・停止まで操作できるようにする。前提は TASK-004～006。

| Task | Description | Completed | Date |
|---|---|---|---|
| TASK-007 | `src\TallyCaster.App\MainWindow.xaml` に共通状態バーと2タブを作る。`Views\StreamingSettingsView.xaml` と `Views\DashboardView.xaml`（同プロジェクト内）で REQ-001～005 と REQ-009 を接続。上段を等幅2列、下段を2列にまたがるスクロール可能な素材一覧にする。 | | |
| TASK-008 | `src\TallyCaster.App\Views\ProgramMonitor.xaml` をダッシュボード右上に組み込み、番組フレームと音声レベルを購読。`IsOnAir` を REQ-007 の条件から導出して枠と状態名にバインドする。詳細欄には REQ-009 の設定値と映像の実測値を表示する。購読解除ではクロックや送出接続を破棄しない。 | | |
| TASK-009 | `src\TallyCaster.App\Resources\Strings.resx`、`Strings.ja.resx`、`Localization\UiText.cs` に基準辞書・日本語訳・リソースアクセサーを設ける。`App.OnStartup` で OS の UI カルチャーを確定し、TASK-007～008 の全表示とダイアログを接続する。TEST-010 を満たす。 | | |

### Implementation Phase 4

- GOAL-004: 同一タグから ZIP とサイドロード MSIX を GitHub Releases に公開でき、将来の Store 提出を独立に判定できること。前提は TASK-003、007～009 の完了。

| Task | Description | Completed | Date |
|---|---|---|---|
| TASK-010 | `eng\package.ps1` の `Publish-TallyCaster` と `packaging\Sideload\AppxManifest.xml` で ZIP と署名済み MSIX を作る。`.github\workflows\release.yml` はタグから draft Release を作り、再リンクキット・ライセンス・SBOM・ハッシュを添付。TEST-001～012 と配布審査の承認後に公開。 | | |
| TASK-011 | 製品名の商標の確認を終えてから、Store 提出予定日の3か月以内に Partner Center で `TallyCaster` を予約する（予約は3か月使わないと解除される）。`packaging\Store\AppxManifest.xml` を Partner Center の identity に関連付け、`eng\package.ps1` の `Build-StoreUpload` で `.msixupload` を生成する。TEST-013 後に手動で審査・フライト・公開へ進む。GitHub Release 公開では Store へ送信しない。 | | |

## 3. Alternatives

- **ALT-001**: 素材ごとに `ffmpeg.exe` を停止・起動する方式は短い実装で済むが、切替のたびに publish をやり直し、Teams で取り込みが途切れる余地がある。配信中に素材を差し替える要件には採用しない。
- **ALT-002**: H.264/AAC のストリームコピーだけでは、任意の非キーフレームからの頭出し、解像度統一、無音補完を一貫して扱えない。初版は常に同じ番組形式へ変換する。
- **ALT-003**: x264 が製品要件になる場合は、GPL 版として配布条件を満たす構成か、VideoLAN が案内する **x264 商用ライセンス**を個別に検討する。商用契約を結んでも既存の GPL 版 FFmpeg が LGPL になるわけではない。別プロセス化だけで義務が消えるとも判断しない。GPL を含めない初版ではいずれも不要。
- **ALT-004**: 特定 GPU のエンコーダーを必須にすると利用可能な端末が狭まる。まず Media Foundation のソフトウェア経路で検証し、実時間性能が不足する端末では対応 GPU 経路を別途評価する。未検証のエンコーダーへ自動で切り替えない。2026-11-27 の測定（6章「ビットレートの測定」）では、NVIDIA のハードウェア MFT のほうが低いビットレートまで設定値を保ち、送出開始直後の突出も小さかった。ただし提供元は GPU ベンダーであり、CON-004 で前提とした Windows 付属のエンコーダーとは許諾の経路も挙動も異なるため、初版では `hw_encoding` を指定しない。
- **ALT-005**: 名称「Tally Desk」は用途を表しやすいが、`TallyDesk` が Windows 向け会計ソフトの名称として複数の事業者に使われている（tallydesk.net、tallydesk.com.au ほか）。Store 名の一意性と利用者の取り違えの点で採用しない。
- **ALT-006**: FFmpeg 内蔵の H.264/AAC デコーダーと `aac` エンコーダーを使う構成は、受け付けられる入力形式が広く、シークも FFmpeg の手順で書ける。しかし配布物がコーデックの実装を含み、H.264/AAC の特許の許諾が必要になりうるため採用しない。
- **ALT-007**: FFmpeg を使わず、FLV と RTMP(S)（`SslStream`、AMF0）を C# で実装し、スケーリングとリサンプリングを Media Foundation の Video Processor MFT と Audio Resampler DSP で行う構成も取りうる。LGPL の義務と再リンクキットが不要になり、Store での配布は単純になる。一方で、RTMP の実装と Teams との互換性の確認をすべて自前で負う。初版は採用せず、Phase 1 の結果と Store 審査の負担を見て再検討する。

## 4. Dependencies

- **DEP-001**: Windows 11 x64（クライアント版）、.NET 10 SDK（WPF）、Windows SDK と C/C++ コンパイラ。Media Foundation の MPEG-4 File Source、H.264／AAC のデコーダーとエンコーダーが利用可能であること。N エディションでは Media Feature Pack が必要。H.264 の MFT は Windows Server に対応しないため、Server は対象外とする。
- **DEP-002**: LGPL でコーデックを含まない構成の `avformat`（FLV mux、RTMP(S)）、`avcodec`（`h264_mf`／`aac_mf` とビットストリームフィルターのみ）、`avutil`、`swscale`、`swresample`。`h264_metadata`、Schannel による TLS を実機確認する。検証用 CLI はアプリに同梱しない。
- **DEP-003**: 接続数と受信時刻を記録できるループバック RTMP(S) 受信機、正当／不正証明書を切替可能な TLS テスト環境、権限のある Teams 検証会議。Teams への送出は人が開始する受け入れ試験のみ。CI に実キーを置かない。

## 5. Files

| ID | 場所 | 用途 |
|---|---|---|
| FILE-001 | `plan\design-teams-rtmp-in-1.md`、`plan\screens.html` | 設計・受け入れ条件・画面見本。 |
| FILE-002 | `src\TallyCaster.App`、`src\TallyCaster.Core` | 実装時に作成。WPF 画面と送出状態機械。 |
| FILE-003 | `src\TallyCaster.Media`、`native\media_bridge` | 実装時に作成。メディア入出力、Media Foundation（C++）と FFmpeg との ABI 境界。 |
| FILE-004 | `spikes\PlayoutProbe`、`tests\TallyCaster.Tests`、`tests\manual` | 実装時に作成。最小送出試験、自動試験、実会議の運用試験。 |
| FILE-005 | `eng\media`、`eng\package.ps1`、`licenses` | 実装時に作成。ビルド・配布・ライセンス情報。 |
| FILE-006 | `src\TallyCaster.App\Resources`、`packaging\Sideload`、`packaging\Store`、`.github\workflows\release.yml` | 実装時に作成。翻訳リソース、各チャネルのマニフェストとリリース処理。 |

## 6. Testing

以下は出荷判定の試験であり、設計時点の実績ではない。

| ID | 入力・操作 | 合格条件 |
|---|---|---|
| TEST-001 | 出荷候補 DLL のライセンス・構成・依存・ハッシュを照合し、`av_codec_iterate` と `av_parser_iterate` で同梱 FFmpeg の一覧を取る。クリーン端末で短い素材を復号・符号化。 | 許可した LGPL 構成と一致し、GPL・nonfree 依存なし。FFmpeg のコーデックは `h264_mf` と `aac_mf` の2エンコーダーだけで、デコーダーと parser は0件。配布物に Microsoft のコーデック DLL を含まない。実出力が規定の AVC/AAC。MF 不在なら理由を表示し送出不可。 |
| TEST-002 | 30 fps でフレーム番号と同期音を焼き込んだ A/B（B フレーム、edit list、AAC のプライミングを含む MP4）を用意。B のキーフレームでない `2:35` からカット。 | 指定フレーム番号から始まる。クリックからローカル番組切替まで250 ms以内、映像と音マーカーの差は50 ms以内。新素材の先頭はキーフレーム。 |
| TEST-003 | A/B を20回切り替え、受信側の接続ログと FLV パケットを調べる。 | 通常停止まで publish 1回、映像・音声各1ストリーム。各ストリームの DTS は逆行せず、映像パケット間隔の最大67 ms以下。入力ファイルの先頭に戻っても番組時計は戻らない。 |
| TEST-004 | 画面変化の多い30秒素材、動きの少ない30秒素材、1080p（符号化上の高さ1088）、縦動画、VFR、モノ、無音声を、REQ-009 の各ビットレートで送る。 | 720p30、SAR 1:1、H.264 Main、最大 GOP 60、AAC-LC 48 kHz 2ch。CBR 設定と実出力を両方検査する。映像は 1,500～3,000 kbps で高動き区間30秒の平均が設定値の±15%、1,000 kbps 以下は動きの少ない素材で±15%（高動き素材では上回った量を記録し、合否に含めない）。音声は4値とも実測が選択値の±2%。無音素材でも音声パケットが続き、縦動画は変形しない。1080p 素材で色ずれや下端の帯が出ない。 |
| TEST-005 | `0:00`、`2:35`、`1:60`、負値、末尾、待機枠置換取消、連打、遅れて返る準備完了、同じ素材の再キュー。 | 有効位置でのみ送出可。取消は元の待機枠を維持。二重カット・古い世代の採用・準備操作による番組変更は0回。 |
| TEST-006 | 配信中に待機側を再生・シークし、タブ移動、末尾到達、素材読取失敗、回線断、手動再送。 | 試聴中も番組の映像・音声が維持される。末尾／読取失敗は黒・無音で接続維持。回線断では遅くとも無進捗5秒＋状態通知1秒以内に送出中表示を解除。再送は指定点から新規接続。 |
| TEST-007 | ダミーの URL とキーで末尾スラッシュ・明示ポート・複数パス・クエリ、無効スキーム、TLS の不正証明書／ホスト名不一致を試す。 | 受信側で app と publish 名が意図どおり。無効入力・不正証明書は送信失敗、平文への自動降格なし。ログ・設定・プロセス引数にダミーキー、URL パス、クエリを含まない。 |
| TEST-008 | 検証会議で開催者が RTMP-In を有効にし、既定（2,000／128 kbps）と上限（3,000／192 kbps）のそれぞれで、A 送出、B の途中への切替、静止画の区間を含む待機映像、切断後の手動復帰を行う。 | Teams で映像と音声を受信し、別参加者が指定位置からの B を確認。通常のカットでフィードが消えず、意図しない素材・試聴音が流れない。どちらの設定でも映像のコマ落ちと音声の乱れがなく、出力が設定値を大きく下回る静止画の区間でもフィードが途切れない。端末構成、上り回線の実効速度、遅延、結果を記録する。 |
| TEST-009 | 下段で B を選び、左上で B を頭出ししながら右上の A を監視。未接続→接続中→送出中→待機映像→停止、通信断も再現。 | 上段2面と下段一覧が同時に見える。左枠は常に非赤。右枠と文字の ON AIR は実送出時のみ。キュー操作だけでは番組・タリーが変化しない。 |
| TEST-010 | ZIP・MSIX を英語 UI／日本語 UI／未対応のフランス語 UI の Windows で起動。日本語 UI＋英語地域書式も試す。仮 `fr` リソースだけを追加したビルド、欠落キー、125/150% 拡大を検査。 | 順に英語／日本語／英語。地域変更だけでは表示言語不変。追加後 `fr-CA` で仏訳、欠落キーは英語。引数番号と英日キー集合は CI で検査。タリー・ダイアログ・読み上げが翻訳され、ラベルが切れない。 |
| TEST-011 | GitHub の draft Release から両形式とキットを取得し、クリーン VM で ZIP 展開、MSIX インストール・同一 identity の更新・削除を行う。 | ハッシュ・署名・通知・SBOM・サテライト DLL が一致。両形式が非管理者で動作し、MSIX の更新前後で送出可能。証明書が信頼されない環境は拒否する。 |
| TEST-012 | 同梱キットを使い、互換 FFmpeg を再ビルドする。ZIP で DLL を交換し、MSIX はキットから再リンク・利用者用に再署名して別 identity でインストールする。 | 発行者の秘密鍵、非公開ビルド資材、元 MSIX の直接改変が不要。利用者が作った版で TEST-002 を再現し、手順・契約・特許審査に承認がある。 |
| TEST-013 | Store 用 identity・権限・版・英日対応・最新の契約とポリシーを再照合。WACK、認定、限定フライトで TEST-008、010、012 と移行手順を実施。 | WACK の指摘に対応し、認定を通過。Store 配信実体から再リンクキットを取り出せ、ZIP・サイドロード版に依存せず利用・更新可能。 |
| TEST-014 | 初回起動で「送出品質」を開き、各状態で操作する。2,000 kbps で送出・停止した後、1,500 kbps に変えて再送出する。設定ファイルに `4000` や `64` を書いて起動し、英語・日本語 UI で表示する。`BitrateMeter` には合成したパケット列を与える。 | 選択肢が REQ-009 の表と一致し、自由入力できない。初回は 2,000／128 kbps。`Connecting`・`Live`・`Holding`・`Stopping` では無効で理由を表示し、`Idle`・`Faulted` では変更できる。変更は次のセッションの実出力にだけ反映される。再起動後に復元され、選択肢にない値は既定に戻る。設定ファイルに URL・キーがない。上り帯域の目安が合計の2倍で表示される。実測値は10秒未満では「計測中」、設定値の115%を超えると注意を出し、下回る場合は注意を出さない。 |

**設計時に確認できた範囲（2026-11-27）。** 開発端末の .NET SDK は 10.0.404。既存の FFmpeg で合成映像と音声を4.1秒間ローカル FLV に出力した。`h264_mf` に `-profile:v 77 -rate_control cbr -b:v 4000k -g 60 -bf 0` を指定し、AAC-LC 48 kHz・ステレオで多重化できた。映像は Main / 1280×720 / 30 fps、キーフレームは 0.021、2.021、4.021 秒。素の出力では ffprobe の SAR が `N/A` だったが、`h264_metadata=sample_aspect_ratio=1/1` を適用すると `1:1` を確認できた。この補正は正方画素にスケールした**後**に行う。端末の FFmpeg は `--enable-gpl --enable-libx264` 付きであり、配布対象ではない。この確認は LGPL 配布物、ネットワーク経路、継続切替、Teams での受信を検証したものではない。

**Media Foundation での読み取りの確認（2026-11-27）。** 開発端末（Windows 11 x64）で、使い捨ての C++ プログラムから Source Reader を使い、1080p25 H.264 High・AAC-LC 44.1 kHz モノ・キーフレーム2秒間隔の MP4 を読んだ。結果は次のとおりである。時刻はいずれも Source Reader が返した値である。

- 3.5 秒への `SetCurrentPosition` 後、映像は直前のキーフレームから出力された。36 フレームを捨て、118 ms で 3.52 秒のフレームを得た。
- 最初の出力の前に形式変更が通知され、1920×1088、表示領域 1920×1080 になった。UV 面は 1088 行目から始まる。これを考慮して切り出したフレームは、FFmpeg の復号結果と Y・UV ともバイト単位で一致した。1080 行目を起点にすると色がずれる。
- Source Reader は edit list を適用しなかった。位置0の映像は 0.08 秒から、音声は AAC のプライミング 1,024 サンプル（23.2 ms）を含めて 0 秒から出力された。補正しなければ、映像が音声より約 57 ms 遅れる。
- 48 kHz・ステレオを要求すると `SetCurrentMediaType` は成功を返したが、実際の出力は 44.1 kHz・モノのままだった。
- 復号した映像と音声を 720p・48 kHz ステレオに変換し、`h264_mf`／`aac_mf` で FLV に多重化できた。プロファイルを指定しないと `h264_mf` は Constrained Baseline を出力するため、Main を明示する。

検証用のプログラムと素材は削除し、リポジトリには含めていない。FFmpeg からコーデックを除いた構成のビルドは、TASK-001 で確認する。

**ビットレートの測定（2026-11-27）。** 同じ端末（NVIDIA の GPU を搭載）で、配布しない検証用の FFmpeg から `h264_mf`（`-profile:v 77 -rate_control cbr -g 60 -bf 0`、`hw_encoding` なし）と `aac_mf` を呼び、ローカル FLV のパケットサイズから実際のビットレートを求めた。映像のエンコーダーには Microsoft の H264 Encoder MFT が選ばれた。素材は 720p30 の合成映像 `testsrc2` の30秒で、細部の多い素材として時間方向のノイズを加えたもの、動きの少ない素材としてぼかしたものと静止したカラーバーも使った。

- 音声：96、128、160、192 kbps の要求に対し、出力はそれぞれ 96.1、128.1、160.1、192.1 kbps の AAC-LC だった。112 kbps は 128 kbps、144 kbps は 160 kbps に丸められ、64 kbps は HE-AAC になった。256 kbps も出力できたが、Teams のエンコーダー構成の資料に記載がなく、推奨値の 192 kbps も超えるため選択肢に入れない。
- 映像（1,500～3,000 kbps）：30秒の平均は設定値の −1.6～+1.9% に収まった。
- 映像（1,000 kbps 以下）：`testsrc2` では、500、750、1,000 kbps のどれに設定しても平均は約 1.4 Mbps（500 kbps 設定で 1,388 kbps）で、ノイズを加えた素材では約 1.5 Mbps だった。ぼかした素材では3値とも設定値の ±2% 以内だった。下げられる限界は素材の複雑さで決まる。FFmpeg の `qmin`／`qmax` は `h264_mf` から Media Foundation に渡されず、`bufsize`、`maxrate`、`scenario` を指定しても結果は変わらなかった。500 kbps でも 900 フレームすべてが出力され、フレームの欠落はなかった。
- 送出開始直後：最初の1秒は設定値を大きく上回った（2,000 kbps 設定で 4,515 kbps、ノイズを加えた素材で 7,438 kbps）。その後の数秒は設定値を下回り、2,000 kbps と 3,000 kbps で調べた範囲では、3秒目以降の1秒ごとの値は設定値の1.1倍以内だった。エンコーダーはセッション中に作り直さないため、この突出はセッションの開始時にだけ起きる。
- 静止画：静止したカラーバーでは、設定値にかかわらず約 30 kbps だった。Media Foundation の CBR は埋め草（filler）を入れないため、動きのない素材では設定値を大きく下回る。Teams がこれを受け付けるかは TEST-008 で確認する。
- 参考：NVIDIA H.264 Encoder MFT（`hw_encoding=1`）では、1,000～3,000 kbps の平均が設定値の +0.1～+1.8% に収まり、`testsrc2` で下げられる限界は約 0.85～0.9 Mbps だった。1秒ごとの最大値も小さかった（2,000 kbps 設定で 3,151 kbps）。ハードウェア MFT の扱いは ALT-004 による。

測定の出力ファイルは削除した。使った FFmpeg は端末に以前から導入されていた GPL 版で、リポジトリにも配布物にも含めない。上り回線を通した送出と Teams での受信は、この測定に含まない。

## 7. Assumptions

- **ASSUMPTION-001**: 初版は単一宛先、手動カット、待機1件、黒・無音での待機。自動プレイリスト、フェード、配信録画、カメラ、SRT、Teams からのリターン映像は対象外とする。

## 8. Related Specifications / Further Reading

- [Microsoft Learn: Teams の会議とイベントの RTMP-In を管理する](https://learn.microsoft.com/ja-jp/microsoftteams/meetings-rtmp-in) — 映像条件、ポリシー、エンドポイント移行。
- [Microsoft Learn: Teams でのストリーミングにエンコーダーを使用する](https://learn.microsoft.com/ja-jp/microsoftteams/teams-encoder-setup) ／ [Microsoft Support: Use RTMP-In in Teams](https://support.microsoft.com/office/use-rtmp-in-in-microsoft-teams-789d6090-8511-4e2e-add6-52a9f551be7f) — URL とキーの取得、ステージへの表示。
- [Microsoft Learn: SRT-In](https://learn.microsoft.com/ja-jp/microsoftteams/meetings-events-srt-in) — 本設計の対象外の入力プロトコル（CON-001）。
- [Microsoft Learn: H.264 Video Encoder](https://learn.microsoft.com/en-us/windows/win32/medfound/h-264-video-encoder) — Media Foundation の入力形式、CBR、GOP、キーフレーム制御。
- [Microsoft Learn: AAC Encoder](https://learn.microsoft.com/en-us/windows/win32/medfound/aac-encoder) ／ [Media Foundation の MPEG-4 対応コーデック](https://learn.microsoft.com/en-us/windows/win32/medfound/mpeg-4-support-in-media-foundation) — OS が持つ AAC-LC エンコーダー、H.264/AAC デコーダー。
- [Microsoft Learn: Teams のエンコーダー構成（ライブイベント向け）](https://learn.microsoft.com/en-us/microsoftteams/teams-encoder-configuration) — 720p は 5,000 kbps まで、音声は AAC-LC 192 kbps を推奨、上り帯域は送出ビットレートの2倍が目安、送出開始後に設定を変えない。
- [FFmpeg: libavcodec/mfenc.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/mfenc.c) — `h264_mf`／`aac_mf` が Media Foundation に渡す設定と、AAC のビットレートの選び方。
- [Microsoft Learn: Source Reader によるメディアデータの処理](https://learn.microsoft.com/en-us/windows/win32/medfound/processing-media-data-with-the-source-reader) ／ [IMFSourceReader::SetCurrentPosition](https://learn.microsoft.com/en-us/windows/win32/api/mfreadwrite/nf-mfreadwrite-imfsourcereader-setcurrentposition) ／ [H.264 Video Decoder](https://learn.microsoft.com/en-us/windows/win32/medfound/h-264-video-decoder) ／ [MPEG-4 File Source](https://learn.microsoft.com/en-us/windows/win32/medfound/mpeg-4-file-source) — 出力形式の確定、シークの精度、対応プロファイル、Windows Server 非対応。
- [FFmpeg: License and Legal Considerations](https://ffmpeg.org/legal.html) ／ [FFmpeg: License](https://ffmpeg.org/doxygen/trunk/md_LICENSE.html) — 構成によるライセンスの違いと配布時の確認事項。
- [VideoLAN: x264 licensing](https://www.videolan.org/developers/x264.html) — x264 の GPL と商用ライセンス。
- [FFmpeg が同梱する LGPL 2.1 本文（特に §4、§6）](https://github.com/FFmpeg/FFmpeg/blob/master/COPYING.LGPLv2.1) ／ [GitHub Releases](https://docs.github.com/en/repositories/releasing-projects-on-github/about-releases)。
- [MSIX 署名・整合性・サイドロード](https://learn.microsoft.com/en-us/windows/msix/package/signing-package-overview) ／ [Store 提出チェックリスト](https://learn.microsoft.com/en-us/windows/apps/publish/store-readiness-checklist)。
- [Microsoft Learn: パッケージ化されたデスクトップアプリの動作](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes) — MSIX 版が AppData に新しく作るファイルの書き込み先と、アンインストール時の削除。
- [Microsoft Store 開発者契約 §4(c)](https://learn.microsoft.com/en-us/legal/windows/agreements/app-developer-agreement) ／ [Store ポリシー](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)。
- [.NET の中立言語・サテライトアセンブリ・フォールバック](https://learn.microsoft.com/en-us/dotnet/core/extensions/package-and-deploy-resources)。
- [MSIX アプリ名の予約](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/reserve-your-apps-name) ／ [Microsoft Trademark and Brand Guidelines](https://www.microsoft.com/legal/intellectualproperty/trademarks) — Store 名の予約期限、他社商標・Microsoft ブランドの扱い。
