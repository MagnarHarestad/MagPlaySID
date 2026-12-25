using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace MagPlaySid;

/// <summary>
/// A newer MagPlaySID offered: what is new in it, then on Update downloaded and put in place of
/// this copy, with how far it has come and Cancel. True when it is in place and started - this
/// copy is then to close. Where this copy cannot update itself, the website is offered instead.
/// </summary>
internal sealed class UpdateWindow : Window
{
    private readonly TextBlock _step = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Height = 6, IsVisible = false };
    private readonly Button _update = new() { MinWidth = 80, IsDefault = true };
    private readonly Button _cancel = new() { Content = "Not now", MinWidth = 80, IsCancel = true };
    private readonly AppUpdate.Release _release;
    private readonly string? _installed = AppUpdate.Installed();
    private CancellationTokenSource? _work;
    private bool _done;

    private UpdateWindow(AppUpdate.Release release)
    {
        _release = release;
        Title = "A newer MagPlaySID";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        string? cannot = AppUpdate.CannotUpdate(release, _installed);
        string newer = UpdateCheck.Describe(release.Version), mine = UpdateCheck.Describe(UpdateCheck.Current);
        _update.Content = cannot is null ? "Update" : "Open the website";
        var panel = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = cannot is null
                        ? $"MagPlaySID {newer} is out - this is {mine}. Update downloads it ({release.PackageSize / 1e6:0} MB), "
                          + "puts it in place of this one and starts it."
                        : $"MagPlaySID {newer} is out - this is {mine}. It cannot update itself here: {cannot}. "
                          + "The website has it to download.",
                    TextWrapping = TextWrapping.Wrap,
                },
            },
        };
        if (release.Notes.Length > 0)
            panel.Children.Add(new ScrollViewer
            {
                MaxHeight = 260,
                Content = new TextBlock { Text = release.Notes, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 },
            });
        panel.Children.Add(_step);
        panel.Children.Add(_bar);
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0), Children = { _update, _cancel },
        });
        Content = panel;

        _update.Click += async (_, _) =>
        {
            if (cannot is null)
                await UpdateAsync();
            else
            {
                await Launcher.LaunchUriAsync(new Uri(UpdateCheck.Website));
                Close();
            }
        };
        _cancel.Click += (_, _) =>
        {
            if (_work is { } work)
                work.Cancel();
            else
                Close();
        };
        Closing += (_, _) => _work?.Cancel();
    }

    /// <summary>The offer shown: true when the new version is in place and started, and this one is to close.</summary>
    public static async Task<bool> ShowAsync(Window owner, AppUpdate.Release release)
    {
        var window = new UpdateWindow(release);
        await window.ShowDialog(owner);
        return window._done;
    }

    private async Task UpdateAsync()
    {
        using var work = _work = new CancellationTokenSource();
        _update.IsEnabled = false;
        _cancel.Content = "Cancel";
        _step.IsVisible = _bar.IsVisible = true;
        _step.Foreground = null;
        var progress = new Progress<(string Step, double Part)>(p =>
        {
            _step.Text = p.Step;
            _bar.Value = p.Part;
            // Downloaded, and still to be checked, unpacked and put in place: the bar goes on moving, or it
            // would look as if it had stopped.
            _bar.IsIndeterminate = p.Part >= 1;
        });
        try
        {
            await AppUpdate.InstallAsync(_release, _installed!, progress, work.Token);
            _step.Text = $"Starting MagPlaySID {UpdateCheck.Describe(_release.Version)}…";
            AppUpdate.StartNew(_installed!);
            _done = true;
            _work = null;
            Close();
            return;
        }
        catch (OperationCanceledException)
        {
            _step.Text = "Cancelled - this version is as it was.";
        }
        catch (Exception ex) when (ex is UpdateException or System.ComponentModel.Win32Exception)
        {
            _step.Text = $"It could not be updated: {ex.Message}. This version is as it was; the website has the new one to download.";
            _step.Foreground = Brushes.IndianRed;
        }
        _work = null;
        _bar.IsVisible = false;
        _update.IsEnabled = true;
        _update.Content = "Try again";
        _cancel.Content = "Not now";
    }
}
