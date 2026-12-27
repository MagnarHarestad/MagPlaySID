using MagPlay.Score;

namespace MagPlay.Transcribe;

/// <summary>
/// The score of a tune made with GoatTracker, from what its player had in its variables: the rows, notes and commands as the
/// tracker has them, and the instruments with their own wave and pulse tables.
/// </summary>
public static partial class Music
{
    /// <summary>The rows, instruments and tables of <paramref name="played"/>, into <paramref name="score"/>.</summary>
    private static List<(int GridRow, Row Row)>?[] OfGoatTracker(MagPlay.Score.Score score, Recording recording, GoatTracker.Played played, Frame[][] frames, Grid grid)
    {
        var tables = new GoatTables(score, played);
        int late = Late(played, frames);
        var voices = new List<(int GridRow, Row Row)>?[GoatTracker.Voices];
        // Rows of the length most have are left to the tempo; with funk tempo every row says its own.
        if (!grid.Funk)
            score.Tempo = played.States.SelectMany(states => Lengths(states)).GroupBy(length => length).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault(score.Tempo);
        for (int v = 0; v < voices.Length; v++)
        {
            var rows = Rows(tables, played.States[v], late, recording.Calls.Count, grid.Funk ? -1 : score.Tempo);
            if (rows.Exists(r => r.Row.Note.Kind == RowNoteKind.Note))
                voices[v] = rows;
        }
        for (int v = 0; v < voices.Length; v++)
            tables.HearHardRestarts(played.States[v], frames[v], late);
        tables.Frequencies(score, frames);
        score.GoatTracker = new GoatTrackerWays(played.Layout.PitchRests, played.Layout.PulseRests, played.Layout.SimplePulse, tables.AtStart());
        return voices;
    }

    /// <summary>The calls its notes start in, those glided to as well.</summary>
    private static List<int>[] Starts(GoatTracker.Played played, Frame[][] frames)
    {
        int late = Late(played, frames);
        return [.. played.States.Select(states => Enumerable.Range(0, states.Length - 1)
            .Where(c => FirstOfRow(states, c) && states[c].NewNote >= GoatTracker.FirstNote).Select(c => c + late).ToList())];
    }

    /// <summary>Whether <paramref name="call"/> is the first of a row: the count has come down to nothing.</summary>
    private static bool FirstOfRow(GoatTracker.State[] states, int call) => states[call].Counter == 1 && states[call + 1].Counter == 0;

    /// <summary>The calls the registers are behind the player's variables: 1 for one that works out a call's sound and writes
    /// it at the start of the next, told by where most gates go on.</summary>
    private static int Late(GoatTracker.Played played, Frame[][] frames)
    {
        int now = 0, next = 0;
        for (int v = 0; v < GoatTracker.Voices; v++)
        {
            var states = played.States[v];
            for (int c = 1; c + 2 < states.Length; c++)
            {
                if (!FirstOfRow(states, c) || states[c].NewNote < GoatTracker.FirstNote || (states[c].Gate & 1) != 0 || (states[c + 1].Gate & 1) == 0)
                    continue;
                // An instrument that leaves the control byte to its wave table is heard a call later in any player.
                var at = played.Layout;
                int first = at.FirstWaves > 0 ? played.Ram[(at.FirstWaves + states[c + 1].Instrument) & 0xFFFF] : at.FirstWave;
                if (first is 0 or >= 0xFE)
                    continue;
                if (frames[v][c].Gate && !frames[v][c - 1].Gate)
                    now++;
                else if (!frames[v][c].Gate && frames[v][c + 1].Gate)
                    next++;
            }
        }
        return next > now ? 1 : 0;
    }

    /// <summary>The calls each of a voice's rows lasts, but for the last.</summary>
    private static IEnumerable<int> Lengths(GoatTracker.State[] states)
    {
        int from = -1;
        for (int c = 0; c + 1 < states.Length; c++)
        {
            if (!FirstOfRow(states, c))
                continue;
            if (from >= 0)
                yield return c - from;
            from = c;
        }
    }

