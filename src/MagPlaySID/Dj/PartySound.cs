namespace MagPlaySid.Dj;

/// <summary>
/// The DJ's party style, on a line as it was said: a C64 arpeggio rising into it, as a jingle, and an
/// echo after the words, as a club's microphone has - made here, from nothing but sums, so there is no
/// sound of anyone else's to license. The line is levelled afterwards, as any other.
/// </summary>
internal static class PartySound
{
    /// <summary>How much faster the voice speaks at a party.</summary>
    public const float Speed = 1.18f;

    /// <summary>The jingle, a short pause, then the line with its echo.</summary>
    public static VoiceClip Styled(VoiceClip clip, Random random)
    {
        int rate = clip.SampleRate;
        var echoed = Echo(clip.Samples, rate);
        double voice = VoiceClip.SpeechRms(clip.Samples, rate);
        var jingle = Jingle(rate, random);
        double jingleRms = VoiceClip.SpeechRms(jingle, rate);
        // The jingle a little under the voice, so the words are what is heard.
        float gain = voice > 0 && jingleRms > 0 ? (float)(voice * 0.7 / jingleRms) : 0.3f;
        int gap = rate / 20;
        var all = new float[jingle.Length + gap + echoed.Length];
        for (int i = 0; i < jingle.Length; i++)
            all[i] = jingle[i] * gain;
        echoed.CopyTo(all, jingle.Length + gap);
        return new VoiceClip(all, rate);
    }

    /// <summary>The words, and their echo going on for a moment after them: 160 ms apart, each a third
    /// quieter - as a DJ's microphone through a club's delay.</summary>
    public static float[] Echo(float[] samples, int rate)
    {
        int delay = (int)(0.16 * rate);
        const float wet = 0.32f, feedback = 0.34f;
        var output = new float[samples.Length + (int)(0.9 * rate)];
        var line = new float[delay];
        int at = 0;
        for (int i = 0; i < output.Length; i++)
        {
            float dry = i < samples.Length ? samples[i] : 0;
            float echo = line[at];
            line[at] = dry + echo * feedback;
            at = (at + 1) % delay;
            output[i] = dry + echo * wet;
        }
        // Faded at its very end, so the tail does not stop with a click.
        int fade = Math.Min(output.Length, rate / 10);
        for (int i = 0; i < fade; i++)
            output[output.Length - 1 - i] *= i / (float)fade;
        return output;
    }

    /// <summary>
    /// Half a second of a C64 tune's arpeggio: a chord's notes in turn, one each fiftieth of a second as
    /// a player steps them, climbing an octave, on a pulse wave whose width sweeps - then a falling zap.
    /// Major or minor, from one of a few keys, at random.
    /// </summary>
    public static float[] Jingle(int rate, Random random)
    {
        int[] chord = random.Next(2) == 0 ? [0, 4, 7] : [0, 3, 7];
        double root = 220 * Math.Pow(2, random.Next(-2, 3) / 12.0);
        int frame = rate / 50;
        int frames = 26;
        var output = new float[frame * frames + (int)(0.16 * rate)];
        double phase = 0;
        float smooth = 0;
        int at = 0;
        for (int f = 0; f < frames; f++)
        {
            // Up the chord, an octave over the run.
            int step = f % chord.Length;
            double climb = f / (double)frames;
            double frequency = root * Math.Pow(2, chord[step] / 12.0 + climb);
            double width = 0.15 + 0.3 * climb;
            for (int i = 0; i < frame; i++, at++)
            {
                phase = (phase + frequency / rate) % 1;
                float pulse = phase < width ? 1 : -1;
                float envelope = Math.Min(1f, at / (rate * 0.01f));
                smooth += (pulse - smooth) * 0.35f;
                output[at] = smooth * envelope * 0.5f;
            }
        }
        // The zap: a pulse falling three octaves, fading.
        int zap = output.Length - at;
        for (int i = 0; i < zap; i++, at++)
        {
            double left = 1 - i / (double)zap;
            double frequency = root * 8 * Math.Pow(2, -3 * (1 - left));
            phase = (phase + frequency / rate) % 1;
            float pulse = phase < 0.5 ? 1 : -1;
            smooth += (pulse - smooth) * 0.35f;
            output[at] = smooth * (float)(left * left) * 0.5f;
        }
        return output;
    }
}
