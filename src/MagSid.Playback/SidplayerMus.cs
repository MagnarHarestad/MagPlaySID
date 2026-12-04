using System.Reflection;
using System.Text;

namespace MagSid.Playback;

/// <summary>
/// Compute!'s Sidplayer music - the .mus files of Compute!'s Gazette and the Compute's Gazette SID
/// Collection (CGSC), with a .str beside one for voices 4-6 of a stereo tune - made playable as a
/// .sid is, the way libsidplayfp plays them: the file at $0900, load address and all, and Craig
/// Chamberlain's player, as libsidplayfp carries it (Sidplayer/player1.bin, player2.bin - the text
/// segments of its sidplayer1.a65 and sidplayer2.a65), at $E000, told where the music is. A stereo
/// tune's .str follows the .mus in memory, played by the second player at $F000 on a second SID at
/// $D500. Init sets CIA 1's timer for the tempo; play is called on it.
///
/// A .mus is its load address, the lengths of its three voices' data, the data - each voice ending
/// with HLT, $01 $4F - and up to five lines of words in PETSCII ended by a 0. A .mus and its .str
/// may come one after the other in one stream, as libsidplayfp takes them too.
/// </summary>
public static class SidplayerMus
{
    /// <summary>Where the music goes, load address and all.</summary>
    public const int DataAddress = 0x0900;

    /// <summary>Where the second SID is, for a .mus with a .str.</summary>
    public const int SecondSid = 0xD500;

    /// <summary>The players: their load address, then their code.</summary>
    private static readonly byte[] Player1 = Load("MagSid.Playback.Sidplayer.player1.bin");
    private static readonly byte[] Player2 = Load("MagSid.Playback.Sidplayer.player2.bin");

    private static byte[] Load(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} is missing from MagSid.Playback.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static int PlayerAddress(byte[] player) => player[0] | (player[1] << 8);

    /// <summary>Where the players keep the value of the music's last FLG command - the byte after
    /// each one's start, as the Enhanced Sidplayer's FL - which times a song's words (.wds): the
    /// first player's and the second's, for a stereo tune.</summary>
    public static (int First, int Second) FlagAddresses => (PlayerAddress(Player1) + 1, PlayerAddress(Player2) + 1);

    /// <summary>A Sidplayer tune ready to play: memory from <see cref="DataAddress"/> on, the players
    /// in it; the words of the .mus, then of its .str.</summary>
    public sealed record Tune(byte[] Image, int InitAddress, int PlayAddress, bool Stereo, IReadOnlyList<string> Words);

