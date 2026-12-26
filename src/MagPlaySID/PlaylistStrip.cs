using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MagPlaySid.Player;
using MagSid.Playback;

namespace MagPlaySid;

/// <summary>
/// The strip down the left of the window: the playlists - a folder dropped on the window, and the
/// favourites the user made from tunes they played - and below them the tunes of the one chosen.
/// A click on a tune plays it, and the playlist from there; a tune held and dragged moves up or
/// down the playlist, in the user's own order, or is carried up onto another; several are selected
/// with Shift or Ctrl and go together. Sort above the tunes puts them in another, to go
/// back from. Shown or hidden from the window's menu.
/// </summary>
internal sealed partial class PlaylistStrip : Border
{
    public const double StripWidth = 290;

    private static readonly Geometry HeartIcon = Geometry.Parse(
        "M8,14 C8,14 1,9.5 1,5.2 C1,3 2.7,1.5 4.6,1.5 C6,1.5 7.3,2.3 8,3.5 C8.7,2.3 10,1.5 11.4,1.5 C13.3,1.5 15,3 15,5.2 C15,9.5 8,14 8,14 Z");
    private static readonly Geometry PlusIcon = Geometry.Parse("M7,1 H9 V7 H15 V9 H9 V15 H7 V9 H1 V7 H7 Z");
    private static readonly Geometry PlayIcon = Geometry.Parse("M0,0 L10,6 L0,12 Z");
    private static readonly Geometry PauseIcon = Geometry.Parse("M0,0 H3.5 V12 H0 Z M6.5,0 H10 V12 H6.5 Z");
    private static readonly Geometry BarsIcon = Geometry.Parse("M0,6 H3 V14 H0 Z M5,0 H8 V14 H5 Z M10,4 H13 V14 H10 Z");
    private static readonly Geometry SortIcon = Geometry.Parse("M0,0 H14 V2 H0 Z M0,5 H10 V7 H0 Z M0,10 H6 V12 H0 Z");
    private static readonly Geometry SearchIcon = Geometry.Parse(
        "M5.5,0 A5.5,5.5 0 1 1 5.5,11 A5.5,5.5 0 1 1 5.5,0 Z M5.5,1.8 A3.7,3.7 0 1 0 5.5,9.2 A3.7,3.7 0 1 0 5.5,1.8 Z M9.2,8 L13,11.8 L11.8,13 L8,9.2 Z");
    private static readonly Geometry CrossIcon = Geometry.Parse("M1,0 L5,4 L9,0 L10,1 L6,5 L10,9 L9,10 L5,6 L1,10 L0,9 L4,5 L0,1 Z");
    private static readonly Geometry InfoIcon = Geometry.Parse(
        "F0 M8,0 A8,8 0 1 1 7.99,0 Z M8,1.4 A6.6,6.6 0 1 0 8.01,1.4 Z M7.05,3.4 H8.95 V5.3 H7.05 Z M7.05,6.6 H8.95 V12.6 H7.05 Z");

    /// <summary>The sorts as the menu offers them, the groups apart; the note says what a sort can
    /// only know of tunes that have been played.</summary>
    private static readonly (TuneSort Sort, string Name, string? Note)[][] Sorts =
    [
        [(TuneSort.Own, "Your order", null)],
        [(TuneSort.YearNewest, "Release year: newest first", null), (TuneSort.YearOldest, "Release year: oldest first", null),
         (TuneSort.TitleAToZ, "Title: A to Z", null), (TuneSort.TitleZToA, "Title: Z to A", null),
         (TuneSort.ComposerAToZ, "Composer: A to Z", null), (TuneSort.GroupAToZ, "Group: A to Z", null)],
        [(TuneSort.FileNewest, "File date: newest first", null), (TuneSort.FileOldest, "File date: oldest first", null),
         (TuneSort.SongsMost, "Songs: most first", null), (TuneSort.SongsFewest, "Songs: fewest first", null)],
        [(TuneSort.LengthLongest, "Length: longest first", PlayedNote), (TuneSort.LengthShortest, "Length: shortest first", PlayedNote),
         (TuneSort.RecentlyPlayed, "Recently played", PlayedNote), (TuneSort.MostPlayed, "Most played", PlayedNote)],
        [(TuneSort.Shuffle, "Shuffle", null)],
    ];

    private const string PlayedNote = "Known once a tune has been played. Tunes not played yet come last.";

    /// <summary>The colour of what plays: the second voice's, as the player's buttons light.</summary>
    private static readonly Color Accent = SidPlayerPalette.VoiceColour(1);
    private static readonly Color Heart = SidPlayerPalette.VoiceColour(0);

    /// <summary>The colours a favourite's heart can take; the first is the usual one, kept as none.</summary>
    private static readonly (string Name, Color Colour)[] HeartColours =
    [
        ("Orange", Heart),
        ("Red", Color.FromRgb(0xE5, 0x48, 0x4D)),
        ("Pink", Color.FromRgb(0xF0, 0x6F, 0xB4)),
        ("Violet", Color.FromRgb(0xA9, 0x7B, 0xF0)),
        ("Blue", Color.FromRgb(0x5B, 0x9B, 0xF5)),
        ("Cyan", Color.FromRgb(0x45, 0xC8, 0xD8)),
        ("Green", Color.FromRgb(0x62, 0xC9, 0x6F)),
        ("Yellow", Color.FromRgb(0xF2, 0xD3, 0x4F)),
        ("White", Color.FromRgb(0xE8, 0xE8, 0xF0)),
    ];

    private readonly Window _owner;
    private readonly List<Playlist> _favourites;
    private readonly ObservableCollection<Playlist> _lists = [];
    private readonly ListBox _listBox = new();
    private readonly ListBox _tuneBox = new();

    /// <summary>The search over every playlist: its box, and each tune found with the playlist it is
    /// in - a tune is its playlist's own, so the same file in two is two hits.</summary>
    private readonly TextBox _search = new();
    private readonly Button _clearSearch = new();
    private readonly Dictionary<PlaylistTune, Playlist> _found = [];
    private List<PlaylistTune> _hits = [];
    private readonly TextBlock _caption = new();
    private readonly TextBlock _heading = new();
    private readonly TextBlock _count = new();
    private readonly TextBlock _empty = new();
    private readonly Button _new = new();
    private readonly Button _playAll = new();
    private readonly Button _sort = new();
    private readonly TextBlock _sortName = new();
    private readonly Dictionary<TuneSort, MenuItem> _sortItems = [];
    private PlaylistTune? _playing;
    private double _scale = 1;

    /// <summary>How far a tune is dragged before it moves - less is a click.</summary>
    private const double DragThreshold = 6;

    private PlaylistTune? _dragTune;
    private Point _dragStart;
    private bool _dragging;
    /// <summary>The click that ends a drag is not a click on the tune: it does not play it.</summary>
    private bool _dragged;

    /// <summary>A playlist held to be moved up or down the list, as a tune is.</summary>
    private Playlist? _dragList;
    private Point _dragListStart;
    private bool _draggingList;

    /// <summary>The strip's parts: the playlists above the line the user drags to make them taller
    /// or shorter, the line, and the tunes below it.</summary>
    private readonly Grid _layout = new();
    private readonly GridSplitter _splitter = new();
    private readonly Border _line = new();

    /// <summary>The height the user dragged the playlists to, in pixels; 0 when they have not, and
    /// the playlists take what they need, up to <see cref="PlaylistsShown"/>.</summary>
    private double _playlistsHeight;

    private const double PlaylistsShown = 210, FewestPlaylistPixels = 44, FewestTunePixels = 140;

    /// <summary>The playlists dragged taller or shorter: the height to keep.</summary>
    public event Action<double>? PlaylistsResized;

    /// <summary>A tune chosen to play, and the playlist to go on with after it.</summary>
    public event Action<Playlist, PlaylistTune>? Play;

    /// <summary>A search's hit played: the hits as they are listed, each with its playlist, and which
    /// of them - played on in that order, then on in the last one's playlist.</summary>
    public event Action<IReadOnlyList<(Playlist List, PlaylistTune Tune)>, int>? PlayFound;

    /// <summary>A playlist was made or a folder opened: the strip should be shown, if it is not.</summary>
    public event Action? ShowRequested;

    /// <summary>A playlist was deleted: nothing more is played from it.</summary>
    public event Action<Playlist>? Deleted;

    /// <summary>Whether there is any playlist.</summary>
    public bool HasPlaylists => _lists.Count > 0;

    /// <summary>The playlists, in the order they are listed - not the collections'.</summary>
    public IReadOnlyList<Playlist> Lists => _lists;

