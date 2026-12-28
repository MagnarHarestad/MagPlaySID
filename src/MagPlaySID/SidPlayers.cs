using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using MagSid.Playback;

namespace MagPlaySid;

/// <summary>A music player - the editor or routine a .sid was made with - as SIDId names it, and what
/// HVSC's crew say of it.</summary>
/// <param name="Id">Its name in SIDId's signatures: GoatTracker_V2.x; a variant's in brackets.</param>
internal sealed record SidPlayer(string Id, string Name, string? Author, string? Released, string? Reference, string? Comment)
{
    /// <summary>The name to show: SIDId's, its underscores as spaces, its brackets gone.</summary>
    public string Shown => Shorten(Id);

    internal static string Shorten(string id) => id.Trim('(', ')').Replace('_', ' ');
}

/// <summary>
/// Which music player a .sid was made with, found as SIDId finds it (https://github.com/cadaver/sidid,
/// by Cadaver, signatures by Ian Coog, Ice00, Ninja, Yodelking, Wilfred/HVSC, Prof. Chaos, Toddler-Boy
/// and others): each player's signatures - byte runs, ?? for any byte, AND for any run of bytes - looked
/// for through the whole file, header and all, in the order the signature file gives them. The first
/// player one of whose signatures is found is the tune's, as SIDId names it without -m. Its variant -
/// a bracketed name after it, as (GT_V2.x_2SID) after GoatTracker_V2.x - is told too, when one is found.
/// </summary>
internal static class SidPlayers
{
    private const int End = -1, Any = -2, And = -3;

    private sealed record Entry(string Id, List<int[]> Signatures);

    private static readonly Lazy<List<Entry>> Entries = new(() => ReadSignatures(Resource("sidid.cfg")));
    private static readonly Lazy<Dictionary<string, SidPlayer>> About = new(() => ReadAbout(Resource("sidid.nfo")));

    /// <summary>The player of a song as its editor saves it, which has none to find: the editor's.</summary>
    private static readonly Dictionary<string, string> Editors = new()
    {
        ["SID Factory II"] = "SidFactory_II/Laxity",
        ["SID Duzz' It"] = "Geir_Tjelta/SIDDuzz'It",
        ["SIDSys 1.0"] = "Geir_Tjelta/SIDSys_1.0",
        ["SIDSys 18.4"] = "Geir_Tjelta/SIDSys18.4",
        ["SIDSys 18.6"] = "Geir_Tjelta/SIDSys18.6",
    };

    /// <summary>The player of <paramref name="file"/>, read from <paramref name="bytes"/>, as the other
    /// <see cref="Identify(byte[])"/> tells it - of any tune that is played on a SID.</summary>
    public static (SidPlayer? Player, SidPlayer? Variant) Identify(SidFile file, byte[] bytes)
    {
        if (file.SongFile is { } song)
            return (Editors.TryGetValue(song.Format, out var id) ? Describe(id) : null, null);
        // Sidplayer music is found by its player, which is put in with it, not in its file.
        return Identify(file.IsSidplayer ? file.Data : bytes);
    }

    /// <summary>The player <paramref name="file"/> - a whole .sid, its header too - was made with, and
    /// its variant when one is found after it; nulls when no signature is found.</summary>
    public static (SidPlayer? Player, SidPlayer? Variant) Identify(byte[] file)
    {
        var entries = Entries.Value;
        for (int i = 0; i < entries.Count; i++)
        {
            if (!Matches(entries[i], file))
                continue;
            SidPlayer? variant = null;
            if (!entries[i].Id.StartsWith('('))
            {
                for (int j = i + 1; j < entries.Count && entries[j].Id.StartsWith('('); j++)
                {
                    if (Matches(entries[j], file))
                    {
                        variant = Describe(entries[j].Id);
                        break;
                    }
                }
            }
            return (Describe(entries[i].Id), variant);
        }
        return (null, null);
    }

    /// <summary>Every player whose signature is found in <paramref name="file"/>, in the signature
    /// file's order - SIDId's -m.</summary>
    public static IReadOnlyList<string> All(byte[] file) =>
        Entries.Value.Where(e => Matches(e, file)).Select(e => e.Id).ToList();

