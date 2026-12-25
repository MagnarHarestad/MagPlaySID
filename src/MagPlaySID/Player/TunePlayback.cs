using System.Runtime.InteropServices;
using MagPlay.Amiga;
using MagPlay.C64;
using MagSid.Playback;
using MagSid.Sid;
using NAudio.Wave;

namespace MagPlaySid.Player;

/// <summary>
/// A tune playing, whatever it is - a .sid on the C64, or an Amiga module - as the window, the
/// scopes and the meters see it: its sound, its voices - a SID's three, or a module's channels -
/// each as a SID voice would say it is: a frequency register, a control byte with the gate in bit
/// 0, and an envelope level, 0-255.
/// </summary>
internal interface ITunePlayback : IWaveProvider, IScopeSource
{
    /// <summary>How many voices: 3 a SID, or a module's channels.</summary>
    int Voices { get; }

    /// <summary>Why the tune stopped, if it did.</summary>
    string? Failure { get; }

    bool Paused { get; set; }

    /// <summary>How many times its own speed it is asked to play: 1, or more to fast-forward.</summary>
    int Speed { get; set; }

    /// <summary>How many times its own speed it is playing now; 0 while silent.</summary>
    int PlayingSpeed { get; }

    /// <summary>The listener's volume, 0-1.</summary>
    float Volume { get; set; }

    /// <summary>Whether a .sid plays a digi through the volume register - a scope of its own.</summary>
    bool PlaysDigi { get; }

    /// <summary>The tune's own sample the device is at - paused, it stands still; played again by
    /// <see cref="RestartAt"/>, it counts on.</summary>
    long TuneSampleAt(long device);

    /// <summary>The sample of the song after which the tune starts again by itself, with no gap, for
    /// as long as this is set - <see cref="AtItsEnd"/> for a recording's own end; null, and it plays on.</summary>
    long? RestartAt { get; set; }

    /// <summary>A recording's end, wherever it is, for <see cref="RestartAt"/>.</summary>
    const long AtItsEnd = long.MaxValue;

    /// <summary>How many times the tune had started again by its sample <paramref name="at"/>, and the
    /// sample of the song that is, counted from the start it last made.</summary>
    (int Restarts, long Sample) PassAt(long at);

    void SetVoiceMuted(int voice, bool muted);

    /// <summary>What a voice is doing at the tune's sample <paramref name="at"/>, as a SID voice says it.</summary>
    (int Frequency, int Control, int Envelope) VoiceAt(int voice, long at);

    /// <summary>The note of a frequency from <see cref="VoiceAt"/>, C-0 as 0.</summary>
    double NoteOf(int frequency);
}

/// <summary>A .sid on the C64: <see cref="C64PlaybackEngine"/> as an <see cref="ITunePlayback"/>. A song
/// to be started again has the C64 for its next time made ready while it plays, and goes over to
/// it on the very sample.</summary>
internal sealed class C64Tune : ITunePlayback
{
    /// <summary>One time through the song: its number, the C64 it plays on, and the device's sample and
    /// the tune's it started on.</summary>
    private sealed record Pass(int Number, C64PlaybackEngine Engine, long Device, long Tune);

    /// <summary>The time through the song being made now, last, and the one before: the device is still
    /// playing that for a moment.</summary>
    private volatile Pass[] _passes;

    /// <summary>The samples the time before fades out over, and the new one in, where the song starts
    /// again: 5 ms, so a chip at another level does not click.</summary>
    private const int JoinSamples = C64PlaybackEngine.SampleRate / 200;

    // Held while the tune goes over to its next C64, and while what goes along with it is changed.
    private readonly object _joining = new();
    private readonly bool[] _mutes;
    private ChipModel? _chip;
    private C64PlaybackEngine? _next, _before;
    private int _joinLeft, _asked;
    private bool _preparing, _cannot;
    private byte[] _old = [];
    private long _device;

