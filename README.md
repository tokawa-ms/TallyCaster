# TallyCaster

[日本語](README.ja.md)

TallyCaster is a Windows app for playing local video clips into a Microsoft Teams meeting through RTMP-In. While one clip is on air, the operator can load the next one, preview it and choose where it should start. Pressing Take switches video and audio together. All clips share a single connection to the meeting, so a cut does not reconnect to Teams or restart the encoder.

Windows Media Foundation decodes the clips and encodes the H.264 and AAC output, so TallyCaster ships no codecs of its own. FFmpeg is included as LGPL shared libraries built without any decoders or software encoders. It handles scaling, resampling, the calls into the Windows encoders, FLV multiplexing and RTMP/RTMPS.

The design specification (in Japanese) is in [plan/design-teams-rtmp-in-1.md](plan/design-teams-rtmp-in-1.md), and [plan/screens.html](plan/screens.html) is a static mockup of both screens.

## Status

Version 0.1.0 is a development build. It contains the full application:

- A dashboard with a media pool, a cue panel with preview and start position, and a program monitor with an on-air tally, audio meter and measured video bitrate
- A streaming settings tab for the Teams ingest URL, stream key and output bitrates
- English and Japanese user interfaces, selected from the Windows display language

The output has been checked against a local FLV recording and a loopback RTMP receiver. The measurements are in [spikes/PlayoutProbe/README.md](spikes/PlayoutProbe/README.md). Sending to an actual Teams meeting, RTMPS against a real certificate, and packaging (ZIP and MSIX) have not been done yet. There is no installer; the app runs from the build output.

With detailed or fast-moving footage, the video bitrate can exceed the selected value. The cause and the measurements are described in the PlayoutProbe README.

## Requirements

Running TallyCaster requires:

- Windows 11 x64. Windows Server is not supported, because the H.264 encoder in Media Foundation is not available there.
- .NET 10 Desktop Runtime.
- The Media Foundation H.264 and AAC components that come with Windows. N editions need the Media Feature Pack. At startup, TallyCaster decodes and encodes a short built-in clip and does not allow streaming if this fails.

Building from source also requires:

- .NET 10 SDK and PowerShell 7 (`pwsh`)
- Visual Studio or Visual Studio Build Tools with the C++ desktop workload (MSVC x64 tools and the CMake and Ninja that come with it)
- WSL with a distribution named `Ubuntu`, for cross-compiling FFmpeg. The script downloads the mingw-w64 and NASM packages with `apt-get download` and does not need root.
- Internet access to fetch the FFmpeg source from GitHub

## Building

```powershell
pwsh -NoProfile -File eng\media\build.ps1
pwsh -NoProfile -File eng\build-native.ps1
dotnet build TallyCaster.sln
dotnet test tests\TallyCaster.Tests
```

The first script builds the FFmpeg DLLs into `artifacts\media-runtime\win-x64` and records their source, configuration and hashes in `eng\media\runtime-lock.json`. It only needs to run again when the FFmpeg version or configuration changes; `-Verify` compares existing DLLs with the lock file without rebuilding. The second script builds the native media bridge, `TallyCaster.MediaBridge.dll`, into `artifacts\native\win-x64`. The .NET build copies both into the output folder of every project that uses them.

The Media integration tests are skipped when the native bridge has not been built.

To start the app:

```powershell
dotnet run --project src\TallyCaster.App
```

## Using TallyCaster

1. In Teams, the organizer enables RTMP-In for the meeting. After joining, copy the server ingest URL and the stream key that Teams shows.
2. On the Streaming settings tab, paste the two values and press Apply. Apply only checks the input; nothing is sent until Take. If Teams issued an unencrypted `rtmp://` URL, TallyCaster asks for confirmation. It never falls back from RTMPS to RTMP on its own.
3. Under Output quality, choose the video bitrate (500 to 3,000 kbps, default 2,000) and the audio bitrate (96 to 192 kbps, default 128). The values apply from the next session started with Take and cannot be changed while connecting or streaming.
4. On the Dashboard, add MP4 files with Add files or by dropping them onto the media pool. The pool shows each clip's duration, format, audio and whether it can be used.
5. Select a clip and press Cue. In the Cue panel, play, pause and seek the preview, then press Start from this position, or type the position as `m:ss` and press Set. Replacing a clip that is already cued asks for confirmation.
6. Press Take. The first Take connects and starts from the cued position. Later Takes cut to the cued clip on the same connection and free the cue slot. The red frame and ON AIR appear on the program monitor only after video is actually being sent.
7. When a clip ends, TallyCaster sends black video and silence and shows that it is holding. It does not start another clip by itself.
8. Press Stop streaming to end the session. If the connection fails, TallyCaster shows the last position it sent and offers Cue this position. It does not reconnect automatically.

TallyCaster accepts local MP4 files with H.264 video (Baseline, Main or High, up to Level 5.1, 8-bit 4:2:0, SDR) and AAC-LC audio or no audio. It sends 1280x720 at 30 fps, H.264 Main with constant bitrate, a keyframe every 2 seconds and no B-frames, with AAC-LC audio at 48 kHz stereo. Other aspect ratios are fitted with black bars, and mono audio is sent on both channels.

## Settings and privacy

The ingest URL and stream key are kept in memory only. They are not saved to disk, and FFmpeg's log text is discarded by the native bridge, so the key does not appear in any log. Only the selected bitrates are saved, in `%LOCALAPPDATA%\TallyCaster\settings.json`.

## Repository layout

| Path | Contents |
|---|---|
| `src/TallyCaster.Core` | Domain model, input validation, settings and the playout state machine (`PlayoutController`), with no Windows dependencies |
| `src/TallyCaster.Media` | .NET side of the media engine: interop with the native bridge, the playout session, preview and the bitrate meter |
| `src/TallyCaster.App` | WPF application (MVVM) and the English and Japanese resources |
| `native/media_bridge` | C and C++ bridge between Media Foundation and FFmpeg, exposed through a small C ABI |
| `eng` | Build scripts for FFmpeg and the bridge, and `runtime-lock.json` |
| `spikes/PlayoutProbe` | Command-line probe, test clip generator and analysis script used for the output tests |
| `tests/TallyCaster.Tests` | xUnit tests for Core, Media and App |
| `plan` | Design specification and screen mockup |
| `licenses` | License texts of third-party components |

## Third-party software

FFmpeg is distributed under the LGPL 2.1 or later. Versions, build options and license texts are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