    private static bool Matches(Entry entry, byte[] file)
    {
        foreach (var signature in entry.Signatures)
            if (Found(signature, file))
                return true;
        return false;
    }

    private static SidPlayer Describe(string id) =>
        About.Value.TryGetValue(id, out var known) ? known : new SidPlayer(id, SidPlayer.Shorten(id), null, null, null, null);

    /// <summary>SIDId's identifybytes, as it is written: the first byte looked for along the file; from
    /// each place it is found, the rest compared - ?? passing any byte - and on a difference, the search
    /// taken up again just past where it began, or past where an AND last found its next byte.</summary>
    private static bool Found(int[] bytes, byte[] buffer)
    {
        int length = buffer.Length;
        int c = 0, d = 0, rc = 0, rd = 0;
        while (c < length)
        {
            if (d == rd)
            {
                if (buffer[c] == bytes[d])
                {
                    rc = c + 1;
                    d++;
                }
                c++;
            }
            else
            {
                if (bytes[d] == End)
                    return true;
                if (bytes[d] == And)
                {
                    d++;
                    while (c < length)
                    {
                        if (buffer[c] == bytes[d])
                        {
                            rc = c + 1;
                            rd = d;
                            break;
                        }
                        c++;
                    }
                    if (c >= length)
                        return false;
                }
                if (bytes[d] != Any && buffer[c] != bytes[d])
                {
                    c = rc;
                    d = rd;
                }
                else
                {
                    c++;
                    d++;
                }
            }
        }
        return bytes[d] == End;
    }

    /// <summary>SIDId's readconfig: words apart by any space; two hex digits a byte, ?? any byte, AND
    /// any run, END a signature's end; any other word a player's name. A signature with no bytes is passed over.</summary>
    private static List<Entry> ReadSignatures(string text)
    {
        var entries = new List<Entry>();
        var bytes = new List<int>();
        foreach (string word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            int token = word switch
            {
                "??" => Any,
                "end" or "END" => End,
                "and" or "AND" => And,
                _ when word.Length == 2 && Uri.IsHexDigit(word[0]) && Uri.IsHexDigit(word[1]) => Convert.ToInt32(word, 16),
                _ => int.MinValue,
            };
            if (token == int.MinValue)
            {
                entries.Add(new Entry(word, []));
                bytes.Clear();
            }
            else if (token == End)
            {
                bytes.Add(End);
                if (bytes.Count > 1 && entries.Count > 0)
                    entries[^1].Signatures.Add([.. bytes]);
                bytes.Clear();
            }
            else
            {
                bytes.Add(token);
            }
        }
        return entries;
    }

    private static readonly Regex Field = new(@"^\s*(NAME|AUTHOR|RELEASED|REFERENCE|COMMENT):\s?(.*)$", RegexOptions.Compiled);

    /// <summary>HVSC's sidid.nfo: a player's name at the line's start, then its fields indented - NAME,
    /// AUTHOR, RELEASED, REFERENCE, COMMENT - a field's further lines indented under it.</summary>
    private static Dictionary<string, SidPlayer> ReadAbout(string text)
    {
        var players = new Dictionary<string, SidPlayer>(StringComparer.Ordinal);
        string? id = null;
        var fields = new Dictionary<string, StringBuilder>();
        string? last = null;

        void Keep()
        {
            if (id is null)
                return;
            string? Of(string key) => fields.TryGetValue(key, out var value) && value.Length > 0 ? value.ToString().Trim() : null;
            players[id] = new SidPlayer(id, Of("NAME") ?? SidPlayer.Shorten(id), Of("AUTHOR"), Of("RELEASED"), Of("REFERENCE"), Of("COMMENT"));
        }

        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0)
                continue;
            if (!char.IsWhiteSpace(line[0]))
            {
                Keep();
                id = line.Trim();
                fields.Clear();
                last = null;
            }
            else if (Field.Match(line) is { Success: true } field)
            {
                last = field.Groups[1].Value;
                fields[last] = new StringBuilder(field.Groups[2].Value.Trim());
            }
            else if (last is not null)
            {
                fields[last].Append(' ').Append(line.Trim());
            }
        }
        Keep();
        return players;
    }

    private static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} is not in the program");
        using var reader = new StreamReader(stream, Encoding.Latin1);
        return reader.ReadToEnd();
    }
}
