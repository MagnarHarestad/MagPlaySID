using MagPlay.C64;
using MagPlay.Score;

namespace MagPlay.Transcribe;

/// <summary>
/// Voices whose control register is written thousands of times a second, by a routine that streams
/// sound through it beside the tune's player: Comaland's tune 3 starts two of its triangles again with
/// the test bit, some hundred times a second, from whichever of a raster interrupt and an NMI comes
/// next. A note is then the gate and the waveform those writes agree on, and its pitch is how often the
/// waveform is started again - the frequency register only colours the sound, as a formant does.
///
/// The writes are listened to as they come and thinned to those that change the gate or the waveform,
/// so a whole tune of them is not kept.
/// </summary>
public sealed class Streamed
{
    /// <summary>Writes to one register in a second that make it streamed: more than any player's.</summary>
    private const int WritesASecond = 1000;

    /// <summary>The cycles from one start of a waveform to the next that are a note's: about 2 kHz down to
    /// 25 Hz. Oftener is a digi, a sample at each.</summary>
    private const int ShortestPeriod = 500, LongestPeriod = 40000;

    /// <summary>How far, as a share, a period may be from those before it and be the same note's: under a
    /// semitone, and over the cycles the routine comes early or late.</summary>
    private const double SameNote = 0.035;

    private readonly Dictionary<int, Heard> _registers;

    private sealed class Heard
    {
        public int Wave, Value = -1;
        public bool Test;
        public readonly List<long> Starts = [];
    }

    public Streamed(IEnumerable<int> registers) => _registers = registers.ToDictionary(r => r, _ => new Heard());

    /// <summary>The control registers listened to, numbered as a <see cref="Recording"/>'s are.</summary>
    public IReadOnlyCollection<int> Registers => _registers.Keys;

    public bool Has(int register) => _registers.ContainsKey(register);

    /// <summary>The registers streamed, by what they are written from.</summary>
    internal static HashSet<(WriteContext Context, int Register)> Find(IEnumerable<(TimedWrite Write, WriteContext Context)> writes, double clockHz)
    {
        var found = new HashSet<(WriteContext, int)>();
        var counts = new Dictionary<(WriteContext, int), (long Second, int Count)>();
        foreach (var (write, context) in writes)
        {
            var key = (context, write.Register);
            long second = (long)(write.Cycle / clockHz);
            var count = counts.TryGetValue(key, out var before) && before.Second == second ? before.Count + 1 : 1;
            counts[key] = (second, count);
            if (count >= WritesASecond)
                found.Add(key);
        }
        return found;
    }

    internal static bool IsControl(int register) => (register & 0x1F) is 4 or 11 or 18;

    /// <summary>A write to one of the registers: what it changes of the note - its gate, its waveform - as a
    /// write of its own, without the test bit; null for one that changes neither.</summary>
    public TimedWrite? Hear(TimedWrite write)
    {
        var heard = _registers[write.Register];
        bool test = (write.Value & 0x08) != 0;
        if (test && !heard.Test)
            heard.Starts.Add(write.Cycle);
        heard.Test = test;
        // No waveform is only the moment before it starts again.
        if (!test && (write.Value & 0xF0) != 0)
            heard.Wave = write.Value & 0xF0;
        int value = heard.Wave | (write.Value & 0x01);
        if (value == heard.Value)
            return null;
        heard.Value = value;
        return write with { Value = value };
    }

    /// <summary>The frequency register's value that would sound the note a control register is started again
    /// at, for each call: the nearest note's, as the routine's steps are too coarse to tell finer - or -1
    /// where it plays none.</summary>
    internal int[] Pitches(int register, IReadOnlyList<long> calls, long end, double clockHz)
    {
        var starts = _registers[register].Starts;
        var pitches = new int[calls.Count];
        Array.Fill(pitches, -1);

        // The starts in stretches of one period each.
        int call = 0;
        for (int from = 0; from + 1 < starts.Count;)
        {
            long first = starts[from + 1] - starts[from];
            if (first is < ShortestPeriod or > LongestPeriod)
            {
                from++;
                continue;
            }
            int to = from + 1;
            double period = first;
            while (to + 1 < starts.Count && Math.Abs(starts[to + 1] - starts[to] - period) <= SameNote * period)
            {
                to++;
                period = (starts[to] - starts[from]) / (double)(to - from);
            }

            // Every call that starts in the stretch, or that most of it falls in.
            double note = Math.Round(12 * Math.Log2(clockHz / period / 440));
            int value = (int)Math.Round(440 * Math.Pow(2, note / 12) * 16777216 / clockHz);
            while (call < calls.Count && (call + 1 < calls.Count ? calls[call + 1] : end) <= starts[from])
                call++;
            for (int c = call; c < calls.Count && calls[c] < starts[to]; c++)
            {
                long until = c + 1 < calls.Count ? calls[c + 1] : end;
                long covered = Math.Min(until, starts[to]) - Math.Max(calls[c], starts[from]);
                if (2 * covered >= until - calls[c] || pitches[c] < 0)
                    pitches[c] = value;
            }
            from = to;
        }
        return pitches;
    }
}
