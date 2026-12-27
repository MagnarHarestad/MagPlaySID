using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace MagPlaySid.Player;

/// <summary>
/// One palette for the whole player window, the same as the Windows editor's: the spectrum's sweep
/// runs ember to green across the frequency axis, and each voice's scope takes its colour from a
/// fixed point on that sweep - one gradient, sampled in four places.
/// </summary>
internal static class SidPlayerPalette
{
    public static readonly Color Background = Color.FromRgb(0x0B, 0x0B, 0x12);
    public static readonly Color PanelBackground = Color.FromRgb(0x12, 0x12, 0x1C);
    public static readonly Color PanelBorder = Color.FromRgb(0x25, 0x25, 0x38);

    public static readonly Color Title = Color.FromRgb(0xE8, 0xE8, 0xF4);
    public static readonly Color Subtitle = Color.FromRgb(0x78, 0x78, 0x95);
    public static readonly Color Control = Color.FromRgb(0xD8, 0xD8, 0xE8);
    public static readonly Color ControlHover = Color.FromRgb(0xFF, 0xFF, 0xFF);
    public static readonly Color ControlDisabled = Color.FromRgb(0x44, 0x44, 0x58);

    private static readonly (float Position, Color Colour)[] Sweep =
    [
        (0.00f, Color.FromRgb(0xF2, 0x6D, 0x5B)),   // ember red, the lowest bars
        (0.18f, Color.FromRgb(0xF2, 0xA8, 0x3C)),   // amber
        (0.38f, Color.FromRgb(0xE0, 0xD9, 0x62)),   // yellow
        (0.62f, Color.FromRgb(0x8F, 0xC9, 0xA8)),   // pale teal
        (1.00f, Color.FromRgb(0x3C, 0xE0, 0x8A)),   // green, the highest
    ];

    private static readonly float[] VoicePositions = [0.16f, 0.55f, 0.95f];

    /// <summary>The three colours the meters are painted in.</summary>
    public static Color MeterColour(int voice) => Sample(VoicePositions[voice % 3]);

    /// <summary>Colours for what is played: those of the voices and channels, the first ones furthest apart; those of
    /// a recording's notes, from the bass to the top; and that of a digi.</summary>
    public sealed record Scheme(string Name, Color[] Voices, Color[] Heights, Color Digi);

    private static Color[] Hex(params uint[] colours) => [.. colours.Select(c => Color.FromUInt32(0xFF000000 | c))];

    public static readonly Scheme[] Schemes =
    [
        new("Classic", [MeterColour(0), MeterColour(1), MeterColour(2)], [MeterColour(2), MeterColour(2), MeterColour(2), MeterColour(1), MeterColour(1), MeterColour(0), MeterColour(0)], Sample(0f)),
        new("Neon", Hex(0x35D6FF, 0xFF4F9A, 0xFFC83D, 0x8C7BFF, 0x4BE38C, 0xFF7A45, 0x5C9DFF, 0xD96BFF), Hex(0x7A5CFF, 0x3E8BFF, 0x2FD8E8, 0x58E08A, 0xFFD24A, 0xFF8A4A, 0xFF4F8B), Color.FromRgb(0xFF, 0x7A, 0x45)),
        new("Northern lights", Hex(0x7FDCC4, 0xAF9FFF, 0xFFB78C, 0x7DB7FF, 0xEE90B6, 0xCBE087, 0x5FC6E0, 0xEBCB72), Hex(0x6C7DFA, 0x56A8F5, 0x5FD0C5, 0xA6DD8C, 0xF0D57A, 0xF5A97F, 0xEE8BA8), Color.FromRgb(0xF5, 0x8F, 0xA0)),
        new("Commodore", Hex(0x8683FF, 0xEDF171, 0xE07F85, 0x75CEC8, 0xA9FF9F, 0xC468D0, 0xD98B48, 0xC4C4CC), Hex(0x5B58E8, 0x9A5CDC, 0xD0707A, 0xD98B48, 0xEDF171, 0xA9FF9F, 0x75CEC8), Color.FromRgb(0xD9, 0x8B, 0x48)),
        new("Ember", Hex(0xF5A53A, 0x4FD1B5, 0xF06F8E, 0xE6DB62, 0x62ACF0, 0xB593EE, 0x5CDB7E, 0xF07F4F), Hex(0xF2604F, 0xF28C3C, 0xF2C03C, 0xC9DB62, 0x63D28A, 0x45C7C7, 0x5FA3F2), Color.FromRgb(0xF2, 0x6D, 0x5B)),
    ];

    /// <summary>The colours chosen in the menu; the first of them until others are.</summary>
    public static Scheme Chosen { get; private set; } = Schemes[0];

