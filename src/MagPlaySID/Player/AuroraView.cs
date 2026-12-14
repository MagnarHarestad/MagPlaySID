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
/// The music as northern lights over a treeline on a starry night, drawn on the graphics card by one
/// small shader: curtains of green light hanging in rays from a bright lower edge, violet high up,
/// pink under the edge. The bass lifts and brightens them, the middle swings them, the treble sets
/// their rays drifting, and a beat flares them. It moves by the tune's own time, so it stands still
/// when the tune is paused.
/// Without a graphics card (Graphics: software) Skia cannot run the shader - it stops the program -
/// so there it is a plain glow that follows the bass.
/// </summary>
internal sealed class AuroraView : Control, ICustomHitTest
{
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    /// <summary>Above this many pixels the shader draws at half size and is stretched: a 4K screen
    /// costs a small graphics card four times what 1080p does.</summary>
    private const double HalfSizeAbove = 1920 * 1080 * 1.1;

    private const float Lifting = 0.45f;
    private const float Settling = 0.08f;
    private const double BeatSeconds = 0.6;
    private const double BeatsApart = 0.22;

    private float _bass, _mid, _high, _bassAverage;
    private double _time, _beatAt = double.NegativeInfinity;

    public AuroraView() => ClipToBounds = true;

    /// <summary>On to the tune's sample <paramref name="at"/>, from the spectrum's bands from low to
    /// high, each as a share of its recent loudest.</summary>
    public void Update(IReadOnlyList<float> bands, long at)
    {
        _time = at / (double)SidFilePlaybackEngine.SampleRate;
        int n = bands.Count;
        if (n == 0)
            return;
        float bass = Average(bands, 0, Math.Max(1, n / 8));
        float mid = Average(bands, n / 8, Math.Max(n / 8 + 1, n / 2));
        float high = Average(bands, n / 2, n);
        Follow(ref _bass, bass);
        Follow(ref _mid, mid);
        Follow(ref _high, high);
        // A beat: the bass jumping well over what it has been.
        if (bass - _bassAverage > 0.18f && _time - _beatAt > BeatsApart)
            _beatAt = _time;
        _bassAverage += (bass - _bassAverage) * 0.05f;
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
        _time = 0;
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
        context.Custom(new Paint(new Rect(size), new Look((float)_time, _bass, _mid, _high, beat)));
    }

    internal readonly record struct Look(float Time, float Bass, float Mid, float High, float Beat);

