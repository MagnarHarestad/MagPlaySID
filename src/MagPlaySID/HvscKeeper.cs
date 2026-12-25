using Avalonia.Controls;

namespace MagPlaySid;

/// <summary>
/// Keeps the user's copy of HVSC the newest, by itself. The first time a newer HVSC is out it asks
/// where the user wants HVSC kept: elsewhere than it is, the copy is copied there first and the old one
/// left as it was. From then on each new HVSC is put in as MagPlaySID runs, nothing asked. The Music
/// archives window does its work through this too, so there is never more than one thing done to HVSC
/// at once - here, or in another MagPlaySID on this computer. Used on the UI thread; the work is done off it.
/// </summary>
internal sealed class HvscKeeper(Window main, Settings settings)
{
    private CancellationTokenSource? _work;

    /// <summary>How long an update that asks nothing waits after the start, so the window and the first
    /// tune have the disk to themselves.</summary>
    public static TimeSpan Quiet { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Whether HVSC is being copied, downloaded or updated.</summary>
    public bool Busy => _work is not null;

    /// <summary>What is being done, and how far it is, 0 to 1.</summary>
    public (string Step, double Part) Now { get; private set; }

    /// <summary>The work has started, come further or ended.</summary>
    public event Action? Told;

    /// <summary>The copy used is another one, or a newer HVSC: its list is to be read again.</summary>
    public event Action? Changed;

    /// <summary>The user's playlists told that tunes have gone from one copy to another, or moved in it:
    /// the C64Music they were in, the one they are in now, and the tunes with new paths in it.</summary>
    public Func<string, string, IReadOnlyDictionary<string, string>, Task>? Follow { get; set; }

    /// <summary>Where the tunes in the user's playlists are.</summary>
    public Func<IEnumerable<string>>? Listed { get; set; }

    private static readonly IReadOnlyDictionary<string, string> NoMoves = new Dictionary<string, string>();

    public void Cancel() => _work?.Cancel();

    /// <summary>A newer HVSC looked for as MagPlaySID starts, and the copy brought up to it - where the
    /// user wants it, asked once. Nothing is said when HVSC cannot be reached: the next start tries again.</summary>
    public async Task KeepNewAsync()
    {
        if (!settings.UpdateHvsc || HvscArchive.Folder is not { } folder || HvscArchive.VersionOf(folder) is not { } mine)
            return;
        HvscRelease latest;
        try
        {
            latest = await HvscArchive.LatestAsync(CancellationToken.None);
        }
        catch (Exception ex) when (MusicWeb.Failed(ex))
        {
            return;
        }
        if (latest.Version <= mine || Busy || !main.IsVisible)
            return;
        // Another MagPlaySID on this computer is at it already.
        using (var held = HvscArchive.Hold())
            if (held is null)
                return;

        if (!settings.HvscPlaced)
        {
            if (await HvscPlaceWindow.AskAsync(main, folder, latest.Version) is { } place)
                await UpdateAsync(main, latest, place, asked: true);
            return;
        }
        await Task.Delay(Quiet);
        if (main.IsVisible && settings.UpdateHvsc && HvscArchive.Folder is { } still)
            await UpdateAsync(main, latest, still, asked: false);
    }

    /// <summary>
    /// The user's copy brought to the newest HVSC in <paramref name="place"/>, a C64Music folder: copied
    /// there first when it is elsewhere - or the HVSC already there used - and then updated by HVSC's own
    /// updates. A copy those cannot update is offered the whole of the newest HVSC instead. Failures are
    /// told when the user <paramref name="asked"/> for this; else the next start tries again.
    /// </summary>
    public async Task UpdateAsync(Window over, HvscRelease latest, string place, bool asked)
    {
        if (HvscArchive.Folder is not { } now || Busy)
            return;
        // A copy that cannot be updated is not checked again, at every start, once the user has said no.
        if (!asked && settings.HvscDeclined >= latest.Version)
            return;

        IReadOnlyList<(int Version, string Url)> Updates(string copy) =>
            HvscArchive.VersionOf(copy) is { } version && HvscArchive.UpdatesFor(latest, version) is { } updates ? updates
                : throw new HvscUnfitException("it is too old for HVSC's updates");

        var failure = await RunAsync(async (progress, cancel) =>
        {
            if (!HvscArchive.SamePlace(now, place))
            {
                if (HvscArchive.Find(place) is null)
                {
                    // Known to be of use before four hundred megabytes are copied.
                    Updates(now);
                    await Task.Run(() => HvscArchive.Copy(now, place, progress, cancel), cancel);
                }
                string from = now;
                now = place;
                await UseAsync(place, from, NoMoves);
            }
            Placed();
            if (HvscArchive.VersionOf(now) >= latest.Version)
                return;
            await HvscArchive.UpdateAsync(now, Updates(now), progress, cancel, moves => UseAsync(now, now, moves),
                                          HvscArchive.Inside(Listed?.Invoke() ?? [], now));
        });

        if (failure is HvscUnfitException unfit)
            await OfferWholeAsync(over, latest, place, unfit.Message);
        else if (failure is not null && asked)
            await TellAsync(over, "HVSC could not be updated",
                $"{Sentence(failure.Message)}{Environment.NewLine}{Environment.NewLine}Your HVSC still plays as before."
                + (settings.UpdateHvsc ? " MagPlaySID tries again the next time it starts." : ""));
    }

    /// <summary>The whole of the newest HVSC offered, when the copy cannot be updated.</summary>
    private async Task OfferWholeAsync(Window over, HvscRelease latest, string place, string why)
    {
        string parent = Path.GetDirectoryName(place)!;
        string target = Path.Combine(parent, "C64Music");
        string size = await MusicWeb.SizeAsync(latest.CompleteUrl, CancellationToken.None) is { } bytes ? $" ({bytes / (1024.0 * 1024.0):0} MB)" : "";
        if (Over(over) is not { } owner)
            return;
        bool yes = await MessageWindow.AskAsync(owner, $"HVSC #{latest.Version}",
            $"Your copy of HVSC cannot be updated to #{latest.Version}: {why}.{Environment.NewLine}{Environment.NewLine}"
            + $"Download all of HVSC #{latest.Version}{size} instead? It goes in {target}"
            + (Directory.Exists(target) ? " and takes the place of the copy there, with anything you have added to that folder yourself."
                                        : ". Your old copy is left as it is."),
            "Download it", "No, keep mine");
        if (yes)
        {
            await InstallAsync(over, latest.CompleteUrl, parent);
            return;
        }
        settings.HvscDeclined = latest.Version;
        settings.Save();
    }

    /// <summary>The whole of HVSC put in <paramref name="parent"/> - downloaded, or from a .7z on this
    /// computer - and used from then on.</summary>
    public async Task InstallAsync(Window over, string archive, string parent)
    {
        string? before = HvscArchive.Folder;
        var failure = await RunAsync(async (progress, cancel) =>
        {
            string installed = await HvscArchive.InstallAsync(archive, parent, progress, cancel);
            await UseAsync(installed, before, NoMoves);
            Placed();
        });
        if (failure is not null)
            await TellAsync(over, "HVSC could not be installed", Sentence(failure.Message));
    }

    /// <summary>The copy of HVSC used from now on; null for none. The tunes in the user's playlists that
    /// were in the copy <paramref name="from"/> are found in this one.</summary>
    public async Task UseAsync(string? folder, string? from, IReadOnlyDictionary<string, string>? moves = null)
    {
        settings.HvscArchive = folder;
        settings.Save();
        HvscArchive.Folder = folder;
        Hvsc.Reset();
        Changed?.Invoke();
        if (folder is not null && from is not null && Follow is { } follow)
            await follow(from, folder, moves ?? NoMoves);
    }

    /// <summary>The user has said where HVSC is kept: not asked again.</summary>
    private void Placed()
    {
        settings.HvscPlaced = true;
        settings.Save();
    }

    /// <summary>One piece of work on HVSC done, its progress told; what stopped it, or null when nothing
    /// did - or the user.</summary>
    private async Task<Exception?> RunAsync(Func<IProgress<(string Step, double Part)>, CancellationToken, Task> work)
    {
        if (Busy)
            return null;
        using var held = HvscArchive.Hold();
        if (held is null)
            return new MusicSourceException("another MagPlaySID on this computer is updating HVSC now");
        using var cancel = _work = new CancellationTokenSource();
        Now = ("Starting", 0);
        Told?.Invoke();
        try
        {
            var progress = new Progress<(string Step, double Part)>(now =>
            {
                // The last of what was told may come after the work has ended.
                if (_work != cancel)
                    return;
                Now = now;
                Told?.Invoke();
            });
            await work(progress, cancel.Token);
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (MusicWeb.Failed(ex))
        {
            return ex;
        }
        finally
        {
            _work = null;
            Told?.Invoke();
        }
    }

    /// <summary>The window to ask over: the one the work was started from, or the player's when that has
    /// been closed since; null when both have.</summary>
    private Window? Over(Window window) => window.IsVisible ? window : main.IsVisible ? main : null;

    private async Task TellAsync(Window over, string title, string message)
    {
        if (Over(over) is { } owner)
            await MessageWindow.ShowAsync(owner, title, message);
    }

    private static string Sentence(string message) =>
        message.Length == 0 ? message : char.ToUpperInvariant(message[0]) + message[1..].TrimEnd('.') + ".";
}
