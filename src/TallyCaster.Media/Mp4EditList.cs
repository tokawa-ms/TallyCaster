using System.Buffers.Binary;
using TallyCaster.Core;

namespace TallyCaster.Media;

/// <summary>Start offsets of the first video and first audio track, read from their MP4 edit lists.</summary>
internal readonly record struct Mp4EditOffsets(TimeSpan Video, TimeSpan Audio);

/// <summary>
/// Reads <c>moov/mvhd</c> and, per track, <c>mdia/mdhd</c>, <c>mdia/hdlr</c> and <c>edts/elst</c> to find
/// where each stream starts ("時刻の補正" in the design). This reads container boxes only; nothing is decoded.
/// </summary>
internal static class Mp4EditList
{
    private const uint Moov = 0x6D6F6F76; // 'moov'
    private const uint Mvhd = 0x6D766864; // 'mvhd'
    private const uint Trak = 0x7472616B; // 'trak'
    private const uint Mdia = 0x6D646961; // 'mdia'
    private const uint Mdhd = 0x6D646864; // 'mdhd'
    private const uint Hdlr = 0x68646C72; // 'hdlr'
    private const uint Edts = 0x65647473; // 'edts'
    private const uint Elst = 0x656C7374; // 'elst'
    private const uint Vide = 0x76696465; // 'vide'
    private const uint Soun = 0x736F756E; // 'soun'

    /// <summary>
    /// Returns <see cref="MediaError.UnsupportedContainer"/> when there is no movie box and
    /// <see cref="MediaError.MultipleEdits"/> when a used track has more than one non-empty edit.
    /// </summary>
    public static MediaError TryRead(Stream stream, out Mp4EditOffsets offsets)
    {
        offsets = default;
        Box? moov = null;
        foreach (Box box in Children(stream, 0, stream.Length))
        {
            if (box.Type == Moov)
            {
                moov = box;
                break;
            }
        }

        if (moov is not { } movie)
        {
            return MediaError.UnsupportedContainer;
        }

        uint movieTimescale = 0;
        Track? video = null;
        Track? audio = null;
        foreach (Box box in Children(stream, movie.DataStart, movie.End))
        {
            if (box.Type == Mvhd)
            {
                movieTimescale = ReadTimescale(stream, box);
            }
            else if (box.Type == Trak)
            {
                Track track = ReadTrack(stream, box);
                if (track.Handler == Vide)
                {
                    video ??= track;
                }
                else if (track.Handler == Soun)
                {
                    audio ??= track;
                }
            }
        }

        if (video is { NonEmptyEdits: > 1 } || audio is { NonEmptyEdits: > 1 })
        {
            return MediaError.MultipleEdits;
        }

        offsets = new Mp4EditOffsets(Offset(video, movieTimescale), Offset(audio, movieTimescale));
        return MediaError.None;
    }

    /// <summary>
    /// Combines the edit-list offsets with the reader times of the first decoded samples from position 0.
    /// When the first video frame already starts near zero although the edit list says it should be
    /// trimmed, the Source Reader applied the edit list itself, so the offsets are not subtracted again.
    /// </summary>
    public static StreamTiming Reconcile(Mp4EditOffsets offsets, TimeSpan firstVideoReaderTime)
    {
        long video = offsets.Video.Ticks;
        long first = firstVideoReaderTime.Ticks;
        bool appliedByReader = video > 0 && first < video / 2;
        return appliedByReader
            ? new StreamTiming(TimeSpan.Zero, TimeSpan.Zero, firstVideoReaderTime)
            : new StreamTiming(offsets.Video, offsets.Audio, TimeSpan.FromTicks(first - video));
    }

    private static TimeSpan Offset(Track? track, uint movieTimescale)
    {
        if (track is not { } t || t.MediaTime is not { } mediaTime || t.MediaTimescale == 0)
        {
            return TimeSpan.Zero;
        }

        long start = (long)((Int128)mediaTime * TimeSpan.TicksPerSecond / t.MediaTimescale);
        long empty = movieTimescale == 0 ? 0 : (long)((Int128)t.EmptyDuration * TimeSpan.TicksPerSecond / movieTimescale);
        return TimeSpan.FromTicks(start - empty);
    }

