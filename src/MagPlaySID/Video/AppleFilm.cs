using System.Globalization;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace MagPlaySid.Video;

/// <summary>
/// A film read by macOS's own AVFoundation - the decoders QuickTime Player uses, nothing to install -
/// through the Objective-C runtime's own functions, declared here. It reads what Apple's players
/// read: MP4, MOV and M4V, with H.264, HEVC, ProRes, AAC, ALAC and more. Other films - MKV, WebM,
/// AVI - it gives back to ffmpeg. The picture comes as BGRA, turned the way the film says to show it
/// (a telephone's upright film); the sound as 32-bit floats, folded to stereo here.
/// </summary>
internal sealed class AppleFilm : FilmFile
{
    private readonly IntPtr _asset;
    private readonly IntPtr _picture;
    private readonly List<IntPtr> _sound = [];
    private int _quarterTurns;

    private AppleFilm(IntPtr asset)
    {
        _asset = asset;
        var video = Av.Tracks(asset, Av.MediaTypeVideo);
        _picture = video.Count > 0 ? Objc.Retain(video[0]) : IntPtr.Zero;
        foreach (var track in Av.Tracks(asset, Av.MediaTypeAudio))
            _sound.Add(Objc.Retain(track));
    }

    /// <summary>The film, or null where macOS cannot read it or this is not a Mac.</summary>
    public static AppleFilm? TryOpen(string path)
    {
        if (!OperatingSystem.IsMacOS())
            return null;
        try
        {
            using var pool = new Objc.Pool();
            IntPtr url = Objc.Send(Objc.Class("NSURL"), Objc.Sel("fileURLWithPath:"), Objc.String(path));
            IntPtr asset = Objc.Send(Objc.Class("AVURLAsset"), Objc.Sel("URLAssetWithURL:options:"), url, IntPtr.Zero);
            if (asset == IntPtr.Zero || !Objc.Bool(asset, "isReadable"))
                return null;
            var film = new AppleFilm(Objc.Retain(asset));
            try
            {
                if (film.Look())
                    return film;
            }
            catch (InvalidDataException)
            {
            }
            film.Release();
            GC.SuppressFinalize(film);
            return null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidDataException)
        {
            return null;
        }
    }

    private bool Look()
    {
        if (_picture == IntPtr.Zero && _sound.Count == 0)
            return false;
        Duration = Av.Seconds(Av.Time(_asset, "duration")) is double seconds and > 0 ? TimeSpan.FromSeconds(seconds) : null;
        var parts = new List<string> { "Film" };
        if (_picture != IntPtr.Zero)
        {
            var size = Objc.SendSize(_picture, Objc.Sel("naturalSize"));
            var turn = Av.Transform(_picture, "preferredTransform");
            _quarterTurns = (int)Math.Round(Math.Atan2(turn.B, turn.A) / (Math.PI / 2)) & 3;
            (Width, Height) = ((int)Math.Abs(size.Width), (int)Math.Abs(size.Height));
            if ((_quarterTurns & 1) != 0)
                (Width, Height) = (Height, Width);
            HasPicture = Width > 0 && Height > 0;
            float rate = Objc.SendFloat(_picture, Objc.Sel("nominalFrameRate"));
            string picture = $"{Av.CodecName(Av.SubType(_picture))} {Width}×{Height}";
            if (rate > 0)
                picture += string.Create(CultureInfo.InvariantCulture, $" · {rate:0.##} fps");
            parts.Add(picture);
        }
        var tracks = new List<Soundtrack>();
        string? soundName = null;
        for (int i = 0; i < _sound.Count; i++)
        {
            var (rate, _) = Av.AudioFormat(_sound[i]);
            string name = $"Track {i + 1}";
            if (Languages.Name(Objc.Text(Objc.Send(_sound[i], Objc.Sel("languageCode")))) is { } spoken)
                name += $" - {spoken}";
            tracks.Add(new Soundtrack(i, name, rate > 0 ? (int)rate : 48000));
            soundName ??= Av.CodecName(Av.SubType(_sound[i]));
        }
        Soundtracks = tracks;
        if (soundName is not null)
            parts.Add($"{soundName} sound");
        if (tracks.Count > 1)
            parts.Add($"{tracks.Count} soundtracks");
        Description = string.Join(" · ", parts);

        // Their first frame and first sound decoded too: a codec this Mac has no decoder for - VP9 or
        // AV1 on an older one - goes to ffmpeg instead.
        if (HasPicture)
        {
            using var picture = (Picture)OpenPicture(TimeSpan.Zero);
            using var first = picture.Next(out _);
            if (first is null)
                return false;
        }
        if (tracks.Count > 0)
        {
            using var sound = OpenSound(0, TimeSpan.Zero);
            sound.Next(out _, out _, out _);
        }
        return true;
    }

