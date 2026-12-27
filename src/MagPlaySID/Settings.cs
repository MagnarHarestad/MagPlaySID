using System.Text.Json;

namespace MagPlaySid;

/// <summary>
/// What MagPlaySID remembers between runs, in settings.json in the user's application data -
/// %APPDATA%\MagPlaySID on Windows, ~/.config/MagPlaySID on macOS and Linux. A file that is missing
/// or cannot be read is the defaults; one that cannot be written is let go, as the settings are
/// only a convenience.
/// </summary>
internal sealed class Settings
{
    /// <summary>Where MagPlaySID keeps what it remembers - the favourite playlists too.</summary>
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MagPlaySID");

    private static readonly string FilePath = Path.Combine(Folder, "settings.json");

    /// <summary>Whether a newer release is looked for at start. Null until the user has been
    /// asked, which is the first time MagPlaySID starts: off until they say yes.</summary>
    public bool? CheckForUpdates { get; set; }

    /// <summary>The bigger of the two text sizes - the rows, the tune's details and the labels a
    /// quarter larger. Small, the size it always was, until it is chosen.</summary>
    public bool BigFont { get; set; }

    /// <summary>A Sidplayer tune's credits folded away.</summary>
    public bool CreditsFolded { get; set; }

    /// <summary>Whether the playlist strip is shown - Show playlists in the menu. Null until the user
    /// has chosen: shown then, so a first start shows HVSC and Modland online too.</summary>
    public bool? ShowPlaylists { get; set; }

    /// <summary>Whether a playlist plays every song of a tune - all its sub-tunes, one after another -
    /// before the next tune, or only the song it starts on.</summary>
    public bool PlayEverySong { get; set; }

    /// <summary>Where the volume knob stands, 0-1; as loud as the tune is until it is turned.</summary>
    public double Volume { get; set; } = 1;

    /// <summary>How far apart an Amiga module's left and right are, 0 mono to 1 the Amiga's own.</summary>
    public double StereoWidth { get; set; } = StereoSlider.Usual;

    /// <summary>The stereo width chosen for each other kind of module - "S3M", "XM", "IT" - whose
    /// instruments are panned where their composer put them: as the module has them until changed.</summary>
    public Dictionary<string, double> StereoWidths { get; set; } = [];

    /// <summary>Which meter shows the sound's spectrum - Meter in the menu, or a click on it.</summary>
    public MeterKind Meter { get; set; }

    /// <summary>The colours of the voices, notes and keys, by name - Colours in the menu; null for the usual ones.</summary>
    public string? Colours { get; set; }

    /// <summary>The most scored in the Christmas meter's game.</summary>
    public int ChristmasBest { get; set; }

    /// <summary>Where the user left off, to start from again: the tune last played and its song -
    /// null before any has played.</summary>
    public string? LastTune { get; set; }

    public int LastSong { get; set; }

    /// <summary>The playlist the last tune played from, by name; null for a tune played on its own.</summary>
    public string? LastQueue { get; set; }

    /// <summary>The playlist shown when the program was closed, by name.</summary>
    public string? LastShown { get; set; }

    /// <summary>How tall the playlists were dragged in the strip, in pixels; 0 for as many as fit.</summary>
    public double PlaylistsHeight { get; set; }

    /// <summary>Where the playlists and the tunes shown were scrolled to when the program was closed,
    /// to open on the same view: the row at the top of each list, and how many pixels of it were
    /// scrolled past - kept by row, so a bigger font or a composer's line read late opens on the same
    /// tunes. Below zero, none kept.</summary>
    public int PlaylistsTop { get; set; } = -1;

    public double PlaylistsInto { get; set; }

    public int TunesTop { get; set; } = -1;

    public double TunesInto { get; set; }

    /// <summary>The SID chip every tune plays on - "6581" or "8580" - whatever the tune asks for;
    /// null for the one each asks for.</summary>
    public string? SidChip { get; set; }

    /// <summary>Whether a playlist starts again from its first tune when its last has played.</summary>
    public bool RepeatPlaylist { get; set; }

    /// <summary>The window's size when it was last closed - not maximized, in device-independent
    /// pixels; 0 before it has been kept - and where on the screens it was, in pixels.</summary>
    public double WindowWidth { get; set; }

    public double WindowHeight { get; set; }

    public int? WindowX { get; set; }

    public int? WindowY { get; set; }

    /// <summary>Whether the window was maximized when it was closed: it opens so again.</summary>
    public bool WindowMaximized { get; set; }

    /// <summary>The C64Music folder of the user's own copy of HVSC, used before HVSC online; null for none.</summary>
    public string? HvscArchive { get; set; }

    /// <summary>Whether HVSC's entry is left out above the playlists - for those who play no .sid.</summary>
    public bool HideHvsc { get; set; }

    /// <summary>Whether Modland's entry is left out above the playlists - for those who play no module.</summary>
    public bool HideModland { get; set; }

    /// <summary>Whether the user's copy of HVSC is kept the newest by itself. Kept under the name it had
    /// while a newer HVSC was only told of, so those who turned that off are left alone.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("TellNewHvsc")]
    public bool UpdateHvsc { get; set; } = true;

    /// <summary>Whether the user has said where HVSC is to be kept: asked once, before the first update.</summary>
    public bool HvscPlaced { get; set; }

    /// <summary>The newest HVSC the user would not have downloaded whole, when their copy could not be
    /// updated to it: not offered again.</summary>
    public int HvscDeclined { get; set; }

    /// <summary>How the window is drawn on Windows - Menu > Graphics; stepped down by MagPlaySID itself
    /// when the screen shows nothing of the window.</summary>
    public GraphicsMode Graphics { get; set; }

    /// <summary>Whether a playlist's tune played to its end fades into the next - the crossfade button;
    /// on unless turned off. Kept under a name of its own since 1.79: 1.77 and 1.78 kept it off by
    /// default, and the "Crossfade" they wrote is not read, so everyone starts with it on once.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("CrossfadeOn")]
    public bool Crossfade { get; set; } = true;

    /// <summary>Whether a playlist plays in a random order, each tune once before any again - the shuffle button.</summary>
    public bool Shuffle { get; set; }

    /// <summary>Whether the shuffle goes across every playlist, not only the one playing - the shuffle button's menu.</summary>
    public bool ShuffleAll { get; set; }

    /// <summary>Whether the DJ voice introduces a playlist's tunes as it goes on to them - Menu > DJ voice.</summary>
    public bool DjVoice { get; set; }

    /// <summary>Which of a playlist's tunes the DJ introduces: every one (1), every other (2), every
    /// third (3); 0 now and then, at random.</summary>
    public int DjEvery { get; set; } = 1;

    /// <summary>How loud the DJ speaks, beside the music.</summary>
    public Dj.VoiceLevel DjLevel { get; set; }

    /// <summary>The voice the DJ speaks with, by its id in <see cref="Dj.DjVoices"/> - LJ Speech if none.</summary>
    public string? DjVoiceName { get; set; }

    /// <summary>Whether the DJ speaks as at a party: hyped lines, faster, a jingle and an echo.</summary>
    public bool DjParty { get; set; }

    public static Settings Load()
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppJson.Default.Settings) ?? new Settings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Settings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, AppJson.Default.Settings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
