using System.Runtime.InteropServices;
using System.Text;
using System.Buffers.Binary;
using MagPlay.Amiga;
using MagPlay.Audio;
using MagPlay.C64;
using MagSid.Playback;

namespace MagPlaySid.Export;

/// <summary>The formats the sound is exported in, in the order the menu lists them.</summary>
internal enum SoundFormat
{
    Wav,
    Aiff,
    Flac,
    Mp3,
    Vorbis,
    Opus,
    Aac,
}

/// <summary>
/// A song's sound saved to a file: played on its own C64 - or an Amiga module on its own player, in
/// stereo as wide as it is heard - apart from the one heard, as fast as this computer goes, for the
/// song's length, faded out over a few seconds after it when it loops on, with the voices muted that
/// are muted now; or a recording decoded from its start to its end. Written as WAV, AIFF, FLAC, MP3,
/// Ogg Vorbis, Opus or AAC, its title, composer and year in the file's tags.
/// </summary>
internal static class SoundExport
{
    public static readonly SoundFormat[] Formats = Enum.GetValues<SoundFormat>();
    /// <summary>The seconds a song that loops on fades out over, after its length.</summary>
    public const double FadeSeconds = 4;

    public const int Mp3BitRate = 320;

    public static string Extension(SoundFormat format) => format switch
    {
        SoundFormat.Wav => "wav",
        SoundFormat.Aiff => "aiff",
        SoundFormat.Flac => "flac",
        SoundFormat.Mp3 => "mp3",
        SoundFormat.Vorbis => "ogg",
        SoundFormat.Opus => "opus",
        _ => "m4a",
    };

    public static string Name(SoundFormat format) => format switch
    {
        SoundFormat.Wav => "WAV",
        SoundFormat.Aiff => "AIFF",
        SoundFormat.Flac => "FLAC",
        SoundFormat.Mp3 => "MP3",
        SoundFormat.Vorbis => "Ogg Vorbis",
        SoundFormat.Opus => "Opus",
        _ => "AAC (M4A)",
    };

    /// <summary>The format a recording is already in, by what its file starts with - an .ogg is
    /// Vorbis, which is all the app plays of Ogg - so the menu need not offer it again; null for one
    /// it cannot tell.</summary>
    public static SoundFormat? FormatOf(string recording)
    {
        try
        {
            using var stream = new FileStream(recording, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
            Span<byte> head = stackalloc byte[12];
            head = head[..stream.Read(head)];
            if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8))
                return SoundFormat.Wav;
            if (head.Length >= 4 && head[..4].SequenceEqual("fLaC"u8))
                return SoundFormat.Flac;
            if (head.Length >= 4 && head[..4].SequenceEqual("OggS"u8))
                return SoundFormat.Vorbis;
            if ((head.Length >= 8 && head[4..8].SequenceEqual("ftyp"u8)) || (head.Length >= 2 && head[0] == 0xFF && (head[1] & 0xF6) == 0xF0))
                return SoundFormat.Aac;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return Path.GetExtension(recording).ToLowerInvariant() switch
        {
            ".flac" => SoundFormat.Flac,
            ".mp3" => SoundFormat.Mp3,
            _ => null,
        };
    }