    /// <summary>
    /// A voice's rows as the tracker has them, each with the number its pattern has among those played, and -1 for what
    /// comes before the first. Rows of <paramref name="tempo"/> calls leave their length to it.
    /// </summary>
    private static List<(int Pattern, Row Row)> Rows(GoatTables tables, GoatTracker.State[] states, int late, int calls, int tempo)
    {
        var rows = new List<(int Pattern, Row Row)>();
        int sounding = 0, pattern = -1, from = 0;
        Row? row = null;
        RowNoteKind gate = RowNoteKind.Hold;
        void End(int at)
        {
            int length = Math.Min(at, calls) - from;
            if (row is not null && length > 0)
                rows.Add((pattern, length == tempo || at >= calls && length < tempo ? row : row with { Calls = length }));
            from = Math.Min(at, calls);
        }

        for (int c = 0; c + 1 < states.Length; c++)
        {
            var (before, after) = (states[c], states[c + 1]);
            bool starts = false;
            if (FirstOfRow(states, c))
            {
                row ??= Row.Hold;
                End(c + late);
                if (pattern < 0 || before.PatternPlace == 0)
                    pattern++;

                var effects = new List<Effect>();
                if (tables.Pitch(after) is { } pitch)
                    effects.Add(pitch);
                if (tables.Once(before.NewEffect, before.NewParameter) is { } once)
                    effects.Add(once);

                starts = before.NewNote >= GoatTracker.FirstNote;
                if (starts)
                {
                    bool glides = before.NewEffect == 3;
                    int instrument = !glides || before.Instrument != sounding ? tables.Instrument(before.Instrument) : 0;
                    sounding = before.Instrument;
                    row = Row.Of(before.NewNote - GoatTracker.FirstNote, instrument, [.. effects]);
                }
                else
                {
                    row = new Row { Note = new RowNote(gate), Effects = effects };
                }
                gate = RowNoteKind.Hold;
            }
            // The gate let go, or put on again, by the row to come - not for its note's hard restart, nor by a note's start.
            if (!starts && after.NewNote == 0 && ((before.Gate ^ after.Gate) & 1) != 0)
                gate = (after.Gate & 1) != 0 ? RowNoteKind.GateOn : RowNoteKind.GateOff;
        }
        End(calls);
        return rows;
    }

    /// <summary>The tune's tables, turned into the score's as its rows ask for them.</summary>
    private sealed class GoatTables(MagPlay.Score.Score score, GoatTracker.Played played)
    {
        private readonly GoatTracker.Layout _at = played.Layout;
        private readonly byte[] _ram = played.Ram;
        private readonly Dictionary<int, int> _waves = [], _pulses = [];

        /// <summary>The number that ends a program, or sends it elsewhere.</summary>
        private const int Jump = 0xFF;

        private const int MiddleNote = 48;

        /// <summary>The numbers a note can have in the player: seven bits.</summary>
        private const int Notes = 0x80;

        private int Of(int table, int number) => table == 0 ? 0 : _ram[(table + number) & 0xFFFF];

        private int Frequency(int note) => Of(_at.FrequenciesLow, note) | (Of(_at.FrequenciesHigh, note) << 8);

        /// <summary>A row's command that moves the pitch while it plays; null for none. One that moves it by nothing is there to
        /// keep an instrument's vibrato still, and is left out where it has none.</summary>
        public Effect? Pitch(GoatTracker.State state) => Command(state.Effect, state.Parameter, state.LastNote)
            ?? (state.Effect is 1 or 2 or 4 && Of(_at.VibratoParameters, state.Instrument) > 0 ? new VibratoEffect(0, 0) : null);

        private Effect? Command(int command, int parameter, int note)
        {
            if (_at.PlainSpeeds)
                return command switch
                {
                    1 when parameter > 0 => new Portamento(parameter << 2, _at.PitchRests ? 1 : 0),
                    2 when parameter > 0 => new Portamento(-parameter << 2, _at.PitchRests ? 1 : 0),
                    3 => new TonePortamento(parameter << 2, !_at.PitchRests),
                    4 when parameter > 0 => new VibratoEffect(parameter & 0x0F, parameter & 0xF0),
                    _ => null,
                };
            bool shared = _at.SharedSpeeds && Of(_at.SpeedsLeft, parameter) >= 0x80;
            int left = Of(_at.SpeedsLeft, parameter), right = Of(_at.SpeedsRight, parameter);
            int share = Math.Max(0, Frequency(note + 1) - Frequency(note)) >> Math.Min(right, 16);
            int speed = parameter == 0 ? 0 : shared ? share : (left << 8) | right;
            return command switch
            {
                1 when speed > 0 => new Portamento(speed, _at.PitchRests ? 1 : 0),
                2 when speed > 0 => new Portamento(-speed, _at.PitchRests ? 1 : 0),
                3 => new TonePortamento(speed, !_at.PitchRests),
                4 when parameter > 0 => new VibratoEffect(left & 0x7F, shared ? share : right),
                _ => null,
            };
        }

        /// <summary>A row's command that does its work at once; null for the others. The filter's, the volume's and the tempo's the
        /// score does in its own way: they are only named.</summary>
        public Effect? Once(int command, int parameter) => command switch
        {
            5 => new SetAttackDecay(parameter),
            6 => new SetSustainRelease(parameter),
            7 => new SetControl(parameter),
            8 => new SetWaveProgram(Wave(parameter)),
            9 => new SetPulseProgram(Pulse(parameter)),
            > 9 => new OtherCommand(command, parameter),
            _ => null,
        };

