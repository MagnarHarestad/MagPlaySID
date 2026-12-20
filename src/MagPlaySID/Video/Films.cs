using LibVLCSharp.Shared;
using MagPlay.Audio;

namespace MagPlaySid.Video;

/// <summary>
/// Films among the recordings: which files are one, and their sound opened for playing - by VLC,
/// with the picture - or for its notes to be heard.
/// </summary>
internal static class Films
{
    /// <summary>The names films go by - every container VLC plays that is mostly used for pictures.</summary>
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

    /// <summary>A recording's sound to play: a film's from VLC, its picture with it; any other from
    /// MagPlaySID's own decoders.</summary>
    public static AudioDecoder Open(string path) => IsFilmName(path) ? new VideoDecoder(path) : AudioFile.Open(path);

    /// <summary>
    /// A recording's sound to hear its notes in, read as fast as it can be. A film's soundtrack is
    /// first taken out of it by VLC, whole, into a WAV file at the rate the notes are heard at -
    /// one channel, 22,050 a second, 300 MB for two hours - deleted again when the decoder is.
    /// </summary>
    public static AudioDecoder OpenForListening(string path, CancellationToken cancel)
    {
        if (!IsFilmName(path))
            return AudioFile.Open(path);
        string wav = Path.Combine(Path.GetTempPath(), $"MagPlaySID-film-{Guid.NewGuid():N}.wav");
        try
        {
            Extract(path, wav, cancel);
            return new Temporary(AudioFile.Open(wav), wav);
        }
        catch
        {
            TryDelete(wav);
            throw;
        }
    }

    /// <summary>The soundtrack VLC plays first written to <paramref name="wav"/>, the picture left out.</summary>
    private static void Extract(string film, string wav, CancellationToken cancel)
    {
        var engine = VideoFiles.Engine;
        string destination = wav.Replace('\\', '/');
        using var media = new Media(engine, new Uri(Path.GetFullPath(film)),
            $":sout=#transcode{{vcodec=none,scodec=none,acodec=s16l,channels=1,samplerate={NoteTranscriber.Rate}}}:std{{access=file,mux=wav,dst=\"{destination}\"}}",
            ":no-sout-video", ":no-sout-spu", ":sout-keep");
        using var player = new MediaPlayer(media);
        using var done = new ManualResetEventSlim();
        bool failed = false;
        player.EndReached += (_, _) => done.Set();
        player.EncounteredError += (_, _) =>
        {
            failed = true;
            done.Set();
        };
        player.Play();
        try
        {
            done.Wait(cancel);
        }
        finally
        {
            // Stopped off VLC's own thread, which told the end: stopping waits for it.
            player.Stop();
        }
        if (failed || !File.Exists(wav) || new FileInfo(wav).Length <= 44)
            throw new InvalidDataException("VLC could not take the film's sound out");
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>A decoder read from a file made for it, the file deleted with it.</summary>
    private sealed class Temporary : AudioDecoder
    {
        private readonly AudioDecoder _inner;
        private readonly string _file;

        public Temporary(AudioDecoder inner, string file)
        {
            (_inner, _file) = (inner, file);
            SampleRate = inner.SampleRate;
            Channels = inner.Channels;
            Duration = inner.Duration;
            Description = inner.Description;
        }

        public override int Read(Span<float> interleaved) => _inner.Read(interleaved);

        public override void Skip(long frames) => _inner.Skip(frames);

        public override void Dispose()
        {
            _inner.Dispose();
            TryDelete(_file);
            base.Dispose();
        }
    }
}
