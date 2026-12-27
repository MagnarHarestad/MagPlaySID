namespace MagPlaySid;

/// <summary>
/// The words there are in a collection's or the playlists' names, to find those a misspelled one is near:
/// "comando" is a letter from "commando". Kept as one block of letters, each word once.
/// </summary>
internal sealed class Spelling
{
    /// <summary>The shortest word looked for near: a letter changed in a shorter one makes it any other.</summary>
    private const int Shortest = 4;

    /// <summary>The length from which two letters may be wrong, not one.</summary>
    private const int Long = 8;

    private const int Longest = 24;

    /// <summary>The most words taken for one misspelled.</summary>
    private const int MostNear = 12;

    /// <summary>Where each word is, and which letters it has, a bit for each: two words that differ in more of
    /// them than the letters that may be wrong are told apart without being compared.</summary>
    private readonly List<(int At, int Length, uint Has)> _words = [];
    private char[] _letters = new char[4096];
    private int _used;

    /// <param name="texts">The names, made plain (<see cref="MusicCatalog.Plain"/>).</param>
    public Spelling(IEnumerable<ReadOnlyMemory<char>> texts)
    {
        var known = new HashSet<ulong>();
        foreach (var text in texts)
            Add(text.Span, known);
    }

    private static uint LettersOf(ReadOnlySpan<char> word)
    {
        uint has = 0;
        foreach (char c in word)
            has |= 1u << (c & 31);
        return has;
    }

    private void Add(ReadOnlySpan<char> text, HashSet<ulong> known)
    {
        while (!text.IsEmpty)
        {
            int end = 0;
            while (end < text.Length && char.IsLetterOrDigit(text[end]))
                end++;
            if (end is >= Shortest - 1 and <= Longest)
                AddWord(text[..end], known);
            text = text[Math.Min(text.Length, end + 1)..];
        }
    }

    private void AddWord(ReadOnlySpan<char> word, HashSet<ulong> known)
    {
        // Known by a number made of its letters (FNV-1a): of some 100,000 words, no two are likely to share one.
        ulong number = 14695981039346656037;
        foreach (char c in word)
            number = (number ^ c) * 1099511628211;
        if (!known.Add(number))
            return;
        if (_used + word.Length > _letters.Length)
            Array.Resize(ref _letters, _letters.Length * 2);
        word.CopyTo(_letters.AsSpan(_used));
        _words.Add((_used, word.Length, LettersOf(word)));
        _used += word.Length;
    }

    /// <summary>The words at most <paramref name="wrong"/> letters - left out, put in, changed, or two that
    /// changed places - from <paramref name="word"/>, the nearest first. None for a short word, and at
    /// most one letter from one that is not long. More than one word, in quotation marks, has none.</summary>
    public IReadOnlyList<string> Near(string word, int wrong)
    {
        if (word.Length < Shortest || word.Length > Longest || word.Contains(' '))
            return [];
        if (word.Length < Long)
            wrong = Math.Min(wrong, 1);
        var near = new List<(int Wrong, string Word)>();
        Span<int> rows = stackalloc int[3 * (Longest + 4)];
        uint letters = LettersOf(word);
        foreach (var (at, length, has) in _words)
        {
            // A letter changed is one gone and another come.
            if (Math.Abs(length - word.Length) > wrong || System.Numerics.BitOperations.PopCount(has ^ letters) > 2 * wrong)
                continue;
            int apart = Apart(word, _letters.AsSpan(at, length), wrong, rows);
            if (apart > 0 && apart <= wrong)
                near.Add((apart, new string(_letters, at, length)));
        }
        return [.. near.OrderBy(n => n.Wrong).ThenBy(n => n.Word[0] != word[0]).ThenBy(n => n.Word, StringComparer.Ordinal).Take(MostNear).Select(n => n.Word)];
    }

    /// <summary>How many letters are wrong between two words; more than <paramref name="most"/> when it is more.</summary>
    private static int Apart(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int most, Span<int> rows)
    {
        int wide = b.Length + 1;
        var before = rows[..wide];
        var last = rows.Slice(wide, wide);
        var row = rows.Slice(2 * wide, wide);
        for (int j = 0; j < wide; j++)
            last[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            row[0] = i;
            int least = i;
            for (int j = 1; j < wide; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                int apart = Math.Min(Math.Min(row[j - 1], last[j]) + 1, last[j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    apart = Math.Min(apart, before[j - 2] + 1);
                row[j] = apart;
                least = Math.Min(least, apart);
            }
            if (least > most)
                return least;
            var oldest = before;
            before = last;
            last = row;
            row = oldest;
        }
        return last[b.Length];
    }
}
