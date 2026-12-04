using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MagSid.Playback;

namespace MagPlaySid.Player;

/// <summary>
/// A Sidplayer tune's credits on a card of their own: a header that folds it away, and the words on
/// a dark screen as the C64 prints them - its colours, reverse and graphics. Hidden for a tune with
/// none.
/// </summary>
internal sealed class CreditsView : Border
{
    private static readonly Color Accent = Color.FromRgb(0x3F, 0xC8, 0xFF);

    private readonly Screen _screen = new();
    private readonly Border _inset;
    private readonly TextBlock _label = new() { Text = "CREDITS", FontWeight = FontWeight.SemiBold, LetterSpacing = 2, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _chevron = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private bool _folded;

    /// <summary>The header was clicked: folded away, or opened.</summary>
    public event Action<bool>? FoldedChanged;

    public CreditsView()
    {
        IsVisible = false;
        HorizontalAlignment = HorizontalAlignment.Center;
        Margin = new Thickness(18, 2, 18, 6);
        Padding = new Thickness(6);
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        Background = SidPlayerPalette.Brush(SidPlayerPalette.PanelBackground);
        BorderBrush = SidPlayerPalette.Brush(SidPlayerPalette.PanelBorder);
        BoxShadow = new BoxShadows(new BoxShadow { Blur = 16, Color = Color.FromArgb(0x38, Accent.R, Accent.G, Accent.B) });

        _label.Foreground = new SolidColorBrush(Accent);
        _chevron.Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Subtitle);
        var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Accent), VerticalAlignment = VerticalAlignment.Center };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { dot, _label } };
        var header = new Border
        {
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Padding = new Thickness(8, 1, 8, 1),
            Child = new Grid { Children = { title, _chevron } },
        };
        header.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(header).Properties.IsLeftButtonPressed)
                return;
            Folded = !Folded;
            FoldedChanged?.Invoke(Folded);
            e.Handled = true;
        };
        ToolTip.SetTip(header, "Show or fold away the credits");

        _inset = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x07, 0x07, 0x0C)),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 8),
            Margin = new Thickness(0, 5, 0, 0),
            Child = _screen,
        };
        Child = new StackPanel { Children = { header, _inset } };
        Folded = false;
        Scale = 1;
    }

    public bool Folded
    {
        get => _folded;
        set
        {
            _folded = value;
            _inset.IsVisible = !value;
            _chevron.Text = value ? "▸" : "▾";
            // Folded, only a small pill with its name.
            MinWidth = value ? 130 : 0;
        }
    }

    public double Scale
    {
        set
        {
            _label.FontSize = 10 * value;
            _chevron.FontSize = 11 * value;
        }
    }

    public void Show(IReadOnlyList<ScreenCell?[]> rows)
    {
        _screen.Rows = rows;
        IsVisible = rows.Count > 0;
        _screen.InvalidateMeasure();
        _screen.InvalidateVisual();
    }

    /// <summary>The words' 40 columns, two points to a C64 pixel, smaller where there is no room.</summary>
    private sealed class Screen : Control
    {
        private const double Pixel = 1.75;
        private const int Width40 = SidplayerCredits.Columns * 8;

        private static readonly Dictionary<(int, bool), byte[]> Made = [];

        /// <summary>The C64's colours, the dark ones lifted to read on the dark screen.</summary>
        private static readonly IBrush[] Colours = new uint[]
        {
            0x4A4A55, 0xFFFFFF, 0xB5594C, 0x8AD0DE, 0xA766BC, 0x6DBB55, 0x6A5CD0, 0xE3EE88,
            0xB98443, 0x8A7220, 0xD08A7E, 0x6E6E6E, 0x9A9A9A, 0xB4F29E, 0x9D8CF0, 0xC4C4C4,
        }.Select(c => (IBrush)new SolidColorBrush(Color.FromUInt32(0xFF000000 | c))).ToArray();

        public IReadOnlyList<ScreenCell?[]> Rows { get; set; } = [];

        private static double PixelFor(double width) => Math.Min(Pixel, width / Width40);

        protected override Size MeasureOverride(Size available)
        {
            double pixel = PixelFor(available.Width);
            return new Size(Width40 * pixel, Rows.Count * 8 * pixel);
        }

        public override void Render(DrawingContext context)
        {
            double pixel = PixelFor(Bounds.Width);
            using var crisp = context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased });
            for (int row = 0; row < Rows.Count; row++)
                for (int column = 0; column < Rows[row].Length; column++)
                {
                    if (Rows[row][column] is not { } cell)
                        continue;
                    var key = ((int)cell.Code, cell.Lower);
                    if (!Made.TryGetValue(key, out var glyph))
                        Made[key] = glyph = C64Glyphs.Rows(cell.Code, cell.Lower);
                    var brush = Colours[cell.Colour & 15];
                    for (int y = 0; y < 8; y++)
                    {
                        int bits = cell.Reverse ? ~glyph[y] & 0xFF : glyph[y];
                        // Each run of lit pixels as one bar.
                        for (int x = 0; x < 8;)
                        {
                            if ((bits & (0x80 >> x)) == 0)
                            {
                                x++;
                                continue;
                            }
                            int from = x;
                            while (x < 8 && (bits & (0x80 >> x)) != 0)
                                x++;
                            context.FillRectangle(brush, new Rect(((column * 8) + from) * pixel, ((row * 8) + y) * pixel, (x - from) * pixel, pixel));
                        }
                    }
                }
        }
    }
}
