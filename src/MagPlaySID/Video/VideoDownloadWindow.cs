using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace MagPlaySid.Video;

/// <summary>
/// VLC's engine downloaded, when the user says so: what comes down, how large, from where and under
/// which licence said first; then how far it has come, with Cancel. True once it is in place.
/// </summary>
internal sealed class VideoDownloadWindow : Window
{
    private readonly TextBlock _step = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Height = 6, IsVisible = false };
    private readonly Button _download = new() { Content = "Download", MinWidth = 80, IsDefault = true };
    private readonly Button _cancel = new() { Content = "Cancel", MinWidth = 80, IsCancel = true };
    private CancellationTokenSource? _work;
    private bool _done;

    private VideoDownloadWindow()
    {
        Title = "Films";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = $"Films are played by VLC's engine, {VideoFiles.DownloadSize / 1e6:0} MB, downloaded once: "
                         + "the picture where the meter is, the sound in the scopes and the notes heard as for any recording.",
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock
                {
                    Text = "·  libVLC and its plug-ins (LGPL 2.1 and GPL 2), VideoLAN's own build, from NuGet",
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.8,
                },
                new TextBlock
                {
                    Text = $"It is kept in {VideoFiles.Folder}, with a note of its licence; delete the folder to take it away.",
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.8,
                },
                _step,
                _bar,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 4, 0, 0), Children = { _download, _cancel },
                },
            },
        };
        _download.Click += (_, _) => _ = DownloadAsync();
        _cancel.Click += (_, _) =>
        {
            if (_work is { } work)
                work.Cancel();
            else
                Close();
        };
        Closing += (_, _) => _work?.Cancel();
    }

    /// <summary>The window shown till the engine is downloaded or the user gives up: true when it is in place.</summary>
    public static async Task<bool> ShowAsync(Window owner)
    {
        var window = new VideoDownloadWindow();
        await window.ShowDialog(owner);
        return window._done;
    }

    private async Task DownloadAsync()
    {
        using var work = _work = new CancellationTokenSource();
        _download.IsEnabled = false;
        _step.IsVisible = _bar.IsVisible = true;
        _step.Foreground = null;
        var progress = new Progress<(string Step, double Part)>(p =>
        {
            _step.Text = p.Step;
            _bar.Value = p.Part;
        });
        try
        {
            await VideoFiles.InstallAsync(progress, work.Token);
            _done = true;
            _work = null;
            Close();
            return;
        }
        catch (OperationCanceledException)
        {
            _step.Text = "Cancelled.";
        }
        catch (MusicSourceException ex)
        {
            _step.Text = $"VLC's engine could not be downloaded: {ex.Message}.";
            _step.Foreground = Brushes.IndianRed;
        }
        _work = null;
        _bar.IsVisible = false;
        _download.IsEnabled = true;
        _download.Content = "Try again";
    }
}
