# Changelog

## [0.3.5] - 2026-12-20

### Added

- See each queued clip's duration from its start position and the total length of the remaining queue.
- While streaming, see the program position, length and remaining time next to the language selector.
- Restore the media pool automatically on the next launch.

### Fixed

- The media pool no longer disappears on restart when it has not been saved to a show file.

## [0.3.4] - 2026-12-19

### Added

- While TallyCaster is open, Windows no longer puts the PC to sleep or turns off the display because of idle timeouts, so a stream or a scheduled start is not interrupted. Normal power settings apply again after you exit. Sleep that you choose, a closed laptop lid and the screen saver still follow Windows settings. If Windows rejects the request, **Logs** shows a warning.

## [0.3.3] - 2026-12-18

### Changed

- Moved **Schedule stream…** to the status bar, directly to the left of **Stop streaming**. While a stream is scheduled, the button changes to **Cancel schedule** in the same place.
- If a schedule is cancelled automatically, the reason now appears in a notice below the status bar instead of next to the language selector.
- On narrow windows, the status bar buttons move to a second row so the status text remains readable.
- Updated the guide with screenshots of scheduling and a troubleshooting section for scheduled streams that do not start.

## [0.3.2] - 2026-12-18

### Added

- Schedule the first queued clip to start once at a local date and time, down to the second. The status bar shows the scheduled time and destination. You can cancel the schedule or take the clip manually before it starts.

## [0.3.1] - 2026-12-18

### Changed

- When no language is saved, TallyCaster now starts in Japanese if the Windows display language is Japanese and in English otherwise. A saved selection, including one from v0.3.0, takes precedence. Changing the bitrate or still image alone no longer saves a language preference.

## [0.3.0] - 2026-12-18

### Added

- Switch between Japanese and English without restarting TallyCaster or interrupting a stream. The app remembers your choice for the next launch.
- Read the illustrated guide in Japanese or English and switch languages without leaving the current chapter.

### Changed

- TallyCaster starts in Japanese when no language preference has been saved, including on the first launch after upgrading from 0.2.x. Windows regional settings still control number formatting.

[0.3.5]: https://github.com/tokawa-ms/TallyCaster/compare/v0.3.4...v0.3.5
[0.3.4]: https://github.com/tokawa-ms/TallyCaster/compare/v0.3.3...v0.3.4
[0.3.3]: https://github.com/tokawa-ms/TallyCaster/compare/v0.3.2...v0.3.3
[0.3.2]: https://github.com/tokawa-ms/TallyCaster/compare/v0.3.1...v0.3.2
[0.3.1]: https://github.com/tokawa-ms/TallyCaster/compare/v0.3.0...v0.3.1
[0.3.0]: https://github.com/tokawa-ms/TallyCaster/compare/v0.2.4...v0.3.0
