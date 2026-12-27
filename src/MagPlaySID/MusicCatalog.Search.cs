using System.Security.Cryptography;
using System.Text;
using MagSid.Playback;

namespace MagPlaySid;

/// <summary>A tune a search found.</summary>
/// <param name="Song">The song that is what was asked for, when it is another than the tune starts with; 0 when not.</param>
/// <param name="Says">What was asked for, as this tune has it; null for nothing its row does not say already.</param>
internal readonly record struct FoundTune(MusicTune Tune, int Song, string? Says);

/// <summary>What a search found: the first of the tunes, how many there are in all, and whether they are
/// spelled only nearly as was typed.</summary>
internal sealed record Found(IReadOnlyList<FoundTune> Tunes, int Total, bool Nearly);

/// <summary>
/// The search of a collection. HVSC's tunes are looked for by all that is known of them - the names in
/// their files, from <see cref="HvscIndex"/>, and what those played here sound like, from
/// <see cref="TuneHistory"/> - and Modland's by their paths, which is all its list has.
/// </summary>
internal sealed partial class MusicCatalog
{
    private readonly object _making = new();
    private volatile Searchable? _ready;

    /// <summary>All that is searched, made the first time it is needed.</summary>
    private Searchable Ready
    {
        get
        {
            if (_ready is { } ready)
                return ready;
            lock (_making)
                return _ready ??= new Searchable(this, From == Collection.Hvsc ? HvscIndex.Instance : null);
        }
    }

    /// <summary>What is known of HVSC's tunes; null for Modland.</summary>
    public HvscIndex? Index => From != Collection.Hvsc ? null : _ready?.Index ?? HvscIndex.Instance;

    /// <summary>The tunes <paramref name="query"/> asks for: those called what is typed first, then those whose
    /// name holds all of it, then some of it, then those that have it elsewhere, each lot in the
    /// collection's order; at most <paramref name="most"/>. When there are none, those with names spelled
    /// nearly so.</summary>
    public Found Search(TuneQuery query, int most)
    {
        // Nothing but names is known of Modland's.
        if (From == Collection.Modland && !query.OnlyNames)
            return new Found([], 0, false);
        var ready = Ready;
        var found = ready.Search(query, most);
        for (int wrong = 1; wrong <= 2 && found.Total == 0; wrong++)
        {
            var nearly = query.With(word => ready.Words.Near(word, wrong));
            if (nearly.Terms.Any(t => t.Near.Count > 0) && ready.Search(nearly, most) is { Total: > 0 } near)
                return near with { Nearly = true };
        }
        return found;
    }

    /// <summary>The folders of tunes whose name holds every word typed - "hubbard" finds Hubbard_Rob -
    /// in the collection's order; at most <paramref name="most"/>. The folders that only sort others -
    /// HVSC's "H" - are not offered, nor any for a search that asks about more than names.</summary>
    public IReadOnlyList<MusicFolder> SearchFolders(TuneQuery query, int most)
    {
        if (!query.OnlyWords)
            return [];
        var ready = Ready;
        var words = query.Either[0];
        var found = new List<MusicFolder>();
        for (int i = 0; i < ready.Folders.Length && found.Count < most; i++)
            if (Array.TrueForAll(words, word => ready.FolderNames[i].Contains(word.Text, StringComparison.Ordinal)))
                found.Add(ready.Folders[i]);
        return found;
    }

    /// <summary>All that is searched made ready, off the UI thread - after the list is shown: the first
    /// search is then as quick as the rest. Then what the index does not know - the tunes of an HVSC newer
    /// than this program - is read from their files, where they are on this computer.</summary>
    public void Warm()
    {
        var ready = Ready;
        if (ready.Index is { } index && ReadUnknown(ready) is { Count: > 0 } read)
            _ready = new Searchable(this, index.With(read));
    }

