namespace MagPlaySid.Dj;

/// <summary>
/// The DJ's party style, on a line as it was said: a light echo after the words, as a club's
/// microphone has - made here, from nothing but sums. The line is levelled afterwards, as any other.
/// </summary>
internal static class PartySound
{
    /// <summary>How much faster the voice speaks at a party.</summary>
    public const float Speed = 1.18f;

    /// <summary>The line with its echo.</summary>
    public static VoiceClip Styled(VoiceClip clip) => new(Echo(clip.Samples, clip.SampleRate), clip.SampleRate);

    /// <summary>The words, and a light echo going on for a moment after them: 160 ms apart, each a
    /// fifth as loud as the one before - as a DJ's microphone through a club's delay, kept low.</summary>
    public static float[] Echo(float[] samples, int rate)
    {
        int delay = (int)(0.16 * rate);
        const float wet = 0.16f, feedback = 0.2f;
        var output = new float[samples.Length + (int)(0.5 * rate)];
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
}
