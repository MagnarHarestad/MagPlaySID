using System.Buffers.Binary;
using Concentus.Enums;
using Concentus.Structs;
using OggVorbisEncoder;

namespace MagPlaySid.Export;

/// <summary>
/// Sound written as Ogg Vorbis, by OggVorbisEncoder - a C# port of libvorbis's encoder - and as Opus
/// in Ogg, by Concentus - a C# port of libopus - in the Ogg pages OggVorbisEncoder makes. Both take
/// the samples as they are, 16-bit with the channels in turn; Opus only at 48 kHz, which the caller
/// resamples to.
/// </summary>
internal static class OggWriters
{
    /// <summary>Vorbis's quality, 0 to 1: 0.6 is about 190 kbit/s for stereo music, as near to the
    /// source as the ear tells. Mono takes 0.5, about 100 kbit/s: OggVorbisEncoder's mono settings
    /// above it come out four decibels too quiet and full of noise, and at 0.9 fail.</summary>
    private const float VorbisQuality = 0.6f, VorbisMonoQuality = 0.5f;


    /// <summary>Opus's bit rate for each channel: 96 kbit/s, as near to the source as the ear tells.</summary>
    private const int OpusBitRatePerChannel = 96_000;

    public const int OpusRate = 48000;

    /// <summary>Opus's frames: 20 ms at 48 kHz, its usual and best for music.</summary>
    private const int OpusFrame = 960;

    public static void WriteVorbis(Stream output, ReadOnlySpan<short> samples, int rate, int channels,
                                   IReadOnlyList<(string Key, string Value)> tags, CancellationToken cancel = default)
    {
        var info = VorbisInfo.InitVariableBitRate(channels, rate, channels == 1 ? VorbisMonoQuality : VorbisQuality);
        var ogg = new OggStream(Random.Shared.Next());
        // OggVorbisEncoder writes each character as one byte, but the format's texts are UTF-8: so it is
        // given the bytes of the UTF-8, a character for each.
        var comments = new Comments();
        foreach (var (key, value) in tags)
            comments.AddTag(key, System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes(value)));
        ogg.PacketIn(HeaderPacketBuilder.BuildInfoPacket(info));
        ogg.PacketIn(HeaderPacketBuilder.BuildCommentsPacket(comments));
        ogg.PacketIn(HeaderPacketBuilder.BuildBooksPacket(info));
        // The headers on pages of their own, as the format asks, before the first sound.
        Pages(ogg, output, force: true);

        var state = ProcessingState.Create(info);
        // OggVorbisEncoder leaves out half a long block at the start - 1024 samples at 44.1 kHz, 512
        // at 22.05: given as silence before the sound, all of the sound is kept.
        int lost = info.CodecSetup.BlockSizes[1] / 2;
        const int Block = 1024;
        var buffer = new float[channels][];
        for (int c = 0; c < channels; c++)
            buffer[c] = new float[Block];
        int length = samples.Length / channels;
        for (int at = -lost; at < length; at += Block)
        {
            cancel.ThrowIfCancellationRequested();
            int count = Math.Min(Block, length - at);
            for (int i = 0; i < count; i++)
            {
                for (int c = 0; c < channels; c++)
                    buffer[c][i] = at + i < 0 ? 0 : samples[((at + i) * channels) + c] / 32768f;
            }
            state.WriteData(buffer, count, 0);
            Packets(state, ogg, output);
        }
        state.WriteEndOfStream();
        Packets(state, ogg, output);
        Pages(ogg, output, force: true);
    }

    private static void Packets(ProcessingState state, OggStream ogg, Stream output)
    {
        while (!ogg.Finished && state.PacketOut(out var packet))
        {
            ogg.PacketIn(packet);
            Pages(ogg, output, force: false);
        }
    }

    private static void Pages(OggStream ogg, Stream output, bool force)
    {
        while (ogg.PageOut(out var page, force))
        {
            output.Write(page.Header);
            output.Write(page.Body);
        }
    }

    /// <summary>The samples, at 48 kHz, as Opus in Ogg: its head - the channels, and how much of the
    /// start is the encoder's delay, to leave out - its tags, then a packet of 20 ms at a time, the
    /// last one's position saying where the sound ends.</summary>
    public static void WriteOpus(Stream output, ReadOnlySpan<short> samples, int channels, int sourceRate,
                                 IReadOnlyList<(string Key, string Value)> tags, CancellationToken cancel = default)
    {
        // Concentus's own C# encoder, not the native libopus its factory would look for: the same
        // file on every computer, and nothing more to ship.
#pragma warning disable CS0618
        var encoder = new OpusEncoder(OpusRate, channels, OpusApplication.OPUS_APPLICATION_AUDIO)
#pragma warning restore CS0618
        {
            Bitrate = OpusBitRatePerChannel * channels,
            Complexity = 10,
            SignalType = OpusSignal.OPUS_SIGNAL_MUSIC,
            UseVBR = true,
        };
        int skip = encoder.Lookahead;
        var ogg = new OggStream(Random.Shared.Next());
        int number = 0;

        var head = new byte[19];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;
        head[9] = (byte)channels;
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10), (ushort)skip);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), (uint)sourceRate);
        ogg.PacketIn(new OggPacket(head, false, 0, number++));
        Pages(ogg, output, force: true);

        var comments = new MemoryStream();
        void Text(string text)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            comments.Write(BitConverter.GetBytes(bytes.Length));
            comments.Write(bytes);
        }
        comments.Write("OpusTags"u8);
        Text($"{UpdateCheck.Product} with Concentus");
        comments.Write(BitConverter.GetBytes(tags.Count));
        foreach (var (key, value) in tags)
            Text($"{key}={value}");
        ogg.PacketIn(new OggPacket(comments.ToArray(), false, 0, number++));
        Pages(ogg, output, force: true);

        // The sound from its start - the player leaves out the delay the head gives - padded with
        // silence to whole frames.
        int length = samples.Length / channels;
        int packets = (length + skip + OpusFrame - 1) / OpusFrame;
        var frame = new short[OpusFrame * channels];
        var packet = new byte[4000];
        for (int p = 0; p < packets; p++)
        {
            cancel.ThrowIfCancellationRequested();
            int first = p * OpusFrame;
            int count = Math.Clamp(length - first, 0, OpusFrame);
            Array.Clear(frame);
            if (count > 0)
                samples.Slice(first * channels, count * channels).CopyTo(frame);
            int size = encoder.Encode(frame.AsSpan(), OpusFrame, packet.AsSpan(), packet.Length);
            bool last = p == packets - 1;
            int position = last ? skip + length : (p + 1) * OpusFrame;
            ogg.PacketIn(new OggPacket(packet.AsSpan(0, size).ToArray(), last, position, number++));
            Pages(ogg, output, force: false);
        }
        Pages(ogg, output, force: true);
    }
}
