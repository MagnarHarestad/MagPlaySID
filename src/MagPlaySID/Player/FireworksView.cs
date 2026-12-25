using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// The music as New Year's fireworks over a city by the water. Rockets climb from the water and wait
/// for the music: a beat bursts those that are high enough, throws a fountain of sparks up from the
/// water and sends the next ones off. The bass makes the bursts bigger, the middle sends more
/// rockets, the treble makes the sparks glitter; the city's windows are lit as high as the eight
/// bands are loud. Now and then a rocket writes the new year in the C64's own characters.
/// Drawn in passes: the sparks, each a streak of light where it has just been; their glow, blurred
/// twice; then one shader for the sky, the smoke lit by the bursts, the city and the water.
/// Without a graphics card there is the sky, the city and fewer sparks, with no glow or water.
/// </summary>
internal sealed class FireworksView : ShaderMeterView
{
    private static readonly SKRuntimeEffect? Night = Compile(NightSource);

    /// <summary>Drawn in <see cref="DrawSelf"/>, not by the base's one shader.</summary>
    protected override SKRuntimeEffect? Effect => null;

    /// <summary>Lengths are in the picture's heights: x from its middle, y up from its foot. The
    /// water's edge lies here.</summary>
    private const float Shore = 0.2f;

    private const int MostShells = 26, MostSparks = 260, MostRockets = 8, Lights = 8;

    protected override bool DrawSelf(SKCanvas canvas, GRContext? gpu, float width, float height, Look look)
    {
        Play(look, width / height);
        if (gpu is null || Night is null)
            Plain(canvas, width, height, look);
        else
            Glowing(canvas, gpu, width, height, look);
        return true;
    }

    // ---------------------------------------------------------------------------------------------
    // The show: what is sent up, and when it bursts.

    private enum Kind
    {
        Peony,
        Chrysanthemum,
        Willow,
        Palm,
        Ring,
        Heart,
        Crackle,
        Year,
        Fountain,
    }

    /// <summary>A burst: sparks thrown out from one place at one moment. Where each is later follows
    /// from its first speed, the air's drag and its weight, so nothing is moved step by step.</summary>
    private sealed class Shell
    {
        public Kind Kind;
        public bool Alive;
        public float Born, Life, X, Y, DriftX, DriftY, Drag, Weight, Trail, Width, Bright, Radius;
        public int Count, Seed;
        public (float R, float G, float B) First, Second;
        public readonly float[] Vx = new float[MostSparks], Vy = new float[MostSparks], Vz = new float[MostSparks];
        /// <summary>How long each spark lasts as a share of the shell's, and whether it has the second colour.</summary>
        public readonly float[] Lasts = new float[MostSparks];
        public readonly bool[] Other = new bool[MostSparks];
    }

    private struct Rocket
    {
        public bool Alive;
        public Kind Kind;
        public float Born, Climb, FromX, ToX, ToY, Size;
    }

    private readonly Shell[] _shells = Enumerable.Range(0, MostShells).Select(_ => new Shell()).ToArray();
    private readonly Rocket[] _rockets = new Rocket[MostRockets];
    private readonly Random _random = new();
    private double _last = double.NaN;
    private float _now, _ready, _lastBeat, _bassSlow, _highSlow, _energy, _nextYear = 6, _lastX;

    /// <summary>The year the coming or latest New Year's Eve leads into.</summary>
    private static int NewYear => DateTime.Now.AddMonths(6).Year;

    private float Between(float from, float to) => from + ((to - from) * (float)_random.NextDouble());

