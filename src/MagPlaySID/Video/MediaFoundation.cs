using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SkiaSharp;

namespace MagPlaySid.Video;

/// <summary>
/// Films read by Windows itself, through Media Foundation - the engine Windows' own Films &amp; TV
/// app plays with: MP4, MOV, MKV, WebM, AVI, WMV and MPEG transport streams, with the decoders
/// Windows has for H.264, MPEG-4, VP9, WMV, AAC, MP3, AC-3 and more - and HEVC or AV1 too when
/// their extensions from the Microsoft Store are there. Nothing is downloaded for it.
/// <para>
/// Each part of a film is read by a source reader of its own - the sound by one, the picture by
/// another - so neither waits for the other: the picture is read ahead only as far as it will be
/// shown, the sound as far as the player reads it.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class MediaFoundationFilm : FilmFile
{
    private readonly string _path;

    private MediaFoundationFilm(string path) => _path = path;

    /// <summary>The film at <paramref name="path"/> looked at by Windows: null when Windows cannot
    /// read it at all; an <see cref="InvalidDataException"/> saying so when it reads it but cannot
    /// decode its picture.</summary>
    public static MediaFoundationFilm? TryOpen(string path)
    {
        Mf.Start();
        var film = new MediaFoundationFilm(path);
        // Read on a thread of its own: Windows' readers are made and used away from the window's thread.
        try
        {
            return Task.Run(() => film.Look()).GetAwaiter().GetResult() ? film : null;
        }
        catch (COMException ex)
        {
            throw new InvalidDataException($"Windows cannot read this film: {Mf.Why(ex)}", ex);
        }
    }

    private bool Look()
    {
        Mf.IMFSourceReader reader;
        try
        {
            reader = Mf.CreateReader(_path, video: false);
        }
        catch (COMException)
        {
            return false;
        }
        try
        {
            var sound = new List<Soundtrack>();
            string? picture = null, soundName = null;
            int languages = 0;
            for (uint i = 0; ; i++)
            {
                Mf.IMFMediaType native;
                try
                {
                    native = reader.GetNativeMediaType(i, 0);
                }
                catch (COMException)
                {
                    break;
                }
                try
                {
                    var major = native.GetGUID(Mf.MajorType);
                    var subtype = native.GetGUID(Mf.Subtype);
                    if (major == Mf.Video && picture is null)
                    {
                        _pictureStream = i;
                        ulong size = native.GetUINT64(Mf.FrameSize);
                        (Width, Height) = ((int)(size >> 32), (int)(size & 0xFFFFFFFF));
                        picture = $"{Mf.CodecName(subtype)} {Width}×{Height}";
                        if (Mf.TryUInt64(native, Mf.FrameRate, out ulong rate) && (rate & 0xFFFFFFFF) > 0)
                            picture += string.Create(System.Globalization.CultureInfo.InvariantCulture, $" · {(rate >> 32) / (double)(rate & 0xFFFFFFFF):0.##} fps");
                        if (Mf.TryUInt64(native, Mf.PixelAspectRatio, out ulong aspect) && (aspect & 0xFFFFFFFF) > 0 && aspect >> 32 > 0)
                            PixelAspect = (aspect >> 32) / (double)(aspect & 0xFFFFFFFF);
                    }
                    else if (major == Mf.Audio)
                    {
                        languages++;
                        int rate = Mf.TryUInt32(native, Mf.AudioSamplesPerSecond, out uint r) ? (int)r : 48000;
                        string? language = Mf.StreamLanguage(reader, i);
                        string name = $"Track {sound.Count + 1}";
                        if (Languages.Name(language) is { } spoken)
                            name += $" - {spoken}";
                        sound.Add(new Soundtrack((int)i, name, rate));
                        soundName ??= Mf.CodecName(subtype);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(native);
                }
            }
            if (picture is null && sound.Count == 0)
                return false;
            Soundtracks = sound;
            HasPicture = picture is not null;
            Duration = Mf.Duration(reader);
            var parts = new List<string> { "Film" };
            if (picture is not null)
                parts.Add(picture);
            if (soundName is not null)
                parts.Add($"{soundName} sound");
            if (languages > 1)
                parts.Add($"{languages} soundtracks");
            Description = string.Join(" · ", parts);
            (_pictureShift, _soundShift) = FilmTiming.For(_path);
        }
        finally
        {
            Marshal.ReleaseComObject(reader);
        }
        // The picture tried once: a film Windows reads but has no decoder for - HEVC without its
        // extension - is said so now, not found out when it is played.
        if (HasPicture)
        {
            var picture = new Picture(this, TimeSpan.Zero, probe: true);
            // Its first frame decoded too: some decoders take the picture and then give nothing. Windows
            // can take seconds over the first frame it decodes after a while; a frame that is only slow
            // is let through, and the reader let go of once it comes.
            var first = Task.Run(() => picture.Next(out _));
            try
            {
                if (!first.Wait(TimeSpan.FromSeconds(4)))
                {
                    first.ContinueWith(done =>
                    {
                        picture.Dispose();
                        if (done.IsCompletedSuccessfully)
                            done.Result?.Dispose();
                    }, TaskScheduler.Default);
                    return true;
                }
            }
            catch (AggregateException ex) when (ex.InnerException is InvalidDataException or COMException)
            {
                picture.Dispose();
                throw new InvalidDataException(ex.InnerException.Message, ex.InnerException);
            }
            picture.Dispose();
            using var image = first.GetAwaiter().GetResult()
                ?? throw new InvalidDataException($"Windows has no decoder for this film's picture ({Description.Split(" · ").ElementAtOrDefault(1)?.Split(' ')[0]})");
        }
        return true;
    }

    private uint _pictureStream;

    // What Windows' moments are off by, put right as they are read: see FilmTiming.
    private TimeSpan _pictureShift;
    private IReadOnlyList<TimeSpan> _soundShift = [];

    public override FilmSound OpenSound(int track, TimeSpan start)
    {
        int index = Soundtracks.ToList().FindIndex(t => t.Id == track);
        var shift = index >= 0 && index < _soundShift.Count ? _soundShift[index] : TimeSpan.Zero;
        return new Sound(this, track, start, shift);
    }

    public override FilmPicture OpenPicture(TimeSpan start) => new Picture(this, start, probe: false);

    /// <summary>A soundtrack as stereo, at its own rate.</summary>
    private sealed class Sound : FilmSound
    {
        private readonly Mf.IMFSourceReader _reader;
        private readonly uint _stream;
        private readonly int _channels;
        private float[] _stereo = [];

        private readonly TimeSpan _shift;

        public Sound(MediaFoundationFilm film, int track, TimeSpan start, TimeSpan shift)
        {
            _shift = shift;
            _stream = (uint)track;
            _reader = Mf.CreateReader(film._path, video: false);
            _reader.SetStreamSelection(Mf.AllStreams, false);
            _reader.SetStreamSelection(_stream, true);
            // Two channels asked of the decoder - Windows' own mix of a film's 5.1 - and its own
            // channels taken, and mixed here, when it will not.
            if (!Mf.TrySetAudio(_reader, _stream, 2) && !Mf.TrySetAudio(_reader, _stream, 0))
                throw new InvalidDataException("Windows has no decoder for this film's sound");
            var current = _reader.GetCurrentMediaType(_stream);
            try
            {
                Rate = (int)current.GetUINT32(Mf.AudioSamplesPerSecond);
                _channels = (int)current.GetUINT32(Mf.AudioNumChannels);
            }
            finally
            {
                Marshal.ReleaseComObject(current);
            }
            if (start > TimeSpan.Zero)
                Mf.Seek(_reader, start - shift);
        }

        public override bool Next(out float[] stereo, out int frames, out TimeSpan? time)
        {
            while (true)
            {
                var sample = Mf.Read(_reader, _stream, out uint flags, out long stamp);
                if (sample is null)
                {
                    if ((flags & (Mf.EndOfStream | Mf.Error)) != 0)
                    {
                        (stereo, frames, time) = ([], 0, null);
                        return false;
                    }
                    continue;
                }
                try
                {
                    var buffer = sample.ConvertToContiguousBuffer();
                    try
                    {
                        buffer.Lock(out IntPtr data, out _, out int length);
                        try
                        {
                            int count = length / 4 / _channels;
                            if (_stereo.Length < count * 2)
                                _stereo = new float[count * 2];
                            Mixdown.ToStereo(data, count, _channels, _stereo);
                            (stereo, frames, time) = (_stereo, count, TimeSpan.FromTicks(stamp) + _shift);
                            return true;
                        }
                        finally
                        {
                            buffer.Unlock();
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(buffer);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(sample);
                }
            }
        }

        public override void Dispose() => Marshal.ReleaseComObject(_reader);
    }

    /// <summary>
    /// The picture, frame by frame. Asked of the decoder as it makes it - NV12, brightness and
    /// colour apart - and turned into colours here, on every core: Windows' own converter takes
    /// fourteen times as long. A decoder that will not give NV12 - ten-bit HEVC - is asked for
    /// colours from Windows' converter instead.
    /// </summary>
    private sealed class Picture : FilmPicture
    {
        private static readonly Guid Nv12 = new("3231564E-0000-0010-8000-00AA00389B71");

        private readonly Mf.IMFSourceReader _reader;
        private readonly uint _stream;
        private readonly bool _yuv;
        private readonly int _width, _height, _frameHeight, _stride, _left, _top;
        private readonly bool _hd;
        private readonly TimeSpan _shift;
        private byte[] _planes = [], _colours = [];

        public Picture(MediaFoundationFilm film, TimeSpan start, bool probe)
        {
            _stream = film._pictureStream;
            _shift = film._pictureShift;
            (_reader, _yuv) = Open(film);
            try
            {
                var current = _reader.GetCurrentMediaType(_stream);
                try
                {
                    ulong size = current.GetUINT64(Mf.FrameSize);
                    (_width, _frameHeight) = ((int)(size >> 32), (int)(size & 0xFFFFFFFF));
                    _height = _frameHeight;
                    _stride = Mf.TryUInt32(current, Mf.DefaultStride, out uint stride) ? (int)stride : _width * (_yuv ? 1 : 4);
                    // The part of the frame to show: a 1080-line picture is decoded as 1088.
                    if (Mf.Aperture(current) is { } shown && shown.Width > 0 && shown.Height > 0 && shown.Right <= _width && shown.Bottom <= _frameHeight)
                        (_left, _top, _width, _height) = (shown.X, shown.Y, shown.Width, shown.Height);
                }
                finally
                {
                    Marshal.ReleaseComObject(current);
                }
                _hd = _height > 576;
                if (start > TimeSpan.Zero && !probe)
                    Mf.Seek(_reader, start - _shift);
            }
            catch
            {
                Marshal.ReleaseComObject(_reader);
                throw;
            }
        }

        private static (Mf.IMFSourceReader Reader, bool Yuv) Open(MediaFoundationFilm film)
        {
            COMException? why = null;
            foreach (bool yuv in new[] { true, false })
            {
                var reader = Mf.CreateReader(film._path, video: !yuv);
                try
                {
                    reader.SetStreamSelection(Mf.AllStreams, false);
                    reader.SetStreamSelection(film._pictureStream, true);
                    var type = Mf.CreateMediaType();
                    try
                    {
                        type.SetGUID(Mf.MajorType, Mf.Video);
                        type.SetGUID(Mf.Subtype, yuv ? Nv12 : Mf.Rgb32);
                        reader.SetCurrentMediaType(film._pictureStream, IntPtr.Zero, type);
                        return (reader, yuv);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(type);
                    }
                }
                catch (COMException ex)
                {
                    why = ex;
                    Marshal.ReleaseComObject(reader);
                }
            }
            string codec = film.Description.Split(" · ").ElementAtOrDefault(1)?.Split(' ')[0] ?? "";
            throw new InvalidDataException($"Windows has no decoder for this film's picture ({codec}): {Mf.Why(why!)}");
        }

        public override SKImage? Next(out TimeSpan time)
        {
            while (true)
            {
                var sample = Mf.Read(_reader, _stream, out uint flags, out long stamp);
                if (sample is null)
                {
                    time = default;
                    if ((flags & Mf.Error) != 0)
                        throw new InvalidDataException("Windows could not decode the film's picture");
                    if ((flags & Mf.EndOfStream) != 0)
                        return null;
                    continue;
                }
                try
                {
                    time = TimeSpan.FromTicks(stamp) + _shift;
                    return Copy(sample);
                }
                finally
                {
                    Marshal.ReleaseComObject(sample);
                }
            }
        }

        private SKImage? Copy(Mf.IMFSample sample)
        {
            var buffer = sample.ConvertToContiguousBuffer();
            try
            {
                // A buffer that knows its own rows says where the top one is and how far apart they
                // are - upwards, for a picture stored from the bottom.
                IntPtr top;
                int pitch;
                bool twoD = buffer is Mf.IMF2DBuffer;
                if (buffer is Mf.IMF2DBuffer rows)
                    rows.Lock2D(out top, out pitch);
                else
                {
                    buffer.Lock(out IntPtr data, out _, out _);
                    (top, pitch) = _stride < 0 ? (data + ((_frameHeight - 1) * -_stride), _stride) : (data, _stride);
                }
                try
                {
                    return _yuv ? FromNv12(top, pitch) : FromRgb(top, pitch);
                }
                finally
                {
                    if (twoD)
                        ((Mf.IMF2DBuffer)buffer).Unlock2D();
                    else
                        buffer.Unlock();
                }
            }
            finally
            {
                Marshal.ReleaseComObject(buffer);
            }
        }

        private SKImage? FromNv12(IntPtr top, int pitch)
        {
            // Brightness for every pixel, then colour for each two by two, the colour rows below
            // the brightness rows of the whole decoded frame.
            int yBytes = pitch * _frameHeight, all = yBytes + (pitch * ((_frameHeight + 1) / 2));
            if (_planes.Length < all)
                _planes = new byte[all];
            Marshal.Copy(top, _planes, 0, all);
            int row = _width * 4;
            if (_colours.Length < row * _height)
                _colours = new byte[row * _height];
            Yuv.Nv12ToBgra(_planes, pitch, yBytes, _left, _top, _width, _height, _colours, _hd);
            return Pixels(row);
        }

        private SKImage? FromRgb(IntPtr top, int pitch)
        {
            int row = _width * 4;
            if (_colours.Length < row * _height)
                _colours = new byte[row * _height];
            for (int y = 0; y < _height; y++)
                Marshal.Copy(top + ((y + _top) * pitch) + (_left * 4), _colours, y * row, row);
            return Pixels(row);
        }

        private SKImage? Pixels(int row)
        {
            var info = new SKImageInfo(_width, _height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            var handle = GCHandle.Alloc(_colours, GCHandleType.Pinned);
            try
            {
                return SKImage.FromPixelCopy(info, handle.AddrOfPinnedObject(), row);
            }
            finally
            {
                handle.Free();
            }
        }

        public override void Dispose() => Marshal.ReleaseComObject(_reader);
    }
}

/// <summary>Brightness and colour (YCbCr) turned into the colours of the screen.</summary>
internal static class Yuv
{
    /// <summary>NV12 to BGRA: BT.709 for a high-definition picture, BT.601 below - in video's own
    /// range, 16 to 235 - the rows shared out among the cores.</summary>
    public static void Nv12ToBgra(byte[] planes, int pitch, int chromaStart, int left, int top, int width, int height, byte[] bgra, bool hd)
    {
        // Fixed point, 2^16 to one: red from V, blue from U, green from both.
        int rv = hd ? 117489 : 104597, gu = hd ? 13975 : 25675, gv = hd ? 34925 : 53279, bu = hd ? 138438 : 132201;
        const int scale = 76309;
        Parallel.For(0, (height + 1) / 2, pair =>
        {
            for (int dy = 0; dy < 2; dy++)
            {
                int y = (pair * 2) + dy;
                if (y >= height)
                    break;
                int luma = ((y + top) * pitch) + left;
                int chroma = chromaStart + (((y + top) / 2) * pitch) + (left & ~1);
                int o = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    int c = chroma + (((x + (left & 1)) / 2) * 2);
                    int u = planes[c] - 128, v = planes[c + 1] - 128;
                    int l = (planes[luma + x] - 16) * scale;
                    bgra[o] = Clamp((l + (bu * u)) >> 16);
                    bgra[o + 1] = Clamp((l - (gu * u) - (gv * v)) >> 16);
                    bgra[o + 2] = Clamp((l + (rv * v)) >> 16);
                    bgra[o + 3] = 255;
                    o += 4;
                }
            }
        });
    }

    private static byte Clamp(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
}

/// <summary>Media Foundation's own declarations, those MagPlaySID uses.</summary>
[SupportedOSPlatform("windows")]
internal static class Mf
{
    public static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid Audio = new("73647561-0000-0010-8000-00AA00389B71");
    public static readonly Guid Video = new("73646976-0000-0010-8000-00AA00389B71");
    public static readonly Guid Float = new("00000003-0000-0010-8000-00AA00389B71");
    public static readonly Guid Rgb32 = new("00000016-0000-0010-8000-00AA00389B71");
    public static readonly Guid AudioNumChannels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    public static readonly Guid AudioSamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    public static readonly Guid AudioBitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    public static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid PixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid VideoProcessing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static readonly Guid DisplayAperture = new("d7388766-18fe-48c6-a177-ee894867c8c4");
    private static readonly Guid PresentationDuration = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
    private static readonly Guid StreamLanguageKey = new("00af2180-bdc2-423c-abca-f503593bc121");

    public const uint AllStreams = 0xFFFFFFFE;
    private const uint MediaSource = 0xFFFFFFFF;
    public const uint Error = 0x1, EndOfStream = 0x2;

    private static readonly object Started = new();
    private static bool _started;

    public static void Start()
    {
        lock (Started)
        {
            if (_started)
                return;
            Check(MFStartup(0x20070, 0));
            _started = true;
        }
    }

    public static IMFSourceReader CreateReader(string path, bool video)
    {
        Check(MFCreateAttributes(out var attributes, 2));
        try
        {
            // The picture turned into colours by Windows' converter, when it is asked for them.
            if (video)
                attributes.SetUINT32(VideoProcessing, 1);
            Check(MFCreateSourceReaderFromURL(Path.GetFullPath(path), attributes, out var reader));
            return reader;
        }
        finally
        {
            Marshal.ReleaseComObject(attributes);
        }
    }

    public static IMFMediaType CreateMediaType()
    {
        Check(MFCreateMediaType(out var type));
        return type;
    }

    /// <summary>Floating-point sound asked of the reader, in <paramref name="channels"/> channels, or
    /// its own number of them for 0: false when it cannot give it.</summary>
    public static bool TrySetAudio(IMFSourceReader reader, uint stream, int channels)
    {
        var type = CreateMediaType();
        try
        {
            type.SetGUID(MajorType, Audio);
            type.SetGUID(Subtype, Float);
            if (channels > 0)
                type.SetUINT32(AudioNumChannels, (uint)channels);
            reader.SetCurrentMediaType(stream, IntPtr.Zero, type);
            return true;
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            Marshal.ReleaseComObject(type);
        }
    }

    public static IMFSample? Read(IMFSourceReader reader, uint stream, out uint flags, out long stamp)
    {
        try
        {
            reader.ReadSample(stream, 0, out _, out flags, out stamp, out var sample);
            return sample;
        }
        catch (COMException ex)
        {
            throw new InvalidDataException($"Windows could not read on in the film: {Why(ex)}", ex);
        }
    }

    public static void Seek(IMFSourceReader reader, TimeSpan to)
    {
        var position = new PropVariant { Type = 20, Value = to.Ticks };
        var format = Guid.Empty;
        reader.SetCurrentPosition(ref format, ref position);
    }

    public static TimeSpan? Duration(IMFSourceReader reader)
    {
        var key = PresentationDuration;
        try
        {
            reader.GetPresentationAttribute(MediaSource, ref key, out var value);
            try
            {
                return value.Type == 21 && value.Value > 0 ? TimeSpan.FromTicks(value.Value) : null;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        catch (COMException)
        {
            return null;
        }
    }

    public static string? StreamLanguage(IMFSourceReader reader, uint stream)
    {
        var key = StreamLanguageKey;
        try
        {
            reader.GetPresentationAttribute(stream, ref key, out var value);
            try
            {
                return value.Type == 31 ? Marshal.PtrToStringUni((IntPtr)value.Value) : null;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>The part of a decoded frame to show, when the type says: x, y, width and height.</summary>
    public static (int X, int Y, int Width, int Height, int Right, int Bottom)? Aperture(IMFMediaType type)
    {
        try
        {
            uint size = type.GetBlobSize(DisplayAperture);
            if (size < 16)
                return null;
            var blob = new byte[size];
            IntPtr memory = Marshal.AllocHGlobal((int)size);
            try
            {
                type.GetBlob(DisplayAperture, memory, size, out _);
                Marshal.Copy(memory, blob, 0, (int)size);
            }
            finally
            {
                Marshal.FreeHGlobal(memory);
            }
            int x = BitConverter.ToInt16(blob, 2), y = BitConverter.ToInt16(blob, 6), w = BitConverter.ToInt32(blob, 8), h = BitConverter.ToInt32(blob, 12);
            return (x, y, w, h, x + w, y + h);
        }
        catch (COMException)
        {
            return null;
        }
    }

    public static bool TryUInt32(IMFMediaType type, Guid key, out uint value)
    {
        try
        {
            value = type.GetUINT32(key);
            return true;
        }
        catch (COMException)
        {
            value = 0;
            return false;
        }
    }

    public static bool TryUInt64(IMFMediaType type, Guid key, out ulong value)
    {
        try
        {
            value = type.GetUINT64(key);
            return true;
        }
        catch (COMException)
        {
            value = 0;
            return false;
        }
    }

    /// <summary>A codec's name from its kind: most are their four characters, "H264", "MP4V".</summary>
    public static string CodecName(Guid subtype)
    {
        var bytes = subtype.ToByteArray();
        uint code = BitConverter.ToUInt32(bytes, 0);
        return code switch
        {
            0x1610 => "AAC",
            0x55 => "MP3",
            0x50 => "MPEG audio",
            0x1 => "PCM",
            0x3 => "PCM",
            0x161 or 0x162 or 0x163 => "WMA",
            0xF1AC => "FLAC",
            0x704F => "Opus",
            0x2000 => "AC-3",
            0x2001 => "DTS",
            0xE06D802C => "AC-3",
            0xA7BFCF72 => "E-AC-3",
            0xE06D8026 => "MPEG-2",
            0xE06D802B => "MPEG audio",
            _ => Printable(bytes) ?? "",
        };
    }

    private static string? Printable(byte[] bytes)
    {
        for (int i = 0; i < 4; i++)
        {
            if (bytes[i] < 0x20 || bytes[i] > 0x7E)
                return null;
        }
        return System.Text.Encoding.ASCII.GetString(bytes, 0, 4).Trim().ToUpperInvariant();
    }

    public static string Why(COMException ex) => (uint)ex.HResult switch
    {
        0xC00D5212 => "no decoder for it is installed",
        0xC00D36B4 => "the format is not one Windows reads",
        0xC00D36C4 => "the file is not one Windows reads",
        _ => $"error 0x{ex.HResult:X8}",
    };

    private static void Check(int result)
    {
        if (result < 0)
            Marshal.ThrowExceptionForHR(result);
    }

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateAttributes(out IMFAttributes attributes, uint size);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMediaType(out IMFMediaType type);

    [DllImport("mfreadwrite.dll", ExactSpelling = true)]
    private static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IMFAttributes attributes, out IMFSourceReader reader);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropVariant value);

    [StructLayout(LayoutKind.Sequential)]
    public struct PropVariant
    {
        public ushort Type;
        private ushort _r1, _r2, _r3;
        public long Value;
        private IntPtr _more;
    }

    // The interfaces below list every method in Windows' own order, as COM calls them by place;
    // those MagPlaySID does not call stand as placeholders.

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFAttributes
    {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare();
        uint GetUINT32(in Guid key);
        ulong GetUINT64(in Guid key);
        void GetDouble();
        Guid GetGUID(in Guid key);
        void GetStringLength(); void GetString(); void GetAllocatedString(); void GetBlobSize(); void GetBlob();
        void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems();
        void SetUINT32(in Guid key, uint value);
        void SetUINT64(in Guid key, ulong value);
        void SetDouble();
        void SetGUID(in Guid key, in Guid value);
        void SetString(); void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore(); void GetCount();
        void GetItemByIndex(); void CopyAllItems();
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFMediaType
    {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare();
        uint GetUINT32(in Guid key);
        ulong GetUINT64(in Guid key);
        void GetDouble();
        Guid GetGUID(in Guid key);
        void GetStringLength(); void GetString(); void GetAllocatedString();
        uint GetBlobSize(in Guid key);
        void GetBlob(in Guid key, IntPtr buffer, uint size, out uint got);
        void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems();
        void SetUINT32(in Guid key, uint value);
        void SetUINT64(in Guid key, ulong value);
        void SetDouble();
        void SetGUID(in Guid key, in Guid value);
        void SetString(); void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore(); void GetCount();
        void GetItemByIndex(); void CopyAllItems();
        void GetMajorType(); void IsCompressedFormat(); void IsEqual(); void GetRepresentation(); void FreeRepresentation();
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFSample
    {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32(); void GetUINT64();
        void GetDouble(); void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString();
        void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem();
        void DeleteAllItems(); void SetUINT32(); void SetUINT64(); void SetDouble(); void SetGUID(); void SetString();
        void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore(); void GetCount(); void GetItemByIndex();
        void CopyAllItems();
        void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime(); void SetSampleTime(); void GetSampleDuration();
        void SetSampleDuration(); void GetBufferCount(); void GetBufferByIndex();
        IMFMediaBuffer ConvertToContiguousBuffer();
        void AddBuffer(); void RemoveBufferByIndex(); void RemoveAllBuffers(); void GetTotalLength(); void CopyToBuffer();
    }

    [ComImport, Guid("045FA593-8799-42b8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFMediaBuffer
    {
        void Lock(out IntPtr data, out int maxLength, out int currentLength);
        void Unlock();
        void GetCurrentLength(); void SetCurrentLength(); void GetMaxLength();
    }

    [ComImport, Guid("7DC9D5F9-9ED9-44ec-9BBF-0600BB589FBB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMF2DBuffer
    {
        void Lock2D(out IntPtr scanline0, out int pitch);
        void Unlock2D();
        void GetScanline0AndPitch(); void IsContiguousFormat(); void GetContiguousLength(); void ContiguousCopyTo();
        void ContiguousCopyFrom();
    }

    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFSourceReader
    {
        void GetStreamSelection();
        void SetStreamSelection(uint stream, [MarshalAs(UnmanagedType.Bool)] bool selected);
        IMFMediaType GetNativeMediaType(uint stream, uint index);
        IMFMediaType GetCurrentMediaType(uint stream);
        void SetCurrentMediaType(uint stream, IntPtr reserved, IMFMediaType type);
        void SetCurrentPosition(ref Guid format, ref PropVariant position);
        void ReadSample(uint stream, uint control, out uint actualStream, out uint flags, out long timestamp, out IMFSample? sample);
        void Flush();
        void GetServiceForStream();
        void GetPresentationAttribute(uint stream, ref Guid key, out PropVariant value);
    }
}
