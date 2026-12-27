namespace MagPlay.Score;

/// <summary>A register write and the CPU cycle it happens on, counted from the tune's start.</summary>
public readonly record struct TimedWrite(long Cycle, int Register, int Value);

/// <summary>Where a voice is in the score after a call: its order entry and the transposition it
/// gives, the pattern and row being played and the calls into it, the instrument, and the steps
/// of its wave and pulse programs that are sounding - -1 where there is none.</summary>
public readonly record struct VoicePosition(int Entry, int Transpose, int Pattern, int Row, int RowCall,
                                            int Instrument, int WaveStep, int PulseStep, bool Ended);

/// <summary>
/// Plays a <see cref="Score"/> as a C64 player would: call by call, each voice reading its rows,
/// running its instrument's programs and its effects, and writing the SID's registers. What
/// comes out is the timeline of writes - the call's own at the call's cycle, in the order made,
/// and any digi's spread over the cycles until the next call - which is what a score is checked
/// against: the original tune's own writes.
///
/// Modelled on GoatTracker's player, the common ground of C64 trackers: a row starts a note on
/// its first call; the hard restart quietens the voice a few calls before the next row's note;
/// a note's first call can write a control byte of its own before the wave program runs.
/// Registers are written when their value changes, except what a raw step writes, which is
/// written as it says.
/// </summary>
public sealed class ScorePlayer
{
    /// <summary>Jumps followed in one call before a program is taken to be stuck.</summary>
    private const int MaxJumps = 64;

    private readonly Score _score;
    private readonly VoiceState[] _voices;
    private readonly List<TimedWrite> _writes = [];
    private readonly List<TimedWrite> _streamWrites = [];

    /// <summary>What is on each register: what the player last wrote, 0 before it has - the SID
    /// starts with every register 0, so writing 0 to one changes nothing. $20 a chip.</summary>
    private readonly int[] _written;
    private readonly StreamState?[] _streams = new StreamState?[4];

    private long _cycle;
    private int _call;
    private int _between;
    private readonly List<TimedWrite> _rawBetween;
    private readonly int[] _before;
    private int _cyclesPerCall;
    private int _tempo;
    private (int First, int Second)? _funk;
    private readonly ChipState[] _chips;

    /// <summary>Each voice's row to come, for a player that reads it while the one before plays.</summary>
    private readonly Row?[] _nextRows;

    /// <summary>What a chip has besides its voices: filter, volume, and the filter program.</summary>
    private sealed class ChipState
    {
        public int ModeVolume;
        public int Cutoff;
        public int FilterControl;
        public Program Filter = Program.Stopped;
    }

    public ScorePlayer(Score score)
    {
        _score = score;
        _voices = [.. Enumerable.Range(0, 3 * score.Chips).Select(v => new VoiceState(v))];
        _chips = [.. Enumerable.Range(0, score.Chips).Select(_ => new ChipState())];
        _nextRows = new Row?[_voices.Length];
        _written = new int[0x20 * score.Chips];
        _before = new int[_written.Length];
        _cyclesPerCall = Math.Max(1, score.CyclesPerCall);
        _tempo = Math.Max(1, score.Tempo);
        _funk = score.FunkTempo is { } funk ? (_tempo, funk) : null;
        _chips[0].ModeVolume = (score.ModeVolume ?? 0) & 0xFF;
        for (int chip = 0; chip < _chips.Length; chip++)
        {
            if (score.FilterPrograms[chip] >= 0)
                _chips[chip].Filter = new Program(score.FilterPrograms[chip], 0, 0);
        }
        _rawBetween = [.. score.Raw.Between.OrderBy(w => w.Cycle)];
        _cycle = score.CallCycles is { Count: > 0 } cycles ? cycles[0] : score.FirstCall;

        foreach (var voice in _voices)
        {
            voice.Ended = score.Voices[voice.Index].Order.Count == 0;
            voice.Instrument = score.GoatTracker?.AtStart;
        }

        if (score.ModeVolume is not null)
            Write(0x18, _chips[0].ModeVolume);
        var init = new List<TimedWrite>(_writes);
        _writes.Clear();
        for (; _between < _rawBetween.Count && _rawBetween[_between].Cycle < _cycle; _between++)
            init.Add(_rawBetween[_between]);
        Init = init;
    }

    /// <summary>What is written before the first call.</summary>
    public IReadOnlyList<TimedWrite> Init { get; }

    /// <summary>The cycle the next call happens on.</summary>
    public long Cycle => _cycle;

    public int CyclesPerCall => _cyclesPerCall;

    /// <summary>The number of the next call, from 0.</summary>
    public int CallNumber => _call;

    /// <summary>Where <paramref name="voice"/> is after the last call.</summary>
    public VoicePosition PositionOf(int voice)
    {
        var v = _voices[voice];
        return new VoicePosition(v.Entry, v.Transpose, v.Pattern?.Number ?? -1, v.NextRow - 1, v.RowCall,
                                 v.Instrument?.Number ?? 0, v.Wave.Playing, v.Pulses.Playing, v.Ended);
    }

    /// <summary>The step of the first chip's filter program sounding after the last call; -1 for none.</summary>
    public int FilterStep => _chips[0].Filter.Playing;

    /// <summary>The step of <paramref name="chip"/>'s filter program sounding after the last call.</summary>
    public int FilterStepOf(int chip) => _chips[chip].Filter.Playing;

    /// <summary>The registers the score has, as it numbers them: $00-$18 of each chip.</summary>
    public static IEnumerable<int> Registers(int chips) =>
        Enumerable.Range(0, chips).SelectMany(chip => Enumerable.Range(chip * 0x20, 0x19));

    /// <summary>The last call's own writes - the music's and the raw layer's for that call.</summary>
    public IReadOnlyList<TimedWrite> CallWrites => _writes;

    /// <summary>The writes after the last call's own up to the next call: digis, and the raw
    /// layer's writes between calls.</summary>
    public IReadOnlyList<TimedWrite> BetweenWrites => _streamWrites;

