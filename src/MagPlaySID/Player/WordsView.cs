using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using MagSid.Playback;

namespace MagPlaySid.Player;

/// <summary>
/// A Singalong song's words as the Enhanced Sidplayer shows them, over the meter: its title, the
/// line being sung in light blue and the next one under it, dimmer, to read ahead - moved on by each
/// FLG the music plays. Its lines keep their own spacing, in a font of one width, as the words'
/// writer laid them out on the C64's 40 columns. Hidden for a tune with no words.
/// </summary>
internal sealed class WordsView : Border
{
    private static readonly FontFamily Mono = new("Menlo, Consolas, DejaVu Sans Mono, monospace");

    private readonly TextBlock _title = new() { FontFamily = Mono, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _now = new() { FontFamily = Mono, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _next = new() { FontFamily = Mono };
    private SidplayerWords? _words;
    private int _shown = -1;

    /// <summary>The C64's colours, a little lighter, so the dark ones read on the dark window.</summary>
    private static readonly Color[] C64 =
    [
        Color.FromRgb(0x00, 0x00, 0x00), Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0x68, 0x37, 0x2B), Color.FromRgb(0x70, 0xA4, 0xB2),
        Color.FromRgb(0x6F, 0x3D, 0x86), Color.FromRgb(0x58, 0x8D, 0x43), Color.FromRgb(0x35, 0x28, 0x79), Color.FromRgb(0xB8, 0xC7, 0x6F),
        Color.FromRgb(0x6F, 0x4F, 0x25), Color.FromRgb(0x43, 0x39, 0x00), Color.FromRgb(0x9A, 0x67, 0x59), Color.FromRgb(0x44, 0x44, 0x44),
        Color.FromRgb(0x6C, 0x6C, 0x6C), Color.FromRgb(0x9A, 0xD2, 0x84), Color.FromRgb(0x6C, 0x5E, 0xB5), Color.FromRgb(0x95, 0x95, 0x95),
    ];

    /// <summary>The line being sung: light blue, as the Singalong screen has it; the next, blue.</summary>
    private const int NowColour = 14, NextColour = 6;

    public WordsView()
    {
        IsVisible = false;
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Bottom;
        HorizontalAlignment = HorizontalAlignment.Center;
        Margin = new Thickness(0, 0, 0, 8);
        Padding = new Thickness(16, 6);
        CornerRadius = new CornerRadius(8);
        Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x0B, 0x0B, 0x12));
        _title.Foreground = new SolidColorBrush(Lifted(2, 0.45));
        Child = new StackPanel { Spacing = 1, Children = { _title, _now, _next } };
        Scale = 1;
    }

    /// <summary>How large the words are, as the window's font is.</summary>
    public double Scale
    {
        set
        {
            _title.FontSize = 11 * value;
            _now.FontSize = 15 * value;
            _next.FontSize = 13 * value;
            // Forty columns wide, centred: the words' own spaces place them as on the C64.
            _now.Width = _next.Width = 40 * 0.6 * _now.FontSize;
        }
    }

    /// <summary>A tune's words - or none, and the view hides.</summary>
    public void Show(SidplayerWords? words)
    {
        _words = words;
        _shown = -1;
        IsVisible = words is not null;
        _title.Text = words?.Title ?? "";
        _title.IsVisible = !string.IsNullOrEmpty(words?.Title);
        ShowLine(0);
    }

    /// <summary>The words at the <paramref name="flags"/>th FLG: that line sung, 0 before the first.</summary>
    public void ShowLine(int flags)
    {
        if (_words is not { } words || flags == _shown)
            return;
        _shown = flags;
        Fill(_now, flags >= 1 && flags <= words.Lines.Count ? words.Lines[flags - 1] : null, NowColour, 0.25);
        Fill(_next, flags < words.Lines.Count ? words.Lines[flags] : null, NextColour, 0.45, dim: true);
    }

    private static void Fill(TextBlock block, WordsLine? line, int colour, double lift, bool dim = false)
    {
        block.Inlines ??= [];
        block.Inlines.Clear();
        block.Opacity = dim ? 0.75 : 1;
        if (line is null || line.Runs.Count == 0)
        {
            // Kept a line high, so the words do not jump as one comes and goes.
            block.Inlines.Add(new Run(" "));
            return;
        }
        foreach (var run in line.Runs)
        {
            var c = Lifted(run.Colour >= 0 ? run.Colour : colour, lift);
            var inline = new Run(run.Text);
            if (run.Reverse)
            {
                inline.Background = new SolidColorBrush(c);
                inline.Foreground = new SolidColorBrush(SidPlayerPalette.Background);
            }
            else
                inline.Foreground = new SolidColorBrush(c);
            block.Inlines.Add(inline);
        }
    }

    /// <summary>A C64 colour mixed <paramref name="lift"/> of the way to white.</summary>
    private static Color Lifted(int colour, double lift)
    {
        var c = C64[colour & 15];
        byte Mix(byte v) => (byte)(v + ((255 - v) * lift));
        return Color.FromRgb(Mix(c.R), Mix(c.G), Mix(c.B));
    }
}
