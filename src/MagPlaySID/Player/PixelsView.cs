using System.Numerics;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// Liquid particles: clear water thrown about over a dark, misty sea, slowed down as a film of a
/// splash is. Thousands of particles make the water: each pushes away those it crowds and pulls at
/// those near it, so a stream holds together as a ribbon, breaks into drops and falls back in.
/// The music moves it: a beat throws up a crown of water with a flash and a ring running out over the
/// sea; the middle of the sound whips a ribbon of water through the air; a held bass winds the water
/// into a spinning spiral. The particles move here, on the processor; the graphics card draws them as
/// water - the scene behind seen bent through it, the sky in its edges, glints and sparkle - and
/// their reflection in the sea. Without a graphics card they are drawn as soft points of light.
/// </summary>
internal sealed class PixelsView : ShaderMeterView
{
    private static readonly SKRuntimeEffect? Sky = Compile(SkySource), Water = Compile(WaterSource);

    /// <summary>Drawn in <see cref="DrawSelf"/>, not by the base's one shader.</summary>
    protected override SKRuntimeEffect? Effect => null;

    private const int Most = 13000;
    private const float Reach = 0.14f, Spacing = 0.07f, Gravity = 4.6f;
    /// <summary>The most the crowding pushes a particle, as an acceleration, m/s².</summary>
    private const float MaxPushing = 25f;
    private const float RestDensity = 4f, Stiffness = 0.012f, NearStiffness = 0.05f;

    private readonly Vector3[] _p = new Vector3[Most], _v = new Vector3[Most], _was = new Vector3[Most], _push = new Vector3[Most];
    private readonly float[] _age = new float[Most], _life = new float[Most], _density = new float[Most];
    private readonly bool[] _alive = new bool[Most];
    private readonly int[] _live = new int[Most];
    private int _liveCount, _next;
    private readonly Random _random = new(3);

    // The music, slowed: what the water does.
    private double _time = double.NaN;
    private float _now, _bassSlow, _midSlow, _energy, _lastBeat;
    private float _whip, _spiral, _phaseLeft;
    private int _phase;
    private float _flash;
    private Vector3 _flashAt;
    private readonly List<Ring> _rings = [];

    private sealed class Ring
    {
        public Vector3 At;
        public float Age, Life, Speed, Strength;
    }

    private float Random(float from, float to) => from + ((to - from) * (float)_random.NextDouble());

    protected override bool DrawSelf(SKCanvas canvas, GRContext? gpu, float width, float height, Look look)
    {
        int most = gpu is null ? 3000 : Most;
        _mesh.ByCard = gpu is not null;
        Move(look, most);
        if (gpu is null || Sky is null || Water is null)
        {
            Plain(canvas, width, height);
            return true;
        }
        Glass(canvas, gpu, width, height, look);
        return true;
    }

    // ---------------------------------------------------------------------------------------------
    // The water moving.

    /// <summary>The water runs slowed, as a film of a splash is.</summary>
    private const float Slow = 0.55f;

    private void Move(Look look, int most)
    {
        double t = look.Time;
        float dt = double.IsNaN(_time) || t < _time - 0.5 ? 0 : (float)Math.Clamp(t - _time, 0, 0.05);
        _time = t;
        _now = (float)(t % 10000);
        float k = 1 - MathF.Exp(-dt / 1.5f);
        _bassSlow += (look.Bass - _bassSlow) * k;
        _midSlow += (look.Mid - _midSlow) * k;
        _energy += (((look.Bass + look.Mid + look.High) / 3) - _energy) * k;

        // What the water is doing, changed every so often: a whip, a spiral, or both.
        _phaseLeft -= dt;
        if (_phaseLeft <= 0)
        {
            _phase = _random.Next(3);
            _phaseLeft = Random(9, 16);
        }
        float whipWanted = _phase != 1 ? Math.Clamp((look.Mid * 1.5f) - 0.05f, 0.45f, 1) : 0;
        float spiralWanted = _phase != 0 ? Math.Clamp((_bassSlow * 2f) - 0.1f, 0.3f, 1) : 0;
        _whip += (whipWanted - _whip) * (1 - MathF.Exp(-dt / 0.8f));
        _spiral += (spiralWanted - _spiral) * (1 - MathF.Exp(-dt / 2.5f));

        if (look.Beat > _lastBeat + 0.3f && _bursts.Count == 0)
            Splash(0.7f + (0.5f * look.Bass));
        _lastBeat = look.Beat;
        _flash *= MathF.Exp(-dt / 0.3f);
        for (int i = _rings.Count - 1; i >= 0; i--)
        {
            _rings[i].Age += dt;
            if (_rings[i].Age >= _rings[i].Life)
                _rings.RemoveAt(i);
        }
        if (dt <= 0)
            return;

        float sim = dt * Slow;
        Emit(sim, most);
        int steps = Math.Clamp((int)MathF.Ceiling(sim * 90), 1, 4);
        float h = sim / steps;
        for (int s = 0; s < steps; s++)
            Step(h);
    }

    private void Spawn(Vector3 at, Vector3 speed, float life, byte kind, int most)
    {
        // The oldest place again when all are in use.
        int i = _next;
        _next = (_next + 1) % most;
        _p[i] = at;
        _v[i] = speed;
        _age[i] = 0;
        _life[i] = life;
        _kind[i] = kind;
        _alive[i] = true;
    }

    private const byte Thrown = 0, Whipped = 1, Spun = 2;

