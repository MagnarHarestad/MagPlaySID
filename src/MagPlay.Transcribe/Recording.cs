using MagPlay.C64;
using MagPlay.Score;
using MagSid.Playback;

namespace MagPlay.Transcribe;

/// <summary>
/// A tune as it played on the C64: the cycle each call started on, and every SID write, either
/// one of a call's own or between calls - the tune's init, a digi streamed from an NMI. A 2SID or
/// 3SID tune's other chips' writes are among them, numbered as the score numbers them, from $20
/// and $40.
///
/// A call is a run of the tune's player. Most players run from an IRQ, and each IRQ is a call; a
/// tune whose IRQs write nothing to the SID plays from its main loop, or from an NMI, and there a
/// call is a burst of writes - as long as the bursts come as a player's calls do, two to five
/// hundred a second, and are as short: a player that writes only when a note starts still makes
/// a few, and a digi's NMIs, a sample every few hundred cycles, make long bursts of thousands.
/// </summary>
public sealed class Recording
{
    /// <summary>Cycles without a write that end a burst - a call - of a player outside an IRQ.</summary>
    private const int BurstGap = 4000;

    /// <summary>Bursts a second a player outside an IRQ makes: its calls.</summary>
    private const double FewestCalls = 2, MostCalls = 500;

    /// <summary>Writes a player's call makes at most, on average: three voices and the filter some
    /// written twice, and some voice work besides - Hi Fi Sky's main loop makes 48.</summary>
    private const int MostWritesPerCall = 128;

    public required Machine Machine { get; init; }

    /// <summary>The SID chips the tune plays on.</summary>
    public int Chips { get; init; } = 1;

    /// <summary>What the tune's player runs from - an IRQ, its main loop or an NMI; null when
    /// nothing plays like a player.</summary>
    public WriteContext? Player { get; init; }

    /// <summary>The cycle each call started on.</summary>
    public required IReadOnlyList<long> Calls { get; init; }

    /// <summary>Each call's own writes, in the order made.</summary>
    public required IReadOnlyList<List<TimedWrite>> CallWrites { get; init; }

    /// <summary>The writes outside the calls, in the order made.</summary>
    public required IReadOnlyList<TimedWrite> Between { get; init; }

    /// <summary>A digi's samples as the tune plays them: each run of data its NMIs or main loop read
    /// at a sample's pace, from the cycle it starts on - empty for a tune that plays none.</summary>
    public IReadOnlyList<DataRun> Samples { get; init; } = [];

    /// <summary>A BASIC tune's, framed in sixtieths of a second: its passes may run a little apart in
    /// speed, as BASIC finds its variables in a different order after a CLR or a RUN.</summary>
    public bool Basic { get; init; }

    /// <summary>The pace a digi reads its samples at, in reads a second: a sample a byte or a nibble
    /// at a time, at a few thousand to some fifteen thousand a second. Slower is a player reading its
    /// tables; faster, a loop copying memory.</summary>
    private const double SlowestSample = 1000, FastestSample = 30000;

    /// <summary>The fewest bytes a sample runs over: a table read again and again stays put.</summary>
    private const int ShortestSample = 32;

    /// <summary>Writes a second to the volume register, outside the calls, that make a tune a digi's:
    /// without them, runs of data read are a player's tables, not samples.</summary>
    private const double DigiWritesPerSecond = 500;

    /// <summary>What the channels of a digi mixed in software play; null for a tune with none, or a mixer not known.</summary>
    public MixedDigi? Digi { get; init; }

    /// <summary>What the player had in its variables, for a tune made with GoatTracker; null for every other.</summary>
    internal GoatTracker.Played? GoatTracker { get; init; }

    /// <summary>What the player makes its pitches of, by its own arithmetic; null where it could not be followed.</summary>
    internal PitchTrace.Traced? Traced { get; init; }

    /// <summary>The cycle the recording ends on.</summary>
    public required long End { get; init; }

    /// <summary>The control registers sound is streamed through beside the player's own writes, their notes
    /// heard from the stream - see <see cref="Transcribe.Streamed"/>; null for a tune with none.</summary>
    public Streamed? Streamed { get; init; }

