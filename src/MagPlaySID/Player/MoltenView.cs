using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// MagPlaySID's logo in molten iron as a meter: the icon's tile cast in iron with a clay crust, split
/// by a rift, lava running out of it into a pool. The lava flows and glows with the bass and flares on
/// each beat; each iron bar of the icon heats red-hot from its foot up to its band's level; the keys
/// glow as their bands get loud; sparks fly up out of the rift, more with the treble.
/// Drawn from three pictures rendered in Blender by 3d-objects/make-logo-molten.py (layers): the
/// logo glowing, the same with the lava's light off, and a map of its parts - and the rift's line,
/// molten-rift.txt, written into the shader below. Without a graphics card it is the glowing picture.
/// </summary>
internal sealed class MoltenView : ShaderMeterView
{
    private static readonly SKRuntimeEffect? Shader = Compile(Source);

    private static readonly Lazy<SKImage?> Hot = new(() => Picture("molten-hot.jpg"));
    private static readonly Lazy<SKImage?> Cold = new(() => Picture("molten-cold.jpg"));
    private static readonly Lazy<SKImage?> Parts = new(() => Picture("molten-ids.png"));

    /// <summary>The pictures on the graphics card, made once for it.</summary>
    private GRContext? _gpu;
    private SKImage? _hot, _cold, _parts;

    protected override SKRuntimeEffect? Effect => Hot.Value is null || Cold.Value is null || Parts.Value is null ? null : Shader;

    private static SKImage? Picture(string name)
    {
        using var stream = typeof(MoltenView).Assembly.GetManifestResourceStream("Molten." + name);
        if (stream is null)
            return null;
        using var data = SKData.Create(stream);
        return SKImage.FromEncodedData(data);
    }

    /// <summary>How much larger than "the whole picture in the area" it is drawn: in a wide, low area
    /// the sky and the ground are cut, so the logo fills its height.</summary>
    private static (float Scale, float X, float Y) Fit(float width, float height, int pictureWidth, int pictureHeight)
    {
        float whole = Math.Min(width / pictureWidth, height / pictureHeight);
        float scale = Math.Max(whole, Math.Min(width / pictureWidth, height / (pictureHeight * LogoShare)));
        return (scale, (width - (pictureWidth * scale)) / 2, (height - (pictureHeight * scale)) / 2);
    }

    /// <summary>How much of the picture's height the logo and its pool take.</summary>
    private const float LogoShare = 0.78f;

    protected override void AddInputs(GRContext gpu, SKRuntimeEffectUniforms uniforms, SKRuntimeEffectChildren children)
    {
        if (_gpu != gpu || _hot is null)
        {
            _hot?.Dispose();
            _cold?.Dispose();
            _parts?.Dispose();
            _gpu = gpu;
            _hot = Hot.Value!.ToTextureImage(gpu) ?? Hot.Value;
            _cold = Cold.Value!.ToTextureImage(gpu) ?? Cold.Value;
            _parts = Parts.Value!.ToTextureImage(gpu) ?? Parts.Value;
        }
        children["hot"] = _hot!.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        children["cold"] = _cold!.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        children["parts"] = _parts!.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        uniforms["pictureSize"] = new[] { (float)_hot.Width, _hot.Height };
        uniforms["logoShare"] = LogoShare;
    }

