using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MagPlaySid.Video;

/// <summary>A line of subtitles: shown from <see cref="Start"/> to <see cref="End"/>, in seconds of the film.</summary>
internal readonly record struct Cue(double Start, double End, string Text);

/// <summary>
/// Subtitles of one language or kind: from a file beside the film or chosen by the user - .srt,
/// .vtt, .ass or .ssa - or from the film itself, an MKV's text subtitles. Shown by MagPlaySID
/// itself over the picture.
/// </summary>
internal sealed class SubtitleTrack(string key, string name)
{
    private readonly List<Cue> _cues = [];
    private bool _sorted = true;

    /// <summary>What it is kept by when chosen: "file:" and its path, or "mkv:" and its track.</summary>
    public string Key { get; } = key;

    public string Name { get; } = name;

    /// <summary>Shown without being chosen: a file named as the film, or subtitles the film forces.</summary>
    public bool Default { get; init; }

    public int Count
    {
        get
        {
            lock (_cues)
                return _cues.Count;
        }
    }

    public void Add(Cue cue)
    {
        lock (_cues)
        {
            if (_cues.Count > 0 && cue.Start < _cues[^1].Start)
                _sorted = false;
            _cues.Add(cue);
        }
    }

    /// <summary>A line given its true end, once that is known.</summary>
    public void Replace(Cue old, Cue now)
    {
        lock (_cues)
        {
            int at = _cues.LastIndexOf(old);
            if (at >= 0)
                _cues[at] = now;
        }
    }

    public void AddRange(IEnumerable<Cue> cues)
    {
        foreach (var cue in cues)
            Add(cue);
    }

    /// <summary>The lines shown at <paramref name="seconds"/>, one under another, or null.</summary>
    public string? At(double seconds)
    {
        lock (_cues)
        {
            if (!_sorted)
            {
                _cues.Sort((a, b) => a.Start.CompareTo(b.Start));
                _sorted = true;
            }
            int low = 0, high = _cues.Count - 1, last = -1;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                if (_cues[middle].Start <= seconds)
                {
                    last = middle;
                    low = middle + 1;
                }
                else
                    high = middle - 1;
            }
            if (last < 0)
                return null;
            // Lines may overlap: those still shown among the few before.
            StringBuilder? text = null;
            for (int i = Math.Max(0, last - 8); i <= last; i++)
            {
                var cue = _cues[i];
                if (cue.End > seconds && cue.Text.Length > 0)
                    (text ??= new StringBuilder()).Append(text.Length > 0 ? "\n" : "").Append(cue.Text);
            }
            return text?.ToString();
        }
    }
}

/// <summary>Subtitle files read: SubRip (.srt), WebVTT (.vtt) and SubStation Alpha (.ass, .ssa).</summary>
internal static partial class SubtitleFiles
{
    public static readonly string[] Extensions = [".srt", ".vtt", ".ass", ".ssa"];