    /// <summary>Whether a file's name says it is Sidplayer music: .mus, or a .str's voices 4-6.</summary>
    public static bool IsName(string path) =>
        path.EndsWith(".mus", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".str", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="bytes"/> are Sidplayer music, by their lengths and HLTs.</summary>
    public static bool Looks(byte[] bytes) => !IsSidHeader(bytes) && Detect(bytes, 0, out _);

    private static bool IsSidHeader(byte[] bytes) => bytes.Length >= 4 && bytes[1] == 'S' && bytes[2] == 'I' && bytes[3] == 'D';

    /// <summary>libsidplayfp's detect: the three voices' data - by the lengths at +2, +4 and +6 -
    /// within the bytes from <paramref name="from"/>, each ending with HLT; where the words start.</summary>
    private static bool Detect(byte[] bytes, int from, out int words)
    {
        words = 0;
        if (bytes.Length - from < 8)
            return false;
        int Length(int at) => bytes[from + at] | (bytes[from + at + 1] << 8);
        int voice1 = 8 + Length(2), voice2 = voice1 + Length(4), voice3 = voice2 + Length(6);
        if (Length(2) < 2 || Length(4) < 2 || Length(6) < 2 || voice3 > bytes.Length - from)
            return false;
        bool Halts(int end) => bytes[from + end - 2] == 0x01 && bytes[from + end - 1] == 0x4F;
        words = voice3;
        return Halts(voice1) && Halts(voice2) && Halts(voice3);
    }

    /// <summary>
    /// The file at <paramref name="path"/> as a tune plays it: a .sid as it is; Sidplayer music with
    /// its other half - a .mus's .str beside it, or a .str's .mus - after it, as one stream.
    /// </summary>
    public static byte[] ReadFile(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (!IsName(path) || !Looks(bytes))
            return bytes;
        bool isStr = path.EndsWith(".str", StringComparison.OrdinalIgnoreCase);
        if (Partner(path, isStr ? ".mus" : ".str") is not { } other)
            return bytes;
        byte[] second;
        try
        {
            second = File.ReadAllBytes(other);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return bytes;
        }
        if (!Looks(second))
            return bytes;
        // A .mus that already carries its .str is left as it is. Otherwise the .str follows the
        // .mus's words and the 0 that ends them - put there for words that run to the end of the
        // file without one, as the format allows - so that the .str is found where it starts.
        var (mus, str) = isStr ? (second, bytes) : (bytes, second);
        Detect(mus, 0, out int words);
        if (AfterWords(mus, words) is not { } end)
            return [.. mus, 0, .. str];
        if (end < mus.Length && Detect(mus, end, out _))
            return mus;
        return [.. mus.AsSpan(0, end), .. str];
    }

    /// <summary>The file beside <paramref name="path"/> with its name and <paramref name="extension"/>,
    /// in any case: null when there is none.</summary>
    public static string? Partner(string path, string extension)
    {
        string? folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (folder is null || !Directory.Exists(folder))
            return null;
        string wanted = Path.GetFileNameWithoutExtension(path) + extension;
        try
        {
            return Directory.EnumerateFiles(folder, Path.GetFileNameWithoutExtension(path) + ".*")
                .FirstOrDefault(file => string.Equals(Path.GetFileName(file), wanted, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Just past the 0 that ends the words from <paramref name="words"/>; null when it is not there.</summary>
    private static int? AfterWords(byte[] bytes, int words)
    {
        int end = Array.IndexOf(bytes, (byte)0, words);
        return end < 0 ? null : end + 1;
    }

    /// <summary>
    /// <paramref name="bytes"/> - a .mus, or a .mus and its .str one after the other - with the players
    /// put in: what a C64 holds from <see cref="DataAddress"/> on to play it.
    /// </summary>
    public static Tune Build(byte[] bytes)
    {
        if (!Detect(bytes, 0, out int words))
            throw new SidPlaybackException("Not Sidplayer music: its three voices do not each end with HLT where its lengths say.");

        var lines = new List<string>();
        int musLength = bytes.Length;
        int at = ReadWords(bytes, words, lines);
        lines = [.. lines.Take(MostLines)];
        bool stereo = false;
        if (at < bytes.Length && Detect(bytes, at, out int words2))
        {
            musLength = at;
            stereo = true;
            var strLines = new List<string>();
            ReadWords(bytes, at + words2, strLines);
            lines.AddRange(strLines.Take(MostLines));
        }
        // Lines that were only graphics - a frame's top and bottom - or nothing say nothing.
        lines.RemoveAll(line => line.Length == 0);

        byte[] player = stereo ? Player2 : Player1;
        int end = PlayerAddress(player) + player.Length - 2;
        if (DataAddress + bytes.Length > PlayerAddress(Player1))
            throw new SidPlaybackException($"The music is {bytes.Length:N0} bytes - more than fits below Sidplayer's player at ${PlayerAddress(Player1):X4}.");

        var image = new byte[end - DataAddress];
        bytes.CopyTo(image, 0);
        Install(image, Player1, DataAddress + 2);
        if (stereo)
            Install(image, Player2, DataAddress + musLength + 2);
        return new Tune(image, stereo ? 0xFC90 : 0xEC60, stereo ? 0xFC96 : 0xEC80, stereo, lines);
    }

    /// <summary>A player into the image, told where its music's voice lengths are - the operands of
    /// its init's LDX and LDY, as libsidplayfp patches them.</summary>
    private static void Install(byte[] image, byte[] player, int music)
    {
        int at = PlayerAddress(player) - DataAddress;
        player.AsSpan(2).CopyTo(image.AsSpan(at));
        image[at + 0xC6E] = (byte)music;
        image[at + 0xC70] = (byte)(music >> 8);
    }

    /// <summary>Where the words are: the .mus's, then its .str's, each from where they start to
    /// the end of the bytes.</summary>
    internal static IEnumerable<(int From, bool Str)> WordsAt(byte[] bytes)
    {
        if (!Detect(bytes, 0, out int words))
            yield break;
        yield return (words, false);
        if (AfterWords(bytes, words) is { } at && at < bytes.Length && Detect(bytes, at, out int words2))
            yield return (at + words2, true);
    }

    /// <summary>The most lines of words a file has: Sidplayer's five - past them, a file whose words
    /// do not end with a 0 runs on into whatever follows.</summary>
    private const int MostLines = 5;

    /// <summary>The words from <paramref name="from"/> as lines into <paramref name="lines"/>, up to
    /// the 0 that ends them; just past it.</summary>
    private static int ReadWords(byte[] bytes, int from, List<string> lines)
    {
        var line = new StringBuilder();
        int at = from;
        for (; at < bytes.Length && bytes[at] != 0; at++)
        {
            byte b = bytes[at];
            if (b == 0x0D)
            {
                lines.Add(line.ToString().Trim());
                line.Clear();
            }
            else if (Petscii(b) is { } c)
                line.Append(c);
        }
        if (line.Length > 0)
            lines.Add(line.ToString().Trim());
        return at + 1;
    }

    /// <summary>A PETSCII character as the C64 shows it in its first character set - capitals and
    /// signs; null for colours, cursor moves and graphics - $C1-$DA too, the shifted letters, which
    /// that set draws as graphics: the frames and lines many tunes draw around their words.</summary>
    private static char? Petscii(byte b) => b switch
    {
        0x5C => '£',
        0x5E => '↑',
        0x5F => '←',
        >= 0x20 and <= 0x5D => (char)b,
        0xA0 => ' ',
        _ => null,
    };
}
