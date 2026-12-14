using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// The music as ink in water: six drops of dye, two in each voice's colour, wander the dark and
/// pour as their part of the spectrum - the bass, the middle, the treble - is loud. The water carries
/// the ink round in slow eddies, faster with the bass, and each beat swirls the middle. The shader
/// draws on its own last picture, so the ink flows and fades. Without a graphics card it is a glow.
/// </summary>
internal sealed class FluidView : ShaderMeterView
{
    private static readonly SKRuntimeEffect? Shader = Compile(Source);

    protected override SKRuntimeEffect? Effect => Shader;

    protected override bool Feeds => true;

    protected override float Detail => 0.5f;

    // Skia's shading language as SkiaSharp 2.88 knows it: no smoothstep or step, loops of a fixed
    // length, a child shader read by sample().
    private const string Source = """
        uniform shader prev;
        uniform float2 resolution;
        uniform float time;
        uniform float travel;
        uniform float bass;
        uniform float mid;
        uniform float high;
        uniform float beat;
        uniform float3 colour1;
        uniform float3 colour2;
        uniform float3 colour3;

        float hash(float2 p) {
            p = fract(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return fract(p.x * p.y);
        }

        float noise(float2 p) {
            float2 i = floor(p);
            float2 f = fract(p);
            float2 u = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + float2(1, 0)), u.x),
                       mix(hash(i + float2(0, 1)), hash(i + float2(1, 1)), u.x), u.y);
        }

        // The water's stream function: its eddies are where this turns.
        float stream(float2 p) {
            return noise(p * 1.6 + float2(0.0, time * 0.08)) + 0.5 * noise(p * 3.3 - float2(time * 0.11, 0.0));
        }

        half4 main(float2 fragCoord) {
            float2 uv = fragCoord / resolution.y;
            float aspect = resolution.x / resolution.y;
            float2 middle = float2(0.5 * aspect, 0.5);

            // The water's flow: the curl of the stream function, so it neither piles up nor drains;
            // a beat swirls the middle round.
            float e = 0.01;
            float2 flow = float2(stream(uv + float2(0.0, e)) - stream(uv - float2(0.0, e)),
                                 stream(uv - float2(e, 0.0)) - stream(uv + float2(e, 0.0))) / (2.0 * e);
            float2 r = uv - middle;
            flow += float2(-r.y, r.x) * beat * 4.0 * exp(-dot(r, r) * 5.0);

            // The ink carried on: read from where the water came from, fading - by a share and a
            // little more, so the faintest ink goes rather than standing in the 8-bit picture.
            float pixels = resolution.y * (0.0025 + 0.006 * bass);
            // Four reads round that point, half a pixel apart: smooth edges, and the ink spreading a
            // little as it does in water.
            float2 from = fragCoord - flow * pixels;
            half4 before = (sample(prev, from + float2(0.5, 0.0)) + sample(prev, from - float2(0.5, 0.0))
                          + sample(prev, from + float2(0.0, 0.5)) + sample(prev, from - float2(0.0, 0.5))) * 0.25;
            float3 col = max(float3(before.rgb) * 0.993 - 1.0 / 255.0, 0.0);

            // Six drops, two for each voice, wandering, pouring as their part of the music is loud.
            for (int i = 0; i < 6; i++) {
                float fi = float(i);
                float2 at = middle + float2(0.4 * aspect * sin(travel * (0.31 + 0.05 * fi) + fi * 2.1),
                                            0.36 * cos(travel * (0.23 + 0.04 * fi) + fi * 1.3));
                int voice = i - (i / 3) * 3;
                float3 colour = voice == 0 ? colour1 : voice == 1 ? colour2 : colour3;
                float loud = voice == 0 ? bass : voice == 1 ? mid : high;
                float2 d = uv - at;
                col += colour * (0.15 + loud) * exp(-dot(d, d) * 260.0) * 0.18;
            }
            return half4(half3(min(col, float3(1.0))), 1.0);
        }
        """;
}
