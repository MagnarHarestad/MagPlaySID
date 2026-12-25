using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using MagPlay.Audio;
using NAudio.Wave;

namespace MagPlaySid.Player;

/// <summary>A tune that can say every note sounding at once, for the piano: a recording's notes as
/// heard. Keys are the piano's: C-0 as 0.</summary>
internal interface IPolyphonicTune
{
    /// <summary>The keys sounding at the tune's sample <paramref name="at"/> and how strongly, 0-1,
    /// into <paramref name="keys"/>; how many.</summary>
    int KeysAt(long at, Span<(int Key, float Strength)> keys);
}

/// <summary>
/// A recording playing - WAV, FLAC or MP3 - as the window sees a tune: its sound read a few seconds
/// ahead on a thread of its own, so a slow disk or a file still coming down from the cloud never
/// keeps the sound card waiting; made 44.1 kHz stereo whatever it was; and the last second and a
/// half of each side and the mix kept, for the scopes. Its two voices are the left and the right.
/// The notes heard in it - given as the transcription finds them - say what the piano lights and
/// what the meters dance to: the highest note sounding as the first voice, the lowest as the second.
/// Played again, its reader goes from its last sample straight to its first, as if one followed the
/// other in the file.
/// </summary>
internal sealed class AudioTune : ITunePlayback, IPolyphonicTune, IDisposable
{
    public const int SampleRate = 44100;
    private const int Ahead = 1 << 18;
    private const int RingSamples = 65536;
    private const float FastForwardVolume = 0.3f;
    private const double SidClock = 985248;

    /// <summary>Seconds after a note starts for which its voice's gate is said to be off, so a
    /// note struck again is seen to start.</summary>
    private const double StrikeGap = 0.025;

    private readonly string _path;
    private readonly Thread _reader;
    private volatile bool _stopping;
    private readonly AutoResetEvent _wanted = new(false);

    // Read ahead: stereo frames, written by the reader thread and taken by the device's.
    private readonly float[] _ahead = new float[Ahead * 2];
    private long _aheadWritten, _aheadTaken;
    private volatile bool _ended;
    private volatile string? _failure;

    /// <summary><see cref="RestartAt"/>; below 0 for none.</summary>
    private long _restartAt = -1;
    private readonly AutoResetEvent _asked = new(false);

    /// <summary>The times the reader has started the recording again, not yet come to by the device: the
    /// sample read ahead each starts at, and the decoder it is read from.</summary>
    private readonly ConcurrentQueue<(long Taken, AudioDecoder Decoder)> _starts = new();

    /// <summary>The time through the recording the device is at, last, and the one before: each one's
    /// number, the tune's sample it started on, and its decoder.</summary>
    private volatile (int Number, long Tune, AudioDecoder Decoder)[] _passes;

    /// <summary>The films opened, one for each time through: the oldest is let go of when long over.</summary>
    private readonly List<IDisposable> _films = [];

    // What was heard, for the scopes and the clock.
    private readonly object _lock = new();
    private readonly float[] _left = new float[RingSamples], _right = new float[RingSamples], _mix = new float[RingSamples];
    private long _written;
    private readonly List<(long Device, long Tune, int Rate)> _turns = [(0, 0, 1)];
    private long _device, _tuneSample;
    // The gain the last buffer ended on: from silence at the start, so the first sound fades in.
    private float _applied;
    private readonly bool[] _muted = new bool[2];

    // The notes heard, in order of their start, and the longest of them - how far back to look.
    private IReadOnlyList<HeardNote> _notes = [];
    private double _longest;

