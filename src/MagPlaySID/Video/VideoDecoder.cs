using MagPlay.Audio;
using SkiaSharp;

namespace MagPlaySid.Video;

/// <summary>
/// A film, read by the computer's own engine (<see cref="FilmFile"/>): its sound handed on as a
/// recording's is - so the scopes, the meters and the notes heard work on it as on any recording -
/// and its picture read ahead, frame by frame, for the window to show with the sound it belongs to.
/// <para>
/// The sound is laid out by the film's own clock: sample n is heard at n / <see cref="AudioDecoder.SampleRate"/>
/// seconds into the film, silence put in where the film has none and what comes twice let go of. So
/// the picture needs no clock of its own - each frame is shown once the sound has reached its moment,
/// and paused, jumped or slowed by a busy computer, they stay together.
/// </para>
/// </summary>
internal sealed class VideoDecoder : AudioDecoder
{
    /// <summary>Frames read ahead of the one shown: a third of a second at 25 a second.</summary>
    private const int FramesAhead = 8;

    private readonly FilmFile _film;
    private readonly string _path;
    private readonly bool _soundOnly;
    private readonly Soundtrack? _track;
    private long _startFrames;
    private bool _started;
    private volatile bool _disposed;

    // The sound: what is waiting to be handed on, and where in the film the next frame of it is.
    private FilmSound? _sound;
    private float[] _pending = [];
    private int _pendingAt, _pendingCount;
    private long _position;
    private bool _soundEnded;

    // The picture: frames read ahead, each with its moment.
    private readonly object _lock = new();
    private readonly Queue<(double Time, SKImage Image)> _frames = new();
    private Thread? _reader;
    private bool _pictureEnded;
    private double _lastFrameTime;

    // The subtitles.
    private readonly List<SubtitleTrack> _subtitles = [];
    private readonly CancellationTokenSource _subtitleReading = new();

    /// <summary>The film at <paramref name="path"/>, ready to play from its start - or, after
    /// <see cref="Skip"/>, from there; its sound alone when <paramref name="soundOnly"/>, read as
    /// fast as it is asked for, for its notes to be heard. An <see cref="InvalidDataException"/>
    /// when the computer cannot play it.</summary>
    public VideoDecoder(string path, bool soundOnly = false)
    {
        _path = path;
        _soundOnly = soundOnly;
        _film = FilmFile.Open(path);
        var choice = VideoChoices.For(path);
        _track = _film.Soundtracks.FirstOrDefault(t => t.Id == choice.Sound) ?? _film.Soundtracks.FirstOrDefault();
        SampleRate = _track?.Rate ?? 48000;
        Channels = 2;
        Duration = _film.Duration;
        Description = _film.Description;
        if (!soundOnly)
            FindSubtitles(choice);
    }

    /// <summary>How much wider each pixel is shown than it is tall.</summary>
    public double PixelAspect => _film.PixelAspect;

    public bool HasPicture => _film.HasPicture;

    // ------------------------------------------------------------------ the sound

    public override int Read(Span<float> interleaved)
    {
        Start();
        int frames = interleaved.Length / 2, made = 0;
        while (made < frames && !_disposed)
        {
            if (_pendingCount == 0 && !Fill())
                break;
            int take = Math.Min(frames - made, _pendingCount);
            _pending.AsSpan(_pendingAt * 2, take * 2).CopyTo(interleaved[(made * 2)..]);
            _pendingAt += take;
            _pendingCount -= take;
            made += take;
            _position += take;
        }
        return made * 2;
    }