    /// <summary>What a file of the song is called by default: the tune's name, and its song when it
    /// has several.</summary>
    public static string FileName(SidFile file, int song)
    {
        string name = string.Concat(file.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (name.Length == 0)
            name = "Tune";
        return file.Songs > 1 ? $"{name} - song {song}" : name;
    }

    /// <summary>What a file of a module is called by default: its title, or else its file's name.</summary>
    public static string FileName(ITrackerModule module, string path)
    {
        string title = string.IsNullOrWhiteSpace(module.Title) ? Path.GetFileNameWithoutExtension(path) : module.Title;
        string name = string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        return name.Length == 0 ? "Module" : name;
    }

    /// <summary>A module's samples, 16-bit stereo - left and right in turn - at
    /// <see cref="ModuleRate"/>, as loud as it plays in the window; <paramref name="progress"/> told
    /// how far, 0-1, as it goes.</summary>
    public static short[] Render(ITrackerModule module, TimeSpan length, bool fadeOut, IReadOnlyList<bool> muted, double stereoWidth,
                                 IProgress<double>? progress = null, CancellationToken cancel = default, double fadeSeconds = FadeSeconds)
    {
        var player = module.CreatePlayer(ModuleRate, stereoWidth);
        for (int channel = 0; channel < muted.Count; channel++)
            player.SetMuted(channel, muted[channel]);

        int rate = ModuleRate;
        int heard = (int)Math.Max(rate, length.TotalSeconds * rate);
        int fade = fadeOut ? (int)(fadeSeconds * rate) : 0;
        var samples = new short[(heard + fade) * 2];
        var left = new float[rate / 10];
        var right = new float[left.Length];
        for (int at = 0; at < heard + fade;)
        {
            cancel.ThrowIfCancellationRequested();
            int count = Math.Min(left.Length, heard + fade - at);
            player.Render(left.AsSpan(0, count), right.AsSpan(0, count));
            for (int i = 0; i < count; i++)
            {
                double gain = 1;
                if (at + i >= heard)
                {
                    double remaining = 1 - ((at + i - heard + 1) / (double)fade);
                    gain = remaining * remaining;
                }
                samples[(at + i) * 2] = (short)Math.Clamp(left[i] * ModuleLoudness * gain, short.MinValue, short.MaxValue);
                samples[((at + i) * 2) + 1] = (short)Math.Clamp(right[i] * ModuleLoudness * gain, short.MinValue, short.MaxValue);
            }
            at += count;
            progress?.Report((double)at / (heard + fade));
        }
        return samples;
    }

    /// <summary>A module's rate: the window's, so the file sounds as it played.</summary>
    public const int ModuleRate = 44100;

    /// <summary>What a module's sound, -1 to 1, is multiplied by into 16 bits: as the window plays it.</summary>
    private const float ModuleLoudness = 30000;

    /// <summary>The song's samples, 16-bit at the engine's rate - mono, or left and right in turn for
    /// a tune whose SIDs are heard apart (<see cref="Channels"/>); <paramref name="progress"/> told
    /// how far, 0-1, as it goes.</summary>
    public static short[] Render(SidFile file, int song, TimeSpan length, bool fadeOut, IReadOnlyList<bool> muted,
                                 IProgress<double>? progress = null, CancellationToken cancel = default,
                                 MagSid.Sid.ChipModel? model = null, double fadeSeconds = FadeSeconds)
    {
        var engine = new C64PlaybackEngine(file, song, model);
        for (int voice = 0; voice < muted.Count; voice++)
            engine.SetVoiceMuted(voice, muted[voice]);

        int rate = C64PlaybackEngine.SampleRate;
        int channels = engine.WaveFormat.Channels;
        int heard = (int)Math.Max(rate, length.TotalSeconds * rate);
        int fade = fadeOut ? (int)(fadeSeconds * rate) : 0;
        var samples = new short[(heard + fade) * channels];
        var buffer = new byte[rate / 10 * 2 * channels];
        for (int at = 0; at < samples.Length;)
        {
            cancel.ThrowIfCancellationRequested();
            int count = Math.Min(buffer.Length / 2, samples.Length - at);
            engine.Read(buffer, 0, count * 2);
            MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, count * 2)).CopyTo(samples.AsSpan(at));
            at += count;
            progress?.Report((double)at / samples.Length);
        }

