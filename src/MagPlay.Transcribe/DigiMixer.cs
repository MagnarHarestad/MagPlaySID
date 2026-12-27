using MagPlay.C64;
using MagPlay.Score;

namespace MagPlay.Transcribe;

/// <summary>What a digi channel plays from <paramref name="Cycle"/> on: <paramref name="Sample"/>, a place in
/// <see cref="MixedDigi.Samples"/>, at <paramref name="Speed"/> bytes of it for each value played. It starts there,
/// or - where <paramref name="Starts"/> is false - goes on at another pitch.</summary>
public readonly record struct DigiNote(long Cycle, int Sample, double Speed, bool Starts);

/// <summary>A sample a digi's channels play: where it is in the C64's memory, how many bytes of it are played, and how
/// many bytes one wave of it is - null for one without a pitch, as a drum. <paramref name="Loops"/> when its end is
/// played over and over.</summary>
public sealed record DigiSample(int Address, int Bytes, double? Wave, bool Loops);

/// <summary>A stretch of a digi channel in which it sounds, from one cycle to another, and the sample it plays.</summary>
public readonly record struct DigiSounding(long From, long To, int Sample);

/// <summary>
/// A digi mixed in software: what each of its channels plays. Its sound goes to the chip as one stream of values -
/// through the third voice's waveform, or the volume - so the chip is never told a note.
/// </summary>
/// <param name="Samples">The samples, in the order first heard.</param>
/// <param name="Channels">Each channel's notes.</param>
/// <param name="Soundings">When each channel sounds, and with which sample.</param>
/// <param name="Rate">The values played a second.</param>
/// <param name="ThroughVolume">Whether it is heard through the volume; otherwise it is through a voice.</param>
public sealed record MixedDigi(IReadOnlyList<DigiSample> Samples, IReadOnlyList<DigiNote>[] Channels, IReadOnlyList<DigiSounding>[] Soundings, double Rate, bool ThroughVolume)
{
    /// <summary>The pitch heard, in Hz; null for a sample without one.</summary>
    public double? PitchOf(DigiNote note) => Samples[note.Sample].Wave is { } wave ? note.Speed * Rate / wave : null;
}

/// <summary>
/// Listens to a tune's mixer as the tune plays - THCM's, which LMan's tunes and others' play two voices of the SID and
/// up to four channels of an Amiga module with. Once a frame it adds the next stretch of each channel's sample into a
/// buffer, that an interrupt then plays.
///
/// It runs from the zero page, where it writes into its own instructions what it is to read next: for each channel the
/// table of steps for its pitch - how far into the sample each value is - and where in the sample it has come to. Those
/// two, looked at once a frame, are the channel's notes: a pitch, and a sample that starts where the one before would
/// not have gone on. A channel that only plays at the mixer's own rate has no table, and is added straight in.
/// </summary>
public sealed class DigiMixer
{
    /// <summary>The values a table of steps is for: each instruction that reads a sample does so many a frame.</summary>
    private const int Steps = 39;

    /// <summary>The calls in which the mixer is looked for: it is put in place before the music starts.</summary>
    private const int LookFor = 1000;

    /// <summary>The bytes from where a channel was to have come to that it may be and still go on from there: a step read
    /// from a table of whole bytes is known to one or two in a hundred, and there are 156 or more a frame.</summary>
    private const int Near = 4;

    /// <summary>The frames a new pitch has to stay to be a note's: a slide's end is, an arpeggio's and a vibrato's are not.</summary>
    private const int Settled = 4;

    private const int LdyAbsX = 0xBC, LdxAbsY = 0xBE, LdaAbsY = 0xB9, LdaAbsX = 0xBD, AdcAbsX = 0x7D, AdcAbsY = 0x79,
                      StaZero = 0x85, StaAbs = 0x8D, StaAbsX = 0x9D, StaAbsY = 0x99, Rts = 0x60;

    private readonly MagPlay.C64.C64 _computer;
    private readonly byte[] _ram;
    private int _calls;

    /// <summary>The mixer's instructions that read a channel's sample, once found: each where its address is, and where
    /// that of its table of steps is - 0 for one without. And the one that writes to the buffer.</summary>
    private readonly List<(int Sample, int Table)> _reads = [];
    private int _buffer, _lanes;