    private static Track ReadTrack(Stream stream, Box trak)
    {
        uint handler = 0;
        uint mediaTimescale = 0;
        long? mediaTime = null;
        long emptyDuration = 0;
        int nonEmpty = 0;
        Span<byte> h = stackalloc byte[12];

        foreach (Box box in Children(stream, trak.DataStart, trak.End))
        {
            if (box.Type == Mdia)
            {
                foreach (Box child in Children(stream, box.DataStart, box.End))
                {
                    if (child.Type == Mdhd)
                    {
                        mediaTimescale = ReadTimescale(stream, child);
                    }
                    else if (child.Type == Hdlr)
                    {
                        if (TryReadAt(stream, child.DataStart, child.End, h))
                        {
                            handler = BinaryPrimitives.ReadUInt32BigEndian(h[8..]);
                        }
                    }
                }
            }
            else if (box.Type == Edts)
            {
                foreach (Box child in Children(stream, box.DataStart, box.End))
                {
                    if (child.Type == Elst)
                    {
                        ReadEdits(stream, child, ref mediaTime, ref emptyDuration, ref nonEmpty);
                    }
                }
            }
        }

        return new Track(handler, mediaTimescale, mediaTime, emptyDuration, nonEmpty);
    }

    private static void ReadEdits(Stream stream, Box elst, ref long? mediaTime, ref long emptyDuration, ref int nonEmpty)
    {
        Span<byte> header = stackalloc byte[8];
        if (!TryReadAt(stream, elst.DataStart, elst.End, header))
        {
            return;
        }

        int version = header[0];
        uint count = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        int entrySize = version == 1 ? 20 : 12;
        Span<byte> entry = stackalloc byte[20];
        long position = elst.DataStart + 8;
        for (uint i = 0; i < count; i++, position += entrySize)
        {
            Span<byte> e = entry[..entrySize];
            if (!TryReadAt(stream, position, elst.End, e))
            {
                return;
            }

            long duration;
            long time;
            if (version == 1)
            {
                duration = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(e), long.MaxValue);
                time = BinaryPrimitives.ReadInt64BigEndian(e[8..]);
            }
            else
            {
                duration = BinaryPrimitives.ReadUInt32BigEndian(e);
                time = BinaryPrimitives.ReadInt32BigEndian(e[4..]);
            }

            if (time == -1)
            {
                // An empty edit delays the track only while it comes before the media.
                if (nonEmpty == 0)
                {
                    emptyDuration += duration;
                }

                continue;
            }

            nonEmpty++;
            mediaTime ??= time;
        }
    }

    /// <summary>Reads the timescale of an <c>mvhd</c> or <c>mdhd</c> box (version 0 or 1).</summary>
    private static uint ReadTimescale(Stream stream, Box box)
    {
        Span<byte> h = stackalloc byte[24];
        if (!TryReadAt(stream, box.DataStart, box.End, h[..1]))
        {
            return 0;
        }

        int offset = h[0] == 1 ? 20 : 12;
        Span<byte> value = h.Slice(offset, 4);
        return TryReadAt(stream, box.DataStart + offset, box.End, value) ? BinaryPrimitives.ReadUInt32BigEndian(value) : 0;
    }

    private static IEnumerable<Box> Children(Stream stream, long start, long end)
    {
        long position = start;
        while (TryReadBox(stream, position, end, out Box box))
        {
            yield return box;
            position = box.End;
        }
    }

    private static bool TryReadBox(Stream stream, long position, long limit, out Box box)
    {
        box = default;
        Span<byte> h = stackalloc byte[16];
        if (!TryReadAt(stream, position, limit, h[..8]))
        {
            return false;
        }

        ulong size = BinaryPrimitives.ReadUInt32BigEndian(h);
        uint type = BinaryPrimitives.ReadUInt32BigEndian(h[4..]);
        int header = 8;
        if (size == 1)
        {
            if (!TryReadAt(stream, position + 8, limit, h.Slice(8, 8)))
            {
                return false;
            }

            size = BinaryPrimitives.ReadUInt64BigEndian(h[8..]);
            header = 16;
        }
        else if (size == 0)
        {
            size = (ulong)(limit - position);
        }

        if (size < (ulong)header || size > (ulong)(limit - position))
        {
            return false;
        }

        box = new Box(type, position + header, position + (long)size);
        return true;
    }

    private static bool TryReadAt(Stream stream, long position, long limit, Span<byte> buffer)
    {
        if (position < 0 || limit - position < buffer.Length)
        {
            return false;
        }

        stream.Position = position;
        stream.ReadExactly(buffer);
        return true;
    }

    private readonly record struct Box(uint Type, long DataStart, long End);

    private sealed record Track(uint Handler, uint MediaTimescale, long? MediaTime, long EmptyDuration, int NonEmptyEdits);
}