    public int WriteCount => CallWrites.Sum(c => c.Count) + Between.Count;

    public static Recording Record(SidFile file, int song, double seconds)
    {
        var tune = SidTune.Load(file, song);
        var mixer = new DigiMixer(tune.Computer);
        var tracker = new GoatTracker(tune.Computer);
        var trace = file.SongFile?.Player is null ? new PitchTrace(tune.Computer, tracker) : null;
        tune.RunUnlessHalted((long)(seconds * Machines.ClockHz(tune.Computer.Machine)));
        return Of(tune.Computer, frames: file.IsBasic, mixer: mixer, tracker: tracker, trace: trace);
    }

    /// <summary>
    /// A whole tune: run until it loops - its length measured on the way - or for
    /// <paramref name="maxSeconds"/>, keeping its player's writes only, and the recording cut to
    /// the loop or <paramref name="seconds"/>. What a view of the tune needs, in one run and without
    /// the digi it may stream beside its music. The player is found in its first ten seconds. A song
    /// whose music repeats sooner than its memory does is as long as its music - see SongPeriods.
    /// A song known to have no length that can be measured, only the <paramref name="listed"/> one, is played
    /// through once, not for all of <paramref name="maxSeconds"/>. Where the C64 is, every few seconds of it, is
    /// kept in <paramref name="places"/>, for a jump to go on from.
    /// </summary>
    public static (Recording Recording, SidSongLength.Result? Length) RecordWhole(SidFile file, int song,
        double seconds = 600, double maxSeconds = C64SongLength.MaxSeconds, CancellationToken cancel = default,
        double? listed = null, C64Places? places = null)
    {
        var opening = SidTune.Load(file, song);
        opening.RunUnlessHalted((long)(Math.Min(10, seconds) * Machines.ClockHz(opening.Computer.Machine)));
        var first = Of(opening.Computer, frames: file.IsBasic);
        var player = first.Player;
        var streamed = first.Streamed is { } found ? new Streamed(found.Registers) : null;
        var tune = SidTune.Load(file, song);
        tune.Places = places;
        var mixer = new DigiMixer(tune.Computer);
        var tracker = new GoatTracker(tune.Computer);
        // Only a player that is called is followed, of a tune on one chip - and only one the C64 has: a song
        // file's may be played from outside it.
        var trace = player == WriteContext.Call && first.Chips == 1 && file.SongFile?.Player is null ? new PitchTrace(tune.Computer, tracker) : null;
        // Init's writes too, before the first call: the volume, envelopes and waveforms the player's
        // notes are played with.
        tune.Computer.Keep = (write, context) =>
            streamed is not null && streamed.Has(write.Register) ? streamed.Hear(write)
            : context == player || tune.Computer.Calls.Count == 0 ? write : null;
        // Raster interrupts that only stream sound, line after line, are looked at a run at a time.
        if (player is not WriteContext.Call && opening.Computer.Calls.Count > MostCalls * opening.Computer.Cycle / Machines.ClockHz(opening.Computer.Machine))
            tune.Computer.CallsApart = StreamedCallsApart;
        double clock = Machines.ClockHz(tune.Computer.Machine);
        SidSongLength.Result? heard = null;
        // The memory of a tune that streams its sound hardly ever comes round, the stream being somewhere else
        // in its sample or its waveform each time. Its notes do, and are listened to now and then on the way.
        double listen = FirstListen;
        bool HeardAgain()
        {
            if (streamed is null || listed is not null || tune.Computer.Cycle < listen * clock)
                return false;
            listen *= 1.5;
            heard = SongPeriods.Refine(Of(tune.Computer, player, frames: file.IsBasic, streamed: streamed), null);
            return heard is not null;
        }
        if (listed is { } known)
            maxSeconds = Math.Min(maxSeconds, known + 1);
        var length = C64SongLength.Measure(tune, maxSeconds, cancel, HeardAgain);
        cancel.ThrowIfCancellationRequested();
        // Sharpened by the SID writes recorded - but not for a tune whose FM chip plays it all while its
        // SIDs stay silent, no voice gated or with a waveform: the recording holds no FM writes, and
        // FDance27's SIDs, written the same every frame, made a loop of a fiftieth of a second.
        var recorded = Of(tune.Computer, player, frames: file.IsBasic, streamed: streamed);
        bool fmAlone = file.RequiresFmOpl
            && Music.Frames(recorded, out _).All(voice => voice.All(frame => (frame.Control & 0xF1) == 0));
        if (heard is not null)
            length = heard;
        else if (!fmAlone && (length is not null || listed is null))
            length = SongPeriods.Refine(recorded, length);

        double keep = Math.Min(seconds, (length?.Total.TotalSeconds ?? listed ?? seconds) + 1);
        if (tune.Computer.Cycle < keep * clock)
            tune.RunUnlessHalted((long)(keep * clock) - tune.Computer.Cycle);
        // A tune with no length that halts the CPU while it is recorded has ended there.
        if (length is null && C64SongLength.Halted(tune) is { } halted)
            (length, keep) = (halted, halted.Total.TotalSeconds + 1);
        return (Of(tune.Computer, player, end: (long)(keep * clock), frames: file.IsBasic, streamed: streamed, mixer: mixer, tracker: tracker, trace: trace), length);
    }

