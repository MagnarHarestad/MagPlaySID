using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// The music in chunky pixels, as a C64 demo screen: a plasma in a C64-like palette moving behind,
/// the spectrum standing up in front of it as bars of blocks - green, yellow, orange, red as they
/// rise - every block edged in black, and a raster bar falling down the screen on each beat.
/// The bass drives the plasma, the middle brightens it. Without a graphics card it is the bars alone.
/// </summary>
internal sealed class PixelsView : ShaderMeterView
{
    private static readonly SKRuntimeEffect? Shader = Compile(Source);

    protected override SKRuntimeEffect? Effect => Shader;

    /// <summary>Without the graphics card: the bars of blocks on black, drawn as rectangles.</summary>
    protected override void Fallback(SKCanvas canvas, float width, float height, Look look)
    {
        canvas.DrawColor(new SKColor(0x10, 0x0C, 0x40));
        int rows = Math.Clamp((int)(height / 8), 12, 40);
        float cell = height / rows;
        int columns = (int)Math.Ceiling(width / cell);
        using var block = new SKPaint();
        for (int x = 0; x < columns; x++)
        {
            float u = columns > 1 ? x * 7f / (columns - 1) : 0;
            int i = Math.Min(6, (int)u);
            float level = look.Bands[i] + ((look.Bands[i + 1] - look.Bands[i]) * (u - i));
            int lit = (int)(level * rows * 0.9f);
            for (int y = 0; y < lit; y++)
            {
                float rise = y / (float)rows;
                block.Color = rise < 0.45f ? new SKColor(0x9A, 0xE2, 0x9B) : rise < 0.65f ? new SKColor(0xED, 0xF1, 0x71) : rise < 0.8f ? new SKColor(0xC1, 0x81, 0x46) : new SKColor(0xC4, 0x6C, 0x71);
                canvas.DrawRect((x * cell) + 1, height - ((y + 1) * cell) + 1, cell - 2, cell - 2, block);
            }
        }
    }

    // Skia's shading language as SkiaSharp 2.88 knows it: no smoothstep or step, loops of a fixed length.
    private const string Source = """
        uniform float2 resolution;
        uniform float time;
        uniform float travel;
        uniform float bass;
        uniform float mid;
        uniform float beat;
        uniform float4 lowBands;
        uniform float4 highBands;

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

        // The spectrum at 0-1 across, between its eight bands.
        float band(float u) {
            float x = clamp(u, 0.0, 1.0) * 7.0;
            float i = floor(x);
            return mix(bandAt(i), bandAt(min(i + 1.0, 7.0)), x - i);
        }

        // A round of C64-like colours, dark to light and back, so it has no seam: black, blue,
        // purple, light blue, cyan, light blue, purple, blue.
        float3 palette(float v) {
            float i = floor(fract(v) * 8.0);
            if (i < 0.5) return float3(0.0, 0.0, 0.0);
            if (i < 1.5) return float3(0.21, 0.16, 0.47);
            if (i < 2.5) return float3(0.44, 0.24, 0.53);
            if (i < 3.5) return float3(0.42, 0.37, 0.71);
            if (i < 4.5) return float3(0.44, 0.64, 0.70);
            if (i < 5.5) return float3(0.42, 0.37, 0.71);
            if (i < 6.5) return float3(0.44, 0.24, 0.53);
            return float3(0.21, 0.16, 0.47);
        }

        half4 main(float2 fragCoord) {
            // Blocks about 8 pixels high in the strip, bigger full screen - always chunky.
            float rows = floor(clamp(resolution.y / 8.0, 12.0, 40.0));
            float cell = resolution.y / rows;
            float2 id = floor(fragCoord / cell);
            float columns = ceil(resolution.x / cell);
            float2 uv = (id + 0.5) * cell / resolution.y;
            float aspect = resolution.x / resolution.y;

            // The plasma behind, one colour per block.
            float t = travel * 1.4;
            float2 centre = float2(0.5 * aspect + 0.4 * aspect * sin(t * 0.21), 0.5 + 0.35 * cos(t * 0.27));
            float v = sin(uv.x * 5.0 + t) + sin(uv.y * 6.0 - t * 0.8) + sin((uv.x + uv.y) * 4.0 + t * 0.6)
                    + sin(length(uv - centre) * 10.0 - t * 1.5);
            float3 col = palette(v * 0.125 + 0.5 + time * 0.02) * (0.5 + 0.4 * mid);

            // The bars in front, from the bottom up.
            float up = rows - 1.0 - id.y;
            float level = band(columns > 1.0 ? id.x / (columns - 1.0) : 0.0) * rows * 0.9;
            if (up < level) {
                float rise = up / (rows * 0.9);
                col = rise < 0.35 ? float3(0.60, 0.89, 0.61)
                    : rise < 0.55 ? float3(0.93, 0.95, 0.44)
                    : rise < 0.75 ? float3(0.76, 0.51, 0.27)
                    : float3(0.86, 0.36, 0.38);
            }

            // A raster bar falling on the beat: three blocks deep, white in the middle.
            float barRow = (1.0 - beat) * (rows + 3.0) - 2.0;
            float off = abs(id.y - barRow);
            if (beat > 0.0 && off < 1.5) {
                float3 bar = off < 0.5 ? float3(1.0) : float3(0.42, 0.37, 0.71);
                col = mix(col, bar, 0.75 * beat);
            }

            // Every block edged in black.
            float2 inside = fragCoord - id * cell;
            float edge = max(1.0, cell * 0.1);
            if (inside.x < edge || inside.y < edge) col *= 0.15;
            return half4(half3(col), 1.0);
        }
        """;
}
