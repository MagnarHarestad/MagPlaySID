using MagPlay.Score;

namespace MagPlay.Transcribe;

/// <summary>
/// The pitches of a tune whose player was followed (<see cref="PitchTrace"/>): which note each is, and how far it is bent
/// from it, as the player itself has them. Nothing then has to be told from how the pitch moves - a slide that goes by a
/// note, a vibrato no wider than a wave table's own steps, a detune - and all that is not a note of the table's is a bend.
/// </summary>
public static partial class Music
{
    /// <summary>A voice's calls with the pitches its notes and wave programs have, each named by its note where it is one
    /// of the table's, and how far each call's pitch is bent from it.</summary>
    private sealed record Followed(Frame[] Plain, int[] Bend);

    /// <summary>Of the calls with a pitch that is heard, the share the following has to have right, and to know the note of.</summary>
    private const double FollowedRight = 0.95, FollowedNoted = 0.3;

    /// <summary>The most places in a player's memory that its notes are read from: more is not a table of notes.</summary>
    private const int MostNotes = 256;

    /// <summary>How far a note of the player's table may be from the semitones they all are near.</summary>
    private const double OffTune = 0.3;

    /// <summary>
    /// The voices of <paramref name="recording"/> as its player made their pitches, the frequencies of the notes it uses put
    /// in <paramref name="table"/>; null where it was not followed, or what it reads is no table of notes.
    /// </summary>
    private static Followed[]? Follow(Recording recording, Frame[][] frames, List<int>[] rises, int[] table)
    {
        if (recording.Traced is not { } traced || traced.Table.Count is 0 or > MostNotes)
            return null;

        var standard = NoteTables.MagSidPal();
        var uses = new Dictionary<int, int>();
        int heard = 0, right = 0, noted = 0;
        for (int v = 0; v < traced.Pitches.Length; v++)
        {
            for (int c = 0; c < frames[v].Length; c++)
            {
                var pitch = traced.Pitches[v][c];
                if (!frames[v][c].Gate || !frames[v][c].Tonal)
                    continue;
                heard++;
                if (pitch.Frequency != frames[v][c].Frequency)
                    continue;
                right++;
                if (pitch.At < 0)
                    continue;
                noted++;
                uses[pitch.At] = uses.GetValueOrDefault(pitch.At) + 1;
            }
        }
        if (heard == 0 || right < heard * FollowedRight || noted < heard * FollowedNoted)
            return null;

        // The table's own tuning, and the note each place in it is. A place may hold no frequency at all: a rest, which is no
        // note and says nothing of the tuning.
        double tuning = Tuning([.. uses.Where(u => traced.Table[u.Key] > 0).SelectMany(u => Enumerable.Repeat(traced.Table[u.Key], Math.Min(u.Value, 16)))], standard);
        var notes = new Dictionary<int, int>();
        int off = 0;
        foreach (var (at, frequency) in traced.Table)
        {
            if (frequency <= 0)
                continue;
            int note = Nearest(frequency, standard, tuning);
            if (note < 0 || Math.Abs(12 * Math.Log2(frequency / (double)standard[note]) - tuning) > OffTune)
                off += uses.GetValueOrDefault(at);
            else
                notes[at] = note;
        }
        if (off > noted / 10)
            return null;
        foreach (var places in notes.GroupBy(n => n.Value))
            table[places.Key] = traced.Table[places.MaxBy(p => uses.GetValueOrDefault(p.Key)).Key];

        var followed = new Followed[frames.Length];
        for (int v = 0; v < frames.Length; v++)
        {
            var plain = (Frame[])frames[v].Clone();
            var bend = new int[plain.Length];
            for (int c = 0; c < plain.Length; c++)
            {
                var (frequency, at, made) = traced.Pitches[v][c];
                if (frequency != plain[c].Frequency || !notes.TryGetValue(at, out int note))
                    continue;
                // What tables add to the note is a detune where that is little; else it is where a vibrato or a slide starts.
                int detune = made - table[note];
                if (Math.Abs(detune) > table[note] * MostDetune)
                    detune = 0;
                bend[c] = (short)(frequency - table[note] - detune);
                plain[c] = plain[c] with { Frequency = table[note] + detune, Note = note, Detune = detune };
            }
            Between(table, plain, bend, rises[v]);
            Wavering(plain, bend, rises[v]);
            Arrivals(plain, bend, rises[v]);
            followed[v] = new Followed(plain, bend);
        }
        return followed;
    }

    /// <summary>The most a note is out of tune with the table, as a share of it: half a semitone.</summary>
    private const double MostDetune = 0.029;

    /// <summary>Detunes a note has at the most: with more, a table moves it, as a vibrato that is one.</summary>
    private const int MostDetunes = 2;

