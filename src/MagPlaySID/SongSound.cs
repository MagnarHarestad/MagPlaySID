using System.Text.Json.Serialization;
using MagPlay.C64;
using MagPlay.Score;
using MagPlay.Transcribe;

namespace MagPlaySid;

/// <summary>
/// What a song sounds like, as no file says: its tempo, how often its player is called and what it uses of the
/// SID. Told from what its player wrote when it was played here, and kept with the tune's lengths
/// (<see cref="TuneHistory"/>), for the search. What is not so, or cannot be told, is left out of the file.
/// </summary>
internal sealed record SongSound
{
    /// <summary>Its beats a minute; 0 when it has none that can be told.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Bpm { get; set; }

    /// <summary>How many times a frame its player is called: 1, 2, 4 - or not a whole number, for a tune
    /// with a rate of its own; 0 for one with no player.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double Speed { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Filter { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Ring { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Sync { get; set; }

    /// <summary>Whether it plays samples.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Digi { get; set; }

    /// <summary>The seconds of a song its tempo is told from: long enough for one, and before most songs change it.</summary>
    private const double Listened = 60;

    /// <summary>Beats a minute looked for, and those most music has.</summary>
    private const double Slowest = 55, Fastest = 210, Usual = 122;

    /// <summary>How unlikely a tempo is an octave - twice or half - from the usual: the width of a bell.</summary>
    private const double Octaves = 0.75;

    /// <summary>Notes a song has to start for its tempo to be told.</summary>
    private const int FewestNotes = 12;

    /// <summary>The share of the notes that have another a beat on, at least: with fewer, there is no beat.</summary>
    private const double LeastFit = 0.25;

    /// <summary>Writes a second outside the player's calls that are samples being played.</summary>
    private const double DigiWrites = 1000;

    /// <summary>The song as <paramref name="recording"/> has it, whose rows are <paramref name="rows"/> - null when
    /// they cannot be told - and whose player is called every <paramref name="cyclesPerCall"/>.</summary>
    public static SongSound Of(Recording recording, Music.Grid? rows, int cyclesPerCall)
    {
        double played = Math.Max(0.1, recording.End / Machines.ClockHz(recording.Machine));
        var sound = new SongSound
        {
            Digi = recording.Samples.Count > 0 || recording.Digi is not null || recording.Streamed is not null || recording.Between.Count / played >= DigiWrites,
        };
        sound.Listen(recording);
        if (recording.Player is null || recording.Calls.Count == 0 || cyclesPerCall <= 0)
            return sound;
        sound.Speed = SpeedOf(Machines.CyclesPerFrame(recording.Machine) / (double)cyclesPerCall);
        sound.Bpm = Tempo(recording, rows, Machines.ClockHz(recording.Machine) / cyclesPerCall);
        return sound;
    }

    /// <summary>The calls a frame, a whole number when they are near one.</summary>
    public static double SpeedOf(double times) =>
        Math.Abs(times - Math.Round(times)) < 0.05 ? Math.Round(times) : Math.Round(times, 2);

    /// <summary>What the voices that sound are made with.</summary>
    private void Listen(Recording recording)
    {
        Span<int> registers = stackalloc int[0x20 * recording.Chips];
        foreach (var call in recording.CallWrites)
            foreach (var write in call)
            {
                if (write.Register >= registers.Length)
                    continue;
                registers[write.Register] = write.Value;
                int chip = write.Register & ~0x1F, own = write.Register & 0x1F;
                // A voice sounding: its gate on, a waveform chosen and the test bit off.
                if (own < 0x15 && own % 7 == 4 && (write.Value & 0x09) == 1)
                {
                    Ring |= (write.Value & 0x14) == 0x14;
                    Sync |= (write.Value & 0x02) != 0 && (write.Value & 0xF0) != 0;
                }
                // The filter, with a voice that sounds sent through it.
                if (Filter || (registers[chip + 0x18] & 0x70) == 0)
                    continue;
                for (int voice = 0; voice < 3; voice++)
                    Filter |= (registers[chip + 0x17] & (1 << voice)) != 0 && (registers[chip + 4 + (voice * 7)] & 1) != 0
                        && (registers[chip + 4 + (voice * 7)] & 0xF0) != 0;
            }
    }