    private static List<UnknownTune> ReadUnknown(Searchable ready)
    {
        var read = new List<UnknownTune>();
        for (int i = 0; i < ready.Tunes.Length; i++)
        {
            if (ready.Facts[i] >= 0)
                continue;
            var tune = ready.Tunes[i];
            try
            {
                string path = HvscArchive.TunePath(tune.Path) ?? MagPlaySid.Hvsc.LocalPath(tune.Path);
                if (!File.Exists(path))
                    continue;
                byte[] bytes = File.ReadAllBytes(path);
                if (!Convert.ToHexString(MD5.HashData(bytes)).Equals(tune.Md5, StringComparison.OrdinalIgnoreCase))
                    continue;
                var file = SidFile.Parse(bytes);
                read.Add(new UnknownTune(tune.Md5, file.Name.Trim(), file.Author.Trim(), file.Released.Trim(), SidPlayers.Identify(bytes).Player?.Shown ?? "",
                                         TuneMachine.Of(bytes, file), file.StartSong, [.. tune.Lengths.Select(l => (int)Math.Round(l.TotalSeconds))]));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SidPlaybackException)
            {
                // Found by its path, as before it was read.
            }
        }
        return read;
    }

    /// <summary>Everything a collection is searched by, made plain for it once: never changed, so a search
    /// goes on in one while another is made.</summary>
    private sealed class Searchable
    {
        /// <summary>Each tune's path, and after a line's end its title when that is not what its file is called:
        /// tune i's from _starts[i] to _starts[i + 1]. One block, not a string for each of 166,000 tunes
        /// for the collector to go through again and again.</summary>
        private readonly char[] _text;
        private readonly int[] _starts;

        /// <summary>The index's names made plain, by their numbers in it.</summary>
        private readonly string[] _authors = [], _releases = [], _players = [];

        private readonly Lazy<Spelling> _words;

