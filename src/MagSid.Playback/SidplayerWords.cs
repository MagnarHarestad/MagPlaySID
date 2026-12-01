using System.Text;

namespace MagSid.Playback;

/// <summary>A run of a words line in one colour, reversed or not.</summary>
/// <param name="Colour">The C64's colour, 0-15, its words set it to; -1 for the line's own.</param>
public readonly record struct WordsRun(string Text, int Colour, bool Reverse);

/// <summary>One line of a song's words, as its runs.</summary>
public sealed record WordsLine(IReadOnlyList<WordsRun> Runs)
{
    public string Text => string.Concat(Runs.Select(r => r.Text));
}

/// <summary>
/// The words of Sidplayer music - a Singalong song's .wds, beside its .mus, as the Enhanced
/// Sidplayer's book has it: the title in quotes, then a verse line for each FLG the music plays,
/// each ended by a return; colours and reverse by their PETSCII codes. Upper case is $41-$5A and
/// lower case $C1-$DA, as the Singalong screen shows them. What follows the first zero byte - a
/// credits screen some later words files carry for their own players - is left out.
/// </summary>
public sealed class SidplayerWords
{
    /// <summary>The title at the top of the words.</summary>
    public string Title { get; }

    /// <summary>The verse lines: the first is sung from the first FLG on, the second from the second.</summary>
    public IReadOnlyList<WordsLine> Lines { get; }

    private SidplayerWords(string title, IReadOnlyList<WordsLine> lines)
    {
        Title = title;
        Lines = lines;
    }

    /// <summary>A Singalong line is at most 38 characters; a longer one is not words.</summary>
    private const int MostChars = 60;

    /// <summary>The words file beside <paramref name="musicPath"/> - its .mus's, or the .mus's of its
    /// .str - whatever case its extension has; null when there is none.</summary>
    public static string? PathBeside(string musicPath)
    {
        try
        {
            string? folder = Path.GetDirectoryName(Path.GetFullPath(musicPath));
            if (folder is null || !Directory.Exists(folder))
                return null;
            string name = Path.GetFileNameWithoutExtension(musicPath);
            return Directory.EnumerateFiles(folder, name + ".*")
                .FirstOrDefault(f => Path.GetExtension(f).Equals(".wds", StringComparison.OrdinalIgnoreCase)
                                     && Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The words beside <paramref name="musicPath"/>, read; null when there are none or they
    /// cannot be read.</summary>
    public static SidplayerWords? ReadBeside(string musicPath)
    {
        if (PathBeside(musicPath) is not { } path)
            return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            return bytes.Length > 64 * 1024 ? null : Parse(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A words file's bytes, read; null when they hold no title and no lines.</summary>
    public static SidplayerWords? Parse(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        if (end >= 0)
            bytes = bytes[..end];
        var lines = new List<WordsLine>();
        foreach (var raw in Split(bytes))
            lines.Add(Line(raw));
        if (lines.Count == 0)
            return null;

        // The title: the first line, its quotes taken away.
        string title = lines[0].Text.Trim();
        int open = title.IndexOf('"'), close = title.LastIndexOf('"');
        title = open >= 0 && close > open ? title[(open + 1)..close].Trim() : title.Trim('"', ' ');
        // In capitals, as the Singalong screen's titles are - some are typed with the case turned round.
        title = title.ToUpperInvariant();
        var verses = lines.Skip(1).ToList();
        // Returns at the very end make no lines to sing.
        while (verses.Count > 0 && verses[^1].Text.Trim().Length == 0)
            verses.RemoveAt(verses.Count - 1);
        if (title.Length == 0 && verses.All(v => v.Text.Trim().Length == 0))
            return null;
        if (verses.Any(v => v.Text.Length > MostChars))
            return null;
        return new SidplayerWords(title, verses);
    }

    private static List<byte[]> Split(ReadOnlySpan<byte> bytes)
    {
        var lines = new List<byte[]>();
        while (true)
        {
            int cr = bytes.IndexOf((byte)0x0D);
            if (cr < 0)
            {
                if (bytes.Length > 0)
                    lines.Add(bytes.ToArray());
                return lines;
            }
            lines.Add(bytes[..cr].ToArray());
            bytes = bytes[(cr + 1)..];
        }
    }

    /// <summary>One line's bytes as runs of text: colours and reverse change the run, a cursor right
    /// is a space, the other control codes and the graphics characters are left out.</summary>
    private static WordsLine Line(byte[] raw)
    {
        var runs = new List<WordsRun>();
        var text = new StringBuilder();
        int colour = -1;
        bool reverse = false;
        void Flush()
        {
            if (text.Length > 0)
                runs.Add(new WordsRun(text.ToString(), colour, reverse));
            text.Clear();
        }
        foreach (byte b in raw)
        {
            if (Colours.TryGetValue(b, out int c))
            {
                Flush();
                colour = c;
            }
            else if (b == 0x12)
            {
                Flush();
                reverse = true;
            }
            else if (b == 0x92)
            {
                Flush();
                reverse = false;
            }
            else if (Char(b) is { } ch)
            {
                text.Append(ch);
            }
        }
        Flush();
        return new WordsLine(runs);
    }

    /// <summary>A byte as the Singalong screen shows it; null for a control code or a graphic.</summary>
    public static char? Char(byte b) => b switch
    {
        0x1D or 0xA0 => ' ',
        >= 0x20 and <= 0x3F => (char)b,
        0x40 => '@',
        >= 0x41 and <= 0x5A => (char)b,
        0x5B => '[',
        0x5C => '£',
        0x5D => ']',
        0x5E => '↑',
        0x5F => '←',
        >= 0xC1 and <= 0xDA => (char)(b - 0xC1 + 'a'),
        _ => null,
    };

    /// <summary>The PETSCII colour codes and the C64's colours they set.</summary>
    private static readonly Dictionary<byte, int> Colours = new()
    {
        [0x90] = 0, [0x05] = 1, [0x1C] = 2, [0x9F] = 3, [0x9C] = 4, [0x1E] = 5, [0x1F] = 6, [0x9E] = 7,
        [0x81] = 8, [0x95] = 9, [0x96] = 10, [0x97] = 11, [0x98] = 12, [0x99] = 13, [0x9A] = 14, [0x9B] = 15,
    };
}
