using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Rendering;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using MagSid.Playback;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// The spectrum a third way, as water: bars of little neon blocks standing on a swaying line, reaching
/// up or down as a slow swell passes along it, with thin lines of light rolling through them and
/// sparks riding along those lines. The music decides how high the swell stands at each place, low
/// notes on the left and high on the right, and how brightly the lights glow: each line of light with
/// its own share of the notes, flaring on a hit and dimming after. The swell itself moves by the
/// tune's own time, so it stands still when the tune is paused and rushes when it fast-forwards.
/// </summary>
internal sealed class NeonSpectrumView : Control, ICustomHitTest
{
    /// <summary>Under the pointer anywhere in its bounds: tested so, not against each of the
    /// lines and shapes it last drew - every move of the mouse tested them all.</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    private const int Bars = 96;
    private const float PeakFallPerFrame = 0.007f;

    /// <summary>Below this share of its recent loudest a band raises no water.</summary>
    private const float StillLevel = 0.38f;

    /// <summary>How much of the way to a new level a bar goes in a frame, up and down: the water
    /// lifts at once and settles slowly.</summary>
    private const float Lifting = 0.35f, Settling = 0.07f;

    /// <summary>The bars to each side that a line of light's height is evened out over.</summary>
    private const int SoftBars = 6;

    /// <summary>How finely the colour's sweep from blue to orange is drawn: as many brushes as this.</summary>
    private const int Shades = 16;

    private const int Sparks = 48;

    /// <summary>How finely a glow's strength is drawn: as many pens as this, made once.</summary>
    private const int GlowLevels = 8;

    /// <summary>How far a glow dims in a frame: about a second from full to none.</summary>
    private const float GlowFading = 0.018f;

    /// <summary>A glow's strength at rest, while there is music at all, and how much of it each bit
    /// of a level above its own recent average adds: a hit flares in a loud tune as in a quiet one.</summary>
    private const float GlowAtRest = 0.25f, GlowPerRise = 6f;

    /// <summary>How much of the way to a new level the recent average goes in a frame.</summary>
    private const float AverageFollowing = 0.02f;
    private const double Tau = 2 * Math.PI;

    /// <summary>A block's height as a share of the view's, the gap to the next as a share of a block.</summary>
    private const double BlockHeight = 0.022, BlockGap = 0.42;

    private static readonly (double At, Color Colour)[] Sweep =
    [
        (0.00, Color.FromRgb(0x2B, 0x4B, 0xC4)),
        (0.30, Color.FromRgb(0x64, 0x48, 0xBC)),
        (0.52, Color.FromRgb(0xB8, 0x3A, 0xB8)),
        (0.74, Color.FromRgb(0xDC, 0x62, 0x7A)),
        (1.00, Color.FromRgb(0xF6, 0xA6, 0x32)),
    ];

    /// <summary>The lines of light: where each lies about the middle, how many waves it has across
    /// the view, how fast it rolls, where it starts, and its colours' stops.</summary>
    private static readonly (double Lying, double Waves, double Speed, double Start, double Hue)[] Lights =
    [
        (0.05, 1.3, 0.22, 0.00, 0.0),
        (-0.04, 1.9, -0.16, 0.31, 0.5),
        (0.12, 2.6, 0.30, 0.62, 0.25),
        (0.00, 0.9, -0.10, 0.14, 0.75),
        (-0.10, 3.3, 0.38, 0.85, 1.0),
    ];

