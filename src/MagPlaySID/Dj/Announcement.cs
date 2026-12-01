using System.Runtime.InteropServices;
using MagPlaySid.Player;
using MagSid.Playback;
using NAudio.Wave;

namespace MagPlaySid.Dj;

/// <summary>How loud the DJ speaks beside the music.</summary>
internal enum VoiceLevel
{
    Normal,
    Loud,
    Quiet,
}

/// <summary>
/// A tune introduced: the DJ's line first, then the tune from its first sample. With the crossfade on,
/// the tune before goes on under the voice, turned down and fading out, as a radio DJ talks over the
/// end of a record; without it, the voice is said in silence. Paused while the voice speaks, the voice
/// waits too, and the tune before goes. The tune's clock counts from where the tune begins:
/// <see cref="Held"/> is how much of the stream came before it.
/// </summary>
internal sealed class Announcement : IWaveProvider, IDisposable
{
    private readonly object _lock = new();
    private readonly IWaveProvider _voice;
    private readonly ITunePlayback _to;
    private readonly int _lead, _voiceFrames;
    private readonly float _duck;
    private readonly StereoReader _reader = new();
    private IWaveProvider? _from;
    private long _done, _held;
    private byte[] _voiceBytes = [], _oldBytes = [];

    /// <param name="voice">The line, as 16-bit stereo at the tune's rate, <paramref name="voiceFrames"/> long.</param>
    /// <param name="from">The tune before, to talk over; null for none.</param>
    /// <param name="duck">How loud the tune before is under the voice.</param>
    public Announcement(IWaveProvider voice, int voiceFrames, ITunePlayback to, IWaveProvider? from, float duck)
    {
        _voice = voice;
        _voiceFrames = voiceFrames;
        _to = to;
        _from = from;
        _duck = duck;
        int rate = to.WaveFormat.SampleRate;
        WaveFormat = new WaveFormat(rate, 16, 2);
        // A moment before the voice - longer over a tune, which is turned down first - and after it.
        _lead = (int)((from is null ? 0.25 : 0.5) * rate);
        IntroFrames = _lead + voiceFrames + (int)(0.45 * rate);
    }

    public WaveFormat WaveFormat { get; }

    /// <summary>Whether <paramref name="to"/> can be introduced: a sound the stream and the mix can take.</summary>
    public static bool CanIntroduce(IWaveProvider to) => Crossfade.Plain(to.WaveFormat);

    /// <summary>How long the introduction is, in frames, before the tune starts.</summary>
    public int IntroFrames { get; }

    /// <summary>The frames played before the tune: the introduction, and any silence paused in it.</summary>
    public long Held => Interlocked.Read(ref _held);

    /// <summary>Whether the voice, or the moment around it, still sounds.</summary>
    public bool Introducing
    {
        get
        {
            lock (_lock)
                return _done < IntroFrames;
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        int frames = count / 4;
        var into = buffer.AsSpan(offset, frames * 4);
        int at = 0;
        lock (_lock)
        {
            while (at < frames && _done < IntroFrames)
            {
                if (_to.Paused)
                {
                    // Paused while the voice speaks: it waits, in silence, and the tune before goes.
                    LetGo();
                    into[(at * 4)..].Clear();
                    Interlocked.Add(ref _held, frames - at);
                    return frames * 4;
                }
                int n = (int)Math.Min(frames - at, IntroFrames - _done);
                Introduce(into.Slice(at * 4, n * 4), n);
                _done += n;
                Interlocked.Add(ref _held, n);
                at += n;
            }
            if (_done >= IntroFrames)
                LetGo();
        }
        if (at < frames)
        {
            int read = _reader.Read(_to, into[(at * 4)..], frames - at);
            into[((at * 4) + read)..].Clear();
        }
        return frames * 4;
    }

    /// <summary><paramref name="n"/> frames of the introduction from where it is: the voice, over the
    /// tune before turned down and fading.</summary>
    private void Introduce(Span<byte> into, int n)
    {
        into.Clear();
        var mix = MemoryMarshal.Cast<byte, short>(into);

        // The voice, from the lead on.
        long voiceAt = Math.Max(_done, _lead);
        long voiceEnd = Math.Min(_done + n, _lead + _voiceFrames);
        if (voiceEnd > voiceAt)
        {
            int frames = (int)(voiceEnd - voiceAt);
            if (_voiceBytes.Length < frames * 4)
                _voiceBytes = new byte[frames * 4];
            int got = _voice.Read(_voiceBytes, 0, frames * 4) / 4;
            var said = MemoryMarshal.Cast<byte, short>(_voiceBytes.AsSpan(0, got * 4));
            said.CopyTo(mix[((int)(voiceAt - _done) * 2)..]);
        }

        if (_from is not { } from)
            return;
        if (_oldBytes.Length < n * 4)
            _oldBytes = new byte[n * 4];
        int had = _reader.Read(from, _oldBytes.AsSpan(0, n * 4), n) / 4;
        var old = MemoryMarshal.Cast<byte, short>(_oldBytes.AsSpan(0, had * 4));
        for (int i = 0; i < had; i++)
        {
            long f = _done + i;
            // Down to the duck over the lead, and out altogether by the end, a quarter-cosine.
            float down = f >= _lead ? _duck : 1 - ((1 - _duck) * f / _lead);
            float gain = down * (float)Math.Cos(Math.PI / 2 * f / IntroFrames);
            for (int side = 0; side < 2; side++)
            {
                int k = (2 * i) + side;
                mix[k] = (short)Math.Clamp(MathF.Round(mix[k] + (old[k] * gain)), short.MinValue, short.MaxValue);
            }
        }
    }

    private void LetGo()
    {
        var from = _from;
        _from = null;
        (from as IDisposable)?.Dispose();
    }

    /// <summary>The tune before let go of, if it still sounds; the tune is the window's to close.</summary>
    public void Dispose()
    {
        lock (_lock)
            LetGo();
    }
}

/// <summary>A tune's turn on the stream with an <see cref="Announcement"/> before it: its samples
/// counted from where the tune begins, as the tune's clock and meters count them.</summary>
internal sealed class AnnouncedOutput(IAudioOutput output, Announcement announcement) : IAudioOutput
{
    public void Play() => output.Play();

    public void Pause() => output.Pause();

    public void Stop() => output.Stop();

    public bool IsPlaying => output.IsPlaying;

    public long SamplesPlayed => Math.Max(0, output.SamplesPlayed - announcement.Held);

    public event Action<Exception?>? Stopped
    {
        add => output.Stopped += value;
        remove => output.Stopped -= value;
    }

    public void Dispose() => output.Dispose();
}
