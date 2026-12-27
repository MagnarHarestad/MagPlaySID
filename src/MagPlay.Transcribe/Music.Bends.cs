using MagPlay.Score;

namespace MagPlay.Transcribe;

/// <summary>
/// What moves a note's pitch besides its instrument's wave program, and what lets it go: slides, vibrato and the
/// gate off in the middle of a note. A player keeps them apart from the wave table - most add the two together only as
/// they write the pitch - and so does the score: they are taken out of what is heard before the notes are told apart by
/// their instruments, a slide and a gate off put on the rows they happen in, and a vibrato made the instrument's own when
/// most of its notes have it. What is not understood is left in, and becomes a part of the wave program as heard.
/// </summary>
public static partial class Music
{
    /// <summary>What a pitch does from a call on: moves by the same amount for so many calls, or swings.</summary>
    private abstract record Bend(int From, int To);

    /// <summary>A slide by <paramref name="Speed"/> on the calls <paramref name="From"/> to <paramref name="To"/>, but
    /// for those that start a row where the player <paramref name="Rests"/> on them.</summary>
    private sealed record Slide(int From, int To, int Speed, bool Rests) : Bend(From, To);

    /// <summary>
    /// A vibrato from its first move on: how much each call moves the pitch, as so many times
    /// <paramref name="Depth"/> each, and how often it turns. One that never does may as well be the start of a slide.
    /// It goes on to the note's end, unless something <paramref name="Ends"/> it.
    /// </summary>
    private sealed record Swing(int From, int To, int[] Times, int Depth, int Turns, bool Ends) : Bend(From, To);

    /// <summary>A stretch of a note on one pitch of the table - all of it, or from one note glided or tied to until the
    /// next - and how the pitch is bent in it.</summary>
    private sealed record Held(int From, int To, int Note, List<Bend> Bends);

    /// <summary>A note as drafted: its span, its row, the gate's going off in the middle of it, -1 for none, and its
    /// stretches, the rows that start each but the first with them.</summary>
    private sealed class Draft
    {
        public required NoteSpan Span { get; init; }
        public required int LetGo { get; init; }
        public required List<(Held Held, Row? Row)> Stretches { get; init; }
        public Row Row { get; set; } = Row.Hold;
        public Sound? Sound { get; set; }
    }

    /// <summary>What a vibrato may take the pitch through from its lowest to its highest, as a share of it.</summary>
    private const double SwingRange = 0.28;

    /// <summary>How far a slide may move in a call, as a share of the pitch: beyond it is a leap of the wave program's.</summary>
    private const double SlideRange = 0.19;