    /// <summary>Plays one call: its writes, and the digi writes up to the next call, are then in
    /// <see cref="CallWrites"/> and <see cref="BetweenWrites"/>.</summary>
    public void Call() => Call(null);

    /// <summary>
    /// Plays one call, its raw writes decided by <paramref name="raw"/> - given the music's own
    /// writes for the call, it says which registers to write as given instead - rather than taken
    /// from the score. How a transcriber finds the raw layer: playing the score as it goes, and
    /// writing outright what the music gets wrong.
    /// </summary>
    public void Call(Func<int, IReadOnlyList<TimedWrite>, RawCall?>? raw)
    {
        _writes.Clear();
        Array.Copy(_written, _before, _written.Length);
        foreach (var voice in _voices)
            PlayVoice(voice);

        for (int c = 0; c < _chips.Length; c++)
        {
            var chip = _chips[c];
            StepFilter(c);
            Write(c * 0x20 + 0x15, chip.Cutoff & 0x07);
            Write(c * 0x20 + 0x16, (chip.Cutoff >> 3) & 0xFF);
            Write(c * 0x20 + 0x17, chip.FilterControl);
            Write(c * 0x20 + 0x18, chip.ModeVolume);
        }

        var given = raw is not null ? raw(_call, _writes) : _score.Raw.Calls.GetValueOrDefault(_call);
        if (given is not null)
            WriteRawCall(given);

        long next = _score.CallCycles is { } cycles && _call + 1 < cycles.Count ? cycles[_call + 1] : _cycle + _cyclesPerCall;
        PlayStreams(_cycle, next);
        for (; _between < _rawBetween.Count && _rawBetween[_between].Cycle < next; _between++)
            _streamWrites.Add(_rawBetween[_between]);
        _streamWrites.Sort((a, b) => a.Cycle.CompareTo(b.Cycle));
        _cycle = next;
        _call++;
    }

    /// <summary>A call's raw writes in place of the music's to the registers they replace - and the
    /// voices and the chip carried on from what is then on them.</summary>
    private void WriteRawCall(RawCall raw)
    {
        _writes.RemoveAll(w => raw.Replaces(w.Register));
        foreach (int r in Registers(_chips.Length))
        {
            if (!raw.Replaces(r))
                continue;
            _written[r] = _before[r];
            Carry(r, _before[r]);
        }

        foreach (var write in raw.Writes)
        {
            if (!IsRegister(write.Register))
                continue;
            _written[write.Register] = write.Value & 0xFF;
            _writes.Add(new TimedWrite(_cycle + write.Offset, write.Register, write.Value & 0xFF));
            Carry(write.Register, write.Value & 0xFF);
        }
    }

    // ------------------------------------------------------------------ voices

    private bool IsRegister(int register) => register >= 0 && register < 0x20 * _chips.Length && (register & 0x1F) <= 0x18;

    private sealed class VoiceState(int index)
    {
        public int Index { get; } = index;

        /// <summary>The chip the voice is on.</summary>
        public int Chip => Index / 3;

        /// <summary>Its first register, as the score numbers them.</summary>
        public int Base => Score.RegisterOf(Index, 0);

        public bool Ended;
        public int Entry = -1;
        public int RepeatLeft;
        public Pattern? Pattern;
        public int NextRow;
        public int Transpose;

        public Row Row = Row.Hold;
        public int RowCall;
        public int RowCalls;
        public int? Tempo;
        public bool FunkSecond;

        public Instrument? Instrument;
        public int Note;
        public int Frequency;

        /// <summary>How far slides, glides and vibrato have moved the pitch from <see cref="Frequency"/>, where the wave
        /// program and the note have it: both together sound. GoatTracker has but the one, and leaves this at 0.</summary>
        public int Bend;
        public int Pulse;
        public int Control;
        public bool Gate;
        public int AttackDecay;
        public int SustainRelease;
        public int Detune;

        public Program Wave = Program.Stopped;
        public Program Pulses = Program.Stopped;

        /// <summary>What runs a step of its wave and its pulse program, made once for the voice.</summary>
        public Func<TableStep, (int Calls, int Add)>? RunWave, RunPulse;
        public Action<int>? HoldPulse;

        /// <summary>The note's first call writes the instrument's first control byte.</summary>
        public bool FirstCall;

        /// <summary>The note's frequency, from the call after a first control byte's.</summary>
        public int? PendingFrequency;

        public bool OnFirstCall => FirstCall && CallsSinceNote == 0;

        /// <summary>A note started with the gate already on: off and on again in the same call.</summary>
        public bool Retrigger;

        public int CallsSinceNote;

        /// <summary>The pitch is on its way to the note's: the bend goes back to 0.</summary>
        public bool Gliding;
        public int GlideSpeed;
        public bool GlideWaits;
        public int VibratoCall;

        /// <summary>As GoatTracker plays: the note its wave program set last.</summary>
        public int LastNote;

        /// <summary>How far out of tune its wave program has its notes: one glided or tied to is too.</summary>
        public int OutOfTune;

        /// <summary>As GoatTracker plays: the calls its instrument's vibrato still waits, where a vibrato is in its
        /// swing, and whether the wave table has seen to the pitch in this call.</summary>
        public int VibratoWait;
        public byte Swing;

        /// <summary>The vibrato with a shape that the voice has, the run of it that sounds and the calls left of that.</summary>
        public Vibrato? Vibrato;
        public int SwingRun, SwingLeft;

        /// <summary>That is one its row brought, not its instrument's.</summary>
        public bool RowsVibrato;

        /// <summary>The one its row brings later, and the calls until then, while the one before it goes on.</summary>
        public Vibrato? NextVibrato;
        public int NextVibratoWait;

        public bool PitchSet;

        public int NoteAtCall = -1;
        public int CutAtCall = -1;
    }

    /// <summary>A program's place in its table: the step to run next, the calls the one sounding
    /// has left, what it adds a call, and the step sounding - kept when the program stops on it.</summary>
    private readonly record struct Program(int Step, int CallsLeft, int Add, int Playing = -1)
    {
        public static Program Stopped { get; } = new(-1, 0, 0);

        public bool Running => Step >= 0;
    }

