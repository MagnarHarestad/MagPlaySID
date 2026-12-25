using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SharpCompress.Readers;

namespace MagPlaySid.Dj;

/// <summary>
/// The DJ voice's files: the speech engine - sherpa-onnx with ONNX Runtime, and piper-phonemize with
/// espeak-ng built in - and Piper's LJ Speech voice. None of it comes with MagPlaySID: it is
/// downloaded when the user asks, each file from the one place it is published and checked against
/// the checksum here, into a folder of its own in the user's data - Voice, beside settings.json -
/// with the licences it comes under. Put together beside that folder and moved into place whole, so a
/// download cut short leaves nothing that looks installed.
/// </summary>
internal static class VoiceFiles
{
    /// <summary>The voice's folder.</summary>
    public static string Folder => Path.Combine(Settings.Folder, "Voice");

    /// <summary>The engine's libraries.</summary>
    public static string EngineFolder => Path.Combine(Folder, "engine");

    /// <summary>The voice model, its tokens and espeak-ng's data.</summary>
    public static string VoiceFolder => Path.Combine(Folder, "voice");

    /// <summary>Written last: the folder is whole.</summary>
    private static string Ready => Path.Combine(Folder, "ready.txt");

    /// <summary>What is installed now: a different one is downloaded again.</summary>
    private const string Edition = "sherpa-onnx 2.0.3, piper-phonemize 1.6.1, en_US-ljspeech-medium";

    /// <summary>Whether the voice is downloaded, whole and of this edition.</summary>
    public static bool Installed => IsReady(Ready, Edition);

    /// <summary>Kokoro's voices: a folder of their own beside the engine's, downloaded when one of them
    /// is first chosen - the engine and LJ Speech with them, if they are not yet.</summary>
    public static string KokoroFolder => Path.Combine(Settings.Folder, "VoiceKokoro");

    private static string KokoroReady => Path.Combine(KokoroFolder, "ready.txt");

    private const string KokoroEdition = "kokoro-int8-multi-lang-v1_0";

    /// <summary>Whether Kokoro's voices are downloaded, whole - and the engine they need.</summary>
    public static bool KokoroInstalled => Installed && IsReady(KokoroReady, KokoroEdition);