    /// <summary>
    /// How the pitch is bent on the calls <paramref name="from"/> up to <paramref name="to"/> - from <paramref name="there"/>
    /// on, where a glide has come to its note - once the wave program has come to the pitch it stays on: the calls at the
    /// end with one waveform, none of whose moves is a leap from one of the table's notes to another. With the note
    /// <paramref name="known"/>, <paramref name="frames"/> are those of its bends alone, all of them from there on.
    /// </summary>
    private static Held Bends(int[] table, Frame[] frames, int from, int there, int to, int[] rowStart, int? known = null)
    {
        var none = new Held(from, to, known ?? -1, []);
        if (known is { } played)
            return BendsFrom(there, played);
        if (to - there < SlideCalls)
            return none;
        int start = to - 1;
        while (start > there && ((frames[start].Control ^ frames[start - 1].Control) & 0xFE) == 0 && frames[start].Tonal && !Leaps(frames[start - 1].Frequency, frames[start].Frequency))
            start--;
        for (int into = 0; start < to - 1 && into < LeadCalls && Array.BinarySearch(table, frames[start].Frequency) < 0; into++)
            start++;
        int note = Array.BinarySearch(table, frames[start].Frequency);
        return note < 0 || to - start < SlideCalls - 1 || !frames[start].Tonal ? none : BendsFrom(start, note);

        int Move(int call) => frames[call].Frequency - frames[call - 1].Frequency;

        Held BendsFrom(int start, int note)
        {
            var bends = new List<Bend>();
            int odd = 0;
            for (int c = start + 1; c < to;)
            {
                if (Move(c) == 0)
                {
                    c++;
                    continue;
                }

                if (Swings(c) is var (end, turns) && end > c)
                {
                    bends.Add(SwingOf(frames, c, end, turns, end < to));
                    c = end;
                    continue;
                }

                int first = Move(c), last = c;
                bool? rests = null;
                for (; last + 1 < to; last++)
                {
                    bool moves = Move(last + 1) == first;
                    if (rowStart[last + 1] == last + 1)
                    {
                        // On a row's first call it goes on, or rests: as it did on the one before.
                        bool rested = Move(last + 1) == 0 && last + 2 < to && Move(last + 2) == first;
                        if (!(moves || rested) || (rests is { } was && was != rested))
                            break;
                        rests = rested;
                    }
                    else if (!moves)
                    {
                        break;
                    }
                }
                // A move made alone is no slide - but the first of a vibrato, where the note ends with it. The wave program is
                // left to make it; one that makes many is no player's bend.
                if (last == c && known is not null)
                {
                    bends.Add(new Slide(c, c, first, false));
                    c++;
                    continue;
                }
                if (last == c)
                {
                    if (last == to - 1 && bends.Count == 0)
                        bends.Add(SwingOf(frames, c, to, 0, false));
                    if (++odd > LeadCalls)
                        break;
                    c++;
                    continue;
                }
                bends.Add(last == to - 1 && bends.Count == 0 && last - c + 1 < LongestSwing ? SwingOf(frames, c, to, 0, false) : new Slide(c, last, first, rests == true));
                c = last + 1;
            }
            return new Held(from, to, note, bends);
        }

        // How far a vibrato that starts on a call goes, and how often it turns: up and down for as many calls each time, and
        // about as far, but for the first swing, which starts in the middle, and the last, cut short; not going on past its
        // last turn if something else happens there.
        (int End, int Turns) Swings(int from)
        {
            int low = frames[from - 1].Frequency, high = low, limit = (int)(low * SwingRange);
            int begun = from, turns = 0, calls = 0, moved = 0, longest = 0, way = Math.Sign(Move(from)), last = from;
            for (int c = from; ; c++)
            {
                int sign = c < to ? Math.Sign(Move(c)) : 0;
                bool away = c < to && Math.Max(high, frames[c].Frequency) - Math.Min(low, frames[c].Frequency) > limit;
                if (c < to && !away && (sign == 0 || sign == way))
                {
                    (low, high) = (Math.Min(low, frames[c].Frequency), Math.Max(high, frames[c].Frequency));
                    last = sign != 0 ? c : last;
                    if (last - begun < LongestSwing)
                        continue;
                }

                // The swing just over: of the length and the depth of those before it?
                int length = c - begun, depth = Math.Abs(frames[c - 1].Frequency - frames[begun - 1].Frequency);
                bool whole = c < to && !away && sign != 0 && sign != way;
                bool like = turns == 0 ? length <= LongestSwing
                    : turns == 1 && whole && moved > depth + depth / 2 ? false
                    : turns == 1 ? length <= 2 * longest + 1 && depth <= 2 * moved + moved / 2
                    : whole ? Math.Abs(length - calls) <= 1 && Math.Abs(depth - moved) * 3 <= moved
                    : last - begun + 1 <= calls + 1 && depth <= moved + moved / 3;
                if (!like)
                    return turns >= 3 ? (begun, turns - 1) : (from, 0);
                if (!whole)
                {
                    // To the note's end, or as far as it was a vibrato. A pitch that only takes turns with another is no vibrato.
                    bool ended = c == to;
                    return longest < 2 || turns < 1 || (!ended && turns < 3) || (turns == 1 && high - low > limit / 2) ? (from, 0) : ended ? (to, turns) : (begun, turns - 1);
                }
                longest = Math.Max(longest, length);
                (calls, moved) = (length, depth);
                (low, high) = (Math.Min(low, frames[c].Frequency), Math.Max(high, frames[c].Frequency));
                (begun, last, way) = (c, c, sign);
                turns++;
            }
        }

        bool Leaps(int was, int now)
        {
            if (was == now)
                return false;
            return (Array.BinarySearch(table, was) >= 0 && Array.BinarySearch(table, now) >= 0) || Math.Abs(now - was) > Math.Max(was, now) * SlideRange;
        }
    }

    /// <summary>The calls a vibrato goes one way at the most: longer is a slide.</summary>
    private const int LongestSwing = 24;

    private static Swing SwingOf(Frame[] frames, int from, int to, int turns, bool ends)
    {
        var times = new int[to - from];
        int depth = 0;
        for (int c = from; c < to; c++)
        {
            times[c - from] = frames[c].Frequency - frames[c - 1].Frequency;
            depth = Common(depth, Math.Abs(times[c - from]));
        }
        for (int i = 0; i < times.Length; i++)
            times[i] /= Math.Max(1, depth);
        return new Swing(from, to - 1, times, depth, turns, ends);

        static int Common(int a, int b)
        {
            while (b != 0)
                (a, b) = (b, a % b);
            return a;
        }
    }