        /// <summary>The instrument of the tune's number <paramref name="number"/>, made the first time it is asked for.</summary>
        public int Instrument(int number)
        {
            if (number > 0 && score.InstrumentNumber(number) is null)
                score.Instruments.Add(Made(number, number));
            return number;
        }

        /// <summary>What a voice goes by until its first note: the tune's first instrument, whose vibrato does not wait - or
        /// never comes, where it is a delay come down to 1 that starts it.</summary>
        public Instrument AtStart()
        {
            var first = Made(1, 0);
            if (_at.DelayToOne)
                first.Vibrato = null;
            return first;
        }

        /// <summary>The tune's instrument <paramref name="number"/>, called <paramref name="name"/>.</summary>
        private Instrument Made(int number, int name)
        {
            var instrument = new Instrument
            {
                Number = name,
                AttackDecay = Of(_at.AttackDecays, number),
                SustainRelease = Of(_at.SustainReleases, number),
                FirstControl = _at.FirstWaves != 0 ? Of(_at.FirstWaves, number) : Math.Max(0, _at.FirstWave),
                GateTimer = _at.GateTimers != 0 ? Of(_at.GateTimers, number) : _at.GateTimer,
                HardRestart = HardRestartKind.None,
                WaveProgram = Wave(Of(_at.WavePointers, number)),
                PulseProgram = Of(_at.PulsePointers, number) is > 0 and var pulse ? Pulse(pulse) : -1,
            };
            int delay = Of(_at.VibratoDelays, number) - (_at.DelayToOne ? 1 : 0);
            if (Of(_at.VibratoParameters, number) is > 0 and var vibrato && delay >= 0)
            {
                int left = Of(_at.SpeedsLeft, vibrato), right = Of(_at.SpeedsRight, vibrato);
                bool shared = _at.SharedSpeeds && left >= 0x80;
                instrument.Vibrato = _at.PlainSpeeds ? new Vibrato(delay, vibrato & 0x0F, vibrato & 0xF0)
                    : new Vibrato(delay, left & 0x7F, shared ? 0 : right, shared ? Math.Min(right, 16) : null);
            }
            return instrument;
        }

        /// <summary>Where the wave program starting at <paramref name="number"/> of the tune's table is in the score's; -1 for none.</summary>
        private int Wave(int number) => Program(_waves, score.WaveTable, _at.Waves, _at.WaveNotes, number, WaveSteps);

        private int Pulse(int number) => _at.PulsePointer == 0 ? -1
            : Program(_pulses, score.PulseTable, _at.PulseTimes, _at.PulseSpeeds, number, _at.SimplePulse ? SimplePulseSteps : PulseSteps);

        /// <summary>
        /// A program as it goes from <paramref name="number"/>, each of its rows once: a jump back to one of them is a jump of the
        /// score's, and one to somewhere else in the table goes on there, as the player does.
        /// </summary>
        private int Program(Dictionary<int, int> made, List<TableStep> into, int left, int right, int number, Func<int, int, IEnumerable<TableStep>> steps)
        {
            if (number == 0)
                return -1;
            if (made.TryGetValue(number, out int start))
                return start;
            made[number] = start = into.Count;
            var places = new Dictionary<int, int>();
            for (int row = number; row is > 0 and <= 0xFF && !places.ContainsKey(row);)
            {
                places[row] = into.Count;
                into.AddRange(steps(Of(left, row), Of(right, row)));
                // The player looks for a jump in the row after the one it plays, and nowhere else.
                number = row = Of(left, row + 1) == Jump ? Of(right, row + 1) : row + 1;
            }
            into.Add(new JumpStep(places.GetValueOrDefault(number, -1)));
            return start;
        }

