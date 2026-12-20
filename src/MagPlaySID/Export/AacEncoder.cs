using System.Text;

namespace MagPlaySid.Export;

/// <summary>
/// An AAC-LC encoder and the .m4a file around it, behind Export sound as AAC. Kept simple, as the
/// MP3 encoder is: long blocks only, a sine window, no stereo coding, TNS or noise substitution. Each
/// band's step is the coarsest whose noise stays the given distance under the band's own sound - a
/// little under its louder neighbours' too - or under the quietest the ear hears; that gives a
/// variable bit rate, which an MP4 file, keeping each frame's size, takes as it is. Frames are
/// written as one raw data block each, a thousand and twenty-four samples a channel, the first of
/// them the encoder's delay, which the file's edit list tells the player to leave out.
/// </summary>
internal static partial class AacEncoder
{
    public const int FrameLength = 1024;
    private const int WindowLength = 2 * FrameLength;

    /// <summary>The bands of a long block at 44.1 and 48 kHz: where each starts, and the end.</summary>
    private static readonly int[] Bands =
    [
        0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 48, 56, 64, 72, 80, 88, 96, 108, 120, 132, 144, 160, 176, 196, 216,
        240, 264, 292, 320, 352, 384, 416, 448, 480, 512, 544, 576, 608, 640, 672, 704, 736, 768, 800, 832, 864,
        896, 928, 1024,
    ];

    private static int BandCount => Bands.Length - 1;

    /// <summary>The rates the encoder takes: those of its band table.</summary>
    public static bool Takes(int rate) => rate is 44100 or 48000;

    /// <summary>How far under a band's sound, in decibels, its noise is kept.</summary>
    private const double SignalToNoise = 19;

    /// <summary>The quietest noise kept to in a coefficient, in 16-bit steps squared after the
    /// transform: about the quietest sound the ear hears from music played at a usual loudness.</summary>
    private const double Quietest = 4;

    /// <summary>The frequency, in hertz, from which no band is kept: above it the ear hears little
    /// and the bits are better spent below.</summary>
    private const double KeptBelow = 17000;

    /// <summary>A frame of a channel takes 6144 bits at most - the decoder's buffer.</summary>
    private const int MostBitsPerChannel = 6144;

    /// <summary>The samples, 16-bit and the channels in turn, as an .m4a file.</summary>
    public static void WriteM4a(Stream output, ReadOnlySpan<short> samples, int rate, int channels,
                                IReadOnlyList<(string Atom, string Value)> tags, IProgress<double>? progress = null,
                                CancellationToken cancel = default)
    {
        if (!Takes(rate))
            throw new ArgumentException($"AAC is encoded here at 44.1 or 48 kHz, not {rate} Hz.", nameof(rate));
        if (channels is < 1 or > 2)
            throw new ArgumentException("AAC is encoded here in mono or stereo.", nameof(channels));

        long length = samples.Length / channels;
        int frames = (int)((length + FrameLength - 1) / FrameLength) + 1;
        var encoders = Enumerable.Range(0, channels).Select(_ => new ChannelEncoder(rate)).ToArray();
        var input = new float[channels][];
        for (int c = 0; c < channels; c++)
            input[c] = new float[FrameLength];

        var data = new MemoryStream();
        var sizes = new int[frames];
        var writer = new BitWriter();
        for (int frame = 0; frame < frames; frame++)
        {
            cancel.ThrowIfCancellationRequested();
            // The frame's new samples: those after the delay's first frame of nothing.
            long first = (long)frame * FrameLength;
            for (int i = 0; i < FrameLength; i++)
            {
                long at = first + i;
                for (int c = 0; c < channels; c++)
                    input[c][i] = at < length ? samples[(int)(at * channels + c)] : 0;
            }

            writer.Clear();
            writer.Write(channels == 1 ? 0 : 1, 3);
            writer.Write(0, 4);
            if (channels == 2)
                writer.Write(0, 1);
            foreach (var (encoder, c) in encoders.Select((e, c) => (e, c)))
                encoder.Encode(input[c], writer);
            writer.Write(7, 3);
            writer.Align();
            sizes[frame] = writer.Length;
            data.Write(writer.Bytes, 0, writer.Length);
            progress?.Report((double)(frame + 1) / frames);
        }
        Mp4.Write(output, data, sizes, rate, channels, length, tags);
    }