    /// <summary>The subtitle files beside a film named as it is: "Film.srt", "Film.sv.srt", "Film.English.ass".</summary>
    public static IEnumerable<SubtitleTrack> Beside(string film)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(film)) ?? ".";
        string name = Path.GetFileNameWithoutExtension(film);
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(folder, name + "*").Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).Order().ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (string file in files)
        {
            string middle = Path.GetFileNameWithoutExtension(file)[name.Length..].Trim('.', ' ', '_', '-');
            if (Path.GetFileNameWithoutExtension(file).Length > name.Length && !".-_ ".Contains(Path.GetFileNameWithoutExtension(file)[name.Length]))
                continue;
            var track = Read(file, middle.Length == 0);
            if (track is not null)
                yield return track;
        }
    }

    /// <summary>A subtitle file as a track, or null when it cannot be read.</summary>
    public static SubtitleTrack? Read(string file, bool shown = false)
    {
        string text;
        try
        {
            text = Decode(File.ReadAllBytes(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        string extension = Path.GetExtension(file).ToLowerInvariant();
        var cues = extension is ".ass" or ".ssa" ? ParseAss(text) : ParseSrt(text);
        if (cues.Count == 0)
            return null;
        string middle = Path.GetFileNameWithoutExtension(file);
        string? language = middle.Contains('.') ? Languages.Name(middle[(middle.LastIndexOf('.') + 1)..]) : null;
        string name = language is not null && language.Length > 3 ? $"{language} ({Path.GetFileName(file)})" : Path.GetFileName(file);
        var track = new SubtitleTrack("file:" + Path.GetFullPath(file), name) { Default = shown };
        track.AddRange(cues);
        return track;
    }

    /// <summary>Text in UTF-8, or UTF-16 with its mark, or else the Western code page most older subtitle files are in.</summary>
    private static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
            return new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true).ReadToEnd();
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    [GeneratedRegex(@"(?:(\d+):)?(\d{1,2}):(\d{2})[,.](\d{1,3})\s*-->\s*(?:(\d+):)?(\d{1,2}):(\d{2})[,.](\d{1,3})")]
    private static partial Regex TimeLine();

    [GeneratedRegex(@"<[^>]*>|\{\\[^}]*\}")]
    private static partial Regex Markup();

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex AssMarkup();

    /// <summary>SubRip and WebVTT: a time line, then the lines shown, until a blank line.</summary>
    public static List<Cue> ParseSrt(string text)
    {
        var cues = new List<Cue>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var match = TimeLine().Match(lines[i]);
            if (!match.Success)
                continue;
            double start = Seconds(match, 1), end = Seconds(match, 5);
            var shown = new StringBuilder();
            while (i + 1 < lines.Length && lines[i + 1].Trim().Length > 0 && !TimeLine().IsMatch(lines[i + 1]))
            {
                i++;
                shown.Append(shown.Length > 0 ? "\n" : "").Append(lines[i].Trim());
            }
            string clean = CleanSrt(shown.ToString());
            if (end > start)
                cues.Add(new Cue(start, end, clean));
        }
        return cues;
    }

    private static double Seconds(Match match, int from)
    {
        double hours = match.Groups[from].Success ? double.Parse(match.Groups[from].Value, CultureInfo.InvariantCulture) : 0;
        string fraction = match.Groups[from + 3].Value.PadRight(3, '0');
        return (hours * 3600) + (int.Parse(match.Groups[from + 1].Value, CultureInfo.InvariantCulture) * 60)
             + int.Parse(match.Groups[from + 2].Value, CultureInfo.InvariantCulture) + (int.Parse(fraction, CultureInfo.InvariantCulture) / 1000.0);
    }

    /// <summary>Italics, colours and placings taken out: the words are shown plainly.</summary>
    public static string CleanSrt(string text) => System.Net.WebUtility.HtmlDecode(Markup().Replace(text, "")).Trim();

    /// <summary>A SubStation line's own words: its codes in braces taken out, its line breaks kept.</summary>
    public static string CleanAss(string text) =>
        AssMarkup().Replace(text, "").Replace("\\N", "\n").Replace("\\n", "\n").Replace("\\h", " ").Trim();

    /// <summary>SubStation Alpha: the [Events] section's Dialogue lines, read by its Format line.</summary>
    public static List<Cue> ParseAss(string text)
    {
        var cues = new List<Cue>();
        int startField = 1, endField = 2, fields = 10;
        bool events = false;
        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith('['))
            {
                events = line.Equals("[Events]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!events)
                continue;
            if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
            {
                var names = line[7..].Split(',').Select(n => n.Trim().ToLowerInvariant()).ToList();
                fields = names.Count;
                startField = Math.Max(0, names.IndexOf("start"));
                endField = Math.Max(0, names.IndexOf("end"));
            }
            else if (line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line[9..].Split(',', fields);
                if (parts.Length < fields || AssTime(parts[startField]) is not { } start || AssTime(parts[endField]) is not { } end)
                    continue;
                string shown = CleanAss(parts[^1]);
                if (end > start && shown.Length > 0)
                    cues.Add(new Cue(start, end, shown));
            }
        }
        return cues;
    }

    private static double? AssTime(string text)
    {
        var parts = text.Trim().Split(':');
        if (parts.Length != 3)
            return null;
        return int.TryParse(parts[0], CultureInfo.InvariantCulture, out int h) && int.TryParse(parts[1], CultureInfo.InvariantCulture, out int m)
            && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double s)
            ? (h * 3600) + (m * 60) + s
            : null;
    }
}

