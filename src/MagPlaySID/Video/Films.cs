using MagPlay.Audio;

namespace MagPlaySid.Video;

/// <summary>
/// Films among the recordings: which files are one, and their sound opened for playing - with the
/// picture - or for its notes to be heard.
/// </summary>
internal static class Films
{
    /// <summary>The names films go by: containers mostly used for pictures. Which of them play depends on
    /// the computer's engine - see <see cref="FilmFile"/>.</summary>
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mkv", ".webm", ".avi", ".mov", ".qt", ".wmv", ".asf", ".flv", ".f4v",
        ".mpg", ".mpeg", ".mpe", ".m1v", ".m2v", ".vob", ".ts", ".m2ts", ".mts", ".tp", ".trp",
        ".3gp", ".3g2", ".ogv", ".divx", ".xvid", ".rm", ".rmvb", ".dv", ".mxf", ".nut", ".y4m",
        ".gxf", ".wtv", ".dvr-ms", ".h264", ".h265", ".hevc", ".264", ".265", ".ivf",
    };

    /// <summary>Whether a file is named as a film.</summary>
    public static bool IsFilmName(string path) => Names.Contains(Path.GetExtension(path));

    /// <summary>Whether a file is named as a recording - sound alone, or a film.</summary>
    public static bool IsRecordingName(string path) => AudioFile.IsAudioName(path) || IsFilmName(path);

    /// <summary>A recording's tags: a film's are not read - its name stands for it.</summary>
    public static AudioTags ReadTags(string path) => IsFilmName(path) ? new AudioTags(null, null, null, null) : AudioFile.ReadTags(path);

    /// <summary>The extensions, for the file dialog: "*.mp4" and so on.</summary>
    public static IEnumerable<string> Patterns => Names.Select(n => "*" + n);

    /// <summary>A recording's sound to play: a film's read by the computer's own engine, its
    /// picture with it; any other by MagPlaySID's own decoders.</summary>
    public static AudioDecoder Open(string path) => IsFilmName(path) ? new VideoDecoder(path) : AudioFile.Open(path);

    /// <summary>A recording's sound to hear its notes in, read as fast as it can be: a film's
    /// soundtrack alone, its picture left unread.</summary>
    public static AudioDecoder OpenForListening(string path, CancellationToken cancel) =>
        IsFilmName(path) ? new VideoDecoder(path, soundOnly: true) : AudioFile.Open(path);
}
