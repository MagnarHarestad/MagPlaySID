using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using MagSid.Playback;

namespace MagPlaySid;

/// <summary>What a tune's header says of the machine it is for.</summary>
/// <param name="Model">The chip, as the header has it: 1 a 6581, 2 an 8580, 3 either, 0 not said.</param>
/// <param name="Clock">1 PAL, 2 NTSC, 3 either, 0 not said.</param>
internal readonly record struct TuneMachine(int Model, int Clock, int Sids, bool Rsid, bool Basic)
{
    public static TuneMachine Of(byte[] file, SidFile tune) => new(
        file.Length >= 0x78 && file[1] == 'S' && file[5] >= 2 ? (file[0x77] >> 4) & 3 : 0,
        tune.VideoStandard, 1 + tune.ExtraSids.Count, tune.IsRsid, tune.IsBasic);

    public ushort Packed => (ushort)(Model | (Clock << 2) | (Sids << 4) | (Rsid ? 0x100 : 0) | (Basic ? 0x200 : 0));

    public static TuneMachine From(int packed) => new(packed & 3, (packed >> 2) & 3, (packed >> 4) & 15, (packed & 0x100) != 0, (packed & 0x200) != 0);
}

/// <summary>
/// What is known of every tune in HVSC without having its file: its own title, composer and release, the
/// player it was made with, and each song's length. Made from the whole collection by tools/HvscIndex and part of the program, so all of HVSC can be searched by it with
/// nothing fetched. A tune is known by its file's MD5, as HVSC's list of lengths gives it, so one that has
/// moved within HVSC, or lies in a folder of the user's own, is still found.
///
/// The file is one Brotli stream: the counts, then each thing known in a column of its own - the texts,
/// which repeat from tune to tune, as lists they are numbered in. All numbers are little-endian.
/// </summary>
internal sealed partial class HvscIndex
{
    public const int Version = 1;

    /// <summary>The bytes of a file's MD5 a tune is known by: enough that no two of HVSC's share them.</summary>
    public const int KeyBytes = 5;