    /// <param name="chip">The SID chip <paramref name="engine"/> was made to play on; null for the tune's own.</param>
    public C64Tune(C64PlaybackEngine engine, ChipModel? chip)
    {
        _passes = [new Pass(0, engine, 0, 0)];
        _chip = chip;
        _mutes = new bool[3 * engine.Chips];
        (_volume, _speed, _paused) = (engine.Volume, engine.Speed, engine.Paused);
        _limiter = TuneLoudness.Limiter(engine.WaveFormat.Channels, C64PlaybackEngine.SampleRate,
            TuneLoudness.SidGainDb + (engine.HasFm ? C64PlaybackEngine.FmHeadroomDb : 0));
    }

    private C64PlaybackEngine Engine => _passes[^1].Engine;

    public int Voices => _mutes.Length;
    public string? Failure => Engine.Failure;

    // Kept here and told to the C64 at each read: one set just as the song starts again is not lost.
    private volatile bool _paused;
    private volatile int _speed;
    private volatile float _volume;

    public bool Paused { get => _paused; set => _paused = value; }
    public int Speed { get => _speed; set => _speed = Math.Clamp(value, 1, C64PlaybackEngine.MaxSpeed); }
    public int PlayingSpeed => Engine.PlayingSpeed;
    public float Volume { get => _volume; set => _volume = Math.Clamp(value, 0f, 1f); }

    /// <summary>Whether it plays a digi - and once it has, each time through the song.</summary>
    public bool PlaysDigi => _digi |= Engine.PlaysDigi;

    private bool _digi;

    public WaveFormat WaveFormat => Engine.WaveFormat;

    /// <summary>The tune brought up to the loudness all .sid tunes play at - see <see cref="TuneLoudness"/>.</summary>
    private readonly PeakLimiter _limiter;
    private float[] _limited = [];

