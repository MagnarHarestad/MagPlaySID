using System.Text;
using System.Text.RegularExpressions;

namespace MagPlaySid.Dj;

/// <summary>What is known of a tune to introduce it by, as its file or playlist has it: any may be missing.</summary>
/// <param name="Released">A .sid's released field - "1987 Ocean" - or a recording's year.</param>
/// <param name="Player">The music player it was made with, as <see cref="SidPlayers"/> names it.</param>
internal sealed record TuneFacts(string? Title, string? Composer, string? Released = null, string? Player = null);

/// <summary>
/// The DJ's lines: a tune introduced by its title alone most of the time, with who made it a quarter of
/// the time, with the year it came out too now and then, or with the editor it was made in - worded a
/// few ways, calm or as at a party, so a playlist is not introduced the same way every time. What the
/// fields hold is cleaned to be read aloud: HVSC's unknowns left out, a handle's real name in brackets
/// dropped, underscores and signs that would be spelled out taken away.
/// </summary>
internal static partial class IntroText
{
    /// <summary>How often a line says the title alone; with the composer; with the composer and the
    /// year; the rest, with the composer and the editor it was made in.</summary>
    public const double TitleAlone = 0.60, WithComposer = 0.25, WithYear = 0.08;

    /// <summary>What a line says of a tune, chosen - with the year or the editor, the composer half
    /// the time. What is missing falls away: no title, the composer alone; no composer, the title (and
    /// the year or editor, if one was chosen); no year or editor - or the editor the composer's own -
    /// the title and composer.</summary>
    public static (string? Title, string? Composer, string? Year, string? Editor) Says(TuneFacts facts, Random random)
    {
        string? title = Title(facts.Title), composer = Name(facts.Composer);
        if (title is null)
            return (null, composer, null, null);
        double roll = random.NextDouble();
        if (roll < TitleAlone)
            return (title, null, null, null);
        if (roll < TitleAlone + WithComposer)
            return (title, composer, null, null);
        // With the year or the editor, the composer is said half the time.
        string? by = random.Next(2) == 0 ? composer : null;
        string? year = null, editor = null;
        if (roll < TitleAlone + WithComposer + WithYear)
            year = Year(facts.Released);
        else
            editor = PlayerName(facts.Player, composer);
        // Neither known: the title and composer, as the line would be without them.
        return year is null && editor is null ? (title, composer, null, null) : (title, by, year, editor);
    }

    /// <summary>The line before a tune; null when there is nothing to say of it - no title, no composer.</summary>
    /// <param name="party">Said as at a party: hyped, with a shout before or after.</param>
    public static string? Next(TuneFacts facts, Random random, bool party = false)
    {
        var (title, composer, year, editor) = Says(facts, random);
        if (title is null && composer is null)
            return null;
        if (party)
        {
            string shouted = PartyNext(title, composer, random) + YearSaid(year, random, party) + EditorSaid(editor, random, party);
            // Now and then a shout after it - not the one it started with.
            string after = Pick(random, "", "", " Turn it up!", " Let's go!");
            return after.Length > 0 && shouted.Contains(after.Trim(' ', '!'), StringComparison.Ordinal) ? shouted : shouted + after;
        }
        string line = (title, composer) switch
        {
            ({ } t, { } c) => Pick(random, $"Coming up next, {t}, by {c}!", $"Next up: {t}, by {c}.", $"Here's {c}, with {t}.", $"And now, {t}, by {c}."),
            ({ } t, null) => Pick(random, $"Coming up next, {t}!", $"Next up: {t}.", $"And now, {t}."),
            _ => Pick(random, $"Coming up next, a tune by {composer}!", $"Next up, something by {composer}."),
        };
        return line + YearSaid(year, random, party) + EditorSaid(editor, random, party);
    }

    private static string PartyNext(string? title, string? composer, Random random) => (title, composer) switch
    {
        ({ } t, { } c) => Pick(random,
            $"Make some noise for {t}, by {c}!",
            $"Hands in the air! Here's {c}, with {t}!",
            $"Turn it up! It's {t}, by the one and only {c}!",
            $"Get on the dance floor! {t}, by {c}!",
            $"Party people, are you ready? {t}, by {c}!",
            $"Yeah! Coming at you, {t}, by {c}!"),
        ({ } t, null) => Pick(random, $"Make some noise for {t}!", $"Turn it up! It's {t}!", $"Get on the dance floor! {t}!"),
        _ => Pick(random, $"Make some noise for {composer}!", $"Hands in the air for {composer}!"),
    };

