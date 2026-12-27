using MagPlay.Score;
using MagSid.Playback;

namespace MagPlay.Transcribe;

/// <summary>
/// What a tune's player makes each pitch of: the note it takes from its table of frequencies, what it adds to that from
/// tables of its own - a voice a little out of tune - and what it moves it by, a slide or a vibrato.
///
/// Every player has such a table, and adds to what it reads there as it goes, whether it keeps the note and the slide
/// apart or in one variable. So nothing has to be known of the player: each of its calls is run a second time, beside
/// the C64, on a copy of its memory, and where each number came from is followed through the registers and the memory -
/// loaded from a table, added to, kept in a variable - up to the chip. That is the player's own arithmetic, not a guess
/// from what is heard: a slide that happens to pass a note is still a slide.
/// </summary>
public sealed class PitchTrace : IMemoryBus
{
    private const int Voices = 3;

    /// <summary>Instructions a call has at the most; one that goes on is waiting for something that never comes here.</summary>
    private const int LongestCall = 30000;

    /// <summary>Calls given up in a row that end the tracing.</summary>
    private const int MostGivenUp = 20;

    private readonly MagPlay.C64.C64 _computer;
    private readonly GoatTracker? _known;
    private readonly byte[] _ram = new byte[0x10000];
    private readonly bool[] _readPages = new bool[256], _writePages = new bool[256], _written = new bool[256];
    private readonly Mos6502 _cpu;
    private int _direction, _port, _givenUp, _clock;

    /// <summary>
    /// Where a number came from: the addresses of the tables it was read from, up to four, the variables it has been
    /// through, and how much of it is the sum of what those tables hold - the rest is moved about by the player. The
    /// number itself is <paramref name="Id"/>, to know it by when it is kept in two places.
    /// </summary>
    private record struct Source(ulong Tables, ulong Through, byte Sum, int Id);

    private Source _a, _x, _y;
    private int _id;

    // The same of each byte of memory the calls have written; the others are tables.
    private readonly bool[] _variable = new bool[0x10000];
    private readonly ulong[] _tables = new ulong[0x10000], _through = new ulong[0x10000];
    private readonly byte[] _sum = new byte[0x10000];

    /// <summary>Each voice's frequency registers, low and high: their value and where it came from.</summary>
    private readonly (byte Value, Source Source)[] _frequency = new (byte, Source)[Voices * 2];

    private readonly record struct Pitch(ulong Low, ulong High, ushort Fixed, ushort Frequency);

    private readonly List<Pitch>[] _pitches = [[], [], []];

    /// <param name="computer">The C64 whose player is followed, from its next call on.</param>
    /// <param name="known">Reads GoatTracker's player: from when it has found it, no other needs to be followed.</param>
    public PitchTrace(MagPlay.C64.C64 computer, GoatTracker? known = null)
    {
        (_computer, _known) = (computer, known);
        _cpu = new Mos6502(this, _ram, _readPages, _writePages, _written);
        computer.CallStarting += Follow;
    }

    /// <summary>No more is wanted: the player cannot be followed, or is known by other means.</summary>
    private void Stop() => _computer.CallStarting -= Follow;

    // ------------------------------------------------------------------ running a call

    private void Follow()
    {
        if (_known is { Found: true })
        {
            Stop();
            return;
        }
        Meet();
        _cpu.CopyFrom(_computer.Cpu);
        int stack = _cpu.SP & 0xFF;
        _cpu.Interrupt(nmi: false);
        bool over = false;
        try
        {
            for (int steps = 0; steps < LongestCall && !over; steps++)
            {
                Step();
                over = (_cpu.SP & 0xFF) >= stack;
            }
        }
        catch (SidPlaybackException)
        {
        }
        _givenUp = over ? 0 : _givenUp + 1;
        if (_givenUp > MostGivenUp)
            Stop();

        for (int v = 0; v < Voices; v++)
        {
            var (low, high) = (_frequency[v * 2], _frequency[v * 2 + 1]);
            _pitches[v].Add(!over ? default : new Pitch(low.Source.Tables, high.Source.Tables,
                (ushort)(low.Source.Sum + (high.Source.Sum << 8)), (ushort)(low.Value | (high.Value << 8))));
        }
    }

    /// <summary>Takes on the C64's memory as the call finds it. What is not as the call before left it, here, has been
    /// written by something else since, and came from nowhere known.</summary>
    private void Meet()
    {
        for (int page = 0; page < 0x10000; page += 0x100)
        {
            Span<byte> now = _computer.Ram.AsSpan(page, 0x100), left = _ram.AsSpan(page, 0x100);
            if (now.SequenceEqual(left))
                continue;
            for (int at = 0; at < 0x100; at++)
            {
                if (_variable[page + at] && now[at] != left[at])
                    (_tables[page + at], _through[page + at], _sum[page + at]) = (0, 0, 0);
            }
            now.CopyTo(left);
        }
        (_direction, _port) = (_computer.Read(0), _computer.Read(1));
        Bank();
    }

