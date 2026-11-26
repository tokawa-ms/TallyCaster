using System.Buffers.Binary;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.Tests.Media;

public sealed class Mp4EditListTests
{
    [Fact]
    public void TryRead_ReadsVideoAndAudioStartOffsets()
    {
        // B frames: 2002/30000 s composition delay; AAC: 1024 priming samples at 48 kHz.
        byte[] file = Mp4(
            Box("ftyp", Ascii("isom"), U32(0)),
            Box("moov",
                Mvhd(1000),
                Trak("vide", 30000, Elst(0, (10000, 2002))),
                Trak("soun", 48000, Elst(0, (10000, 1024)))));

        Assert.Equal(MediaError.None, Read(file, out Mp4EditOffsets offsets));

        Assert.Equal(TimeSpan.FromTicks(2002L * TimeSpan.TicksPerSecond / 30000), offsets.Video);
        Assert.Equal(TimeSpan.FromTicks(1024L * TimeSpan.TicksPerSecond / 48000), offsets.Audio);
    }

    [Fact]
    public void TryRead_ReadsVersion1BoxesAndLargeSizes()
    {
        byte[] file = Mp4(Box64("moov",
            Mvhd(1000, version: 1),
            Trak("vide", 90000, Elst(1, (10000, 6006)), mdhdVersion: 1)));

        Assert.Equal(MediaError.None, Read(file, out Mp4EditOffsets offsets));

        Assert.Equal(TimeSpan.FromTicks(6006L * TimeSpan.TicksPerSecond / 90000), offsets.Video);
        Assert.Equal(TimeSpan.Zero, offsets.Audio);
    }

    [Fact]
    public void TryRead_SubtractsALeadingEmptyEdit()
    {
        // 500 ms of nothing (movie timescale), then the media from 0.1 s.
        byte[] file = Mp4(Box("moov",
            Mvhd(1000),
            Trak("vide", 30000, Elst(0, (500, -1), (10000, 3000)))));

        Assert.Equal(MediaError.None, Read(file, out Mp4EditOffsets offsets));

        Assert.Equal(TimeSpan.FromMilliseconds(100 - 500), offsets.Video);
    }

    [Fact]
    public void TryRead_RejectsMoreThanOneNonEmptyEdit()
    {
        byte[] file = Mp4(Box("moov",
            Mvhd(1000),
            Trak("vide", 30000, Elst(0, (1000, 0), (1000, 60000)))));

        Assert.Equal(MediaError.MultipleEdits, Read(file, out _));
    }

    [Fact]
    public void TryRead_IgnoresTracksOtherThanTheFirstVideoAndAudio()
    {
        byte[] file = Mp4(Box("moov",
            Mvhd(1000),
            Trak("vide", 30000, Elst(0, (1000, 1001))),
            Trak("vide", 30000, Elst(0, (1000, 0), (1000, 5))),
            Trak("text", 1000, Elst(0, (1000, 0), (1000, 5)))));

        Assert.Equal(MediaError.None, Read(file, out Mp4EditOffsets offsets));
        Assert.Equal(TimeSpan.FromTicks(1001L * TimeSpan.TicksPerSecond / 30000), offsets.Video);
    }

    [Fact]
    public void TryRead_TreatsTracksWithoutEditListAsStartingAtZero()
    {
        byte[] file = Mp4(Box("moov", Mvhd(1000), Trak("vide", 30000, edts: null), Trak("soun", 48000, edts: null)));

        Assert.Equal(MediaError.None, Read(file, out Mp4EditOffsets offsets));
        Assert.Equal(default, offsets);
    }

    [Fact]
    public void TryRead_AcceptsAFinalBoxThatRunsToTheEndOfFile()
    {
        byte[] moov = Box("moov", Mvhd(1000), Trak("vide", 30000, Elst(0, (1000, 2002))));
        BinaryPrimitives.WriteUInt32BigEndian(moov, 0);

        Assert.Equal(MediaError.None, Read(Mp4(Box("ftyp", Ascii("isom")), moov), out Mp4EditOffsets offsets));
        Assert.True(offsets.Video > TimeSpan.Zero);
    }

    [Fact]
    public void TryRead_ReportsUnsupportedContainerWithoutMovieBox()
    {
        Assert.Equal(MediaError.UnsupportedContainer, Read(Mp4(Box("ftyp", Ascii("isom")), Box("mdat", new byte[32])), out _));
        Assert.Equal(MediaError.UnsupportedContainer, Read([], out _));
    }

