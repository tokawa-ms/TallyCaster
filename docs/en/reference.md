# Formats and local data

TallyCaster v0.3.5 sends 720p video at 30 fps regardless of the input resolution or frame rate.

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
| `settings.json` | Selected display language (`uiLanguage`: `ja` or `en`, omitted if unset), video and audio bitrates, still image path |
| `media-pool.json` | Media pool paths and order |
| `playlist.json` | Remaining queue paths, order and start positions |
| Named JSON file | The media pool and remaining queue at the time you [saved the show](show.md), in the location you chose |

TallyCaster does not copy the media. The ingest URL and stream key stay in memory and are never written to these files. A [scheduled start](live.md) is not saved either and is cleared when you exit.

If `uiLanguage` is absent or unsupported, TallyCaster checks the Windows display language at startup. It uses Japanese for Japanese Windows and English otherwise. Changing only the bitrate or still image does not lock in a language. Numbers follow Windows regional settings. Automatic playout starts enabled each time you launch the app.

## Sleep and display

While TallyCaster is open, the PC does not go to sleep or turn off the display because of idle timeouts. This keeps power settings from interrupting a stream or a scheduled start. Your normal power settings apply again after you exit.

Choosing **Sleep** from the Start menu, pressing the power button or closing a laptop lid still follows your Windows settings, and so does the screen saver. If TallyCaster cannot keep the PC awake, **Logs** shows a warning. In that case, set screen timeout and sleep to **Never** in Windows power settings.

---

[Try a stream in a test meeting →](first-stream.md)
