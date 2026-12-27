using System.Runtime.InteropServices;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// Paints the piano's keys: ivory and ebony with a shape of their own - a front, bevelled edges, a gloss - in the light of
/// three soft coloured lamps that drift slowly along them. The lamps light the keys they are near, the black keys throw
/// their shadows away from them, and an edge shines on the side a lamp is on: so the light is seen to pass.
///
/// All that stands still is drawn once into pictures for the piano's size. The light itself changes so gently from one
/// place to the next that a picture of a few dots, stretched over the keys, holds it: a frame is a handful of pictures laid
/// over each other. Without a graphics card those are put together a few times a second only, and kept.
/// </summary>
internal sealed class PianoPainter : IDisposable
{
    public const int Octaves = 8, Keys = Octaves * 12, WhiteKeys = Octaves * 7;

    /// <summary>The colours of voices and channels a key can have at once.</summary>
    public const int Colours = 8;

    /// <summary>The keys of an octave that are black.</summary>
    private static readonly bool[] Black = [false, true, false, true, false, false, true, false, true, false, true, false];

    /// <summary>Each semitone's white key, or for a black one the white key it sits after.</summary>
    private static readonly int[] WhiteOf = [0, 0, 1, 1, 2, 3, 3, 4, 4, 5, 5, 6];

    public static bool IsBlack(int key) => Black[key % 12];

    /// <summary>What is to be painted: the light of each key by each voice and by being struck, 0-1, and how far the lamps
    /// have come, in seconds.</summary>
    public sealed class Frame
    {
        public readonly float[] Lit = new float[Keys * Colours], Struck = new float[Keys];

        /// <summary>Whether the lights are a recording's notes: all in the first colour's place, and coloured by how
        /// high they are.</summary>
        public bool ByHeight;
        public float Width, Height;
        public double Lamps;
    }

    // ------------------------------------------------------------------ where the keys are

    /// <summary>Round the keys, in the panel: the felt lies above them.</summary>
    private const float Side = 4, Above = 5, Below = 4;

    /// <summary>The height of a white key's front, seen below its top; and of a black one's, sloping down to it.</summary>
    public const float Front = 5;
    private const float Slope = 5;

    /// <summary>How far down a key goes when it is played.</summary>
    private const float Down = 3;

    public static (float Left, float Top, float Width, float Height) KeyAt(int key, float width, float height)
    {
        float white = (width - 2 * Side) / WhiteKeys, tall = height - Above - Below;
        float place = Side + (key / 12 * 7 + WhiteOf[key % 12]) * white;
        return IsBlack(key) ? (place + white - white * 0.3f, Above, white * 0.6f, tall * 0.62f) : (place, Above, white, tall);
    }

    private static SKRect KeyRect(int key, float width, float height)
    {
        var (left, top, wide, tall) = KeyAt(key, width, height);
        return IsBlack(key) ? new SKRect(left, top, left + wide, top + tall) : new SKRect(left + 0.5f, top, left + wide - 0.5f, top + tall);
    }

    // ------------------------------------------------------------------ the lamps

    /// <summary>A lamp: what it adds to each colour, the seconds it takes to and fro, where on its way it starts, and
    /// how far its light reaches, as a share of the keyboard.</summary>
    private readonly record struct Lamp(float Red, float Green, float Blue, float Seconds, float Start, float Reach);

    private static readonly Lamp[] Lamps =
    [
        new(-0.13f, 0.07f, 0.15f, 83, 0.10f, 0.13f),     // a clear blue
        new(0.05f, -0.09f, 0.16f, 127, 0.45f, 0.15f),    // violet
        new(0.15f, 0.02f, -0.07f, 101, 0.80f, 0.12f),    // rose, towards peach
    ];

    /// <summary>The light everywhere, whatever the lamps do.</summary>
    private const float Everywhere = 0.84f;

    /// <summary>The dots of the pictures of the light: across, and down.</summary>
    private const int Across = 96, Rows = 6;

    /// <summary>The times a second the lamps move on, with a graphics card and without.</summary>
    private const double Steps = 25, StepsWithout = 5;

    /// <summary>The seconds between two pictures of the lamps moving, by how the last one was painted.</summary>
    public double LampStep { get; private set; } = 1 / Steps;

    private readonly byte[] _dots = new byte[Across * Rows * 4];

