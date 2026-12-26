using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// Lines, blocks and bands of ground with smooth edges, gathered as triangles and drawn many at a time.
/// Skia works out the smooth edges of a shape with many corners on the processor, pixel by pixel, and sends the
/// graphics card a picture of it: a few dozen such shapes over a full screen take longer than a picture may.
/// Here an edge is a rim of triangles, a pixel wide, that fades to nothing, which the card does by itself.
/// What is added first is drawn first. The arrays are kept from picture to picture.
/// Between <see cref="Begin"/> and <see cref="End"/>, on one thread.
/// With no graphics card it is the other way round, and Skia draws the shapes itself (<see cref="ByCard"/>).
/// </summary>
internal sealed class SmoothMesh
{
    /// <summary>The corners of the triangles are numbered with 16 bits: at this many points they are drawn, and
    /// new ones begun.</summary>
    private const int Full = 65_000;

    /// <summary>How far out a corner may reach where an edge turns, in its width on each side: a line that would
    /// reach further ends there and begins again; the ground reaches as far as a needle's point.</summary>
    private const float SharpLine = 1.6f, SharpShape = 4, SharpGround = 20;

    private SKPoint[] _at = new SKPoint[4096];
    private SKColor[] _colour = new SKColor[4096];
    private ushort[] _corner = new ushort[12288];
    private int _points, _corners;
    private readonly (SKPoint[] At, SKColor[] Colour)?[] _pointsOf = new (SKPoint[], SKColor[])?[20];
    private readonly ushort[]?[] _cornersOf = new ushort[]?[20];
    private readonly SKPaint _paint = new() { Color = SKColors.White };
    private SKCanvas? _canvas;

    /// <summary>One pixel of the screen, in the canvas' own measure.</summary>
    private float _pixel = 1;

    /// <summary>Whether a graphics card draws. Without one, triangles take longer than the shapes do.</summary>
    public bool ByCard { get; set; } = true;

    private readonly SKPath _path = new();

    /// <summary>Without a card: lines after one another in one colour and width, drawn together.</summary>
    private readonly SKPath _lines = new();
    private (SKColor Colour, float Width) _linesOf;

    /// <summary>Skia's paint for a shape drawn without a card, or for a line of <paramref name="width"/>: after what
    /// has been added so far.</summary>
    private SKPaint Plain(SKColor colour, float width = 0, bool round = false)
    {
        Flush();
        return Paint(colour, width, round);
    }

    private SKPaint Paint(SKColor colour, float width, bool round)
    {
        _plain.BlendMode = _paint.BlendMode;
        _plain.Shader = _paint.Shader;
        _plain.Color = colour;
        _plain.Style = width > 0 ? SKPaintStyle.Stroke : SKPaintStyle.Fill;
        _plain.StrokeWidth = width;
        _plain.StrokeMiter = Pointed ? LongestPoint : 4;
        (_plain.StrokeCap, _plain.StrokeJoin) = round ? (SKStrokeCap.Round, SKStrokeJoin.Round) : (SKStrokeCap.Butt, SKStrokeJoin.Miter);
        return _plain;
    }

    private readonly SKPaint _plain = new() { IsAntialias = true };

    /// <summary>The path begun anew through <paramref name="at"/>.</summary>
    private SKPath Through(ReadOnlySpan<SKPoint> at, bool closed)
    {
        _path.Rewind();
        _path.MoveTo(at[0]);
        for (int k = 1; k < at.Length; k++)
            _path.LineTo(at[k]);
        if (closed)
            _path.Close();
        return _path;
    }

    /// <summary>Whether a line's sharp turns come to a point, as far out as Avalonia's own pens draw it: noise is
    /// all points. For lines that are not see-through: point and line lie over one another.</summary>
    public bool Pointed { get; set; }

    /// <summary>The longest point drawn, in half the line's width: of a sharper turn there is none.</summary>
    private const float LongestPoint = 10;

    /// <summary>What is added from here on goes on <paramref name="canvas"/>, whose place and size are not to change
    /// until <see cref="End"/>; the colours times those of <paramref name="shader"/>, if there is one.</summary>
    public void Begin(SKCanvas canvas, SKBlendMode blend = SKBlendMode.SrcOver, SKShader? shader = null)
    {
        _canvas = canvas;
        _paint.Shader = shader;
        var matrix = canvas.TotalMatrix;
        float scale = MathF.Sqrt((matrix.ScaleX * matrix.ScaleX) + (matrix.SkewY * matrix.SkewY));
        _pixel = scale > 0.01f ? 1 / scale : 1;
        _paint.BlendMode = blend;
        _points = _corners = 0;
    }