    public int Read(byte[] buffer, int offset, int count)
    {
        int frame = WaveFormat.BlockAlign, frames = count / frame;
        for (int done = 0; done < frames;)
        {
            int n = frames - done, speed = _speed;
            if (RestartAt is { } end && !_paused && Engine.Failure is null)
            {
                // To the song's end and no further; there, over to the C64 made ready for it - or on
                // with this one until that is.
                long left = end - Engine.TuneSample;
                if (left <= 0 && StartAgain())
                    left = end - Engine.TuneSample;
                if (left > 0)
                    n = (int)Math.Min(n, (left + speed - 1) / speed);
            }
            var engine = Engine;
            (engine.Paused, engine.Speed, engine.Volume) = (_paused, speed, _volume);
            engine.Read(buffer, offset + (done * frame), n * frame);
            Join(buffer.AsSpan(offset + (done * frame), n * frame), n);
            done += n;
            _device += n;
        }

        var samples = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(offset, frames * frame));
        if (_limited.Length < samples.Length)
            _limited = new float[samples.Length];
        var limited = _limited.AsSpan(0, samples.Length);
        for (int i = 0; i < samples.Length; i++)
            limited[i] = samples[i] * (1f / 32768);
        _limiter.Process(limited);
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)Math.Clamp(MathF.Round(limited[i] * 32768), short.MinValue, short.MaxValue);
        return frames * frame;
    }

    // ------------------------------------------------------------------ the song started again

    /// <summary><see cref="RestartAt"/>; below 0 for none.</summary>
    private long _restartAt = -1;

    public long? RestartAt
    {
        get => Volatile.Read(ref _restartAt) is >= 0 and var at ? at : null;
        set
        {
            Volatile.Write(ref _restartAt, value ?? -1);
            if (value is not null)
                Prepare();
        }
    }

    /// <summary>The C64 for the next time through the song made and its init run, off the caller's
    /// thread, if there is none yet.</summary>
    private void Prepare()
    {
        int asked;
        ChipModel? chip;
        lock (_joining)
        {
            if (_next is not null || _preparing || _cannot)
                return;
            _preparing = true;
            (asked, chip) = (_asked, _chip);
        }
        var (file, song) = (Engine.File, Engine.Song);
        Task.Run(() =>
        {
            C64PlaybackEngine? made = null;
            try
            {
                made = new C64PlaybackEngine(file, song, chip);
            }
            catch (Exception ex) when (ex is SidPlaybackException or InvalidOperationException or IOException or InvalidDataException)
            {
                // Not to be had: this one plays on, and the window starts the song again itself.
            }
            lock (_joining)
            {
                // Asked for before the chip was changed: made for the other one, and not wanted.
                if (asked != _asked)
                    return;
                (_next, _preparing, _cannot) = (made, false, made is null);
            }
        });
    }

    /// <summary>The song started again on the C64 made ready for it. False while there is none.</summary>
    private bool StartAgain()
    {
        lock (_joining)
        {
            if (_next is not { } next)
                return false;
            var last = _passes[^1];
            for (int voice = 0; voice < _mutes.Length; voice++)
                next.SetVoiceMuted(voice, _mutes[voice]);
            (_before, _next, _joinLeft) = (last.Engine, null, JoinSamples);
            _passes = [last, new Pass(last.Number + 1, next, _device, last.Tune + last.Engine.TuneSample)];
            return true;
        }
    }

    /// <summary>The time before, playing on a moment more, faded out under the start of the new one.</summary>
    private void Join(Span<byte> sound, int frames)
    {
        if (_before is not { } before)
            return;
        int n = Math.Min(frames, _joinLeft), channels = WaveFormat.Channels, bytes = n * WaveFormat.BlockAlign;
        if (_old.Length < bytes)
            _old = new byte[bytes];
        (before.Speed, before.Volume) = (_speed, _volume);
        before.Read(_old, 0, bytes);
        var into = MemoryMarshal.Cast<byte, short>(sound);
        var old = MemoryMarshal.Cast<byte, short>(_old.AsSpan(0, bytes));
        for (int i = 0; i < n * channels; i++)
        {
            float gone = (_joinLeft - (i / channels)) / (float)JoinSamples;
            into[i] = (short)MathF.Round((into[i] * (1 - gone)) + (old[i] * gone));
        }
        _joinLeft -= n;
        if (_joinLeft == 0)
            _before = null;
    }

    /// <summary>The time through the song the tune's sample <paramref name="at"/> is in.</summary>
    private Pass Of(long at)
    {
        var passes = _passes;
        return at >= passes[^1].Tune ? passes[^1] : passes[0];
    }

    public (int Restarts, long Sample) PassAt(long at)
    {
        var pass = Of(at);
        return (pass.Number, at - pass.Tune);
    }

    public long TuneSampleAt(long device)
    {
        var passes = _passes;
        var pass = device >= passes[^1].Device ? passes[^1] : passes[0];
        return pass.Tune + pass.Engine.TuneSampleAt(device - pass.Device);
    }

    // ------------------------------------------------------------------ what it plays

    public void SetVoiceMuted(int voice, bool muted)
    {
        lock (_joining)
        {
            if ((uint)voice < (uint)_mutes.Length)
                _mutes[voice] = muted;
            Engine.SetVoiceMuted(voice, muted);
        }
    }

    /// <summary>The tune heard on another SID chip from now on - see <see cref="C64PlaybackEngine.UseChip"/> -
    /// and each time it starts again.</summary>
    public void UseChip(ChipModel? chip)
    {
        lock (_joining)
        {
            _chip = chip;
            _asked++;
            (_next, _preparing) = (null, false);
            Engine.UseChip(chip);
        }
    }

    /// <summary>The C64's cycle at the song's sample <paramref name="sample"/>: the same each time through it.</summary>
    public long CycleAt(double sample) => Engine.CycleAt(sample);

    /// <summary>The line of a Sidplayer song's words sung at the tune's sample <paramref name="at"/>.</summary>
    public int FlagsBy(long at)
    {
        var pass = Of(at);
        return pass.Engine.FlagsBy(at - pass.Tune);
    }

    public (int Frequency, int Control, int Envelope) VoiceAt(int voice, long at)
    {
        var pass = Of(at);
        return pass.Engine.VoiceAt(voice, at - pass.Tune);
    }

    public double NoteOf(int frequency) => Engine.NoteOf(frequency);

    /// <summary>In place of a voice, the whole mix.</summary>
    private const int Mix = -1;

    public void CaptureVoiceScope(int voice, float[] destination, long endingAt) =>
        Capture(voice, destination, endingAt);

    public void CaptureMix(float[] destination, long endingAt) =>
        Capture(Mix, destination, endingAt);

    /// <summary>The window of sound ending at <paramref name="endingAt"/>: just after the song started
    /// again, the end of the time before and the start of this one, side by side as they are heard.</summary>
    private void Capture(int voice, float[] destination, long endingAt)
    {
        var passes = _passes;
        var pass = endingAt >= passes[^1].Tune ? passes[^1] : passes[0];
        long into = endingAt - pass.Tune;
        if (pass == passes[0] || into >= destination.Length)
        {
            Capture(pass.Engine, voice, destination, into);
            return;
        }
        var before = new float[destination.Length - (int)into];
        Capture(passes[0].Engine, voice, before, pass.Tune - passes[0].Tune);
        before.CopyTo(destination, 0);
        if (into > 0)
        {
            var now = new float[(int)into];
            Capture(pass.Engine, voice, now, into);
            now.CopyTo(destination, before.Length);
        }
    }

    private static void Capture(C64PlaybackEngine engine, int voice, float[] into, long endingAt)
    {
        if (voice == Mix)
            engine.CaptureMix(into, endingAt);
        else
            engine.CaptureVoiceScope(voice, into, endingAt);
    }
}

