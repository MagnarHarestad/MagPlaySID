using MagPlay.Score;
using MagSid.Core.SidImport;

namespace MagPlay.Transcribe;

/// <summary>
/// The music a recording is heard as, as a score: each voice's notes - a gate going on starts
/// one, and it lasts until the next, or until the pitch glides or ties on to another with the gate
/// still on - on the tune's own note table, each played by an instrument
/// that says what the voice does call by call while the note sounds: its envelope, its wave
/// program - control byte and pitch, the pitch in semitones from the note wherever it is a note -
/// and its pulse program, with the tune's hard restart before the next note taken out as the
/// instrument's. Notes the tune plays alike share an instrument. The filter and the volume are
/// a program of their own, running from the first call: its cutoff in sweeps of an even step.
///
/// The rows are on the tune's grid - Import SID's, of the tune's speed or a funk pair - a note
/// starting a few calls into its row delayed by as many, and a row two notes start in split into
/// rows of their own lengths. They are cut into patterns of as many rows as make the fewest rows
/// and order entries in all: a stretch that plays again is its pattern again, transposed if
/// its notes are. A 2SID or 3SID tune's other chips are heard the same way: three voices more
/// each, and a filter program each.
///
/// Whatever this gets wrong the transcriber writes raw, so nothing here has to be right - only
/// right more often, which the raw layer's share measures.
/// </summary>
public static partial class Music
{
    /// <summary>Calls before a note at most that a hard restart is looked for in.</summary>
    private const int LongestHardRestart = 4;

    /// <summary>The score's music for <paramref name="recording"/>, without timing or raw layer -
    /// the transcriber adds those; null when the tune has too few calls to hear notes in. Its rows
    /// are on <paramref name="rows"/> when given, so that two recordings of a tune scroll alike.</summary>
    public static MagPlay.Score.Score? Of(Recording recording, Grid? rows = null)
    {
        if (recording.Calls.Count < 2)
            return null;

        var frames = Frames(recording, out var rises);
        var table = NoteTable(frames);
        var score = new MagPlay.Score.Score { Machine = recording.Machine, NoteTable = table, Chips = recording.Chips };
        var sounds = new List<Sound>();
        var grid = rows ?? Grid.Of(recording.GoatTracker is { } known ? Starts(known, frames) : rises);
        score.Tempo = grid.A;
        score.FunkTempo = grid.Funk ? grid.B : null;
        List<(int GridRow, Row Row)>?[] voices;
        if (recording.GoatTracker is { } played)
        {
            voices = OfGoatTracker(score, recording, played, frames, grid);
        }
        else
        {
            var rowStart = grid.Starts(recording.Calls.Count);
            var followed = Follow(recording, frames, rises, table);
            var drafts = frames.Select((voice, v) => Voice(score, voice, followed?[v], rises[v], sounds, grid, rowStart)).ToList();
            var vibratos = Vibratos(table, drafts.SelectMany(voice => voice));
            voices = [.. drafts.Select(voice => voice.Count == 0 ? null : grid.Lay(Events(table, voice, vibratos, rowStart), recording.Calls.Count))];
            foreach (var (sound, vibrato) in vibratos)
                sound.Vibrato = vibrato.ToVibrato();
        }
        // A tune read from its player says itself where its patterns start.
        Arrange(score, voices, recording.GoatTracker is null ? PatternLength(voices) : 1);

        foreach (var sound in sounds)
            score.Instruments.Add(sound.ToInstrument(score));
        for (int chip = 0; chip < recording.Chips; chip++)
            Filter(score, chip, Globals(recording, chip));
        return score;
    }

    /// <summary>The rows <paramref name="recording"/> falls on; null when it starts too few notes to
    /// tell, or no row longer than a call fits them.</summary>
    public static Grid? RowsOf(Recording recording)
    {
        if (recording.Calls.Count < 2)
            return null;
        var frames = Frames(recording, out var rises);
        if (recording.GoatTracker is { } played)
            rises = Starts(played, frames);
        // The digi's notes tell them where the voices play too few to.
        if (rises.Sum(r => r.Count) < NotesToTellRows && recording.Digi is { } digi)
            rises = [.. digi.Channels.Select(channel => channel.Where(n => n.Starts).Select(n => CallOf(recording, n.Cycle)).ToList())];
        if (rises.Sum(r => r.Count) < NotesToTellRows)
            return null;
        var grid = Grid.Of(rises);
        return grid is { A: 1, B: 1 } ? null : grid;
    }

