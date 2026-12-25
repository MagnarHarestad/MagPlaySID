using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace MagPlaySid;

/// <summary>
/// Asked before HVSC is updated: where the user wants it kept. Where it is now, unless they choose
/// another folder - their copy is then copied there first, and the old one left alone.
/// </summary>
internal sealed class HvscPlaceWindow : Window
{
    private readonly string _folder;
    private readonly int _version;
    private readonly TextBlock _where = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _what = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
    private readonly TextBlock _wrong = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed, IsVisible = false };
    private string _place;
    private string? _answer;

    private HvscPlaceWindow(string folder, int version)
    {
        (_folder, _place, _version) = (folder, folder, version);
        Title = "New C64 music";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var choose = new Button { Content = "Choose another folder...", MinWidth = 80 };
        choose.Click += async (_, _) => await ChooseAsync();
        var update = new Button { Content = "Update", MinWidth = 80, IsDefault = true };
        update.Click += (_, _) =>
        {
            _answer = _place;
            Close();
        };
        var later = new Button { Content = "Not now", MinWidth = 80, IsCancel = true };
        later.Click += (_, _) => Close();
        string mine = HvscArchive.VersionOf(folder) is { } number ? $"#{number}" : "older";
        Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = $"HVSC, the big collection of C64 music, is out in a new version: #{version}. Yours is {mine}.",
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock { Text = "Where do you want to keep it?", Margin = new Thickness(0, 4, 0, 0) },
                _where,
                choose,
                _wrong,
                _what,
                new TextBlock
                {
                    Text = "You can go on listening meanwhile. After this, new versions are put in the same place by themselves.",
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.8,
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 4, 0, 0), Children = { update, later },
                },
            },
        };
        ShowPlace();
    }

    /// <summary>The C64Music folder HVSC is to be kept in; null when it is not to be updated now.</summary>
    public static async Task<string?> AskAsync(Window owner, string folder, int version)
    {
        var window = new HvscPlaceWindow(folder, version);
        await window.ShowDialog(owner);
        return window._answer;
    }

    private async Task ChooseAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose where to keep HVSC - it takes about 500 MB",
            AllowMultiple = false,
        });
        if (folders.Count == 0)
            return;
        if (folders[0].TryGetLocalPath() is { } chosen)
            Choose(chosen);
        else
            ShowWrong($"{folders[0].Name} is not a folder on this computer.");
    }

    private void Choose(string chosen)
    {
        var (place, wrong) = HvscArchive.PlaceIn(chosen, _folder);
        if (place is null)
        {
            ShowWrong(wrong!);
            return;
        }
        _place = place;
        ShowWrong(null);
        ShowPlace();
    }

    private void ShowWrong(string? wrong)
    {
        _wrong.Text = wrong;
        _wrong.IsVisible = wrong is not null;
    }

    private void ShowPlace()
    {
        _where.Text = _place;
        _what.Text = HvscArchive.SamePlace(_place, _folder) ? "This is where it is now. It is updated there."
            : HvscArchive.Find(_place) is { } there
                ? $"There is already an HVSC there{(HvscArchive.VersionOf(there) is { } number ? $", #{number}" : "")}. "
                  + $"{(HvscArchive.VersionOf(there) >= _version ? "That one is used from now on." : "That one is updated and used from now on.")} The one in {_folder} is left as it is."
            : $"Your HVSC is copied there first, and then updated. The one in {_folder} is left as it is - you can delete it afterwards.";
    }
}
