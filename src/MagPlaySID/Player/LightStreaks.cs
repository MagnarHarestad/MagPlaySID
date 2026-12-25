using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// Many soft streaks of light - sparks and their tails, snowflakes in flight - added to a picture.
/// Each is a strip through a few points, brightest where its colours say, with round ends. They are
/// gathered in batches of a fixed size, used again for every picture, so drawing leaves no rubbish.
/// </summary>
internal sealed class LightStreaks
{
    /// <summary>The points a streak is given, its head first.</summary>
    public const int Points = 6;

    /// <summary>Its points and its two round ends.</summary>
    private const int Nodes = Points + 2;
    private const int PerBatch = 128;

    private sealed class Batch
    {
        public readonly SKPoint[] At = new SKPoint[PerBatch * Nodes * 2];
        public readonly SKColor[] Colour = new SKColor[PerBatch * Nodes * 2];
    }

    private readonly List<Batch> _batches = [];
    private int _count;

    private static readonly ushort[] Corners = MakeCorners();
    private static readonly SKPoint[] OnDot = MakeOnDot();
    private static readonly Lazy<SKImage> Dot = new(MakeDot);

    private static ushort[] MakeCorners()
    {
        var corners = new ushort[PerBatch * (Nodes - 1) * 6];
        int n = 0;
        for (int s = 0; s < PerBatch; s++)
        {
            for (int k = 0; k < Nodes - 1; k++)
            {
                int o = ((s * Nodes) + k) * 2;
                foreach (int c in (ReadOnlySpan<int>)[0, 1, 2, 1, 3, 2])
                    corners[n++] = (ushort)(o + c);
            }
        }
        return corners;
    }

    /// <summary>The strip's points on the picture of a round dot: its ends are the dot's halves, all
    /// between them the dot's middle, drawn out.</summary>
    private static SKPoint[] MakeOnDot()
    {
        var on = new SKPoint[PerBatch * Nodes * 2];
        for (int v = 0; v < on.Length; v++)
        {
            int node = v / 2 % Nodes;
            on[v] = new SKPoint(node == 0 ? 31.5f : node == Nodes - 1 ? 0.5f : 16, (v & 1) == 0 ? 0.5f : 31.5f);
        }
        return on;
    }

    private static SKImage MakeDot()
    {
        const int size = 32;
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x - 15.5f) / 15f, dy = (y - 15.5f) / 15f, r2 = (dx * dx) + (dy * dy);
                byte v = (byte)(r2 >= 1 ? 0 : 255 * MathF.Exp(-r2 * 3.4f) * (1 - (r2 * r2)));
                int i = ((y * size) + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = v;
            }
        }
        return SKImage.FromPixelCopy(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul), pixels);
    }

    /// <summary>A number from 0 to 1 that looks random, always the same for <paramref name="n"/>.</summary>
    public static float Hash(int n)
    {
        uint h = (uint)n * 747796405u;
        h = ((h >> 16) ^ h) * 2246822519u;
        return ((h >> 13) ^ h) % 65536 / 65536f;
    }

    public void Clear() => _count = 0;

    /// <summary>One streak through <see cref="Points"/> points, in the picture's pixels, half as wide
    /// as <paramref name="half"/> says at its head and narrower toward its tail.</summary>
    public void Add(ReadOnlySpan<SKPoint> at, ReadOnlySpan<SKColor> colours, float half)
    {
        int s = _count++;
        if (s / PerBatch >= _batches.Count)
            _batches.Add(new Batch());
        var batch = _batches[s / PerBatch];
        int o = s % PerBatch * Nodes * 2;
        float ux = 0, uy = -1;
        for (int k = 0; k < Points; k++)
        {
            var a = at[Math.Max(0, k - 1)];
            var b = at[Math.Min(Points - 1, k + 1)];
            float dx = a.X - b.X, dy = a.Y - b.Y, l = MathF.Sqrt((dx * dx) + (dy * dy));
            if (l > 0.01f)
                (ux, uy) = (dx / l, dy / l);
            float w = half * (1 - (0.55f * k / (Points - 1)));
            Set(k + 1, at[k].X, at[k].Y, w, colours[k]);
            if (k == 0)
                Set(0, at[0].X + (ux * w), at[0].Y + (uy * w), w, colours[0]);
            if (k == Points - 1)
                Set(Nodes - 1, at[k].X - (ux * w), at[k].Y - (uy * w), w, colours[k]);
        }

        void Set(int node, float x, float y, float w, SKColor colour)
        {
            int v = o + (node * 2);
            batch.At[v] = new SKPoint(x - (uy * w), y + (ux * w));
            batch.At[v + 1] = new SKPoint(x + (uy * w), y - (ux * w));
            batch.Colour[v] = batch.Colour[v + 1] = colour;
        }
    }

    /// <summary>All added since <see cref="Clear"/>, their light added to what is on the canvas.</summary>
    public void Draw(SKCanvas canvas)
    {
        if (_count == 0)
            return;
        using var dot = Dot.Value.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = dot, BlendMode = SKBlendMode.Plus, FilterQuality = SKFilterQuality.Low };
        int used = (_count + PerBatch - 1) / PerBatch;
        // The last batch may be half full: what is left in it from an earlier picture is put out.
        for (int v = _count % PerBatch * Nodes * 2; v > 0 && v < PerBatch * Nodes * 2; v++)
            _batches[used - 1].At[v] = default;
        for (int b = 0; b < used; b++)
        {
            using var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, _batches[b].At, OnDot, _batches[b].Colour, Corners);
            canvas.DrawVertices(vertices, SKBlendMode.Modulate, paint);
        }
    }
}