    public PlaylistStrip(Window owner)
    {
        _owner = owner;
        _favourites = Favourites.Load();
        foreach (var favourite in _favourites)
            _lists.Add(favourite);

        Width = StripWidth;
        Background = SidPlayerPalette.Brush(SidPlayerPalette.PanelBackground);
        BorderBrush = SidPlayerPalette.Brush(SidPlayerPalette.PanelBorder);
        BorderThickness = new Thickness(0, 0, 1, 0);
        Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                // The rows pad themselves, so all of a row is theirs to click.
                new Setter(ListBoxItem.PaddingProperty, new Thickness(0)),
                new Setter(ListBoxItem.MarginProperty, new Thickness(8, 1)),
                new Setter(ListBoxItem.CornerRadiusProperty, new CornerRadius(6)),
                new Setter(ListBoxItem.MinHeightProperty, 0.0),
            },
        });

        Child = BuildLayout();
        // A playlist chosen while searching ends the search: it is that playlist that is wanted.
        _listBox.SelectionChanged += (_, _) =>
        {
            if (_listBox.SelectedItem is not null)
                LeaveCollection();
            if (Searching)
                _search.Text = "";
            else
                ShowTunes();
        };
        if (_lists.Count > 0)
            _listBox.SelectedIndex = 0;
        ReadHeaders(_favourites.SelectMany(p => p.Tunes), HeadersRead);
        ApplyScale();

        // Scrolled by hand before the view kept is back: the hand wins.
        foreach (var list in new[] { _listBox, _tuneBox })
        {
            list.AddHandler(PointerWheelChangedEvent, (_, _) => _scrolledByHand = true, RoutingStrategies.Tunnel, handledEventsToo: true);
            list.AddHandler(PointerPressedEvent, (_, _) => _scrolledByHand = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
    }

    // ------------------------------------------------------------------ the view kept

    /// <summary>The headers of the playlists' tunes have all been read: each tune's row is as tall
    /// as it will be - a composer's line under its name - so a list can be scrolled to where it was.</summary>
    private bool _headersRead;

    private (ListPlace Playlists, ListPlace Tunes)? _restore;
    private bool _scrolledByHand;

    /// <summary>Where a list is scrolled to: the row at its top, and the pixels of it scrolled past;
    /// a row below zero for none.</summary>
    public readonly record struct ListPlace(int Row, double Into);

    private static ScrollViewer? Scroller(ListBox list) => list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    /// <summary>Where the playlists and the tunes shown are scrolled to.</summary>
    public (ListPlace Playlists, ListPlace Tunes) Places => (TopOf(_listBox), Searching ? new ListPlace(-1, 0) : TopOf(_tuneBox));

    /// <summary>The row at the top of <paramref name="list"/>'s view - the first one any of which shows -
    /// and how far into it the view starts.</summary>
    private static ListPlace TopOf(ListBox list)
    {
        if (Scroller(list) is not { } scroller)
            return new ListPlace(-1, 0);
        var top = new ListPlace(-1, 0);
        double highest = double.MaxValue;
        foreach (var container in list.GetRealizedContainers())
        {
            if (!container.IsVisible || container.TranslatePoint(new Point(0, 0), scroller) is not { } at)
                continue;
            if (at.Y + container.Bounds.Height <= 0 || at.Y >= highest)
                continue;
            highest = at.Y;
            top = new ListPlace(list.IndexFromContainer(container), Math.Max(0, -at.Y));
        }
        return top;
    }

    /// <summary><paramref name="list"/> scrolled so <paramref name="place"/>'s row is at the top, as far
    /// into it as it was.</summary>
    private static void ScrollTo(ListBox list, ListPlace place)
    {
        if (place.Row < 0 || place.Row >= list.ItemCount || Scroller(list) is not { } scroller)
            return;
        list.ScrollIntoView(place.Row);
        list.UpdateLayout();
        if (list.ContainerFromIndex(place.Row) is { } container && container.TranslatePoint(new Point(0, 0), scroller) is { } at)
        {
            scroller.Offset = scroller.Offset.WithY(Math.Max(0, scroller.Offset.Y + at.Y + place.Into));
            list.UpdateLayout();
        }
    }

    /// <summary>
    /// The lists scrolled back to where they were - once every row is as tall as it will be. Scrolled
    /// at once, the rows still without their composers' lines put the tune playing far below the
    /// view when those came in: Lightforce, 48th of Rob Hubbard's tunes, opened on the 26th to 37th.
    /// With nothing kept, below zero, the tune playing is scrolled into view instead. Kept by row, not
    /// by pixels, it opens on the same tunes in a bigger font too.
    /// </summary>
    public void RestoreScroll(ListPlace playlists, ListPlace tunes)
    {
        _restore = (playlists, tunes);
        _scrolledByHand = false;
        if (_headersRead)
            Dispatcher.UIThread.Post(ApplyRestore, DispatcherPriority.Background);
    }

    private void HeadersRead()
    {
        _headersRead = true;
        if (_restore is not null)
            Dispatcher.UIThread.Post(ApplyRestore, DispatcherPriority.Background);
    }

    private void ApplyRestore()
    {
        if (_restore is not { } restore || _scrolledByHand)
            return;
        _restore = null;
        _listBox.UpdateLayout();
        _tuneBox.UpdateLayout();
        ScrollTo(_listBox, restore.Playlists);
        if (restore.Tunes.Row >= 0)
            ScrollTo(_tuneBox, restore.Tunes);
        else if (_playing is not null && Shown?.Tunes.Contains(_playing) == true)
            _tuneBox.ScrollIntoView(_playing);
    }

    /// <summary>1 for the small text, more for bigger.</summary>
    public double TextScale
    {
        get => _scale;
        set
        {
            _scale = value;
            ApplyScale();
        }
    }

    private Control BuildLayout()
    {
        _caption.Text = "PLAYLISTS";
        _caption.FontWeight = FontWeight.Bold;
        _caption.LetterSpacing = 1.5;
        _caption.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        _caption.VerticalAlignment = VerticalAlignment.Center;

        _new.Content = Icon(PlusIcon, 11, 11);
        _new.HorizontalAlignment = HorizontalAlignment.Right;
        _new.Padding = new Thickness(7);
        _new.Click += (_, _) => _ = NewPlaylistAsync(null);
        ToolTip.SetTip(_new, "New playlist");
        AutomationProperties.SetName(_new, "New playlist");
        Quiet(_new);

        var top = new Grid { Margin = new Thickness(18, 6, 10, 6), Children = { _caption, _new } };
        var search = BuildSearch();
        var head = new StackPanel { Children = { search, BuildCollectionRows(), top } };

        Restyle(_listBox);
        _listBox.ItemsSource = _lists;
        _listBox.MaxHeight = PlaylistsShown;
        _listBox.ItemTemplate = new FuncDataTemplate<Playlist>((_, _) => PlaylistRow(), supportsRecycling: true);
        _listBox.AddHandler(PointerPressedEvent, ListDragPressed, RoutingStrategies.Tunnel);
        _listBox.AddHandler(PointerMovedEvent, ListDragMoved, RoutingStrategies.Tunnel);
        _listBox.AddHandler(PointerReleasedEvent, ListDragReleased, RoutingStrategies.Tunnel);
        _listBox.AddHandler(PointerCaptureLostEvent, (_, _) => EndListDrag(), RoutingStrategies.Direct);

        // The line between the playlists and the tunes, dragged up or down to give either more room.
        _line.Height = 1;
        _line.Margin = new Thickness(18, 0);
        _line.VerticalAlignment = VerticalAlignment.Center;
        _line.IsHitTestVisible = false;
        _line.Background = SidPlayerPalette.Brush(SidPlayerPalette.PanelBorder);
        _splitter.ResizeDirection = GridResizeDirection.Rows;
        _splitter.Height = 22;
        _splitter.Background = Brushes.Transparent;
        _splitter.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
        _splitter.Template = new FuncControlTemplate<GridSplitter>((_, _) => new Border { Background = Brushes.Transparent });
        ToolTip.SetTip(_splitter, "Drag to give the playlists or the tunes more room");
        _splitter.PointerEntered += (_, _) => _line.Background = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        _splitter.PointerExited += (_, _) => _line.Background = SidPlayerPalette.Brush(SidPlayerPalette.PanelBorder);
        _splitter.DragStarted += (_, _) => HoldPlaylistsHeight();
        _splitter.DragCompleted += (_, _) =>
        {
            _playlistsHeight = Math.Round(_layout.RowDefinitions[1].ActualHeight);
            PlaylistsResized?.Invoke(_playlistsHeight);
        };

        _heading.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Title);
        _heading.FontWeight = FontWeight.SemiBold;
        _heading.TextTrimming = TextTrimming.CharacterEllipsis;
        _count.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        _count.Margin = new Thickness(0, 2, 0, 0);

        // Round and lit, as a player's play button is: the whole playlist from its first tune - or,
        // the playlist shown being the one playing, pause and play on as the window's own button does.
        // Its size is set with the heading's, in ApplyScale.
        _playAll.HorizontalAlignment = HorizontalAlignment.Right;
        _playAll.VerticalAlignment = VerticalAlignment.Center;
        _playAll.HorizontalContentAlignment = HorizontalAlignment.Center;
        _playAll.VerticalContentAlignment = VerticalAlignment.Center;
        _playAll.Padding = default;
        _playAll.Click += (_, _) =>
        {
            if (ShownPlaying)
            {
                PauseToggled?.Invoke();
                return;
            }
            if (CollectionShown)
            {
                if (_at?.List is { Tunes.Count: > 0 } listed)
                    Play?.Invoke(listed, listed.Tunes[0]);
                return;
            }
            if (Shown is { Tunes.Count: > 0 } playlist)
                Play?.Invoke(playlist, Shuffle ? playlist.Tunes[Random.Shared.Next(playlist.Tunes.Count)] : playlist.Tunes[0]);
        };
        foreach (var (key, colour) in new (string, Color)[]
        {
            ("ButtonBackground", Accent), ("ButtonBackgroundPointerOver", Lighter(Accent)), ("ButtonBackgroundPressed", Accent),
            ("ButtonBackgroundDisabled", SidPlayerPalette.PanelBorder),
            ("ButtonForeground", SidPlayerPalette.Background), ("ButtonForegroundPointerOver", SidPlayerPalette.Background),
            ("ButtonForegroundPressed", SidPlayerPalette.Background), ("ButtonForegroundDisabled", SidPlayerPalette.ControlDisabled),
            ("ButtonBorderBrush", Colors.Transparent), ("ButtonBorderBrushPointerOver", Colors.Transparent),
            ("ButtonBorderBrushPressed", Colors.Transparent), ("ButtonBorderBrushDisabled", Colors.Transparent),
        })
            _playAll.Resources[key] = SidPlayerPalette.Brush(colour);

        var titles = new StackPanel { Margin = new Thickness(0, 0, 40, 0), Children = { _heading, _count } };
        var heading = new Grid { Margin = new Thickness(18, 0, 14, 4), Children = { titles, _playAll } };

        var sorts = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var group in Sorts)
        {
            if (sorts.Items.Count > 0)
                sorts.Items.Add(new Separator());
            foreach (var (sort, name, note) in group)
            {
                var item = Item(name, () => ChooseSort(sort));
                item.ToggleType = MenuItemToggleType.Radio;
                item.GroupName = "Sort";
                if (note is not null)
                    ToolTip.SetTip(item, note);
                _sortItems[sort] = item;
                sorts.Items.Add(item);
            }
        }
        _sort.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Children = { Icon(SortIcon, 11, 10), _sortName },
        };
        _sort.Flyout = sorts;
        _sort.Margin = new Thickness(11, 0, 0, 6);
        _sort.Padding = new Thickness(7, 4);
        _sort.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTip.SetTip(_sort, "Sort the tunes");
        AutomationProperties.SetName(_sort, "Sort the tunes");
        Quiet(_sort);

        _empty.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        _empty.TextWrapping = TextWrapping.Wrap;
        _empty.Margin = new Thickness(18, 8, 18, 0);

        Restyle(_tuneBox);
        _tuneBox.ItemTemplate = new FuncDataTemplate<PlaylistTune>((_, _) => TuneRow(), supportsRecycling: true);
        // Before the rows and the list see the pointer: a press may start a drag.
        _tuneBox.AddHandler(PointerPressedEvent, DragPressed, RoutingStrategies.Tunnel);
        // Enter plays the tune chosen - by the arrows, or by typing its name.
        _tuneBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || _tuneBox.SelectedItem is not PlaylistTune tune)
                return;
            if (Searching)
                PlayHit(tune);
            else if (Shown is { } playlist)
                Play?.Invoke(playlist, tune);
            e.Handled = true;
        };
        _tuneBox.AddHandler(PointerMovedEvent, DragMoved, RoutingStrategies.Tunnel);
        _tuneBox.AddHandler(PointerReleasedEvent, DragReleased, RoutingStrategies.Tunnel);
        _tuneBox.AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Direct);

        var tunes = new DockPanel();
        foreach (var docked in new Control[] { heading, _sort, BuildMusicNav(), _empty })
        {
            DockPanel.SetDock(docked, Dock.Top);
            tunes.Children.Add(docked);
        }
        // A playlist's tunes, or a collection's folders and tunes in their place.
        tunes.Children.Add(new Grid { Children = { _tuneBox, _musicBox, BuildMarkBar() } });

        _layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        _layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto) { MinHeight = FewestPlaylistPixels });
        _layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        _layout.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star) { MinHeight = FewestTunePixels });
        Grid.SetRow(_listBox, 1);
        Grid.SetRow(_line, 2);
        Grid.SetRow(_splitter, 2);
        Grid.SetRow(tunes, 3);
        _layout.Children.Add(head);
        _layout.Children.Add(_listBox);
        _layout.Children.Add(_line);
        _layout.Children.Add(_splitter);
        _layout.Children.Add(tunes);
        _layout.Children.Add(BuildGhost());
        return _layout;
    }

    /// <summary>The playlists' height the user dragged them to, in pixels; 0 for as many as fit in
    /// <see cref="PlaylistsShown"/>.</summary>
    public double PlaylistsHeight
    {
        get => _playlistsHeight;
        set
        {
            _playlistsHeight = Math.Max(0, value);
            if (_playlistsHeight > 0)
            {
                _listBox.MaxHeight = double.PositiveInfinity;
                _layout.RowDefinitions[1].Height = new GridLength(Math.Max(FewestPlaylistPixels, _playlistsHeight), GridUnitType.Pixel);
            }
            else
            {
                _listBox.MaxHeight = PlaylistsShown;
                _layout.RowDefinitions[1].Height = GridLength.Auto;
            }
        }
    }

    /// <summary>A drag of the line starts from the height the playlists have now; from then on they
    /// are as tall as it is dragged, not only as tall as they need.</summary>
    private void HoldPlaylistsHeight()
    {
        var row = _layout.RowDefinitions[1];
        if (row.Height.IsAbsolute)
            return;
        double now = Math.Max(FewestPlaylistPixels, row.ActualHeight);
        _listBox.MaxHeight = double.PositiveInfinity;
        row.Height = new GridLength(now, GridUnitType.Pixel);
    }

    /// <summary>A playlist in the list: a folder or a heart, its name, how many tunes.</summary>
    private Control PlaylistRow()
    {
        var icon = new PathIcon { Data = HeartIcon, Width = 14 * _scale, Height = 14 * _scale, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock
        {
            FontSize = 13 * _scale,
            Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Control),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 8, 0),
        };
        name.Bind(TextBlock.TextProperty, new Binding(nameof(Playlist.Name)));
        var count = new TextBlock
        {
            FontSize = 11 * _scale,
            Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle),
            VerticalAlignment = VerticalAlignment.Center,
        };
        count.Bind(TextBlock.TextProperty, new Binding("Tunes.Count"));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(count, 2);
        grid.Children.Add(icon);
        grid.Children.Add(name);
        grid.Children.Add(count);
        var row = new Border { Padding = new Thickness(10, 7), Background = Brushes.Transparent, Child = grid };

        icon.Bind(PathIcon.ForegroundProperty, new Binding(nameof(Playlist.Heart))
        {
            Converter = new FuncValueConverter<string?, IBrush>(heart => SidPlayerPalette.Brush(HeartColour(heart))),
        });
        row.ContextRequested += (_, e) =>
        {
            e.Handled = true;
            if (row.DataContext is Playlist playlist)
                OpenMenu(row, [Item("Rename...", () => _ = RenameAsync(playlist)),
                               HeartColourItem(playlist),
                               Item("Save as M3U...", () => _ = SaveM3uAsync(playlist)),
                               Item("Delete playlist...", () => _ = DeleteAsync(playlist))]);
        };
        return row;
    }

    /// <summary>The menu's choice of colours for a favourite's heart, each shown as a heart of
    /// its colour, and the one it has ticked.</summary>
    private MenuItem HeartColourItem(Playlist playlist)
    {
        var colours = new MenuItem { Header = "Heart colour" };
        var current = HeartColour(playlist.Heart);
        foreach (var (name, colour) in HeartColours)
        {
            var item = Item(colour == current ? $"{name}  \u2713" : name, () =>
            {
                playlist.Heart = colour == Heart ? null : colour.ToString();
                Favourites.Save(_favourites);
            });
            item.Icon = new PathIcon { Data = HeartIcon, Width = 13, Height = 12, Foreground = SidPlayerPalette.Brush(colour) };
            colours.Items.Add(item);
        }
        return colours;
    }

    /// <summary>The colour kept for a heart; the usual one for none, or for one that cannot be read.</summary>
    private static Color HeartColour(string? kept) => Color.TryParse(kept, out var colour) ? colour : Heart;

    /// <summary>A tune in the list: its number - bars while it plays - its name and author.</summary>
    private Control TuneRow()
    {
        var number = new TextBlock
        {
            FontSize = 11 * _scale,
            Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        number.Bind(TextBlock.TextProperty, new Binding(nameof(PlaylistTune.Number)));
        // Selected, a tick stands in the number's place, or in the bars'.
        MultiBinding When(bool playing) => new()
        {
            Bindings = { new Binding(nameof(PlaylistTune.IsPlaying)), new Binding(nameof(PlaylistTune.IsMarked)) },
            Converter = new FuncMultiValueConverter<bool, bool>(is_ => is_.ToArray() is [var plays, false] && plays == playing),
        };
        number.Bind(IsVisibleProperty, When(playing: false));
        var bars = Icon(BarsIcon, 12 * _scale, 13 * _scale);
        bars.Foreground = SidPlayerPalette.Brush(Accent);
        bars.HorizontalAlignment = HorizontalAlignment.Right;
        bars.Margin = new Thickness(0, 0, 12, 0);
        bars.Bind(IsVisibleProperty, When(playing: true));
        var tickIcon = Icon(CheckIcon, 9 * _scale, 8 * _scale);
        tickIcon.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Background);
        var tick = new Border
        {
            Width = 17 * _scale,
            Height = 17 * _scale,
            CornerRadius = new CornerRadius(8.5 * _scale),
            Background = SidPlayerPalette.Brush(Accent),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0),
            Child = tickIcon,
        };
        tick.Bind(IsVisibleProperty, new Binding(nameof(PlaylistTune.IsMarked)));

        var title = new TextBlock { FontSize = 13 * _scale, TextTrimming = TextTrimming.CharacterEllipsis };
        title.Bind(TextBlock.TextProperty, new Binding(nameof(PlaylistTune.Title)));
        title.Bind(TextBlock.ForegroundProperty, new Binding(nameof(PlaylistTune.IsPlaying))
        {
            Converter = new FuncValueConverter<bool, IBrush>(playing =>
                SidPlayerPalette.Brush(playing ? Accent : SidPlayerPalette.Title)),
        });
        var author = new TextBlock
        {
            FontSize = 11 * _scale,
            Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0),
        };
        author.Bind(TextBlock.TextProperty, new Binding(nameof(PlaylistTune.Author)));
        author.Bind(IsVisibleProperty, new Binding(nameof(PlaylistTune.Author)) { Converter = StringConverters.IsNotNullOrEmpty });

        // A tune of several songs says how many, in a small badge at the end of its row.
        var songs = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(6, 1),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            BorderBrush = SidPlayerPalette.Brush(SidPlayerPalette.PanelBorder),
            Child = new TextBlock { FontSize = 10 * _scale, Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle) },
        };
        ((TextBlock)songs.Child).Bind(TextBlock.TextProperty, new Binding(nameof(PlaylistTune.Songs)) { StringFormat = "{0} songs" });
        songs.Bind(IsVisibleProperty, new Binding(nameof(PlaylistTune.Songs))
        {
            Converter = new FuncValueConverter<int, bool>(count => count > 1),
        });

        // Its length, once it has been played.
        var length = new TextBlock
        {
            FontSize = 11 * _scale,
            Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 0, 0, 0),
        };
        length.Bind(TextBlock.TextProperty, new Binding(nameof(PlaylistTune.Length))
        {
            Converter = new FuncValueConverter<TimeSpan?, string>(t => t is { } known ? $"{(int)known.TotalMinutes}:{known.Seconds:00}" : ""),
        });
        length.Bind(IsVisibleProperty, new Binding(nameof(PlaylistTune.Length)) { Converter = ObjectConverters.IsNotNull });
        var ending = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { length, songs } };

        // What is known about it, in a window of its own - a tap here is not a tap to play it.
        // Grey as the length beside it, bright under the pointer - set on the icon itself, as the
        // button's own colours never reached it and it showed white.
        var infoIcon = Icon(InfoIcon, 14 * _scale, 14 * _scale);
        infoIcon.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        var info = new Button
        {
            Content = infoIcon,
            Padding = new Thickness(5),
            Margin = new Thickness(6, 0, -4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(info, "Info about the file and its songs");
        Quiet(info);
        info.Tapped += (_, e) => e.Handled = true;
        info.PointerEntered += (_, _) => infoIcon.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Title);
        info.PointerExited += (_, _) => infoIcon.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        info.Click += (_, _) =>
        {
            if (info.DataContext is PlaylistTune tune)
                _ = ShowInfoAsync(tune);
        };

        // A search's hit says which playlist it is in.
        var foundIn = new TextBlock
        {
            FontSize = 11 * _scale,
            Foreground = SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(Accent, 200)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0),
        };
        foundIn.Bind(TextBlock.TextProperty, new Binding(nameof(PlaylistTune.FoundIn)) { StringFormat = "in {0}" });
        foundIn.Bind(IsVisibleProperty, new Binding(nameof(PlaylistTune.FoundIn)) { Converter = StringConverters.IsNotNullOrEmpty });
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, author, foundIn } };
        var grid = new Grid
        {
            // Built, not parsed from text: "37,5,*,Auto" - Big font's 37.5 where a comma is the
            // decimal point - is four columns, and the names' was 5 pixels wide.
            ColumnDefinitions =
            {
                new ColumnDefinition(30 * _scale, GridUnitType.Pixel),
                new ColumnDefinition(1, GridUnitType.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
            },
            Children = { number, bars, tick, names, ending, info },
        };
        Grid.SetColumn(names, 1);
        Grid.SetColumn(ending, 2);
        Grid.SetColumn(info, 3);
        var row = new Border { Padding = new Thickness(5, 5, 9, 5), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = grid };
        IValueConverter Tinted(int alpha) => new FuncValueConverter<bool, IBrush>(marked =>
            marked ? SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(Accent, alpha)) : Brushes.Transparent);
        row.Bind(BackgroundProperty, new Binding(nameof(PlaylistTune.IsMarked)) { Converter = Tinted(44) });
        row.Bind(BorderBrushProperty, new Binding(nameof(PlaylistTune.IsMarked)) { Converter = Tinted(110) });

        row.Tapped += (_, _) =>
        {
            if (_dragged || row.DataContext is not PlaylistTune tune)
                return;
            ClearSelection();
            if (CollectionShown)
                OpenMusicItem(tune);
            else if (Searching)
                PlayHit(tune);
            else if (Shown is { } playlist)
                Play?.Invoke(playlist, tune);
        };
        row.ContextRequested += (_, e) =>
        {
            e.Handled = true;
            if (row.DataContext is not PlaylistTune tune)
                return;
            if (CollectionShown)
            {
                OpenMenu(row, MusicMenu(tune));
                return;
            }
            if (_marked.Contains(tune) && Marked is { Count: > 1 } marked)
            {
                OpenMenu(row, MarkedMenu(marked));
                return;
            }
            var add = new MenuItem { Header = "Add to playlist" };
            foreach (var item in AddToItems([tune]))
                add.Items.Add(item);
            var items = new List<Control> { Item("Info...", () => _ = ShowInfoAsync(tune)), add, Item("Set length...", () => _ = SetLengthAsync(tune)), RepeatItem(tune.Path) };
            if (PlaylistOf(tune) is { } playlist)
                items.Add(Item(Searching ? $"Remove from {playlist.Name}" : "Remove from playlist", () => Remove(playlist, tune)));
            OpenMenu(row, items);
        };
        return row;
    }

    /// <summary>A right-click menu, its items made before it opens: one filled as it opens shows
    /// empty - Avalonia has built it by then.</summary>
    private static void OpenMenu(Control target, IReadOnlyList<Control> items)
    {
        var menu = new ContextMenu();
        foreach (var item in items)
            menu.Items.Add(item);
        menu.Open(target);
    }

    // ------------------------------------------------------------------ moving a playlist

    private void ListDragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_listBox).Properties.IsLeftButtonPressed
            || (e.Source as StyledElement)?.DataContext is not Playlist playlist)
            return;
        _dragList = playlist;
        _dragListStart = e.GetPosition(_listBox);
    }

    /// <summary>The playlist held follows the pointer, past the middle of the next one up or down
    /// taking its place - as a tune does in its playlist.</summary>
    private void ListDragMoved(object? sender, PointerEventArgs e)
    {
        if (_dragList is not { } playlist || !_lists.Contains(playlist))
            return;

        var at = e.GetPosition(_listBox);
        if (!_draggingList)
        {
            if (Math.Abs(at.Y - _dragListStart.Y) < DragThreshold)
                return;
            _draggingList = true;
            e.Pointer.Capture(_listBox);
            _listBox.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
            _listBox.SelectedItem = playlist;
        }

        int from = _lists.IndexOf(playlist);
        if (IndexAt(_listBox, at.Y) is { } to && to != from)
        {
            _lists.Move(from, to);
            _listBox.SelectedItem = playlist;
        }
        ScrollNearEdge(_listBox, at.Y);
        e.Handled = true;
    }

    private void ListDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_draggingList)
        {
            e.Pointer.Capture(null);
            e.Handled = true;
        }
        EndListDrag();
    }

    /// <summary>The drag over: the playlists kept in their new order.</summary>
    private void EndListDrag()
    {
        if (_draggingList)
        {
            _favourites.Clear();
            _favourites.AddRange(_lists);
            Favourites.Save(_favourites);
        }
        _dragList = null;
        _draggingList = false;
        _listBox.Cursor = null;
    }

    // ------------------------------------------------------------------ moving a tune

    private void DragPressed(object? sender, PointerPressedEventArgs e)
    {
        _dragged = false;
        _dragTune = null;
        if (!e.GetCurrentPoint(_tuneBox).Properties.IsLeftButtonPressed
            || (e.Source as StyledElement)?.DataContext is not PlaylistTune tune)
            return;
        // With Shift or Ctrl the press selects, and neither plays the tune nor moves the lit row. Its
        // info button is still a button.
        if ((e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is null && MarkPressed(tune, e.KeyModifiers))
        {
            _dragged = true;
            e.Handled = true;
            if (!_marked.Contains(tune))
                return;
        }
        _held = _marked.Contains(tune) ? Marked : [tune];
        _litBefore = _tuneBox.SelectedItem;
        _dragTune = tune;
        _dragStart = e.GetPosition(_tuneBox);
    }

    /// <summary>The tune held follows the pointer: past the middle of the next row up or down, it
    /// takes that row's place. Near the list's top or bottom, the list scrolls. Several held, or a
    /// search's hit, are carried instead: they stay in their places until they are dropped.</summary>
    private void DragMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTune is not { } tune || !Listed.Contains(tune))
            return;

        var playlist = Searching ? null : Shown;
        bool together = _held.Count > 1 || playlist is null;
        var at = e.GetPosition(_tuneBox);
        if (!_dragging)
        {
            if (Math.Abs(at.Y - _dragStart.Y) < DragThreshold)
                return;
            _dragging = _dragged = true;
            e.Pointer.Capture(_tuneBox);
            if (!_marked.Contains(tune))
                ClearSelection();
            if (!together)
            {
                _tuneBox.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
                // Only the user's own order can be moved in: back to it, the tune still held.
                if (playlist!.Sort != TuneSort.Own)
                {
                    playlist.SortBy(TuneSort.Own);
                    ShowSort();
                    _tuneBox.ScrollIntoView(tune);
                }
                _tuneBox.SelectedItem = tune;
                _dragFrom = playlist.Tunes.IndexOf(tune);
            }
            else
                // The press lit the row under it; carried, it is not played: the row lit before is lit again.
                _tuneBox.SelectedItem = _litBefore;
        }

        e.Handled = true;
        // Taken up above the tunes: carried out, to be dropped on another playlist.
        if (at.Y < 0)
        {
            Carry(tune, playlist, e);
            return;
        }
        if (together)
        {
            CarryWithin(e, at);
            return;
        }
        if (_carrying)
            StopCarrying();

        int from = playlist!.Tunes.IndexOf(tune);
        if (IndexAt(_tuneBox, at.Y) is { } to && to != from)
        {
            playlist.Tunes.Move(from, to);
            _tuneBox.SelectedItem = tune;
        }
        ScrollNearEdge(_tuneBox, at.Y);
    }

    private void DragReleased(object? sender, PointerReleasedEventArgs e)
    {
        // Read before the pointer is let go: letting it go ends the drag.
        var drop = _carrying ? _dropOn : null;
        int? place = _carrying ? _dropAt : null;
        var held = _held;
        if (_dragging)
        {
            e.Pointer.Capture(null);
            e.Handled = true;
        }
        EndDrag();
        if (drop is not null)
            _ = AddAllAsync(drop, held);
        else if (place is { } to && Shown is { } playlist)
            MoveHeld(playlist, held, to);
    }

    /// <summary>The drag over: the playlist's new order kept.</summary>
    private void EndDrag()
    {
        if (_dragging && Shown is not null)
            Favourites.Save(_favourites);
        StopCarrying();
        _dragTune = null;
        _held = [];
        _dragging = false;
        _tuneBox.Cursor = null;
    }

    // ------------------------------------------------------------------ carrying tunes to another playlist

    /// <summary>Where the tune held was when the drag began: put back there when it is carried out.</summary>
    private int _dragFrom;

    /// <summary>Whether the tune held is carried out of its playlist, above the tunes.</summary>
    private bool _carrying;

    /// <summary>The playlist the tune carried would be added to if dropped now, and its row, lit.</summary>
    private Playlist? _dropOn;
    private Control? _dropRow;

    /// <summary>Over everything in the strip, the tune carried: see-through, following the pointer.</summary>
    private readonly Canvas _ghostLayer = new() { IsHitTestVisible = false };
    private readonly Border _ghost = new() { IsVisible = false, Opacity = 0.8 };
    private readonly TextBlock _ghostTitle = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _ghostAuthor = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _ghostWhere = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _ghostCount = new();
    private readonly Border _ghostBadge = new();

    private Control BuildGhost()
    {
        _ghost.CornerRadius = new CornerRadius(8);
        _ghost.Padding = new Thickness(10, 6);
        _ghost.Background = SidPlayerPalette.Brush(SidPlayerPalette.Background);
        _ghost.BorderBrush = SidPlayerPalette.Brush(Accent);
        _ghost.BorderThickness = new Thickness(1);
        _ghostTitle.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Title);
        _ghostAuthor.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        _ghostWhere.Foreground = SidPlayerPalette.Brush(Accent);
        _ghostWhere.Margin = new Thickness(0, 3, 0, 0);
        // Several tunes carried: how many, in a round badge before their names.
        _ghostCount.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Background);
        _ghostCount.FontWeight = FontWeight.Bold;
        _ghostCount.HorizontalAlignment = HorizontalAlignment.Center;
        _ghostBadge.Background = SidPlayerPalette.Brush(Accent);
        _ghostBadge.CornerRadius = new CornerRadius(12);
        _ghostBadge.MinWidth = 24;
        _ghostBadge.Padding = new Thickness(7, 3);
        _ghostBadge.Margin = new Thickness(0, 0, 10, 0);
        _ghostBadge.VerticalAlignment = VerticalAlignment.Center;
        _ghostBadge.Child = _ghostCount;
        var names = new StackPanel { Children = { _ghostTitle, _ghostAuthor, _ghostWhere } };
        Grid.SetColumn(names, 1);
        _ghost.Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { _ghostBadge, names } };
        _ghostLayer.Children.Add(_dropLine);
        _ghostLayer.Children.Add(_ghost);
        Grid.SetRowSpan(_ghostLayer, 4);
        return _ghostLayer;
    }

    /// <summary>The tunes held, taken up above the list: one alone back in its place in its playlist,
    /// their see-through likeness following the pointer, and the playlist under it lit when any of
    /// them can be added there.</summary>
    private void Carry(PlaylistTune tune, Playlist? from, PointerEventArgs e)
    {
        if (!_carrying && _held.Count == 1 && from is not null)
        {
            int now = from.Tunes.IndexOf(tune);
            if (now != _dragFrom && _dragFrom >= 0 && _dragFrom < from.Tunes.Count)
            {
                from.Tunes.Move(now, _dragFrom);
                _tuneBox.SelectedItem = tune;
            }
        }
        ShowGhost();
        _dropAt = null;
        _dropLine.IsVisible = false;

        var onList = e.GetPosition(_listBox);
        var (target, row) = PlaylistAt(onList);
        // Counted when the pointer comes to a playlist, not at every step over it.
        if (target != _overList)
        {
            _overList = target;
            _newThere = target is null || target == from ? 0 : NotIn(target, _held).Count;
        }
        bool one = _held.Count == 1;
        _ghostWhere.Text = target is null ? (one ? "Drop on a playlist to add it" : "Drop on a playlist to add them")
            : target == from ? "Already in this playlist"
            : _newThere == 0 ? $"Already in {target.Name}"
            : _newThere == _held.Count ? $"Add to {target.Name}"
            : $"Add {_newThere} to {target.Name}, which has the rest";
        LightDrop(_newThere > 0 ? target : null, _newThere > 0 ? row : null);
        if (onList.Y >= 0 && onList.Y <= _listBox.Bounds.Height)
            ScrollNearEdge(_listBox, onList.Y);
        PlaceGhost(e);
    }

    /// <summary>The playlist the pointer is over while carrying, and how many of the tunes held it has not.</summary>
    private Playlist? _overList;
    private int _newThere;

    /// <summary>The likeness of what is held: a tune's name and author, or how many there are and the
    /// first of them, on what looks like a pile.</summary>
    private void ShowGhost()
    {
        if (_carrying)
            return;
        _carrying = true;
        _overList = null;
        _newThere = 0;
        var first = _held[0];
        bool several = _held.Count > 1;
        _ghostTitle.FontSize = 13 * _scale;
        _ghostAuthor.FontSize = _ghostWhere.FontSize = _ghostCount.FontSize = 11 * _scale;
        _ghostTitle.Text = several ? $"{_held.Count} tunes" : first.Title;
        _ghostAuthor.Text = !several ? first.Author
            : _held.Count == 2 ? $"{first.Title} and {_held[1].Title}" : $"{first.Title} and {_held.Count - 1} more";
        _ghostAuthor.IsVisible = !string.IsNullOrEmpty(_ghostAuthor.Text);
        _ghostBadge.IsVisible = several;
        _ghostCount.Text = _held.Count.ToString();
        _ghost.Opacity = several ? 0.94 : 0.8;
        _ghost.BoxShadow = several ? Pile : default;
        _ghost.IsVisible = true;
        _tuneBox.Cursor = new Cursor(StandardCursorType.DragCopy);
    }

    /// <summary>Two more cards' lower edges under the first, and a soft shadow under them all.</summary>
    private static readonly BoxShadows Pile = BoxShadows.Parse("0 5 0 -2 #FF3A3A58, 0 10 0 -5 #FF2A2A42, 0 14 22 0 #90000000");

    /// <summary>The likeness just right of the pointer and centred on it, inside the strip.</summary>
    private void PlaceGhost(PointerEventArgs e)
    {
        var at = e.GetPosition(_ghostLayer);
        double width = Math.Max(120, _ghostLayer.Bounds.Width - 48);
        _ghost.Width = width;
        Canvas.SetLeft(_ghost, Math.Clamp(at.X - 24, 4, Math.Max(4, _ghostLayer.Bounds.Width - width - 4)));
        // Several are carried just below the pointer: the row or the line they would go to stays in sight.
        Canvas.SetTop(_ghost, _held.Count > 1 ? at.Y + 16 : at.Y - _ghost.Bounds.Height / 2);
    }

    /// <summary>Back among the tunes, or the drag over: the likeness gone, no playlist lit.</summary>
    private void StopCarrying()
    {
        _carrying = false;
        _dropAt = null;
        _dropLine.IsVisible = false;
        _ghost.IsVisible = false;
        LightDrop(null, null);
        if (_dragging)
            _tuneBox.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
    }

    private void LightDrop(Playlist? target, Control? row)
    {
        if (row == _dropRow)
        {
            _dropOn = target;
            return;
        }
        _dropRow?.ClearValue(BackgroundProperty);
        _dropRow = row;
        _dropOn = target;
        if (row is not null)
            row.SetValue(BackgroundProperty, SidPlayerPalette.Brush(Color.FromArgb(0x55, Accent.R, Accent.G, Accent.B)));
    }

    /// <summary>The playlist whose row is at <paramref name="at"/> in the playlists, and the row; none
    /// when the point is outside them.</summary>
    private (Playlist? List, Control? Row) PlaylistAt(Point at)
    {
        if (at.X < 0 || at.Y < 0 || at.X > _listBox.Bounds.Width || at.Y > _listBox.Bounds.Height)
            return (null, null);
        foreach (var playlist in _lists)
        {
            if (_listBox.ContainerFromItem(playlist) is not Control row || !row.IsVisible
                || row.TranslatePoint(default, _listBox) is not { } corner)
                continue;
            if (new Rect(corner, row.Bounds.Size).Contains(at))
                return (playlist, row);
        }
        return (null, null);
    }

    /// <summary>The place in the list of the row at <paramref name="y"/> in it - the first or last
    /// row shown when it is above or below them all.</summary>
    private static int? IndexAt(ListBox list, double y)
    {
        int? first = null, last = null;
        double top = double.MaxValue, bottom = double.MinValue;
        foreach (var container in list.GetRealizedContainers())
        {
            if (container.TranslatePoint(default, list) is not { } origin)
                continue;
            int index = list.IndexFromContainer(container);
            double height = container.Bounds.Height;
            if (y >= origin.Y && y < origin.Y + height)
                return index;
            if (origin.Y < top)
                (top, first) = (origin.Y, index);
            if (origin.Y + height > bottom)
                (bottom, last) = (origin.Y + height, index);
        }
        return y < top ? first : y >= bottom ? last : null;
    }

    private void ScrollNearEdge(ListBox list, double y)
    {
        if (list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroller)
            return;
        double edge = 24 * _scale, step = 12 * _scale;
        if (y < edge)
            scroller.Offset = scroller.Offset.WithY(Math.Max(0, scroller.Offset.Y - step));
        else if (y > list.Bounds.Height - edge)
            scroller.Offset = scroller.Offset.WithY(scroller.Offset.Y + step);
    }

    /// <summary>The playlist whose tunes are shown.</summary>
    private Playlist? Shown => _listBox.SelectedItem as Playlist;

    /// <summary>The name of the playlist shown; null with none.</summary>
    public string? ShownName => _at is { } at ? at.Prefix + (at.Folder?.Path ?? at.Wanted) : Shown?.Name;

    private bool Searching => !string.IsNullOrWhiteSpace(_search.Text);

    /// <summary>The playlist the hit last played is in, chosen when the search ends.</summary>
    private Playlist? _playingIn;

    /// <summary>The playlist a listed tune is in: the hit's own while searching, else the one shown.</summary>
    private Playlist? PlaylistOf(PlaylistTune tune) =>
        Searching ? _found.GetValueOrDefault(tune) : Shown;

    /// <summary>The box at the top of the strip: what is typed finds tunes in every playlist by their
    /// name, composer, group, year or file name - every word somewhere, in any case and with or
    /// without accents. Enter plays the first, Escape or the cross ends it.</summary>
    private Control BuildSearch()
    {
        // A soft pill, as the app's other controls are: filled, no edge until the pointer or the
        // keyboard is on it; then a quiet ring in the accent and the glass lit with it.
        var glass = Icon(SearchIcon, 13, 13, new Thickness(12, 0, 2, 0));
        glass.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        glass.VerticalAlignment = VerticalAlignment.Center;

        var cross = Icon(CrossIcon, 8, 8);
        cross.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        _clearSearch.Content = cross;
        _clearSearch.Width = _clearSearch.Height = 22;
        _clearSearch.Padding = new Thickness(0);
        _clearSearch.HorizontalContentAlignment = HorizontalAlignment.Center;
        _clearSearch.VerticalContentAlignment = VerticalAlignment.Center;
        _clearSearch.Margin = new Thickness(0, 0, 6, 0);
        _clearSearch.VerticalAlignment = VerticalAlignment.Center;
        _clearSearch.IsVisible = false;
        _clearSearch.Click += (_, _) => EndSearch();
        _clearSearch.PointerEntered += (_, _) => cross.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Title);
        _clearSearch.PointerExited += (_, _) => cross.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        ToolTip.SetTip(_clearSearch, "Clear the search - Esc");
        Quiet(_clearSearch);
        _clearSearch.CornerRadius = new CornerRadius(11);

        // The key that leads here, shown while the box is empty and not in use.
        string shortcut = OperatingSystem.IsMacOS() ? "\u2318F" : "Ctrl F";
        var keycap = new Border
        {
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            BorderBrush = SidPlayerPalette.Brush(SidPlayerPalette.PanelBorder),
            Background = SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(SidPlayerPalette.Title, 8)),
            Padding = new Thickness(5, 1, 5, 2),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = shortcut,
                FontSize = 10,
                FontWeight = FontWeight.SemiBold,
                Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle),
            },
        };

        void Lit()
        {
            bool typed = !string.IsNullOrEmpty(_search.Text), active = _search.IsFocused || _search.IsKeyboardFocusWithin;
            _clearSearch.IsVisible = typed;
            keycap.IsVisible = !typed && !active;
            glass.Foreground = SidPlayerPalette.Brush(active || typed ? Accent : SidPlayerPalette.Subtitle);
        }
        _search.GotFocus += (_, _) => Lit();
        _search.LostFocus += (_, _) => Lit();
        _search.TextChanged += (_, _) => Lit();

        _search.Watermark = SearchHint;
        _search.InnerLeftContent = glass;
        _search.InnerRightContent = new Panel { Children = { keycap, _clearSearch } };
        _search.FontSize = 13;
        _search.Height = 36;
        _search.MinHeight = 36;
        _search.Padding = new Thickness(8, 0, 4, 0);
        _search.Margin = new Thickness(12, 14, 12, 4);
        _search.CornerRadius = new CornerRadius(18);
        _search.BorderThickness = new Thickness(1);
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        _search.CaretBrush = SidPlayerPalette.Brush(Accent);
        AutomationProperties.SetName(_search, "Search playlists");
        foreach (var (key, colour) in new (string, Color)[]
        {
            ("TextControlBackground", SidPlayerPalette.WithAlpha(SidPlayerPalette.Title, 10)),
            ("TextControlBackgroundPointerOver", SidPlayerPalette.WithAlpha(SidPlayerPalette.Title, 16)),
            ("TextControlBackgroundFocused", SidPlayerPalette.WithAlpha(SidPlayerPalette.Title, 14)),
            ("TextControlForeground", SidPlayerPalette.Title), ("TextControlForegroundPointerOver", SidPlayerPalette.Title),
            ("TextControlForegroundFocused", SidPlayerPalette.Title),
            ("TextControlPlaceholderForeground", SidPlayerPalette.Subtitle), ("TextControlPlaceholderForegroundPointerOver", SidPlayerPalette.Subtitle),
            ("TextControlPlaceholderForegroundFocused", SidPlayerPalette.WithAlpha(SidPlayerPalette.Subtitle, 150)),
            ("TextControlBorderBrush", Colors.Transparent),
            ("TextControlBorderBrushPointerOver", SidPlayerPalette.PanelBorder),
            ("TextControlBorderBrushFocused", SidPlayerPalette.WithAlpha(Accent, 150)),
            ("TextControlSelectionHighlightColor", SidPlayerPalette.WithAlpha(Accent, 110)),
        })
            _search.Resources[key] = SidPlayerPalette.Brush(colour);
        // Fluent thickens a focused box's lower edge: one pixel all round instead.
        _search.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
        _search.Resources["TextControlBorderThemeThickness"] = new Thickness(1);
        Lit();

        _search.TextChanged += (_, _) =>
        {
            if (CollectionShown)
            {
                ShowMusicView();
                return;
            }
            if (!Searching && _playingIn is { } playlist && Shown != playlist)
            {
                // The search over, the playlist of the tune played from it is the one shown.
                _playingIn = null;
                ForgetHits();
                _listBox.SelectedItem = playlist;
                return;
            }
            ShowTunes();
        };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                EndSearch();
                e.Handled = true;
            }
            else if (CollectionShown && e.Key is Key.Enter or Key.Down)
            {
                if (e.Key == Key.Enter && _at?.List is { Tunes.Count: > 0 } listed)
                    Play?.Invoke(listed, listed.Tunes[0]);
                else if (e.Key == Key.Down && _musicBox.ItemCount > 0)
                {
                    _musicBox.SelectedIndex = 0;
                    (_musicBox.ContainerFromIndex(0) as Control)?.Focus();
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && _hits.Count > 0)
            {
                PlayHit(_hits[0]);
                e.Handled = true;
            }
            else if (e.Key == Key.Down && _hits.Count > 0)
            {
                _tuneBox.SelectedIndex = 0;
                (_tuneBox.ContainerFromIndex(0) as Control)?.Focus();
                e.Handled = true;
            }
        };
        return _search;
    }

    /// <summary>A hit played, and the hits after it to follow it.</summary>
    private void PlayHit(PlaylistTune tune)
    {
        var run = _hits.Where(_found.ContainsKey).Select(t => (_found[t], t)).ToList();
        int at = run.FindIndex(h => h.t == tune);
        if (at >= 0)
            PlayFound?.Invoke(run, at);
    }

    /// <summary>The search box focused, its text chosen to type over - Ctrl+F.</summary>
    public void FocusSearch()
    {
        _search.Focus();
        _search.SelectAll();
    }

    /// <summary>The search ended: its box empty, and the playlist shown again.</summary>
    public void EndSearch()
    {
        _search.Text = "";
        _owner.Focus();
    }

    /// <summary>The tunes the search finds, in the playlists' order, each saying where it is.</summary>
    private void ShowHits()
    {
        var words = _search.Text!.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var compare = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
        const System.Globalization.CompareOptions exact = System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreWidth;
        const System.Globalization.CompareOptions loose = exact | System.Globalization.CompareOptions.IgnoreNonSpace;
        // A word in plain letters finds them with or without marks - "motorhead" finds Motörhead -
        // but a word typed with ø, ü or å means that letter: ignoring its marks would make "ø" an
        // "o" and find nearly every tune.
        var options = words.ToDictionary(word => word, word => word.Any(c => c > '\u007F') ? exact : loose);
        ForgetHits();
        var hits = new List<PlaylistTune>();
        foreach (var playlist in _lists)
            foreach (var tune in playlist.Tunes)
            {
                string text = $"{tune.Title} {tune.Author} {tune.Group} {tune.Year} {System.IO.Path.GetFileNameWithoutExtension(tune.Path)}";
                if (words.All(word => compare.IndexOf(text, word, options[word]) >= 0))
                {
                    hits.Add(tune);
                    _found[tune] = playlist;
                    tune.FoundIn = playlist.Name;
                }
            }
        _hits = hits;
        _tuneBox.ItemsSource = hits;
        _heading.Text = "Search";
        _playAll.IsVisible = false;
        _sort.IsVisible = false;
        _empty.Text = $"No tune in the playlists matches \u201c{_search.Text!.Trim()}\u201d - by its name, composer, group, year or file name.";
        _empty.IsVisible = hits.Count == 0;
        Count();
        if (_playing is not null && hits.Contains(_playing))
            _tuneBox.SelectedItem = _playing;
        KeepListedSelected();
    }

    /// <summary>The last search's hits no longer say where they were found.</summary>
    private void ForgetHits()
    {
        foreach (var tune in _found.Keys)
            tune.FoundIn = null;
        _found.Clear();
        _hits = [];
    }

    /// <summary>The playlist called <paramref name="name"/>; null when there is none.</summary>
    public Playlist? Find(string? name) =>
        name is null ? null : _lists.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The playlist called <paramref name="name"/> shown, if there is one - as the program
    /// starts. A collection's folder is shown again only when its list is on this computer: the
    /// program does not start waiting on HVSC or Modland online - the first playlist then.</summary>
    public void Show(string? name)
    {
        if (_browsed.FirstOrDefault(b => name?.StartsWith(b.Prefix, StringComparison.Ordinal) == true) is { } browsed)
        {
            if (browsed.Row.IsVisible && browsed.Source.ListHere)
                ShowCollection(browsed.Source, name![browsed.Prefix.Length..]);
            else if (_listBox.SelectedItem is null && _lists.Count > 0)
                _listBox.SelectedIndex = 0;
            return;
        }
        if (Find(name) is { } playlist)
            _listBox.SelectedItem = playlist;
    }

    private void ShowTunes()
    {
        LeaveSelection();
        if (CollectionShown)
        {
            ShowMusicView();
            return;
        }
        if (Searching)
        {
            ShowHits();
            return;
        }
        ForgetHits();
        var playlist = Shown;
        _tuneBox.ItemsSource = playlist?.Tunes;
        _heading.Text = playlist?.Name ?? "";
        _playAll.IsEnabled = playlist is { Tunes.Count: > 0 };
        _playAll.IsVisible = playlist is not null;
        LightPlayAll();
        _empty.Text = playlist is null
            ? "No playlists yet. Drop a folder of .sid tunes on the window, or open one from the menu, to play them all as a playlist - or start one of favourites with +."
            : "No tunes yet. Play one, then add it here with Add to playlist - or right-click a tune in another playlist.";
        _empty.IsVisible = playlist is null or { Tunes.Count: 0 };
        _sort.IsVisible = playlist is { Tunes.Count: > 0 };
        ShowSort();
        Count();
        if (_playing is not null && playlist?.Tunes.Contains(_playing) == true)
            _tuneBox.SelectedItem = _playing;
        KeepListedSelected();
    }

    /// <summary>The shown playlist in this order, and the tune playing still lit and in view. A
    /// favourite keeps its sort.</summary>
    private void ChooseSort(TuneSort sort)
    {
        if (Shown is not { } playlist)
            return;
        playlist.SortBy(sort);
        Favourites.Save(_favourites);
        ShowSort();
        LightPlaying(playlist);
    }

    private void ShowSort()
    {
        var sort = Shown?.Sort ?? TuneSort.Own;
        foreach (var (each, item) in _sortItems)
            item.IsChecked = each == sort;
        _sortName.Text = _sortItems.TryGetValue(sort, out var chosen) ? (string?)chosen.Header : "";
    }

    /// <summary>Sorting empties the list's selection: the tune playing chosen again, and in view.</summary>
    private void LightPlaying(Playlist playlist)
    {
        if (Shown == playlist && _playing is not null && playlist.Tunes.Contains(_playing))
        {
            _tuneBox.SelectedItem = _playing;
            _tuneBox.ScrollIntoView(_playing);
        }
    }

    /// <summary>The song to play first of a tune, kept with the favourites; null, the tune's own.</summary>
    public void ChooseFirstSong(string path, int? song)
    {
        Favourites.SetFirstSong(path, song);
        Favourites.Save(_favourites);
    }

    /// <summary>How many times in all a tune plays, until another tune is played: null, once.</summary>
    public static void ChooseRepeat(string path, int? times) => Favourites.SetRepeat(path, times);

    /// <summary>The times a tune may be set to play in all; <see cref="Favourites.Forever"/>, on and on.</summary>
    public static readonly (int? Times, string Name)[] RepeatChoices =
    [
        (null, "Play once"), (2, "Twice"), (3, "3 times"), (4, "4 times"), (5, "5 times"), (10, "10 times"),
        (Favourites.Forever, "Forever"),
    ];

    /// <summary>A tune's repeat chosen from its right-click: the window's repeat button shows it, if
    /// that tune is playing - its path.</summary>
    public event Action<string>? RepeatChosen;

    /// <summary>"Repeat tune" in a tune's right-click: the repeat button's choices, the tune's own ticked.</summary>
    private MenuItem RepeatItem(string path)
    {
        var current = Favourites.Repeat(path);
        var repeat = new MenuItem { Header = "Repeat tune" };
        foreach (var (times, name) in RepeatChoices)
        {
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.Radio, GroupName = "RepeatTune", IsChecked = times == current };
            item.Click += (_, _) =>
            {
                ChooseRepeat(path, times);
                RepeatChosen?.Invoke(path);
            };
            repeat.Items.Add(item);
        }
        return repeat;
    }

    private async Task ShowInfoAsync(PlaylistTune tune)
    {
        if (!await FetchMusicAsync(tune))
            return;
        if (TopLevel.GetTopLevel(this) is Window owner)
            await InfoWindow.ShowAsync(owner, tune.Path);
    }

    /// <summary>A song's length set by hand, from a tune's right-click: kept in songlengths.json, and
    /// shown and played to at once - its tune's path.</summary>
    public event Action<string>? LengthSet;

    private async Task SetLengthAsync(PlaylistTune tune)
    {
        byte[] bytes;
        SidFile? file;
        try
        {
            // A recording is known by its start, as the window knows it: it may be an hour long.
            bytes = MagPlaySid.Video.Films.IsRecordingName(tune.Path) ? await Task.Run(() => Playlist.RecordingKey(tune.Path))
                : await Task.Run(() => SidFile.ReadFile(tune.Path));
            file = SidFile.Looks(bytes) ? SidFile.Parse(bytes) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SidPlaybackException)
        {
            return;
        }
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        string key = SongLengths.KeyOf(bytes), history = TuneHistory.KeyOf(bytes);
        string name = string.IsNullOrWhiteSpace(file?.Author) ? tune.Title : $"{tune.Title} by {file.Author.Trim()}";
        (TimeSpan? Length, bool Own) LengthOf(int song) =>
            SongLengths.User(key, tune.Path, song) is { } own ? (own, true)
            : (TuneHistory.Of(history)?.Lengths.TryGetValue(song, out double seconds) == true ? TimeSpan.FromSeconds(seconds)
               : SongLengths.Hvsc(key, song), false);

        int first = Favourites.FirstSong(tune.Path) ?? file?.StartSong ?? 1;
        if (await LengthWindow.AskAsync(owner, name, Math.Max(1, file?.Songs ?? 1), first, LengthOf) is not { } chosen)
            return;
        SongLengths.SetUser(key, tune.Path, name, chosen.Song, chosen.Length);
        if (chosen.Length is { } length)
            TuneHistory.Measured(history, chosen.Song, length);
        else
            TuneHistory.Forget(history, chosen.Song);
        Measured(history);
        LengthSet?.Invoke(tune.Path);
    }

    /// <summary>A tune's length measured: shown wherever the tune is listed.</summary>
    public void Measured(string key)
    {
        var length = TuneHistory.Of(key)?.Length;
        foreach (var tune in _lists.SelectMany(p => p.Tunes).Concat(_browsed.SelectMany(b => b.Tunes.Values)).Where(t => t.Key == key))
            tune.Length = length;
    }

    private void Count()
    {
        if (CollectionShown)
            return;
        if (Searching)
        {
            int lists = _found.Values.Distinct().Count();
            _count.Text = _hits.Count == 0 ? "Nothing found"
                : $"{(_hits.Count == 1 ? "1 tune" : $"{_hits.Count} tunes")} in {(lists == 1 ? "1 playlist" : $"{lists} playlists")}";
            return;
        }
        var playlist = Shown;
        _count.Text = playlist is null ? "" : playlist.Tunes.Count == 1 ? "1 tune" : $"{playlist.Tunes.Count} tunes";
        if (playlist is not null && _downloads.TryGetValue(playlist, out var download))
            _count.Text += $" - downloading {download.Done + download.Failed} of {download.Total}";
    }

    /// <summary>A folder's tunes as a playlist of its own, kept with the others and shown, with
    /// their names read while it plays. The folder opened again, with the same tunes, is the
    /// playlist it made before, if that still has the folder's name; else a new one beside it.</summary>
    public Playlist AddFolder(string name, IReadOnlyList<string> paths)
    {
        var same = _favourites.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)
            && p.Tunes.Count == paths.Count
            && p.OwnOrder.Select(t => t.Path).SequenceEqual(paths, StringComparer.OrdinalIgnoreCase));
        if (same is not null)
        {
            ShowRequested?.Invoke();
            _listBox.SelectedItem = same;
            return same;
        }

        string unique = name;
        for (int n = 2; _favourites.Any(p => string.Equals(p.Name, unique, StringComparison.OrdinalIgnoreCase)); n++)
            unique = $"{name} {n}";
        var playlist = new Playlist(unique, paths);
        _favourites.Add(playlist);
        _lists.Add(playlist);
        Favourites.Save(_favourites);
        ShowRequested?.Invoke();
        _listBox.SelectedItem = playlist;
        ReadHeaders(playlist.Tunes);
        return playlist;
    }

    /// <summary>Whether playlists play shuffled: the play button then starts on a tune at random.</summary>
    public bool Shuffle { get; set; }

    /// <summary>The playlist the tune playing is played in; null when a tune plays on its own.</summary>
    private Playlist? _playingList;

    /// <summary>Whether what plays is paused, as the window's play button shows it.</summary>
    private bool _paused;

    /// <summary>The play button pressed on the playlist that is playing: pause it, or play on.</summary>
    public event Action? PauseToggled;

    /// <summary>The list the play button plays: the playlist shown, or the collection's folder or
    /// search shown; none while the playlists are searched.</summary>
    private Playlist? ListShown => CollectionShown ? _at?.List : Searching ? null : Shown;

    /// <summary>Whether the list shown is the one playing - its play button then pauses.</summary>
    private bool ShownPlaying => ListShown is { } list && list == _playingList;

    /// <summary>What plays paused, or playing: the play button shows pause while the playlist shown plays.</summary>
    public void ShowPaused(bool paused)
    {
        _paused = paused;
        LightPlayAll();
    }

    /// <summary>The play button as play or pause, sized with the heading.</summary>
    private void LightPlayAll()
    {
        bool playing = ShownPlaying;
        bool pause = playing && !_paused;
        double side = 10 * _scale;
        _playAll.Content = pause
            ? Icon(PauseIcon, side * 0.8, side)
            : Icon(PlayIcon, side * 0.85, side, new Thickness(2 * _scale, 0, 0, 0));
        string tip = pause ? "Pause"
            : playing ? "Play on"
            : CollectionShown ? (Searching ? "Play the tunes found" : "Play the folder's tunes")
            : "Play the playlist";
        ToolTip.SetTip(_playAll, tip);
        AutomationProperties.SetName(_playAll, tip);
    }

    /// <summary>The tune playing lit, wherever it is; its playlist's tunes shown and scrolled to it.</summary>
    public void ShowPlaying(Playlist? playlist, PlaylistTune? tune)
    {
        if (_playing is not null)
            _playing.IsPlaying = false;
        _playing = tune;
        _playingList = tune is null ? null : playlist;
        LightPlayAll();
        if (tune is null)
            return;

        tune.IsPlaying = true;
        if (IsMusicList(playlist))
        {
            // One of a collection's: lit where it is listed, if it is.
            if (_at?.List?.Tunes.Contains(tune) == true)
            {
                _musicBox.SelectedItem = tune;
                _musicBox.ScrollIntoView(tune);
            }
            return;
        }
        if (Searching)
        {
            // Played while searching - a hit, or the next in a hit's playlist: the hits stay, and
            // its playlist is shown once the search ends.
            _playingIn = playlist;
            if (_found.ContainsKey(tune))
                _tuneBox.SelectedItem = tune;
            return;
        }
        if (playlist is not null && Shown != playlist)
            _listBox.SelectedItem = playlist;
        _tuneBox.SelectedItem = tune;
        _tuneBox.ScrollIntoView(tune);
    }

    /// <summary>The favourites to add a tune to - one already holding it ticked and not offered
    /// again - and a new playlist for it. <paramref name="key"/> is its key in <see cref="TuneHistory"/>.</summary>
    public IEnumerable<Control> AddToItems(string path, string? key) => AddToItems([new PlaylistTune(path) { Contents = key }]);

    /// <summary>The same for several tunes: ticked is a playlist that holds them all.</summary>
    private IEnumerable<Control> AddToItems(IReadOnlyList<PlaylistTune> tunes)
    {
        foreach (var favourite in _favourites)
        {
            bool holds = NotIn(favourite, tunes).Count == 0;
            var item = Item(favourite.Name, () => _ = AddAllAsync(favourite, tunes));
            item.IsEnabled = !holds;
            if (holds)
            {
                item.ToggleType = MenuItemToggleType.CheckBox;
                item.IsChecked = true;
            }
            yield return item;
        }
        if (_favourites.Count > 0)
            yield return new Separator();
        yield return Item("New playlist...", () => _ = NewPlaylistAsync(tunes));
    }

    /// <summary>Those of the tunes the playlist does not hold, each once. It holds a tune when it has
    /// the file, or another that is the same to the byte: a tune often lies in several folders.</summary>
    private static List<PlaylistTune> NotIn(Playlist playlist, IReadOnlyList<PlaylistTune> tunes)
    {
        var files = playlist.Tunes.Select(t => t.Path).ToHashSet(Playlist.PathComparer);
        var contents = playlist.Tunes.Select(t => t.Contents).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return tunes.Where(t => files.Add(t.Path) && (t.Contents is not { } held || contents.Add(held))).ToList();
    }

    /// <summary>Tunes added at the end of a playlist, in the order given; those it holds are left out.</summary>
    private async Task AddAllAsync(Playlist favourite, IReadOnlyList<PlaylistTune> tunes)
    {
        // A tune just opened or fetched may not have been read yet, and what is in it tells whether the
        // playlist has it.
        if (tunes.Where(t => t.Contents is null).ToList() is { Count: > 0 } unread)
        {
            var read = await Task.Run(() => unread.ConvertAll(t => t.ReadHeader()?.Key));
            for (int i = 0; i < unread.Count; i++)
                unread[i].Contents = read[i];
            if (!_favourites.Contains(favourite))
                return;
        }

        var added = NotIn(favourite, tunes).ConvertAll(t => new PlaylistTune(t.Path) { Contents = t.Contents });
        if (added.Count > 0)
        {
            favourite.AddAll(added);
            ReadHeaders(added);
            Favourites.Save(_favourites);
            if (Shown == favourite)
                ShowTunes();
        }
        if (_marked.Count > 0)
            ShowMarkBar(added.Count == 0 ? $"Already in {favourite.Name}"
                : added.Count == tunes.Count ? $"Added to {favourite.Name}"
                : $"Added {added.Count} of {tunes.Count}");
    }

    private void RemoveAll(Playlist favourite, IReadOnlyList<PlaylistTune> tunes)
    {
        KeepingView(() => favourite.RemoveAll(tunes));
        Favourites.Save(_favourites);
        ShowTunes();
    }

    private void Remove(Playlist favourite, PlaylistTune tune)
    {
        favourite.Remove(tune);
        Favourites.Save(_favourites);
        ShowTunes();
    }

    /// <summary>A new favourite playlist, named by the user - with <paramref name="tunes"/> in it
    /// when some are given - shown.</summary>
    private async Task NewPlaylistAsync(IReadOnlyList<PlaylistTune>? tunes)
    {
        string suggestion = "Favourites";
        for (int n = 2; _favourites.Any(p => string.Equals(p.Name, suggestion, StringComparison.OrdinalIgnoreCase)); n++)
            suggestion = $"Favourites {n}";

        if (await MessageWindow.PromptAsync(_owner, "New playlist", "A name for the playlist:", suggestion, "Create") is not { } name)
            return;

        var playlist = new Playlist(name, []);
        _favourites.Add(playlist);
        _lists.Add(playlist);
        if (tunes is not null)
            await AddAllAsync(playlist, tunes);
        Favourites.Save(_favourites);
        ShowRequested?.Invoke();
        _listBox.SelectedItem = playlist;
    }

    private async Task RenameAsync(Playlist playlist)
    {
        if (await MessageWindow.PromptAsync(_owner, "Rename playlist", "A new name for the playlist:", playlist.Name, "Rename") is not { } name)
            return;
        playlist.Name = name;
        Favourites.Save(_favourites);
        if (Shown == playlist)
            _heading.Text = name;
    }

    /// <summary>The playlist saved as an M3U - or M3U8 - for other players, its tunes in the order
    /// shown; their paths from the list's folder when they are in it.</summary>
    private async Task SaveM3uAsync(Playlist playlist)
    {
        string suggested = string.Concat(playlist.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        try
        {
            var target = await _owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = $"Save {playlist.Name} as a playlist file",
                SuggestedFileName = suggested.Length > 0 ? suggested : "Playlist",
                DefaultExtension = "m3u",
                FileTypeChoices = [new FilePickerFileType("M3U playlist") { Patterns = ["*.m3u"] }, new FilePickerFileType("M3U8 playlist (UTF-8)") { Patterns = ["*.m3u8"] }],
                ShowOverwritePrompt = true,
            });
            if (target is null)
                return;
            string? folder = target.TryGetLocalPath() is { } local ? Path.GetDirectoryName(Path.GetFullPath(local)) : null;
            var bytes = new System.Text.UTF8Encoding(false).GetBytes(M3u.Write(playlist.Name, playlist.Tunes.ToList(), folder));
            await using var stream = await target.OpenWriteAsync();
            if (stream.CanSeek)
                stream.SetLength(0);
            await stream.WriteAsync(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            await MessageWindow.ShowAsync(_owner, "Cannot save the playlist", ex.Message);
        }
    }

    private async Task DeleteAsync(Playlist playlist)
    {
        if (!await MessageWindow.AskAsync(_owner, "Delete playlist",
                $"Delete the playlist \"{playlist.Name}\"? Its tunes stay where they are; only the list goes.", "Delete", "Cancel"))
            return;
        Delete(playlist);
    }

    /// <summary>The playlist gone, from the strip and from what is kept; nothing played from it after.</summary>
    private void Delete(Playlist playlist)
    {
        _favourites.Remove(playlist);
        _lists.Remove(playlist);
        Favourites.Save(_favourites);
        if (_playingIn == playlist)
            _playingIn = null;
        Deleted?.Invoke(playlist);
        if (_listBox.SelectedItem is null && _lists.Count > 0 && !CollectionShown)
            _listBox.SelectedIndex = 0;
        ShowTunes();
    }

    /// <summary>Names and authors from the tunes' headers, read off the UI thread and shown as they
    /// come; a sorted playlist sorted again when they are all in, as it sorts by them.</summary>
    private void ReadHeaders(IEnumerable<PlaylistTune> tunes, Action? done = null)
    {
        var list = tunes.ToList();
        Task.Run(() =>
        {
            foreach (var tune in list)
            {
                if (tune.ReadHeader() is { } header)
                    Dispatcher.UIThread.Post(() => tune.Take(header), DispatcherPriority.Background);
                // One of a collection's - from an M3U, or added from it - fetched only when played: as
                // the collection's list has it till then.
                else if (!File.Exists(tune.Path) && MusicSource.Listed(tune.Path) is { } hit)
                    Dispatcher.UIThread.Post(() => DescribeFromList(tune, hit), DispatcherPriority.Background);
            }
            Dispatcher.UIThread.Post(() =>
            {
                foreach (var playlist in _lists.Where(p => p.Sort != TuneSort.Own && p.Tunes.Any(list.Contains)))
                {
                    if (_dragging && Shown == playlist)
                        continue;
                    playlist.Resort();
                    LightPlaying(playlist);
                }
                done?.Invoke();
            }, DispatcherPriority.Background);
        });
    }

    private void ApplyScale()
    {
        _markCount.FontSize = _markText.FontSize = _markAddText.FontSize = 12 * _scale;
        _caption.FontSize = 11 * _scale;
        _heading.FontSize = 18 * _scale;
        // The play button about the height of the playlist's name and its count beside it.
        _playAll.Width = _playAll.Height = 30 * _scale;
        _playAll.CornerRadius = new CornerRadius(15 * _scale);
        LightPlayAll();
        _count.FontSize = 12 * _scale;
        _empty.FontSize = 12 * _scale;
        _sortName.FontSize = 12 * _scale;
        foreach (var browsed in _browsed)
        {
            browsed.RowName.FontSize = 13 * _scale;
            browsed.RowCount.FontSize = 11 * _scale;
        }
        _musicWay.FontSize = 12 * _scale;
        _musicBox.ItemsSource = null;
        Width = StripWidth * (1 + (_scale - 1) / 2);
        // The rows are made at the size: made again.
        var selected = _listBox.SelectedItem;
        _listBox.ItemsSource = null;
        _listBox.ItemsSource = _lists;
        _listBox.SelectedItem = selected;
        ShowTunes();
    }

    // ------------------------------------------------------------------ looks

    /// <summary>A list in the strip's colours: see-through, rows lit softly on hover, the chosen
    /// one in the accent.</summary>
    private static void Restyle(ListBox list)
    {
        list.Background = Brushes.Transparent;
        list.BorderThickness = new Thickness(0);
        foreach (var (key, colour) in new (string, Color)[]
        {
            ("SystemControlHighlightListLowBrush", SidPlayerPalette.WithAlpha(SidPlayerPalette.Title, 14)),
            ("SystemControlHighlightListMediumBrush", SidPlayerPalette.WithAlpha(SidPlayerPalette.Title, 24)),
            ("SystemControlHighlightListAccentLowBrush", SidPlayerPalette.WithAlpha(Accent, 38)),
            ("SystemControlHighlightListAccentMediumBrush", SidPlayerPalette.WithAlpha(Accent, 52)),
            ("SystemControlHighlightListAccentHighBrush", SidPlayerPalette.WithAlpha(Accent, 64)),
        })
            list.Resources[key] = SidPlayerPalette.Brush(colour);
    }

    /// <summary>A button that is only its icon until the pointer is on it.</summary>
    private static void Quiet(Button button)
    {
        button.CornerRadius = new CornerRadius(6);
        foreach (var (key, colour) in new (string, Color)[]
        {
            ("ButtonBackground", Colors.Transparent), ("ButtonBackgroundPointerOver", SidPlayerPalette.WithAlpha(SidPlayerPalette.Title, 20)),
            ("ButtonBackgroundPressed", SidPlayerPalette.WithAlpha(SidPlayerPalette.Title, 30)),
            ("ButtonForeground", SidPlayerPalette.Subtitle), ("ButtonForegroundPointerOver", SidPlayerPalette.Title),
            ("ButtonForegroundPressed", SidPlayerPalette.Title),
            ("ButtonBorderBrush", Colors.Transparent), ("ButtonBorderBrushPointerOver", Colors.Transparent),
            ("ButtonBorderBrushPressed", Colors.Transparent),
        })
            button.Resources[key] = SidPlayerPalette.Brush(colour);
    }

    private static PathIcon Icon(Geometry data, double width, double height, Thickness margin = default) =>
        new() { Data = data, Width = width, Height = height, Margin = margin };

    /// <summary>The heart the window's Add to playlist button wears.</summary>
    public static PathIcon HeartGlyph() => new()
    {
        Data = HeartIcon,
        Width = 13,
        Height = 12,
        Foreground = SidPlayerPalette.Brush(Heart),
    };

    private static Color Lighter(Color colour) =>
        Color.FromRgb((byte)((colour.R + 255) / 2), (byte)((colour.G + 255) / 2), (byte)((colour.B + 255) / 2));

    private static MenuItem Item(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }
}
