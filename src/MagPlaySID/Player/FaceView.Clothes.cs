using System.Numerics;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// The dancer's clothes: a small bikini and a short skirt of coarse cloth, torn and frayed. What lies
/// close to her - the bikini, its straps, the belt - is cut out of her own skin's shape, a few
/// millimetres off it, and moves as the skin does. The skirt and the torn strips hanging from the belt
/// and the bikini are cloth: points held together by threads, with weight, caught by the wind, pulled
/// along as she moves and turns, and pushed out by her hips and thighs. All of it is drawn with her
/// skin, in the same black and with the same lines over it.
/// </summary>
internal sealed partial class FaceView
{
    private Vector3[] _cloth = [], _clothBefore = [], _clothSpeed = [], _clothNormal = [];
    private Vector3[] _pinFrom = [], _pinTo = [], _bodyFrom = [], _bodyTo = [], _bodyNormal = [];
    private (int A, int B, int C, float Wa, float Wb, float Wc)[] _touching = [];
    private Vector3[] _fine = [], _fineNormal = [];
    private bool _clothFresh = true;
    private Vector3 _lastHips;

    /// <summary>A point of her skin, or of what is worn close to it, as she stands now.</summary>
    private void Posed(Dancer d, int i, Vector3 rest, out Vector3 world, out Vector3 normal)
    {
        int a = d.BoneA[i], b = d.BoneB[i];
        float w = d.Weight[i];
        if (w <= 0 || a == b)
        {
            world = Vector3.Transform(rest, _skin[a]);
            normal = Vector3.TransformNormal(d.Normals[i], _skin[a]);
        }
        else
        {
            // From the parent to the halfway bone, then from it to the child.
            ref var lower = ref w < 0.5f ? ref _skin[a] : ref _halfway[b];
            ref var upper = ref w < 0.5f ? ref _halfway[b] : ref _skin[b];
            float k = w < 0.5f ? w * 2 : (w * 2) - 1;
            world = Vector3.Lerp(Vector3.Transform(rest, lower), Vector3.Transform(rest, upper), k);
            normal = Vector3.Lerp(Vector3.TransformNormal(d.Normals[i], lower), Vector3.TransformNormal(d.Normals[i], upper), k);
        }
        normal = Vector3.Normalize(normal);
    }

    /// <summary>The loose cloth moved on by <paramref name="dt"/> seconds.</summary>
    private void Clothes(Dancer d, float dt)
    {
        var worn = d.Worn;
        int n = worn.Rest.Length;
        if (_cloth.Length != n)
        {
            _cloth = new Vector3[n];
            _clothBefore = new Vector3[n];
            _clothSpeed = new Vector3[n];
            _clothNormal = new Vector3[n];
            _touching = new (int, int, int, float, float, float)[n];
            _pinFrom = new Vector3[worn.Pins.Length];
            _pinTo = new Vector3[worn.Pins.Length];
            _bodyFrom = new Vector3[worn.Body.Length];
            _bodyTo = new Vector3[worn.Body.Length];
            _bodyNormal = new Vector3[worn.Body.Length];
            _fine = new Vector3[worn.FineCount];
            _fineNormal = new Vector3[worn.FineCount];
            _clothFresh = true;
        }
        if (Vector3.Distance(_at[Pelvis], _lastHips) > 0.6f)
            _clothFresh = true;
        _lastHips = _at[Pelvis];

        // Where she holds the cloth, and where her skin is under it: from the last picture's to this one's.
        (_pinFrom, _pinTo) = (_pinTo, _pinFrom);
        (_bodyFrom, _bodyTo) = (_bodyTo, _bodyFrom);
        for (int i = 0; i < worn.Pins.Length; i++)
        {
            var pin = worn.Pins[i];
            Posed(d, pin.A, d.Points[pin.A], out var a, out var na);
            Posed(d, pin.B, d.Points[pin.B], out var b, out var nb);
            Posed(d, pin.C, d.Points[pin.C], out var c, out var nc);
            _pinTo[i] = (a * pin.Wa) + (b * pin.Wb) + (c * pin.Wc)
                        + (Vector3.Normalize((na * pin.Wa) + (nb * pin.Wb) + (nc * pin.Wc)) * pin.Off);
        }
        for (int i = 0; i < worn.Body.Length; i++)
            Posed(d, worn.Body[i], d.Points[worn.Body[i]], out _bodyTo[i], out _bodyNormal[i]);

        int steps;
        float h;
        if (_clothFresh)
        {
            // As cut, hanging on her, then let settle.
            for (int i = 0; i < n; i++)
            {
                _cloth[i] = Vector3.Transform(worn.Rest[i], _skin[worn.Bone[i]]);
                _clothSpeed[i] = Vector3.Zero;
            }
            _pinTo.CopyTo(_pinFrom, 0);
            _bodyTo.CopyTo(_bodyFrom, 0);
            steps = 100;
            h = 1 / 120f;
            _clothFresh = false;
        }
        else
        {
            steps = Math.Clamp((int)MathF.Ceiling(dt * 120), 0, 6);
            h = steps > 0 ? Math.Min(dt / steps, 1 / 90f) : 0;
        }
        if (steps > 0)
        {
            Touching(steps == 100 ? _bodyTo : _bodyFrom);
            for (int step = 1; step <= steps; step++)
            {
                if (steps == 100 && step % 10 == 0)
                    Touching(_bodyTo);
                ClothStep(worn, h, (float)step / steps, _now + (step * h));
            }
            foreach (var p in _cloth)
            {
                if (!float.IsFinite(p.X + p.Y + p.Z))
                {
                    _clothFresh = true;
                    break;
                }
            }
        }
        Smooth(worn);
    }

    /// <summary>The three points of her skin nearest to each point of the cloth: what it can touch
    /// during this picture.</summary>
    private void Touching(Vector3[] body)
    {
        if (_bodyX.Length != body.Length)
            (_bodyX, _bodyY, _bodyZ) = (new float[body.Length], new float[body.Length], new float[body.Length]);
        for (int k = 0; k < body.Length; k++)
            (_bodyX[k], _bodyY[k], _bodyZ[k]) = (body[k].X, body[k].Y, body[k].Z);
        Parallel.For(0, 8, part => Touching(body, part));
    }

