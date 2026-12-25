using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MagPlaySid.Player;

namespace MagPlaySid;

/// <summary>
/// Several tunes selected in the list, to be carried or added to a playlist together. Shift and a
/// click selects from the tune playing - or the one clicked last - to the one clicked; Ctrl (Cmd on
/// a Mac) and a click takes one in or out. It is apart from the list's own chosen row, which is the
/// tune playing and moves on with the music. A small bar over the end of the list says how many
/// there are, and what can be done with them.
/// </summary>
internal sealed partial class PlaylistStrip
{
    private static readonly Geometry CheckIcon = Geometry.Parse("M0,4.6 L1.4,3.2 L3.8,5.6 L8.6,0.8 L10,2.2 L3.8,8.4 Z");

    private readonly HashSet<PlaylistTune> _marked = [];

    /// <summary>The tune a selection reaches from when Shift is held.</summary>
    private PlaylistTune? _markFrom;

    /// <summary>What the selection was made in - a playlist, or a search's words: another ends it.</summary>
    private object? _markedIn;

    private readonly Border _markBar = new() { IsVisible = false, Opacity = 0 };
    private readonly TextBlock _markCount = new();
    private readonly TextBlock _markText = new();
    private readonly TextBlock _markAddText = new() { Text = "Add to..." };

    /// <summary>The tunes listed now: the playlist's shown, or a search's hits.</summary>
    private IReadOnlyList<PlaylistTune> Listed =>
        CollectionShown ? [] : Searching ? _hits : Shown is { } playlist ? playlist.Tunes : [];

    /// <summary>The tunes selected, in the order they are listed.</summary>
    private List<PlaylistTune> Marked => _marked.Count == 0 ? [] : Listed.Where(_marked.Contains).ToList();

