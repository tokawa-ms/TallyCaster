# Destination and quality

Set the destination, output quality and emergency still **before going live**. To change these while connecting or streaming, choose **Stop streaming** first.

## Enter the Teams connection details

![Streaming settings showing the server ingest URL above the stream key](assets/screens/destination.png)

1. Check that the organizer has enabled RTMP-In. Get the **Server ingest URL** and **Stream key** from the same meeting.
2. In **Streaming settings**, paste each value into its own field. Do not append the key to the URL.
3. Select **Apply**. Repeat this after editing either field. Applying checks the format. The connection starts when you select **Take** or at the [scheduled time](live.md).

The URL and key are discarded when you close TallyCaster. Enter them again next time. Keep real values out of screenshots, screen shares and support requests.

> Use the `rtmps://` address supplied by Teams. A plain `rtmp://` connection sends the key, video and audio without encryption and requires confirmation. Do not edit the scheme to work around a connection failure.

## Match quality to upload capacity

Start with **2,000 kbps** for video and **128 kbps** for audio. Allow twice the total bitrate for upload bandwidth. At the defaults that is `(2,000 + 128) × 2 = 4,256 kbps` or more.

![Output quality, estimated upload bandwidth and emergency still image settings](assets/screens/quality.png)

If bandwidth is limited, reduce the video bitrate and test the same clip. Settings of 1,000 kbps or less work best for slides and low-motion material. Fast motion can push the measured rate above the selected value. Changes apply to the next connection.

## Prepare for a break

Under **Emergency still image**, choose **Choose image…** and select a JPG, PNG or BMP. Selecting a file does not send it. See [Pause, stills and fades](controls.md) for how to show it on air.

---

[Next: Clips and playout queue →](queue.md)