    private float[] _bodyX = [], _bodyY = [], _bodyZ = [];

    private void Touching(Vector3[] body, int part)
    {
        int from = _cloth.Length * part / 8, to = _cloth.Length * (part + 1) / 8;
        for (int i = from; i < to; i++)
        {
            var p = _cloth[i];
            // Those nearest in the last picture are near still: the three nearest now are no further off than they are.
            var last = _touching[i];
            float most = float.MaxValue;
            if (last.A != last.B)
                most = Math.Max(Vector3.DistanceSquared(p, body[last.A]), Math.Max(Vector3.DistanceSquared(p, body[last.B]), Vector3.DistanceSquared(p, body[last.C]))) * 1.0001f;
            var limit = new Vector<float>(most);
            var (px, py, pz) = (new Vector<float>(p.X), new Vector<float>(p.Y), new Vector<float>(p.Z));
            int a = 0, b = 0, c = 0;
            float da = float.MaxValue, db = float.MaxValue, dc = float.MaxValue;
            for (int k = 0; k < body.Length; k++)
            {
                if (k % Vector<float>.Count == 0 && k + Vector<float>.Count <= body.Length)
                {
                    // Many at a time passed by: hardly any is near enough.
                    var (dx, dy, dz) = (new Vector<float>(_bodyX, k) - px, new Vector<float>(_bodyY, k) - py, new Vector<float>(_bodyZ, k) - pz);
                    if (!Vector.LessThanOrEqualAny((dx * dx) + (dy * dy) + (dz * dz), limit))
                    {
                        k += Vector<float>.Count - 1;
                        continue;
                    }
                }
                float far = Vector3.DistanceSquared(p, body[k]);
                if (far >= dc)
                    continue;
                if (far < da)
                    (a, b, c, da, db, dc) = (k, a, b, far, da, db);
                else if (far < db)
                    (b, c, db, dc) = (k, b, far, db);
                else
                    (c, dc) = (k, far);
            }
            float wa = 1 / (da + 1e-5f), wb = 1 / (db + 1e-5f), wc = 1 / (dc + 1e-5f), all = wa + wb + wc;
            _touching[i] = (a, b, c, wa / all, wb / all, wc / all);
        }
    }

    /// <summary>One small step of the cloth's motion: weight and wind, the threads each its length again,
    /// out of her body.</summary>
    /// <param name="along">How far from the last picture to this one, 0 to 1.</param>
    private void ClothStep(Garment worn, float h, float along, float time)
    {
        var p = _cloth;
        var was = _clothBefore;
        var v = _clothSpeed;
        ClothNormals(worn);
        // A breeze always, stronger with the music, running over the cloth in waves so that it flutters.
        var wind = (_windWorld * 1.7f) + new Vector3(0, 0, 0.12f);
        float flutter = 1.0f + (1.3f * _energySlow) + (0.9f * _beatPulse);
        for (int i = 0; i < p.Length; i++)
        {
            was[i] = p[i];
            var air = wind + (Turbulence(p[i] * 1.4f, time * 1.5f) * flutter);
            var normal = _clothNormal[i];
            var past = air - v[i];
            // The wind takes the cloth where it stands across it, and hardly along it.
            v[i] += ((normal * (Vector3.Dot(past, normal) * worn.Catch[i])) + (past * 0.7f) - new Vector3(0, 0, 9.8f)) * h;
            p[i] += v[i] * h;
        }
        for (int i = 0; i < worn.Pins.Length; i++)
            p[worn.Pins[i].Point] = Vector3.Lerp(_pinFrom[i], _pinTo[i], along);

        for (int round = 0; round < 5; round++)
        {
            foreach (ref readonly var thread in worn.Pulls.AsSpan())
            {
                ref var a = ref p[thread.A];
                ref var b = ref p[thread.B];
                var between = b - a;
                float l = between.Length();
                if (l < 1e-6f)
                    continue;
                // Cloth folds easily, and hardly stretches.
                float pull = 1 - (thread.Length / l);
                if (pull < 0)
                    pull *= 0.5f;
                a += between * (pull * thread.OnA);
                b -= between * (pull * thread.OnB);
            }
            if (round >= 3)
                OffHer(worn, along);
        }
        for (int i = 0; i < p.Length; i++)
        {
            var speed = (p[i] - was[i]) / h;
            float l = speed.Length();
            v[i] = (l > 12 ? speed * (12 / l) : speed) * 0.995f;
        }
    }

    private void OffHer(Garment worn, float along)
    {
        const float off = 0.01f;
        for (int i = 0; i < _cloth.Length; i++)
        {
            if (worn.Free[i] <= 0)
                continue;
            var (a, b, c, wa, wb, wc) = _touching[i];
            var from = (_bodyFrom[a] * wa) + (_bodyFrom[b] * wb) + (_bodyFrom[c] * wc);
            var to = (_bodyTo[a] * wa) + (_bodyTo[b] * wb) + (_bodyTo[c] * wc);
            var normal = Vector3.Normalize((_bodyNormal[a] * wa) + (_bodyNormal[b] * wb) + (_bodyNormal[c] * wc));
            var skin = Vector3.Lerp(from, to, along);
            float deep = off - Vector3.Dot(_cloth[i] - skin, normal);
            if (deep <= 0)
                continue;
            _cloth[i] += normal * Math.Min(deep, 0.05f);
            // Rubbing on her, it is taken along a little.
            var slid = _cloth[i] - _clothBefore[i];
            slid -= normal * Vector3.Dot(slid, normal);
            _cloth[i] -= slid * 0.12f;
        }
        // Sewn on at its top, it hangs down from there: it does not buckle up over the belt.
        foreach (var piece in worn.Pieces)
        {
            var up = Vector3.Transform(Vector3.UnitZ, _rot[worn.Bone[piece.First]]);
            for (int r = 1; r < 4; r++)
            {
                for (int c = 0; c < piece.Cols; c++)
                {
                    ref var p = ref _cloth[piece.At(c, r)];
                    float over = Vector3.Dot(p - _cloth[piece.At(c, 0)], up) + (0.003f * r);
                    if (over > 0)
                        p -= up * over;
                }
            }
        }
        for (int i = 0; i < _cloth.Length; i++)
        {
            if (_cloth[i].Z < 0.006f)
                _cloth[i].Z = 0.006f;
        }
    }

