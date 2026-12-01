using System.Runtime.InteropServices;
using MagPlaySid.Player;
using MagSid.Playback;
using NAudio.Wave;

namespace MagPlaySid.Dj;

/// <summary>
/// A line the DJ voice has said: its samples, mono, at the voice's own rate - 22,050 Hz for Piper's
/// medium voices. <see cref="Leveled"/> brings it to the loudness it is played at; <see cref="Play"/>
/// plays it at whatever rate the stream is at, in stereo.
/// </summary>
internal sealed class VoiceClip(float[] samples, int sampleRate)
{
    public float[] Samples { get; } = samples;

    public int SampleRate { get; } = sampleRate;

    public TimeSpan Length => TimeSpan.FromSeconds(Samples.Length / (double)SampleRate);

    /// <summary>How loud the voice is said, as the root mean square of its speech - its pauses left out
    /// - in dB below full scale: about as loud as the music, played at
    /// <see cref="TuneLoudness.TargetLufs"/>, at the voice's loudest setting.</summary>
    public const double SpeechDb = -15;

    /// <summary>The clip brought to <see cref="SpeechDb"/>, its peaks held under the ceiling the music's
    /// are by the music's own limiter.</summary>
    public VoiceClip Leveled()
    {
        double rms = SpeechRms(Samples, SampleRate);
        if (rms <= 0)
            return this;
        var limiter = new PeakLimiter(1, SampleRate, TuneLoudness.CeilingDb) { GainDb = SpeechDb - 20 * Math.Log10(rms) };
        // The limiter is late by its look-ahead: fed that much silence after, and read that much later.
        var work = new float[Samples.Length + limiter.Delay];
        Samples.CopyTo(work, 0);
        limiter.Process(work);
        return new VoiceClip(work[limiter.Delay..], SampleRate);
    }

    /// <summary>The root mean square of the 50 ms blocks loud enough to be speech - less than 45 dB
    /// below the loudest; 0 for silence.</summary>
    public static double SpeechRms(ReadOnlySpan<float> samples, int sampleRate)
    {
        int block = Math.Max(1, sampleRate / 20);
        var blocks = new List<double>();
        for (int at = 0; at + block <= samples.Length; at += block)
        {
            double sum = 0;
            foreach (float s in samples.Slice(at, block))
                sum += s * s;
            blocks.Add(sum / block);
        }
        if (blocks.Count == 0 || blocks.Max() is var loudest && loudest <= 0)
            return 0;
        double gate = loudest * Math.Pow(10, -45 / 10.0);
        var speech = blocks.Where(b => b >= gate).ToList();
        return Math.Sqrt(speech.Average());
    }

    /// <summary>The clip as 16-bit stereo at <paramref name="rate"/> - from the voice's rate by a cubic
    /// through the samples around each point - at the gain <paramref name="gain"/> asks for as it is read.</summary>
    public IWaveProvider Play(int rate, Func<float> gain) => new Player(this, rate, gain);

    /// <summary>How many frames <see cref="Play"/> gives at <paramref name="rate"/>.</summary>
    public int FramesAt(int rate) => Samples.Length < 2 ? 0 : (int)Math.Ceiling((Samples.Length - 1) / (SampleRate / (double)rate));

    private sealed class Player(VoiceClip clip, int rate, Func<float> gain) : IWaveProvider
    {
        private readonly double _step = clip.SampleRate / (double)rate;
        private double _at;

        public WaveFormat WaveFormat { get; } = new(rate, 16, 2);

        public int Read(byte[] buffer, int offset, int count)
        {
            var samples = clip.Samples;
            var output = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(offset, count / 4 * 4));
            float g = gain();
            int frames = output.Length / 2, made = 0;
            for (; made < frames && _at < samples.Length - 1; made++)
            {
                int i = (int)_at;
                float t = (float)(_at - i);
                float y0 = samples[Math.Max(0, i - 1)], y1 = samples[i], y2 = samples[i + 1], y3 = samples[Math.Min(samples.Length - 1, i + 2)];
                // Catmull-Rom between y1 and y2.
                float v = y1 + 0.5f * t * (y2 - y0 + t * (2 * y0 - 5 * y1 + 4 * y2 - y3 + t * (3 * (y1 - y2) + y3 - y0)));
                short s = (short)Math.Clamp(MathF.Round(v * g * 32767), short.MinValue, short.MaxValue);
                output[2 * made] = output[2 * made + 1] = s;
                _at += _step;
            }
            return made * 4;
        }
    }
}
