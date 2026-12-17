# インストールと更新

Windows 11 x64 の PC で、インストールして使う **MSI 版**か、フォルダーに展開して使う **ZIP 版**のどちらかを選びます。機能は同じです。

## ダウンロードする

[GitHub Releases の v0.2.4](https://github.com/tokawa-ms/TallyCaster/releases/tag/v0.2.4) を開き、**Assets** から必要なファイルを選びます。リポジトリを閲覧できる GitHub アカウントでサインインしてください。

| ファイル | 用途 |
| --- | --- |
| `TallyCaster-0.2.4-win-x64.msi` | Windows Installer でインストール・更新する |
| `TallyCaster-0.2.4-win-x64.zip` | インストールせずに使う |
| 同名の `.sha256` | ダウンロードしたファイルのハッシュ値を照合する。起動用ではありません。 |

どちらも .NET 10 Desktop Runtime を同梱しています。Windows の N エディションでは、あらかじめ Media Feature Pack を追加してください。

TallyCaster は [FFmpeg](https://ffmpeg.org/) のライブラリを [LGPL 2.1 以降](https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html)で使用しています。MSI・ZIP のどちらにも、アプリのフォルダー内に対応するソース `sources\FFmpeg-n8.1.3.tar.gz`、ビルド設定・スクリプト `eng\media`、ライセンス本文 `licenses\FFmpeg` を同梱しています。GitHub が自動生成する「Source code (zip)」ではなく、上記の MSI または ZIP に含まれる FFmpeg のソースを使用してください。

## MSI 版を使う

1. MSI を実行し、管理者権限でインストールします。v0.2.4 の MSI は未署名です。組織でインストールを制限している場合は管理者に確認してください。
2. スタートメニューから **TallyCaster** を起動します。
3. 起動時の映像・音声処理の確認が終わるまで待ちます。警告が残る場合は [起動時の対処](help.md) を確認します。

更新するときは配信を停止し、アプリを閉じてから新しい MSI を実行します。旧版の MSI を先にアンインストールする必要はありません。旧版への上書きはできません。

## ZIP 版を使う

ZIP を右クリックして **「すべて展開」** を選び、展開先の `TallyCaster.exe` を起動します。EXE だけを別の場所に移さず、同じフォルダーの DLL なども一緒に置いてください。

ZIP 版から MSI 版に移る場合は初回インストールになります。元の展開フォルダーは残ります。同じ Windows ユーザーなら、画質設定や未送出のキューを引き継げます。メディアプールも残すには、先に [JSON に保存](show.md) してください。

---

[次へ：テスト会議で初めての配信 →](first-stream.md)
