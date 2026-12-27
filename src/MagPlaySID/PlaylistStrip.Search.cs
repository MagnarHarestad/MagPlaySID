using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MagPlaySid.Player;

namespace MagPlaySid;

/// <summary>
/// What the search box takes besides words - "year=1985", "length>5:00" - told by the ? in it, and the
/// playlists' own tunes looked at by it. The conditions are read by <see cref="TuneQuery"/>, the same for the
/// playlists as for the collections.
/// </summary>
internal sealed partial class PlaylistStrip
{
    /// <summary>What can be searched for: an example to start from, and what it finds. Those that are not by
    /// names need what is known only of HVSC's tunes, which Modland's list has nothing of.</summary>
    private static readonly (string Example, string Finds, bool Names)[] SearchExamples =
    [
        ("hubbard commando", "Words anywhere in a tune's names", true),
        ("\"last ninja\"", "Words side by side", true),
        ("composer=hubbard", "Only by the composer; also title= and publisher=", true),
        ("galway | daglish", "Either of the two", true),
        ("year=1985-1987", "Also year=1985, year=199x and year>2020", false),
        ("length>5:00", "Longer than five minutes; < is shorter", false),
        ("songs>10", "How many songs the tune has", false),
        ("chip=8580", "Or 6581; also sids=2 and clock=NTSC", false),
        ("player=goattracker", "The music player it was made with", false),
        ("year!=1985", "Anything but that; ! goes with any of them", false),
        ("bpm=120-130", "The tempo, for tunes you have played", false),
        ("digi=yes", "With samples, if played; also filter= and sync=", false),
    ];

    private readonly Button _searchHelp = new();

    /// <summary>Whether the examples are up: their ? stays while they are, though the box has lost the keyboard.</summary>
    private bool _searchHelpOpen;

    /// <summary>What the search last shown has to say beside how many tunes it found; null for nothing.</summary>
    private string? _searchNote;

    /// <summary>The words in the playlists' names, for a misspelled one, and how many tunes they are from:
    /// made when a search first finds nothing, and kept for the letters typed after it.</summary>
    private (Spelling Words, int Tunes)? _ownWords;