    /// <summary>The call sounding at <paramref name="cycle"/>.</summary>
    private static int CallOf(Recording recording, long cycle)
    {
        int low = 0, high = recording.Calls.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (recording.Calls[middle] <= cycle)
                low = middle + 1;
            else
                high = middle;
        }
        return Math.Max(0, low - 1);
    }

    /// <summary>Note starts it takes to go by a recording's rows.</summary>
    private const int NotesToTellRows = 8;

    /// <summary>A voice's registers after a call.</summary>
    internal readonly record struct Frame(int Frequency, int Pulse, int Control, int AttackDecay, int SustainRelease)
    {
        public bool Gate => (Control & 1) != 0;

        /// <summary>A waveform with a pitch: pulse, saw or triangle, without noise or the test bit.</summary>
        public bool Tonal => (Control & 0x70) != 0 && (Control & 0x88) == 0;

        /// <summary>The note the player took its pitch from, and what it is out of tune with it by; null where that is not known.</summary>
        public int? Note { get; init; }

        public int Detune { get; init; }

        /// <summary>It is still the pitch of the note before.</summary>
        public bool HeldOn { get; init; }

        /// <summary>The note of <paramref name="table"/> it is on; null when it is on none.</summary>
        public int? On(int[] table) => Note ?? (Array.BinarySearch(table, Frequency) is >= 0 and var note ? note : null);
    }

    /// <summary>Each voice's registers after each call, from the calls' own writes, and the calls
    /// in which its gate went on - from off, or off and on again within the call.</summary>
    internal static Frame[][] Frames(Recording recording, out List<int>[] rises)
    {
        var registers = new int[0x20 * recording.Chips];
        int calls = recording.Calls.Count;
        int count = 3 * recording.Chips;
        var frames = new Frame[count][];
        rises = new List<int>[count];
        for (int v = 0; v < count; v++)
        {
            frames[v] = new Frame[calls];
            rises[v] = [];
        }

        var tested = new List<int>[count];
        for (int v = 0; v < count; v++)
            tested[v] = [];
        var rose = new bool[count];
        var test = new bool[count];
        for (int c = 0; c < calls; c++)
        {
            Array.Clear(rose);
            Array.Clear(test);
            foreach (var write in recording.CallWrites[c])
            {
                int r = write.Register, chip = r >> 5, own = r & 0x1F;
                if (own < 0x15 && own % 7 == 4)
                {
                    if ((write.Value & 1) != 0 && (registers[r] & 1) == 0)
                        rose[chip * 3 + own / 7] = true;
                    // The test bit set with the gate held on: the oscillator started again - a note
                    // begun without its gate let go, as Jeroen Tel's 64 Dwarfs on XTC begins each.
                    else if ((write.Value & 0x09) == 0x09 && (registers[r] & 0x09) == 0x01)
                        test[chip * 3 + own / 7] = true;
                }
                registers[r] = write.Value;
            }

            for (int v = 0; v < count; v++)
            {
                int b = MagPlay.Score.Score.RegisterOf(v, 0);
                frames[v][c] = new Frame(registers[b] | (registers[b + 1] << 8),
                                         registers[b + 2] | ((registers[b + 3] & 0x0F) << 8),
                                         registers[b + 4], registers[b + 5], registers[b + 6]);
                if (rose[v])
                    rises[v].Add(c);
                else if (test[v])
                    tested[v].Add(c);
            }
        }

        // A test bit that only leads up to the gate let go and set again is that note's hard restart:
        // the note starts where the gate rises. One with another start close by, either side, is a
        // sound's own - a waveform cycled through every few calls, a digi through the test bit - not a
        // note's; and so is one held on.
        double seconds = calls > 1 ? (recording.Calls[^1] - recording.Calls[0]) / Machines.ClockHz(recording.Machine) : 0;
        int apart = Math.Max(LongestHardRestart + 1, (int)Math.Ceiling(TestNotesApart * (seconds > 0 ? (calls - 1) / seconds : 50)));
        for (int v = 0; v < count; v++)
        {
            if (tested[v].Count == 0)
                continue;
            var own = rises[v];
            var all = own.Concat(tested[v]).Order().ToList();
            var starts = tested[v].Where(t =>
            {
                int next = own.BinarySearch(t);
                next = next < 0 ? ~next : next;
                if (next < own.Count && own[next] - t <= LongestHardRestart)
                    return false;
                // Held on, the test bit silences the voice: a note's end, not its start.
                var voice = frames[v];
                if (!Enumerable.Range(t, Math.Min(LongestHardRestart, voice.Length - t)).Any(k => (voice[k].Control & 0x08) == 0))
                    return false;
                int at = all.BinarySearch(t);
                return (at == 0 || t - all[at - 1] >= apart) && (at == all.Count - 1 || all[at + 1] - t >= apart);
            });
            rises[v] = [.. own.Concat(starts).Order()];
        }

        for (int v = 0; v < count; v++)
            StartSilenced(frames[v], rises[v]);
        return frames;
    }

    /// <summary>
    /// Puts the notes of a voice whose player sets a note up a call before it lets it sound - its envelope there already and
    /// the waveform silenced by the test bit, or none - on that call, which is where they start. It takes three notes in
    /// four like that; the others stay where their gates rise.
    /// </summary>
    private static void StartSilenced(Frame[] voice, List<int> starts)
    {
        bool SetUp(int start) => start >= 2 && voice[start - 1] is { Gate: false } before && (before.Control & 0xF0) == 0 && (voice[start - 2].Control & 0xF0) != 0
                                 && before.AttackDecay == voice[start].AttackDecay && before.SustainRelease == voice[start].SustainRelease;
        if (starts.Count(SetUp) * 4 < starts.Count * 3)
            return;
        for (int i = 0; i < starts.Count; i++)
        {
            if (SetUp(starts[i]) && (i == 0 || starts[i - 1] < starts[i] - 1))
                starts[i]--;
        }
    }

    /// <summary>Seconds a note begun by the test bit is from the voice's other starts at least.</summary>
    private const double TestNotesApart = 0.1;

    /// <summary>The filter and volume after a call: cutoff, resonance and routing, mode and volume.</summary>
    internal readonly record struct Global(int Cutoff, int Control, int ModeVolume);

    /// <summary>Each call's filter and volume on <paramref name="chip"/>.</summary>
    internal static Global[] Globals(Recording recording, int chip = 0)
    {
        var registers = new int[0x19];
        var globals = new Global[recording.Calls.Count];
        for (int c = 0; c < globals.Length; c++)
        {
            foreach (var write in recording.CallWrites[c])
            {
                if (write.Register >> 5 == chip)
                    registers[write.Register & 0x1F] = write.Value;
            }
            globals[c] = new Global((registers[0x15] & 7) | (registers[0x16] << 3), registers[0x17], registers[0x18]);
        }
        return globals;
    }

    /// <summary>
    /// The filter as a program from the first call: a step for each run of calls the cutoff moves
    /// by the same amount in, with the routing, mode and volume unchanged - a sweep is one step,
    /// a held cutoff one more.
    /// </summary>
    private static void Filter(MagPlay.Score.Score score, int chip, Global[] globals)
    {
        if (globals.All(g => g == default))
            return;

        score.FilterPrograms[chip] = score.FilterTable.Count;
        int volume = 0;
        for (int c = 0; c < globals.Length;)
        {
            var g = globals[c];
            int add = 0, run = 1;
            bool Same(Global other) => other.Control == g.Control && other.ModeVolume == g.ModeVolume;
            if (c + 1 < globals.Length && Same(globals[c + 1]))
            {
                add = ((globals[c + 1].Cutoff - g.Cutoff + 0x400) & 0x7FF) - 0x400;
                while (c + run < globals.Length && Same(globals[c + run])
                       && ((globals[c + run].Cutoff - globals[c + run - 1].Cutoff) & 0x7FF) == (add & 0x7FF))
                    run++;
            }

            if ((g.ModeVolume & 0x0F) != volume)
                score.FilterTable.Add(new EffectStep(new MasterVolume(g.ModeVolume & 0x0F)));
            volume = g.ModeVolume & 0x0F;
            score.FilterTable.Add(new FilterStep(g.Cutoff, g.Control, g.ModeVolume & 0xF0, add, run));
            c += run;
        }
        score.FilterTable.Add(new JumpStep(-1));
    }

    // ------------------------------------------------------------------ the note table

    /// <summary>
    /// The tune's own frequency for each note: the frequency it holds most often near each
    /// semitone, once the whole tune's tuning - how far it sits from MagSID's table - is known,
    /// and MagSID's table shifted by that tuning for the notes it never holds. Players differ by
    /// a fraction of a semitone; a note's frequency only comes out exactly from the tune's table.
    /// </summary>
    internal static int[] NoteTable(Frame[][] frames)
    {
        var standard = NoteTables.MagSidPal();
        var held = new List<int>();
        foreach (var voice in frames)
        {
            for (int c = 1; c < voice.Length; c++)
            {
                if (voice[c].Gate && voice[c].Tonal && voice[c].Frequency >= 0x100 && voice[c].Frequency == voice[c - 1].Frequency)
                    held.Add(voice[c].Frequency);
            }
        }

        double tuning = Tuning(held, standard);
        var table = new int[standard.Length];
        for (int n = 0; n < table.Length; n++)
            table[n] = (int)Math.Min(0xFFFF, Math.Round(standard[n] * Math.Pow(2, tuning / 12)));

        foreach (var group in held.GroupBy(f => Nearest(f, standard, tuning)).Where(g => g.Key >= 0))
            table[group.Key] = group.GroupBy(f => f).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;

        // Each note above the one below, so a frequency names one note at most.
        for (int n = 1; n < table.Length; n++)
            table[n] = Math.Min(0xFFFF, Math.Max(table[n], table[n - 1] + 1));
        return table;
    }

    /// <summary>The semitones the held frequencies sit from <paramref name="standard"/>, -0.5 to 0.5:
    /// their circular mean, so notes either side of a half semitone agree.</summary>
    private static double Tuning(List<int> held, int[] standard)
    {
        double sin = 0, cos = 0;
        foreach (int f in held)
        {
            double semitones = 12 * Math.Log2(f / (double)standard[0]);
            double angle = 2 * Math.PI * (semitones - Math.Round(semitones));
            sin += Math.Sin(angle);
            cos += Math.Cos(angle);
        }
        return held.Count < 16 || Math.Sqrt(sin * sin + cos * cos) < held.Count * 0.5 ? 0 : Math.Atan2(sin, cos) / (2 * Math.PI);
    }

    private static int Nearest(int frequency, int[] standard, double tuning)
    {
        if (frequency <= 0)
            return -1;
        int n = (int)Math.Round(12 * Math.Log2(frequency / (double)standard[0]) - tuning);
        return n >= 0 && n < standard.Length ? n : -1;
    }

    // ------------------------------------------------------------------ the grid

    /// <summary>
    /// Where the rows fall: from <see cref="Origin"/>, rows of <see cref="A"/> calls - and with funk
    /// tempo of A and <see cref="B"/> in turn - and before it, a row of its own. Rows of the tempo
    /// are left to it; with funk tempo every row says its length, since a row split for two notes
    /// would put the turn of A and B out of step.
    /// </summary>
    /// <param name="Shifts">Calls where a straight grid starts again - the music moved by a call or
    /// a few, a bar of another length, and went on in rows of the same length from there.</param>
    public sealed record Grid(int A, int B, int Origin, IReadOnlyList<int>? Shifts = null)
    {
        /// <summary>Gaps between note starts that have to be whole rows for a row length to be the
        /// tune's, when no one phase puts nine notes in ten on a row.</summary>
        private const double GapsOnRows = 0.9;

        /// <summary>Notes after a note off the grid that have to be on the phase it starts for the
        /// grid to start again there; fewer, and it is a note delayed.</summary>
        private const int ShiftHolds = 3;

        public bool Funk => A != B;

        private int Period => Funk ? A + B : A;

        public int CallOf(int row) => Origin + row / (Funk ? 2 : 1) * Period + (Funk && (row & 1) == 1 ? A : 0);

        /// <summary>The calls its rows start on, up to <paramref name="calls"/>.</summary>
        public List<int> Calls(int calls)
        {
            var starts = new List<int>();
            int shift = 0;
            for (int row = 0, call = CallOf(0); call < calls; call = Shifts is null ? CallOf(++row) : call + A)
            {
                while (Shifts is not null && shift < Shifts.Count && Shifts[shift] <= call)
                    call = Shifts[shift++];
                starts.Add(call);
            }
            return starts;
        }

        /// <summary>The call the row each of <paramref name="calls"/> calls is in starts on.</summary>
        public int[] Starts(int calls)
        {
            var starts = new int[calls];
            var rows = Calls(calls);
            for (int row = 0; row < rows.Count; row++)
                Array.Fill(starts, rows[row], rows[row], (row + 1 < rows.Count ? rows[row + 1] : calls) - rows[row]);
            return starts;
        }

        /// <summary>The grid Import SID fits to the notes' starts, on the phase that delays them
        /// least - a player that starts some notes a call late, or early, has them delayed by one,
        /// not by a row less one - and its first row on or before the first note.</summary>
        public static Grid Of(List<int>[] rises)
        {
            var starts = rises.SelectMany(r => r).Order().ToList();
            var (a, funk) = SidTranscriber.SuggestGrid(starts);
            int b = funk ?? a;
            if (starts.Count == 0)
                return new Grid(a, b, 0);
            if (a == 1 && funk is null && Shifting(starts.Distinct().ToList()) is { } shifting)
                return shifting;

            var grid = Enumerable.Range(0, a + (funk is null ? 0 : b))
                .SelectMany(phase => funk is null ? [new Grid(a, b, phase)] : new[] { new Grid(a, b, phase), new Grid(b, a, phase) })
                .MinBy(g => g.Delays(starts))!;
            while (grid.Origin + grid.Period <= starts[0])
                grid = grid with { Origin = grid.Origin + grid.Period };
            return grid;
        }

        /// <summary>
        /// A grid for a tune no one phase fits: the longest row length that nine gaps between note
        /// starts in ten are whole rows of, starting again wherever the notes move off it and stay
        /// off - the phase a tune is in moving by a call at a bar of another length. Null when no
        /// row length is.
        /// </summary>
        private static Grid? Shifting(List<int> starts)
        {
            if (starts.Count < 2)
                return null;
            var gaps = starts.Zip(starts.Skip(1), (x, y) => y - x).ToList();
            int length = Enumerable.Range(2, 15).Reverse().FirstOrDefault(a => gaps.Count(g => g % a == 0) >= gaps.Count * GapsOnRows);
            if (length == 0)
                return null;

            var shifts = new List<int>();
            int phase = starts[0];
            for (int i = 1; i < starts.Count; i++)
            {
                int start = starts[i];
                if ((start - phase) % length == 0)
                    continue;
                var after = starts.Skip(i + 1).Take(ShiftHolds).ToList();
                if (after.Count == ShiftHolds && after.All(t => (t - start) % length == 0))
                {
                    shifts.Add(start);
                    phase = start;
                }
            }
            return new Grid(length, length, starts[0], shifts);
        }

        /// <summary>The calls <paramref name="starts"/> are into their rows, all told.</summary>
        private long Delays(List<int> starts)
        {
            long total = 0;
            foreach (int start in starts)
                total += Into(start);
            return total;
        }

        /// <summary>The calls <paramref name="call"/> is into its row.</summary>
        internal int Into(int call)
        {
            int from = Origin + (int)Math.Floor((call - Origin) / (double)Period) * Period;
            int into = call - from;
            return Funk && into >= A ? into - A : into;
        }

        /// <summary>A voice's notes - each its call and its row - laid on the grid up to
        /// <paramref name="end"/>: held rows between them, a note's delay into its row as an effect.
        /// Each row comes with the grid's row it is in, -1 for the one before the first.</summary>
        public List<(int GridRow, Row Row)> Lay(List<(int Start, Row Row)> notes, int end)
        {
            var rows = new List<(int GridRow, Row Row)>();
            int next = 0, gridRow = -1;
            void Region(int from, int to, bool own)
            {
                var inside = new List<(int Start, Row Row)>();
                while (next < notes.Count && notes[next].Start < to)
                    inside.Add(notes[next++]);
                if (inside.Count == 0)
                {
                    rows.Add((gridRow, own ? Row.Hold with { Calls = to - from } : Row.Hold));
                    return;
                }

                // Two notes or more: a row from each to the next, the first from the region's start.
                for (int i = 0; i < inside.Count; i++)
                {
                    int rowFrom = i == 0 ? from : inside[i].Start;
                    int rowTo = i + 1 < inside.Count ? inside[i + 1].Start : to;
                    int delay = inside[i].Start - rowFrom;
                    var row = delay > 0 ? inside[i].Row with { Effects = [.. inside[i].Row.Effects, new NoteDelay(delay)] } : inside[i].Row;
                    rows.Add((gridRow, own || inside.Count > 1 ? row with { Calls = rowTo - rowFrom } : row));
                }
            }

            if (Origin > 0)
                Region(0, Origin, own: true);
            if (Shifts is not { Count: > 0 } shifts)
            {
                for (gridRow = 0; CallOf(gridRow) < end; gridRow++)
                    Region(CallOf(gridRow), CallOf(gridRow + 1), own: Funk);
                return rows;
            }

            // Rows of A from the origin; where the grid starts again, the row before it ends there.
            int at = Origin, shift = 0;
            for (gridRow = 0; at < end; gridRow++)
            {
                while (shift < shifts.Count && shifts[shift] <= at)
                    shift++;
                int to = at + A;
                bool cut = shift < shifts.Count && shifts[shift] < to;
                if (cut)
                    to = shifts[shift];
                Region(at, to, own: cut);
                at = to;
            }
            return rows;
        }
    }

    // ------------------------------------------------------------------ patterns

    /// <summary>Grid rows a pattern may have.</summary>
    private static readonly int[] PatternLengths = [4, 8, 16, 32, 64];

    /// <summary>The pattern length that makes the fewest rows and order entries; the longer of
    /// two that make as few.</summary>
    private static int PatternLength(List<(int GridRow, Row Row)>?[] voices) =>
        PatternLengths.OrderBy(length => Arrange(null, voices, length)).ThenByDescending(length => length).First();

    /// <summary>
    /// Each voice's rows cut into patterns of <paramref name="length"/> grid rows - the row before
    /// the grid's first a pattern of its own - and each stretch the pattern already made of it, or
    /// of it transposed, or a new one. Into <paramref name="score"/>, or, without one, only counted:
    /// the rows of the patterns and the order entries, all told.
    /// </summary>
    private static int Arrange(MagPlay.Score.Score? score, List<(int GridRow, Row Row)>?[] voices, int length)
    {
        var made = new Dictionary<string, (int Number, int Base)>();
        int cost = 0;
        for (int v = 0; v < voices.Length; v++)
        {
            if (voices[v] is not { } rows)
                continue;

            var order = new List<OrderEntry>();
            foreach (var stretch in rows.GroupBy(r => r.GridRow < 0 ? -1 : r.GridRow / length).Select(g => g.Select(r => r.Row).ToList()))
            {
                int based = stretch.FirstOrDefault(r => r.Note.Kind == RowNoteKind.Note)?.Note.Note ?? 0;
                string shape = string.Join("|", stretch.Select(r => Shape(r, based)));
                if (!made.TryGetValue(shape, out var pattern))
                {
                    pattern = (made.Count + 1, based);
                    made[shape] = pattern;
                    cost += stretch.Count;
                    if (score is not null)
                    {
                        var added = new Pattern { Number = pattern.Number };
                        added.Rows.AddRange(stretch);
                        score.Patterns.Add(added);
                    }
                }

                var entry = new OrderEntry(pattern.Number, based - pattern.Base);
                if (order.Count > 0 && order[^1] with { Repeat = 1 } == entry)
                    order[^1] = order[^1] with { Repeat = order[^1].Repeat + 1 };
                else
                    order.Add(entry);
            }

            cost += order.Count;
            if (score is not null)
            {
                score.Voices[v].Order.AddRange(order);
                score.Voices[v].LoopTo = -1;
            }
        }
        return cost;
    }

    /// <summary>A row as it plays, its note from <paramref name="based"/>.</summary>
    private static string Shape(Row row, int based) =>
        $"{row.Note.Kind}{(row.Note.Kind == RowNoteKind.Note ? row.Note.Note - based : 0)}/{row.Instrument}/{row.Calls}/{string.Join(",", row.Effects)}";

    // ------------------------------------------------------------------ notes

    /// <summary>A note of a voice: the calls it starts and ends on, the calls of its hard restart,
    /// whether its first call keeps the voice as it was, the calls its pulse program runs for
    /// (-1 when it leaves the one before it running), and the width its row sets, if any.</summary>
    /// <param name="GlideAt">The call a glide off it starts on; its wave program ends there.</param>
    /// <param name="HoldsPitch">The pitch on its first call is still what was heard on the one before.</param>
    /// <param name="LetGo">Its gate went off long before the next note, and nothing tells whether that has a hard restart.</param>
    /// <param name="HoldsBend">And that is bent, as a slide or a vibrato had left it: no pitch of its own note's.</param>
    private readonly record struct NoteSpan(int Start, int End, int Tail, bool KeepsFirstCall, int PulseCalls, int? Width = null, int? GlideAt = null, bool LetGo = false,
                                                 bool HoldsPitch = false, bool HoldsBend = false)
    {
        /// <summary>Where its wave and pulse programs start.</summary>
        public int Program => Start + (KeepsFirstCall ? 1 : 0);
    }

    /// <summary>One voice's notes, each on the first instrument that plays it as the tune does, or a new
    /// one that does, once what is not its instrument's is taken out of it - told from how the pitch moves, or from
    /// <paramref name="followed"/> where the player says it itself.</summary>
    private static List<Draft> Voice(MagPlay.Score.Score score, Frame[] frames, Followed? followed, List<int> rises, List<Sound> sounds, Grid grid, int[] rowStart)
    {
        if (rises.Count == 0)
            return [];

        var table = score.NoteTable;
        var heard = frames;
        frames = followed?.Plain ?? frames;
        var curve = followed is null ? [] : new Frame[frames.Length];
        var spans = new NoteSpan[rises.Count];
        var letGo = new int[rises.Count];
        var stretches = new List<(Held Held, Row? Row)>[rises.Count];
        for (int i = 0; i < rises.Count; i++)
        {
            int start = rises[i], end = i + 1 < rises.Count ? rises[i + 1] : frames.Length;
            int tail = i + 1 < rises.Count ? Tail(frames, start, end) : 0;
            letGo[i] = tail == 0 ? LetGo(frames, start, end) : -1;
            if (letGo[i] >= 0 && i + 1 < rises.Count)
                tail = Quietened(frames, letGo[i], end);
            bool keeps = start > 0 && end - tail - start >= 2
                         && heard[start].Frequency == heard[start - 1].Frequency && frames[start].Pulse == frames[start - 1].Pulse;
            var glides = new List<(int Start, Row Row)>();
            Glides(table, frames, start, end - tail, end, grid, glides, known: followed is not null);
            if (followed is null)
                VibratoTies(table, frames, start, end - tail, grid, glides, 0);
            else
                GlidesFollowed(followed, start, end - tail, grid, glides);
            // An instrument's wave program ends where the note goes on to another: not before its last waveform.
            int waves = end - tail - 1;
            while (waves > start && ((frames[waves].Control ^ frames[waves - 1].Control) & 0xFE) == 0)
                waves--;
            if (followed is not null)
                glides.RemoveAll(g => g.Start < waves);
            glides.Sort((a, b) => a.Start.CompareTo(b.Start));
            bool holds = start > 0 && !keeps && end - tail - start >= 2 && heard[start].Frequency == heard[start - 1].Frequency;
            spans[i] = new NoteSpan(start, end, tail, keeps, 0, null, glides.Count > 0 ? glides[0].Start : null, letGo[i] >= 0, holds,
                                    holds && heard[start].Frequency != frames[start].Frequency);

            // The note, and each it goes on to, up to the next.
            stretches[i] = [];
            for (int g = -1; g < glides.Count; g++)
            {
                int from = g < 0 ? start : glides[g].Start, to = g + 1 < glides.Count ? glides[g + 1].Start : end - tail, there = from;
                if (followed is not null)
                {
                    // Only the last of them goes on through the hard restart: what bends the call a glide starts on is the glide's.
                    int through = g + 1 < glides.Count ? to : end;
                    stretches[i].Add((BendsFollowed(table, followed, curve, g < 0 ? null : glides[g].Row, from, to, through, rowStart, holds), g < 0 ? null : glides[g].Row));
                    continue;
                }
                for (int c = from; g >= 0 && c < to; c++)
                {
                    if (frames[c].Frequency == table[glides[g].Row.Note.Note])
                    {
                        there = c;
                        break;
                    }
                }
                // A bend goes on through the hard restart, if the pitch then moves no more in a call than it did.
                if (g + 1 == glides.Count && tail > 0)
                {
                    int most = 0;
                    for (int c = Math.Max(there + 1, to - LongestSwing); c < to; c++)
                        most = Math.Max(most, Math.Abs(frames[c].Frequency - frames[c - 1].Frequency));
                    while (to < end && Math.Abs(frames[to].Frequency - frames[to - 1].Frequency) <= most && ((frames[to].Control ^ frames[to - 1].Control) & 0xFE) == 0)
                        to++;
                }
                stretches[i].Add((Bends(table, frames, from, there, to, rowStart), g < 0 ? null : glides[g].Row));
            }
        }
        frames = TakenOut(heard, followed, spans, stretches, letGo, grid, rowStart);

        // A note restarts the pulse unless its program's first calls carry on the sweep before
        // it; one that restarts it runs its program until the next that does.
        var restarts = Enumerable.Range(0, spans.Length)
            .Where(i => i == 0 || !CarriesPulseOn(frames, spans[i].Program, spans[i].End)).ToList();
        // A width held all the while needs no program, once the one before has stopped moving:
        // the row sets it, if it is another.
        bool held = true;
        for (int r = 0; r < restarts.Count; r++)
        {
            var span = spans[restarts[r]];
            int until = r + 1 < restarts.Count ? spans[restarts[r + 1]].Program : frames.Length;
            int width = frames[span.Program].Pulse, before = span.Program > 0 ? frames[span.Program - 1].Pulse : 0;
            bool constant = Enumerable.Range(span.Program, until - span.Program).All(c => frames[c].Pulse == width);
            if (held && constant && (!span.KeepsFirstCall || width == before))
            {
                spans[restarts[r]] = span with { PulseCalls = -1, Width = width != before ? width : null };
                restarts.RemoveAt(r--);
                continue;
            }

            spans[restarts[r]] = span with { PulseCalls = until - span.Program };
            held = until - span.Program >= 2 && frames[until - 1].Pulse == frames[until - 2].Pulse;
        }
        for (int i = 0; i < spans.Length; i++)
        {
            if (restarts.BinarySearch(i) < 0 && spans[i].PulseCalls >= 0)
                spans[i] = spans[i] with { PulseCalls = -1 };
        }

        // Longest first, so an instrument is made from the most of its program there is.
        var drafts = new Draft[spans.Length];
        foreach (int i in Enumerable.Range(0, spans.Length).OrderByDescending(i => spans[i].End - spans[i].Tail - spans[i].Start + Math.Max(0, spans[i].PulseCalls)))
        {
            var own = Sound.Hear(score.NoteTable, frames, spans[i]);
            int note = own.Note;
            int number = sounds.FindIndex(s => s.Plays(own, score.NoteTable) is { } named && (note = named) >= 0);
            if (number < 0)
            {
                sounds.Add(own);
                number = sounds.Count - 1;
                note = own.Note;
            }
            else
            {
                sounds[number].Join(own, score.NoteTable, note);
            }
            // A note sounding with another envelope than its instrument's sets it on its row.
            var sound = sounds[number];
            var effects = new List<Effect>();
            if (own.AttackDecay != sound.AttackDecay)
                effects.Add(new SetAttackDecay(own.AttackDecay));
            if (own.SustainRelease != sound.SustainRelease)
                effects.Add(new SetSustainRelease(own.SustainRelease));
            if (spans[i].Width is { } set)
                effects.Add(new SetPulse(set));
            // Its vibrato may go by the row's note, not the one its program has it on.
            stretches[i][0] = (stretches[i][0].Held with { Note = note }, null);
            drafts[i] = new Draft { Span = spans[i], LetGo = letGo[i], Stretches = stretches[i], Row = Row.Of(note, number + 1, [.. effects]), Sound = sound };
        }
        return [.. drafts];
    }

    /// <summary>The voice's calls without what is not its instruments' doing: the bends of its notes' first stretches - the
    /// wave program ends where the second starts - and the gate off in the middle of a note. A fall every note of an instrument
    /// has, as a drum's, and a gate that always goes off as long after the start, are the instrument's, and struck off the lists.</summary>
    private static Frame[] TakenOut(Frame[] frames, Followed? followed, NoteSpan[] spans, List<(Held Held, Row? Row)>[] stretches, int[] letGo, Grid grid, int[] rowStart)
    {
        var habits = new Habits(frames, spans);
        const int Off = int.MinValue;
        int Speed(Bend bend) => bend is Slide slide ? slide.Speed : ((Swing)bend).Times[0] * ((Swing)bend).Depth;
        bool OnOwnRow(int i, Bend bend) => rowStart[bend.From] == rowStart[spans[i].Start];
        for (int i = 0; i < spans.Length; i++)
        {
            if (letGo[i] >= 0)
                habits.Add(i, letGo[i] - spans[i].Start, Off);
            if (stretches[i][0].Held.Bends is [Slide or Swing { Turns: 0 }, ..] bends && OnOwnRow(i, bends[0]))
                habits.Add(i, bends[0].From - spans[i].Start, Speed(bends[0]));
        }

        var plain = (Frame[])(followed?.Plain ?? frames).Clone();
        for (int i = 0; i < spans.Length; i++)
        {
            int start = spans[i].Start;
            if (letGo[i] >= 0 && (letGo[i] - start < Math.Min(grid.A, grid.B) || habits.Has(i, letGo[i] - start, Off, whatever: true)))
                letGo[i] = -1;
            var held = stretches[i][0].Held;
            if (held.Bends is [Slide or Swing { Turns: 0 }, ..] bends && OnOwnRow(i, bends[0]))
            {
                int after = bends[0].From - start, speed = Speed(bends[0]);
                // One of a kind that falls at once is a drum too.
                if (habits.Has(i, after, speed) || (speed < 0 && after <= DrumWaits && habits.Alike(i, after) == 1))
                {
                    bends.Clear();
                    if (followed is not null)
                        Array.Copy(frames, held.From, plain, held.From, held.To - held.From);
                }
            }
            Straighten(plain, held, spans[i].End, letGo[i], bent: followed is null);
        }
        return plain;
    }

    /// <summary>Calls a drum holds its pitch for at the most, before it falls.</summary>
    private const int DrumWaits = 2;

    /// <summary>The call the gate goes off on for the rest of a note, long before its end; -1 when it does not.</summary>
    private static int LetGo(Frame[] frames, int start, int end)
    {
        int call = end;
        while (call > start && !frames[call - 1].Gate)
            call--;
        return end - call >= LongestHardRestart && call > start ? call : -1;
    }

    /// <summary>The calls at the end of a note let go before that have the envelope set anew, or the waveform silenced: the
    /// hard restart of the next.</summary>
    private static int Quietened(Frame[] frames, int from, int end)
    {
        for (int tail = 1; tail < LongestHardRestart && end - tail > from; tail++)
        {
            var (now, before) = (frames[end - tail], frames[end - tail - 1]);
            if (now.AttackDecay != before.AttackDecay || now.SustainRelease != before.SustainRelease
                || (now.Control != before.Control && (now.Control & 0xF8) is 0 or 0x08))
                return tail;
        }
        return 0;
    }

    /// <summary>Calls a pitch has to stay on a note of the table to have got there.</summary>
    private const int SettledCalls = 2;

    /// <summary>Calls at a note's start that its instrument may spend on other pitches - a wave table's
    /// first steps, a kick's fall (Magnar's Datastorm - Jump), a leap up an octave and down again and
    /// once more (his Code) - before the note the tune plays settles: what is looked for in the note
    /// starts with that note.</summary>
    private const int LeadCalls = 4;

    /// <summary>Calls into its row a tie may start: a player's notes can run a call late.</summary>
    private const int TieOffRow = 1;

    /// <summary>
    /// The notes a note goes on to with its gate still on, from <paramref name="from"/> up to
    /// <paramref name="to"/>, as rows: a glide, the pitch moving one way from a note it stayed on for
    /// half a row or more until it stays on another - GoatTracker's 3xx - or a tie, the pitch changing
    /// at once, as a row starts, to a note it stays on for a whole row - where an instrument's own
    /// steps fall anywhere and an arpeggio soon moves on - or anywhere in a row from a note held two
    /// rows to one held as long. The row of a glide starts on the last call
    /// of the note before, the first move the call after it - or on the first move, when that is a row's first
    /// call. The next note starts at <paramref name="end"/>. Where the pitches are <paramref name="known"/> to be notes', there
    /// are only ties among them.
    /// </summary>
    private static void Glides(int[] table, Frame[] frames, int from, int to, int end, Grid grid, List<(int Start, Row Row)> glides, bool known)
    {
        int rowCalls = Math.Min(grid.A, grid.B);
        int tie = Math.Max(3, rowCalls), stayed = Math.Max(SettledCalls, rowCalls / 2);
        int note = -1, noteFrom = -1, last = -1;
        // A note whose instrument starts it on other pitches: its ties are looked for, its slides are
        // taken only when they go evenly - a drop is not a pitch glide on the way to a note.
        bool led = false;
        // With rows of a call or two nothing tells a tie from an instrument's own steps: only a drop is
        // passed over there.
        bool rows = rowCalls >= SlideCalls;
        for (int c = from; c < to;)
        {
            var frame = frames[c];
            int run = 1;
            while (c + run < to && frames[c + run].Frequency == frame.Frequency)
                run++;

            if (run >= SettledCalls && frame.Tonal && frame.Gate && frame.On(table) is { } heard)
            {
                if (note < 0 && run < stayed)
                {
                    // Not there yet, or an arpeggio, which never stays.
                    if (c + run - from > LeadCalls || !rows)
                        return;
                    led = true;
                    c += run;
                    continue;
                }
                if (note >= 0 && heard != note)
                {
                    int between = c - last - 1;
                    bool slide = !known && between > 0 && Slides(frames, last, c) && (!led || Evenly(frames, last, c));
                    bool tied = !slide && (between == 0 || Jumps(frames, last, c)) && Ties(c, run, c - noteFrom);
                    if (!slide && !tied)
                        return;
                    // Its even step, the last cut short where the note is; else what it moves by in the mean.
                    int speed = !slide ? 0 : Evenly(frames, last, c) ? Math.Abs(frames[last + 1].Frequency - frames[last].Frequency)
                        : Math.Max(1, (int)Math.Round(Math.Abs(frame.Frequency - frames[last].Frequency) / (double)(between + 1)));
                    bool atOnce = slide && grid.Into(last) != 0 && grid.Into(last + 1) == 0;
                    glides.Add((atOnce ? last + 1 : slide ? last : c, Row.Of(heard, 0, new TonePortamento(speed, atOnce))));
                }
                // Held from where it first settled: vibrato coming back to it does not start it again.
                if (heard != note)
                    noteFrom = c;
                (note, last) = (heard, c + run - 1);
            }
            else if (note < 0 && frame.Tonal)
            {
                if (c + run - from > LeadCalls || (!rows && (c + run >= to || frame.Frequency <= frames[c + run].Frequency)))
                    return;
                led = true;
            }
            c += run;
        }

        // A tie: on a row's start, or a call into it, for a row or more - or anywhere in a row when
        // the note before it was held for two rows or more and it is too, a tune that ties its
        // notes in a rhythm of its own (Dane's Uncensored); an instrument's own step to another
        // pitch comes soon after its note starts. The last calls of a row, let go for the next note's
        // hard restart, are the tied note's too.
        bool Ties(int call, int run, int held) =>
            (run >= tie || (run >= SlideCalls && call + run >= to && end - call >= tie)) && (grid.Into(call) <= TieOffRow || (run >= 2 * rowCalls && held >= 2 * rowCalls));
    }

    /// <summary>How far a vibrato may swing, as a share of the pitch: the whole of its range, high to low.</summary>
    private const double VibratoRange = 0.05;

    /// <summary>
    /// The ties of a note that vibrates: its pitch never stays on a note of the table - it swings about
    /// it - so <see cref="Glides"/> finds nothing. The note is cut into stretches whose pitch stays
    /// within a vibrato's range, each taken to be the note in the middle of that range; a stretch of a
    /// row or more that is another note than the stretch before it, with nothing between, is a tie
    /// where it starts - on a row's start, as a tie always is - unless the glides already found have a
    /// row there.
    /// </summary>
    private static void VibratoTies(int[] table, Frame[] frames, int from, int to, Grid grid, List<(int Start, Row Row)> glides, int first)
    {
        int rowCalls = Math.Min(grid.A, grid.B), tie = Math.Max(3, rowCalls);
        int c = from;
        while (c < to && !frames[c].Tonal)
            c++;
        int previous = -1, previousEnd = -1;
        bool previousSwings = false;
        while (c < to && frames[c].Gate && frames[c].Tonal)
        {
            int low = frames[c].Frequency, high = low, end = c;
            while (end + 1 < to && frames[end + 1].Gate && frames[end + 1].Tonal
                   && Math.Max(high, frames[end + 1].Frequency) - Math.Min(low, frames[end + 1].Frequency) <= Math.Max(low, frames[end + 1].Frequency) * VibratoRange)
            {
                end++;
                low = Math.Min(low, frames[end].Frequency);
                high = Math.Max(high, frames[end].Frequency);
            }

            int length = end - c + 1;
            if (length >= tie)
            {
                int middle = (low + high) / 2;
                int note = Array.BinarySearch(table, middle);
                if (note < 0)
                {
                    // Within a step of a note of the table: a vibrato's middle is not always exact.
                    int near = ~note;
                    note = near < table.Length && Math.Abs(table[near] - middle) <= 2 ? near
                         : near > 0 && Math.Abs(table[near - 1] - middle) <= 2 ? near - 1 : -1;
                }
                // Only a vibrato is looked for: a pitch that swings, up and down, twice at least.
                int turns = 0;
                for (int k = c + 2; k <= end; k++)
                {
                    int was = Math.Sign(frames[k - 1].Frequency - frames[k - 2].Frequency), now = Math.Sign(frames[k].Frequency - frames[k - 1].Frequency);
                    if (was != 0 && now != 0 && was != now)
                        turns++;
                }
                bool swings = turns >= 2;
                if (note >= 0 && swings)
                {
                    // Not where the glides found already have a row.
                    if (previous >= 0 && previousSwings && previous != note && c == previousEnd + 1 && grid.Into(c) <= TieOffRow
                        && !glides.Skip(first).Any(g => Math.Abs(g.Start - c) < rowCalls))
                        glides.Add((c, Row.Of(note, 0, new TonePortamento(0))));
                    previous = note;
                    previousEnd = end;
                    previousSwings = true;
                }
                else
                {
                    previous = -1;
                }
            }
            else
            {
                previous = -1;
            }
            c = end + 1;
        }
    }

    /// <summary>The pitch leaps into the note at <paramref name="to"/> from a vibrato on the note
    /// before - each step of the wobble since <paramref name="last"/>, gate on, a small part of the
    /// leap - so the note is tied on, in the middle of the vibrato, not slid to (Dane's Uncensored).</summary>
    private static bool Jumps(Frame[] frames, int last, int to)
    {
        int leap = Math.Abs(frames[to].Frequency - frames[to - 1].Frequency);
        for (int c = last + 1; c < to; c++)
        {
            if (!frames[c].Gate || !frames[c].Tonal || Math.Abs(frames[c].Frequency - frames[c - 1].Frequency) * VibratoOfLeap > leap)
                return false;
        }
        return true;
    }

    /// <summary>How many times a vibrato's step the leap to a tied note is, at least.</summary>
    private const int VibratoOfLeap = 4;

    /// <summary>The calls it takes to see a slide: the first, held, and two that move alike.</summary>
    private const int SlideCalls = 3;

    /// <summary>The pitch moves by the same amount on every call after <paramref name="from"/> up to
    /// <paramref name="to"/>, but for the last, which may have less left to go: a player's glide.</summary>
    private static bool Evenly(Frame[] frames, int from, int to)
    {
        int speed = frames[from + 1].Frequency - frames[from].Frequency;
        for (int c = from + 2; c < to; c++)
            if (frames[c].Frequency - frames[c - 1].Frequency != speed)
                return false;
        return to - from >= SlideCalls && Math.Abs(frames[to].Frequency - frames[to - 1].Frequency) <= Math.Abs(speed);
    }

    /// <summary>The pitch moves one way, with the gate on and a waveform that has a pitch, on every
    /// call after <paramref name="from"/> up to <paramref name="to"/>.</summary>
    private static bool Slides(Frame[] frames, int from, int to)
    {
        int way = Math.Sign(frames[to].Frequency - frames[from].Frequency);
        for (int c = from + 1; c <= to; c++)
        {
            if (Math.Sign(frames[c].Frequency - frames[c - 1].Frequency) != way || !frames[c].Gate || !frames[c].Tonal)
                return false;
        }
        return true;
    }

    /// <summary>Calls a sweep has to go on through for a note to be taken to leave it running.</summary>
    private const int SweepCalls = 3;

    /// <summary>The pulse width on the calls from <paramref name="call"/> is where the sweep before
    /// was going: moved by as much as on the call before, or held.</summary>
    private static bool CarriesPulseOn(Frame[] frames, int call, int end)
    {
        if (call < 2)
            return false;
        for (int c = call; c < Math.Min(end, call + SweepCalls); c++)
        {
            if (frames[c].Pulse != ((2 * frames[c - 1].Pulse - frames[c - 2].Pulse) & 0xFFF))
                return false;
        }
        return true;
    }

    /// <summary>The calls at the end of a note, before the next, that the gate is off for - the
    /// tune's hard restart, when there are few enough of them.</summary>
    private static int Tail(Frame[] frames, int start, int end)
    {
        int tail = 0;
        while (tail < LongestHardRestart && end - 1 - tail > start && !frames[end - 1 - tail].Gate)
            tail++;
        if (tail > 0 && tail < LongestHardRestart && end - 1 - tail > start)
            return tail;

        // Longer, or with the gate on, where the envelope is set to one that stays until the next note sets its own.
        var last = frames[end - 1];
        if (end >= frames.Length || (frames[end].AttackDecay == last.AttackDecay && frames[end].SustainRelease == last.SustainRelease))
            return 0;
        for (tail = 1; tail <= LongestQuiet && end - 1 - tail > start; tail++)
        {
            var before = frames[end - 1 - tail];
            if (before.AttackDecay != last.AttackDecay || before.SustainRelease != last.SustainRelease)
                return before.Gate && frames[end - tail].Gate == last.Gate ? tail : 0;
            if (((before.Control ^ last.Control) & 0xFE) != 0)
                return 0;
        }
        return 0;
    }

    /// <summary>The calls before a note that its envelope may be set to fall in at the most.</summary>
    private const int LongestQuiet = 8;

    /// <summary>A call of a wave program: the control byte, the envelope where it changes - null
    /// where it is as on the call before - every way of saying the pitch that fits each note the
    /// program plays, and the call it was heard in.</summary>
    private sealed record WaveCall(int Control, int? AttackDecay, int? SustainRelease, HashSet<Pitch> Pitches, Frame Heard);

    /// <summary>A call of a pulse program: the width set outright, or moved by an amount.</summary>
    private readonly record struct PulseCall(bool Set, int Value);

    /// <summary>
    /// What a voice does while a note sounds, call by call - its control byte and pitch, its
    /// envelope, its pulse width - and how it is quietened before the next note. Made from one
    /// note; it plays another when it does the same for as long as that one lasts, its programs
    /// holding their last step past their end, a pulse sweep going on.
    ///
    /// A pitch can be said several ways: in semitones from the row's note, as a note of its own,
    /// as a frequency added to the note's, or as a frequency outright; a pulse width set, or moved.
    /// An instrument keeps, call by call, the ways that fit every note it plays, and is written in
    /// the first of them - a drum's noise on one note whatever the row's, an arpeggio in semitones
    /// from it, a sweep moving on from wherever the width is.
    /// </summary>
    private sealed class Sound
    {
        public required int Note { get; init; }

        /// <summary>The control byte of a first call that keeps the voice as it was; null for none.</summary>
        public required int? First { get; init; }

        public required int AttackDecay { get; init; }
        public required int SustainRelease { get; init; }
        public required List<WaveCall> Wave { get; init; }

        /// <summary>The pulse from the program's start until the next note that restarts it; null
        /// for a note that leaves the pulse program before it running.</summary>
        public required List<HashSet<PulseCall>>? Pulse { get; init; }

        public required int Tail { get; set; }

        /// <summary>The envelope the hard restart sets, AD high and SR low; -1 for none - only the
        /// gate goes off.</summary>
        public required int TailEnvelope { get; init; }

        /// <summary>The hard restart leaves the gate on.</summary>
        public required bool TailGate { get; init; }

        /// <summary>The control byte the hard restart sets, when that silences the waveform: the test bit, or none.</summary>
        public required int? TailControl { get; set; }

        /// <summary>Its gate was off long before the next note: whether a hard restart lets it go is not heard.</summary>
        public required bool TailUnknown { get; set; }

        /// <summary>The vibrato that most of its notes have.</summary>
        public Vibrato? Vibrato { get; set; }

        /// <summary>The pitches of the first note's hard restart, where its wave program goes on under it.</summary>
        public required List<HashSet<Pitch>> TailPitches { get; init; }

        /// <summary>One of its notes at least starts on the pitch before it, bent: its first step has to leave that as it was.</summary>
        public required bool StartsBent { get; set; }

        /// <summary>The calls the longest note that has joined it lasts, and the longest pulse program.</summary>
        private int _longest, _longestPulse;

        public static Sound Hear(int[] table, Frame[] frames, NoteSpan span)
        {
            int sounding = span.End - span.Tail;
            int plays = Math.Max(span.Program + 1, Math.Min(sounding, span.GlideAt ?? sounding));
            int note = BaseNote(table, frames, span.Program, plays);
            var wave = new List<WaveCall>();
            var was = frames[span.Start];
            for (int c = span.Program; c < plays; c++)
            {
                var f = frames[c];
                var pitches = Pitches(table, note, f);
                if (c == span.Program && span.HoldsPitch)
                {
                    f = f with { HeldOn = true };
                    pitches.Add(PitchAsBefore);
                }
                wave.Add(new WaveCall(f.Control, f.AttackDecay != was.AttackDecay ? f.AttackDecay : null,
                                      f.SustainRelease != was.SustainRelease ? f.SustainRelease : null, pitches, f));
                was = f;
            }

            List<HashSet<PulseCall>>? pulse = null;
            if (span.PulseCalls >= 0)
            {
                pulse = [];
                int before = span.Program > 0 ? frames[span.Program - 1].Pulse : 0;
                for (int c = span.Program; c < span.Program + span.PulseCalls; c++)
                {
                    pulse.Add([new PulseCall(true, frames[c].Pulse), new PulseCall(false, Delta(before, frames[c].Pulse))]);
                    before = frames[c].Pulse;
                }
            }

            var (quiet, sounded) = span.Tail > 0 ? (frames[sounding], frames[sounding - 1]) : (default, default);
            return new Sound
            {
                Note = note,
                First = span.KeepsFirstCall ? frames[span.Start].Control : null,
                AttackDecay = frames[span.Start].AttackDecay,
                SustainRelease = frames[span.Start].SustainRelease,
                Wave = wave, Pulse = pulse, Tail = span.Tail,
                TailEnvelope = quiet.AttackDecay == sounded.AttackDecay && quiet.SustainRelease == sounded.SustainRelease
                    ? -1 : (quiet.AttackDecay << 8) | quiet.SustainRelease,
                TailControl = span.Tail > 0 && quiet.Control != sounded.Control && (quiet.Control & 0xF8) is 0 or 0x08 ? quiet.Control & 0xFE : null,
                TailGate = span.Tail > 0 && quiet.Gate,
                TailUnknown = span.LetGo && span.Tail == 0,
                StartsBent = span.HoldsBend,
                TailPitches = [.. frames.Take(span.End).Skip(sounding).TakeWhile(f => ((f.Control ^ sounded.Control) & 0xFE) == 0)
                                        .Select(f => Pitches(table, note, f))],
            };
        }

        /// <summary>
        /// The note a note is: the pitch of the table's it holds longest with a waveform that has one
        /// - the bass a kick drum settles on, not the drum's own pitches before it; of pitches held
        /// as long, the first - an arpeggio's root. Else its first pitch that is one of the table's.
        /// </summary>
        private static int BaseNote(int[] table, Frame[] frames, int start, int end)
        {
            int held = -1, longest = 0;
            for (int c = start; c < end;)
            {
                int run = 1;
                while (c + run < end && frames[c + run].Frequency == frames[c].Frequency && frames[c + run].Tonal == frames[c].Tonal)
                    run++;
                if (frames[c].Tonal && run > longest && frames[c].On(table) is { } n)
                    (held, longest) = (n, run);
                c += run;
            }
            if (held >= 0)
                return held;

            for (int c = start; c < end; c++)
            {
                if (frames[c].On(table) is { } n)
                    return n;
            }

            int nearest = Array.BinarySearch(table, frames[start].Frequency);
            return Math.Clamp(nearest < 0 ? ~nearest : nearest, 0, table.Length - 1);
        }

        /// <summary>The most ways there are of saying a pitch.</summary>
        private const int MostWays = 5;

        /// <summary>A step that leaves the pitch as it was: a note whose waveform comes a call before its pitch.</summary>
        private static readonly Pitch PitchAsBefore = new((PitchKind)(-1), 0);

        private static HashSet<Pitch> Pitches(int[] table, int note, Frame heard)
        {
            Span<Pitch> ways = stackalloc Pitch[MostWays];
            var pitches = new HashSet<Pitch>(MostWays);
            foreach (var way in ways[..Ways(table, note, heard, ways)])
                pitches.Add(way);
            return pitches;
        }

        /// <summary>The ways of saying the pitch <paramref name="heard"/> from <paramref name="note"/>, put in
        /// <paramref name="into"/>, and how many: worked out for every note there is against every sound heard before
        /// it, so with no set made of them.</summary>
        private static int Ways(int[] table, int note, Frame heard, Span<Pitch> into)
        {
            int count = 0;
            if (heard.On(table) is { } n)
            {
                into[count++] = Pitch.Relative(n - note) with { Detune = heard.Detune };
                into[count++] = Pitch.Absolute(n) with { Detune = heard.Detune };
            }
            into[count++] = Pitch.Offset(heard.Frequency - table[note]);
            into[count++] = Pitch.Frequency(heard.Frequency);
            if (heard.HeldOn)
                into[count++] = PitchAsBefore;
            return count;
        }

        /// <summary>
        /// Plays <paramref name="other"/>'s note as it sounds - the same start and quietening, and
        /// for as many calls as it lasts the same as this does - and the note it is then: its own,
        /// or one its pitches line up with this one's from. A drum's short note that never reaches
        /// the pitch its long ones hold is still one of them, from the note they are. Null when no
        /// note it could be is played so.
        /// </summary>
        public int? Plays(Sound other, int[] table)
        {
            if (other.First != First || other.TailEnvelope != TailEnvelope || other.TailGate != TailGate
                || (!other.TailUnknown && !TailUnknown && (other.Tail != Tail || other.TailControl != TailControl)))
                return null;
            if ((other.Pulse is null) != (Pulse is null))
                return null;
            if (Pulse is { } pulse && !Fits(pulse, other.Pulse!))
                return null;

            for (int c = 0; c < other.Wave.Count; c++)
            {
                var mine = Wave[Math.Min(c, Wave.Count - 1)];
                var theirs = other.Wave[c];
                if (mine.Control != theirs.Control || mine.AttackDecay != theirs.AttackDecay || mine.SustainRelease != theirs.SustainRelease)
                    return null;
            }

            foreach (int note in NotesFor(other, table))
            {
                if (Fits(other, table, note))
                    return note;
            }
            return null;
        }

        /// <summary>Whether some way of saying each call's pitch fits both this and <paramref name="other"/> played on
        /// <paramref name="note"/>, as the pulse is compared below.</summary>
        private bool Fits(Sound other, int[] table, int note)
        {
            Span<Pitch> ways = stackalloc Pitch[MostWays], held = stackalloc Pitch[MostWays];
            int left = -1;
            for (int c = 0; c < other.Wave.Count; c++)
            {
                var theirs = ways[..Ways(table, note, other.Wave[c].Heard, ways)];
                if (c < Wave.Count - 1)
                {
                    bool any = false;
                    foreach (var way in theirs)
                        any |= Wave[c].Pitches.Contains(way);
                    if (!any)
                        return false;
                    continue;
                }

                if (left < 0)
                {
                    left = 0;
                    foreach (var way in Wave[^1].Pitches)
                        held[left++] = way;
                }
                int kept = 0;
                for (int i = 0; i < left; i++)
                    if (theirs.Contains(held[i]))
                        held[kept++] = held[i];
                left = kept;
                if (left == 0)
                    return false;
            }
            return true;
        }

        /// <summary>Calls at the start of a note looked at for the notes it could be.</summary>
        private const int LinedUpCalls = 4;

        /// <summary>The notes <paramref name="other"/> could be: its own, then those that put one of
        /// its first pitches where this program has one in semitones from its note.</summary>
        private IEnumerable<int> NotesFor(Sound other, int[] table)
        {
            yield return other.Note;
            for (int c = 0; c < Math.Min(LinedUpCalls, Math.Min(Wave.Count, other.Wave.Count)); c++)
            {
                if (other.Wave[c].Heard.On(table) is not { } heard)
                    continue;
                foreach (var pitch in Wave[c].Pitches)
                {
                    if (pitch.Kind == PitchKind.Relative && heard - pitch.Value is >= 0 and var note && note < table.Length && note != other.Note)
                        yield return note;
                }
            }
        }

        /// <summary>Some way of saying each call fits both: call by call while <paramref name="mine"/>
        /// lasts, and past its end the one its last call holds on with.</summary>
        private static bool Fits<T>(List<HashSet<T>> mine, List<HashSet<T>> theirs)
        {
            HashSet<T>? held = null;
            for (int c = 0; c < theirs.Count; c++)
            {
                if (c < mine.Count - 1)
                {
                    if (!mine[c].Overlaps(theirs[c]))
                        return false;
                    continue;
                }

                held ??= [.. mine[^1]];
                held.IntersectWith(theirs[c]);
                if (held.Count == 0)
                    return false;
            }
            return true;
        }

        /// <summary>Takes <paramref name="other"/>'s note on, as note <paramref name="note"/>: only the
        /// ways of saying each call that fit it too are kept.</summary>
        public void Join(Sound other, int[] table, int note)
        {
            _longest = Math.Max(_longest, other.Wave.Count);
            StartsBent |= other.StartsBent;
            if (TailUnknown && !other.TailUnknown)
                (Tail, TailControl, TailUnknown) = (other.Tail, other.TailControl, false);
            for (int c = 0; c < other.Wave.Count; c++)
                Wave[Math.Min(c, Wave.Count - 1)].Pitches.IntersectWith(Pitches(table, note, other.Wave[c].Heard));
            if (Pulse is { } pulse)
            {
                _longestPulse = Math.Max(_longestPulse, other.Pulse!.Count);
                for (int c = 0; c < other.Pulse!.Count; c++)
                    pulse[Math.Min(c, pulse.Count - 1)].IntersectWith(other.Pulse[c]);
            }
        }

        private static int Delta(int from, int to) => ((to - from + 0x800) & 0xFFF) - 0x800;

        /// <summary>The way of saying a pitch an instrument is written in, of those that fit.</summary>
        private static Pitch Chosen(HashSet<Pitch> pitches) =>
            pitches.OrderBy(p => p == PitchAsBefore ? 1 : p.Kind switch { PitchKind.Relative => p.Value == 0 ? 0 : 2, PitchKind.Absolute => 3, PitchKind.Offset => 4, _ => 5 })
                   .ThenBy(p => Math.Abs(p.Value)).First();

        /// <summary>The instrument: its envelope, quietening and programs, its programs added to
        /// the score's tables.</summary>
        public Instrument ToInstrument(MagPlay.Score.Score score)
        {
            var instrument = new Instrument
            {
                Number = score.Instruments.Count + 1,
                AttackDecay = AttackDecay,
                SustainRelease = SustainRelease,
                FirstControl = First,
                GateTimer = Tail,
                HardRestart = Tail == 0 ? HardRestartKind.None : TailEnvelope < 0 ? HardRestartKind.GateOff : TailGate ? HardRestartKind.EnvelopeAlone : HardRestartKind.Envelope,
                HardRestartEnvelope = Math.Max(0, TailEnvelope),
                HardRestartControl = TailControl,
                WaveProgram = score.WaveTable.Count,
                Vibrato = Vibrato,
            };

            var steps = Wave.Select(w => (w.Control, Pitch: Chosen(w.Pitches), w.AttackDecay, w.SustainRelease)).ToList();
            if (StartsBent && Wave[0].Pitches.Contains(PitchAsBefore))
                steps[0] = steps[0] with { Pitch = PitchAsBefore };
            // An arpeggio, and whatever else goes round, is written once - unless a longer note than this was made from
            // holds on to its last step.
            var round = _longest > steps.Count ? null
                : Round(steps, (a, b) => a == b && a.AttackDecay is null && a.SustainRelease is null, (a, b) => a == b)
                  ?? RoundOfPitches([.. steps.Select(s => s.Pitch), .. TailPitches.Select(Chosen)], steps.FindLastIndex(s => s.Control != steps[^1].Control || s.AttackDecay is not null || s.SustainRelease is not null) + 1);
            if (round is { Length: 1 } || round?.From + round?.Length > steps.Count)
                round = null;
            if (round is { } goes)
                steps.RemoveRange(goes.From + goes.Length, steps.Count - goes.From - goes.Length);
            int loop = -1;
            for (int c = 0; c < steps.Count;)
            {
                if (c == round?.From)
                    loop = score.WaveTable.Count;
                var (control, pitch, attackDecay, sustainRelease) = steps[c];
                if (attackDecay is { } ad)
                    score.WaveTable.Add(new EffectStep(new SetAttackDecay(ad)));
                if (sustainRelease is { } sr)
                    score.WaveTable.Add(new EffectStep(new SetSustainRelease(sr)));
                int run = 1;
                while (c + run < steps.Count && c + run != round?.From && steps[c + run] == (control, pitch, null, null))
                    run++;
                score.WaveTable.Add(new WaveStep(control, pitch == PitchAsBefore ? null : pitch, run));
                c += run;
            }
            score.WaveTable.Add(new JumpStep(loop));

            if (Pulse is { } pulse)
            {
                instrument.PulseProgram = score.PulseTable.Count;
                Pulses(score, pulse, _longestPulse <= pulse.Count);
            }
            return instrument;
        }

        /// <summary>Where the pitches go round, counted from <paramref name="settled"/>, the call from which on nothing else changes.</summary>
        private static (int From, int Length)? RoundOfPitches(List<Pitch> pitches, int settled) =>
            Round(pitches, (a, b) => a == b, (a, b) => a == b) is { } round ? (Math.Max(round.From, settled), round.Length) : null;

        /// <summary>A pulse program: a width set and each run of calls it moves by the same amount
        /// after - the last run on and on - or a run of moves from wherever the width is.</summary>
        private static void Pulses(MagPlay.Score.Score score, List<HashSet<PulseCall>> pulse, bool goesRound)
        {
            // A width set where the program starts, if it can be; after that, moves where they can be.
            var calls = pulse.Select((ways, c) => ways.Where(w => w.Set == (c == 0)).DefaultIfEmpty(ways.First()).First()).ToList();

            const int OnAndOn = int.MaxValue / 2;
            var steps = new List<PulseStep>();
            for (int c = 0; c < calls.Count;)
            {
                int? width = calls[c].Set ? calls[c].Value : null;
                int next = width is null ? c : c + 1;
                int add = next < calls.Count && !calls[next].Set ? calls[next].Value : 0;
                int end = next;
                while (end < calls.Count && !calls[end].Set && calls[end].Value == add)
                    end++;
                end = Math.Max(end, c + 1);
                steps.Add(new PulseStep(width, add, end - c));
                c = end;
            }

            // A sweep that goes up and down again and again is written once; the last goes on and on. One come to rest
            // stays there, for the notes after that leave it alone.
            int loop = -1;
            if (goesRound && steps[^1].Add != 0 && Round(steps, (a, b) => a == b, (a, b) => a.Width == b.Width && a.Add == b.Add && a.Calls <= b.Calls) is { } round)
            {
                loop = score.PulseTable.Count + round.From;
                steps.RemoveRange(round.From + round.Length, steps.Count - round.From - round.Length);
            }
            else if (steps.Count > 0 && steps[^1].Add != 0)
            {
                steps[^1] = steps[^1] with { Calls = OnAndOn };
            }
            score.PulseTable.AddRange(steps);
            score.PulseTable.Add(new JumpStep(loop));
        }
    }
}
