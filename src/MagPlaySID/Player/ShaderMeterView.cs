using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using MagSid.Playback;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// A meter drawn on the graphics card by one small shader (Skia's SkSL), fed from the spectrum: the
/// bass, the middle and the treble, eight bands from low to high, a beat when the bass jumps, the
/// tune's time and a "travel" that runs faster with the bass. It moves by the tune's own time, so it
/// stands still when the tune is paused. A shader can draw on its own last picture - <see cref="Feeds"/> -
/// for what flows, as ink in water.
/// Without a graphics card (Graphics: software) Skia cannot run a shader - it stops the program - so
/// there each meter draws something plain of its own, <see cref="Fallback"/>.
/// The uniforms a shader may declare: float2 resolution; float time, travel, bass, mid, high, beat;
/// float4 lowBands, highBands; float3 colour1, colour2, colour3 (the voices' colours); shader prev.
/// </summary>
internal abstract class ShaderMeterView : Control, ICustomHitTest
{
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    /// <summary>Above this many pixels a shader draws at half size and is stretched: a 4K screen
    /// costs a small graphics card four times what 1080p does.</summary>
    private const double HalfSizeAbove = 1920 * 1080 * 1.1;

    private const float Lifting = 0.45f;
    private const float Settling = 0.08f;
    private const double BeatSeconds = 0.6;
    private const double BeatsApart = 0.22;

    private float _bass, _mid, _high, _bassAverage;
    private readonly float[] _bands = new float[8];
    private double _time, _travel, _beatAt = double.NegativeInfinity;
    private readonly GpuPictures _pictures = new();

    protected ShaderMeterView() => ClipToBounds = true;

    /// <summary>The meter's shader, made once for its kind; null if it would not compile.</summary>
    protected abstract SKRuntimeEffect? Effect { get; }

    /// <summary>Whether the shader draws on its own last picture, as <c>uniform shader prev</c>.</summary>
    protected virtual bool Feeds => false;

    /// <summary>The share of the screen's pixels the shader makes, the picture then stretched:
    /// less for one that feeds on itself, whose look is soft anyway.</summary>
    protected virtual float Detail => 1f;

    /// <summary>Without the graphics card: something plain, cheap to draw in software.</summary>
    protected virtual void Fallback(SKCanvas canvas, float width, float height, Look look)
    {
        canvas.DrawColor(new SKColor(0x05, 0x06, 0x0E));
        var colour = Colour(1);
        float radius = Math.Max(width, height) * (0.3f + (0.2f * look.Bass) + (0.08f * look.Beat));
        using var glow = SKShader.CreateRadialGradient(new SKPoint(width / 2, height / 2), radius,
            [colour.WithAlpha((byte)(60 + (120 * look.Bass))), Colour(2).WithAlpha(30), SKColors.Transparent],
            [0f, 0.55f, 1f], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = glow };
        canvas.DrawRect(0, 0, width, height, paint);
    }

    /// <summary>A voice's colour, 0-2, as Skia's.</summary>
    protected static SKColor Colour(int voice)
    {
        var c = SidPlayerPalette.VoiceColour(voice);
        return new SKColor(c.R, c.G, c.B);
    }

    /// <summary>A shader made from <paramref name="source"/>, or null - written to the debug output -
    /// if it does not compile.</summary>
    protected static SKRuntimeEffect? Compile(string source)
    {
        var effect = SKRuntimeEffect.Create(source, out string errors);
        if (effect is null)
            System.Diagnostics.Debug.WriteLine("Shader: " + errors);
        return effect;
    }

    /// <summary>On to the tune's sample <paramref name="at"/>, from the spectrum's bands from low to
    /// high, each as a share of its recent loudest.</summary>
    public void Update(IReadOnlyList<float> bands, long at)
    {
        double time = at / (double)SidFilePlaybackEngine.SampleRate;
        double step = Math.Clamp(time - _time, 0, 0.1);
        _time = time;
        int n = bands.Count;
        if (n == 0)
            return;
        float bass = Average(bands, 0, Math.Max(1, n / 8));
        float mid = Average(bands, n / 8, Math.Max((n / 8) + 1, n / 2));
        float high = Average(bands, n / 2, n);
        Follow(ref _bass, bass);
        Follow(ref _mid, mid);
        Follow(ref _high, high);
        for (int b = 0; b < _bands.Length; b++)
            Follow(ref _bands[b], Average(bands, b * n / _bands.Length, Math.Max((b * n / _bands.Length) + 1, (b + 1) * n / _bands.Length)));
        // A beat: the bass jumping well over what it has been.
        if (bass - _bassAverage > 0.18f && _time - _beatAt > BeatsApart)
            _beatAt = _time;
        _bassAverage += (bass - _bassAverage) * 0.05f;
        _travel += step * (0.35 + (1.6 * _bass));
        InvalidateVisual();
    }