    /// <summary>The light on the keys; and what comes from the left and from the right, as the gloss shows it and as the
    /// shadows do.</summary>
    private SKImage? _light, _shineLeft, _shineRight, _shadeLeft, _shadeRight;
    private long _lampsAt = -1;

    /// <summary>The light at the time <paramref name="step"/> stands for.</summary>
    private void Shine(long step, double seconds)
    {
        if (_lampsAt == step && _laid[0] is not null)
            return;
        _lampsAt = step;
        LetGoOfLaid();
        Span<float> at = stackalloc float[Lamps.Length], over = stackalloc float[Lamps.Length];
        for (int l = 0; l < Lamps.Length; l++)
        {
            double turn = 2 * Math.PI * (seconds / Lamps[l].Seconds + Lamps[l].Start);
            at[l] = (float)(0.5 + 0.52 * Math.Sin(turn));
            over[l] = (float)(0.6 + 0.35 * Math.Sin(turn * 1.7 + l));
        }

        Span<byte> light = stackalloc byte[Across * Rows * 4], shineLeft = stackalloc byte[Across * Rows * 4], shineRight = stackalloc byte[Across * Rows * 4],
                   shadeLeft = stackalloc byte[Across * Rows * 4], shadeRight = stackalloc byte[Across * Rows * 4];
        for (int row = 0; row < Rows; row++)
        {
            float y = (row + 0.5f) / Rows;
            for (int column = 0; column < Across; column++)
            {
                float x = (column + 0.5f) / Across;
                float red = Everywhere, green = Everywhere, blue = Everywhere + 0.02f;
                // Some light comes from both sides always.
                float left = 0.5f, right = 0.5f;
                Span<float> fromLeft = [0.10f, 0.10f, 0.12f], fromRight = [0.10f, 0.10f, 0.12f];
                for (int l = 0; l < Lamps.Length; l++)
                {
                    var lamp = Lamps[l];
                    float away = (x - at[l]) / lamp.Reach, down = (y - over[l]) / 1.3f;
                    float strength = MathF.Exp(-away * away - down * down);
                    (red, green, blue) = (red + lamp.Red * strength, green + lamp.Green * strength, blue + lamp.Blue * strength);
                    // Seen from here, a lamp is to the left or to the right, or as it passes above, in between.
                    float isLeft = 0.5f + 0.5f * MathF.Tanh((x - at[l]) / 0.035f), wide = MathF.Exp(-away * away * 0.45f);
                    (left, right) = (left + 2.2f * wide * isLeft, right + 2.2f * wide * (1 - isLeft));
                    for (int c = 0; c < 3; c++)
                    {
                        float shine = wide * (0.36f + 1.7f * (c == 0 ? lamp.Red : c == 1 ? lamp.Green : lamp.Blue));
                        fromLeft[c] += shine * isLeft;
                        fromRight[c] += shine * (1 - isLeft);
                    }
                }
                int dot = (row * Across + column) * 4;
                Put(light, dot, red, green, blue, 1);
                Put(shineLeft, dot, fromLeft[0], fromLeft[1], fromLeft[2], 1);
                Put(shineRight, dot, fromRight[0], fromRight[1], fromRight[2], 1);
                float all = left + right;
                Put(shadeLeft, dot, 0, 0, 0, left / all);
                Put(shadeRight, dot, 0, 0, 0, right / all);
            }
        }
        Keep(ref _light, light);
        Keep(ref _shineLeft, shineLeft);
        Keep(ref _shineRight, shineRight);
        Keep(ref _shadeLeft, shadeLeft);
        Keep(ref _shadeRight, shadeRight);
        _laid[0] = Laid(_shadowRight!, _shadeLeft!);
        _laid[1] = Laid(_shadowLeft!, _shadeRight!);
        _laid[2] = Laid(_glossLeft!, _shineLeft!);
        _laid[3] = Laid(_glossRight!, _shineRight!);
    }

    /// <summary>The shadows and the gloss, each as strong everywhere as the light is there; kept until the lamps move on.</summary>
    private readonly SKShader?[] _laid = new SKShader?[4];