    private sealed class Burst
    {
        public Vector3 At;
        public float Age, Strength, Turn;
        public float[] Lobes = new float[4];
    }

    private readonly List<Burst> _bursts = [];

    /// <summary>A beat: a crown of water thrown up and out - thrown over a third of a second, so it
    /// is one sheet - with a flash in its middle and a ring running out over the sea.</summary>
    private void Splash(float strength)
    {
        var burst = new Burst { At = new Vector3(Random(-0.9f, 0.9f), 0, Random(-0.3f, 0.6f)), Strength = strength, Turn = Random(0, MathF.Tau) };
        for (int i = 0; i < burst.Lobes.Length; i++)
            burst.Lobes[i] = Random(0, MathF.Tau);
        _bursts.Add(burst);
        _flash = Math.Min(1.3f, _flash + 0.6f + (0.4f * strength));
        _flashAt = burst.At + new Vector3(0, 0.22f, 0);
        _rings.Add(new Ring { At = burst.At, Life = 2.2f, Speed = 1.1f + (0.5f * strength), Strength = 0.6f + (0.4f * strength) });
    }

    private const float Throwing = 0.3f;

    private Vector3 WhipAt(float t) => new(
        1.1f * MathF.Sin(t * 0.9f),
        0.75f + (0.4f * MathF.Sin((t * 1.7f) + 0.5f)),
        0.6f * MathF.Sin((t * 1.1f) + 1.3f));

    private float _whipClock, _spinClock;

    /// <summary>The crowns being thrown, the ribbon of water whipped through the air, and the water
    /// running into the spiral.</summary>
    private void Emit(float dt, int most)
    {
        for (int b = _bursts.Count - 1; b >= 0; b--)
        {
            var burst = _bursts[b];
            float from = burst.Age / Throwing;
            burst.Age += dt;
            if (burst.Age >= Throwing)
                _bursts.RemoveAt(b);
            float to = Math.Min(1, burst.Age / Throwing);
            // Rings of water round the crown, each a little later, slower and further out.
            int rings = Math.Max(1, (int)((to - from) * 14 * burst.Strength));
            for (int ring = 0; ring < rings; ring++)
            {
                float f = from + ((to - from) * (ring + 0.5f) / rings);
                int round = (int)(150 + (60 * burst.Strength));
                for (int n = 0; n < round; n++)
                {
                    float a = (n + Random(-0.3f, 0.3f)) * MathF.Tau / round;
                    // Fingers of the crown: the throw stronger in some directions, the same for each ring.
                    float lobe = 0.55f + (0.25f * MathF.Sin((a * 5) + burst.Lobes[0])) + (0.15f * MathF.Sin((a * 9) + burst.Lobes[1])) + (0.1f * MathF.Sin((a * 3) + burst.Lobes[2]));
                    var dir = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
                    float radius = 0.12f + (0.2f * f);
                    float up = (2.6f - (1.2f * f)) * lobe * burst.Strength;
                    float out1 = (0.5f + (0.9f * f)) * (0.6f + (0.6f * lobe)) * burst.Strength;
                    Spawn(burst.At + (dir * radius) + new Vector3(0, 0.02f, 0), (dir * out1) + new Vector3(0, up, 0) + (Jitter() * 0.02f), Random(1.2f, 1.6f), Thrown, most);
                }
                // The column in its middle, early on.
                if (f < 0.5f)
                {
                    for (int n = 0; n < 10; n++)
                    {
                        var spread = Jitter() * 0.05f;
                        Spawn(burst.At + new Vector3(spread.X, 0.02f, spread.Z), new Vector3(spread.X * 3, (3.2f - (2f * f)) * burst.Strength, spread.Z * 3), Random(1.4f, 2), Thrown, most);
                    }
                }
            }
        }

        _whipClock += dt * (1.5f + (2f * _midSlow));
        if (_whip > 0.02f)
        {
            // Lanes side by side across the ribbon, so it is a band of water, not a thread.
            var at = WhipAt(_whipClock);
            var ahead = (WhipAt(_whipClock + 0.01f) - at) / 0.01f * (1.5f + (2f * _midSlow));
            var side = Vector3.Normalize(Vector3.Cross(ahead + new Vector3(0, 0.01f, 0), Vector3.UnitY));
            float count = dt * 3800 * _whip;
            for (int n = 0; n < (int)count + (_random.NextDouble() < count % 1 ? 1 : 0); n++)
            {
                float across = Random(-1, 1);
                var place = at + (side * across * 0.07f * _whip) + (Jitter() * 0.01f);
                Spawn(place, (ahead * 0.06f) + (side * across * 0.05f) + (Jitter() * 0.02f), Random(1.7f, 2.1f), Whipped, most);
            }
        }

        _spinClock += dt * 1.6f;
        if (_spiral > 0.02f)
        {
            // Along three arms, turning, so the water runs in as a spiral.
            float count = dt * 2000 * _spiral;
            for (int n = 0; n < (int)count + (_random.NextDouble() < count % 1 ? 1 : 0); n++)
            {
                int arm = _random.Next(3);
                float a = _spinClock + (arm * MathF.Tau / 3) + Random(-0.08f, 0.08f);
                var dir = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
                Spawn((dir * Random(1.05f, 1.2f)) + new Vector3(0, SpinHeight + Random(-0.02f, 0.02f), 0), Vector3.Zero, Random(2.2f, 3.2f), Spun, most);
            }
        }
    }

