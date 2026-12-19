using NAudio.Wave;

namespace MagSid.Playback;

/// <summary>
/// A sound card, playing what an <see cref="IWaveProvider"/> renders. The engines here only produce
/// samples; which device and which API take them is the host's business - WinMM's waveOut on
/// Windows, PortAudio (Core Audio, ALSA) on a Mac or Linux - so the engines run the same everywhere.
/// </summary>
public interface IAudioOutput : IDisposable
{
    void Play();

    void Pause();

    void Stop();

    bool IsPlaying { get; }

    /// <summary>Samples the device has actually played, as near as it can say - behind what the
    /// provider has rendered by however much is still queued. Drawing at this position keeps a
    /// playhead on the music rather than ahead of it.</summary>
    long SamplesPlayed { get; }

    /// <summary>The device stopped by itself - the provider ran dry, or the device failed (the
    /// exception, when there is one).</summary>
    event Action<Exception?>? Stopped;
}

/// <summary>Where the engines get their output from. Set once by the host at start-up.</summary>
public static class AudioOutput
{
    /// <summary>Opens the default output device for <paramref name="source"/>, with about
    /// <paramref name="latencyMs"/> of buffering, ready to <see cref="IAudioOutput.Play"/>.</summary>
    public static Func<IWaveProvider, int, IAudioOutput>? Open { get; set; }

    public static IAudioOutput Start(IWaveProvider source, int latencyMs)
    {
        var open = Open ?? throw new InvalidOperationException(
            "No audio output has been set up - the application sets AudioOutput.Open when it starts.");
        var output = open(source, latencyMs);
        output.Play();
        return output;
    }

    private static readonly object DeckLock = new();
    private static Deck? _deck;

    /// <summary>
    /// <paramref name="source"/> played on the one stream kept open for it and every source after
    /// it - opening a device's stream takes the best part of half a second, and stopping one waits
    /// for what it holds to play out: a tune after tune each with a stream of its own held the
    /// window that long at every change. Stopped, it hands the stream over, at once, to whatever
    /// comes next, and silence till then. The stream is opened off the caller's thread: a source
    /// taking the first turn plays once it is, and one that cannot be opened is told by its output's
    /// Stopped. 16-bit mono or stereo; anything else, or a rate the stream is not at, gets a stream
    /// of its own.
    /// </summary>
    public static IAudioOutput Share(IWaveProvider source, int latencyMs)
    {
        var format = source.WaveFormat;
        if (format.Encoding != WaveFormatEncoding.Pcm || format.BitsPerSample != 16 || format.Channels is not (1 or 2))
            return Start(source, latencyMs);
        lock (DeckLock)
        {
            if (_deck is null || _deck.Failed || _deck.WaveFormat.SampleRate != format.SampleRate)
            {
                _deck?.Close();
                _deck = null;
                var deck = new Deck(format.SampleRate);
                deck.OpenSoon(latencyMs);
                _deck = deck;
            }
            return _deck.Take(source);
        }
    }

    /// <summary>The rate the shared stream is opened at for a voice said before any tune has played.</summary>
    private const int UsualRate = 44100;

    /// <summary>
    /// A voice said over whatever plays on the shared stream - or over silence - the music turned down
    /// to <paramref name="duck"/> under it and back up after: <paramref name="clipAt"/> gives the voice
    /// as 16-bit stereo at the rate it is given, the stream's. Over when the voice is, or when what is
    /// handed back is disposed; a new one takes the place of one still sounding. Null when there is no
    /// stream to say it on.
    /// </summary>
    public static IDisposable? SayOver(Func<int, IWaveProvider> clipAt, float duck)
    {
        lock (DeckLock)
        {
            if (_deck is null || _deck.Failed)
            {
                if (Open is null)
                    return null;
                _deck?.Close();
                var deck = new Deck(UsualRate);
                deck.OpenSoon(160);
                _deck = deck;
            }
            var clip = clipAt(_deck.WaveFormat.SampleRate);
            var format = clip.WaveFormat;
            if (format.Encoding != WaveFormatEncoding.Pcm || format.BitsPerSample != 16 || format.Channels != 2 || format.SampleRate != _deck.WaveFormat.SampleRate)
                throw new ArgumentException("a voice is said on the stream as 16-bit stereo at its rate", nameof(clipAt));
            return _deck.Say(clip, duck);
        }
    }

    /// <summary>One stereo stream played without a stop: the source taking its turn read into it -
    /// a mono one to both sides - and silence between turns; a voice said over it, if there is one.</summary>
    private sealed class Deck(int sampleRate) : IWaveProvider
    {
        private readonly object _lock = new();
        private volatile IAudioOutput? _device;
        private Turn? _current;
        private long _delivered;
        private byte[] _mono = [];
        private IWaveProvider? _voice;
        private byte[] _voiceBytes = [];
        private float _duckTo = 1, _duck = 1;

        public WaveFormat WaveFormat { get; } = new(sampleRate, 16, 2);

