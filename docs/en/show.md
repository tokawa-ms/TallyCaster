# Save and load a show

To repeat the same running order after rehearsal, save **before the first take**. Successful takes remove entries, so a file saved partway through a show contains only the remaining queue.

![Save queue and media pool and Load queue and media pool in the status bar](assets/screens/buttons.png)

## Save both lists

1. Check the media pool, queue order and start times.
2. Select **Save queue and media pool** at the top of the window.
3. Save the file as `Show.json`. If you save again during the show, use another name to preserve the original running order.

| Included | Not included |
| --- | --- |
| Media pool, absolute file paths, remaining queue order, repeated entries and individual start positions | Videos, thumbnails, current on-air position, ingest URL, stream key, language, quality settings, still image and automatic playout setting |

## Restore before going live

1. Select **Stop streaming** if connected. A black standby picture still counts as connected.
2. Choose **Load queue and media pool** and open the JSON file.
3. If either list has entries, confirm the replacement. This **replaces both lists** rather than appending to them. Cancel and save first if you need to keep the current lists.
4. Check file availability, the first clip, start positions and the automatic playout switch. Loading does not start streaming.

## Move to another PC

Copy the videos as well as the JSON file. If the original path was `D:\Event\02_Talk.mp4`, use the same drive letter, folder and filename on the new PC. Restore any missing files to their original paths and load the show again.

The JSON file contains folder and file names. Review them before sharing it.

---

[Next: Switch clips and stop streaming →](live.md)
