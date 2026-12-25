using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using SkiaSharp;

namespace MagPlaySid.Video;

/// <summary>
/// Films read by ffmpeg, where it is installed - most Linux computers have it, a Mac once it is
/// added with Homebrew - for any computer without Windows' own engine, or a format Windows cannot
/// read. Run as programs of their own: ffprobe says what is in the film, one ffmpeg decodes its
/// sound and another its picture, each from where it is to play.
/// </summary>
internal sealed class FfmpegFilm : FilmFile
{
    private readonly string _path;
    private int _pictureStream = -1;
    private double _frameRate = 25;

    private FfmpegFilm(string path) => _path = path;

    private static readonly Lazy<(string? Ffmpeg, string? Ffprobe)> Programs = new(() => (Find("ffmpeg"), Find("ffprobe")));

    /// <summary>A program looked for on the PATH, and where Homebrew and the like put it - a Mac's
    /// programs started from the Finder are not given the shell's PATH.</summary>
    private static string? Find(string name)
    {
        string file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/snap/bin"]);
        foreach (string folder in folders)
        {
            try
            {
                string candidate = Path.Combine(folder, file);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
            }
        }
        return null;
    }

    public static FfmpegFilm? TryOpen(string path)
    {
        if (Programs.Value is not { Ffmpeg: not null, Ffprobe: { } ffprobe })
            return null;
        var film = new FfmpegFilm(path);
        try
        {
            return film.Look(ffprobe) ? film : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.ComponentModel.Win32Exception or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    private bool Look(string ffprobe)
    {
        var start = new ProcessStartInfo(ffprobe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", _path })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.StandardError.ReadToEndAsync();
        string json = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(10_000) || process.ExitCode != 0)
            return false;
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var sound = new List<Soundtrack>();
        string? picture = null, soundName = null;
        foreach (var stream in root.GetProperty("streams").EnumerateArray())
        {
            string type = Text(stream, "codec_type") ?? "";
            int index = stream.GetProperty("index").GetInt32();
            if (type == "video" && picture is null && !(stream.TryGetProperty("disposition", out var d) && d.TryGetProperty("attached_pic", out var cover) && cover.GetInt32() == 1))
            {
                _pictureStream = index;
                Width = stream.GetProperty("width").GetInt32();
                Height = stream.GetProperty("height").GetInt32();
                picture = $"{(Text(stream, "codec_name") ?? "").ToUpperInvariant()} {Width}×{Height}";
                if (Ratio(Text(stream, "avg_frame_rate")) is { } rate and > 0 and < 500)
                {
                    _frameRate = rate;
                    picture += string.Create(CultureInfo.InvariantCulture, $" · {rate:0.##} fps");
                }
                if (Ratio(Text(stream, "sample_aspect_ratio")?.Replace(':', '/')) is { } aspect and > 0)
                    PixelAspect = aspect;
            }
            else if (type == "audio")
            {
                int rate = int.TryParse(Text(stream, "sample_rate"), out int r) ? r : 48000;
                string? language = stream.TryGetProperty("tags", out var tags) ? Text(tags, "language") : null;
                string name = $"Track {sound.Count + 1}";
                if (Languages.Name(language) is { } spoken)
                    name += $" - {spoken}";
                sound.Add(new Soundtrack(index, name, rate));
                soundName ??= (Text(stream, "codec_name") ?? "").ToUpperInvariant();
            }
        }
        if (picture is null && sound.Count == 0)
            return false;
        Soundtracks = sound;
        HasPicture = picture is not null;
        if (root.TryGetProperty("format", out var format) && double.TryParse(Text(format, "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds > 0)
            Duration = TimeSpan.FromSeconds(seconds);
        var parts = new List<string> { "Film" };
        if (picture is not null)
            parts.Add(picture);
        if (soundName is not null)
            parts.Add($"{soundName} sound");
        if (sound.Count > 1)
            parts.Add($"{sound.Count} soundtracks");
        Description = string.Join(" · ", parts);
        return true;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString() : null;

    private static double? Ratio(string? text)
    {
        if (text is null)
            return null;
        var parts = text.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double a)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double b) && b > 0)
            return a / b;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;
    }

    private Process Run(TimeSpan start, params string[] output)
    {
        var info = new ProcessStartInfo(Programs.Value.Ffmpeg!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in new[] { "-v", "error", "-nostdin", "-ss", start.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", _path })
            info.ArgumentList.Add(argument);
        foreach (string argument in output)
            info.ArgumentList.Add(argument);
        var process = Process.Start(info) ?? throw new InvalidDataException("ffmpeg could not be started");
        // Film and sound are made by it: above other programs, as this one is.
        if (OperatingSystem.IsWindows())
        {
            try
            {
                process.PriorityClass = ProcessPriorityClass.AboveNormal;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
            }
        }
        // Its complaints read and let go of, so it never waits on a full pipe.
        _ = process.StandardError.ReadToEndAsync();
        return process;
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        process.Dispose();
    }

    public override FilmSound OpenSound(int track, TimeSpan start)
    {
        int rate = Soundtracks.FirstOrDefault(s => s.Id == track)?.Rate ?? 48000;
        var process = Run(start, "-map", $"0:{track}", "-vn", "-sn", "-dn", "-f", "f32le", "-ac", "2", "-ar", rate.ToString(CultureInfo.InvariantCulture), "-");
        return new Sound(process, rate, start);
    }

    public override FilmPicture OpenPicture(TimeSpan start)
    {
        double scale = Math.Min(1, Math.Min(1920.0 / Width, 1080.0 / Height));
        int width = Math.Max(2, (int)Math.Round(Width * scale / 2) * 2), height = Math.Max(2, (int)Math.Round(Height * scale / 2) * 2);
        // An even pace of frames, as many a second as the film has, so each one's moment is its count:
        // "-r" alone says so to old and new ffmpeg alike.
        string rate = _frameRate.ToString("0.###", CultureInfo.InvariantCulture);
        var process = Run(start, "-map", $"0:{_pictureStream}", "-an", "-sn", "-dn", "-vf", $"scale={width}:{height},format=bgra",
                          "-r", rate, "-f", "rawvideo", "-");
        return new Picture(process, width, height, _frameRate, start);
    }

    private sealed class Sound(Process process, int rate, TimeSpan start) : FilmSound
    {
        private readonly Stream _out = process.StandardOutput.BaseStream;
        private readonly byte[] _bytes = new byte[4096 * 8];
        private readonly float[] _stereo = new float[4096 * 2];
        private bool _first = true;

        public override bool Next(out float[] stereo, out int frames, out TimeSpan? time)
        {
            Rate = rate;
            int got = 0;
            while (got < _bytes.Length)
            {
                int read = _out.Read(_bytes, got, _bytes.Length - got);
                if (read == 0)
                    break;
                got += read;
            }
            frames = got / 8;
            Buffer.BlockCopy(_bytes, 0, _stereo, 0, frames * 8);
            stereo = _stereo;
            // Unbroken from where it started: only its first piece needs its moment.
            time = _first ? start : null;
            _first = false;
            return frames > 0;
        }

        public override void Dispose() => Stop(process);
    }

    private sealed class Picture(Process process, int width, int height, double rate, TimeSpan start) : FilmPicture
    {
        private readonly Stream _out = process.StandardOutput.BaseStream;
        private readonly byte[] _frame = new byte[width * height * 4];
        private long _count;

        public override SKImage? Next(out TimeSpan time)
        {
            time = start + TimeSpan.FromSeconds(_count / rate);
            int got = 0;
            while (got < _frame.Length)
            {
                int read = _out.Read(_frame, got, _frame.Length - got);
                if (read == 0)
                    return null;
                got += read;
            }
            _count++;
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(_frame, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                return SKImage.FromPixelCopy(info, handle.AddrOfPinnedObject(), width * 4);
            }
            finally
            {
                handle.Free();
            }
        }

        public override void Dispose() => Stop(process);
    }
}
