using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LibVLCSharp.Shared;

namespace MagPlaySid.Video;

/// <summary>
/// VLC's engine, which plays the films: none of it comes with MagPlaySID. On Windows and macOS it is
/// downloaded when the user first opens a film - VideoLAN's own package, from NuGet, checked against
/// the checksum here - into a folder of its own in the user's data, Video, beside settings.json. Put
/// together beside that folder and moved into place whole, so a download cut short leaves nothing that
/// looks installed. On Linux the system's own VLC is used: it is installed as any program is there.
/// </summary>
internal static class VideoFiles
{
    /// <summary>The engine's folder.</summary>
    public static string Folder => Path.Combine(Settings.Folder, "Video");

    /// <summary>Written last: the folder is whole.</summary>
    private static string Ready => Path.Combine(Folder, "ready.txt");

    /// <summary>One package to download: where from, how large, its SHA-256, and its folder for each
    /// processor - the part of it kept.</summary>
    private sealed record Package(string Name, string Url, long Size, string Sha256, Dictionary<Architecture, string> Folders, string Edition);

    private const string Nuget = "https://api.nuget.org/v3-flatcontainer/";

    private static readonly Package Windows = new("VLC's engine for Windows",
        $"{Nuget}videolan.libvlc.windows/3.0.24/videolan.libvlc.windows.3.0.24.nupkg",
        145225266, "3da3f37ee2b2b10e5c788d830a3b513658c36521ea1b0f966ed86eb69f41ef3c",
        new() { [Architecture.X64] = "build/x64/", [Architecture.Arm64] = "build/arm64/" },
        "VideoLAN.LibVLC.Windows 3.0.24");

    private static readonly Package Mac = new("VLC's engine for macOS",
        $"{Nuget}videolan.libvlc.mac/3.1.3.2/videolan.libvlc.mac.3.1.3.2.nupkg",
        71668835, "b83faf0e4866a5d8c53e998aec4caafc38d0e8aff9390a2a02d49af4d9757715",
        new() { [Architecture.X64] = "build/macos/osx-x64/", [Architecture.Arm64] = "build/macos/osx-arm64/" },
        "VideoLAN.LibVLC.Mac 3.1.3.2");

    /// <summary>This computer's package, or null: Linux, where the system's VLC is used.</summary>
    private static Package? ForThisComputer =>
        OperatingSystem.IsWindows() ? Windows : OperatingSystem.IsMacOS() ? Mac : null;

    /// <summary>Whether the engine has to be downloaded before a film plays.</summary>
    public static bool NeedsDownload => ForThisComputer is { } package && !IsReady(package);

    /// <summary>Whether there is an engine for this computer's system and processor at all.</summary>
    public static bool Available => ForThisComputer is not { } package
        ? OperatingSystem.IsLinux()
        : package.Folders.ContainsKey(RuntimeInformation.ProcessArchitecture);

    /// <summary>How much is downloaded, in bytes.</summary>
    public static long DownloadSize => ForThisComputer?.Size ?? 0;

    /// <summary>Where the engine's libraries are: on a Mac, the lib folder inside the package's.</summary>
    private static string Libraries => OperatingSystem.IsMacOS() ? Path.Combine(Folder, "lib") : Folder;