    private void ClothNormals(Garment worn)
    {
        foreach (var piece in worn.Pieces)
        {
            for (int r = 0; r < piece.Rows; r++)
            {
                for (int c = 0; c < piece.Cols; c++)
                {
                    var across = _cloth[piece.At(c + 1, r)] - _cloth[piece.At(c - 1, r)];
                    var down = _cloth[piece.At(c, r + 1)] - _cloth[piece.At(c, r - 1)];
                    var normal = Vector3.Cross(across, down);
                    float l = normal.Length();
                    _clothNormal[piece.At(c, r)] = l > 1e-9f ? normal / l : Vector3.UnitY;
                }
            }
        }
    }

    /// <summary>The cloth as it is drawn: smooth curves through its points, across and down.</summary>
    private void Smooth(Garment worn)
    {
        // The skirt, the first and by far the largest, in parts on all cores; so the strips after it.
        const int parts = 8;
        Parallel.For(0, parts, part => worn.Pieces[0].Refine(_cloth, _fine, part, parts));
        Parallel.For(0, parts, part => SmoothNormals(worn.Pieces[0], part, parts));
        Parallel.For(1, worn.Pieces.Count, i =>
        {
            worn.Pieces[i].Refine(_cloth, _fine, 0, 1);
            SmoothNormals(worn.Pieces[i], 0, 1);
        });
    }