        /// <summary>The stream stopped by itself - its device gone: the next source opens another.</summary>
        public bool Failed { get; private set; }

        /// <summary>The stream, once it is open.</summary>
        public IAudioOutput? Device => _device;

        public void OpenSoon(int latencyMs)
        {
            // A device that neither opens nor fails - its driver waiting on a sound server that
            // holds it - leaves the tune standing still with no word: after a while, it is told.
            _ = Task.Delay(OpenAtMost).ContinueWith(_ =>
            {
                if (_device is null && !Failed && !_closed)
                    FailCurrent(new TimeoutException($"the sound device has not opened in {OpenAtMost.TotalSeconds:0} seconds - another program may be holding it"));
            }, TaskScheduler.Default);
            OpenNow(latencyMs);
        }

        /// <summary>How long a device may take to open before the tune waiting for it is told.</summary>
        private static readonly TimeSpan OpenAtMost = TimeSpan.FromSeconds(8);

        private void OpenNow(int latencyMs) => ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var device = Start(this, latencyMs);
                device.Stopped += _ =>
                {
                    Failed = true;
                    FailCurrent(null);
                };
                bool closed;
                lock (_lock)
                {
                    _device = device;
                    closed = _closed;
                }
                // Outside the lock: stopping waits for whoever is reading, who takes it.
                if (closed)
                {
                    device.Stop();
                    device.Dispose();
                }
            }
            catch (Exception ex)
            {
                // No device, or none that will open: the turn that waits for it is told, and the
                // next source tries again.
                Failed = true;
                FailCurrent(ex);
            }
        });

        private bool _closed;

        private void FailCurrent(Exception? ex)
        {
            Turn? current;
            lock (_lock)
                current = _current;
            current?.Fail(ex);
        }

        public void Close()
        {
            IAudioOutput? device;
            lock (_lock)
            {
                _closed = true;
                device = _device;
            }
            device?.Stop();
            device?.Dispose();
        }

        public Turn Take(IWaveProvider source)
        {
            var turn = new Turn(this, source);
            lock (_lock)
                _current = turn;
            if (Failed)
                turn.Fail(null);
            return turn;
        }

        /// <summary>The turn over: once this returns, its source is read no more.</summary>
        public void Release(Turn turn)
        {
            lock (_lock)
            {
                if (_current == turn)
                    _current = null;
            }
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            int frames = count / 4;
            count = frames * 4;
            lock (_lock)
            {
                var turn = _current;
                int read = 0;
                if (turn is not null)
                {
                    if (turn.StartedAt < 0)
                        turn.StartedAt = _delivered;
                    try
                    {
                        read = turn.Source.WaveFormat.Channels == 2 ? ReadStereo(turn.Source, buffer, offset, count) : ReadMono(turn.Source, buffer, offset, frames);
                    }
                    catch (Exception ex)
                    {
                        // A source that fails ends its own turn, not the stream every turn plays on.
                        _current = null;
                        read = 0;
                        ThreadPool.QueueUserWorkItem(_ => turn.Fail(ex));
                    }
                }
                if (read < count)
                    Array.Clear(buffer, offset + read, count - read);
                Ease(turn, buffer, offset, frames);
                if (_voice is not null || _duck < 1)
                    SayOver(buffer, offset, frames);
                _delivered += frames;
            }
            return count;
        }

        // The last frame sent, the turn it came from, and what is left of a jump being eased.
        private Turn? _heard;
        private float _lastLeft, _lastRight, _jumpLeft, _jumpRight;

        /// <summary>Over in about 3 ms: a jump eased out in that is heard as no click.</summary>
        private const float EaseSeconds = 0.003f;

        /// <summary>A tune started, stopped or followed by another: the sound jumps from where the
        /// last one left it to where this one begins, and the speakers click. The jump is eased out
        /// instead, over a few milliseconds. Called under the lock.</summary>
        private void Ease(Turn? turn, byte[] buffer, int offset, int frames)
        {
            if (frames == 0)
                return;
            var mix = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(buffer.AsSpan(offset, frames * 4));
            if (turn != _heard)
            {
                _heard = turn;
                _jumpLeft = _lastLeft - mix[0];
                _jumpRight = _lastRight - mix[1];
            }
            if (MathF.Abs(_jumpLeft) >= 1 || MathF.Abs(_jumpRight) >= 1)
            {
                float keep = MathF.Exp(-1f / (EaseSeconds * WaveFormat.SampleRate));
                for (int f = 0; f < frames; f++)
                {
                    mix[2 * f] = (short)Math.Clamp(MathF.Round(mix[2 * f] + _jumpLeft), short.MinValue, short.MaxValue);
                    mix[(2 * f) + 1] = (short)Math.Clamp(MathF.Round(mix[(2 * f) + 1] + _jumpRight), short.MinValue, short.MaxValue);
                    _jumpLeft *= keep;
                    _jumpRight *= keep;
                }
            }
            _lastLeft = mix[^2];
            _lastRight = mix[^1];
        }

        /// <summary>The voice said from now, over what plays.</summary>
        public IDisposable Say(IWaveProvider voice, float duck)
        {
            lock (_lock)
            {
                _voice = voice;
                _duckTo = Math.Clamp(duck, 0, 1);
            }
            return new Spoken(this, voice);
        }

        private void Hush(IWaveProvider voice)
        {
            lock (_lock)
            {
                if (_voice == voice)
                    _voice = null;
            }
        }

        private sealed class Spoken(Deck deck, IWaveProvider voice) : IDisposable
        {
            public void Dispose() => deck.Hush(voice);
        }

        /// <summary>Down in a twelfth of a second under the voice; back up in half a second after it.</summary>
        private const float DuckSeconds = 0.08f, RiseSeconds = 0.5f;

        /// <summary>The voice added to <paramref name="frames"/> frames of what plays, that turned down
        /// under it. Called under the lock.</summary>
        private void SayOver(byte[] buffer, int offset, int frames)
        {
            int spoken = 0;
            if (_voice is { } voice)
            {
                if (_voiceBytes.Length < frames * 4)
                    _voiceBytes = new byte[frames * 4];
                try
                {
                    spoken = ReadStereo(voice, _voiceBytes, 0, frames * 4) / 4;
                }
                catch (Exception)
                {
                    // A voice that fails is let go of; the music is not.
                    spoken = 0;
                }
                if (spoken < frames)
                    _voice = null;
            }
            var mix = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(buffer.AsSpan(offset, frames * 4));
            var said = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(_voiceBytes.AsSpan(0, spoken * 4));
            float down = 1f / (DuckSeconds * WaveFormat.SampleRate), up = 1f / (RiseSeconds * WaveFormat.SampleRate);
            float duck = _duck;
            for (int f = 0; f < frames; f++)
            {
                float aim = f < spoken ? _duckTo : 1;
                duck = duck > aim ? Math.Max(aim, duck - down) : Math.Min(aim, duck + up);
                for (int side = 0; side < 2; side++)
                {
                    int k = (2 * f) + side;
                    float v = (mix[k] * duck) + (f < spoken ? said[k] : 0);
                    mix[k] = (short)Math.Clamp(MathF.Round(v), short.MinValue, short.MaxValue);
                }
            }
            _duck = duck;
        }

        private static int ReadStereo(IWaveProvider source, byte[] buffer, int offset, int count)
        {
            int read = 0;
            while (read < count)
            {
                int got = source.Read(buffer, offset + read, count - read);
                if (got <= 0)
                    break;
                read += got;
            }
            return read - (read % 4);
        }

        private int ReadMono(IWaveProvider source, byte[] buffer, int offset, int frames)
        {
            int bytes = frames * 2;
            if (_mono.Length < bytes)
                _mono = new byte[bytes];
            int read = 0;
            while (read < bytes)
            {
                int got = source.Read(_mono, read, bytes - read);
                if (got <= 0)
                    break;
                read += got;
            }
            int samples = read / 2;
            for (int i = 0; i < samples; i++)
            {
                byte low = _mono[2 * i], high = _mono[(2 * i) + 1];
                int at = offset + (4 * i);
                buffer[at] = low;
                buffer[at + 1] = high;
                buffer[at + 2] = low;
                buffer[at + 3] = high;
            }
            return samples * 4;
        }
    }

    /// <summary>A source's turn on the shared stream, as an output of its own: its samples counted
    /// from where its sound began on the stream, as a stream opened for it would count them.</summary>
    private sealed class Turn(Deck deck, IWaveProvider source) : IAudioOutput
    {
        private bool _over;

        public IWaveProvider Source { get; } = source;

        /// <summary>Where on the stream its first sample went; -1 till then. Set under the deck's lock.</summary>
        public long StartedAt { get; set; } = -1;

        public void Play()
        {
        }

        public void Pause()
        {
        }

        public void Stop()
        {
            _over = true;
            deck.Release(this);
        }

        public bool IsPlaying => !_over && !deck.Failed;

        public long SamplesPlayed
        {
            get
            {
                long started = StartedAt;
                return started < 0 || deck.Device is not { } device ? 0 : Math.Max(0, device.SamplesPlayed - started);
            }
        }

        private Action<Exception?>? _stopped;
        private bool _failed;
        private Exception? _failure;

        /// <summary>Told when the stream fails it - at once, to one who listens after it already has:
        /// the stream is opened on another thread, and may fail before anyone listens.</summary>
        public event Action<Exception?>? Stopped
        {
            add
            {
                bool failed;
                lock (this)
                {
                    _stopped += value;
                    failed = _failed;
                }
                if (failed)
                    value?.Invoke(_failure);
            }
            remove
            {
                lock (this)
                    _stopped -= value;
            }
        }

        public void Fail(Exception? ex)
        {
            Action<Exception?>? stopped;
            lock (this)
            {
                if (_over || _failed)
                    return;
                (_failed, _failure, _over) = (true, ex, true);
                stopped = _stopped;
            }
            stopped?.Invoke(ex);
        }

        public void Dispose() => Stop();
    }
}
