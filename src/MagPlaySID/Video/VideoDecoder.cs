using System.Runtime.InteropServices;
using System.Text;
using LibVLCSharp.Shared;
using MagPlay.Audio;

namespace MagPlaySid.Video;

/// <summary>
/// A film, played by VLC's engine: its sound handed on as a recording's is - so the scopes, the
/// meters and the notes heard work on it as on any recording - and its picture kept, frame by frame,
/// for the window to show in time with that sound.
/// <para>
/// VLC hands its sound over about a second before it is due, each piece with the moment it is to be
/// heard by VLC's clock, and shows each frame at its moment by the same clock. The sound is let go
/// of here only a little before its moment - <see cref="Lead"/> - and then heard as long after it
/// as the sound device takes, a fifth of a second or so. Each frame is marked with the sample of the
/// sound due with it and kept until that sample is heard, then shown: the picture waits for the sound.
/// </para>
/// </summary>
internal sealed class VideoDecoder : AudioDecoder
{
    /// <summary>The sound's rate and channels, as VLC is asked to give it: the app's own rate.</summary>
    public const int Rate = 44100;

    /// <summary>How long before its moment the sound is let go of, in microseconds: enough that the
    /// read-ahead never waits for it.</summary>
    private const long Lead = 100_000;

    /// <summary>Frames kept, waiting for their sound to be heard or shown: a third of a second at 60
    /// frames a second, more than the sound device's delay.</summary>
    private const int Frames = 20;

    /// <summary>The largest picture asked for, a bigger one scaled down to it by VLC: twenty frames
    /// of 4K would be 660 MB.</summary>
    private const int MostWidth = 1920, MostHeight = 1080;

    private readonly LibVLC _engine;
    private readonly MediaPlayer _player;
    private readonly Media _media;
    private readonly string _path;
    private readonly bool _hasSound;
    private readonly object _lock = new();
    private readonly Queue<(short[] Samples, long Pts)> _waiting = new();
    private (short[] Samples, int At)? _current;
    private readonly List<(long Pts, long Sample)> _moments = [];
    private long _delivered;
    private long _readSamples;
    private long _startMs;
    private bool _started;
    private long? _pausedAt;
    private volatile bool _ended, _disposed;

    // The picture: frames VLC draws into, which of them wait to be shown and with which sample.
    private IntPtr[] _buffers = [];
    private int _width, _height, _pitch;
    private readonly bool[] _busy = new bool[Frames];
    private readonly Queue<(int Index, long Sample)> _shown = new();
    private int _showing = -1;

    // Kept alive while VLC may call them.
    private readonly MediaPlayer.LibVLCAudioPlayCb _play;
    private readonly MediaPlayer.LibVLCAudioFlushCb _flush;
    private readonly MediaPlayer.LibVLCVideoFormatCb _format;
    private readonly MediaPlayer.LibVLCVideoCleanupCb _cleanup;
    private readonly MediaPlayer.LibVLCVideoLockCb _lockFrame;
    private readonly MediaPlayer.LibVLCVideoUnlockCb _unlockFrame;
    private readonly MediaPlayer.LibVLCVideoDisplayCb _display;

    /// <summary>The film at <paramref name="path"/>, ready to play from its start - or, after
    /// <see cref="Skip"/>, from there. Throws <see cref="VideoException"/> when VLC cannot be had,
    /// or <see cref="InvalidDataException"/> when the file is not a film it can play.</summary>
    public VideoDecoder(string path)
    {
        _path = path;
        var engine = _engine = VideoFiles.Engine;
        var (length, description, sound) = Look(engine, path);
        _hasSound = sound;
        SampleRate = Rate;
        Channels = 2;
        Duration = length;
        Description = description;

        _media = new Media(engine, new Uri(Path.GetFullPath(path)));
        var choice = VideoChoices.For(path);
        foreach (string subtitles in choice.SubtitleFiles)
            _media.AddSlave(MediaSlaveType.Subtitle, 4, new Uri(subtitles).AbsoluteUri);
        _player = new MediaPlayer(_media);

        _play = Played;
        _flush = (_, _) => Flushed();
        _player.SetAudioFormat("S16N", Rate, 2);
        _player.SetAudioCallbacks(_play, null, null, _flush, null);

        _format = Format;
        _cleanup = (ref IntPtr _) => { };
        _lockFrame = LockFrame;
        _unlockFrame = (_, _, _) => { };
        _display = Display;
        _player.SetVideoFormatCallbacks(_format, _cleanup);
        _player.SetVideoCallbacks(_lockFrame, _unlockFrame, _display);

        _player.EndReached += (_, _) => _ended = true;
        _player.EncounteredError += (_, _) => _ended = true;
        _player.Playing += (_, _) => ThreadPool.QueueUserWorkItem(_ => Chosen());
    }

