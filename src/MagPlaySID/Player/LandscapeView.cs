using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// The music as a landscape to fly into, in lines: each moment of the spectrum is a ridge that rises
/// on the horizon and comes towards the viewer, the bass in the tallest peaks down the middle, the
/// treble in lower ones out to the edges, and the land sinking to a flat grid close to the viewer.
/// It moves by the tune's own time, so it stands still when the tune is paused and rushes when it
/// fast-forwards. Nearer ridges hide what lies behind them, and the lines fade with distance. Worked
/// out and painted only when the tune has moved.
/// </summary>
internal sealed class LandscapeView : Control, ICustomHitTest
{
    /// <summary>Under the pointer anywhere in its bounds: tested so, not against each of the
    /// lines and shapes it last drew - every move of the mouse tested them all.</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    private const int Rows = 30;
    private const int Columns = 121;

    /// <summary>The columns either side of the middle that are always drawn in full; beyond them
    /// the far land is thinned.</summary>
    private const int DenseColumns = 40;

    /// <summary>The tune's samples between two ridges: twenty a second.</summary>
    private const int RowSamples = 2205;

    private const double Near = 1.0;
    private const double RowDepth = 0.4;

    /// <summary>A column's width, as a share of the view's height one unit of depth away: the same
    /// land however wide the view, its columns only widening towards the edges to reach them.</summary>
    private const double ColumnWidth = 0.42;

    private const double CameraHeight = 0.95;
    private const double HorizonAt = 0.52;

    /// <summary>How far off, as a share of the way to the horizon, the floor beyond the peaks starts
    /// to thin out: drawn in full, its lines would run together into a grey wall.</summary>
    private const double ThinFrom = 0.3;

    /// <summary>Of the far floor, one ridge in this many is drawn right across, and one column in half as many.</summary>
    private const int ThinRidges = 4;

    /// <summary>The tallest peak, as a share of the view's height, one unit of depth away.</summary>
    private const double PeakHeight = 1.2;

    /// <summary>How finely the fading with distance is drawn: as many pens as this.</summary>
    private const int Shades = 16;

    /// <summary>Below this share of its recent loudest a band leaves the ground flat: quiet is plain,
    /// loud is mountains.</summary>
    private const float GroundLevel = 0.6f;

    /// <summary>The height left to the peaks at the view's edges, as a share of those in the middle.</summary>
    private const double EdgeHeight = 0.5;

    /// <summary>How far off, as a share of the way to the horizon, the land starts to rise, and how
    /// far on it has risen in full: the peaks stay up until close to the viewer.</summary>
    private const double RiseFrom = 0.10, RiseOver = 0.28;

    private static readonly IBrush Ground = SidPlayerPalette.Brush(SidPlayerPalette.PanelBackground);
    private static readonly IPen Border = SidPlayerPalette.Pen(SidPlayerPalette.PanelBorder);
    private static readonly SKColor Land = new(SidPlayerPalette.PanelBackground.R, SidPlayerPalette.PanelBackground.G, SidPlayerPalette.PanelBackground.B);
    private static readonly SKColor[] Lines = Enumerable.Range(0, Shades)
        .Select(s => new SKColor(SidPlayerPalette.Title.R, SidPlayerPalette.Title.G, SidPlayerPalette.Title.B, (byte)(70 + (180 * s / (Shades - 1)))))
        .ToArray();
    private const float LineWidth = 0.8f;

    /// <summary>The ridges' heights, a ring: <see cref="_newest"/> is the one on the horizon.</summary>
    private readonly float[][] _heights = Enumerable.Range(0, Rows).Select(_ => new float[Columns]).ToArray();
    private int _newest;
    private long _row = -1;
    private double _between;

    /// <summary>The land as it is to be painted, three pictures in turn: the renderer may still be painting the
    /// one before.</summary>
    private readonly Scene[] _scenes = [new(), new(), new()];
    private int _nextScene;
    private readonly SmoothMesh _mesh = new();

    public LandscapeView() => ClipToBounds = true;

    /// <summary>On to the tune's sample <paramref name="at"/>: a new ridge from
    /// <paramref name="levels"/>, the spectrum's bands from low to high, each as a share of its recent
    /// loudest, for each one due.</summary>
    public void Update(IReadOnlyList<float> levels, long at)
    {
        long row = at / RowSamples;
        _between = (at % RowSamples) / (double)RowSamples;
        if (_row < 0)
            _row = row - 1;

        int due = (int)Math.Clamp(row - _row, 0, Rows);
        _row = row;
        for (int i = 0; i < due; i++)
        {
            _newest = (_newest + 1) % Rows;
            Ridge(levels, _heights[_newest]);
        }
        InvalidateVisual();
    }

    /// <summary>A flat land again, for a new tune.</summary>
    public void Clear()
    {
        foreach (var ridge in _heights)
            Array.Clear(ridge);
        _row = -1;
        _between = 0;
        InvalidateVisual();
    }