    private void PlayVoice(VoiceState voice)
    {
        if (voice.Ended)
            return;

        if (voice.RowCall >= voice.RowCalls && !StartRow(voice))
            return;

        int call = voice.RowCall;
        if (call == voice.NoteAtCall)
            StartNote(voice);

        if (_score.GoatTracker is { } ways)
        {
            GoOnAsGoatTracker(voice, call, ways);
            voice.CallsSinceNote++;
            voice.RowCall++;
            return;
        }

        if (!OnFirstCall(voice) && voice.PendingFrequency is { } pending)
        {
            voice.Frequency = pending;
            voice.PendingFrequency = null;
        }

        Glide(voice);
        PitchEffects(voice, call);
        Vibrate(voice);

        if (!OnFirstCall(voice))
        {
            StepWave(voice);
            StepPulse(voice);
        }

        if (call == voice.CutAtCall)
            voice.Gate = false;

        HardRestartBeforeNextNote(voice, call);
        WriteVoice(voice);

        voice.CallsSinceNote++;
        voice.RowCall++;
    }

    /// <summary>The rest of a call the way GoatTracker's player has it: the wave table first, the row's command only
    /// where that leaves the pitch alone, then the pulse and the row to come.</summary>
    private void GoOnAsGoatTracker(VoiceState voice, int call, GoatTrackerWays ways)
    {
        if (!OnFirstCall(voice))
        {
            voice.PitchSet = false;
            StepWave(voice);
            if (!voice.PitchSet && (call > 0 || !ways.PitchRests))
                Command(voice, voice.Row.Effects.FirstOrDefault(e => e is Portamento or TonePortamento or VibratoEffect));
        }

        bool reads = voice.RowCalls - call == voice.Instrument?.GateTimer;
        // The pulse rests on a pattern's first call too.
        bool rests = ways.PulseRests && (reads || (call == 0 && voice.NextRow == 1));
        if (!OnFirstCall(voice) && !rests)
            StepPulse(voice);
        if (reads)
            ReadNextRow(voice);
        WriteVoice(voice);
    }

    /// <summary>One call of a command that moves the pitch, or without one of the instrument's own vibrato.</summary>
    private void Command(VoiceState voice, Effect? command)
    {
        switch (command)
        {
            case Portamento e:
                voice.Frequency = (voice.Frequency + (e.Shared is { } halved ? Math.Sign(e.Speed) * (StepUp(voice) >> halved) : e.Speed)) & 0xFFFF;
                break;

            case TonePortamento e:
                int apart = NoteFrequency(voice, voice.Note) - voice.Frequency;
                if (apart > 0 ? apart > e.Speed && e.Speed > 0 : -apart >= e.Speed && e.Speed > 0)
                    voice.Frequency += apart > 0 ? e.Speed : -e.Speed;
                else
                    // There: the note is set anew, and a vibrato after it swings from its beginning.
                    (voice.Frequency, voice.Swing, voice.LastNote) = (voice.Frequency + apart, 0, voice.Note);
                break;

            case VibratoEffect e:
                Swing(voice, e.Speed, e.Own?.Shared is { } share ? StepUp(voice) >> share : e.Depth);
                break;

            case null when voice.Instrument?.Vibrato is { } vibrato:
                if (voice.VibratoWait > 0)
                    voice.VibratoWait--;
                else
                    Swing(voice, vibrato.Speed, vibrato.Shared is { } shared ? StepUp(voice) >> shared : vibrato.Depth);
                break;
        }
    }

    /// <summary>From the note a voice's wave program set last to the next one up.</summary>
    private int StepUp(VoiceState voice) => Math.Max(0, NoteFrequency(voice, voice.LastNote + 1) - NoteFrequency(voice, voice.LastNote));

    /// <summary>One call of GoatTracker's vibrato: a count that goes up by two, turns round past
    /// <paramref name="speed"/>, and says by its lowest bit which way the pitch goes.</summary>
    private static void Swing(VoiceState voice, int speed, int depth)
    {
        if (voice.Swing < 0x80 && voice.Swing > speed)
            voice.Swing ^= 0xFF;
        voice.Swing += 2;
        voice.Frequency = (voice.Frequency + ((voice.Swing & 1) == 0 ? depth : -depth)) & 0xFFFF;
    }

    /// <summary>The row after the one playing is read: its gate goes off or on already, and so does that of its note's
    /// hard restart, which is its own instrument's - but for a note glided to, which nothing is let go for.</summary>
    private void ReadNextRow(VoiceState voice)
    {
        if (_nextRows[voice.Index] is not { } row)
            return;
        switch (row.Note.Kind)
        {
            case RowNoteKind.GateOff:
                voice.Gate = false;
                break;
            case RowNoteKind.GateOn:
                voice.Gate = true;
                break;
            case RowNoteKind.Note when !row.Effects.Any(e => e is TonePortamento):
                var instrument = row.Instrument > 0 ? _score.InstrumentNumber(row.Instrument) : voice.Instrument;
                if (instrument is null or { HardRestart: HardRestartKind.None })
                    break;
                voice.Gate = false;
                if (instrument.HardRestart == HardRestartKind.Envelope)
                    (voice.AttackDecay, voice.SustainRelease) = (instrument.HardRestartEnvelope >> 8 & 0xFF, instrument.HardRestartEnvelope & 0xFF);
                break;
        }
    }

    /// <summary>The voice's next row: its length, and its note and effects - now, or later in the
    /// row with a note delay. False when the voice has nothing more to play.</summary>
    private bool StartRow(VoiceState voice)
    {
        if (NextRow(voice, advance: true) is not { } row)
        {
            voice.Ended = true;
            return false;
        }

        voice.Row = row;
        if (_score.GoatTracker is not null)
            _nextRows[voice.Index] = NextRow(voice, advance: false);
        voice.RowCall = 0;
        voice.RowCalls = RowLength(voice, row);
        voice.CutAtCall = row.Effects.OfType<NoteCut>().Select(c => c.Calls).DefaultIfEmpty(-1).First();
        int delay = row.Effects.OfType<NoteDelay>().Select(d => d.Calls).DefaultIfEmpty(0).First();
        voice.NoteAtCall = Math.Clamp(delay, 0, Math.Max(0, voice.RowCalls - 1));
        voice.VibratoCall = 0;
        return true;
    }

