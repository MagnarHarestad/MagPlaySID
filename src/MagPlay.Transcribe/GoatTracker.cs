using MagPlay.C64;

namespace MagPlay.Transcribe;

/// <summary>
/// Reads what a tune made with GoatTracker 2 plays from its player's own variables, once a call: which instrument each voice
/// has, which note, and which command moves its pitch - what the SID's registers alone cannot tell apart, as a slide of the
/// pattern and one of the instrument's wave table make the very same writes.
///
/// GoatTracker's packer leaves out of the player what a song does not use, so hardly two tunes have the same one. But the few
/// instructions looked for here - the step through the wave table, a note's start, the row's counter - are in all of
/// them, and say themselves where the variables and the tables are. Every seventh byte of the variables is the next voice's.
/// </summary>
public sealed class GoatTracker
{
    private const int LdyAbsX = 0xBC, LdaAbsY = 0xB9, LdaAbsX = 0xBD, LdaImmediate = 0xA9, LdaIndirectY = 0xB1, StaAbsX = 0x9D, StaZeroX = 0x95, StaZero = 0x85,
                      StaAbs = 0x8D, CmpAbsX = 0xDD, CmpAbsY = 0xD9, CmpImmediate = 0xC9, AdcAbsX = 0x7D, AndAbsX = 0x3D, AndImmediate = 0x29,
                      SbcImmediate = 0xE9, DecAbsX = 0xDE, LdaAbs = 0xAD, Jmp = 0x4C, Beq = 0xF0, Bne = 0xD0, Bcc = 0x90, Bcs = 0xB0, Bpl = 0x10, Bmi = 0x30, Sec = 0x38, Asl = 0x0A,
                      Clc = 0x18, Iny = 0xC8, Tya = 0x98, Tay = 0xA8, Jsr = 0x20, Rts = 0x60;

    /// <summary>What a note's number is in the patterns, from C-0.</summary>
    internal const int FirstNote = 0x60;

    internal const int Voices = 3, VoiceApart = 7;

    /// <summary>How far from a note's start in memory the rest of the player is looked for: it is some 2 KB in all.</summary>
    private const int Around = 0x900;

    /// <summary>How far apart the voices' variables may be.</summary>
    private const int VariablesReach = 0x60;

    /// <summary>The calls the player is looked for at the start of: it may be put in its place by the tune's init, or a while into it.</summary>
    private static readonly int[] LookAt = [0, 1, 2, 5, 10, 50, 250];

    private readonly MagPlay.C64.C64 _computer;
    private readonly byte[] _ram;
    private readonly List<State>[] _states = [[], [], []];
    private List<Layout> _found = [];
    private Layout? _layout;
    private int _calls;

    /// <summary>A voice's variables between two calls.</summary>
    /// <param name="NewNote">The note read from the pattern for the row to come; 0 for none.</param>
    /// <param name="Effect">The command that moves the pitch, 0 to 4, and <paramref name="Parameter"/> its parameter.</param>
    /// <param name="NewEffect">The command read for the row to come, and <paramref name="NewParameter"/> its parameter.</param>
    /// <param name="Counter">The calls left of the row: 0 after its first.</param>
    /// <param name="LastNote">The note the wave table last played.</param>
    /// <param name="PatternPlace">Where the row to come is in its pattern: 0 for the first of a new one.</param>
    internal readonly record struct State(byte NewNote, byte Note, byte Instrument, byte Effect, byte Parameter, byte NewEffect, byte NewParameter,
                                          byte Counter, byte Gate, byte LastNote, byte PatternPlace);

    /// <summary>
    /// Where a player has its variables, and its tables: 0 for what it was packed without. The tables are said as the
    /// player reads them, by numbers from 1 up.
    /// </summary>
    internal sealed class Layout
    {
        public int NewNote, Note, Instrument, Effect, Parameter, NewEffect, NewParameter, Counter, Gate, LastNote, PatternPlace;
        public int WavePointer, Wave, PulsePointer;

        /// <summary>What the first voice's counter was at the last look, before this one is known to play.</summary>
        public int Counted;

