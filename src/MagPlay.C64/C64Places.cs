using MagPlay.Score;
using MagSid.Sid;

namespace MagPlay.C64;

/// <summary>
/// Places in a tune: where a C64 playing it was, every few seconds, for another to go on from - so a jump
/// in a tune that is heavy to run costs the seconds from the place before, not all from its start. Kept by the
/// C64 that plays the whole tune through for its notes, on its own thread, while the window's jumps read them.
/// </summary>
public sealed class C64Places
{
    /// <summary>Cycles the C64 runs between looks at whether it is time to keep a place.</summary>
    internal const int Slice = 100_000;

    /// <summary>The seconds from one place to the next - twice as many each time <see cref="Most"/> have
    /// been kept, and every other is let go.</summary>
    private const double Apart = 4;

    /// <summary>The most places kept: ten megabytes.</summary>
    private const int Most = 160;

    private readonly List<C64.Snapshot> _kept = [];
    private double _apart = Apart;
    private long _next;

    /// <summary>How many are kept.</summary>
    public int Count
    {
        get
        {
            lock (_kept)
                return _kept.Count;
        }
    }

    /// <summary><paramref name="computer"/> passes: where it is is kept, when it is time.</summary>
    internal void Pass(C64 computer)
    {
        if (computer.Cycle < _next || computer.Keeping() is not { } place)
            return;
        lock (_kept)
        {
            _kept.Add(place);
            if (_kept.Count > Most)
            {
                for (int i = _kept.Count - 1; i > 0; i -= 2)
                    _kept.RemoveAt(i);
                _apart *= 2;
            }
        }
        _next = computer.Cycle + (long)(_apart * Machines.ClockHz(computer.Machine));
    }

    /// <summary>The last place at or before <paramref name="cycle"/> that a C64 with a first SID of
    /// <paramref name="model"/> can go on from; null for none.</summary>
    internal C64.Snapshot? Before(long cycle, ChipModel model)
    {
        lock (_kept)
        {
            for (int i = _kept.Count - 1; i >= 0; i--)
                if (_kept[i].Cycle <= cycle && (_kept[i].Sid is null || _kept[i].SidModel == model))
                    return _kept[i];
        }
        return null;
    }
}