    private static bool IsReady(Package package)
    {
        try
        {
            return File.Exists(Ready) && File.ReadAllText(Ready).Trim() == package.Edition;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static readonly object EngineLock = new();
    private static LibVLC? _engine;

    /// <summary>
    /// VLC's engine, loaded the first time it is asked for and kept: one for every film. Throws
    /// <see cref="VideoException"/> saying why when it cannot be had - not downloaded, or on Linux not
    /// installed.
    /// </summary>
    public static LibVLC Engine
    {
        get
        {
            lock (EngineLock)
            {
                if (_engine is not null)
                    return _engine;
                if (NeedsDownload)
                    throw new VideoException("VLC's engine, which plays films, is not downloaded yet");
                try
                {
                    if (ForThisComputer is null)
                    {
                        Core.Initialize();
                    }
                    else
                    {
                        // A Mac's engine finds its plug-ins where its package keeps them, not where a
                        // VLC.app would.
                        if (OperatingSystem.IsMacOS())
                            Environment.SetEnvironmentVariable("VLC_PLUGIN_PATH", Path.Combine(Libraries, "vlc", "plugins"));
                        Core.Initialize(Libraries);
                    }
                    // No title over the picture, no window of its own, no key or mouse of its own:
                    // MagPlaySID shows the picture and answers the keys.
                    _engine = new LibVLC("--quiet", "--no-video-title-show", "--no-osd", "--no-snapshot-preview",
                                         "--no-keyboard-events", "--no-mouse-events", "--no-stats", "--no-lua");
                    return _engine;
                }
                catch (Exception ex) when (ex is VLCException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException
                                                 or InvalidOperationException)
                {
                    throw new VideoException(OperatingSystem.IsLinux()
                        ? "VLC is not installed - install it from the system's software, then open the film again"
                        : $"VLC's engine could not be started: {ex.Message}");
                }
            }
        }
    }

    /// <summary>
    /// The engine downloaded, checked, unpacked and moved into place, what is being done told as it
    /// goes with how far, 0-1. Throws <see cref="MusicSourceException"/> saying why when it cannot be
    /// had or is not what it should be; nothing is left behind then, or when it is cancelled.
    /// </summary>
    public static async Task InstallAsync(IProgress<(string Step, double Part)> progress, CancellationToken cancel)
    {
        if (ForThisComputer is not { } package || !package.Folders.TryGetValue(RuntimeInformation.ProcessArchitecture, out var inside))
            throw new MusicSourceException("there is no VLC engine to download for this computer's system and processor");
        string building = Folder + ".part";
        string download = Path.Combine(Settings.Folder, "Video.download");
        try
        {
            DeleteFolder(building);
            Directory.CreateDirectory(building);
            Directory.CreateDirectory(Path.GetDirectoryName(download)!);
            // Unpacking takes a fifth of the bar: a few hundred files.
            var told = new Progress<double>(p => progress.Report(($"Downloading {package.Name}...", p * 0.8)));
            if (!(File.Exists(download) && await MatchesAsync(download, package, cancel)))
            {
                await MusicWeb.DownloadAsync(package.Name, package.Url, download, told, cancel);
                if (!await MatchesAsync(download, package, cancel))
                {
                    File.Delete(download);
                    throw new MusicSourceException($"{package.Name} did not download as it should - its checksum is not the one expected");
                }
            }
            progress.Report(($"Unpacking {package.Name}...", 0.8));
            await Task.Run(() => Unpack(download, inside, building, p => progress.Report(($"Unpacking {package.Name}...", 0.8 + (p * 0.2))), cancel), cancel);
            await File.WriteAllTextAsync(Path.Combine(building, "README.txt"), Notice, cancel);
            await File.WriteAllTextAsync(Path.Combine(building, "ready.txt"), package.Edition, cancel);
            DeleteFolder(Folder);
            Directory.Move(building, Folder);
            File.Delete(download);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            throw new MusicSourceException($"VLC's engine could not be put in place: {ex.Message}");
        }
        finally
        {
            DeleteFolder(building);
        }
    }

    /// <summary>The engine taken off the computer; why not, when its files cannot be deleted - in use
    /// by a film this time MagPlaySID runs.</summary>
    public static string? Remove()
    {
        try
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private const string Notice =
        "VLC's engine - libVLC and its plug-ins - downloaded by MagPlaySID to play films.\n\n" +
        "It is VideoLAN's own build, from the NuGet package named in ready.txt, unchanged. libVLC is\n" +
        "free software under the GNU Lesser General Public License 2.1 or later; some of its plug-ins are\n" +
        "under the GNU General Public License 2 or later. Its source, and the licences in full, are at\n" +
        "https://www.videolan.org/vlc/libvlc.html and https://code.videolan.org/videolan/vlc.\n\n" +
        "MagPlaySID drives it through LibVLCSharp (LGPL 2.1). Delete this folder to take it away.\n";

    private static async Task<bool> MatchesAsync(string file, Package package, CancellationToken cancel)
    {
        if (new FileInfo(file).Length != package.Size)
            return false;
        await using var stream = File.OpenRead(file);
        var hash = await SHA256.HashDataAsync(stream, cancel);
        return Convert.ToHexString(hash).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The package's folder for this processor unpacked into <paramref name="into"/>, its
    /// folders kept - the plug-ins are found by where they are - and nothing outside it.</summary>
    private static void Unpack(string nupkg, string inside, string into, Action<double> told, CancellationToken cancel)
    {
        string root = Path.GetFullPath(into) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(nupkg);
        var entries = zip.Entries.Where(e => e.FullName.StartsWith(inside, StringComparison.Ordinal) && e.Name.Length > 0
                                             // The headers and import libraries are for building against VLC, not for running it.
                                             && !e.FullName.Contains("/include/", StringComparison.Ordinal)
                                             && !e.Name.EndsWith(".lib", StringComparison.OrdinalIgnoreCase)).ToList();
        for (int i = 0; i < entries.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var entry = entries[i];
            string to = Path.GetFullPath(Path.Combine(into, entry.FullName[inside.Length..]));
            if (!to.StartsWith(root, StringComparison.Ordinal))
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            entry.ExtractToFile(to, overwrite: true);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(to, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                                         | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            if (i % 32 == 0)
                told((double)i / entries.Count);
        }
        if (!File.Exists(Path.Combine(into, OperatingSystem.IsWindows() ? "libvlc.dll" : Path.Combine("lib", "libvlc.dylib"))))
            throw new InvalidDataException("the package does not hold VLC's engine");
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

/// <summary>Why a film cannot be played, in words for the window.</summary>
internal sealed class VideoException(string message) : Exception(message);