    private static float Average(IReadOnlyList<float> bands, int from, int to)
    {
        float sum = 0;
        for (int i = from; i < to; i++)
            sum += bands[i];
        return sum / Math.Max(1, to - from);
    }

    private static void Follow(ref float level, float wanted) =>
        level += (wanted - level) * (wanted > level ? Lifting : Settling);

    public void Clear()
    {
        _bass = _mid = _high = _bassAverage = 0;
        Array.Clear(_bands);
        _time = _travel = 0;
        _beatAt = double.NegativeInfinity;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width < 2 || size.Height < 2)
            return;
        double since = _time - _beatAt;
        float beat = since is >= 0 and < BeatSeconds ? (float)(1 - (since / BeatSeconds)) : 0;
        var look = new Look((float)_time, (float)_travel, _bass, _mid, _high, beat, (float[])_bands.Clone());
        context.Custom(new Paint(new Rect(size), this, look));
    }

    /// <summary>What the music is at one frame, for the shader.</summary>
    internal readonly record struct Look(float Time, float Travel, float Bass, float Mid, float High, float Beat, float[] Bands)
    {
        public Look(float time, float bass, float mid, float high, float beat)
            : this(time, time, bass, mid, high, beat, new float[8])
        {
        }
    }

    private sealed class Paint(Rect bounds, ShaderMeterView view, Look look) : ICustomDrawOperation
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
            view.Draw(lease.SkCanvas, lease.GrContext, (float)bounds.Width, (float)bounds.Height, look);
        }
    }

    /// <summary>One picture of the meter on <paramref name="canvas"/>: by the shader when there is a
    /// graphics card, <paramref name="gpu"/>, or plain without. On the render thread.</summary>
    internal void Draw(SKCanvas canvas, GRContext? gpu, float width, float height, Look look)
    {
        if (DrawSelf(canvas, gpu, width, height, look))
            return;
        Prepare(look, width, height);
        if (gpu is null || Effect is not { } effect)
        {
            Fallback(canvas, width, height, look);
            return;
        }

        float scale = canvas.TotalMatrix.ScaleX;
        float detail = Detail;
        if (width * height * scale * scale * detail * detail > HalfSizeAbove)
            detail = Math.Min(detail, 0.5f);
        if (!Feeds && detail >= 1)
        {
            using var direct = Make(effect, gpu, width, height, look, null);
            using var paint = new SKPaint { Shader = direct, FilterQuality = SKFilterQuality.Low };
            canvas.DrawRect(0, 0, width, height, paint);
            return;
        }

        // Made smaller, off the screen, then stretched - and kept, for a shader that feeds on it.
        int w = Math.Max(1, (int)Math.Ceiling(width * scale * detail)), h = Math.Max(1, (int)Math.Ceiling(height * scale * detail));
        if (_pictures.Next(gpu, w, h, Feeds) is not var (target, last))
            return;
        using (var before = last?.Snapshot())
        using (var prev = before?.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp))
        using (var shader = Make(effect, gpu, w, h, look, prev))
        using (var paint = new SKPaint { Shader = shader, BlendMode = SKBlendMode.Src, FilterQuality = SKFilterQuality.Low })
        {
            target.Canvas.ResetMatrix();
            target.Canvas.DrawRect(0, 0, w, h, paint);
        }
        using var image = target.Snapshot();
        using var stretch = new SKPaint { FilterQuality = SKFilterQuality.Low };
        canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKRect(0, 0, width, height), stretch);
    }

    private static readonly float[][] VoiceColours = [Rgb(0), Rgb(1), Rgb(2)];

    private static float[] Rgb(int voice)
    {
        var c = SidPlayerPalette.VoiceColour(voice);
        return [c.R / 255f, c.G / 255f, c.B / 255f];
    }

    /// <summary>Before each picture, on the render thread: for a meter that moves things of its own
    /// - worked out here, handed to its shader in <see cref="AddInputs"/>.</summary>
    protected virtual void Prepare(Look look, float width, float height)
    {
    }

    /// <summary>For a meter that draws its own way, not by one shader over the whole picture: true
    /// when it has drawn. With or without the graphics card, <paramref name="gpu"/>.</summary>
    protected virtual bool DrawSelf(SKCanvas canvas, GRContext? gpu, float width, float height, Look look) => false;

    /// <summary>More for the shader, its own: pictures as child shaders, uniforms of its own.
    /// On the render thread, with the graphics card the picture is made on.</summary>
    protected virtual void AddInputs(GRContext gpu, SKRuntimeEffectUniforms uniforms, SKRuntimeEffectChildren children)
    {
    }

    private SKShader Make(SKRuntimeEffect effect, GRContext gpu, float width, float height, Look look, SKShader? prev)
    {
        var uniforms = new SKRuntimeEffectUniforms(effect);
        void Set(string name, SKRuntimeEffectUniform value)
        {
            if (uniforms.Contains(name))
                uniforms[name] = value;
        }
        Set("resolution", new[] { width, height });
        Set("time", look.Time);
        Set("travel", look.Travel);
        Set("bass", look.Bass);
        Set("mid", look.Mid);
        Set("high", look.High);
        Set("beat", look.Beat);
        Set("lowBands", look.Bands[..4]);
        Set("highBands", look.Bands[4..]);
        Set("colour1", VoiceColours[0]);
        Set("colour2", VoiceColours[1]);
        Set("colour3", VoiceColours[2]);
        var children = new SKRuntimeEffectChildren(effect);
        if (prev is not null && children.Contains("prev"))
            children["prev"] = prev;
        AddInputs(gpu, uniforms, children);
        return effect.ToShader(true, uniforms, children);
    }

    /// <summary>One surface's picture drawn smaller on another, blurred by so many of its pixels: the
    /// glow round what is bright, only of what is brighter than <paramref name="above"/>.</summary>
    protected static void Shrink(SKSurface from, SKSurface to, float share, float blur, float above = 0)
    {
        using var picture = from.Snapshot();
        using var soft = blur > 0 ? SKImageFilter.CreateBlur(blur, blur) : null;
        float gain = 1 / (1 - above), less = -above * gain;
        using var bright = above > 0
            ? SKColorFilter.CreateColorMatrix([gain, 0, 0, 0, less, 0, gain, 0, 0, less, 0, 0, gain, 0, less, 0, 0, 0, 1, 0])
            : null;
        using var layer = new SKPaint { ImageFilter = soft, BlendMode = SKBlendMode.Src };
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.Low, ColorFilter = bright };
        var canvas = to.Canvas;
        canvas.Clear(SKColors.Black);
        canvas.ResetMatrix();
        if (soft is not null)
            canvas.SaveLayer(layer);
        canvas.DrawImage(picture, new SKRect(0, 0, picture.Width * share, picture.Height * share), paint);
        if (soft is not null)
            canvas.Restore();
    }

    /// <summary>The pictures made off the screen: one, or two taking turns for a shader that feeds
    /// on its last - kept while the graphics card and the size stay the same.</summary>
    private sealed class GpuPictures
    {
        private GRContext? _gpu;
        private SKSurface? _one, _two;
        private int _width, _height;

        public (SKSurface Target, SKSurface? Last)? Next(GRContext gpu, int width, int height, bool feeds)
        {
            if (_gpu != gpu || _width != width || _height != height || (feeds && _two is null))
            {
                _one?.Dispose();
                _two?.Dispose();
                _gpu = gpu;
                _width = width;
                _height = height;
                var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
                _one = SKSurface.Create(gpu, false, info);
                _two = feeds ? SKSurface.Create(gpu, false, info) : null;
                _one?.Canvas.Clear(SKColors.Black);
                _two?.Canvas.Clear(SKColors.Black);
            }
            if (_one is null)
                return null;
            if (!feeds || _two is null)
                return (_one, null);
            (_one, _two) = (_two, _one);
            return (_one, _two);
        }
    }
}
