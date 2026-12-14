using System.Numerics;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// Liquid particles: glossy deep-blue drops of liquid in a dark room - a box seen from its open end -
/// running together where they touch. Quiet, they gather into one wobbling mass; the bass and the
/// beats burst them apart to fill the room, and they swirl, bounce off its walls and gather again.
/// Each drop swells with its band of the spectrum. The drops move here, on the processor, a little
/// each picture; the graphics card draws them, by marching each pixel's ray into the room.
/// Without a graphics card the drops are drawn as plain glowing circles.
/// </summary>
internal sealed class PixelsView : ShaderMeterView
{
    private const int Drops = 16;
    private static readonly SKRuntimeEffect? Shader = Compile(Source);

    protected override SKRuntimeEffect? Effect => Shader;

    /// <summary>Marching rays is the heaviest of the meters: made at a little over half size, the
    /// drops are smooth anyway.</summary>
    protected override float Detail => 0.6f;

    private readonly Vector3[] _at = new Vector3[Drops], _speed = new Vector3[Drops];
    private readonly float[] _size = new float[Drops], _band = new float[Drops];
    private readonly float[] _drops = new float[Drops * 4];
    private readonly Random _random = new(3);
    private double _time = double.NaN;
    private float _lastBeat, _gather = 1, _aspect = 16 / 9f;
    private Vector3 _centre;

    // The room: the camera at z -3 looking in; walls at x ±Wide, y ±High, the back at z Back.
    private const float High = 1.15f, Back = 1.5f, Near = -0.7f;
    private float Wide => High * Math.Clamp(_aspect, 0.6f, 3.5f);

    public PixelsView()
    {
        for (int i = 0; i < Drops; i++)
        {
            _size[i] = 0.2f + (0.22f * (float)_random.NextDouble());
            _band[i] = i % 8;
            _at[i] = new Vector3(Random(-0.4f, 0.4f), Random(-0.3f, 0.3f), Random(-0.3f, 0.5f));
        }
    }

    private float Random(float from, float to) => from + ((to - from) * (float)_random.NextDouble());

    protected override void Prepare(Look look, float width, float height)
    {
        _aspect = width / Math.Max(1, height);
        double t = look.Time;
        float dt = double.IsNaN(_time) || t < _time - 0.5 ? 0 : (float)Math.Clamp(t - _time, 0, 0.05);
        _time = t;
        float energy = (look.Bass + look.Mid + look.High) / 3;

        // A beat bursts them: each drop thrown out from the middle of the mass.
        if (look.Beat > _lastBeat + 0.3f)
        {
            float burst = (0.6f + (2.4f * look.Bass)) * (0.5f + look.Beat);
            for (int i = 0; i < Drops; i++)
            {
                var from = _at[i] - _centre;
                var away = from.LengthSquared() > 1e-4f ? Vector3.Normalize(from) : Vector3.Normalize(new Vector3(Random(-1, 1), Random(-1, 1), Random(-1, 1)));
                _speed[i] += (away + new Vector3(Random(-0.4f, 0.4f), Random(-0.4f, 0.4f), Random(-0.4f, 0.4f))) * burst * Random(0.6f, 1.3f);
            }
            _gather = 0;
        }
        _lastBeat = look.Beat;
        // Coming together again after a burst, the slower the louder the music.
        _gather += dt * (0.5f - (0.35f * energy));
        _gather = Math.Clamp(_gather, 0, 1);

        // The mass's middle wanders about the room.
        float ft = (float)t;
        _centre = new Vector3(0.45f * Wide * MathF.Sin(ft * 0.21f), 0.35f * High * MathF.Sin((ft * 0.33f) + 1), 0.4f * MathF.Sin(ft * 0.17f));
        float pull = 1.2f + (5f * _gather);
        float wide = Wide;
        for (int step = 0; step < 4 && dt > 0; step++)
        {
            float h = dt / 4;
            for (int i = 0; i < Drops; i++)
            {
                var p = _at[i];
                var toward = _centre - p;
                // Together, a swirl about the middle, a little lift and fall: and the air holding them back.
                var swirl = new Vector3(-toward.Z, 0.3f * MathF.Sin((ft * 0.8f) + i), toward.X) * (0.6f + (1.4f * look.Mid));
                var force = (toward * pull) + swirl - (_speed[i] * (0.9f + (1.2f * _gather)));
                // Drops push one another apart where they would sink into each other.
                for (int j = 0; j < Drops; j++)
                {
                    if (j == i)
                        continue;
                    var d = p - _at[j];
                    float l = d.Length(), touch = (_size[i] + _size[j]) * 0.75f;
                    if (l < touch && l > 1e-4f)
                        force += d / l * (touch - l) * 6f;
                }
                _speed[i] += force * h;
                p += _speed[i] * h;
                // Off the walls, with a little of the speed lost.
                float r = _size[i];
                Bounce(ref p.X, ref _speed[i].X, -wide + r, wide - r);
                Bounce(ref p.Y, ref _speed[i].Y, -High + r, High - r);
                Bounce(ref p.Z, ref _speed[i].Z, Near + r, Back - r);
                _at[i] = p;
            }
        }
        for (int i = 0; i < Drops; i++)
        {
            float band = look.Bands[(int)_band[i]];
            _drops[(i * 4) + 0] = _at[i].X;
            _drops[(i * 4) + 1] = _at[i].Y;
            _drops[(i * 4) + 2] = _at[i].Z;
            _drops[(i * 4) + 3] = _size[i] * (0.85f + (0.35f * band));
        }
    }