    /// <param name="path">The recording, opened here and again by the reader.</param>
    /// <param name="start">Where it starts, in samples at <see cref="SampleRate"/>: past 0 for a jump.</param>
    public AudioTune(string path, AudioDecoder decoder, long start = 0)
    {
        _path = path;
        if (start > 0)
        {
            decoder.Skip((long)Math.Round(start * (double)decoder.SampleRate / SampleRate));
            _turns[0] = (0, start, 1);
            _tuneSample = _written = start;
        }
        _passes = [(0, 0, decoder)];
        if (decoder is MagPlaySid.Video.VideoDecoder)
            _films.Add(decoder);
        SourceRate = decoder.SampleRate;
        SourceChannels = decoder.Channels;
        Duration = decoder.Duration;
        Description = decoder.Description;
        _reader = new Thread(() => ReadAhead(decoder, start)) { IsBackground = true, Name = "Recording read-ahead", Priority = ThreadPriority.AboveNormal };
        _reader.Start();
        // A moment of it ready before the device asks - a quarter second - but not waited for long:
        // this is the window's thread, and a file still coming off iCloud held it two seconds. Read
        // late, it is silent and stands still till it is read.
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (Interlocked.Read(ref _aheadWritten) < SampleRate / 4 && !_ended && waited.ElapsedMilliseconds < 100)
            Thread.Sleep(2);
    }

    /// <summary>The recording's samples the device has taken so far: how much of it has been heard.</summary>
    public long Taken => Volatile.Read(ref _aheadTaken);

    public int SourceRate { get; }
    public int SourceChannels { get; }
    public TimeSpan? Duration { get; }
    public string Description { get; }

    public int Voices => 2;
    public string? Failure => _failure;
    /// <summary>What the sound the device is at is read from.</summary>
    private AudioDecoder Decoder => _passes[^1].Decoder;

    /// <summary>The film whose picture goes with the tune's sample <paramref name="at"/>; null for a
    /// recording that is none.</summary>
    public MagPlaySid.Video.VideoDecoder? FilmAt(long at) => Of(at).Decoder as MagPlaySid.Video.VideoDecoder;

    private (int Number, long Tune, AudioDecoder Decoder) Of(long at)
    {
        var passes = _passes;
        return at >= passes[^1].Tune ? passes[^1] : passes[0];
    }

    public (int Restarts, long Sample) PassAt(long at)
    {
        var pass = Of(at);
        return (pass.Number, at - pass.Tune);
    }

    public long? RestartAt
    {
        get => Volatile.Read(ref _restartAt) is >= 0 and var at ? at : null;
        set
        {
            if (Interlocked.Exchange(ref _restartAt, value ?? -1) != (value ?? -1))
                _asked.Set();
        }
    }