    /// <summary>A channel's encoder: its last frame of samples, for the overlap, and the transform.</summary>
    private sealed class ChannelEncoder
    {
        private readonly float[] _window = new float[WindowLength];
        private readonly float[] _spectrum = new float[FrameLength];
        private readonly float[] _power = new float[FrameLength];
        private readonly int[] _quantised = new int[FrameLength];
        private readonly int[] _scale = new int[BandCount];
        private readonly int[] _books = new int[BandCount];
        private readonly int _kept;

        public ChannelEncoder(int rate)
        {
            // The bands below the highest kept.
            _kept = BandCount;
            while (_kept > 0 && Bands[_kept - 1] * (rate / 2.0) / FrameLength >= KeptBelow)
                _kept--;
        }

        public void Encode(float[] fresh, BitWriter writer)
        {
            Array.Copy(_window, FrameLength, _window, 0, FrameLength);
            Array.Copy(fresh, 0, _window, FrameLength, FrameLength);
            Mdct.Transform(_window, _spectrum);
            for (int k = 0; k < FrameLength; k++)
                _power[k] = MathF.Pow(Math.Abs(_spectrum[k]), 0.75f);

            ChooseSteps(0);
            int maxBand = Quantise();
            var bits = new BitWriter();
            for (int coarser = 2; ; coarser += 2)
            {
                bits.Clear();
                Write(bits, maxBand);
                if (bits.BitLength <= MostBitsPerChannel - 3 || coarser > 120)
                    break;
                ChooseSteps(coarser);
                maxBand = Quantise();
            }
            writer.Append(bits);
        }

        /// <summary>Each band's scale factor: the coarsest step whose noise stays under the band's
        /// allowance - made coarser by <paramref name="coarser"/> when a frame would not fit.</summary>
        private void ChooseSteps(int coarser)
        {
            Span<double> energy = stackalloc double[BandCount];
            Span<double> allowed = stackalloc double[BandCount];
            for (int b = 0; b < BandCount; b++)
            {
                double sum = 0;
                for (int k = Bands[b]; k < Bands[b + 1]; k++)
                    sum += (double)_spectrum[k] * _spectrum[k];
                energy[b] = sum;
                allowed[b] = sum * Math.Pow(10, -SignalToNoise / 10);
            }
            // A loud band hides a little noise in the bands beside it: more above it than below.
            for (int b = 1; b < BandCount; b++)
                allowed[b] = Math.Max(allowed[b], allowed[b - 1] * 0.25 * (Bands[b + 1] - Bands[b]) / (Bands[b] - Bands[b - 1]));
            for (int b = BandCount - 2; b >= 0; b--)
                allowed[b] = Math.Max(allowed[b], allowed[b + 1] * 0.06 * (Bands[b + 1] - Bands[b]) / (Bands[b + 2] - Bands[b + 1]));

            for (int b = 0; b < BandCount; b++)
            {
                int width = Bands[b + 1] - Bands[b];
                double allow = Math.Max(allowed[b], Quietest * width);
                if (b >= _kept || energy[b] <= allow)
                {
                    _scale[b] = -1;
                    continue;
                }
                // The finest step a band may have: its largest value must quantise to 8191 at most.
                float peak = 0;
                for (int k = Bands[b]; k < Bands[b + 1]; k++)
                    peak = Math.Max(peak, Math.Abs(_spectrum[k]));
                int finest = Math.Max(0, (int)Math.Ceiling(4 * Math.Log2(peak / Math.Pow(8191, 4.0 / 3)) + 100));
                int low = finest, high = 255;
                if (Noise(b, low) > allow)
                    high = low;
                // The coarsest step still within the allowance - noise grows with the step.
                while (low < high)
                {
                    int middle = (low + high + 1) / 2;
                    if (Noise(b, middle) <= allow)
                        low = middle;
                    else
                        high = middle - 1;
                }
                _scale[b] = Math.Min(255, low + coarser);
            }
        }