        public int Waves, WaveNotes, PulseTimes, PulseSpeeds, SpeedsLeft, SpeedsRight, FrequenciesLow, FrequenciesHigh;
        public int AttackDecays, SustainReleases, WavePointers, PulsePointers, VibratoDelays, VibratoParameters, GateTimers, FirstWaves;

        /// <summary>The one gate timer and first wave there are for every instrument, where there is no table of them; -1 for none.</summary>
        public int GateTimer = -1, FirstWave = -1;

        /// <summary>What a row of the wave table is below to be calls to wait: 0 for a table that never does. From $10 on the
        /// control bytes stand that much higher.</summary>
        public int WaitsBelow;

        /// <summary>Whether the wave table may give commands.</summary>
        public bool WaveCommands;

        /// <summary>Whether the pitch rests on a row's first call, and the pulse on the one the next row is read in.</summary>
        public bool PitchRests, PulseRests;

        /// <summary>Whether a pulse width is kept in eight bits, and whether a sweep goes twice as far a call as its table says.</summary>
        public bool SimplePulse, PulseTwice;

        /// <summary>Whether a speed may be a share of the step from one note to the next.</summary>
        public bool SharedSpeeds;

        /// <summary>Whether a command's parameter is its speed itself, as in the first versions, which had no table of them.</summary>
        public bool PlainSpeeds;

        /// <summary>Whether an instrument's vibrato starts as its delay has come down to 1, and one of 0 never does.</summary>
        public bool DelayToOne;
    }

    public GoatTracker(MagPlay.C64.C64 computer)
    {
        (_computer, _ram) = (computer, computer.Ram);
        computer.CallStarting += Look;
    }

    /// <summary>It is a tune of this player's.</summary>
    internal bool Found => _layout is not null;

    private void Look()
    {
        if (_layout is null)
        {
            // There may be one for each sub-song, or one still to be moved to its place: the one that plays is the one that counts.
            _layout = _found.Find(at => StateOf(at, 0).Counter != at.Counted);
            if (_layout is null && Array.IndexOf(LookAt, _calls) >= 0)
                _found = Find(_ram);
            foreach (var at in _found)
                at.Counted = StateOf(at, 0).Counter;
            _calls++;
            if (_layout is null)
            {
                if (_calls > LookAt[^1] + 1)
                    _computer.CallStarting -= Look;
                return;
            }
            // Nothing is known of the calls before it played.
            foreach (var states in _states)
                states.AddRange(Enumerable.Repeat(default(State), _calls - 1));
        }
        for (int v = 0; v < Voices; v++)
            _states[v].Add(StateOf(_layout, v));
    }

    private State StateOf(Layout at, int voice)
    {
        int x = voice * VoiceApart;
        byte Of(int variable) => variable == 0 ? (byte)0 : _ram[(variable + x) & 0xFFFF];
        return new State(Of(at.NewNote), Of(at.Note), Of(at.Instrument), Of(at.Effect), Of(at.Parameter), Of(at.NewEffect), Of(at.NewParameter),
                         Of(at.Counter), Of(at.Gate), Of(at.LastNote), Of(at.PatternPlace));
    }

    /// <summary>What was read over the first <paramref name="calls"/> calls; null for a tune of another player, or where this one
    /// has not played.</summary>
    internal Played? Heard(int calls)
    {
        if (_layout is not { } layout || calls < 2 || _states[0].Count < calls)
            return null;
        // How each call left the variables is what the next one finds.
        var states = new State[Voices][];
        for (int v = 0; v < Voices; v++)
        {
            states[v] = new State[calls + 1];
            _states[v].CopyTo(0, states[v], 0, Math.Min(calls + 1, _states[v].Count));
            if (_states[v].Count <= calls)
                states[v][calls] = StateOf(layout, v);
        }
        return states.Any(voice => voice.Any(s => s.NewNote != 0)) ? new Played(layout, states, (byte[])_ram.Clone()) : null;
    }

    /// <summary>What a tune's player had in its variables, and in its memory at the end.</summary>
    /// <param name="States">Each voice's variables before each call, and after the last.</param>
    internal sealed record Played(Layout Layout, State[][] States, byte[] Ram);