    /// <summary>Calls the row lasts: its own, or the voice's tempo, or funk tempo's in turn.</summary>
    private int RowLength(VoiceState voice, Row row)
    {
        if (row.Calls is { } calls)
            return Math.Max(1, calls);

        if (voice.Tempo is { } own)
            return own;

        if (_funk is { } funk)
        {
            voice.FunkSecond = !voice.FunkSecond;
            return Math.Max(1, voice.FunkSecond ? funk.First : funk.Second);
        }

        return _tempo;
    }

    /// <summary>A place in a voice's order list: the entry, the repeats of its pattern left, the
    /// pattern, its next row and the entry's transposition.</summary>
    private readonly record struct Place(int Entry, int RepeatLeft, Pattern? Pattern, int Next, int Transpose);

    private static Place PlaceOf(VoiceState voice) => new(voice.Entry, voice.RepeatLeft, voice.Pattern, voice.NextRow, voice.Transpose);

    /// <summary>Calls a row still to come will last, as <see cref="RowLength"/> will make it.</summary>
    private int LengthAhead(VoiceState voice, Row row, ref bool funkSecond)
    {
        if (row.Calls is { } calls)
            return Math.Max(1, calls);
        if (voice.Tempo is { } own)
            return own;
        if (_funk is { } funk)
        {
            funkSecond = !funkSecond;
            return Math.Max(1, funkSecond ? funk.First : funk.Second);
        }
        return _tempo;
    }

    /// <summary>The row after the voice's current one, through the order list - taking it when
    /// <paramref name="advance"/>, only looking otherwise.</summary>
    private Row? NextRow(VoiceState voice, bool advance)
    {
        if (RowAt(voice, PlaceOf(voice)) is not { } found)
            return null;

        if (advance)
        {
            var after = found.After;
            voice.Entry = after.Entry;
            voice.RepeatLeft = after.RepeatLeft;
            voice.Pattern = after.Pattern;
            voice.NextRow = after.Next;
            voice.Transpose = after.Transpose;
        }
        return found.Row;
    }

    /// <summary>The rows after the voice's current one, in turn, without taking any.</summary>
    private IEnumerable<Row> UpcomingRows(VoiceState voice)
    {
        var place = PlaceOf(voice);
        while (RowAt(voice, place) is { } found)
        {
            yield return found.Row;
            place = found.After;
        }
    }

    /// <summary>The row at <paramref name="at"/> - on into the next entries of the order list when
    /// its pattern is done - and the place after it.</summary>
    private (Row Row, Place After)? RowAt(VoiceState voice, Place at)
    {
        var order = _score.Voices[voice.Index].Order;
        var (entry, repeatLeft, pattern, next, transpose) = at;

        for (int guard = 0; guard < order.Count * 2 + 4; guard++)
        {
            if (pattern is not null && next < pattern.Rows.Count)
                return (pattern.Rows[next], new Place(entry, repeatLeft, pattern, next + 1, transpose));

            if (pattern is not null && repeatLeft > 1)
            {
                repeatLeft--;
                next = 0;
                continue;
            }

            entry++;
            if (entry >= order.Count)
                entry = _score.Voices[voice.Index].LoopTo;
            if (entry < 0 || entry >= order.Count)
                return null;

            var orderEntry = order[entry];
            pattern = _score.PatternNumber(orderEntry.Pattern);
            repeatLeft = Math.Max(1, orderEntry.Repeat);
            transpose = orderEntry.Transpose;
            next = 0;
        }

        return null;
    }

    /// <summary>The row's note, instrument and effects take hold.</summary>
    private void StartNote(VoiceState voice)
    {
        var row = voice.Row;
        if (row.Instrument > 0 && _score.InstrumentNumber(row.Instrument) is { } instrument)
            voice.Instrument = instrument;

        var glide = row.Effects.OfType<TonePortamento>().FirstOrDefault();
        switch (row.Note.Kind)
        {
            case RowNoteKind.Note when glide is not null && _score.GoatTracker is not null:
                voice.Note = Math.Clamp(row.Note.Note + voice.Transpose, 0, _score.NoteTable.Length - 1);
                voice.VibratoWait = voice.Instrument?.Vibrato?.Delay ?? 0;
                break;

            case RowNoteKind.Note when _score.GoatTracker is not null && voice.Instrument is { } played:
                TriggerAsGoatTracker(voice, played, Math.Clamp(row.Note.Note + voice.Transpose, 0, _score.NoteTable.Length - 1));
                break;

            case RowNoteKind.Note when glide is not null:
                voice.Note = Math.Clamp(row.Note.Note + voice.Transpose, 0, _score.NoteTable.Length - 1);
                int target = (NoteFrequency(voice, voice.Note) + voice.OutOfTune) & 0xFFFF;
                voice.Bend = glide.Speed == 0 ? 0 : Sounding(voice) - target;
                voice.Frequency = target;
                voice.Gliding = glide.Speed != 0;
                voice.GlideSpeed = glide.Speed;
                voice.GlideWaits = !glide.AtOnce;
                Begin(voice, voice.Instrument?.Vibrato);
                break;

            case RowNoteKind.Note:
                Trigger(voice, Math.Clamp(row.Note.Note + voice.Transpose, 0, _score.NoteTable.Length - 1));
                break;

            case RowNoteKind.GateOff:
                voice.Gate = false;
                break;

            case RowNoteKind.GateOn:
                voice.Gate = true;
                break;
        }

        foreach (var effect in row.Effects)
            Apply(voice, effect);
    }

