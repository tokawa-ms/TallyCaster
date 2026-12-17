# Your first stream

Use a test meeting and one short MP4. Have a colleague or a second device ready to check picture and sound in Teams.

## 1. Set the destination

1. Ask the organizer to enable **RTMP-In** for the meeting and provide the server ingest URL and stream key.
2. Open **Streaming settings**. Paste the two values into their separate fields. Use the ingest URL, not the meeting join link or the example below.
3. Select **Apply**. Check the host next to **Applied**. TallyCaster has checked the input but has not connected yet.

![Destination with separate Server ingest URL and Stream key fields and an applied host](assets/screens/destination.png)

## 2. Queue one clip

1. Return to **Dashboard**. If entries remain from a previous session, [save them](show.md) if needed, then select each unwanted row and choose **Remove**.
2. Drop an MP4 into **Media pool** at the bottom right or choose **Add files…**.
3. When its status is **Available**, double-click the clip. For this test, queue only `01_Opening.mp4`. It appears in **Playout queue** and loads into **Cue**.

![Available clips in the media pool. Add to queue also adds the selected clip.](assets/screens/pool.png)

## 3. Preview and take

Select **Play** in **Cue**. The preview is private. To play from the beginning, check that it says **Ready to send from 0:00.000**.

![Cue controls with Play, Start position and Take](assets/screens/take.png)

> **The next action sends the clip to the meeting.** Check the meeting and clip name, then select **Take**. **Take first** in the queue does the same thing.

The entry leaves the queue. A red border and **● ON AIR** appear in **Program**. They indicate local output, not confirmed reception. Check video and audio in Teams as well.

![Program showing the opening announcement, remaining time and audio level](assets/screens/program.png)

## 4. End the stream

When the only clip ends, the connection stays open with black video and silence. Select **Stop streaming** in the upper right, confirm and wait for **Not connected**.

![Stop streaming is available at the right of the status bar](assets/screens/stop.png)

---

[Next: Queue several clips and set start positions →](queue.md)