    private const float SpinHeight = 0.35f;

    private Vector3 Jitter() => new(Random(-1, 1), Random(-1, 1), Random(-1, 1));

    // A grid of cells as large as a particle reaches, kept as one sorted list, to find neighbours. Cells above one
    // another in z follow each other in it, so the three to look through in a column are one stretch of the list.
    private const int Table = 16384;
    private readonly int[] _cellStart = new int[Table + 1], _cellFill = new int[Table], _cellOf = new int[Most], _sorted = new int[Most];
    private readonly byte[] _kind = new byte[Most];
    private readonly int[] _solved = new int[Most];

    /// <summary>The water the solver moves, in the order of the cells: where it is, and how it is pressed.</summary>
    private readonly float[] _x = new float[Most], _y = new float[Most], _z = new float[Most], _pressed = new float[Most], _nearPressed = new float[Most];

    private const int Parts = 8;
    private readonly Neighbours[] _neighbours = [.. Enumerable.Range(0, Parts).Select(_ => new Neighbours())];

    private static int Cell(int x, int y, int z) => ((x * 113) + (y * 5003) + z) & (Table - 1);

    /// <summary>What is in a particle's cell and the 26 about it, side by side to be gone through many at a time.
    /// The next particle is most often in the same cell, and has the same neighbours.</summary>
    private sealed class Neighbours
    {
        public float[] X = new float[256], Y = new float[256], Z = new float[256], Pressed = new float[256], NearPressed = new float[256];
        public int Count;
        private int _cx = int.MinValue, _cy, _cz;

        public void Forget() => _cx = int.MinValue;