    private static KeyModifiers OneByOne => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>A press on a tune with Shift or Ctrl held changes the selection. False for a press
    /// with neither, which is left to play the tune or to drag it.</summary>
    private bool MarkPressed(PlaylistTune tune, KeyModifiers keys)
    {
        bool range = keys.HasFlag(KeyModifiers.Shift), one = keys.HasFlag(OneByOne);
        if (!range && !one)
            return false;

        var listed = Listed;
        if (range)
        {
            // From where the selection began; with none yet, from the row that is lit.
            var from = _marked.Count > 0 ? _markFrom : _tuneBox.SelectedItem as PlaylistTune;
            int a = from is null ? -1 : IndexOf(listed, from), b = IndexOf(listed, tune);
            if (a < 0)
                (a, from) = (b, tune);
            if (!one)
                Unmark();
            for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++)
                Mark(listed[i]);
            _markFrom = from;
        }
        else
        {
            if (_marked.Remove(tune))
                tune.IsMarked = false;
            else
                Mark(tune);
            _markFrom = tune;
        }
        ShowMarkBar();
        return true;
    }

    private static int IndexOf(IReadOnlyList<PlaylistTune> tunes, PlaylistTune tune)
    {
        for (int i = 0; i < tunes.Count; i++)
            if (tunes[i] == tune)
                return i;
        return -1;
    }

    private void Mark(PlaylistTune tune)
    {
        if (_marked.Add(tune))
            tune.IsMarked = true;
    }

    private void Unmark()
    {
        foreach (var tune in _marked)
            tune.IsMarked = false;
        _marked.Clear();
    }

    /// <summary>No tune selected any more; false when none was.</summary>
    public bool ClearSelection()
    {
        if (_marked.Count == 0)
            return false;
        Unmark();
        _markFrom = null;
        ShowMarkBar();
        return true;
    }

    /// <summary>Every tune listed selected, when the pointer is over them; false when it is not.</summary>
    public bool SelectAll()
    {
        if (!_tuneBox.IsEffectivelyVisible || !_tuneBox.IsPointerOver || Listed is not { Count: > 0 } listed)
            return false;
        foreach (var tune in listed)
            Mark(tune);
        _markFrom = listed[0];
        ShowMarkBar();
        return true;
    }

    /// <summary>The list is to show something, maybe the same as before: a selection made in another
    /// playlist, or in another search, ends.</summary>
    private void LeaveSelection()
    {
        object? now = CollectionShown ? null : Searching ? _search.Text : Shown;
        if (!Equals(now, _markedIn))
            ClearSelection();
        _markedIn = now;
    }

    /// <summary>Tunes no longer listed are no longer selected.</summary>
    private void KeepListedSelected()
    {
        if (_marked.Count == 0)
            return;
        var listed = Listed.ToHashSet();
        foreach (var gone in _marked.Where(t => !listed.Contains(t)).ToList())
        {
            _marked.Remove(gone);
            gone.IsMarked = false;
        }
        ShowMarkBar();
    }

    // ------------------------------------------------------------------ the bar

    private Control BuildMarkBar()
    {
        _markCount.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Background);
        _markCount.FontWeight = FontWeight.Bold;
        _markCount.HorizontalAlignment = HorizontalAlignment.Center;
        _markCount.VerticalAlignment = VerticalAlignment.Center;
        var badge = new Border
        {
            Background = SidPlayerPalette.Brush(Accent),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(7, 2),
            MinWidth = 22,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _markCount,
        };
        _markText.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Title);
        _markText.VerticalAlignment = VerticalAlignment.Center;
        _markText.TextTrimming = TextTrimming.CharacterEllipsis;
        _markText.Margin = new Thickness(8, 0, 6, 0);

        var add = new Button
        {
            Content = _markAddText,
            Padding = new Thickness(10, 5),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Quiet(add);
        ToolTip.SetTip(add, "Add the selected tunes to a playlist - or drag them up onto one");
        add.CornerRadius = new CornerRadius(8);
        foreach (var (key, colour) in new (string, Color)[]
        {
            ("ButtonBackground", SidPlayerPalette.WithAlpha(Accent, 40)), ("ButtonBackgroundPointerOver", SidPlayerPalette.WithAlpha(Accent, 80)),
            ("ButtonBackgroundPressed", SidPlayerPalette.WithAlpha(Accent, 110)), ("ButtonForeground", SidPlayerPalette.Title),
        })
            add.Resources[key] = SidPlayerPalette.Brush(colour);
        add.Click += (_, _) =>
        {
            if (Marked is { Count: > 0 } tunes)
                OpenMenu(add, AddToItems(tunes.ConvertAll(t => t.Path)).ToList());
        };

        var close = new Button
        {
            Content = Icon(CrossIcon, 9, 9),
            Padding = new Thickness(7),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Quiet(close);
        ToolTip.SetTip(close, "Select none (Esc)");
        AutomationProperties.SetName(close, "Select none");
        close.Click += (_, _) => ClearSelection();

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            Children = { badge, _markText, add, close },
        };
        Grid.SetColumn(_markText, 1);
        Grid.SetColumn(add, 2);
        Grid.SetColumn(close, 3);
        _markBar.Child = grid;
        _markBar.VerticalAlignment = VerticalAlignment.Bottom;
        _markBar.Margin = new Thickness(10, 0, 10, 10);
        _markBar.Padding = new Thickness(10, 7, 7, 7);
        _markBar.CornerRadius = new CornerRadius(12);
        _markBar.Background = SidPlayerPalette.Brush(Color.FromRgb(0x1D, 0x1D, 0x2C));
        _markBar.BorderBrush = SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(Accent, 90));
        _markBar.BorderThickness = new Thickness(1);
        _markBar.BoxShadow = BoxShadows.Parse("0 6 18 0 #A0000000");
        _markBar.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(140) }];
        return _markBar;
    }

    /// <summary>The bar as the selection now is, gone with it; <paramref name="done"/> says what was
    /// just done with it instead. The list ends above the bar, so that its last row can be reached.</summary>
    private void ShowMarkBar(string? done = null)
    {
        bool any = _marked.Count > 0;
        _markCount.Text = _marked.Count.ToString();
        _markText.Text = done ?? "selected";
        ToolTip.SetTip(_markText, done);
        if (_markBar.IsVisible == any)
            return;
        _markBar.IsVisible = any;
        _markBar.Opacity = any ? 1 : 0;
        _tuneBox.Padding = new Thickness(0, 0, 0, any ? 60 * _scale : 0);
    }

    /// <summary>The menu of a tune in the selection: what it offers is for all of them.</summary>
    private List<Control> MarkedMenu(List<PlaylistTune> tunes)
    {
        var add = new MenuItem { Header = $"Add {tunes.Count} tunes to playlist" };
        foreach (var item in AddToItems(tunes.ConvertAll(t => t.Path)))
            add.Items.Add(item);
        var items = new List<Control> { add };
        // A search's hits are in several playlists: taken out one by one, each from its own.
        if (!Searching && Shown is { } playlist)
            items.Add(Item($"Remove {tunes.Count} tunes from playlist", () => RemoveAll(playlist, tunes)));
        items.Add(Item("Select none", () => ClearSelection()));
        return items;
    }

    // ------------------------------------------------------------------ carrying the selection

    /// <summary>The tunes held in a drag: the selection, when the tune pressed is in it, or that tune.</summary>
    private List<PlaylistTune> _held = [];

    /// <summary>The row lit when a tune was pressed.</summary>
    private object? _litBefore;

    /// <summary>The place in the playlist the tunes held would be put at if dropped now.</summary>
    private int? _dropAt;

    /// <summary>The line between two rows that shows <see cref="_dropAt"/>.</summary>
    private readonly Border _dropLine = new()
    {
        IsVisible = false,
        Height = 3,
        CornerRadius = new CornerRadius(1.5),
        Background = SidPlayerPalette.Brush(Accent),
    };

    /// <summary>The tunes held while over their own list: put together where the line shows, when the
    /// list is in the user's own order.</summary>
    private void CarryWithin(PointerEventArgs e, Point at)
    {
        ShowGhost();
        LightDrop(null, null);
        _dropAt = null;
        bool own = !Searching && Shown?.Sort == TuneSort.Own;
        if (own && at.Y <= _tuneBox.Bounds.Height && IndexAt(_tuneBox, at.Y) is { } index
            && _tuneBox.ContainerFromIndex(index) is { } row && row.TranslatePoint(default, _tuneBox) is { } corner)
        {
            bool below = at.Y > corner.Y + row.Bounds.Height / 2;
            _dropAt = below ? index + 1 : index;
            if (row.TranslatePoint(new Point(0, below ? row.Bounds.Height : 0), _ghostLayer) is { } line)
            {
                _dropLine.Width = row.Bounds.Width;
                Canvas.SetLeft(_dropLine, line.X);
                Canvas.SetTop(_dropLine, line.Y - 1.5);
            }
        }
        _dropLine.IsVisible = _dropAt is not null;
        _ghostWhere.Text = _dropAt is not null ? "Move here"
            : _held.Count == 1 ? "Drop on a playlist to add it" : "Drop on a playlist to add them";
        ScrollNearEdge(_tuneBox, at.Y);
        PlaceGhost(e);
    }

    /// <summary>The tunes held put together at a place in the playlist, the rows staying where they
    /// are on the screen.</summary>
    private void MoveHeld(Playlist playlist, List<PlaylistTune> held, int place)
    {
        var moved = held.ToHashSet();
        var order = playlist.Tunes.Where(t => !moved.Contains(t)).ToList();
        order.InsertRange(place - playlist.Tunes.Take(place).Count(moved.Contains), held);
        if (order.SequenceEqual(playlist.Tunes))
            return;
        KeepingView(() => playlist.Tunes.Arrange(order));
        Favourites.Save(_favourites);
    }

    /// <summary>Many rows changed in one go: the list forgets its lit row and where it was scrolled to,
    /// and is given both back.</summary>
    private void KeepingView(Action change)
    {
        var lit = _tuneBox.SelectedItem;
        var scroller = _tuneBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        var offset = scroller?.Offset ?? default;
        // Lit again, the row would be scrolled to: it is wherever it is.
        bool follows = _tuneBox.AutoScrollToSelectedItem;
        _tuneBox.AutoScrollToSelectedItem = false;
        change();
        if (lit is PlaylistTune tune && Listed.Contains(tune))
            _tuneBox.SelectedItem = tune;
        Dispatcher.UIThread.Post(() =>
        {
            if (scroller is not null)
                scroller.Offset = offset;
            _tuneBox.AutoScrollToSelectedItem = follows;
        }, DispatcherPriority.Loaded);
    }
}