    /// <summary>A note from its beginning: the gate on, the instrument's envelope and programs.</summary>
    private void Trigger(VoiceState voice, int note)
    {
        voice.Retrigger = voice.Gate;
        voice.Gliding = false;
        voice.Frequency = Sounding(voice);
        voice.Bend = 0;
        voice.OutOfTune = 0;
        Begin(voice, voice.Instrument?.Vibrato);
        voice.FirstCall = false;
        voice.PendingFrequency = null;
        voice.Note = note;
        voice.Gate = true;
        voice.CallsSinceNote = 0;
        voice.VibratoCall = 0;

        int frequency = NoteFrequency(voice, note);
        if (voice.Instrument is not { } instrument)
        {
            voice.Frequency = frequency;
            return;
        }

        voice.AttackDecay = instrument.AttackDecay;
        voice.SustainRelease = instrument.SustainRelease;
        voice.Wave = instrument.WaveProgram >= 0 ? new Program(instrument.WaveProgram, 0, 0) : Program.Stopped;
        if (instrument.PulseProgram >= 0)
            voice.Pulses = new Program(instrument.PulseProgram, 0, 0);
        if (instrument.FilterProgram >= 0)
            _chips[voice.Chip].Filter = new Program(instrument.FilterProgram, 0, 0);
        voice.FirstCall = instrument.FirstControl is not null;
        if (voice.FirstCall)
            voice.PendingFrequency = frequency;
        else if (!StartsAsBefore(instrument))
            voice.Frequency = frequency;
    }

    /// <summary>The wave program's first step leaves the pitch alone: the note before's sounds on until the next.</summary>
    private bool StartsAsBefore(Instrument instrument)
    {
        int step = instrument.WaveProgram;
        while (step >= 0 && step < _score.WaveTable.Count && _score.WaveTable[step] is EffectStep)
            step++;
        return step >= 0 && step < _score.WaveTable.Count && _score.WaveTable[step] is WaveStep { Pitch: null };
    }

    /// <summary>A note from its beginning as GoatTracker has it: its first call sets the envelope and the first control byte
    /// alone. That byte may also leave the voice's as it is, 0, or set only its gate, $FE and $FF.</summary>
    private static void TriggerAsGoatTracker(VoiceState voice, Instrument instrument, int note)
    {
        voice.Note = note;
        voice.FirstCall = true;
        voice.CallsSinceNote = 0;
        int first = instrument.FirstControl ?? 0;
        if (first >= 0xFE)
        {
            voice.Gate = (first & 1) != 0;
        }
        else if (first > 0)
        {
            voice.Control = first;
            voice.Gate = true;
        }
        (voice.AttackDecay, voice.SustainRelease) = (instrument.AttackDecay, instrument.SustainRelease);
        voice.Wave = new Program(instrument.WaveProgram, 0, 0);
        if (instrument.PulseProgram >= 0)
            voice.Pulses = new Program(instrument.PulseProgram, 0, 0);
        voice.VibratoWait = instrument.Vibrato?.Delay ?? 0;
    }

    private static bool OnFirstCall(VoiceState voice) => voice.OnFirstCall;

    private int NoteFrequency(VoiceState voice, int note) =>
        (_score.NoteTable[Math.Clamp(note, 0, _score.NoteTable.Length - 1)] + voice.Detune) & 0xFFFF;

    /// <summary>A one-time effect; the pitch effects are run call by call in <see cref="PitchEffects"/>.</summary>
    private void Apply(VoiceState voice, Effect effect)
    {
        switch (effect)
        {
            case SetAttackDecay e: voice.AttackDecay = e.Value & 0xFF; break;
            case SetSustainRelease e: voice.SustainRelease = e.Value & 0xFF; break;
            case SetControl e: voice.Control = e.Value & 0xFF; break;
            case SetWaveProgram e: voice.Wave = new Program(e.Step, 0, 0); break;
            case Portamento when _score.GoatTracker is not null: voice.Swing = 0; break;
            case SetPulseProgram e: voice.Pulses = new Program(e.Step, 0, 0); break;
            case SetFilterProgram e: _chips[voice.Chip].Filter = new Program(e.Step, 0, 0); break;
            case FilterControl e: _chips[voice.Chip].FilterControl = e.Value & 0xFF; break;
            case FilterCutoff e: _chips[voice.Chip].Cutoff = e.Value & 0x7FF; break;
            case MasterVolume e: _chips[voice.Chip].ModeVolume = (_chips[voice.Chip].ModeVolume & 0xF0) | (e.Value & 0x0F); break;
            case FilterMode e: _chips[voice.Chip].ModeVolume = (e.Value & 0xF0) | (_chips[voice.Chip].ModeVolume & 0x0F); break;
            case FunkTempo e: _funk = (Math.Max(1, e.First), Math.Max(1, e.Second)); break;
            case Tempo { ThisVoiceOnly: true } e: voice.Tempo = Math.Max(1, e.Calls); break;
            case Tempo e:
                _tempo = Math.Max(1, e.Calls);
                _funk = null;
                foreach (var each in _voices)
                    each.Tempo = null;
                break;
            case CallRate e: _cyclesPerCall = Math.Max(1, e.Cycles); break;
            case Detune e: voice.Detune = e.Amount; break;
            case SetFrequency e: (voice.Frequency, voice.Bend) = (e.Value & 0xFFFF, 0); break;
            case VibratoEffect e when _score.GoatTracker is null && (e.Own is not null || e.Depth == 0):
                if (voice.Vibrato is not null && e.Own is { Delay: > 0 } later)
                    (voice.NextVibrato, voice.NextVibratoWait) = (later with { Delay = 0 }, later.Delay);
                else
                    Begin(voice, e.Own, fromRow: true);
                break;
            case SetPulse e:
                voice.Pulse = e.Value & 0xFFF;
                // The sweep of the note before ends with it, where the instrument has none of its own.
                if (voice.Instrument is not { PulseProgram: >= 0 })
                    voice.Pulses = new Program(-1, 0, 0);
                break;
            case PlaySample e: StartStream(e); break;
        }
    }

