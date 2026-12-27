using System.Globalization;
using System.Text.RegularExpressions;

namespace MagPlaySid;

/// <summary>What a condition of a search is about: "year" in "year=1985".</summary>
internal enum SearchField
{
    /// <summary>Not one thing: a word looked for in all of a tune's names.</summary>
    Anywhere,
    Title,
    Composer,
    Release,
    Player,
    Year,
    Songs,
    Sids,
    Chip,
    Clock,
    Rsid,
    Basic,

    // What each song of a tune has of its own, and from Bpm on, what is known of it only once it has been played here.
    Length,
    Bpm,
    Speed,
    Filter,
    Ring,
    Sync,
    Digi,
}

/// <summary>One condition of a search: a word to be found, or something a tune has to be.</summary>
/// <param name="Not">Whether the tune must not be it: "year!=1985".</param>
/// <param name="Text">What is looked for, made plain (<see cref="MusicCatalog.Plain"/>), for a word or a name.</param>
/// <param name="Typed">The same as it was typed: a letter with a mark on it means that letter in a playlist.</param>
/// <param name="From">The least it may be, for a number.</param>
/// <param name="To">The most it may be.</param>
internal sealed record SearchTerm(SearchField Field, bool Not, string Text, string Typed, double From, double To)
{
    /// <summary>Its place among the search's conditions, for what is worked out once for each.</summary>
    public int Number { get; init; }

    /// <summary>Words spelled nearly as <see cref="Text"/> is, taken for it too when nothing is found by it alone.</summary>
    public IReadOnlyList<string> Near { get; init; } = [];

    public bool IsText => Field <= SearchField.Player;

    /// <summary>Whether it is about a song, not the whole tune.</summary>
    public bool OfSong => Field >= SearchField.Length;

    /// <summary>Whether it is about what a song sounds like, known once it has been played here.</summary>
    public bool OfSound => Field >= SearchField.Bpm;

    /// <summary>Whether <paramref name="number"/> is within what is asked for.</summary>
    public bool Takes(double number) => (number >= From && number <= To) != Not;
}

/// <summary>What a search looks at of a tune: a collection's, or a playlist's.</summary>
internal interface ISearched
{
    /// <summary>Whether the name <paramref name="term"/> is about - or any of them - holds its text.</summary>
    bool Holds(SearchTerm term);

    ReleaseYear Year { get; }

    /// <summary>How many songs it has.</summary>
    int Songs { get; }

    /// <summary>The song it starts with, from 1.</summary>
    int StartSong { get; }

    /// <summary>What it is made for; null when that is not known.</summary>
    TuneMachine? Machine { get; }

    /// <summary>How long its song number <paramref name="song"/> is; 0 when that is not known.</summary>
    int Seconds(int song);

    /// <summary>What those of its songs that have been played here sound like; null when none has.</summary>
    IReadOnlyDictionary<int, SongSound>? Sounds { get; }
}

