using System.Diagnostics;
using NAudio.Wave;

namespace MagSid.Audio.PortAudio;

/// <summary>
/// A source's sound made ahead of the device on a thread of its own, into a ring the device's
/// callback only copies from. On a Mac the callback is Core Audio's real-time thread, with a few
/// milliseconds to answer in: a C64 emulated inside it was heard to break up whenever the machine
/// was busy with something else. Here a hold-up shorter than what the ring holds is not heard.
///
/// One thread writes the ring and one reads it, so neither waits for the other: each moves only its
/// own count.
/// </summary>
internal sealed class RenderAhead
{
    private readonly IWaveProvider _source;
    private readonly int _blockAlign;
    private readonly byte[] _ring;
    private readonly byte[] _chunk;
    private readonly AutoResetEvent _room = new(false);
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _paused;
    private long _written, _read, _underruns;

    /// <summary>The device has had sound since the start: one that asks before the first is made is
    /// not a gap.</summary>
    private bool _flowing;

    /// <param name="holdMs">How much sound is held ready.</param>
    public RenderAhead(IWaveProvider source, int holdMs)
    {
        _source = source;
        var format = source.WaveFormat;
        _blockAlign = format.BlockAlign;
        int chunk = format.SampleRate / 100 * _blockAlign;
        _chunk = new byte[chunk];
        _ring = new byte[Math.Max(4, holdMs / 10) * chunk];
    }

    /// <summary>The source failed: what was made before it did is still to be taken.</summary>
    public Exception? Failure { get; private set; }

    /// <summary>Failed, and all it made taken.</summary>
    public bool Ended => Failure is not null && Ready == 0;

    /// <summary>Bytes made and not yet taken.</summary>
    public int Ready => (int)(Volatile.Read(ref _written) - Volatile.Read(ref _read));

    /// <summary>The bytes the ring holds when full.</summary>
    public int Size => _ring.Length;

    /// <summary>Times the device asked for more than was ready.</summary>
    public long Underruns => Interlocked.Read(ref _underruns);

    /// <summary>Paused, the source is not read and nothing is taken: what is ready waits.</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            _room.Set();
        }
    }

    /// <summary>Told, on the rendering thread, that the device has run out - at most once in a few seconds.</summary>
    public Action<long>? Underran { get; set; }

    public void Start()
    {
        if (_thread is not null)
            return;
        _running = true;
        _thread = new Thread(Render) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Making the sound ahead" };
        _thread.Start();
    }

    /// <summary>Once this returns the source is read no more, and what was ready is dropped. Only
    /// with the device's callback stopped.</summary>
    public void Stop()
    {
        _running = false;
        _room.Set();
        if (_thread != Thread.CurrentThread)
            _thread?.Join();
        _thread = null;
        _written = _read = 0;
        _flowing = false;
    }

    /// <summary>For the device's callback: up to <paramref name="bytes"/> of what is ready, in whole
    /// frames. Takes no lock and allocates nothing.</summary>
    public int Take(byte[] destination, int bytes)
    {
        if (_paused)
            return 0;
        long read = _read;
        int ready = (int)(Volatile.Read(ref _written) - read);
        int count = Math.Min(bytes, ready);
        count -= count % _blockAlign;
        if (count > 0)
        {
            int from = (int)(read % _ring.Length);
            int first = Math.Min(count, _ring.Length - from);
            Buffer.BlockCopy(_ring, from, destination, 0, first);
            Buffer.BlockCopy(_ring, 0, destination, first, count - first);
            Volatile.Write(ref _read, read + count);
            _flowing = true;
        }
        if (count < bytes && _flowing && Failure is null)
            Interlocked.Increment(ref _underruns);
        _room.Set();
        return count;
    }

    private void Render()
    {
        long told = 0, toldAt = 0;
        while (_running)
        {
            long underruns = Underruns;
            if (underruns != told && (toldAt == 0 || Stopwatch.GetElapsedTime(toldAt).TotalSeconds >= 5))
            {
                (told, toldAt) = (underruns, Stopwatch.GetTimestamp());
                Underran?.Invoke(underruns);
            }

            if (_paused || Failure is not null || _ring.Length - Ready < _chunk.Length)
            {
                _room.WaitOne(10);
                continue;
            }

            int read;
            try
            {
                read = _source.Read(_chunk, 0, _chunk.Length);
            }
            catch (Exception ex)
            {
                Failure = ex;
                continue;
            }
            if (read <= 0)
            {
                _room.WaitOne(10);
                continue;
            }

            long written = _written;
            int at = (int)(written % _ring.Length);
            int first = Math.Min(read, _ring.Length - at);
            Buffer.BlockCopy(_chunk, 0, _ring, at, first);
            Buffer.BlockCopy(_chunk, first, _ring, 0, read - first);
            Volatile.Write(ref _written, written + read);
        }
    }
}