    public override FilmSound OpenSound(int track, TimeSpan start) => new Sound(this, _sound[Math.Clamp(track, 0, _sound.Count - 1)], start);

    public override FilmPicture OpenPicture(TimeSpan start) => new Picture(this, start);

    private void Release()
    {
        Objc.Release(_picture);
        foreach (var track in _sound)
            Objc.Release(track);
        Objc.Release(_asset);
    }

    ~AppleFilm()
    {
        // The film is let go of with its last reader; its few objects are freed when it is collected.
        if (OperatingSystem.IsMacOS())
            Release();
    }

    /// <summary>One reader over one track of the film, from a moment on.</summary>
    private abstract class Reading : IDisposable
    {
        protected readonly IntPtr Reader, Output;
        private readonly AppleFilm _film;

        protected Reading(AppleFilm film, IntPtr track, TimeSpan start, IntPtr settings)
        {
            _film = film;
            using var pool = new Objc.Pool();
            IntPtr reader = Objc.SendError(Objc.Class("AVAssetReader"), Objc.Sel("assetReaderWithAsset:error:"), film._asset, out IntPtr error);
            if (reader == IntPtr.Zero)
                throw new InvalidDataException($"macOS cannot read this film: {Objc.ErrorText(error)}");
            Reader = Objc.Retain(reader);
            Output = Objc.Retain(Objc.Send(Objc.Class("AVAssetReaderTrackOutput"), Objc.Sel("assetReaderTrackOutputWithTrack:outputSettings:"), track, settings));
            Objc.SendVoid(Output, Objc.Sel("setAlwaysCopiesSampleData:"), 0);
            Objc.SendVoid(Reader, Objc.Sel("addOutput:"), Output);
            if (start > TimeSpan.Zero)
                Objc.SendRange(Reader, Objc.Sel("setTimeRange:"), new CMTimeRange(CMTime.FromTicks(start.Ticks), CMTime.PositiveInfinity));
            if (!Objc.Bool(Reader, "startReading"))
                throw new InvalidDataException($"macOS cannot read this film: {Objc.ErrorText(Objc.Send(Reader, Objc.Sel("error")))}");
        }

        /// <summary>The next sample buffer, the caller's to release with CFRelease; zero at the end.</summary>
        protected IntPtr NextSample()
        {
            IntPtr sample = Objc.Send(Output, Objc.Sel("copyNextSampleBuffer"));
            if (sample == IntPtr.Zero && Objc.SendNint(Reader, Objc.Sel("status")) == 3)
                throw new InvalidDataException($"macOS could not decode the film: {Objc.ErrorText(Objc.Send(Reader, Objc.Sel("error")))}");
            return sample;
        }

        public void Dispose()
        {
            Objc.Send(Reader, Objc.Sel("cancelReading"));
            Objc.Release(Output);
            Objc.Release(Reader);
            GC.KeepAlive(_film);
        }
    }

    private sealed class Sound : FilmSound
    {
        private readonly Reader _reading;
        private float[] _read = [], _stereo = [];

        public Sound(AppleFilm film, IntPtr track, TimeSpan start)
        {
            Rate = (int)Av.AudioFormat(track).Rate is > 0 and var rate ? rate : 48000;
            using var pool = new Objc.Pool();
            // Floats as they come, every channel, at the track's own rate.
            var settings = Objc.Dictionary(
                (Av.Key("AVFormatIDKey"), Objc.Number(0x6C70636D)), // 'lpcm'
                (Av.Key("AVLinearPCMBitDepthKey"), Objc.Number(32)),
                (Av.Key("AVLinearPCMIsFloatKey"), Objc.Number(1)),
                (Av.Key("AVLinearPCMIsBigEndianKey"), Objc.Number(0)),
                (Av.Key("AVLinearPCMIsNonInterleaved"), Objc.Number(0)));
            _reading = new Reader(film, track, start, settings);
        }