    // ------------------------------------------------------------------ finding it

    private static List<Layout> Find(byte[] ram)
    {
        var found = new List<Layout>();
        for (int at = 0x200; at < 0x10000 - 0x100; at++)
        {
            // A note starts: LDA new,x BEQ none SEC SBC #$60 STA note,x LDA #0.
            if (ram[at] == LdaAbsX && ram[at + 3] == Beq && ram[at + 5] == Sec && ram[at + 6] == SbcImmediate && ram[at + 7] == FirstNote
                && ram[at + 8] == StaAbsX && ram[at + 11] == LdaImmediate && ram[at + 12] == 0 && Read(ram, at) is { } layout)
                found.Add(layout);
        }
        return found;
    }

    /// <summary>The player whose notes start at <paramref name="start"/>; null when it is not one after all.</summary>
    private static Layout? Read(byte[] ram, int start)
    {
        int Word(int at) => ram[at] | (ram[at + 1] << 8);
        int first = Math.Max(0x200, start - Around), last = Math.Min(0x10000 - 0x40, start + Around);
        int Search(int from, int to, Func<int, bool> found)
        {
            for (int at = from; at < to; at++)
                if (found(at))
                    return at;
            return -1;
        }

        var layout = new Layout { NewNote = Word(start + 1), Note = Word(start + 9) };

        // The instrument, and its gate timer: LDY instrument,x [LDA timers,y STA timer,x] before the note's start.
        int ownTimer = 0;
        if (ram[start - 3] == LdyAbsX)
        {
            layout.Instrument = Word(start - 2);
        }
        else if (ram[start - 9] == LdyAbsX && ram[start - 6] == LdaAbsY && ram[start - 3] == StaAbsX)
        {
            (layout.Instrument, layout.GateTimers) = (Word(start - 8), Word(start - 5));
            ownTimer = Word(start - 2);
        }
        else
        {
            return null;
        }

        // The step through the wave table: LDY pointer,x BEQ done LDA waves,y ... LDA waves+1,y CMP #$FF INY TYA BCC on
        // LDA notes,y STA pointer,x. The pulse table's may look alike: a note's start sets this pointer whatever it is.
        int until = start + 5 + (sbyte)ram[start + 4], wave = -1;
        if (until <= start)
            return null;
        for (int at = first; at < last && wave < 0; at++)
        {
            if (ram[at] != LdyAbsX || ram[at + 3] != Beq || ram[at + 5] != LdaAbsY)
                continue;
            int pointer = Word(at + 1), waves = Word(at + 6);
            int ends = Search(at + 8, at + 0x30, p => ram[p] == LdaAbsY && Word(p + 1) == waves + 1 && ram[p + 3] == CmpImmediate && ram[p + 4] == 0xFF
                                                      && ram[p + 5] == Iny && ram[p + 6] == Tya && ram[p + 7] == Bcc);
            if (ends < 0)
                continue;
            int jump = ram[ends + 9] == Clc ? ends + 10 : ends + 9;
            if (ram[jump] != LdaAbsY || ram[jump + 3] != StaAbsX || Word(jump + 4) != pointer)
                continue;
            int set = Search(start, until, p => ram[p] == LdaAbsY && ram[p + 3] == StaAbsX && Word(p + 4) == pointer);
            if (set < 0)
                continue;

            wave = at;
            (layout.WavePointer, layout.Waves, layout.WaveNotes, layout.WavePointers) = (pointer, waves, Word(jump + 1), Word(set + 1));
            layout.WaitsBelow = ram[at + 8] == CmpImmediate && ram[at + 9] is 0x08 or 0x10 ? ram[at + 9] : 0;
            layout.WaveCommands = ram[ends + 9] != Clc
                && Search(jump, jump + 0x14, p => ram[p] == LdaAbsY && Word(p + 1) == waves - 1 && ram[p + 3] == CmpImmediate && ram[p + 4] == 0xE0) >= 0;
            if (ram[ends - 3] == StaAbsX)
                layout.Wave = Word(ends - 2);
        }
        if (wave < 0 || layout.Wave == 0)
            return null;

        // The row's counter: DEC counter,x BEQ first BPL others LDA tempo,x.
        int count = Search(first, last, p => ram[p] == DecAbsX && ram[p + 3] == Beq && ram[p + 5] == Bpl && ram[p + 7] == LdaAbsX);
        // The gate: LDA wave,x AND gate,x.
        int gate = Search(first, last, p => ram[p] == LdaAbsX && Word(p + 1) == layout.Wave && ram[p + 3] == AndAbsX);
        // The note's frequency: ADC note,x AND #$7F [STA last,x] TAY ... LDA low,y STA ... LDA high,y.
        int pitch = Search(wave, last, p => ram[p] == AdcAbsX && Word(p + 1) == layout.Note && ram[p + 3] == AndImmediate && ram[p + 4] == 0x7F);
        if (count < 0 || gate < 0 || pitch < 0)
            return null;
        (layout.Counter, layout.Gate) = (Word(count + 1), Word(gate + 4));
        if (ram[pitch + 5] == StaAbsX)
            layout.LastNote = Word(pitch + 6);
        int low = Search(pitch + 5, pitch + 0x14, p => ram[p] == LdaAbsY && ram[p + 3] is StaAbsX or StaZeroX);
        if (low < 0)
            return null;
        int high = low + (ram[low + 3] == StaAbsX ? 6 : 5);
        if (ram[high] != LdaAbsY)
            return null;
        (layout.FrequenciesLow, layout.FrequenciesHigh) = (Word(low + 1), Word(high + 1));

        // The place in the pattern: LDY place,x LDA (pattern),y [INY] CMP #$40 BCC.
        int place = Search(first, last, p => ram[p] == LdyAbsX && ram[p + 3] == LdaIndirectY && (ram[p + 5] == Iny ? p + 6 : p + 5) is var compare
                                             && ram[compare] == CmpImmediate && ram[compare + 1] == 0x40 && ram[compare + 2] == Bcc);
        if (place < 0)
            return null;
        layout.PatternPlace = Word(place + 1);

        // The commands: STA parameter,x LDA new,x STA command,x RTS - all variables, as the envelope's registers may look alike.
        bool Variable(int at) => Math.Abs(Word(at) - layout.NewNote) < VariablesReach;
        int command = Search(first, last, p => ram[p] == StaAbsX && ram[p + 3] == LdaAbsX && ram[p + 6] == StaAbsX && ram[p + 9] == Rts
                                               && Word(p + 1) != Word(p + 7) && Variable(p + 1) && Variable(p + 4) && Variable(p + 7));
        if (command >= 0)
            (layout.Parameter, layout.NewEffect, layout.Effect) = (Word(command + 1), Word(command + 4), Word(command + 7));

        // What a note's start loads from the instrument's tables, one after the other. The envelope is the two that go to
        // registers side by side, or to variables that do, whatever their order: attack and decay first of them.
        int table = 0, value = -1;
        var loads = new List<(int Table, int To)>();
        bool Beside(int to) => loads.Exists(o => Math.Abs(o.To - to) == 1);
        for (int at = start + 8; at < until; at += DigiMixer.Length(ram[at]))
        {
            int to = Word(at + 1);
            switch (ram[at])
            {
                case LdaAbsY:
                    if (ram[at + 3] is StaAbsX or StaZeroX && (ram[at + 3] == StaAbsX ? Word(at + 4) : ram[at + 4]) is var variable
                        && variable != layout.Wave && variable != layout.WavePointer && variable != layout.Parameter)
                        loads.Add((to, variable));
                    if (ram[at + 3] == Beq && ram[at + 5] == StaAbsX && Word(at + 6) != layout.Wave)
                    {
                        (layout.PulsePointers, layout.PulsePointer) = (to, Word(at + 6));
                    }
                    (table, value) = (to, -1);
                    break;
                case LdaImmediate:
                    value = ram[at + 1];
                    break;
                case StaAbsX when to == layout.Parameter:
                    layout.VibratoParameters = table;
                    break;
                case StaAbsX when to == layout.Wave && layout.FirstWaves == 0 && layout.FirstWave < 0:
                    if (value >= 0)
                        layout.FirstWave = value;
                    else
                        layout.FirstWaves = table;
                    break;
                case LdaAbsX when ram[at + 3] is Jsr or Jmp:
                    layout.NewParameter = to;
                    break;
            }
        }
        // A tune without a command that lasts still has its command to come, beside the parameter.
        if (layout.NewEffect == 0 && layout.NewParameter != 0)
            layout.NewEffect = layout.NewParameter - 1;
        layout.AttackDecays = loads.Find(l => loads.Exists(o => o.To == l.To + 1)).Table;
        layout.SustainReleases = loads.Find(l => loads.Exists(o => o.To == l.To - 1)).Table;
        (layout.VibratoDelays, int delay) = loads.Find(l => !Beside(l.To));
        layout.DelayToOne = delay != 0 && Search(first, last, p => ram[p] == LdaAbsX && Word(p + 1) == delay && ram[p + 3] == Beq && ram[p + 5] == CmpImmediate && ram[p + 6] == 1) >= 0;
        if (layout.AttackDecays == 0)
            return null;

        // The commands run on, and rest on a row's first call: [LDA counter,x BEQ out [LDA #0 STA high]] LDY command,x ... LDY
        // parameter,x - or, for a tune without any, the instrument's vibrato alone: LDY instrument,x LDA parameters,y TAY.
        int runs = layout.Effect != 0 ? Search(wave, last, p => ram[p] == LdyAbsX && Word(p + 1) == layout.Effect)
                                      : Search(wave, last, p => ram[p] == LdyAbsX && Word(p + 1) == layout.Instrument && ram[p + 3] == LdaAbsY && ram[p + 6] == Tay);
        if (runs >= 0)
        {
            int rest = ram[runs - 4] == LdaImmediate && ram[runs - 2] == StaZero ? runs - 9 : runs - 5;
            layout.PitchRests = ram[rest] == LdaAbsX && Word(rest + 1) == layout.Counter && ram[rest + 3] == Beq;
            int speeds = runs + 7;
            if (layout.Effect == 0)
                layout.VibratoParameters = Word(runs + 4);
            else
                speeds = Search(runs, runs + 0x14, p => ram[p] == LdyAbsX && Word(p + 1) == layout.Parameter) + 3;
            if (speeds >= 3)
                Speeds(speeds);
            else if (Search(runs, runs + 0x14, p => ram[p] == LdaAbsX && Word(p + 1) == layout.Parameter && ram[p + 3] == Jmp) >= 0)
                (layout.PlainSpeeds, layout.DelayToOne) = (true, true);
            // The instrument's vibrato is set as command 0 is read: LDA parameters,y JMP to where the parameter is stored.
            int own = layout.VibratoParameters != 0 ? -1 : Search(first, last, p => ram[p] == LdaAbsY && ram[p + 3] == Jmp && Word(p + 4) == command);
            if (own >= 0)
                layout.VibratoParameters = Word(own + 1);
        }

        // The pulse's step, and the call the next row is read in: LDA counter,x CMP timer BEQ read, or BNE on JMP read. The timer
        // may be the instrument's own table as well: LDY instrument,x CMP timers,y.
        bool Reads(int at) => ram[at] == Beq || (ram[at] == Bne && ram[at + 1] == 3 && ram[at + 2] == Jmp);
        int read = Search(wave, last, p => ram[p] == LdaAbsX && Word(p + 1) == layout.Counter
                                           && ((ownTimer != 0 && ram[p + 3] == CmpAbsX && Word(p + 4) == ownTimer && Reads(p + 6))
                                               || (ownTimer == 0 && ram[p + 3] == CmpImmediate && Reads(p + 5))));
        if (read < 0 && ownTimer == 0)
        {
            read = Search(wave, last, p => ram[p] == LdyAbsX && Word(p + 1) == layout.Instrument && ram[p + 3] == CmpAbsY && Reads(p + 6));
            if (read >= 0)
                layout.GateTimers = Word(read + 4);
        }
        if (read < 0)
            return null;
        // Resting may be left to a switch: LDA switch BEQ on.
        bool rests = ram[read - 5] != LdaAbs || ram[read - 2] != Beq || ram[Word(read - 4)] != 0;
        if (layout.GateTimers == 0)
            layout.GateTimer = ram[read + 4];
        if (layout.PulsePointer != 0)
        {
            int pulse = Search(wave, last, p => ram[p] == LdyAbsX && Word(p + 1) == layout.PulsePointer && ram[p + 3] == Beq);
            int step = pulse < 0 ? -1 : Search(pulse, pulse + 0x60, p => ram[p] == LdaAbsY && ram[p + 3] == CmpImmediate && ram[p + 4] == 0xFF && ram[p + 5] == Iny
                                                                        && ram[p + 6] == Tya && ram[p + 7] == Bcc && ram[p + 9] == LdaAbsY);
            if (step < 0)
                layout.PulsePointer = layout.PulsePointers = 0;
            else
                (layout.PulseTimes, layout.PulseSpeeds, layout.PulseRests) = (Word(step + 1) - 1, Word(step + 10), read < pulse && rests);
            // A width is set by what both its bytes are, or by its high byte first: LDA times,y [BPL sweep] STA high,x LDA speeds,y.
            int times = Search(Math.Max(0, pulse), Math.Max(0, pulse) + 0x20, p => ram[p] == LdaAbsY && Word(p + 1) == layout.PulseTimes);
            if (times >= 0)
                layout.SimplePulse = ram[ram[times + 3] == Bpl ? times + 5 : times + 3] == LdaAbsY;
            // LDA speeds,y ASL A: its highest bit said which way, the rest twice.
            layout.PulseTwice = pulse >= 0 && Search(pulse, step, p => ram[p] == LdaAbsY && Word(p + 1) == layout.PulseSpeeds && ram[p + 3] == Asl) >= 0;
        }
        return layout;

        // The speeds, read in one of four ways: as they are, as they are or shared, shared or none at all, and only shared.
        void Speeds(int at)
        {
            // Parameter 0 may be seen to first: BNE on.
            if (ram[at] == Bne)
                at += 2 + ram[at + 1];
            if (ram[at] != LdaAbsY)
                return;
            int one = Word(at + 1);
            switch (ram[at + 3])
            {
                case StaZero:
                    // The high byte is read by the slides alone: LDA left,y STA high - not after a low one, as an address is.
                    int highByte = ram[at + 4] + 1;
                    int left = Search(first, last, p => ram[p] == LdaAbsY && ram[p + 3] == StaZero && ram[p + 4] == highByte && ram[p - 2] != StaZero
                                                        && Math.Abs(Word(p + 1) - one) < 0x100);
                    // Or by the vibrato alone, which has no high byte: CMP left,y.
                    if (left < 0)
                        left = Search(first, last, p => ram[p] == CmpAbsY && ram[p + 3] == Bcc && Math.Abs(Word(p + 1) - one) < 0x100);
                    (layout.SpeedsRight, layout.SpeedsLeft) = (one, left < 0 ? 0 : Word(left + 1));
                    break;
                case Bmi:
                    (layout.SpeedsLeft, layout.SpeedsRight, layout.SharedSpeeds) = (one, Word(at + 8), true);
                    break;
                case Bne:
                    int shared = Search(at + 5, at + 0x10, p => ram[p] == LdaAbsY);
                    (layout.SpeedsLeft, layout.SpeedsRight, layout.SharedSpeeds) = (one, shared < 0 ? 0 : Word(shared + 1), true);
                    break;
                case StaAbs:
                    int turns = Search(first, last, p => ram[p] == LdaAbsY && ram[p + 3] == AndImmediate && ram[p + 4] == 0x7F);
                    (layout.SpeedsLeft, layout.SpeedsRight, layout.SharedSpeeds) = (turns < 0 ? 0 : Word(turns + 1), one, true);
                    break;
            }
        }
    }
}
