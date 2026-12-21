using System.Buffers.Binary;

namespace MagPlaySid.Video;

/// <summary>
/// How far Windows' own reading of a film's moments is off, read from the film's file itself, so
/// the sound and the picture can be put back where they belong.
/// <para>
/// MP4 and MOV files say where each track really starts in an edit list: a picture with B-frames
/// starts a few frames into its own timeline, AAC and MP3 sound after the encoder's lead-in.
/// Windows does not take that off - it gives each track twice that much late, as measured against
/// films whose flashes and beeps fall together. MKV and WebM sound that starts a moment before 0 -
/// the same lead-in - Windows starts at 0. Both are put right here; other files Windows reads right.
/// </para>
/// </summary>
internal static class FilmTiming
{
    /// <summary>What to add to Windows' moments for the picture, and for each soundtrack in turn.</summary>
    public static (TimeSpan Picture, IReadOnlyList<TimeSpan> Sound) For(string path)
    {
        try
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is ".mp4" or ".m4v" or ".mov" or ".qt" or ".3gp" or ".3g2" or ".f4v")
                return Mp4(path);
            if (MkvSubtitles.Looks(path))
                return (TimeSpan.Zero, Mkv(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException or ArgumentException)
        {
        }
        return (TimeSpan.Zero, []);
    }

    private static (TimeSpan Picture, IReadOnlyList<TimeSpan> Sound) Mp4(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096);
        var picture = TimeSpan.Zero;
        var sound = new List<TimeSpan>();
        bool pictureFound = false;
        foreach (var track in Tracks(file))
        {
            if (track.TimeScale == 0)
                continue;
            var late = TimeSpan.FromSeconds(-2.0 * track.MediaTime / track.TimeScale);
            if (track.Handler == "vide" && !pictureFound)
            {
                picture = late;
                pictureFound = true;
            }
            else if (track.Handler == "soun")
                sound.Add(late);
        }
        return (picture, sound);
    }

    private record struct Track(string Handler, long TimeScale, long MediaTime);

    /// <summary>Each track's kind, its time scale and where its edit list starts it.</summary>
    private static IEnumerable<Track> Tracks(Stream file)
    {
        foreach (var (type, start, size) in Boxes(file, 0, file.Length))
        {
            if (type != "moov")
                continue;
            foreach (var (trakType, trakStart, trakSize) in Boxes(file, start, start + size))
            {
                if (trakType != "trak")
                    continue;
                string handler = "";
                long scale = 0, mediaTime = 0;
                foreach (var (part, partStart, partSize) in Boxes(file, trakStart, trakStart + trakSize))
                {
                    if (part == "edts")
                    {
                        foreach (var (e, eStart, eSize) in Boxes(file, partStart, partStart + partSize))
                        {
                            if (e == "elst")
                                mediaTime = FirstMediaTime(Read(file, eStart, eSize));
                        }
                    }
                    else if (part == "mdia")
                    {
                        foreach (var (m, mStart, mSize) in Boxes(file, partStart, partStart + partSize))
                        {
                            var bytes = m is "mdhd" or "hdlr" ? Read(file, mStart, Math.Min(mSize, 64)) : null;
                            if (m == "mdhd" && bytes is { Length: >= 24 })
                                scale = bytes[0] == 1 ? BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20)) : BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12));
                            else if (m == "hdlr" && bytes is { Length: >= 12 })
                                handler = System.Text.Encoding.ASCII.GetString(bytes, 8, 4);
                        }
                    }
                }
                yield return new Track(handler, scale, mediaTime);
            }
            yield break;
        }
    }

    /// <summary>The media time of an edit list's first edit that shows anything.</summary>
    private static long FirstMediaTime(byte[] elst)
    {
        if (elst.Length < 8)
            return 0;
        bool wide = elst[0] == 1;
        int count = (int)BinaryPrimitives.ReadUInt32BigEndian(elst.AsSpan(4));
        int entry = wide ? 20 : 12;
        for (int i = 0; i < count && 8 + ((i + 1) * entry) <= elst.Length; i++)
        {
            var at = elst.AsSpan(8 + (i * entry));
            long time = wide ? BinaryPrimitives.ReadInt64BigEndian(at[8..]) : BinaryPrimitives.ReadInt32BigEndian(at[4..]);
            if (time >= 0)
                return time;
        }
        return 0;
    }

    private static byte[] Read(Stream file, long start, long size)
    {
        var bytes = new byte[Math.Clamp(size, 0, 1 << 16)];
        file.Position = start;
        file.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>The boxes from <paramref name="from"/> to <paramref name="to"/>: each its type, where its contents start and how long they are.</summary>
    private static IEnumerable<(string Type, long Start, long Size)> Boxes(Stream file, long from, long to)
    {
        var head = new byte[16];
        long at = from;
        while (at + 8 <= to)
        {
            file.Position = at;
            file.ReadExactly(head, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            string type = System.Text.Encoding.ASCII.GetString(head, 4, 4);
            int header = 8;
            if (size == 1)
            {
                file.ReadExactly(head, 8, 8);
                size = BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(8));
                header = 16;
            }
            else if (size == 0)
                size = to - at;
            if (size < header || at + size > to)
                yield break;
            yield return (type, at + header, size - header);
            at += size;
        }
    }

    /// <summary>Each MKV soundtrack's first moment, when it is before 0: Windows starts it at 0.</summary>
    private static IReadOnlyList<TimeSpan> Mkv(string path)
    {
        var firsts = MkvSubtitles.FirstSoundTimes(path);
        return firsts.Select(t => t < 0 ? TimeSpan.FromSeconds(t) : TimeSpan.Zero).ToList();
    }
}