    /// <summary>The seconds a tune that streams its sound has played when its notes are first looked through for
    /// a repeat.</summary>
    private const double FirstListen = 180;

    /// <summary>The cycles between interrupts that stream sound for the next to be the first of a new run.</summary>
    private const int StreamedCallsApart = 500;

    /// <summary>What <paramref name="computer"/> has played so far - up to <paramref name="end"/>
    /// when given - with the player its writes show, unless <paramref name="player"/> is given. With
    /// <paramref name="frames"/>, a player outside the calls is framed in sixtieths of a second: a
    /// BASIC tune's, whose POKEs come as BASIC gets to them. <paramref name="streamed"/> is what was heard
    /// of the registers streamed, for a computer that kept only that of them - the player given then too.
    /// <paramref name="mixer"/> has listened to the digi's channels, <paramref name="tracker"/> to a GoatTracker player, and
    /// <paramref name="trace"/> has followed what any player makes its pitches of.</summary>
    public static Recording Of(MagPlay.C64.C64 computer, WriteContext? player = null, long? end = null, bool frames = false,
                               Streamed? streamed = null, DigiMixer? mixer = null, GoatTracker? tracker = null, PitchTrace? trace = null)
    {
        // Every chip's writes in the order made: the first chip's, and each other's numbered from
        // $20 a chip.
        int chips = 1 + Math.Min(2, computer.ExtraSidWrites.Count);
        long until = Math.Min(end ?? long.MaxValue, computer.Cycle);
        double clock = Machines.ClockHz(computer.Machine);
        bool throughVolume = computer.VolumeWritesOutsideCalls >= DigiWritesPerSecond * Math.Max(1, computer.Cycle / clock);
        var mixed = mixer?.Heard(until, throughVolume);
        // Made as long as it can come to at once: a tune has hundreds of thousands.
        var all = new List<(TimedWrite First, WriteContext Second)>(computer.SidWrites.Count + computer.ExtraSidWrites.Take(chips - 1).Sum(w => w.Count));
        for (int chip = 0; chip < chips; chip++)
        {
            var writes = chip == 0 ? computer.SidWrites : computer.ExtraSidWrites[chip - 1];
            var contexts = chip == 0 ? computer.SidWriteContexts : computer.ExtraSidWriteContexts[chip - 1];
            for (int i = 0; i < writes.Count; i++)
                if (writes[i].Cycle < until)
                    all.Add((writes[i] with { Register = writes[i].Register + chip * 0x20 }, contexts[i]));
        }
        if (chips > 1)
            all = [.. all.OrderBy(w => w.First.Cycle)];

        if (player is null)
        {
            // Sound streamed through a register is not its player's writing: the player is told by the rest.
            var streams = Streamed.Find(all, Machines.ClockHz(computer.Machine));
            player = streams.Count == 0 ? PlayerOf(all, computer.Machine)
                : PlayerOf([.. all.Where(w => !streams.Contains((w.Second, w.First.Register)))], computer.Machine)
                  ?? PlayerOf(all, computer.Machine);
            if (streams.Where(s => s.Context == player && Streamed.IsControl(s.Register)).Select(s => s.Register).ToList() is { Count: > 0 } registers)
            {
                streamed = new Streamed(registers);
                all = [.. all.Select(w => streamed.Has(w.First.Register) ? (First: streamed.Hear(w.First), w.Second) : (w.First, w.Second))
                          .Where(w => w.First is not null).Select(w => (w.First!.Value, w.Second))];
            }
        }
        // Where all that is heard is mixed, what writes to the chip is only the stream: the calls are the music's all the same.
        if (mixed is not null && (throughVolume || player is null))
            player = WriteContext.Call;
        List<long> calls = player switch
        {
            WriteContext.Call => [.. computer.Calls.Where(c => c < until)],
            not null when frames => [.. Sixtieths(computer, until)],
            { } outside => Framed(Bursts(all.Where(w => w.Second == outside && streamed?.Has(w.First.Register) != true).Select(w => w.First.Cycle)),
                                  Machines.CyclesPerFrame(computer.Machine), until),
            _ => [.. computer.Calls.Where(c => c < until)],
        };

        var callWrites = new List<TimedWrite>[calls.Count];
        var between = new List<TimedWrite>();

        // A call's writes gathered here first, and its list then made as long as they are.
        var gathered = new List<TimedWrite>();
        int call = -1;
        void Called(int next)
        {
            for (; call < next; call++)
            {
                if (call >= 0)
                    callWrites[call] = [.. gathered];
                gathered.Clear();
            }
        }
        foreach (var (write, context) in all)
        {
            int at = call;
            while (at + 1 < calls.Count && calls[at + 1] <= write.Cycle)
                at++;
            Called(at);
            if ((context == player || streamed?.Has(write.Register) == true) && call >= 0)
                gathered.Add(write);
            else
                between.Add(write);
        }
        Called(calls.Count);

        if (streamed is not null)
            foreach (int control in streamed.Registers)
                Tune(callWrites, calls, control - 4, streamed.Pitches(control, calls, until, clock));
        // What a mixer reads and plays is its buffers, not samples.
        bool digi = throughVolume && mixed is null;
        return new Recording
        {
            Machine = computer.Machine,
            Chips = chips,
            Player = player,
            Streamed = streamed,
            Calls = calls,
            Basic = frames && player is not null and not WriteContext.Call,
            CallWrites = callWrites,
            Between = between,
            Digi = mixed,
            GoatTracker = player == WriteContext.Call && chips == 1 && streamed is null ? tracker?.Heard(calls.Count) : null,
            Traced = player == WriteContext.Call && chips == 1 && streamed is null ? trace?.Heard(calls.Count) : null,
            End = until,
            Samples = digi ? [.. computer.DataRuns.Where(run => run.Cycle < until && IsSample(run, clock))] : [],
        };
    }