    /// <summary>The buffer last written to: the other one's turn means that a frame has been mixed.</summary>
    private int _written = -1;

    /// <summary>For each frame mixed, the cycle it was seen on, and what each of <see cref="_reads"/> was set to.</summary>
    private readonly List<long> _cycles = [];
    private readonly List<(ushort Address, float Speed)>[] _frames = new List<(ushort, float)>[MostReads];

    private const int MostReads = 12;

    public DigiMixer(MagPlay.C64.C64 computer)
    {
        (_computer, _ram) = (computer, computer.Ram);
        computer.CallStarting += Look;
    }

    private int Word(int at) => _ram[at] | (_ram[at + 1] << 8);

    private void Look()
    {
        if (_reads.Count == 0)
        {
            if (_calls++ >= LookFor)
                _computer.CallStarting -= Look;
            else
                Find();
            if (_reads.Count == 0)
                return;
        }

        int buffer = Word(_buffer);
        if (buffer == _written)
            return;
        _written = buffer;
        _cycles.Add(_computer.Cycle);
        for (int i = 0; i < _reads.Count; i++)
            _frames[i].Add(((ushort)Word(_reads[i].Sample), _reads[i].Table == 0 ? 1 : (float)SpeedOf(Word(_reads[i].Table))));
    }

    /// <summary>The step a table is of, from its bytes: each is so many steps, to the nearest whole. 0 for no table.</summary>
    private double SpeedOf(int table)
    {
        double least = 0, most = double.MaxValue;
        for (int i = 1; i < Steps; i++)
        {
            int bytes = _ram[(table + i) & 0xFFFF];
            least = Math.Max(least, (bytes - 0.5) / i);
            most = Math.Min(most, (bytes + 0.5) / i);
        }
        return least <= most ? (least + most) / 2 : 0;
    }

    /// <summary>
    /// The mixer looked for in the zero page: a step read from a table, and with it four bytes or more of a sample, each
    /// put away for the adding up. The channels without a table are read in what follows, up to where the first sum is
    /// written - by the other index register, which counts the values.
    /// </summary>
    private void Find()
    {
        for (int at = 2; at < 0xE0; at++)
        {
            if (_ram[at] is not (LdyAbsX or LdxAbsY) || Lanes(at) is not (>= 4 and var lanes))
                continue;

            int straight = _ram[at] == LdyAbsX ? LdaAbsX : LdaAbsY, added = _ram[at] == LdyAbsX ? AdcAbsX : AdcAbsY,
                written = _ram[at] == LdyAbsX ? StaAbsX : StaAbsY;
            var tables = new List<(int, int)>();
            while (_ram[at] is LdyAbsX or LdxAbsY && Lanes(at) == lanes)
            {
                tables.Add((at + 4, at + 1));
                at = After(at, lanes);
            }

            // What is written to and read as well is no channel but an echo, or a loop the tune builds as it goes.
            var reads = new List<int>();
            var writes = new List<int>();
            for (int next = at; next < 0x180 && _ram[next] != Rts; next += Length(_ram[next]))
            {
                if (_ram[next] == written)
                    writes.Add(next + 1);
                else if (_ram[next] == straight || _ram[next] == added)
                    reads.Add(next + 1);
            }
            int buffer = writes.Find(w => !reads.Exists(r => Word(r) == Word(w)));
            if (buffer == 0)
                return;
            _reads.AddRange(tables);
            _reads.AddRange(reads.Where(r => r < buffer && !writes.Exists(w => Word(w) == Word(r))).Select(r => (r, 0)));
            if (_reads.Count > MostReads)
                _reads.RemoveRange(MostReads, _reads.Count - MostReads);
            (_buffer, _lanes) = (buffer, lanes);
            for (int i = 0; i < _reads.Count; i++)
                _frames[i] = [];
            return;
        }
    }