        public override bool Next(out float[] stereo, out int frames, out TimeSpan? time)
        {
            using var pool = new Objc.Pool();
            while (true)
            {
                IntPtr sample = _reading.Sample();
                if (sample == IntPtr.Zero)
                {
                    (stereo, frames, time) = (_stereo, 0, null);
                    return false;
                }
                try
                {
                    IntPtr block = CoreMedia.CMSampleBufferGetDataBuffer(sample);
                    var format = CoreMedia.CMSampleBufferGetFormatDescription(sample);
                    var (_, channels) = Av.AudioFormatOf(format);
                    if (block == IntPtr.Zero || channels <= 0)
                        continue;
                    int length = (int)CoreMedia.CMBlockBufferGetDataLength(block);
                    int count = length / 4 / channels;
                    if (count == 0)
                        continue;
                    if (_read.Length < count * channels)
                        _read = new float[count * channels];
                    if (_stereo.Length < count * 2)
                        _stereo = new float[count * 2];
                    var pinned = GCHandle.Alloc(_read, GCHandleType.Pinned);
                    try
                    {
                        CoreMedia.CMBlockBufferCopyDataBytes(block, 0, (nuint)(count * channels * 4), pinned.AddrOfPinnedObject());
                    }
                    finally
                    {
                        pinned.Free();
                    }
                    Mixdown.ToStereo(_read.AsSpan(0, count * channels), count, channels, _stereo);
                    double? at = Av.Seconds(CoreMedia.CMSampleBufferGetPresentationTimeStamp(sample));
                    (stereo, frames, time) = (_stereo, count, at is double seconds ? TimeSpan.FromSeconds(seconds) : null);
                    return true;
                }
                finally
                {
                    CoreFoundation.CFRelease(sample);
                }
            }
        }

        public override void Dispose() => _reading.Dispose();
    }

    private sealed class Picture : FilmPicture
    {
        private readonly Reader _reading;
        private readonly int _quarterTurns;

        public Picture(AppleFilm film, TimeSpan start)
        {
            _quarterTurns = film._quarterTurns;
            using var pool = new Objc.Pool();
            var settings = Objc.Dictionary((Av.PixelFormatKey, Objc.Number(0x42475241))); // 'BGRA'
            _reading = new Reader(film, film._picture, start, settings);
        }

        public override SKImage? Next(out TimeSpan time)
        {
            using var pool = new Objc.Pool();
            while (true)
            {
                IntPtr sample = _reading.Sample();
                if (sample == IntPtr.Zero)
                {
                    time = default;
                    return null;
                }
                try
                {
                    IntPtr pixels = CoreMedia.CMSampleBufferGetImageBuffer(sample);
                    if (pixels == IntPtr.Zero)
                        continue;
                    time = TimeSpan.FromSeconds(Av.Seconds(CoreMedia.CMSampleBufferGetPresentationTimeStamp(sample)) ?? 0);
                    CoreVideo.CVPixelBufferLockBaseAddress(pixels, 1);
                    try
                    {
                        int width = (int)CoreVideo.CVPixelBufferGetWidth(pixels), height = (int)CoreVideo.CVPixelBufferGetHeight(pixels);
                        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                        var image = SKImage.FromPixelCopy(info, CoreVideo.CVPixelBufferGetBaseAddress(pixels), (int)CoreVideo.CVPixelBufferGetBytesPerRow(pixels));
                        return _quarterTurns == 0 || image is null ? image : Turn(image);
                    }
                    finally
                    {
                        CoreVideo.CVPixelBufferUnlockBaseAddress(pixels, 1);
                    }
                }
                finally
                {
                    CoreFoundation.CFRelease(sample);
                }
            }
        }

        /// <summary>The frame turned the way the film says to show it, a quarter turn at a time, clockwise.</summary>
        private SKImage? Turn(SKImage image)
        {
            using (image)
            {
                bool sideways = (_quarterTurns & 1) != 0;
                int width = sideways ? image.Height : image.Width, height = sideways ? image.Width : image.Height;
                using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                if (surface is null)
                    return null;
                var canvas = surface.Canvas;
                switch (_quarterTurns)
                {
                    case 1:
                        canvas.Translate(width, 0);
                        break;
                    case 2:
                        canvas.Translate(width, height);
                        break;
                    case 3:
                        canvas.Translate(0, height);
                        break;
                }
                canvas.RotateDegrees(90 * _quarterTurns);
                canvas.DrawImage(image, 0, 0);
                return surface.Snapshot();
            }
        }