    protected override void Fallback(SKCanvas canvas, float width, float height, Look look)
    {
        canvas.DrawColor(new SKColor(0x03, 0x04, 0x08));
        if (Hot.Value is not { } hot)
            return;
        var (scale, x, y) = Fit(width, height, hot.Width, hot.Height);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium };
        canvas.DrawImage(hot, new SKRect(x, y, x + (hot.Width * scale), y + (hot.Height * scale)), paint);
    }

    // Skia's shading language as SkiaSharp 2.88 knows it: no smoothstep or step, loops of a fixed length.
    private const string Source = """
        uniform shader hot;
        uniform shader cold;
        uniform shader parts;
        uniform float2 resolution;
        uniform float2 pictureSize;
        uniform float logoShare;
        uniform float travel;
        uniform float bass;
        uniform float high;
        uniform float beat;
        uniform float4 lowBands;
        uniform float4 highBands;

        float hash1(float x) {
            return fract(sin(x * 127.1) * 43758.5453);
        }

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

        // Glowing as hot metal does: dark red, orange, yellow, white as it gets hotter.
        float3 fire(float t) {
            if (t < 0.35) return mix(float3(0.0), float3(0.55, 0.04, 0.0), t / 0.35);
            if (t < 0.7) return mix(float3(0.55, 0.04, 0.0), float3(1.0, 0.38, 0.03), (t - 0.35) / 0.35);
            return mix(float3(1.0, 0.38, 0.03), float3(1.0, 0.92, 0.65), clamp((t - 0.7) / 0.5, 0.0, 1.0));
        }

        // The rift on the pictures (1600 x 900), top to bottom: from molten-rift.txt.
        float2 rift(float j) {
            if (j < 0.5) return float2(930.1, 112.3);
            if (j < 1.5) return float2(902.9, 197.6);
            if (j < 2.5) return float2(920.5, 260.6);
            if (j < 3.5) return float2(870.1, 320.8);
            if (j < 4.5) return float2(884.7, 371.4);
            if (j < 5.5) return float2(829.0, 418.5);
            if (j < 6.5) return float2(843.5, 451.1);
            if (j < 7.5) return float2(791.5, 491.4);
            return float2(774.3, 529.0);
        }

        half4 main(float2 fragCoord) {
            // The pictures fitted to the area, the logo filling a wide, low one's height.
            float whole = min(resolution.x / pictureSize.x, resolution.y / pictureSize.y);
            float scale = max(whole, min(resolution.x / pictureSize.x, resolution.y / (pictureSize.y * logoShare)));
            float2 at = (fragCoord - 0.5 * (resolution - pictureSize * scale)) / scale;
            // On the 1600-wide pictures' own scale, whatever size they are.
            float2 q = at * (1600.0 / pictureSize.x);

            float3 h = float3(sample(hot, at).rgb);
            float3 c = float3(sample(cold, at).rgb);
            float4 m = float4(sample(parts, at));
            float part = floor(m.r * 24.0 + 0.5);
            float up = m.g;

            // The lava's light: with the bass, a flare on each beat; flowing where the lava is.
            float heat = 0.35 + 0.95 * bass + 0.6 * beat;
            if (part > 21.5) {
                float flow = noise(q / 38.0 + float2(0.0, -travel * 1.4)) * 0.7 + noise(q / 13.0 + float2(travel * 0.3, -travel * 2.6)) * 0.3;
                heat *= 0.45 + 1.1 * flow;
            }
            float3 col = c + (h - c) * heat;
            // The lava itself, and the molten keys, glow by the colour of their heat, not dimmed white.
            float glowing = dot(h - c, float3(0.3, 0.55, 0.15));
            if (part > 21.5 || (part > 9.5 && glowing > 0.08)) {
                col = max(c, fire(glowing * heat * 1.15));
            }

            // The bars heat from the foot up to their band's level: yellow-white low, red at the top.
            if (part > 0.5 && part < 9.5) {
                float level = band((part - 1.0) / 8.0) * 1.05;
                float lit = 1.0 - ease(level - 0.12, level, up);
                float3 glow = mix(float3(1.0, 0.85, 0.45), float3(0.75, 0.08, 0.0), clamp(up / max(level, 0.05), 0.0, 1.0));
                col += glow * lit * (0.25 + 0.9 * level);
            }
            // The keys glow as their part of the spectrum gets loud.
            if (part > 9.5 && part < 16.5) {
                float loud = band((part - 10.0) / 6.0);
                col += float3(1.0, 0.45, 0.08) * ease(0.35, 0.9, loud) * 0.55;
            }
            if (part > 16.5 && part < 21.5) {
                float loud = band((part - 17.0) / 4.0);
                col += float3(0.9, 0.2, 0.02) * ease(0.35, 0.9, loud) * 0.5;
            }

            // Sparks flying up out of the rift, more and brighter with the treble and on a beat.
            float3 sparks = float3(0.0);
            for (int i = 0; i < 28; i++) {
                float s = float(i);
                float life = fract(hash1(s) + travel * (0.18 + 0.12 * hash1(s + 1.0)));
                float j = floor(hash1(s + 2.0) * 7.99);
                float2 from = mix(rift(j), rift(j + 1.0), hash1(s + 3.0));
                float2 p = from + float2(sin(life * 5.0 + s) * 26.0 * life + (hash1(s + 4.0) - 0.5) * 90.0 * life, -life * 380.0);
                float size = 4.6 * (1.0 - life) + 1.2;
                float d = length(q - p);
                float bright = (1.0 - life) * (0.25 + 0.9 * high + 0.8 * beat) * (hash1(s + 5.0) < 0.35 + 0.6 * high ? 1.0 : 0.0);
                sparks += mix(float3(1.0, 0.35, 0.05), float3(1.0, 0.9, 0.6), 1.0 - life) * bright * exp(-d * d / (size * size)) * 2.2;
            }
            col += sparks;

            col = clamp(col, 0.0, 1.0);
            return half4(half3(col), 1.0);
        }
        """;
}