    private void Play(Look look, float aspect)
    {
        float step = double.IsNaN(_last) ? 0 : (float)Math.Clamp(look.Time - _last, 0, 0.1);
        _last = look.Time;
        _now += step;
        float k = 1 - MathF.Exp(-step / 0.25f);
        _bassSlow += (look.Bass - _bassSlow) * k;
        _highSlow += (look.High - _highSlow) * k;
        _energy += (((look.Bass + look.Mid + look.High) / 3) - _energy) * (1 - MathF.Exp(-step / 1.5f));
        bool beat = look.Beat > _lastBeat + 0.2f;
        _lastBeat = look.Beat;

        foreach (var shell in _shells)
            if (shell.Alive && _now - shell.Born > shell.Life)
                shell.Alive = false;
        if (step <= 0)
            return;

        // In a wide picture there is room for more at a time.
        float room = Math.Clamp(aspect / 1.8f, 0.6f, 2.2f);
        int up = 0;
        foreach (var rocket in _rockets)
            up += rocket.Alive ? 1 : 0;

        // Rockets go up steadily while there is music: more of them with the middle and the bass.
        if (_energy > 0.03f)
            _ready += step * room * (0.35f + (1.3f * look.Mid) + (0.6f * _bassSlow));
        if (_ready >= 1 && up < (int)(3 + (2 * room)))
        {
            _ready -= 1;
            Launch(aspect);
        }
        _ready = Math.Min(_ready, 2);

        if (beat)
        {
            // The two highest burst on the beat; two when it is loud.
            int bursts = look.Bass > 0.55f ? 3 : 2;
            for (int i = 0; i < _rockets.Length && bursts > 0; i++)
            {
                if (_rockets[i].Alive && (_now - _rockets[i].Born) / _rockets[i].Climb > 0.62f)
                {
                    Burst(ref _rockets[i], look);
                    bursts--;
                }
            }
            float side = Between(0.15f, 0.42f) * aspect;
            Fountain(-side, look);
            Fountain(side, look);
            if (up < 4)
                Launch(aspect);
        }
        for (int i = 0; i < _rockets.Length; i++)
            if (_rockets[i].Alive && _now - _rockets[i].Born > _rockets[i].Climb)
                Burst(ref _rockets[i], look);
    }

    private void Launch(float aspect)
    {
        int free = Array.FindIndex(_rockets, r => !r.Alive);
        if (free < 0)
            return;
        // As far from the last one as three tries give.
        float half = Math.Max(0.05f, (aspect / 2) - 0.2f), x = 0;
        for (int t = 0; t < 3; t++)
        {
            float tried = Between(-half, half);
            if (t == 0 || Math.Abs(tried - _lastX) > Math.Abs(x - _lastX))
                x = tried;
        }
        var kind = _random.NextDouble() switch
        {
            < 0.2 => Kind.Peony,
            < 0.42 => Kind.Chrysanthemum,
            < 0.58 => Kind.Willow,
            < 0.7 => Kind.Palm,
            < 0.82 => Kind.Ring,
            < 0.87 => Kind.Heart,
            _ => Kind.Crackle,
        };
        float y = Between(0.58f, 0.84f);
        if (_now >= _nextYear)
        {
            kind = Kind.Year;
            _nextYear = _now + 40;
            x = Between(-0.1f, 0.1f);
            y = 0.68f;
        }
        _lastX = x;
        _rockets[free] = new Rocket
        {
            Alive = true,
            Kind = kind,
            Born = _now,
            Climb = Between(1.1f, 1.7f),
            FromX = x + Between(-0.12f, 0.12f),
            ToX = x,
            ToY = y,
            Size = Math.Min(1, aspect),
        };
    }

    /// <summary>Where a rocket is, <paramref name="u"/> of its climb behind it: fast off the water,
    /// slowing toward the top.</summary>
    private static (float X, float Y) At(in Rocket r, float u)
    {
        float v = 1 - ((1 - u) * (1 - u));
        return (r.FromX + ((r.ToX - r.FromX) * v), Shore - 0.03f + ((r.ToY - Shore + 0.03f) * v));
    }

    private static readonly (float R, float G, float B)[] Colours =
    [
        (1f, 0.16f, 0.12f), (0.2f, 1f, 0.35f), (0.22f, 0.42f, 1f), (1f, 0.72f, 0.22f), (0.85f, 0.25f, 1f),
        (0.15f, 0.9f, 1f), (1f, 0.28f, 0.6f), (1f, 0.93f, 0.8f), (1f, 0.42f, 0.08f),
    ];

    private static readonly (float R, float G, float B) Gold = (1f, 0.66f, 0.25f);

    private Shell? Free()
    {
        Shell? oldest = null;
        foreach (var shell in _shells)
        {
            if (!shell.Alive)
                return shell;
            if (oldest is null || shell.Born < oldest.Born)
                oldest = shell;
        }
        return oldest;
    }