        public override void Dispose() => _reading.Dispose();
    }

    private sealed class Reader(AppleFilm film, IntPtr track, TimeSpan start, IntPtr settings) : Reading(film, track, start, settings)
    {
        public IntPtr Sample() => NextSample();
    }
}

/// <summary>A moment as Core Media keeps it: a count of steps, so many to the second.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CMTime
{
    public long Value;
    public int Timescale;
    public uint Flags;
    public long Epoch;

    public static CMTime FromTicks(long ticks) => new() { Value = ticks, Timescale = (int)TimeSpan.TicksPerSecond, Flags = 1 };

    public static CMTime PositiveInfinity => new() { Flags = 1 | 4 };
}

[StructLayout(LayoutKind.Sequential)]
internal struct CMTimeRange(CMTime start, CMTime duration)
{
    public CMTime Start = start;
    public CMTime Duration = duration;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGSize
{
    public double Width, Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGAffineTransform
{
    public double A, B, C, D, Tx, Ty;
}

/// <summary>AVFoundation's names, tracks and formats.</summary>
internal static class Av
{
    private const string Frameworks = "/System/Library/Frameworks/";

    private static readonly IntPtr[] Libraries = Load(
        Frameworks + "AVFoundation.framework/AVFoundation",
        Frameworks + "AVFAudio.framework/AVFAudio",
        Frameworks + "CoreVideo.framework/CoreVideo");

    public static readonly IntPtr MediaTypeVideo = Key("AVMediaTypeVideo", "vide");
    public static readonly IntPtr MediaTypeAudio = Key("AVMediaTypeAudio", "soun");
    public static readonly IntPtr PixelFormatKey = Key("kCVPixelBufferPixelFormatTypeKey", "PixelFormatType");

    private static IntPtr[] Load(params string[] paths)
    {
        var loaded = new List<IntPtr>();
        foreach (var path in paths)
        {
            if (NativeLibrary.TryLoad(path, out IntPtr handle))
                loaded.Add(handle);
        }
        if (loaded.Count == 0)
            throw new DllNotFoundException("AVFoundation");
        return [.. loaded];
    }

    /// <summary>One of the frameworks' named strings - the same text made here if it cannot be found.</summary>
    public static IntPtr Key(string name, string? text = null)
    {
        foreach (var library in Libraries)
        {
            if (NativeLibrary.TryGetExport(library, name, out IntPtr address) && Marshal.ReadIntPtr(address) is var value and not 0)
                return value;
        }
        return Objc.Retain(Objc.String(text ?? name));
    }

    public static List<IntPtr> Tracks(IntPtr asset, IntPtr type)
    {
        IntPtr array = Objc.Send(asset, Objc.Sel("tracksWithMediaType:"), type);
        var tracks = new List<IntPtr>();
        nint count = array == IntPtr.Zero ? 0 : Objc.SendNint(array, Objc.Sel("count"));
        for (nint i = 0; i < count; i++)
            tracks.Add(Objc.SendIndex(array, Objc.Sel("objectAtIndex:"), i));
        return tracks;
    }

    /// <summary>A track's first format: Core Media's description of how it is coded.</summary>
    private static IntPtr Format(IntPtr track)
    {
        IntPtr formats = Objc.Send(track, Objc.Sel("formatDescriptions"));
        return formats != IntPtr.Zero && Objc.SendNint(formats, Objc.Sel("count")) > 0 ? Objc.SendIndex(formats, Objc.Sel("objectAtIndex:"), 0) : IntPtr.Zero;
    }

    public static uint SubType(IntPtr track) => Format(track) is var format and not 0 ? CoreMedia.CMFormatDescriptionGetMediaSubType(format) : 0;

    public static (double Rate, int Channels) AudioFormat(IntPtr track) => AudioFormatOf(Format(track));

    public static (double Rate, int Channels) AudioFormatOf(IntPtr format)
    {
        IntPtr basic = format == IntPtr.Zero ? IntPtr.Zero : CoreMedia.CMAudioFormatDescriptionGetStreamBasicDescription(format);
        if (basic == IntPtr.Zero)
            return (0, 0);
        // AudioStreamBasicDescription: the rate first, the channels per frame at byte 28.
        return (BitConverter.Int64BitsToDouble(Marshal.ReadInt64(basic)), Marshal.ReadInt32(basic, 28));
    }

    public static string CodecName(uint code) => code switch
    {
        0x61766331 or 0x61766333 => "H264", // avc1, avc3
        0x68766331 or 0x68657631 => "HEVC", // hvc1, hev1
        0x6D703476 => "MP4V",
        0x61763031 => "AV1",
        0x76703039 => "VP9",
        0x6A706567 => "Motion JPEG",
        0x61703463 or 0x61703468 or 0x61706368 or 0x6170636E or 0x61706373 or 0x6170636F or 0x61703478 => "ProRes",
        0x61616320 => "AAC",
        0x2E6D7033 => "MP3",
        0x61632D33 => "AC-3",
        0x65632D33 => "E-AC-3",
        0x616C6163 => "ALAC",
        0x6C70636D => "PCM",
        0x6F707573 => "Opus",
        0x664C6143 => "FLAC",
        0 => "",
        _ => System.Text.Encoding.ASCII.GetString([(byte)(code >> 24), (byte)(code >> 16), (byte)(code >> 8), (byte)code]).Trim().ToUpperInvariant(),
    };

    public static double? Seconds(CMTime time) =>
        (time.Flags & 1) != 0 && (time.Flags & 0x1C) == 0 && time.Timescale > 0 ? time.Value / (double)time.Timescale : null;

    /// <summary>A property that is a moment. Such a structure comes back through memory the caller
    /// gives: on an Intel Mac by the runtime's own function for that.</summary>
    public static CMTime Time(IntPtr target, string property)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            Objc.SendStret(out CMTime time, target, Objc.Sel(property));
            return time;
        }
        return Objc.SendTime(target, Objc.Sel(property));
    }