    /// <summary>A ridge from the bands: lowest in the middle, highest at the edges, the peaks falling
    /// away outward; the two sides a band apart, so the land is not a mirror.</summary>
    private static void Ridge(IReadOnlyList<float> levels, float[] heights)
    {
        int middle = Columns / 2;
        for (int column = 0; column < Columns; column++)
        {
            double out_ = Math.Abs(column - middle) / (double)middle;
            int band = (int)(out_ * (levels.Count - 2)) + (column > middle ? 1 : 0);
            double level = Math.Max(0, (levels[band] - GroundLevel) / (1 - GroundLevel));

            double falling = 1 - out_;
            heights[column] = (float)(Math.Pow(level, 1.5) * (EdgeHeight + (1 - EdgeHeight) * falling * falling));
        }
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Ground, bounds);
        if (bounds.Width >= 2 && bounds.Height >= 2)
        {
            var scene = _scenes[_nextScene];
            _nextScene = (_nextScene + 1) % _scenes.Length;
            // In the order of their age, the one on the horizon first.
            for (int age = 0; age < Rows; age++)
                _heights[(_newest - age + Rows) % Rows].CopyTo(scene.Heights[age], 0);
            scene.Row = _row;
            scene.Between = _between;
            context.Custom(new Paint(bounds, scene, _mesh));
        }
        context.DrawRectangle(Border, bounds.Deflate(0.5));
    }

    /// <summary>The land at one moment, and the places its points come at while it is painted.</summary>
    private sealed class Scene
    {
        public readonly float[][] Heights = Enumerable.Range(0, Rows).Select(_ => new float[Columns]).ToArray();
        public long Row;
        public double Between;
        public SKPoint[] NearRidge = new SKPoint[Columns], FarRidge = new SKPoint[Columns];
        public readonly double[] Across = new double[Columns];
    }

    private sealed class Paint(Rect bounds, Scene scene, SmoothMesh mesh) : ICustomDrawOperation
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
            mesh.ByCard = lease.GrContext is not null;
            mesh.Begin(lease.SkCanvas);
            Draw(bounds, scene, mesh);
            mesh.End();
        }
    }

    private static void Draw(Rect bounds, Scene scene, SmoothMesh mesh)
    {
        Spread(bounds, scene.Across);

        // From the horizon forward, each band of land covering what is behind it, and of its columns
        // only those in view: the nearer the land, the fewer.
        Project(scene.Heights[0], Depth(0, scene.Between), bounds, scene.Across, scene.FarRidge);
        for (int age = 1; age < Rows; age++)
        {
            double depth = Depth(age, scene.Between);
            Project(scene.Heights[age], depth, bounds, scene.Across, scene.NearRidge);
            var (near, far) = (scene.NearRidge, scene.FarRidge);

            int from = 0, to = Columns - 1;
            while (from < Columns / 2 && far[from + 1].X < 0)
                from++;
            while (to > Columns / 2 && far[to - 1].X > bounds.Width)
                to--;
            mesh.Band(far.AsSpan(from, to - from + 1), near.AsSpan(from, to - from + 1), Land);

            double distance = (depth - Near) / ((Rows - 1) * RowDepth);
            bool thin = distance > ThinFrom;
            bool across = !thin || (scene.Row - age) % ThinRidges == 0;
            int denseFrom = Math.Max(from, Columns / 2 - DenseColumns), denseTo = Math.Min(to, Columns / 2 + DenseColumns);
            var colour = Lines[(int)(Math.Pow(1 - Math.Clamp(distance, 0, 1), 1.4) * (Shades - 1))];

            int lineFrom = across ? from : denseFrom, lineTo = across ? to : denseTo;
            mesh.Line(near.AsSpan(lineFrom, lineTo - lineFrom + 1), LineWidth, colour);
            for (int column = from; column <= to; column++)
            {
                if (thin && (column < denseFrom || column > denseTo) && (column - Columns / 2) % (ThinRidges / 2) != 0)
                    continue;
                mesh.Line([near[column], far[column]], LineWidth, colour);
            }

            (scene.NearRidge, scene.FarRidge) = (far, near);
        }
    }

    /// <summary>How far away a ridge is that came over the horizon <paramref name="age"/> ridges ago,
    /// creeping forward between two ridges so the flight is smooth.</summary>
    private static double Depth(int age, double between) => Near + (Rows - 1 - age - between) * RowDepth;

    /// <summary>Where each column lies from the middle: evenly round the peaks, and further and further
    /// apart outward, so that the last are at the view's edges on the horizon.</summary>
    private static void Spread(Rect bounds, double[] across)
    {
        int middle = Columns / 2;
        double reach = bounds.Width / 2 / Math.Max(1, bounds.Height) * Depth(0, 0);
        double widening = Math.Max(0, reach / (ColumnWidth * middle) - 1);
        for (int column = 0; column < Columns; column++)
        {
            double out_ = (column - middle) / (double)middle;
            across[column] = ColumnWidth * (column - middle) * (1 + widening * out_ * out_);
        }
    }

    private static void Project(float[] heights, double depth, Rect bounds, double[] across, SKPoint[] points)
    {
        double horizon = bounds.Height * HorizonAt;
        double scale = bounds.Height / depth;

        // The land flattens only close to the viewer, and its far peaks keep more of their height than
        // distance alone would leave them: towers ahead, and a short floor to fly along.
        double far = Math.Clamp((depth - Near) / ((Rows - 1) * RowDepth), 0, 1);
        double rising = Math.Clamp((far - RiseFrom) / RiseOver, 0, 1);
        rising *= rising * (3 - 2 * rising);
        double rise = bounds.Height * PeakHeight * rising * Math.Pow(1 / depth, 0.5);
        for (int column = 0; column < Columns; column++)
        {
            points[column] = new SKPoint(
                (float)(bounds.Width / 2 + across[column] * scale),
                (float)(horizon + CameraHeight * scale * 0.9 - heights[column] * rise));
        }
    }
}