    /// <summary>The bytes of a sample read with the step loaded at <paramref name="at"/>.</summary>
    private int Lanes(int at)
    {
        int read = _ram[at] == LdyAbsX ? LdaAbsY : LdaAbsX, lanes = 0;
        for (at += 3; _ram[at] == read && _ram[at + 3] is StaZero or StaAbs && _ram[at] == read; at += _ram[at + 3] == StaZero ? 5 : 6)
            lanes++;
        return lanes;
    }

    private int After(int at, int lanes)
    {
        at += 3;
        for (int lane = 0; lane < lanes; lane++)
            at += _ram[at + 3] == StaZero ? 5 : 6;
        return at;
    }

    /// <summary>An instruction's length.</summary>
    internal static int Length(int opcode) => (opcode & 0x1F) switch
    {
        0x00 => opcode switch { 0x20 => 3, 0x00 or 0x40 or 0x60 => 1, _ => 2 },
        0x08 or 0x18 or 0x0A or 0x1A or 0x12 => 1,
        0x19 or 0x1B or >= 0x0C and <= 0x0F or >= 0x1C => 3,
        _ => 2,
    };

    /// <summary>What the channels have played up to the cycle <paramref name="until"/>; null without a mixer, or where
    /// it has played nothing.</summary>
    public MixedDigi? Heard(long until, bool throughVolume)
    {
        int frames = _cycles.Count;
        while (frames > 0 && _cycles[frames - 1] >= until)
            frames--;
        if (frames < 2)
            return null;

        int values = _lanes * Steps;
        var silence = Silence(frames, values);
        var channels = new List<Channel>();
        for (int i = 0; i < _reads.Count; i++)
        {
            var channel = new Channel(_frames[i], frames, values, silence);
            // One without a table may be read in several places, for a sum that is full and one that is not; or be no channel.
            // One with a table is, though it may not have played yet.
            if (_reads[i].Table != 0 || (channel.Plays && !channels.Exists(c => c.SameAs(channel))))
                channels.Add(channel);
        }
        if (!channels.Exists(c => c.Plays))
            return null;

        var known = KnownStarts([.. channels.SelectMany(c => c.Runs)]);
        foreach (var channel in channels)
            channel.CutAt(known);
        var samples = Sample.In([.. channels.SelectMany(c => c.Runs)], known, values);
        foreach (var sample in samples)
            sample.FindLoop();
        double rate = values * (double)(frames - 1) / (_cycles[frames - 1] - _cycles[0]) * Machines.ClockHz(_computer.Machine);
        var numbered = samples.OrderBy(s => s.Runs.Min(r => r.First)).ToList();
        return new MixedDigi(
            [.. numbered.Select(s => new DigiSample(s.Address, s.End - s.Address, SamplePitch.WaveOf(s.Bytes(_ram), rate * s.UsualSpeed), s.Loops))],
            [.. channels.Select(c => (IReadOnlyList<DigiNote>)c.Notes(_cycles, numbered))],
            [.. channels.Select(c => (IReadOnlyList<DigiSounding>)c.Soundings(_cycles, numbered))],
            rate, throughVolume);
    }

    /// <summary>Where a channel at rest reads: one place, frame after frame, with nothing but one value in it.</summary>
    private HashSet<int> Silence(int frames, int values)
    {
        var still = new HashSet<int>();
        for (int i = 0; i < _reads.Count; i++)
            for (int f = 1; f < frames; f++)
                if (_frames[i][f].Address == _frames[i][f - 1].Address)
                    still.Add(_frames[i][f].Address);
        still.RemoveWhere(address => Enumerable.Range(1, values - 1).Any(b => _ram[(address + b) & 0xFFFF] != _ram[address]));
        return still;
    }

    /// <summary>
    /// Where samples start for certain: after a silence, or further on than the one before would have come. And where
    /// channels come again and again from here and there, more than to all the places around it - a loop comes from its
    /// own end only.
    /// </summary>
    private static HashSet<int> KnownStarts(List<Run> runs)
    {
        const int around = 12, distances = 4;
        var known = runs.Where(r => r.Before is null || r.Most < 0).Select(r => r.From).ToHashSet();
        var begun = runs.GroupBy(r => r.From).ToDictionary(g => g.Key, g => g.Count());
        foreach (var place in runs.Where(r => r.Before is not null).GroupBy(r => r.From))
            if (place.Select(r => r.Least / around).Distinct().Count() >= distances
                && begun[place.Key] > Enumerable.Range(1, around).Sum(d => begun.GetValueOrDefault(place.Key - d) + begun.GetValueOrDefault(place.Key + d)))
                known.Add(place.Key);
        return known;
    }