    /// <summary>The next piece of sound made ready: false at the end.</summary>
    private bool Fill()
    {
        long here = _position;
        if (_sound is null)
        {
            // A film without sound plays silence as long as its picture lasts.
            if (_soundOnly)
                return false;
            double end = Duration?.TotalSeconds ?? (PictureEnded(out double last) ? last + 0.1 : double.MaxValue);
            long left = (long)(end * SampleRate) - here;
            if (left <= 0)
                return false;
            Silence((int)Math.Min(left, 2048));
            return true;
        }
        while (!_soundEnded)
        {
            if (!_sound.Next(out float[] stereo, out int count, out TimeSpan? time))
            {
                _soundEnded = true;
                break;
            }
            int skip = 0;
            long gap = 0;
            if (time is { } at)
            {
                long starts = (long)Math.Round(at.TotalSeconds * SampleRate);
                // Sound that starts late, or after a gap, waits for its moment; sound from before
                // where it now is - read from before a jump's point - is let go of.
                if (starts > here + (SampleRate / 200))
                    gap = Math.Min(starts - here, SampleRate * 60L);
                else if (starts < here)
                    skip = (int)Math.Min(count, here - starts);
            }
            if (skip >= count)
                continue;
            int total = (int)gap + count - skip;
            if (_pending.Length < total * 2)
                _pending = new float[total * 2];
            Array.Clear(_pending, 0, (int)gap * 2);
            stereo.AsSpan(skip * 2, (count - skip) * 2).CopyTo(_pending.AsSpan((int)gap * 2));
            (_pendingAt, _pendingCount) = (0, total);
            return true;
        }
        return false;
    }

    private void Silence(int frames)
    {
        if (_pending.Length < frames * 2)
            _pending = new float[frames * 2];
        Array.Clear(_pending, 0, frames * 2);
        (_pendingAt, _pendingCount) = (0, frames);
    }

    public override void Skip(long frames)
    {
        // Before it plays, it starts there; this decoder is made again for each jump.
        if (!_started)
            _startFrames += frames;
        else
            base.Skip(frames);
    }

    private void Start()
    {
        if (_started || _disposed)
            return;
        _started = true;
        _position = _startFrames;
        var start = TimeSpan.FromSeconds(_startFrames / (double)SampleRate);
        if (_track is not null)
            _sound = _film.OpenSound(_track.Id, start);
        if (_film.HasPicture && !_soundOnly)
        {
            _reader = new Thread(() => ReadPicture(start)) { IsBackground = true, Name = "Film picture" };
            _reader.Start();
        }
    }

    // ------------------------------------------------------------------ the picture