        /// <summary>A row of the wave table: a control byte, or calls to wait, or a command, and the pitch - from the note, or one
        /// of its own - where it sets one.</summary>
        private IEnumerable<TableStep> WaveSteps(int wave, int note)
        {
            const int FirstCommand = 0xE0;
            int shift = _at.WaitsBelow >= 0x10 ? 0x10 : 0;
            if (_at.WaveCommands && wave >= FirstCommand + shift)
            {
                int command = wave & 0x0F;
                var effect = command <= 4 ? Command(command, note, MiddleNote) : Once(command, note);
                // A speed that is a share of a step up is another for every note.
                if (_at.SharedSpeeds && note > 0 && Of(_at.SpeedsLeft, note) >= 0x80)
                {
                    int halved = Math.Min(Of(_at.SpeedsRight, note), 16);
                    effect = effect switch
                    {
                        Portamento slide => slide with { Shared = halved },
                        VibratoEffect swing => swing with { Own = new Vibrato(0, swing.Speed, swing.Depth, halved) },
                        _ => effect,
                    };
                }
                yield return new EffectStep(effect ?? new OtherCommand(command, note), 1);
                yield break;
            }

            Pitch? pitch = null;
            if (note >= 0x80)
            {
                // Up to 95 semitones up; from there on down, as 128 of them come round to the same note.
                int from = note & 0x7F;
                pitch = MagPlay.Score.Pitch.Relative(from < 0x60 ? from : from - 0x80);
            }
            else if (note > 0)
            {
                pitch = MagPlay.Score.Pitch.Absolute(note);
            }

            if (wave < _at.WaitsBelow)
            {
                if (pitch is null || wave > 0)
                    yield return new WaveStep(Calls: pitch is null ? wave + 1 : wave);
                if (pitch is not null)
                    yield return new WaveStep(Pitch: pitch);
                yield break;
            }
            yield return new WaveStep(wave == 0 ? null : wave - shift, pitch);
        }

        /// <summary>The calls a sweep of <paramref name="time"/> lasts: counted down to nothing, so 0 is all 256.</summary>
        private static int SweepCalls(int time) => time == 0 ? 0x100 : time;

        /// <summary>A row of the pulse table: a width, or so many calls of a sweep.</summary>
        private IEnumerable<TableStep> PulseSteps(int time, int speed)
        {
            if (time >= 0x80)
                yield return new PulseStep(((time & 0x0F) << 8) | speed);
            else
                yield return new PulseStep(null, (sbyte)speed * (_at.PulseTwice ? 2 : 1), SweepCalls(time));
        }

        /// <summary>
        /// The same where a width is kept in eight bits: both its bytes are they, the low four its highest and its lowest too. A
        /// sweep adds them with the carry coming round, which moves the width as much either way as if they stood in their order.
        /// </summary>
        private static IEnumerable<TableStep> SimplePulseSteps(int time, int speed)
        {
            static int Turned(int value) => ((value & 0x0F) << 4) | (value >> 4);
            if (time >= 0x80)
                yield return new PulseStep(((speed & 0x0F) << 8) | speed);
            else
                yield return new PulseStep(null, 0x10 * (speed < 0x80 ? Turned(speed) : -Turned(speed ^ 0xFF)), SweepCalls(time));
        }

        /// <summary>
        /// How each instrument's notes are begun: read a few calls before, with the gate let go, and with an envelope of the
        /// player's own set - one for every instrument that has it - or none of it.
        /// </summary>
        public void HearHardRestarts(GoatTracker.State[] states, Frame[] frames, int late)
        {
            for (int c = 0; c + 1 + late < frames.Length; c++)
            {
                var (before, after) = (states[c], states[c + 1]);
                if (after.NewNote < GoatTracker.FirstNote || before.NewNote == after.NewNote || after.NewEffect == 3 || (after.Gate & 1) != 0
                    || score.InstrumentNumber(after.Instrument) is not { } instrument || c + late == 0)
                    continue;
                var (was, now) = (frames[c + late - 1], frames[c + late]);
                if (now.AttackDecay != was.AttackDecay || now.SustainRelease != was.SustainRelease)
                    (instrument.HardRestart, instrument.HardRestartEnvelope) = (HardRestartKind.Envelope, (now.AttackDecay << 8) | now.SustainRelease);
                else if (instrument.HardRestart == HardRestartKind.None && (before.Gate & 1) != 0)
                    instrument.HardRestart = HardRestartKind.GateOff;
            }
        }

        /// <summary>The share of a frequency that the tune's own of that note may be from what it is thought to be.</summary>
        private const double Near = 0.03;

        /// <summary>The tune's own frequencies: those heard, and of the others where the table has one that can be the note's. The
        /// packer leaves out the notes below and above those there are. Beyond the last note is what the player reads there.</summary>
        public void Frequencies(MagPlay.Score.Score into, Frame[][] frames)
        {
            var heard = frames.SelectMany(voice => voice.Select(frame => frame.Frequency)).ToHashSet();
            int last = into.NoteTable.Length;
            var table = new int[Notes];
            for (int note = 0; note < table.Length; note++)
                table[note] = Frequency(note) is var own && (note >= last || (own > 0 && (heard.Contains(own) || Math.Abs(own - into.NoteTable[note]) <= into.NoteTable[note] * Near)))
                    ? own : into.NoteTable[note];
            into.NoteTable = table;
        }
    }
}
