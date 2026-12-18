# Switch clips and stop streaming

**Take** and **Take first** both send the first queued clip, even when you have selected another row.

## Take the first clip

Check the destination, clip name and start time in **Cue**, and the running order below. Select **Take** on the opening signal, or schedule the start if you know the time in advance.

![Opening on air in Program while the talk is cued at five seconds](assets/screens/dashboard.png)

After a successful take, the opening leaves the queue and the talk loads in **Cue**. If the connection or take fails, the first entry stays in place. Check the status bar and [Logs](help.md).

## Schedule a stream

If you know the start time in advance, you can schedule TallyCaster to take the first clip at that time.

1. Apply the destination and wait until the first queued clip is ready. At the upper right, select **Schedule stream…** next to **Stop streaming**. It is unavailable while streaming.
2. Check the clip name and destination. Choose the date, hour, minute and second in the PC's local time. For example, for 2:05:30 PM choose `14`, `05` and `30`.
3. Select **Schedule**. TallyCaster starts connecting once at that time. Allow for connection and playback delays before the meeting sees the picture.

![The Schedule stream dialog set to take 01_Opening.mp4 at 14:05:30 on 10/12/2026](assets/screens/schedule.png)

While a stream is scheduled, the status bar shows the start time and destination, and **Schedule stream…** changes to **Cancel schedule**.

![The status bar with the scheduled time and destination, Cancel schedule and an unavailable Stop streaming button](assets/screens/scheduled.png)

To change the time, select **Cancel schedule** and schedule again. Changing the first clip or its start position, or reapplying the destination, cancels the schedule and shows the reason below the status bar. Taking manually also cancels it, without a notice. Appending clips does not.

Keep the app open. Closing the app clears the schedule. While TallyCaster is open, the PC does not sleep or turn off the display on its own. Choosing **Sleep** from the Start menu or closing a laptop lid still puts it to sleep, and the schedule cannot start. If the start is overdue by a minute or more, for example after sleep, TallyCaster cancels it and logs a warning instead of going on air late. A failed connection is not retried automatically. See [if a scheduled stream did not start](help.md).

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

![While streaming, Stop streaming is available, but loading a show and scheduling are disabled](assets/screens/stop.png)

> A black picture does not mean the stream has stopped. Neither the end of the last clip nor a fade to black closes the connection.

---

[Next: Pause, stills and fades →](controls.md)
