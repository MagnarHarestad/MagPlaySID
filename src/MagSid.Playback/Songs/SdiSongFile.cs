namespace MagSid.Playback;

/// <summary>
/// A file of songs as SID Duzz' It's editor saves them, versions 2.0 and 2.1: a .prg from $3000 with the
/// editor's memory for the songs, $3000-$CFFF and $E000-$EDFF, packed. Every table has its place there,
/// the same in every file. It holds up to 32 songs that share their sounds.
/// </summary>
public static class SdiSongFile
{
    public const int Start = 0x3000, End = 0xEE00;

    /// <summary>The voices' tracks, eight pages each, their songs one after the other; the last is the
    /// conductor's, with the song's tempo, filter and transpose rather than notes.</summary>
    public const int Tracks = 0x3000, TrackLength = 0x800, Voices = 4;

    /// <summary>For each song, a bit for every voice that plays.</summary>
    public const int VoicesOn = 0xED20;

    /// <summary>How many times a frame the player is called.</summary>
    private const int Calls = 0xE970;

    private const int IoFrom = 0xD000, IoTo = 0xE000, MostSongs = 32;
    private const byte Packed = 0x7F;

    /// <summary>The transpose that is none, and a track's stop and its jump, which is any above it.</summary>
    private const byte NoTranspose = 0xA0, Stop = 0xF7;

    /// <summary>Its memory, a C64's whole, and how many songs are in it.</summary>
    public sealed record Unpacked(byte[] Ram, int Songs)
    {
        public int CallsPerFrame => Math.Clamp((int)Ram[Calls], 1, 16);
    }

    /// <summary>The songs in <paramref name="prg"/>; null when it is another kind of file.</summary>
    public static Unpacked? Read(byte[] prg)
    {
        if (prg.Length < 3 || (prg[0] | (prg[1] << 8)) != Start || Unpack(prg.AsSpan(2)) is not { } ram)
            return null;
        int songs = 0;
        for (int song = 0; song < MostSongs && TracksOf(ram, song) is { } tracks; song++)
        {
            if (song == 0 || Enumerable.Range(0, Voices).Any(voice => Plays(ram, song, voice, tracks[voice])))
                songs = song + 1;
        }
        return songs == 0 ? null : new Unpacked(ram, songs);
    }

    /// <summary>Where each voice's track starts for <paramref name="song"/>, counted from 0: after the
    /// songs before it. Null when there is no such song.</summary>
    public static int[]? TracksOf(byte[] ram, int song)
    {
        var tracks = new int[Voices];
        for (int voice = 0; voice < Voices; voice++)
        {
            int at = Tracks + (voice * TrackLength), limit = at + TrackLength;
            for (int before = 0; before < song; before++)
            {
                if (EndOf(ram, at, limit) is not { } end)
                    return null;
                at = end + 2;
            }
            if (EndOf(ram, at, limit) is null)
                return null;
            tracks[voice] = at;
        }
        return tracks;
    }

    /// <summary>Where the track from <paramref name="start"/> has its stop or jump, after pairs of a
    /// transpose and a sequence; null when it is no track: no transpose where one always is, no end
    /// before <paramref name="limit"/>, or a jump to where the song is not.</summary>
    private static int? EndOf(byte[] ram, int start, int limit)
    {
        int at = start;
        for (; at < limit && ram[at] < Stop; at += 2)
        {
            if (ram[at] < 0x80)
                return null;
        }
        bool found = at < limit && (at == start || ram[at] == Stop || start + (((ram[at] & 7) << 8) | ram[at + 1]) < at);
        return found ? at : null;
    }

    /// <summary>Whether a voice has anything written for the song: the editor fills those that were never
    /// written with sequence 0 round and round, or with nothing at all.</summary>
    private static bool Plays(byte[] ram, int song, int voice, int track)
    {
        if ((ram[VoicesOn + song] & (voice == Voices - 1 ? 0x80 : 1 << voice)) == 0)
            return false;
        int pairs = (EndOf(ram, track, Tracks + ((voice + 1) * TrackLength))!.Value - track) / 2;
        return pairs > 1 || (pairs == 1 && (ram[track] != NoTranspose || ram[track + 1] != 0 || ram[track + 2] == Stop));
    }

    /// <summary>
    /// The editor's memory out of what follows the load address, which is read from its end: a byte
    /// stands for itself, but $7F after a 1 for a $7F, and after another number for that many (0: 256)
    /// of the byte before it. Null when what comes out is not just the memory there is.
    /// </summary>
    private static byte[]? Unpack(ReadOnlySpan<byte> packed)
    {
        var ram = new byte[0x10000];
        int from = packed.Length, to = End;
        while (from > 0)
        {
            byte value = packed[--from];
            int times = 1;
            if (value == Packed)
            {
                if (from < 1)
                    return null;
                times = packed[--from];
                if (times != 1)
                {
                    if (from < 1)
                        return null;
                    value = packed[--from];
                    times = times == 0 ? 0x100 : times;
                }
            }
            for (; times > 0; times--)
            {
                if (to == Start)
                    return null;
                to = to == IoTo ? IoFrom : to;
                ram[--to] = value;
            }
        }
        return to == Start ? ram : null;
    }
}
