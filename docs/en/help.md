# Troubleshooting and logs

Check the connection status at the top of the window and the picture in **Program**. Open **Logs** before retrying to see when the problem occurred.

## Take is disabled

1. Wait for the startup check. If Media Foundation is unavailable on Windows N, install the Media Feature Pack. If a bundled runtime cannot load, reinstall or extract the entire ZIP again.
2. In **Streaming settings**, check the host next to **Applied**. Select **Apply** again if you edited either field.
3. Put an available clip first in the queue and wait for **Ready to send from** in **Cue**. Adding a file to the pool alone is not enough.

**Schedule stream…** becomes available under the same conditions.

## A scheduled stream did not start

If TallyCaster cancels a schedule, a notice below the status bar explains why, and **Logs** records it.

- **Playout changed. Schedule cancelled.** You changed the first clip or its start position, or reapplied the destination, after scheduling. Check the queue and schedule again.
- **Start missed by 1 min or more. Cancelled.** The PC was asleep or busy at the start time. TallyCaster prevents automatic sleep while it is open, but not sleep that you choose or a closed laptop lid. It does not go on air late. Select **Take** yourself if you still want to start.
- **The connection failed.** The status bar and **Logs** show the reason. TallyCaster does not retry automatically. Check the connection and destination, then select **Take**.
- **No notice.** Closing the app clears the schedule. Schedule the stream again.

## A clip is unavailable

Check that the file is local and readable. An MP4 file can contain [unsupported video or audio](reference.md). If you replaced the file after adding it, remove the old entry and add it again.

After loading a show, check that each file is at its [original absolute path](show.md). If TallyCaster cannot read the JSON itself, your current lists stay in place. Select a file saved by TallyCaster.

## ON AIR but no picture or sound in Teams

- **Black and silent in Program:** Check whether the queue is empty or automatic playout was off when the last clip ended. If the button says **Fade in**, a fade to black is active.
- **Frozen picture and silence:** Select **Play** if paused or **Release still** if an announcement is on screen.
- **Moving picture but no sound:** Check the audio meter. Scroll the media pool horizontally. If the **Audio** column says **None**, the source has no audio track.
- **Normal output in Program:** ON AIR indicates local output only. Check reception in Teams and verify that the destination belongs to the intended meeting.

## Resume after a disconnect

TallyCaster does not reconnect automatically after a network fault. Check the connection and destination first.

1. If **Last position sent** appears, select **Queue this position first**. Otherwise, put the affected clip first yourself.
2. Check the scene in **Cue**. The last position sent may differ from the last frame the audience saw. [Adjust the start](queue.md) if necessary.
3. Choose **Take** and verify reception in the meeting.

## Copy a warning or error

![Logs after applying settings without a server ingest URL](assets/screens/log.png)

**Logs** keeps up to 300 recent warnings and errors. Existing entries retain their original language. Bitrate warnings include the configured and measured values. Check whether warnings coincide with fast motion and whether the upload connection has enough capacity.

The history disappears on exit. Select the lines you need and press `Ctrl+C`, or use `Ctrl+A` to select the entire log first. Review the text before sharing it.

---

[Next: Formats and local data →](reference.md)