    private static void Bounce(ref float at, ref float speed, float low, float high)
    {
        if (at < low)
        {
            at = low;
            speed = Math.Abs(speed) * 0.6f;
        }
        else if (at > high)
        {
            at = high;
            speed = -Math.Abs(speed) * 0.6f;
        }
    }

    protected override void AddInputs(GRContext gpu, SKRuntimeEffectUniforms uniforms, SKRuntimeEffectChildren children)
    {
        if (uniforms.Contains("drops"))
            uniforms["drops"] = _drops;
        if (uniforms.Contains("room"))
            uniforms["room"] = new[] { Wide, High, Back };
    }

    /// <summary>Without the graphics card: each drop a soft blue circle, nearer ones larger.</summary>
    protected override void Fallback(SKCanvas canvas, float width, float height, Look look)
    {
        canvas.DrawColor(new SKColor(0x04, 0x05, 0x08));
        using var paint = new SKPaint { IsAntialias = true };
        for (int i = 0; i < Drops; i++)
        {
            float depth = _drops[(i * 4) + 2] + 3;
            float scale = 1.9f / depth * height / 2;
            float x = (width / 2) + (_drops[i * 4] * scale), y = (height / 2) - (_drops[(i * 4) + 1] * scale), r = _drops[(i * 4) + 3] * scale;
            using var shade = SKShader.CreateRadialGradient(new SKPoint(x - (r * 0.3f), y - (r * 0.3f)), r * 1.3f,
                [new SKColor(0x9C, 0xD4, 0xFF), new SKColor(0x10, 0x4C, 0xB8), new SKColor(0x03, 0x10, 0x38)], [0, 0.35f, 1], SKShaderTileMode.Clamp);
            paint.Shader = shade;
            canvas.DrawCircle(x, y, r, paint);
        }
    }

