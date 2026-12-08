using System.Runtime.InteropServices;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.Tests.Media;

public sealed class ProgramTransportTests
{
    [Theory]
    [InlineData(17, ProgramTransport.Rewind, 7)]
    [InlineData(3, ProgramTransport.Rewind, 0)]
    [InlineData(17, ProgramTransport.FastForward, 27)]
    public void SkipTarget_MovesTenSecondsWithinTheClip(int start, ProgramTransport operation, int expected) =>
        Assert.Equal(TimeSpan.FromSeconds(expected), PlayoutSession.SkipTarget(TimeSpan.FromSeconds(start), TimeSpan.FromMinutes(1), operation));

    [NativeFact]
    public async Task Transport_PausesAndSkipsTheRealSourceWhileTheSameMuxerKeepsWriting()
    {
        string folder = Directory.CreateDirectory(Path.Combine("TestResults", $"transport-{Guid.NewGuid():N}")).FullName;
        try
        {
            string path = Path.Combine(folder, "source.mp4");
            string output = Path.Combine(folder, "program.flv");
            using (Stream clip = typeof(MediaEngine).Assembly.GetManifestResourceStream("TallyCaster.Media.Assets.selftest.mp4")!)
            using (FileStream file = File.Create(path))
            {
                clip.CopyTo(file);
            }

            MediaEngine engine = new();
            var asset = (await engine.RegisterAsync(path)).Asset!;
            var timeout = TimeSpan.FromSeconds(10);
            await using PlayoutSession session = engine.CreateFileSession(output, OutputQuality.Default);
            await session.ConnectAsync(CancellationToken.None);
            long generation = await session.TakeAsync(await engine.PrepareAsync(asset, TimeSpan.Zero, CancellationToken.None), CancellationToken.None);
            Task<bool> Control(ProgramTransport operation) => session.TransportAsync(generation, operation).WaitAsync(timeout);
            Assert.True(await Control(ProgramTransport.Pause));

            var paused = session.Status.Position;
            byte[] frozen = ReadFrame(engine.ProgramMonitor);
            long sequence = engine.ProgramMonitor.Sequence;
            await WaitFor(() => engine.ProgramMonitor.Sequence >= sequence + 12);
            Assert.Equal(frozen, ReadFrame(engine.ProgramMonitor));
            Assert.Equal(paused, session.LastSentPosition!.Position);
            Assert.Equal(-90, session.Status.AudioLevelDbfs); // Meter measures the PCM handed to the encoder.
            Assert.True(session.Status.IsPaused);

            File.SetLastWriteTimeUtc(path, asset.Stamp.LastWriteUtc.AddMinutes(1));
            var failure = await Assert.ThrowsAsync<MediaException>(() => Control(ProgramTransport.FastForward));
            Assert.Equal(MediaError.FileChanged, failure.Error);
            Assert.True(session.Status.IsPaused);
            Assert.Equal(paused, session.Status.Position);
            File.SetLastWriteTimeUtc(path, asset.Stamp.LastWriteUtc);

            Assert.True(await Control(ProgramTransport.FastForward));
            Assert.InRange(session.Status.Position.TotalSeconds, 0.70, asset.Duration.TotalSeconds);
            Assert.True(session.Status.IsPaused);
            Assert.Equal(-90, session.Status.AudioLevelDbfs);
            Assert.True(await Control(ProgramTransport.Rewind));
            Assert.InRange(session.Status.Position.TotalSeconds, 0, 0.034);
            Assert.True(session.Status.IsPaused);
            Assert.True(await Control(ProgramTransport.Play));
            await WaitFor(() => !session.Status.IsPaused && session.Status.Position.TotalSeconds >= 0.1);

            var next = await engine.PrepareAsync(asset, TimeSpan.Zero, CancellationToken.None);
            await session.TakeAsync(next, CancellationToken.None);
            Assert.False(await Control(ProgramTransport.Pause)); // Same asset, old generation.
            Assert.False(session.Status.IsPaused);
            await session.StopAsync().WaitAsync(timeout);

            int[] pts = ReadVideoTimestamps(output);
            Assert.True(pts.Length >= 17);
            Assert.All(pts.Zip(pts.Skip(1), (a, b) => b - a), delta => Assert.InRange(delta, 33, 34));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static byte[] ReadFrame(MonitorFrameSlot slot)
    {
        byte[] frame = new byte[MonitorFrameSlot.BufferSize];
        var handle = GCHandle.Alloc(frame, GCHandleType.Pinned);
        try
        {
            long sequence = 0;
            Assert.True(slot.TryCopyLatest(ref sequence, handle.AddrOfPinnedObject(), MonitorFrameSlot.Stride));
            return frame;
        }
        finally
        {
            handle.Free();
        }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private static int[] ReadVideoTimestamps(string path)
    {
        byte[] flv = File.ReadAllBytes(path);
        List<int> video = [];
        // FLV header + PreviousTagSize0, followed by tag header, payload and PreviousTagSize.
        for (int i = 13; i + 11 <= flv.Length;)
        {
            int size = (flv[i + 1] << 16) | (flv[i + 2] << 8) | flv[i + 3];
            if (flv[i] == 9 && size >= 2 && flv[i + 12] == 1) // AVC NALU (not header or trailer).
            {
                video.Add((flv[i + 7] << 24) | (flv[i + 4] << 16) | (flv[i + 5] << 8) | flv[i + 6]);
            }

            i += 11 + size + 4;
        }

        return [.. video];
    }
}