    /// <summary>A streamed voice's frequency writes changed for those of the notes it is heard to play -
    /// none where it plays none, but for a voice that never plays one, whose own are left.</summary>
    private static void Tune(List<TimedWrite>[] callWrites, List<long> calls, int frequency, int[] pitches)
    {
        if (!Array.Exists(pitches, p => p >= 0))
            return;
        int before = -1;
        for (int c = 0; c < callWrites.Length; c++)
        {
            callWrites[c].RemoveAll(w => w.Register == frequency || w.Register == frequency + 1);
            if (pitches[c] < 0 || pitches[c] == before)
                continue;
            before = pitches[c];
            callWrites[c].InsertRange(0, [new TimedWrite(calls[c], frequency, before & 0xFF), new TimedWrite(calls[c], frequency + 1, before >> 8)]);
        }
    }

    /// <summary>Whether a run of data read is a digi's sample: read on over
    /// <see cref="ShortestSample"/> bytes or more, each once or twice - a byte and its two nibbles -
    /// at a sample's pace.</summary>
    private static bool IsSample(DataRun run, double clock)
    {
        int bytes = run.Address - run.Start + 1;
        double seconds = (run.LastCycle - run.Cycle) / clock;
        double pace = seconds > 0 ? run.Reads / seconds : double.PositiveInfinity;
        return bytes >= ShortestSample && run.Reads <= 4 * bytes && pace is >= SlowestSample and <= FastestSample;
    }