        /// <summary>The noise a band's values take on at a scale factor: what is lost by quantising
        /// them as the decoder will read them back, |q| to the power 4/3 times 2^((scale - 100)/4).</summary>
        private double Noise(int band, int scale)
        {
            float step = Steps[scale];
            double back = Math.Pow(2, (scale - 100) / 4.0);
            double noise = 0;
            for (int k = Bands[band]; k < Bands[band + 1]; k++)
            {
                int q = Math.Min(8191, (int)((_power[k] * step) + 0.4054f));
                double error = Math.Abs(_spectrum[k]) - (Restored[q] * back);
                noise += error * error;
            }
            return noise;
        }

        /// <summary>The values at the chosen steps and each band's book; the bands up to the last
        /// that sounds, which are all that are written.</summary>
        private int Quantise()
        {
            int maxBand = 0, last = -1;
            for (int b = 0; b < BandCount; b++)
            {
                int largest = 0;
                if (_scale[b] >= 0)
                {
                    // Scale factors are written as the difference from the last band written: 60
                    // either way at most.
                    if (last >= 0)
                        _scale[b] = Math.Clamp(_scale[b], last - 60, last + 60);
                    float step = Steps[_scale[b]];
                    for (int k = Bands[b]; k < Bands[b + 1]; k++)
                    {
                        int q = Math.Min(8191, (int)((_power[k] * step) + 0.4054f));
                        _quantised[k] = _spectrum[k] < 0 ? -q : q;
                        largest = Math.Max(largest, q);
                    }
                }
                else
                    Array.Clear(_quantised, Bands[b], Bands[b + 1] - Bands[b]);
                _books[b] = largest == 0 ? 0 : CheapestBook(b, largest);
                if (_books[b] == 0)
                    _scale[b] = -1;
                else
                {
                    maxBand = b + 1;
                    last = _scale[b];
                }
            }
            return maxBand;
        }

        private int CheapestBook(int band, int largest)
        {
            int best = 11, bestBits = int.MaxValue;
            for (int book = 1; book <= 11; book++)
            {
                if (largest > Largest[book])
                    continue;
                int bits = BandBits(band, book);
                if (bits < bestBits)
                    (best, bestBits) = (book, bits);
            }
            return best;
        }

        private int BandBits(int band, int book)
        {
            var (lengths, _, dimension) = Books[book];
            int bits = 0;
            for (int k = Bands[band]; k < Bands[band + 1]; k += dimension)
            {
                bits += lengths[Index(book, _quantised.AsSpan(k, dimension))];
                if (book >= 3 && book != 5 && book != 6)
                {
                    for (int i = 0; i < dimension; i++)
                    {
                        int v = Math.Abs(_quantised[k + i]);
                        if (v != 0)
                            bits++;
                        if (book == 11 && v >= 16)
                            bits += 2 * (31 - int.LeadingZeroCount(v)) - 3;
                    }
                }
            }
            return bits;
        }