    /// <summary>What a film is - how long, which picture and sound - read before it plays, on a
    /// media of its own: one read and then played stands still in VLC 3.</summary>
    private static (TimeSpan? Length, string Description, bool Sound) Look(LibVLC engine, string path)
    {
        using var media = new Media(engine, new Uri(Path.GetFullPath(path)));
        // Waited for off the caller's thread: the window's, whose own waiting the task would need.
        var status = Task.Run(() => media.Parse(MediaParseOptions.ParseLocal, timeout: 4000)).GetAwaiter().GetResult();
        if (status == MediaParsedStatus.Failed)
            throw new InvalidDataException("VLC cannot read it");
        var tracks = media.Tracks;
        var video = tracks.FirstOrDefault(t => t.TrackType == TrackType.Video);
        var audio = tracks.FirstOrDefault(t => t.TrackType == TrackType.Audio);
        var parts = new List<string> { "Film" };
        if (video.TrackType == TrackType.Video)
        {
            string picture = $"{FourCc(video.Codec)} {video.Data.Video.Width}×{video.Data.Video.Height}";
            if (video.Data.Video.FrameRateDen > 0 && video.Data.Video.FrameRateNum > 0)
                picture += string.Create(System.Globalization.CultureInfo.InvariantCulture, $" {video.Data.Video.FrameRateNum / (double)video.Data.Video.FrameRateDen:0.##} fps");
            parts.Add(picture);
        }
        if (audio.TrackType == TrackType.Audio)
            parts.Add($"{FourCc(audio.Codec)} sound");
        int languages = tracks.Count(t => t.TrackType == TrackType.Audio), subtitles = tracks.Count(t => t.TrackType == TrackType.Text);
        if (languages > 1)
            parts.Add($"{languages} soundtracks");
        if (subtitles > 0)
            parts.Add(subtitles == 1 ? "subtitles" : $"{subtitles} subtitles");
        TimeSpan? length = media.Duration > 0 ? TimeSpan.FromMilliseconds(media.Duration) : null;
        return (length, string.Join(" · ", parts), audio.TrackType == TrackType.Audio);
    }

    /// <summary>A codec's four characters, as VLC names it: "h264", "mp4a".</summary>
    private static string FourCc(uint codec)
    {
        var text = new StringBuilder();
        for (int i = 0; i < 4; i++)
        {
            char c = (char)((codec >> (8 * i)) & 0xFF);
            if (c > ' ' && c < 127)
                text.Append(c);
        }
        return text.ToString().ToUpperInvariant();
    }

    // ------------------------------------------------------------------ the sound

    private void Played(IntPtr data, IntPtr samples, uint count, long pts)
    {
        var copy = new short[count * 2];
        Marshal.Copy(samples, copy, 0, copy.Length);
        lock (_lock)
        {
            _waiting.Enqueue((copy, pts));
            _moments.Add((pts, _delivered));
            if (_moments.Count > 256)
                _moments.RemoveRange(0, _moments.Count - 256);
            _delivered += count;
        }
    }

    /// <summary>A jump or a change of soundtrack inside VLC: what waited is let go of.</summary>
    private void Flushed()
    {
        lock (_lock)
        {
            _waiting.Clear();
            _current = null;
        }
    }

    public override int Read(Span<float> interleaved)
    {
        Start();
        int frames = interleaved.Length / 2, made = 0;
        while (made == 0)
        {
            if (_disposed)
                return 0;
            long due = _engine.Clock + Lead;
            lock (_lock)
            {
                if (!_hasSound)
                {
                    // A film without sound: silence as long as it plays, so it runs on the same clock.
                    long at = (Math.Max(0, _player.Time - _startMs) * Rate / 1000) + (Lead * Rate / 1_000_000);
                    made = (int)Math.Clamp(at - _readSamples, 0, frames);
                    interleaved[..(made * 2)].Clear();
                }
                else
                {
                    while (made < frames)
                    {
                        if (_current is null)
                        {
                            if (_waiting.Count == 0 || _waiting.Peek().Pts > due)
                                break;
                            _current = (_waiting.Dequeue().Samples, 0);
                        }
                        var (samples, at) = _current.Value;
                        int take = Math.Min(frames - made, (samples.Length / 2) - at);
                        for (int i = 0; i < take * 2; i++)
                            interleaved[(made * 2) + i] = samples[(at * 2) + i] / 32768f;
                        made += take;
                        at += take;
                        _current = at * 2 >= samples.Length ? null : (samples, at);
                    }
                }
                _readSamples += made;
                if (made == 0 && _ended && _waiting.Count == 0 && _current is null)
                    return 0;
            }
            if (made == 0)
                Thread.Sleep(4);
        }
        return made * 2;
    }