        public Searchable(MusicCatalog catalog, HvscIndex? index)
        {
            Index = index;
            Tunes = [.. catalog._byPath.Values];
            Array.Sort(Tunes, (a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
            Facts = new int[Tunes.Length];
            _starts = new int[Tunes.Length + 1];
            // Made straight into the block: a string for each name on the way would be some 40 MB of garbage.
            var text = new char[Tunes.Sum(t => t.Path.Length) + (index is null ? 0 : Tunes.Length * 8)];
            int end = 0;
            for (int i = 0; i < Tunes.Length; i++)
            {
                _starts[i] = end;
                var tune = Tunes[i];
                Append(tune.Path, ref text, ref end);
                // Every one of HVSC's ends so: "sid" would find them all.
                if (tune.From == Collection.Hvsc && text.AsSpan(_starts[i], end - _starts[i]).EndsWith(".sid"))
                    end -= 4;
                Facts[i] = index?.Find(tune.Md5) ?? -1;
                if (Facts[i] < 0)
                    continue;
                int name = _starts[i] + text.AsSpan(_starts[i], end - _starts[i]).LastIndexOf('/') + 1, line = end;
                Append("\n", ref text, ref end);
                Append(index!.TitleBytes(Facts[i]), ref text, ref end);
                // A title that is what its file is called is left out again.
                if (end == line + 1 || text.AsSpan(name, line - name).SequenceEqual(text.AsSpan(line + 1, end - line - 1)))
                    end = line;
            }
            _starts[Tunes.Length] = end;
            _text = text;

            if (index is not null)
            {
                _authors = [.. index.Authors.Select(Plain)];
                _releases = [.. index.Releases.Select(Plain)];
                _players = [.. index.Players.Select(Plain)];
            }
            Folders = [.. catalog._folders.Values.Where(f => f.Tunes.Count > 0)];
            Array.Sort(Folders, (a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
            FolderNames = [.. Folders.Select(f => Plain(f.Name))];
            _words = new(() => new Spelling([_text.AsMemory(0, end), .. _authors.Concat(_releases).Select(name => name.AsMemory())]));
        }

        /// <summary><paramref name="name"/> made plain at the end of <paramref name="text"/>, which grows for it.</summary>
        private static void Append(string name, ref char[] text, ref int end)
        {
            if (!Ascii.IsValid(name))
                name = Plain(name);
            Room(name.Length, ref text, end);
            foreach (char c in name)
                text[end++] = PlainAscii(c);
        }

        private static void Append(ReadOnlySpan<byte> name, ref char[] text, ref int end)
        {
            if (!Ascii.IsValid(name))
            {
                Append(Encoding.UTF8.GetString(name), ref text, ref end);
                return;
            }
            Room(name.Length, ref text, end);
            foreach (byte c in name)
                text[end++] = PlainAscii((char)c);
        }

        private static void Room(int more, ref char[] text, int end)
        {
            if (end + more > text.Length)
                Array.Resize(ref text, Math.Max(end + more, text.Length + (text.Length / 8)));
        }

        /// <summary>The tunes in order of their paths.</summary>
        public MusicTune[] Tunes { get; }

        public HvscIndex? Index { get; }

        /// <summary>Each tune's number in the index; -1 for one not in it.</summary>
        public int[] Facts { get; }

        /// <summary>The folders with tunes of their own in order of their paths, and their names made plain.</summary>
        public MusicFolder[] Folders { get; }

        public string[] FolderNames { get; }

        /// <summary>The words there are in the names, for a misspelled one.</summary>
        public Spelling Words => _words.Value;

        public Found Search(TuneQuery query, int most)
        {
            const int Ranks = 5;
            var ranked = new List<(int Tune, int Song)>[Ranks];
            for (int r = 0; r < Ranks; r++)
                ranked[r] = [];
            int total = 0;
            var once = new Once(this, query);
            for (int i = 0; i < Tunes.Length; i++)
            {
                if (query.Met(new Listed(this, once, i), out int song) is not { } met)
                    continue;
                total++;
                var rank = ranked[Rank(i, met)];
                if (rank.Count < most)
                    rank.Add((i, song));
            }
            return new Found([.. ranked.SelectMany(r => r).Take(most).Select(f =>
            {
                var listed = new Listed(this, once, f.Tune);
                return new FoundTune(Tunes[f.Tune], f.Song == listed.StartSong ? 0 : f.Song, query.Says(listed, f.Song));
            })], total, false);
        }

        /// <summary>How well a tune's own name is what was typed: 0 for all of it, to 4 for none.</summary>
        private int Rank(int tune, SearchTerm[] met)
        {
            Split(tune, out _, out var name, out var title);
            int words = 0, held = 0, at = 0;
            bool starts = true;
            // Whether the name is the words one after another, or starts so.
            var called = title.IsEmpty ? name : title;
            foreach (var term in met)
            {
                if (term.Not || term.Field is not (SearchField.Anywhere or SearchField.Title))
                    continue;
                words++;
                if (Has(name, term) || Has(title, term))
                    held++;
                if (starts && at > 0 && at < called.Length && called[at] == ' ')
                    at++;
                int length = starts ? Starting(called[Math.Min(at, called.Length)..], term) : 0;
                starts = length > 0;
                at += length;
            }
            return words == 0 ? 0 : starts ? at == called.Length ? 0 : 1 : held == words ? 2 : held > 0 ? 3 : 4;
        }

        /// <summary>How much of the start of <paramref name="text"/> is what is looked for; 0 when it starts otherwise.</summary>
        private static int Starting(ReadOnlySpan<char> text, SearchTerm term)
        {
            if (text.StartsWith(term.Text, StringComparison.Ordinal))
                return term.Text.Length;
            foreach (string near in term.Near)
                if (text.StartsWith(near, StringComparison.Ordinal))
                    return near.Length;
            return 0;
        }

        private void Split(int tune, out ReadOnlySpan<char> folder, out ReadOnlySpan<char> name, out ReadOnlySpan<char> title)
        {
            var all = _text.AsSpan(_starts[tune], _starts[tune + 1] - _starts[tune]);
            int line = all.IndexOf('\n');
            title = line < 0 ? default : all[(line + 1)..];
            var path = line < 0 ? all : all[..line];
            int slash = path.LastIndexOf('/');
            folder = slash < 0 ? default : path[..slash];
            name = path[(slash + 1)..];
        }

        private static bool Has(ReadOnlySpan<char> text, SearchTerm term)
        {
            if (text.IndexOf(term.Text, StringComparison.Ordinal) >= 0)
                return true;
            for (int i = 0; i < term.Near.Count; i++)
                if (text.IndexOf(term.Near[i], StringComparison.Ordinal) >= 0)
                    return true;
            return false;
        }

        /// <summary>What is worked out once for a search and not for every tune: which of the composers, the
        /// releases and the players hold each of its words. There are some thousand of each for 61,000 tunes.</summary>
        private sealed class Once
        {
            public Once(Searchable all, TuneQuery query)
            {
                int count = query.Terms.Select(t => t.Number + 1).DefaultIfEmpty().Max();
                (Authors, Releases, Players) = (new bool[count][], new bool[count][], new bool[count][]);
                static bool[] Which(string[] names, SearchTerm term) => Array.ConvertAll(names, name => Has(name, term));
                foreach (var term in query.Terms)
                {
                    if (term.Field is SearchField.Anywhere or SearchField.Composer)
                        Authors[term.Number] = Which(all._authors, term);
                    if (term.Field is SearchField.Anywhere or SearchField.Release)
                        Releases[term.Number] = Which(all._releases, term);
                    if (term.Field == SearchField.Player)
                        Players[term.Number] = Which(all._players, term);
                }
            }

            public bool[][] Authors { get; }

            public bool[][] Releases { get; }

            public bool[][] Players { get; }
        }

        /// <summary>One of the collection's tunes, as a search looks at it.</summary>
        private readonly struct Listed(Searchable all, Once once, int tune) : ISearched
        {
            private int Known => all.Facts[tune];

            public bool Holds(SearchTerm term)
            {
                int known = Known;
                switch (term.Field)
                {
                    case SearchField.Anywhere:
                        return Has(all._text.AsSpan(all._starts[tune], all._starts[tune + 1] - all._starts[tune]), term)
                            || (known >= 0 && (once.Authors[term.Number][all.Index!.Author(known)] || once.Releases[term.Number][all.Index.Release(known)]));
                    case SearchField.Title:
                        all.Split(tune, out _, out var name, out var title);
                        return Has(name, term) || Has(title, term);
                    case SearchField.Composer:
                        if (known >= 0)
                            return once.Authors[term.Number][all.Index!.Author(known)];
                        // The folder it is in has the composer's name, in both of the collections.
                        all.Split(tune, out var folder, out _, out _);
                        return Has(folder, term);
                    case SearchField.Release:
                        return known >= 0 && once.Releases[term.Number][all.Index!.Release(known)];
                    default:
                        return known >= 0 && once.Players[term.Number][all.Index!.Player(known)];
                }
            }

            public ReleaseYear Year => Known is >= 0 and var known ? all.Index!.Years[all.Index.Release(known)] : default;

            public int Songs => all.Tunes[tune].Lengths.Length;

            public int StartSong => Known is >= 0 and var known ? all.Index!.StartSong(known) : 1;

            public TuneMachine? Machine => Known is >= 0 and var known ? all.Index!.Machine(known) : null;

            public int Seconds(int song) => (int)Math.Round(all.Tunes[tune].Lengths[song - 1].TotalSeconds);

            public IReadOnlyDictionary<int, SongSound>? Sounds => TuneHistory.Of(all.Tunes[tune].Md5)?.Sounds;
        }
    }
}