        /// <summary>The channel's stream: its gain, the long block's details, the sections of one
        /// book each, the scale factors and the values.</summary>
        private void Write(BitWriter bits, int maxBand)
        {
            int global = 100;
            for (int b = 0; b < maxBand; b++)
            {
                if (_books[b] != 0)
                {
                    global = _scale[b];
                    break;
                }
            }
            bits.Write(global, 8);
            bits.Write(0, 1);        // reserved
            bits.Write(0, 2);        // only long blocks
            bits.Write(0, 1);        // the sine window
            bits.Write(maxBand, 6);
            bits.Write(0, 1);        // no prediction

            for (int b = 0; b < maxBand;)
            {
                int book = _books[b], run = 1;
                while (b + run < maxBand && _books[b + run] == book)
                    run++;
                bits.Write(book, 4);
                int left = run;
                for (; left >= 31; left -= 31)
                    bits.Write(31, 5);
                bits.Write(left, 5);
                b += run;
            }

            int last = global;
            for (int b = 0; b < maxBand; b++)
            {
                if (_books[b] == 0)
                    continue;
                int index = _scale[b] - last + 60;
                bits.Write(ScaleFactorCodes[index], ScaleFactorLengths[index]);
                last = _scale[b];
            }

            bits.Write(0, 1);        // no pulses
            bits.Write(0, 1);        // no TNS
            bits.Write(0, 1);        // no gain control

            for (int b = 0; b < maxBand; b++)
            {
                int book = _books[b];
                if (book == 0)
                    continue;
                var (lengths, codes, dimension) = Books[book];
                bool unsigned = book >= 3 && book != 5 && book != 6;
                for (int k = Bands[b]; k < Bands[b + 1]; k += dimension)
                {
                    var values = _quantised.AsSpan(k, dimension);
                    int index = Index(book, values);
                    bits.Write(codes[index], lengths[index]);
                    if (!unsigned)
                        continue;
                    foreach (int v in values)
                    {
                        if (v != 0)
                            bits.Write(v < 0 ? 1 : 0, 1);
                    }
                    if (book != 11)
                        continue;
                    foreach (int v in values)
                    {
                        int a = Math.Abs(v);
                        if (a < 16)
                            continue;
                        // So many ones and a nought, then the value less its top bit in four more bits than that.
                        int top = 31 - int.LeadingZeroCount(a), n = top - 4;
                        bits.Write((1 << (n + 1)) - 2, n + 1);
                        bits.Write(a - (1 << top), top);
                    }
                }
            }
        }
    }

    /// <summary>What a value to the power 3/4 is multiplied by at each scale factor before it is
    /// rounded: 2^(-(scale - 100) * 3/16).</summary>
    private static readonly float[] Steps = Enumerable.Range(0, 256).Select(s => (float)Math.Pow(2, -(s - 100) * 3 / 16.0)).ToArray();

    /// <summary>Each quantised value as the decoder restores it, before its scale: q to the power 4/3.</summary>
    private static readonly double[] Restored = Enumerable.Range(0, 8192).Select(q => Math.Pow(q, 4.0 / 3)).ToArray();

    /// <summary>The largest value each book holds: book 11's 16 is the escape to any up to 8191.</summary>
    private static readonly int[] Largest = [0, 1, 1, 2, 2, 4, 4, 7, 7, 12, 12, 8191];

    /// <summary>A group of values' place in its book's tables.</summary>
    private static int Index(int book, ReadOnlySpan<int> v) => book switch
    {
        1 or 2 => (v[0] + 1) * 27 + (v[1] + 1) * 9 + (v[2] + 1) * 3 + v[3] + 1,
        3 or 4 => Math.Abs(v[0]) * 27 + Math.Abs(v[1]) * 9 + Math.Abs(v[2]) * 3 + Math.Abs(v[3]),
        5 or 6 => (v[0] + 4) * 9 + v[1] + 4,
        7 or 8 => Math.Abs(v[0]) * 8 + Math.Abs(v[1]),
        9 or 10 => Math.Abs(v[0]) * 13 + Math.Abs(v[1]),
        _ => Math.Min(16, Math.Abs(v[0])) * 17 + Math.Min(16, Math.Abs(v[1])),
    };

    /// <summary>Each book's code lengths and codes by <see cref="Index"/>, and how many values a code
    /// is; made from the tables once they are there, in a class of their own.</summary>
    private static (int[] Lengths, int[] Codes, int Dimension)[] Books => Codes.Books;

