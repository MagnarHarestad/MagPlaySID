using System.Runtime.InteropServices;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// The outlines of a Skia path made ready for a <see cref="SmoothMesh"/>: their curves as short straight lines,
/// which way is out at each corner, and the triangles within them, worked out once and then only put in place.
/// A path of lines only, to be stroked, has its lines here.
/// </summary>
internal sealed class SmoothShape
{
    /// <summary>How far a curve's straight lines may be from it, as a share of the whole shape's size.</summary>
    private const float Fineness = 1 / 2500f;

    private readonly List<SKPoint> _at = [], _out = [];
    private readonly List<ushort> _inside = [];
    private readonly List<int> _starts = [];

    /// <summary>All the outlines' corners after one another, and how far out from each its rim is to go for each
    /// pixel of its width.</summary>
    public ReadOnlySpan<SKPoint> At => CollectionsMarshal.AsSpan(_at);
    public ReadOnlySpan<SKPoint> Out => CollectionsMarshal.AsSpan(_out);

    /// <summary>The corners of the triangles within.</summary>
    public ReadOnlySpan<ushort> Inside => CollectionsMarshal.AsSpan(_inside);

    /// <summary>Where each outline begins, and at last where the last one ends.</summary>
    public ReadOnlySpan<int> Starts => CollectionsMarshal.AsSpan(_starts);

    /// <summary>The path it is made from.</summary>
    public SKPath Path { get; private set; }

    /// <param name="moves">For one <see cref="Set"/> again and again: its outlines are taken each for itself. Of
    /// others the inside is where Skia has it: outlines that go opposite ways round leave holes where they meet.</param>
    public SmoothShape(SKPath path, bool moves = false)
    {
        Path = path;
        Set(path);
        if (moves || _starts.Count < 3 || _inside.Count == 0)
            return;
        using var straight = new SKPath();
        for (int s = 0; s < _starts.Count - 1; s++)
            straight.AddPoly(At[_starts[s]..(_starts[s + 1])].ToArray(), true);
        if (straight.Simplify() is not { } simple)
            return;
        _simple = true;
        using (simple)
            Set(simple);
        Path = path;
    }

