using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MagSid.Playback;

namespace MagPlaySid;

/// <summary>Raises <see cref="PropertyChanged"/> for the playlist views' bindings.</summary>
internal abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>The order a playlist shows and plays its tunes in. Kept by number in playlists.json, so
/// new ones go last.</summary>
internal enum TuneSort
{
    Own,
    YearNewest,
    YearOldest,
    TitleAToZ,
    TitleZToA,
    ComposerAToZ,
    GroupAToZ,
    FileNewest,
    FileOldest,
    SongsMost,
    SongsFewest,
    LengthLongest,
    LengthShortest,
    RecentlyPlayed,
    MostPlayed,
    Shuffle,
}

/// <summary>What a tune's file says of it.</summary>
internal sealed record TuneHeader(string Title, string Author, int Songs, string Released, string Key, DateTime Written);

/// <summary>A tune in a playlist: its file, named by the file until its header has been read.</summary>
internal sealed class PlaylistTune : Observable
{
    private string _title;
    private string _author = "";
    private int _songs = 1;
    private int _number;
    private bool _playing;
    private bool _marked;
    private TimeSpan? _length;

    public PlaylistTune(string path)
    {
        Path = path;
        _title = System.IO.Path.GetFileNameWithoutExtension(path);
    }

    public string Path { get; private set; }

    /// <summary>The tune's file is in another place now.</summary>
    public void MovedTo(string path) => Path = path;

    public string Title { get => _title; set => Set(ref _title, value); }

    public string Author { get => _author; set => Set(ref _author, value); }

    /// <summary>How many songs - sub-tunes - the tune holds, once its header has been read.</summary>
    public int Songs { get => _songs; set => Set(ref _songs, value); }

    /// <summary>Its place in the playlist, from 1.</summary>
    public int Number { get => _number; set => Set(ref _number, value); }

    public bool IsPlaying { get => _playing; set => Set(ref _playing, value); }

    /// <summary>Selected together with others, to be carried or added to a playlist with them.</summary>
    public bool IsMarked { get => _marked; set => Set(ref _marked, value); }

    /// <summary>Where it was found - "in Favourites" - and what was asked for as it has it, while it is listed
    /// as a search's hit; null otherwise, or for one with nothing to say.</summary>
    public string? FoundIn { get => _foundIn; set => Set(ref _foundIn, value); }

    private string? _foundIn;

    /// <summary>Its length, once it has been played: measuring it is playing it.</summary>
    public TimeSpan? Length { get => _length; set => Set(ref _length, value); }

    /// <summary>The year it came out, the most its header can say; null when it does not.</summary>
    public int? Year => Years.Known ? Years.From : null;

    /// <summary>The same, with the decade it may be all that is known of it.</summary>
    public ReleaseYear Years { get => _years; private set => Set(ref _years, value); }

    private ReleaseYear _years;

    /// <summary>Who released it, from its header: the released text without the year.</summary>
    public string Group { get; private set; } = "";

    public DateTime? Written { get; private set; }

    /// <summary>What it is known by in <see cref="TuneHistory"/>; null until its header has been read.</summary>
    public string? Key { get; private set; }

    /// <summary>What its file holds, as an MD5: the same tune in another folder has the same. Its key; until
    /// its header has been read, what a collection's list or an earlier reading says. Null when not known.</summary>
    public string? Contents { get => Key ?? _contents; set => _contents = value; }

    private string? _contents;

