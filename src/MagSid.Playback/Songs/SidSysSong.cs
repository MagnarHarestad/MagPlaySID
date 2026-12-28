namespace MagSid.Playback;

/// <summary>Which of SIDSys's players a song was made with. They differ in what they make of the same song.</summary>
internal enum SidSysVersion { V18_4, V18_6, V1_0 }

/// <summary>
/// A song of SIDSys, Geir Tjelta's and Moz(ic)art's editor from around 1990, as it was saved to be linked
/// with a player: only the song's data, where it is to lie. It starts with its last song's number, how
/// many sounds it has, and where its tables are - each address after a byte that says how far there is
/// between the table's columns - and the tables follow the sequences with nothing between them.
/// </summary>
/// <param name="LastSong">The last song's number, counted from 0.</param>
/// <param name="SoundCount">How many sounds: the length of each of their columns.</param>
/// <param name="GlideCount">How many glide speeds, likewise.</param>
internal sealed record SidSysSong(SidSysVersion Version, int LastSong, int SoundCount, int GlideCount,
    int Sounds, int Glides, int Filters, int Waves, int Songs, int Sequences)
{
    /// <summary>Bytes a song has in the table of them.</summary>
    public const int SongLength = 8;

    private const int HeaderLength = 19, Columns = 16, OlderColumns = 9;

    /// <summary>The song that lies at <paramref name="at"/> up to <paramref name="end"/>; null when it is
    /// something else that does.</summary>
    public static SidSysSong? Read(byte[] ram, int at, int end)
    {
        if (end - at < HeaderLength)
            return null;
        int Word(int address) => ram[address] | (ram[address + 1] << 8);
        // From the third byte on, addresses with a distance before each but the first.
        int Table(int number) => Word(at + 2 + (number * 3));
        int Between(int number) => ram[at + 1 + (number * 3)];

        var song = new SidSysSong(SidSysVersion.V1_0, ram[at], ram[at + 1], Between(1), Table(0), Table(1), Table(2), Table(3), Table(4), Table(5));
        bool looks = song.SoundCount > 0 && Between(2) == 1 && Between(3) == 1 && Between(4) == 0 && Between(5) == 1
            && at + HeaderLength <= song.Sequences && song.Sequences < song.Songs
            // The first sequence follows the header: in a damaged file it can be said to be anywhere.
            && Word(song.Sequences) == at + HeaderLength
            && song.Songs + ((song.LastSong + 1) * SongLength) == song.Sounds
            && song.Glides <= song.Waves && song.Waves <= song.Filters && song.Filters <= end;
        if (!looks)
            return null;
        if (song.Sounds + (song.SoundCount * Columns) + 1 == song.Glides)
            return song;
        return song.Sounds + (song.SoundCount * OlderColumns) == song.Glides ? song with { Version = song.Older(ram) } : null;
    }

    /// <summary>
    /// Which of the older players the song is for. Nothing in it says so, but its sounds do: 18.4's vibratos
    /// have four depths and are at most five frames wide, and one without a width is none, while 18.6's have
    /// eight, are as wide as one likes, and without a width go up and down every other frame; and only 18.6
    /// has a sound let go at once. A song with nothing of that is taken for 18.4's, as nearly all such are.
    /// </summary>
    private SidSysVersion Older(byte[] ram)
    {
        const int widest = 5, atOnce = 0x0E;
        // Not the first sound, which stands for none and has anything in it.
        for (int sound = 1; sound < SoundCount; sound++)
        {
            byte vibrato = ram[Sounds + ((int)SidSysOlderPlayer.Sound.Vibrato * SoundCount) + sound];
            int depth = (vibrato >> 4) & 7, width = vibrato & 0x0F;
            if (depth > 3 || width > widest || (depth > 0 && width == 0))
                return SidSysVersion.V18_6;
            if ((ram[Sounds + ((int)SidSysOlderPlayer.Sound.FilterAndGate * SoundCount) + sound] & 0x0F) == atOnce)
                return SidSysVersion.V18_6;
        }
        return SidSysVersion.V18_4;
    }
}