    /// <summary>The voice's calls as its wave programs alone have them: from <paramref name="start"/> up to
    /// <paramref name="end"/> without <paramref name="held"/>'s bends, and with the gate held on from
    /// <paramref name="letGo"/>, where it went off. Only the gate where they are not <paramref name="bent"/>.</summary>
    private static void Straighten(Frame[] plain, Held held, int end, int letGo, bool bent)
    {
        int away = 0;
        foreach (var (bend, next) in held.Bends.Where(_ => bent).Select((b, i) => (b, i + 1 < held.Bends.Count ? held.Bends[i + 1].From : held.To)))
        {
            int before = plain[bend.From - 1].Frequency + away, was = away;
            for (int c = bend.From; c < next; c++)
            {
                if (c <= bend.To)
                    was = away + plain[c].Frequency - before;
                plain[c] = plain[c] with { Frequency = plain[c].Frequency - was };
            }
            away = was;
        }
        for (int c = letGo; letGo >= 0 && c < end; c++)
            plain[c] = plain[c] with { Control = plain[c].Control | 1 };
    }

    /// <summary>
    /// Which of the things notes do at a call of their own is their instrument's doing: of the notes that start alike -
    /// the same envelope and first waveforms - and last that long, three in four, and two at least, do the same at the same
    /// call after their start.
    /// </summary>
    private sealed class Habits(Frame[] frames, NoteSpan[] spans)
    {
        private readonly (int, int, int, int, int)[] _stems = [.. spans.Select(span =>
        {
            int At(int call) => span.Start + call < span.End - span.Tail ? frames[span.Start + call].Control & 0xFE : -1;
            return (frames[span.Start].AttackDecay, frames[span.Start].SustainRelease, At(0), At(1), At(2));
        })];
        private readonly Dictionary<((int, int, int, int, int) Stem, int Call, int What), (int Count, int Shortest, int Longest)> _done = [];

        private int Length(int note) => spans[note].End - spans[note].Tail - spans[note].Start;

        /// <summary>Note number <paramref name="note"/> does <paramref name="what"/> so many calls after its start.</summary>
        public void Add(int note, int call, int what)
        {
            var key = (_stems[note], call, what);
            var (count, shortest, longest) = _done.GetValueOrDefault(key, (0, int.MaxValue, 0));
            _done[key] = (count + 1, Math.Min(shortest, Length(note)), Math.Max(longest, Length(note)));
        }

        /// <summary>That is its instrument's doing - with <paramref name="whatever"/>, only when notes of different
        /// lengths do it.</summary>
        public bool Has(int note, int call, int what, bool whatever = false)
        {
            var (count, shortest, longest) = _done.GetValueOrDefault((_stems[note], call, what));
            return count >= 2 && (!whatever || shortest < longest) && count * 4 >= Alike(note, call) * 3;
        }

        private readonly Dictionary<((int, int, int, int, int) Stem, int Call), int> _alike = [];

        /// <summary>How many notes start as this one does and last past <paramref name="call"/>.</summary>
        public int Alike(int note, int call)
        {
            if (!_alike.TryGetValue((_stems[note], call), out int alike))
                _alike[(_stems[note], call)] = alike = Enumerable.Range(0, spans.Length).Count(i => _stems[i] == _stems[note] && Length(i) > call);
            return alike;
        }
    }

    // ------------------------------------------------------------------ the instruments' vibrato

    /// <summary>A vibrato as several notes have it: its delay, how it goes, the ways its depth can be said that fit them
    /// all - so much, or the step to the next semitone halved so many times - and how many notes have it.</summary>
    private sealed class Vibrating(int delay, int[] times, HashSet<(bool Shared, int Value)> depths)
    {
        public int Delay => delay;
        public int[] Times => times;
        public HashSet<(bool Shared, int Value)> Depths => depths;
        public int Notes { get; set; }

        /// <summary>It is <paramref name="swing"/>'s too, heard for as long as that is.</summary>
        public bool Fits(int wait, Swing swing, HashSet<(bool, int)> ways)
        {
            if (wait != delay || swing.Times.Length > times.Length || !depths.Overlaps(ways))
                return false;
            return swing.Times.AsSpan().SequenceEqual(times.AsSpan(0, swing.Times.Length));
        }

        /// <summary>The vibrato as the score says it.</summary>
        public Vibrato ToVibrato()
        {
            // By the note where that fits: it is the rarer to fit by chance.
            var (shared, value) = depths.OrderByDescending(d => d.Shared).ThenBy(d => d.Value).First();
            return VibratoOf(delay, times, shared ? 0 : value, shared ? value : null, ends: false);
        }
    }

