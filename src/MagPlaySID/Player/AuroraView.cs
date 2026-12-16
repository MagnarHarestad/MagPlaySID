using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// The music as northern lights over a treeline on a starry night: curtains of green light hanging
/// in rays from a bright lower edge, violet high up, pink under the edge - sheets in the sky, winding
/// toward and away from us, waves running along them. The bass lifts and brightens them, the middle
/// sets the waves going faster, the treble sets their rays drifting, and a beat flares them - each
/// eased in over a moment, as the real ones change: the waves and rays go on from where they are,
/// only faster or slower, and the curtains rise, fall and brighten gradually.
/// Without a graphics card it is a night sky with a green glow low over the ground.
/// </summary>
internal sealed class AuroraView : ShaderMeterView
{
    private static readonly SKRuntimeEffect? Shader = Compile(Source);

    protected override SKRuntimeEffect? Effect => Shader;

    // How far the waves and the rays have gone, and the music eased: the bass as the curtains'
    // height and as their light, the beat as a flare. On the render thread.
    private double _last = double.NaN;
    private float _pace, _drift, _busy, _bright, _lift, _shine, _flare;

    /// <summary>On by the tune's time since the last picture: the waves and rays moved on at a speed
    /// the middle and the treble set - so a change in the music changes only how fast they go, never
    /// where they are - and the music followed, over a moment, not at once.</summary>
    protected override void Prepare(Look look, float width, float height)
    {
        float step = double.IsNaN(_last) ? 0 : (float)Math.Clamp(look.Time - _last, 0, 0.1);
        _last = look.Time;
        _busy = Ease(_busy, look.Mid, step, 1.2f);
        _bright = Ease(_bright, look.High, step, 0.8f);
        _pace += step * (0.8f + (0.9f * _busy));
        _drift += step * (0.3f + (0.7f * _bright));
        _lift = Ease(_lift, look.Bass, step, look.Bass > _lift ? 0.45f : 0.9f);
        _shine = Ease(_shine, look.Bass, step, look.Bass > _shine ? 0.15f : 0.4f);
        _flare = Ease(_flare, look.Beat, step, look.Beat > _flare ? 0.07f : 0.3f);
    }

    /// <summary><paramref name="now"/> gone toward <paramref name="wanted"/> for <paramref name="step"/>
    /// seconds, most of the way in <paramref name="seconds"/>.</summary>
    private static float Ease(float now, float wanted, float step, float seconds) =>
        now + ((wanted - now) * (1 - MathF.Exp(-step / seconds)));

    protected override void AddInputs(GRContext gpu, SKRuntimeEffectUniforms uniforms, SKRuntimeEffectChildren children)
    {
        uniforms["pace"] = _pace;
        uniforms["drift"] = _drift;
        uniforms["lift"] = _lift;
        uniforms["shine"] = _shine;
        uniforms["flare"] = _flare;
    }

