using System.Text;

namespace MagSid.Playback;

/// <summary>
/// SID Factory II's song files (.sf2). One is a C64 program with the song's own driver in it, so nothing
/// needs putting in to play it: at its load address stands $1337, then blocks - an id, a size and that
/// many bytes, to an id of $FF - of which the second says where the driver's init and play are. What the
/// editor keeps for itself follows the song, where $0FFB points: chunks of an id, a version, a size and
/// that many bytes, among them the chip and machine the song is for, and its songs' names.
///
/// The driver knows one song only, that whose tracks it is pointed at: the others' lie after the first's,
/// and the editor points it at them. Here a routine put in after the file does.
/// </summary>
internal static class Sf2File
{
    private const int FileId = 0x1337, Extras = 0x0FFB;
    private const byte DriverBlock = 2, TracksBlock = 5, LastBlock = 0xFF;
    private const byte HardwareExtra = 2, SongsExtra = 5;

    public static SongFile? Read(byte[] bytes)
    {
        if (bytes.Length < 6 || Word(bytes, 2) != FileId)
            return null;
        int load = Word(bytes, 0);
        if (load < 0x0200 || load + bytes.Length - 2 > 0x10000)
            return null;
        var data = bytes[2..];
        int driver = Block(data, DriverBlock, 6);
        if (driver < 0)
            return null;
        int init = Word(data, driver), play = Word(data, driver + 4);
        bool Inside(int address) => address >= load && address < load + data.Length;
        if (!Inside(init) || !Inside(play))
            return null;
        var hardware = Extra(data, load, HardwareExtra);
        var names = Names(Extra(data, load, SongsExtra));
        if (names.Count > 1 && AddSongs(ref data, load, names.Count, init) is { } chooser)
            init = chooser;
        else
            names = [];
        return new SongFile("SID Factory II", load, data, init, play, Math.Max(1, names.Count))
        {
            SongNames = names,
            Is8580 = hardware is [1, ..],
            IsNtsc = hardware is [_, 1, ..],
        };
    }

    /// <summary>Where the bytes of a block start, that must have so many; -1 when there is none.</summary>
    private static int Block(byte[] data, byte id, int length)
    {
        for (int at = 2; at + 2 <= data.Length && data[at] != LastBlock; at += 2 + data[at + 1])
        {
            if (data[at] == id && data[at + 1] >= length && at + 2 + length <= data.Length)
                return at + 2;
        }
        return -1;
    }

    /// <summary>Puts in after the file the routine that points the driver at the tracks of the song in A, and
    /// goes on to its init, which takes the song's tempo by the same number. Null, and nothing put in, when
    /// the file does not say where the tracks are or there is no room.</summary>
    private static int? AddSongs(ref byte[] data, int load, int songs, int init)
    {
        const int ioStart = 0xD000, codeLength = 29;
        int block = Block(data, TracksBlock, 14);
        if (block < 0)
            return null;
        // Each track of a song is as long, and all of a song's lie together.
        int tracks = data[block], lows = Word(data, block + 1), highs = Word(data, block + 3), length = Word(data, block + 10), first = Word(data, block + 12);
        int place = load + data.Length, all = tracks * songs;
        if (tracks == 0 || all > 0x100 || first < load || first + (all * length) > place || place + codeLength + songs + (all * 2) > ioStart)
            return null;
        int starts = place + codeLength, low = starts + songs, high = low + all;
        byte[] code =
        [
            0xA8,                                             // TAY
            0x48,                                             // PHA
            0xBE, (byte)starts, (byte)(starts >> 8),          // LDX starts,Y
            0xA0, 0x00,                                       // LDY #0
            0xBD, (byte)low, (byte)(low >> 8),                // LDA low,X
            0x99, (byte)lows, (byte)(lows >> 8),              // STA lows,Y
            0xBD, (byte)high, (byte)(high >> 8),              // LDA high,X
            0x99, (byte)highs, (byte)(highs >> 8),            // STA highs,Y
            0xE8,                                             // INX
            0xC8,                                             // INY
            0xC0, (byte)tracks,                               // CPY #tracks
            0xD0, 0xEE,                                       // BNE to the first LDA
            0x68,                                             // PLA
            0x4C, (byte)init, (byte)(init >> 8),              // JMP init
        ];
        var addresses = Enumerable.Range(0, all).Select(track => first + (track * length)).ToList();
        data = [.. data, .. code, .. Enumerable.Range(0, songs).Select(song => (byte)(song * tracks)),
                .. addresses.Select(address => (byte)address), .. addresses.Select(address => (byte)(address >> 8))];
        return place;
    }

    private static int Word(byte[] bytes, int at) => bytes[at] | (bytes[at + 1] << 8);

    /// <summary>One of the editor's own chunks after the song; empty when the file has none.</summary>
    private static byte[] Extra(byte[] data, int load, byte id)
    {
        const int head = 5;
        int pointer = Extras - load;
        if (pointer < 0 || pointer + 2 > data.Length)
            return [];
        for (int at = Word(data, pointer) - load; at > pointer && at + head <= data.Length && data[at] != 0;)
        {
            int size = Word(data, at + 3), end = at + head + size;
            if (end > data.Length)
                return [];
            if (data[at] == id)
                return data[(at + head)..end];
            at = end;
        }
        return [];
    }

    /// <summary>The songs' names: how many there are, which one the editor had open, and then each name
    /// with its length before it.</summary>
    private static List<string> Names(byte[] songs)
    {
        var names = new List<string>();
        for (int at = 2; songs.Length > 0 && names.Count < songs[0] && at < songs.Length && at + 1 + songs[at] <= songs.Length; at += 1 + songs[at])
            names.Add(Encoding.ASCII.GetString(songs, at + 1, songs[at]));
        return names;
    }
}