    /// <summary>
    /// How far apart the beats are. The notes' starts are laid beside themselves moved on by a time: the
    /// closer they fall on each other, the likelier that time is a beat, or some number of them. Times that are
    /// whole rows of the tune are tried, and of those that fit about as well, the one nearest the pace
    /// people tap to is taken - no note says by itself whether a tune goes at 75 or 150.
    /// </summary>
    private static int Tempo(Recording recording, Music.Grid? rows, double rate)
    {
        var starts = Starts(recording, (int)Math.Min(recording.Calls.Count, Listened * rate));
        double notes = 0, all = 0;
        int calls = 0;
        foreach (double start in starts)
        {
            notes += start;
            all += start * start;
            if (start > 0)
                calls++;
        }
        if (calls < FewestNotes)
            return 0;
        // A start a call late or early is still on the beat, if less so.
        var near = new double[starts.Length];
        for (int i = 0; i < near.Length; i++)
            near[i] = starts[i] + (0.5 * ((i > 0 ? starts[i - 1] : 0) + (i + 1 < starts.Length ? starts[i + 1] : 0)));

        double chance = notes * notes * 2 / starts.Length, best = 0, bpm = 0;
        foreach (double beat in Beats(rows, rate))
        {
            double tempo = 60 * rate / beat;
            double octaves = Math.Log2(tempo / Usual) / Octaves;
            // A beat's notes come again a beat on, and still more so two and four beats on.
            double fit = Fit(starts, near, beat, all, chance) + (0.5 * Fit(starts, near, 2 * beat, all, chance)) + (0.5 * Fit(starts, near, 4 * beat, all, chance));
            double score = fit * Math.Exp(-0.5 * octaves * octaves);
            if (score > best)
                (best, bpm) = (score, tempo);
        }
        return best >= LeastFit ? (int)Math.Round(bpm) : 0;
    }

    /// <summary>How many of the notes have one <paramref name="lag"/> calls on, against how many would by chance:
    /// 1 for all of them, 0 for no more than chance.</summary>
    private static double Fit(double[] starts, double[] near, double lag, double all, double chance)
    {
        double sum = 0;
        int count = 0;
        for (int i = 0; i + lag < starts.Length - 1; i++)
        {
            count++;
            if (starts[i] == 0)
                continue;
            double at = i + lag;
            int whole = (int)at;
            sum += starts[i] * (near[whole] + ((at - whole) * (near[whole + 1] - near[whole])));
        }
        return count < starts.Length / 4 ? 0 : ((sum * starts.Length / count) - chance) / Math.Max(1e-9, all - chance);
    }

    /// <summary>The first <paramref name="calls"/> calls, by how many voices start a note in each: a gate going on.</summary>
    private static double[] Starts(Recording recording, int calls)
    {
        var starts = new double[calls];
        Span<bool> gates = stackalloc bool[3 * recording.Chips];
        for (int call = 0; call < calls; call++)
            foreach (var write in recording.CallWrites[call])
            {
                int own = write.Register & 0x1F, voice = ((write.Register >> 5) * 3) + (own / 7);
                if (own >= 0x15 || own % 7 != 4 || voice >= gates.Length)
                    continue;
                bool gate = (write.Value & 1) != 0;
                if (gate && !gates[voice])
                    starts[call]++;
                gates[voice] = gate;
            }
        return starts;
    }

    /// <summary>The times that may be a beat, in calls: rows of the tune, by twos, threes and fours of them -
    /// or, for a tune whose rows cannot be told, every whole number of calls.</summary>
    private static IEnumerable<double> Beats(Music.Grid? rows, double rate)
    {
        double shortest = 60 * rate / Fastest, longest = 60 * rate / Slowest;
        if (rows is { } grid)
        {
            double row = (grid.A + grid.B) / 2.0;
            foreach (int count in new[] { 1, 2, 3, 4, 6, 8, 12, 16, 24, 32 })
                if (row * count >= shortest && row * count <= longest)
                    yield return row * count;
            yield break;
        }
        for (int beat = (int)Math.Ceiling(shortest); beat <= longest; beat++)
            yield return beat;
    }
}