    /// <summary>Without the graphics card: a night sky with a green glow low over the ground,
    /// rising with the bass.</summary>
    protected override void Fallback(SKCanvas canvas, float width, float height, Look look)
    {
        using var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, height),
            [new SKColor(0x00, 0x02, 0x08), new SKColor(0x06, 0x0D, 0x18)], SKShaderTileMode.Clamp);
        using (var paint = new SKPaint { Shader = sky })
            canvas.DrawRect(0, 0, width, height, paint);
        float lift = 0.15f + (0.25f * _lift) + (0.1f * _flare);
        using var glow = SKShader.CreateLinearGradient(new SKPoint(0, height * 0.9f), new SKPoint(0, height * (0.5f - lift)),
            [new SKColor(0x20, 0xFF, 0x70, (byte)Math.Clamp(90 + (110 * _shine), 0, 255)), new SKColor(0x80, 0x30, 0xD0, 40), SKColors.Transparent],
            [0f, 0.6f, 1f], SKShaderTileMode.Clamp);
        using (var paint = new SKPaint { Shader = glow })
            canvas.DrawRect(0, 0, width, height * 0.9f, paint);
        using (var ground = new SKPaint { Color = new SKColor(0x00, 0x02, 0x04) })
            canvas.DrawRect(0, height * 0.9f, width, height * 0.1f, ground);
    }

    // Skia's shading language as SkiaSharp 2.88 knows it: no smoothstep, loops of a fixed length.
    private const string Source = """
        uniform float2 resolution;
        uniform float time;
        // How far the waves and the rays have gone; the bass, eased, as the curtains' height and
        // as their light; a beat's flare.
        uniform float pace;
        uniform float drift;
        uniform float lift;
        uniform float shine;
        uniform float flare;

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

            // Three curtains of light in the sky, each a sheet hanging straight down, winding toward
            // and away from us: waves run along them, folding them, and they drift nearer and
            // further. Seen from the ground: each pixel's ray meets the sheet where its winding
            // allows, found by stepping toward it.
            float u = (p.x - 0.5 * resolution.x / resolution.y) * 1.7;
            float v = (p.y - 0.04) * 1.7;
            float3 light = float3(0.0);
            for (int i = 0; i < 3; i++) {
                float fi = float(i);
                float near = 3.4 + 2.4 * fi + 1.2 * sin(t * 0.13 + fi * 2.1);
                float s = near;
                float slope = 0.0;
                for (int k = 0; k < 9; k++) {
                    float x = u * s;
                    float z = near + 1.7 * sin(0.32 * x + pace * 0.45 + fi * 1.7)
                        + 0.6 * sin(0.85 * x - pace * 0.8 + fi * 4.0)
                        + 0.22 * sin(2.1 * x + pace * 1.5 + fi);
                    slope = 1.7 * 0.32 * cos(0.32 * x + pace * 0.45 + fi * 1.7) + 0.6 * 0.85 * cos(0.85 * x - pace * 0.8 + fi * 4.0)
                        + 0.22 * 2.1 * cos(2.1 * x + pace * 1.5 + fi);
                    s = mix(s, max(z, 1.2), 0.5);
                }
                float x = u * s;
                // The lower edge in the sky, rising and falling a little along the curtain.
                float base = 1.6 + 0.3 * fi + (noise1(x * 0.35 + pace * 0.3 + fi * 5.0) - 0.5) * 0.6 - 0.25 * lift;
                float d = v * s - base;
                float height = 1.4 + 0.6 * fi + 1.2 * lift;
                float over = reached(0.0, d);
                float thin = 1.0 / s;
                float glow = over * exp(-d / height) * (0.55 + 0.45 * exp(-d * 3.0)) + exp(-abs(d) * 22.0) * 0.9 + (1.0 - over) * exp(min(d, 0.0) * 25.0) * 0.5;
                // Rays straight up the sheet: they narrow as it goes away, drift along it with the treble.
                float rays = 0.45 + 0.55 * noise1(x * 9.0 + drift + fi * 3.1);
                rays *= 0.65 + 0.35 * noise1(x * 2.2 - t * 0.25);
                float stretch = 0.3 + 0.7 * ease(0.25, 0.8, noise1(x * 0.25 + t * 0.07 + fi * 11.0));
                // Seen edge-on, where it folds, there is more light in the line of sight.
                float fold = clamp(0.55 + 0.35 * abs(slope * u * 3.0 + slope * 0.4), 0.55, 2.0);
                float up = clamp(d / (height * 2.4), 0.0, 1.0);
                float3 c = mix(float3(0.12, 1.0, 0.42), float3(0.45, 0.16, 0.8), ease(0.35, 1.0, up) * 0.8);
                c = mix(c, float3(1.0, 0.22, 0.5), (1.0 - over) * 0.85);
                // Fainter far away, and none below the horizon.
                float far = exp(-(s - 4.0) * 0.09) * reached(0.0, v);
                light += c * glow * rays * stretch * fold * far * (0.7 - 0.12 * fi) * clamp(4.5 * thin + 0.2, 0.0, 1.2);
            }
            light *= (0.6 + 0.8 * shine + 0.45 * flare) * (1.0 - 0.75 * ease(0.7, 1.05, p.y));
            col += light;
            // The curtains light the sky near the ground a little.
            col += float3(0.02, 0.09, 0.05) * (0.4 + shine) * (1.0 - ease(0.0, 0.5, p.y));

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