    /// <summary>The ? in the search box, which leaves the keyboard in the box when it is clicked.</summary>
    private Control BuildSearchHelp(Action lit)
    {
        var mark = new TextBlock
        {
            Text = "?",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _searchHelp.Content = mark;
        _searchHelp.Width = _searchHelp.Height = 22;
        _searchHelp.Padding = new Thickness(0);
        _searchHelp.Margin = new Thickness(0, 0, 4, 0);
        _searchHelp.HorizontalContentAlignment = HorizontalAlignment.Center;
        _searchHelp.VerticalContentAlignment = VerticalAlignment.Center;
        _searchHelp.VerticalAlignment = VerticalAlignment.Center;
        _searchHelp.Focusable = false;
        _searchHelp.IsVisible = false;
        _searchHelp.PointerEntered += (_, _) => mark.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Title);
        _searchHelp.PointerExited += (_, _) => mark.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        ToolTip.SetTip(_searchHelp, "What can be searched for: year, length, tempo and more");
        AutomationProperties.SetName(_searchHelp, "What can be searched for");
        Quiet(_searchHelp);
        _searchHelp.CornerRadius = new CornerRadius(11);
        _searchHelp.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            foreach (var (example, finds, names) in SearchExamples)
                if (names || _at?.Source.Kind != Collection.Modland)
                    menu.Items.Add(SearchExample(example, finds));
            menu.Closed += (_, _) =>
            {
                _searchHelpOpen = false;
                lit();
            };
            _searchHelpOpen = true;
            menu.Open(_searchHelp);
        };
        return _searchHelp;
    }

    private MenuItem SearchExample(string example, string finds)
    {
        var typed = new TextBlock { Text = example, FontSize = 12, Foreground = Accent(), VerticalAlignment = VerticalAlignment.Center };
        var told = new TextBlock { Text = finds, FontSize = 12, Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle), VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid { ColumnDefinitions = { new ColumnDefinition(140, GridUnitType.Pixel), new ColumnDefinition(GridLength.Auto) }, Children = { typed, told } };
        Grid.SetColumn(told, 1);
        var item = new MenuItem { Header = row };
        AutomationProperties.SetName(item, $"{example}: {finds}");
        item.Click += (_, _) => TakeExample(example);
        return item;
    }

    /// <summary>An example put in the box: a condition after what is typed there already, its value marked to
    /// be typed over; other words in place of it.</summary>
    private void TakeExample(string example)
    {
        int sign = example.LastIndexOfAny(['=', '>', '<']);
        string before = sign >= 0 && Searching ? _search.Text!.TrimEnd() + " " : "";
        _search.Text = before + example;
        _search.Focus();
        _search.SelectionStart = sign >= 0 ? before.Length + sign + 1 : 0;
        _search.SelectionEnd = _search.Text.Length;
    }

    /// <summary>What to say when a search finds nothing.</summary>
    private static string NothingFound(TuneQuery query, string typed, string where) =>
        query.Wrong is { } wrong ? $"{char.ToUpperInvariant(wrong[0])}{wrong[1..]}."
        : query.OfSound ? $"Nothing you have played matches \u201c{typed}\u201d. The tempo and the sound of a tune are known once it has been played here."
        : query.Either.Length == 0 ? "Type what to look for. The ? in the box shows what can be asked."
        : $"Nothing in {where} matches \u201c{typed}\u201d.";

    /// <summary>What there is to say of a search beside how many tunes it found; null for nothing.</summary>
    private static string? NoteOf(TuneQuery query, bool nearly) =>
        query.Wrong ?? (nearly ? "spelled nearly so" : query.OfSound ? "of those you have played" : null);

    /// <summary>Where a hit was found and what was asked for as it has it, in one line.</summary>
    private static string? FoundLine(string? says, string? place) =>
        place is null ? says : says is null ? $"in {place}" : $"{says} · in {place}";

    /// <summary>One of the playlists' tunes, as a search looks at it: by what its row says, and by what is
    /// known of it when it is one of HVSC's, wherever its file is.</summary>
    private readonly struct OwnTune(PlaylistTune tune, HvscIndex? index) : ISearched
    {
        private const System.Globalization.CompareOptions Exact =
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreWidth;

        private readonly int _known = index is not null && tune.Contents is { } contents ? index.Find(contents) : -1;

        private readonly TuneRecord? _played = TuneHistory.Of(tune.Contents);

        private readonly string _text = $"{tune.Title} {tune.Author} {tune.Group} {tune.Year} {System.IO.Path.GetFileNameWithoutExtension(tune.Path)}";

        /// <summary>All its names in one, as they are searched.</summary>
        public string Text => _text;

        public bool Holds(SearchTerm term)
        {
            string text = term.Field switch
            {
                SearchField.Title => $"{tune.Title} {System.IO.Path.GetFileNameWithoutExtension(tune.Path)}",
                SearchField.Composer => tune.Author,
                SearchField.Release => tune.Group,
                SearchField.Player => _known >= 0 ? index!.Players[index.Player(_known)] : "",
                _ => _text,
            };
            // A word in plain letters finds them with or without marks - "motorhead" finds Motörhead -
            // but a word typed with ø, ü or å means that letter: ignoring its marks would make "ø" an
            // "o" and find nearly every tune.
            var compare = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
            bool plain = !term.Typed.Any(c => c > '\u007F');
            if (compare.IndexOf(text, term.Typed, plain ? Exact | System.Globalization.CompareOptions.IgnoreNonSpace : Exact) >= 0)
                return true;
            foreach (string near in term.Near)
                if (compare.IndexOf(text, near, Exact | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0)
                    return true;
            return false;
        }

        public ReleaseYear Year => tune.Years;

        public int Songs => tune.Songs;

        public int StartSong => Favourites.FirstSong(tune.Path) ?? (_known >= 0 ? index!.StartSong(_known) : 1);

        public TuneMachine? Machine => _known >= 0 ? index!.Machine(_known) : null;

        /// <summary>As it was measured here, or else HVSC's; or the row's for a tune of one song: of more, it
        /// has the longest.</summary>
        public int Seconds(int song) =>
            _played?.Lengths.TryGetValue(song, out double measured) == true ? (int)Math.Round(measured)
            : _known >= 0 && song <= index!.Songs(_known) ? index.Seconds(_known, song)
            : tune.Songs == 1 && tune.Length is { } length ? (int)Math.Round(length.TotalSeconds) : 0;

        public IReadOnlyDictionary<int, SongSound>? Sounds => _played?.Sounds;
    }

    /// <summary>The tunes the search finds, in the playlists' order, each saying where it is. When there are
    /// none, those with names spelled nearly so.</summary>
    private void ShowHits()
    {
        string typed = _search.Text!.Trim();
        var query = TuneQuery.Read(typed);
        // Known of HVSC's tunes only: read when it is asked for.
        var index = query.Terms.Any(t => t.Field is SearchField.Length or SearchField.Player or SearchField.Sids or SearchField.Chip
            or SearchField.Clock or SearchField.Rsid or SearchField.Basic) ? HvscIndex.Instance : null;
        ForgetHits();
        var hits = FindOwn(query, index);
        bool nearly = false;
        if (hits.Count == 0 && query.Terms.Any(t => t.IsText && !t.Not))
        {
            int tunes = _lists.Sum(p => p.Tunes.Count);
            if (_ownWords is not { } own || own.Tunes != tunes)
                _ownWords = own = (new Spelling(_lists.SelectMany(p => p.Tunes).Select(tune => MusicCatalog.Plain(new OwnTune(tune, null).Text).AsMemory())), tunes);
            for (int wrong = 1; wrong <= 2 && hits.Count == 0; wrong++)
            {
                var near = query.With(word => own.Words.Near(word, wrong));
                if (near.Terms.Any(t => t.Near.Count > 0))
                    hits = FindOwn(near, index);
            }
            nearly = hits.Count > 0;
        }
        _hits = hits;
        _searchNote = NoteOf(query, nearly);
        _tuneBox.ItemsSource = hits;
        _heading.Text = "Search";
        _playAll.IsVisible = false;
        _sort.IsVisible = false;
        _empty.Text = NothingFound(query, typed, "the playlists");
        _empty.IsVisible = hits.Count == 0;
        Count();
        if (_playing is not null && hits.Contains(_playing))
            _tuneBox.SelectedItem = _playing;
        KeepListedSelected();
    }

    private List<PlaylistTune> FindOwn(TuneQuery query, HvscIndex? index)
    {
        var hits = new List<PlaylistTune>();
        foreach (var playlist in _lists)
            foreach (var tune in playlist.Tunes)
            {
                var own = new OwnTune(tune, index);
                if (query.Met(own, out int song) is null)
                    continue;
                hits.Add(tune);
                _found[tune] = playlist;
                tune.FoundIn = FoundLine(query.Says(own, song), playlist.Name);
                if (song > 0 && song != own.StartSong)
                    playlist.FoundSongs[tune] = song;
            }
        return hits;
    }

    /// <summary>The last search's hits no longer say where they were found.</summary>
    private void ForgetHits()
    {
        foreach (var (tune, playlist) in _found)
        {
            tune.FoundIn = null;
            playlist.FoundSongs.Remove(tune);
        }
        _found.Clear();
        _hits = [];
        _searchNote = null;
    }
}