/// <summary>
/// A tracker module playing - ProTracker's, Scream Tracker's, FastTracker's or Impulse Tracker's:
/// its player's sound in stereo, and rings of the last
/// second and a half of each channel's sound and state, and of the order and row, to show what the
/// listener hears - the device plays a buffer behind what is made. A channel is said as a SID voice
/// is: its pitch as the frequency register that plays the same note, ProTracker's C-2 and a PC
/// tracker's middle C as C-4; its
/// volume as the envelope; sounding as the gate on - and, for a moment after a note is struck, off,
/// so a note struck again on a note is seen to start.
/// </summary>
internal sealed class ModuleTune : ITunePlayback
{
    public const int SampleRate = 44100;
    private const int RingSamples = 65536;
    private const int Chunk = 1024;
    private const float FastForwardVolume = 0.3f;

    /// <summary>Samples after a note is struck for which its gate is said to be off.</summary>
    private const int StrikeGap = 1100;

    /// <summary>The PAL C64's clock, for the frequency register that plays a note.</summary>
    private const double SidClock = 985248;

    private ITrackerPlayer _player;
    private readonly float[][] _scopes;
    private readonly int[][] _states;
    private readonly int[] _rows = new int[RingSamples];
    private readonly float[] _mix = new float[RingSamples];
    private readonly float[] _left = new float[Chunk * ModPlayer_MaxSpeed], _right = new float[Chunk * ModPlayer_MaxSpeed];
    private readonly float[][] _chunkScopes;
    private readonly int[][] _chunkStates;
    private readonly int[] _chunkRows = new int[Chunk * ModPlayer_MaxSpeed];
    private readonly object _lock = new();
    private long _written;
    private readonly List<(long Device, long Tune, int Rate)> _turns = [(0, 0, 1)];
    private long _device, _tuneSample;
    private float _applied = -1;

    /// <summary>The module brought up to the loudness its kind plays at - see <see cref="TuneLoudness"/>.</summary>
    private readonly PeakLimiter _limiter;
    private readonly float[] _limited = new float[Chunk * 2];

    private const int ModPlayer_MaxSpeed = 32;

    /// <summary>The player to go on with where the song starts again, made ready ahead; and the one it
    /// takes over from, its last sound let go of over <see cref="TailSamples"/>.</summary>
    private ITrackerPlayer? _next, _before;
    private bool _preparing;
    private int _tailLeft;
    private readonly bool[] _mutes;
    private readonly float[] _tailLeftSide = new float[TailSamples], _tailRightSide = new float[TailSamples];
    private const int TailSamples = SampleRate / 100;