    [Fact]
    public void TryRead_StopsAtTruncatedBoxesWithoutThrowing()
    {
        byte[] file = Mp4(Box("moov", Mvhd(1000), Trak("vide", 30000, Elst(0, (1000, 2002)))));
        byte[] truncated = file[..^6];

        Assert.Equal(MediaError.UnsupportedContainer, Read(truncated, out _));

        byte[] oversized = (byte[])file.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(oversized, (uint)file.Length + 100);
        Assert.Equal(MediaError.UnsupportedContainer, Read(oversized, out _));
    }

    [Fact]
    public void Reconcile_UsesEditOffsetsWhenTheReaderDidNotApplyThem()
    {
        Mp4EditOffsets offsets = new(TimeSpan.FromMilliseconds(66.667), TimeSpan.FromMilliseconds(21.333));

        StreamTiming timing = Mp4EditList.Reconcile(offsets, TimeSpan.FromMilliseconds(66.667));

        Assert.Equal(offsets.Video, timing.VideoOffset);
        Assert.Equal(offsets.Audio, timing.AudioOffset);
        Assert.Equal(TimeSpan.Zero, timing.FirstVideoTime);
    }

    [Fact]
    public void Reconcile_KeepsReaderTimesWhenTheReaderAppliedTheEditList()
    {
        Mp4EditOffsets offsets = new(TimeSpan.FromMilliseconds(66.667), TimeSpan.FromMilliseconds(21.333));

        StreamTiming timing = Mp4EditList.Reconcile(offsets, TimeSpan.FromMilliseconds(1));

        Assert.Equal(new StreamTiming(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMilliseconds(1)), timing);
    }

    private static MediaError Read(byte[] file, out Mp4EditOffsets offsets)
    {
        using MemoryStream stream = new(file);
        return Mp4EditList.TryRead(stream, out offsets);
    }

    private static byte[] Mp4(params byte[][] boxes) => [.. boxes.SelectMany(b => b)];

    private static byte[] Box(string type, params byte[][] payload)
    {
        byte[] body = [.. payload.SelectMany(p => p)];
        return [.. U32((uint)(8 + body.Length)), .. Ascii(type), .. body];
    }

    private static byte[] Box64(string type, params byte[][] payload)
    {
        byte[] body = [.. payload.SelectMany(p => p)];
        return [.. U32(1), .. Ascii(type), .. U64((ulong)(16 + body.Length)), .. body];
    }

    private static byte[] Mvhd(uint timescale, int version = 0) => Box("mvhd", TimeHeader(timescale, version), new byte[80]);

    private static byte[] TimeHeader(uint timescale, int version) => version == 1
        ? [1, 0, 0, 0, .. U64(0), .. U64(0), .. U32(timescale), .. U64(0)]
        : [0, 0, 0, 0, .. U32(0), .. U32(0), .. U32(timescale), .. U32(0)];

    private static byte[] Trak(string handler, uint timescale, byte[]? edts, int mdhdVersion = 0)
    {
        byte[] mdia = Box("mdia",
            Box("mdhd", TimeHeader(timescale, mdhdVersion), new byte[4]),
            Box("hdlr", new byte[8], Ascii(handler), new byte[13]));
        return edts is null
            ? Box("trak", Box("tkhd", new byte[84]), mdia)
            : Box("trak", Box("tkhd", new byte[84]), Box("edts", edts), mdia);
    }

    private static byte[] Elst(int version, params (long Duration, long MediaTime)[] entries)
    {
        List<byte> body = [(byte)version, 0, 0, 0, .. U32((uint)entries.Length)];
        foreach ((long duration, long time) in entries)
        {
            if (version == 1)
            {
                body.AddRange(U64((ulong)duration));
                body.AddRange(U64((ulong)time));
            }
            else
            {
                body.AddRange(U32((uint)duration));
                body.AddRange(U32((uint)(int)time));
            }

            body.AddRange([0, 1, 0, 0]);
        }

        return Box("elst", [.. body]);
    }

    private static byte[] Ascii(string text) => System.Text.Encoding.ASCII.GetBytes(text);

    private static byte[] U32(uint value)
    {
        byte[] b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        return b;
    }

    private static byte[] U64(ulong value)
    {
        byte[] b = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(b, value);
        return b;
    }
}