    public override void Skip(long frames)
    {
        // Before it plays, it starts there; this decoder is made again for each jump.
        if (!_started)
            _startMs += frames * 1000 / Rate;
    }

    private void Start()
    {
        if (_started || _disposed)
            return;
        _started = true;
        if (_startMs > 0)
            _media.AddOption($":start-time={_startMs / 1000.0:0.###}".Replace(',', '.'));
        _player.Play();
    }

    public override void SetPaused(bool paused)
    {
        if (!_started || _disposed)
            return;
        lock (_lock)
        {
            // VLC's clock runs on through a pause, and what VLC handed over before it keeps the moments
            // it had: moved on by the pause, as VLC moves on what it has still to give.
            if (paused)
                _pausedAt ??= _engine.Clock;
            else if (_pausedAt is { } since)
            {
                long by = _engine.Clock - since;
                _pausedAt = null;
                var waiting = _waiting.ToArray();
                _waiting.Clear();
                foreach (var (samples, pts) in waiting)
                    _waiting.Enqueue((samples, pts + by));
                for (int i = 0; i < _moments.Count; i++)
                    _moments[i] = (_moments[i].Pts + by, _moments[i].Sample);
            }
        }
        _player.SetPause(paused);
    }

    // ------------------------------------------------------------------ the picture