    /// <summary>Where the song last started, and the time before: each time's number, and the tune's
    /// sample it started on.</summary>
    private volatile (int Number, long Tune)[] _passes = [(0, 0)];

    /// <summary><see cref="RestartAt"/>; below 0 for none.</summary>
    private long _restartAt = -1;

    public long? RestartAt
    {
        get => Volatile.Read(ref _restartAt) is >= 0 and var at ? at : null;
        set
        {
            Volatile.Write(ref _restartAt, value ?? -1);
            if (value is not null)
                Prepare();
        }
    }

    /// <summary>The next player made, off the caller's thread, if there is none yet.</summary>
    private void Prepare()
    {
        lock (_mutes)
        {
            if (_next is not null || _preparing)
                return;
            _preparing = true;
        }
        Task.Run(() =>
        {
            var made = Module.CreatePlayer(SampleRate);
            lock (_mutes)
                (_next, _preparing) = (made, false);
        });
    }

    /// <summary>The song started again: the player made ready takes over. False while there is none.</summary>
    private bool StartAgain()
    {
        lock (_mutes)
        {
            if (_next is not { } next)
                return false;
            next.StereoSeparation = _player.StereoSeparation;
            for (int voice = 0; voice < _mutes.Length; voice++)
                next.SetMuted(voice, _mutes[voice]);
            (_before, _player, _next, _tailLeft) = (_player, next, null, TailSamples);
        }
        var last = _passes[^1];
        _passes = [last, (last.Number + 1, _written)];
        return true;
    }

    /// <summary>What the player before still sounded let go of under the new one's first samples, so
    /// a note cut short does not click.</summary>
    private void AddTail(int made)
    {
        if (_before is not { } before)
            return;
        int n = Math.Min(made, _tailLeft);
        Span<float> left = _tailLeftSide.AsSpan(0, n), right = _tailRightSide.AsSpan(0, n);
        before.Render(left, right);
        for (int i = 0; i < n; i++)
        {
            float gain = (_tailLeft - i) / (float)TailSamples;
            _left[i] += left[i] * gain;
            _right[i] += right[i] * gain;
        }
        _tailLeft -= n;
        if (_tailLeft == 0)
            _before = null;
    }

    public (int Restarts, long Sample) PassAt(long at)
    {
        var passes = _passes;
        var pass = at >= passes[^1].Tune ? passes[^1] : passes[0];
        return (pass.Number, at - pass.Tune);
    }

    public ModuleTune(ITrackerModule module)
    {
        Module = module;
        _player = module.CreatePlayer(SampleRate);
        _limiter = TuneLoudness.Limiter(2, SampleRate, TuneLoudness.ModuleGainDb(module));
        int channels = module.Channels;
        _mutes = new bool[channels];
        _scopes = new float[channels][];
        _states = new int[channels][];
        _chunkScopes = new float[channels][];
        _chunkStates = new int[channels][];
        for (int c = 0; c < channels; c++)
        {
            _scopes[c] = new float[RingSamples];
            _states[c] = new int[RingSamples];
            _chunkScopes[c] = new float[Chunk * ModPlayer_MaxSpeed];
            _chunkStates[c] = new int[Chunk * ModPlayer_MaxSpeed];
        }
    }

    public ITrackerModule Module { get; }

    /// <summary>The module played on, unheard, to sample <paramref name="target"/> - for a jump: every
    /// voice moved through its sample as if heard, so what sounds from there is what would have. Its
    /// samples, rows and scopes count on from there.</summary>
    public void SkipTo(long target, CancellationToken cancel = default)
    {
        if (target <= 0)
            return;
        // A second at a time, so a jump asked again can stop this one.
        for (long left = target; left > 0 && !_player.Stopped;)
        {
            cancel.ThrowIfCancellationRequested();
            long n = Math.Min(SampleRate, left);
            _player.Skip(n);
            left -= n;
        }
        lock (_turns)
        {
            _turns.Clear();
            _turns.Add((0, target, 1));
            _device = 0;
            _tuneSample = target;
        }
        lock (_lock)
            _written = target;
    }