    private SKShader Laid(SKImage picture, SKImage light)
    {
        var (width, height, _) = _madeFor;
        using var shape = picture.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, SKMatrix.CreateScale(width / picture.Width, height / picture.Height));
        using var strength = light.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, SKMatrix.CreateScale(width / light.Width, height / light.Height));
        return SKShader.CreateCompose(shape, strength, SKBlendMode.Modulate);
    }

    private void LetGoOfLaid()
    {
        for (int i = 0; i < _laid.Length; i++)
        {
            _laid[i]?.Dispose();
            _laid[i] = null;
        }
    }

    private static void Put(Span<byte> dots, int at, float red, float green, float blue, float alpha)
    {
        dots[at] = Byte(red);
        dots[at + 1] = Byte(green);
        dots[at + 2] = Byte(blue);
        dots[at + 3] = Byte(alpha);
    }

    private static byte Byte(float value) => (byte)(Math.Clamp(value, 0, 1) * 255 + 0.5f);

    private void Keep(ref SKImage? image, ReadOnlySpan<byte> dots)
    {
        image?.Dispose();
        dots.CopyTo(_dots);
        var pinned = GCHandle.Alloc(_dots, GCHandleType.Pinned);
        try
        {
            image = SKImage.FromPixelCopy(new SKImageInfo(Across, Rows, SKColorType.Rgba8888, SKAlphaType.Premul), pinned.AddrOfPinnedObject());
        }
        finally
        {
            pinned.Free();
        }
    }

    // ------------------------------------------------------------------ what stands still

    /// <summary>
    /// The keys with no key played; the shape alone of keys up and of keys down, as light and dark to lay over a key of any
    /// colour; the shadows the black keys throw to the right and to the left; and what shines on the sides to the left and
    /// to the right.
    /// </summary>
    private SKImage? _keys, _up, _pressed, _shadowRight, _shadowLeft, _glossLeft, _glossRight;
    private (float Width, float Height, float Scale) _madeFor;

    /// <summary>The white keys' outlines, where no black key is over them.</summary>
    private readonly SKPath?[] _open = new SKPath?[Keys];

    /// <summary>A soft round spot, for the glow of a key.</summary>
    private SKImage? _spot;

    private static readonly SKColor Ivory = new(0xF1, 0xF1, 0xF7), Ebony = new(0x1C, 0x1C, 0x27), Felt = new(0x5E, 0x1C, 0x30), Bed = new(0x0C, 0x0C, 0x13);

    private void Make(float width, float height, float scale)
    {
        if (_keys is not null && _madeFor == (width, height, scale))
            return;
        LetGo();
        _madeFor = (width, height, scale);

        for (int key = 0; key < Keys; key++)
            if (!IsBlack(key))
                _open[key] = Outline(key, width, height);

        SKImage Picture(Action<SKCanvas> draw)
        {
            using var surface = SKSurface.Create(new SKImageInfo(Math.Max(1, (int)MathF.Round(width * scale)), Math.Max(1, (int)MathF.Round(height * scale)), SKColorType.Rgba8888, SKAlphaType.Premul));
            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.Scale(scale);
            draw(surface.Canvas);
            return surface.Snapshot();
        }

        _up = Picture(canvas => Shapes(canvas, width, height, down: false));
        _pressed = Picture(canvas => Shapes(canvas, width, height, down: true));
        _keys = Picture(canvas =>
        {
            using var paint = new SKPaint { IsAntialias = true, Color = Bed };
            canvas.DrawRect(0, 0, width, height, paint);
            paint.Color = Felt;
            canvas.DrawRect(Side, 2, width - 2 * Side, Above - 1, paint);
            for (int pass = 0; pass < 2; pass++)
                for (int key = 0; key < Keys; key++)
                    if (IsBlack(key) == (pass == 1))
                    {
                        paint.Color = IsBlack(key) ? Ebony : Ivory;
                        using var shape = Body(key, width, height);
                        canvas.DrawPath(shape, paint);
                    }
            canvas.DrawImage(_up, new SKRect(0, 0, width, height));
        });
        _shadowRight = Picture(canvas => Shadows(canvas, width, height, 1));
        _shadowLeft = Picture(canvas => Shadows(canvas, width, height, -1));
        _glossLeft = Picture(canvas => Gloss(canvas, width, height, left: true));
        _glossRight = Picture(canvas => Gloss(canvas, width, height, left: false));

        using var spot = SKSurface.Create(new SKImageInfo(64, 64, SKColorType.Alpha8, SKAlphaType.Premul));
        spot.Canvas.Clear(SKColors.Transparent);
        using (var paint = new SKPaint { Shader = SKShader.CreateRadialGradient(new SKPoint(32, 32), 32, [SKColors.White, SKColors.White.WithAlpha(110), SKColors.White.WithAlpha(30), SKColors.Transparent], [0, 0.35f, 0.7f, 1], SKShaderTileMode.Clamp) })
            spot.Canvas.DrawRect(0, 0, 64, 64, paint);
        _spot = spot.Snapshot();
    }

    /// <summary>A key's outline: square at the back, rounded at the front.</summary>
    private static SKPath Body(int key, float width, float height, float inside = 0)
    {
        var rect = KeyRect(key, width, height);
        rect.Inflate(-inside, 0);
        rect.Bottom -= inside;
        float round = IsBlack(key) ? 2 : 3;
        using var shape = new SKRoundRect();
        shape.SetRectRadii(rect, [SKPoint.Empty, SKPoint.Empty, new(round, round), new(round, round)]);
        var path = new SKPath();
        path.AddRoundRect(shape);
        return path;
    }

    /// <summary>What is seen of a white key past the black ones over it.</summary>
    private static SKPath Outline(int key, float width, float height)
    {
        var path = Body(key, width, height);
        foreach (int beside in new[] { key - 1, key + 1 })
        {
            if (beside is < 0 or >= Keys || !IsBlack(beside))
                continue;
            using var over = Body(beside, width, height);
            var cut = path.Op(over, SKPathOp.Difference);
            path.Dispose();
            path = cut;
        }
        return path;
    }

    private static SKShader DownShader(float from, float to, params (float At, SKColor Colour)[] stops) =>
        SKShader.CreateLinearGradient(new SKPoint(0, from), new SKPoint(0, to), [.. stops.Select(s => s.Colour)], [.. stops.Select(s => s.At)], SKShaderTileMode.Clamp);

    private static SKColor Dark(float alpha) => new(0x06, 0x06, 0x12, Byte(alpha));

    private static SKColor Bright(float alpha) => new(0xFF, 0xFF, 0xFF, Byte(alpha));

    /// <summary>The keys' own shape, as the light everywhere shows it: dark and light to be laid over them.</summary>
    private void Shapes(SKCanvas canvas, float width, float height, bool down)
    {
        using var paint = new SKPaint { IsAntialias = true };
        void Fill(SKRect rect, SKShader shader)
        {
            using (shader)
                paint.Shader = shader;
            canvas.DrawRect(rect, paint);
            paint.Shader = null;
        }

        for (int key = 0; key < Keys; key++)
        {
            if (IsBlack(key))
                continue;
            var rect = KeyRect(key, width, height);
            float edge = rect.Bottom - (down ? Front - Down : Front);
            canvas.Save();
            canvas.ClipPath(_open[key]!, antialias: true);
            // Darker towards the back, under the felt; deeper so for a key that is down.
            Fill(new SKRect(rect.Left, rect.Top, rect.Right, edge), DownShader(rect.Top, edge, (0, Dark(down ? 0.62f : 0.42f)), (0.13f, Dark(down ? 0.34f : 0.20f)), (0.6f, Dark(0.07f)), (1, Dark(0))));
            // The front, in its own shade.
            Fill(new SKRect(rect.Left, edge, rect.Right, rect.Bottom), DownShader(edge, rect.Bottom, (0, Dark(0.30f)), (1, Dark(0.62f))));
            // The edge a hair lighter, and the sides falling away.
            Fill(new SKRect(rect.Left, edge - 1, rect.Right, edge), DownShader(edge - 1, edge, (0, Bright(0.55f)), (1, Bright(0.55f))));
            float side = down ? 3.5f : 1.2f, dark = down ? 0.42f : 0.20f;
            using (var shader = SKShader.CreateLinearGradient(new SKPoint(rect.Left, 0), new SKPoint(rect.Left + side, 0), [Dark(dark), Dark(0)], SKShaderTileMode.Clamp))
                paint.Shader = shader;
            canvas.DrawRect(new SKRect(rect.Left, rect.Top, rect.Left + side, rect.Bottom), paint);
            using (var shader = SKShader.CreateLinearGradient(new SKPoint(rect.Right, 0), new SKPoint(rect.Right - side, 0), [Dark(dark), Dark(0)], SKShaderTileMode.Clamp))
                paint.Shader = shader;
            canvas.DrawRect(new SKRect(rect.Right - side, rect.Top, rect.Right, rect.Bottom), paint);
            paint.Shader = null;
            canvas.Restore();
        }

        // The foot of each black key darkens the ivory round it, wherever the light is.
        if (!down)
        {
            using var near = new SKPaint { IsAntialias = true, Color = Dark(0.45f), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.4f) };
            canvas.Save();
            for (int key = 0; key < Keys; key++)
                if (IsBlack(key))
                    using (var body = Body(key, width, height))
                        canvas.ClipPath(body, SKClipOperation.Difference, antialias: true);
            for (int key = 0; key < Keys; key++)
                if (IsBlack(key))
                    using (var body = Body(key, width, height))
                        canvas.DrawPath(body, near);
            canvas.Restore();
        }

        for (int key = 0; key < Keys; key++)
        {
            if (!IsBlack(key))
                continue;
            var rect = KeyRect(key, width, height);
            float edge = rect.Bottom - (down ? Slope - 2 : Slope);
            using var body = Body(key, width, height);
            canvas.Save();
            canvas.ClipPath(body, antialias: true);
            Fill(new SKRect(rect.Left, rect.Top, rect.Right, edge), DownShader(rect.Top, edge, (0, Dark(0.55f)), (0.25f, Dark(0.15f)), (1, Bright(0.05f))));
            Fill(new SKRect(rect.Left, edge, rect.Right, rect.Bottom), DownShader(edge, rect.Bottom, (0, Bright(0.17f)), (0.35f, Bright(0.07f)), (1, Dark(0.45f))));
            // The top is narrower than the foot: its sides slope away, darker.
            paint.Color = Dark(0.40f);
            canvas.DrawRect(new SKRect(rect.Left, rect.Top, rect.Left + 1.2f, rect.Bottom), paint);
            canvas.DrawRect(new SKRect(rect.Right - 1.2f, rect.Top, rect.Right, rect.Bottom), paint);
            paint.Color = SKColors.Black;
            canvas.Restore();
        }
    }

    /// <summary>The black keys' shadows on the white, thrown to the right (1) or to the left (-1) of them.</summary>
    private static void Shadows(SKCanvas canvas, float width, float height, int side)
    {
        float white = (width - 2 * Side) / WhiteKeys;
        using var near = new SKPaint { IsAntialias = true, Color = Dark(0.52f), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.9f) };
        canvas.Save();
        canvas.ClipRect(new SKRect(Side, Above, width - Side, height - Below - Front), SKClipOperation.Intersect, antialias: true);
        for (int key = 0; key < Keys; key++)
            if (IsBlack(key))
                using (var body = Body(key, width, height))
                    canvas.ClipPath(body, SKClipOperation.Difference, antialias: true);
        for (int key = 0; key < Keys; key++)
        {
            if (!IsBlack(key))
                continue;
            // From the key's foot out to where the light comes past its top.
            var rect = KeyRect(key, width, height);
            float out_ = side * white * 0.32f, along = 3.5f;
            using var shadow = new SKPath();
            float back = side > 0 ? rect.Left : rect.Right, front = side > 0 ? rect.Right : rect.Left;
            shadow.AddPoly([new(back, rect.Top), new(front, rect.Top), new(front + out_, rect.Top + along), new(front + out_, rect.Bottom + along), new(back + out_, rect.Bottom + along), new(back, rect.Bottom)]);
            canvas.DrawPath(shadow, near);
        }
        canvas.Restore();
    }

    /// <summary>What shines in the light from one side: the edges that face it, and the gloss of the black keys, nearer to
    /// that side.</summary>
    private void Gloss(SKCanvas canvas, float width, float height, bool left)
    {
        using var paint = new SKPaint { IsAntialias = true };
        using var soft = new SKPaint { IsAntialias = true, Color = Bright(0.60f), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.9f) };
        for (int key = 0; key < Keys; key++)
        {
            if (IsBlack(key))
                continue;
            var rect = KeyRect(key, width, height);
            canvas.Save();
            canvas.ClipPath(_open[key]!, antialias: true);
            paint.Color = Bright(0.55f);
            float x = left ? rect.Left : rect.Right - 1;
            canvas.DrawRect(new SKRect(x, rect.Top + 6, x + 1, rect.Bottom - 1), paint);
            // The front's edge catches it from both.
            paint.Color = Bright(0.24f);
            canvas.DrawRect(new SKRect(rect.Left, rect.Bottom - Front - 1, rect.Right, rect.Bottom - Front), paint);
            canvas.Restore();
        }
        for (int key = 0; key < Keys; key++)
        {
            if (!IsBlack(key))
                continue;
            var rect = KeyRect(key, width, height);
            float edge = rect.Bottom - Slope, wide = rect.Width;
            using var body = Body(key, width, height);
            canvas.Save();
            canvas.ClipPath(body, antialias: true);
            float middle = rect.Left + wide * (left ? 0.34f : 0.66f);
            canvas.DrawRect(new SKRect(middle - wide * 0.09f, rect.Top + 4, middle + wide * 0.09f, edge - 2.5f), soft);
            paint.Color = Bright(0.70f);
            canvas.DrawRect(new SKRect(rect.Left + 1.2f, edge, rect.Right - 1.2f, edge + 1), paint);
            paint.Color = Bright(0.60f);
            float x = left ? rect.Left + 0.6f : rect.Right - 1.6f;
            canvas.DrawRect(new SKRect(x, rect.Top + 3, x + 1, edge + 1), paint);
            canvas.Restore();
        }
    }

    // ------------------------------------------------------------------ a frame

    /// <summary>The keys in the light, put together, for a window drawn without a graphics card.</summary>
    private SKImage? _together;
    private (long Step, float Width, float Height, float Scale) _togetherFor;

    private readonly SKPaint _paint = new() { IsAntialias = true, FilterQuality = SKFilterQuality.Low };

    /// <param name="byCard">Whether a graphics card draws.</param>
    public void Paint(SKCanvas canvas, Frame frame, bool byCard)
    {
        float width = frame.Width, height = frame.Height, scale = canvas.TotalMatrix.ScaleX;
        if (width < 8 || height < 8 || scale <= 0)
            return;
        Make(width, height, scale);
        double steps = byCard ? Steps : StepsWithout;
        LampStep = 1 / steps;
        long step = (long)(frame.Lamps * steps);
        Shine(step, step / steps);

        if (byCard)
        {
            InLight(canvas, width, height);
            DrawLit(canvas, frame);
            return;
        }
        if (_together is null || _togetherFor != (step, width, height, scale))
        {
            _together?.Dispose();
            _togetherFor = (step, width, height, scale);
            using var surface = SKSurface.Create(new SKImageInfo(Math.Max(1, (int)MathF.Round(width * scale)), Math.Max(1, (int)MathF.Round(height * scale)), SKColorType.Rgba8888, SKAlphaType.Premul));
            surface.Canvas.Scale(scale);
            InLight(surface.Canvas, width, height);
            _together = surface.Snapshot();
        }
        canvas.DrawImage(_together, new SKRect(0, 0, width, height), _paint);
        DrawLit(canvas, frame);
    }

    /// <summary>The keys as they lie, in the lamps' light.</summary>
    private void InLight(SKCanvas canvas, float width, float height)
    {
        var all = new SKRect(0, 0, width, height);
        canvas.DrawImage(_keys, all, _paint);
        Lay(canvas, all, _laid[0]!, SKBlendMode.SrcOver);
        Lay(canvas, all, _laid[1]!, SKBlendMode.SrcOver);
        _paint.BlendMode = SKBlendMode.Multiply;
        canvas.DrawImage(_light, all, _paint);
        Lay(canvas, all, _laid[2]!, SKBlendMode.Plus);
        Lay(canvas, all, _laid[3]!, SKBlendMode.Plus);
        _paint.BlendMode = SKBlendMode.SrcOver;
    }

    private void Lay(SKCanvas canvas, SKRect all, SKShader laid, SKBlendMode blend)
    {
        (_paint.Shader, _paint.BlendMode) = (laid, blend);
        canvas.DrawRect(all, _paint);
        _paint.Shader = null;
    }

    /// <summary>The voices' colours; and that of a key struck: warm, as candlelight on ivory.</summary>
    private readonly SKColor[] _voices = new SKColor[Colours], _heights = new SKColor[Keys];
    private SidPlayerPalette.Scheme? _coloursOf;
    private static readonly SKColor StruckColour = new(0xFF, 0xDC, 0x8C);

    /// <summary>The keys played: down, in the colours of the voices on them, each as bright as its envelope, and a glow of
    /// it on what is round them.</summary>
    private void DrawLit(SKCanvas canvas, Frame frame)
    {
        if (_coloursOf != SidPlayerPalette.Chosen)
        {
            _coloursOf = SidPlayerPalette.Chosen;
            for (int v = 0; v < Colours; v++)
                _voices[v] = ToSkia(SidPlayerPalette.VoiceColour(v));
            for (int key = 0; key < Keys; key++)
                _heights[key] = ToSkia(SidPlayerPalette.HeightColour(key));
        }
        float width = frame.Width, height = frame.Height;
        float across = _pressed!.Width / width, down = _pressed.Height / height;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int key = 0; key < Keys; key++)
            {
                if (IsBlack(key) != (pass == 1) || !IsLit(frame, key))
                    continue;
                var rect = KeyRect(key, width, height);
                canvas.Save();
                if (IsBlack(key))
                    using (var body = Body(key, width, height))
                        Tint(body);
                else
                    Tint(_open[key]!);
                canvas.Restore();

                void Tint(SKPath shape)
                {
                    for (int light = 0; light <= Colours; light++)
                    {
                        if (Light(frame, key, light) is not (> 0 and var level))
                            continue;
                        _paint.Color = ColourOf(frame, key, light).WithAlpha((byte)(light < Colours ? 70 + 185 * level : 230 * level));
                        canvas.DrawPath(shape, _paint);
                    }
                    _paint.Color = SKColors.White;
                    canvas.ClipPath(shape, antialias: true);
                    canvas.DrawImage(_pressed, new SKRect(rect.Left * across, rect.Top * down, rect.Right * across, rect.Bottom * down), rect, _paint);
                }
            }
        }

        _paint.BlendMode = SKBlendMode.Plus;
        for (int key = 0; key < Keys; key++)
        {
            if (!IsLit(frame, key))
                continue;
            var rect = KeyRect(key, width, height);
            float white = (width - 2 * Side) / WhiteKeys;
            var glow = new SKRect(rect.MidX - white * 2.1f, rect.Top + rect.Height * 0.15f, rect.MidX + white * 2.1f, rect.Bottom + rect.Height * 0.35f);
            // Only that of the brightest light on it: all of them together would be white. A spot without colours of
            // its own takes the paint's.
            int brightest = 0;
            for (int light = 1; light <= Colours; light++)
                if (Light(frame, key, light) > Light(frame, key, brightest))
                    brightest = light;
            _paint.Color = ColourOf(frame, key, brightest).WithAlpha((byte)(70 * Light(frame, key, brightest)));
            canvas.DrawImage(_spot, glow, _paint);
        }
        _paint.Color = SKColors.White;
        _paint.BlendMode = SKBlendMode.SrcOver;
    }

    private static bool IsLit(Frame frame, int key) => frame.Struck[key] > 0 || frame.Lit.AsSpan(key * Colours, Colours).ContainsAnyExcept(0f);

    /// <summary>How bright a key is in the colour of a voice, or by being struck, which comes after them.</summary>
    private static float Light(Frame frame, int key, int light) => Math.Min(1, light < Colours ? frame.Lit[key * Colours + light] : frame.Struck[key]);

    private SKColor ColourOf(Frame frame, int key, int light) => light == Colours ? StruckColour : frame.ByHeight ? _heights[key] : _voices[light];

    private static SKColor ToSkia(Avalonia.Media.Color colour) => new(colour.R, colour.G, colour.B);

    private void LetGo()
    {
        LetGoOfLaid();
        foreach (var image in new[] { _keys, _up, _pressed, _shadowRight, _shadowLeft, _glossLeft, _glossRight, _spot, _together })
            image?.Dispose();
        (_keys, _up, _pressed, _shadowRight, _shadowLeft, _glossLeft, _glossRight, _spot, _together) = (null, null, null, null, null, null, null, null, null);
        for (int key = 0; key < Keys; key++)
        {
            _open[key]?.Dispose();
            _open[key] = null;
        }
    }

    public void Dispose()
    {
        LetGo();
        foreach (var image in new[] { _light, _shineLeft, _shineRight, _shadeLeft, _shadeRight })
            image?.Dispose();
        _paint.Dispose();
    }
}