    /// <summary>A glide to its note, a call at a time from the call after its row's note, over as
    /// many rows as it takes - a new note started cuts it short.</summary>
    private static void Glide(VoiceState voice)
    {
        if (!voice.Gliding)
            return;
        if (voice.GlideWaits)
        {
            voice.GlideWaits = false;
            return;
        }

        voice.Bend = voice.Bend < 0
            ? Math.Min(0, voice.Bend + voice.GlideSpeed)
            : Math.Max(0, voice.Bend - voice.GlideSpeed);
        voice.Gliding = voice.Bend != 0;
    }

    /// <summary>The pitch as it sounds: where the note and the wave program have it, bent.</summary>
    private static int Sounding(VoiceState voice) => (voice.Frequency + voice.Bend) & 0xFFFF;

    /// <summary>The voice has <paramref name="vibrato"/> from here on, if it is one with a shape; else none of that kind.</summary>
    private static void Begin(VoiceState voice, Vibrato? vibrato, bool fromRow = false)
    {
        voice.RowsVibrato = fromRow;
        voice.NextVibrato = null;
        voice.Vibrato = vibrato is { Shape.Count: > 0 } ? vibrato : null;
        voice.VibratoWait = vibrato?.Delay ?? 0;
        (voice.SwingRun, voice.SwingLeft) = (-1, 0);
    }

    /// <summary>One call of a vibrato with a shape.</summary>
    private void Vibrate(VoiceState voice)
    {
        if (voice.NextVibrato is { } next && voice.NextVibratoWait-- == 0)
            Begin(voice, next, fromRow: true);
        if (voice.Vibrato is not { Shape: { } shape } vibrato)
            return;
        if (voice.VibratoWait > 0)
        {
            voice.VibratoWait--;
            return;
        }
        if (voice.SwingLeft == 0)
        {
            voice.SwingRun = voice.SwingRun + 1 < shape.Count ? voice.SwingRun + 1 : vibrato.LoopTo;
            if (voice.SwingRun < 0)
            {
                voice.Vibrato = null;
                return;
            }
            voice.SwingLeft = shape[voice.SwingRun].Calls;
        }
        voice.SwingLeft--;
        int depth = vibrato.Shared is { } shared ? (NoteFrequency(voice, voice.Note + 1) - NoteFrequency(voice, voice.Note)) >> shared : vibrato.Depth;
        voice.Bend += shape[voice.SwingRun].Times * depth;
    }

    /// <summary>Portamento, vibrato and arpeggio, a call at a time; without any and without a glide,
    /// the instrument's own vibrato once its delay is past. A slide is the end of a vibrato that has a shape, but for one
    /// the row has wait until after it.</summary>
    private void PitchEffects(VoiceState voice, int call)
    {
        bool pitched = voice.Gliding;
        foreach (var effect in voice.Row.Effects)
        {
            if (effect is Portamento slide)
            {
                pitched = true;
                if (call >= slide.From && (slide.Calls is not { } calls || call < slide.From + calls))
                {
                    voice.Bend += slide.Speed;
                    if (!voice.RowsVibrato || voice.VibratoWait == 0)
                        voice.Vibrato = null;
                }
                continue;
            }
            if (call == 0 && voice.NoteAtCall == 0)
                continue;
            switch (effect)
            {
                case VibratoEffect { Own: null } e:
                    Wobble(voice, e.Speed, e.Depth);
                    pitched = true;
                    break;

                case Arpeggio e:
                    int step = (call % 3) switch { 0 => 0, 1 => e.First, _ => e.Second };
                    voice.Frequency = NoteFrequency(voice, voice.Note + step);
                    pitched = true;
                    break;
            }
        }

        if (!pitched && (call > 0 || voice.NoteAtCall > 0) && voice.Instrument?.Vibrato is { Shape: null } vibrato && voice.CallsSinceNote >= vibrato.Delay)
            Wobble(voice, vibrato.Speed, vibrato.Depth);
    }

    /// <summary>One call of vibrato: up a quarter period, down a half, up a quarter - round the
    /// note's pitch and back.</summary>
    private static void Wobble(VoiceState voice, int speed, int depth)
    {
        speed = Math.Max(1, speed);
        int quarter = voice.VibratoCall / speed % 4;
        voice.Bend += quarter is 0 or 3 ? depth : -depth;
        voice.VibratoCall++;
    }

    /// <summary>When the calls to the next note's start reach the instrument's gate timer, the
    /// gate goes off - and the envelope falls, for an envelope hard restart - so the next note's
    /// attack starts clean. The next note may start later in this row, or in a row after held
    /// ones, delayed or not; a note glided to is not restarted, and a note's own first call is
    /// never its hard restart.</summary>
    private void HardRestartBeforeNextNote(VoiceState voice, int call)
    {
        if (voice.Instrument is not { GateTimer: > 0 } instrument || instrument.HardRestart == HardRestartKind.None)
            return;

        int until;
        if (voice.Row.Note.Kind == RowNoteKind.Note && call < voice.NoteAtCall)
        {
            if (voice.Row.Effects.Any(e => e is TonePortamento))
                return;
            until = voice.NoteAtCall - call;
        }
        else
        {
            if (call == voice.NoteAtCall && voice.Row.Note.Kind == RowNoteKind.Note)
                return;

            until = voice.RowCalls - call;
            bool funkSecond = voice.FunkSecond, found = false;
            foreach (var row in UpcomingRows(voice))
            {
                if (row.Note.Kind == RowNoteKind.Note)
                {
                    if (row.Effects.Any(e => e is TonePortamento))
                        return;
                    until += row.Effects.OfType<NoteDelay>().Select(d => d.Calls).DefaultIfEmpty(0).First();
                    found = true;
                    break;
                }
                if (row.Note.Kind is not (RowNoteKind.Hold or RowNoteKind.GateOff) || until > instrument.GateTimer)
                    return;
                until += LengthAhead(voice, row, ref funkSecond);
            }
            if (!found)
                return;
        }

        if (until != instrument.GateTimer)
            return;

        voice.Gate &= instrument.HardRestart == HardRestartKind.EnvelopeAlone;
        voice.Control = instrument.HardRestartControl ?? voice.Control;
        if (instrument.HardRestart is HardRestartKind.Envelope or HardRestartKind.EnvelopeAlone)
        {
            voice.AttackDecay = (instrument.HardRestartEnvelope >> 8) & 0xFF;
            voice.SustainRelease = instrument.HardRestartEnvelope & 0xFF;
        }
    }