    private static readonly Lazy<HvscIndex> Shipped = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Hvsc.index")
            ?? throw new InvalidOperationException("Hvsc.index is not in the program");
        return new HvscIndex(stream);
    });

    /// <summary>The index in the program, read the first time it is asked for - some 50 ms, so not first
    /// on the window's thread: see <see cref="Warm"/>.</summary>
    public static HvscIndex Instance => Shipped.Value;

    /// <summary>The index read in the background, for when it is needed.</summary>
    public static void Warm()
    {
        if (!Shipped.IsValueCreated)
            Task.Run(() => Shipped.Value);
    }

    private readonly Dictionary<ulong, int> _byKey;
    private readonly ushort[] _machine, _start;
    private readonly int[] _author, _released, _player;
    private readonly int[] _firstSong;
    private readonly ushort[] _seconds;

    /// <summary>Every tune's title in UTF-8, one after another, tune i's from _titleAt[i] to the next's: one
    /// block, not a string for each of 61,000 tunes.</summary>
    private readonly byte[] _titles;
    private readonly int[] _titleAt;

    public HvscIndex(Stream stream)
    {
        using var reader = new BinaryReader(new BufferedStream(new BrotliStream(stream, CompressionMode.Decompress), 1 << 16), Encoding.UTF8);
        if (reader.ReadInt32() != Version)
            throw new InvalidDataException("The index of HVSC is of another version than the program");
        Count = reader.ReadInt32();
        int songs = reader.ReadInt32();
        var keys = reader.ReadBytes(Count * KeyBytes);
        _byKey = new Dictionary<ulong, int>(Count);
        for (int i = 0; i < Count; i++)
            _byKey[KeyOf(keys.AsSpan(i * KeyBytes, KeyBytes))] = i;

        string[] Texts() => Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32())).Split('\n');
        ushort[] Numbers(int count)
        {
            var bytes = reader.ReadBytes(count * 2);
            var numbers = new ushort[count];
            Buffer.BlockCopy(bytes, 0, numbers, 0, bytes.Length);
            return numbers;
        }

        Authors = Texts();
        Releases = Texts();
        Players = Texts();
        _titles = reader.ReadBytes(reader.ReadInt32());
        _titleAt = new int[Count + 1];
        for (int i = 1, at = 0; i < Count; i++)
            _titleAt[i] = at += _titles.AsSpan(at).IndexOf((byte)'\n') + 1;
        _titleAt[Count] = _titles.Length + 1;

        _author = Array.ConvertAll(Numbers(Count), n => (int)n);
        _released = Array.ConvertAll(Numbers(Count), n => (int)n);
        _player = Array.ConvertAll(Numbers(Count), n => (int)n);
        _machine = Numbers(Count);
        _start = Numbers(Count);
        var counts = Numbers(Count);
        _firstSong = new int[Count + 1];
        for (int i = 0; i < Count; i++)
            _firstSong[i + 1] = _firstSong[i] + counts[i];
        _seconds = Numbers(songs);
        Years = [.. Releases.Select(ReleaseYear.Of)];
    }

    private HvscIndex(HvscIndex known, IReadOnlyList<UnknownTune> added)
    {
        // The names of the tunes added numbered on after those there are, each new one once.
        static (string[] All, int[] Numbers) Numbered(string[] names, IEnumerable<string> more)
        {
            var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < names.Length; i++)
                numbers.TryAdd(names[i], i);
            var all = names.ToList();
            var column = new List<int>();
            foreach (string name in more)
            {
                if (!numbers.TryGetValue(name, out int number))
                {
                    numbers[name] = number = all.Count;
                    all.Add(name);
                }
                column.Add(number);
            }
            return ([.. all], [.. column]);
        }

        Count = known.Count + added.Count;
        _byKey = new Dictionary<ulong, int>(known._byKey);
        for (int i = 0; i < added.Count; i++)
            _byKey[KeyOf(Convert.FromHexString(added[i].Md5))] = known.Count + i;
        (Authors, var authors) = Numbered(known.Authors, added.Select(t => t.Author));
        (Releases, var releases) = Numbered(known.Releases, added.Select(t => t.Released));
        (Players, var players) = Numbered(known.Players, added.Select(t => t.Player));
        _author = [.. known._author, .. authors];
        _released = [.. known._released, .. releases];
        _player = [.. known._player, .. players];
        _titles = [.. known._titles, .. Encoding.UTF8.GetBytes(string.Concat(added.Select(t => "\n" + t.Title.Replace('\n', ' '))))];
        _titleAt = new int[Count + 1];
        known._titleAt.CopyTo(_titleAt, 0);
        for (int i = 0; i < added.Count; i++)
            _titleAt[known.Count + i + 1] = _titleAt[known.Count + i] + Encoding.UTF8.GetByteCount(added[i].Title) + 1;
        _machine = [.. known._machine, .. added.Select(t => t.Machine.Packed)];
        _start = [.. known._start, .. added.Select(t => (ushort)Math.Clamp(t.StartSong, 1, Math.Max(1, t.Seconds.Length)))];
        _firstSong = new int[Count + 1];
        known._firstSong.CopyTo(_firstSong, 0);
        for (int i = 0; i < added.Count; i++)
            _firstSong[known.Count + i + 1] = _firstSong[known.Count + i] + added[i].Seconds.Length;
        _seconds = [.. known._seconds, .. added.SelectMany(t => t.Seconds).Select(s => (ushort)Math.Min(s, ushort.MaxValue))];
        Years = [.. Releases.Select(ReleaseYear.Of)];
    }

    /// <summary>This index and the tunes <paramref name="added"/>, read from their files.</summary>
    public HvscIndex With(IReadOnlyList<UnknownTune> added) => new(this, added);

    /// <summary>How many tunes it holds.</summary>
    public int Count { get; }

    /// <summary>Every composer, release and music player there is, each once; tunes have them by number.</summary>
    public string[] Authors { get; }

    public string[] Releases { get; }

    public string[] Players { get; }

    /// <summary>The year each of <see cref="Releases"/> gives.</summary>
    public ReleaseYear[] Years { get; }

    /// <summary>The number of the tune whose file has the MD5 <paramref name="md5"/>, in hexadecimal; -1 for
    /// one not in the index.</summary>
    public int Find(ReadOnlySpan<char> md5) =>
        md5.Length >= KeyBytes * 2
        && ulong.TryParse(md5[..(KeyBytes * 2)], System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out ulong key)
        && _byKey.TryGetValue(key, out int tune) ? tune : -1;

    public string Title(int tune) => Encoding.UTF8.GetString(TitleBytes(tune));

    /// <summary>Its title in UTF-8, with no string made of it.</summary>
    public ReadOnlySpan<byte> TitleBytes(int tune) => _titles.AsSpan(_titleAt[tune], _titleAt[tune + 1] - 1 - _titleAt[tune]);

    public int Author(int tune) => _author[tune];

    public int Release(int tune) => _released[tune];

    public int Player(int tune) => _player[tune];

    public TuneMachine Machine(int tune) => TuneMachine.From(_machine[tune]);

    public int Songs(int tune) => _firstSong[tune + 1] - _firstSong[tune];

    /// <summary>The song the tune starts with, from 1.</summary>
    public int StartSong(int tune) => _start[tune];

    /// <summary>How long the tune's song number <paramref name="song"/>, from 1, is.</summary>
    public int Seconds(int tune, int song) => _seconds[_firstSong[tune] + song - 1];

    /// <summary>The first bytes of an MD5 as a number.</summary>
    public static ulong KeyOf(ReadOnlySpan<byte> md5)
    {
        ulong key = 0;
        for (int i = 0; i < KeyBytes; i++)
            key = (key << 8) | md5[i];
        return key;
    }
}

/// <summary>The year a tune came out: one year, or - "198?" - somewhere from one to another. None is 0.</summary>
internal readonly partial record struct ReleaseYear(int From, int To)
{
    [GeneratedRegex(@"\b((?:19|20)\d\d)\b|\b((?:19|20)\d)\?")]
    private static partial Regex YearIn();

    public bool Known => From > 0;

    /// <summary>As it is written: "1985", or "1980s" where only the decade is known; nothing for none.</summary>
    public string Shown => !Known ? "" : From == To ? $"{From}" : $"{From}s";

    /// <summary>The year in a header's released text - "1985 Elite" - or its decade: "199?" is as near as
    /// some are known.</summary>
    public static ReleaseYear Of(string released) => Of(released, out _);

    /// <summary>The same, and in <paramref name="who"/> who released it: the text without the year.</summary>
    public static ReleaseYear Of(string released, out string who)
    {
        var year = YearIn().Match(released);
        who = (year.Success ? released.Remove(year.Index, year.Length) : released).Trim(' ', '?', '-', ',', '.');
        if (!year.Success)
            return default;
        if (year.Groups[1].Success)
            return new(int.Parse(year.Groups[1].Value), int.Parse(year.Groups[1].Value));
        int decade = int.Parse(year.Groups[2].Value) * 10;
        return new(decade, decade + 9);
    }
}

/// <summary>A tune that is not in the index - of an HVSC newer than the program - as its file has it.</summary>
/// <param name="Seconds">How long each of its songs is.</param>
internal sealed record UnknownTune(string Md5, string Title, string Author, string Released, string Player, TuneMachine Machine, int StartSong, int[] Seconds);