    private static bool IsReady(string ready, string edition)
    {
        try
        {
            return File.Exists(ready) && File.ReadAllText(ready).Trim() == edition;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>One file to download: where from, how large and its SHA-256, and what of it is kept.</summary>
    private sealed record Part(string Name, string Url, long Size, string Sha256, bool Voice);

    private const string Nuget = "https://api.nuget.org/v3-flatcontainer/";
    private const string Sherpa = "org.k2fsa.sherpa.onnx.runtime.";
    private const string Phonemize = "com.github.csukuangfj.piper.phonemize.runtime.";

    private static Part SherpaPart(string rid, long size, string sha256) =>
        new($"sherpa-onnx ({rid})", $"{Nuget}{Sherpa}{rid}/2.0.3/{Sherpa}{rid}.2.0.3.nupkg", size, sha256, false);

    private static Part PhonemizePart(string rid, long size, string sha256) =>
        new($"piper-phonemize ({rid})", $"{Nuget}{Phonemize}{rid}/1.6.1/{Phonemize}{rid}.1.6.1.nupkg", size, sha256, false);

    private static readonly Dictionary<string, Part[]> Engines = new()
    {
        ["win-x64"] = [SherpaPart("win-x64", 8691737, "81700a55c167e09500ee0f528bfc333e97f052faffe58bc8be78779ad90dc3cf"),
                       PhonemizePart("win-x64", 402381, "5e38ca6b4f5d5d21e6bdee5a838c6822190f0741b8d46699b07782dbcc0bebb5")],
        ["win-arm64"] = [SherpaPart("win-arm64", 8276701, "a7cc90b3365da66eb2cbf9d7249d7fe170a60b85329ceba3f19099307039589d"),
                         PhonemizePart("win-arm64", 378747, "2d2bda276b3ee41d3fa9e27ed8c3b82c71dbaea91476a57e51bb8171b05e91ab")],
        ["osx-x64"] = [SherpaPart("osx-x64", 11361753, "32ac378f24aea9ff7011f33c5504dacfb88a5c5c49013ab43aec9d4faa9e9456"),
                       PhonemizePart("osx-x64", 267353, "7b4a83d15fd54f345ffe67c6e4b9373d645055c76940e00f64a68d736ed0bfe9")],
        ["osx-arm64"] = [SherpaPart("osx-arm64", 10147091, "2e4496308379301ea3b652729cfc0678e945a93005332b485bff4cc9ef259955"),
                         PhonemizePart("osx-arm64", 261158, "98267fc3b11f78fb9510f74e2766e921e4c57446eced30bc8f465ac51287fd63")],
        ["linux-x64"] = [SherpaPart("linux-x64", 11096070, "37b89343871d7da3d508488e88e15cd8064f3d205808ed3b2753afe830546378"),
                         PhonemizePart("linux-x64", 320786, "f1af46add541ff6b2616feea48a3baf684e9811a2df5430c5d13216007abacf1")],
        ["linux-arm64"] = [SherpaPart("linux-arm64", 13913805, "5dc2b3638f524c3d6957e7f86fdd547bfcd52f99bd4607e82d2841713f095fc3"),
                           PhonemizePart("linux-arm64", 311362, "d5016dd226e5d0be16410e6cd363e071720dcd266b2feebf58857fd1ecafd575")],
    };

    private static readonly Part VoicePart = new("the LJ Speech voice",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/vits-piper-en_US-ljspeech-medium.tar.bz2",
        67169893, "3dfb4b759d8be032a4903a9538d128b0fda2a06ab1de6cbc2d93a97e2dd83dba", true);

    /// <summary>Kokoro-82M v1.0, its weights in 8 bits, with all its speakers - sherpa-onnx's packing.</summary>
    private static readonly Part KokoroPart = new("Kokoro's voices",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/kokoro-int8-multi-lang-v1_0.tar.bz2",
        132353410, "72c347230107ef8a31098ec4d468a605244beef5f1ed00db97efa13518800653", true);

    /// <summary>What of Kokoro's archive is kept: the model, its speakers and tokens, the English
    /// lexicons and espeak-ng's data sherpa-onnx asks for, the licence - not its Chinese.</summary>
    private static bool KokoroKeeps(string file) =>
        file is "model.int8.onnx" or "voices.bin" or "tokens.txt" or "lexicon-us-en.txt" or "lexicon-gb-en.txt" or "LICENSE" or "README.md"
        || file.StartsWith("espeak-ng-data/", StringComparison.Ordinal);

    /// <summary>This computer's system and processor as NuGet names them; null for one there is no engine for.</summary>
    public static string? Platform
    {
        get
        {
            string? os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : OperatingSystem.IsLinux() ? "linux" : null;
            string? cpu = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                _ => null,
            };
            return os is null || cpu is null ? null : $"{os}-{cpu}";
        }
    }

    /// <summary>Whether there is an engine for this computer to download.</summary>
    public static bool Available => Platform is { } rid && Engines.ContainsKey(rid);

    /// <summary>How much is to be downloaded, in bytes: the engine and LJ Speech if they are not yet,
    /// and - <paramref name="kokoro"/> - Kokoro's voices.</summary>
    public static long DownloadSize(bool kokoro = false) => ToDownload(kokoro).Sum(p => p.Size);

    private static List<Part> ToDownload(bool kokoro)
    {
        var parts = new List<Part>();
        if (!Installed && Platform is { } rid && Engines.TryGetValue(rid, out var engine))
            parts.AddRange([.. engine, VoicePart]);
        if (kokoro && !IsReady(KokoroReady, KokoroEdition))
            parts.Add(KokoroPart);
        return parts;
    }

    /// <summary>The engine's libraries by the names they are loaded by: ONNX Runtime first, which
    /// sherpa-onnx needs.</summary>
    public static (string OnnxRuntime, string Sherpa, string Phonemize) Libraries
    {
        get
        {
            string Lib(string name) => Path.Combine(EngineFolder, OperatingSystem.IsWindows() ? $"{name}.dll"
                : OperatingSystem.IsMacOS() ? $"lib{name}.dylib" : $"lib{name}.so");
            return (Lib("onnxruntime"), Lib("sherpa-onnx-c-api"), Lib("piper_phonemize_core"));
        }
    }

    /// <summary>
    /// The engine and the voice downloaded, if they are not yet - and <paramref name="kokoro"/>, Kokoro's
    /// voices - checked, unpacked and moved into place, what is being done told as it goes with how
    /// far, 0-1, through all of it. Throws <see cref="MusicSourceException"/> saying why when a file
    /// cannot be had or is not what it should be; nothing is left behind then, or when it is cancelled.
    /// </summary>
    public static async Task InstallAsync(IProgress<(string Step, double Part)> progress, CancellationToken cancel, bool kokoro = false)
    {
        if (Platform is not { } rid || !Engines.ContainsKey(rid))
            throw new MusicSourceException("there is no speech engine for this computer's system and processor");
        var parts = ToDownload(kokoro);
        // Unpacking a voice - bzip2 - takes as long as downloading it, or longer on a fast line: it has as much of the bar.
        static long Unpacking(Part part) => part.Voice ? part.Size : 0;
        long total = Math.Max(1, parts.Sum(p => p.Size + Unpacking(p))), before = 0;
        bool engine = parts.Contains(VoicePart), voices = parts.Contains(KokoroPart);

        string building = Folder + ".part", kokoroBuilding = KokoroFolder + ".part";
        string downloads = Path.Combine(Settings.Folder, "Voice.download");
        try
        {
            DeleteFolder(building);
            DeleteFolder(kokoroBuilding);
            if (engine)
                Directory.CreateDirectory(Path.Combine(building, "engine"));
            Directory.CreateDirectory(downloads);
            foreach (var part in parts)
            {
                string file = Path.Combine(downloads, Path.GetFileName(new Uri(part.Url).AbsolutePath));
                long start = before;
                var told = new Progress<double>(p => progress.Report(($"Downloading {part.Name}...", (start + p * part.Size) / total)));
                if (!(File.Exists(file) && await MatchesAsync(file, part, cancel)))
                {
                    await MusicWeb.DownloadAsync(part.Name, part.Url, file, told, cancel);
                    if (!await MatchesAsync(file, part, cancel))
                    {
                        File.Delete(file);
                        throw new MusicSourceException($"{part.Name} did not download as it should - its checksum is not the one expected");
                    }
                }
                before += part.Size;
                string step = $"Unpacking {part.Name}...";
                progress.Report((step, (double)before / total));
                long unpacked = before, unpacking = Unpacking(part);
                void Unpacked(double p) => progress.Report((step, (unpacked + p * unpacking) / total));
                await Task.Run(() =>
                {
                    if (part == KokoroPart)
                        UnpackVoice(file, kokoroBuilding, KokoroKeeps, ["model.int8.onnx", "voices.bin", "tokens.txt", "lexicon-us-en.txt"], Unpacked, cancel);
                    else if (part.Voice)
                        UnpackVoice(file, Path.Combine(building, "voice"), _ => true, ["en_US-ljspeech-medium.onnx", "tokens.txt"], Unpacked, cancel);
                    else
                        UnpackLibraries(file, rid, Path.Combine(building, "engine"));
                }, cancel);
                before += unpacking;
            }

            if (engine)
            {
                foreach (var name in LicenceFiles)
                    await File.WriteAllBytesAsync(Path.Combine(building, name), Resource(name), cancel);
                await File.WriteAllTextAsync(Path.Combine(building, "ready.txt"), Edition, cancel);
            }
            if (voices)
                await File.WriteAllTextAsync(Path.Combine(kokoroBuilding, "ready.txt"), KokoroEdition, cancel);

            progress.Report(("Putting it in place...", 1));
            // The voice in use is let go of before its files are taken away - and started again with Kokoro's.
            VoiceEngine.Shared.Stop();
            if (engine)
            {
                DeleteFolder(Folder);
                Directory.Move(building, Folder);
            }
            if (voices)
            {
                DeleteFolder(KokoroFolder);
                Directory.Move(kokoroBuilding, KokoroFolder);
            }
            DeleteFolder(downloads);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException
                                   || ex.GetType().Namespace?.StartsWith("SharpCompress", StringComparison.Ordinal) == true)
        {
            throw new MusicSourceException($"the voice could not be put in place: {ex.Message}");
        }
        finally
        {
            DeleteFolder(building);
            DeleteFolder(kokoroBuilding);
        }
    }

    /// <summary>The voices and the engine taken off the computer; why not, when their files cannot be deleted.</summary>
    public static string? Remove()
    {
        VoiceEngine.Shared.Stop();
        try
        {
            if (Directory.Exists(KokoroFolder))
                Directory.Delete(KokoroFolder, recursive: true);
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
            DeleteFolder(Path.Combine(Settings.Folder, "Voice.download"));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private static async Task<bool> MatchesAsync(string file, Part part, CancellationToken cancel)
    {
        if (new FileInfo(file).Length != part.Size)
            return false;
        await using var stream = File.OpenRead(file);
        var hash = await SHA256.HashDataAsync(stream, cancel);
        return Convert.ToHexString(hash).Equals(part.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A NuGet runtime package's native libraries for this computer, and nothing else of it.</summary>
    private static void UnpackLibraries(string nupkg, string rid, string into)
    {
        string native = $"runtimes/{rid}/native/";
        using var zip = ZipFile.OpenRead(nupkg);
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith(native, StringComparison.Ordinal) || entry.Name.Length == 0 || entry.FullName.Length != native.Length + entry.Name.Length)
                continue;
            string to = Path.Combine(into, entry.Name);
            entry.ExtractToFile(to, overwrite: true);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(to, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                                         | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    /// <summary>A voice's archive unpacked - its one folder's files that <paramref name="keeps"/> wants
    /// straight into <paramref name="into"/>, none outside it - how far through it, 0-1, told as it
    /// goes; an archive without each of <paramref name="needed"/> is not the voice's.</summary>
    private static void UnpackVoice(string archive, string into, Func<string, bool> keeps, string[] needed, Action<double> told, CancellationToken cancel)
    {
        string root = Path.GetFullPath(into) + Path.DirectorySeparatorChar;
        using var stream = new Told(File.OpenRead(archive), told);
        using var reader = ReaderFactory.OpenReader(stream, new ReaderOptions());
        stream.Unpacking = true;
        while (reader.MoveToNextEntry())
        {
            cancel.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            if (entry.IsDirectory || entry.Key is not { } key)
                continue;
            // vits-piper-en_US-ljspeech-medium/espeak-ng-data/en_dict -> espeak-ng-data/en_dict
            int slash = key.IndexOf('/');
            if (slash < 0 || !keeps(key[(slash + 1)..]))
                continue;
            string to = Path.GetFullPath(Path.Combine(into, key[(slash + 1)..]));
            if (!to.StartsWith(root, StringComparison.Ordinal))
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            using var file = File.Create(to);
            reader.WriteEntryTo(file);
        }
        if (!needed.All(file => File.Exists(Path.Combine(into, file))))
            throw new InvalidDataException("the voice's archive does not hold the voice");
    }

    /// <summary>A file read through, how far into it told every half megabyte - the voice's archive is
    /// mostly one file, its model, so telling it file by file would not move.</summary>
    private sealed class Told(FileStream file, Action<double> told) : Stream
    {
        private long _toldAt;

        /// <summary>Set once the archive has been opened. It is read through to its end as it is, only to
        /// tell what kind it is: told then, the bar stood at 100% while all of it was still to be unpacked.</summary>
        public bool Unpacking { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = file.Read(buffer, offset, count);
            if (Unpacking && file.Position - _toldAt >= 1 << 19)
            {
                _toldAt = file.Position;
                told(file.Position / (double)file.Length);
            }
            return read;
        }

        // Seekable: SharpCompress reads ahead to tell the archive's kind, and goes back after - further
        // into Kokoro's archive than its own buffer holds.
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => file.Length;
        public override long Position { get => file.Position; set => file.Position = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => file.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                file.Dispose();
            base.Dispose(disposing);
        }
    }

    private static readonly string[] LicenceFiles = ["README.txt", "sherpa-onnx-LICENSE.txt", "onnxruntime-LICENSE.txt", "GPL-3.0.txt"];

    private static byte[] Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Voice." + name)
                           ?? throw new InvalidOperationException($"the licence file {name} is not in MagPlaySID");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