    public static CGAffineTransform Transform(IntPtr target, string property)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            Objc.SendStret(out CGAffineTransform transform, target, Objc.Sel(property));
            return transform;
        }
        return Objc.SendTransform(target, Objc.Sel(property));
    }
}

/// <summary>The Objective-C runtime's own functions, and the few messages AVFoundation needs.</summary>
internal static class Objc
{
    private const string Library = "/usr/lib/libobjc.dylib";

    [DllImport(Library, EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass(string name);

    [DllImport(Library, EntryPoint = "sel_registerName")]
    private static extern IntPtr RegisterName(string name);

    [DllImport(Library, EntryPoint = "objc_autoreleasePoolPush")]
    private static extern IntPtr PoolPush();

    [DllImport(Library, EntryPoint = "objc_autoreleasePoolPop")]
    private static extern void PoolPop(IntPtr pool);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern IntPtr Send(IntPtr target, IntPtr selector);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern IntPtr Send(IntPtr target, IntPtr selector, IntPtr a);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern IntPtr Send(IntPtr target, IntPtr selector, IntPtr a, IntPtr b);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr target, IntPtr selector, IntPtr a, IntPtr b, nuint c);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern IntPtr SendError(IntPtr target, IntPtr selector, IntPtr a, out IntPtr error);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern IntPtr SendIndex(IntPtr target, IntPtr selector, nint index);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendInt(IntPtr target, IntPtr selector, int value);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern nint SendNint(IntPtr target, IntPtr selector);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    private static extern byte SendByte(IntPtr target, IntPtr selector);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern void SendVoid(IntPtr target, IntPtr selector, byte value);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern void SendVoid(IntPtr target, IntPtr selector, IntPtr value);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern float SendFloat(IntPtr target, IntPtr selector);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern CGSize SendSize(IntPtr target, IntPtr selector);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern void SendRange(IntPtr target, IntPtr selector, CMTimeRange range);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern CMTime SendTime(IntPtr target, IntPtr selector);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    public static extern CGAffineTransform SendTransform(IntPtr target, IntPtr selector);

    [DllImport(Library, EntryPoint = "objc_msgSend_stret")]
    public static extern void SendStret(out CMTime result, IntPtr target, IntPtr selector);

    [DllImport(Library, EntryPoint = "objc_msgSend_stret")]
    public static extern void SendStret(out CGAffineTransform result, IntPtr target, IntPtr selector);

    private static readonly Dictionary<string, IntPtr> Selectors = [];
    private static readonly Dictionary<string, IntPtr> Classes = [];

    public static IntPtr Sel(string name)
    {
        lock (Selectors)
        {
            if (!Selectors.TryGetValue(name, out IntPtr selector))
                Selectors[name] = selector = RegisterName(name);
            return selector;
        }
    }

    public static IntPtr Class(string name)
    {
        lock (Classes)
        {
            if (!Classes.TryGetValue(name, out IntPtr found))
            {
                // AVFoundation's classes are there only once its framework is loaded.
                _ = Av.MediaTypeVideo;
                Classes[name] = found = GetClass(name);
            }
            return found != IntPtr.Zero ? found : throw new EntryPointNotFoundException(name);
        }
    }

    public static IntPtr Retain(IntPtr target) => target == IntPtr.Zero ? target : Send(target, Sel("retain"));

    public static void Release(IntPtr target)
    {
        if (target != IntPtr.Zero)
            Send(target, Sel("release"));
    }

    public static bool Bool(IntPtr target, string selector) => SendByte(target, Sel(selector)) != 0;

    public static IntPtr String(string text)
    {
        IntPtr utf8 = Marshal.StringToCoTaskMemUTF8(text);
        try
        {
            return Send(Class("NSString"), Sel("stringWithUTF8String:"), utf8);
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
        }
    }

    public static string? Text(IntPtr text) => text == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Send(text, Sel("UTF8String")));