    /// <summary>Made anew from <paramref name="path"/>, for one that moves.</summary>
    public void Set(SKPath path)
    {
        Path = path;
        var (points, starts) = (_at, _starts);
        float fine = Math.Max(path.Bounds.Width, path.Bounds.Height) * Fineness;
        points.Clear();
        starts.Clear();
        starts.Add(0);
        void Finish()
        {
            // The last corner is the first one again when an outline is closed.
            int from = starts[^1];
            if (points.Count - from > 2 && Near(points[^1], points[from]))
                points.RemoveAt(points.Count - 1);
            if (points.Count > from)
                starts.Add(points.Count);
        }
        void Add(SKPoint p)
        {
            if (points.Count == starts[^1] || !Near(points[^1], p))
                points.Add(p);
        }

        // So many lines for a curve that none is further from it than is seen.
        int Lines(SKPoint a, SKPoint b, SKPoint c)
        {
            float x = a.X - (2 * b.X) + c.X, y = a.Y - (2 * b.Y) + c.Y;
            return Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(MathF.Sqrt((x * x) + (y * y)) / 4 / Math.Max(1e-9f, fine))), 2, 24);
        }

        using (var verbs = path.CreateRawIterator())
        {
            var p = new SKPoint[4];
            for (var verb = verbs.Next(p); verb != SKPathVerb.Done; verb = verbs.Next(p))
            {
                switch (verb)
                {
                    case SKPathVerb.Move:
                        Finish();
                        Add(p[0]);
                        break;
                    case SKPathVerb.Line:
                        Add(p[1]);
                        break;
                    case SKPathVerb.Quad:
                    case SKPathVerb.Conic:
                        float weight = verb == SKPathVerb.Conic ? verbs.ConicWeight() : 1;
                        int lines = Lines(p[0], p[1], p[2]);
                        for (int k = 1; k <= lines; k++)
                        {
                            float t = k / (float)lines, a = (1 - t) * (1 - t), b = 2 * t * (1 - t) * weight, c = t * t, all = a + b + c;
                            Add(new SKPoint(((p[0].X * a) + (p[1].X * b) + (p[2].X * c)) / all, ((p[0].Y * a) + (p[1].Y * b) + (p[2].Y * c)) / all));
                        }
                        break;
                    case SKPathVerb.Cubic:
                        int parts = Math.Max(Lines(p[0], p[1], p[2]), Lines(p[1], p[2], p[3])) * 2;
                        for (int k = 1; k <= parts; k++)
                        {
                            float t = k / (float)parts, s = 1 - t, a = s * s * s, b = 3 * s * s * t, c = 3 * s * t * t, d = t * t * t;
                            Add(new SKPoint((p[0].X * a) + (p[1].X * b) + (p[2].X * c) + (p[3].X * d), (p[0].Y * a) + (p[1].Y * b) + (p[2].Y * c) + (p[3].Y * d)));
                        }
                        break;
                }
            }
        }
        Finish();

        CollectionsMarshal.SetCount(_out, _at.Count);
        _inside.Clear();
        var at = At;
        int count = _starts.Count - 1;
        for (int s = 0; s < count; s++)
        {
            if (_starts[s + 1] - _starts[s] < 3)
                continue;
            // A hole is within one outline, or three; what is within two is a shape of its own again.
            var outline = at[_starts[s].._starts[s + 1]];
            bool hole = Within(s) % 2 == 1;
            SmoothMesh.Outward(outline, CollectionsMarshal.AsSpan(_out)[_starts[s].._starts[s + 1]], hole);
            if (hole)
                continue;
            _round.Clear();
            for (int k = _starts[s]; k < _starts[s + 1]; k++)
                _round.Add(k);
            // Its holes joined to it, each by a cut there and back: one way round it all.
            for (int other = 0; other < count; other++)
            {
                if (other != s && _starts[other + 1] - _starts[other] >= 3 && Within(other) == Within(s) + 1 && Inside(at[_starts[other]], s))
                    Join(other);
            }
            SmoothMesh.Inside(at, CollectionsMarshal.AsSpan(_round), 0, _inside);
        }

        int Within(int s)
        {
            int within = 0;
            for (int other = 0; other < count; other++)
            {
                if (other != s && _simple && Inside(At[_starts[s]], other))
                    within++;
            }
            return within;
        }

        bool Inside(SKPoint p, int s)
        {
            var round = At[_starts[s].._starts[s + 1]];
            bool inside = false;
            for (int k = 0, before = round.Length - 1; k < round.Length; before = k++)
            {
                var (a, b) = (round[k], round[before]);
                if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < ((b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y)) + a.X)
                    inside = !inside;
            }
            return inside;
        }

        void Join(int hole)
        {
            // The shortest cut between the two that crosses no edge.
            var all = At;
            int from = _starts[hole], to = _starts[hole + 1], bestHole = from, bestRound = 0;
            float best = float.MaxValue;
            for (int k = from; k < to; k++)
            {
                for (int j = 0; j < _round.Count; j++)
                {
                    var (a, b) = (all[k], all[_round[j]]);
                    float far = ((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y));
                    if (far >= best || !Free(a, b))
                        continue;
                    (best, bestHole, bestRound) = (far, k, j);
                }
            }
            var way = new List<int>();
            for (int k = 0; k <= to - from; k++)
                way.Add(from + ((bestHole - from + k) % (to - from)));
            way.Add(_round[bestRound]);
            _round.InsertRange(bestRound + 1, way);
        }

        bool Free(SKPoint a, SKPoint b)
        {
            for (int s = 0; s < count; s++)
            {
                for (int k = _starts[s]; k < _starts[s + 1]; k++)
                {
                    int next = k + 1 < _starts[s + 1] ? k + 1 : _starts[s];
                    if (SmoothMesh.Crossing(a, b, At[k], At[next]) is not null)
                        return false;
                }
            }
            return true;
        }
    }

    /// <summary>The way round an outline and its holes, as it is being made.</summary>
    private readonly List<int> _round = [];

    /// <summary>Whether no outline crosses another, so that one within another is a hole.</summary>
    private readonly bool _simple;

    private static bool Near(SKPoint a, SKPoint b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) < 1e-5f;
}