    // ------------------------------------------------------------------ programs

    private void StepWave(VoiceState voice) =>
        voice.Wave = Step(voice.Wave, _score.WaveTable, voice.RunWave ??= WaveRunner(voice), static _ => { });

    private Func<TableStep, (int Calls, int Add)> WaveRunner(VoiceState voice) => step =>
    {
        switch (step)
        {
            case WaveStep wave:
                if (wave.Control is { } control)
                    voice.Control = control & 0xFF;
                if (wave.Pitch is { } pitch)
                {
                    (voice.PitchSet, voice.Swing) = (true, 0);
                    voice.LastNote = pitch.Kind == PitchKind.Relative ? (voice.Note + pitch.Value) & 0x7F : pitch.Value;
                    voice.Frequency = pitch.Kind switch
                    {
                        PitchKind.Relative when _score.GoatTracker is not null => NoteFrequency(voice, voice.LastNote),
                        PitchKind.Relative => (NoteFrequency(voice, voice.Note + pitch.Value) + pitch.Detune) & 0xFFFF,
                        PitchKind.Absolute => (NoteFrequency(voice, pitch.Value) + pitch.Detune) & 0xFFFF,
                        PitchKind.Offset => (NoteFrequency(voice, voice.Note) + pitch.Value) & 0xFFFF,
                        _ => pitch.Value & 0xFFFF,
                    };
                    voice.OutOfTune = pitch.Detune;
                }
                return (Math.Max(1, wave.Calls), 0);

            case EffectStep effect:
                Apply(voice, effect.Effect);
                if (_score.GoatTracker is not null)
                {
                    // A command of the wave table's takes the place of the row's in its call.
                    if (effect.Effect is Portamento or TonePortamento or VibratoEffect)
                        Command(voice, effect.Effect);
                    voice.PitchSet = true;
                }
                return (effect.Calls, 0);

            case RawStep raw:
                WriteRaw(voice.Chip, voice, raw.Writes);
                return (Math.Max(1, raw.Calls), 0);

            default:
                return (1, 0);
        }
    };

    private void StepPulse(VoiceState voice) =>
        voice.Pulses = Step(voice.Pulses, _score.PulseTable, voice.RunPulse ??= PulseRunner(voice), voice.HoldPulse ??= PulseHolder(voice));

    private Action<int> PulseHolder(VoiceState voice) => add => voice.Pulse = Swept(voice.Pulse, add);

    /// <summary>A pulse width moved by <paramref name="add"/>. One kept in eight bits is moved by them, the carry coming round
    /// from the highest to the lowest.</summary>
    private int Swept(int width, int add)
    {
        if (_score.GoatTracker is not { SimplePulse: true })
            return (width + add) & 0xFFF;
        int sum = (width >> 4 & 0xFF) + (add >= 0 ? add >> 4 : 0xFF - (-add >> 4));
        sum = (sum & 0xFF) + (sum >> 8);
        return (sum << 4) | (sum >> 4);
    }

    private Func<TableStep, (int Calls, int Add)> PulseRunner(VoiceState voice) => step =>
    {
        switch (step)
        {
            case PulseStep pulse:
                if (pulse.Width is { } width)
                    voice.Pulse = width & 0xFFF;
                else
                    voice.Pulse = Swept(voice.Pulse, pulse.Add);
                return (Math.Max(1, pulse.Calls), pulse.Add);

            case EffectStep effect:
                Apply(voice, effect.Effect);
                return (0, 0);

            default:
                return (1, 0);
        }
    };

    private void StepFilter(int c)
    {
        var chip = _chips[c];
        chip.Filter = Step(chip.Filter, _score.FilterTable, step =>
        {
            switch (step)
            {
                case FilterStep filter:
                    if (filter.Control is { } control)
                        chip.FilterControl = control & 0xFF;
                    if (filter.Mode is { } mode)
                        chip.ModeVolume = (mode & 0xF0) | (chip.ModeVolume & 0x0F);
                    if (filter.Cutoff is { } cutoff)
                        chip.Cutoff = cutoff & 0x7FF;
                    else
                        chip.Cutoff = (chip.Cutoff + filter.Add) & 0x7FF;
                    return (Math.Max(1, filter.Calls), filter.Add);

                case EffectStep effect:
                    Apply(_voices[c * 3], effect.Effect);
                    return (0, 0);

                case RawStep raw:
                    WriteRaw(c, null, raw.Writes);
                    return (Math.Max(1, raw.Calls), 0);

                default:
                    return (1, 0);
            }
        }, add => chip.Cutoff = (chip.Cutoff + add) & 0x7FF);
    }

    /// <summary>
    /// One call of a program. A step still holding takes its add again; otherwise the next step
    /// runs - following jumps, and running zero-call steps (effects) along the way - and says how
    /// many calls it holds and what it adds on each of the later ones.
    /// </summary>
    private static Program Step(Program program, List<TableStep> table,
                                Func<TableStep, (int Calls, int Add)> run, Action<int> hold)
    {
        if (!program.Running)
            return program;

        if (program.CallsLeft > 0)
        {
            hold(program.Add);
            return program with { CallsLeft = program.CallsLeft - 1 };
        }

        int at = program.Step;
        var stopped = Program.Stopped with { Playing = program.Playing };
        for (int jumps = 0; jumps < MaxJumps; jumps++)
        {
            if (at < 0 || at >= table.Count)
                return stopped;

            if (table[at] is JumpStep jump)
            {
                if (jump.To < 0)
                    return stopped;
                at = jump.To;
                continue;
            }

            var (calls, add) = run(table[at]);
            if (calls == 0)
            {
                at++;
                continue;
            }

            return new Program(at + 1, calls - 1, add, at);
        }

        return stopped;
    }