    public static string ErrorText(IntPtr error) => Text(error == IntPtr.Zero ? IntPtr.Zero : Send(error, Sel("localizedDescription"))) ?? "no reason given";

    public static IntPtr Number(int value) => SendInt(Class("NSNumber"), Sel("numberWithInt:"), value);

    public static IntPtr Dictionary(params (IntPtr Key, IntPtr Value)[] entries)
    {
        var keys = GCHandle.Alloc(entries.Select(e => e.Key).ToArray(), GCHandleType.Pinned);
        var values = GCHandle.Alloc(entries.Select(e => e.Value).ToArray(), GCHandleType.Pinned);
        try
        {
            return Send(Class("NSDictionary"), Sel("dictionaryWithObjects:forKeys:count:"), values.AddrOfPinnedObject(), keys.AddrOfPinnedObject(), (nuint)entries.Length);
        }
        finally
        {
            keys.Free();
            values.Free();
        }
    }

    /// <summary>An autorelease pool around a piece of work: what the frameworks hand back for the
    /// moment is let go of at its end, on any thread.</summary>
    public readonly struct Pool : IDisposable
    {
        private readonly IntPtr _pool;

        public Pool() => _pool = PoolPush();

        public void Dispose() => PoolPop(_pool);
    }
}

internal static class CoreMedia
{
    private const string Library = "/System/Library/Frameworks/CoreMedia.framework/CoreMedia";

    [DllImport(Library)]
    public static extern CMTime CMSampleBufferGetPresentationTimeStamp(IntPtr sample);

    [DllImport(Library)]
    public static extern IntPtr CMSampleBufferGetImageBuffer(IntPtr sample);

    [DllImport(Library)]
    public static extern IntPtr CMSampleBufferGetDataBuffer(IntPtr sample);

    [DllImport(Library)]
    public static extern IntPtr CMSampleBufferGetFormatDescription(IntPtr sample);

    [DllImport(Library)]
    public static extern nuint CMBlockBufferGetDataLength(IntPtr block);

    [DllImport(Library)]
    public static extern int CMBlockBufferCopyDataBytes(IntPtr block, nuint offset, nuint length, IntPtr destination);

    [DllImport(Library)]
    public static extern IntPtr CMAudioFormatDescriptionGetStreamBasicDescription(IntPtr format);

    [DllImport(Library)]
    public static extern uint CMFormatDescriptionGetMediaSubType(IntPtr format);
}

internal static class CoreVideo
{
    private const string Library = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";

    [DllImport(Library)]
    public static extern int CVPixelBufferLockBaseAddress(IntPtr pixels, ulong flags);

    [DllImport(Library)]
    public static extern int CVPixelBufferUnlockBaseAddress(IntPtr pixels, ulong flags);

    [DllImport(Library)]
    public static extern IntPtr CVPixelBufferGetBaseAddress(IntPtr pixels);

    [DllImport(Library)]
    public static extern nuint CVPixelBufferGetBytesPerRow(IntPtr pixels);

    [DllImport(Library)]
    public static extern nuint CVPixelBufferGetWidth(IntPtr pixels);

    [DllImport(Library)]
    public static extern nuint CVPixelBufferGetHeight(IntPtr pixels);
}

internal static class CoreFoundation
{
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    public static extern void CFRelease(IntPtr target);
}