        /// <param name="pressed">Whether how they are pressed is needed too.</param>
        public void Find(PixelsView water, float x, float y, float z, bool pressed)
        {
            int cx = (int)MathF.Floor(x / Reach), cy = (int)MathF.Floor(y / Reach), cz = (int)MathF.Floor(z / Reach);
            if (cx == _cx && cy == _cy && cz == _cz)
                return;
            (_cx, _cy, _cz) = (cx, cy, cz);
            Count = 0;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    int first = Cell(cx + dx, cy + dy, cz - 1);
                    Add(water, water._cellStart[first], water._cellStart[Math.Min(Table, first + 3)], pressed);
                    // On past the end of the table, from its beginning.
                    if (first + 3 > Table)
                        Add(water, 0, water._cellStart[first + 3 - Table], pressed);
                }
            }
            // Filled up to a whole vector with what is too far away to count.
            for (int k = Count; k < Count + Vector<float>.Count; k++)
                X[k] = Y[k] = Z[k] = 1e6f;
        }

        private void Add(PixelsView water, int from, int to, bool pressed)
        {
            int count = to - from;
            if (count <= 0)
                return;
            if (Count + count + Vector<float>.Count > X.Length)
            {
                int size = Math.Max(X.Length * 2, Count + count + Vector<float>.Count);
                Array.Resize(ref X, size);
                Array.Resize(ref Y, size);
                Array.Resize(ref Z, size);
                Array.Resize(ref Pressed, size);
                Array.Resize(ref NearPressed, size);
            }
            water._x.AsSpan(from, count).CopyTo(X.AsSpan(Count));
            water._y.AsSpan(from, count).CopyTo(Y.AsSpan(Count));
            water._z.AsSpan(from, count).CopyTo(Z.AsSpan(Count));
            if (pressed)
            {
                water._pressed.AsSpan(from, count).CopyTo(Pressed.AsSpan(Count));
                water._nearPressed.AsSpan(from, count).CopyTo(NearPressed.AsSpan(Count));
            }
            Count += count;
        }
    }

    /// <summary>One small step: falling, or held in the whip or the spiral; then pushed apart where
    /// crowded and drawn together where thin (relaxed toward an even density, after Clavet et al.);
    /// into the sea, gone.</summary>
    private void Step(float h)
    {
        _liveCount = 0;
        for (int i = 0; i < Most; i++)
        {
            if (!_alive[i])
                continue;
            _age[i] += h;
            if (_age[i] > _life[i] || _p[i].Y < -0.03f || MathF.Abs(_p[i].X) > 7 || MathF.Abs(_p[i].Z) > 7)
            {
                if (_p[i].Y < 0 && _v[i].LengthSquared() > 2 && _random.NextDouble() < 0.02 && _rings.Count < 40)
                    _rings.Add(new Ring { At = new Vector3(_p[i].X, 0, _p[i].Z), Life = 1.2f, Speed = 0.3f, Strength = 0.25f });
                _alive[i] = false;
                continue;
            }
            _live[_liveCount++] = i;
        }
        int live = _liveCount;
        float time = _now;
        Parallel.For(0, 8, part =>
        {
            for (int n = live * part / 8; n < live * (part + 1) / 8; n++)
            {
                int i = _live[n];
                var p = _p[i];
                var v = _v[i];
                switch (_kind[i])
                {
                    case Whipped:
                        // Hangs in the air where it was whipped, slowly falling, then let go.
                        v.Y -= Gravity * h * (_age[i] < 1.3f ? 0.05f : 0.7f);
                        v *= 1 - (3f * h);
                        break;
                    case Spun:
                    {
                        // Steered round the middle, faster nearer it, running slowly inward, a little
                        // wave in its height; let go near the middle, it rises and falls as a spout.
                        var flat = new Vector3(p.X, 0, p.Z);
                        float r = flat.Length() + 1e-3f;
                        if (r > 0.12f)
                        {
                            var round = new Vector3(-p.Z, 0, p.X) / r;
                            var wanted = (round * (1.1f / (r + 0.25f))) - (flat / r * 0.22f);
                            wanted.Y = ((SpinHeight + (0.05f * MathF.Sin((time * 1.5f) + (r * 9)))) - p.Y) * 3;
                            v += (wanted - v) * Math.Min(1, 6 * h);
                        }
                        else
                        {
                            v.Y += (1.8f - v.Y) * Math.Min(1, 8 * h);
                            _kind[i] = Thrown;
                        }
                        break;
                    }
                    default:
                        v.Y -= Gravity * h;
                        v *= 1 - (0.1f * h);
                        break;
                }
                _was[i] = p;
                _p[i] = p + (v * h);
                _v[i] = v;
            }
        });

        // Only the water the solver moves: the whipped ribbon is left out, counted as full of water.
        int solved = 0;
        for (int n = 0; n < live; n++)
        {
            int i = _live[n];
            if (_kind[i] == Whipped)
            {
                _density[i] = RestDensity;
                _push[i] = Vector3.Zero;
            }
            else
            {
                _solved[solved++] = i;
            }
        }

        // The cells, sorted by counting.
        Array.Clear(_cellStart);
        for (int n = 0; n < solved; n++)
        {
            int i = _solved[n];
            var p = _p[i];
            int c = Cell((int)MathF.Floor(p.X / Reach), (int)MathF.Floor(p.Y / Reach), (int)MathF.Floor(p.Z / Reach));
            _cellOf[i] = c;
            _cellStart[c + 1]++;
        }
        for (int c = 0; c < Table; c++)
            _cellStart[c + 1] += _cellStart[c];
        var at = _cellFill;
        Array.Copy(_cellStart, at, Table);
        for (int n = 0; n < solved; n++)
        {
            int i = _solved[n];
            int s = at[_cellOf[i]]++;
            _sorted[s] = i;
            (_x[s], _y[s], _z[s]) = (_p[i].X, _p[i].Y, _p[i].Z);
        }

        float scale = h * h * 3600;
        // How crowded it is about each.
        Parallel.For(0, Parts, part =>
        {
            var about = _neighbours[part];
            about.Forget();
            for (int s = solved * part / Parts; s < solved * (part + 1) / Parts; s++)
            {
                float x = _x[s], y = _y[s], z = _z[s];
                about.Find(this, x, y, z, pressed: false);
                var (px, py, pz) = (new Vector<float>(x), new Vector<float>(y), new Vector<float>(z));
                var (density, near) = (Vector<float>.Zero, Vector<float>.Zero);
                for (int k = 0; k < about.Count; k += Vector<float>.Count)
                {
                    var (dx, dy, dz) = (new Vector<float>(about.X, k) - px, new Vector<float>(about.Y, k) - py, new Vector<float>(about.Z, k) - pz);
                    // From 1 where it is to 0 as far as it reaches.
                    var q = Vector.Max(Vector<float>.Zero, Vector<float>.One - (Vector.SquareRoot((dx * dx) + (dy * dy) + (dz * dz)) * (1 / Reach)));
                    var q2 = q * q;
                    density += q2;
                    near += q2 * q;
                }
                // It was among its own neighbours.
                float dense = Vector.Sum(density) - 1;
                _density[_sorted[s]] = dense;
                _pressed[s] = Stiffness * Math.Clamp(dense - RestDensity, -1.5f, 0f);
                _nearPressed[s] = NearStiffness * (Vector.Sum(near) - 1);
            }
        });
        // And how that pushes it.
        Parallel.For(0, Parts, part =>
        {
            var about = _neighbours[part];
            about.Forget();
            for (int s = solved * part / Parts; s < solved * (part + 1) / Parts; s++)
            {
                float x = _x[s], y = _y[s], z = _z[s];
                about.Find(this, x, y, z, pressed: true);
                var (px, py, pz) = (new Vector<float>(x), new Vector<float>(y), new Vector<float>(z));
                var (pressure, nearPressure) = (new Vector<float>(_pressed[s]), new Vector<float>(_nearPressed[s]));
                var (sx, sy, sz) = (Vector<float>.Zero, Vector<float>.Zero, Vector<float>.Zero);
                for (int k = 0; k < about.Count; k += Vector<float>.Count)
                {
                    var (dx, dy, dz) = (new Vector<float>(about.X, k) - px, new Vector<float>(about.Y, k) - py, new Vector<float>(about.Z, k) - pz);
                    // Itself, and what is in the very same place, does not push: nowhere to.
                    var l = Vector.Max(new Vector<float>(1e-6f), Vector.SquareRoot((dx * dx) + (dy * dy) + (dz * dz)));
                    var q = Vector.Max(Vector<float>.Zero, Vector<float>.One - (l * (1 / Reach)));
                    var move = (((pressure + new Vector<float>(about.Pressed, k)) * q) + ((nearPressure + new Vector<float>(about.NearPressed, k)) * q * q)) / l;
                    sx -= dx * move;
                    sy -= dy * move;
                    sz -= dz * move;
                }
                // Never more than a little each step: packed tight, as when thrown out, they would burst.
                // Tuned for steps of a sixtieth of a second: as the square of the step, as a spring is.
                var push = new Vector3(Vector.Sum(sx), Vector.Sum(sy), Vector.Sum(sz)) * (scale * Reach * 0.25f);
                float pl = push.Length(), most = MaxPushing * h * h;
                _push[_sorted[s]] = pl > most ? push * (most / pl) : push;
            }
        });
        for (int n = 0; n < live; n++)
        {
            int i = _live[n];
            _p[i] += _push[i];
            _v[i] = (_p[i] - _was[i]) / h;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // The camera: a little above the sea, looking at the water, turning slowly.

    private Vector3 _eye, _forward, _right, _up;
    private float _focal, _cx, _cy;

    private void Camera(float width, float height)
    {
        float yaw = 0.3f * MathF.Sin(_now * 0.045f);
        const float distance = 3.7f;
        _eye = new Vector3(MathF.Sin(yaw) * distance, 0.85f + (0.12f * MathF.Sin(_now * 0.07f)), -MathF.Cos(yaw) * distance);
        _forward = Vector3.Normalize(new Vector3(0, 0.5f, 0) - _eye);
        _right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, _forward));
        _up = Vector3.Cross(_forward, _right);
        _focal = Math.Min(height * 1.15f, width * 0.75f);
        _cx = width / 2;
        _cy = height * 0.5f;
    }

    private bool Project(Vector3 p, out float x, out float y, out float depth)
    {
        var d = p - _eye;
        depth = Vector3.Dot(d, _forward);
        if (depth < 0.1f)
        {
            x = y = 0;
            return false;
        }
        x = _cx + (Vector3.Dot(d, _right) * _focal / depth);
        y = _cy - (Vector3.Dot(d, _up) * _focal / depth);
        return true;
    }

    private float Horizon()
    {
        var far = _eye + (Vector3.Normalize(new Vector3(_forward.X, 0, _forward.Z)) * 1000);
        far.Y = 0;
        return Project(far, out _, out float y, out _) ? y : _cy;
    }

    // ---------------------------------------------------------------------------------------------
    // Drawn as water, on the graphics card.

    private GRContext? _gpu;
    private SKSurface? _back, _thick, _out;
    private int _w, _h;
    private float _thickScale = 1;
    private static readonly Lazy<SKImage> Blob = new(MakeBlob);

    /// <summary>A soft round blob, 64 pixels: the share of water one particle adds.</summary>
    private static SKImage MakeBlob()
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = ((x + 0.5f) / size * 2) - 1, dy = ((y + 0.5f) / size * 2) - 1;
                float r2 = (dx * dx) + (dy * dy);
                byte v = (byte)(r2 >= 1 ? 0 : Math.Clamp(MathF.Exp(-r2 * 3.2f) * (1 - r2) * 255, 0, 255));
                int i = ((y * size) + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = v;
            }
        }
        return SKImage.FromPixelCopy(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul), pixels);
    }

    private void Surfaces(GRContext gpu, int w, int h)
    {
        if (_gpu == gpu && _w == w && _h == h && _back is not null && _thick is not null && _out is not null)
            return;
        _back?.Dispose();
        _thick?.Dispose();
        _out?.Dispose();
        _gpu = gpu;
        _w = w;
        _h = h;
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        _back = SKSurface.Create(gpu, false, info);
        _out = SKSurface.Create(gpu, false, info);
        // How much water is in each pixel, added up. Bytes, not half floats: adding on half floats
        // Skia does in its own shader, and many particles drawn at once then overwrite each other.
        // At most 540 lines of it: it is soft, and its slope is taken over places further apart than its pixels.
        _thickScale = Math.Min(1, 540f / h);
        _thick = SKSurface.Create(gpu, false, new SKImageInfo(Math.Max(1, (int)MathF.Ceiling(w * _thickScale)), Math.Max(1, (int)MathF.Ceiling(h * _thickScale)), SKColorType.Rgba8888, SKAlphaType.Premul));
    }

    // The particles' blobs, so many in each batch: Skia takes whole arrays only.
    private const int Batch = 1024;
    private static readonly SKRect[] Sprites = [.. Enumerable.Repeat(new SKRect(0, 0, 64, 64), Batch)];
    private readonly List<(SKRotationScaleMatrix[] Places, SKColor[] Colours)> _batches = [];
    private readonly SmoothMesh _mesh = new();

    private void Glass(SKCanvas canvas, GRContext gpu, float width, float height, Look look)
    {
        float scale = Math.Max(0.5f, canvas.TotalMatrix.ScaleX);
        float detail = width * height * scale * scale > 1920 * 1080 * 1.1 ? 0.5f : 1;
        int w = Math.Max(1, (int)(width * scale * detail)), h = Math.Max(1, (int)(height * scale * detail));
        Surfaces(gpu, w, h);
        if (_back is null || _thick is null || _out is null)
            return;
        Camera(w, h);
        float horizon = Horizon();
        Project(_flashAt, out float fx, out float fy, out _);

        // The scene: sky, the misty sea, the flash's light, the rings running out over the water.
        var sky = new SKRuntimeEffectUniforms(Sky!)
        {
            ["resolution"] = new[] { (float)w, h },
            ["time"] = _now,
            ["horizon"] = horizon,
            ["flash"] = new[] { fx, fy, Math.Min(1, _flash) },
            ["bass"] = _bassSlow,
        };
        using (var shader = Sky!.ToShader(true, sky, new SKRuntimeEffectChildren(Sky)))
        using (var paint = new SKPaint { Shader = shader })
        {
            _back.Canvas.ResetMatrix();
            _back.Canvas.DrawRect(0, 0, w, h, paint);
        }
        Rings(_back.Canvas, h);

        // The water's thickness: red, the particles; green, spray and foam; blue, their reflection.
        Blobs(h);
        var tc = _thick.Canvas;
        tc.ResetMatrix();
        tc.Clear(SKColors.Transparent);
        if (_quads > 0)
        {
            // Each particle a blob sprite, added up (drawn as vertices, Skia overwrote where they overlap).
            using var paint = new SKPaint { BlendMode = SKBlendMode.Plus, FilterQuality = SKFilterQuality.Low };
            for (int b = 0; b * Batch < _quads; b++)
            {
                var (places, colours) = _batches[b];
                // What is left from a busier picture: blobs of no size.
                for (int k = _quads - (b * Batch); k < Batch; k++)
                    places[k] = default;
                tc.DrawAtlas(Blob.Value, Sprites, places, colours, SKBlendMode.Modulate, paint);
            }
        }

        using var backImage = _back.Snapshot();
        using var thickImage = _thick.Snapshot();
        using var back = backImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        using var thick = thickImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, SKMatrix.CreateScale(1 / _thickScale, 1 / _thickScale));
        var water = new SKRuntimeEffectUniforms(Water!)
        {
            ["resolution"] = new[] { (float)w, h },
            ["time"] = _now,
            ["high"] = look.High,
            ["flash"] = new[] { fx, fy, Math.Min(1, _flash) },
        };
        var children = new SKRuntimeEffectChildren(Water!) { ["back"] = back, ["thick"] = thick };
        using (var shader = Water!.ToShader(true, water, children))
        using (var paint = new SKPaint { Shader = shader, FilterQuality = SKFilterQuality.Low })
        {
            _out.Canvas.ResetMatrix();
            _out.Canvas.DrawRect(0, 0, w, h, paint);
        }
        // The flash itself, over all.
        if (_flash > 0.02f)
        {
            float r = h * (0.05f + (0.06f * _flash));
            using var glow = SKShader.CreateRadialGradient(new SKPoint(fx, fy), r,
                [new SKColor(255, 255, 255, (byte)(255 * Math.Min(1, _flash))), new SKColor(200, 225, 255, (byte)(90 * Math.Min(1, _flash))), SKColors.Transparent],
                [0, 0.25f, 1], SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = glow, BlendMode = SKBlendMode.Plus };
            _out.Canvas.DrawCircle(fx, fy, r, paint);
        }
        using var final = _out.Snapshot();
        using var stretch = new SKPaint { FilterQuality = SKFilterQuality.Low };
        canvas.DrawImage(final, new SKRect(0, 0, w, h), new SKRect(0, 0, width, height), stretch);
    }

    private int _quads;

    /// <summary>A blob for each particle; and one
    /// for its reflection in the sea.</summary>
    private void Blobs(float height)
    {
        while (_batches.Count * Batch < _liveCount * 2)
            _batches.Add((new SKRotationScaleMatrix[Batch], new SKColor[Batch]));
        int quads = 0;
        for (int n = 0; n < _liveCount; n++)
        {
            int i = _live[n];
            var p = _p[i];
            float fade = Math.Clamp(_age[i] / 0.06f, 0, 1) * Math.Clamp((_life[i] - _age[i]) / 0.6f, 0, 1);
            if (fade <= 0)
                continue;
            // Alone, or fast: spray, white; in a mass: clear water.
            float spray = Math.Clamp((1.4f - _density[i]) / 1.4f, 0, 1);
            float speed = _v[i].Length();
            byte water = (byte)(255 * 0.22f * fade * (1 - (0.3f * spray)));
            byte foam = (byte)(255 * fade * Math.Clamp((0.1f * spray) + (0.012f * Math.Max(0, speed - 3)), 0, 0.2f));
            if (Quad(p, _v[i], 0.075f, new SKColor(water, foam, 0, Math.Max(water, foam)), quads))
                quads++;
            if (p.Y < 2.5f)
            {
                byte mirrored = (byte)(255 * 0.2f * fade * MathF.Exp(-p.Y * 0.9f));
                if (mirrored > 0 && Quad(new Vector3(p.X, -p.Y, p.Z), new Vector3(_v[i].X, -_v[i].Y, _v[i].Z), 0.085f, new SKColor(0, 0, mirrored, mirrored), quads))
                    quads++;
            }
        }
        _quads = quads;
    }

    private bool Quad(Vector3 p, Vector3 v, float size, SKColor colour, int q)
    {
        if (!Project(p, out float x, out float y, out float depth))
            return false;
        float r = size * _focal / depth;
        var (places, colours) = _batches[q / Batch];
        places[q % Batch] = SKRotationScaleMatrix.Create(r / 32 * _thickScale, 0, x * _thickScale, y * _thickScale, 32, 32);
        colours[q % Batch] = colour;
        return true;
    }

    /// <summary>The rings running out over the sea from where water fell or burst.</summary>
    private void Rings(SKCanvas canvas, float height)
    {
        if (_rings.Count == 0)
            return;
        Span<SKPoint> line = stackalloc SKPoint[49];
        _mesh.Begin(canvas, SKBlendMode.Plus);
        foreach (var ring in _rings)
        {
            float k = ring.Age / ring.Life;
            float radius = ring.Speed * ring.Age * (1 - (0.3f * k));
            if (radius < 0.01f)
                continue;
            Project(ring.At, out _, out _, out float depth);
            float width = Math.Max(1, 0.03f * _focal / Math.Max(0.5f, depth) * (1 - (0.5f * k)));
            var colour = new SKColor(150, 175, 200, (byte)(70 * ring.Strength * (1 - k) * (1 - k)));
            int count = 0;
            for (int s = 0; s < line.Length; s++)
            {
                float a = s * MathF.Tau / (line.Length - 1);
                if (Project(ring.At + new Vector3(MathF.Cos(a) * radius, 0, MathF.Sin(a) * radius), out float x, out float y, out _))
                {
                    line[count++] = new SKPoint(x, y);
                    continue;
                }
                // Behind the camera: the line goes on where it comes into sight again.
                _mesh.Line(line[..count], width, colour);
                count = 0;
            }
            _mesh.Line(line[..count], width, colour);
        }
        _mesh.End();
    }

    // ---------------------------------------------------------------------------------------------
    // Without the graphics card: the scene in gradients, the water as soft points of light.

    private static readonly Lazy<SKImage> Dot = new(MakeBlob);

    private void Plain(SKCanvas canvas, float width, float height)
    {
        Camera(width, height);
        float horizon = Math.Clamp(Horizon(), 0, height);
        using (var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, height),
                   [new SKColor(4, 6, 8), new SKColor(40, 48, 56), new SKColor(72, 82, 92), new SKColor(14, 18, 22), new SKColor(80, 92, 104)],
                   [0, Math.Max(0.01f, (horizon / height) - 0.08f), horizon / height, Math.Min(0.99f, (horizon / height) + 0.12f), 1], SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { Shader = sky })
            canvas.DrawRect(0, 0, width, height, paint);
        Rings(canvas, height);
        Project(_flashAt, out float fx, out float fy, out _);
        if (_flash > 0.02f)
        {
            float r = height * (0.15f + (0.15f * _flash));
            using var glow = SKShader.CreateRadialGradient(new SKPoint(fx, fy), r,
                [new SKColor(255, 255, 255, (byte)(220 * Math.Min(1, _flash))), SKColors.Transparent], SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = glow, BlendMode = SKBlendMode.Plus };
            canvas.DrawCircle(fx, fy, r, paint);
        }
        using var dot = Dot.Value.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        using var dots = new SKPaint { Shader = dot, BlendMode = SKBlendMode.Plus };
        var corners = new SKPoint[_liveCount * 4];
        var texs = new SKPoint[corners.Length];
        var colours = new SKColor[corners.Length];
        var indices = new ushort[_liveCount * 6];
        int q = 0;
        for (int n = 0; n < _liveCount && q < 16000; n++)
        {
            int i = _live[n];
            if (!Project(_p[i], out float x, out float y, out float depth))
                continue;
            float r = 0.06f * _focal / depth;
            float fade = Math.Clamp((_life[i] - _age[i]) / 0.6f, 0, 1);
            int o = q * 4;
            corners[o] = new SKPoint(x - r, y - r);
            corners[o + 1] = new SKPoint(x + r, y - r);
            corners[o + 2] = new SKPoint(x + r, y + r);
            corners[o + 3] = new SKPoint(x - r, y + r);
            texs[o] = new SKPoint(0, 0);
            texs[o + 1] = new SKPoint(64, 0);
            texs[o + 2] = new SKPoint(64, 64);
            texs[o + 3] = new SKPoint(0, 64);
            colours[o] = colours[o + 1] = colours[o + 2] = colours[o + 3] = new SKColor((byte)(26 * fade), (byte)(33 * fade), (byte)(40 * fade), (byte)(40 * fade));
            indices[(q * 6) + 0] = (ushort)o;
            indices[(q * 6) + 1] = (ushort)(o + 1);
            indices[(q * 6) + 2] = (ushort)(o + 2);
            indices[(q * 6) + 3] = (ushort)o;
            indices[(q * 6) + 4] = (ushort)(o + 2);
            indices[(q * 6) + 5] = (ushort)(o + 3);
            q++;
        }
        if (q == 0)
            return;
        using var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, corners, texs, colours, indices.AsSpan(0, q * 6).ToArray());
        canvas.DrawVertices(vertices, SKBlendMode.Modulate, dots);
    }

    // ---------------------------------------------------------------------------------------------
    // Skia's shading language as SkiaSharp 2.88 knows it: no smoothstep or step, children read with
    // sample(child, p), loops of a fixed length.

    private const string SkySource = """
        uniform float2 resolution;
        uniform float time;
        uniform float horizon;
        uniform float3 flash;
        uniform float bass;

        float hash(float2 p) { return fract(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }

        float noise(float2 p) {
            float2 i = floor(p);
            float2 f = fract(p);
            f = f * f * (3.0 - 2.0 * f);
            float a = hash(i);
            float b = hash(i + float2(1.0, 0.0));
            float c = hash(i + float2(0.0, 1.0));
            float d = hash(i + float2(1.0, 1.0));
            return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
        }

        float fbm(float2 p) {
            float s = 0.0;
            float a = 0.5;
            for (int i = 0; i < 4; i++) {
                s += a * noise(p);
                p = p * 2.03 + float2(1.7, 9.2);
                a *= 0.5;
            }
            return s;
        }

        half4 main(float2 p) {
            float h = resolution.y;
            float y = p.y;
            float3 col;
            if (y < horizon) {
                // A dark sky, paler and cloudy down to the horizon.
                float up = clamp((horizon - y) / h * 1.5, 0.0, 1.0);
                col = mix(float3(0.17, 0.2, 0.23), float3(0.012, 0.016, 0.022), pow(up, 0.55));
                float cloud = fbm(float2(p.x / h * 2.2 + time * 0.012, (horizon - y) / h * 7.0));
                col += float3(0.07, 0.08, 0.09) * cloud * (1.0 - up);
            } else {
                // The sea: dark, with mist drifting over it, paler toward us.
                float down = (y - horizon) / h;
                col = mix(float3(0.13, 0.15, 0.17), float3(0.03, 0.04, 0.05), clamp(down * 5.0, 0.0, 1.0));
                float mist = fbm(float2(p.x / h * 1.6 / (0.3 + down * 2.0) + time * 0.04, down * 6.0 - time * 0.06));
                float near = clamp(down * 1.7, 0.0, 1.0);
                col = mix(col, float3(0.42, 0.48, 0.54), near * near * (0.35 + 0.55 * mist) * (0.85 + 0.3 * bass));
            }
            // The light along the horizon, on both sky and sea.
            float band = (y - horizon) / (h * 0.04);
            col += float3(0.07, 0.08, 0.09) * exp(-band * band);
            // The flash lighting the mist about it.
            float2 f = (p - flash.xy) / (h * 0.35);
            col += flash.z * float3(0.35, 0.45, 0.55) * exp(-dot(f, f));
            return half4(half3(col), 1.0);
        }
        """;

    private const string WaterSource = """
        uniform shader back;
        uniform shader thick;
        uniform float2 resolution;
        uniform float time;
        uniform float high;
        uniform float3 flash;

        float hash(float2 p) { return fract(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453); }

        // How much water, saturating: a full mass is flat, only its edges slope.
        float amount(float2 p) { return 1.0 - exp(-3.2 * sample(thick, p).r); }

        half4 main(float2 p) {
            float s = max(1.0, resolution.y / 540.0);
            half4 c = sample(thick, p);
            float t = amount(p);
            float3 behind = sample(back, p).rgb;
            // The slope, over a few pixels and over more, so one particle does not make its own bump.
            float2 g = float2(0.0);
            for (int k = 1; k <= 3; k++) {
                float d = float(k) * 3.0 * s;
                g += float2(amount(p + float2(d, 0.0)) - amount(p - float2(d, 0.0)), amount(p + float2(0.0, d)) - amount(p - float2(0.0, d))) / float(k);
            }
            float3 n = normalize(float3(-g * 1.3, 1.0));

            float a = clamp((t - 0.18) / 0.25, 0.0, 1.0);
            a = a * a * (3.0 - 2.0 * a);

            // The scene behind, seen through it bent; the water itself a pale glassy blue, more
            // where it is deeper.
            float3 seen = sample(back, p + n.xy * 46.0 * s).rgb;
            float3 water = seen * float3(0.78, 0.86, 0.94) + float3(0.1, 0.14, 0.18) * (0.4 + 0.6 * t);
            // The sky in its edges: pale from above, dark from below.
            float rim = 1.0 - n.z;
            float fresnel = clamp(0.06 + 2.2 * rim, 0.0, 1.0);
            float sky = clamp(-n.y * 0.9 + 0.55, 0.0, 1.0);
            float3 mirrored = mix(float3(0.06, 0.08, 0.1), float3(0.82, 0.88, 0.95), sky);
            water = mix(water, mirrored, fresnel * 0.85);
            // Glints of the light above and behind.
            float3 key = normalize(float3(-0.3, -0.7, 0.65));
            float spec = pow(max(dot(n, normalize(key + float3(0.0, 0.0, 1.0))), 0.0), 60.0) * 1.8;
            spec += pow(max(dot(n, normalize(normalize(float3(0.6, -0.2, 0.5)) + float3(0.0, 0.0, 1.0))), 0.0), 18.0) * 0.3;
            water += float3(spec);
            // White where it froths and sprays.
            float froth = clamp(c.g * 3.0, 0.0, 1.0);
            water = mix(water, float3(0.86, 0.9, 0.95), froth * 0.6);
            // The flash's light inside the water about it.
            float2 f = (p - flash.xy) / (resolution.y * 0.25);
            water += flash.z * float3(0.6, 0.78, 1.0) * exp(-dot(f, f)) * (0.4 + t);
            // Sparkle: points of light coming and going in the water, more with the treble.
            float h1 = hash(floor(p / (2.0 * s)) + floor(time * 24.0) * 7.31);
            float sparkle = h1 > (0.985 - 0.012 * high) ? (h1 - 0.97) * 40.0 : 0.0;
            water += float3(sparkle) * (0.3 + rim);

            float3 col = mix(behind, water, a);
            // Thin spray, too little to be water: a pale haze, and bright where it froths.
            col += float3(0.55, 0.63, 0.72) * clamp(t * 0.8, 0.0, 0.25) * (1.0 - a);
            col += float3(0.8, 0.85, 0.9) * froth * (1.0 - a) * 0.6;
            // The water's reflection in the sea below.
            col += float3(0.42, 0.5, 0.58) * clamp(c.b * 1.3, 0.0, 0.45);
            return half4(half3(col), 1.0);
        }
        """;
}