    private uint Format(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
    {
        // Scaled down by VLC when larger: a 4K frame is 33 MB, and twenty may wait.
        double scale = Math.Min(1, Math.Min(MostWidth / (double)width, MostHeight / (double)height));
        width = (uint)Math.Max(2, Math.Round(width * scale));
        height = (uint)Math.Max(2, Math.Round(height * scale));
        Marshal.Copy("RV32"u8.ToArray(), 0, chroma, 4);
        pitches = width * 4;
        lines = height;
        lock (_lock)
        {
            FreeBuffers();
            _width = (int)width;
            _height = (int)height;
            _pitch = (int)pitches;
            _buffers = new IntPtr[Frames];
            for (int i = 0; i < Frames; i++)
                _buffers[i] = Marshal.AllocHGlobal(_pitch * _height);
            Array.Clear(_busy);
            _shown.Clear();
            _showing = -1;
        }
        return 1;
    }

    private IntPtr LockFrame(IntPtr opaque, IntPtr planes)
    {
        lock (_lock)
        {
            int free = Array.FindIndex(_busy, b => !b);
            if (free < 0)
            {
                // None free: the frame that waited longest goes unseen.
                var (oldest, _) = _shown.Dequeue();
                _busy[oldest] = false;
                free = oldest;
            }
            _busy[free] = true;
            Marshal.WriteIntPtr(planes, _buffers[free]);
            return free;
        }
    }

    private void Display(IntPtr opaque, IntPtr picture)
    {
        int index = (int)picture;
        long now = _engine.Clock;
        lock (_lock)
        {
            long sample;
            if (!_hasSound)
            {
                sample = Math.Max(0, _player.Time - _startMs) * Rate / 1000;
            }
            else
            {
                // The sample VLC's clock is at now: from the last piece of sound due by now.
                int at = _moments.FindLastIndex(m => m.Pts <= now);
                sample = at < 0 ? 0 : _moments[at].Sample + ((now - _moments[at].Pts) * Rate / 1_000_000);
            }
            _shown.Enqueue((index, sample + (_startMs * Rate / 1000)));
        }
    }

    /// <summary>The frame to show with the film's sample <paramref name="heard"/> - its own sample,
    /// counted from the film's start - as an image of its own, when it is not the one
    /// copied before; null while the one before is still the one to show.</summary>
    public SkiaSharp.SKImage? FrameAt(long heard)
    {
        lock (_lock)
        {
            int pick = -1;
            while (_shown.Count > 0 && _shown.Peek().Sample <= heard)
            {
                var (index, _) = _shown.Dequeue();
                if (pick >= 0)
                    _busy[pick] = false;
                pick = index;
            }
            if (pick < 0)
                return null;
            if (_showing >= 0 && _showing != pick)
                _busy[_showing] = false;
            _showing = pick;
            var info = new SkiaSharp.SKImageInfo(_width, _height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque);
            return SkiaSharp.SKImage.FromPixelCopy(info, _buffers[pick], _pitch);
        }
    }

    /// <summary>The picture's size, once VLC has said it; empty before.</summary>
    public (int Width, int Height) PictureSize
    {
        get
        {
            lock (_lock)
                return (_width, _height);
        }
    }

    private void FreeBuffers()
    {
        foreach (var buffer in _buffers)
            Marshal.FreeHGlobal(buffer);
        _buffers = [];
    }

    // ------------------------------------------------------------------ soundtracks and subtitles

    /// <summary>The film's soundtracks and subtitles, and which is chosen: -1 none.</summary>
    public (IReadOnlyList<(int Id, string Name)> Sound, int SoundChosen, IReadOnlyList<(int Id, string Name)> Subtitles, int SubtitlesChosen) Tracks
    {
        get
        {
            if (_disposed || !_started)
                return ([], -1, [], -1);
            var sound = _player.AudioTrackDescription.Where(t => t.Id >= 0).Select(t => (t.Id, t.Name ?? $"Track {t.Id}")).ToList();
            var subtitles = _player.SpuDescription.Where(t => t.Id >= 0).Select(t => (t.Id, t.Name ?? $"Track {t.Id}")).ToList();
            return (sound, _player.AudioTrack, subtitles, _player.Spu);
        }
    }

    /// <summary>A soundtrack chosen - kept for the film, so a jump plays on with it.</summary>
    public void ChooseSound(int id)
    {
        if (_disposed)
            return;
        _player.SetAudioTrack(id);
        VideoChoices.For(_path).Sound = id;
    }

    /// <summary>Subtitles chosen, or -1 for none - kept for the film too.</summary>
    public void ChooseSubtitles(int id)
    {
        if (_disposed)
            return;
        _player.SetSpu(id);
        VideoChoices.For(_path).Subtitles = id;
    }

    /// <summary>A subtitle file added to the film and shown - .srt, .ass, .sub and what else VLC reads.</summary>
    public void AddSubtitles(string file)
    {
        if (_disposed)
            return;
        var choice = VideoChoices.For(_path);
        if (!choice.SubtitleFiles.Contains(file))
            choice.SubtitleFiles.Add(file);
        choice.Subtitles = null;
        _player.AddSlave(MediaSlaveType.Subtitle, new Uri(file).AbsoluteUri, select: true);
    }

    /// <summary>The subtitles shown earlier or later than the film says, in milliseconds.</summary>
    public long SubtitleDelay
    {
        get => _disposed ? 0 : _player.SpuDelay / 1000;
        set
        {
            if (_disposed)
                return;
            _player.SetSpuDelay(value * 1000);
            VideoChoices.For(_path).SubtitleDelay = value;
        }
    }

    /// <summary>What was chosen for the film before - by the user, or before a jump - put back as it starts.</summary>
    private void Chosen()
    {
        if (_disposed)
            return;
        var choice = VideoChoices.For(_path);
        if (choice.Sound is { } sound)
            _player.SetAudioTrack(sound);
        if (choice.Subtitles is { } subtitles)
            _player.SetSpu(subtitles);
        if (choice.SubtitleDelay != 0)
            _player.SetSpuDelay(choice.SubtitleDelay * 1000);
    }

    public override void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        // Stopped off the caller's thread: VLC waits for its own threads, and this may be the device's.
        var (player, media) = (_player, _media);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            player.Stop();
            player.Dispose();
            media.Dispose();
            lock (_lock)
                FreeBuffers();
        });
        base.Dispose();
    }
}

/// <summary>What the user chose for a film this time MagPlaySID runs: kept by its path, so a jump -
/// which starts the film again from there - plays on with the same soundtrack and subtitles.</summary>
internal sealed class VideoChoices
{
    private static readonly Dictionary<string, VideoChoices> Films = new(StringComparer.OrdinalIgnoreCase);

    public int? Sound { get; set; }
    public int? Subtitles { get; set; }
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