/// <summary>
/// An MKV film's own text subtitles - SubRip, SubStation and WebVTT tracks - read from the file
/// as it plays. Only each block's track number is read for the picture and sound; the rest is
/// gone past. Picture subtitles (DVD and Blu-ray) are not read.
/// </summary>
internal static class MkvSubtitles
{
    private const uint Segment = 0x18538067, Cluster = 0x1F43B675, BlockGroup = 0xA0, Tracks = 0x1654AE6B, Info = 0x1549A966;
    private const uint ClusterTime = 0xE7, SimpleBlock = 0xA3, Block = 0xA1, BlockDuration = 0x9B;

    public static bool Looks(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mkv" or ".webm" or ".mka" or ".mk3d";

    /// <summary>The film's subtitle tracks, given to <paramref name="found"/> as soon as they are
    /// known and filled as the file is read on.</summary>
    public static void Read(string path, Action<IReadOnlyList<SubtitleTrack>> found, CancellationToken cancel)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 16384);
        var reader = new Ebml(file);
        var tracks = new Dictionary<ulong, (SubtitleTrack Track, bool Ass)>();
        double scale = 1e-6;
        long clusterTime = 0;
        bool told = false;
        // The line last read in a block group, its duration coming after it.
        (SubtitleTrack Track, Cue Cue)? lastBlock = null;
        long end = file.Length;
        while (file.Position < end && !cancel.IsCancellationRequested)
        {
            if (!reader.TryElement(out uint id, out long size))
                break;
            long data = file.Position;
            switch (id)
            {
                case Segment or Cluster or BlockGroup:
                    if (id == Cluster && !told)
                    {
                        // The tracks come before the first cluster: none to read, nothing more to do.
                        told = true;
                        found(tracks.Values.Select(t => t.Track).ToList());
                        if (tracks.Count == 0)
                            return;
                    }
                    lastBlock = null;
                    continue;
                case Info:
                    scale = InfoScale(reader.Bytes(size)) / 1e9;
                    break;
                case Tracks:
                    foreach (var (number, track, ass) in ReadTracks(reader.Bytes(size)))
                        tracks[number] = (track, ass);
                    break;
                case ClusterTime:
                    clusterTime = (long)Ebml.Unsigned(reader.Bytes(size));
                    break;
                case SimpleBlock or Block:
                {
                    ulong number = reader.Number(out int used);
                    if (tracks.TryGetValue(number, out var subtitle) && size - used >= 3)
                    {
                        var rest = reader.Bytes(size - used);
                        short relative = (short)((rest[0] << 8) | rest[1]);
                        // Laced blocks - several lines in one - are not used for subtitles.
                        if ((rest[2] & 0x06) == 0)
                        {
                            string raw = Encoding.UTF8.GetString(rest, 3, rest.Length - 3);
                            string text = subtitle.Ass ? SubtitleFiles.CleanAss(AssText(raw)) : SubtitleFiles.CleanSrt(raw);
                            double start = (clusterTime + relative) * scale;
                            // Until its duration says, or a few seconds.
                            var cue = new Cue(start, start + 4, text);
                            subtitle.Track.Add(cue);
                            lastBlock = (subtitle.Track, cue);
                        }
                    }
                    else
                        lastBlock = null;
                    break;
                }
                case BlockDuration:
                    if (lastBlock is { } block)
                    {
                        double length = Ebml.Unsigned(reader.Bytes(size)) * scale;
                        block.Track.Replace(block.Cue, block.Cue with { End = block.Cue.Start + length });
                        lastBlock = null;
                    }
                    break;
            }
            if (size < 0)
                break;
            if (file.Position != data + size)
                file.Position = data + size;
        }
        if (!told)
            found(tracks.Values.Select(t => t.Track).ToList());
    }

    /// <summary>Each soundtrack's first moment in seconds, in the order of the film's tracks - read
    /// from the first few clusters; 0 for one not found there.</summary>
    public static IReadOnlyList<double> FirstSoundTimes(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 16384);
        var reader = new Ebml(file);
        var sound = new List<ulong>();
        var delays = new Dictionary<ulong, double>();
        var first = new Dictionary<ulong, double>();
        double scale = 1e-6;
        long clusterTime = 0;
        int clusters = 0;
        while (file.Position < file.Length)
        {
            if (!reader.TryElement(out uint id, out long size))
                break;
            long data = file.Position;
            switch (id)
            {
                case Segment or BlockGroup:
                    continue;
                case Cluster:
                    if (++clusters > 8 || (sound.Count > 0 && first.Count == sound.Count))
                        return sound.Select(n => first.GetValueOrDefault(n)).ToList();
                    continue;
                case Info:
                    scale = InfoScale(reader.Bytes(size)) / 1e9;
                    break;
                case Tracks:
                    foreach (var (number, delay) in SoundTracks(reader.Bytes(size)))
                    {
                        sound.Add(number);
                        delays[number] = delay;
                    }
                    if (sound.Count == 0)
                        return [];
                    break;
                case ClusterTime:
                    clusterTime = (long)Ebml.Unsigned(reader.Bytes(size));
                    break;
                case SimpleBlock or Block:
                {
                    ulong number = reader.Number(out int used);
                    if (sound.Contains(number) && !first.ContainsKey(number) && size - used >= 2)
                    {
                        var rest = reader.Bytes(2);
                        // Heard from its codec's delay on - the encoder's lead-in, which the file says to leave out.
                        first[number] = ((clusterTime + (short)((rest[0] << 8) | rest[1])) * scale) - delays.GetValueOrDefault(number);
                    }
                    break;
                }
            }
            if (size < 0)
                break;
            file.Position = data + size;
        }
        return sound.Select(n => first.GetValueOrDefault(n)).ToList();
    }

    /// <summary>The soundtracks' numbers, and each one's codec delay in seconds.</summary>
    private static List<(ulong Number, double Delay)> SoundTracks(byte[] tracks)
    {
        var numbers = new List<(ulong, double)>();
        var reader = new Ebml(new MemoryStream(tracks));
        while (reader.TryElement(out uint id, out long size))
        {
            var entry = reader.Bytes(size);
            if (id != 0xAE)
                continue;
            ulong number = 0, type = 0, delay = 0;
            var fields = new Ebml(new MemoryStream(entry));
            while (fields.TryElement(out uint field, out long length))
            {
                var value = fields.Bytes(length);
                if (field == 0xD7)
                    number = Ebml.Unsigned(value);
                else if (field == 0x83)
                    type = Ebml.Unsigned(value);
                else if (field == 0x56AA)
                    delay = Ebml.Unsigned(value);
            }
            if (type == 2)
                numbers.Add((number, delay / 1e9));
        }
        return numbers;
    }

    /// <summary>A SubStation block's line: its read order, layer, style, name, margins and effect come first.</summary>
    private static string AssText(string raw)
    {
        int at = 0;
        for (int i = 0; i < 8 && at >= 0; i++)
            at = raw.IndexOf(',', at) is var comma and >= 0 ? comma + 1 : -1;
        return at > 0 ? raw[at..] : raw;
    }

    private static double InfoScale(byte[] info)
    {
        var reader = new Ebml(new MemoryStream(info));
        while (reader.TryElement(out uint id, out long size))
        {
            var bytes = reader.Bytes(size);
            if (id == 0x2AD7B1)
                return Ebml.Unsigned(bytes);
        }
        return 1_000_000;
    }

    private static IEnumerable<(ulong Number, SubtitleTrack Track, bool Ass)> ReadTracks(byte[] tracks)
    {
        var reader = new Ebml(new MemoryStream(tracks));
        int count = 0;
        while (reader.TryElement(out uint id, out long size))
        {
            var entry = reader.Bytes(size);
            if (id != 0xAE)
                continue;
            ulong number = 0, type = 0, forced = 0;
            string codec = "", language = "eng", name = "";
            var fields = new Ebml(new MemoryStream(entry));
            while (fields.TryElement(out uint field, out long length))
            {
                var value = fields.Bytes(length);
                switch (field)
                {
                    case 0xD7: number = Ebml.Unsigned(value); break;
                    case 0x83: type = Ebml.Unsigned(value); break;
                    case 0x86: codec = Encoding.ASCII.GetString(value).TrimEnd('\0'); break;
                    case 0x22B59C: language = Encoding.ASCII.GetString(value).TrimEnd('\0'); break;
                    case 0x22B59D: language = Encoding.ASCII.GetString(value).TrimEnd('\0'); break;
                    case 0x536E: name = Encoding.UTF8.GetString(value).TrimEnd('\0'); break;
                    case 0x55AA: forced = Ebml.Unsigned(value); break;
                }
            }
            if (type != 0x11 || !codec.StartsWith("S_TEXT/", StringComparison.Ordinal))
                continue;
            count++;
            string title = $"Track {count}";
            if (Languages.Name(language) is { } spoken)
                title += $" - {spoken}";
            if (name.Length > 0)
                title += $" ({name})";
            bool ass = codec is "S_TEXT/ASS" or "S_TEXT/SSA";
            yield return (number, new SubtitleTrack($"mkv:{number}", title) { Default = forced == 1 }, ass);
        }
    }

    /// <summary>EBML, the build of an MKV file: each element its number, its length, then its contents.</summary>
    private sealed class Ebml(Stream stream)
    {
        public bool TryElement(out uint id, out long size)
        {
            (id, size) = (0, 0);
            int first = stream.ReadByte();
            if (first <= 0)
                return false;
            int length = LeadingZeros(first) + 1;
            if (length > 4)
                return false;
            id = (uint)first;
            for (int i = 1; i < length; i++)
            {
                int b = stream.ReadByte();
                if (b < 0)
                    return false;
                id = (id << 8) | (uint)b;
            }
            ulong value = Number(out int used);
            // All ones: of a length not said - read on into it.
            size = value == (1UL << (7 * used)) - 1 ? -1 : (long)value;
            return used > 0;
        }

        /// <summary>A number of one to eight bytes, its length told by its first.</summary>
        public ulong Number(out int used)
        {
            int first = stream.ReadByte();
            if (first <= 0)
            {
                used = 0;
                return 0;
            }
            used = LeadingZeros(first) + 1;
            ulong value = (ulong)(first & (0xFF >> used));
            for (int i = 1; i < used; i++)
                value = (value << 8) | (uint)Math.Max(0, stream.ReadByte());
            return value;
        }

        public byte[] Bytes(long size)
        {
            if (size < 0 || size > 64 << 20)
                throw new InvalidDataException("An MKV element too large to be subtitles");
            var bytes = new byte[size];
            stream.ReadExactly(bytes);
            return bytes;
        }

        public static ulong Unsigned(byte[] bytes)
        {
            ulong value = 0;
            foreach (byte b in bytes)
                value = (value << 8) | b;
            return value;
        }

        private static int LeadingZeros(int b)
        {
            int zeros = 0;
            for (int mask = 0x80; mask > 0 && (b & mask) == 0; mask >>= 1)
                zeros++;
            return zeros;
        }
    }
}
