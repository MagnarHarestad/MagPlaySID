using System.Globalization;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace MagPlaySid.Video;

/// <summary>
/// A film as the computer's own engine reads it - Windows' Media Foundation, macOS's AVFoundation,
/// or ffmpeg where that is installed - what is in it, and its sound and picture opened from where it
/// is to play.
/// </summary>
internal abstract class FilmFile
{
    public TimeSpan? Duration { get; protected set; }
    public string Description { get; protected set; } = "Film";
    public IReadOnlyList<Soundtrack> Soundtracks { get; protected set; } = [];
    public bool HasPicture { get; protected set; }
    public int Width { get; protected set; }
    public int Height { get; protected set; }

    /// <summary>How much wider each pixel is shown than it is tall: 1 for most, more for a DVD's wide picture.</summary>
    public double PixelAspect { get; protected set; } = 1;

    public abstract FilmSound OpenSound(int track, TimeSpan start);

    public abstract FilmPicture OpenPicture(TimeSpan start);

    /// <summary>The film at <paramref name="path"/> - read by Windows on Windows and by macOS on a
    /// Mac, else by ffmpeg if it is installed, as it is on most Linux computers. An
    /// <see cref="InvalidDataException"/> saying why when none can.</summary>
    public static FilmFile Open(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("The film is not there", path);
        InvalidDataException? windows = null;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (MediaFoundationFilm.TryOpen(path) is { } film)
                    return film;
            }
            catch (InvalidDataException ex)
            {
                windows = ex;
            }
        }
        if (AppleFilm.TryOpen(path) is { } mac)
            return mac;
        if (FfmpegFilm.TryOpen(path) is { } other)
            return other;
        if (windows is not null)
            throw windows;
        throw new InvalidDataException(OperatingSystem.IsWindows()
            ? "Windows cannot read this film's format"
            : OperatingSystem.IsMacOS()
                ? "macOS cannot read this film's format - with ffmpeg installed (brew install ffmpeg) more films play"
                : "Films are played by ffmpeg, which is not installed on this computer - install the ffmpeg package to play them");
    }
}

/// <summary>A soundtrack: its number in the film, its name - its language, when the film says - and its rate.</summary>
internal sealed record Soundtrack(int Id, string Name, int Rate);

/// <summary>A soundtrack read as stereo, piece by piece, each piece with its moment in the film.</summary>
internal abstract class FilmSound : IDisposable
{
    public int Rate { get; protected set; }

    /// <summary>The next piece: <paramref name="frames"/> stereo frames at the start of
    /// <paramref name="stereo"/>, kept only till the next call, and when in the film they are
    /// heard, if the film says. False at the end.</summary>
    public abstract bool Next(out float[] stereo, out int frames, out TimeSpan? time);

    public abstract void Dispose();
}

/// <summary>The picture read frame by frame, each with its moment in the film.</summary>
internal abstract class FilmPicture : IDisposable
{
    /// <summary>The next frame, the caller's to dispose of; null at the end.</summary>
    public abstract SKImage? Next(out TimeSpan time);

    public abstract void Dispose();
}

/// <summary>A film's sound brought down to two channels: surround folded into left and right.</summary>
internal static class Mixdown
{
    public static void ToStereo(IntPtr data, int frames, int channels, float[] stereo)
    {
        if (channels == 2)
        {
            Marshal.Copy(data, stereo, 0, frames * 2);
            return;
        }
        var read = new float[frames * channels];
        Marshal.Copy(data, read, 0, read.Length);
        ToStereo(read, frames, channels, stereo);
    }

    /// <summary>Mono to both sides; for more, the front left and right, the centre between them, and
    /// each surround to its own side, the low-frequency channel left out - a little lower, as a
    /// surround mix sums to more than either side holds.</summary>
    public static void ToStereo(ReadOnlySpan<float> read, int frames, int channels, float[] stereo)
    {
        if (channels == 1)
        {
            for (int i = 0; i < frames; i++)
                stereo[2 * i] = stereo[(2 * i) + 1] = read[i];
            return;
        }
        const float side = 0.7071f, scale = 0.55f;
        for (int i = 0; i < frames; i++)
        {
            var frame = read.Slice(i * channels, channels);
            float l = frame[0], r = frame[1];
            if (channels > 2)
            {
                l += side * frame[2];
                r += side * frame[2];
            }
            for (int c = 4; c < channels; c++)
            {
                if ((c & 1) == 0)
                    l += side * frame[c];
                else
                    r += side * frame[c];
            }
            float gain = channels > 2 ? scale : 1;
            stereo[2 * i] = Math.Clamp(l * gain, -1, 1);
            stereo[(2 * i) + 1] = Math.Clamp(r * gain, -1, 1);
        }
    }
}

/// <summary>Languages by their codes, as films and subtitle files name them: "en", "swe", "pt-BR".</summary>
internal static class Languages
{
    private static readonly Dictionary<string, string> Names = Build();

    private static Dictionary<string, string> Build()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            if (string.IsNullOrEmpty(culture.Name))
                continue;
            names.TryAdd(culture.TwoLetterISOLanguageName, culture.EnglishName);
            names.TryAdd(culture.ThreeLetterISOLanguageName, culture.EnglishName);
        }
        // The bibliographic codes some films use instead of the ones .NET knows.
        foreach (var (code, name) in new[] { ("ger", "German"), ("fre", "French"), ("dut", "Dutch"), ("chi", "Chinese"), ("cze", "Czech"), ("gre", "Greek"), ("ice", "Icelandic"), ("per", "Persian"), ("rum", "Romanian"), ("slo", "Slovak"), ("alb", "Albanian"), ("arm", "Armenian"), ("baq", "Basque"), ("bur", "Burmese"), ("geo", "Georgian"), ("mac", "Macedonian"), ("may", "Malay"), ("wel", "Welsh"), ("tib", "Tibetan") })
            names.TryAdd(code, name);
        return names;
    }

    /// <summary>The language's English name, or null for none or "und" - undetermined.</summary>
    public static string? Name(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Equals("und", StringComparison.OrdinalIgnoreCase))
            return null;
        code = code.Trim();
        string main = code.Split('-', '_')[0];
        if (Names.TryGetValue(code, out var name) || Names.TryGetValue(main, out name))
            return name;
        try
        {
            var culture = CultureInfo.GetCultureInfo(code);
            if (!culture.EnglishName.StartsWith("Unknown", StringComparison.Ordinal))
                return culture.EnglishName;
        }
        catch (CultureNotFoundException)
        {
        }
        return code;
    }
}