    private void SmoothNormals(Piece piece, int part, int parts)
    {
        int cols = piece.FineCols, rows = piece.FineRows;
        for (int r = rows * part / parts; r < rows * (part + 1) / parts; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                var across = _fine[piece.FineAt(c + 1, r)] - _fine[piece.FineAt(c - 1, r)];
                var down = _fine[piece.FineAt(c, r + 1)] - _fine[piece.FineAt(c, r - 1)];
                var normal = Vector3.Cross(across, down);
                float l = normal.Length();
                _fineNormal[piece.FineAt(c, r)] = l > 1e-10f ? normal / l : Vector3.UnitY;
            }
        }
    }

    // --- loose threads at the torn edges ---------------------------------------------------------

    private const int FrayNodes = 5;
    private Strips? _fray;

    /// <summary>Threads hanging out of the torn edges: each goes on the way the cloth ran there, sinking
    /// and blown aside toward its end; none where she hides it.</summary>
    private void Frayed(SKCanvas canvas, Dancer d)
    {
        var worn = d.Worn;
        var strips = _fray ??= new Strips(FrayNodes);
        strips.Begin(worn.Fray.Length);
        Span<SKPoint> screen = stackalloc SKPoint[FrayNodes];
        Span<float> depths = stackalloc float[FrayNodes];
        Span<SKColor> colours = stackalloc SKColor[FrayNodes];
        for (int s = 0; s < worn.Fray.Length; s++)
        {
            var (vertex, length, seed) = worn.Fray[s];
            var root = _world[vertex];
            var (inside, outside, _) = worn.Cut[vertex - d.SkinPoints];
            var way = vertex < worn.FirstLoose ? _world[outside] - _world[inside] : _fine[outside] - _fine[inside];
            float l = way.Length();
            way = l > 1e-6f ? way / l : -Vector3.UnitZ;
            var blown = (_windWorld * 0.35f) + (Turbulence((root * 2.2f) + new Vector3(seed * 5), _now * 1.6f) * (0.35f + (0.3f * _energySlow)));
            var aside = new Vector3(MathF.Sin(seed * 40), MathF.Cos(seed * 57), 0) * 0.35f;
            bool seen = false;
            var at = root;
            for (int k = 0; k < FrayNodes; k++)
            {
                float t = (float)k / (FrayNodes - 1);
                if (k > 0)
                {
                    var on = (way * (1.1f - t)) + (aside * t) + ((new Vector3(0, 0, -0.75f) + blown) * (0.25f + t));
                    at += Vector3.Normalize(on) * (length / (FrayNodes - 1));
                }
                seen |= Project(at, out float x, out float y, out depths[k], out _);
                screen[k] = new SKPoint(x, y);
                if (depths[k] < Close)
                    depths[k] = -1;
                bool hidden = SkinAt(screen[k]) < depths[k] - 0.015f;
                colours[k] = hidden ? SKColors.Transparent : Grey(0.17f + (0.12f * seed), 0.85f * (1 - (0.55f * t)));
            }
            if (seen && depths[0] > 0)
                strips.Strand(s, screen, depths, colours, Math.Clamp(0.0011f * _focal / depths[0], 0.8f, 2.6f), taper: 0.6f);
            else
                strips.Strand(s, ReadOnlySpan<SKPoint>.Empty, ReadOnlySpan<float>.Empty, (SKColor[]?)null, 0);
        }
        strips.Draw(canvas, SKBlendMode.SrcOver);
    }

    // ---------------------------------------------------------------------------------------------
    // The clothes as they are cut.

    /// <summary>A piece of loose cloth: rows of points hanging from the first, which she holds; round her,
    /// or a strip.</summary>
    private sealed class Piece
    {
        public int First, Cols, Rows, FineFirst, FineCols, FineRows;
        public bool Round;

        public int At(int c, int r) =>
            First + (Math.Clamp(r, 0, Rows - 1) * Cols) + (Round ? (c + Cols) % Cols : Math.Clamp(c, 0, Cols - 1));

        public int FineAt(int c, int r) =>
            FineFirst + (Math.Clamp(r, 0, FineRows - 1) * FineCols) + (Round ? (c + FineCols) % FineCols : Math.Clamp(c, 0, FineCols - 1));

        /// <summary>The finer rows and columns, on smooth curves through the points: one part of
        /// <paramref name="parts"/> of the rows.</summary>
        public void Refine(Vector3[] points, Vector3[] fine, int part, int parts)
        {
            Span<Vector3> row = stackalloc Vector3[Cols];
            for (int fr = FineRows * part / parts; fr < FineRows * (part + 1) / parts; fr++)
            {
                float r = (float)fr / (FineRows - 1) * (Rows - 1);
                int r1 = Math.Min((int)r, Rows - 2);
                r -= r1;
                for (int c = 0; c < Cols; c++)
                    row[c] = CatmullRom(points[At(c, r1 - 1)], points[At(c, r1)], points[At(c, r1 + 1)], points[At(c, r1 + 2)], r);
                for (int fc = 0; fc < FineCols; fc++)
                {
                    float c = Round ? (float)fc / FineCols * Cols : (float)fc / (FineCols - 1) * (Cols - 1);
                    int c1 = Round ? (int)c : Math.Min((int)c, Cols - 2);
                    c -= c1;
                    int Col(int k) => Round ? (k + Cols) % Cols : Math.Clamp(k, 0, Cols - 1);
                    fine[FineFirst + (fr * FineCols) + fc] = CatmullRom(row[Col(c1 - 1)], row[Col(c1)], row[Col(c1 + 1)], row[Col(c1 + 2)], c);
                }
            }
        }
    }

    /// <summary>All she wears, made once: what the drawing and the motion above work from.</summary>
    private sealed class Garment
    {
        /// <summary>The loose cloth's points as cut, which bone each hangs by, how freely each moves (0 for
        /// those she holds) and how much wind each catches.</summary>
        public Vector3[] Rest = [];
        public int[] Bone = [];
        public float[] Free = [], Catch = [];

        /// <summary>The threads between them, but for those between two points she holds: which two, how long, and how
        /// much of what the thread is out by each of them makes up.</summary>
        public (int A, int B, float Length, float OnA, float OnB)[] Pulls = [];

        /// <summary>The points she holds: each on a triangle of her skin, a little off it.</summary>
        public (int Point, int A, int B, int C, float Wa, float Wb, float Wc, float Off)[] Pins = [];

        /// <summary>Points of her skin two or three centimetres apart, for the loose cloth to lie on.</summary>
        public int[] Body = [];

        public List<Piece> Pieces = [];
        public int FineCount;

        /// <summary>The first of the drawn points that is loose cloth, not worn close.</summary>
        public int FirstLoose;

        /// <summary>For each drawn point of the clothes, the two points it lies between and how far from
        /// the first to the second: of her skin for what is worn close, of the finer rows for loose cloth.
        /// On a torn edge the first is in the cloth and the second beyond it.</summary>
        public (int From, int To, float Share)[] Cut = [];

        /// <summary>How near a torn edge each drawn point is, 1 on it.</summary>
        public float[] Hem = [];

        /// <summary>How deep in the shadow of what is worn close each point of her skin is, 0 to 1.</summary>
        public float[] Shadow = [];

        /// <summary>The loose threads at the torn edges: from which drawn point, how long, and a number of its own.</summary>
        public (int Vertex, float Length, float Seed)[] Fray = [];
    }

    private sealed partial class Dancer
    {
        /// <summary>How many of her points and triangles are her skin: the clothes' come after them.</summary>
        public int SkinPoints, SkinTriangles;

        public Garment Worn = new();

        /// <summary>Smooth noise from -1 to 1, its hills about one unit across.</summary>
        public static float Noise(float x, float y, float z = 0)
        {
            int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y), zi = (int)MathF.Floor(z);
            float fx = x - xi, fy = y - yi, fz = z - zi;
            fx = fx * fx * (3 - (2 * fx));
            fy = fy * fy * (3 - (2 * fy));
            fz = fz * fz * (3 - (2 * fz));
            float At(int a, int b, int c) => Hash01((((xi + a) * 7919) ^ ((yi + b) * 104729) ^ ((zi + c) * 1299709)) & 0xFFFFFF);
            float low = float.Lerp(float.Lerp(At(0, 0, 0), At(1, 0, 0), fx), float.Lerp(At(0, 1, 0), At(1, 1, 0), fx), fy);
            float high = float.Lerp(float.Lerp(At(0, 0, 1), At(1, 0, 1), fx), float.Lerp(At(0, 1, 1), At(1, 1, 1), fx), fy);
            return (float.Lerp(low, high, fz) * 2) - 1;
        }

        /// <summary>How far an edge is torn in or out at <paramref name="p"/>, in metres: broad bites, small
        /// ones and the odd deep rip.</summary>
        private static float Tear(Vector3 p, float much)
        {
            float broad = Noise(p.X * 28, p.Y * 28, p.Z * 28), small = Noise((p.X * 85) + 9, p.Y * 85, p.Z * 85);
            float rip = MathF.Max(0, Noise((p.X * 60) + 31, (p.Y * 60) + 7, p.Z * 16) - 0.45f);
            return much * ((0.55f * broad) + (0.45f * small) - (1.6f * rip));
        }

        /// <summary>How far inside the cloth worn close to her a point of her skin is, in metres; below 0
        /// it is bare. Two small cups, a band under them and straps tied behind her neck; briefs cut
        /// high at the leg, and the belt the skirt hangs from. In her own proportions.</summary>
        private float Covered(Vector3 p, Vector3 n)
        {
            float x = MathF.Abs(p.X);
            float most = float.MinValue;
            // Her arms hang close to her side in the model: not theirs.
            var shoulder = Start[p.X > 0 ? UpperL : UpperR];
            var arm = Rest[p.X > 0 ? UpperL : UpperR];
            var from = p - shoulder;
            float down = Vector3.Dot(from, arm);
            bool onArm = down > 0.03f && (from - (arm * down)).Length() < 0.058f;

            // The strap of the quiver, from over her right shoulder down to her left side.
            float strap = 0.0095f - MathF.Abs(((p.X + 0.1f) * 0.905f) + ((p.Z - 1.56f) * 0.426f)) + Tear(p, 0.0015f);
            if (p.Z > 1.2f && p.Z < 1.62f && !onArm)
            {
                if (p.Y < -0.045f && x < 0.18f)
                {
                    // A cup: a triangle with round sides, its top where the strap goes on.
                    float up = (p.Z - 1.248f) / 0.165f;
                    float middle = float.Lerp(0.093f, 0.068f, Math.Clamp(up, 0, 1));
                    float half = 0.074f * MathF.Pow(Math.Clamp(1 - up, 0, 1), 0.62f);
                    float side = half - MathF.Abs(x - middle);
                    float cup = MathF.Min(side, MathF.Min(p.Z - 1.242f, 1.415f - p.Z));
                    most = MathF.Max(most, cup + Tear(p, 0.009f));
                }
                // The band round her under the cups.
                float band = 0.0085f - MathF.Abs(p.Z - 1.246f - (0.004f * Noise(p.X * 14, p.Y * 14)));
                most = MathF.Max(most, band + Tear(p, 0.0045f));
                // From each cup up beside her neck, and round behind it.
                var a = new Vector3(0.07f, -0.115f, 1.395f);
                var b = new Vector3(0.05f, -0.028f, 1.562f);
                var way = b - a;
                var q = new Vector3(x, p.Y, p.Z);
                float share = Vector3.Dot(q - a, way) / way.LengthSquared();
                var side1 = Vector3.Normalize(Vector3.Cross(way, new Vector3(0.25f, -1, 0.45f)));
                if (share is > 0 and < 1.03f && n.Y < 0.35f)
                    most = MathF.Max(most, 0.006f - MathF.Abs(Vector3.Dot(q - a, side1)) + Tear(p, 0.0028f));
                most = MathF.Max(most, strap);
                if (p.Y > -0.034f && x < 0.075f)
                    most = MathF.Max(most, 0.006f - MathF.Abs(p.Z - 1.562f - (0.12f * (p.Y + 0.028f))) + Tear(p, 0.0028f));
            }

            if (p.Z is > 1.0f and <= 1.2f && !onArm)
                most = MathF.Max(most, strap);

            if (p.Z > 0.68f && p.Z < 0.98f && x < 0.21f)
            {
                // The belt, uneven, and the briefs under it.
                float belt = 0.013f - MathF.Abs(p.Z - 0.932f - (0.004f * Noise((p.X * 12) + 4, p.Y * 12)));
                most = MathF.Max(most, belt + Tear(p, 0.006f));
                float leg = p.Y < -0.01f ? 0.752f + (0.98f * MathF.Max(0, x - 0.026f)) : 0.742f + (0.72f * MathF.Max(0, x - 0.03f));
                float briefs = MathF.Min((p.Z - leg) * 0.72f, 0.94f - p.Z);
                most = MathF.Max(most, briefs + Tear(p, 0.008f));
            }
            return most;
        }

        /// <summary>
        /// The clothes made: worn close, her skin's triangles inside <see cref="Covered"/>, cut along its
        /// edge and lifted off her, creased a little; hanging, the skirt and the strips, cut along their
        /// torn hems and holes. Their points and triangles are put after her skin's.
        /// </summary>
        private void Dress()
        {
            SkinPoints = Points.Length;
            SkinTriangles = Triangles.Length / 3;
            var worn = Worn;
            var random = new Random(23);
            var cut = new List<(int From, int To, float Share)>();
            var hem = new List<float>();
            var triangles = new List<int>();

            // Worn close.
            var inside = new float[SkinPoints];
            for (int i = 0; i < SkinPoints; i++)
                inside[i] = Covered(Points[i], Normals[i]);
            worn.Shadow = new float[SkinPoints];
            for (int i = 0; i < SkinPoints; i++)
                worn.Shadow[i] = 0.8f * Math.Clamp(1 + (inside[i] / 0.011f), 0, 1);
            Clip(Triangles.Length / 3, t => (Triangles[t * 3], Triangles[(t * 3) + 1], Triangles[(t * 3) + 2]), inside, 0.006f, cut, hem, triangles);
            int close = cut.Count;
            worn.FirstLoose = SkinPoints + close;

            // Hanging.
            var rest = new List<Vector3>();
            var bone = new List<int>();
            var free = new List<float>();
            var caught = new List<float>();
            var threads = new List<(int, int, float, float)>();
            var pins = new List<(int, int, int, int, float, float, float, float)>();
            Skirt(random, rest, bone, free, caught, threads, pins, cut, hem, triangles);
            Shreds(random, rest, bone, free, caught, threads, pins, cut, hem, triangles);
            worn.Rest = [.. rest];
            worn.Bone = [.. bone];
            worn.Free = [.. free];
            worn.Catch = [.. caught];
            worn.Pulls = [.. threads.Where(thread => free[thread.Item1] + free[thread.Item2] > 0).Select(thread =>
            {
                var (a, b, length, firm) = thread;
                float both = free[a] + free[b];
                return (a, b, length, firm * free[a] / both, firm * free[b] / both);
            })];
            worn.Pins = [.. pins];
            worn.Cut = [.. cut];
            worn.Hem = [.. hem];

            // Her hips, thighs and trunk, for the cloth to lie on: a point in each cube of 27 millimetres.
            var taken = new HashSet<(int, int, int)>();
            var body = new List<int>();
            for (int i = 0; i < SkinPoints; i++)
            {
                var p = Points[i];
                if (p.Z < 0.36f || p.Z > 1.3f || BoneA[i] is not (Pelvis or Belly or Chest or ThighL or ThighR) || BoneB[i] is UpperL or UpperR)
                    continue;
                if (taken.Add(((int)MathF.Floor(p.X / 0.027f), (int)MathF.Floor(p.Y / 0.027f), (int)MathF.Floor(p.Z / 0.027f))))
                    body.Add(i);
            }
            worn.Body = [.. body];

            // The clothes' points with hers. The loose cloth's are placed by its motion; here only as cut, for
            // the lines over it.
            int all = SkinPoints + cut.Count, before = SkinPoints;
            if (all > ushort.MaxValue)
                throw new InvalidDataException($"The clothes have too many points: {cut.Count}.");
            Array.Resize(ref Points, all);
            Array.Resize(ref Normals, all);
            Array.Resize(ref BoneA, all);
            Array.Resize(ref BoneB, all);
            Array.Resize(ref Weight, all);
            Array.Resize(ref Expressive, all);
            var mouth = MouthIn;
            Array.Resize(ref mouth, all);
            MouthIn = mouth;
            var fine = new Vector3[worn.FineCount];
            foreach (var piece in worn.Pieces)
                piece.Refine(worn.Rest, fine, 0, 1);
            for (int i = 0; i < cut.Count; i++)
            {
                var (a, b, share) = cut[i];
                int to = before + i;
                if (i >= close)
                {
                    Points[to] = Vector3.Lerp(fine[a], fine[b], share);
                    Normals[to] = Vector3.UnitY;
                    continue;
                }
                var p = Vector3.Lerp(Points[a], Points[b], share);
                var normal = Vector3.Normalize(Vector3.Lerp(Normals[a], Normals[b], share));
                float crease = (0.0011f * Noise(p.X * 95, p.Y * 95, p.Z * 95)) + (0.0009f * Noise(p.X * 45, p.Y * 45, (p.Z * 110) + 3));
                Points[to] = p + (normal * (0.0042f + crease));
                Normals[to] = normal;
                int like = share < 0.5f ? a : b;
                (BoneA[to], BoneB[to]) = (BoneA[like], BoneB[like]);
                Weight[to] = BoneA[a] == BoneA[b] && BoneB[a] == BoneB[b] ? float.Lerp(Weight[a], Weight[b], share) : Weight[like];
            }
            int skinCorners = Triangles.Length;
            Array.Resize(ref Triangles, skinCorners + triangles.Count);
            Array.Resize(ref Cells, Triangles.Length / 3);
            for (int i = 0; i < triangles.Count; i++)
                Triangles[skinCorners + i] = (ushort)(before + triangles[i]);
            // What is worn close catches the light on its creases.
            var sum = new Vector3[close];
            for (int t = SkinTriangles; t < Cells.Length; t++)
            {
                int a = Triangles[t * 3], b = Triangles[(t * 3) + 1], c = Triangles[(t * 3) + 2];
                var m = (Points[a] + Points[b] + Points[c]) / 3 / 0.03f;
                Cells[t] = ((int)MathF.Floor(m.X) * 92837111) ^ ((int)MathF.Floor(m.Y) * 689287499) ^ ((int)MathF.Floor(m.Z) * 283923481);
                if (a >= worn.FirstLoose)
                    continue;
                var n = Vector3.Cross(Points[b] - Points[a], Points[c] - Points[a]) * Winding;
                sum[a - before] += n;
                sum[b - before] += n;
                sum[c - before] += n;
            }
            for (int i = 0; i < close; i++)
            {
                if (sum[i].LengthSquared() > 1e-14f)
                    Normals[before + i] = Vector3.Normalize(Vector3.Normalize(sum[i]) + (0.4f * Normals[before + i]));
            }

            // Threads hanging out where it is torn, more of them from the loose cloth.
            var fray = new List<(int, float, float)>();
            for (int i = 0; i < cut.Count; i++)
            {
                if (cut[i].From == cut[i].To || random.NextDouble() > (i < close ? 0.1 : 0.17))
                    continue;
                float seed = (float)random.NextDouble();
                fray.Add((before + i, i < close ? 0.006f + (0.016f * seed * seed) : 0.01f + (0.05f * seed * seed), seed));
            }
            worn.Fray = [.. fray];
        }

        /// <summary>
        /// Triangles cut along where <paramref name="inside"/> is 0, what is above it kept: points added to
        /// <paramref name="cut"/>, corners to <paramref name="triangles"/>.
        /// </summary>
        /// <param name="edge">How far in from a cut the hem is lit, in metres.</param>
        private static void Clip(int count, Func<int, (int, int, int)> corners, float[] inside, float edge,
            List<(int From, int To, float Share)> cut, List<float> hem, List<int> triangles)
        {
            var points = new Dictionary<(int, int), int>();
            int Point(int a, int b)
            {
                // On a cut from the corner in the cloth to the one outside it.
                if (inside[a] < inside[b])
                    (a, b) = (b, a);
                if (points.TryGetValue((a, b), out int known))
                    return known;
                float share = a == b ? 0 : Math.Clamp(inside[a] / (inside[a] - inside[b]), 0, 1);
                cut.Add((a, b, share));
                hem.Add(a == b ? Math.Clamp(1 - (inside[a] / edge), 0, 1) : 1);
                return points[(a, b)] = cut.Count - 1;
            }
            Span<int> kept = stackalloc int[4];
            for (int t = 0; t < count; t++)
            {
                var (c0, c1, c2) = corners(t);
                ReadOnlySpan<int> three = [c0, c1, c2];
                int n = 0;
                for (int k = 0; k < 3; k++)
                {
                    int a = three[k], b = three[(k + 1) % 3];
                    if (inside[a] > 0)
                        kept[n++] = Point(a, a);
                    if (inside[a] > 0 != inside[b] > 0)
                        kept[n++] = Point(a, b);
                }
                for (int k = 2; k < n; k++)
                {
                    triangles.Add(kept[0]);
                    triangles.Add(kept[k - 1]);
                    triangles.Add(kept[k]);
                }
            }
        }

        /// <summary>Where a line out from her middle at height <paramref name="z"/>, toward
        /// <paramref name="angle"/> - 0 in front, a quarter of a turn to her left - comes out of her skin.</summary>
        private (int A, int B, int C, float Wa, float Wb, float Wc, Vector3 At) Skin(float angle, float z, float widest)
        {
            var origin = new Vector3(0, -0.02f, z);
            var way = new Vector3(MathF.Sin(angle), -MathF.Cos(angle), 0);
            (int, int, int, float, float, float, Vector3) best = (0, 0, 0, 1, 0, 0, origin + (way * 0.12f));
            float far = 0;
            for (int t = 0; t < SkinTriangles; t++)
            {
                int a = Triangles[t * 3], b = Triangles[(t * 3) + 1], c = Triangles[(t * 3) + 2];
                var pa = Points[a];
                if (MathF.Abs(pa.Z - z) > 0.03f)
                    continue;
                var ab = Points[b] - pa;
                var ac = Points[c] - pa;
                var h = Vector3.Cross(way, ac);
                float det = Vector3.Dot(ab, h);
                if (MathF.Abs(det) < 1e-12f)
                    continue;
                var s = origin - pa;
                float u = Vector3.Dot(s, h) / det;
                var q = Vector3.Cross(s, ab);
                float v = Vector3.Dot(way, q) / det, l = Vector3.Dot(ac, q) / det;
                if (u < -1e-4f || v < -1e-4f || u + v > 1.0001f || l <= far || l > widest)
                    continue;
                far = l;
                best = (a, b, c, 1 - u - v, u, v, origin + (way * l));
            }
            return best;
        }

        /// <summary>The skirt: hung from the belt, wider toward the hem so that it falls in folds, short; its
        /// hem torn, longer in tails here and there, ripped up from below, with holes worn in it.</summary>
        private void Skirt(Random random, List<Vector3> rest, List<int> bone, List<float> free, List<float> caught,
            List<(int, int, float, float)> threads, List<(int, int, int, int, float, float, float, float)> pins,
            List<(int, int, float)> cut, List<float> hem, List<int> triangles)
        {
            const int cols = 72, rows = 12, fineCols = 216, fineRows = 42;
            const float length = 0.31f, top = 0.93f, wider = 0.95f;
            float R() => (float)random.NextDouble();
            var piece = new Piece { First = rest.Count, Cols = cols, Rows = rows, Round = true, FineFirst = Worn.FineCount, FineCols = fineCols, FineRows = fineRows };
            Worn.Pieces.Add(piece);
            Worn.FineCount += fineCols * fineRows;

            float around = 0;
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    float angle = MathF.Tau * c / cols;
                    if (r == 0)
                    {
                        var on = Skin(angle, top, 0.21f);
                        pins.Add((rest.Count, on.A, on.B, on.C, on.Wa, on.Wb, on.Wc, 0.009f + (0.008f * MathF.Cos(MathF.Tau * c / 4.5f))));
                        rest.Add(on.At);
                    }
                    else
                    {
                        var above = rest[piece.At(c, 0)];
                        var outward = new Vector3(MathF.Sin(angle), -MathF.Cos(angle), 0);
                        float down = length * r / (rows - 1);
                        rest.Add(above + (outward * (0.008f + (down * 0.6f) + (0.012f * MathF.Cos(MathF.Tau * c / 4.5f)))) - new Vector3(0, 0, down * 0.8f));
                    }
                    bone.Add(Pelvis);
                    free.Add(r == 0 ? 0 : 1);
                    caught.Add(4 + (4f * r / rows));
                }
            }
            for (int c = 0; c < cols; c++)
                around += Vector3.Distance(rest[piece.At(c, 0)], rest[piece.At(c + 1, 0)]);

            // Ripped up from the hem between two columns, some nearly to the belt.
            var rips = new Dictionary<int, float>();
            while (rips.Count < 11)
                rips.TryAdd(random.Next(cols), 0.045f + (0.13f * R()));
            float step = length / (rows - 1);
            for (int r = 0; r < rows; r++)
            {
                float wide = around / cols * (1 + (wider * r / (rows - 1)));
                for (int c = 0; c < cols; c++)
                {
                    int i = piece.At(c, r);
                    bool whole = !rips.TryGetValue(c, out float from) || r * step < from;
                    if (r > 0 && whole)
                        threads.Add((i, piece.At(c + 1, r), wide, 0.9f));
                    if (r + 1 >= rows)
                        continue;
                    threads.Add((i, piece.At(c, r + 1), step, 1));
                    if (whole)
                    {
                        float slant = MathF.Sqrt((wide * wide) + (step * step));
                        threads.Add((i, piece.At(c + 1, r + 1), slant, 0.35f));
                        threads.Add((piece.At(c + 1, r), piece.At(c, r + 1), slant, 0.35f));
                    }
                    if (r + 2 < rows)
                        threads.Add((i, piece.At(c, r + 2), step * 2, 0.5f));
                }
            }

            var tails = new (float At, float Long, float Wide)[] { (0.09f, 0.075f, 0.02f), (0.31f, 0.09f, 0.028f), (0.46f, 0.06f, 0.018f), (0.63f, 0.085f, 0.024f), (0.86f, 0.095f, 0.022f) };
            var holes = new (float U, float V, float Size)[13];
            for (int i = 0; i < holes.Length; i++)
                holes[i] = (R(), 0.045f + (0.12f * R()), 0.004f + (0.011f * R() * R()));
            var inside = new float[Worn.FineCount];
            for (int r = 0; r < fineRows; r++)
            {
                float v = length * r / (fineRows - 1);
                float wide = around * (1 + (wider * v / length));
                for (int c = 0; c < fineCols; c++)
                {
                    float u = (float)c / fineCols;
                    // Round her, so that the noise meets itself.
                    float ux = MathF.Cos(MathF.Tau * u), uy = MathF.Sin(MathF.Tau * u);
                    float end = 0.19f + (0.022f * MathF.Sin((MathF.Tau * u) + 0.9f)) + (0.026f * Noise(ux * 3.1f, uy * 3.1f, 2)) + (0.02f * Noise(ux * 11, uy * 11, 5))
                                + (0.014f * Noise(ux * 32, uy * 32, 8)) - (0.05f * MathF.Max(0, Noise(ux * 17, uy * 17, 14) - 0.5f));
                    foreach (var tail in tails)
                    {
                        float off = MathF.Abs(u - tail.At);
                        off = MathF.Min(off, 1 - off) / tail.Wide;
                        end += tail.Long * MathF.Max(0, 1 - off);
                    }
                    float f = MathF.Min(end, length - 0.002f) - v;
                    foreach (var (col, from) in rips)
                    {
                        float off = MathF.Abs(u - ((col + 0.5f) / cols));
                        off = MathF.Min(off, 1 - off) * wide;
                        if (v > from - 0.02f)
                            f = MathF.Min(f, off - (MathF.Max(0, v - from) * 0.075f) + (0.0015f * Noise(v * 160, col)) - (v > from ? 0.0008f : -(from - v)));
                    }
                    foreach (var hole in holes)
                    {
                        float off = MathF.Abs(u - hole.U);
                        off = MathF.Min(off, 1 - off) * wide;
                        float dv = (v - hole.V) * 0.7f;
                        f = MathF.Min(f, MathF.Sqrt((off * off) + (dv * dv)) - hole.Size + (0.003f * Noise(off * 200, v * 200, hole.U * 90)));
                    }
                    inside[piece.FineFirst + (r * fineCols) + c] = f;
                }
            }
            Clip(piece, inside, cut, hem, triangles);
        }

        private static void Clip(Piece piece, float[] inside, List<(int, int, float)> cut, List<float> hem, List<int> triangles)
        {
            int cells = piece.Round ? piece.FineCols : piece.FineCols - 1;
            Clip(cells * (piece.FineRows - 1) * 2, t =>
            {
                int c = t / 2 % cells, r = t / 2 / cells;
                int a = piece.FineAt(c, r), b = piece.FineAt(c + 1, r), d = piece.FineAt(c, r + 1), e = piece.FineAt(c + 1, r + 1);
                return t % 2 == 0 ? (a, b, e) : (a, e, d);
            }, inside, 0.007f, cut, hem, triangles);
        }

        /// <summary>Strips torn loose: long ones from the belt over the skirt, shorter ones from the band under
        /// the cups and from its knot behind her.</summary>
        private void Shreds(Random random, List<Vector3> rest, List<int> bone, List<float> free, List<float> caught,
            List<(int, int, float, float)> threads, List<(int, int, int, int, float, float, float, float)> pins,
            List<(int, int, float)> cut, List<float> hem, List<int> triangles)
        {
            // Where round her, how high, how long, how wide, and the bone that carries it.
            (float Turn, float Z, float Long, float Wide, int Bone, float Widest)[] strips =
            [
                (0.055f, 0.928f, 0.25f, 0.017f, Pelvis, 0.21f), (0.17f, 0.93f, 0.34f, 0.02f, Pelvis, 0.21f), (0.235f, 0.926f, 0.23f, 0.013f, Pelvis, 0.21f),
                (0.44f, 0.93f, 0.28f, 0.016f, Pelvis, 0.21f), (0.6f, 0.928f, 0.31f, 0.018f, Pelvis, 0.21f), (0.78f, 0.93f, 0.36f, 0.027f, Pelvis, 0.21f), (0.9f, 0.927f, 0.2f, 0.013f, Pelvis, 0.21f),
                (0.075f, 1.244f, 0.1f, 0.011f, Belly, 0.165f), (0.16f, 1.245f, 0.15f, 0.013f, Belly, 0.165f), (0.86f, 1.244f, 0.13f, 0.012f, Belly, 0.165f),
                (0.485f, 1.246f, 0.24f, 0.013f, Belly, 0.165f), (0.515f, 1.246f, 0.19f, 0.012f, Belly, 0.165f),
            ];
            const int cols = 2, rows = 10, fineCols = 5, fineRows = 40;
            foreach (var (turn, z, length, wide, by, widest) in strips)
            {
                var piece = new Piece { First = rest.Count, Cols = cols, Rows = rows, FineFirst = Worn.FineCount, FineCols = fineCols, FineRows = fineRows };
                Worn.Pieces.Add(piece);
                Worn.FineCount += fineCols * fineRows;
                float step = length / (rows - 1), angle = MathF.Tau * turn;
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        if (r == 0)
                        {
                            var on = Skin(angle + ((c - 0.5f) * wide / 0.14f), z, widest);
                            pins.Add((rest.Count, on.A, on.B, on.C, on.Wa, on.Wb, on.Wc, 0.009f));
                            rest.Add(on.At);
                        }
                        else
                        {
                            rest.Add(rest[piece.At(c, 0)] + new Vector3(MathF.Sin(angle) * 0.35f * step * r, -MathF.Cos(angle) * 0.35f * step * r, -0.93f * step * r));
                        }
                        bone.Add(by);
                        free.Add(r == 0 ? 0 : 1);
                        caught.Add(8 + (4f * r / rows));
                    }
                }
                float slant = MathF.Sqrt((wide * wide) + (step * step));
                for (int r = 0; r < rows; r++)
                {
                    int a = piece.At(0, r), b = piece.At(1, r);
                    if (r > 0)
                        threads.Add((a, b, wide, 1));
                    if (r + 1 < rows)
                    {
                        threads.Add((a, piece.At(0, r + 1), step, 1));
                        threads.Add((b, piece.At(1, r + 1), step, 1));
                        threads.Add((a, piece.At(1, r + 1), slant, 0.5f));
                        threads.Add((b, piece.At(0, r + 1), slant, 0.5f));
                    }
                    if (r + 2 < rows)
                    {
                        threads.Add((a, piece.At(0, r + 2), step * 2, 0.05f));
                        threads.Add((b, piece.At(1, r + 2), step * 2, 0.05f));
                    }
                }
                var inside = new float[Worn.FineCount];
                float own = (float)random.NextDouble() * 50;
                for (int r = 0; r < fineRows; r++)
                {
                    float v = length * r / (fineRows - 1), share = v / length;
                    // Narrower toward its end, torn to a point.
                    float half = wide * 0.5f * MathF.Min(1, 2.6f * (1 - share)) * (0.86f - (0.25f * share));
                    for (int c = 0; c < fineCols; c++)
                    {
                        float u = (((float)c / (fineCols - 1)) - 0.5f) * wide;
                        float side = u < 0 ? own : own + 20;
                        inside[piece.FineFirst + (r * fineCols) + c] =
                            half - MathF.Abs(u) + (wide * 0.16f * Noise(v * 60, side)) + (wide * 0.1f * Noise(v * 170, side + 7)) - 0.0002f;
                    }
                }
                Clip(piece, inside, cut, hem, triangles);
            }
        }
    }
}
