using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// The music as sparks rising through the dark in three layers, the near ones bigger and faster:
/// in the voices' colours, white-hot at their cores, more and brighter where the spectrum is loud
/// across the screen, flaring on each beat, cooling and fading as they rise. They climb faster with
/// the bass. Without a graphics card it is a glow.
/// </summary>
internal sealed class ParticlesView : ShaderMeterView
{
    private static readonly SKRuntimeEffect? Shader = Compile(Source);

    protected override SKRuntimeEffect? Effect => Shader;

    // Skia's shading language as SkiaSharp 2.88 knows it: no smoothstep or step, loops of a fixed length.
    private const string Source = """
        uniform float2 resolution;
        uniform float travel;
        uniform float bass;
        uniform float beat;
        uniform float4 lowBands;
        uniform float4 highBands;
        uniform float3 colour1;
        uniform float3 colour2;
        uniform float3 colour3;

        float hash(float2 p) {
            p = fract(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return fract(p.x * p.y);
        }

        float ease(float a, float b, float x) {
            float k = clamp((x - a) / (b - a), 0.0, 1.0);
            return k * k * (3.0 - 2.0 * k);
        }

        float bandAt(float i) {
            if (i < 0.5) return lowBands.x;
            if (i < 1.5) return lowBands.y;
            if (i < 2.5) return lowBands.z;
            if (i < 3.5) return lowBands.w;
            if (i < 4.5) return highBands.x;
            if (i < 5.5) return highBands.y;
            if (i < 6.5) return highBands.z;
            return highBands.w;
        }

        float band(float u) {
            float x = clamp(u, 0.0, 1.0) * 7.0;
            float i = floor(x);
            return mix(bandAt(i), bandAt(min(i + 1.0, 7.0)), x - i);
        }

        half4 main(float2 fragCoord) {
            // Up is up: 0 at the bottom, 1 at the top.
            float2 p = float2(fragCoord.x, resolution.y - fragCoord.y) / resolution.y;
            float aspect = resolution.x / resolution.y;

            // The dark, warmed from below by the bass.
            float3 col = float3(0.01, 0.008, 0.025) + colour1 * 0.12 * (0.3 + bass) * exp(-p.y * 3.0);

            for (int layer = 0; layer < 3; layer++) {
                float l = float(layer);
                float cells = 11.0 - 3.0 * l;          // the far layer finer, the near one coarser
                float speed = 0.18 + 0.12 * l;
                float2 q = float2(p.x * cells + l * 17.0, (p.y - travel * speed) * cells);
                float2 base = floor(q);
                for (int dy = -1; dy <= 1; dy++) {
                    for (int dx = -1; dx <= 1; dx++) {
                        float2 c = base + float2(float(dx), float(dy));
                        float h = hash(c + l * 3.1);
                        float h2 = hash(c * 1.7 + 4.2);
                        float u = (c.x + 0.5 - l * 17.0) / cells / aspect;
                        float loud = band(u);
                        // More sparks where it is loud.
                        if (h < 0.25 + 0.6 * loud) {
                            float2 at = c + 0.5 + 0.35 * float2(sin(travel * 2.1 + h * 40.0), cos(travel * 1.7 + h2 * 30.0));
                            float d = length(q - at);
                            float size = (0.06 + 0.07 * loud + 0.05 * beat) * (0.8 + 0.4 * h2);
                            float core = exp(-d * d / (size * size));
                            // The halo gone before the next cell but one, where no spark is looked for.
                            float halo = 0.12 * size / (d + 0.04) * ease(1.1, 0.5, d);
                            // Cooling as it rises: fading near the top.
                            float rise = at.y / cells + travel * speed;
                            float fade = 1.0 - ease(0.6, 1.05, rise);
                            float3 voice = h2 < 0.33 ? colour1 : h2 < 0.66 ? colour2 : colour3;
                            float3 c3 = mix(voice, float3(1.0, 0.96, 0.88), ease(0.3, 1.0, core));
                            col += c3 * (core + halo) * (0.45 + 0.9 * loud + 0.6 * beat) * fade * (0.55 + 0.25 * l);
                        }
                    }
                }
            }

            col = 1.0 - exp(-col * 1.3);
            return half4(half3(col), 1.0);
        }
        """;
}
