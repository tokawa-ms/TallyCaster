# Clips and playout queue

The media pool lists the files you can use. The playout queue lists what will go on air next, in order. In this example, queue the opening, talk and closing, then skip the first five seconds of the talk.

## Arrange the clips

1. In the bottom right of **Dashboard**, choose **Add files…** or drag MP4 files from File Explorer into the media pool.
2. When the status is **Available**, double-click the opening, talk and closing in that order. Selecting a clip and choosing **Add to queue** also appends one entry.
3. Select a queue entry and use **Move up** or **Move down** to change the order. Choose **Remove** in the queue to remove an entry.

![Media pool with the opening, talk and closing clips](assets/screens/pool.png)

To play the same break video twice, add it to the queue twice. Each occurrence has its own start position.

**Actual duration** is the time from each entry's start position to the end. **Program length** below the queue sums the remaining entries. If a duration cannot be determined, the total is shown as `—`.

While streaming, the counter next to the language selector shows the position, program length and remaining time, including the portion already sent. An early cut removes the unsent portion from the total. Time spent holding on black is not included.

## Edit a later entry

Right-click `02_Talk.mp4` in the queue and select **Change start position…**. You do not need to move it to the top.

![The context menu on the second row of the playout queue](assets/screens/context.png)

Check the filename and duration. Enter `0:05` in **Start position (m:ss)** and select **Apply**.

![The start position dialog for a 90-second talk with 0:05 entered](assets/screens/start.png)

Only the second row changes to `0:05.000`. The media pool shows a thumbnail near the beginning of the file. Queue thumbnails show each entry's start frame. A static title card can look identical at different times.

![The second entry starts at five seconds. The opening and closing still start at zero.](assets/screens/queue.png)

> Use a colon and two digits for seconds, from `00` to `59`. Five seconds is `0:05`; 90 seconds is `1:30`. The start must be before the end. For a 90-second clip, the last whole second you can enter is `1:29`.

## Set the first entry from the preview

Once the opening goes on air, the talk moves to **Cue**. You can adjust its start in either of two ways:

- **By picture:** Use **Play** or drag the slider. Pause at the desired frame and choose **Start from this position**. Moving the slider alone does not change the saved start.
- **By time:** Enter a time in **Start position (m:ss)** and choose **Set**.

![Cue shows the talk ready to send from five seconds](assets/screens/preview.png)

Check the time next to **Ready to send from**. Previewing does not affect the current program. If automatic playout takes the entry while you are editing it, your change is not applied to another row.

---

[Next: Save the running order and start positions →](show.md)