    private void ReadPicture(TimeSpan start)
    {
        SKImage? before = null;
        try
        {
            using var picture = _film.OpenPicture(start);
            double from = start.TotalSeconds;
            while (!_disposed)
            {
                var image = picture.Next(out TimeSpan time);
                if (image is null)
                    break;
                double seconds = time.TotalSeconds;
                // From the frame before where it starts, the one shown there: those before it let go of.
                if (seconds < from - 0.0005)
                {
                    before?.Dispose();
                    before = image;
                    continue;
                }
                if (before is not null)
                {
                    Put(from, before);
                    before = null;
                }
                Put(seconds, image);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Runtime.InteropServices.COMException or IOException)
        {
            // The picture stops where it cannot be read on; the sound plays on.
        }
        finally
        {
            if (before is not null)
                Put(start.TotalSeconds, before);
            lock (_lock)
            {
                _pictureEnded = true;
                Monitor.PulseAll(_lock);
            }
        }
    }

    private void Put(double time, SKImage image)
    {
        lock (_lock)
        {
            while (_frames.Count >= FramesAhead && !_disposed)
                Monitor.Wait(_lock, 200);
            if (_disposed)
            {
                image.Dispose();
                return;
            }
            _frames.Enqueue((time, image));
            _lastFrameTime = time;
        }
    }

    private bool PictureEnded(out double last)
    {
        lock (_lock)
        {
            last = _lastFrameTime;
            return _pictureEnded || _reader is null;
        }
    }

    /// <summary>The frame to show <paramref name="seconds"/> into the film - the caller's own image,
    /// to dispose of - when it is not the one given before; null while that one still stands.</summary>
    public SKImage? FrameAt(double seconds)
    {
        lock (_lock)
        {
            SKImage? pick = null;
            while (_frames.Count > 0 && _frames.Peek().Time <= seconds + 0.002)
            {
                pick?.Dispose();
                pick = _frames.Dequeue().Image;
            }
            if (pick is not null)
                Monitor.PulseAll(_lock);
            return pick;
        }
    }

    // ------------------------------------------------------------------ soundtracks and subtitles

    private void FindSubtitles(VideoChoices choice)
    {
        foreach (var track in SubtitleFiles.Beside(_path))
            _subtitles.Add(track);
        foreach (string file in choice.SubtitleFiles)
        {
            if (!_subtitles.Any(t => t.Key == "file:" + Path.GetFullPath(file)) && SubtitleFiles.Read(file) is { } added)
                _subtitles.Add(added);
        }
        if (!MkvSubtitles.Looks(_path))
            return;
        var cancel = _subtitleReading.Token;
        var thread = new Thread(() =>
        {
            try
            {
                MkvSubtitles.Read(_path, found =>
                {
                    lock (_subtitles)
                        _subtitles.InsertRange(0, found);
                }, cancel);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException)
            {
                // Its subtitles as far as they could be read.
            }
        })
        { IsBackground = true, Name = "Film subtitles", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    /// <summary>The film's soundtracks and subtitles, and which are chosen: subtitles by their key, "" for none.</summary>
    public (IReadOnlyList<(int Id, string Name)> Sound, int SoundChosen, IReadOnlyList<(string Key, string Name)> Subtitles, string SubtitlesChosen) Tracks
    {
        get
        {
            List<(string, string)> subtitles;
            lock (_subtitles)
                subtitles = _subtitles.Select(t => (t.Key, t.Name)).ToList();
            return (_film.Soundtracks.Select(t => (t.Id, t.Name)).ToList(), _track?.Id ?? -1, subtitles, Shown()?.Key ?? "");
        }
    }

    private SubtitleTrack? Shown()
    {
        string? key = VideoChoices.For(_path).Subtitles;
        lock (_subtitles)
            return key is null ? _subtitles.FirstOrDefault(t => t.Default) : _subtitles.FirstOrDefault(t => t.Key == key);
    }

    /// <summary>A soundtrack chosen, kept for the film: it plays from where it is, made again with it.</summary>
    public void ChooseSound(int id) => VideoChoices.For(_path).Sound = id;

    /// <summary>Subtitles chosen by their key, or "" for none - kept for the film too.</summary>
    public void ChooseSubtitles(string key) => VideoChoices.For(_path).Subtitles = key;

    /// <summary>A subtitle file added to the film and shown: false when it cannot be read.</summary>
    public bool AddSubtitles(string file)
    {
        var track = SubtitleFiles.Read(file);
        if (track is null)
            return false;
        lock (_subtitles)
        {
            _subtitles.RemoveAll(t => t.Key == track.Key);
            _subtitles.Add(track);
        }
        var choice = VideoChoices.For(_path);
        if (!choice.SubtitleFiles.Contains(file, StringComparer.OrdinalIgnoreCase))
            choice.SubtitleFiles.Add(file);
        choice.Subtitles = track.Key;
        return true;
    }

    /// <summary>The subtitles shown later than the film says, in milliseconds - sooner when below 0.</summary>
    public long SubtitleDelay
    {
        get => VideoChoices.For(_path).SubtitleDelay;
        set => VideoChoices.For(_path).SubtitleDelay = value;
    }

    /// <summary>The subtitles to show <paramref name="seconds"/> into the film, or null.</summary>
    public string? SubtitleAt(double seconds) => Shown()?.At(seconds - (SubtitleDelay / 1000.0));

    public override void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _subtitleReading.Cancel();
        _sound?.Dispose();
        lock (_lock)
        {
            Monitor.PulseAll(_lock);
            while (_frames.Count > 0)
                _frames.Dequeue().Image.Dispose();
        }
        base.Dispose();
    }
}

/// <summary>What the user chose for a film this time MagPlaySID runs: kept by its path, so a jump -
/// which starts the film again from there - plays on with the same soundtrack and subtitles.</summary>
internal sealed class VideoChoices
{
    private static readonly Dictionary<string, VideoChoices> Films = new(StringComparer.OrdinalIgnoreCase);

    public int? Sound { get; set; }

    /// <summary>The subtitles' key; "" none; null those the film or a file beside it shows by itself.</summary>
    public string? Subtitles { get; set; }

    public long SubtitleDelay { get; set; }
    public List<string> SubtitleFiles { get; } = [];

    public static VideoChoices For(string path)
    {
        lock (Films)
        {
            if (!Films.TryGetValue(path, out var choice))
                Films[path] = choice = new VideoChoices();
            return choice;
        }
    }
}