    /// <summary>A stretch of frames in which a channel goes straight on through memory.</summary>
    private sealed class Run
    {
        public required int First, From;
        public int Last, To;

        /// <summary>The speed it begins with, and the one it ends with.</summary>
        public required float Speed;
        public float Ended;

        /// <summary>The run it took over from, and the one that took over from it; null for a silence.</summary>
        public Run? Before, After;

        /// <summary>Whether it goes on from where the run before was to come to: a sample known to start there may have done so.</summary>
        public bool GoesOn;

        /// <summary>How far it is back from where the run before was to come to, at the least and the most: that is not
        /// known for sure when its pitch changed.</summary>
        public int Least, Most;

        /// <summary>Where the run after it is still in the same sample.</summary>
        public int Reach;
        public Sample Sample = null!;

        /// <summary>Whether a sample starts with it: otherwise it goes on, or its loop has gone round.</summary>
        public bool Starts => Before is null || Before.Sample != Sample || !(GoesOn || Sample.Turned(this));
    }

    /// <summary>A sample in memory: what runs over each other go through, on whichever channel.</summary>
    private sealed class Sample
    {
        /// <summary>The fewest bytes a loop is, and the share of the times a sample was gone back in that a loop has to fit.</summary>
        private const int ShortestLoop = 12;
        private const double FitsLoop = 0.8;

        /// <summary>The loops gone round at once that are thought of: a short one is, many times a frame.</summary>
        private const int MostRounds = 16;

        public readonly List<Run> Runs = [];
        public int Address, End;

        /// <summary>The furthest it has been read from: a loop ends past it.</summary>
        private int _furthest, _reach;

        /// <summary>The bytes its loop is - not always a whole number of them - and where it goes back at the latest; 0 for none.</summary>
        private double _loop;
        private int _turn;

        public static List<Sample> In(List<Run> runs, HashSet<int> known, int values)
        {
            // A loop shorter than a frame is gone round in each, so what follows a run may be a little past where it was last
            // seen, for one frame, and still in it. It goes back by as many bytes to one place after another, or to two in
            // turn, where a sample that starts after another always does at one - and no sample is known to start there.
            foreach (var round in runs.Where(r => r.Before is { } before && !r.GoesOn && r.From > before.To && r.Least >= ShortestLoop && r.First == r.Last && !known.Contains(r.From))
                                      .GroupBy(r => r.Least))
            {
                bool several = round.Select(r => r.From).Distinct().Count() >= 3;
                foreach (var run in round)
                    if (several || run.After?.From == run.Before!.From)
                        run.Before!.Reach = Math.Max(run.Before.Reach, run.From);
            }

            var samples = new List<Sample>();
            foreach (var run in runs.OrderBy(r => r.From))
            {
                if (samples.Count == 0 || run.From > samples[^1]._reach)
                {
                    if (samples.Count > 0)
                        samples[^1].End = Math.Min(samples[^1].End, run.From);
                    samples.Add(new Sample { Address = run.From });
                }
                var sample = samples[^1];
                (run.Sample, sample._furthest, sample.End) = (sample, Math.Max(sample._furthest, run.To), Math.Max(sample.End, run.To + (int)(values * run.Ended)));
                sample._reach = Math.Max(sample._reach, Math.Max(run.To, run.Reach));
                sample.Runs.Add(run);
            }
            return samples;
        }