    private int Banking => (_port | ~_direction) & 0x07;

    private bool ChipsSeen => Banking is 5 or 6 or 7;

    private void Bank()
    {
        bool basic = Banking is 3 or 7, chips = ChipsSeen, kernal = (Banking & 0x02) != 0;
        for (int page = 0; page < 256; page++)
        {
            _readPages[page] = page switch
            {
                >= 0xA0 and < 0xC0 => !basic,
                >= 0xD0 and < 0xE0 => !chips,
                >= 0xE0 => !kernal,
                _ => true,
            };
            _writePages[page] = !(chips && page is >= 0xD0 and < 0xE0);
        }
    }

    /// <summary>The memory as the call sees it. The chips are not there: what they are asked is why the call was made, and
    /// how far the raster is, which moves on each time it is looked at.</summary>
    byte IMemoryBus.Read(int address) => address switch
    {
        0 => (byte)_direction,
        1 => (byte)_port,
        _ when _readPages[address >> 8] => _ram[address],
        < 0xC000 => _computer.BasicRom[address - 0xA000],
        >= 0xE000 => _computer.KernalRom[address - 0xE000],
        0xD019 => (byte)(_computer.Vic.Interrupt ? 0xF1 : 0x70),
        0xDC0D => (byte)(_computer.Cia1.Interrupt ? 0x81 : 0),
        0xD020 or 0xD021 => 0xF0,
        _ => (byte)(_clock += 7),
    };

    void IMemoryBus.Write(int address, int value)
    {
        if (address > 1)
        {
            if (_writePages[address >> 8])
                _ram[address] = (byte)value;
            return;
        }
        if (address == 0)
            _direction = value;
        else
            _port = value & _direction | ~_direction & 0x17;
        Bank();
    }

    // ------------------------------------------------------------------ following the numbers

    private enum Mode : byte { None, Immediate, Zero, ZeroX, ZeroY, Absolute, AbsoluteX, AbsoluteY, IndirectX, IndirectY }

    private enum Work : byte { None, LoadA, LoadX, LoadY, LoadBoth, StoreA, StoreX, StoreY, Add, Subtract, Combine, Count, Shift, ShiftA,
                               AToX, AToY, XToA, YToA, ChangeX, ChangeY, Push, Pull }

    private static readonly (Mode Mode, Work Work)[] Codes = MakeCodes();

    private static (Mode, Work)[] MakeCodes()
    {
        var codes = new (Mode, Work)[256];
        Mode[] arithmetic = [Mode.IndirectX, Mode.Zero, Mode.Immediate, Mode.Absolute, Mode.IndirectY, Mode.ZeroX, Mode.AbsoluteY, Mode.AbsoluteX];
        Work[] group = [Work.Combine, Work.Combine, Work.Combine, Work.Add, Work.StoreA, Work.LoadA, Work.None, Work.Subtract];
        Work[] both = [Work.Shift, Work.Shift, Work.Shift, Work.Shift, Work.None, Work.LoadBoth, Work.Count, Work.Count];
        for (int code = 1; code < 256; code += 4)
        {
            codes[code] = (arithmetic[(code >> 2) & 7], group[code >> 5]);
            // The undocumented ones beside them change a byte of memory, and A with it.
            if ((code & 0x1F) != 0x09)
                codes[code + 2] = (arithmetic[(code >> 2) & 7], both[code >> 5]);
        }
        codes[0x89] = default;
        (codes[0xB7].Item1, codes[0xBF].Item1) = (Mode.ZeroY, Mode.AbsoluteY);
        foreach (int row in new[] { 0x00, 0x20, 0x40, 0x60, 0xC0, 0xE0 })
        {
            var work = row >= 0xC0 ? Work.Count : Work.Shift;
            (codes[row + 0x06], codes[row + 0x0E], codes[row + 0x16], codes[row + 0x1E]) = ((Mode.Zero, work), (Mode.Absolute, work), (Mode.ZeroX, work), (Mode.AbsoluteX, work));
        }
        foreach (int code in new[] { 0x0A, 0x2A, 0x4A, 0x6A })
            codes[code] = (Mode.None, Work.ShiftA);
        (codes[0xA2], codes[0xA6], codes[0xAE], codes[0xB6], codes[0xBE]) = ((Mode.Immediate, Work.LoadX), (Mode.Zero, Work.LoadX), (Mode.Absolute, Work.LoadX), (Mode.ZeroY, Work.LoadX), (Mode.AbsoluteY, Work.LoadX));
        (codes[0xA0], codes[0xA4], codes[0xAC], codes[0xB4], codes[0xBC]) = ((Mode.Immediate, Work.LoadY), (Mode.Zero, Work.LoadY), (Mode.Absolute, Work.LoadY), (Mode.ZeroX, Work.LoadY), (Mode.AbsoluteX, Work.LoadY));
        (codes[0x86], codes[0x8E], codes[0x96]) = ((Mode.Zero, Work.StoreX), (Mode.Absolute, Work.StoreX), (Mode.ZeroY, Work.StoreX));
        (codes[0x84], codes[0x8C], codes[0x94]) = ((Mode.Zero, Work.StoreY), (Mode.Absolute, Work.StoreY), (Mode.ZeroX, Work.StoreY));
        (codes[0xAA], codes[0xA8], codes[0x8A], codes[0x98]) = ((Mode.None, Work.AToX), (Mode.None, Work.AToY), (Mode.None, Work.XToA), (Mode.None, Work.YToA));
        (codes[0xE8], codes[0xCA], codes[0xBA], codes[0xC8], codes[0x88]) = ((Mode.None, Work.ChangeX), (Mode.None, Work.ChangeX), (Mode.None, Work.ChangeX), (Mode.None, Work.ChangeY), (Mode.None, Work.ChangeY));
        (codes[0x48], codes[0x68]) = ((Mode.None, Work.Push), (Mode.None, Work.Pull));
        return codes;
    }