    /// <summary>The halvings of a semitone's step looked at for a vibrato's depth.</summary>
    private const int MostHalvings = 10;

    private static HashSet<(bool Shared, int Value)> Depths(int[] table, int note, int depth)
    {
        var ways = new HashSet<(bool, int)> { (false, depth) };
        for (int halved = 0; note >= 0 && note + 1 < table.Length && halved < MostHalvings; halved++)
        {
            if ((table[note + 1] - table[note]) >> halved == depth)
                ways.Add((true, halved));
        }
        return ways;
    }

    /// <summary>A vibrato from how each call moves the pitch: runs of calls alike, and the round they go in once it is
    /// heard twice - unless the vibrato <paramref name="ends"/>.</summary>
    private static Vibrato VibratoOf(int delay, int[] times, int depth, int? shared, bool ends)
    {
        var runs = new List<(int Calls, int Times)>();
        foreach (int time in times)
        {
            if (runs.Count > 0 && runs[^1].Times == time)
                runs[^1] = (runs[^1].Calls + 1, time);
            else
                runs.Add((1, time));
        }
        // From one turn to the next, as most of them are.
        int speed = runs.Count == 0 ? 0 : runs.Skip(runs.Count > 2 ? 1 : 0).GroupBy(r => r.Calls).MaxBy(g => g.Count())!.Key;
        int loop = -1;
        if (!ends && Round(runs, (a, b) => a == b, (a, b) => a.Times == b.Times && a.Calls <= b.Calls) is { } round)
        {
            loop = round.From;
            runs.RemoveRange(round.From + round.Length, runs.Count - round.From - round.Length);
        }
        return new Vibrato(delay, speed, depth, shared, runs, loop);
    }

    /// <summary>
    /// Where steps start to go round and how many make a round, the shortest there is: each the same as the one a round
    /// before, for a whole round at least after the first; the last, cut short, by <paramref name="ends"/>. Null when they
    /// do not go round.
    /// </summary>
    private static (int From, int Length)? Round<T>(IReadOnlyList<T> steps, Func<T, T, bool> same, Func<T, T, bool> ends)
    {
        for (int length = 1; length <= steps.Count / 2; length++)
        {
            int from = steps.Count - length;
            if (from < 1 || !ends(steps[^1], steps[^(length + 1)]))
                continue;
            from--;
            while (from > 0 && same(steps[from - 1], steps[from - 1 + length]))
                from--;
            if (steps.Count - from >= 2 * length)
                return (from, length);
        }
        return null;
    }

    /// <summary>
    /// The vibrato of each sound: the one that most of its notes that last long enough have, if they do; and what each
    /// note does otherwise on its rows.
    /// </summary>
    private static Dictionary<Sound, Vibrating> Vibratos(int[] table, IEnumerable<Draft> drafts)
    {
        var own = new Dictionary<Sound, Vibrating>();
        foreach (var notes in drafts.GroupBy(d => d.Sound!))
        {
            var heard = notes.SelectMany(n => n.Stretches.Select(s => s.Held)).ToList();
            var kinds = new List<Vibrating>();
            foreach (var held in heard.Where(h => h.Bends is [Swing { Ends: false }, ..]).OrderByDescending(h => ((Swing)h.Bends[0]).Times.Length))
            {
                var swing = (Swing)held.Bends[0];
                var ways = Depths(table, held.Note, swing.Depth);
                var kind = kinds.FirstOrDefault(k => k.Fits(swing.From - held.From, swing, ways));
                if (kind is null)
                {
                    // One that has not turned yet can be any.
                    if (swing.Turns == 0)
                        continue;
                    kinds.Add(kind = new Vibrating(swing.From - held.From, swing.Times, ways));
                }
                kind.Depths.IntersectWith(ways);
                kind.Notes++;
            }
            if (kinds.MaxBy(k => k.Notes) is not { } most)
                continue;
            // The notes that would have it by now, and do not.
            int without = heard.Count(h => (h.Bends.Count == 0 ? h.To : h.Bends[0].From) - h.From > most.Delay + 1);
            if (most.Notes > without)
                own[notes.Key] = most;
        }
        return own;
    }

    // ------------------------------------------------------------------ the rows