    private static int[] ScaleFactorLengths => Codes.ScaleFactorLengths;

    private static int[] ScaleFactorCodes => Codes.ScaleFactorCodes;

    private static class Codes
    {
        public static readonly int[] ScaleFactorLengths = new int[121], ScaleFactorCodes = new int[121];
        public static readonly (int[] Lengths, int[] Codes, int Dimension)[] Books = MakeBooks();
    }

    private static (int[], int[], int)[] MakeBooks()
    {
        var tables = new[] { Array.Empty<int>(), Book1, Book2, Book3, Book4, Book5, Book6, Book7, Book8, Book9, Book10, Book11 };
        var books = new (int[], int[], int)[12];
        books[0] = ([], [], 4);
        for (int book = 1; book <= 11; book++)
        {
            int dimension = book <= 4 ? 4 : 2;
            int entry = 2 + dimension, count = tables[book].Length / entry;
            var lengths = new int[count];
            var codes = new int[count];
            for (int e = 0; e < count; e++)
            {
                var row = tables[book].AsSpan(e * entry, entry);
                int index = Index(book, row[2..]);
                lengths[index] = row[0];
                codes[index] = row[1];
            }
            books[book] = (lengths, codes, dimension);
        }
        for (int e = 0; e < ScaleFactorBook.Length / 3; e++)
        {
            Codes.ScaleFactorLengths[ScaleFactorBook[e * 3 + 2]] = ScaleFactorBook[e * 3];
            Codes.ScaleFactorCodes[ScaleFactorBook[e * 3 + 2]] = ScaleFactorBook[e * 3 + 1];
        }
        return books;
    }

    /// <summary>Bits written from the top down, as AAC reads them.</summary>
    private sealed class BitWriter
    {
        public byte[] Bytes { get; private set; } = new byte[2048];
        public int BitLength { get; private set; }
        public int Length => (BitLength + 7) / 8;

        public void Clear()
        {
            Array.Clear(Bytes, 0, Length);
            BitLength = 0;
        }

        public void Write(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                if (BitLength / 8 >= Bytes.Length)
                {
                    var bigger = new byte[Bytes.Length * 2];
                    Bytes.CopyTo(bigger, 0);
                    Bytes = bigger;
                }
                if (((value >> i) & 1) != 0)
                    Bytes[BitLength / 8] |= (byte)(0x80 >> (BitLength % 8));
                BitLength++;
            }
        }

        public void Append(BitWriter other)
        {
            for (int i = 0; i < other.BitLength; i++)
                Write((other.Bytes[i / 8] >> (7 - (i % 8))) & 1, 1);
        }

