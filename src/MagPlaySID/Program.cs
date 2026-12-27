using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using MagSid.Audio.PortAudio;
using MagSid.Playback;

namespace MagPlaySid;

/// <summary>MagPlaySID: a .sid named on the command line - or opened with it - plays at once.</summary>
internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Started again as the DJ voice's own process: no window, only the voice.
        if (args.Length is 3 or 4 && args[0] == Dj.VoiceServer.Argument)
        {
            Environment.Exit(Dj.VoiceServer.Run(args));
            return;
        }
        // After an update: the old version waited for.
        args = AppUpdate.Starting(args);
        // Started again while it runs, by a tune double-clicked: the window there plays it, and this one ends.
        if (OneWindow.HandedOver(args))
            return;
        AppUpdate.TidyUp();
        // No full collection that stops every thread while the music plays, when one can be done
        // alongside: a stop of the sound's thread is a gap in the sound.
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
        // Above other programs, so that one spinning every core does not hold the music, and the window's
        // thread above all of this one's but the sound's.
        ProgramPriority.Raise();
        WindowPriority.Raise(ThreadPriority.Highest);
        AudioOutput.Open = PortAudioOutput.Open;
        args = Graphics.Choose(args);
        Graphics.Apply(BuildAvaloniaApp()).StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}

internal sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
        Name = "MagPlaySID";
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new PlayerWindow();
            desktop.MainWindow = window;
            OneWindow.Attend(window, OneWindow.FilesIn(desktop.Args ?? []));
            // On a Mac a file opened from Finder comes as an event, at start or while running.
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
                activatable.Activated += (_, e) =>
                {
                    if (e is not FileActivatedEventArgs files)
                        return;
                    window.OpenGiven(files.Files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
                    window.ComeForward();
                };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
