using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace MagPlaySid.Dj;

/// <summary>
/// The DJ voice downloaded, when the user says so: what comes down, how large, from where and under
/// which licences said first; then how far it has come, with Cancel. True once it is in place.
/// </summary>
internal sealed class VoiceDownloadWindow : Window
{
    private readonly TextBlock _step = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Height = 6, IsVisible = false };
    private readonly Button _download = new() { Content = "Download", MinWidth = 80, IsDefault = true };
    private readonly Button _cancel = new() { Content = "Cancel", MinWidth = 80, IsCancel = true };
    private CancellationTokenSource? _work;
    private bool _done;
    private readonly bool _kokoro;

    private VoiceDownloadWindow(bool kokoro)
    {
        _kokoro = kokoro;
        Title = "DJ voice";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        double megabytes = VoiceFiles.DownloadSize(kokoro) / 1e6;
        var what = new List<string>();
        if (!VoiceFiles.Installed)
        {
            what.Add("·  sherpa-onnx and ONNX Runtime (Apache 2.0, MIT), from NuGet");
            what.Add("·  piper-phonemize with espeak-ng (GPL 3), from NuGet");
            what.Add("·  Piper's LJ Speech voice (public domain), from sherpa-onnx's releases on GitHub");
        }
        if (kokoro)
            what.Add("·  Kokoro's voices - Kokoro-82M (Apache 2.0) - from sherpa-onnx's releases on GitHub");
        Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = "The DJ voice introduces the tunes of a playlist, spoken on this computer - nothing is sent anywhere. "
                         + (VoiceFiles.Installed ? $"Kokoro's voices are {megabytes:0} MB more, downloaded once:"
                            : kokoro ? $"It needs a speech engine and the voices, {megabytes:0} MB, downloaded once:"
                            : $"It needs a speech engine and a voice, {megabytes:0} MB, downloaded once:"),
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock
                {
                    Text = string.Join("\n", what),
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.8,
                },
                new TextBlock
                {
                    Text = $"They are kept in {(kokoro && VoiceFiles.Installed ? VoiceFiles.KokoroFolder : VoiceFiles.Folder)}, with their licences, and can be removed from the menu.",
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

    /// <summary>The window shown till the voice is downloaded or the user gives up: true when it is in place.</summary>
    /// <param name="kokoro">Kokoro's voices too - the engine first, if it is not yet downloaded.</param>
    public static async Task<bool> ShowAsync(Window owner, bool kokoro = false)
    {
        var window = new VoiceDownloadWindow(kokoro);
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
            _step.Text = p.Part < 1 ? $"{p.Step} {p.Part * 100:0}%" : p.Step;
            _bar.Value = p.Part;
            // All but the last touch done: the bar goes on moving, or it would look as if it had stopped.
            _bar.IsIndeterminate = p.Part >= 1;
        });
        try
        {
            await VoiceFiles.InstallAsync(progress, work.Token, _kokoro);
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
            _step.Text = $"The voice could not be downloaded: {ex.Message}.";
            _step.Foreground = Brushes.IndianRed;
        }
        _work = null;
        _bar.IsVisible = false;
        _download.IsEnabled = true;
        _download.Content = "Try again";
    }
}