    /// <summary>The tune's name, author and the rest from its file - null when the file cannot be
    /// read. Off the UI thread: a folder can hold thousands.</summary>
    public TuneHeader? ReadHeader()
    {
        try
        {
            // A recording: its tags, and its key from its start - it may be an hour long.
            if (MagPlaySid.Video.Films.IsRecordingName(Path))
            {
                var tags = MagPlaySid.Video.Films.ReadTags(Path);
                return new TuneHeader(tags.Title ?? System.IO.Path.GetFileNameWithoutExtension(Path), tags.Artist ?? "", 1, tags.Year ?? "",
                                      TuneHistory.KeyOf(Playlist.RecordingKey(Path)), File.GetLastWriteTimeUtc(Path));
            }
            byte[] bytes = SidFile.ReadFile(Path);
            if (!SidFile.Looks(bytes) && MagPlay.Amiga.TrackerModules.Looks(bytes))
            {
                var module = MagPlay.Amiga.TrackerModules.Parse(bytes);
                string name = string.IsNullOrWhiteSpace(module.Title) ? System.IO.Path.GetFileNameWithoutExtension(Path) : module.Title.Trim();
                return new TuneHeader(name, "", 1, "", TuneHistory.KeyOf(bytes), File.GetLastWriteTimeUtc(Path));
            }
            var file = SidFile.Parse(bytes);
            string title = string.IsNullOrWhiteSpace(file.Name) ? System.IO.Path.GetFileNameWithoutExtension(Path) : file.Name.Trim();
            return new TuneHeader(title, file.Author?.Trim() ?? "", Math.Max(1, file.Songs), file.Released?.Trim() ?? "",
                                  TuneHistory.KeyOf(bytes), File.GetLastWriteTimeUtc(Path));
        }
        catch (Exception ex) when (ex is SidPlaybackException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The header read, on the UI thread.</summary>
    public void Take(TuneHeader header)
    {
        (Title, Author, Songs) = (header.Title, header.Author, header.Songs);
        (Key, Written) = (header.Key, header.Written);
        TakeReleased(header.Released);
        Length = TuneHistory.Of(Key)?.Length;
    }

    /// <summary>Its year and who released it, from its released text.</summary>
    public void TakeReleased(string released)
    {
        Years = ReleaseYear.Of(released, out string group);
        Group = group;
    }
}

/// <summary>The tunes in the order shown, put in another order in one go: moved one by one, a folder
/// of thousands would renumber itself thousands of times.</summary>
internal sealed class TuneList : ObservableCollection<PlaylistTune>
{
    public void Arrange(IEnumerable<PlaylistTune> order)
    {
        var tunes = order.ToList();
        Items.Clear();
        foreach (var tune in tunes)
            Items.Add(tune);
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>
/// Tunes to play one after another: a folder dropped on the window or opened from the menu, or a
/// playlist the user made from tunes they played - all of them kept, to come back to.
/// Sorted, it shows and plays its tunes in that order, with the user's own kept to go back to.
/// </summary>
internal sealed class Playlist : Observable
{
    private string _name;
    private string? _heart;
    private List<PlaylistTune> _own = [];

    public Playlist(string name, IEnumerable<string> paths)
    {
        _name = name;
        foreach (var path in paths)
            Tunes.Add(new PlaylistTune(path));
        Renumber();
        Tunes.CollectionChanged += (_, _) => Renumber();
    }

    public string Name { get => _name; set => Set(ref _name, value); }

    /// <summary>The colour the user gave a favourite's heart, as #RRGGBB; null for the usual one.</summary>
    public string? Heart { get => _heart; set => Set(ref _heart, value); }

    /// <summary>In the order shown and played.</summary>
    public TuneList Tunes { get; } = new();

    public TuneSort Sort { get; private set; }

    /// <summary>The songs a search found of its tunes, for those it was not the tune's first: played from it
    /// while the search's hits are.</summary>
    public Dictionary<PlaylistTune, int> FoundSongs { get; } = [];

    /// <summary>In the order the user put them, whatever they are sorted by.</summary>
    public IReadOnlyList<PlaylistTune> OwnOrder => Sort == TuneSort.Own ? Tunes : _own;

    /// <summary>Sorted anew, even by what it is sorted by already: a sort stays as it was made while
    /// tunes are played, or the tune after this one would keep changing.</summary>
    public void SortBy(TuneSort sort)
    {
        if (Sort == TuneSort.Own)
        {
            if (sort == TuneSort.Own)
                return;
            _own = [.. Tunes];
        }
        Sort = sort;
        Tunes.Arrange(sort == TuneSort.Own ? _own : Sorted(_own));
    }

    /// <summary>Sorted again now the tunes' headers are in; a shuffle stays as it fell.</summary>
    public void Resort()
    {
        if (Sort is not (TuneSort.Own or TuneSort.Shuffle))
            Tunes.Arrange(Sorted(_own));
    }

    public void Add(PlaylistTune tune)
    {
        Tunes.Add(tune);
        if (Sort != TuneSort.Own)
        {
            _own.Add(tune);
            Resort();
        }
    }

    public void Remove(PlaylistTune tune)
    {
        Tunes.Remove(tune);
        _own.Remove(tune);
    }

    /// <summary>Several added at the end in one go.</summary>
    public void AddAll(IReadOnlyList<PlaylistTune> tunes)
    {
        if (tunes.Count == 1)
        {
            Add(tunes[0]);
            return;
        }
        if (Sort != TuneSort.Own)
            _own.AddRange(tunes);
        Tunes.Arrange(Sort is TuneSort.Own or TuneSort.Shuffle ? Tunes.Concat(tunes) : Sorted(_own));
    }

    /// <summary>Several taken out in one go.</summary>
    public void RemoveAll(IReadOnlyList<PlaylistTune> tunes)
    {
        var gone = tunes.ToHashSet();
        _own.RemoveAll(gone.Contains);
        Tunes.Arrange(Tunes.Where(t => !gone.Contains(t)));
    }

    /// <summary>Tunes in the playlist's sort, ties as they came. Those the sort knows nothing of -
    /// no year, never played - last, whichever way it runs.</summary>
    private IEnumerable<PlaylistTune> Sorted(IEnumerable<PlaylistTune> tunes)
    {
        double? Plays(PlaylistTune tune) => TuneHistory.Of(tune.Key)?.Plays is > 0 and var plays ? plays : null;
        double? Played(PlaylistTune tune) => TuneHistory.Of(tune.Key)?.LastPlayed?.Ticks;
        double? Seconds(PlaylistTune tune) => tune.Length?.TotalSeconds;
        double? Written(PlaylistTune tune) => tune.Written?.Ticks;
        switch (Sort)
        {
            case TuneSort.YearNewest: return Numbers(tunes, t => t.Year, descending: true);
            case TuneSort.YearOldest: return Numbers(tunes, t => t.Year, descending: false);
            case TuneSort.TitleAToZ: return Words(tunes, t => t.Title, descending: false);
            case TuneSort.TitleZToA: return Words(tunes, t => t.Title, descending: true);
            case TuneSort.ComposerAToZ: return Words(tunes, t => t.Author, descending: false).ThenBy(t => t.Year ?? int.MaxValue).ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase);
            case TuneSort.GroupAToZ: return Words(tunes, t => t.Group, descending: false);
            case TuneSort.FileNewest: return Numbers(tunes, Written, descending: true);
            case TuneSort.FileOldest: return Numbers(tunes, Written, descending: false);
            case TuneSort.SongsMost: return Numbers(tunes, t => t.Songs, descending: true);
            case TuneSort.SongsFewest: return Numbers(tunes, t => t.Songs, descending: false);
            case TuneSort.LengthLongest: return Numbers(tunes, Seconds, descending: true);
            case TuneSort.LengthShortest: return Numbers(tunes, Seconds, descending: false);
            case TuneSort.RecentlyPlayed: return Numbers(tunes, Played, descending: true);
            case TuneSort.MostPlayed: return Numbers(tunes, Plays, descending: true);
            case TuneSort.Shuffle:
                var shuffled = tunes.ToArray();
                Random.Shared.Shuffle(shuffled);
                return shuffled;
            default: return tunes;
        }
    }

    private static IOrderedEnumerable<PlaylistTune> Numbers(IEnumerable<PlaylistTune> tunes, Func<PlaylistTune, double?> key, bool descending)
    {
        var known = tunes.OrderBy(t => key(t) is null);
        return descending ? known.ThenByDescending(key) : known.ThenBy(key);
    }

    /// <summary>Text no one has filled in, or the collections' "&lt;?&gt;" for not known, counts as none.
    /// In the order of the user's language, so that Ádám is not put after Z.</summary>
    private static IOrderedEnumerable<PlaylistTune> Words(IEnumerable<PlaylistTune> tunes, Func<PlaylistTune, string> key, bool descending)
    {
        string Filled(PlaylistTune tune) => key(tune).Trim() is "<?>" or "" ? "" : key(tune);
        var known = tunes.OrderBy(t => Filled(t).Length == 0);
        return descending ? known.ThenByDescending(Filled, StringComparer.CurrentCultureIgnoreCase) : known.ThenBy(Filled, StringComparer.CurrentCultureIgnoreCase);
    }

    /// <summary>The tune after <paramref name="tune"/>; null after the last.</summary>
    public PlaylistTune? After(PlaylistTune tune)
    {
        int at = Tunes.IndexOf(tune);
        return at >= 0 && at + 1 < Tunes.Count ? Tunes[at + 1] : null;
    }

    /// <summary>The tune before <paramref name="tune"/>; null before the first.</summary>
    public PlaylistTune? Before(PlaylistTune tune)
    {
        int at = Tunes.IndexOf(tune);
        return at > 0 ? Tunes[at - 1] : null;
    }

    private void Renumber()
    {
        for (int i = 0; i < Tunes.Count; i++)
            Tunes[i].Number = i + 1;
    }

    /// <summary>Whether a file is a tune by its name: a .sid, Compute!'s Sidplayer music - a .mus, or
    /// a .str with no .mus beside it to play with - an Amiga module - name.mod, or mod.name as the
    /// Amiga named them - or a recording: .wav, .flac, .mp3, .ogg, .m4a or .aac. A .sf2 or .prg is one
    /// when a song is found in it: other files have those names too.</summary>
    public static bool IsTuneName(string path)
    {
        string name = Path.GetFileName(path);
        if (name.EndsWith(".str", StringComparison.OrdinalIgnoreCase))
            return SidplayerMus.Partner(path, ".mus") is null;
        return name.EndsWith(".sid", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".mus", StringComparison.OrdinalIgnoreCase)
            || MagPlay.Amiga.TrackerModules.IsModuleName(path) || MagPlaySid.Video.Films.IsRecordingName(path)
            || SongFile.IsAt(path);
    }

    /// <summary>What a recording is known by: its first megabyte and its length in bytes - the same
    /// file wherever it lies, without reading all of it.</summary>
    public static byte[] RecordingKey(string path)
    {
        using var stream = File.OpenRead(path);
        var key = new byte[(int)Math.Min(stream.Length, 1 << 20) + 8];
        int got = 0;
        while (got < key.Length - 8)
        {
            int read = stream.Read(key, got, key.Length - 8 - got);
            if (read == 0)
                break;
            got += read;
        }
        BitConverter.GetBytes(stream.Length).CopyTo(key, key.Length - 8);
        return key;
    }

    /// <summary>Every tune under the folders and the files dropped - .sid files and Amiga modules -
    /// folders searched to the bottom: a folder's own tunes by name, then its folders' the same way -
    /// an album before its extras.</summary>
    public static List<string> FindTunes(IEnumerable<string> dropped)
    {
        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true };
        var found = new List<string>();

        void Walk(string folder)
        {
            found.AddRange(Directory.EnumerateFiles(folder, "*", options).Where(IsTuneName).Order(StringComparer.OrdinalIgnoreCase));
            foreach (var sub in Directory.EnumerateDirectories(folder, "*", options).Order(StringComparer.OrdinalIgnoreCase))
                Walk(sub);
        }

        foreach (var path in dropped)
        {
            if (Directory.Exists(path))
                Walk(path);
            else if (File.Exists(path) && IsTuneName(path))
                found.Add(path);
        }
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b),
                      OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Tells files apart as <see cref="SamePath"/> does, for sets of them.</summary>
    public static IEqualityComparer<string> PathComparer { get; } = new PathsCompared();

    private sealed class PathsCompared : IEqualityComparer<string>
    {
        public bool Equals(string? a, string? b) => a is null || b is null ? a == b : SamePath(a, b);

        public int GetHashCode(string path) => StringComparer.OrdinalIgnoreCase.GetHashCode(System.IO.Path.GetFullPath(path));
    }
}

/// <summary>The favourite playlists, in playlists.json beside the settings: each a name, its
/// tunes' paths in the user's own order, what it is sorted by and its heart's colour; and beside them the song the user
/// chose to play first of a tune, wherever that tune is played from. A file that cannot be read is no favourites; one that cannot be written is let go.</summary>
internal static class Favourites
{
    private static readonly string FilePath = Path.Combine(Settings.Folder, "playlists.json");

    private static readonly StringComparer SamePaths =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static Dictionary<string, int> _firstSongs = new(SamePaths);

    /// <summary>The tunes the user plays again: how many times in all, <see cref="Forever"/> for
    /// as long as they are left playing. Not kept: a tune's repeat is forgotten when another tune
    /// is played, and when the app closes.</summary>
    private static readonly Dictionary<string, int> _repeats = new(SamePaths);

    /// <summary>A tune repeated until another is chosen.</summary>
    public const int Forever = 0;

    internal sealed record Stored(string Name, List<string> Tunes, TuneSort Sort = TuneSort.Own, string? Heart = null);

    // An older file also holds "Repeats": read past, as repeats are no longer kept.
    internal sealed record Kept(List<Stored>? Playlists, Dictionary<string, int>? FirstSongs);

    /// <summary>The song the user chose to play first of the tune at <paramref name="path"/>; null
    /// when they have not chosen one.</summary>
    public static int? FirstSong(string path) => _firstSongs.TryGetValue(Path.GetFullPath(path), out int song) ? song : null;

    /// <summary>Plays <paramref name="song"/> of the tune first from now on; null, the tune's own again.</summary>
    public static void SetFirstSong(string path, int? song)
    {
        if (song is { } first)
            _firstSongs[Path.GetFullPath(path)] = first;
        else
            _firstSongs.Remove(Path.GetFullPath(path));
    }

    /// <summary>The tunes a first song has been chosen for.</summary>
    public static IEnumerable<string> FirstSongPaths => _firstSongs.Keys;

    /// <summary>Tunes in another place now: the first songs and repeats chosen for them kept.</summary>
    public static void Moved(IReadOnlyDictionary<string, string> moved)
    {
        foreach (var chosen in new[] { _firstSongs, _repeats })
            foreach (var (path, value) in chosen.Where(c => moved.ContainsKey(c.Key)).ToList())
            {
                chosen.Remove(path);
                chosen[Path.GetFullPath(moved[path])] = value;
            }
    }

    /// <summary>How many times in all the tune at <paramref name="path"/> plays before the next -
    /// <see cref="Forever"/> without end - or null when it plays once.</summary>
    public static int? Repeat(string path) => _repeats.TryGetValue(Path.GetFullPath(path), out int times) ? times : null;

    /// <summary>Plays the tune <paramref name="times"/> times in all, until another tune is played -
    /// <see cref="Forever"/> without end; null, once.</summary>
    public static void SetRepeat(string path, int? times)
    {
        if (times is { } kept)
            _repeats[Path.GetFullPath(path)] = kept;
        else
            _repeats.Remove(Path.GetFullPath(path));
    }

    public static List<Playlist> Load()
    {
        try
        {
            // A file from before first songs were kept is the playlists' list alone.
            string text = File.ReadAllText(FilePath);
            var kept = text.TrimStart().StartsWith('[')
                ? new Kept(JsonSerializer.Deserialize(text, AppJson.Default.ListStored), null)
                : JsonSerializer.Deserialize(text, AppJson.Default.Kept);
            _firstSongs = new Dictionary<string, int>(kept?.FirstSongs ?? [], SamePaths);
            var playlists = new List<Playlist>();
            foreach (var s in (kept?.Playlists ?? []).Where(s => !string.IsNullOrWhiteSpace(s.Name)))
            {
                var playlist = new Playlist(s.Name, s.Tunes ?? []) { Heart = s.Heart };
                playlist.SortBy(s.Sort);
                playlists.Add(playlist);
            }
            return playlists;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public static void Save(IEnumerable<Playlist> playlists)
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            var stored = playlists.Select(p => new Stored(p.Name, p.OwnOrder.Select(t => t.Path).ToList(), p.Sort, p.Heart)).ToList();
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new Kept(stored, _firstSongs), AppJson.Default.Kept));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