    private int Peek(int address) => _readPages[address >> 8] ? _ram[address] : ((IMemoryBus)this).Read(address);

    /// <summary>Runs an instruction, and what it does to where the numbers come from.</summary>
    private void Step()
    {
        int at = _cpu.PC;
        var (mode, work) = Codes[Peek(at)];
        if (work == Work.None)
        {
            _cpu.Step();
            return;
        }

        int one = Peek((at + 1) & 0xFFFF), address = mode switch
        {
            Mode.None => 0,
            Mode.Immediate => (at + 1) & 0xFFFF,
            Mode.Zero => one,
            Mode.ZeroX => (one + _cpu.X) & 0xFF,
            Mode.ZeroY => (one + _cpu.Y) & 0xFF,
            Mode.IndirectX => _ram[(one + _cpu.X) & 0xFF] | (_ram[(one + _cpu.X + 1) & 0xFF] << 8),
            Mode.IndirectY => ((_ram[one] | (_ram[(one + 1) & 0xFF] << 8)) + _cpu.Y) & 0xFFFF,
            _ => ((one | (Peek((at + 2) & 0xFFFF) << 8)) + (mode == Mode.AbsoluteX ? _cpu.X : mode == Mode.AbsoluteY ? _cpu.Y : 0)) & 0xFFFF,
        };
        switch (work)
        {
            case Work.LoadA: _a = Read(address, mode); break;
            case Work.LoadX: _x = Read(address, mode); break;
            case Work.LoadY: _y = Read(address, mode); break;
            case Work.LoadBoth: _a = _x = Read(address, mode); break;
            case Work.StoreA: Write(address, _cpu.A, ref _a); break;
            case Work.StoreX: Write(address, _cpu.X, ref _x); break;
            case Work.StoreY: Write(address, _cpu.Y, ref _y); break;

            case Work.Add:
                var added = Read(address, mode);
                _a = new Source(Together(_a.Tables, added.Tables), Together(_a.Through, added.Through), (byte)(_a.Sum + added.Sum), ++_id);
                break;

            case Work.Subtract:
                var taken = Read(address, mode);
                _a = new Source(_a.Tables, Together(_a.Through, taken.Through), (byte)(_a.Sum - taken.Sum), ++_id);
                break;

            // Bits put together or halved are no longer a table's number, but still a variable's changed.
            case Work.Combine or Work.ShiftA: _a = new Source(0, _a.Through, 0, ++_id); break;
            case Work.Count when !_variable[address]: Change(address); break;
            case Work.Count: break;
            case Work.Shift: Change(address); break;

            case Work.AToX: _x = _a; break;
            case Work.AToY: _y = _a; break;
            case Work.XToA: _a = _x; break;
            case Work.YToA: _a = _y; break;
            case Work.ChangeX: _x = new Source(0, _x.Through, 0, ++_id); break;
            case Work.ChangeY: _y = new Source(0, _y.Through, 0, ++_id); break;
            case Work.Push: Write(0x100 | (_cpu.SP & 0xFF), _cpu.A, ref _a); break;
            case Work.Pull: _a = Read(0x100 | ((_cpu.SP + 1) & 0xFF), Mode.Absolute); break;
        }
        _cpu.Step();
    }

