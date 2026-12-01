using System.Runtime.InteropServices;
using NAudio.Wave;

namespace MagPlaySid.Player;

/// <summary>
/// The tune that played, faded out over <see cref="Length"/> while the next fades in - as the
/// crossfade button beside repeat asks. The tune that played goes on from where it was read to, past
/// its end into its start again, as it would have played on; the next is read from its first sample,
/// so its clock and meters are as they would be without the fade. The tune before is read no more,
/// and let go of, once the fade is over, or the next is paused.
/// </summary>
internal sealed class Crossfade : IWaveProvider, IDisposable
{
    /// <summary>How long the two play together.</summary>
    public static readonly TimeSpan Length = TimeSpan.FromSeconds(4);

    private readonly object _lock = new();
    private readonly ITunePlayback _to;
    private readonly int _frames;
    private IWaveProvider? _from;
    private int _done;
    private readonly StereoReader _reader = new();
    private short[] _old = [];

    public Crossfade(IWaveProvider from, ITunePlayback to)
    {
        _from = from;
        _to = to;
        WaveFormat = new WaveFormat(to.WaveFormat.SampleRate, 16, 2);
        _frames = (int)(Length.TotalSeconds * WaveFormat.SampleRate);
    }

    public WaveFormat WaveFormat { get; }

    /// <summary>Whether the tune before still sounds.</summary>
    public bool Fading
    {
        get
        {
            lock (_lock)
                return _from is not null;
        }
    }

    /// <summary>Whether the two can be read side by side: 16-bit, mono or stereo, at one rate.</summary>
    public static bool CanMix(IWaveProvider from, IWaveProvider to) =>
        Plain(from.WaveFormat) && Plain(to.WaveFormat) && from.WaveFormat.SampleRate == to.WaveFormat.SampleRate;

    /// <summary>Whether a sound is 16-bit PCM, mono or stereo - what is mixed here and on the stream.</summary>
    public static bool Plain(WaveFormat format) =>
        format.Encoding == WaveFormatEncoding.Pcm && format.BitsPerSample == 16 && format.Channels is 1 or 2;

    public int Read(byte[] buffer, int offset, int count)
    {
        int frames = count / 4;
        int read = _reader.Read(_to, buffer.AsSpan(offset, frames * 4), frames);
        lock (_lock)
        {
            if (_from is not { } from)
                return read;
            if (_to.Paused)
            {
                // Paused in the fade: the tune before goes, not to sound again when it plays on.
                LetGo();
                return read;
            }

            if (_old.Length < frames * 2)
                _old = new short[frames * 2];
            var old = _old.AsSpan(0, frames * 2);
            var oldBytes = MemoryMarshal.AsBytes(old);
            int had = _reader.Read(from, oldBytes, frames);
            oldBytes[had..].Clear();

            var mix = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(offset, frames * 4));
            mix[(read / 2)..].Clear();
            for (int i = 0; i < frames; i++)
            {
                // Equal power: the two together as loud as either alone, all through the fade.
                double t = Math.Min(1, (_done + i) / (double)_frames) * Math.PI / 2;
                double into = Math.Sin(t), outOf = Math.Cos(t);
                for (int side = 0; side < 2; side++)
                {
                    int k = i * 2 + side;
                    mix[k] = (short)Math.Clamp(Math.Round(mix[k] * into + old[k] * outOf), short.MinValue, short.MaxValue);
                }
            }
            _done += frames;
            if (_done >= _frames)
                LetGo();
            return frames * 4;
        }
    }

    private void LetGo()
    {
        var from = _from;
        _from = null;
        (from as IDisposable)?.Dispose();
    }

    /// <summary>The tune before let go of, if it still sounds; the next is the window's to close.</summary>
    public void Dispose()
    {
        lock (_lock)
            LetGo();
    }
}

/// <summary>A 16-bit sound read as stereo: a mono one to both sides, as the stream plays it.</summary>
internal sealed class StereoReader
{
    private byte[] _read = [];
    private byte[] _whole = [];

    /// <summary><paramref name="frames"/> of <paramref name="source"/> as 16-bit stereo; the bytes read.</summary>
    public int Read(IWaveProvider source, Span<byte> into, int frames)
    {
        if (source.WaveFormat.Channels == 2)
            return ReadAll(source, into[..(frames * 4)]);
        int want = frames * 2;
        if (_read.Length < want)
            _read = new byte[want];
        int got = ReadAll(source, _read.AsSpan(0, want));
        var mono = MemoryMarshal.Cast<byte, short>(_read.AsSpan(0, got - (got & 1)));
        var stereo = MemoryMarshal.Cast<byte, short>(into);
        for (int i = 0; i < mono.Length; i++)
            stereo[i * 2] = stereo[i * 2 + 1] = mono[i];
        return mono.Length * 4;
    }

    private int ReadAll(IWaveProvider source, Span<byte> into)
    {
        if (_whole.Length < into.Length)
            _whole = new byte[into.Length];
        int got = source.Read(_whole, 0, into.Length);
        _whole.AsSpan(0, got).CopyTo(into);
        return got;
    }
}