    /// <summary>What has been added, drawn.</summary>
    public void End()
    {
        Flush();
        _canvas = null;
        _paint.Shader = _plain.Shader = null;
    }

    private void Flush()
    {
        if (_corners > 0 && _canvas is { } canvas)
        {
            // Skia takes whole arrays only: the ones just large enough, what is over in them triangles of no size.
            var (at, colour) = _pointsOf[Size(_points)] ??= (new SKPoint[1 << Size(_points)], new SKColor[1 << Size(_points)]);
            var corner = _cornersOf[Size(_corners)] ??= new ushort[(1 << Size(_corners)) / 3 * 3 + 3];
            _at.AsSpan(0, _points).CopyTo(at);
            at.AsSpan(_points).Fill(_at[0]);
            _colour.AsSpan(0, _points).CopyTo(colour);
            _corner.AsSpan(0, _corners).CopyTo(corner);
            corner.AsSpan(_corners).Clear();
            using var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, at, null, colour, corner);
            canvas.DrawVertices(vertices, SKBlendMode.Modulate, _paint);
        }
        _points = _corners = 0;
        if (!_lines.IsEmpty)
        {
            _canvas?.DrawPath(_lines, Paint(_linesOf.Colour, _linesOf.Width, round: false));
            _lines.Rewind();
        }
    }

    /// <summary>Of the arrays kept for drawing, each twice as long as the one before, the shortest for so many.</summary>
    private static int Size(int count) => Math.Max(6, 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(count - 1)));

    private void Reserve(int points, int corners)
    {
        if (_points + points > Full)
            Flush();
        if (_points + points > _at.Length)
        {
            int size = Math.Max(_points + points, _at.Length * 2);
            Array.Resize(ref _at, size);
            Array.Resize(ref _colour, size);
        }
        if (_corners + corners > _corner.Length)
            Array.Resize(ref _corner, Math.Max(_corners + corners, _corner.Length * 2));
    }

    private void Point(float x, float y, SKColor colour)
    {
        _at[_points] = new SKPoint(x, y);
        _colour[_points++] = colour;
    }

    private void Triangle(int a, int b, int c)
    {
        _corner[_corners++] = (ushort)a;
        _corner[_corners++] = (ushort)b;
        _corner[_corners++] = (ushort)c;
    }

    private static SKColor Faded(SKColor colour, float share) => colour.WithAlpha((byte)((colour.Alpha * share) + 0.5f));

    /// <summary>A line through <paramref name="at"/>, in one colour.</summary>
    public void Line(ReadOnlySpan<SKPoint> at, float width, SKColor colour) => Line(at, width, [colour]);

    /// <summary>A line through <paramref name="at"/>, with a colour for each point - or one for all.</summary>
    public void Line(ReadOnlySpan<SKPoint> at, float width, ReadOnlySpan<SKColor> colours)
    {
        if (!ByCard && colours.Length == 1 && at.Length > 1)
        {
            if (_linesOf != (colours[0], width))
                Flush();
            _linesOf = (colours[0], width);
            _lines.MoveTo(at[0]);
            for (int k = 1; k < at.Length; k++)
                _lines.LineTo(at[k]);
            return;
        }
        // In parts, from one sharp turn to the next.
        const int Longest = 4000;
        for (int from = 0, to; from < at.Length - 1; from = to)
        {
            to = from + 1;
            while (to < at.Length - 1 && to - from < Longest && Reach(at, to) <= SharpLine)
                to++;
            int count = to - from + 1;
            Part(at.Slice(from, count), width, colours.Length == 1 ? colours : colours.Slice(from, count));
            if (Pointed && to < at.Length - 1)
                AtTurn(at, to, width, colours.Length == 1 ? colours[0] : colours[to]);
        }
    }

    /// <summary>The point a line comes to where it turns sharply: from its whole width to nothing.</summary>
    private void AtTurn(ReadOnlySpan<SKPoint> at, int k, float width, SKColor colour)
    {
        float reach = Reach(at, k);
        if (reach is <= SharpLine or > LongestPoint)
            return;
        var (before, after) = Around(at, k);
        float x = before.X - after.X, y = before.Y - after.Y, far = MathF.Sqrt((x * x) + (y * y));
        (x, y) = (x / far, y / far);
        float length = width / 2 * reach;
        var turn = at[k];
        Reserve(12, 36);
        int first = _points;
        // As wide as the line, then a pixel wide, and from there on fainter and fainter.
        float pixelWide = Math.Max(0, 1 - (_pixel / width));
        Row(0, Math.Max(width, _pixel), Math.Min(1, width / _pixel));
        Row(pixelWide, Math.Min(width, _pixel), Math.Min(1, width / _pixel));
        Row(1, 0, 0);
        Strips(first, 3, 4);

        void Row(float along, float wide, float share)
        {
            var p = new SKPoint(turn.X + (x * length * along), turn.Y + (y * length * along));
            float outer = (Math.Max(wide, _pixel) + _pixel) / 2, inner = Math.Max(0, wide - _pixel) / 2;
            var full = Faded(colour, share);
            Point(p.X - (y * outer), p.Y + (x * outer), colour.WithAlpha(0));
            Point(p.X - (y * inner), p.Y + (x * inner), full);
            Point(p.X + (y * inner), p.Y - (x * inner), full);
            Point(p.X + (y * outer), p.Y - (x * outer), colour.WithAlpha(0));
        }
    }

    private void Part(ReadOnlySpan<SKPoint> at, float width, ReadOnlySpan<SKColor> colours)
    {
        // Across it: full in the middle, none at the sides. A line thinner than a pixel is a pixel wide, and
        // fainter. A fine one has one point in its middle, a wider one two, a pixel in from its sides.
        float strength = Math.Min(1, width / _pixel);
        bool fine = width < 1.5f * _pixel;
        float outer = fine ? Math.Max(width, _pixel) : (width + _pixel) / 2, inner = (width - _pixel) / 2;
        int across = fine ? 3 : 4;
        Reserve(at.Length * across, (at.Length - 1) * (across - 1) * 6);
        int first = _points;
        for (int k = 0; k < at.Length; k++)
        {
            var (nx, ny) = Side(at, k, SharpLine);
            var p = at[k];
            var colour = colours.Length == 1 ? colours[0] : colours[k];
            var none = colour.WithAlpha(0);
            if (strength < 1)
                colour = Faded(colour, strength);
            Point(p.X + (nx * outer), p.Y + (ny * outer), none);
            if (fine)
            {
                Point(p.X, p.Y, colour);
            }
            else
            {
                Point(p.X + (nx * inner), p.Y + (ny * inner), colour);
                Point(p.X - (nx * inner), p.Y - (ny * inner), colour);
            }
            Point(p.X - (nx * outer), p.Y - (ny * outer), none);
        }
        Strips(first, at.Length, across);
    }

    /// <summary>Two triangles between each point of a strip and the next, for each of the strips side by side.</summary>
    private void Strips(int first, int count, int across)
    {
        for (int k = 0; k < count - 1; k++)
        {
            for (int s = 0; s < across - 1; s++)
            {
                int a = first + (k * across) + s, b = a + across;
                Triangle(a, a + 1, b);
                Triangle(a + 1, b + 1, b);
            }
        }
    }

    /// <summary>Which way a line's side is at its point <paramref name="k"/>, and how far out it goes there: farther
    /// where the line turns, so that it is as wide in the turn as before and after it, but not more than
    /// <paramref name="most"/>.</summary>
    private static (float X, float Y) Side(ReadOnlySpan<SKPoint> at, int k, float most)
    {
        var (before, after) = Around(at, k);
        float x = before.X + after.X, y = before.Y + after.Y, length = MathF.Sqrt((x * x) + (y * y));
        if (length < 1e-3f)
            return (-before.Y, before.X);
        // Half the way between the two is the turn's middle: the sharper the turn, the shorter their sum.
        float reach = Math.Min(most, 2 / length) / length;
        return (-y * reach, x * reach);
    }

    /// <summary>How far out the corner at <paramref name="k"/> reaches: 1 where the line goes straight on.</summary>
    private static float Reach(ReadOnlySpan<SKPoint> at, int k)
    {
        var (before, after) = Around(at, k);
        float x = before.X + after.X, y = before.Y + after.Y;
        return 2 / MathF.Max(1e-3f, MathF.Sqrt((x * x) + (y * y)));
    }

    /// <summary>The way a line goes before its point <paramref name="k"/> and after it.</summary>
    private static ((float X, float Y) Before, (float X, float Y) After) Around(ReadOnlySpan<SKPoint> at, int k)
    {
        var before = k > 0 ? Along(at[k - 1], at[k]) : default;
        var after = k < at.Length - 1 ? Along(at[k], at[k + 1]) : default;
        return (before == default ? after : before, after == default ? before : after);
    }

    private static (float X, float Y) Along(SKPoint a, SKPoint b)
    {
        float x = b.X - a.X, y = b.Y - a.Y, length = MathF.Sqrt((x * x) + (y * y));
        return length < 1e-4f ? default : (x / length, y / length);
    }

    /// <summary>An upright block.</summary>
    public void Block(float left, float top, float width, float height, SKColor colour)
    {
        if (width <= 0 || height <= 0)
            return;
        if (!ByCard)
        {
            _canvas!.DrawRect(left, top, width, height, Plain(colour));
            return;
        }
        Reserve(8, 30);
        float x = left + (width / 2), y = top + (height / 2);
        float strength = Math.Min(1, width / _pixel) * Math.Min(1, height / _pixel);
        float inX = Math.Abs(width - _pixel) / 2, inY = Math.Abs(height - _pixel) / 2;
        float outX = (width + _pixel) / 2, outY = (height + _pixel) / 2;
        var none = colour.WithAlpha(0);
        if (strength < 1)
            colour = Faded(colour, strength);
        int o = _points;
        Point(x - inX, y - inY, colour);
        Point(x + inX, y - inY, colour);
        Point(x + inX, y + inY, colour);
        Point(x - inX, y + inY, colour);
        Point(x - outX, y - outY, none);
        Point(x + outX, y - outY, none);
        Point(x + outX, y + outY, none);
        Point(x - outX, y + outY, none);
        Triangle(o, o + 1, o + 2);
        Triangle(o, o + 2, o + 3);
        for (int side = 0; side < 4; side++)
        {
            int next = (side + 1) % 4;
            Triangle(o + side, o + 4 + side, o + 4 + next);
            Triangle(o + side, o + 4 + next, o + next);
        }
    }

    /// <summary>The light across a blurred edge, from inside it outward: how far from the edge, in the blur's
    /// own measure, and how much of the shape is there.</summary>
    private static readonly (float Out, float Share)[] Blurred =
        [(-2.2f, 1), (-1.4f, 0.92f), (-0.7f, 0.76f), (0, 0.5f), (0.7f, 0.24f), (1.4f, 0.08f), (2.2f, 0)];
    private static readonly (float Out, float Share)[] Sharp = [(-0.5f, 1), (0.5f, 0)];

    /// <summary>A line from one point to another with round ends, blurred by so much: Skia's sigma.</summary>
    public void SoftLine(SKPoint from, SKPoint to, float width, float blur, SKColor colour, bool square = false)
    {
        var (dx, dy) = Along(from, to);
        float length = MathF.Sqrt(((to.X - from.X) * (to.X - from.X)) + ((to.Y - from.Y) * (to.Y - from.Y)));
        if ((dx, dy) == default)
            (dx, dy, length) = (1, 0, 0);
        // The light at each point of a net over it is its light across times its light along: closely that of a
        // line with round ends, when these are counted as square ones a little shorter.
        const int Across = 9, Rows = 12;
        float reach = (width / 2) + (2.4f * blur), cap = square ? 0 : width * 0.39f;
        Span<float> side = stackalloc float[Across];
        for (int s = 0; s < Across; s++)
            side[s] = Under(reach * ((2f * s / (Across - 1)) - 1), -width / 2, width / 2, blur);
        Reserve(Rows * Across, (Rows - 1) * (Across - 1) * 6);
        int first = _points;
        // Close together at the ends, where the light changes; a short one's rows evenly all the way.
        float near = Math.Min(reach, length / 2);
        for (int row = 0; row < Rows; row++)
        {
            bool start = row < Rows / 2;
            float share = (start ? row : Rows - 1 - row) / ((Rows / 2) - 1f);
            float past = -reach + (share * (reach + near)), along = start ? past : length - past;
            if (length < 2 * reach)
                along = -reach + ((length + (2 * reach)) * row / (Rows - 1f));
            float there = Under(along, -cap, length + cap, blur);
            for (int s = 0; s < Across; s++)
            {
                float aside = reach * ((2f * s / (Across - 1)) - 1);
                Point(from.X + (dx * along) - (dy * aside), from.Y + (dy * along) + (dx * aside), Faded(colour, side[s] * there));
            }
        }
        Strips(first, Rows, Across);
    }

    /// <summary>How much light there is at a place, of what reaches from one to another and is blurred.</summary>
    private static float Under(float at, float from, float to, float blur) => Math.Clamp(Rise((to - at) / blur) - Rise((from - at) / blur), 0, 1);

    /// <summary>The sum of the bell curve up to <paramref name="x"/>, near enough.</summary>
    private static float Rise(float x) => 1 / (1 + MathF.Exp(-1.7f * x));

    /// <summary>A shape within so many corners, its sides not crossing one another; blurred by so much - Skia's
    /// sigma - or with a smooth edge.</summary>
    public void Shape(ReadOnlySpan<SKPoint> at, SKColor colour, float blur = 0)
    {
        int n = at.Length;
        if (n < 3)
            return;
        if (!ByCard && blur <= 0)
        {
            _canvas!.DrawPath(Through(at, closed: true), Plain(colour));
            return;
        }
        var rings = blur > 0 ? Blurred : Sharp;
        float ring = blur > 0 ? blur : _pixel;
        Reserve(n * rings.Length, ((n - 2) * 3) + (n * (rings.Length - 1) * 6));
        int first = _points;
        Span<SKPoint> outward = n <= 256 ? stackalloc SKPoint[n] : new SKPoint[n];
        _inside.Clear();
        Outward(at, outward, hole: false);
        Span<int> round = n <= 256 ? stackalloc int[n] : new int[n];
        for (int k = 0; k < n; k++)
            round[k] = k;
        Inside(at, round, 0, _inside);
        for (int k = 0; k < n; k++)
        {
            foreach (var (out_, share) in rings)
                Point(at[k].X + (outward[k].X * out_ * ring), at[k].Y + (outward[k].Y * out_ * ring), Faded(colour, share));
        }
        for (int k = 0; k < n; k++)
        {
            int next = (k + 1) % n;
            for (int r = 0; r < rings.Length - 1; r++)
            {
                int a = first + (k * rings.Length) + r, b = first + (next * rings.Length) + r;
                Triangle(a, a + 1, b);
                Triangle(a + 1, b + 1, b);
            }
        }
        foreach (ushort corner in _inside)
            _corner[_corners++] = (ushort)(first + (corner * rings.Length));
    }

    private readonly List<ushort> _inside = [];

    /// <summary>For an outline of so many corners: how far out from each its rim is to go, for each pixel of its
    /// width - into it, for one round a hole.</summary>
    public static void Outward(ReadOnlySpan<SKPoint> at, Span<SKPoint> outward, bool hole)
    {
        int n = at.Length;
        // Which side of its edge is out: told from the way round its corners go.
        float area = 0;
        for (int k = 0; k < n; k++)
            area += (at[k].X * at[(k + 1) % n].Y) - (at[k].Y * at[(k + 1) % n].X);
        bool forward = area > 0 != hole;
        Span<SKPoint> three = stackalloc SKPoint[3];
        for (int k = 0; k < n; k++)
        {
            (three[0], three[1], three[2]) = (at[(k + n - 1) % n], at[k], at[(k + 1) % n]);
            var (nx, ny) = Side(three, 1, SharpShape);
            outward[k] = forward ? new SKPoint(-nx, -ny) : new SKPoint(nx, ny);
        }
    }

    /// <summary>The triangles within an outline, its corners named by <paramref name="round"/> in their order: added
    /// to <paramref name="inside"/>, numbered from <paramref name="first"/>. One corner after another is cut off,
    /// where nothing else of the shape is within what is cut. What <paramref name="round"/> holds is used up.</summary>
    public static void Inside(ReadOnlySpan<SKPoint> at, Span<int> round, int first, List<ushort> inside)
    {
        int left = round.Length;
        float area = 0;
        for (int k = 0; k < left; k++)
            area += (at[round[k]].X * at[round[(k + 1) % left]].Y) - (at[round[k]].Y * at[round[(k + 1) % left]].X);
        bool forward = area > 0;

        void Cut(int a, int b, int c)
        {
            inside.Add((ushort)(first + a));
            inside.Add((ushort)(first + b));
            inside.Add((ushort)(first + c));
        }

        int corner = 0, tried = 0;
        while (left > 3 && tried <= left)
        {
            int before = round[(corner + left - 1) % left], here = round[corner % left], after = round[(corner + 1) % left];
            float turn = Turn(at[before], at[here], at[after]);
            bool free = forward ? turn >= 0 : turn <= 0;
            for (int k = 0; free && k < left; k++)
            {
                int other = round[k];
                if (other == before || other == here || other == after)
                    continue;
                float a = Turn(at[before], at[here], at[other]), b = Turn(at[here], at[after], at[other]), c = Turn(at[after], at[before], at[other]);
                if (forward ? a > 0 && b > 0 && c > 0 : a < 0 && b < 0 && c < 0)
                    free = false;
            }
            if (!free)
            {
                corner = (corner + 1) % left;
                tried++;
                continue;
            }
            Cut(before, here, after);
            round[((corner % left) + 1)..left].CopyTo(round[(corner % left)..]);
            left--;
            corner = (corner + 1) % left;
            tried = 0;
        }
        for (int k = 1; k < left - 1; k++)
            Cut(round[0], round[k], round[k + 1]);
    }

    /// <summary>A shape made ready before, put in place by <paramref name="matrix"/>.</summary>
    public void Shape(SmoothShape shape, in SKMatrix matrix, SKColor colour)
    {
        if (!ByCard)
        {
            var paint = Plain(colour);
            _canvas!.Save();
            _canvas.Concat(ref System.Runtime.CompilerServices.Unsafe.AsRef(in matrix));
            _canvas.DrawPath(shape.Path, paint);
            _canvas.Restore();
            return;
        }
        var at = shape.At;
        var outward = shape.Out;
        var inside = shape.Inside;
        var starts = shape.Starts;
        Reserve(at.Length * 2, inside.Length + (at.Length * 6));
        float scale = MathF.Sqrt((matrix.ScaleX * matrix.ScaleX) + (matrix.SkewY * matrix.SkewY));
        float half = _pixel / 2 / Math.Max(1e-6f, scale);
        var none = colour.WithAlpha(0);
        int first = _points;
        for (int k = 0; k < at.Length; k++)
        {
            float x = at[k].X, y = at[k].Y, ox = outward[k].X * half, oy = outward[k].Y * half;
            Point((matrix.ScaleX * (x - ox)) + (matrix.SkewX * (y - oy)) + matrix.TransX, (matrix.SkewY * (x - ox)) + (matrix.ScaleY * (y - oy)) + matrix.TransY, colour);
            Point((matrix.ScaleX * (x + ox)) + (matrix.SkewX * (y + oy)) + matrix.TransX, (matrix.SkewY * (x + ox)) + (matrix.ScaleY * (y + oy)) + matrix.TransY, none);
        }
        for (int s = 0; s < starts.Length - 1; s++)
        {
            for (int k = starts[s]; k < starts[s + 1]; k++)
            {
                int a = first + (k * 2), b = first + ((k + 1 < starts[s + 1] ? k + 1 : starts[s]) * 2);
                Triangle(a, a + 1, b);
                Triangle(a + 1, b + 1, b);
            }
        }
        foreach (ushort corner in inside)
            _corner[_corners++] = (ushort)(first + (corner * 2));
    }

    /// <summary>The lines of a shape made of lines, with round ends.</summary>
    public void Lines(SmoothShape shape, float width, SKColor colour)
    {
        if (!ByCard)
        {
            _canvas!.DrawPath(shape.Path, Plain(colour, width, round: true));
            return;
        }
        for (int s = 0; s < shape.Starts.Length - 1; s++)
        {
            var line = shape.At[shape.Starts[s]..shape.Starts[s + 1]];
            Line(line, width, colour);
            foreach (var end in line)
                Dot(end.X, end.Y, width / 2, colour);
        }
    }

    /// <summary>A round spot.</summary>
    public void Dot(float x, float y, float radius, SKColor colour)
    {
        if (!ByCard)
        {
            _canvas!.DrawCircle(x, y, radius, Plain(colour));
            return;
        }
        int sides = Math.Clamp((int)(radius / _pixel * 2) + 8, 8, 40);
        Reserve((sides * 2) + 1, sides * 9);
        float strength = Math.Min(1, 2 * radius / _pixel), inner = Math.Max(0, radius - (_pixel / 2)), outer = radius + (_pixel / 2);
        var none = colour.WithAlpha(0);
        if (strength < 1)
            colour = Faded(colour, strength * strength);
        int first = _points;
        Point(x, y, colour);
        for (int k = 0; k < sides; k++)
        {
            var (sin, cos) = MathF.SinCos(k * MathF.Tau / sides);
            Point(x + (cos * inner), y + (sin * inner), colour);
            Point(x + (cos * outer), y + (sin * outer), none);
        }
        for (int k = 0; k < sides; k++)
        {
            int a = first + 1 + (k * 2), b = first + 1 + ((k + 1) % sides * 2);
            Triangle(first, a, b);
            Triangle(a, a + 1, b);
            Triangle(a + 1, b + 1, b);
        }
    }

    /// <summary>
    /// Strips of a road going away: two rows for each part of one, its near end and its far end, each from left to
    /// right at a height. Parts that go on from one another are one strip, whose ends are smooth as its sides are.
    /// </summary>
    public void Rows(ReadOnlySpan<(float Left, float Right, float Y)> rows, SKColor colour)
    {
        if (!ByCard)
        {
            // Each part's near end and far end, all of them one shape. The near end half a pixel further down, or
            // the ground would show between two strips that meet.
            float under = _pixel / 2;
            _path.Rewind();
            for (int k = 0; k + 1 < rows.Length; k += 2)
            {
                _path.MoveTo(rows[k].Left, rows[k].Y + under);
                _path.LineTo(rows[k].Right, rows[k].Y + under);
                _path.LineTo(rows[k + 1].Right, rows[k + 1].Y);
                _path.LineTo(rows[k + 1].Left, rows[k + 1].Y);
                _path.Close();
            }
            _canvas!.DrawPath(_path, Plain(colour));
            return;
        }
        for (int from = 0, to; from < rows.Length; from = to)
        {
            to = from + 2;
            while (to < rows.Length && Math.Abs(rows[to].Y - rows[to - 1].Y) < 1e-3f)
                to += 2;
            Strip(rows[from..to], colour);
        }
    }

    private void Strip(ReadOnlySpan<(float Left, float Right, float Y)> rows, SKColor colour)
    {
        float half = _pixel / 2, bottom = rows[0].Y + half, top = rows[^1].Y, height = bottom - top;
        if (height <= 0)
            return;
        // One not a pixel high is a pixel high, and fainter.
        float strength = Math.Min(1, height / _pixel), inset = Math.Min(half, height / 2);
        Reserve((rows.Length + 2) * 4, (rows.Length + 1) * 18);
        int first = _points;
        Row(rows[0], rows[1], bottom + half, 0);
        for (int k = 0; k < rows.Length; k++)
        {
            float y = k == 0 ? bottom - inset : k == rows.Length - 1 ? top + inset : Math.Clamp(rows[k].Y, top + inset, bottom - inset);
            Row(rows[k], rows[k ^ 1], y, strength);
        }
        Row(rows[^1], rows[^2], top - half, 0);
        Strips(first, rows.Length + 2, 4);

        void Row((float Left, float Right, float Y) row, (float Left, float Right, float Y) other, float y, float share)
        {
            // The rim a pixel wide across the side, so wider along the row the flatter the side lies.
            float up = Math.Max(0.02f, Math.Abs(row.Y - other.Y));
            float left = half * Slant((row.Left - other.Left) / up), right = half * Slant((row.Right - other.Right) / up);
            float width = row.Right - row.Left;
            if (width < left + right)
            {
                // Narrower than its rims: fainter, all rim.
                float middle = (row.Left + row.Right) / 2, narrow = Math.Max(0, width) / (left + right);
                var faint = Faded(colour, share * narrow);
                Point(middle - left, y, colour.WithAlpha(0));
                Point(middle, y, faint);
                Point(middle, y, faint);
                Point(middle + right, y, colour.WithAlpha(0));
                return;
            }
            var full = Faded(colour, share);
            Point(row.Left - left, y, colour.WithAlpha(0));
            Point(row.Left + left, y, full);
            Point(row.Right - right, y, full);
            Point(row.Right + right, y, colour.WithAlpha(0));
        }

        static float Slant(float slope) => Math.Min(SharpGround, MathF.Sqrt(1 + (slope * slope)));
    }

    /// <summary>An upright box, blurred by so much: Skia's sigma.</summary>
    public void SoftBlock(float left, float top, float width, float height, float blur, SKColor colour) =>
        SoftLine(new SKPoint(left, top + (height / 2)), new SKPoint(left + width, top + (height / 2)), height, blur, colour, square: true);

    /// <summary>What lies between two lines of as many points, one behind the other: the edge of the far one smooth,
    /// the near one's half a pixel further down, so that nothing shows between it and another that begins there.
    /// The lines may cross, as a near hill hides one behind it.</summary>
    public void Band(ReadOnlySpan<SKPoint> far, ReadOnlySpan<SKPoint> near, SKColor colour)
    {
        int n = Math.Min(far.Length, near.Length);
        if (n < 2)
            return;
        if (!ByCard)
        {
            Through(far[..n], closed: false);
            for (int k = n - 1; k >= 0; k--)
                _path.LineTo(near[k].X, near[k].Y + (_pixel / 2));
            _path.Close();
            _canvas!.DrawPath(_path, Plain(colour));
            return;
        }
        Reserve(n * 4, (n - 1) * 12);
        int first = _points;
        var none = colour.WithAlpha(0);
        float half = _pixel / 2;
        for (int k = 0; k < n; k++)
        {
            // Out from the edge, whichever way it slopes: up from the ground.
            var (nx, ny) = Side(far, k, SharpGround);
            if (ny > 0)
                (nx, ny) = (-nx, -ny);
            Point(far[k].X + (nx * half), far[k].Y + (ny * half), none);
            Point(far[k].X - (nx * half), far[k].Y - (ny * half), colour);
            Point(near[k].X, near[k].Y + half, colour);
        }
        for (int k = 0; k < n - 1; k++)
        {
            int a = first + (k * 3), b = a + 3;
            Triangle(a, a + 1, b);
            Triangle(a + 1, b + 1, b);
            Between(a + 1, b + 1, b + 2, a + 2, colour);
        }
    }

    /// <summary>The ground within four corners, named in the order round it: two triangles, or where two of its
    /// sides cross, the two that meet there.</summary>
    private void Between(int a, int b, int c, int d, SKColor colour)
    {
        if (Crossing(_at[a], _at[b], _at[c], _at[d]) is { } level)
        {
            Point(level.X, level.Y, colour);
            Triangle(a, d, _points - 1);
            Triangle(b, c, _points - 1);
        }
        else if (Crossing(_at[b], _at[c], _at[d], _at[a]) is { } upright)
        {
            Point(upright.X, upright.Y, colour);
            Triangle(a, b, _points - 1);
            Triangle(c, d, _points - 1);
        }
        // Halved from one corner to the one across, the way that lies within it.
        else if (Turn(_at[a], _at[c], _at[b]) * Turn(_at[a], _at[c], _at[d]) <= 0)
        {
            Triangle(a, b, c);
            Triangle(a, c, d);
        }
        else
        {
            Triangle(a, b, d);
            Triangle(b, c, d);
        }
    }

    /// <summary>On which side of the way from <paramref name="a"/> to <paramref name="b"/> a point is: by the sign.</summary>
    private static float Turn(SKPoint a, SKPoint b, SKPoint p) => ((b.X - a.X) * (p.Y - a.Y)) - ((b.Y - a.Y) * (p.X - a.X));

    /// <summary>Where the way from <paramref name="a"/> to <paramref name="b"/> crosses that from
    /// <paramref name="c"/> to <paramref name="d"/>; null if it does not.</summary>
    public static SKPoint? Crossing(SKPoint a, SKPoint b, SKPoint c, SKPoint d)
    {
        float atC = Turn(a, b, c), atD = Turn(a, b, d);
        if (atC * atD >= 0 || Turn(c, d, a) * Turn(c, d, b) >= 0)
            return null;
        float share = atC / (atC - atD);
        return new SKPoint(c.X + ((d.X - c.X) * share), c.Y + ((d.Y - c.Y) * share));
    }
}
