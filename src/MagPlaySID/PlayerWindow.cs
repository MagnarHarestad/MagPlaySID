using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MagPlay.Amiga;
using MagPlay.Audio;
using MagPlay.C64;
using MagPlaySid.Dj;
using MagPlaySid.Export;
using MagPlaySid.Player;
using MagSid.Playback;
using MagSid.Sid;

namespace MagPlaySid;

/// <summary>
/// MagPlaySID's window: a .sid plays - opened, dropped on the window from Explorer, Finder or the
/// desktop, or named on the command line - with the MagSID player's spectrum and a scope per
/// voice, below them the tune transcribed into a score whose rows scroll with the music, and at
/// the bottom a keyboard lit by the notes the voices play. A folder dropped on it becomes a
/// playlist down the left, its tunes played one after another; favourite playlists are made there
/// from any tune played.
/// The sound is always the tune's own 6502 code, run on the C64 - any tune, RSIDs and digis too;
/// the score is only a view of it.
/// </summary>
internal sealed class PlayerWindow : Window
{
    private static readonly FontFamily Mono = new("Menlo, Consolas, DejaVu Sans Mono, monospace");

    /// <summary>Seconds of a tune transcribed first, to show while the whole of it is.</summary>
    private const int OpeningSeconds = 30;

    /// <summary>The big text against the small: a quarter larger.</summary>
    private const double BigFont = 1.25;

    /// <summary>How many times its speed a tune plays as a fast-forward starts: twice that each
    /// <see cref="FastForwardDoubling"/> seconds it is held, up to what the computer can play.</summary>
    private const int FastForwardSpeed = 4;

    private const double FastForwardDoubling = 1.5;

    /// <summary>How long a playlist's tune plays when its length cannot be measured.</summary>
    private static readonly TimeSpan UnmeasuredLength = TimeSpan.FromMinutes(3);

    /// <summary>The least a playlist gives a song. One that comes to rest on a long note repeats in
    /// half a second, by its memory, with the note still to be heard: it would seem passed over.</summary>
    private const double ShortestSongSeconds = 5;

    private readonly SpectrumView _spectrum = new();
    private readonly LandscapeView _landscape = new();
    /// <summary>The meters made only when first chosen - Last Ninja's and Dire Guys' scenes take a
    /// while to build, and most starts show another - and the grid they go in.</summary>
    private NeonSpectrumView? _neon;
    private NinjaView? _ninja;
    private DireView? _dire;
    private OutrunView? _outrun;
    /// <summary>The meters drawn by a shader on the graphics card, each made the first time it is chosen.</summary>
    private static readonly (MeterKind Kind, string Name, Func<ShaderMeterView> Make)[] ShaderMeters =
    [
        (MeterKind.Aurora, "Aurora", () => new AuroraView()),
        (MeterKind.Pixels, "Liquid particles", () => new PixelsView()),
        (MeterKind.Particles, "Particles", () => new ParticlesView()),
        (MeterKind.Fluid, "Fluid", () => new FluidView()),
        (MeterKind.Molten, "Molten logo", () => new MoltenView()),
        (MeterKind.Face, "Dancer", () => new FaceView()),
        (MeterKind.Christmas, "Christmas sleigh", () => new ChristmasView()),
        (MeterKind.Fireworks, "New Year fireworks", () => new FireworksView()),
    ];

    private readonly Dictionary<MeterKind, ShaderMeterView> _shaderMeters = [];
    private readonly Dictionary<MeterKind, MenuItem> _shaderMeterItems = ShaderMeters.ToDictionary(m => m.Kind, m => new MenuItem { Header = m.Name });
    private Grid _spectrumHost = null!;

    /// <summary>The meter's own button, in its top right corner: the meter full screen, and back.</summary>
    private readonly TransportButton _meterFull = new(TransportGlyph.FullScreen) { Quiet = true };

    /// <summary>A film's picture, over the meter while a film plays - and full screen, a film player.</summary>
    private readonly Video.VideoView _videoView = new() { IsVisible = false };

    /// <summary>The window's layout, hidden while a meter is full screen, and what the meter fills then.</summary>
    private DockPanel _layout = null!;
    private readonly Panel _fullHost = new() { IsVisible = false, Background = SidPlayerPalette.Brush(SidPlayerPalette.Background) };

    /// <summary>While a meter is full screen: where it was in the layout, and how the window was.</summary>
    private (int Index, Thickness Margin, double Height, WindowState State)? _fullFrom;
    private VoiceScopeView[] _scopes = [];
    private readonly Grid _scopeRow = new() { Height = ScopesHeight, Margin = new Thickness(18, 6, 18, 4) };

    /// <summary>The height of the voices' scopes; in a low window, half of it.</summary>
    private const double ScopesHeight = 110;
    private readonly TransportButton _previous = new(TransportGlyph.Previous);
    private readonly TransportButton _playPause = new(TransportGlyph.Pause) { Round = true, Width = 52, Height = 52 };
    private readonly TransportButton _fastForward = new(TransportGlyph.FastForward);
    private readonly TransportButton _next = new(TransportGlyph.Next);
    private readonly TransportButton _repeat = new(TransportGlyph.Repeat) { Quiet = true };
    private readonly TransportButton _crossfade = new(TransportGlyph.Crossfade) { Quiet = true };
    private readonly TransportButton _shuffle = new(TransportGlyph.Shuffle) { Quiet = true };
    private readonly TransportButton _dj = new(TransportGlyph.Dj) { Quiet = true };

    /// <summary>A Singalong song's words over the meter, and the words themselves - the .wds beside a .mus.</summary>
    private readonly WordsView _wordsView = new();
    private readonly CreditsView _creditsView = new();
    private SidplayerWords? _words;

    /// <summary>The times the tune playing has played to its end, this time round.</summary>
    private int _played;
    private readonly TextBlock _title = new();
    private readonly TextBlock _details = new();
    private readonly TimeBar _timeBar = new();
    private readonly TextBlock _empty = new();
    private readonly TextBlock _retroStatus = new();
    private readonly Button _open = new();
    private readonly Button _favourite = new();
    private readonly TextBlock _favouriteText = new() { Text = "Add to playlist", VerticalAlignment = VerticalAlignment.Center };
    private readonly ScoreView _view = new();
    private readonly PianoView _piano = new() { Height = 64 };
    private readonly VolumeKnob _volumeKnob = new();
    private readonly StereoSlider _stereo = new() { IsVisible = false };


    // The keys' secret: with no tune playing they are a piano's, and each one struck throws up dust.
    private readonly MagicDust _dust = new();
    private readonly PianoSynth _pianoSynth = new();
    private IAudioOutput? _pianoOutput;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    // Room for an Impulse Tracker module's 64 channels.
    private readonly bool[] _muted = new bool[64];
    private readonly Settings _settings = Settings.Load();
    private readonly MenuItem _checkForUpdates = new();
    private readonly MenuItem _djDownload = new() { Header = "Download the voice..." };
    private readonly MenuItem _djSay = new() { Header = "Say something now" };
    private readonly MenuItem _djRemove = new() { Header = "Remove the voice" };
    private readonly MenuItem _djOn = new() { Header = "Introduce the tunes", ToggleType = MenuItemToggleType.CheckBox };

    /// <summary>Menu > DJ voice > Voice's items, each with its voice; and Style's, calm and party.</summary>
    private readonly List<(DjVoice Voice, MenuItem Item)> _djVoices = [];
    private readonly MenuItem _djKokoroNote = new() { Header = "Kokoro's voices are downloaded when one is chosen", IsEnabled = false };
    private readonly MenuItem _djCalm = new() { Header = "Calm", ToggleType = MenuItemToggleType.Radio, GroupName = "DjStyle" };
    private readonly MenuItem _djParty = new() { Header = "Party", ToggleType = MenuItemToggleType.Radio, GroupName = "DjStyle" };

    /// <summary>The DJ's line sounding over the music, if one is.</summary>
    private IDisposable? _saying;

    private readonly Random _random = new();
    private readonly MenuItem _smallFont = new();
    private readonly MenuItem _bigFont = new();
    private readonly MenuItem _spectrumMeter = new() { Header = "Spectrum" };
    private readonly MenuItem _landscapeMeter = new() { Header = "Landscape" };
    private readonly MenuItem _neonMeter = new() { Header = "Neon" };
    private readonly MenuItem _ninjaMeter = new() { Header = "Last Ninja" };
    private readonly MenuItem _direMeter = new() { Header = "Dire Guys" };
    private readonly MenuItem _outrunMeter = new() { Header = "Outrun" };
    private readonly MenuItem _tuneChip = new() { Header = "As each tune asks" };
    private readonly MenuItem _chip6581 = new() { Header = "MOS 6581" };
    private readonly MenuItem _chip8580 = new() { Header = "MOS 8580" };
    private readonly MenuItem _showPlaylists = new();
    private readonly MenuItem _everySong = new();
    private readonly MenuItem _exportNotes = new();

    /// <summary>The notes as text, as sheet music, as MusicXML for a notation program and as MIDI:
    /// a .sid's transcription, a module's notes as its player plays them, a recording's as heard.</summary>
    private readonly MenuItem _notesAsText = new() { Header = "As text..." };
    private readonly MenuItem _notesAsSheet = new() { Header = "As sheet music (PDF)..." };
    private readonly MenuItem _notesAsMusicXml = new() { Header = "As sheet music (MusicXML)..." };
    private readonly MenuItem _notesAsMidi = new() { Header = "As MIDI..." };
    private readonly MenuItem _exportSound = new();

    /// <summary>Export sound's formats: a recording's own is left out, as there is nothing to make of it.</summary>
    private readonly Dictionary<SoundFormat, MenuItem> _soundFormats = [];
    private readonly TextBlock _songLabel = new() { Text = "SONG", VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _songPills = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer _songScroller = new();
    private readonly Button _songBack = new();
    private readonly Button _songOn = new();
    /// <summary>The songs control left of the play controls: shown for a tune of several songs.</summary>
    private readonly Border _songRow = new();
    private readonly PlaylistStrip _strip;

    private SidFile? _file;
    private ITunePlayback? _engine;

    /// <summary>The tracker module playing - ProTracker's, Scream Tracker's, FastTracker's or
    /// Impulse Tracker's - when it is one rather than a .sid.</summary>
    private ITrackerModule? _module;

    private readonly ModuleView _moduleView = new();

    /// <summary>The recording playing, when it is one - WAV, FLAC or MP3 - and what its tags and its
    /// decoder say of it.</summary>
    private string? _recording;
    private AudioTags? _recordingTags;
    private string _recordingKind = "";

    private readonly AudioView _audioView = new();

    /// <summary>The notes heard in the last few recordings, so one played again is not listened to again.</summary>
    private readonly Dictionary<string, List<HeardNote>> _heardNotes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _heardOrder = new();

    /// <summary>What the scopes are made for: a .sid's voices, a module's channels, a recording's sides.</summary>
    private string _scopesFor = "";

    /// <summary>A tune is loaded - a .sid, a module or a recording.</summary>
    private bool HasTune => _file is not null || _module is not null || _recording is not null;
    private IAudioOutput? _output;
    private SidSongLength.Result? _length;
    private int _song;
    private string? _path;

    /// <summary>The playlist playing and its tune: the next follows when this one ends.</summary>
    private Playlist? _queue;

    /// <summary>The search's hits being played through, each with its playlist: the tune after one
    /// is the next hit, and after the last, the next in its playlist. Null when not playing from a
    /// search.</summary>
    private IReadOnlyList<(Playlist List, PlaylistTune Tune)>? _foundRun;
    private PlaylistTune? _queueTune;
    /// <summary>The playlist's last tune has played: nothing follows it.</summary>
    private bool _finished;

    /// <summary>What the tune playing is known by in <see cref="TuneHistory"/>, and whether this
    /// playing of it has been counted.</summary>
    private string? _tuneKey;

    /// <summary>The key HVSC knows the tune by in its lengths - see <see cref="SongLengths"/>.</summary>
    private string? _hvscKey;

    /// <summary>The song's length as measured, before any the user set or HVSC lists.</summary>
    private SidSongLength.Result? _measured;

    /// <summary>What the song's length is likely to be while it is being measured - see
    /// <see cref="SongLengths.Likely"/> - for the time bar to be there at once; the song does not end by it.</summary>
    private SidSongLength.Result? _likelyLength;

    /// <summary>The length the time bar shows and is jumped along: the song's, or until it is known the likely one.</summary>
    private SidSongLength.Result? BarLength => _length ?? _likelyLength;

    /// <summary>Measuring the song is over, and its length chosen from what is known.</summary>
    private bool _lengthsChosen;
    private bool _playCounted;

    /// <summary>Seconds of a tune that count as playing it: skipping past one is not.</summary>
    private const int PlayCountsAfter = 10;
    /// <summary>Fast-forward held - its button or F: on into the next song or tune, until let go.</summary>
    private bool _fastForwarding;
    private readonly System.Diagnostics.Stopwatch _fastForwardHeld = new();
    /// <summary>The tune's sample the meters last showed: they are worked out and painted again only
    /// when it moves on.</summary>
    private long _metersAt = -1;
    /// <summary>The tune's length could not be measured: <see cref="UnmeasuredLength"/> stands in.</summary>
    private bool _lengthUnknown;

    private Transcription? _transcription;
    /// <summary>The whole tune is transcribed, not only its opening: there is a score to export.</summary>
    private bool _wholeTranscribed;
    private CancellationTokenSource? _transcribing;

    /// <summary>Keeps the user's copy of HVSC the newest.</summary>
    private readonly HvscKeeper _hvsc;

    public PlayerWindow()
    {
        Title = UpdateCheck.Product;
        if (typeof(PlayerWindow).Assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) is { } icon)
            Icon = new WindowIcon(typeof(PlayerWindow).Assembly.GetManifestResourceStream(icon)!);
        SidPlayerPalette.Choose(_settings.Colours);
        Background = SidPlayerPalette.Brush(SidPlayerPalette.Background);
        PlaceOnScreen();

        // The user's own copy of HVSC, when it is there: a drive taken out leaves it kept, unused.
        HvscArchive.Folder = _settings.HvscArchive is { } archive ? HvscArchive.Find(archive) : null;
        // An update of it cut short - MagPlaySID stopped half way - undone: the copy as it was before.
        // Not while another MagPlaySID is updating it.
        if (HvscArchive.Folder is { } copy)
        {
            using var held = HvscArchive.Hold();
            if (held is not null)
                HvscUpdate.Recover(copy);
        }
        _hvsc = new HvscKeeper(this, _settings) { Follow = FollowHvscAsync, Listed = TunePaths };
        _strip = new PlaylistStrip(this) { PlaylistsHeight = _settings.PlaylistsHeight };
        _strip.ShowCollectionRow(MusicSource.Hvsc, !_settings.HideHvsc);
        _strip.ShowCollectionRow(MusicSource.Modland, !_settings.HideModland);
        _hvsc.Changed += () => _strip.CollectionChanged(MusicSource.Hvsc);
        _hvsc.Told += ShowHvscWork;
        _strip.Play += (playlist, tune) =>
        {
            _foundRun = null;
            // A tune chosen by hand: the shuffle starts again from it - and the DJ says what it is.
            _shuffled = _nextRound = null;
            GreetPicked(tune);
            PlayFromList(playlist, tune);
        };
        _strip.PlayFound += (run, at) =>
        {
            _foundRun = run;
            GreetPicked(run[at].Tune);
            PlayFromList(run[at].List, run[at].Tune);
        };
        // The playlist's play button on the playlist playing: as the window's own - or, the playlist
        // played to its end, from its first tune again.
        _strip.PauseToggled += () =>
        {
            if (_engine is not null && !_finished)
                TogglePause();
            else if (_queue is { Tunes.Count: > 0 } playlist)
                PlayFromList(playlist, playlist.Tunes[0]);
        };
        _strip.Deleted += LeaveDeleted;
        _strip.RepeatChosen += path =>
        {
            // The tune playing set to repeat from its row: counted from the time playing now, as
            // from the repeat button.
            if (_path is { } playing && Playlist.SamePath(playing, path))
            {
                _played = 0;
                ShowRepeat();
            }
        };
        _strip.LengthSet += path =>
        {
            if (_path is { } playing && Playlist.SamePath(playing, path))
                ChooseLength();
        };
        _strip.PlaylistsResized += height =>
        {
            _settings.PlaylistsHeight = height;
            _settings.Save();
        };
        _piano.KeyStruck += StrikeKey;
        _volumeKnob.Value = _settings.Volume;
        _pianoSynth.Volume = _volumeKnob.Gain;
        _volumeKnob.Changed += () =>
        {
            if (_engine is { } engine)
                engine.Volume = _volumeKnob.Gain;
            _pianoSynth.Volume = _volumeKnob.Gain;
        };
        _volumeKnob.Committed += () =>
        {
            _settings.Volume = _volumeKnob.Value;
            _settings.Save();
        };
        _stereo.Value = _settings.StereoWidth;
        _stereo.Changed += () =>
        {
            if (_engine is ModuleTune module)
                module.StereoWidth = _stereo.Value;
        };
        _stereo.Committed += () =>
        {
            if (_module is not { } module)
                return;
            if (StereoKind(module) is { } kind)
                _settings.StereoWidths[kind] = _stereo.Value;
            else
                _settings.StereoWidth = _stereo.Value;
            _settings.Save();
        };
        _strip.ShowRequested += () => ShowPlaylists(true);
        // The dust over everything, taking no clicks.
        _layout = BuildLayout();
        Content = new Panel { Children = { _layout, _fullHost, _dust } };
        ShowFontSize();
        ShowPlaylists(_settings.ShowPlaylists ?? true, remember: false);

        _timer.Tick += (_, _) => Refresh();
        _timer.Start();

        KeyDown += (_, e) =>
        {
            // Typing in the search box is typing, not the window's keys; nor is typing over a list.
            if (e.Source is TextBox || _strip.WantsKey(e.Key, e.KeyModifiers))
                return;
            if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                ShowPlaylists(true);
                _strip.FocusSearch();
                e.Handled = true;
            }
            else if (e.Key == Key.Space)
            {
                TogglePause();
                e.Handled = true;
            }
            else if (e.Key == Key.O && (e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) != 0)
            {
                _ = OpenAsync();
                e.Handled = true;
            }
        };