    /// <summary>What the player runs from: the IRQ when its calls write to the SID at all; else
    /// the main loop or the NMI whose bursts of writes come at a player's rate and are as short -
    /// the one with the more writes, if both do.</summary>
    private static WriteContext? PlayerOf(List<(TimedWrite Write, WriteContext Context)> writes, Machine machine)
    {
        if (writes.Any(w => w.Context == WriteContext.Call))
            return WriteContext.Call;
        if (writes.Count == 0)
            return null;

        double seconds = Math.Max(1e-3, (writes[^1].Write.Cycle - writes[0].Write.Cycle) / Machines.ClockHz(machine));
        return new[] { WriteContext.Main, WriteContext.Nmi }
            .Select(context => (Context: context, Cycles: writes.Where(w => w.Context == context).Select(w => w.Write.Cycle).ToList()))
            .Where(c => Bursts(c.Cycles) is { Count: >= 2 } bursts && bursts.Count / seconds is >= FewestCalls and <= MostCalls
                        && c.Cycles.Count <= bursts.Count * MostWritesPerCall)
            .OrderByDescending(c => c.Cycles.Count)
            .Select(c => (WriteContext?)c.Context)
            .FirstOrDefault();
    }

    /// <summary>
    /// A player's calls from its bursts: when the gaps between them are whole frames - nine in ten
    /// within a tenth of one - the player is called once a frame and writes only when it has
    /// something to say, so the frames between its bursts are calls too, as evenly spread, and
    /// those after its last up to <paramref name="until"/>.
    /// </summary>
    private static List<long> Framed(List<long> bursts, int frame, long until)
    {
        var gaps = bursts.Zip(bursts.Skip(1), (a, b) => b - a).ToList();
        bool framed = gaps.Count > 0 && gaps.Count(g => Math.Abs(g - Math.Round(g / (double)frame) * frame) <= frame / 10.0
                                                          && g >= frame * 0.9) >= gaps.Count * 0.9;
        if (!framed)
            return bursts;

        var calls = new List<long>();
        for (int i = 0; i < bursts.Count; i++)
        {
            calls.Add(bursts[i]);
            if (i + 1 == bursts.Count)
            {
                for (long next = bursts[i] + frame; next < until; next += frame)
                    calls.Add(next);
                break;
            }
            long gap = bursts[i + 1] - bursts[i];
            int frames = (int)Math.Round(gap / (double)frame);
            for (int j = 1; j < frames; j++)
                calls.Add(bursts[i] + gap * j / frames);
        }
        return calls;
    }

    /// <summary>A BASIC tune's frames: a sixtieth of a second each, the KERNAL's interrupt's, from
    /// its first - by the clock, as some programs turn the interrupt off to run faster.</summary>
    private static IEnumerable<long> Sixtieths(MagPlay.C64.C64 computer, long until)
    {
        int frame = C64SongLength.BasicFrame(computer.Machine);
        for (long cycle = C64SongLength.BasicStart(computer); cycle < until; cycle += frame)
            yield return cycle;
    }

    /// <summary>Where each burst of writes starts: a write after a gap of <see cref="BurstGap"/>.</summary>
    private static List<long> Bursts(IEnumerable<long> cycles)
    {
        var starts = new List<long>();
        long? last = null;
        foreach (long cycle in cycles)
        {
            if (last is not { } before || cycle - before > BurstGap)
                starts.Add(cycle);
            last = cycle;
        }
        return starts;
    }
}