    // Skia's shading language as SkiaSharp 2.88 knows it: no smoothstep or step, loops of a fixed length.
    private const string Source = """
        uniform float2 resolution;
        uniform float time;
        uniform float bass;
        uniform float high;
        uniform float beat;
        uniform float4 drops[16];
        uniform float3 room;

        float3 mirror(float3 i, float3 n) { return i - 2.0 * dot(n, i) * n; }

        // Two drops run together where they meet, as liquid does.
        float blend(float a, float b, float k) {
            float h = clamp(0.5 + 0.5 * (b - a) / k, 0.0, 1.0);
            return mix(b, a, h) - k * h * (1.0 - h);
        }

        float liquid(float3 p) {
            float d = 10.0;
            for (int i = 0; i < 16; i++) {
                d = blend(d, length(p - drops[i].xyz) - drops[i].w, 0.32);
            }
            return d;
        }

        // Where a ray from inside the room meets its walls; and the wall's own shade there.
        float wallAt(float3 ro, float3 rd) {
            float t = 100.0;
            if (rd.x > 0.0) { t = min(t, (room.x - ro.x) / rd.x); } else if (rd.x < 0.0) { t = min(t, (-room.x - ro.x) / rd.x); }
            if (rd.y > 0.0) { t = min(t, (room.y - ro.y) / rd.y); } else if (rd.y < 0.0) { t = min(t, (-room.y - ro.y) / rd.y); }
            if (rd.z > 0.0) { t = min(t, (room.z - ro.z) / rd.z); }
            return t;
        }

        float3 wallShade(float3 p) {
            // Pale near the opening, dark deep in the room; darker still where the drops shadow it.
            float deep = clamp((p.z + 3.0) / 4.5, 0.0, 1.0);
            float light = mix(0.78, 0.025, pow(deep, 0.55));
            float shadow = 0.0;
            for (int i = 0; i < 16; i++) {
                float3 d = p - drops[i].xyz;
                shadow += drops[i].w * drops[i].w / (dot(d, d) + 0.05);
            }
            light *= 1.0 - 0.55 * clamp(shadow * 0.5, 0.0, 1.0);
            // The corners a touch darker, as in a real box.
            float2 edge = abs(p.xy) / room.xy;
            light *= 0.75 + 0.25 * (1.0 - max(edge.x, edge.y) * max(edge.x, edge.y) * 0.4);
            return float3(light * 0.92, light * 0.95, light);
        }

        half4 main(float2 fragCoord) {
            float2 uv = (fragCoord - 0.5 * resolution) / (0.5 * resolution.y);
            uv.y = -uv.y;
            float3 ro = float3(0.0, 0.0, -3.0);
            float3 rd = normalize(float3(uv, 1.9));
            float far = wallAt(ro, rd);

            float t = 1.2;
            float hit = 0.0;
            for (int i = 0; i < 56; i++) {
                float d = liquid(ro + rd * t);
                if (d < 0.0015 || t > far) { break; }
                t += d * 0.9;
            }
            if (t < far) { hit = 1.0; }

            float3 col;
            if (hit > 0.5) {
                float3 p = ro + rd * t;
                float e = 0.003;
                float3 n = normalize(float3(
                    liquid(p + float3(e, 0.0, 0.0)) - liquid(p - float3(e, 0.0, 0.0)),
                    liquid(p + float3(0.0, e, 0.0)) - liquid(p - float3(0.0, e, 0.0)),
                    liquid(p + float3(0.0, 0.0, e)) - liquid(p - float3(0.0, 0.0, e))));
                float3 v = -rd;
                float3 key = normalize(float3(-0.5, 0.8, -0.6));
                float diffuse = max(dot(n, key), 0.0);
                float facing = max(dot(n, v), 0.0);
                float fresnel = 0.06 + 0.94 * pow(1.0 - facing, 4.0);
                float3 r = mirror(rd, n);
                float3 mirrored = wallShade(p + r * wallAt(p, r));
                float spec = pow(max(dot(mirror(-key, n), v), 0.0), 70.0);
                float spec2 = pow(max(dot(mirror(-normalize(float3(0.7, 0.3, -0.8)), n), v), 0.0), 30.0);
                float3 deep = float3(0.01, 0.07, 0.32);
                float3 glow = float3(0.05, 0.35, 0.95) * pow(1.0 - facing, 2.0) * (0.45 + 0.4 * high);
                col = deep * (0.25 + 0.9 * diffuse) + glow + mirrored * fresnel * 0.9 + float3(1.0) * (spec * (1.3 + beat) + spec2 * 0.35);
            } else {
                col = wallShade(ro + rd * far);
            }
            col = col / (1.0 + col * 0.25);
            return half4(half3(pow(col, float3(0.85))), 1.0);
        }
        """;
}