        // The shortcuts before any control: the arrows would otherwise move the keyboard's focus.
        // Shift too: on some keyboards + is a shifted key. F fast-forwards while it is held.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Source is TextBox || _strip.WantsKey(e.Key, e.KeyModifiers))
                return;
            if (e.Key == Key.Escape && _fullFrom is not null)
            {
                ToggleMeterFullScreen();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && _strip.ClearSelection())
                e.Handled = true;
            else if (e.Key == Key.A && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && _strip.SelectAll())
                e.Handled = true;
            else if (e.Key is Key.Up or Key.Down && e.KeyModifiers == KeyModifiers.None && _fullFrom is not null)
            {
                // Full screen, the arrows go through the meters: down to the next, up to the one before.
                ChooseMeter(Meters.After(_settings.Meter, e.Key == Key.Down ? 1 : -1));
                e.Handled = true;
            }
            else if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.None)
            {
                FastForward(true);
                e.Handled = true;
            }
            else if (e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && Shortcut(e.Key) is { } shortcut)
            {
                shortcut();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        // Letters typed with the mouse over a list - the playlists, a playlist's tunes, HVSC's or
        // Modland's folders - jump in it to the first name that starts so.
        AddHandler(TextInputEvent, (_, e) =>
        {
            if (e.Source is not TextBox && e.Text is { } text && _strip.TypeAhead(text))
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.F)
                FastForward(false);
        }, RoutingStrategies.Tunnel);
        // A key let go in another window is not heard here: leaving the window lets go.
        Deactivated += (_, _) => FastForward(false);

        // A .sid dropped anywhere on the window loads and plays; a folder - or several tunes -
        // becomes a playlist, played from its first tune.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
            e.DragEffects = e.DataTransfer.TryGetFile() is not null ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) =>
            OpenPaths((e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().ToList()));

        // The lists' scrolling read while they are still on screen.
        Closing += (_, _) =>
        {
            var (playlists, tunes) = _strip.Places;
            (_settings.PlaylistsTop, _settings.PlaylistsInto, _settings.TunesTop, _settings.TunesInto) = (playlists.Row, playlists.Into, tunes.Row, tunes.Into);
        };
        Closed += (_, _) =>
        {
            _closed = true;
            KeepPlace();
            _settings.LastShown = _strip.ShownName;
            _settings.Save();
            _timer.Stop();
            _transcribing?.Cancel();
            _hvsc.Cancel();
            StopPlayback();
            StopPiano();
            _saying?.Dispose();
            _upcoming?.Cancel.Cancel();
            VoiceEngine.Shared.Stop();
            // All is saved: one that starts from here on is the one that runs.
            OneWindow.Release();
            if (_restartAs is { } mode)
                Graphics.Restart(mode);
        };

        ShowEmpty();
        Opened += (_, _) =>
        {
            _shown = true;
            if (_given is { } given)
                OpenPaths(given);
            else if (!FilesComing)
                Resume();
            _given = null;
        };
        Opened += async (_, _) =>
        {
            await CheckForUpdatesAsync();
            await _hvsc.KeepNewAsync();
        };
        // The piano's stream opened in the background, a moment after the window: opened at the
        // first key struck, it held the window half a second; not at once either, so a tune the app
        // was started with begins on its own.
        Opened += (_, _) => DispatcherTimer.RunOnce(OpenPianoSoon, TimeSpan.FromSeconds(8));
        Opened += (_, _) => _mediaKeys = MediaKeys.For(this, PressMediaKey);
        // The thread that draws the window a step above other programs' too, as the window's own is.
        Opened += (_, _) => WindowPriority.RaiseDrawing(this);
        // A window the screen shows nothing of - only its title bar - drawn again a plainer way.
        Opened += (_, _) => Graphics.Watch(this, () =>
        {
            if (Graphics.Plainer(Graphics.Mode) is { } plainer)
                RestartDrawing(plainer);
        });
    }

    /// <summary>Files to open once the window is shown, in place of where it was left off.</summary>
    private IReadOnlyList<string>? _given;
    private bool _shown;

    /// <summary>Set before the window is shown, when files are on their way (see <see cref="OneWindow"/>):
    /// it does not go back to where it was left off.</summary>
    public bool FilesComing { get; set; }

    /// <summary>Files the system asks MagPlaySID to open: those it was started with, and those
    /// double-clicked later. On a Mac they may come before the window is shown.</summary>
    public void OpenGiven(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || _closed)
            return;
        if (_shown)
            OpenPaths(paths);
        else
            _given = paths;
    }

    /// <summary>The window in front of the others, up from the taskbar as it was before it went there.
    /// False once it has closed.</summary>
    public bool ComeForward()
    {
        if (_closed)
            return false;
        if (!_shown)
            return true;
        if (WindowState == WindowState.Minimized)
            WindowState = _fullFrom is not null ? WindowState.FullScreen : _maximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
        return true;
    }

    /// <summary>Playlists open as playlists, one file plays, a folder or several tunes become a playlist.</summary>
    private void OpenPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count > 0 && paths.All(M3u.IsPlaylistName))
            _ = OpenM3uAsync(paths);
        else if (paths is [var one] && File.Exists(one))
            PlayFile(one);
        else if (paths.Count > 0)
            _ = OpenFolderAsync(paths);
    }

    /// <summary>Set when MagPlaySID is to start again drawing another way, once this window has closed.</summary>
    private GraphicsMode? _restartAs;

    /// <summary>MagPlaySID closed and started again drawing as <paramref name="mode"/> - which only
    /// takes effect as it starts - from where it was left off.</summary>
    private void RestartDrawing(GraphicsMode mode)
    {
        _settings.Graphics = mode;
        _restartAs = mode;
        Close();
    }

    private DockPanel BuildLayout()
    {
        _title.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Title);
        _details.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        // Too long for the room there is, they end in dots, and a tip has all of it.
        _title.Margin = new Thickness(0, 0, 16, 0);
        _title.TextTrimming = _details.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.PointerMoved += (_, _) => ToolTip.SetTip(_title, CutShort(_title));
        // The SID chip in the line is plain text, but a click on it plays the tune on the other chip:
        // the hand and a tip say so as the pointer goes over it.
        _details.Background = Brushes.Transparent;
        _details.PointerMoved += (_, e) =>
        {
            bool on = OnChip(e.GetPosition(_details));
            _details.Cursor = on ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            ToolTip.SetTip(_details, on ? $"Click to hear it on the {(ChipHeard() == "6581" ? "8580" : "6581")}" : CutShort(_details));
        };
        _details.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(_details).Properties.IsLeftButtonPressed && OnChip(e.GetPosition(_details)))
            {
                SwapChip();
                ToolTip.SetTip(_details, null);
                e.Handled = true;
            }
        };

        // On the volume's left, in the player's own colours rather than the theme's.
        _open.Content = "Open tune...";
        _open.Click += (_, _) => _ = OpenAsync();
        _open.VerticalAlignment = VerticalAlignment.Center;
        _open.Padding = new Thickness(14, 4);
        InPlayerColours(_open);

        // Beside it, the tune playing into a favourite playlist.
        _favourite.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Children = { PlaylistStrip.HeartGlyph(), _favouriteText },
        };
        _favourite.VerticalAlignment = VerticalAlignment.Center;
        _favourite.Padding = new Thickness(12, 4);
        ToolTip.SetTip(_favourite, "Add this tune to a playlist");
        InPlayerColours(_favourite);
        // The menu made new on each click, its items before it opens - one filled as it opens shows empty.
        _favourite.Click += (_, _) =>
        {
            if (_path is null)
                return;
            var addTo = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
            foreach (var item in _strip.AddToItems(_path, _tuneKey))
                addTo.Items.Add(item);
            addTo.ShowAt(_favourite);
        };

        // The buttons, the volume and the menu together at the top right, on the line of the tune's name. What is
        // only there at times is leftmost - a module's stereo, then Add to playlist - so that the rest stay put.
        // The knob is higher than that line, and reaches out of it rather than making it higher.
        var corner = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -7),
            Children = { _stereo, _favourite, _open, _volumeKnob, BuildMenu() },
        };
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            Margin = new Thickness(18, 14, 18, 6),
            Children = { _title, corner, _details },
        };
        Grid.SetColumn(corner, 1);
        Grid.SetRow(_details, 1);
        // In a narrow window the button is its heart alone, and the songs' control goes without its word.
        header.SizeChanged += (_, e) => _favouriteText.IsVisible = _songLabel.IsVisible = e.NewSize.Width >= 760;

        BuildScopes(3);

        _timeBar.Show(TimeSpan.Zero, null);
        _timeBar.JumpAsked += JumpTo;

        _previous.Click += PreviousTune;
        _fastForward.Held += () => FastForward(true);
        _fastForward.LetGo += () => FastForward(false);
        ToolTip.SetTip(_previous, "Previous tune in the playlist - or this one from its start");
        ToolTip.SetTip(_fastForward, "Hold to fast-forward - the longer it is held, the faster (or hold F)");
        ToolTip.SetTip(_next, "Next tune in the playlist");
        _playPause.Click += TogglePause;
        _next.Click += NextTune;
        ByIcon(_repeat, OpenRepeatMenu, RepeatOff);
        ToolTip.SetTip(_repeat, "Repeat this tune - a number of times, or forever - or the whole playlist. A click when it is lit switches it off; a right-click shows the choices");
        ShowShuffle();
        ByIcon(_shuffle, OpenShuffleMenu, () => SetShuffle(false));
        ToolTip.SetTip(_shuffle, "Shuffle: tunes in a random order, each once before any plays again - of this playlist, or of all of them. A click when it is lit switches it off; a right-click shows the choices");
        _crossfade.Lit = _settings.Crossfade;
        _crossfade.Click += () =>
        {
            _settings.Crossfade = !_settings.Crossfade;
            _crossfade.Lit = _settings.Crossfade;
            _settings.Save();
        };
        ToolTip.SetTip(_crossfade, $"Crossfade: a playlist's tune fades into the next over {Crossfade.Length.TotalSeconds:0} seconds, from where it would start again");
        // The DJ: introduce the tunes, as Menu > DJ voice > Introduce the tunes - the voice downloaded
        // first if it is not yet. Not shown where the voice cannot run.
        _dj.IsVisible = VoiceFiles.Available;
        _dj.Lit = _settings.DjVoice && VoiceFiles.Installed;
        ByIcon(_dj, OpenDjMenu, () => _ = SwitchVoiceAsync(false));
        ToolTip.SetTip(_dj, "DJ: a voice that introduces the tunes - switch it on, choose its voice and style. A click when it is lit switches it off; a right-click shows the choices");

        // The controls together, play in the middle as their round heart, and the settings - shuffle,
        // crossfade, repeat, the DJ - a step apart to their right; under them the time, played and to
        // come, with a line between filled as far as the song has got.
        // The settings in a pill of their own, set off from the controls by a thin line.
        var settings = new Border
        {
            Background = SidPlayerPalette.Brush(SidPlayerPalette.PanelBackground),
            BorderBrush = SidPlayerPalette.Brush(SidPlayerPalette.PanelBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(3),
            Margin = new Thickness(6, 0, 0, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _shuffle, _crossfade, _repeat, _dj } },
        };
        var divider = new Border
        {
            Width = 1, Height = 26, Margin = new Thickness(12, 0, 0, 0),
            Background = SidPlayerPalette.Brush(SidPlayerPalette.PanelBorder),
        };
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 4,
            Children = { _previous, _playPause, _fastForward, _next, divider, settings },
        };
        foreach (var child in controls.Children)
            child.VerticalAlignment = VerticalAlignment.Center;
        // The tune's songs in the room left of the controls, which stay in the middle of the window.
        var songs = BuildSongControl();
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Children = { songs, controls } };
        Grid.SetColumn(controls, 1);
        _timeBar.MaxWidth = 620;
        _timeBar.Margin = new Thickness(0, 4, 0, 0);
        var transport = new StackPanel
        {
            Margin = new Thickness(18, 2, 18, 6),
            Children = { row, _timeBar },
        };

        _empty.Text = "Open a .sid, a tracker module or a recording - or drop one here";
        _empty.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;

        // The sound's spectrum, in the one of its meters that is chosen; a click goes on to the next.
        var spectrumHost = new Grid
        {
            Height = 150,
            Margin = new Thickness(18, 4),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        spectrumHost.Children.Add(_spectrum);
        spectrumHost.Children.Add(_landscape);
        spectrumHost.Children.Add(_empty);
        spectrumHost.Children.Add(_wordsView);
        spectrumHost.Children.Add(_videoView);
        _videoView.PlayPause += TogglePause;
        _videoView.ToggleFullScreen += ToggleMeterFullScreen;
        _videoView.LeaveFullScreen += () =>
        {
            if (_fullFrom is not null)
                ToggleMeterFullScreen();
        };
        _videoView.SeekTo += JumpTo;
        _videoView.Skip += seconds =>
        {
            if (_length is { Total.TotalSeconds: > 0 } length && _engine is { } playing)
                JumpTo((PositionWithinSong(playing.TuneSampleAt(_output?.SamplesPlayed ?? 0)).TotalSeconds + seconds) / length.Total.TotalSeconds);
        };
        // Another soundtrack: the film made again with it, from where it is.
        _videoView.SoundtrackChosen += () =>
        {
            if (_length is { Total.TotalSeconds: > 0 } length && _engine is { } playing)
                JumpTo(PositionWithinSong(playing.TuneSampleAt(_output?.SamplesPlayed ?? 0)).TotalSeconds / length.Total.TotalSeconds);
        };
        _videoView.VolumeChanged += volume =>
        {
            // The film's own volume slider turns the window's knob: one volume, kept as the knob's is.
            _volumeKnob.Value = volume;
            if (_engine is { } engine)
                engine.Volume = _volumeKnob.Gain;
            _pianoSynth.Volume = _volumeKnob.Gain;
            _settings.Volume = _volumeKnob.Value;
            _settings.Save();
        };
        // Last, so the meters made later go under it.
        _meterFull.HorizontalAlignment = HorizontalAlignment.Right;
        _meterFull.VerticalAlignment = VerticalAlignment.Top;
        _meterFull.Margin = new Thickness(0, 2, 2, 0);
        _meterFull.Click += ToggleMeterFullScreen;
        ToolTip.SetTip(_meterFull, "Full screen - Esc leaves it");
        spectrumHost.Children.Add(_meterFull);
        _spectrumHost = spectrumHost;
        _creditsView.Folded = _settings.CreditsFolded;
        _creditsView.FoldedChanged += folded =>
        {
            _settings.CreditsFolded = folded;
            _settings.Save();
        };
        spectrumHost.PointerPressed += (_, e) =>
        {
            if (e.Source != _meterFull && e.GetCurrentPoint(spectrumHost).Properties.IsLeftButtonPressed)
                ChooseMeter(Meters.After(_settings.Meter, 1));
        };
        // The wheel goes through them too: down to the next, up to the one before. A step at a time,
        // however finely the wheel or a touchpad counts it. Not over a film, whose picture hides them.
        double turned = 0;
        spectrumHost.PointerWheelChanged += (_, e) =>
        {
            if (_videoView.IsVisible || e.Delta.Y == 0)
                return;
            e.Handled = true;
            turned = Math.Sign(turned) == -Math.Sign(e.Delta.Y) ? e.Delta.Y : turned + e.Delta.Y;
            if (Math.Abs(turned) < 0.999)
                return;
            ChooseMeter(Meters.After(_settings.Meter, turned < 0 ? 1 : -1));
            turned = 0;
        };
        ShowMeter();

        // The Retro view: read-only - it follows the music; a click picks the voice whose
        // instrument it shows.
        _view.Width = _view.ContentWidth;
        _view.Focusable = false;
        _retroStatus.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        _retroStatus.Margin = new Thickness(0, 0, 0, 4);
        var retro = new DockPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(18, 4, 18, 8) };
        DockPanel.SetDock(_retroStatus, Dock.Top);
        retro.Children.Add(_retroStatus);
        _moduleView.Width = _moduleView.ContentWidth;
        _moduleView.IsVisible = false;
        _audioView.Width = _audioView.ContentWidth;
        _audioView.IsVisible = false;
        // A module of many channels is wider than the window: it scrolls sideways.
        var moduleScroller = new ScrollViewer
        {
            Content = _moduleView,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        // Shown only with its module: left over the .sid's rows, empty, it took the clicks that
        // choose the voice whose instrument is shown.
        moduleScroller.Bind(IsVisibleProperty, _moduleView.GetObservable(IsVisibleProperty));
        retro.Children.Add(new Panel { Children = { _view, moduleScroller, _audioView } });

        var root = new DockPanel();
        DockPanel.SetDock(_strip, Dock.Left);
        root.Children.Add(_strip);
        foreach (var top in new Control[] { header, spectrumHost, _creditsView, _scopeRow, transport })
        {
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);
        }
        _piano.Margin = new Thickness(18, 0, 18, 12);
        DockPanel.SetDock(_piano, Dock.Bottom);
        root.Children.Add(_piano);
        // Sideways when the rows are wider than the window: big text, or a 2SID or 3SID tune's columns.
        var rows = new ScrollViewer
        {
            Content = retro,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        // Only for the rows, though: the line over them is cut short instead, or a long one would push them aside.
        _retroStatus.HorizontalAlignment = HorizontalAlignment.Left;
        _retroStatus.TextTrimming = TextTrimming.CharacterEllipsis;
        _retroStatus.PointerMoved += (_, _) => ToolTip.SetTip(_retroStatus, CutShort(_retroStatus));
        rows.SizeChanged += (_, size) => _retroStatus.MaxWidth = Math.Max(100, size.NewSize.Width - 36);
        root.Children.Add(rows);
        return root;
    }

    /// <summary>All of a text that is cut short where it is shown; null for one shown whole.</summary>
    private static string? CutShort(TextBlock text) => text.TextLayout.TextLines.Any(line => line.HasCollapsed) ? text.Text : null;

    /// <summary>The tune's songs - sub-tunes - in one rounded control left of the play controls: SONG,
    /// back a song, a pill for each - the one playing lit, a ring round it filling as it plays -
    /// and on a song. About nine pills show at a time, fewer in a narrow window; more scroll, by the
    /// wheel too.</summary>
    private Border BuildSongControl()
    {
        _songLabel.FontWeight = FontWeight.Bold;
        _songLabel.LetterSpacing = 1.5;
        _songLabel.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        _songLabel.Margin = new Thickness(8, 0, 2, 0);

        _songScroller.Content = _songPills;
        _songScroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        _songScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _songScroller.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            _songScroller.Offset = _songScroller.Offset.WithX(
                Math.Max(0, _songScroller.Offset.X - (e.Delta.Y + e.Delta.X) * 30 * TextScale));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        // With less room than before, the song playing is still one of those shown.
        _songScroller.SizeChanged += (_, _) => ShowSongPlaying();

        foreach (var (button, back) in new[] { (_songBack, true), (_songOn, false) })
        {
            button.Content = new PathIcon
            {
                Data = Geometry.Parse(back ? "M6,0 L7.4,1.4 L2.8,6 L7.4,10.6 L6,12 L0,6 Z" : "M1.4,0 L0,1.4 L4.6,6 L0,10.6 L1.4,12 L7.4,6 Z"),
                Width = 7,
                Height = 11,
            };
            button.Padding = new Thickness(8, 7);
            button.CornerRadius = new CornerRadius(14);
            button.Focusable = false;
            button.VerticalAlignment = VerticalAlignment.Center;
            foreach (var (key, colour) in new (string, Color)[]
            {
                ("ButtonBackground", Colors.Transparent), ("ButtonBackgroundPointerOver", SidPlayerPalette.WithAlpha(SidPlayerPalette.Title, 20)),
                ("ButtonBackgroundPressed", SidPlayerPalette.WithAlpha(SidPlayerPalette.Title, 30)), ("ButtonBackgroundDisabled", Colors.Transparent),
                ("ButtonForeground", SidPlayerPalette.Control), ("ButtonForegroundPointerOver", SidPlayerPalette.ControlHover),
                ("ButtonForegroundPressed", SidPlayerPalette.ControlHover), ("ButtonForegroundDisabled", SidPlayerPalette.ControlDisabled),
                ("ButtonBorderBrush", Colors.Transparent), ("ButtonBorderBrushPointerOver", Colors.Transparent),
                ("ButtonBorderBrushPressed", Colors.Transparent), ("ButtonBorderBrushDisabled", Colors.Transparent),
            })
                button.Resources[key] = SidPlayerPalette.Brush(colour);
        }
        _songBack.Click += (_, _) => PlaySong(_song - 1);
        _songOn.Click += (_, _) => PlaySong(_song + 1);
        ToolTip.SetTip(_songBack, "Song before (-)");
        ToolTip.SetTip(_songOn, "Next song (+)");

        _songRow.Margin = new Thickness(0, 0, 12, 0);
        _songRow.HorizontalAlignment = HorizontalAlignment.Left;
        _songRow.Padding = new Thickness(2);
        _songRow.CornerRadius = new CornerRadius(18);
        _songRow.BorderThickness = new Thickness(1);
        _songRow.BorderBrush = SidPlayerPalette.Brush(SidPlayerPalette.PanelBorder);
        _songRow.Background = SidPlayerPalette.Brush(SidPlayerPalette.PanelBackground);
        _songRow.VerticalAlignment = VerticalAlignment.Center;
        // The pills last: they have the room the others leave.
        DockPanel.SetDock(_songLabel, Dock.Left);
        DockPanel.SetDock(_songBack, Dock.Left);
        DockPanel.SetDock(_songOn, Dock.Right);
        _songRow.Child = new DockPanel { Children = { _songLabel, _songBack, _songOn, _songScroller } };
        return _songRow;
    }

    /// <summary>A button in the player's own colours rather than the theme's.</summary>
    private static void InPlayerColours(Button button)
    {
        button.CornerRadius = new CornerRadius(4);
        button.BorderThickness = new Thickness(1);
        var panel = SidPlayerPalette.Brush(SidPlayerPalette.PanelBackground);
        var border = SidPlayerPalette.Brush(SidPlayerPalette.PanelBorder);
        var lit = SidPlayerPalette.AccentBrush(40);
        var edge = SidPlayerPalette.AccentBrush(150);
        foreach (var (key, value) in new (string, IBrush)[]
        {
            ("ButtonBackground", panel), ("ButtonBackgroundPointerOver", lit), ("ButtonBackgroundPressed", panel),
            ("ButtonBorderBrush", border), ("ButtonBorderBrushPointerOver", edge), ("ButtonBorderBrushPressed", edge),
            ("ButtonForeground", SidPlayerPalette.Brush(SidPlayerPalette.Control)),
            ("ButtonForegroundPointerOver", SidPlayerPalette.Brush(SidPlayerPalette.ControlHover)),
            ("ButtonForegroundPressed", SidPlayerPalette.Brush(SidPlayerPalette.ControlHover)),
            // Off, still the player's: dark and dimmed, never the theme's grey.
            ("ButtonBackgroundDisabled", panel), ("ButtonBorderBrushDisabled", border),
            ("ButtonForegroundDisabled", SidPlayerPalette.Brush(SidPlayerPalette.ControlDisabled)),
        })
            button.Resources[key] = value;
    }

    /// <summary>The menu behind the three lines at the top right.</summary>
    private Button BuildMenu()
    {
        _checkForUpdates.Header = "Check for updates at start";
        _checkForUpdates.ToggleType = MenuItemToggleType.CheckBox;
        _checkForUpdates.IsChecked = _settings.CheckForUpdates == true;
        _checkForUpdates.Click += (_, _) =>
        {
            _settings.CheckForUpdates = _checkForUpdates.IsChecked;
            _settings.Save();
        };

        var checkNow = new MenuItem { Header = "Check for updates now…" };
        checkNow.Click += async (_, _) => await CheckForUpdatesNowAsync();

        _showPlaylists.Header = "Show playlists";
        _showPlaylists.ToggleType = MenuItemToggleType.CheckBox;
        _showPlaylists.Click += (_, _) => ShowPlaylists(_showPlaylists.IsChecked);

        _everySong.Header = "Play every song of a tune";
        _everySong.ToggleType = MenuItemToggleType.CheckBox;
        _everySong.IsChecked = _settings.PlayEverySong;
        _everySong.Click += (_, _) =>
        {
            _settings.PlayEverySong = _everySong.IsChecked;
            _settings.Save();
        };

        // The song playing's notes, as the rows read them - once the whole of it is transcribed - or
        // a module's, as its player plays them.
        _exportNotes.Header = "Export notes";
        _notesAsText.Click += (_, _) => _ = ExportNotesAsync(NotesFormat.Text);
        _notesAsSheet.Click += (_, _) => _ = ExportNotesAsync(NotesFormat.Pdf);
        _notesAsMusicXml.Click += (_, _) => _ = ExportNotesAsync(NotesFormat.MusicXml);
        _notesAsMidi.Click += (_, _) => _ = ExportNotesAsync(NotesFormat.Midi);
        _exportNotes.Items.Add(_notesAsText);
        _exportNotes.Items.Add(_notesAsSheet);
        _exportNotes.Items.Add(_notesAsMusicXml);
        _exportNotes.Items.Add(_notesAsMidi);
        _exportNotes.IsEnabled = false;

        // The song playing's sound, once its length is known - or known not to be; a recording's
        // in any format but its own.
        _exportSound.Header = "Export sound";
        foreach (var format in SoundExport.Formats)
        {
            var item = new MenuItem { Header = $"As {SoundExport.Name(format)}..." };
            item.Click += (_, _) => _ = ExportSoundAsync(format);
            _soundFormats[format] = item;
            _exportSound.Items.Add(item);
        }
        _exportSound.IsEnabled = false;

        _smallFont.Header = "Small font";
        _bigFont.Header = "Big font";
        foreach (var (item, big) in new[] { (_smallFont, false), (_bigFont, true) })
        {
            item.ToggleType = MenuItemToggleType.Radio;
            item.GroupName = "Font";
            item.Click += (_, _) =>
            {
                _settings.BigFont = big;
                _settings.Save();
                ShowFontSize();
            };
        }

        var openFolder = new MenuItem { Header = "Open folder as playlist..." };
        openFolder.Click += (_, _) => _ = PickFolderAsync();
        var openM3u = new MenuItem { Header = "Open M3U playlist..." };
        openM3u.Click += (_, _) => _ = PickM3uAsync();
        var archives = new MenuItem { Header = "Music archives..." };
        archives.Click += (_, _) => _ = ShowArchivesAsync();

        var meter = new MenuItem { Header = "Meter" };
        foreach (var (item, kind) in new[] { (_spectrumMeter, MeterKind.Spectrum), (_landscapeMeter, MeterKind.Landscape), (_neonMeter, MeterKind.Neon), (_ninjaMeter, MeterKind.LastNinja), (_direMeter, MeterKind.DireGuys), (_outrunMeter, MeterKind.Outrun) }.Concat(_shaderMeterItems.Select(m => (m.Value, m.Key))))
        {
            item.ToggleType = MenuItemToggleType.Radio;
            item.GroupName = "Meter";
            item.Click += (_, _) => ChooseMeter(kind);
            meter.Items.Add(item);
        }

        // Each in its own colours, so they are seen before one is chosen.
        var colours = new MenuItem { Header = "Colours" };
        foreach (var scheme in SidPlayerPalette.Schemes)
        {
            var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            foreach (var colour in scheme.Voices.Take(4))
                dots.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(4.5), Background = SidPlayerPalette.Brush(colour) });
            var name = new TextBlock { Text = scheme.Name, Width = 104, VerticalAlignment = VerticalAlignment.Center };
            var item = new MenuItem
            {
                Header = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, dots } },
                ToggleType = MenuItemToggleType.Radio,
                GroupName = "Colours",
                IsChecked = SidPlayerPalette.Chosen == scheme,
            };
            AutomationProperties.SetName(item, scheme.Name);
            item.Click += (_, _) => ChooseColours(scheme);
            colours.Items.Add(item);
        }

        var chip = new MenuItem { Header = "SID chip" };
        foreach (var (item, model) in new[] { (_tuneChip, (string?)null), (_chip6581, "6581"), (_chip8580, "8580") })
        {
            item.ToggleType = MenuItemToggleType.Radio;
            item.GroupName = "Chip";
            item.IsChecked = _settings.SidChip == model;
            item.Click += (_, _) => ChooseChip(model);
            chip.Items.Add(item);
        }

        // How the window is drawn, for a computer where the usual way shows nothing: Windows only.
        var graphics = new MenuItem { Header = "Graphics", IsVisible = OperatingSystem.IsWindows() };
        foreach (var (header, mode) in new[] { ("Graphics card", GraphicsMode.Gpu), ("Graphics card, compatible", GraphicsMode.Compatible), ("Software", GraphicsMode.Software) })
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, GroupName = "Graphics", IsChecked = Graphics.Mode == mode };
            item.Click += (_, _) =>
            {
                if (mode != Graphics.Mode)
                    RestartDrawing(mode);
            };
            graphics.Items.Add(item);
        }

        // The DJ voice: downloaded when asked for, and a line said over what plays to hear it.
        var dj = new MenuItem { Header = "DJ voice", IsVisible = VoiceFiles.Available };
        _djOn.IsChecked = _settings.DjVoice;
        _djOn.Click += (_, _) => _ = SwitchVoiceAsync(_djOn.IsChecked);
        var often = new MenuItem { Header = "How often" };
        foreach (var (header, every) in new[] { ("Every tune", 1), ("Every other tune", 2), ("Every third tune", 3), ("Now and then", 0) })
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, GroupName = "DjEvery", IsChecked = _settings.DjEvery == every };
            item.Click += (_, _) =>
            {
                _settings.DjEvery = every;
                _settings.Save();
                _introsSince = 0;
                PrepareIntro();
            };
            often.Items.Add(item);
        }
        var loud = new MenuItem { Header = "Voice volume" };
        foreach (var (header, level) in new[] { ("Loud", VoiceLevel.Loud), ("Normal", VoiceLevel.Normal), ("Quiet", VoiceLevel.Quiet) })
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, GroupName = "DjLevel", IsChecked = _settings.DjLevel == level };
            item.Click += (_, _) =>
            {
                _settings.DjLevel = level;
                _settings.Save();
            };
            loud.Items.Add(item);
        }
        var voices = new MenuItem { Header = "Voice" };
        foreach (var voice in DjVoices.All)
        {
            var item = new MenuItem { Header = voice.Shown, ToggleType = MenuItemToggleType.Radio, GroupName = "DjVoiceName" };
            item.Click += (_, _) => _ = ChooseVoiceAsync(voice);
            _djVoices.Add((voice, item));
            voices.Items.Add(item);
            if (voice == DjVoices.LjSpeech)
            {
                voices.Items.Add(new Separator());
                voices.Items.Add(_djKokoroNote);
            }
        }
        var style = new MenuItem { Header = "Style", Items = { _djCalm, _djParty } };
        _djCalm.Click += (_, _) => _ = ChooseStyleAsync(party: false);
        _djParty.Click += (_, _) => _ = ChooseStyleAsync(party: true);
        dj.Items.Add(_djOn);
        dj.Items.Add(voices);
        dj.Items.Add(style);
        dj.Items.Add(often);
        dj.Items.Add(loud);
        dj.Items.Add(_djSay);
        dj.Items.Add(new Separator());
        dj.Items.Add(_djDownload);
        dj.Items.Add(_djRemove);
        dj.SubmenuOpened += (_, _) => ShowVoice();
        ShowVoice();
        _djSay.Click += (_, _) => _ = SaySomethingAsync();
        _djDownload.Click += (_, _) => _ = DownloadVoiceAsync();
        _djRemove.Click += (_, _) => _ = RemoveVoiceAsync();

        var menu = new Button
        {
            Content = new PathIcon
            {
                Data = Geometry.Parse("M0,0 H16 V2 H0 Z M0,6 H16 V8 H0 Z M0,12 H16 V14 H0 Z"),
                Width = 16,
                Height = 14,
            },
            Padding = new Thickness(9, 7),
            VerticalAlignment = VerticalAlignment.Center,
            Flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight, Items = { openFolder, openM3u, archives, _showPlaylists, _everySong, new Separator(), _exportNotes, _exportSound, new Separator(), meter, colours, chip, dj, graphics, new Separator(), _checkForUpdates, checkNow, new Separator(), _smallFont, _bigFont } },
        };
        ToolTip.SetTip(menu, "Menu");
        AutomationProperties.SetName(menu, "Menu");
        InPlayerColours(menu);
        return menu;
    }

    /// <summary>The DJ voice's menu as the voice is: downloaded, or not.</summary>
    private void ShowVoice()
    {
        bool installed = VoiceFiles.Installed;
        _djDownload.IsVisible = !installed;
        _djRemove.IsVisible = installed;
        _dj.Lit = _settings.DjVoice && installed;
        var chosen = DjVoices.Chosen(_settings.DjVoiceName);
        foreach (var (voice, item) in _djVoices)
            item.IsChecked = voice == chosen;
        _djKokoroNote.IsVisible = !VoiceFiles.KokoroInstalled;
        _djCalm.IsChecked = !_settings.DjParty;
        _djParty.IsChecked = _settings.DjParty;
    }

    /// <summary>
    /// The DJ's voice changed to <paramref name="voice"/> - Kokoro's downloaded first, if they are not
    /// yet, and left as it was if they are not - and heard at once, saying who it is.
    /// </summary>
    private async Task ChooseVoiceAsync(DjVoice voice)
    {
        if ((voice.Kokoro ? !VoiceFiles.KokoroInstalled : !VoiceFiles.Installed) && !await VoiceDownloadWindow.ShowAsync(this, voice.Kokoro))
        {
            ShowVoice();
            return;
        }
        _settings.DjVoiceName = voice.Id;
        _settings.Save();
        ShowVoice();
        // The next tune's line said again, in this voice.
        PrepareIntro();
        await SaySomethingAsync(_settings.DjParty ? $"Hi, I'm {voice.Name}! Make some noise!" : $"Hi, I'm {voice.Name}. Let's play some music.");
    }

    /// <summary>The DJ's style - calm, or as at a party - changed, and heard at once.</summary>
    private async Task ChooseStyleAsync(bool party)
    {
        if (_settings.DjParty != party)
        {
            _settings.DjParty = party;
            _settings.Save();
            PrepareIntro();
        }
        ShowVoice();
        if (VoiceFiles.Installed)
            await SaySomethingAsync(party ? "Party people! Make some noise!" : "Welcome back. Let's enjoy some music.");
    }

    /// <summary><paramref name="text"/> said by <paramref name="voice"/>, as at a party or not, and
    /// levelled to be played: off the window's thread, so what it needs is given, not read here.</summary>
    private static async Task<VoiceClip> SpeakAsync(string text, DjVoice voice, bool party, CancellationToken cancel = default)
    {
        var clip = await VoiceEngine.Shared.SayAsync(text, cancel, voice, party ? PartySound.Speed : 1);
        return (party ? PartySound.Styled(clip) : clip).Leveled();
    }

    /// <summary>The DJ's line about a tune picked by hand, being said - let go of when another is picked.</summary>
    private CancellationTokenSource? _greeting;

    /// <summary>
    /// A tune picked by hand from a playlist - or gone to with next or previous - with the DJ on: a line about it said over its start, as
    /// Say something now says it - asked for before the tune loads, so it is the voice's next line,
    /// ahead of the one for the tune after. Not said if another tune plays by the time it is ready;
    /// whatever goes wrong, the tune plays on without it.
    /// </summary>
    private async void GreetPicked(PlaylistTune tune)
    {
        _greeting?.Cancel();
        _greeting = null;
        if (!_settings.DjVoice || !VoiceFiles.Installed)
            return;
        using var cancel = _greeting = new CancellationTokenSource();
        bool party = _settings.DjParty;
        try
        {
            string line = IntroText.Now(FactsOf(tune), _random, party);
            var clip = await SpeakAsync(line, DjVoices.Chosen(_settings.DjVoiceName), party, cancel.Token);
            if (_closed || cancel.IsCancellationRequested || _queueTune != tune || _finished)
                return;
            _saying?.Dispose();
            _saying = AudioOutput.SayOver(rate => clip.Play(rate, VoiceGain), duck: DuckUnderVoice);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Cancelled, or the voice could not speak: the tune plays on.
        }
        finally
        {
            if (_greeting == cancel)
                _greeting = null;
        }
    }

    /// <summary>What is known of the tune playing, to say it by.</summary>
    private TuneFacts? PlayingFacts() => !HasTune ? null
        : new TuneFacts(_title.Text, _file?.Author ?? _recordingTags?.Artist, _file?.Released ?? _recordingTags?.Year, _player?.Shown);

    /// <summary>The DJ's line about the tune playing - or a hello - said over the music, the voice
    /// downloaded first if it is not yet. Whatever goes wrong, the music plays on; why is said.</summary>
    /// <param name="text">What to say - or, none, a line about the tune playing.</param>
    private async Task SaySomethingAsync(string? text = null)
    {
        if (!VoiceFiles.Installed && !await VoiceDownloadWindow.ShowAsync(this))
            return;
        ShowVoice();
        bool party = _settings.DjParty;
        string line = text ?? IntroText.Now(PlayingFacts(), _random, party);
        try
        {
            var clip = await SpeakAsync(line, DjVoices.Chosen(_settings.DjVoiceName), party);
            if (_closed)
                return;
            _saying?.Dispose();
            _saying = AudioOutput.SayOver(rate => clip.Play(rate, VoiceGain), duck: DuckUnderVoice);
        }
        catch (VoiceException ex)
        {
            await MessageWindow.ShowAsync(this, "The DJ voice could not speak", $"{char.ToUpperInvariant(ex.Message[0])}{ex.Message[1..]}.");
        }
    }

    /// <summary>How loud the music is under the DJ's voice: about 10 dB down.</summary>
    private const float DuckUnderVoice = 0.3f;

    /// <summary>How loud the DJ speaks, as it is said: the volume knob's gain and the voice's own level.</summary>
    private float VoiceGain() => _volumeKnob.Gain * _settings.DjLevel switch
    {
        VoiceLevel.Loud => 1f,
        VoiceLevel.Quiet => 0.45f,
        _ => 0.7f,
    };

    /// <summary>Introduce the tunes, switched on or off - on, the voice downloaded first if it is not
    /// yet, and left off if it is not.</summary>
    private async Task SwitchVoiceAsync(bool on)
    {
        if (on && !VoiceFiles.Installed && !await VoiceDownloadWindow.ShowAsync(this))
            on = false;
        _djOn.IsChecked = on;
        if (_settings.DjVoice != on)
        {
            _settings.DjVoice = on;
            _settings.Save();
        }
        ShowVoice();
        _introsSince = 0;
        PrepareIntro();
    }

    /// <summary>The DJ's line for the tune of the list that comes next, being said - or said.</summary>
    private sealed record Upcoming(PlaylistTune Tune, Task<VoiceClip?> Line, CancellationTokenSource Cancel);

    private Upcoming? _upcoming;

    /// <summary>The tune the window is going on to by itself, to be introduced when it starts - if its line is ready.</summary>
    private PlaylistTune? _introFor;

    /// <summary>The line being said before the tune playing.</summary>
    private Announcement? _announcement;

    /// <summary>Tunes gone on to since the DJ last spoke: for every other, or every third.</summary>
    private int _introsSince;

    /// <summary>
    /// The DJ's line for the tune after the one playing, said by the voice while this one plays - if
    /// the voice is on and downloaded, and that tune is one to be introduced. Never waited for: a line
    /// not ready when its tune comes, or that cannot be said, is let go, and the tune plays at once.
    /// </summary>
    private void PrepareIntro()
    {
        _upcoming?.Cancel.Cancel();
        _upcoming = null;
        if (!_settings.DjVoice || !VoiceFiles.Installed || _queue is not { } list || _queueTune is not { } tune || After(list, tune) is not { } next)
            return;
        bool due = _settings.DjEvery switch
        {
            0 => _random.NextDouble() < 0.3,
            var every => _introsSince + 1 >= every,
        };
        if (!due)
            return;
        var cancel = new CancellationTokenSource();
        var random = new Random(_random.Next());
        var nextTune = next.Tune;
        var voice = DjVoices.Chosen(_settings.DjVoiceName);
        bool party = _settings.DjParty;
        var line = Task.Run(async () =>
        {
            try
            {
                var text = IntroText.Next(FactsOf(nextTune), random, party);
                if (text is null)
                    return null;
                return await SpeakAsync(text, voice, party, cancel.Token);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Whatever went wrong, the tune comes without its line.
                return (VoiceClip?)null;
            }
        });
        _upcoming = new Upcoming(nextTune, line, cancel);
    }

    /// <summary>What is known of a tune of a list, to introduce it by: its title and composer as the
    /// list has them, and - a .sid or a song file on this computer - the year it came out and its music player.</summary>
    private static TuneFacts FactsOf(PlaylistTune tune)
    {
        string? released = null, player = null;
        if ((tune.Path.EndsWith(".sid", StringComparison.OrdinalIgnoreCase) || SongFile.IsName(tune.Path)) && File.Exists(tune.Path))
        {
            var bytes = File.ReadAllBytes(tune.Path);
            var file = SidFile.Parse(bytes);
            released = file.Released;
            player = SidPlayers.Identify(file, bytes).Player?.Shown;
        }
        return new TuneFacts(tune.Title, tune.Author, released, player);
    }

    /// <summary>The DJ's line for the tune starting, if the window went on to it by itself and the line
    /// is ready - taken once; nothing otherwise, and the tune starts as it always has.</summary>
    private VoiceClip? TakeIntro()
    {
        var tune = _introFor;
        _introFor = null;
        if (tune is null || tune != _queueTune || _upcoming is not { } upcoming || upcoming.Tune != tune)
            return null;
        _upcoming = null;
        if (upcoming.Line is not { IsCompletedSuccessfully: true, Result: { Samples.Length: > 0 } clip })
        {
            upcoming.Cancel.Cancel();
            return null;
        }
        _introsSince = 0;
        return clip;
    }

    /// <summary>The line, then <paramref name="engine"/> - over <paramref name="before"/>, fading, if there is one.</summary>
    private Announcement Introduce(VoiceClip clip, ITunePlayback engine, NAudio.Wave.IWaveProvider? before)
    {
        int rate = engine.WaveFormat.SampleRate;
        return new Announcement(clip.Play(rate, VoiceGain), clip.FramesAt(rate), engine, before, DuckUnderVoice);
    }

    private async Task DownloadVoiceAsync()
    {
        await VoiceDownloadWindow.ShowAsync(this);
        ShowVoice();
    }

    private async Task RemoveVoiceAsync()
    {
        if (!await MessageWindow.AskAsync(this, "Remove the DJ voice?",
                $"The speech engine and the voices are deleted from {VoiceFiles.Folder}{(Directory.Exists(VoiceFiles.KokoroFolder) ? $" and {VoiceFiles.KokoroFolder}" : "")}. They can be downloaded again from the menu.", "Remove", "Cancel"))
            return;
        _saying?.Dispose();
        _saying = null;
        if (VoiceFiles.Remove() is { } why)
            await MessageWindow.ShowAsync(this, "The DJ voice could not be removed", why);
        ShowVoice();
    }

    /// <summary>The playlist strip shown or hidden, the menu's tick with it - and the choice kept,
    /// unless it is only the start's default.</summary>
    private void ShowPlaylists(bool show, bool remember = true)
    {
        _strip.IsVisible = show;
        _showPlaylists.IsChecked = show;
        if (remember && _settings.ShowPlaylists != show)
        {
            _settings.ShowPlaylists = show;
            _settings.Save();
        }
    }

    /// <summary>How much larger than the small size the text is: 1, or <see cref="BigFont"/>.</summary>
    private double TextScale => _settings.BigFont ? BigFont : 1;

    /// <summary>Every text in the window at the size chosen in the menu - the small one is the size
    /// it always was - and the menu's choice ticked.</summary>
    private void ChooseMeter(MeterKind kind)
    {
        _settings.Meter = kind;
        _settings.Save();
        ShowMeter();
    }

    /// <summary>The chosen meter, the others hidden: they go on following the sound, unpainted, so
    /// one chosen while the tune plays or stands still shows it as it is.</summary>
    private void ShowMeter()
    {
        var meter = _settings.Meter;
        if (meter == MeterKind.Neon)
            _neon ??= AddMeter(new NeonSpectrumView());
        else if (meter == MeterKind.LastNinja)
            _ninja ??= AddMeter(new NinjaView());
        else if (meter == MeterKind.DireGuys)
            _dire ??= AddMeter(new DireView());
        else if (meter == MeterKind.Outrun)
            _outrun ??= AddMeter(new OutrunView());
        else if (!_shaderMeters.ContainsKey(meter) && Array.FindIndex(ShaderMeters, m => m.Kind == meter) is >= 0 and var made)
        {
            var view = AddMeter(ShaderMeters[made].Make());
            _shaderMeters[meter] = view;
            if (view is ChristmasView game)
            {
                game.Best = _settings.ChristmasBest;
                game.BestBeaten += best => Dispatcher.UIThread.Post(() =>
                {
                    _settings.ChristmasBest = best;
                    _settings.Save();
                });
            }
        }
        _landscape.IsVisible = _landscapeMeter.IsChecked = meter == MeterKind.Landscape;
        _neonMeter.IsChecked = meter == MeterKind.Neon;
        _ninjaMeter.IsChecked = meter == MeterKind.LastNinja;
        _direMeter.IsChecked = meter == MeterKind.DireGuys;
        _outrunMeter.IsChecked = meter == MeterKind.Outrun;
        foreach (var (kind, item) in _shaderMeterItems)
            item.IsChecked = meter == kind;
        if (_neon is not null)
            _neon.IsVisible = _neonMeter.IsChecked;
        if (_ninja is not null)
            _ninja.IsVisible = _ninjaMeter.IsChecked;
        if (_dire is not null)
            _dire.IsVisible = _direMeter.IsChecked;
        if (_outrun is not null)
            _outrun.IsVisible = _outrunMeter.IsChecked;
        foreach (var (kind, view) in _shaderMeters)
            view.IsVisible = meter == kind;
        _spectrum.IsVisible = _spectrumMeter.IsChecked = meter is not (MeterKind.Landscape or MeterKind.Neon or MeterKind.LastNinja or MeterKind.DireGuys or MeterKind.Outrun)
            && !_shaderMeterItems.ContainsKey(meter);
    }

    /// <summary>The meter full screen - the window's layout hidden, the meter filling the screen,
    /// any meter, a click still going on to the next - or back where it was, the window as it was.</summary>
    private void ToggleMeterFullScreen()
    {
        if (_fullFrom is { } from)
        {
            _fullHost.Children.Remove(_spectrumHost);
            _fullHost.IsVisible = false;
            _spectrumHost.Margin = from.Margin;
            _spectrumHost.Height = from.Height;
            _layout.Children.Insert(from.Index, _spectrumHost);
            _layout.IsVisible = true;
            _fullFrom = null;
            WindowState = from.State;
            _meterFull.Glyph = TransportGlyph.FullScreen;
            ToolTip.SetTip(_meterFull, "Full screen - Esc leaves it");
            _videoView.FullScreen = false;
            return;
        }
        int index = _layout.Children.IndexOf(_spectrumHost);
        _fullFrom = (index, _spectrumHost.Margin, _spectrumHost.Height, WindowState);
        _layout.Children.RemoveAt(index);
        _spectrumHost.Margin = default;
        _spectrumHost.Height = double.NaN;
        _fullHost.Children.Add(_spectrumHost);
        _fullHost.IsVisible = true;
        _layout.IsVisible = false;
        WindowState = WindowState.FullScreen;
        _meterFull.Glyph = TransportGlyph.LeaveFullScreen;
        ToolTip.SetTip(_meterFull, "Leave full screen (Esc)");
        // A film full screen is a film player: its controls come with the mouse.
        _videoView.FullScreen = _videoView.IsVisible;
    }

    /// <summary>A meter made the first time it is chosen, put under the empty window's text.</summary>
    private T AddMeter<T>(T meter) where T : Control
    {
        _spectrumHost.Children.Insert(_spectrumHost.Children.IndexOf(_empty), meter);
        return meter;
    }

    /// <summary>
    /// The scopes at half their height where the window is too low for all of the instrument panel under
    /// them, as on a laptop whose screen is scaled up: the rows and the panel have what they leave. By the
    /// window's height alone, so that nothing changes place from one tune to the next.
    /// </summary>
    private void ShareHeight()
    {
        // What is above the rows and below them, and what the panel needs, which grows with the text.
        _scopeRow.Height = ClientSize.Height < 435 + (390 * TextScale) ? ScopesHeight / 2 : ScopesHeight;
    }

    private void ShowFontSize()
    {
        double scale = TextScale;
        ShareHeight();
        _title.FontSize = 20 * scale;
        _details.FontSize = 11.5 * scale;
        _open.FontSize = 12 * scale;
        _favouriteText.FontSize = 12 * scale;
        BuildSongPills();
        _strip.TextScale = scale;
        _timeBar.TextScale = scale;
        _timeBar.Height = 22 * scale;
        _empty.FontSize = 14 * scale;
        _retroStatus.FontSize = 12 * scale;
        _view.TextScale = scale;
        _moduleView.TextScale = scale;
        _audioView.TextScale = scale;
        _piano.TextScale = scale;
        _wordsView.Scale = scale;
        _creditsView.Scale = scale;
        foreach (var scope in _scopes)
        {
            scope.TextScale = scale;
            scope.InvalidateVisual();
        }
        _smallFont.IsChecked = !_settings.BigFont;
        _bigFont.IsChecked = _settings.BigFont;
    }

    /// <summary>The Music archives window: where HVSC and Modland come from, and whether they are shown.</summary>
    private Task ShowArchivesAsync() => ArchivesWindow.ShowAsync(this, _settings, _hvsc, source =>
    {
        _strip.ShowCollectionRow(MusicSource.Hvsc, !_settings.HideHvsc);
        _strip.ShowCollectionRow(MusicSource.Modland, !_settings.HideModland);
        if (source is not null)
            _strip.CollectionChanged(source);
    });

    /// <summary>HVSC being copied or updated, told on its row above the playlists as the music plays on;
    /// and once it is in, which HVSC it is now.</summary>
    private void ShowHvscWork()
    {
        if (_hvsc.Busy)
        {
            var (step, part) = _hvsc.Now;
            _strip.ShowCollectionNote(MusicSource.Hvsc, step.StartsWith("Copying", StringComparison.Ordinal) ? $"copying {part * 100:0}%" : "updating...",
                                      $"{step}... {part * 100:0}%");
        }
        else
            _strip.ShowCollectionNote(MusicSource.Hvsc, null);
    }

    /// <summary>Where every tune the user has is: in the playlists, playing, and last played.</summary>
    private HashSet<string> TunePaths() =>
        _strip.Lists.SelectMany(p => p.OwnOrder).Concat(_queue?.OwnOrder ?? []).Select(t => t.Path)
            .Concat(Favourites.FirstSongPaths).Concat(new[] { _path, _settings.LastTune }.OfType<string>()).ToHashSet();

    /// <summary>The playlists' tunes that were in the copy of HVSC in <paramref name="from"/> played from the
    /// one in <paramref name="to"/>, where the update may have moved them.</summary>
    private async Task FollowHvscAsync(string from, string to, IReadOnlyDictionary<string, string> moves)
    {
        var paths = TunePaths();
        var moved = await Task.Run(() => HvscArchive.Follow(paths, from, to, moves));
        if (moved.Count == 0)
            return;
        // The one playing first: its playlist may be none of the strip's own.
        foreach (var tune in (_queue?.OwnOrder ?? []).Where(t => moved.ContainsKey(t.Path)))
            tune.MovedTo(moved[tune.Path]);
        _strip.TunesMoved(moved);
        if (_path is { } playing)
            _path = moved.GetValueOrDefault(playing, playing);
        if (_settings.LastTune is { } last)
            _settings.LastTune = moved.GetValueOrDefault(last, last);
        _settings.Save();
    }

    /// <summary>The first start asks whether to look for updates - off until the user says yes,
    /// and asked once, either way. Then, when it is on, a newer release is offered.</summary>
    private async Task CheckForUpdatesAsync()
    {
        if (_settings.CheckForUpdates is null)
        {
            _settings.CheckForUpdates = await MessageWindow.AskAsync(this, "Check for updates?",
                "Should MagPlaySID check for a newer version each time it starts? It asks the website " +
                "which version is the latest, and nothing else.\n\nThis can be changed later in the menu at the top right.");
            _settings.Save();
            _checkForUpdates.IsChecked = _settings.CheckForUpdates == true;
        }

        if (_settings.CheckForUpdates != true || await UpdateCheck.NewerVersionAsync() is not { } newer)
            return;

        await OfferUpdateAsync(newer);
    }

    /// <summary>Looked for from the menu, while MagPlaySID runs: told either way.</summary>
    private async Task CheckForUpdatesNowAsync()
    {
        if (await UpdateCheck.LatestAsync() is not { } latest)
            await MessageWindow.ShowAsync(this, "Check for updates",
                "GitHub, where the releases are, did not answer. Is this computer online? Try again in a while.");
        else if (latest.Version <= UpdateCheck.Current)
            await MessageWindow.ShowAsync(this, "Check for updates",
                $"This is the latest MagPlaySID, {UpdateCheck.Describe(UpdateCheck.Current)}.");
        else
            await OfferUpdateAsync(latest);
    }

    /// <summary>A newer release offered - updated in place on Update, then this copy closed as the
    /// new one starts.</summary>
    private async Task OfferUpdateAsync(AppUpdate.Release newer)
    {
        if (await UpdateWindow.ShowAsync(this, newer))
            Close();
    }

    /// <summary>A scope for each voice - three a chip, headed as the score's columns are - made
    /// again only when the number changes; a change of chips unmutes every voice.</summary>
    /// <summary>A scope for each voice - and one more for a digi, when the tune turns out to play
    /// one, put beside the voices' without making them anew, so their muting stays.</summary>
    private void BuildScopes(int voices, bool digi = false)
    {
        int count = voices + (digi ? 1 : 0);
        string kind = _recording is not null ? "recording" : _module is not null ? "module" : "sid";
        if (_scopes.Length == count && kind == _scopesFor)
            return;

        if (_scopes.Length != voices || kind != _scopesFor)
        {
            _scopesFor = kind;
            Array.Clear(_muted);
            _scopeRow.Children.Clear();
            _scopes = new VoiceScopeView[voices];
            for (int i = 0; i < voices; i++)
            {
                string? name = _recording is not null ? (i == 0 ? "LEFT" : "RIGHT")
                    : _module is not null ? $"CH {i + 1}" : voices > 3 ? $"SID{i / 3 + 1} V{i % 3 + 1}" : null;
                // Narrow, a module's channel is its number, a multi-SID tune's voice its SID's and its own: 4.2.
                string? shortName = _module is not null ? $"{i + 1}" : _recording is null && voices > 3 ? $"{(i / 3) + 1}.{(i % 3) + 1}" : null;
                var scope = new VoiceScopeView(i, name, shortName: shortName) { TextScale = TextScale };
                scope.MuteToggled += (voice, muted) =>
                {
                    _muted[voice] = muted;
                    _engine?.SetVoiceMuted(voice, muted);
                };
                scope.SoloAsked += Solo;
                _scopes[i] = scope;
                _scopeRow.Children.Add(scope);
            }
        }
        if (digi)
        {
            var scope = new VoiceScopeView(voices, "DIGI", digi: true) { TextScale = TextScale };
            _scopes = [.. _scopes, scope];
            _scopeRow.Children.Add(scope);
        }

        _scopeRow.ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", count)));
        for (int i = 0; i < count; i++)
        {
            _scopes[i].Margin = new Thickness(i == 0 ? 0 : 5, 0, i == count - 1 ? 0 : 5, 0);
            Grid.SetColumn(_scopes[i], i);
        }
    }

    /// <summary>The kind a module's stereo width is kept for: null for the Amiga's, whose four
    /// channels are panned hard left and right; "S3M", "XM" or "IT" for those panned by their
    /// instruments, which sound as they were made at full width.</summary>
    private static string? StereoKind(ITrackerModule module) => module.Format is "S3M" or "XM" or "IT" ? module.Format : null;

    private double StereoWidthFor(ITrackerModule module) =>
        StereoKind(module) is { } kind ? _settings.StereoWidths.GetValueOrDefault(kind, 1) : _settings.StereoWidth;

    /// <summary>A voice heard alone: every other muted - or, when it is alone already, all heard again.</summary>
    private void Solo(int voice)
    {
        var mutable = _scopes.Where(s => s.Mutable).ToArray();
        bool alone = mutable.All(s => s.Muted == (Array.IndexOf(_scopes, s) != voice));
        for (int i = 0; i < mutable.Length; i++)
        {
            int at = Array.IndexOf(_scopes, mutable[i]);
            bool muted = !alone && at != voice;
            mutable[i].Muted = muted;
            if (at < _muted.Length)
                _muted[at] = muted;
            _engine?.SetVoiceMuted(at, muted);
        }
    }

    private void ShowEmpty()
    {
        bool loaded = HasTune;
        _empty.IsVisible = !loaded;
        _previous.IsEnabled = _playPause.IsEnabled = _fastForward.IsEnabled = _repeat.IsEnabled = loaded;
        // Only with a tune to add: an empty window offers Open alone, not a button that cannot be used.
        _favourite.IsVisible = loaded;
        _stereo.IsVisible = _module is not null;
        // The details go on under the buttons, as far as the volume - or the stereo, which reaches as low.
        Grid.SetColumnSpan(_details, _stereo.IsVisible ? 1 : 2);
        _details.Margin = new Thickness(0, 2, _stereo.IsVisible ? 16 : 100, 0);
        ShowNextTune();
        _songRow.IsVisible = _file is { Songs: > 1 };
        if (!loaded)
        {
            _title.Text = UpdateCheck.Product;
            _details.Text = "Plays a .sid, a tracker module or a recording, and shows its notes as they play";
            _retroStatus.Text = "";
        }
    }

    /// <summary>A key struck: while no tune plays - none opened, or paused - a piano's note, the key
    /// glowing, and a puff of magic dust from it. While one plays the keys only show it.</summary>
    private void StrikeKey(int key, Point top)
    {
        if (_engine is { Paused: false })
            return;
        // No sound card to play it on: the glow and the dust still show. Its note sounds once the
        // stream is open.
        OpenPianoSoon();
        _pianoSynth.Strike(key);
        _piano.Glow(key);
        if (_piano.TranslatePoint(top, _dust) is { } at)
            _dust.Burst(at);
    }

    private bool _pianoOpening;

    /// <summary>The sound device's failure told once: a playlist would tell it at every tune.</summary>
    private bool _soundTold;

    /// <summary>The piano's stream opened off the window's thread, when it is not open or opening.</summary>
    private void OpenPianoSoon()
    {
        if (_pianoOutput is not null || _pianoOpening)
            return;
        _pianoOpening = true;
        var synth = _pianoSynth;
        Task.Run(() =>
        {
            IAudioOutput? output = null;
            try
            {
                output = AudioOutput.Start(synth, latencyMs: 40);
            }
            catch (Exception ex) when (ex is InvalidOperationException or PortAudioSharp.PortAudioException)
            {
            }
            Dispatcher.UIThread.Post(() =>
            {
                _pianoOpening = false;
                if (_closed)
                    output?.Dispose();
                else
                    _pianoOutput ??= output;
            });
        });
    }

    private bool _closed;

    private void StopPiano()
    {
        var output = _pianoOutput;
        _pianoOutput = null;
        output?.Stop();
        output?.Dispose();
    }

    private enum NotesFormat
    {
        Text,
        Pdf,
        MusicXml,
        Midi,
    }

    /// <summary>The song playing's notes saved where the user says: as text, engraved as sheet music
    /// in a PDF, as MusicXML or as MIDI - a .sid's transcription, a module's notes as its player
    /// plays them, a recording's as heard in it. Made off the UI thread - a long tune is many pages,
    /// and a module is played through for its notes.</summary>
    private async Task ExportNotesAsync(NotesFormat format)
    {
        string product = UpdateCheck.Product;
        string suggested;
        Func<NoteSheet> sheetOf;
        Func<MidiFile> midiOf;
        if (_module is { } module && _path is { } modulePath)
        {
            var length = _length?.Total ?? UnmeasuredLength;
            suggested = SoundExport.FileName(module, modulePath);
            sheetOf = () => NoteSheets.FromModule(module, modulePath, length);
            midiOf = () => MidiExport.FromModule(module, modulePath, length, product);
        }
        else if (_file is { } file && _transcription is { } transcription && _wholeTranscribed)
        {
            var sheet = NoteSheet.Of(file, _song, transcription.Score, transcription.Timeline);
            suggested = sheet.FileName;
            int song = _song;
            sheetOf = () => sheet;
            midiOf = () => MidiExport.FromSid(file, song, transcription.Score, transcription.Timeline, product);
        }
        else if (_recording is { } recording && _heardNotes.TryGetValue(recording, out var heard))
        {
            var tags = _recordingTags ?? new AudioTags(null, null, null, null);
            suggested = Path.GetFileNameWithoutExtension(recording);
            string name = string.IsNullOrWhiteSpace(tags.Title) ? suggested : tags.Title.Trim();
            sheetOf = () => NoteSheets.FromRecording(heard, recording, tags);
            midiOf = () => MidiExport.FromRecording(heard, name, product);
        }
        else
            return;
        Action<Stream> write = format switch
        {
            NotesFormat.Pdf => stream => SheetMusic.WritePdf(sheetOf(), stream, product),
            NotesFormat.MusicXml => stream => MusicXml.Write(sheetOf(), stream, product),
            NotesFormat.Midi => stream => midiOf().Write(stream),
            _ => stream =>
            {
                using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), leaveOpen: true);
                writer.Write(sheetOf().ToText(product));
            },
        };

        var (title, extension, kind) = format switch
        {
            NotesFormat.Pdf => ("Export the notes as sheet music", "pdf", "PDF"),
            NotesFormat.MusicXml => ("Export the notes as MusicXML", "musicxml", "MusicXML"),
            NotesFormat.Midi => ("Export the notes as MIDI", "mid", "MIDI"),
            _ => ("Export the notes as text", "txt", "Text"),
        };
        var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggested,
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(kind) { Patterns = [$"*.{extension}"] }],
            ShowOverwritePrompt = true,
        });
        if (target is null)
            return;

        try
        {
            await using var stream = await target.OpenWriteAsync();
            if (stream.CanSeek)
                stream.SetLength(0);
            await Task.Run(() => write(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageWindow.ShowAsync(this, "Cannot export the notes", ex.Message);
        }
    }

    /// <summary>The song playing's sound saved where the user says, in any of the formats - a
    /// recording's in any but its own: played apart from what is heard, as fast as it goes - or a
    /// recording read through - a window showing how far with a Cancel.</summary>
    private async Task ExportSoundAsync(SoundFormat format)
    {
        // What plays now, taken before asking: the playlist may move on while the user chooses.
        int song = _song;
        var (playingModule, playingFile, playingPath, playingRecording) = (_module, _file, _path, _recording);
        if (playingModule is null && playingRecording is null && (playingFile is null || !(_wholeTranscribed || _lengthUnknown)))
            return;
        var muted = _muted.ToArray();
        var chip = ChosenChip;
        double width = _stereo.Value;
        string name = SoundExport.Name(format), extension = SoundExport.Extension(format);
        // The song's length and a fade after it, unless it ends in silence of its own - as asked; a
        // recording's is all of it.
        var length = _length?.Total ?? UnmeasuredLength;
        double fadeSeconds = 0;
        if (playingRecording is null)
        {
            if (await MessageWindow.ExportLengthAsync(this, $"Export the sound as {name}", length,
                    _length is { EndsQuiet: true } ? 0 : SoundExport.FadeSeconds) is not var (asked, fade))
                return;
            (length, fadeSeconds) = (asked, fade);
        }
        bool fadeOut = fadeSeconds > 0;
        string title;
        Func<IProgress<double>, CancellationToken, short[]> render;
        Action<Stream, short[]> write;
        if (playingRecording is { } recording)
        {
            title = Path.GetFileNameWithoutExtension(recording);
            int rate = 0, channels = 0;
            render = (progress, cancel) =>
            {
                var (samples, r, c) = SoundExport.Render(recording, progress, cancel);
                (rate, channels) = (r, c);
                return samples;
            };
            write = (stream, samples) => SoundExport.Write(stream, format, samples, rate, channels, recording);
        }
        else if (playingModule is { } module && playingPath is { } modulePath)
        {
            title = SoundExport.FileName(module, modulePath);
            render = (progress, cancel) => SoundExport.Render(module, length, fadeOut, muted, width, progress, cancel, fadeSeconds);
            write = (stream, samples) => SoundExport.Write(stream, format, samples, module, modulePath);
        }
        else if (playingFile is { } file)
        {
            title = SoundExport.FileName(file, song);
            render = (progress, cancel) => SoundExport.Render(file, song, length, fadeOut, muted, progress, cancel, chip, fadeSeconds);
            write = (stream, samples) => SoundExport.Write(stream, format, samples, file, song);
        }
        else
            return;
        var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"Export the sound as {name}",
            SuggestedFileName = title,
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(name) { Patterns = [$"*.{extension}"] }],
            ShowOverwritePrompt = true,
        });
        if (target is null)
            return;

        using var cancel = new CancellationTokenSource();
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 6 };
        var status = new TextBlock { Text = playingRecording is null ? $"Playing {Clock(length)} of {title}..." : $"Reading {title}...", TextWrapping = TextWrapping.Wrap };
        var stop = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        bool done = false;
        var dialog = new Window
        {
            Title = $"Export the sound as {name}",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(18), Spacing = 14, Children = { status, bar, stop } },
        };
        stop.Click += (_, _) => dialog.Close();
        dialog.Closing += (_, _) =>
        {
            if (!done)
                cancel.Cancel();
        };
        _ = dialog.ShowDialog(this);

        string? failure = null;
        try
        {
            var progress = new Progress<double>(part => bar.Value = part);
            var samples = await Task.Run(() => render(progress, cancel.Token));
            status.Text = $"Writing the {name} file...";
            bar.IsIndeterminate = true;
            stop.IsEnabled = false;
            await using var stream = await target.OpenWriteAsync();
            if (stream.CanSeek)
                stream.SetLength(0);
            await Task.Run(() => write(stream, samples));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SidPlaybackException or InvalidOperationException or ArgumentException)
        {
            failure = ex.Message;
        }
        finally
        {
            done = true;
            dialog.Close();
        }
        if (failure is not null)
            await MessageWindow.ShowAsync(this, "Cannot export the sound", failure);
    }

    private async Task OpenAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a tune",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("SID tunes, tracker modules, recordings and films") { Patterns = ["*.sid", "*.mus", "*.str", "*.sf2", "*.prg", "*.mod", "mod.*", "*.s3m", "*.xm", "*.it", "*.mptm", "*.wav", "*.flac", "*.mp3", "*.ogg", "*.oga", "*.m4a", "*.aac", .. Video.Films.Patterns] }, new FilePickerFileType("Films") { Patterns = [.. Video.Films.Patterns] }, new FilePickerFileType("M3U playlists") { Patterns = ["*.m3u", "*.m3u8"] }, FilePickerFileTypes.All],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            if (M3u.IsPlaylistName(path))
                await OpenM3uAsync([path]);
            else
                PlayFile(path);
        }
    }

    private async Task PickM3uAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open an M3U playlist",
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("M3U playlists") { Patterns = ["*.m3u", "*.m3u8"] }, FilePickerFileTypes.All],
            });
            var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            if (paths.Count > 0)
                await OpenM3uAsync(paths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            await MessageWindow.ShowAsync(this, "Cannot open the playlist", ex.Message);
        }
    }

    /// <summary>M3U playlists from other players, each a playlist kept with the others, the first
    /// played. A line naming a tune of HVSC that is not on this computer plays it from HVSC online;
    /// the lines whose tunes are found nowhere are told of, and left out.</summary>
    private async Task OpenM3uAsync(IReadOnlyList<string> paths)
    {
        Playlist? first = null;
        var problems = new List<string>();
        foreach (var path in paths)
        {
            string file = Path.GetFileName(path);
            M3uList list;
            try
            {
                list = await Task.Run(() => M3u.Load(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                problems.Add($"{file}: {ex.Message}");
                continue;
            }

            MusicCatalog? catalog = null, modland = null;
            string? hvscFailure = null, modlandFailure = null;
            if (list.Entries.Any(e => e.InHvsc is not null))
            {
                try
                {
                    catalog = await Hvsc.CatalogAsync();
                }
                catch (Exception ex) when (ex is MusicSourceException or IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException)
                {
                    hvscFailure = ex.Message;
                }
            }
            if (list.Entries.Any(e => e.InModland is not null))
            {
                try
                {
                    modland = await Modland.CatalogAsync();
                }
                catch (Exception ex) when (ex is MusicSourceException or IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException)
                {
                    modlandFailure = ex.Message;
                }
            }

            var tunes = new List<string>();
            var missing = new List<string>();
            foreach (var entry in list.Entries)
            {
                string? found = entry.Local
                    ?? (entry.InHvsc is { } inHvsc && catalog?.Tune(inHvsc) is { } tune ? Hvsc.LocalPath(tune.Path) : null)
                    ?? (entry.InModland is { } inModland && modland?.Tune(inModland) is { } module ? Modland.LocalPath(module.Path) : null);
                if (found is null)
                    missing.Add(entry.Line);
                else if (!tunes.Any(t => Playlist.SamePath(t, found)))
                    tunes.Add(found);
            }

            if (missing.Count > 0)
            {
                string some = string.Join(Environment.NewLine, missing.Take(5).Select(m => "  " + m));
                string more = missing.Count > 5 ? $"{Environment.NewLine}  ...and {missing.Count - 5} more" : "";
                string why = (hvscFailure is not null ? $"{Environment.NewLine}HVSC could not be reached: {hvscFailure}" : "")
                           + (modlandFailure is not null ? $"{Environment.NewLine}Modland could not be reached: {modlandFailure}" : "");
                problems.Add($"{file}: {(missing.Count == 1 ? "1 tune" : $"{missing.Count} tunes")} not found{(tunes.Count > 0 ? " and left out" : "")}:{Environment.NewLine}{some}{more}{why}");
            }
            if (tunes.Count == 0)
            {
                if (missing.Count == 0)
                    problems.Add($"{file}: there are no tunes in it.");
                continue;
            }
            var playlist = _strip.AddFolder(list.Name, tunes);
            first ??= playlist;
        }

        if (first is not null)
        {
            _foundRun = null;
            PlayFromList(first, first.Tunes[0]);
        }
        if (problems.Count > 0)
            await MessageWindow.ShowAsync(this, first is null ? "Cannot open the playlist" : "Not all of the playlist was found",
                string.Join(Environment.NewLine + Environment.NewLine, problems));
    }

    private async Task PickFolderAsync()
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Open a folder of .sid tunes as a playlist",
                AllowMultiple = false,
            });

            if (folders.Count == 0)
                return;
            if (folders[0].TryGetLocalPath() is { } path)
                await OpenFolderAsync([path]);
            else
                await MessageWindow.ShowAsync(this, "Cannot open the folder", $"{folders[0].Name} is not a folder on this computer.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            await MessageWindow.ShowAsync(this, "Cannot open the folder", ex.Message);
        }
    }

    /// <summary>The tunes in folders - and any tunes - dropped or chosen, as a playlist kept with
    /// the others, played from the first.</summary>
    private async Task OpenFolderAsync(IReadOnlyList<string> paths)
    {
        var tunes = await Task.Run(() => Playlist.FindTunes(paths));
        string name = paths is [var one] && Directory.Exists(one)
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(one)) is { Length: > 0 } folder ? folder : one
            : "Dropped tunes";
        if (tunes.Count == 0)
        {
            await MessageWindow.ShowAsync(this, "No tunes", $"There is no .sid in {name}.");
            return;
        }

        var playlist = _strip.AddFolder(name, tunes);
        _foundRun = null;
        PlayFromList(playlist, playlist.Tunes[0]);
    }

    /// <summary>One tune, on its own - whatever playlist was playing stops there.</summary>
    private void PlayFile(string path)
    {
        _foundRun = null;
        _queue = null;
        _queueTune = null;
        _finished = false;
        _strip.ShowPlaying(null, null);
        Load(path);
    }

    /// <summary>A playlist's tune, and the rest after it; one that will not play is passed over.</summary>
    /// <param name="fetched">A tune just fetched from HVSC or Modland: played as it came, not fetched again.</param>
    private void PlayFromList(Playlist playlist, PlaylistTune tune, PlaylistTune? fetched = null)
    {
        // Each tried once: a repeating playlist none of whose tunes will play comes back round.
        var tried = new HashSet<PlaylistTune>();
        for ((Playlist List, PlaylistTune Tune)? at = (playlist, tune); at is { } here && tried.Add(here.Tune); at = After(here.List, here.Tune))
        {
            if (_foundRun is { } run && !run.Any(h => h.Tune == here.Tune))
            {
                // Played on past the search's hits: the search ends, and the playlist it goes on
                // in is shown, the tune lit.
                _foundRun = null;
                _strip.EndSearch();
            }
            _queue = here.List;
            TakeRound(here.List, here.Tune);
            _queueTune = here.Tune;
            _finished = false;
            _strip.ShowPlaying(here.List, here.Tune);
            // One of HVSC's or Modland's not kept yet - or kept from an older HVSC: fetched, then played.
            if (here.Tune != fetched && MusicSource.NeedsFetchAny(here.Tune.Path))
            {
                _ = FetchThenPlayAsync(here.List, here.Tune);
                return;
            }
            // Every song of it, from the one chosen to play first - or the first - or the one it starts on.
            // A search that asked about songs plays the one it found.
            int? found = here.List.FoundSongs.TryGetValue(here.Tune, out int song) ? song : null;
            if (Load(here.Tune.Path, quiet: true, firstSong: found, everySong: _settings.PlayEverySong))
            {
                // The next of a collection's fetched while this one plays, so it follows without a wait.
                if (After(here.List, here.Tune) is { } next && MusicSource.NeedsFetchAny(next.Tune.Path))
                    Prefetch(next.Tune.Path);
                // And the DJ's line for it said while this one plays, ready when it comes.
                PrepareIntro();
                return;
            }
        }

        EndOfPlaylist();
    }

    /// <summary>The fetch of a collection's tune last asked for: one asked for before it, finished late, is
    /// not played.</summary>
    private int _fetchTurn;

    /// <summary>One of a collection's tunes fetched, then played on in its list - unless another tune has been
    /// chosen meanwhile; why not, in the details line, when it cannot be fetched.</summary>
    private async Task FetchThenPlayAsync(Playlist playlist, PlaylistTune tune)
    {
        int turn = ++_fetchTurn;
        var source = MusicSource.Of(tune.Path)!;
        _chipText = null;
        _details.Text = $"Getting {tune.Title} from {source.Name}...";
        try
        {
            await source.FetchAsync(tune.Path);
        }
        catch (Exception ex) when (ex is MusicSourceException or IOException or UnauthorizedAccessException)
        {
            if (turn == _fetchTurn && _queueTune == tune)
                _details.Text = $"{tune.Title} could not be fetched from {source.Name}: {ex.Message}";
            return;
        }
        if (turn != _fetchTurn || _queueTune != tune || _queue != playlist)
            return;
        _strip.TuneFetched(tune);
        PlayFromList(playlist, tune, fetched: tune);
    }

    /// <summary>A collection's tune fetched ahead of its turn; a failure is let be - it is tried again when
    /// its turn comes.</summary>
    private static async void Prefetch(string path)
    {
        try
        {
            if (MusicSource.Of(path) is { } source)
                await source.FetchAsync(path);
        }
        catch (Exception ex) when (ex is MusicSourceException or IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The tune after <paramref name="tune"/>: the next of the search's hits played from,
    /// while there is one; else the next in its playlist.</summary>
    private (Playlist List, PlaylistTune Tune)? After(Playlist playlist, PlaylistTune tune)
    {
        if (_foundRun is { } run)
        {
            for (int i = 0; i + 1 < run.Count; i++)
                if (run[i].Tune == tune)
                    return run[i + 1];
        }
        if (_settings.Shuffle)
        {
            var order = Shuffled(playlist, tune);
            int at = order.IndexOf((playlist, tune));
            if (at + 1 < order.Count)
                return order[at + 1];
            if (!_settings.RepeatPlaylist || order.Count == 0)
                return null;
            // Every tune played: a new round, shuffled again - once, and kept till it starts, however
            // often the next tune is asked for - not starting on the one just played.
            var scope = ShuffleScope(playlist);
            if (_nextRound is not { } coming || coming.Scope != scope)
            {
                var round = ShufflePool(scope).ToArray();
                Random.Shared.Shuffle(round);
                if (round.Length > 1 && round[0] == (playlist, tune))
                    (round[0], round[^1]) = (round[^1], round[0]);
                _nextRound = coming = new ShuffleRound(scope, [.. round]);
            }
            return coming.Order[0];
        }
        if (playlist.After(tune) is { } next)
            return (playlist, next);
        // Repeating the playlist: after its last, its first again.
        return _settings.RepeatPlaylist && playlist.Tunes.Count > 0 ? (playlist, playlist.Tunes[0]) : null;
    }

    /// <summary>A shuffle's order: of one playlist's tunes, or - its scope null - of every playlist's.</summary>
    private sealed record ShuffleRound(Playlist? Scope, List<(Playlist List, PlaylistTune Tune)> Order);

    /// <summary>The order a shuffle plays in, and what it is of.</summary>
    private ShuffleRound? _shuffled;

    /// <summary>The round after this one, a repeating shuffle's, once the next tune has been asked for
    /// at the round's end: its order taken up when its first tune plays.</summary>
    private ShuffleRound? _nextRound;

    /// <summary>What a shuffle from <paramref name="playlist"/> goes through: every playlist (null)
    /// when the shuffle is of all and it is one of them - a collection's list shuffles on its own.</summary>
    private Playlist? ShuffleScope(Playlist playlist) =>
        _settings.ShuffleAll && _strip.Lists.Contains(playlist) ? null : playlist;

    /// <summary>The tunes a shuffle of <paramref name="scope"/> plays: its playlist's, or every playlist's.</summary>
    private List<(Playlist List, PlaylistTune Tune)> ShufflePool(Playlist? scope) =>
        scope is not null ? [.. scope.Tunes.Select(t => (scope, t))]
        : [.. _strip.Lists.SelectMany(list => list.Tunes.Select(t => (list, t)))];

    /// <summary>The playlist on to <paramref name="tune"/>: from the round's last tune to the next
    /// round's first, the next round's order is the one played in.</summary>
    private void TakeRound(Playlist playlist, PlaylistTune tune)
    {
        if (_nextRound is { } next && next.Order.Count > 0 && next.Order[0] == (playlist, tune)
            && _shuffled is { } kept && kept.Scope == next.Scope && kept.Order.Count > 0 && _queueTune == kept.Order[^1].Tune)
            _shuffled = next;
        _nextRound = null;
    }

    /// <summary>
    /// The tunes in the random order they play in from <paramref name="playlist"/>, shuffled: made
    /// anew for another playlist, or when the tunes have changed - <paramref name="from"/> first, the
    /// rest at random - and kept, so each tune plays once a round and previous goes back the way it came.
    /// </summary>
    private List<(Playlist List, PlaylistTune Tune)> Shuffled(Playlist playlist, PlaylistTune? from)
    {
        var scope = ShuffleScope(playlist);
        var pool = ShufflePool(scope);
        if (_shuffled is { } kept && kept.Scope == scope && kept.Order.Count == pool.Count)
        {
            var had = kept.Order.ToHashSet();
            if ((from is null || had.Contains((playlist, from))) && pool.All(had.Contains))
                return kept.Order;
        }
        (Playlist, PlaylistTune)? first = from is not null && playlist.Tunes.Contains(from) ? (playlist, from) : null;
        var rest = pool.Where(t => t != first).ToArray();
        Random.Shared.Shuffle(rest);
        List<(Playlist List, PlaylistTune Tune)> order = first is { } f ? [f, .. rest] : [.. rest];
        _shuffled = new ShuffleRound(scope, order);
        return order;
    }

    /// <summary>The tune before <paramref name="tune"/>: the hit before it while playing a search's
    /// hits, else the one before it in its playlist.</summary>
    private (Playlist List, PlaylistTune Tune)? Before(Playlist playlist, PlaylistTune tune)
    {
        if (_foundRun is { } run)
        {
            for (int i = 1; i < run.Count; i++)
                if (run[i].Tune == tune)
                    return run[i - 1];
        }
        if (_settings.Shuffle)
        {
            var order = Shuffled(playlist, tune);
            int at = order.IndexOf((playlist, tune));
            return at > 0 ? order[at - 1] : null;
        }
        return playlist.Before(tune) is { } before ? (playlist, before) : null;
    }

    /// <summary>The window's size and place when it was not maximized or minimized, kept as it
    /// changes: what it opens with next time, maximized or not.</summary>
    private Size _normalSize;
    private PixelPoint? _normalAt;
    private bool _maximized;

    /// <summary>The window as it was left - or its usual size, centred - made to fit the screen it
    /// opens on; and set right again once open, its frame known, so the title bar is on the screen.</summary>
    private void PlaceOnScreen()
    {
        Size? keptSize = _settings.WindowWidth > 0 && _settings.WindowHeight > 0 ? new Size(_settings.WindowWidth, _settings.WindowHeight) : null;
        PixelPoint? kept = _settings.WindowX is { } x && _settings.WindowY is { } y ? new PixelPoint(x, y) : null;
        if (Screens is { } screens && WindowPlacement.ScreenFor(screens, kept) is { } screen)
        {
            var (size, at, least) = WindowPlacement.Fit(screen.WorkingArea, screen.Scaling, keptSize, kept);
            (MinWidth, MinHeight, Width, Height) = (least.Width, least.Height, size.Width, size.Height);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = at;
            _normalAt = at;
        }
        else
        {
            (MinWidth, MinHeight) = (WindowPlacement.LeastWidth, WindowPlacement.LeastHeight);
            Width = keptSize?.Width ?? WindowPlacement.UsualWidth;
            Height = keptSize?.Height ?? WindowPlacement.UsualHeight;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        _normalSize = new Size(Width, Height);
        if (_settings.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
            _maximized = true;
        }

        PositionChanged += (_, e) =>
        {
            if (WindowState == WindowState.Normal)
                _normalAt = e.Point;
        };
        Resized += (_, e) =>
        {
            if (WindowState == WindowState.Normal)
                _normalSize = e.ClientSize;
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ClientSizeProperty)
                ShareHeight();
            // A meter's full screen is not the window's own: the size it goes back to is kept.
            if (e.Property == WindowStateProperty && WindowState != WindowState.Minimized && _fullFrom is null)
                _maximized = WindowState is WindowState.Maximized or WindowState.FullScreen;
        };
        Opened += (_, _) => KeepOnScreen();
    }

    /// <summary>The open window pulled onto its screen's working area, by its real frame: shorter
    /// when it is taller than the screen, and moved so its title bar and edges can be reached.</summary>
    private void KeepOnScreen()
    {
        if (WindowState != WindowState.Normal || FrameSize is not { } frame || Screens.ScreenFromWindow(this) is not { } screen)
            return;
        if (WindowPlacement.Correct(screen.WorkingArea, screen.Scaling, ClientSize, frame, Position) is { } better)
        {
            (Width, Height) = (better.Size.Width, better.Size.Height);
            Position = better.Position;
        }
    }

    /// <summary>The window's size, place and whether it was maximized, kept for next time.</summary>
    private void KeepPlace()
    {
        if (_normalSize is { Width: > 0, Height: > 0 } size)
            (_settings.WindowWidth, _settings.WindowHeight) = (Math.Round(size.Width), Math.Round(size.Height));
        if (_normalAt is { } at)
            (_settings.WindowX, _settings.WindowY) = (at.X, at.Y);
        _settings.WindowMaximized = _maximized;
    }

    /// <summary>A playlist deleted: the tune playing from it plays on, on its own - nothing follows
    /// it from the list that is gone - and a search's hits in it are not played on to.</summary>
    private void LeaveDeleted(Playlist playlist)
    {
        if (_foundRun is { } run && run.Any(h => h.List == playlist))
        {
            var kept = run.Where(h => h.List != playlist).ToList();
            _foundRun = kept.Count > 0 ? kept : null;
        }
        if (_queue == playlist)
        {
            _queue = null;
            _queueTune = null;
            _finished = false;
            _foundRun = null;
            _strip.ShowPlaying(null, null);
            RememberPlace();
        }
        ShowNextTune();
        ShowRepeat();
    }

    private void PlayNextInList()
    {
        if (_queue is { } playlist && _queueTune is { } tune && After(playlist, tune) is { } next)
            PlayFromList(next.List, next.Tune);
        else
            EndOfPlaylist();
    }

    /// <summary>The last tune played: it stops there, paused, until the user picks another.</summary>
    private void EndOfPlaylist()
    {
        _finished = true;
        if (_engine is { } engine)
        {
            engine.Paused = true;
            ShowPaused(true);
        }
        if (HasTune)
            ShowEmpty();
    }

    /// <summary>The time through the song being heard, of the engine playing: the times it started again by
    /// itself, and since then those the music came round to where it repeats.</summary>
    private (int Restarts, long Rounds) _round;

    /// <summary>Whether the length is the one the user set, to be kept to whatever the music does.</summary>
    private bool _lengthSet;

    /// <summary>
    /// Whether the song has come to its end and something is to be done about it - or the tune stopped.
    /// One to be played again is not started again here: the engine playing goes round by itself, with
    /// no gap in the sound, and each time it does is counted. True only if it should have and did not.
    /// </summary>
    private bool CameToEnd(ITunePlayback engine, long at)
    {
        bool again = RepeatsAgain();
        TimeSpan? end = EndOfSong(engine, again);
        bool comesRound = again && (end is null || ComesRound(engine));
        engine.RestartAt = !again || comesRound ? null
            : engine is AudioTune && !_lengthSet ? ITunePlayback.AtItsEnd
            : (long)(end!.Value.TotalSeconds * C64PlaybackEngine.SampleRate);
        if (engine.Failure is not null)
            return true;

        var (restarts, sample) = engine.PassAt(at);
        double heard = sample / (double)C64PlaybackEngine.SampleRate;
        var round = (restarts, RoundsBy(engine, heard));
        bool wentRound = round.CompareTo(_round) > 0;
        if (again)
        {
            if (wentRound)
            {
                _round = round;
                _played++;
                ShowRepeat();
            }
            // The engine was to go back to the start, and has not: no other could be made.
            return !wentRound && !comesRound && engine is not AudioTune && end is { } late && heard > late.TotalSeconds + LateAgain;
        }
        if (_queueTune is null || _finished)
        {
            // Nothing follows it: it plays on, and a repeat chosen later is counted from then.
            _round = round;
            return false;
        }
        return wentRound || (end is { } last && heard >= last.TotalSeconds && !ComesRound(engine));
    }

    /// <summary>The seconds past its end a song is given to start again by itself, before it is made to.</summary>
    private const double LateAgain = 3;

    /// <summary>Where the song ends: its length, or a while when that cannot be measured - then, played on
    /// and on, nowhere; null while it is not known.</summary>
    private TimeSpan? EndOfSong(ITunePlayback engine, bool again)
    {
        if (_length is { } length)
            return TimeSpan.FromSeconds(Math.Max(engine is AudioTune && again ? 0 : ShortestSongSeconds, length.Total.TotalSeconds));
        return _lengthUnknown && !(again && RepeatTimes == Favourites.Forever && engine is not AudioTune) ? UnmeasuredLength : null;
    }

    /// <summary>
    /// Whether the song, left to play on, comes round to itself as its composer made it: that is how it is
    /// played again then, its notes ringing on over the join. Not one that stops, nor one with a
    /// length set by the user; nor one whose repeating part is a small piece of it - the long note or
    /// the few bars it comes to rest on - which would be heard for ever in place of the song; nor one
    /// with words, which are sung from their first line.
    /// </summary>
    private bool ComesRound(ITunePlayback engine) =>
        engine is not AudioTune && _words is null && _length is { EndsQuiet: false, LoopFrames: > 0 } length
        && length.LoopFrames * 4L >= length.TotalFrames
        && (length.Loop.TotalSeconds >= ShortestSongSeconds || length.LoopStartFrame * 8L <= length.LoopFrames);

    /// <summary>How many times the music has come round by <paramref name="heard"/> seconds of it: after its
    /// whole length once, and then after each repeat of the part that repeats - a very short one counted
    /// as many at a time as make up the least a song is given.</summary>
    private long RoundsBy(ITunePlayback engine, double heard)
    {
        if (!ComesRound(engine) || _length is not { } length)
            return 0;
        double loop = length.Loop.TotalSeconds, first = length.Total.TotalSeconds;
        if (first < ShortestSongSeconds)
            first += Math.Ceiling((ShortestSongSeconds - first) / loop) * loop;
        double each = Math.Ceiling(ShortestSongSeconds / loop - 1e-9) * loop;
        return heard < first ? 0 : 1 + (long)((heard - first) / each);
    }

    /// <summary>Plays the tune at <paramref name="path"/> - from <paramref name="firstSong"/>, or the
    /// song the user chose to play first of it, or the song it starts on - or, to play
    /// <paramref name="everySong"/> of it, the first: false, and nothing changed, when it cannot be -
    /// said in a message unless <paramref name="quiet"/>, as a playlist passes it over.</summary>
    private bool Load(string path, bool quiet = false, int? firstSong = null, bool everySong = false)
    {
        SidFile file;
        byte[] bytes;
        try
        {
            // A recording is read as it plays, not all at once: it may be an hour long.
            if (IsRecording(path))
                return LoadRecording(path, quiet);
            bytes = SidFile.ReadFile(path);
            if (IsModule(bytes))
                return LoadModule(path, bytes, quiet);
            file = SidFile.Parse(bytes);
            if (SidTune.Unsupported(file) is { } reason)
                throw new SidPlaybackException(reason);
        }
        catch (Exception ex) when (ex is SidPlaybackException or IOException or UnauthorizedAccessException)
        {
            if (!quiet)
                _ = SongFile.IsName(path) && ex is SidPlaybackException
                    ? MessageWindow.ShowAsync(this, "Cannot play this file", "No song is found in it that was saved by SID Factory II, SID Duzz' It 2 or SIDSys.")
                    : MessageWindow.ShowAsync(this, "Cannot play this .sid", ex.Message);
            return false;
        }

        _file = file;
        _module = null;
        _recording = null;
        _words = file.IsSidplayer ? SidplayerWords.ReadBeside(path) : null;
        _wordsView.Show(_words);
        _creditsView.Show(file.IsSidplayer ? Credits(path) : []);
        _player = null;
        _speed = null;
        IdentifyPlayer(file, bytes);
        LeaveRepeat(path);
        _path = path;
        _tuneKey = TuneHistory.KeyOf(bytes);
        _hvscKey = SongLengths.KeyOf(bytes);
        _playCounted = false;
        _played = 0;
        _everyFrom = ChosenFirstSong(file, path) ?? 1;
        _song = firstSong ?? (everySong ? _everyFrom : ChosenFirstSong(file, path) ?? OwnFirstSong(file));
        Title = $"{(string.IsNullOrWhiteSpace(file.Name) ? Path.GetFileName(path) : file.Name)} - {UpdateCheck.Product}";
        _title.Text = string.IsNullOrWhiteSpace(file.Name) ? Path.GetFileNameWithoutExtension(path) : file.Name;
        BuildSongPills();
        ShowEmpty();
        Restart();
        ShowRepeat();
        return true;
    }

    /// <summary>Whether a file is a recording: named as one, or starting as one does - not a .sid.</summary>
    private static bool IsRecording(string path)
    {
        try
        {
            Span<byte> head = stackalloc byte[12];
            using (var stream = File.OpenRead(path))
                head = head[..stream.Read(head)];
            bool sid = head.Length >= 4 && head[1] == 'S' && head[2] == 'I' && head[3] == 'D';
            return !sid && (AudioFile.Looks(head) || Video.Films.IsRecordingName(path) && !path.EndsWith(".sid", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A recording, played as a tune of one song and listened to for its notes: false, and
    /// nothing changed, when it cannot be read.</summary>
    private bool LoadRecording(string path, bool quiet)
    {
        string kind;
        TimeSpan? length;
        AudioDecoder? opened = null;
        try
        {
            var decoder = opened = Video.Films.Open(path);
            string channels = decoder.Channels switch { 1 => "mono", 2 => "stereo", var n => $"{n} channels" };
            kind = decoder is Video.VideoDecoder ? decoder.Description
                : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{decoder.Description}   ·   {decoder.SampleRate / 1000.0:0.#} kHz {channels}");
            length = decoder.Duration;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException
                                       or ArgumentException or NotSupportedException or IndexOutOfRangeException)
        {
            opened?.Dispose();
            if (!quiet)
                _ = MessageWindow.ShowAsync(this, "Cannot play this recording", ex.Message);
            return false;
        }

        // Played from the decoder just opened, at its start: not opened again a moment later.
        _openedDecoder?.Decoder.Dispose();
        _openedDecoder = (path, opened!);
        var tags = Video.Films.ReadTags(path);
        _file = null;
        _module = null;
        _recording = path;
        _words = null;
        _wordsView.Show(null);
        _creditsView.Show([]);
        _recordingTags = tags;
        _recordingKind = kind;
        _recordingLength = length;
        LeaveRepeat(path);
        _path = path;
        byte[] key = Playlist.RecordingKey(path);
        _tuneKey = TuneHistory.KeyOf(key);
        _hvscKey = SongLengths.KeyOf(key);
        _playCounted = false;
        _played = 0;
        _everyFrom = _song = 1;
        string title = tags.Title ?? Path.GetFileNameWithoutExtension(path);
        Title = $"{title} - {UpdateCheck.Product}";
        _title.Text = title;
        BuildSongPills();
        ShowEmpty();
        Restart();
        ShowRepeat();
        return true;
    }

    private TimeSpan? _recordingLength;

    /// <summary>A recording's decoder opened to read what it is, at its start, for its playing to take.</summary>
    private (string Path, AudioDecoder Decoder)? _openedDecoder;

    /// <summary>Whether a file is a tracker module: not a .sid, and with a module's signature, tag or shape.</summary>
    private static bool IsModule(byte[] bytes) => !SidFile.Looks(bytes) && TrackerModules.Looks(bytes);

    /// <summary>A tracker module, played as a tune of one song: false, and nothing changed, when it
    /// cannot be read.</summary>
    private bool LoadModule(string path, byte[] bytes, bool quiet)
    {
        ITrackerModule module;
        try
        {
            module = TrackerModules.Parse(bytes);
        }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            if (!quiet)
                _ = MessageWindow.ShowAsync(this, "Cannot play this module", ex.Message);
            return false;
        }

        _file = null;
        _module = module;
        _recording = null;
        _words = null;
        _wordsView.Show(null);
        _creditsView.Show([]);
        LeaveRepeat(path);
        _path = path;
        _tuneKey = TuneHistory.KeyOf(bytes);
        _hvscKey = SongLengths.KeyOf(bytes);
        _playCounted = false;
        _played = 0;
        _everyFrom = _song = 1;
        string title = string.IsNullOrWhiteSpace(module.Title) ? Path.GetFileNameWithoutExtension(path) : module.Title;
        Title = $"{title} - {UpdateCheck.Product}";
        _title.Text = title;
        BuildSongPills();
        ShowEmpty();
        Restart();
        ShowRepeat();
        return true;
    }

    /// <summary>The song a run of every song of the tune starts on, and ends before: the song
    /// chosen to play first - from it to the last, then round from the first - or else the first.</summary>
    private int _everyFrom = 1;

    /// <summary>The next song of a run of every song of the tune; null when it is not one, or every
    /// song has played.</summary>
    private int? NextEverySong()
    {
        if (!_settings.PlayEverySong || _file is not { Songs: > 1 } file)
            return null;
        int next = (_song % file.Songs) + 1;
        return next == _everyFrom ? null : next;
    }

    /// <summary>The song a tune starts on by itself.</summary>
    private static int OwnFirstSong(SidFile file) => Math.Clamp(file.StartSong, 1, Math.Max(1, file.Songs));

    /// <summary>The song the user chose to play first; null when they have not, or the file no
    /// longer has it.</summary>
    private static int? ChosenFirstSong(SidFile file, string path) =>
        Favourites.FirstSong(path) is { } song && song >= 1 && song <= file.Songs ? song : null;

    /// <summary>The credits in a Sidplayer tune's own file - and its .str's.</summary>
    private static IReadOnlyList<ScreenCell?[]> Credits(string path)
    {
        try
        {
            return SidplayerCredits.Of(SidplayerMus.ReadFile(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private string DescribeFile()
    {
        _chipText = null;
        if (_recording is not null)
        {
            var said = new List<string>();
            if (_recordingTags?.Artist is { } artist)
                said.Add(artist);
            if (_recordingTags?.Album is { } album)
                said.Add(album);
            if (_recordingTags?.Year is { } year)
                said.Add(year);
            said.Add(_recordingKind);
            return string.Join("   ·   ", said);
        }
        if (_module is { } module)
        {
            int samples = module.Samples.Count(s => s.Bytes > 2);
            string kind = module.SamplesHeading == "INSTRUMENTS" ? "instruments" : "samples";
            return string.Join("   ·   ", module.Kind, module.Format, $"{module.Channels} channels", $"{samples} {kind}",
                               $"{module.PatternCount} patterns");
        }
        var file = _file!;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(file.Author))
            parts.Add(file.Author);
        if (!string.IsNullOrWhiteSpace(file.Released))
            parts.Add(file.Released);
        string asked = file.Is8580 ? "8580" : "6581";
        int chipPart = parts.Count;
        parts.Add(_settings.SidChip is { } chosen && chosen != asked ? $"{chosen} chosen, not {asked}" : asked);
        if (file.IsNtsc)
            parts.Add("NTSC");
        if (file.IsRsid)
            parts.Add("RSID");
        if (file.ExtraSids.Count > 0)
            parts.Add($"{1 + file.ExtraSids.Count}SID{(file.IsStereo ? " stereo" : "")}");
        if (file.RequiresFmOpl)
            parts.Add("FM Sound Expander");
        if (file.UsesCiaTimer(_song))
            parts.Add("CIA timer");
        if (_speed is { } speed)
            parts.Add(speed);
        if (_player is { } player)
            parts.Add(player.Shown);
        if (file.Songs > 1)
            parts.Add($"{file.Songs} songs");
        if (file.SongFile?.SongNames.ElementAtOrDefault(_song - 1) is { } songName)
            parts.Add(songName);
        // Where the chip is in the line, for a click on it to swap it.
        int start = parts.Take(chipPart).Sum(p => p.Length + Separator.Length);
        _chipText = (start, parts[chipPart].Length);
        return string.Join(Separator, parts);
    }

    /// <summary>Where the user left off: the tune last played, at the song it was on, paused at
    /// its start - in its playlist, so the tunes after it follow - and the playlist that was shown.
    /// Nothing, when the tune is no longer there.</summary>
    private void Resume()
    {
        if (_settings.LastTune is { } path && File.Exists(path))
        {
            var playlist = _strip.Find(_settings.LastQueue);
            var tune = playlist?.Tunes.FirstOrDefault(t => Playlist.SamePath(t.Path, path));
            if (playlist is not null && tune is not null)
            {
                (_queue, _queueTune, _finished) = (playlist, tune, false);
                _strip.ShowPlaying(playlist, tune);
            }
            if (Load(path, quiet: true, firstSong: _settings.LastSong > 0 ? _settings.LastSong : null))
            {
                if (_engine is { } engine)
                {
                    engine.Paused = true;
                    ShowPaused(true);
                }
            }
            else
                (_queue, _queueTune) = (null, null);
        }
        _strip.Show(_settings.LastShown);
        _strip.RestoreScroll(new PlaylistStrip.ListPlace(_settings.PlaylistsTop, _settings.PlaylistsInto),
                             new PlaylistStrip.ListPlace(_settings.TunesTop, _settings.TunesInto));
    }

    /// <summary>The tune and song playing kept, to start from next time.</summary>
    private void RememberPlace()
    {
        _settings.LastTune = _path;
        _settings.LastSong = _song;
        _settings.LastQueue = _queue?.Name;
        _settings.Save();
    }

    private void Restart()
    {
        _metersAt = -1;
        _spectrum.Clear();
        _landscape.Clear();
        _neon?.Clear();
        _ninja?.Clear();
        _dire?.Clear();
        _outrun?.Clear();
        foreach (var view in _shaderMeters.Values)
            view.Clear();
        foreach (var scope in _scopes)
            scope.Clear();
        _piano.Clear();
        Start(_song);
        if (_module is { } module)
            ShowModule(module);
        else if (_recording is { } recording)
            ShowRecording(recording);
        else
            Transcribe(_song);
        RememberPlace();
    }

    /// <param name="prepared">The tune already made and run to where it is to play from - a jump.</param>
    private void Start(int song, ITunePlayback? prepared = null)
    {
        // The piano's stream stays open: closing it here and opening it at the next key cost the
        // window half a second each time.
        StopPlayback();
        if (!HasTune)
        {
            (prepared as IDisposable)?.Dispose();
            return;
        }

        try
        {
            _engine = prepared ?? (_recording is { } recording ? new AudioTune(recording, TakeDecoder(recording))
                : _module is { } module ? new ModuleTune(module) : new C64Tune(new C64PlaybackEngine(_file!, song, ChosenChip), ChosenChip));
            if (_engine is AudioTune audio && _recording is { } heard && _heardNotes.TryGetValue(heard, out var notes))
                audio.SetNotes(notes);
            _engine.Volume = _volumeKnob.Gain;
            if (_engine is ModuleTune moduleTune)
            {
                _stereo.Value = StereoWidthFor(moduleTune.Module);
                _stereo.Reset = StereoKind(moduleTune.Module) is null ? StereoSlider.Usual : 1;
                ToolTip.SetTip(_stereo, StereoKind(moduleTune.Module) is { } kind
                    ? $"How wide {kind} modules play - kept apart from Amiga modules'"
                    : "How wide Amiga modules play - kept apart from XM, IT and S3M modules'");
                moduleTune.StereoWidth = _stereo.Value;
            }
            BuildScopes(_engine.Voices);
            for (int voice = 0; voice < Math.Min(_scopes.Length, _muted.Length); voice++)
                _engine.SetVoiceMuted(voice, _muted[voice]);
            // On the stream kept open for tunes: a stream opened for each held the window half a second.
            // A sixth of a second in hand on the device: a moment's hold-up at the app's start - a
            // recording opened with it, its notes listened for - is not a gap in the sound. The
            // clock and the meters follow what is heard, so they do not run ahead by it.
            // The tune before, kept playing to fade from: the two through one crossfade.
            // Gone on to by itself, the DJ's line ready: the line first, over the tune before if it fades.
            NAudio.Wave.IWaveProvider sound = _engine;
            var intro = prepared is null && Announcement.CanIntroduce(_engine) ? TakeIntro() : null;
            if (_fadingOut is { } before)
            {
                _fadingOut = null;
                if (Crossfade.CanMix(before, _engine))
                {
                    if (intro is null)
                        sound = _mix = new Crossfade(before, _engine);
                }
                else
                {
                    (before as IDisposable)?.Dispose();
                    before = null;
                }
                if (intro is not null)
                    sound = _announcement = Introduce(intro, _engine, before);
            }
            else if (intro is not null)
                sound = _announcement = Introduce(intro, _engine, null);
            _output = AudioOutput.Share(sound, latencyMs: 160);
            if (_announcement is { } announcement)
                _output = new AnnouncedOutput(_output, announcement);
            var output = _output;
            output.Stopped += ex => Dispatcher.UIThread.Post(() =>
            {
                if (_output == output && !_soundTold)
                {
                    _soundTold = true;
                    _ = MessageWindow.ShowAsync(this, "No sound", ex is null ? "The sound device stopped playing." : $"The sound device cannot play: {ex.Message}");
                }
            });
        }
        catch (Exception ex) when (ex is SidPlaybackException or InvalidOperationException or PortAudioSharp.PortAudioException
                                       or IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException)
        {
            StopPlayback();
            _ = MessageWindow.ShowAsync(this, _recording is not null ? "Cannot play this recording" : "Cannot play this .sid", ex.Message);
            return;
        }

        _round = default;
        ShowPaused(false);
        _engine.Speed = FastForwardingSpeed();
        _fastForward.Lit = _fastForwarding;
        _details.Text = DescribeFile();
        LightSongPills();
    }

    /// <summary>The decoder opened for the recording at its start, or a new one.</summary>
    private AudioDecoder TakeDecoder(string path)
    {
        if (_openedDecoder is { } opened)
        {
            _openedDecoder = null;
            if (opened.Path == path)
                return opened.Decoder;
            opened.Decoder.Dispose();
        }
        return Video.Films.Open(path);
    }

    /// <summary>Set while the window goes on to the next tune by itself, the crossfade on.</summary>
    private bool _crossfadeArmed;

    /// <summary>The tune that played, kept sounding for the next one's <see cref="Crossfade"/>.</summary>
    private ITunePlayback? _fadingOut;

    /// <summary>The crossfade sounding, the tune before in it.</summary>
    private Crossfade? _mix;

    private void StopPlayback()
    {
        // A jump on its way belongs to what played: it goes with it.
        _jump?.Cancel();
        _jump = null;
        var output = _output;
        var engine = _engine;
        var mix = _mix;
        var announcement = _announcement;
        _output = null;
        _engine = null;
        _mix = null;
        _announcement = null;
        // The DJ's line, if it is still speaking, goes with the tune it introduced.
        announcement?.Dispose();
        // Going on to the next tune with a crossfade: this one kept, to sound on as the next comes in.
        if (_crossfadeArmed && engine is not null && engine.Failure is null && !engine.Paused)
        {
            _fadingOut = engine;
            engine = null;
        }
        output?.Stop();
        output?.Dispose();
        mix?.Dispose();
        // A recording's reader lets go of its file.
        (engine as IDisposable)?.Dispose();
    }

    /// <summary>Transcribes the tune off the UI thread while it already plays: its first half
    /// minute first, shown at once, then the whole of it to its loop with its length - measured on
    /// the C64 it plays on, so the length is in the time it plays in, and an RSID has one. The whole
    /// tune can read the same notes otherwise: its rows come in below what is on screen. On a
    /// thread of its own below the others' priority: it is the background's work, and the sound and
    /// the window come first - on the thread pool it held the sound thread back by up to 40 ms.</summary>
    /// <summary>A module shown as itself - its patterns are its score - and its length, found by
    /// playing it through to where it comes round, at once; the user's own, when they set one.</summary>
    /// <summary>A recording: its notes listened for on a thread of its own as it plays, shown as
    /// they are heard - or at once, when it was listened to a little while ago.</summary>
    private void ShowRecording(string path)
    {
        _transcribing?.Cancel();
        _transcription = null;
        _wholeTranscribed = false;
        // A recording's sound goes to any format but its own; its notes once they are all heard.
        _exportNotes.IsEnabled = false;
        ShowSoundFormats(SoundExport.FormatOf(path));
        _exportSound.IsEnabled = true;
        _view.IsVisible = false;
        _moduleView.IsVisible = false;
        _moduleView.SetModule(null);
        _audioView.IsVisible = true;
        _audioView.Reset();
        int frames = _recordingLength is { } length ? (int)Math.Round(length.TotalSeconds * 50) : 0;
        _measured = frames > 0 ? new SidSongLength.Result(frames, frames, EndsQuiet: true) : null;
        _length = _likelyLength = null;
        _lengthUnknown = frames == 0;
        _lengthsChosen = true;
        _retroStatus.Text = "Listening for its notes...";
        ChooseLength();

        if (_heardNotes.TryGetValue(path, out var known))
        {
            Heard(known, frames / 50.0, complete: true);
            return;
        }

        var cancel = new CancellationTokenSource();
        _transcribing = cancel;
        void Show(IReadOnlyList<HeardNote> notes, double seconds, bool complete) => Dispatcher.UIThread.Post(() =>
        {
            if (!cancel.IsCancellationRequested && _recording == path)
                Heard(notes, seconds, complete);
        });
        var heard = _engine as AudioTune;
        var thread = new Thread(() =>
        {
            try
            {
                // The sound first: listened for once it has played a while, so its first seconds are
                // not shared with the listening - nor, when the app was started with it, with the
                // app's own start and the sound device opening, which take a second of their own.
                var waited = System.Diagnostics.Stopwatch.StartNew();
                long after = (long)(ListenAfter.TotalSeconds * AudioTune.SampleRate);
                while (heard is not null && heard.Taken < after && waited.Elapsed < ListenAtMost)
                {
                    if (cancel.Token.WaitHandle.WaitOne(50))
                        return;
                }
                if (heard is null && cancel.Token.WaitHandle.WaitOne(ListenAfter))
                    return;
                using var working = ProgramPriority.Working();
                using var decoder = Video.Films.OpenForListening(path, cancel.Token);
                var notes = NoteTranscriber.Transcribe(decoder, (so, far) => Show(so, far, complete: false), cancel.Token);
                Dispatcher.UIThread.Post(() =>
                {
                    if (cancel.IsCancellationRequested)
                        return;
                    _heardNotes[path] = notes;
                    _heardOrder.Enqueue(path);
                    while (_heardOrder.Count > 8)
                        _heardNotes.Remove(_heardOrder.Dequeue());
                });
                Show(notes, (decoder.Duration ?? TimeSpan.Zero).TotalSeconds, complete: true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException
                                           or ArgumentException or NotSupportedException or IndexOutOfRangeException)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!cancel.IsCancellationRequested && _recording == path)
                        SayStatus($"Its notes could not be listened for: {ex.Message}");
                });
            }
        })
        { IsBackground = true, Name = "Listening for notes", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    /// <summary>How much of a recording is heard before its notes are listened for.</summary>
    private static readonly TimeSpan ListenAfter = TimeSpan.FromSeconds(3);

    /// <summary>The longest wait for that, from its loading - paused, it is listened for all the same.</summary>
    private static readonly TimeSpan ListenAtMost = TimeSpan.FromSeconds(8);

    /// <summary>The notes heard so far, shown and given to the tune for the piano and the meters.</summary>
    private void Heard(IReadOnlyList<HeardNote> notes, double seconds, bool complete)
    {
        _audioView.SetNotes(notes, seconds, complete);
        _exportNotes.IsEnabled = complete;
        if (_engine is AudioTune audio)
            audio.SetNotes(notes);
        int most = MostAtOnce(notes);
        SayStatus(complete
            ? $"The notes heard in the recording - {notes.Count} of them, as many as {most} at once"
            : $"Listening for its notes... {Clock(TimeSpan.FromSeconds(seconds))} heard");
    }

    /// <summary>The most notes sounding at one time.</summary>
    private static int MostAtOnce(IReadOnlyList<HeardNote> notes)
    {
        var ends = new PriorityQueue<double, double>();
        int most = 0;
        foreach (var note in notes)
        {
            while (ends.Count > 0 && ends.Peek() <= note.Start)
                ends.Dequeue();
            ends.Enqueue(note.End, note.End);
            most = Math.Max(most, ends.Count);
        }
        return most;
    }

    /// <summary>The status above the rows, keeping what it says of the length.</summary>
    private void SayStatus(string text)
    {
        const string Said = " - the length is ";
        int said = _retroStatus.Text?.IndexOf(Said, StringComparison.Ordinal) ?? -1;
        _retroStatus.Text = said >= 0 ? text + _retroStatus.Text![said..] : text;
    }

    /// <summary>Export sound's formats, all but <paramref name="own"/>: the format a recording is already in.</summary>
    private void ShowSoundFormats(SoundFormat? own)
    {
        foreach (var (format, item) in _soundFormats)
            item.IsVisible = format != own;
    }

    private void ShowModule(ITrackerModule module)
    {
        _audioView.IsVisible = false;
        _transcribing?.Cancel();
        _transcription = null;
        _wholeTranscribed = false;
        // Its sound can be saved - in stereo, as wide as it is heard - and its notes as its player
        // plays them.
        _exportNotes.IsEnabled = true;
        ShowSoundFormats(null);
        _exportSound.IsEnabled = true;
        _view.IsVisible = false;
        _moduleView.IsVisible = true;
        _moduleView.SetModule(module);
        int positions = module.Order.Count(p => p < module.PatternCount);
        _retroStatus.Text = $"The module's own patterns, as {module.TrackerName} plays them - {positions} position{(positions == 1 ? "" : "s")} in its song";
        _measured = null;
        _length = _likelyLength = null;
        _lengthUnknown = _lengthsChosen = false;

        // Its length, found by playing it through with no sound, off the window's thread: a song of
        // half an hour took half a second.
        Task.Run(() => TrackerModules.MeasureEnd(module)).ContinueWith(task => Dispatcher.UIThread.Post(() =>
        {
            if (_module != module || task.IsFaulted)
                return;
            var measured = task.Result;
            // In milliseconds, so where it comes round to is told as finely each time.
            int whole = measured is { } end ? (int)Math.Round(end.Length.TotalMilliseconds) : 0;
            int from = measured?.RoundTo is { } round ? (int)Math.Round(round.TotalMilliseconds) : whole;
            _measured = whole > 0 ? new SidSongLength.Result(whole, from, 1000, EndsQuiet: measured!.Value.Stops) : null;
            _lengthUnknown = whole == 0;
            _lengthsChosen = true;
            ChooseLength();
        }), TaskScheduler.Default);
    }

    private void Transcribe(int song)
    {
        _audioView.IsVisible = false;
        _view.IsVisible = true;
        _moduleView.IsVisible = false;
        _moduleView.SetModule(null);
        _transcribing?.Cancel();
        var cancel = new CancellationTokenSource();
        _transcribing = cancel;
        _transcription = null;
        _wholeTranscribed = false;
        _exportNotes.IsEnabled = false;
        _exportSound.IsEnabled = false;
        ShowSoundFormats(null);
        _length = _measured = _likelyLength = null;
        _lengthUnknown = _lengthsChosen = false;
        _view.SetScore(null, null);
        _speed = null;
        _retroStatus.Text = "Transcribing...";
        var file = _file!;
        var (hvscKey, tuneKey) = (_hvscKey, _tuneKey);
        var places = _places = new C64Places();
        if (hvscKey is not null && _path is { } path && SongLengths.User(hvscKey, path, song) is { } set)
            _likelyLength = Given(set);
        else if (TuneHistory.Of(tuneKey) is { } played && played.Lengths.TryGetValue(song, out double before))
            _likelyLength = Given(TimeSpan.FromSeconds(before));
        bool known = _likelyLength is not null;

        void Show(Action shown) => Dispatcher.UIThread.Post(() =>
        {
            if (!cancel.IsCancellationRequested && _file == file && _song == song)
                shown();
        });

        var thread = new Thread(() =>
        {
            using var working = ProgramPriority.Working();
            try
            {
                // The whole tune played through at once, on a core of its own, while the opening is made.
                var listed = hvscKey is null ? null : SongLengths.Hvsc(hvscKey, song);
                var recorded = Transcription.RecordWhole(file, song, cancel.Token, listed, places);
                recorded.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                if (!known && hvscKey is not null && SongLengths.Likely(hvscKey, tuneKey, song) is { } likely)
                    Show(() => _likelyLength = Given(likely));
                var opening = Transcription.Opening(file, song, OpeningSeconds, cancel.Token);
                Show(() =>
                {
                    if (_transcription is not null)
                        return;
                    _transcription = opening;
                    ShowSpeed(opening.Score);
                    _view.SetScore(opening.Score, opening.Timeline);
                    ShowDigi(opening);
                    _retroStatus.Text = $"The first {OpeningSeconds} seconds - the whole tune is on its way";
                    // At once where the tune has got to, not a frame at its start first.
                    Refresh();
                });

                var (whole, length) = Transcription.Whole(recorded, opening.Rows, cancel.Token);
                Show(() =>
                {
                    (_transcription, _measured) = (whole, length);
                    _wholeTranscribed = true;
                    _exportNotes.IsEnabled = true;
                    _exportSound.IsEnabled = true;
                    _view.ContinueWith(whole.Score, whole.Timeline);
                    ShowDigi(whole);
                    // With no player, the opening knows what the whole run keeps none of: whether it is a digi.
                    _retroStatus.Text = whole.NoPlayer && opening.NoPlayer ? opening.Describe() : whole.Describe();
                    // Kept for the search. The whole run keeps nothing of the samples played beside the music.
                    if (tuneKey is not null)
                        TuneHistory.Heard(tuneKey, song, whole.Sound with { Digi = whole.Sound.Digi || opening.Sound.Digi });
                    _lengthsChosen = true;
                    ChooseLength();
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Show(() =>
                {
                    _exportSound.IsEnabled = _lengthsChosen = true;
                    ChooseLength();
                });
                Show(() => _retroStatus.Text = _transcription is null
                    ? $"No rows to show: {ex.Message}"
                    : $"Only the first {OpeningSeconds} seconds: {ex.Message}");
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "Transcription",
        };
        thread.Start();
    }

    /// <summary>The digi beside the voices' notes: the channels it mixes, or the samples it plays as they are.</summary>
    private void ShowDigi(Transcription transcription)
    {
        if (transcription.Digi is { } digi)
            _view.ShowDigi(digi, transcription.RowCalls);
        else
            _view.ShowSamples(transcription.Samples);
    }

    /// <summary>The music player the tune was made with, as SIDId finds it - looked for away from the
    /// window's thread, and said in the line under the title once found.</summary>
    private void IdentifyPlayer(SidFile file, byte[] bytes)
    {
        _ = Task.Run(() =>
        {
            var (player, _) = SidPlayers.Identify(file, bytes);
            if (player is null)
                return;
            Dispatcher.UIThread.Post(() =>
            {
                if (_file != file)
                    return;
                _player = player;
                _details.Text = DescribeFile();
            });
        });
    }

    /// <summary>The player SIDId names for the tune playing; null while not known, or none is found.</summary>
    private SidPlayer? _player;

    /// <summary>How many times a frame the song's player is called - 1x, 2x, 4x - as its notes were
    /// read; null until they are.</summary>
    private string? _speed;

    private void ShowSpeed(MagPlay.Score.Score score)
    {
        if (score.CyclesPerCall <= 0)
            return;
        double times = MagPlay.Score.Machines.CyclesPerFrame(score.Machine) / (double)score.CyclesPerCall;
        // A whole number when it is near one; a CIA timer set to its own rate otherwise.
        _speed = Math.Abs(times - Math.Round(times)) < 0.05
            ? $"{Math.Round(times):0}x speed"
            : $"{times.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture)}x speed";
        _details.Text = DescribeFile();
    }

    /// <summary>A length given, not measured: with nothing said of where the song comes round to.</summary>
    private static SidSongLength.Result Given(TimeSpan length)
    {
        int frames = (int)Math.Round(length.TotalSeconds * 50);
        return new SidSongLength.Result(frames, frames);
    }

    /// <summary>The song's length: the user's own, then the one measured, then a v5 file's own, then HVSC's for a song the
    /// app cannot measure - kept for the playlist, and said in the status where it was not measured.</summary>
    private void ChooseLength()
    {
        if (!_lengthsChosen || _path is not { } path || _hvscKey is not { } hvsc)
            return;
        // Measured or not, there is nothing more to wait for: no length likely any longer.
        _likelyLength = null;
        string? from = null;
        _lengthSet = SongLengths.User(hvsc, path, _song) is not null;
        if (SongLengths.User(hvsc, path, _song) is { } own)
            (_length, from) = (Given(own), "the length is the one you set");
        else if (_measured is not null)
            _length = _measured;
        else if (_file?.SongLengths is { } stored && _song >= 1 && _song <= stored.Count && stored[_song - 1] is { } given)
            (_length, from) = (Given(given), "the length is the one the file gives - it could not be measured");
        else if (SongLengths.Hvsc(hvsc, _song) is { } listed)
            (_length, from) = (Given(listed), "the length is HVSC's - it could not be measured");
        else
            _length = null;
        _lengthUnknown = _length is null;
        if (_length is not null && _tuneKey is { } key)
        {
            TuneHistory.Measured(key, _song, _length.Total);
            _strip.Measured(key);
        }
        const string Said = " - the length is ";
        int said = _retroStatus.Text?.IndexOf(Said, StringComparison.Ordinal) ?? -1;
        string status = said >= 0 ? _retroStatus.Text![..said] : _retroStatus.Text ?? "";
        _retroStatus.Text = from is null ? status : $"{status} - {from}";
    }

    /// <summary>The window's play button, and the playlist's, as play while paused and as pause while playing.</summary>
    private void ShowPaused(bool paused)
    {
        _playPause.Glyph = paused ? TransportGlyph.Play : TransportGlyph.Pause;
        _strip.ShowPaused(paused);
    }

    private void TogglePause()
    {
        if (_engine is null)
            return;

        _engine.Paused = !_engine.Paused;
        ShowPaused(_engine.Paused);
    }

    /// <summary>The keyboard's media keys and the headphones' buttons, whatever window is in front.</summary>
    private MediaKeys? _mediaKeys;

    /// <summary>A media key does what the window's own button does.</summary>
    private void PressMediaKey(MediaKey key)
    {
        if (_closed)
            return;
        switch (key)
        {
            case MediaKey.PlayOrPause:
            case MediaKey.Play when _engine is { Paused: true }:
            case MediaKey.Pause when _engine is { Paused: false }:
                TogglePause();
                break;
            case MediaKey.Next:
                NextTune();
                break;
            case MediaKey.Previous when HasTune:
                PreviousTune();
                break;
            case MediaKey.ComeForward:
                ComeForward();
                break;
        }
    }

    /// <summary>Whose the tune playing is, when it says.</summary>
    private string? Artist() =>
        (_file?.Author ?? _recordingTags?.Artist)?.Trim() is { Length: > 0 } artist and not "<?>" ? artist : null;

    /// <summary>Back a tune in the playlist, at one press - or, with no tune before it, this one
    /// from its start.</summary>
    private void PreviousTune()
    {
        if (_queue is { } playlist && _queueTune is { } tune && Before(playlist, tune) is { } before)
        {
            // Gone to by hand: the DJ says what it is.
            GreetPicked(before.Tune);
            PlayFromList(before.List, before.Tune);
        }
        else
            Restart();
    }

    /// <summary>Next tune on only where there is one: off on the playlist's last - wherever a drag
    /// has put it - and with no playlist.</summary>
    private void ShowNextTune() =>
        _next.IsEnabled = HasTune && !_finished
                          && _queue is { } playlist && _queueTune is { } tune && After(playlist, tune) is not null;

    /// <summary>On a tune in the playlist - whatever song of this one plays.</summary>
    private void NextTune()
    {
        if (_queue is { } playlist && _queueTune is { } tune && !_finished && After(playlist, tune) is { } next)
        {
            GreetPicked(next.Tune);
            PlayFromList(next.List, next.Tune);
        }
    }

    /// <summary>The tune's song <paramref name="song"/>, from its start: nothing when it has no such song.</summary>
    private void PlaySong(int song)
    {
        if (_file is not { } file || song < 1 || song > file.Songs || song == _song)
            return;
        // The repeat was for the song playing till now.
        if (_path is { } path)
            PlaylistStrip.ChooseRepeat(path, null);
        _played = 0;
        _song = song;
        Restart();
        ShowRepeat();
    }

    /// <summary>Fast-forward on while it is held, off when it is let go - held on, as a key held
    /// down says so again and again, it keeps the speed it has climbed to.</summary>
    private void FastForward(bool on)
    {
        bool was = _fastForwarding;
        _fastForwarding = on && HasTune;
        if (_fastForwarding && !was)
            _fastForwardHeld.Restart();
        if (_engine is { } engine)
            engine.Speed = FastForwardingSpeed();
        _fastForward.Lit = _fastForwarding;
        if (!_fastForwarding)
            _fastForward.Badge = null;
    }

    /// <summary>The speed asked of the tune: 1, or the fast-forward's, doubled for each
    /// <see cref="FastForwardDoubling"/> seconds it has been held.</summary>
    private int FastForwardingSpeed()
    {
        if (!_fastForwarding)
            return 1;
        int doublings = Math.Min(8, (int)(_fastForwardHeld.Elapsed.TotalSeconds / FastForwardDoubling));
        return Math.Min(C64PlaybackEngine.MaxSpeed, FastForwardSpeed << doublings);
    }

    /// <summary>The keys without a modifier: 1-9 a song, + and - the next or last song, the arrows
    /// the next or previous tune. F, held, is fast-forward's, beside these.</summary>
    private Action? Shortcut(Key key) => key switch
    {
        >= Key.D1 and <= Key.D9 => () => PlaySong(key - Key.D0),
        >= Key.NumPad1 and <= Key.NumPad9 => () => PlaySong(key - Key.NumPad0),
        Key.OemPlus or Key.Add => () => PlaySong(_song + 1),
        Key.OemMinus or Key.Subtract => () => PlaySong(_song - 1),
        Key.Left => PreviousTune,
        Key.Right => NextTune,
        _ => null,
    };

    /// <summary>A pill for each of the tune's songs, at the text's size.</summary>
    private void BuildSongPills()
    {
        _songPills.Children.Clear();
        if (_file is not { Songs: > 1 } file)
            return;
        double scale = TextScale;
        _songLabel.FontSize = 10 * scale;
        // About nine pills, then the rest scroll.
        _songScroller.MaxWidth = 9 * (26 + 4) * scale;
        for (int song = 1; song <= file.Songs; song++)
        {
            var pill = new SongPill(song, scale);
            pill.Click += PlaySong;
            if (file.SongFile?.SongNames.ElementAtOrDefault(song - 1) is { } name)
                ToolTip.SetTip(pill, name);
            pill.ContextRequested += (_, e) =>
            {
                e.Handled = true;
                OpenFirstSongMenu(pill);
            };
            _songPills.Children.Add(pill);
        }
        MarkFirstSong();
        LightSongPills();
    }

    /// <summary>The song's right-click menu: Play first, ticked on the song that does. Taken off
    /// again, the tune starts where it does by itself - which has nothing to take off.</summary>
    private void OpenFirstSongMenu(SongPill pill)
    {
        if (_file is not { } file || _path is not { } path)
            return;
        int own = OwnFirstSong(file);
        int? chosen = ChosenFirstSong(file, path);
        bool first = pill.Song == (chosen ?? own);
        var item = new MenuItem
        {
            Header = "Play first",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = first,
            IsEnabled = !first || chosen is not null,
        };
        item.Click += (_, _) =>
        {
            _strip.ChooseFirstSong(path, first || pill.Song == own ? null : pill.Song);
            MarkFirstSong();
        };
        ToolTip.SetTip(item, "Start this tune on this song whenever it is played");
        var menu = new ContextMenu();
        menu.Items.Add(item);
        menu.Open(pill);
    }

    /// <summary>The song chosen to play first marked, and every pill's tip saying what it is.</summary>
    private void MarkFirstSong()
    {
        if (_file is not { } file || _path is not { } path)
            return;
        int? chosen = ChosenFirstSong(file, path);
        foreach (SongPill pill in _songPills.Children)
        {
            pill.PlaysFirst = pill.Song == chosen;
            string tip = pill.Song <= 9 ? $"Song {pill.Song} of {file.Songs} (key {pill.Song})" : $"Song {pill.Song} of {file.Songs}";
            ToolTip.SetTip(pill, pill.PlaysFirst ? tip + " - plays first" : tip);
        }
    }

    /// <summary>The song playing's pill lit - and scrolled to, when there are more than fit - and
    /// back and on a song only where there is one.</summary>
    private void LightSongPills()
    {
        foreach (SongPill pill in _songPills.Children)
        {
            pill.Lit = pill.Song == _song;
            pill.Progress = 0;
        }
        ShowSongPlaying();
        _songBack.IsEnabled = _song > 1;
        _songOn.IsEnabled = _file is { } file && _song < file.Songs;
    }

    /// <summary>The song playing's pill scrolled to.</summary>
    private void ShowSongPlaying() => _songPills.Children.ElementAtOrDefault(_song - 1)?.BringIntoView();

    /// <summary>A film's picture for the sound heard now, over the meter - or the picture put away
    /// when what plays is not a film.</summary>
    private void ShowFilm(ITunePlayback engine, long at)
    {
        if (engine is AudioTune tune && tune.FilmAt(at) is { } film)
        {
            if (!_videoView.IsVisible || _videoView.Decoder != film)
            {
                _videoView.Decoder = film;
                _videoView.IsVisible = true;
                _videoView.Volume = (float)_volumeKnob.Value;
                if (_fullFrom is not null && !_videoView.FullScreen)
                    _videoView.FullScreen = true;
            }
            _videoView.Update(tune.PassAt(at).Sample, PositionWithinSong(at), _length?.Total ?? tune.Duration, engine.Paused);
        }
        else if (_videoView.IsVisible)
        {
            _videoView.Clear();
            _videoView.IsVisible = false;
            _videoView.FullScreen = false;
        }
    }

    /// <summary>Whether there is time to draw the notes and the meters each time round.</summary>
    private readonly Shortage _shortage = new();
    private long _refreshedAt;

    private void Refresh()
    {
        long clock = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_refreshedAt != 0)
            _shortage.Passed(System.Diagnostics.Stopwatch.GetElapsedTime(_refreshedAt, clock).TotalMilliseconds);
        _refreshedAt = clock;
        // Told from here, as so much changes what plays: it is passed on only when it is news.
        _mediaKeys?.Tell(_engine is null || !HasTune ? null
            : new NowPlaying(_title.Text ?? "", Artist(), _engine.Paused, _next.IsEnabled));
        // The light passes over the piano whether a tune plays or not.
        if (WindowState != WindowState.Minimized && _shortage.Meters)
            _piano.MoveLamps();
        if (_engine is not { } engine || _output is not { } output)
            return;

        long at = engine.TuneSampleAt(output.SamplesPlayed);
        ShowFilm(engine, at);
        // The words of a Singalong song, moved on by its FLGs as they are heard.
        if (_words is not null && engine is C64Tune sung)
            _wordsView.ShowLine(sung.FlagsBy(at));
        ShowNextTune();
        if (engine.PlaysDigi)
            BuildScopes(engine.Voices, digi: true);
        if (_fastForwarding)
        {
            engine.Speed = FastForwardingSpeed();
            _fastForward.Badge = engine.PlayingSpeed > 1 ? $"{engine.PlayingSpeed}x" : null;
        }
        if (CameToEnd(engine, at) && (_queueTune is not null || RepeatsAgain()) && !_finished && !engine.Paused)
        {
            // On to the next song or tune: faded into, from where this one would start again, if asked.
            _crossfadeArmed = _settings.Crossfade && engine.Failure is null;
            if (RepeatsAgain() && engine.Failure is null)
            {
                // It did not start again by itself: started here.
                _crossfadeArmed = false;
                PlayAgain();
            }
            else if (engine.Failure is null && NextEverySong() is { } nextSong)
                PlaySong(nextSong);
            else
            {
                // The next tune of the list, introduced by the DJ if its line is ready.
                _introFor = _upcoming?.Tune;
                _introsSince++;
                PlayNextInList();
            }
            _crossfadeArmed = false;
            // Kept for a fade that did not come - no next tune would play: let go of.
            if (_fadingOut is { } left)
            {
                _fadingOut = null;
                (left as IDisposable)?.Dispose();
            }
            return;
        }

        // The meters only when the tune has moved and the window can be seen: paused, or minimised,
        // they would only work out and paint the same frame again, sixty times a second.
        if (at != _metersAt && WindowState != WindowState.Minimized && _shortage.Meters)
        {
            _metersAt = at;
            _spectrum.Update(engine, at);
            _landscape.Update(_spectrum.Relative, at);
            _neon?.Update(_spectrum.Relative, at);
            _ninja?.Update(engine, at);
            _dire?.Update(engine, at);
            _outrun?.Update(_spectrum.Relative, (long)(PositionWithinSong(at).TotalSeconds * C64PlaybackEngine.SampleRate), _length?.Total.TotalSeconds);
            foreach (var view in _shaderMeters.Values)
                view.Update(_spectrum.Relative, at);
            foreach (var scope in _scopes)
                scope.Update(engine, at);
            _piano.Update(engine, at, _muted);
        }

        var position = PositionWithinSong(at);
        if (!_playCounted && position.TotalSeconds >= PlayCountsAfter && _tuneKey is { } tuneKey)
        {
            _playCounted = true;
            TuneHistory.Played(tuneKey);
        }
        // Drawn again only when a second shown, or a pixel of the line, changes.
        _timeBar.Show(position, BarLength?.Total);
        _timeBar.CanJump = CanJump;
        if (_songPills.Children.ElementAtOrDefault(_song - 1) is SongPill playing)
            playing.Progress = BarLength is { Total.TotalSeconds: > 0 } measured ? position / measured.Total : 0;
        // Last of all the notes: with too little time for everything, they are moved on less often.
        if (!_shortage.Notes)
        {
        }
        else if (engine is C64Tune c64 && _transcription is not null)
            _view.SetCycle(c64.CycleAt(position.TotalSeconds * C64PlaybackEngine.SampleRate));
        else if (engine is ModuleTune module)
            _moduleView.Show(module, at);
        else if (engine is AudioTune audio)
            _audioView.Show(audio, audio.PassAt(at).Sample);
        if (engine.Failure is { } failure && !_details.Text!.StartsWith("The tune stopped", StringComparison.Ordinal))
        {
            _chipText = null;
            _details.Text = $"The tune stopped: {failure}";
        }
    }

    // ------------------------------------------------------------------ SID chip

    private const string Separator = "   ·   ";

    /// <summary>Where the SID chip is written in the details line - its first character and how many -
    /// while a .sid's details are shown.</summary>
    private (int Start, int Length)? _chipText;

    /// <summary>Whether <paramref name="point"/>, on the details line, is on the chip written there.</summary>
    private bool OnChip(Point point)
    {
        if (_chipText is not { } chip || _file is null)
            return false;
        var hit = _details.TextLayout.HitTestPoint(point - new Point(_details.Padding.Left, _details.Padding.Top));
        return hit.IsInside && hit.TextPosition >= chip.Start && hit.TextPosition < chip.Start + chip.Length;
    }

    /// <summary>The chip the tune playing is heard on: the one chosen, or the one it asks for.</summary>
    private string ChipHeard() => _settings.SidChip ?? (_file is { Is8580: true } ? "8580" : "6581");

    /// <summary>The chip written in the details line clicked: the tune heard on the other one - the
    /// 6581 for the 8580, the 8580 for the 6581 - and back on its own at the next click.</summary>
    private void SwapChip()
    {
        if (_file is not { } file)
            return;
        string asked = file.Is8580 ? "8580" : "6581";
        string heard = _settings.SidChip ?? asked;
        string other = heard == "6581" ? "8580" : "6581";
        ChooseChip(other == asked ? null : other);
    }

    /// <summary>The SID chip chosen to play every tune on; null for the one each tune asks for.</summary>
    private ChipModel? ChosenChip => _settings.SidChip switch
    {
        "6581" => ChipModel.Mos6581,
        "8580" => ChipModel.Mos8580,
        _ => null,
    };

    /// <summary>The SID chip chosen and kept; a .sid playing heard on it at once, playing on.</summary>
    /// <summary>Draws the voices, their notes and the piano's keys, and what is lit in the window, in other colours.</summary>
    private void ChooseColours(SidPlayerPalette.Scheme scheme)
    {
        _settings.Colours = scheme == SidPlayerPalette.Schemes[0] ? null : scheme.Name;
        _settings.Save();
        SidPlayerPalette.Choose(scheme.Name);
        foreach (var scope in _scopes)
            scope.Recolour();
        // The rest of what draws itself asks for its colours each time.
        foreach (var visual in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this))
            visual.InvalidateVisual();
    }

    private void ChooseChip(string? model)
    {
        if (_settings.SidChip == model)
            return;
        _settings.SidChip = model;
        _settings.Save();
        _tuneChip.IsChecked = model is null;
        _chip6581.IsChecked = model == "6581";
        _chip8580.IsChecked = model == "8580";
        if (_file is null || _engine is not C64Tune playing)
            return;
        _details.Text = DescribeFile();
        // Changed inside the tune as it plays - faded down and up around it - not made again.
        playing.UseChip(ChosenChip);
    }

    // ------------------------------------------------------------------ repeat

    /// <summary>How many times in all the tune playing is to play; <see cref="Favourites.Forever"/>
    /// on and on, null once.</summary>
    private int? RepeatTimes => _path is { } path ? Favourites.Repeat(path) : null;

    /// <summary>The repeat of the tune playing forgotten as another tune - <paramref name="next"/> -
    /// takes its place: when it is played again it plays once, unless chosen again.</summary>
    private void LeaveRepeat(string next)
    {
        if (_path is { } leaving && !Playlist.SamePath(leaving, next))
            PlaylistStrip.ChooseRepeat(leaving, null);
    }

    /// <summary>Whether the song is to play again when it ends.</summary>
    private bool RepeatsAgain() => RepeatTimes is { } times && (times == Favourites.Forever || _played + 1 < times);

    /// <summary>The song from its start again, its transcription and length kept, as they are the same: for one
    /// that did not start again by itself.</summary>
    private void PlayAgain()
    {
        _played++;
        _metersAt = -1;
        _spectrum.Clear();
        _landscape.Clear();
        _neon?.Clear();
        _ninja?.Clear();
        _dire?.Clear();
        _outrun?.Clear();
        foreach (var view in _shaderMeters.Values)
            view.Clear();
        foreach (var scope in _scopes)
            scope.Clear();
        _piano.Clear();
        Start(_song);
        RememberPlace();
        ShowRepeat();
    }

    /// <summary>
    /// How repeat, shuffle and the DJ are worked by their icons: a click on one that is not lit opens its
    /// menu - and the mouse moved away from it with nothing chosen switches it on, see
    /// <see cref="WatchPointerLeave"/> - and a click on one that is lit switches it off. A right-click
    /// opens the menu either way, to change what is chosen.
    /// </summary>
    private static void ByIcon(TransportButton icon, Action openMenu, Action off)
    {
        icon.Click += () =>
        {
            if (icon.Lit)
                off();
            else
                openMenu();
        };
        icon.ContextRequested += (_, e) =>
        {
            e.Handled = true;
            openMenu();
        };
    }

    /// <summary>Neither the song nor the playlist repeats.</summary>
    private void RepeatOff()
    {
        _played = 0;
        if (_path is { } path)
            PlaylistStrip.ChooseRepeat(path, null);
        if (_settings.RepeatPlaylist)
        {
            _settings.RepeatPlaylist = false;
            _settings.Save();
        }
        ShowRepeat();
        ShowNextTune();
    }

    /// <summary>The repeat button lit while the tune repeats, saying which time of how many plays.</summary>
    private void ShowRepeat()
    {
        var times = RepeatTimes;
        bool wholeList = _settings.RepeatPlaylist && _queue is not null;
        _repeat.Lit = times is not null || wholeList;
        _repeat.Badge = times switch
        {
            null => wholeList ? "All" : null,
            Favourites.Forever => "∞",
            { } n => $"{Math.Min(_played + 1, n)}/{n}",
        };
    }

    /// <summary>
    /// The DJ button's menu, as repeat's: the DJ on or off, its voice - Kokoro's downloaded when one is
    /// first chosen - and its style, each ticked as it is; and a line about the tune playing, now. The
    /// same choices as Menu > DJ voice, which keeps how often and how loud. Opened with the DJ off, and
    /// the mouse moved away from it with nothing chosen, it closes and the DJ is on - if there is a voice
    /// on this computer: a download is only offered when it is asked for.
    /// </summary>
    private void OpenDjMenu()
    {
        var menu = new ContextMenu { Placement = PlacementMode.TopEdgeAlignedRight, PlacementTarget = _dj };
        var on = new MenuItem
        {
            Header = "Introduce the tunes",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = _settings.DjVoice && VoiceFiles.Installed,
        };
        bool wasOn = on.IsChecked, chose = false;
        on.Click += (_, _) => _ = SwitchVoiceAsync(!wasOn);
        menu.Items.Add(on);
        menu.Items.Add(new Separator());

        var chosen = DjVoices.Chosen(_settings.DjVoiceName);
        var voices = new MenuItem { Header = $"Voice: {chosen.Name}" };
        foreach (var voice in DjVoices.All)
        {
            var item = new MenuItem { Header = voice.Shown, ToggleType = MenuItemToggleType.Radio, GroupName = "DjButtonVoice", IsChecked = voice == chosen };
            item.Click += (_, _) => _ = ChooseVoiceAsync(voice);
            voices.Items.Add(item);
            if (voice == DjVoices.LjSpeech)
            {
                voices.Items.Add(new Separator());
                if (!VoiceFiles.KokoroInstalled)
                    voices.Items.Add(new MenuItem { Header = "Kokoro's voices are downloaded when one is chosen", IsEnabled = false });
            }
        }
        menu.Items.Add(voices);
        foreach (var (party, name) in new[] { (false, "Calm"), (true, "Party") })
        {
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.Radio, GroupName = "DjButtonStyle", IsChecked = _settings.DjParty == party };
            item.Click += (_, _) => _ = ChooseStyleAsync(party);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var say = new MenuItem { Header = "Say something now" };
        say.Click += (_, _) => _ = SaySomethingAsync();
        menu.Items.Add(say);
        menu.AddHandler(MenuItem.ClickEvent, (_, _) => chose = true, RoutingStrategies.Bubble, handledEventsToo: true);
        if (!wasOn)
            WatchPointerLeave(menu, _dj, () =>
            {
                if (!chose && VoiceFiles.Installed)
                    _ = SwitchVoiceAsync(true);
            });
        menu.Open(_dj);
    }

    /// <summary>The shuffle button lit while shuffling, "All" on it when across every playlist.</summary>
    private void ShowShuffle()
    {
        _shuffle.Lit = _strip.Shuffle = _settings.Shuffle;
        _shuffle.Badge = _settings.Shuffle && _settings.ShuffleAll ? "All" : null;
    }

    /// <summary>The shuffle's choices, the one it is ticked: off, this playlist's tunes, or every
    /// playlist's. Opened with shuffle off, and the mouse moved away from it with nothing chosen, it
    /// closes and this playlist is shuffled.</summary>
    private void OpenShuffleMenu()
    {
        bool wasOff = !_settings.Shuffle, chosen = false;
        var menu = new ContextMenu { Placement = PlacementMode.TopEdgeAlignedRight, PlacementTarget = _shuffle };
        foreach (var (on, all, name) in new[] { (false, false, "Shuffle off"), (true, false, "Shuffle this playlist"), (true, true, "Shuffle all playlists") })
        {
            bool ticked = _settings.Shuffle == on && (!on || _settings.ShuffleAll == all);
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.Radio, GroupName = "Shuffle", IsChecked = ticked };
            item.Click += (_, _) =>
            {
                chosen = true;
                if (!ticked)
                    SetShuffle(on, all);
            };
            menu.Items.Add(item);
        }
        if (wasOff)
            WatchPointerLeave(menu, _shuffle, () =>
            {
                if (!chosen)
                    SetShuffle(true);
            });
        menu.Open(_shuffle);
    }

    /// <summary>Shuffled from the tune playing on - this playlist, or <paramref name="all"/> of them; or
    /// back in the playlist's order from it.</summary>
    private void SetShuffle(bool on, bool all = false)
    {
        _settings.Shuffle = on;
        if (on)
            _settings.ShuffleAll = all;
        _shuffled = _nextRound = null;
        _settings.Save();
        ShowShuffle();
        ShowNextTune();
        PrepareIntro();
    }

    /// <summary>The choices of how many times the song plays, the one it has ticked: for this song until
    /// another is played. Opened with no repeat on, and the mouse moved away from it with nothing
    /// chosen, it closes and the song plays on and on.</summary>
    private void OpenRepeatMenu()
    {
        if (_path is not { } path)
            return;
        var current = RepeatTimes;
        bool chosen = false, wasOff = !_repeat.Lit;
        void Choose(int? times)
        {
            // Counted from the time playing now: the first of however many.
            _played = 0;
            PlaylistStrip.ChooseRepeat(path, times);
            ShowRepeat();
        }
        var menu = new ContextMenu { Placement = PlacementMode.TopEdgeAlignedRight, PlacementTarget = _repeat };
        foreach (var (times, name) in PlaylistStrip.RepeatChoices)
        {
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.Radio, GroupName = "Repeat", IsChecked = times == current };
            item.Click += (_, _) =>
            {
                chosen = true;
                Choose(times);
            };
            menu.Items.Add(item);
        }
        var wholeList = new MenuItem
        {
            Header = "Repeat the playlist",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = _settings.RepeatPlaylist,
        };
        wholeList.Click += (_, _) =>
        {
            chosen = true;
            _settings.RepeatPlaylist = wholeList.IsChecked;
            _settings.Save();
            if (_settings.RepeatPlaylist)
                _finished = false;
            ShowRepeat();
            ShowNextTune();
        };
        menu.Items.Add(new Separator());
        menu.Items.Add(wholeList);
        if (wasOff)
            WatchPointerLeave(menu, _repeat, () =>
            {
                if (!chosen && _path == path)
                    Choose(Favourites.Forever);
            });
        menu.Open(_repeat);
    }

    /// <summary>How long the pointer may be off a menu and its button before it has left them: a corner cut
    /// on the way from one to the other is not leaving.</summary>
    private static readonly TimeSpan LeavingTakes = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Closes <paramref name="menu"/> when the mouse, having been on it or on <paramref name="button"/>, is moved
    /// away from both, and then does <paramref name="left"/> - as it does when a click beside them
    /// closes it. Closed from the keyboard, or by one of its choices, it was not left.
    /// </summary>
    private void WatchPointerLeave(ContextMenu menu, Control button, Action left)
    {
        // Opened with the keyboard, the mouse may be anywhere: it has first to come here.
        bool been = button.IsPointerOver, away = false;
        var leaving = new DispatcherTimer { Interval = LeavingTakes };
        void Here()
        {
            (been, away) = (true, false);
            leaving.Stop();
        }
        void Away(PointerEventArgs e)
        {
            // A finger lifted is not a mouse moved away.
            if (!been || e.Pointer.Type == PointerType.Touch || away)
                return;
            away = true;
            leaving.Start();
        }
        void Moved(object? sender, PointerEventArgs e)
        {
            if (new Rect(button.Bounds.Size).Inflate(4).Contains(e.GetPosition(button)))
                Here();
            // A menu shown inside the window, as on some systems, has its moves come this way too.
            else if (!menu.IsPointerOver)
                Away(e);
        }
        void LeftWindow(object? sender, PointerEventArgs e) => Away(e);
        leaving.Tick += (_, _) =>
        {
            leaving.Stop();
            menu.Close();
        };
        menu.PointerEntered += (_, _) => Here();
        // A submenu is a window of its own: moves over it come here by way of the row it belongs to,
        // but only its own rows know that the pointer has left them.
        menu.AddHandler(PointerMovedEvent, (_, _) => Here(), RoutingStrategies.Bubble, handledEventsToo: true);
        menu.PointerExited += (_, e) => Away(e);
        foreach (var row in menu.Items.OfType<MenuItem>().SelectMany(m => m.Items.OfType<Control>()))
            row.PointerExited += (_, e) => Away(e);
        // Closed with Escape: nothing is wanted, wherever the mouse then is.
        menu.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
                (been, away) = (false, false);
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, Moved, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerExited += LeftWindow;
        menu.Closed += (_, _) =>
        {
            leaving.Stop();
            RemoveHandler(PointerMovedEvent, Moved);
            PointerExited -= LeftWindow;
            if (away)
                left();
        };
    }

    /// <summary>Whether a click on the time bar can jump: a recording as soon as its length is known;
    /// a module once its length is; a .sid at once when its length is likely known - the rows come to
    /// where it is once all of it is transcribed.</summary>
    private bool CanJump =>
        _engine is not null && BarLength is { Total.TotalSeconds: > 0 } && _jump is null
        && (_recording is not null || _module is not null || _file is not null);

    /// <summary>Places in the .sid playing, kept while it is played through for its notes, that a jump goes on from.</summary>
    private C64Places? _places;

    /// <summary>The jump on its way, to cancel when another is asked for or the tune changes.</summary>
    private CancellationTokenSource? _jump;

    /// <summary>The song played on from <paramref name="share"/> of its length: a new engine made and
    /// run there off the window's thread - a .sid's C64 run on unheard, a module played through, a
    /// recording's reader moved - then swapped in for the one playing, paused if it was.</summary>
    private async void JumpTo(double share)
    {
        if (!CanJump || BarLength is not { } length)
            return;
        var target = TimeSpan.FromSeconds(length.Total.TotalSeconds * Math.Clamp(share, 0, 0.999));
        long sample = (long)(target.TotalSeconds * C64PlaybackEngine.SampleRate);
        JumpToSample(sample, share);
    }

    /// <summary>The tune made again and run to <paramref name="sample"/> off the window's thread,
    /// then played from there - paused, if it was; the time bar shows <paramref name="share"/> as it
    /// goes, or nothing when below 0.</summary>
    private async void JumpToSample(long sample, double share)
    {
        var (file, module, recording, song, path) = (_file, _module, _recording, _song, _path);
        var chip = ChosenChip;
        double stereo = _stereo.Value;
        var cancel = new CancellationTokenSource();
        _jump = cancel;
        var places = _places;
        _timeBar.Jumping = share;
        ITunePlayback? ready = null;
        try
        {
            ready = await Task.Run<ITunePlayback>(() =>
            {
                if (recording is not null)
                    return new AudioTune(recording, Video.Films.Open(recording), sample);
                if (module is not null)
                {
                    var moduleTune = new ModuleTune(module) { StereoWidth = stereo };
                    moduleTune.SkipTo(sample, cancel.Token);
                    return moduleTune;
                }
                var engine = new C64PlaybackEngine(file!, song, chip);
                engine.SkipTo(sample, cancel.Token, places);
                return new C64Tune(engine, chip);
            }, cancel.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidDataException
                                       or SidPlaybackException or InvalidOperationException or UnauthorizedAccessException)
        {
            ready = null;
        }
        finally
        {
            if (_jump == cancel)
                _jump = null;
            _timeBar.Jumping = -1;
        }
        // Another tune or song by now: this jump is no longer wanted.
        if (ready is null || cancel.IsCancellationRequested || _path != path || _song != song || _engine is not { } playing)
        {
            (ready as IDisposable)?.Dispose();
            return;
        }
        bool paused = playing.Paused;
        _metersAt = -1;
        foreach (var scope in _scopes)
            scope.Clear();
        _piano.Clear();
        Start(song, ready);
        if (paused && _engine is { } now)
        {
            now.Paused = true;
            ShowPaused(true);
        }
    }

    /// <summary>Where the listener is inside the song: past the end it folds back into the loop.</summary>
    private TimeSpan PositionWithinSong(long samples)
    {
        if (_engine is { } engine)
            samples = engine.PassAt(samples).Sample;
        var elapsed = TimeSpan.FromSeconds(samples / (double)C64PlaybackEngine.SampleRate);
        if (_length is not { } length || length.LoopFrames <= 0 || elapsed <= length.Total)
            return elapsed;

        double intoLoop = (elapsed - length.LoopStart).TotalSeconds % length.Loop.TotalSeconds;
        return length.LoopStart + TimeSpan.FromSeconds(intoLoop);
    }

    private static string Clock(TimeSpan time) => $"{(int)time.TotalMinutes:00}:{time.Seconds:00}";
}