    public int Voices => Module.Channels;
    public string? Failure => null;
    public bool Paused { get; set; }

    public int Speed
    {
        get => _speed;
        set => _speed = Math.Clamp(value, 1, ModPlayer_MaxSpeed);
    }

    private volatile int _speed = 1;

    public int PlayingSpeed => _playing;

    private volatile int _playing;

    public float Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(value, 0f, 1f);
    }

    private volatile float _volume = 1f;

    public bool PlaysDigi => false;

    public WaveFormat WaveFormat { get; } = new(SampleRate, 16, 2);

    /// <summary>The order position and row heard at the tune's sample <paramref name="at"/>.</summary>
    public (int Order, int Row) RowAt(long at)
    {
        var (order, row, _) = PlaceAt(at);
        return (order, row);
    }

    /// <summary>The order position and row heard at the tune's sample <paramref name="at"/>, and
    /// how far into that row, 0-1.</summary>
    public (int Order, int Row, double Into) PlaceAt(long at)
    {
        lock (_lock)
        {
            if (_written == 0)
                return (0, 0, 0);
            return TrackerModules.UnpackRow(_rows[(int)(Math.Clamp(at, Math.Max(0, _written - RingSamples), _written - 1) % RingSamples)]);
        }
    }

    /// <summary>Left and right apart, 0 mono to 1 as the Amiga plays them - heard from the next
    /// few milliseconds rendered.</summary>
    public double StereoWidth
    {
        get => _player.StereoSeparation;
        set => _player.StereoSeparation = Math.Clamp(value, 0, 1);
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        int frames = count / 4;
        int rate = Paused ? 0 : _speed;
        _playing = rate;
        lock (_turns)
        {
            if (_turns[^1].Rate != rate)
                _turns.Add((_device, _tuneSample, rate));
            if (_turns.Count > 256)
                _turns.RemoveRange(0, _turns.Count - 256);
            _device += frames;
            _tuneSample += (long)frames * rate;
        }

        var output = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(offset, frames * 4));
        if (rate == 0)
        {
            output.Clear();
            return frames * 4;
        }

        float volume = _volume, gain = _applied < 0 ? volume : _applied;
        float step = (volume - gain) / Math.Max(1, frames);
        for (int done = 0; done < frames;)
        {
            int n = Math.Min(Chunk, frames - done);
            if (RestartAt is { } end)
            {
                // To the song's end and no further; there, on with the player made ready for it - or on
                // with this one until that is.
                long left = end - (_written - _passes[^1].Tune);
                if (left <= 0 && StartAgain())
                    left = end;
                if (left > 0)
                    n = (int)Math.Min(n, (left + rate - 1) / rate);
            }
            int made = n * rate;
            _player.Render(_left.AsSpan(0, made), _right.AsSpan(0, made), _chunkScopes, _chunkStates, _chunkRows);
            AddTail(made);
            Capture(made);
            for (int i = 0; i < n; i++)
            {
                float l = 0, r = 0;
                for (int j = 0; j < rate; j++)
                {
                    l += _left[i * rate + j];
                    r += _right[i * rate + j];
                }
                float scale = rate == 1 ? 1 : FastForwardVolume / rate;
                gain += step;
                // Not clipped here: the limiter takes what goes over.
                _limited[i * 2] = l * scale * gain * (30000f / 32768);
                _limited[i * 2 + 1] = r * scale * gain * (30000f / 32768);
            }
            _limiter.Process(_limited.AsSpan(0, n * 2));
            for (int i = 0; i < n * 2; i++)
                output[done * 2 + i] = (short)Math.Clamp(MathF.Round(_limited[i] * 32768), short.MinValue, short.MaxValue);
            done += n;
        }
        _applied = volume;
        return frames * 4;
    }

    private void Capture(int made)
    {
        lock (_lock)
        {
            // Into the rings a block at a time - in two where a ring wraps.
            for (int done = 0; done < made;)
            {
                int at = (int)((_written + done) % RingSamples);
                int n = Math.Min(made - done, RingSamples - at);
                for (int c = 0; c < _scopes.Length; c++)
                {
                    Array.Copy(_chunkScopes[c], done, _scopes[c], at, n);
                    Array.Copy(_chunkStates[c], done, _states[c], at, n);
                }
                Array.Copy(_chunkRows, done, _rows, at, n);
                for (int i = 0; i < n; i++)
                    _mix[at + i] = (_left[done + i] + _right[done + i]) * 0.5f;
                done += n;
            }
            _written += made;
        }
    }

    public long TuneSampleAt(long device)
    {
        lock (_turns)
        {
            // Searched by hand: a lambda would capture the device and be made anew each frame.
            int at = _turns.Count - 1;
            while (at > 0 && _turns[at].Device > device)
                at--;
            var (from, tune, rate) = _turns[Math.Max(0, at)];
            return tune + Math.Max(0, device - from) * rate;
        }
    }

    public void SetVoiceMuted(int voice, bool muted)
    {
        lock (_mutes)
        {
            if ((uint)voice < (uint)_mutes.Length)
                _mutes[voice] = muted;
            _player.SetMuted(voice, muted);
        }
    }

    public (int Frequency, int Control, int Envelope) VoiceAt(int voice, long at)
    {
        lock (_lock)
        {
            if (_written == 0 || voice >= _states.Length)
                return default;
            long sample = Math.Clamp(at, Math.Max(0, _written - RingSamples), _written - 1);
            var state = TrackerModules.Unpack(_states[voice][(int)(sample % RingSamples)]);
            bool struck = false;
            for (long s = sample; s > sample - StrikeGap && s >= Math.Max(0, _written - RingSamples) && !struck; s -= 64)
                struck = TrackerModules.Struck(_states[voice][(int)(s % RingSamples)]);
            int envelope = state.Sounding ? state.Volume * 255 / 64 : 0;
            int control = 0x40 | (state.Sounding && !struck ? 1 : 0);
            return (state.Sounding || state.Note > 0 ? FrequencyOf(state.Note) : 0, control, envelope);
        }
    }

    /// <summary>The sample a channel is sounding at the tune's sample <paramref name="at"/>; 0 for none.</summary>
    public int SampleAt(int channel, long at)
    {
        lock (_lock)
        {
            if (_written == 0 || channel >= _states.Length)
                return 0;
            var state = TrackerModules.Unpack(_states[channel][(int)(Math.Clamp(at, Math.Max(0, _written - RingSamples), _written - 1) % RingSamples)]);
            return state.Sounding ? state.Sample : 0;
        }
    }

    /// <summary>The SID frequency register playing a note - in semitones, C-4 as 48.</summary>
    private static int FrequencyOf(double note)
    {
        if (note <= 0)
            return 0;
        double hertz = 16.3516 * Math.Pow(2, note / 12);
        return (int)Math.Clamp(Math.Round(hertz * 16777216 / SidClock), 1, 65535);
    }

    public double NoteOf(int frequency) =>
        frequency <= 0 ? double.NaN : 12 * Math.Log2(frequency * SidClock / 16777216.0 / 16.3516);

    public void CaptureVoiceScope(int voice, float[] destination, long endingAt) =>
        CaptureRing(voice < _scopes.Length ? _scopes[voice] : _mix, destination, endingAt);

    public void CaptureMix(float[] destination, long endingAt) => CaptureRing(_mix, destination, endingAt);

    private void CaptureRing(float[] source, float[] destination, long endingAt)
    {
        int length = destination.Length;
        lock (_lock)
        {
            long end = Math.Min(endingAt, _written);
            end = Math.Max(end, Math.Min(_written, length));
            end = Math.Max(end, _written - RingSamples + length);
            long start = end - length;
            if (start < 0)
            {
                Array.Clear(destination);
                return;
            }
            int from = (int)(start % RingSamples);
            int first = Math.Min(length, RingSamples - from);
            Array.Copy(source, from, destination, 0, first);
            if (first < length)
                Array.Copy(source, 0, destination, first, length - first);
        }
    }
}