    private sealed class Paint(Rect bounds, Look look) : ICustomDrawOperation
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
            Draw(lease.SkCanvas, lease.GrContext, (float)bounds.Width, (float)bounds.Height, look);
        }
    }

    /// <summary>One picture of the sky on <paramref name="canvas"/>: by the shader when there is a
    /// graphics card, <paramref name="gpu"/>, or as a glow without.</summary>
    internal static void Draw(SKCanvas canvas, GRContext? gpu, float width, float height, Look look)
    {
        if (gpu is null || Shader.Effect is null)
        {
            Glow(canvas, width, height, look);
            return;
        }

        using var shader = Shader.Make(Shader.Effect, width, height, look);
        using var paint = new SKPaint { Shader = shader };
        float scale = canvas.TotalMatrix.ScaleX;
        if (width * height * scale * scale <= HalfSizeAbove)
        {
            canvas.DrawRect(0, 0, width, height, paint);
            return;
        }
        // Half size, then stretched - smooth, as the light has no hard edges to lose.
        float half = scale / 2;
        var surface = Shader.Surface(gpu, (int)Math.Ceiling(width * half), (int)Math.Ceiling(height * half));
        if (surface is null)
        {
            canvas.DrawRect(0, 0, width, height, paint);
            return;
        }
        surface.Canvas.ResetMatrix();
        surface.Canvas.Scale(half);
        surface.Canvas.DrawRect(0, 0, width, height, paint);
        using var image = surface.Snapshot();
        using var stretch = new SKPaint { FilterQuality = SKFilterQuality.Low };
        canvas.DrawImage(image, new SKRect(0, 0, image.Width, image.Height), new SKRect(0, 0, width, height), stretch);
    }

    /// <summary>Without the graphics card: a night sky with a green glow low over the ground,
    /// rising with the bass.</summary>
    private static void Glow(SKCanvas canvas, float width, float height, Look look)
    {
        using var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, height),
            [new SKColor(0x00, 0x02, 0x08), new SKColor(0x06, 0x0D, 0x18)], SKShaderTileMode.Clamp);
        using (var paint = new SKPaint { Shader = sky })
            canvas.DrawRect(0, 0, width, height, paint);
        float lift = 0.15f + (0.25f * look.Bass) + (0.1f * look.Beat);
        using var glow = SKShader.CreateLinearGradient(new SKPoint(0, height * 0.9f), new SKPoint(0, height * (0.5f - lift)),
            [new SKColor(0x20, 0xFF, 0x70, (byte)(90 + (110 * look.Bass))), new SKColor(0x80, 0x30, 0xD0, 40), SKColors.Transparent],
            [0f, 0.6f, 1f], SKShaderTileMode.Clamp);
        using (var paint = new SKPaint { Shader = glow })
            canvas.DrawRect(0, 0, width, height * 0.9f, paint);
        using (var ground = new SKPaint { Color = new SKColor(0x00, 0x02, 0x04) })
            canvas.DrawRect(0, height * 0.9f, width, height * 0.1f, ground);
    }

    /// <summary>The shader, made once; the stretched half-size picture's surface, kept while the
    /// graphics card and the size stay the same.</summary>
    private static class Shader
    {
        public static readonly SKRuntimeEffect? Effect = SKRuntimeEffect.Create(Source, out _);

        private static GRContext? _surfaceGpu;
        private static SKSurface? _surface;

        public static SKShader Make(SKRuntimeEffect effect, float width, float height, Look look)
        {
            var uniforms = new SKRuntimeEffectUniforms(effect)
            {
                ["resolution"] = new[] { width, height },
                ["time"] = look.Time,
                ["bass"] = look.Bass,
                ["mid"] = look.Mid,
                ["high"] = look.High,
                ["beat"] = look.Beat,
            };
            return effect.ToShader(true, uniforms, new SKRuntimeEffectChildren(effect));
        }

        public static SKSurface? Surface(GRContext gpu, int width, int height)
        {
            if (_surface is { } kept && _surfaceGpu == gpu && kept.Canvas.DeviceClipBounds.Width == width && kept.Canvas.DeviceClipBounds.Height == height)
                return kept;
            _surface?.Dispose();
            _surfaceGpu = gpu;
            _surface = SKSurface.Create(gpu, false, new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
            return _surface;
        }

        // Skia's shading language as SkiaSharp 2.88 knows it: no smoothstep, loops of a fixed length.
        private const string Source = """
            uniform float2 resolution;
            uniform float time;
            uniform float bass;
            uniform float mid;
            uniform float high;
            uniform float beat;

            float hash(float2 p) {
                p = fract(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return fract(p.x * p.y);
            }

            float hash1(float x) {
                return fract(sin(x * 127.1) * 43758.5453);
            }

            // Smooth noise along a line.
            float noise1(float x) {
                float i = floor(x);
                float f = fract(x);
                return mix(hash1(i), hash1(i + 1.0), f * f * (3.0 - 2.0 * f));
            }

            // 1 once x has reached e: this Skia has no step().
            float reached(float e, float x) {
                return x >= e ? 1.0 : 0.0;
            }

            float ease(float a, float b, float x) {
                float k = clamp((x - a) / (b - a), 0.0, 1.0);
                return k * k * (3.0 - 2.0 * k);
            }

            // A curtain's lower edge: slow swings, and smaller folds on them.
            float swing(float x, float t) {
                return noise1(x * 1.3 + t) * 0.55 + noise1(x * 2.9 - t * 1.3) * 0.27 + noise1(x * 8.3 + t * 2.0) * 0.18;
            }

            half4 main(float2 fragCoord) {
                // Up is up: 0 at the bottom, 1 at the top, x in the same units.
                float2 p = float2(fragCoord.x, resolution.y - fragCoord.y) / resolution.y;
                float t = time;

                // The night sky, a little lighter low down, and its stars twinkling.
                float3 col = mix(float3(0.025, 0.05, 0.09), float3(0.0, 0.004, 0.02), ease(0.0, 0.9, p.y));
                float2 grid = p * 170.0;
                float star = hash(floor(grid));
                float spot = max(0.0, 1.0 - length(fract(grid) - 0.5) * 3.0);
                col += reached(0.982, star) * spot * spot * (0.45 + 0.35 * sin(t * 2.3 + star * 300.0));

                // Three curtains, one behind the other: a bright lower edge, light hanging up from it
                // in rays, green where the light is low, violet high up, a pink fringe under the edge.
                float3 light = float3(0.0);
                for (int i = 0; i < 3; i++) {
                    float fi = float(i);
                    float x = p.x * (0.8 + 0.3 * fi) + fi * 7.3;
                    float edge = 0.38 + 0.12 * fi + (fragCoord.x / resolution.x * 0.24 - 0.12) * (fi - 1.0) + (swing(x, t * (0.035 + 0.015 * fi) * (1.0 + mid)) - 0.5) * (0.3 + 0.2 * mid);
                    float d = p.y - edge;
                    float height = 0.12 + 0.06 * fi + 0.12 * bass;
                    float over = reached(0.0, d);
                    float glow = over * exp(-d / height) * (0.55 + 0.45 * exp(-d * 9.0)) + exp(-abs(d) * 110.0) * 0.9 + (1.0 - over) * exp(d * 120.0) * 0.5;
                    // Rays: thin and thick, drifting along the curtain, quicker with the treble.
                    float rays = 0.45 + 0.55 * noise1(x * 60.0 + t * (0.25 + 0.6 * high) + fi * 3.1);
                    rays *= 0.65 + 0.35 * noise1(x * 14.0 - t * 0.17);
                    // Brighter in some stretches than others, the stretches moving slowly.
                    float stretch = 0.3 + 0.7 * ease(0.25, 0.8, noise1(x * 1.6 + t * 0.05 + fi * 11.0));
                    float up = clamp(d / (height * 2.4), 0.0, 1.0);
                    float3 c = mix(float3(0.12, 1.0, 0.42), float3(0.45, 0.16, 0.8), ease(0.35, 1.0, up) * 0.8);
                    c = mix(c, float3(1.0, 0.22, 0.5), (1.0 - over) * 0.85);
                    light += c * glow * rays * stretch * (0.65 - 0.15 * fi);
                }
                light *= (0.6 + 0.8 * bass + 0.45 * beat) * (1.0 - 0.75 * ease(0.7, 1.05, p.y));
                col += light;
                // The curtains light the sky near the ground a little.
                col += float3(0.02, 0.09, 0.05) * (0.4 + bass) * (1.0 - ease(0.0, 0.5, p.y));

                // A treeline against it: a low ridge, spruce tips standing up from it.
                float ridge = 0.085 + 0.035 * noise1(p.x * 5.0) + 0.015 * noise1(p.x * 17.0);
                float tree = fract(p.x * 70.0);
                float tip = hash1(floor(p.x * 70.0));
                ridge += reached(0.45, tip) * (0.04 * tip) * (1.0 - abs(tree - 0.5) * 2.0);
                float ground = 1.0 - ease(ridge - 0.002, ridge + 0.002, p.y);
                col = mix(col, float3(0.0, 0.006, 0.012), ground);

                // Bright light rolls off softly rather than clipping.
                col = 1.0 - exp(-col * 1.5);
                return half4(half3(col), 1.0);
            }
            """;
    }
}