        /// <summary>
        /// Finds the loop. It is gone back in only from past its end, which is past everywhere the sample has been read
        /// from, and always by as many bytes or that many times over. A sample started again and again as it ends goes
        /// back by as many bytes too, but always to its very start: that is no loop, unless it does so in every frame.
        /// </summary>
        public void FindLoop()
        {
            var turns = Runs.Where(r => r.Before?.Sample == this && !r.GoesOn && r.From + r.Most > _furthest - Near && r.Least > 0).ToList();
            var backs = turns.Where(r => r.From != Address || (r.Before!.From == Address && r.Before.First == r.Before.Last)).ToList();
            if (backs.Count == 0)
                return;
            int Fits(double loop) => backs.Count(r => Rounds(r, loop) > 0);
            // As long as the times gone back at one pitch say between them.
            double Exact(double loop)
            {
                double bytes = 0, rounds = 0;
                foreach (var run in backs)
                    if (run.Least == run.Most && Rounds(run, loop) is > 0 and var times)
                        (bytes, rounds) = (bytes + run.Least, rounds + times);
                return rounds > 0 ? bytes / rounds : loop;
            }

            // The longest that fits - and if half of it, or a third, fits most of what it does not, that. A loop of the whole
            // sample comes to its very start now and then, a frame after the time before.
            double longest = backs.GroupBy(r => r.Least).OrderByDescending(g => g.Count()).Take(8)
                .SelectMany(g => Enumerable.Range(1, MostRounds).Select(n => Exact(g.Key / (double)n)))
                .Where(loop => loop >= ShortestLoop).OrderDescending().FirstOrDefault(loop => Fits(loop) >= FitsLoop * backs.Count);
            if (longest == 0)
                return;
            var soon = turns.Where(r => r.From == Address && r.Before!.First == r.Before.Last).ToList();
            int Unfit(double loop) => backs.Count - Fits(loop) + soon.Count(r => Rounds(r, loop) == 0);
            int unfit = Unfit(longest);
            _loop = Exact(Exact(Enumerable.Range(2, 5).Select(n => Exact(longest / n)).FirstOrDefault(loop => loop >= ShortestLoop && unfit > 0 && Unfit(loop) < 0.3 * unfit, longest)));
            _turn = turns.Min(r => r.From + r.Most);
        }

        /// <summary>Whether a run is its loop gone round.</summary>
        public bool Turned(Run run) => _loop > 0 && run.From + run.Most > _furthest - Near && Rounds(run, _loop) > 0;

        /// <summary>The times <paramref name="loop"/> has to be gone round to go back to where <paramref name="run"/> begins; 0
        /// when it does not come there. It never goes to before its own start.</summary>
        private int Rounds(Run run, double loop)
        {
            if (run.From <= _furthest - loop - Near || run.Most <= 0)
                return 0;
            int times = Math.Max(1, (int)Math.Round(run.Least / loop));
            double near = Math.Min(Near + times / 2, 0.15 * loop);
            if (times * loop < run.Least - near)
                times++;
            return times * loop >= run.Least - near && times * loop <= run.Most + near ? times : 0;
        }

        public bool Loops => _loop > 0;

        /// <summary>The speed it is started with the most.</summary>
        public double UsualSpeed => Runs.Where(r => r.Starts).GroupBy(r => r.Speed).OrderByDescending(g => g.Count()).Select(g => (double)g.Key).FirstOrDefault(1);

