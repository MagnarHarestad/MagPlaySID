using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace MagPlaySid;

/// <summary>The newest HVSC, as HVSC's version API tells it: its number, the whole of it, and the
/// update from the one before - which needs <see cref="UpdateFrom"/> in place.</summary>
internal sealed record HvscRelease(int Version, string CompleteUrl, string? UpdateUrl, int? UpdateFrom);

/// <summary>
/// The user's own copy of HVSC on this computer - one they had, or one MagPlaySID downloaded for them
/// - used before HVSC online: its list, documents and tunes read from it, so nothing is asked of HVSC's
/// site while it is there. HVSC's version API says when a newer HVSC is out, and where it is.
/// </summary>
internal static partial class HvscArchive
{
    /// <summary>HVSC's own answer to which HVSC is the newest, and where to download it - asked for by
    /// HVSC, in place of reading its site.</summary>
    public static string VersionApi { get; set; } = "https://hvsc.de/api/v1/version";

    private const string Source = "HVSC";

    /// <summary>The C64Music folder of the user's copy; null when they have none.</summary>
    public static string? Folder { get; set; }

    [GeneratedRegex(@"^Update(\d+)\.hvs$", RegexOptions.IgnoreCase)]
    private static partial Regex UpdateScript();

    /// <summary>HVSC's C64Music in the folder chosen: the folder itself, or one in it - a copy unpacked
    /// where its archive lay; null when there is none.</summary>
    public static string? Find(string chosen)
    {
        foreach (var folder in new[] { chosen, Path.Combine(chosen, "C64Music") })
        {
            if (File.Exists(Path.Combine(folder, "DOCUMENTS", "Songlengths.md5"))
                && !string.Equals(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(Hvsc.Root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                return Path.GetFullPath(folder);
        }
        return null;
    }

    /// <summary>Whether two paths are the same folder.</summary>
    public static bool SamePlace(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>The C64Music folder HVSC would be kept in when the user chooses <paramref name="chosen"/>:
    /// the HVSC there already, or a new C64Music in it. Without one, why the folder cannot be used - it
    /// is inside their copy, <paramref name="mine"/>, or something else is in its place.</summary>
    public static (string? Place, string? Wrong) PlaceIn(string chosen, string mine)
    {
        chosen = Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosen));
        if (SamePlace(chosen, mine) || SamePlace(chosen, Path.GetDirectoryName(mine)!))
            return (mine, null);
        if (chosen.StartsWith(mine + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return (null, "That folder is inside your copy of HVSC. Choose another one.");
        if (Find(chosen) is { } there)
            return (there, null);
        string place = Path.GetFileName(chosen).Equals("C64Music", StringComparison.OrdinalIgnoreCase) ? chosen : Path.Combine(chosen, "C64Music");
        try
        {
            return File.Exists(place) || Directory.Exists(place) && Directory.EnumerateFileSystemEntries(place).Any()
                ? (null, $"There is already something else in {place}. Choose another folder.") : (place, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, $"That folder cannot be used: {ex.Message}");
        }
    }

    /// <summary>
    /// A copy of HVSC copied to <paramref name="place"/>, where there is none: beside it first, so a copying
    /// that fails or is cancelled leaves nothing that looks whole. The one copied from is not touched.
    /// </summary>
    public static void Copy(string from, string place, IProgress<(string Step, double Part)> progress, CancellationToken cancel)
    {
        const string step = "Copying your HVSC";
        progress.Report((step, 0));
        string fresh = place + ".new";
        try
        {
            if (Directory.Exists(fresh))
                Directory.Delete(fresh, true);
            var files = new DirectoryInfo(from).GetFiles("*", SearchOption.AllDirectories);
            long total = Math.Max(1, files.Sum(f => f.Length));
            long done = 0;
            int told = -1;
            Directory.CreateDirectory(fresh);
            foreach (var folder in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(fresh, Path.GetRelativePath(from, folder)));
            foreach (var file in files)
            {
                cancel.ThrowIfCancellationRequested();
                string to = Path.Combine(fresh, Path.GetRelativePath(from, file.FullName));
                file.CopyTo(to);
                // One copied from a disc is read-only, and could not be updated.
                if (file.IsReadOnly)
                    File.SetAttributes(to, FileAttributes.Normal);
                done += file.Length;
                if ((int)(done * 500 / total) is var now && now != told)
                {
                    told = now;
                    progress.Report((step, (double)done / total));
                }
            }
            // An empty folder may be there; one with anything in it is not deleted, and the move fails.
            if (Directory.Exists(place))
                Directory.Delete(place);
            Directory.Move(fresh, place);
        }
        catch
        {
            try
            {
                if (Directory.Exists(fresh))
                    Directory.Delete(fresh, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            throw;
        }
    }

    /// <summary>
    /// Where the tunes at <paramref name="paths"/> are now, for those that were in the copy
    /// <paramref name="from"/> and are in the copy <paramref name="to"/>: at the same path in it, or at the one
    /// <paramref name="moves"/> gives - or, gone from HVSC, where it was kept as it went. One found nowhere
    /// is left out, and played from where it was.
    /// </summary>
    public static Dictionary<string, string> Follow(IEnumerable<string> paths, string from, string to, IReadOnlyDictionary<string, string> moves)
    {
        var found = new Dictionary<string, string>();
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(from)) + Path.DirectorySeparatorChar;
        foreach (var path in paths)
        {
            string full = Path.GetFullPath(path);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                continue;
            string inside = InHvsc(full, root);
            string now = Path.Combine([to, .. moves.GetValueOrDefault(inside, inside).Split('/')]);
            if (!SamePlace(now, full) && File.Exists(now))
                found[path] = now;
            else if (!File.Exists(full) && File.Exists(Hvsc.LocalPath(inside)))
                found[path] = Hvsc.LocalPath(inside);
        }
        return found;
    }

    private static string InHvsc(string full, string root) => full[root.Length..].Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>The paths in HVSC of those of <paramref name="paths"/> that are in the copy.</summary>
    public static HashSet<string> Inside(IEnumerable<string> paths, string c64Music)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(c64Music)) + Path.DirectorySeparatorChar;
        return paths.Select(Path.GetFullPath).Where(p => p.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            .Select(p => InHvsc(p, root)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The right to change HVSC on this computer, held until let go of: null when another
    /// MagPlaySID has it - two updating one copy would spoil it.</summary>
    public static IDisposable? Hold()
    {
        string file = Path.Combine(Path.GetDirectoryName(Hvsc.Root)!, "updating.lock");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Which HVSC a copy is: the number of the newest update script in its DOCUMENTS - each
    /// HVSC adds its own; null when it has none.</summary>
    public static int? VersionOf(string c64Music)
    {
        try
        {
            return Directory.EnumerateFiles(Path.Combine(c64Music, "DOCUMENTS"), "Update*.hvs")
                .Select(f => UpdateScript().Match(Path.GetFileName(f)))
                .Where(m => m.Success)
                .Select(m => (int?)int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
                .Max();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>How many tunes a copy's list names.</summary>
    public static int CountTunes(string c64Music)
    {
        try
        {
            return File.ReadLines(Path.Combine(c64Music, "DOCUMENTS", "Songlengths.md5")).Count(l => l.StartsWith("; /", StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>The user's copy's list of tunes, when it is there to read.</summary>
    public static string? ListFile => Document("Songlengths.md5");

    /// <summary>A file of the user's copy's DOCUMENTS, when it is there.</summary>
    public static string? Document(string name) =>
        Folder is { } folder && Path.Combine(folder, "DOCUMENTS", name) is var path && File.Exists(path) ? path : null;

    /// <summary>A tune of HVSC in the user's copy - "MUSICIANS/H/Hubbard_Rob/Commando.sid" - when it is there.</summary>
    public static string? TunePath(string hvscPath) =>
        Folder is { } folder && Path.Combine([folder, .. hvscPath.Split('/')]) is var path && File.Exists(path) ? path : null;

    /// <summary>
    /// The updates that take a copy of HVSC #<paramref name="mine"/> to the newest, each by its number and
    /// where it is: the one HVSC's API names, when the copy is the HVSC it needs; for an older copy, the
    /// ones before it too, named as it is named - up to four. Null when the copy cannot be updated so,
    /// and the whole of HVSC is downloaded instead.
    /// </summary>
    public static IReadOnlyList<(int Version, string Url)>? UpdatesFor(HvscRelease latest, int mine)
    {
        if (latest.UpdateUrl is not { } url || latest.UpdateFrom is not { } from || mine >= latest.Version || mine > from)
            return null;
        if (mine == from)
            return [(latest.Version, url)];
        string number = latest.Version.ToString(CultureInfo.InvariantCulture);
        int at = url.LastIndexOf("_" + number + ".", StringComparison.OrdinalIgnoreCase);
        if (at < 0 || latest.Version - mine > 4 || from != latest.Version - 1)
            return null;
        return [.. Enumerable.Range(mine + 1, latest.Version - mine)
            .Select(v => (v, url[..(at + 1)] + v.ToString(CultureInfo.InvariantCulture) + url[(at + 1 + number.Length)..]))];
    }

    /// <summary>
    /// The user's copy updated in place - each of <paramref name="updates"/> downloaded, unpacked beside
    /// it and applied, as HVSC's Update Tool would, its tunes checked against the new list after each. The
    /// copy is checked first: one that is not as HVSC made it is not updated, but downloaded whole.
    /// A failure or a cancel leaves the copy as it was before that update. After each, <paramref name="updated"/>
    /// is given the tunes it moved, by their old paths in HVSC; the tunes of <paramref name="listed"/>, by
    /// theirs, are kept when HVSC lets go of them. Throws <see cref="MusicSourceException"/>
    /// saying why - <see cref="HvscUnfitException"/> when trying again would not help.
    /// </summary>
    public static async Task UpdateAsync(string c64Music, IReadOnlyList<(int Version, string Url)> updates, IProgress<(string Step, double Part)> progress, CancellationToken cancel,
                                         Func<IReadOnlyDictionary<string, string>, Task>? updated = null, IReadOnlySet<string>? listed = null)
    {
        string parent = Path.GetDirectoryName(Path.GetFullPath(c64Music).TrimEnd(Path.DirectorySeparatorChar))!;
        HvscUpdate.Recover(c64Music);
        int? mine = VersionOf(c64Music);
        progress.Report(($"Checking your HVSC #{mine}", 0));
        if (await Task.Run(() => HvscUpdate.Check(c64Music, progress, $"Checking your HVSC #{mine}", cancel), cancel) is { } wrong)
            throw new HvscUnfitException($"it has been changed since it came from HVSC - {wrong}");

        foreach (var (version, url) in updates)
        {
            string downloaded = Path.Combine(parent, $"HVSC_Update_{version}.7z");
            string unpacked = HvscUpdate.UnpackFolder(c64Music);
            IReadOnlyDictionary<string, string> moves;
            try
            {
                var told = new Progress<double>(part => progress.Report(($"Downloading update #{version}", part)));
                await MusicWeb.DownloadAsync(Source, url, downloaded, told, cancel);
                if (Directory.Exists(unpacked))
                    Directory.Delete(unpacked, true);
                await Task.Run(() => Extract(downloaded, unpacked, $"Unpacking update #{version}", progress, cancel), cancel);
                moves = await Task.Run(() => HvscUpdate.Apply(c64Music, unpacked, version, progress, cancel, listed), cancel);
            }
            finally
            {
                try
                {
                    File.Delete(downloaded);
                    if (Directory.Exists(unpacked))
                        Directory.Delete(unpacked, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
            if (updated is not null)
                await updated(moves);
        }
    }

    /// <summary>The newest HVSC, from HVSC's version API.</summary>
    public static async Task<HvscRelease> LatestAsync(CancellationToken cancel)
    {
        string text = await MusicWeb.GetTextAsync(Source, VersionApi, cancel);
        try
        {
            using var json = JsonDocument.Parse(text);
            var root = json.RootElement;
            int version = root.GetProperty("version").GetInt32();
            string complete = root.GetProperty("complete").GetProperty("url").GetString() ?? throw new MusicSourceException("HVSC named no download");
            string? update = null;
            int? from = null;
            if (root.TryGetProperty("update", out var step) && step.ValueKind == JsonValueKind.Object)
            {
                update = step.TryGetProperty("url", out var url) ? url.GetString() : null;
                from = step.TryGetProperty("requiredVersion", out var needs) && needs.TryGetInt32(out int needed) ? needed : null;
            }
            return new HvscRelease(version, complete, update, from);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new MusicSourceException($"HVSC's answer could not be read: {ex.Message}");
        }
    }

    /// <summary>
    /// HVSC put in <paramref name="parent"/>, as its C64Music folder: from an archive downloaded from
    /// <paramref name="archive"/> when it is a web address, else from the .7z file it names. Unpacked
    /// beside any copy already there, which is replaced only once the new one is whole. Tells each step
    /// and how far it is, 0 to 1. Returns the C64Music folder.
    /// </summary>
    public static async Task<string> InstallAsync(string archive, string parent, IProgress<(string Step, double Part)> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(parent);
        string? downloaded = null;
        string sevenZip = archive;
        try
        {
            if (Uri.TryCreate(archive, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            {
                downloaded = Path.Combine(parent, Path.GetFileName(uri.LocalPath) is { Length: > 0 } name ? name : "HVSC.7z");
                var told = new Progress<double>(part => progress.Report(("Downloading HVSC", part)));
                await MusicWeb.DownloadAsync(Source, archive, downloaded, told, cancel);
                sevenZip = downloaded;
            }

            string fresh = Path.Combine(parent, "C64Music.new");
            if (Directory.Exists(fresh))
                Directory.Delete(fresh, true);
            await Task.Run(() => Extract(sevenZip, fresh, "Unpacking HVSC", progress, cancel), cancel);
            string unpacked = Find(fresh) ?? throw new MusicSourceException($"{Path.GetFileName(sevenZip)} holds no HVSC: there is no DOCUMENTS{Path.DirectorySeparatorChar}Songlengths.md5 in it.");

            progress.Report(("Putting HVSC in place", 1));
            string target = Path.Combine(parent, "C64Music");
            string old = target + ".old";
            if (Directory.Exists(old))
                Directory.Delete(old, true);
            if (Directory.Exists(target))
                Directory.Move(target, old);
            Directory.Move(unpacked, target);
            if (Directory.Exists(fresh))
                Directory.Delete(fresh, true);
            if (Directory.Exists(old))
                Directory.Delete(old, true);
            return target;
        }
        catch (OperationCanceledException)
        {
            string fresh = Path.Combine(parent, "C64Music.new");
            try
            {
                if (Directory.Exists(fresh))
                    Directory.Delete(fresh, true);
            }
            catch (IOException)
            {
            }
            throw;
        }
        finally
        {
            if (downloaded is not null)
            {
                try
                {
                    File.Delete(downloaded);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    /// <summary>Every file of a .7z into <paramref name="into"/>, in the order it is packed - read once
    /// from start to end, as a solid archive must be. A name that would land outside is refused.</summary>
    private static void Extract(string sevenZip, string into, string step, IProgress<(string Step, double Part)> progress, CancellationToken cancel)
    {
        string root = Path.GetFullPath(into) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        try
        {
            // Opened here and closed here: the archive opened by its name leaves the file open, and a
            // downloaded one could not be deleted.
            using var file = File.OpenRead(sevenZip);
            using var archive = ArchiveFactory.OpenArchive(file, new ReaderOptions { LeaveStreamOpen = true });
            long total = Math.Max(1, archive.TotalUncompressedSize);
            long done = 0;
            int told = -1;
            using var reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                cancel.ThrowIfCancellationRequested();
                var entry = reader.Entry;
                if (entry.IsDirectory || entry.Key is not { Length: > 0 } key)
                    continue;
                string path = Path.GetFullPath(Path.Combine(root, key.Replace('\\', '/').TrimStart('/')));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new MusicSourceException($"{Path.GetFileName(sevenZip)} would put {key} outside its folder");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                reader.WriteEntryToFile(path, new ExtractionOptions { Overwrite = true, PreserveFileTime = true });
                done += entry.Size;
                // Told a few hundred times, not once for each of 60,000 files.
                if ((int)(done * 500 / total) is var now && now != told)
                {
                    told = now;
                    progress.Report((step, (double)done / total));
                }
            }
        }
        catch (Exception ex) when (ex.GetType().Namespace?.StartsWith("SharpCompress", StringComparison.Ordinal) == true
                                   || ex is InvalidDataException or NotSupportedException or EndOfStreamException)
        {
            throw new MusicSourceException($"{Path.GetFileName(sevenZip)} could not be unpacked: {ex.Message}");
        }
    }
}