/// <summary>
/// What is typed in the search box, read: words, which may be anywhere in a tune's names, and conditions on
/// one thing - "hubbard year=1985 length>5:00". Side by side all have to hold; "|" between two lots of
/// them means either will do. A condition not typed to its end yet is left out, so the tunes found do not
/// vanish and come back while it is typed.
/// </summary>
internal sealed partial class TuneQuery
{
    private static readonly Dictionary<string, SearchField> Fields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["title"] = SearchField.Title, ["name"] = SearchField.Title,
        ["composer"] = SearchField.Composer, ["author"] = SearchField.Composer, ["artist"] = SearchField.Composer, ["by"] = SearchField.Composer,
        ["publisher"] = SearchField.Release, ["release"] = SearchField.Release, ["released"] = SearchField.Release, ["group"] = SearchField.Release,
        ["player"] = SearchField.Player, ["editor"] = SearchField.Player,
        ["year"] = SearchField.Year,
        ["songs"] = SearchField.Songs, ["subtunes"] = SearchField.Songs,
        ["sids"] = SearchField.Sids,
        ["chip"] = SearchField.Chip, ["model"] = SearchField.Chip,
        ["clock"] = SearchField.Clock, ["machine"] = SearchField.Clock,
        ["rsid"] = SearchField.Rsid,
        ["basic"] = SearchField.Basic,
        ["length"] = SearchField.Length, ["time"] = SearchField.Length,
        ["bpm"] = SearchField.Bpm, ["tempo"] = SearchField.Bpm,
        ["speed"] = SearchField.Speed,
        ["filter"] = SearchField.Filter,
        ["ring"] = SearchField.Ring, ["ringmod"] = SearchField.Ring,
        ["sync"] = SearchField.Sync,
        ["digi"] = SearchField.Digi, ["samples"] = SearchField.Digi,
    };

    /// <summary>A condition, an "|" or "&amp;", words in quotation marks, or a word - whatever comes first.</summary>
    [GeneratedRegex("""\G\s*(?:(?<field>\p{L}+)\s*(?<is>>=|<=|!=|==|=|:|>|<)\s*(?:"(?<value>[^"]*)"?|(?<value>[^\s&|"]*))|(?<or>\|+)|(?<and>&+)|"(?<phrase>[^"]*)"?|(?<word>[^\s&|"]+))""")]
    private static partial Regex Part();

    /// <summary>Two numbers with a dash or dots between them: "1985-1987".</summary>
    [GeneratedRegex(@"^([^-.]+(?:\.\d+)?)(?:-|\.\.)(.+)$")]
    private static partial Regex Range();

    private TuneQuery(SearchTerm[][] either, string? wrong)
    {
        Either = either;
        Wrong = wrong;
    }

    /// <summary>The lots of conditions of which one has to hold; none for a search with nothing in it yet.</summary>
    public SearchTerm[][] Either { get; }

    /// <summary>What cannot be read of the search, said to the one who typed it; null when all can.</summary>
    public string? Wrong { get; }

    public IEnumerable<SearchTerm> Terms => Either.SelectMany(t => t);

    /// <summary>Whether it is only words, which the collections' folders have too.</summary>
    public bool OnlyWords => Either.Length == 1 && Terms.All(t => t.Field == SearchField.Anywhere);

    /// <summary>Whether all it asks about is in a path: a tune's name and its composer's.</summary>
    public bool OnlyNames => Terms.All(t => t.Field is SearchField.Anywhere or SearchField.Title or SearchField.Composer);

    /// <summary>Whether it asks what a song sounds like, which finds only those played here.</summary>
    public bool OfSound => Terms.Any(t => t.OfSound);

    /// <summary>Whether it asks about <paramref name="field"/>.</summary>
    public bool Asks(SearchField field) => Terms.Any(t => t.Field == field);

    public static TuneQuery Read(string text)
    {
        var either = new List<SearchTerm[]>();
        var both = new List<SearchTerm>();
        string? wrong = null;
        int number = 0;
        void Add(SearchField field, bool not, string typed, double from = 0, double to = 0)
        {
            string plain = MusicCatalog.Plain(typed).Trim();
            if (plain.Length > 0 || !IsName(field))
                both.Add(new SearchTerm(field, not, plain, typed.Trim(), from, to) { Number = number++ });
        }
        void Or()
        {
            if (both.Count > 0)
                either.Add([.. both]);
            both = [];
        }

        foreach (Match part in Part().Matches(text))
        {
            if (part.Groups["or"].Success)
                Or();
            else if (part.Groups["phrase"].Success)
                Add(SearchField.Anywhere, false, part.Groups["phrase"].Value);
            else if (part.Groups["field"].Success && Fields.TryGetValue(part.Groups["field"].Value, out var field))
            {
                string typed = part.Groups["value"].Value, sign = part.Groups["is"].Value;
                if (typed.Trim().Length == 0)
                    continue;
                if (IsName(field))
                {
                    if (sign is "=" or "==" or ":" or "!=")
                        Add(field, sign == "!=", typed);
                    else
                        wrong ??= $"{part.Groups["field"].Value} is a name: write {part.Groups["field"].Value}={typed}";
                }
                else if (Numbers(field, typed) is { } numbers)
                {
                    if (numbers.From > numbers.To)
                        continue;
                    var (from, to) = sign switch
                    {
                        ">" => (Math.BitIncrement(numbers.To), double.MaxValue),
                        ">=" => (numbers.From, double.MaxValue),
                        // What is not known is 0, and not less than anything.
                        "<" => (double.Epsilon, Math.BitDecrement(numbers.From)),
                        "<=" => (double.Epsilon, numbers.To),
                        _ => numbers,
                    };
                    Add(field, sign == "!=", typed, from, to);
                }
                else
                    wrong ??= $"{part.Groups["field"].Value} takes {Takes(field)}";
            }
            else if (part.Groups["and"].Success)
                continue;
            else
            {
                // Any other text, an unknown name and its sign too, as in "C=64": its words apart, but for
                // those with a dash or a line between them, as in "4-Mat", which are side by side.
                foreach (string word in part.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    Add(SearchField.Anywhere, false, word.EndsWith(".sid", StringComparison.OrdinalIgnoreCase) ? word[..^4] : word);
            }
        }
        Or();
        return new TuneQuery([.. either], wrong);
    }

    /// <summary>The same search, each word also taken for those <paramref name="near"/> gives for it.</summary>
    public TuneQuery With(Func<string, IReadOnlyList<string>> near) =>
        new([.. Either.Select(both => both.Select(t => t.IsText && !t.Not ? t with { Near = near(t.Text) } : t).ToArray())], Wrong);

    private static bool IsName(SearchField field) => field <= SearchField.Player;

    /// <summary>What may stand after a field's sign, for one who wrote something else there.</summary>
    private static string Takes(SearchField field) => field switch
    {
        SearchField.Year => "a year, as 1985, 198x or 1985-1987",
        SearchField.Length => "minutes and seconds, as 5:00",
        SearchField.Chip => "6581 or 8580",
        SearchField.Clock => "PAL or NTSC",
        SearchField.Bpm => "beats a minute, as 125 or 120-130",
        SearchField.Songs or SearchField.Sids or SearchField.Speed => "a number",
        _ => "yes or no",
    };

    /// <summary>The numbers <paramref name="typed"/> stands for, from and to; the first the greater for one not
    /// typed to its end yet; null for what is no number of <paramref name="field"/>'s.</summary>
    private static (double From, double To)? Numbers(SearchField field, string typed)
    {
        (double, double)? unfinished = (1, 0);
        switch (field)
        {
            case SearchField.Chip:
                return typed is "6581" ? (1, 1) : typed is "8580" ? (2, 2) : "6581".StartsWith(typed) || "8580".StartsWith(typed) ? unfinished : null;
            case SearchField.Clock:
                return typed.ToLowerInvariant() switch
                {
                    "pal" => (1, 1),
                    "ntsc" => (2, 2),
                    var other => "pal".StartsWith(other) || "ntsc".StartsWith(other) ? unfinished : null,
                };
            case SearchField.Rsid or SearchField.Basic or SearchField.Filter or SearchField.Ring or SearchField.Sync or SearchField.Digi:
                return typed.ToLowerInvariant() switch
                {
                    "yes" or "1" or "on" or "true" => (1, 1),
                    "no" or "0" or "off" or "false" => (0, 0),
                    var other => "yes".StartsWith(other) || "on".StartsWith(other) || "true".StartsWith(other) || "false".StartsWith(other) ? unfinished : null,
                };
        }
        if (Range().Match(typed) is { Success: true } range)
        {
            var (first, last) = (Number(field, range.Groups[1].Value), Number(field, range.Groups[2].Value));
            return first is null || last is null ? null : last.Value.From > last.Value.To ? unfinished : (first.Value.From, last.Value.To);
        }
        // A range whose end is still to come.
        return Number(field, typed.TrimEnd('-', '.'));
    }

    private static (double From, double To)? Number(SearchField field, string typed)
    {
        typed = typed.Trim();
        if (field == SearchField.Year)
        {
            string year = typed.TrimEnd('x', 'X', '?', '*', 's');
            if (year.Length is 0 or > 4 || !year.All(char.IsAsciiDigit))
                return null;
            int number = int.Parse(year, CultureInfo.InvariantCulture);
            // "85" is 1985; "1" and "19" are on their way to a year.
            return year.Length switch
            {
                4 => (number, number),
                3 => (number * 10, (number * 10) + 9),
                2 when number >= 80 => (1900 + number, 1900 + number),
                _ => (1, 0),
            };
        }
        if (field == SearchField.Length)
        {
            // "5:00", "90s", or "5" and "5m" for minutes. A length is known to the second.
            if (typed.EndsWith(':'))
                typed += "00";
            if (typed.Contains(':'))
                return SongLengths.Parse(typed) is { } time ? (Math.Round(time.TotalSeconds), Math.Round(time.TotalSeconds)) : typed.Trim('0', ':').Length == 0 ? (1, 0) : null;
            bool seconds = typed.EndsWith('s');
            return Plain(typed.TrimEnd('s', 'm')) is { } length ? (length * (seconds ? 1 : 60), length * (seconds ? 1 : 60)) : null;
        }
        if (field == SearchField.Speed)
            typed = typed.TrimEnd('x', 'X');
        return Plain(typed) is { } plain ? (plain, plain) : null;

        static double? Plain(string text) =>
            double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double number) ? number : null;
    }

    /// <summary>
    /// The conditions <paramref name="tune"/> meets - the first of the lots it meets all of - or null. When
    /// some are about a song, <paramref name="song"/> is the one that meets them all: the one the tune
    /// starts with if it does, or else the first; 0 when none are.
    /// </summary>
    public SearchTerm[]? Met<T>(in T tune, out int song) where T : struct, ISearched
    {
        foreach (var both in Either)
        {
            song = 0;
            bool all = true, ofSong = false, ofSound = false;
            for (int i = 0; i < both.Length && all; i++)
            {
                if (both[i].OfSong)
                    (ofSong, ofSound) = (true, ofSound || both[i].OfSound);
                else
                    all = Meets(tune, both[i]);
            }
            if (!all)
                continue;
            if (!ofSong)
                return both;
            var sounds = ofSound ? tune.Sounds : null;
            if (ofSound && sounds is null)
                continue;
            int start = tune.StartSong, songs = tune.Songs;
            for (int n = 0; n <= songs; n++)
            {
                // The one it starts with first, then all in order.
                int tried = n == 0 ? start : n;
                if ((n > 0 && tried == start) || tried < 1 || tried > songs)
                    continue;
                SongSound? sound = null;
                if (ofSound && !sounds!.TryGetValue(tried, out sound))
                    continue;
                if (SongMeets(tune.Seconds(tried), sound, both))
                {
                    song = tried;
                    return both;
                }
            }
        }
        song = 0;
        return null;
    }

    private static bool Meets<T>(in T tune, SearchTerm term) where T : struct, ISearched
    {
        if (term.IsText)
            return tune.Holds(term) != term.Not;
        switch (term.Field)
        {
            case SearchField.Year:
                // One known only to a decade is in what is asked for when all of the decade is.
                var year = tune.Year;
                return year.Known && (term.Not ? year.To < term.From || year.From > term.To : year.From >= term.From && year.To <= term.To);
            case SearchField.Songs:
                return tune.Songs > 0 && term.Takes(tune.Songs);
        }
        if (tune.Machine is not { } machine)
            return false;
        return term.Field switch
        {
            SearchField.Sids => term.Takes(machine.Sids),
            // 3 is made for either.
            SearchField.Chip => machine.Model != 0 && (((machine.Model & (int)term.From) != 0) != term.Not),
            SearchField.Clock => machine.Clock != 0 && (((machine.Clock & (int)term.From) != 0) != term.Not),
            SearchField.Rsid => term.Takes(machine.Rsid ? 1 : 0),
            SearchField.Basic => term.Takes(machine.Basic ? 1 : 0),
            _ => false,
        };
    }

    /// <summary>Whether a song meets those of the conditions that are about songs. Its <paramref name="sound"/>
    /// is there when any of them asks for it.</summary>
    private static bool SongMeets(int seconds, SongSound? sound, SearchTerm[] both)
    {
        for (int i = 0; i < both.Length; i++)
        {
            var term = both[i];
            bool meets = term.Field switch
            {
                SearchField.Length => seconds > 0 && term.Takes(seconds),
                SearchField.Bpm => sound!.Bpm > 0 && term.Takes(sound.Bpm),
                SearchField.Speed => sound!.Speed > 0 && term.Takes(sound.Speed),
                SearchField.Filter => term.Takes(sound!.Filter ? 1 : 0),
                SearchField.Ring => term.Takes(sound!.Ring ? 1 : 0),
                SearchField.Sync => term.Takes(sound!.Sync ? 1 : 0),
                SearchField.Digi => term.Takes(sound!.Digi ? 1 : 0),
                _ => true,
            };
            if (!meets)
                return false;
        }
        return true;
    }

    /// <summary>What was asked for of a tune found, as it has it - "song 3 · 5:12 · 150 BPM" - for its row to
    /// say; null when there is nothing its row does not say already.</summary>
    public string? Says<T>(in T tune, int song) where T : struct, ISearched
    {
        var says = new List<string>();
        if (song > 0 && song != tune.StartSong)
            says.Add($"song {song}");
        if (Asks(SearchField.Year) && tune.Year is { Known: true } year)
            says.Add(year.Shown);
        if (song > 0)
        {
            if (Asks(SearchField.Length) && tune.Seconds(song) is > 0 and var seconds)
                says.Add($"{seconds / 60}:{seconds % 60:00}");
            // The other side of an "|" may have asked: this one may not have been played.
            var sound = OfSound ? tune.Sounds?.GetValueOrDefault(song) : null;
            if (Asks(SearchField.Bpm) && sound is { Bpm: > 0 })
                says.Add($"{sound.Bpm} BPM");
            if (Asks(SearchField.Speed) && sound is { Speed: > 0 })
                says.Add(string.Create(CultureInfo.InvariantCulture, $"{sound.Speed:0.##}x speed"));
        }
        return says.Count == 0 ? null : string.Join(" · ", says);
    }
}