        /// <summary>As much of it as tells its pitch, its loop gone round as when it is played.</summary>
        public byte[] Bytes(byte[] ram)
        {
            var bytes = new byte[_loop > 0 ? SamplePitch.Enough : Math.Min(End - Address, SamplePitch.Enough)];
            double at = Address;
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = ram[(int)at & 0xFFFF];
                if (++at >= _turn && _loop > 0)
                    at -= _loop;
            }
            return bytes;
        }
    }

    /// <summary>One channel, frame by frame, and its runs.</summary>
    private sealed class Channel
    {
        private readonly List<(ushort Address, float Speed)> _frames;
        private readonly int _count, _values;

        public readonly List<Run> Runs = [];

        public Channel(List<(ushort Address, float Speed)> frames, int count, int values, HashSet<int> silence)
        {
            (_frames, _count, _values) = (frames, count, values);
            Run? run = null;
            for (int f = 0; f < count; f++)
            {
                var (address, speed) = frames[f];
                if (speed <= 0 || silence.Contains(address))
                {
                    run = null;
                    continue;
                }
                if (run is null || !Follows(address, run.To, run.Ended, speed))
                    Begin(f, run);
                run = Runs[^1];
                (run.Last, run.To, run.Ended) = (f, address, speed);
            }
        }

        private int Advance(float speed) => (int)Math.Round(_values * speed);

        /// <summary>How far a frame goes on when its pitch changes at the end of it: its last quarter may be at the new one.</summary>
        private int Changing(float speed, float next) => Advance(0.75f * speed + 0.25f * next);

        /// <summary>Whether <paramref name="address"/> is where a frame from <paramref name="before"/> on comes to.</summary>
        private bool Follows(int address, int before, float speed, float next) =>
            Math.Abs(address - before - Advance(speed)) <= Near || Math.Abs(address - before - Changing(speed, next)) <= Near;

        private Run Begin(int frame, Run? before, bool goesOn = false)
        {
            var (address, speed) = _frames[frame];
            var run = new Run { First = frame, From = address, Speed = speed, Before = before, GoesOn = goesOn };
            if (before is not null)
            {
                before.After = run;
                int one = Advance(before.Ended), other = Changing(before.Ended, speed);
                run.Least = before.To + Math.Min(one, other) - address;
                run.Most = before.To + Math.Max(one, other) - address;
            }
            Runs.Add(run);
            return run;
        }

        /// <summary>A run cut in two where it comes to the very start of a sample: now and then one starts just where the one
        /// before it was going.</summary>
        public void CutAt(HashSet<int> known)
        {
            var whole = Runs.ToList();
            Runs.Clear();
            Run? last = null;
            foreach (var old in whole)
            {
                var run = Begin(old.First, old.Before is null ? null : last);
                for (int f = old.First; f <= old.Last; f++)
                {
                    var (address, speed) = _frames[f];
                    if (f > old.First && known.Contains(address))
                        run = Begin(f, run, goesOn: true);
                    (run.Last, run.To, run.Ended) = (f, address, speed);
                }
                last = run;
            }
        }

        /// <summary>Whether it goes through samples at all: what else the mixer reads stays where it is.</summary>
        public bool Plays => Runs.Exists(r => r.Last > r.First);

        public bool SameAs(Channel other)
        {
            int same = 0;
            for (int f = 0; f < _count; f++)
                if ((_frames[f].Address - other._frames[f].Address) % Steps == 0 && Math.Abs(_frames[f].Address - other._frames[f].Address) < _values)
                    same++;
            return same >= 0.95 * _count;
        }

        public List<DigiNote> Notes(List<long> cycles, List<Sample> numbered)
        {
            var notes = new List<DigiNote>();
            float speed = 0;
            for (int r = 0; r < Runs.Count; r++)
            {
                var run = Runs[r];
                int sample = numbered.IndexOf(run.Sample);
                for (int f = run.First; f <= run.Last; f++)
                {
                    bool starts = f == run.First && run.Starts;
                    if (!starts && !(Apart(_frames[f].Speed, speed) > 0.5 && Stays(r, f)))
                        continue;
                    speed = _frames[f].Speed;
                    notes.Add(new DigiNote(cycles[f], sample, speed, starts));
                }
            }
            return notes;
        }

        /// <summary>The semitones between two speeds.</summary>
        private static double Apart(float one, float other) => Math.Abs(12 * Math.Log2(one / other));

        /// <summary>Whether the pitch of a frame, in a run, is that of the next few too.</summary>
        private bool Stays(int run, int frame)
        {
            for (int next = frame + 1; next < frame + Settled; next++)
            {
                if (next > Runs[run].Last && (++run >= Runs.Count || Runs[run].First != next || Runs[run].Starts))
                    return false;
                if (Apart(_frames[next].Speed, _frames[frame].Speed) > 0.25)
                    return false;
            }
            return true;
        }

        public List<DigiSounding> Soundings(List<long> cycles, List<Sample> numbered)
        {
            var soundings = new List<DigiSounding>();
            foreach (var run in Runs)
            {
                long to = cycles[Math.Min(run.Last + 1, _count - 1)];
                if (run.Starts)
                    soundings.Add(new DigiSounding(cycles[run.First], to, numbered.IndexOf(run.Sample)));
                else
                    soundings[^1] = soundings[^1] with { To = to };
            }
            return soundings;
        }
    }
}