    /// <summary>The times a detune changes in a note at the most, by the same token.</summary>
    private const int MostRetuned = 3;

    /// <summary>The times a pitch comes evenly from one note of the table to the next to it, or back, for it to be made of the two.</summary>
    private const int FewestCrossings = 2;

    /// <summary>
    /// A player may bend a note down by going to the one below it in its table and adding a share of the step up to it again. Its
    /// pitch then comes evenly from the one to the other and back, in the middle of a note: where it is nearer to the upper, that
    /// is the note, bent down.
    /// </summary>
    private static void Between(int[] table, Frame[] plain, int[] bend, List<int> starts)
    {
        bool NearerNext(int c) => plain[c].Note is { } note && note + 1 < table.Length && bend[c] < table[note + 1] - table[note] && bend[c] * 2 > table[note + 1] - table[note];
        for (int i = 0; i < starts.Count; i++)
        {
            int end = i + 1 < starts.Count ? starts[i + 1] : plain.Length, crossings = 0;
            for (int c = starts[i] + 1; c < end; c++)
            {
                if (plain[c].Note is not { } note || plain[c - 1].Note is not { } before || Math.Abs(note - before) != 1 || !NearerNext(note < before ? c : c - 1))
                    continue;
                int step = table[Math.Max(note, before)] - table[Math.Min(note, before)];
                if (Math.Abs(plain[c].Frequency + bend[c] - plain[c - 1].Frequency - bend[c - 1]) * 2 < step)
                    crossings++;
            }
            for (int c = starts[i]; c < end && crossings >= FewestCrossings; c++)
            {
                if (!NearerNext(c))
                    continue;
                int note = plain[c].Note!.Value + 1;
                bend[c] += plain[c].Frequency - table[note];
                plain[c] = plain[c] with { Frequency = table[note], Note = note, Detune = 0 };
            }
        }
    }

    /// <summary>A note whose detune changes again and again is bent.</summary>
    private static void Wavering(Frame[] plain, int[] bend, List<int> starts)
    {
        var detunes = new HashSet<int>();
        for (int i = 0; i < starts.Count; i++)
        {
            int end = i + 1 < starts.Count ? starts[i + 1] : plain.Length;
            detunes.Clear();
            int retuned = 0;
            for (int c = starts[i]; c < end; c++)
            {
                if (plain[c].Note is null)
                    continue;
                detunes.Add(plain[c].Detune);
                if (c > starts[i] && plain[c - 1].Note is not null && plain[c].Detune != plain[c - 1].Detune)
                    retuned++;
            }
            if (detunes.Count <= MostDetunes && retuned <= MostRetuned)
                continue;
            for (int c = starts[i]; c < end; c++)
            {
                if (plain[c].Note is null)
                    continue;
                bend[c] += plain[c].Detune;
                plain[c] = plain[c] with { Frequency = plain[c].Frequency - plain[c].Detune, Detune = 0 };
            }
        }
    }

    /// <summary>
    /// A player that keeps the note and the slide in one variable is on the note glided from until it is there. Such a glide
    /// is one to the note it comes to from its first move on, as it is where they are kept apart.
    /// </summary>
    private static void Arrivals(Frame[] plain, int[] bend, List<int> starts)
    {
        int Sounds(int c) => plain[c].Frequency + bend[c];
        int next = 0, start = 0;
        for (int c = 1; c < plain.Length; c++)
        {
            while (next < starts.Count && starts[next] <= c)
                start = starts[next++];
            if (start == c || plain[c].Note is not { } note || plain[c - 1].Note is not { } before || note == before || bend[c - 1] == 0)
                continue;
            int way = Math.Sign(plain[c].Frequency - plain[c - 1].Frequency), move = Sounds(c) - Sounds(c - 1);
            if (Math.Sign(bend[c - 1]) != way || Math.Sign(move) == -way)
                continue;

            int from = c, most = 0;
            for (int rests = 0; from - 1 > start && plain[from - 1].Note == before && plain[from - 2].Note == before; from--)
            {
                int moved = Sounds(from - 1) - Sounds(from - 2);
                if (Math.Sign(moved) == -way || (moved == 0 && ++rests > 1))
                    break;
                rests = moved == 0 ? rests : 0;
                most = Math.Max(most, Math.Abs(moved));
            }
            if (Math.Abs(move) > most)
                continue;
            while (from < c && Sounds(from) == Sounds(from - 1))
                from++;
            for (int k = from; k < c; k++)
            {
                bend[k] = Sounds(k) - plain[c].Frequency;
                plain[k] = plain[k] with { Frequency = plain[c].Frequency, Note = note, Detune = plain[c].Detune };
            }
        }
    }

