namespace MagPlay.Transcribe;

/// <summary>
/// The pitch of a short recorded sound - an instrument's sample - told from how soon its wave comes round again. A
/// drum, or a chord or a voice whose waves do not, has none.
/// </summary>
internal static class SamplePitch
{
    /// <summary>The bytes of a sample that are listened to: about half a second.</summary>
    public const int Enough = 4096;

    /// <summary>The pitches looked for, in Hz.</summary>
    private const double Lowest = 32, Highest = 1500;

    /// <summary>How unlike the wave before it a wave may be, as a share of what two unlike ones differ by.</summary>
    private const double Unlike = 0.2;

    /// <summary>A stretch quieter than this share of the loudest is not listened to: the end of a note dying away.</summary>
    private const double Quiet = 0.15;

    /// <summary>The bytes one wave of <paramref name="sample"/> is, when <paramref name="rate"/> of them are played a
    /// second; null for no pitch.</summary>
    public static double? WaveOf(byte[] sample, double rate)
    {
        int shortest = Math.Max(3, (int)(rate / Highest)), longest = (int)Math.Min(rate / Lowest, sample.Length / 2.5);
        if (rate <= 0 || longest <= shortest)
            return null;

        var sound = Centred(sample);
        // Stretches of two of the longest waves, half over each other.
        int stretch = 2 * longest, hop = Math.Max(1, longest / 2);
        var heard = new List<(double Loud, double? Wave)>();
        for (int from = 0; from + stretch <= sound.Length; from += hop)
        {
            double loud = 0;
            for (int i = from; i < from + stretch; i++)
                loud += sound[i] * sound[i];
            heard.Add((Math.Sqrt(loud / stretch), Wave(sound.AsSpan(from, stretch), shortest, longest)));
        }
        if (heard.Count == 0)
            return null;
        double loudest = heard.Max(h => h.Loud);
        var loudOnes = heard.Where(h => h.Loud > Quiet * loudest && h.Loud > 0).ToList();
        var waves = loudOnes.Where(h => h.Wave is not null).Select(h => h.Wave!.Value).Order().ToList();
        // One pitch most of the way: a drum's falls, and a word's goes up and down.
        if (waves.Count == 0 || waves.Count * 2 < loudOnes.Count)
            return null;
        double middle = waves[waves.Count / 2];
        var same = waves.Where(w => Math.Abs(12 * Math.Log2(w / middle)) < 0.7).ToList();
        return same.Count * 3 >= waves.Count * 2 && same.Count * 2 >= loudOnes.Count ? same.Average() : null;
    }

    /// <summary>The bytes as a wave round nought: with a sign or without, whichever leaps the least from byte to byte.</summary>
    private static double[] Centred(byte[] sample)
    {
        long plain = 0, signed = 0;
        for (int i = 1; i < sample.Length; i++)
        {
            plain += Math.Abs(sample[i] - sample[i - 1]);
            signed += Math.Abs((sbyte)sample[i] - (sbyte)sample[i - 1]);
        }
        var sound = Array.ConvertAll(sample, b => signed < plain ? (sbyte)b : (double)b);
        double middle = sound.Average();
        for (int i = 0; i < sound.Length; i++)
            sound[i] -= middle;
        return sound;
    }

    /// <summary>The wave in a stretch: the first length by which the stretch, moved on, is like itself, against how
    /// unlike it is moved by the lengths before - after de Cheveigne and Kawahara's YIN.</summary>
    private static double? Wave(ReadOnlySpan<double> sound, int shortest, int longest)
    {
        int over = sound.Length - longest;
        Span<double> unlike = longest + 1 <= 1024 ? stackalloc double[longest + 1] : new double[longest + 1];
        double sum = 0;
        unlike[0] = 1;
        for (int lag = 1; lag <= longest; lag++)
        {
            double differs = 0;
            for (int i = 0; i < over; i++)
            {
                double d = sound[i] - sound[i + lag];
                differs += d * d;
            }
            sum += differs;
            unlike[lag] = sum > 0 ? differs * lag / sum : 1;
        }
        for (int lag = shortest; lag < longest; lag++)
        {
            if (unlike[lag] >= Unlike)
                continue;
            while (lag + 1 < longest && unlike[lag + 1] < unlike[lag])
                lag++;
            // Between two bytes, by the curve through the three.
            double before = unlike[lag - 1], at = unlike[lag], after = unlike[lag + 1], bend = before - 2 * at + after;
            return bend > 0 ? lag + (before - after) / (2 * bend) : lag;
        }
        return null;
    }
}
