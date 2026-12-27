using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MagPlaySid;

/// <summary>
/// MagPlaySID updating itself: the newer release's package for this system downloaded, checked
/// against the release's SHA-256 list, unpacked beside this copy and put in its place - files of a
/// running program can be renamed though not overwritten, so this copy's are moved aside as .old
/// and the new ones put where they were - then the new version started and this one closed. The
/// files moved aside are removed when the new version starts, after this one has gone.
/// Only a copy unpacked from a release package updates itself - not a build - and only where it may
/// write; otherwise the website is offered, as before.
/// </summary>
internal static class AppUpdate
{
    /// <summary>The new version started with this and the old one's process id: it waits for it to go.</summary>
    public const string AfterUpdate = "--after-update";

    private const string Staging = ".magplaysid-update";
    private const string Replaced = ".magplaysid-replaced.txt";

    /// <summary>A release as the website offers it: the package for this system, when there is one.</summary>
    internal sealed record Release(Version Version, string Notes, string? PackageName, string? PackageUrl, long PackageSize, string? SumsUrl);

    /// <summary>The end of this system's package's name, as the releases name them; null where none is built.</summary>
    public static string? PackageEnding
    {
        get
        {
            string? arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                _ => null,
            };
            if (arch is null)
                return null;
            if (OperatingSystem.IsWindows())
                return arch == "x64" ? "-windows-x64.zip" : null;
            if (OperatingSystem.IsMacOS())
                return $"-macos-{arch}.zip";
            if (OperatingSystem.IsLinux())
                return arch == "x64" ? "-linux-x64.tar.gz" : null;
            return null;
        }
    }

    /// <summary>Where this copy is: its folder, or on a Mac its MagPlaySID.app - null for a build,
    /// which is not a release package and is not to be replaced by one.</summary>
    public static string? Installed()
    {
        if (Environment.ProcessPath is not { } exe || Path.GetDirectoryName(exe) is not { } folder)
            return null;
        // On a Mac the package is MagPlaySID.app, its code beside the program in Contents/MacOS:
        // running from inside one is what makes it a release copy. A build runs from no .app.
        if (OperatingSystem.IsMacOS())
        {
            string app = Path.GetFullPath(Path.Combine(folder, "..", ".."));
            return app.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(folder) == "MacOS" && Path.GetFileName(Path.GetDirectoryName(folder)) == "Contents"
                ? app : null;
        }
        // Elsewhere a build has its code beside the program; a release package has it inside it.
        return File.Exists(Path.Combine(folder, "MagPlaySID.dll")) ? null : folder;
    }

    /// <summary>The folder the update is unpacked into and the list of what was moved aside is kept
    /// in: this copy's folder, or the one its MagPlaySID.app is in.</summary>
    private static string Home(string installed) =>
        OperatingSystem.IsMacOS() ? Path.GetDirectoryName(installed)! : installed;

    /// <summary>Why this copy cannot update itself, or null when it can.</summary>
    public static string? CannotUpdate(Release release, string? installed)
    {
        if (release.PackageUrl is null || release.SumsUrl is null)
            return "there is no package for this system in the release";
        if (installed is null)
            return "this copy is not one unpacked from a release package";
        // Opened where it was downloaded, macOS runs a copy of the app from a hidden place no one
        // may write in, so it cannot be replaced: moved to Applications, it runs from there.
        if (OperatingSystem.IsMacOS() && installed.Contains("/AppTranslocation/", StringComparison.Ordinal))
            return "macOS runs this copy from a hidden, read-only place - move MagPlaySID to Applications first, open it from there, and update then";
        string probe = Path.Combine(Home(installed), ".magplaysid-write-test");
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"MagPlaySID may not write in {Home(installed)}";
        }
    }

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MagPlaySID", UpdateCheck.Describe(UpdateCheck.Current)[1..]));
        return http;
    }

    /// <summary>The release downloaded, checked, unpacked and put in place of <paramref name="installed"/>.
    /// Throws <see cref="UpdateException"/> when it cannot be, with this copy as it was.</summary>
    public static async Task InstallAsync(Release release, string installed, IProgress<(string Step, double Part)> progress, CancellationToken cancel)
    {
        string staging = Path.Combine(Home(installed), Staging);
        DeleteFolder(staging);
        Directory.CreateDirectory(staging);
        try
        {
            string package = await DownloadAsync(release, staging, progress, cancel);
            progress.Report(("Unpacking…", 1));
            string payload = await Task.Run(() => Unpack(package, staging), cancel);
            cancel.ThrowIfCancellationRequested();
            progress.Report(("Putting it in place…", 1));
            await Task.Run(() => Replace(payload, installed), CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new UpdateException(ex.Message, ex);
        }
        finally
        {
            DeleteFolder(staging);
        }
    }

    private static async Task<string> DownloadAsync(Release release, string staging, IProgress<(string Step, double Part)> progress, CancellationToken cancel)
    {
        string file = Path.Combine(staging, release.PackageName!);
        using (var response = await Http.GetAsync(release.PackageUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}");
            long total = response.Content.Headers.ContentLength ?? release.PackageSize;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var from = await response.Content.ReadAsStreamAsync(cancel))
            await using (var to = File.Create(file))
            {
                var buffer = new byte[1 << 16];
                long done = 0;
                var told = Stopwatch.StartNew();
                int read;
                while ((read = await from.ReadAsync(buffer, cancel)) > 0)
                {
                    await to.WriteAsync(buffer.AsMemory(0, read), cancel);
                    hash.AppendData(buffer, 0, read);
                    done += read;
                    if (told.ElapsedMilliseconds > 100)
                    {
                        told.Restart();
                        progress.Report(($"Downloading… {done / 1e6:0} of {total / 1e6:0} MB", total > 0 ? (double)done / total : 0));
                    }
                }
            }
            progress.Report(("Checking the download…", 1));
            string got = Convert.ToHexString(hash.GetHashAndReset());
            string sums = await Http.GetStringAsync(release.SumsUrl, cancel);
            string? wanted = sums.Split('\n')
                .Select(line => line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                .Where(parts => parts.Length == 2 && parts[1].TrimStart('*') == release.PackageName)
                .Select(parts => parts[0])
                .FirstOrDefault();
            if (wanted is null)
                throw new UpdateException("the release does not say what the package should be (SHA256SUMS.txt)");
            if (!got.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("the download came damaged - its SHA-256 is not the release's");
        }
        return file;
    }

    /// <summary>The package unpacked: the folder of files to put in place, or on a Mac the new MagPlaySID.app.</summary>
    private static string Unpack(string package, string staging)
    {
        string into = Path.Combine(staging, "unpacked");
        Directory.CreateDirectory(into);
        if (package.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            using var gz = new GZipStream(File.OpenRead(package), CompressionMode.Decompress);
            TarFile.ExtractToDirectory(gz, into, overwriteFiles: false);
        }
        else if (OperatingSystem.IsMacOS())
        {
            // ditto keeps what a Mac app is made of - its links and signatures - as the Finder would.
            Run("/usr/bin/ditto", "-x", "-k", package, into);
        }
        else
        {
            ZipFile.ExtractToDirectory(package, into);
        }
        File.Delete(package);

        if (OperatingSystem.IsMacOS())
        {
            string app = Path.Combine(into, "MagPlaySID.app");
            return Directory.Exists(app) ? app : throw new UpdateException("the package has no MagPlaySID.app");
        }
        string exe = OperatingSystem.IsWindows() ? "MagPlaySID.exe" : "MagPlaySID";
        return Directory.GetDirectories(into).FirstOrDefault(d => File.Exists(Path.Combine(d, exe)))
            ?? throw new UpdateException($"the package has no {exe}");
    }

    /// <summary>The new files put where this copy's are, this copy's moved aside - all put back if one fails.</summary>
    private static void Replace(string payload, string installed)
    {
        var moved = new List<(string Target, string? Old)>();
        var list = new List<string>();
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                string old = FreeName(installed + ".old", folder: true);
                Directory.Move(installed, old);
                moved.Add((installed, old));
                list.Add(old);
                Directory.Move(payload, installed);
                // Downloaded by MagPlaySID itself, not by a browser: nothing for Gatekeeper to stop, but sure.
                try { Run("/usr/bin/xattr", "-dr", "com.apple.quarantine", installed); } catch (UpdateException) { }
            }
            else
            {
                foreach (string file in Directory.EnumerateFiles(payload, "*", SearchOption.AllDirectories))
                {
                    string target = Path.Combine(installed, Path.GetRelativePath(payload, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    string? old = null;
                    if (File.Exists(target))
                    {
                        old = FreeName(target + ".old", folder: false);
                        File.Move(target, old);
                        list.Add(old);
                    }
                    moved.Add((target, old));
                    File.Move(file, target);
                }
                if (!OperatingSystem.IsWindows())
                {
                    string exe = Path.Combine(installed, "MagPlaySID");
                    File.SetUnixFileMode(exe, File.GetUnixFileMode(exe) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                }
            }
            File.AppendAllLines(Path.Combine(Home(installed), Replaced), list);
        }
        catch
        {
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                var (target, old) = moved[i];
                try
                {
                    if (OperatingSystem.IsMacOS())
                    {
                        if (Directory.Exists(target))
                            Directory.Delete(target, true);
                        if (old is not null)
                            Directory.Move(old, target);
                        continue;
                    }
                    if (File.Exists(target))
                        File.Delete(target);
                    if (old is not null)
                        File.Move(old, target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
            throw;
        }
    }

    /// <summary><paramref name="name"/>, or with a number after it when a file of that name is
    /// there and cannot be removed - an older version's, still running.</summary>
    private static string FreeName(string name, bool folder)
    {
        for (int n = 1; ; n++)
        {
            string candidate = n == 1 ? name : name + n;
            try
            {
                if (folder && Directory.Exists(candidate))
                    Directory.Delete(candidate, true);
                else if (!folder && File.Exists(candidate))
                    File.Delete(candidate);
                return candidate;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && n < 20)
            {
            }
        }
    }

    /// <summary>The new version started, told to wait for this one to close.</summary>
    public static void StartNew(string installed)
    {
        string pid = Environment.ProcessId.ToString();
        var start = OperatingSystem.IsMacOS()
            ? new ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-n", installed, "--args", AfterUpdate, pid } }
            : new ProcessStartInfo(Path.Combine(installed, OperatingSystem.IsWindows() ? "MagPlaySID.exe" : "MagPlaySID"))
            {
                ArgumentList = { AfterUpdate, pid },
                WorkingDirectory = installed,
            };
        start.UseShellExecute = false;
        Process.Start(start)?.Dispose();
    }

    /// <summary>As MagPlaySID starts: after an update, the old version waited for - its settings
    /// are saved as it closes - and the arguments that said so taken off.</summary>
    public static string[] Starting(string[] args)
    {
        if (args.Length >= 2 && args[0] == AfterUpdate)
        {
            if (int.TryParse(args[1], out int pid))
            {
                try
                {
                    using var old = Process.GetProcessById(pid);
                    old.WaitForExit(TimeSpan.FromSeconds(20));
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }
            args = args[2..];
        }
        return args;
    }

    /// <summary>What an update moved aside removed, alongside the start.</summary>
    public static void TidyUp()
    {
        if (Installed() is { } installed)
            _ = Task.Run(() => CleanUp(installed));
    }

    /// <summary>What an update moved aside removed - only what it wrote down that it moved - and
    /// its unpacking folder, should one have been left.</summary>
    internal static void CleanUp(string installed)
    {
        string home = Home(installed);
        string list = Path.Combine(home, Replaced);
        try
        {
            DeleteFolder(Path.Combine(home, Staging));
            if (!File.Exists(list))
                return;
            var left = new List<string>();
            foreach (string old in File.ReadAllLines(list).Where(l => l.Length > 0).Distinct())
            {
                // Never more than what an update named: an .old beside this copy.
                if (!old.Contains(".old", StringComparison.Ordinal) || !Path.GetFullPath(old).StartsWith(home, StringComparison.Ordinal))
                    continue;
                try
                {
                    if (Directory.Exists(old))
                        Directory.Delete(old, true);
                    else if (File.Exists(old))
                        File.Delete(old);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    left.Add(old);
                }
            }
            if (left.Count == 0)
                File.Delete(list);
            else
                File.WriteAllLines(list, left);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardError = true };
        foreach (string a in arguments)
            start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new UpdateException($"{program} did not start");
        string errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new UpdateException($"{Path.GetFileName(program)} failed: {errors.Trim()}");
    }

    /// <summary>The first part of a release's notes - what is new - without the downloads and
    /// instructions every release has, and without Markdown's marks.</summary>
    public static string WhatsNew(string body)
    {
        var lines = new List<string>();
        foreach (string raw in body.Replace("\r", "").Split('\n'))
        {
            if (raw.StartsWith("MagPlaySID ", StringComparison.Ordinal) && raw.Contains(" - plays", StringComparison.Ordinal))
                break;
            if (raw.StartsWith('|'))
                break;
            string line = raw.StartsWith('#') ? raw.TrimStart('#', ' ') : raw;
            string bare = line.TrimStart();
            if (bare.StartsWith("- ", StringComparison.Ordinal))
                line = line[..(line.Length - bare.Length)] + "• " + bare[2..];
            lines.Add(line.Replace("**", "").Replace("`", ""));
        }
        return string.Join("\n", lines).Trim();
    }
}

/// <summary>Why an update could not be done; this copy is left as it was.</summary>
internal sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);