    private static readonly IBrush Back = SidPlayerPalette.Brush(SidPlayerPalette.PanelBackground);
    private static readonly IPen Border = SidPlayerPalette.Pen(SidPlayerPalette.PanelBorder);
    private static readonly IBrush Glow = new ImmutableLinearGradientBrush(
        [
            new ImmutableGradientStop(0.0, Color.FromArgb(0, 0x30, 0x20, 0x80)),
            new ImmutableGradientStop(0.5, Color.FromArgb(120, 0x30, 0x20, 0x80)),
            new ImmutableGradientStop(1.0, Color.FromArgb(0, 0x30, 0x20, 0x80)),
        ],
        startPoint: new RelativePoint(0, 0, RelativeUnit.Relative), endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));

    private static readonly SKColor[] Fill = Enumerable.Range(0, Shades).Select(shade => Solid(At(shade / (double)(Shades - 1)))).ToArray();
    private const byte HaloAlpha = 60;

    /// <summary>Each line of light's colours, bar by bar across the view, and the water line's.</summary>
    private static readonly SKColor[][] LightColours = Lights.Select(light => Across(light.Hue)).ToArray();
    private static readonly SKColor[] LineColours = Across(0);

    private static readonly SKColor Spark = new(0xFF, 0xF0, 0xDC, 240), SparkHalo = new(0xFF, 0xC8, 0x90),
        SparkMiddle = new(0xFF, 0xB0, 0xB0), SparkGlow = new(0xFF, 0x9A, 0xC8);

    private readonly float[] _raising = new float[Bars];
    private readonly float[] _levels = new float[Bars];
    private readonly float[] _peaks = new float[Bars];
    private readonly float[] _soft = new float[Bars];
    private readonly float[] _lightGlow = new float[Lights.Length];
    private readonly float[] _lightAverage = new float[Lights.Length];
    private float _sparkGlow;
    private float _sparkAverage;
    private readonly double[] _line = new double[Bars + 1];

    /// <summary>The picture to be painted, three in turn: the renderer may still be painting the one before.</summary>
    private readonly Scene[] _scenes = [new(), new(), new()];
    private int _nextScene;
    private readonly Painter _painter = new();
    private float _energy;
    private double _time;

    public NeonSpectrumView() => ClipToBounds = true;

    /// <summary>On to the tune's sample <paramref name="at"/>, from the spectrum's bands from low to
    /// high, each as a share of its recent loudest.</summary>
    public void Update(IReadOnlyList<float> bands, long at)
    {
        _time = at / (double)SidFilePlaybackEngine.SampleRate;
        for (int bar = 0; bar < Bars; bar++)
        {
            int from = bar * bands.Count / Bars, to = Math.Max(from + 1, (bar + 1) * bands.Count / Bars);
            float level = 0;
            for (int band = from; band < to; band++)
                level = Math.Max(level, bands[band]);
            _raising[bar] = Math.Max(0, (level - StillLevel) / (1 - StillLevel));
        }

        float sum = 0;
        for (int bar = 0; bar < Bars; bar++)
        {
            // Each with its neighbours, so the water stands in humps and not in spikes.
            float wanted = (_raising[Math.Max(0, bar - 2)] + 2 * _raising[Math.Max(0, bar - 1)] + 3 * _raising[bar]
                + 2 * _raising[Math.Min(Bars - 1, bar + 1)] + _raising[Math.Min(Bars - 1, bar + 2)]) / 9;
            _levels[bar] += (wanted - _levels[bar]) * (wanted > _levels[bar] ? Lifting : Settling);
            _peaks[bar] = _levels[bar] > _peaks[bar] ? _levels[bar] : Math.Max(_levels[bar], _peaks[bar] - PeakFallPerFrame);
            sum += _levels[bar];
        }
        _energy = sum / Bars;

        for (int bar = 0; bar < Bars; bar++)
        {
            float even = 0;
            int from = Math.Max(0, bar - SoftBars), to = Math.Min(Bars - 1, bar + SoftBars);
            for (int near = from; near <= to; near++)
                even += _levels[near];
            _soft[bar] = even / (to - from + 1);
        }

        for (int light = 0; light < Lights.Length; light++)
        {
            float share = 0;
            int from = light * Bars / Lights.Length, to = (light + 1) * Bars / Lights.Length;
            for (int bar = from; bar < to; bar++)
                share += _levels[bar];
            Flare(ref _lightGlow[light], ref _lightAverage[light], share / (to - from));
        }
        Flare(ref _sparkGlow, ref _sparkAverage, _energy);
        InvalidateVisual();
    }

    public void Clear()
    {
        Array.Clear(_raising);
        Array.Clear(_levels);
        Array.Clear(_peaks);
        Array.Clear(_soft);
        Array.Clear(_lightGlow);
        Array.Clear(_lightAverage);
        _sparkGlow = _sparkAverage = 0;
        _energy = 0;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Back, bounds);
        context.FillRectangle(Glow, bounds);

        double middle = bounds.Height / 2;
        double reach = middle - 4;
        for (int bar = 0; bar <= Bars; bar++)
        {
            double along = bar / (double)Bars;
            _line[bar] = middle + reach * (0.17 * _energy * Math.Sin(Tau * (1.1 * along - 0.21 * _time))
                + 0.05 * Math.Sin(Tau * (2.7 * along + 0.17 * _time)));
        }

        var scene = _scenes[_nextScene];
        _nextScene = (_nextScene + 1) % _scenes.Length;
        PlaceLights(scene, bounds, middle, reach);
        PlaceSparks(scene, bounds, middle, reach);
        PlaceBars(scene, bounds, reach);
        for (int bar = 0; bar <= Bars; bar++)
            scene.Line[bar] = new SKPoint((float)(bounds.Width * bar / Bars), (float)_line[bar]);
        context.Custom(new Paint(bounds, scene, _painter));

        context.DrawRectangle(Border, bounds.Deflate(0.5));
    }

    /// <summary>What is to be painted at one moment, where it stands in the view.</summary>
    private sealed class Scene
    {
        public readonly SKPoint[][] Lights = NeonSpectrumView.Lights.Select(_ => new SKPoint[Bars + 1]).ToArray();
        public readonly int[] LightGlow = new int[NeonSpectrumView.Lights.Length];
        public readonly SKPoint[] Line = new SKPoint[Bars + 1], Sparks = new SKPoint[NeonSpectrumView.Sparks];
        public int SparkCount, SparkGlow;
        public (float X, float Top, float Width, float Height, int Shade)[] Blocks = new (float, float, float, float, int)[1024];
        public int BlockCount;
    }

    private sealed class Paint(Rect bounds, Scene scene, Painter painter) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) => false;

        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                return;
            using var lease = feature.Lease();
            painter.ByCard = lease.GrContext is not null;
            painter.Paint(lease.SkCanvas, scene);
        }
    }

    /// <summary>Paints a <see cref="Scene"/>, on the renderer's thread alone.</summary>
    private sealed class Painter
    {
        private readonly SmoothMesh _mesh = new();

        /// <summary>Whether a graphics card draws (<see cref="SmoothMesh.ByCard"/>).</summary>
        public bool ByCard { set => _mesh.ByCard = value; }

        private readonly SKPaint _spark = new() { IsAntialias = true };
        private readonly SKColor[] _colours = new SKColor[Bars + 1];

        public void Paint(SKCanvas canvas, Scene scene)
        {
            // The lights and their sparks behind the bars, each with its glow under it.
            _mesh.Begin(canvas);
            for (int light = 0; light < scene.Lights.Length; light++)
            {
                int glow = scene.LightGlow[light];
                Shine(scene.Lights[light], LightColours[light], 6 + (glow * 2), 8 + (glow * 6));
                Shine(scene.Lights[light], LightColours[light], 2.5f + (glow * 0.6f), 30 + (glow * 12));
                Shine(scene.Lights[light], LightColours[light], 1.2f, 235);
            }
            _mesh.End();

            int bright = scene.SparkGlow;
            PaintSparks(canvas, scene, 6 + (bright * 1.6f), SparkGlow.WithAlpha((byte)(6 + (bright * 3))));
            PaintSparks(canvas, scene, 4 + bright, SparkMiddle.WithAlpha((byte)(14 + (bright * 5))));
            PaintSparks(canvas, scene, 2.5f + (bright * 0.5f), SparkHalo.WithAlpha((byte)(35 + (bright * 14))));
            PaintSparks(canvas, scene, 0, Spark);

            _mesh.Begin(canvas);
            foreach (var (x, top, width, height, shade) in scene.Blocks.AsSpan(0, scene.BlockCount))
            {
                _mesh.Block(x - 1, top - 1, width + 2, height + 2, Fill[shade].WithAlpha(HaloAlpha));
                _mesh.Block(x, top, width, height, Fill[shade]);
            }
            Shine(scene.Line, LineColours, 5, 70);
            Shine(scene.Line, LineColours, 1, 255);
            _mesh.End();
        }

        private void Shine(SKPoint[] line, SKColor[] colours, float width, int alpha)
        {
            for (int bar = 0; bar <= Bars; bar++)
                _colours[bar] = colours[bar].WithAlpha((byte)alpha);
            _mesh.Line(line, width, _colours);
        }

        /// <summary>The sparks as squares, or - <paramref name="round"/> them, all that is so near - their glow.</summary>
        private void PaintSparks(SKCanvas canvas, Scene scene, float round, SKColor colour)
        {
            _spark.Color = colour;
            float half = (SparkSize / 2) + (round / 2);
            for (int spark = 0; spark < scene.SparkCount; spark++)
            {
                var at = scene.Sparks[spark];
                canvas.DrawRoundRect(at.X - half, at.Y - half, half * 2, half * 2, round / 2, round / 2, _spark);
            }
        }
    }

    private const float SparkSize = 2;

    private void PlaceLights(Scene scene, Rect bounds, double middle, double reach)
    {
        for (int light = 0; light < Lights.Length; light++)
        {
            for (int bar = 0; bar <= Bars; bar++)
                scene.Lights[light][bar] = new SKPoint((float)(bounds.Width * bar / Bars), (float)LightAt(light, bar, middle, reach));
            scene.LightGlow[light] = GlowLevel(_lightGlow[light]);
        }
    }

    /// <summary>How high a line of light lies over a bar's place.</summary>
    private double LightAt(int light, int bar, double middle, double reach)
    {
        var (lying, waves, speed, start, _) = Lights[light];
        double height = 0.1 + 0.62 * _soft[Math.Min(bar, Bars - 1)];
        return middle + reach * (lying + height * Math.Sin(Tau * (waves * bar / Bars - speed * _time + start)));
    }

    /// <summary>Each bar up or down from the line by the swell at its place, lowest where the swell
    /// crosses the line.</summary>
    private void PlaceBars(Scene scene, Rect bounds, double reach)
    {
        double slot = (bounds.Width - 8) / Bars;
        double width = Math.Max(1.2, slot * 0.62);
        double block = Math.Max(1.6, bounds.Height * BlockHeight);
        double step = block * (1 + BlockGap);
        double tallest = reach * 1.05;

        scene.BlockCount = 0;
        for (int bar = 0; bar < Bars; bar++)
        {
            double along = (bar + 0.5) / Bars;
            double swell = Math.Clamp((Math.Sin(Tau * (1.7 * along - 0.13 * _time))
                + 0.55 * Math.Sin(Tau * (3.1 * along + 0.09 * _time + 0.3))) / 1.1, -1, 1);
            double shape = 0.22 + 0.78 * Math.Abs(swell);
            int way = swell >= 0 ? -1 : 1;
            double x = 4 + bar * slot + (slot - width) / 2;
            double y = _line[bar] + way * step * 0.5;

            int blocks = (int)(_levels[bar] * shape * tallest / step);
            double hue = 0.5 + 0.5 * Math.Sin(Tau * (1.3 * along - 0.07 * _time));
            for (int b = 0; b < blocks; b++)
                AddBlock(scene, ShadeOf(hue + 0.5 * b / Math.Max(1, blocks)), x, y + way * b * step, width, block, way);

            int peak = (int)(_peaks[bar] * shape * tallest / step);
            if (peak > blocks)
                AddBlock(scene, ShadeOf(hue + 0.5), x, y + way * peak * step, width, block * 0.6, way);
        }
    }

    private static void AddBlock(Scene scene, int shade, double x, double y, double width, double height, int way)
    {
        if (scene.BlockCount == scene.Blocks.Length)
            Array.Resize(ref scene.Blocks, scene.Blocks.Length * 2);
        scene.Blocks[scene.BlockCount++] = ((float)x, (float)(way < 0 ? y - height : y), (float)width, (float)height, shade);
    }

    /// <summary>The colour's sweep there and back, so a hue past either end comes back along it.</summary>
    private static int ShadeOf(double hue)
    {
        double folded = hue > 1 ? 2 - hue : hue;
        return (int)(Math.Clamp(folded, 0, 1) * (Shades - 1));
    }

    private void PlaceSparks(Scene scene, Rect bounds, double middle, double reach)
    {
        scene.SparkCount = 0;
        for (int spark = 0; spark < Sparks; spark++)
        {
            // Scattered by the golden ratio: the same places every time, and no two together.
            double seed = (spark * 0.618034) % 1;
            double other = (spark * 0.754878) % 1;
            if (Math.Sin(Tau * (other + (0.3 + seed * 0.5) * _time)) < 0)
                continue;

            // Each on a line of light, sliding along it the way the line rolls.
            int light = spark % Lights.Length;
            double along = (seed + Math.Sign(Lights[light].Speed) * (0.06 + other * 0.06) * _time) % 1;
            if (along < 0)
                along += 1;
            double place = along * Bars;
            int bar = (int)place;
            double on = LightAt(light, bar, middle, reach);
            double y = on + (LightAt(light, bar + 1, middle, reach) - on) * (place - bar);
            scene.Sparks[scene.SparkCount++] = new SKPoint((float)(bounds.Width * along), (float)y);
        }
        scene.SparkGlow = GlowLevel(_sparkGlow);
    }

    /// <summary>A glow on a frame: up at once as <paramref name="level"/> rises over its recent
    /// average, down slowly.</summary>
    private static void Flare(ref float glow, ref float average, float level)
    {
        float wanted = Math.Min(GlowAtRest, level * 2) + (level - average) * GlowPerRise;
        glow = Math.Max(Math.Clamp(wanted, 0, 1), glow - GlowFading);
        average += (level - average) * AverageFollowing;
    }

    private static int GlowLevel(float glow) => (int)(glow * (GlowLevels - 1));

    private static SKColor Solid(Color colour) => new(colour.R, colour.G, colour.B);

    /// <summary>The colours along a line of light, bar by bar, starting at <paramref name="start"/> of their
    /// sweep: evened out between five places of it.</summary>
    private static SKColor[] Across(double start)
    {
        var stops = Enumerable.Range(0, 5).Select(stop => At(Math.Abs(((start + stop / 2.0) % 2) - 1))).ToArray();
        return Enumerable.Range(0, Bars + 1).Select(bar =>
        {
            double along = bar * 4.0 / Bars;
            int stop = Math.Min(3, (int)along);
            var (from, to) = (stops[stop], stops[stop + 1]);
            double t = along - stop;
            return new SKColor((byte)(from.R + (to.R - from.R) * t), (byte)(from.G + (to.G - from.G) * t), (byte)(from.B + (to.B - from.B) * t));
        }).ToArray();
    }

    private static Color At(double position)
    {
        for (int i = 1; i < Sweep.Length; i++)
        {
            if (position > Sweep[i].At)
                continue;
            var (fromAt, from) = Sweep[i - 1];
            var (toAt, to) = Sweep[i];
            double t = (position - fromAt) / (toAt - fromAt);
            return Color.FromRgb((byte)(from.R + (to.R - from.R) * t), (byte)(from.G + (to.G - from.G) * t), (byte)(from.B + (to.B - from.B) * t));
        }
        return Sweep[^1].Colour;
    }
}