        public void Align()
        {
            if (BitLength % 8 != 0)
                Write(0, 8 - (BitLength % 8));
        }
    }

    /// <summary>
    /// The modified discrete cosine transform of a long block, sine-windowed: 2048 samples to 1024
    /// values, twice the sum, folded to a DCT-IV and that made by a complex FFT of 512.
    /// </summary>
    internal static class Mdct
    {
        private const int N = WindowLength, M = N / 2, Half = M / 2;
        private static readonly float[] Window = Enumerable.Range(0, N).Select(n => (float)Math.Sin(Math.PI * (n + 0.5) / N)).ToArray();
        private static readonly double[] TwiddleCos = Enumerable.Range(0, Half).Select(n => Math.Cos(-Math.PI * (n + 0.25) / M)).ToArray();
        private static readonly double[] TwiddleSin = Enumerable.Range(0, Half).Select(n => Math.Sin(-Math.PI * (n + 0.25) / M)).ToArray();
        private static readonly double[] AfterCos = Enumerable.Range(0, Half).Select(k => Math.Cos(-Math.PI * k / M)).ToArray();
        private static readonly double[] AfterSin = Enumerable.Range(0, Half).Select(k => Math.Sin(-Math.PI * k / M)).ToArray();
        private static readonly double[] FftCos = Enumerable.Range(0, Half / 2).Select(k => Math.Cos(-2 * Math.PI * k / Half)).ToArray();
        private static readonly double[] FftSin = Enumerable.Range(0, Half / 2).Select(k => Math.Sin(-2 * Math.PI * k / Half)).ToArray();

        [ThreadStatic]
        private static double[]? _re, _im, _folded;

        public static void Transform(ReadOnlySpan<float> input, Span<float> output)
        {
            var re = _re ??= new double[Half];
            var im = _im ??= new double[Half];
            var v = _folded ??= new double[M];

            // Windowed and folded in half: X[k] = sum of v[n] cos(pi/M (n + 1/2)(k + 1/2)).
            for (int n = 0; n < Half; n++)
            {
                v[n] = -(Window[3 * Half - 1 - n] * input[3 * Half - 1 - n]) - (Window[3 * Half + n] * input[3 * Half + n]);
                v[Half + n] = (Window[n] * input[n]) - (Window[M - 1 - n] * input[M - 1 - n]);
            }
            for (int n = 0; n < Half; n++)
            {
                double a = v[2 * n], b = v[M - 1 - 2 * n];
                re[n] = a * TwiddleCos[n] - b * TwiddleSin[n];
                im[n] = a * TwiddleSin[n] + b * TwiddleCos[n];
            }
            Fft(re, im);
            for (int k = 0; k < Half; k++)
            {
                double yr = re[k] * AfterCos[k] - im[k] * AfterSin[k];
                double yi = re[k] * AfterSin[k] + im[k] * AfterCos[k];
                // Twice the sum, as the standard has it: the decoder's inverse is scaled to match.
                output[2 * k] = (float)(2 * yr);
                output[M - 1 - 2 * k] = (float)(-2 * yi);
            }
        }

        private static void Fft(double[] re, double[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1)
                    j ^= bit;
                j |= bit;
                if (i < j)
                {
                    (re[i], re[j]) = (re[j], re[i]);
                    (im[i], im[j]) = (im[j], im[i]);
                }
            }
            for (int size = 2; size <= n; size <<= 1)
            {
                int half = size / 2, stride = n / size;
                for (int start = 0; start < n; start += size)
                {
                    for (int k = 0; k < half; k++)
                    {
                        double wr = FftCos[k * stride], wi = FftSin[k * stride];
                        int a = start + k, b = a + half;
                        double tr = re[b] * wr - im[b] * wi, ti = re[b] * wi + im[b] * wr;
                        re[b] = re[a] - tr;
                        im[b] = im[a] - ti;
                        re[a] += tr;
                        im[a] += ti;
                    }
                }
            }
        }

        /// <summary>The same by the definition, slowly: to check the fast one against.</summary>
        internal static void Direct(ReadOnlySpan<float> input, Span<float> output)
        {
            for (int k = 0; k < M; k++)
            {
                double sum = 0;
                for (int n = 0; n < N; n++)
                    sum += Window[n] * input[n] * Math.Cos(Math.PI / M * (n + 0.5 + (M / 2.0)) * (k + 0.5));
                output[k] = (float)(2 * sum);
            }
        }
    }

    /// <summary>The MP4 boxes of an .m4a: its type, the frames, and the movie that says where they are.</summary>
    private static class Mp4
    {
        public static void Write(Stream output, MemoryStream frames, int[] sizes, int rate, int channels, long length,
                                 IReadOnlyList<(string Atom, string Value)> tags)
        {
            var file = new Box();
            var ftyp = Box.Of("ftyp", b => { b.Text("M4A "); b.U32(0); b.Text("M4A "); b.Text("mp42"); b.Text("isom"); });
            long mdatStart = ftyp.Length + 8;
            long mediaLength = (long)sizes.Length * FrameLength;
            double seconds = (double)length / rate;
            int averageRate = (int)(frames.Length * 8 / Math.Max(0.001, seconds));
            int peakRate = sizes.Length == 0 ? 0 : sizes.Max() * 8 * rate / FrameLength;

            var moov = Box.Of("moov", moov =>
            {
                moov.Add(Box.Full("mvhd", 0, 0, b =>
                {
                    b.U32(0); b.U32(0); b.U32((uint)rate); b.U32((uint)length);
                    b.U32(0x00010000); b.U16(0x0100); b.Zeros(10); Matrix(b); b.Zeros(24); b.U32(2);
                }));
                moov.Add(Box.Of("trak", trak =>
                {
                    trak.Add(Box.Full("tkhd", 0, 3, b =>
                    {
                        b.U32(0); b.U32(0); b.U32(1); b.U32(0); b.U32((uint)length);
                        b.Zeros(8); b.U16(0); b.U16(0); b.U16(0x0100); b.U16(0); Matrix(b); b.U32(0); b.U32(0);
                    }));
                    // The encoder's first frame is its delay: the edit leaves it out, and the padding at the end.
                    trak.Add(Box.Of("edts", edts => edts.Add(Box.Full("elst", 0, 0, b =>
                    {
                        b.U32(1); b.U32((uint)length); b.U32(FrameLength); b.U32(0x00010000);
                    }))));
                    trak.Add(Box.Of("mdia", mdia =>
                    {
                        mdia.Add(Box.Full("mdhd", 0, 0, b =>
                        {
                            b.U32(0); b.U32(0); b.U32((uint)rate); b.U32((uint)mediaLength); b.U16(0x55C4); b.U16(0);
                        }));
                        mdia.Add(Box.Full("hdlr", 0, 0, b => { b.U32(0); b.Text("soun"); b.Zeros(12); b.Text("SoundHandler\0"); }));
                        mdia.Add(Box.Of("minf", minf =>
                        {
                            minf.Add(Box.Full("smhd", 0, 0, b => b.U32(0)));
                            minf.Add(Box.Of("dinf", dinf => dinf.Add(Box.Full("dref", 0, 0, b =>
                            {
                                b.U32(1);
                                b.Add(Box.Full("url ", 0, 1, _ => { }));
                            }))));
                            minf.Add(Box.Of("stbl", stbl =>
                            {
                                stbl.Add(Box.Full("stsd", 0, 0, b =>
                                {
                                    b.U32(1);
                                    b.Add(Box.Of("mp4a", a =>
                                    {
                                        a.Zeros(6); a.U16(1); a.Zeros(8); a.U16((ushort)channels); a.U16(16); a.U32(0);
                                        a.U32((uint)rate << 16);
                                        a.Add(Box.Full("esds", 0, 0, e => Descriptors(e, rate, channels, averageRate, peakRate)));
                                    }));
                                }));
                                stbl.Add(Box.Full("stts", 0, 0, b => { b.U32(1); b.U32((uint)sizes.Length); b.U32(FrameLength); }));
                                stbl.Add(Box.Full("stsc", 0, 0, b => { b.U32(1); b.U32(1); b.U32((uint)sizes.Length); b.U32(1); }));
                                stbl.Add(Box.Full("stsz", 0, 0, b =>
                                {
                                    b.U32(0); b.U32((uint)sizes.Length);
                                    foreach (int size in sizes)
                                        b.U32((uint)size);
                                }));
                                stbl.Add(Box.Full("stco", 0, 0, b => { b.U32(1); b.U32((uint)mdatStart); }));
                            }));
                        }));
                    }));
                }));
                if (tags.Count > 0)
                    moov.Add(Box.Of("udta", udta => udta.Add(Box.Full("meta", 0, 0, meta =>
                    {
                        meta.Add(Box.Full("hdlr", 0, 0, b => { b.U32(0); b.Text("mdir"); b.Text("appl"); b.Zeros(8); b.U8(0); }));
                        meta.Add(Box.Of("ilst", ilst =>
                        {
                            foreach (var (atom, value) in tags)
                            {
                                ilst.Add(Box.Of(atom, item => item.Add(Box.Of("data", d =>
                                {
                                    d.U32(1); d.U32(0); d.Bytes(Encoding.UTF8.GetBytes(value));
                                }))));
                            }
                        }));
                    }))));
            });

            ftyp.CopyTo(output);
            var header = new Box();
            header.U32((uint)(8 + frames.Length));
            header.Text("mdat");
            header.CopyTo(output);
            frames.Position = 0;
            frames.CopyTo(output);
            moov.CopyTo(output);
        }

        private static void Matrix(Box b)
        {
            b.U32(0x00010000); b.U32(0); b.U32(0);
            b.U32(0); b.U32(0x00010000); b.U32(0);
            b.U32(0); b.U32(0); b.U32(0x40000000);
        }

        /// <summary>The MPEG-4 descriptors: the stream's, its decoder's - AAC LC at the rate, in so
        /// many channels - and the sync layer's.</summary>
        private static void Descriptors(Box e, int rate, int channels, int averageRate, int peakRate)
        {
            int frequency = rate == 48000 ? 3 : 4;
            byte[] config = [(byte)((2 << 3) | (frequency >> 1)), (byte)(((frequency & 1) << 7) | (channels << 3))];
            var decoder = new Box();
            decoder.U8(0x40);
            decoder.U8(0x15);
            decoder.U8(0); decoder.U16((ushort)(MostBitsPerChannel / 8 * channels));
            decoder.U32((uint)peakRate);
            decoder.U32((uint)averageRate);
            decoder.U8(0x05); decoder.U8((byte)config.Length); decoder.Bytes(config);
            var stream = new Box();
            stream.U16(0);
            stream.U8(0);
            stream.U8(0x04); stream.U8((byte)decoder.Length); stream.Bytes(decoder.ToArray());
            stream.U8(0x06); stream.U8(1); stream.U8(0x02);
            e.U8(0x03); e.U8((byte)stream.Length); e.Bytes(stream.ToArray());
        }
    }

    /// <summary>A box's bytes, big-endian, made inside out: its size is known once its contents are.</summary>
    private sealed class Box
    {
        private readonly MemoryStream _bytes = new();

        public long Length => _bytes.Length;

        public static Box Of(string type, Action<Box> contents)
        {
            var inner = new Box();
            contents(inner);
            var box = new Box();
            box.U32((uint)(8 + inner.Length));
            box.Type(type);
            box.Bytes(inner.ToArray());
            return box;
        }

        public static Box Full(string type, byte version, int flags, Action<Box> contents) => Of(type, b =>
        {
            b.U8(version);
            b.U8((byte)(flags >> 16)); b.U8((byte)(flags >> 8)); b.U8((byte)flags);
            contents(b);
        });

        /// <summary>A box's type: four characters, the iTunes tags' copyright sign as the one byte 0xA9.</summary>
        private void Type(string type)
        {
            foreach (char c in type)
                _bytes.WriteByte((byte)c);
        }

        public void Add(Box box) => Bytes(box.ToArray());
        public void Bytes(ReadOnlySpan<byte> bytes) => _bytes.Write(bytes);
        public void Text(string text) => Bytes(Encoding.ASCII.GetBytes(text));
        public void Zeros(int count) => Bytes(new byte[count]);
        public void U8(byte value) => _bytes.WriteByte(value);
        public void U16(ushort value) { U8((byte)(value >> 8)); U8((byte)value); }
        public void U32(uint value) { U16((ushort)(value >> 16)); U16((ushort)value); }
        public byte[] ToArray() => _bytes.ToArray();
        public void CopyTo(Stream output) => output.Write(_bytes.GetBuffer(), 0, (int)_bytes.Length);
    }
}