    /// <summary>Chooses the colours called <paramref name="name"/>, the first of them if none is.</summary>
    public static void Choose(string? name)
    {
        Chosen = Schemes.FirstOrDefault(s => s.Name == name) ?? Schemes[0];
        foreach (var (key, brush) in AccentBrushes)
            brush.Color = AccentAs(key.Alpha, key.Lighter);
    }

    /// <summary>The colour of what plays and what is chosen, all over the window: the second voice's.</summary>
    public static Color Accent => VoiceColour(1);

    private static readonly Dictionary<(int Alpha, bool Lighter), SolidColorBrush> AccentBrushes = [];

    /// <summary>A brush of the accent that changes with the colours chosen, so what has been given it once need not be told
    /// of it. Asked for by the window's own thread only.</summary>
    /// <param name="lighter">Halfway to white, as under the pointer.</param>
    public static IBrush AccentBrush(int alpha = 255, bool lighter = false)
    {
        if (!AccentBrushes.TryGetValue((alpha, lighter), out var brush))
            AccentBrushes[(alpha, lighter)] = brush = new SolidColorBrush(AccentAs(alpha, lighter));
        return brush;
    }

    private static Color AccentAs(int alpha, bool lighter) => WithAlpha(lighter ? Blend(Accent, Colors.White, 0.5f) : Accent, alpha);

    /// <summary>The colour of a voice or channel, from 0: neighbours differ, however many there are.</summary>
    public static Color VoiceColour(int voice) => Chosen.Voices[voice % Chosen.Voices.Length];

    /// <summary>The colour of a note of a recording, by how high it is: its key from C-0 on.</summary>
    public static Color HeightColour(int key)
    {
        var colours = Chosen.Heights;
        float at = Math.Clamp((key - 12) / 72f, 0, 1) * (colours.Length - 1);
        int below = Math.Min((int)at, colours.Length - 2);
        return Blend(colours[below], colours[below + 1], at - below);
    }

    /// <summary>A colour so far on the way to another.</summary>
    public static Color Blend(Color from, Color to, float share) => Color.FromRgb(
        (byte)(from.R + ((to.R - from.R) * share)), (byte)(from.G + ((to.G - from.G) * share)), (byte)(from.B + ((to.B - from.B) * share)));

    /// <summary>A digi's: apart from the voices', as it is played apart from them.</summary>
    public static Color Digi => Chosen.Digi;

    /// <summary>The sweep at <paramref name="position"/> in [0, 1], linearly between stops.</summary>
    public static Color Sample(float position)
    {
        position = Math.Clamp(position, 0f, 1f);

        for (int i = 1; i < Sweep.Length; i++)
        {
            if (position > Sweep[i].Position)
                continue;

            var (fromAt, from) = Sweep[i - 1];
            var (toAt, to) = Sweep[i];
            float t = toAt > fromAt ? (position - fromAt) / (toAt - fromAt) : 0f;

            return Color.FromRgb(
                (byte)(from.R + ((to.R - from.R) * t)),
                (byte)(from.G + ((to.G - from.G) * t)),
                (byte)(from.B + ((to.B - from.B) * t)));
        }

        return Sweep[^1].Colour;
    }

    public static Color WithAlpha(Color colour, int alpha) => Color.FromArgb((byte)alpha, colour.R, colour.G, colour.B);

    private static readonly ConcurrentDictionary<Color, ImmutableSolidColorBrush> Brushes = new();
    private static readonly ConcurrentDictionary<(Color, double), ImmutablePen> Pens = new();

    /// <summary>The brush of a colour - one, made once and never changed: the views ask for their
    /// colours on every frame, and a new brush each time is that much garbage a second.</summary>
    public static IBrush Brush(Color colour) => Brushes.GetOrAdd(colour, c => new ImmutableSolidColorBrush(c));

    /// <summary>A pen of a colour and thickness, as <see cref="Brush"/> is: made once.</summary>
    public static IPen Pen(Color colour, double thickness = 1) =>
        Pens.GetOrAdd((colour, thickness), key => new ImmutablePen(Brushes.GetOrAdd(key.Item1, c => new ImmutableSolidColorBrush(c)), key.Item2));

    /// <summary>The panels' colours at the top and at the bottom.</summary>
    public static readonly Color PanelTop = Color.FromRgb(0x16, 0x16, 0x22), PanelFoot = Color.FromRgb(0x0D, 0x0D, 0x16);

    /// <summary>A panel's inset background - a hair lighter at the top, which reads as depth.</summary>
    public static IBrush PanelFill() => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(PanelTop, 0),
            new GradientStop(PanelFoot, 1),
        },
    };
}