    /// <summary>The rows of a voice's notes: their own, those of the notes they glide and tie on to, and what bends them
    /// and lets them go, on the rows that happens in.</summary>
    private static List<(int Start, Row Row)> Events(int[] table, List<Draft> drafts, Dictionary<Sound, Vibrating> vibratos, int[] rowStart)
    {
        var rows = new List<(int Start, Row Row)>();
        foreach (var draft in drafts)
        {
            var changes = new List<(int Call, Func<int, int, Effect> Effect)>();
            var vibrato = vibratos.GetValueOrDefault(draft.Sound!);
            var starts = new List<(int Start, Row Row)> { (draft.Span.Start, draft.Row) };
            foreach (var (held, row) in draft.Stretches)
            {
                if (row is not null)
                    starts.Add((held.From, row));
                Bent(held, vibrato, changes);
            }

            int next = 0;
            foreach (var (call, effect) in changes.OrderBy(c => c.Call))
            {
                while (next < starts.Count && starts[next].Start <= call)
                    rows.Add(starts[next++]);
                Put(call, effect);
            }
            rows.AddRange(starts.Skip(next));
            if (draft.LetGo >= 0)
                LetGo(draft.LetGo);
        }
        return rows;

        // The effects of what bends a stretch, but for what its instrument's vibrato does.
        void Bent(Held held, Vibrating? vibrato, List<(int Call, Func<int, int, Effect> Effect)> changes)
        {
            int moves = held.Bends.Count > 0 ? held.Bends[0].From : held.To;
            var first = held.Bends.FirstOrDefault() as Swing;
            bool own = first is { Ends: false } && vibrato is not null && vibrato.Fits(first.From - held.From, first, Depths(table, held.Note, first.Depth));
            // Its instrument would have it swing before it moves, or another way.
            bool other = !own && vibrato is not null && held.From + vibrato.Delay < moves + (first is not null ? 1 : 0);
            if (other)
                changes.Add((held.From, (_, _) => new VibratoEffect(0, 0)));
            foreach (var bend in held.Bends)
            {
                if (bend == first && own)
                    continue;
                if (bend is Swing { Turns: > 0 } swing)
                {
                    changes.Add((swing.From, (_, into) =>
                    {
                        var set = VibratoOf(into, swing.Times, swing.Depth, null, swing.Ends);
                        return new VibratoEffect(set.Speed, set.Depth, set);
                    }));
                    continue;
                }
                int speed = bend is Slide slide ? slide.Speed : ((Swing)bend).Times[0] * ((Swing)bend).Depth;
                for (int from = bend.From; from <= bend.To;)
                {
                    int to = from;
                    while (to < bend.To && rowStart[to + 1] == rowStart[from])
                        to++;
                    // Rested on, a row's first call is not its.
                    int begins = from, calls = to - from + 1;
                    if (bend is Slide { Rests: true } && rowStart[from] == from && from > bend.From)
                        (begins, calls) = (from + 1, calls - 1);
                    bool whole = to < bend.To || to + 1 >= rowStart.Length || rowStart[to + 1] != rowStart[from];
                    if (calls > 0)
                        changes.Add((begins, (into, _) => new Portamento(speed, into, whole ? null : calls)));
                    from = to + 1;
                }
            }
        }

        // What happens at a call, on the row it is in: that of a note there already, or one that holds on. An effect is
        // told how many calls into its row that is, and how many after the row's note, which may be delayed.
        void Put(int call, Func<int, int, Effect> effect)
        {
            int row = rowStart[call], at = rows.Count - 1;
            if (at >= 0 && rowStart[rows[at].Start] == row)
            {
                // The first of a grid row's lasts from the row's start, the others from their own.
                bool first = at == 0 || rowStart[rows[at - 1].Start] != row;
                rows[at] = (rows[at].Start, rows[at].Row with { Effects = [.. rows[at].Row.Effects, effect(call - (first ? row : rows[at].Start), call - rows[at].Start)] });
                return;
            }
            rows.Add((row, Row.Hold with { Effects = [effect(call - row, call - row)] }));
        }

        void LetGo(int call)
        {
            int at = rows.FindLastIndex(r => r.Start <= call);
            if (rowStart[call] == call && rows[at].Start < call)
            {
                rows.Insert(at + 1, (call, new Row { Note = RowNote.GateOff }));
                return;
            }
            if (rows[at].Start == call && rows[at].Row is { Note.Kind: RowNoteKind.Hold } held)
            {
                rows[at] = (call, held with { Note = RowNote.GateOff });
                return;
            }
            int row = rowStart[call];
            if (rowStart[rows[at].Start] != row)
            {
                rows.Insert(at + 1, (row, Row.Hold with { Effects = [new NoteCut(call - row)] }));
                return;
            }
            bool first = at == 0 || rowStart[rows[at - 1].Start] != row;
            rows[at] = (rows[at].Start, rows[at].Row with { Effects = [.. rows[at].Row.Effects, new NoteCut(call - (first ? row : rows[at].Start))] });
        }
    }
}
