# Formats and local data

TallyCaster v0.3.0 sends 720p video at 30 fps regardless of the input resolution or frame rate.

## Supported input

| Item | Format |
| --- | --- |
| Video file | MP4 on a local drive |
| Video track | H.264 Baseline, Main or High up to Level 5.1, 8-bit 4:2:0, SDR |
| Audio track | AAC-LC or no audio |
| Emergency still | JPG, PNG or BMP |

## Output

| Item | Specification |
| --- | --- |
| Destination | Microsoft Teams meeting RTMP-In via RTMPS or RTMP |
| Video | H.264, 1280 × 720, 30 fps |
| Video bitrate | 500 / 750 / 1,000 / 1,500 / **2,000** / 2,500 / 3,000 kbps |
| Audio | AAC-LC, 48 kHz, stereo |
| Audio bitrate | 96 / **128** / 160 / 192 kbps |

Bold values are the defaults. See [Destination and quality](settings.md) to adjust them for your connection.

## Automatic settings and manual show files

Enter `%LOCALAPPDATA%\TallyCaster` in the File Explorer address bar to find the automatic files. Each Windows user has separate settings.

| File | Contents |
| --- | --- |
| `settings.json` | Display language (`uiLanguage`: `ja` or `en`), video and audio bitrates, still image path |
| `playlist.json` | Remaining queue paths, order and start positions |
| Named JSON file | The media pool and remaining queue at the time you [saved the show](show.md), in the location you chose |

TallyCaster does not copy the media. The ingest URL and stream key stay in memory and are never written to these files.

Japanese is the default when no display language has been saved. Numbers follow Windows regional settings. Automatic playout starts enabled each time you launch the app.

---

[Try a stream in a test meeting →](first-stream.md)
