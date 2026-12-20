![TallyCaster](docs/assets/banner.svg)

![Version 0.3.5, Windows 11 x64, .NET 10, RTMP / RTMPS](docs/assets/badges.svg)

[日本語](README.md) · English · [Illustrated guide](https://tokawa-ms.github.io/TallyCaster/en/) · [Download v0.3.5](https://github.com/tokawa-ms/TallyCaster/releases/tag/v0.3.5)

TallyCaster plays local MP4 files into a Microsoft Teams meeting through RTMP-In. An operator can line up an opening announcement, a talk and a break video, each with its own start position. Switching clips keeps the same meeting connection and encoders running. Ingest through RTMP-In and playback inside the meeting have been confirmed in a real Teams meeting.

![The dashboard showing the opening clip on air and the next talk cued at five seconds](docs/en/assets/screens/dashboard.png)

## Install or update

Download the MSI or ZIP from **Assets** on the [v0.3.5 release page](https://github.com/tokawa-ms/TallyCaster/releases/tag/v0.3.5). Each download has a matching SHA-256 file. The MSI is unsigned.

Run `TallyCaster-0.3.5-win-x64.msi` on Windows 11 x64 with administrator privileges. Launch TallyCaster from the Start menu. To update, stop streaming, close the app, and run the newer MSI. No manual uninstall is needed. Downgrades are blocked.

For portable use, extract the entire ZIP and run `TallyCaster.exe`. Switching from ZIP to MSI is a first installation, not an upgrade of the extracted folder. Both editions share the language, bitrates, still image path, media pool and remaining queue for the current Windows user.

## Display language

If no language is saved, TallyCaster starts in Japanese when the Windows display language is Japanese and in English otherwise. A saved language, including one from v0.3.0, takes precedence.

At the right of the tab row, choose **表示言語 → English** or **Language → 日本語**. The interface changes immediately without interrupting playback or changing the queue. TallyCaster remembers your choice. Numbers still use your Windows regional settings.

## Run a show

1. Have the organizer enable RTMP-In for the Teams meeting. Paste the server ingest URL and stream key from the meeting into **Streaming settings**, then select **Apply**. Applying settings does not start a stream.
2. Drop MP4 files into the media pool at the bottom right. Double-click a clip or select **Add to queue** to append it to the playout queue. You can add the same file more than once.
3. The first queued clip appears in the upper-left cue preview. To change that entry's start position, select **Start from this position**, or enter `m:ss` and press **Set**. Moving a different entry to the top changes the preview without interrupting the program.
4. Press **Take** in the preview or **Take first** in the queue. Once the clip goes on air, its entry leaves the queue and the next clip loads into the preview. A failed connection or take leaves the first entry in place.
5. **Take next when the clip ends** is on at startup. Turn it off to take each clip manually.

Right-click any queue entry, choose **Change start position…**, enter `m:ss`, and select **Apply**. Only that entry changes, even if the same clip appears more than once. Thumbnails show a frame near the beginning in the media pool and the selected start frame in the queue.

Each entry's **Actual duration** runs from its start position to the end; **Program length** sums the remaining queue. While streaming, the counter next to the language selector includes the portion already sent. Cutting early adjusts the total to exclude the part not sent. An unavailable duration is shown as `—`.

### Schedule a stream

Instead of **Take** in step 4, select **Schedule stream…** next to **Stop streaming** at the upper right. Choose the local date, hour, minute and second, then select **Schedule**. TallyCaster starts connecting at that time to send the first queued clip. Keep the app open. It prevents automatic sleep and display timeout, but a schedule cannot start if you put the PC to sleep. Select **Cancel schedule** to disarm it before it starts. See [when a schedule is cancelled](docs/en/live.md).

### Save and load a show

Select **Save queue and media pool** at the top of the window to save the media pool and remaining playout queue together in one JSON file. The file preserves order, repeated entries and exact start positions. It contains absolute file paths, not media, thumbnails, the ingest URL or the stream key.

Stop streaming and choose **Load queue and media pool** to replace both lists. If either list contains items, the app asks for confirmation. Loading does not start streaming. To reuse a show on another PC, place the clips at the same paths.

### While on air

| Action | What the audience receives |
| --- | --- |
| Preview, seek in the cue, or reorder the queue | The current program continues unchanged. |
| Control the on-air clip | Enable the live controls to play, pause, or skip backward or forward ten seconds. Pause sends a still frame and silence. Each new take locks the controls again. |
| Send still | Choose a JPG, PNG or BMP in **Streaming settings** before going live. **Send still** cuts to the selected picture and silence. **Release still** returns to the underlying output. |
| Fade out / Fade in | Fade picture and sound together to black and silence over two seconds, or fade them back in. Releasing a still sent over black returns to black. |
| Reach the end of a clip | With automatic playout off or an empty queue, the stream holds on black and silence (or the still image if active). A read error does not advance the queue. |
| Stop streaming | After confirmation, the connection closes. A network fault does not trigger a reconnect; cue the last position sent to resume manually. |

Playback and automatic takes continue behind the still or blackout. Neither override is cleared by a clip change; releasing it returns to the program at its current position.

The **Logs** tab keeps the latest 300 warnings and errors with timestamps. A bitrate warning includes both the configured and measured rates. Existing entries stay in the language used when they were recorded. Select the lines you need and press `Ctrl+C` to include them in a report. The history is discarded when the app closes.

## Requirements and build

Both the MSI and ZIP include the .NET 10 Desktop Runtime. Windows N editions also require the Media Feature Pack. The startup check decodes and encodes a built-in clip using Media Foundation; if that fails, streaming is disabled.

To build from source, install the .NET 10 SDK, PowerShell 7, Visual Studio's **Desktop development with C++** workload (MSVC x64, CMake and Ninja), and a WSL distribution named `Ubuntu`. The first FFmpeg build downloads its sources and toolchain.

```powershell
pwsh -NoProfile -File eng\media\build.ps1
pwsh -NoProfile -File eng\build-native.ps1
dotnet build TallyCaster.sln
dotnet test tests\TallyCaster.Tests
dotnet run --project src\TallyCaster.App
```

The native scripts place their outputs under `artifacts`; the .NET build copies the required DLLs into the app directory. Media integration tests are skipped if the native bridge has not been built.

To package a release, publish a self-contained `win-x64` Release build to `artifacts\release\TallyCaster-<version>-win-x64` using the version in `Directory.Build.props`. Stage `README.txt`, redistribution licenses, `eng\media` and the corresponding FFmpeg source archive under `sources`. From the repository root, run `dotnet tool restore` and `pwsh -File eng\package.ps1` to produce the MSI, ZIP and SHA-256 files. Keep the `UpgradeCode` in `eng\TallyCaster.wxs` unchanged across releases.

## Formats and local data

| Item | Details |
| --- | --- |
| Input | Local MP4 with H.264 Baseline, Main or High video up to Level 5.1 (8-bit 4:2:0, SDR) and AAC-LC audio or no audio. |
| Output | 1280×720 at 30 fps, H.264 video and 48 kHz stereo AAC-LC. Video: 500–3,000 kbps (default 2,000); audio: 96–192 kbps (default 128). |
| Saved on disk | Under `%LOCALAPPDATA%\TallyCaster`, `settings.json` stores the display language, bitrates and still image path; `media-pool.json` stores the media pool; `playlist.json` stores the remaining files, their order and start positions. Media files are referenced, not copied. |
| Connection details | The ingest URL and stream key stay in memory. A plain `rtmp://` destination requires confirmation; TallyCaster never downgrades RTMPS automatically. |

Detailed or fast-moving footage can exceed the selected bitrate. See the [local FLV and loopback RTMP measurements](spikes/PlayoutProbe/README.md) and the [original design notes (Japanese)](plan/design-teams-rtmp-in-1.md).

## Preview the guide

Read the [English guide](https://tokawa-ms.github.io/TallyCaster/en/) or [Japanese guide](https://tokawa-ms.github.io/TallyCaster/) on GitHub Pages. Use the link at the top right of a chapter to change languages. The Markdown sources are in [docs/en](docs/en/README.md) and [docs](docs/README.md). To preview the guide locally, run this command from the repository root with Python 3, open [the English guide](http://127.0.0.1:8000/en/), and press `Ctrl+C` to stop the server.

```powershell
python -m http.server 8000 --bind 127.0.0.1 --directory docs
```

The `docs` directory includes Docsify and its plugins. GitHub Pages publishes `/docs` from `main`. No build is required.

## License

TallyCaster's source code is released under the [MIT License](LICENSE). Bundled components such as the FFmpeg libraries remain under their own licenses; the [third-party notices](THIRD-PARTY-NOTICES.md) list them with their terms.

TallyCaster uses libraries from the [FFmpeg project](https://ffmpeg.org/) under the [LGPL version 2.1 or later](licenses/FFmpeg/COPYING.LGPLv2.1). The [v0.3.5 distributions](https://github.com/tokawa-ms/TallyCaster/releases/tag/v0.3.5) include the corresponding FFmpeg source at `sources\FFmpeg-n8.1.3.tar.gz` and the build configuration and scripts in `eng\media`, relative to the application directory. Replacement with interface-compatible FFmpeg DLLs is not restricted.

The guide includes Docsify and its plugins. See the [Docsify license](docs/vendor/docsify-5.1.0/LICENSE) and [bundled dependency notices](docs/vendor/docsify-5.1.0/THIRD-PARTY-NOTICES.md).
