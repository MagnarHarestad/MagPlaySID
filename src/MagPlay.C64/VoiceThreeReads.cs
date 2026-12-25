using MagSid.Sid;

namespace MagPlay.C64;

/// <summary>
/// The first chip's oscillator and envelope as a tune reads them, by a <see cref="VoiceThree"/> played
/// every write. It is started only once one of them is read - most tunes never do - and brought up to
/// then by the writes made so far, which are kept until it is.
/// </summary>
internal sealed class VoiceThreeReads
{
    /// <summary>The most writes kept, some 32 MB of them, before the model is started without a read.</summary>
    private const int MostKept = 4_000_000;

    private readonly VoiceThree _voices;
    private readonly ChipModel _model;
    private long _cycle;

    /// <summary>The writes not yet played: the cycle, the register in bits 8-15, the value in 0-7.</summary>
    private List<ulong>? _kept = [];

    public VoiceThreeReads(ChipModel model) => (_voices, _model) = (new VoiceThree(model), model);

    /// <summary>From where <paramref name="chip"/>, of <paramref name="model"/>, is on <paramref name="cycle"/>.</summary>
    public VoiceThreeReads(SidChip chip, ChipModel model, long cycle)
        : this(model)
    {
        _voices.CopyFrom(chip);
        _cycle = cycle;
    }

    public bool HasBeenRead { get; private set; }

    /// <summary>It as it is, apart from this one, once it has been read.</summary>
    public VoiceThreeReads Copy()
    {
        var copy = new VoiceThreeReads(_model) { _cycle = _cycle, _kept = null, HasBeenRead = true };
        copy._voices.CopyFrom(_voices);
        return copy;
    }

    public void Write(long cycle, int register, int value)
    {
        // The filter and the volume change neither.
        if (register >= 0x15)
            return;
        if (_kept is { } kept)
        {
            kept.Add(((ulong)cycle << 16) | ((ulong)(uint)register << 8) | (uint)(value & 0xFF));
            if (kept.Count >= MostKept)
                PlayKept();
            return;
        }
        ClockTo(cycle);
        _voices.Write(register, value);
    }

    /// <summary>OSC3 at $1B, ENV3 at $1C, on <paramref name="cycle"/>.</summary>
    public int Read(long cycle, int register)
    {
        PlayKept();
        HasBeenRead = true;
        ClockTo(cycle);
        return _voices.Read(register);
    }

    /// <summary><paramref name="chip"/> taken to where they are on <paramref name="cycle"/>, once they have
    /// been read: what is read of it from there on goes on from what was read here.</summary>
    public void TakeTo(SidChip chip, long cycle)
    {
        if (!HasBeenRead)
            return;
        ClockTo(cycle);
        _voices.CopyTo(chip);
    }

    private void PlayKept()
    {
        if (_kept is not { } kept)
            return;
        _kept = null;
        foreach (ulong write in kept)
        {
            ClockTo((long)(write >> 16));
            _voices.Write((int)(write >> 8) & 0xFF, (int)write & 0xFF);
        }
    }

    private void ClockTo(long cycle)
    {
        if (cycle <= _cycle)
            return;
        _voices.Clock(cycle - _cycle);
        _cycle = cycle;
    }
}