    private void Burst(ref Rocket rocket, Look look)
    {
        rocket.Alive = false;
        float u = Math.Min(1, (_now - rocket.Born) / rocket.Climb);
        var (x, y) = At(rocket, u);
        if (Free() is not { } s)
            return;
        s.Alive = true;
        s.Kind = rocket.Kind;
        s.Born = _now;
        s.X = x;
        s.Y = y;
        s.DriftX = 0;
        s.DriftY = 0.06f * (1 - u);
        s.Seed = _random.Next(1 << 20);
        int first = _random.Next(Colours.Length);
        s.First = Colours[first];
        s.Second = Colours[(first + 1 + _random.Next(Colours.Length - 1)) % Colours.Length];
        s.Radius = (0.19f + (0.13f * look.Bass) + Between(-0.02f, 0.03f)) * rocket.Size;
        (s.Life, s.Drag, s.Weight, s.Trail, s.Width, s.Bright, s.Count) = s.Kind switch
        {
            Kind.Peony => (2.1f, 2.5f, 0.075f, 0.24f, 1.25f, 1.35f, 220),
            Kind.Chrysanthemum => (2.5f, 2.1f, 0.085f, 0.5f, 1f, 1.25f, 190),
            Kind.Willow => (3.9f, 1.5f, 0.1f, 1.1f, 0.85f, 1.1f, 150),
            Kind.Palm => (2.8f, 1.6f, 0.13f, 0.75f, 2f, 1.2f, 30),
            Kind.Ring => (2.2f, 2.4f, 0.07f, 0.24f, 1.2f, 1.35f, 200),
            Kind.Heart => (2.6f, 2.6f, 0.05f, 0.16f, 1.4f, 1.3f, 110),
            Kind.Year => (4.6f, 3.4f, 0.02f, 0.05f, 2.9f, 1.3f, MostSparks),
            _ => (2.8f, 2.3f, 0.07f, 0.35f, 1f, 1.2f, 220),
        };
        if (s.Kind is Kind.Willow or Kind.Palm)
        {
            s.First = Gold;
            s.Radius *= 1.2f;
        }

        // How a ring lies, seen by us.
        float tilt = Between(0.25f, 1.1f), turn = Between(-0.6f, 0.6f);
        if (s.Kind == Kind.Year)
            Write(s, rocket.Size);
        for (int i = 0; i < s.Count && s.Kind != Kind.Year; i++)
        {
            // Evenly over a ball, each a little off.
            float z = 1 - (2 * (i + 0.5f) / s.Count), round = MathF.Sqrt(Math.Max(0, 1 - (z * z))), a = i * 2.39996f;
            float vx = round * MathF.Cos(a), vy = z, vz = round * MathF.Sin(a);
            float speed = Between(0.92f, 1.04f);
            s.Other[i] = false;
            switch (s.Kind)
            {
                case Kind.Peony or Kind.Crackle when i % 4 == 0:
                    // A smaller ball of the other colour inside.
                    speed *= 0.5f;
                    s.Other[i] = true;
                    break;
                case Kind.Willow:
                    speed *= Between(0.6f, 1f);
                    break;
                case Kind.Palm:
                    vy = Math.Abs(vy) * 0.8f;
                    break;
                case Kind.Ring when i % 5 < 3:
                {
                    float r = i * MathF.Tau / s.Count, cx = MathF.Cos(r), cy = MathF.Sin(r) * MathF.Sin(tilt);
                    vx = (cx * MathF.Cos(turn)) - (cy * MathF.Sin(turn));
                    vy = (cx * MathF.Sin(turn)) + (cy * MathF.Cos(turn));
                    vz = MathF.Sin(r) * MathF.Cos(tilt);
                    speed = Between(1.18f, 1.22f);
                    s.Other[i] = true;
                    break;
                }
                case Kind.Ring:
                    speed *= 0.6f;
                    break;
                case Kind.Heart:
                {
                    float r = i * MathF.Tau / s.Count, si = MathF.Sin(r);
                    vx = si * si * si;
                    vy = ((13 * MathF.Cos(r)) - (5 * MathF.Cos(2 * r)) - (2 * MathF.Cos(3 * r)) - MathF.Cos(4 * r)) / 16;
                    vz = 0;
                    speed = 0.85f;
                    s.First = (1f, 0.12f, 0.3f);
                    break;
                }
            }
            speed *= s.Radius * s.Drag;
            s.Vx[i] = vx * speed;
            s.Vy[i] = vy * speed;
            s.Vz[i] = vz * speed;
            s.Lasts[i] = Between(0.72f, 1f);
        }
    }

