# Switch clips and stop streaming

**Take** and **Take first** both send the first queued clip, even when you have selected another row.

## Take the first clip

Check the destination, clip name and start time in **Cue**, and the running order below. Select **Take** on the opening signal, or schedule the start if you know the time in advance.

![Opening on air in Program while the talk is cued at five seconds](assets/screens/dashboard.png)

After a successful take, the opening leaves the queue and the talk loads in **Cue**. If the connection or take fails, the first entry stays in place. Check the status bar and [Logs](help.md).

## Schedule a stream

1. Apply the destination and wait until the first queued clip is ready. Select **Schedule stream…** next to the language selector.
2. Check the clip name and destination. Choose the date, hour, minute and second in the PC's local time. For example, for 2:05:30 PM choose `14`, `05` and `30`.
3. Select **Schedule**. Check the time and destination in the status bar. TallyCaster starts connecting once at that time. Allow for connection and playback delays before the meeting sees the picture.

To change the time, select **Cancel schedule** and schedule again. Changing the first clip or its start position, reapplying the destination or taking manually cancels the schedule. Appending clips does not.

Keep the app open and the PC awake. Closing the app clears the schedule. If the start is overdue by a minute or more, for example after sleep, TallyCaster cancels it and logs a warning instead of going on air late. A failed connection is not retried automatically.

## Choose automatic or manual takes

**Take next when the clip ends** is on at startup. Turn it off before the current clip ends if you need to wait for a presenter.

![Automatic playout switch and Take first button in the queue](assets/screens/queue.png)

| Situation | What happens |
| --- | --- |
| Continuous playout | Leave the switch on. When the clip ends normally, the next prepared clip goes on air. |
| Wait for a signal | Turn the switch off, check the next clip and select **Take** on cue. Taking early cuts away from the current clip. |
| Clip ends with the switch off or queue empty | TallyCaster maintains the connection with black video and silence. Queue another clip and choose **Take** to resume. |
| File read fails | TallyCaster does not automatically advance. Check the first entry and take it manually. |

An active still stays on screen when a clip ends. See [how to release a still or fade back in](controls.md).

## Close the connection

Select **Stop streaming** at the upper right from any tab. Confirm and wait for **Not connected**.

![Stop streaming is available while Load queue and media pool is disabled](assets/screens/stop.png)

> A black picture does not mean the stream has stopped. Neither the end of the last clip nor a fade to black closes the connection.

---

[Next: Pause, stills and fades →](controls.md)