        // A fade as the ear hears one: down the square of a falling line.
        for (int i = 0; i < fade; i++)
        {
            double left = 1 - ((i + 1) / (double)fade);
            for (int c = 0; c < channels; c++)
                samples[((heard + i) * channels) + c] = (short)(samples[((heard + i) * channels) + c] * left * left);
        }
        return samples;
    }

    /// <summary>A recording's samples, 16-bit with its channels in turn - more than two mixed down
    /// to two, as every format here takes - at its own rate; <paramref name="progress"/> told how
    /// far, 0-1, as it goes.</summary>
    public static (short[] Samples, int Rate, int Channels) Render(string recording, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        using var decoder = AudioFile.Open(recording);
        int from = Math.Max(1, decoder.Channels), to = Math.Min(2, from);
        long expected = decoder.Duration is { } duration ? (long)(duration.TotalSeconds * decoder.SampleRate) : 0;
        var samples = new List<short>(expected > 0 && expected < int.MaxValue / 2 ? (int)(expected * to) : 1 << 20);
        var buffer = new float[8192 - (8192 % from)];
        long frames = 0;
        for (int got; (got = decoder.Read(buffer)) > 0;)
        {
            cancel.ThrowIfCancellationRequested();
            for (int at = 0; at + from <= got; at += from)
            {
                for (int c = 0; c < to; c++)
                {
                    float sum = buffer[at + c];
                    // A third channel and on - centre, surround - heard in both of the two.
                    for (int more = 2; more < from; more++)
                        sum += buffer[at + more] * 0.5f;
                    if (from > 2)
                        sum /= 1 + ((from - 2) * 0.5f);
                    // As the decoders read 16 bits, a 32768th a step: a 16-bit recording comes back as it was.
                    samples.Add((short)Math.Clamp(MathF.Round(sum * 32768), short.MinValue, short.MaxValue));
                }
            }
            frames += got / from;
            if (expected > 0)
                progress?.Report(Math.Min(1, (double)frames / expected));
        }
        return (samples.ToArray(), decoder.SampleRate, to);
    }

    /// <summary>A recording's samples from <see cref="Render(string, IProgress{double}?, CancellationToken)"/>,
    /// its own tags as the file's - or its name as its title.</summary>
    public static void Write(Stream output, SoundFormat format, ReadOnlySpan<short> samples, int rate, int channels, string recording)
    {
        var read = AudioFile.ReadTags(recording);
        var tags = new List<Tag>();
        void Add(string vorbis, string id3, string riff, string mp4, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                tags.Add(new Tag(vorbis, id3, riff, mp4, value.Trim()));
        }
        Add("TITLE", "TIT2", "INAM", "\u00A9nam", string.IsNullOrWhiteSpace(read.Title) ? Path.GetFileNameWithoutExtension(recording) : read.Title);
        Add("ARTIST", "TPE1", "IART", "\u00A9ART", read.Artist);
        Add("ALBUM", "TALB", "IPRD", "\u00A9alb", read.Album);
        Add("DATE", "TYER", "ICRD", "\u00A9day", read.Year);
        Add("ENCODER", "TSSE", "ISFT", "\u00A9too", UpdateCheck.Product);
        Write(output, format, samples, rate, channels, tags);
    }

    /// <summary>The channels a tune's sound is rendered in: two for a v5 tune whose SIDs are heard apart.</summary>
    public static int Channels(SidFile file) => file.IsStereo ? 2 : 1;

    public static void Write(Stream output, SoundFormat format, ReadOnlySpan<short> samples, SidFile file, int song) =>
        Write(output, format, samples, C64PlaybackEngine.SampleRate, Channels(file), Tags(file, song));

    /// <summary>A module's stereo samples from <see cref="Render(ITrackerModule, TimeSpan, bool, IReadOnlyList{bool}, double, IProgress{double}?, CancellationToken)"/>,
    /// its title as the file's.</summary>
    public static void Write(Stream output, SoundFormat format, ReadOnlySpan<short> samples, ITrackerModule module, string path)
    {
        var tags = new List<Tag>();
        string title = string.IsNullOrWhiteSpace(module.Title) ? Path.GetFileNameWithoutExtension(path) : module.Title.Trim();
        tags.Add(new Tag("TITLE", "TIT2", "INAM", "\u00A9nam", title));
        tags.Add(new Tag("ENCODER", "TSSE", "ISFT", "\u00A9too", UpdateCheck.Product));
        Write(output, format, samples, ModuleRate, 2, tags);
    }

    private static void Write(Stream output, SoundFormat format, ReadOnlySpan<short> samples, int rate, int channels, List<Tag> tags)
    {
        // The lossy formats at the rates they take: an MP3 at 32, 44.1 or 48 kHz, AAC here at 44.1 or
        // 48, Opus at 48 only. Any other is resampled to the nearest of them above or at it.
        int wanted = format switch
        {
            SoundFormat.Mp3 when rate is not (32000 or 44100 or 48000) => rate % 11025 == 0 && rate <= 44100 ? 44100 : 48000,
            SoundFormat.Aac when !AacEncoder.Takes(rate) => rate % 11025 == 0 && rate <= 44100 ? 44100 : 48000,
            SoundFormat.Opus => OggWriters.OpusRate,
            _ => rate,
        };
        short[]? resampled = wanted != rate ? Resample(samples, rate, wanted, channels) : null;
        var sound = resampled is null ? samples : resampled;
        var vorbisTags = tags.Select(t => (t.Vorbis, t.Value)).ToList();
        switch (format)
        {
            case SoundFormat.Wav:
                WriteWav(output, sound, rate, channels, tags);
                break;
            case SoundFormat.Aiff:
                WriteAiff(output, sound, rate, channels, tags);
                break;
            case SoundFormat.Flac:
                FlacEncoder.Write(output, sound, rate, vorbisTags, channels);
                break;
            case SoundFormat.Mp3:
                WriteMp3(output, sound, wanted, channels, tags);
                break;
            case SoundFormat.Vorbis:
                OggWriters.WriteVorbis(output, sound, rate, channels, vorbisTags);
                break;
            case SoundFormat.Opus:
                OggWriters.WriteOpus(output, sound, channels, rate, vorbisTags);
                break;
            default:
                AacEncoder.WriteM4a(output, sound, wanted, channels, [.. tags.Select(t => (t.Mp4, t.Value))]);
                break;
        }
    }

    /// <summary>The samples at another rate, through the windowed sinc the recordings play through.</summary>
    private static short[] Resample(ReadOnlySpan<short> samples, int from, int to, int channels)
    {
        var resampler = new Resampler(from, to, channels);
        var result = new List<short>((int)((long)samples.Length * to / from) + 64);
        var piece = new float[8192 * channels];
        var output = new float[16384 * channels];
        void Keep(int count)
        {
            for (int i = 0; i < count; i++)
                result.Add((short)Math.Clamp(MathF.Round(output[i] * 32768), short.MinValue, short.MaxValue));
        }
        for (int at = 0; at < samples.Length; at += piece.Length)
        {
            int count = Math.Min(piece.Length, samples.Length - at);
            for (int i = 0; i < count; i++)
                piece[i] = samples[at + i] / 32768f;
            Keep(resampler.Process(piece.AsSpan(0, count), ref output));
        }
        Keep(resampler.Flush(ref output));
        // As long as the sound was, not the filter's tail after it.
        long frames = (long)(samples.Length / channels) * to / from;
        int length = (int)Math.Min(result.Count, frames * channels);
        return result.GetRange(0, length).ToArray();
    }

    /// <summary>A tag as each format names it: a Vorbis comment, an ID3 frame, a RIFF INFO chunk, an
    /// iTunes atom; AIFF's text chunks are made from the Vorbis names.</summary>
    private sealed record Tag(string Vorbis, string Id3, string Riff, string Mp4, string Value);

    private static List<Tag> Tags(SidFile file, int song)
    {
        var tags = new List<Tag>();
        void Add(string vorbis, string id3, string riff, string mp4, string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                tags.Add(new Tag(vorbis, id3, riff, mp4, value.Trim()));
        }
        Add("TITLE", "TIT2", "INAM", "\u00A9nam", file.Songs > 1 ? $"{file.Name} (song {song})" : file.Name);
        Add("ARTIST", "TPE1", "IART", "\u00A9ART", file.Author);
        Add("COPYRIGHT", "TCOP", "ICOP", "cprt", file.Released);
        string year = new(file.Released.TakeWhile(char.IsDigit).ToArray());
        if (year.Length == 4)
            Add("DATE", "TYER", "ICRD", "\u00A9day", year);
        Add("ENCODER", "TSSE", "ISFT", "\u00A9too", UpdateCheck.Product);
        return tags;
    }

    private static void WriteWav(Stream output, ReadOnlySpan<short> samples, int rate, int channels, List<Tag> tags)
    {
        var info = new MemoryStream();
        info.Write("INFO"u8);
        foreach (var tag in tags)
        {
            var text = Encoding.Latin1.GetBytes(tag.Value + "\0");
            info.Write(Encoding.ASCII.GetBytes(tag.Riff));
            info.Write(BitConverter.GetBytes(text.Length));
            info.Write(text);
            if (text.Length % 2 != 0)
                info.WriteByte(0);
        }

        int data = samples.Length * 2;
        var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(4 + (8 + 16) + (8 + (int)info.Length) + (8 + data));
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(rate);
        writer.Write(rate * 2 * channels);
        writer.Write((short)(2 * channels));
        writer.Write((short)16);
        writer.Write("LIST"u8);
        writer.Write((int)info.Length);
        writer.Write(info.ToArray());
        writer.Write("data"u8);
        writer.Write(data);
        writer.Flush();
        output.Write(MemoryMarshal.AsBytes(samples));
    }

    /// <summary>AIFF: big-endian samples, the rate as an 80-bit float, and the title, author and
    /// copyright in text chunks of their own.</summary>
    private static void WriteAiff(Stream output, ReadOnlySpan<short> samples, int rate, int channels, List<Tag> tags)
    {
        var text = new MemoryStream();
        foreach (var tag in tags)
        {
            string? id = tag.Vorbis switch
            {
                "TITLE" => "NAME",
                "ARTIST" => "AUTH",
                "COPYRIGHT" => "(c) ",
                "ENCODER" => "ANNO",
                _ => null,
            };
            if (id is null)
                continue;
            var bytes = Encoding.Latin1.GetBytes(tag.Value);
            text.Write(Encoding.ASCII.GetBytes(id));
            text.Write(BigEndian(bytes.Length));
            text.Write(bytes);
            if (bytes.Length % 2 != 0)
                text.WriteByte(0);
        }

        int frames = samples.Length / channels;
        long data = (long)samples.Length * 2;
        output.Write("FORM"u8);
        output.Write(BigEndian((int)(4 + (8 + 18) + text.Length + (8 + 8 + data))));
        output.Write("AIFF"u8);
        output.Write("COMM"u8);
        output.Write(BigEndian(18));
        output.Write([(byte)(channels >> 8), (byte)channels]);
        output.Write(BigEndian(frames));
        output.Write([0, 16]);
        // The rate as an IEEE 754 extended float: a whole number, its top bit the integer one.
        int exponent = 31 - int.LeadingZeroCount(rate);
        Span<byte> extended = stackalloc byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(extended, (ushort)(16383 + exponent));
        BinaryPrimitives.WriteUInt64BigEndian(extended[2..], (ulong)rate << (63 - exponent));
        output.Write(extended);
        text.Position = 0;
        text.CopyTo(output);
        output.Write("SSND"u8);
        output.Write(BigEndian((int)(8 + data)));
        output.Write(new byte[8]);
        var block = new byte[65536];
        for (int at = 0; at < samples.Length;)
        {
            int count = Math.Min(block.Length / 2, samples.Length - at);
            for (int i = 0; i < count; i++)
                BinaryPrimitives.WriteInt16BigEndian(block.AsSpan(i * 2), samples[at + i]);
            output.Write(block, 0, count * 2);
            at += count;
        }
    }

    private static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static void WriteMp3(Stream output, ReadOnlySpan<short> samples, int rate, int channels, List<Tag> tags)
    {
        // An ID3v2.3 tag first, its text in UTF-16 with a byte order mark.
        var frames = new MemoryStream();
        foreach (var tag in tags)
        {
            var text = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(tag.Value)).ToArray();
            frames.Write(Encoding.ASCII.GetBytes(tag.Id3));
            int size = text.Length + 1;
            frames.Write([(byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size, 0, 0, 1]);
            frames.Write(text);
        }
        int length = (int)frames.Length;
        output.Write("ID3"u8);
        output.Write([3, 0, 0, (byte)((length >> 21) & 0x7F), (byte)((length >> 14) & 0x7F), (byte)((length >> 7) & 0x7F), (byte)(length & 0x7F)]);
        frames.Position = 0;
        frames.CopyTo(output);

        // Its frames, and one of silence more: the filter bank and MDCT hold back the last of the sound.
        Mp3Encoder.EncodeAll(output, samples, rate, Mp3BitRate, channels);
    }
}
