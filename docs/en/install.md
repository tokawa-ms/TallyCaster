# Install or update

On Windows 11 x64, choose the MSI for a Start menu installation or the ZIP for a portable copy. Both have the same features and include the .NET 10 Desktop Runtime. On Windows N, install the Media Feature Pack first.

## Download the app

Open [TallyCaster v0.3.3 on GitHub Releases](https://github.com/tokawa-ms/TallyCaster/releases/tag/v0.3.3) and expand **Assets**. You do not need to sign in.

| File | Use |
| --- | --- |
| `TallyCaster-0.3.3-win-x64.msi` | Install or upgrade with Windows Installer. |
| `TallyCaster-0.3.3-win-x64.zip` | Run from an extracted folder. |
| Matching `.sha256` file | Compare the SHA-256 hash of the download. This is not an installer. |

Both packages include the corresponding source for the [FFmpeg](https://ffmpeg.org/) libraries under the [LGPL 2.1 or later](https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html). Look for `sources\FFmpeg-n8.1.3.tar.gz`, the build scripts and configuration in `eng\media`, and license texts in `licenses\FFmpeg` in the app folder. GitHub's automatic **Source code** archives do not include this FFmpeg archive.

## Install or upgrade with the MSI

1. Run the MSI with administrator privileges. The v0.3.3 MSI is unsigned. If your organization restricts software installation, contact your administrator.
2. Launch **TallyCaster** from the Start menu.
3. Wait for the startup media check. If a warning remains, see [Troubleshooting](help.md).

To upgrade, stop streaming, close TallyCaster and run the newer MSI. You do not need to uninstall the previous MSI first. Windows Installer blocks downgrades.

## Use the ZIP

Right-click the ZIP, choose **Extract All**, then open `TallyCaster.exe`. Keep the executable, DLLs and subfolders together.

Moving from ZIP to MSI installs a separate copy and leaves the extracted folder intact. Both use the same language, bitrates, still image path and remaining queue for the same Windows user. [Save a show](show.md) before closing to keep the media pool as well.

## Choose the display language

On first launch or after an upgrade from v0.2.x, TallyCaster uses Japanese if the Windows display language is Japanese and English otherwise. For example, if Windows displays menus in French but formats numbers for Japan, TallyCaster opens in English.

A language saved by v0.3.0 takes precedence after an upgrade. Use the selector at the right of the tab row to change it:

- To use English, choose **表示言語 → English**.
- To use Japanese, choose **Language → 日本語**.

![Language selector at the right of the tab row after selecting English](assets/screens/language.png)

The app switches immediately and remembers your choice. Changing languages does not interrupt a stream, change the queue or clear the destination. The language link at the top of this guide changes only the guide.

---

[Next: Send a clip to a test meeting →](first-stream.md)