    private void Change(int address)
    {
        _variable[address] = true;
        (_tables[address], _through[address], _sum[address]) = (0, 0, 0);
    }

    private Source Read(int address, Mode mode)
    {
        if (!_readPages[address >> 8] && address is >= 0xD000 and < 0xE000)
            return new Source(0, 0, 0, ++_id);
        if (_variable[address])
            return new Source(_tables[address], Together((ulong)address, _through[address]), _sum[address], ++_id);
        // A number in the program itself, or in a table.
        return new Source(mode == Mode.Immediate ? 0 : (ulong)address, (ulong)address, (byte)Peek(address), ++_id);
    }

    private void Write(int address, int value, ref Source source)
    {
        if (!_writePages[address >> 8])
        {
            int register = address & 0x1F;
            if (address is >= 0xD400 and < 0xD500 && register < 21 && register % 7 < 2)
                _frequency[register / 7 * 2 + register % 7] = ((byte)value, source);
            return;
        }

        // A variable made from what it was itself is moved about: what it was made from at first stays as it is.
        if (Has(source.Through, address))
        {
            if (!_variable[address])
                Change(address);
            int id = source.Id;
            source = source with { Tables = _tables[address], Sum = _sum[address] };
            for (int i = 0; i < _frequency.Length; i++)
            {
                if (_frequency[i].Source.Id == id)
                    _frequency[i].Source = source;
            }
        }
        _variable[address] = true;
        (_tables[address], _through[address], _sum[address]) = (source.Tables, source.Through, source.Sum);
    }

    /// <summary>Four addresses at the most are kept in 64 bits, the first in the lowest.</summary>
    private static ulong Together(ulong some, ulong more)
    {
        for (; more != 0 && some >> 48 == 0; more >>= 16)
        {
            ulong address = more & 0xFFFF;
            if (Has(some, (int)address))
                continue;
            some |= address << (some == 0 ? 0 : some >> 16 == 0 ? 16 : some >> 32 == 0 ? 32 : 48);
        }
        return some;
    }

    private static bool Has(ulong some, int address)
    {
        for (; some != 0; some >>= 16)
        {
            if ((int)(some & 0xFFFF) == address)
                return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ what was heard

    /// <summary>What was followed: how far apart the table's low and high bytes are, the frequency of each note in it, by
    /// where its low byte is, and each voice's pitches after each call.</summary>
    internal sealed record Traced(int Apart, Dictionary<int, int> Table, (ushort Frequency, int At, ushort Fixed)[][] Pitches);

    internal Traced? Heard(int calls)
    {
        if (_pitches[0].Count < calls)
            return null;
        int Word(int low, int high) => Peek(low) | (Peek(high) << 8);
        // The low and the high byte of a note are always as far apart.
        var apart = new Dictionary<int, int>();
        foreach (var voice in _pitches)
        {
            Pitch before = default;
            foreach (var pitch in voice)
            {
                if (pitch == before)
                    continue;
                before = pitch;
                for (ulong lows = pitch.Low; lows != 0; lows >>= 16)
                {
                    for (ulong highs = pitch.High; highs != 0; highs >>= 16)
                    {
                        int low = (int)(lows & 0xFFFF), high = (int)(highs & 0xFFFF);
                        if (low != high && Word(low, high) == pitch.Fixed)
                            apart[high - low] = apart.GetValueOrDefault(high - low) + 1;
                    }
                }
            }
        }
        if (apart.Count == 0)
            return null;
        int by = apart.MaxBy(a => a.Value).Key;
        var table = new Dictionary<int, int>();
        var pitches = new (ushort, int, ushort)[Voices][];
        for (int v = 0; v < Voices; v++)
        {
            pitches[v] = new (ushort, int, ushort)[calls];
            for (int c = 0; c < calls; c++)
            {
                var pitch = _pitches[v][c];
                int at = -1;
                for (ulong lows = pitch.Low; lows != 0; lows >>= 16)
                {
                    int low = (int)(lows & 0xFFFF);
                    if (!Has(pitch.High, low + by))
                        continue;
                    // Of several, the one all of it is, or the nearest: the others only say how far it swings.
                    int word = Word(low, low + by);
                    if (at < 0 || word == pitch.Fixed || (Word(at, at + by) is var other && other != pitch.Fixed
                        && Math.Abs(word - pitch.Frequency) < Math.Abs(other - pitch.Frequency)))
                        at = low;
                }
                if (at >= 0)
                    table[at] = Word(at, at + by);
                pitches[v][c] = (pitch.Frequency, at, pitch.Fixed);
            }
        }
        return new Traced(by, table, pitches);
    }
}
