using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MagPlaySid;
using MagSid.Playback;

// Makes src/MagPlaySID/Hvsc.index from a copy of HVSC: each tune's title, composer, release and music
// player from its file, and each song's length from HVSC's own list. Nothing is played: what a song sounds
// like is kept by the app when it is played there. Run it when a new HVSC is out, a few minutes:
//
//   dotnet run --project tools/HvscIndex -c Release -- <folder of C64Music>
string root = args.FirstOrDefault() ?? throw new ArgumentException("Where is HVSC? Give the folder C64Music.");
string output = Path.Combine(FindRepository(), "src", "MagPlaySID", "Hvsc.index");
var listed = ReadList(Path.Combine(root, "DOCUMENTS", "Songlengths.md5"));
var tunes = new Tune?[listed.Count];
int done = 0;
var clock = Stopwatch.StartNew();
var failed = new ConcurrentBag<string>();
Parallel.For(0, listed.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2) }, i =>
{
    // The computer is somebody's to use while this runs.
    Thread.CurrentThread.Priority = ThreadPriority.Lowest;
    var (path, md5, seconds) = listed[i];
    try
    {
        tunes[i] = Read(path, md5, seconds);
    }
    catch (Exception ex) when (ex is IOException or SidPlaybackException or InvalidDataException)
    {
        failed.Add($"{path}: {ex.Message}");
    }
    if (Interlocked.Increment(ref done) % 10000 == 0)
        Console.WriteLine($"{done} tunes, {clock.Elapsed:h\\:mm\\:ss}");
});

foreach (string line in failed)
    Console.WriteLine(line);
var kept = tunes.OfType<Tune>().ToList();
Write(kept, output);
Console.WriteLine($"{kept.Count} tunes, {kept.Sum(t => t.Seconds.Length)} songs in {clock.Elapsed:h\\:mm\\:ss}; {new FileInfo(output).Length:N0} bytes in {output}");

Tune Read(string path, string md5, int[] seconds)
{
    byte[] bytes = File.ReadAllBytes(Path.Combine([root, .. path.Split('/')]));
    // The file must be the one the list names, as it is by that MD5 the app knows it.
    if (!md5.Equals(Convert.ToHexString(MD5.HashData(bytes)), StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException("not the file HVSC's list names");
    var file = SidFile.Parse(bytes);
    return new Tune(Convert.FromHexString(md5)[..HvscIndex.KeyBytes], Line(file.Name), Line(file.Author), Line(file.Released),
                    SidPlayers.Identify(bytes).Player?.Shown ?? "", TuneMachine.Of(bytes, file), Math.Clamp(file.StartSong, 1, seconds.Length), seconds);
}

static string Line(string text) => text.Replace('\n', ' ').Replace('\r', ' ').Trim();

static string FindRepository()
{
    var folder = new DirectoryInfo(AppContext.BaseDirectory);
    while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "MagPlaySID.sln")))
        folder = folder.Parent;
    return folder?.FullName ?? throw new DirectoryNotFoundException("Run this from the repository: MagPlaySID.sln is not above it.");
}

// "; /MUSICIANS/H/Hubbard_Rob/Commando.sid" over each "md5=3:22 1:05.250" line.
static List<(string Path, string Md5, int[] Seconds)> ReadList(string list)
{
    var tunes = new List<(string, string, int[])>();
    string? path = null;
    foreach (string line in File.ReadLines(list, Encoding.Latin1))
    {
        if (line.StartsWith("; /", StringComparison.Ordinal))
            path = line[3..].Trim();
        else if (path is not null && line.IndexOf('=') == 32)
        {
            tunes.Add((path, line[..32], [.. line[33..].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Seconds)]));
            path = null;
        }
    }
    return tunes;
}

static int Seconds(string length)
{
    var parts = length.Split('(')[0].Split(':');
    return (int)Math.Clamp(Math.Round((int.Parse(parts[0], CultureInfo.InvariantCulture) * 60) + double.Parse(parts[1], CultureInfo.InvariantCulture)), 0, ushort.MaxValue);
}

// Laid out as HvscIndex reads it.
static void Write(List<Tune> tunes, string path)
{
    using var file = File.Create(path);
    using var writer = new BinaryWriter(new BrotliStream(file, CompressionLevel.SmallestSize), Encoding.UTF8);
    writer.Write(HvscIndex.Version);
    writer.Write(tunes.Count);
    writer.Write(tunes.Sum(t => t.Seconds.Length));
    foreach (var tune in tunes)
        writer.Write(tune.Key);

    void Texts(IEnumerable<string> lines)
    {
        var bytes = Encoding.UTF8.GetBytes(string.Join('\n', lines));
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    // Numbered in the order they first come, none of them the first, so neighbours have numbers alike.
    ushort[] Numbered(Func<Tune, string> text)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal) { [""] = 0 };
        var column = tunes.Select(t => numbers.TryGetValue(text(t), out int n) ? n : numbers[text(t)] = numbers.Count).ToArray();
        Texts(numbers.OrderBy(n => n.Value).Select(n => n.Key));
        return [.. column.Select(n => checked((ushort)n))];
    }

    void Numbers(IEnumerable<ushort> column)
    {
        foreach (ushort number in column)
            writer.Write(number);
    }

    var authors = Numbered(t => t.Author);
    var releases = Numbered(t => t.Released);
    var players = Numbered(t => t.Player);
    Texts(tunes.Select(t => t.Title));
    Numbers(authors);
    Numbers(releases);
    Numbers(players);
    Numbers(tunes.Select(t => t.Machine.Packed));
    Numbers(tunes.Select(t => (ushort)t.Start));
    Numbers(tunes.Select(t => (ushort)t.Seconds.Length));
    Numbers(tunes.SelectMany(t => t.Seconds).Select(s => (ushort)s));
}

internal sealed record Tune(byte[] Key, string Title, string Author, string Released, string Player, TuneMachine Machine, int Start, int[] Seconds);