    /// <summary>The line about the tune playing - the menu's Say something now, and a tune picked by hand.</summary>
    /// <param name="party">Said as at a party.</param>
    public static string Now(TuneFacts? facts, Random random, bool party = false)
    {
        var (title, composer, year, editor) = facts is null ? (null, null, null, null) : Says(facts, random);
        if (party)
        {
            // "Yeah! This is ..." ends on its shout, after the year or editor.
            bool yeah = random.Next(2) == 1;
            string shout = (title, composer) switch
            {
                ({ } t, { } c) => yeah ? $"Yeah! This is {t}, by {c}!" : $"Party people! You're listening to {t}, by {c}!",
                ({ } t, null) => yeah ? $"Yeah! This is {t}!" : $"Party people! You're listening to {t}!",
                (null, { } c) => $"Party people! This one's by {c}!",
                _ => "Make some noise! This is the DJ of Mag Play SID!",
            };
            string tail = title is not null && yeah ? " Turn it up!" : "";
            return shout + YearSaid(year, random, party) + EditorSaid(editor, random, party) + tail;
        }
        string line = (title, composer) switch
        {
            ({ } t, { } c) => Pick(random, $"You're listening to {t}, by {c}.", $"This is {t}, by {c}."),
            ({ } t, null) => Pick(random, $"You're listening to {t}.", $"This is {t}."),
            (null, { } c) => $"You're listening to a tune by {c}.",
            _ => "Hello! This is the DJ voice of Mag Play SID.",
        };
        return line + YearSaid(year, random, party) + EditorSaid(editor, random, party);
    }

    /// <summary>The year it came out, when it is said.</summary>
    private static string YearSaid(string? year, Random random, bool party) =>
        year is null ? "" : party ? Pick(random, $" Straight from {year}!", $" It's from {year}!") : Pick(random, $" It's from {year}.", $" Released in {year}.");

    /// <summary>The editor it was made in, when it is said.</summary>
    private static string EditorSaid(string? editor, Random random, bool party) =>
        editor is null ? "" : party ? Pick(random, $" Made with {editor}!", $" Cooked up in {editor}!") : Pick(random, $" Made with {editor}.", $" Made in {editor}.");

    private static string Pick(Random random, params string[] lines) => lines[random.Next(lines.Length)];

    /// <summary>A title fit to say: its underscores spaces, a bracket a pause, what would be spelled
    /// out gone, and not too long; null when there is none.</summary>
    public static string? Title(string? title)
    {
        if (Unknown(title))
            return null;
        string said = title!.Replace('_', ' ').Replace("(", ", ").Replace("[", ", ").Replace(")", "").Replace("]", "");
        said = Spoken(said);
        return said.Length == 0 ? null : Shorten(said, 60);
    }

    /// <summary>A composer's name fit to say: their handle without the real name HVSC gives after it in
    /// brackets - "Drax (Thomas Mogensen)" is Drax - and "and" for &amp; and /.</summary>
    public static string? Name(string? name)
    {
        if (Unknown(name))
            return null;
        string said = Bracketed().Replace(name!, "").Replace("&", " and ").Replace("/", " and ").Replace('_', ' ');
        said = Spoken(said);
        return said.Length == 0 ? null : Shorten(said, 50);
    }

    /// <summary>The year a released field starts with - "1987 Ocean" is 1987 - or its decade, for
    /// "198?"; null when it has neither.</summary>
    public static string? Year(string? released)
    {
        if (Unknown(released))
            return null;
        var match = YearAt().Match(released!.Trim());
        if (!match.Success)
            return null;
        string year = match.Value;
        if (!year.Contains('?'))
            return year;
        return year[2] == '?' ? null : year[..2] == "19" ? $"the {Decades[year[2] - '0']}" : $"the twenty {Decades[year[2] - '0']}";
    }

    private static readonly string[] Decades = ["noughties", "tens", "twenties", "thirties", "forties", "fifties", "sixties", "seventies", "eighties", "nineties"];

    /// <summary>A player's name fit to say: its version left out - GoatTracker V2.x is GoatTracker - and
    /// none when it is the composer's own, as Rob Hubbard's player for a tune of his.</summary>
    public static string? PlayerName(string? player, string? composer)
    {
        if (Unknown(player))
            return null;
        var words = player!.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !Version().IsMatch(w)).ToArray();
        string said = Spoken(string.Join(' ', words));
        if (said.Length == 0 || composer is not null && (said.Contains(composer, StringComparison.OrdinalIgnoreCase) || composer.Contains(said, StringComparison.OrdinalIgnoreCase)))
            return null;
        return Shorten(said, 40);
    }

    private static bool Unknown(string? field) =>
        string.IsNullOrWhiteSpace(field) || field.Trim() is "<?>" or "?" or "??" or "???" or "<none>" or "-" || field.Trim().Equals("unknown", StringComparison.OrdinalIgnoreCase);

    /// <summary>Only what reads aloud: letters, digits and the punctuation that is a pause.</summary>
    private static string Spoken(string text)
    {
        var said = new StringBuilder(text.Length);
        foreach (char c in text)
            said.Append(char.IsLetterOrDigit(c) || c is ' ' or '\'' or ',' or '.' or '!' or '?' or '-' ? c : ' ');
        string clean = Spaces().Replace(said.ToString(), " ").Replace(" ,", ",").Trim(' ', ',', '-', '.');
        return Commas().Replace(clean, ",");
    }

    private static string Shorten(string text, int most)
    {
        if (text.Length <= most)
            return text;
        int space = text.LastIndexOf(' ', most);
        return text[..(space > most / 2 ? space : most)].TrimEnd(' ', ',', '-');
    }

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*[\)\]]")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"^(19|20)[0-9?]{2}")]
    private static partial Regex YearAt();

    [GeneratedRegex(@"^[Vv]?[0-9][0-9.x+]*$|^[Vv][0-9]")]
    private static partial Regex Version();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@",(\s*,)+")]
    private static partial Regex Commas();
}