    // ------------------------------------------------------------------ writing

    private void WriteVoice(VoiceState voice)
    {
        int b = voice.Base;
        int frequency = Sounding(voice);
        Write(b + 0, frequency & 0xFF);
        Write(b + 1, frequency >> 8);
        Write(b + 2, voice.Pulse & 0xFF);
        Write(b + 3, (voice.Pulse >> 8) & 0x0F);
        Write(b + 5, voice.AttackDecay);
        Write(b + 6, voice.SustainRelease);

        int control = OnFirstCall(voice) && _score.GoatTracker is null && voice.Instrument?.FirstControl is { } first
            ? first & 0xFF
            : voice.Control & (voice.Gate ? 0xFF : 0xFE);

        // A note started with the gate still on: off and on again in this call, so the envelope
        // starts its attack - the way a player restarts a note without leaving a frame of silence.
        if (voice.Retrigger && (control & 1) != 0 && _written[b + 4] is var last && (last & 1) != 0)
            Write(b + 4, last & 0xFE, force: true);
        voice.Retrigger = false;
        Write(b + 4, control);
    }

    /// <summary>A raw step's writes, as written, and the voice and chip state carried on from them:
    /// registers 0-6 the voice's own, the others <paramref name="chip"/>'s.</summary>
    private void WriteRaw(int chip, VoiceState? voice, IReadOnlyList<(int Register, int Value)> writes)
    {
        foreach (var (register, value) in writes)
        {
            if (register is < 0 or > 0x18)
                continue;
            int target = register <= 6 && voice is not null ? voice.Base + register : chip * 0x20 + register;

            Write(target, value & 0xFF, force: true);
            Carry(target, value);
        }
    }

    /// <summary>The voice or chip state a write to <paramref name="target"/> sets.</summary>
    private void Carry(int target, int value)
    {
        var chip = _chips[target >> 5];
        int register = target & 0x1F;
        {
            int offset = register % 7;
            var owner = register < 0x15 ? _voices[(target >> 5) * 3 + register / 7] : null;
            switch (register)
            {
                case < 0x15 when offset == 0: owner!.Frequency = ((Sounding(owner) & 0xFF00) | (value & 0xFF)) - owner.Bend; break;
                case < 0x15 when offset == 1: owner!.Frequency = ((Sounding(owner) & 0x00FF) | ((value & 0xFF) << 8)) - owner.Bend; break;
                case < 0x15 when offset == 2: owner!.Pulse = (owner.Pulse & 0xF00) | (value & 0xFF); break;
                case < 0x15 when offset == 3: owner!.Pulse = (owner.Pulse & 0x0FF) | ((value & 0x0F) << 8); break;
                case < 0x15 when offset == 4:
                    owner!.Control = value & 0xFF;
                    owner.Gate = (value & 1) != 0;
                    break;
                case < 0x15 when offset == 5: owner!.AttackDecay = value & 0xFF; break;
                case < 0x15: owner!.SustainRelease = value & 0xFF; break;
                case 0x15: chip.Cutoff = (chip.Cutoff & 0x7F8) | (value & 0x07); break;
                case 0x16: chip.Cutoff = (chip.Cutoff & 0x007) | ((value & 0xFF) << 3); break;
                case 0x17: chip.FilterControl = value & 0xFF; break;
                default: chip.ModeVolume = value & 0xFF; break;
            }
        }
    }

    /// <summary>The bits of each register the SID keeps: the pulse width's high register has four,
    /// the cutoff's low three. A value differing only in the others changes nothing.</summary>
    private static readonly int[] Used = [.. Enumerable.Range(0, 0x19).Select(r => r switch
    {
        3 or 10 or 17 => 0x0F,
        0x15 => 0x07,
        _ => 0xFF,
    })];

    /// <summary>The bits of <paramref name="register"/> the SID keeps - on any chip.</summary>
    public static int UsedBits(int register) => Used[Math.Min(0x18, register & 0x1F)];

    private void Write(int register, int value, bool force = false)
    {
        int used = UsedBits(register);
        if (!force && (_written[register] & used) == (value & used))
            return;

        _written[register] = value;
        _writes.Add(new TimedWrite(_cycle, register, value));
    }

    // ------------------------------------------------------------------ digis

    private sealed class StreamState(Sample sample, double next)
    {
        public Sample Sample { get; } = sample;
        public double Next { get; set; } = next;
        public int Position { get; set; }
    }

    private void StartStream(PlaySample play)
    {
        int stream = Math.Clamp(play.Stream, 0, _streams.Length - 1);
        _streams[stream] = play.Sample >= 0 && play.Sample < _score.Samples.Count
            ? new StreamState(_score.Samples[play.Sample], _cycle)
            : null;
    }

    /// <summary>Every stream's values falling from <paramref name="from"/> up to <paramref name="to"/>.</summary>
    private void PlayStreams(long from, long to)
    {
        _streamWrites.Clear();
        for (int s = 0; s < _streams.Length; s++)
        {
            if (_streams[s] is not { } stream)
                continue;

            var sample = stream.Sample;
            while (stream.Next < to)
            {
                if (stream.Position >= sample.Values.Length)
                {
                    if (sample.LoopFrom < 0 || sample.LoopFrom >= sample.Values.Length)
                    {
                        _streams[s] = null;
                        break;
                    }
                    stream.Position = sample.LoopFrom;
                }

                int value = sample.Values[stream.Position++];
                if (sample.VolumeNibble && (sample.Register & 0x1F) == 0x18 && sample.Register >> 5 < _chips.Length)
                    value = (_chips[sample.Register >> 5].ModeVolume & 0xF0) | (value & 0x0F);
                _streamWrites.Add(new TimedWrite(Math.Max(from, (long)stream.Next), sample.Register, value & 0xFF));
                stream.Next += Math.Max(1, sample.CyclesPerValue);
            }
        }
    }
}