    /// <summary>Paused or going on - its decoder told, so a film's picture stops with its sound.</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value)
                return;
            _paused = value;
            Decoder.SetPaused(value);
        }
    }

    private volatile bool _paused;

    public int Speed
    {
        get => _speed;
        set => _speed = Math.Clamp(value, 1, 32);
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

    /// <summary>The notes heard so far, in order of their start: given again as more are heard.</summary>
    public void SetNotes(IReadOnlyList<HeardNote> notes)
    {
        double longest = 0;
        foreach (var note in notes)
            longest = Math.Max(longest, note.End - note.Start);
        (_notes, _longest) = (notes, longest);
    }

    // ------------------------------------------------------------------ reading ahead

    /// <param name="made">Where in the recording it starts, in samples at <see cref="SampleRate"/>.</param>
    private void ReadAhead(AudioDecoder decoder, long made)
    {
        AudioDecoder? open = decoder;
        try
        {
            int channels = decoder.Channels;
            var resampler = new Resampler(decoder.SampleRate, SampleRate, 2);
            var read = new float[4096 * channels];
            var stereo = new float[4096 * 2];
            var output = new float[16384];
            // A steady offset taken out: some recordings' silence sits well off zero, and the step
            // from the stream's true silence to it clicks in the speakers as a tune starts, stops and
            // ends. A high-pass at 5 Hz, far below anything heard, started from the first sample so
            // the start itself is silent. It and the resampler go on over the join where the recording
            // starts again, so one that is made to go round does, with nothing to hear.
            float keep = 1 - (2 * MathF.PI * 5 / decoder.SampleRate);
            float inL = 0, inR = 0, outL = 0, outR = 0;
            bool first = true;
            while (!_stopping)
            {
                // Its end: the file's, or before it where it is to start again sooner.
                long end = RestartAt ?? ITunePlayback.AtItsEnd;
                int got = made < end && open is not null ? open.Read(read) : 0;
                if (got > 0)
                {
                    int frames = got / channels;
                    for (int i = 0; i < frames; i++)
                    {
                        // Mono to both sides; more than two channels, the first two.
                        float l = read[i * channels], r = channels > 1 ? read[(i * channels) + 1] : l;
                        if (first)
                            (inL, inR, first) = (l, r, false);
                        outL = l - inL + (keep * outL);
                        outR = r - inR + (keep * outR);
                        (inL, inR) = (l, r);
                        stereo[2 * i] = outL;
                        stereo[(2 * i) + 1] = outR;
                    }
                    int count = (int)Math.Min(resampler.Process(stereo.AsSpan(0, frames * 2), ref output) / 2, end - made);
                    Put(output.AsSpan(0, count * 2));
                    made += count;
                    continue;
                }

                // The file let go of; a film kept, its picture still being shown while the last of its
                // sound, read ahead, plays.
                if (open is not MagPlaySid.Video.VideoDecoder)
                    open?.Dispose();
                open = null;
                if (made <= 0 || !WaitToStartAgain(resampler, ref output))
                    break;
                // Set to be longer than it is: silence to there.
                if (RestartAt is { } longer and not ITunePlayback.AtItsEnd && made < longer)
                {
                    int silent = (int)Math.Min(4096, longer - made);
                    Array.Clear(output, 0, silent * 2);
                    Put(output.AsSpan(0, silent * 2));
                    made += silent;
                    continue;
                }
                open = MagPlaySid.Video.Films.Open(_path);
                if (open is MagPlaySid.Video.VideoDecoder)
                    KeepFilm(open);
                _starts.Enqueue((Interlocked.Read(ref _aheadWritten), open));
                _ended = false;
                made = 0;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException
                                       or IndexOutOfRangeException or ArgumentException or NotSupportedException)
        {
            _failure = $"The recording cannot be read on: {ex.Message}";
        }
        finally
        {
            if (open is not MagPlaySid.Video.VideoDecoder || _stopping)
                open?.Dispose();
            _ended = true;
        }
    }

    /// <summary>The recording read to its end: waited here until it is to start again, the last of its
    /// sound given out when it is nearly come to and it is not. False when the tune is let go of.</summary>
    private bool WaitToStartAgain(Resampler resampler, ref float[] output)
    {
        while (!_stopping)
        {
            if (RestartAt is not null)
                return true;
            if (!_ended && Interlocked.Read(ref _aheadWritten) - Interlocked.Read(ref _aheadTaken) < SampleRate / 4)
            {
                int last = resampler.Flush(ref output);
                Put(output.AsSpan(0, last));
                _ended = true;
            }
            _asked.WaitOne(50);
        }
        return false;
    }

    /// <summary>A film opened for another time through kept till the tune is let go of - or, those that
    /// play on and on, till a few times later.</summary>
    private void KeepFilm(AudioDecoder film)
    {
        lock (_films)
        {
            _films.Add(film);
            int over = _films.Count - _starts.Count - 4;
            if (over > 0)
            {
                foreach (var old in _films.Take(over))
                    old.Dispose();
                _films.RemoveRange(0, over);
            }
        }
    }

    /// <summary>Stereo samples into the read-ahead, waiting while it is full.</summary>
    private void Put(ReadOnlySpan<float> samples)
    {
        int frames = samples.Length / 2, at = 0;
        while (at < frames && !_stopping)
        {
            long free = Ahead - (Interlocked.Read(ref _aheadWritten) - Interlocked.Read(ref _aheadTaken));
            if (free <= 0)
            {
                _wanted.WaitOne(50);
                continue;
            }
            int take = (int)Math.Min(free, frames - at);
            long written = Interlocked.Read(ref _aheadWritten);
            for (int i = 0; i < take; i++)
            {
                int slot = (int)((written + i) % Ahead) * 2;
                _ahead[slot] = samples[(at + i) * 2];
                _ahead[slot + 1] = samples[((at + i) * 2) + 1];
            }
            Interlocked.Add(ref _aheadWritten, take);
            at += take;
        }
    }

    // ------------------------------------------------------------------ the device's side

    public int Read(byte[] buffer, int offset, int count)
    {
        int frames = count / 4;
        int was = _playing;
        int rate = Paused ? 0 : _speed;
        _playing = rate;
        // Paused while sounding: this one buffer plays on at the speed it had, faded to silence, as
        // a sound stopped dead mid-wave clicks. Started again, it fades in from silence.
        bool fading = rate == 0 && was != 0;
        if (fading)
            rate = was;
        var output = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(offset, frames * 4));
        if (rate == 0)
        {
            Turn(rate);
            lock (_turns)
                _device += frames;
            output.Clear();
            _applied = 0;
            return frames * 4;
        }

        float volume = fading ? 0 : _volume, gain = _applied < 0 ? volume : _applied;
        float step = (volume - gain) / Math.Max(1, frames);
        float scale = rate == 1 ? 1 : FastForwardVolume / rate;
        Turn(rate);
        lock (_lock)
        {
            for (int i = 0; i < frames; i++)
            {
                bool held = AtNextStart();
                long available = Interlocked.Read(ref _aheadWritten) - _aheadTaken;
                if (available < rate && !_ended && !held)
                {
                    // Not read in time: silence, and the tune stands still until it is.
                    output[(i * 2)..].Clear();
                    lock (_turns)
                    {
                        _device += i;
                        _tuneSample += (long)i * rate;
                        _turns.Add((_device, _tuneSample, 0));
                        _device += frames - i;
                    }
                    _wanted.Set();
                    _applied = gain;
                    return frames * 4;
                }
                float l = 0, r = 0;
                for (int j = 0; j < rate; j++)
                {
                    float sl = 0, sr = 0;
                    if (j > 0)
                        held = AtNextStart();
                    if (!held && _aheadTaken < Interlocked.Read(ref _aheadWritten))
                    {
                        int slot = (int)(_aheadTaken % Ahead) * 2;
                        sl = _ahead[slot];
                        sr = _ahead[slot + 1];
                        _aheadTaken++;
                    }
                    int at = (int)(_written % RingSamples);
                    _left[at] = sl;
                    _right[at] = sr;
                    _mix[at] = (sl + sr) * 0.5f;
                    _written++;
                    l += sl;
                    r += sr;
                }
                gain += step;
                float lv = _muted[0] ? 0 : l * scale * gain, rv = _muted[1] ? 0 : r * scale * gain;
                output[i * 2] = (short)Math.Clamp(lv * 32767, short.MinValue, short.MaxValue);
                output[(i * 2) + 1] = (short)Math.Clamp(rv * 32767, short.MinValue, short.MaxValue);
            }
        }
        lock (_turns)
        {
            _device += frames;
            _tuneSample += (long)frames * rate;
        }
        _wanted.Set();
        _applied = volume;
        return frames * 4;
    }

    /// <summary>Come to where the recording starts again: gone on to if it is still to be, and noted;
    /// true when it is not, and what was read ahead of it is not to be heard.</summary>
    private bool AtNextStart()
    {
        if (_starts.IsEmpty || !_starts.TryPeek(out var start) || start.Taken != _aheadTaken)
            return false;
        if (Volatile.Read(ref _restartAt) < 0)
            return true;
        _starts.TryDequeue(out _);
        var last = _passes[^1];
        _passes = [last, (last.Number + 1, _written, start.Decoder)];
        return false;
    }

    private void Turn(int rate)
    {
        lock (_turns)
        {
            if (_turns[^1].Rate != rate)
                _turns.Add((_device, _tuneSample, rate));
            if (_turns.Count > 256)
                _turns.RemoveRange(0, _turns.Count - 256);
        }
    }

    public long TuneSampleAt(long device)
    {
        lock (_turns)
        {
            int at = _turns.Count - 1;
            while (at > 0 && _turns[at].Device > device)
                at--;
            var (from, tune, rate) = _turns[at];
            return tune + (Math.Max(0, device - from) * rate);
        }
    }

    public void SetVoiceMuted(int voice, bool muted)
    {
        if ((uint)voice < 2)
            _muted[voice] = muted;
    }

    public void CaptureVoiceScope(int voice, float[] destination, long endingAt) =>
        CaptureRing(voice == 0 ? _left : voice == 1 ? _right : _mix, destination, endingAt);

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

    // ------------------------------------------------------------------ the notes

    /// <summary>The notes sounding at <paramref name="seconds"/>, into <paramref name="into"/>; how many.</summary>
    public int NotesAt(double seconds, Span<HeardNote> into)
    {
        var notes = _notes;
        double longest = _longest;
        // The last note starting by then, and back from it as far as the longest note reaches.
        int low = 0, high = notes.Count - 1, last = -1;
        while (low <= high)
        {
            int mid = (low + high) / 2;
            if (notes[mid].Start <= seconds)
            {
                last = mid;
                low = mid + 1;
            }
            else
                high = mid - 1;
        }
        int count = 0;
        for (int i = last; i >= 0 && count < into.Length; i--)
        {
            var note = notes[i];
            if (note.Start < seconds - longest - 0.001)
                break;
            if (note.End > seconds)
                into[count++] = note;
        }
        return count;
    }

    public int KeysAt(long at, Span<(int Key, float Strength)> keys)
    {
        Span<HeardNote> sounding = stackalloc HeardNote[32];
        int count = NotesAt(PassAt(at).Sample / (double)SampleRate, sounding);
        int n = 0;
        for (int i = 0; i < count && n < keys.Length; i++)
            keys[n++] = (sounding[i].Pitch - 12, 0.35f + (0.65f * sounding[i].Strength));
        return n;
    }

    /// <summary>The first voice the highest note sounding, the second the lowest - as a SID voice
    /// says it, so the meters that dance to notes dance to these.</summary>
    public (int Frequency, int Control, int Envelope) VoiceAt(int voice, long at)
    {
        double seconds = PassAt(at).Sample / (double)SampleRate;
        Span<HeardNote> sounding = stackalloc HeardNote[32];
        int count = NotesAt(seconds, sounding);
        if (count == 0)
            return default;
        var chosen = sounding[0];
        for (int i = 1; i < count; i++)
            if (voice == 0 ? sounding[i].Pitch > chosen.Pitch : sounding[i].Pitch < chosen.Pitch)
                chosen = sounding[i];
        bool struck = seconds - chosen.Start < StrikeGap;
        int envelope = (int)(90 + (165 * chosen.Strength));
        return (FrequencyOf(chosen.Pitch - 12), 0x40 | (struck ? 0 : 1), envelope);
    }

    /// <summary>The SID frequency register that plays the piano's key, C-0 as 0.</summary>
    private static int FrequencyOf(int key)
    {
        double hertz = 16.3516 * Math.Pow(2, key / 12.0);
        return (int)Math.Clamp(Math.Round(hertz * 16777216 / SidClock), 1, 65535);
    }

    public double NoteOf(int frequency) =>
        frequency <= 0 ? double.NaN : 12 * Math.Log2(frequency * SidClock / 16777216.0 / 16.3516);

    public void Dispose()
    {
        _stopping = true;
        _wanted.Set();
        _asked.Set();
        _reader.Join(1000);
        _wanted.Dispose();
        _asked.Dispose();
        lock (_films)
            foreach (var film in _films)
                film.Dispose();
    }
}