    /// <summary>The year, a spark for each point of its characters: they fly out from the burst to
    /// their places and hang there.</summary>
    private void Write(Shell s, float size)
    {
        string year = NewYear.ToString(System.Globalization.CultureInfo.InvariantCulture);
        float dot = 0.026f * size;
        s.First = Gold;
        s.Second = (1f, 0.9f, 0.7f);
        int n = 0;
        for (int c = 0; c < year.Length; c++)
        {
            var rows = C64Glyphs.Rows(year[c], false);
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8 && n < MostSparks; x++)
                {
                    if ((rows[y] & (0x80 >> x)) == 0)
                        continue;
                    s.Vx[n] = ((c * 8) + x + 0.5f - (year.Length * 4)) * dot * s.Drag;
                    s.Vy[n] = (3.5f - y) * dot * 1.15f * s.Drag;
                    s.Vz[n] = 0;
                    s.Other[n] = (x + y) % 2 == 0;
                    s.Lasts[n++] = Between(0.8f, 1f);
                }
            }
        }
        s.Count = n;
        s.Radius = 0.3f;
    }

    /// <summary>A fan of golden sparks up from the water.</summary>
    private void Fountain(float x, Look look)
    {
        if (Free() is not { } s)
            return;
        s.Alive = true;
        s.Kind = Kind.Fountain;
        s.Born = _now;
        s.X = x;
        s.Y = Shore - 0.02f;
        s.DriftX = s.DriftY = 0;
        s.Seed = _random.Next(1 << 20);
        s.First = Gold;
        s.Second = Colours[_random.Next(Colours.Length)];
        s.Radius = 0.14f + (0.14f * look.Bass);
        (s.Life, s.Drag, s.Weight, s.Trail, s.Width, s.Bright, s.Count) = (1.35f, 1.3f, 0.42f, 0.2f, 0.85f, 1f, 80);
        for (int i = 0; i < s.Count; i++)
        {
            float a = Between(-0.32f, 0.32f), speed = Between(0.45f, 1.25f) * s.Radius * 3.4f;
            s.Vx[i] = MathF.Sin(a) * speed;
            s.Vy[i] = MathF.Cos(a) * speed;
            s.Vz[i] = 0;
            s.Other[i] = i % 3 == 0;
            s.Lasts[i] = Between(0.55f, 1f);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // The sparks as streaks of light.

    private readonly LightStreaks _streaks = new();

    private static float Hash(int n) => LightStreaks.Hash(n);

    private static SKColor Light(float r, float g, float b, float bright) =>
        new((byte)Math.Clamp(r * bright * 255, 0, 255), (byte)Math.Clamp(g * bright * 255, 0, 255), (byte)Math.Clamp(b * bright * 255, 0, 255));

    /// <summary>All the streaks of this moment, for a picture this large; every
    /// <paramref name="every"/>th spark.</summary>
    private void Streaks(float width, float height, int every)
    {
        _streaks.Clear();
        const int inner = LightStreaks.Points;
        Span<SKPoint> at = stackalloc SKPoint[inner];
        Span<SKColor> colours = stackalloc SKColor[inner];
        Span<float> outward = stackalloc float[inner], down = stackalloc float[inner], ages = stackalloc float[inner];
        // Without their glow, in software, they are wider.
        float thin = Math.Max(every > 1 ? 2.6f : 1.5f, height * 0.0042f);
        int flicker = (int)(_now * 26);

        foreach (var s in _shells)
        {
            if (!s.Alive)
                continue;
            float age = _now - s.Born;
            for (int k = 0; k < inner; k++)
            {
                float t = ages[k] = Math.Max(0, age - (s.Trail * k / (inner - 1)));
                outward[k] = (1 - MathF.Exp(-s.Drag * t)) / s.Drag;
                down[k] = s.Weight / s.Drag * (t - outward[k]) * 2.2f;
            }
            bool glitters = s.Kind is Kind.Willow or Kind.Crackle or Kind.Year;
            for (int i = 0; i < s.Count; i += every)
            {
                float u = age / (s.Life * s.Lasts[i]);
                if (u >= 1)
                    continue;
                var c = s.Other[i] ? s.Second : s.First;
                float bright = s.Bright * (1 - (u * u)) * MathF.Min(1, (1 - u) * 2.5f);
                // Close together at first, many add up: each is fainter until they have spread.
                bright *= Math.Min(1, 0.12f + (age * 3.2f));
                // White-hot at first; the year and the crackling ones sparkle at the end.
                float hot = MathF.Exp(-age * 9);
                float spark = Hash((s.Seed + (i * 131)) ^ (flicker * 7919));
                if (glitters)
                    bright *= 1 - ((0.35f + (0.5f * _highSlow)) * spark);
                if (s.Kind == Kind.Crackle && u > 0.5f)
                {
                    bright = spark > 0.72f ? 1.5f * (1.2f - u) : bright * 0.25f;
                    hot = spark > 0.72f ? 1 : 0;
                }
                for (int k = 0; k < inner; k++)
                {
                    float along = (float)k / (inner - 1), z = s.Vz[i] * outward[k];
                    float near = 1 / (1 + (z * 0.7f));
                    float x = s.X + (s.DriftX * outward[k]) + (s.Vx[i] * outward[k] * near);
                    float y = s.Y + (s.DriftY * outward[k]) + (s.Vy[i] * outward[k] * near) - down[k];
                    at[k] = new SKPoint((width / 2) + (x * height), height - (y * height));
                    float fade = bright * (1 - along) * (1 - (0.5f * along));
                    if (s.Trail > 0.3f && k > 0)
                        fade *= 0.45f + (0.9f * Hash((s.Seed + (i * 17) + k) ^ (flicker * 104729)));
                    // The tail cools to embers.
                    float cool = along * 0.75f;
                    float r = c.R + ((Gold.R - c.R) * cool), g = c.G + (((Gold.G * 0.75f) - c.G) * cool), b = c.B + (((Gold.B * 0.4f) - c.B) * cool);
                    if (s.Y < 0.3f && y < Shore - 0.03f)
                        fade = 0;
                    colours[k] = Light(r + ((1 - r) * hot), g + ((1 - g) * hot), b + ((1 - b) * hot), fade * near);
                }
                _streaks.Add(at, colours, thin * s.Width * (1 + (0.6f * hot)));
            }
        }

        // The rockets on their way up: three flickering golden tails each.
        foreach (var r in _rockets)
        {
            if (!r.Alive)
                continue;
            float u = Math.Min(1, (_now - r.Born) / r.Climb);
            for (int tail = 0; tail < 3; tail++)
            {
                for (int k = 0; k < inner; k++)
                {
                    float back = k * (0.018f + (0.014f * tail));
                    var (x, y) = At(r, Math.Max(0, u - back));
                    float shake = (Hash((k * 31) + (tail * 7) + (flicker * 53)) - 0.5f) * 0.012f * k / inner;
                    at[k] = new SKPoint((width / 2) + ((x + shake) * height), height - ((y - (0.004f * k)) * height));
                    float fade = (1 - ((float)k / inner)) * (0.4f + (0.6f * Hash((k * 97) + (tail * 13) + (flicker * 71)))) * (1.1f - (0.6f * u));
                    colours[k] = Light(1, 0.72f - (0.05f * k), 0.38f - (0.05f * k), fade);
                }
                _streaks.Add(at, colours, thin * (tail == 0 ? 1.1f : 0.6f));
            }
        }
    }

    // ---------------------------------------------------------------------------------------------
    // With the graphics card: the sparks, their glow, then the night around them.

    private GRContext? _gpu;
    private int _w, _h;
    private SKSurface? _sparks, _half, _near, _far, _out;

    private bool Surfaces(GRContext gpu, int w, int h)
    {
        if (_gpu != gpu || _w != w || _h != h || _out is null)
        {
            foreach (var old in new[] { _sparks, _half, _near, _far, _out })
                old?.Dispose();
            _gpu = gpu;
            _w = w;
            _h = h;
            SKSurface? Make(int part) => SKSurface.Create(gpu, false,
                new SKImageInfo(Math.Max(1, (w + part - 1) / part), Math.Max(1, (h + part - 1) / part), SKColorType.Rgba8888, SKAlphaType.Premul));
            _sparks = Make(1);
            _half = Make(2);
            _near = Make(4);
            _far = Make(16);
            _out = Make(1);
        }
        return _sparks is not null && _half is not null && _near is not null && _far is not null && _out is not null;
    }

    private readonly float[] _lightAt = new float[Lights * 4], _lightColour = new float[Lights * 4];

    /// <summary>The brightest bursts as lights on the smoke and the city: where, and their colour now.</summary>
    private void Shine()
    {
        Array.Clear(_lightAt);
        Array.Clear(_lightColour);
        for (int n = 0; n < Lights; n++)
            _lightAt[(n * 4) + 2] = 1;
        Span<float> strength = stackalloc float[Lights];
        foreach (var s in _shells)
        {
            if (!s.Alive)
                continue;
            float age = _now - s.Born, u = age / s.Life;
            float power = ((2.4f * MathF.Exp(-age * 7)) + (1.1f * (1 - u) * (1 - u))) * (s.Kind == Kind.Fountain ? 0.35f : 1);
            int least = 0;
            for (int n = 1; n < Lights; n++)
                if (strength[n] < strength[least])
                    least = n;
            if (power <= strength[least])
                continue;
            strength[least] = power;
            float grown = (1 - MathF.Exp(-s.Drag * age)) * s.Radius, hot = MathF.Exp(-age * 6);
            int o = least * 4;
            _lightAt[o] = s.X;
            _lightAt[o + 1] = s.Y - (s.Weight / s.Drag * age);
            _lightAt[o + 2] = 0.05f + (0.6f * grown);
            _lightColour[o] = power * (s.First.R + ((1 - s.First.R) * hot));
            _lightColour[o + 1] = power * (s.First.G + ((0.9f - s.First.G) * hot));
            _lightColour[o + 2] = power * (s.First.B + ((0.8f - s.First.B) * hot));
            // How much smoke hangs there: more as it burns out.
            _lightColour[o + 3] = Math.Min(1, age * 1.5f);
        }
    }

    private void Glowing(SKCanvas canvas, GRContext gpu, float width, float height, Look look)
    {
        float scale = Math.Max(0.5f, canvas.TotalMatrix.ScaleX);
        // Above a full HD screen's pixels, half of them each way, stretched.
        float detail = width * height * scale * scale > 1920 * 1080 * 1.1 ? 0.5f : 1;
        int w = Math.Max(1, (int)(width * scale * detail)), h = Math.Max(1, (int)(height * scale * detail));
        if (!Surfaces(gpu, w, h))
            return;
        Streaks(w, h, 1);
        _sparks!.Canvas.Clear(SKColors.Black);
        _streaks.Draw(_sparks.Canvas);
        Shrink(_sparks, _half!, 0.5f, 0);
        Shrink(_half!, _near!, 0.5f, Math.Max(1f, h * 0.0022f));
        Shrink(_near!, _far!, 0.25f, Math.Max(1f, h * 0.0035f));
        Shine();

        using var sparksNow = _sparks.Snapshot();
        using var nearNow = _near!.Snapshot();
        using var farNow = _far!.Snapshot();
        using var sparks = sparksNow.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        using var near = nearNow.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        using var far = farNow.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        var uniforms = new SKRuntimeEffectUniforms(Night!)
        {
            ["resolution"] = new[] { (float)w, h },
            ["time"] = _now,
            ["shore"] = Shore,
            // A window at least three pixels high, or a low picture's city would be noise.
            ["pane"] = Math.Max(0.0078f, 3.2f / h),
            ["bands"] = look.Bands,
            ["lightAt"] = _lightAt,
            ["lightColour"] = _lightColour,
        };
        var children = new SKRuntimeEffectChildren(Night!) { ["sparks"] = sparks, ["near"] = near, ["far"] = far };
        using (var shader = Night!.ToShader(true, uniforms, children))
        using (var paint = new SKPaint { Shader = shader, BlendMode = SKBlendMode.Src, FilterQuality = SKFilterQuality.Low })
        {
            _out!.Canvas.ResetMatrix();
            _out.Canvas.DrawRect(0, 0, w, h, paint);
        }
        using var final = _out.Snapshot();
        using var stretch = new SKPaint { FilterQuality = SKFilterQuality.Low };
        canvas.DrawImage(final, new SKRect(0, 0, w, h), new SKRect(0, 0, width, height), stretch);
    }

    // ---------------------------------------------------------------------------------------------
    // Without the graphics card.

    private void Plain(SKCanvas canvas, float width, float height, Look look)
    {
        using (var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, height),
                   [new SKColor(0x02, 0x03, 0x0C), new SKColor(0x12, 0x10, 0x2A), new SKColor(0x05, 0x07, 0x12)], [0f, 0.83f, 1f], SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { Shader = sky })
            canvas.DrawRect(0, 0, width, height, paint);
        float ground = height * (1 - Shore), wide = height * 0.09f;
        using (var wall = new SKPaint { Color = new SKColor(0x05, 0x06, 0x10) })
        using (var lit = new SKPaint { Color = new SKColor(0xFF, 0xC0, 0x70, 0x90) })
        {
            int count = (int)(width / wide) + 1;
            for (int n = 0; n < count; n++)
            {
                float tall = height * (0.05f + (0.13f * Hash(n * 77))), level = look.Bands[n * 8 / count];
                canvas.DrawRect(n * wide, ground - tall, wide - 1, tall, wall);
                for (float y = 4; y < tall * level; y += 5)
                    canvas.DrawRect((n * wide) + 3, ground - y, wide - 7, 1.5f, lit);
            }
        }
        Streaks(width, height, 2);
        _streaks.Draw(canvas);
    }

    // ---------------------------------------------------------------------------------------------
    // Skia's shading language as SkiaSharp 2.88 knows it: no smoothstep or step, children read with
    // sample(child, p), loops of a fixed length.
    private const string NightSource = """
        uniform shader sparks;
        uniform shader near;
        uniform shader far;
        uniform float2 resolution;
        uniform float time;
        uniform float shore;
        uniform float pane;
        uniform float bands[8];
        // A burst's place and size; its colour, and how much smoke hangs there.
        uniform float4 lightAt[8];
        uniform float4 lightColour[8];

        float hash(float2 p) {
            p = fract(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return fract(p.x * p.y);
        }

        float noise(float2 p) {
            float2 i = floor(p);
            float2 f = fract(p);
            float2 u = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + float2(1.0, 0.0)), u.x),
                       mix(hash(i + float2(0.0, 1.0)), hash(i + float2(1.0, 1.0)), u.x), u.y);
        }

        float clouds(float2 p) {
            float sum = 0.0;
            float a = 0.5;
            for (int i = 0; i < 4; i++) {
                sum += a * noise(p);
                p = float2(p.x * 1.6 - p.y * 1.2, p.x * 1.2 + p.y * 1.6) + 3.7;
                a *= 0.5;
            }
            return sum;
        }

        float ease(float a, float b, float x) {
            float k = clamp((x - a) / (b - a), 0.0, 1.0);
            return k * k * (3.0 - 2.0 * k);
        }

        // How loud the music is at u, 0 the bass at the left, 1 the treble at the right.
        float level(float u) {
            float at = clamp(u, 0.0, 1.0) * 7.0;
            float sum = 0.0;
            for (int i = 0; i < 8; i++) {
                sum += bands[i] * max(0.0, 1.0 - abs(at - float(i)));
            }
            return sum;
        }

        // One row of the city's buildings: the colour, and in w whether there is a building.
        float4 city(float2 p, float wide, float tall, float seed, float across, float3 lit) {
            float n = floor(p.x / wide);
            float h1 = hash(float2(n, seed));
            float h2 = hash(float2(n, seed + 7.0));
            float inside = fract(p.x / wide);
            float top = tall * (0.3 + 0.7 * h1 * h1);
            // Set back near the top, some with a mast.
            float back = 0.1 + 0.16 * h2;
            float high = top;
            if (inside < back || inside > 1.0 - back) {
                high = top * (0.62 + 0.3 * h2);
            }
            float y = p.y - shore;
            if (h2 > 0.7 && abs(inside - 0.5) * wide < 0.0016 && y < top + 0.045 * h2 + 0.01) {
                high = 1.0;
            }
            if (y > high || inside < 0.03) {
                return float4(0.0);
            }
            float3 c = float3(0.012, 0.013, 0.03) + lit * (0.1 + 0.5 * exp(-(high - y) * 60.0));
            // Its windows: lit from the street up as loud as the music is there, a few always.
            float2 cell = float2(p.x / (pane * 0.8), y / pane);
            float2 in2 = fract(cell);
            float2 id = floor(cell);
            if (in2.x > 0.28 && in2.y > 0.36 && y < high - pane * 0.6 && high < 0.9) {
                float r = hash(id + seed * 13.0);
                float loud = level(across);
                float on = r > 0.35 && (id.y + 0.5) * pane < top * loud * 1.15 ? 1.0 : 0.0;
                on = max(on * (0.55 + 0.45 * r), r > 0.93 ? 0.5 : 0.0);
                float3 warm = mix(float3(1.0, 0.62, 0.25), float3(1.0, 0.3, 0.55), ease(0.35, 1.0, y / top));
                warm = mix(warm, float3(0.35, 0.75, 1.0), h2 > 0.55 ? 0.7 : 0.0);
                c += warm * on * (0.35 + 0.65 * hash(id.yx + 3.1));
            }
            return float4(c, 1.0);
        }

        half4 main(float2 at) {
            float2 p = float2(at.x - 0.5 * resolution.x, resolution.y - at.y) / resolution.y;
            float aspect = resolution.x / resolution.y;
            float2 q = p;
            // The water shows the sky again, pressed together, shaken by its waves.
            float wet = p.y < shore ? 1.0 : 0.0;
            float deep = clamp((shore - p.y) / shore, 0.0, 1.0);
            float wave = 0.0;
            if (wet > 0.5) {
                float away = 1.0 / (deep + 0.07);
                float2 s = float2(p.x * away * 2.2, away * 9.0);
                wave = noise(s * float2(1.0, 1.0) + float2(time * 0.35, time * 1.1)) + 0.5 * noise(s * float2(2.6, 2.1) - float2(time * 0.5, -time * 1.7)) - 0.75;
                q.y = shore + (shore - p.y) * 4.2 + wave * 0.1 * (0.15 + deep);
                q.x += wave * 0.035 * (0.1 + deep);
            }

            // The night, a little violet low down, with stars.
            float3 col = mix(float3(0.045, 0.03, 0.085), float3(0.002, 0.004, 0.02), ease(shore, 0.95, q.y));
            float2 grid = q * 130.0;
            float star = hash(floor(grid));
            float spot = max(0.0, 1.0 - length(fract(grid) - 0.5) * 3.2);
            col += (star > 0.985 ? 1.0 : 0.0) * spot * spot * (0.4 + 0.3 * sin(time * 2.0 + star * 400.0)) * (1.0 - wet);

            // The bursts light the sky, and the smoke they leave drifting.
            float2 drift = float2(time * 0.035, time * 0.012);
            float smoke = clouds(q * 5.0 - drift * 5.0);
            float3 lit = float3(0.0);
            float3 low = float3(0.0);
            for (int i = 0; i < 8; i++) {
                float2 d = q - lightAt[i].xy;
                float r2 = dot(d, d) / (lightAt[i].z * lightAt[i].z);
                float hang = ease(0.36, 0.68, smoke) * lightColour[i].w;
                lit += lightColour[i].rgb * (0.085 / (0.35 + r2) + 0.5 * hang * exp(-r2 * 0.6));
                low += lightColour[i].rgb * exp(-abs(d.x) * 2.2);
            }
            col += lit;

            // Two rows of city, the further one hazier.
            float across = q.x / aspect + 0.5;
            float4 back = city(q + float2(3.13, 0.0), 0.066, 0.27, 3.0, across, low * 0.06);
            col = mix(col, back.rgb * 0.4 + float3(0.022, 0.017, 0.05) + low * 0.018, back.w);
            float4 front = city(q + float2(7.77, 0.0), 0.094, 0.19, 11.0, across, low * 0.06);
            col = mix(col, front.rgb, front.w);
            col += (float3(0.35, 0.16, 0.12) * 0.12 + low * 0.05) * exp(-abs(q.y - shore) * 16.0);

            // The sparks and their glow; in the water only the glow.
            float2 px = float2(q.x * resolution.y + 0.5 * resolution.x, resolution.y - q.y * resolution.y);
            float3 close = sample(near, px * 0.25).rgb;
            float3 wide = sample(far, px * 0.0625).rgb;
            if (wet > 0.5) {
                col = col * 0.8 + close * 1.9 + wide * 2.2;
                // Darker toward us, the waves' crests catching the light.
                col *= mix(1.0, 0.72, deep);
                col += (low * 0.12 + wide * 0.6) * ease(0.0, 0.6, wave);
                col += float3(0.004, 0.008, 0.02);
                col *= 0.75 + 0.25 * ease(0.0, 0.03, deep);
            } else {
                col += sample(sparks, px).rgb * 1.9 + close * 1.5 + wide * 1.5;
            }

            // Bright light rolls off softly; a grain finer than one step hides the steps in the dark.
            col = 1.0 - exp(-col * 1.35);
            col *= 1.0 - 0.25 * dot(p - float2(0.0, 0.5), p - float2(0.0, 0.5)) / (0.25 + 0.25 * aspect * aspect);
            col += (hash(at * 0.137 + fract(time)) - 0.5) / 200.0;
            return half4(half3(clamp(col, 0.0, 1.0)), 1.0);
        }
        """;
}