    /// <summary>The glides of a note followed, beside its ties: the note changes, and the pitch goes on from where it was.</summary>
    private static void GlidesFollowed(Followed followed, int from, int to, Grid grid, List<(int Start, Row Row)> glides)
    {
        var (plain, bend) = followed;
        for (int c = from + 1; c < to; c++)
        {
            if (plain[c].Note is not { } note || plain[c - 1].Note is not { } before || note == before || bend[c] == 0)
                continue;
            int apart = plain[c].Frequency - plain[c - 1].Frequency, move = apart + bend[c] - bend[c - 1];
            if (Math.Sign(bend[c]) == Math.Sign(apart) || Math.Abs(move) * 2 > Math.Abs(apart))
                continue;
            int speed = move != 0 || c + 1 >= to ? move : bend[c + 1] - bend[c];
            // Its row starts on the call before its first move, or on that when it is a row's first.
            bool atOnce = move != 0 && (grid.Into(c) == 0 || c - 1 == from);
            int start = move != 0 && !atOnce ? c - 1 : c;
            glides.RemoveAll(g => g.Start >= start && g.Start <= c);
            glides.Add((start, Row.Of(note, 0, new TonePortamento(Math.Max(1, Math.Abs(speed)), atOnce))));
        }
    }

    /// <summary>The control byte of a bend's calls: one with a pitch.</summary>
    private const int Heard = 0x41;

    /// <summary>Bends in a row, up and down, that are put as one: a vibrato of its own kind.</summary>
    private const int MostAlone = 3;

    /// <summary>How the pitch is bent on the calls <paramref name="from"/> up to <paramref name="to"/> - and on through the
    /// hard restart up to <paramref name="end"/>, while the note stays - of a note, or of one that <paramref name="row"/> glides or
    /// ties on to. <paramref name="curve"/> is written over with its bends alone. One that <paramref name="holds"/> the pitch before it
    /// on its first call is bent from the next.</summary>
    private static Held BendsFollowed(int[] table, Followed followed, Frame[] curve, Row? row, int from, int to, int end, int[] rowStart, bool holds)
    {
        var (plain, bend) = followed;
        int Sounds(int c) => plain[c].Frequency + bend[c];
        int last = to;
        while (last < end && last > from && plain[last].Note == plain[last - 1].Note)
            last++;
        int note = row?.Note.Note ?? -1;
        for (int c = from; c < to && note < 0; c++)
            note = plain[c].Note ?? -1;
        if (note < 0)
            return new Held(from, to, -1, []);

        // What a glide's or a tie's row does by itself is left out: what the player does besides is bent, as it is where a
        // glide stops a little off its note.
        int start = from - 1, tuned = row is null ? 0 : table[note] + plain[start].Detune, away = 0, was = row is null ? 0 : Sounds(start) - tuned;
        var glide = row?.Effects.OfType<TonePortamento>().FirstOrDefault();
        bool gliding = glide is { Speed: > 0 };
        if (glide is { Speed: 0 })
            was = 0;
        for (int c = from; c < last; c++)
        {
            int now = row is not null ? Sounds(c) - tuned : c == from && holds ? 0 : bend[c], there = was;
            if (gliding && (c > from || glide!.AtOnce))
            {
                there = was < 0 ? Math.Min(0, was + glide!.Speed) : Math.Max(0, was - glide!.Speed);
                gliding = there != 0;
            }
            away += now - there;
            was = now;
            curve[c] = new Frame(table[note] + away, 0, Heard, 0, 0);
        }
        if (start >= 0)
            curve[start] = new Frame(table[note], 0, Heard, 0, 0);
        var held = Bends(table, curve, from, Math.Max(start, 0), last, rowStart, note);

        // One vibrato after another on a row is one that starts another way than it goes on.
        for (int i = 1; i < held.Bends.Count; i++)
        {
            if (held.Bends[i - 1] is Swing { Turns: > 0 } first && held.Bends[i] is Swing { Turns: > 0 } then && rowStart[first.From] == rowStart[then.From])
            {
                held.Bends[i - 1] = SwingOf(curve, first.From, then.To + 1, first.Turns + then.Turns, then.Ends);
                held.Bends.RemoveAt(i--);
            }
        }
        // What goes neither evenly nor round and round is a vibrato of its own.
        if (held.Bends.Count > MostAlone && held.Bends.Any(b => b is Slide { Speed: > 0 }) && held.Bends.Any(b => b is Slide { Speed: < 0 }))
        {
            int first = held.Bends[0].From, until = held.Bends[^1].To + 1;
            return held with { Bends = [SwingOf(curve, first, until, 1, ends: true)] };
        }
        return held;
    }
}
