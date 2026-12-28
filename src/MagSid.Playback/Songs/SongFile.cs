namespace MagSid.Playback;

/// <summary>
/// A song as the editor it was made in saves it, rather than exported as a .sid: what a C64 holds from
/// <see cref="LoadAddress"/> on to play it, with its init and play as a .sid's.
/// </summary>
/// <param name="Format">The editor, as the program tells of it.</param>
/// <param name="SongNames">What each song is called, where the file says; empty where it does not.</param>
public sealed record SongFile(string Format, int LoadAddress, byte[] Data, int InitAddress, int PlayAddress, int Songs = 1)
{
    public IReadOnlyList<string> SongNames { get; init; } = [];

    /// <summary>The player, for a file that has none in it.</summary>
    public SongPlayer? Player { get; init; }

    /// <summary>Whether play is called by CIA 1's timer, not once a frame.</summary>
    public bool Timed => Player is { CallsPerFrame: > 1 };

    public bool Is8580 { get; init; }

    public bool IsNtsc { get; init; }

    /// <summary>Whether a file's name may be a song file's: SID Factory II's .sf2 - a name that sound fonts
    /// have too - or a C64 program, which can be anything. What is in it tells: <see cref="Read"/>.</summary>
    public static bool IsName(string path) =>
        path.EndsWith(".sf2", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".prg", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the file at <paramref name="path"/> is a song file, by its name and then by what is
    /// in it - of one that fits in a C64: a sound font can be of any size.</summary>
    public static bool IsAt(string path)
    {
        const int most = 0x10000 + 2;
        try
        {
            return IsName(path) && new FileInfo(path).Length <= most && Read(File.ReadAllBytes(path)) is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The song file in <paramref name="bytes"/>, a program with its load address first; null when
    /// they are something else.</summary>
    public static SongFile? Read(byte[] bytes) => Sf2File.Read(bytes) ?? Sdi(bytes) ?? SidSys(bytes);

    private static SongFile? Sdi(byte[] bytes)
    {
        if (SdiSongFile.Read(bytes) is not { } file)
            return null;
        // The player before the songs, which start on a page.
        int place = SdiSongFile.Start - SongPlayer.Length;
        var player = new SdiSongPlayer(place, file.CallsPerFrame);
        byte[] data = [.. player.Pages(), .. file.Ram.AsSpan(SdiSongFile.Start, SdiSongFile.End - SdiSongFile.Start)];
        return new SongFile("SID Duzz' It", place, data, player.InitAddress, player.PlayAddress, file.Songs) { Player = player };
    }

    private static SongFile? SidSys(byte[] bytes)
    {
        const int ramEnd = 0x10000, ioStart = 0xD000, ioEnd = 0xE000, page = 0x100;
        int load = bytes.Length < 2 ? 0 : bytes[0] | (bytes[1] << 8), end = load + bytes.Length - 2;
        if (load < 0x0200 || end > ramEnd)
            return null;
        var ram = new byte[ramEnd];
        bytes.AsSpan(2).CopyTo(ram.AsSpan(load));
        if (SidSysSong.Read(ram, load, end) is not { } song)
            return null;
        // The player before the song - and before the I/O area, for a song just above it - or, with no room
        // there, after it.
        int place = (load / page * page) - SongPlayer.Length;
        if (place + SongPlayer.Length > ioStart && place < ioEnd)
            place = ioStart - SongPlayer.Length;
        if (place < 0x0800)
            place = (end + page - 1) / page * page;
        // A file that fills the memory has room for it nowhere.
        if (place + SongPlayer.Length > ramEnd)
            return null;
        SongPlayer player = song.Version == SidSysVersion.V1_0 ? new SidSysPlayer(place, song) : new SidSysOlderPlayer(place, song);
        player.Pages().CopyTo(ram, place);
        int from = Math.Min(load, place), to = Math.Max(end, place + SongPlayer.Length);
        string format = song.Version switch { SidSysVersion.V18_4 => "SIDSys 18.4", SidSysVersion.V18_6 => "SIDSys 18.6", _ => "SIDSys 1.0" };
        return new SongFile(format, from, ram[from..to], player.InitAddress, player.PlayAddress, song.LastSong + 1) { Player = player };
    }
}
