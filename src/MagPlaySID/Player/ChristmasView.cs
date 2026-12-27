using System.Numerics;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// The music as Christmas Eve over a big city in the snow: Santa in his sleigh behind nine reindeer,
/// flying on over a street of houses while the camera goes round him from one angle to the next.
/// On a beat he throws a parcel; it falls into a chimney ahead a whole number of beats later, and
/// that house lights up. The bass makes him fly faster and the reindeer gallop, the strings of
/// lights and the towers' windows follow the eight bands, and the camera moves on with a beat.
/// Someone with a joystick or gamepad can fly him, and drop the parcels: the game is in ChristmasView.Game.cs.
/// The sky and the towers are one shader (<see cref="SkySource"/>), the streets another laid over it
/// (<see cref="CitySource"/>), the sleigh and the parcels a third (<see cref="TeamSource"/>): each pixel's ray is followed until it meets something. The snow and
/// the golden dust are streaks of light over both.
/// The world is measured in metres: x to the right across the street, y up, z on along the street.
/// Without a graphics card it is a plain winter night: roofs, falling snow and the sleigh's lights.
/// </summary>
internal sealed partial class ChristmasView : ShaderMeterView
{
    private static readonly SKRuntimeEffect? Reach = Compile(ReachSource), City = Compile(CitySource), Sky = Compile(SkySource), Team = Compile(TeamSource), Finish = Compile(FilmSource);

    /// <summary>Drawn in <see cref="DrawSelf"/>, not by the base's one shader.</summary>
    protected override SKRuntimeEffect? Effect => null;

    /// <summary>The length of a house's lot along the street, the distance from the middle of the
    /// street to the middle of a house: as in the shader.</summary>
    private const float Lot = 18, HouseAt = 17;

    /// <summary>The blocks the towers stand on, and the distance between two cars in a lane.</summary>
    private const float Block = 26, CarsApart = 36;

    private const int Parcels = 4, Gifts = 6;

    protected override bool DrawSelf(SKCanvas canvas, GRContext? gpu, float width, float height, Look look)
    {
        bool filmed = !(gpu is null || Sky is null || Reach is null || City is null || Team is null || Finish is null);
        float before = _now;
        Fly(look, filmed);
        Film(width / height);
        if (filmed)
        {
            Filmed(canvas, gpu!, width, height, look);
            Board(canvas, width, height, _now - before);
        }
        else
            Plain(canvas, width, height, look);
        return true;
    }

    // ---------------------------------------------------------------------------------------------
    // The sleigh and its parcels.

    private struct Parcel
    {
        /// <summary>Dropped by the player: Side is 0 when it will miss, OnCar tells that it comes down on a car,
        /// and Speed is how fast it goes on.</summary>
        public bool Alive, ByHand, OnCar;
        public float Thrown, Takes, Colour, Speed;
        public double Z;
        public Vector3 From;
        public int Cell, Side;
    }

    /// <summary>A house that has had its parcel.</summary>
    private struct Gift
    {
        public int Cell, Side;
        public float At;
    }

    private readonly Parcel[] _parcels = new Parcel[Parcels];
    private readonly Gift[] _gifts = new Gift[Gifts];
    private int _nextGift;
    private readonly Random _random = new();
    private double _last = double.NaN, _z = 40;
    private float _now, _speed = 14, _gallop, _lastBeat, _beatAt = -10, _beatGap = 0.5f, _thrownAt = -10, _kick;
    private float _bassSlow, _highSlow;

    /// <summary>The sleigh's way through the air, by how far along the street it is: swinging from
    /// the one row of houses to the other.</summary>
    private static Vector2 Way(double z) => new(
        (float)((11.5 * Math.Sin(z * 0.033)) + (2.5 * Math.Sin(z * 0.081))),
        (float)(16.8 + (1.5 * Math.Sin(z * 0.047)) + (0.6 * Math.Sin(z * 0.13))));

    private int Cell0 => (int)Math.Floor(_z / Lot);

    /// <summary>Where things are is told to the shader from the lot the sleigh is over, so the
    /// numbers stay small however far it has flown.</summary>
    private double Origin => Cell0 * (double)Lot;

    private Vector3 Sleigh
    {
        get
        {
            var way = At(_z);
            return new Vector3(way.X, way.Y + (0.25f * MathF.Sin(_now * 1.7f)) + (0.35f * _kick), (float)(_z - Origin));
        }
    }

    /// <summary>The kind of house on a lot, 0-4: the shader works it out the same way.</summary>
    private static int KindOf(int cell, int side) => (((cell * 7) + (side > 0 ? 3 : 0)) % 5 + 5) % 5;

    /// <summary>The houses come again after so many lots, to the shader: a multiple of all that <see cref="KindOf"/> and
    /// <see cref="Shuffled"/> count by, so nothing changes there.</summary>
    private const int Round = 970;

    private static int Whole(int a, int b) => ((a % b) + b) % b;

    /// <summary>A whole number under 97 out of another: as if by chance, but the same every time, and small enough
    /// for the shader to get the very same.</summary>
    private static int Shuffled(int x)
    {
        x = Whole(x, 97);
        return ((34 * x) + 1) * x % 97;
    }

    /// <summary>The top of a house's chimney: anywhere on its roof, lower the further down the roof it stands. The
    /// shader works it out the same way.</summary>
    private Vector3 Chimney(int cell, int side)
    {
        int kind = KindOf(cell, side), a = Shuffled((cell * 29) + (side > 0 ? 41 : 0)), b = Shuffled(a + (cell * 13) + 7);
        float across = ((a / 48f) - 1) * 3.7f, along = ((b / 48f) - 1) * 4.6f;
        float off = kind <= 2 ? Math.Abs(across) / 5.2f : Math.Abs(along) / 6.2f;
        return new Vector3(side * (HouseAt + across), (kind % 2 == 1 ? 7.2f : 4.6f) + 4.2f - (2.2f * off), (float)(((cell + 0.5) * Lot) - Origin) + along);
    }

    /// <summary>Whether a house's chimney is one of gold, about one in seven: worth more in the game, and gold to be
    /// seen only there.</summary>
    private static bool Golden(int cell, int side)
    {
        int a = Shuffled((cell * 29) + (side > 0 ? 41 : 0)), b = Shuffled(a + (cell * 13) + 7);
        return Shuffled(b + (cell * 5) + 3) < 13;
    }

    private void Fly(Look look, bool playable)
    {
        float step = double.IsNaN(_last) ? 0 : (float)Math.Clamp(look.Time - _last, 0, 0.1);
        _last = look.Time;
        _now += step;
        _bassSlow += (look.Bass - _bassSlow) * (1 - MathF.Exp(-step / 0.5f));
        _highSlow += (look.High - _highSlow) * (1 - MathF.Exp(-step / 0.3f));
        var (stick, drop) = playable && step > 0 ? Hands() : default;
        // A little slower with a player, who has to aim.
        _speed += ((_playing ? 11 + (5 * _bassSlow) : 12.5f + (9 * _bassSlow)) - _speed) * (1 - MathF.Exp(-step / 1.2f));
        double was = _z;
        _z += _speed * step;
        Steer(stick, was, step);
        Meet();
        _gallop += step * (5.5f + (0.28f * _speed));
        _kick += (look.Beat - _kick) * (1 - MathF.Exp(-step / (look.Beat > _kick ? 0.06f : 0.25f)));
        bool beat = step > 0 && look.Beat > _lastBeat + 0.2f;
        _lastBeat = look.Beat;

        for (int i = 0; i < _parcels.Length; i++)
        {
            ref var parcel = ref _parcels[i];
            if (parcel.Alive && _now - parcel.Thrown >= parcel.Takes)
            {
                parcel.Alive = false;
                if (parcel.ByHand)
                    Down(parcel);
                if (parcel.Side == 0)
                    continue;
                _gifts[_nextGift] = new Gift { Cell = parcel.Cell, Side = parcel.Side, At = _now };
                _nextGift = (_nextGift + 1) % Gifts;
            }
        }
        if (_playing && drop)
            Drop();
        Aim(step);
        if (!beat)
            return;
        float gap = _now - _beatAt;
        if (gap is > 0.25f and < 1.5f)
            _beatGap += (gap - _beatGap) * 0.4f;
        _beatAt = _now;
        if (_playing)
            return;
        if (_now - _shotAt > 7.5f)
            NextShot();
        Throw();
    }

    /// <summary>A parcel off to the chimney it can reach on a beat to come.</summary>
    private void Throw()
    {
        int free = Array.FindIndex(_parcels, p => !p.Alive);
        if (free < 0 || _now - _thrownAt < 0.55f)
            return;
        float takes = _beatGap * MathF.Ceiling(1.15f / Math.Max(0.25f, _beatGap));
        // It keeps the sleigh's speed, so it comes down about as far on as the sleigh will be.
        double landing = _z + (_speed * takes);
        int side = At(landing).X >= 0 ? 1 : -1, cell = (int)Math.Floor(landing / Lot);
        if (Had(cell, side))
        {
            // That house has one on its way: the next, or the one over the street.
            if (!Had(cell + 1, side))
                cell++;
            else if (!Had(cell, -side))
                side = -side;
            else
                return;
        }
        _thrownAt = _now;
        _parcels[free] = new Parcel
        {
            Alive = true,
            Thrown = _now,
            Takes = takes,
            Colour = _random.Next(5),
            Z = _z,
            From = Sleigh with { Z = 0 } + new Vector3(side * 0.9f, 1.9f, -0.2f),
            Cell = cell,
            Side = side,
        };
    }

    private bool Had(int cell, int side)
    {
        foreach (var parcel in _parcels)
            if (parcel.Alive && parcel.Cell == cell && parcel.Side == side)
                return true;
        foreach (var gift in _gifts)
            if (gift.At > 0 && gift.Cell == cell && gift.Side == side)
                return true;
        return false;
    }

    private Vector3 ParcelAt(in Parcel parcel, float u)
    {
        if (parcel.ByHand)
        {
            var falls = Falling(parcel, u * parcel.Takes);
            // One that goes in finds the middle of the chimney on its way down.
            return parcel.Side == 0 ? falls : falls + ((Chimney(parcel.Cell, parcel.Side) - Falling(parcel, parcel.Takes)) * u * u);
        }
        var from = parcel.From with { Z = parcel.From.Z + (float)(parcel.Z - Origin) };
        var to = Chimney(parcel.Cell, parcel.Side);
        var at = Vector3.Lerp(from, to, u);
        // Up out of the hand, then falling faster and faster.
        at.Y = from.Y + ((to.Y - from.Y) * u * u) + (3.2f * u * (1 - u));
        return at;
    }

    // ---------------------------------------------------------------------------------------------
    // The camera.

    /// <summary>Where the camera is from the sleigh: the angle round it, 180 behind it and 0 ahead of
    /// it, the angle over it, and how far away; where it looks along the team, and how closely.</summary>
    private readonly record struct Shot(float Round, float Over, float Away, float Along, float Close);

    private static readonly Shot[] Shots =
    [
        new(187, 7.5f, 20, 9, 1.25f), // Behind, the street going on before him.
        new(130, 4, 16, 4.5f, 1.25f), // Beside and behind.
        new(200, 40, 24, 7, 1.3f), // High over him: the roofs and the chimneys.
        new(38, 6, 15.5f, 5, 1.3f), // From before the team, looking back.
        new(163, 11, 31, 12, 1.35f), // Far off: the whole city.
        new(238, 7, 8, 1.2f, 1.25f), // Close to Santa.
        new(266, 8, 16, 5, 1.3f), // From the side.
        new(170, 24, 20, 7.5f, 1.2f), // Over his shoulder, down on the houses.
        new(325, 14, 17, 5, 1.3f), // From before, the other side.
    ];

    /// <summary>The order the shots come in: behind him, where the houses go by, every other time.</summary>
    private static readonly int[] Order = [0, 1, 2, 5, 7, 3, 4, 6, 0, 8];

    private Shot _shot = Shots[0], _shotFrom = Shots[0];
    private int _shotNumber;
    private float _shotAt, _shotTakes = 3.2f;
    private Vector3 _eye, _ahead, _right, _up;
    private float _focal = 1.3f;

    private void NextShot()
    {
        _shotFrom = Now();
        _shotNumber = (_shotNumber + 1) % Order.Length;
        _shot = Shots[Order[_shotNumber]];
        _shotAt = _now;
        _shotTakes = 3.2f;
    }

    /// <summary>The shot now: moving over from the last for some seconds, then drifting slowly.</summary>
    private Shot Now()
    {
        float u = Math.Clamp((_now - _shotAt) / _shotTakes, 0, 1), k = u * u * u * ((u * ((u * 6) - 15)) + 10);
        float round = _shot.Round - _shotFrom.Round;
        round -= 360 * MathF.Round(round / 360);
        float Mix(float a, float b) => a + ((b - a) * k);
        return new Shot(_shotFrom.Round + (round * k), Mix(_shotFrom.Over, _shot.Over),
            // Out a little on the way round, so as not to go through the team.
            Mix(_shotFrom.Away, _shot.Away) + (5 * MathF.Sin(MathF.PI * k) * Math.Min(1, Math.Abs(round) / 90)),
            Mix(_shotFrom.Along, _shot.Along), Mix(_shotFrom.Close, _shot.Close));
    }

    private void Film(float aspect)
    {
        var shot = Now();
        // It wanders a little, hardly at all while someone aims.
        float wander = 1 - (0.85f * _calm);
        float round = (shot.Round + (9 * wander * MathF.Sin(_now * 0.21f))) * MathF.PI / 180;
        float over = (shot.Over + (3 * wander * MathF.Sin(_now * 0.17f))) * MathF.PI / 180;
        var sleigh = Sleigh;
        // It follows the sleigh's swinging a little late, so the sleigh moves in the picture too.
        var behind = At(_z - 5);
        var at = new Vector3((sleigh.X * 0.55f) + (behind.X * 0.45f), (sleigh.Y * 0.6f) + (behind.Y * 0.4f) + 0.9f, sleigh.Z + shot.Along);
        at.X += ((sleigh.X * CameraToSide) - at.X) * _calm;
        // In a low, wide picture the player is shown more of the street, from further off.
        float wide = Math.Max(1, aspect / 2.2f), away = shot.Away * (1 + (0.3f * _calm * Math.Min(1, wide - 1)));
        _eye = at + (away * new Vector3(MathF.Sin(round) * MathF.Cos(over), MathF.Sin(over), MathF.Cos(round) * MathF.Cos(over)));
        _eye.Y = Math.Max(_eye.Y, 13.2f);
        // Looking a little over him, for the sky and the city ahead.
        _ahead = Vector3.Normalize(at + new Vector3(0, shot.Away * 0.085f * MathF.Cos(over * 2), 0) - _eye);
        // Leaning a little into the turns.
        float lean = (At(_z + 6).X - At(_z - 6).X) * -0.006f * MathF.Cos(round);
        _right = Vector3.Normalize(Vector3.Cross(new Vector3(lean, 1, 0), _ahead));
        _up = Vector3.Cross(_ahead, _right);
        // In a low, wide picture closer, or its ends would be drawn out.
        _focal = shot.Close * MathF.Pow(wide, 0.5f - (0.25f * _calm)) * (1 + (0.02f * _kick)) * Math.Min(1, 0.45f + (0.35f * aspect));
    }

    private bool Project(Vector3 p, float width, float height, out float x, out float y, out float depth)
    {
        var d = p - _eye;
        depth = Vector3.Dot(d, _ahead);
        x = y = 0;
        if (depth < 0.35f)
            return false;
        x = (width / 2) + (Vector3.Dot(d, _right) / depth * _focal * height);
        y = (height / 2) - (Vector3.Dot(d, _up) / depth * _focal * height);
        return true;
    }

    // ---------------------------------------------------------------------------------------------
    // The snow in the air and the golden dust.

    private readonly LightStreaks _streaks = new();

    private static SKColor Light(float r, float g, float b, float bright) =>
        new((byte)Math.Clamp(r * bright * 255, 0, 255), (byte)Math.Clamp(g * bright * 255, 0, 255), (byte)Math.Clamp(b * bright * 255, 0, 255));

    private static float Wrap(double v, float size) => (float)(v - (size * Math.Floor(v / size)));

    /// <summary>Snowflakes in a box of air round the camera - one that leaves it at one side comes in
    /// at the other - and dust off the sleigh, and sparks where a parcel has just come down.</summary>
    private void Air(float width, float height, int flakes)
    {
        _streaks.Clear();
        const int points = LightStreaks.Points;
        Span<SKPoint> at = stackalloc SKPoint[points];
        Span<SKColor> colours = stackalloc SKColor[points];

        const float box = 26;
        var centre = _eye + (_ahead * box * 0.45f);
        double originZ = Origin;
        for (int i = 0; i < flakes; i++)
        {
            float h1 = LightStreaks.Hash(i * 3), h2 = LightStreaks.Hash((i * 3) + 1), h3 = LightStreaks.Hash((i * 3) + 2);
            float sway = MathF.Sin((_now * (0.7f + h1)) + (i * 1.7f)) * 0.5f;
            // Falling slowly, the wind taking them a little; in the world, so the camera flies past them.
            var p = new Vector3(
                centre.X - (box / 2) + Wrap((h1 * box) + sway + (_now * 0.5f) - centre.X + (box / 2), box),
                centre.Y - (box / 2) + Wrap((h2 * box) - (_now * (1.1f + (0.8f * h3))) - centre.Y + (box / 2), box),
                centre.Z - (box / 2) + Wrap((h3 * box) + (sway * 0.6f) - originZ - centre.Z + (box / 2), box));
            if (!Project(p, width, height, out float x, out float y, out float depth) || depth < 1.2f)
                continue;
            // As long as the camera's film sees it move.
            Project(p + new Vector3(0, 0.02f, _speed * 0.006f), width, height, out float x2, out float y2, out _);
            float bright = Math.Min(1, (depth - 1.2f) / 2) * Math.Clamp((box * 0.95f - depth) / 8, 0, 1) * (0.45f + (0.5f * h2));
            float half = Math.Max(1.4f, (0.036f + (0.05f * h1 * h1)) * _focal * height / depth);
            for (int k = 0; k < points; k++)
            {
                float along = k / (points - 1f);
                at[k] = new SKPoint(x + ((x2 - x) * along), y + ((y2 - y) * along));
                colours[k] = Light(0.86f, 0.93f, 1, bright * (1 - (0.6f * along)));
            }
            _streaks.Add(at, colours, half);
        }

        // The dust: let go along the sleigh's way, sinking and going out behind it.
        for (int i = 0; i < 150; i++)
        {
            float life = 1.7f, h1 = LightStreaks.Hash(9000 + i), age = Wrap(_now + (h1 * life * 7), life), u = age / life;
            int turn = (int)MathF.Floor((_now + (h1 * life * 7)) / life);
            float a = LightStreaks.Hash((i * 7) + (turn * 131)) * MathF.Tau, r = LightStreaks.Hash((i * 11) + (turn * 37));
            double z = _z - 1.2 - (_speed * age);
            var way = At(z);
            var p = new Vector3(way.X + (MathF.Cos(a) * r * (0.7f + u)), way.Y - 0.3f + (MathF.Sin(a) * r * (0.5f + u)) - (1.1f * age * age), (float)(z - originZ) + (r * 2));
            if (!Project(p, width, height, out float x, out float y, out float depth) || depth < 1.5f)
                continue;
            float twinkle = 0.35f + (0.65f * MathF.Abs(MathF.Sin((_now * (6 + (9 * r))) + i)));
            Dust(at, colours, x, y, (0.034f + (0.03f * r)) * _focal * height / depth, (1 - u) * (1 - u) * twinkle * (0.75f + (0.6f * _kick)), i % 4 == 0);
        }

        Marks(at, colours, width, height);
        foreach (var gift in _gifts)
        {
            float age = _now - gift.At;
            if (gift.At <= 0 || age > 1.5f)
                continue;
            var from = Chimney(gift.Cell, gift.Side);
            for (int i = 0; i < 36; i++)
            {
                float a = i * 2.39996f, r = 0.4f + LightStreaks.Hash(i + (gift.Cell * 41));
                var p = from + new Vector3(MathF.Cos(a) * r * 1.5f * age, (r * 5.2f * age) - (3.6f * age * age), MathF.Sin(a) * r * 1.5f * age);
                if (Project(p, width, height, out float x, out float y, out float depth))
                    Dust(at, colours, x, y, 0.07f * _focal * height / depth, (1 - (age / 1.5f)) * 1.2f, i % 3 == 0);
            }
        }
    }

    private void Dust(Span<SKPoint> at, Span<SKColor> colours, float x, float y, float half, float bright, bool white)
    {
        at.Fill(new SKPoint(x, y));
        colours.Fill(white ? Light(1, 0.95f, 0.8f, bright) : Light(1, 0.7f, 0.28f, bright));
        _streaks.Add(at, colours, Math.Max(1.2f, half));
    }

    // ---------------------------------------------------------------------------------------------
    // With the graphics card.

    /// <summary>The side of the squares of the picture whose way through clear air is found for all their
    /// rays at once, in the scene's pixels: as in the shader.</summary>
    private const int Square = 4;

    private static readonly (SKRuntimeEffect? Effect, SKBlendMode How)[] Layers =
        [(Sky, SKBlendMode.Src), (Reach, SKBlendMode.Src), (City, SKBlendMode.SrcOver), (Team, SKBlendMode.SrcOver)];

    /// <summary>How far the building of the layers' shaders has come on this graphics card.</summary>
    private int _built;

    private GRContext? _gpu;
    private int _w, _h;
    private SKSurface? _scene, _clear, _near, _far, _out;

    private bool Surfaces(GRContext gpu, int w, int h)
    {
        if (_gpu != gpu || _w != w || _h != h || _out is null)
        {
            _scene?.Dispose();
            _clear?.Dispose();
            _near?.Dispose();
            _far?.Dispose();
            _out?.Dispose();
            if (_gpu != gpu)
                _built = 0;
            _gpu = gpu;
            _w = w;
            _h = h;
            SKSurface? Make(int part) => SKSurface.Create(gpu, false,
                new SKImageInfo(Math.Max(1, (w + part - 1) / part), Math.Max(1, (h + part - 1) / part), SKColorType.Rgba8888, SKAlphaType.Premul));
            _scene = Make(1);
            _clear = Make(Square);
            _near = Make(2);
            _far = Make(8);
            _out = Make(1);
        }
        return _scene is not null && _clear is not null && _near is not null && _far is not null && _out is not null;
    }

    private readonly float[] _parcelAt = new float[Parcels * 4], _parcelTurn = new float[Parcels * 4], _given = new float[Gifts * 4];

    private readonly PixelBudget _budget = new(1_300_000);

    private static float[] Three(Vector3 v) => [v.X, v.Y, v.Z];

    private void Filmed(SKCanvas canvas, GRContext gpu, float width, float height, Look look)
    {
        float scale = Math.Max(0.5f, canvas.TotalMatrix.ScaleX);
        // Every pixel's ray is followed through the city: only as many as the graphics card has time for.
        float detail = Math.Min(1, MathF.Sqrt(_budget.Most / (width * height * scale * scale)));
        int w = Math.Max(1, (int)(width * scale * detail)), h = Math.Max(1, (int)(height * scale * detail));
        if (!Surfaces(gpu, w, h))
            return;

        for (int i = 0; i < Parcels; i++)
        {
            ref var parcel = ref _parcels[i];
            float age = _now - parcel.Thrown;
            var at = parcel.Alive ? ParcelAt(parcel, age / parcel.Takes) : default;
            (_parcelAt[i * 4], _parcelAt[(i * 4) + 1], _parcelAt[(i * 4) + 2], _parcelAt[(i * 4) + 3]) = (at.X, at.Y, at.Z, parcel.Alive ? 0.32f : 0);
            (_parcelTurn[i * 4], _parcelTurn[(i * 4) + 1], _parcelTurn[(i * 4) + 2]) = (age * 2.6f, age * 1.9f, parcel.Colour);
        }
        for (int i = 0; i < Gifts; i++)
        {
            float age = _now - _gifts[i].At;
            (_given[i * 4], _given[(i * 4) + 1], _given[(i * 4) + 2], _given[(i * 4) + 3]) =
                (_gifts[i].Cell - Cell0, _gifts[i].Side, _gifts[i].At > 0 ? 0.7f + (1.6f * MathF.Exp(-age * 2)) : 0, 0);
        }

        Balloons();

        // The sleigh's own directions: along its way, leaning into the turns.
        var before = At(_z - 1.5);
        var after = At(_z + 1.5);
        // Steered by hand it goes to the side faster than it does by itself: the team turns less than it moves.
        float turn = 1 - (0.45f * _calm);
        var along = Vector3.Normalize(new Vector3((after.X - before.X) * turn, ((after.Y - before.Y) * turn) + (0.12f * MathF.Sin(_now * 1.3f)), 3));
        float bend = after.X + before.X - (2 * At(_z).X);
        bend += ((_drift.X * 0.006f) - bend) * _calm;
        bend += Tumble;
        var side = Vector3.Normalize(Vector3.Cross(new Vector3(bend * 4 + (0.04f * MathF.Sin(_now * 0.9f)), 1, 0), along));
        var over = Vector3.Cross(along, side);

        double origin = Origin, blocks = Math.Floor(origin / Block);
        // The cars: how far each lane has moved, as a share of the way between two, and whole ways.
        double there = Cars(1, _now) - origin, back = Cars(-1, _now) - origin;
        void Lay(SKRuntimeEffect effect, SKBlendMode how, bool building = false)
        {
            var uniforms = new SKRuntimeEffectUniforms(effect);
            void Set(string name, SKRuntimeEffectUniform value)
            {
                if (uniforms.Contains(name))
                    uniforms[name] = value;
            }
            Set("resolution", new[] { (float)w, h });
            Set("eye", Three(_eye));
            Set("ahead", Three(_ahead));
            Set("right", Three(_right));
            Set("up", Three(_up));
            Set("focal", _focal);
            Set("time", _now);
            Set("beat", _kick);
            Set("high", _highSlow);
            Set("lowBands", look.Bands[..4]);
            Set("highBands", look.Bands[4..]);
            Set("cell0", (float)(Cell0 % Round));
            Set("blocks", new[] { (float)(origin - (blocks * Block)), (float)(blocks % 1000) });
            Set("cars", new[] { Wrap(there, CarsApart), (float)(Math.Floor(there / CarsApart) % 1000), Wrap(back, CarsApart), (float)(Math.Floor(back / CarsApart) % 1000) });
            Set("sleigh", Three(Sleigh));
            Set("along", Three(along));
            Set("side", Three(side));
            Set("over", Three(over));
            Set("gallop", _gallop);
            Set("toss", MathF.Exp(-Math.Max(0, _now - _thrownAt) * 3.5f));
            Set("parcelAt", _parcelAt);
            Set("parcelTurn", _parcelTurn);
            Set("given", _given);
            Set("game", _calm);
            Set("balloonAt", _balloonAt);
            Set("balloonLook", _balloonLook);
            var children = new SKRuntimeEffectChildren(effect);
            using var clearNow = children.Contains("clear") ? _clear!.Snapshot() : null;
            using var clear = clearNow?.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
            if (clear is not null)
                children["clear"] = clear;
            using var shader = effect.ToShader(true, uniforms, children);
            using var paint = new SKPaint { Shader = shader, BlendMode = how };
            var on = effect == Reach ? _clear! : _scene!;
            on.Canvas.DrawRect(0, 0, building ? 1 : w, building ? 1 : h, paint);
        }
        _scene!.Canvas.ResetMatrix();
        // The graphics card's driver builds each shader the first time it is drawn with, a second or
        // so for the largest: one at a time, a picture between them, the plain night until all are.
        if (_built < Layers.Length * 2)
        {
            if (_built % 2 == 1)
                Lay(Layers[_built / 2].Effect!, Layers[_built / 2].How, true);
            _built++;
            Plain(canvas, width, height, look);
            return;
        }
        bool timed = _budget.Begin(gpu);
        foreach (var (effect, how) in Layers)
            Lay(effect!, how);
        Air(w, h, 900);
        _streaks.Draw(_scene.Canvas);

        // What is bright glows: the lights, the windows, the moon.
        Shrink(_scene, _near!, 0.5f, Math.Max(1, h * 0.003f), 0.62f);
        Shrink(_near!, _far!, 0.25f, Math.Max(1, h * 0.006f));
        Finished(canvas, width, height, detail);
        if (timed)
        {
            canvas.Flush();
            _budget.End(gpu, w * h);
        }
    }

    /// <summary>The picture with its glow, onto the window.</summary>
    private void Finished(SKCanvas canvas, float width, float height, float detail)
    {
        int w = _w, h = _h;
        using var sceneNow = _scene!.Snapshot();
        using var nearNow = _near!.Snapshot();
        using var farNow = _far!.Snapshot();
        using var scene = sceneNow.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        using var near = nearNow.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        using var far = farNow.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        var children = new SKRuntimeEffectChildren(Finish!) { ["scene"] = scene, ["near"] = near, ["far"] = far };
        using (var shader = Finish!.ToShader(true, new SKRuntimeEffectUniforms(Finish), children))
        using (var paint = new SKPaint { Shader = shader, BlendMode = SKBlendMode.Src, FilterQuality = SKFilterQuality.Low })
        {
            if (detail >= 1)
            {
                // As many pixels as the window has: straight there.
                canvas.Save();
                canvas.Scale(width / w, height / h);
                canvas.DrawRect(0, 0, w, h, paint);
                canvas.Restore();
                return;
            }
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
                   [new SKColor(0x05, 0x08, 0x1C), new SKColor(0x2A, 0x1C, 0x46), new SKColor(0x6A, 0x38, 0x58)], [0f, 0.6f, 1f], SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { Shader = sky })
            canvas.DrawRect(0, 0, width, height, paint);

        // The houses go by, their windows lit as loud as their band is.
        float wide = Math.Max(60, height * 0.42f), moved = Wrap(_z * wide / Lot, wide);
        int first = (int)Math.Floor(_z / Lot);
        using var wall = new SKPaint { Color = new SKColor(0x20, 0x1C, 0x34), IsAntialias = true };
        using var snow = new SKPaint { Color = new SKColor(0xD8, 0xE4, 0xF6), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(2, height * 0.02f), StrokeCap = SKStrokeCap.Round };
        using var lit = new SKPaint();
        for (int n = 0; (n * wide) - moved < width; n++)
        {
            int kind = KindOf(first + n, 1);
            float x = (n * wide) - moved, half = wide * 0.4f, middle = x + (wide / 2), top = height * (kind % 2 == 1 ? 0.62f : 0.74f), rise = height * 0.13f;
            canvas.DrawRect(middle - half, top, half * 2, height - top, wall);
            using var roof = new SKPath();
            roof.MoveTo(middle - half - 3, top);
            roof.LineTo(middle, top - rise);
            roof.LineTo(middle + half + 3, top);
            canvas.DrawPath(roof, wall);
            canvas.DrawRect(middle + (half * 0.4f), top - rise, half * 0.2f, rise, wall);
            canvas.DrawPath(roof, snow);
            byte bright = (byte)Math.Clamp(70 + (185 * look.Bands[(first + n) % 8]), 0, 255);
            lit.Color = new SKColor(0xFF, 0xC4, 0x70, bright);
            canvas.DrawRect(middle - (half * 0.6f), top + (height * 0.05f), half * 0.4f, height * 0.08f, lit);
            canvas.DrawRect(middle + (half * 0.2f), top + (height * 0.05f), half * 0.4f, height * 0.08f, lit);
        }

        // The team against the sky, Rudolph's nose before it, and the snow.
        float unit = height * 0.03f, sx = width * 0.42f, sy = (height * 0.3f) + (unit * MathF.Sin(_now * 1.7f));
        using var dark = new SKPaint { Color = new SKColor(0x0A, 0x06, 0x12), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = unit * 0.5f, StrokeCap = SKStrokeCap.Round };
        using var red = new SKPaint { Color = new SKColor(0xD0, 0x20, 0x28), IsAntialias = true };
        canvas.DrawRoundRect(sx - (unit * 2), sy, unit * 3.4f, unit * 1.5f, unit * 0.5f, unit * 0.5f, red);
        canvas.DrawCircle(sx - (unit * 0.2f), sy - (unit * 0.3f), unit * 0.8f, red);
        for (int n = 0; n < 5; n++)
        {
            float x = sx + (unit * (3 + (n * 2.6f))), y = sy + (unit * (0.6f + (0.25f * MathF.Sin(_gallop + n)))), swing = unit * 0.6f * MathF.Sin(_gallop + (n * 0.8f));
            canvas.DrawLine(x, y, x + (unit * 1.2f), y, dark);
            canvas.DrawLine(x + (unit * 1.2f), y, x + (unit * 1.7f), y - (unit * 0.9f), dark);
            canvas.DrawLine(x, y, x - swing, y + unit, dark);
            canvas.DrawLine(x + (unit * 1.2f), y, x + (unit * 1.2f) + swing, y + unit, dark);
        }
        using var nose = new SKPaint { Color = new SKColor(0xFF, 0x40, 0x30), IsAntialias = true };
        canvas.DrawCircle(sx + (unit * 15.3f), sy - (unit * 0.2f), unit * (0.25f + (0.25f * _kick)), nose);
        Air(width, height, 160);
        _streaks.Draw(canvas);
    }

    // ---------------------------------------------------------------------------------------------
    // Skia's shading language as SkiaSharp 2.88 knows it: no smoothstep, step, mod or
    // reflect, loops of a fixed length. A distance to a thing is in metres; what the thing is made
    // of goes with it as a number, in y.
    private const string Common = """
        const float SQUARE = 4.0;
        uniform float2 resolution;
        uniform float3 eye;
        uniform float3 ahead;
        uniform float3 right;
        uniform float3 up;
        uniform float focal;
        uniform float time;
        uniform float beat;
        uniform float high;
        uniform float4 lowBands;
        uniform float4 highBands;
        // The number of the lot z = 0 lies on; where the towers' blocks and the cars are.
        uniform float cell0;
        uniform float2 blocks;
        uniform float4 cars;
        // The sleigh and its own directions, the reindeer's gallop, Santa's arm thrown out.
        uniform float3 sleigh;
        uniform float3 along;
        uniform float3 side;
        uniform float3 over;
        uniform float gallop;
        uniform float toss;
        uniform float4 parcelAt[4];
        uniform float4 parcelTurn[4];
        // Houses that have had a parcel: lot, side and how bright.
        uniform float4 given[6];
        // The game: 1 while someone plays. What is in the way in the air: where, and what it is, 0 for nothing;
        // its colours, how far it has turned, and how much of it there is yet.
        uniform float game;
        uniform float4 balloonAt[4];
        uniform float4 balloonLook[4];

        // Darker toward the picture's corners.
        float edges(float2 uv) {
            return 1.0 - 0.28 * dot(uv, uv) / (0.25 + 0.25 * resolution.x * resolution.x / (resolution.y * resolution.y));
        }

        // What is left of a after whole bs: this Skia has no mod().
        float rest(float a, float b) {
            return a - b * floor(a / b);
        }

        // The direction to (x, y) as an angle, 0 along x: this Skia has no atan() of two numbers.
        float angle(float y, float x) {
            float a = min(abs(x), abs(y)) / max(max(abs(x), abs(y)), 0.00001);
            float s = a * a;
            a = ((-0.0464964749 * s + 0.15931422) * s - 0.327622764) * s * a + a;
            a = abs(y) > abs(x) ? 1.5707963 - a : a;
            a = x < 0.0 ? 3.1415927 - a : a;
            return y < 0.0 ? -a : a;
        }

        float hash1(float x) {
            x = fract(x * 0.1031);
            x *= x + 33.33;
            x *= x + x;
            return fract(x);
        }

        float hash(float2 p) {
            float3 q = fract(float3(p.x, p.y, p.x) * 0.1031);
            q += dot(q, q.yzx + 33.33);
            return fract((q.x + q.y) * q.z);
        }

        float noise(float2 p) {
            float2 i = floor(p);
            float2 f = fract(p);
            float2 u = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + float2(1.0, 0.0)), u.x),
                       mix(hash(i + float2(0.0, 1.0)), hash(i + float2(1.0, 1.0)), u.x), u.y);
        }

        float ease(float a, float b, float x) {
            float k = clamp((x - a) / (b - a), 0.0, 1.0);
            return k * k * (3.0 - 2.0 * k);
        }

        float level(float u) {
            float at = clamp(u, 0.0, 1.0) * 7.0;
            return dot(lowBands, max(float4(0.0), 1.0 - abs(at - float4(0.0, 1.0, 2.0, 3.0))))
                + dot(highBands, max(float4(0.0), 1.0 - abs(at - float4(4.0, 5.0, 6.0, 7.0))));
        }

        float box(float3 p, float3 b) {
            float3 q = abs(p) - b;
            return length(max(q, float3(0.0))) + min(max(q.x, max(q.y, q.z)), 0.0);
        }

        // A round stick from a to b, as thick as r at a and s at b.
        float stick(float3 p, float3 a, float3 b, float r, float s) {
            float3 pa = p - a;
            float3 ba = b - a;
            float h = clamp(dot(pa, ba) / dot(ba, ba), 0.0, 1.0);
            return length(pa - ba * h) - mix(r, s, h);
        }

        float blend(float a, float b, float k) {
            float h = max(k - abs(a - b), 0.0) / k;
            return min(a, b) - h * h * k * 0.25;
        }

        float2 nearer(float2 a, float d, float m) {
            return d < a.x ? float2(d, m) : a;
        }

        // The colours of a string of Christmas lights, lighting in turn with the music.
        float3 bulb(float n) {
            float k = rest(n, 4.0);
            float3 c = k < 1.0 ? float3(1.0, 0.12, 0.08) : k < 2.0 ? float3(0.12, 1.0, 0.25) : k < 3.0 ? float3(1.0, 0.62, 0.15) : float3(0.2, 0.45, 1.0);
            float on = 0.4 + 0.6 * lowBands.x * (rest(n + floor(time * 4.0), 2.0) < 1.0 ? 1.0 : 0.35) + 0.5 * beat;
            return c * on;
        }

        float3 haze(float3 rd) {
            float low = exp(-max(rd.y, 0.0) * 8.0);
            float3 c = mix(float3(0.012, 0.02, 0.065), float3(0.085, 0.055, 0.17), exp(-max(rd.y, 0.0) * 2.6));
            // The city's light under the clouds: rose ahead, blue-violet behind.
            float on = 0.5 + 0.5 * rd.z;
            return c + mix(float3(0.05, 0.06, 0.17), float3(0.30, 0.13, 0.17), on * on) * low;
        }

        // How far to a block's box along the ray, or -1; which side was met, in y.
        float2 hitBox(float3 ro, float3 rd, float3 b) {
            float3 m = 1.0 / rd;
            float3 n = m * ro;
            float3 k = abs(m) * b;
            float3 t1 = -n - k;
            float3 t2 = -n + k;
            float tn = max(max(t1.x, t1.y), t1.z);
            float tf = min(min(t2.x, t2.y), t2.z);
            if (tn > tf || tf < 0.0) {
                return float2(-1.0, 0.0);
            }
            return float2(tn, tn == t1.x ? 0.0 : tn == t1.y ? 1.0 : 2.0);
        }

        // The kind of house on a lot, as the program works it out for the parcels.
        float kindOf(float cell, float s) {
            return rest(cell * 7.0 + (s > 0.0 ? 3.0 : 0.0), 5.0);
        }

        // A whole number under 97 out of another, as in the program: rounded so that every graphics card gets the same.
        float shuffled(float x) {
            x = x - 97.0 * floor((x + 0.5) / 97.0);
            x = (34.0 * x + 1.0) * x;
            return x - 97.0 * floor((x + 0.5) / 97.0);
        }

        // Where a house's chimney stands on its roof, from the middle of the house: across, how far over the walls
        // its top is, and along the street. In w 1 for one of gold.
        float4 chimney(float cell, float s, float kind) {
            float a = shuffled(cell * 29.0 + (s > 0.0 ? 41.0 : 0.0));
            float b = shuffled(a + cell * 13.0 + 7.0);
            float2 at = (float2(a, b) / 48.0 - 1.0) * float2(3.7, 4.6);
            float off = kind < 2.5 ? abs(at.x) / 5.2 : abs(at.y) / 6.2;
            return float4(at.x, 4.2 - 2.2 * off, at.y, shuffled(b + cell * 5.0 + 3.0) < 12.5 ? 1.0 : 0.0);
        }

        """;

    private const string SkySource = Common + """
        // ---- The sky ---------------------------------------------------------------------------

        float3 sky(float3 rd) {
            float3 col = haze(rd);
            // Lower than the light it gives comes from, so that it is seen over the roofs.
            float3 moon = normalize(float3(0.13, 0.235, 1.0));
            float m = dot(rd, moon);
            col += float3(0.55, 0.6, 0.8) * (0.25 * exp((m - 1.0) * 900.0) + 0.13 * exp((m - 1.0) * 40.0));
            if (m > 0.9988) {
                float2 q = (rd.xy - moon.xy) * 60.0;
                col = float3(1.0, 0.97, 0.88) * (0.82 + 0.25 * noise(q * 1.4 + 5.0)) * ease(0.9988, 0.99892, m) + col * 0.2;
            }
            float a = angle(rd.x, rd.z);
            float2 grid = float2(a * 60.0, rd.y * 70.0);
            float star = hash(floor(grid) + 200.0);
            float spot = max(0.0, 1.0 - length(fract(grid) - 0.5) * 3.4);
            col += (star > 0.975 ? 1.0 : 0.0) * spot * spot * (0.6 + 0.4 * sin(time * 2.0 + star * 700.0)) * ease(0.12, 0.4, rd.y);
            // Thin clouds, lit from below by the city.
            if (rd.y > 0.02) {
                float2 q = rd.xz / (rd.y + 0.12);
                float cloud = noise(q * 0.9 + time * 0.02) * 0.6 + noise(q * 2.3 - time * 0.015) * 0.4;
                col += float3(0.13, 0.085, 0.16) * ease(0.5, 0.95, cloud) * exp(-rd.y * 1.5);
            }
            // Far downtown, low on the horizon all round.
            for (int i = 0; i < 2; i++) {
                // The further row first, taller and hazier.
                float fi = 1.0 - float(i);
                float wide = 0.045 + 0.018 * fi;
                float n = floor(a / wide);
                float h1 = hash(float2(n + 70.0, 3.0 + fi));
                float beside = ease(0.1, 0.17, abs(sin((n + 0.5) * wide)));
                // None beside the towers, which are nearer and would hide it in their haze.
                float top = (0.045 + 0.12 * h1 * h1 + 0.06 * fi) * (1.0 - beside) - 0.06 * beside;
                float in1 = fract(a / wide);
                if (rd.y < top && in1 > 0.06 && (rd.y < top * 0.8 || abs(in1 - 0.5) < 0.3)) {
                    // Their feet are lost in the haze.
                    float clear = 0.25 + 0.75 * ease(-0.05, 0.08, rd.y);
                    col = haze(rd) * mix(1.0, 0.52 + 0.14 * fi, clear);
                    float2 w = float2(a / 0.005, rd.y / 0.0065);
                    float2 e = abs(fract(w) - 0.5);
                    if (e.x < 0.28 && e.y < 0.25 && rd.y > -0.045) {
                        float lit = hash(floor(w) + 40.0);
                        float loud = level(fract(h1 * 7.0));
                        float on = lit > 0.42 && rd.y < top * (0.25 + loud) ? 0.8 : lit > 0.9 ? 0.4 : 0.0;
                        col += mix(float3(1.0, 0.62, 0.3), float3(0.45, 0.75, 1.0), hash(float2(n, 9.0)) > 0.6 ? 1.0 : 0.0) * on * lit * clear;
                    }
                }
            }
            return col;
        }

        // ---- The towers, beside the streets ----------------------------------------------------

        // A tower's face: windows lit as high as its band is loud, neon along its edges.
        float3 tower(float3 q, float3 b, float sideMet, float id, float t) {
            float h1 = hash1(id * 3.7 + 1.0);
            float h2 = hash1(id * 5.3 + 2.0);
            if (sideMet == 1.0) {
                return float3(0.24, 0.28, 0.42);
            }
            float u = sideMet == 0.0 ? q.z : q.x;
            float wide = sideMet == 0.0 ? b.z : b.x;
            float y = q.y + b.y;
            float3 col = mix(float3(0.035, 0.04, 0.085), float3(0.075, 0.05, 0.085), h1) * (sideMet == 0.0 ? 1.0 : 1.5);
            col *= 0.6 + 0.7 * y / (2.0 * b.y);
            float2 w = float2(u / (1.5 + 1.1 * h1), y / 2.9);
            float2 e = abs(fract(w) - 0.5);
            float lit = hash(floor(w) + id * 17.0);
            float loud = level(h2);
            float pane = 1.0 - ease(0.33, 0.33 + 0.006 * t / 3.0 + 0.02, max(e.x, e.y * 1.35));
            float on = lit > 0.52 && y < 2.0 * b.y * (0.18 + 0.95 * loud) ? 0.12 + 1.1 * (lit - 0.52) : lit > 0.88 ? 0.3 : 0.025;
            on *= 0.7 + 0.5 * fract(w.y);
            float3 glass = h1 > 0.62 ? float3(0.42, 0.72, 1.0) : h1 > 0.5 ? float3(1.0, 0.45, 0.75) : float3(1.0, 0.68, 0.36);
            col += glass * pane * on;
            // Neon: up the corners on some, round the top on others.
            float3 neon = h2 < 0.33 ? float3(1.0, 0.12, 0.55) : h2 < 0.66 ? float3(0.08, 0.85, 1.0) : float3(1.0, 0.45, 0.1);
            float line = h1 > 0.4 ? exp(-abs(y - 2.0 * b.y + 1.1) * 3.0) : exp(-(wide - abs(u)) * 3.0);
            col += neon * line * (0.7 + 0.9 * beat);
            // A sign standing out from the wall of a few.
            if (h2 > 0.72 && abs(u) < 1.6 && abs(y - 1.2 * b.y) < 8.0) {
                float2 g = float2(u / 1.6, fract((y - 1.2 * b.y) / 3.2) * 2.0 - 1.0);
                float ring = abs(max(abs(g.x), abs(g.y)) - 0.62);
                col = float3(0.02) + neon.zxy * (exp(-ring * 14.0) * 1.3 + 0.12);
            }
            return col;
        }

        half4 main(float2 at) {
            float2 uv = float2(at.x - 0.5 * resolution.x, 0.5 * resolution.y - at.y) / resolution.y;
            float3 rd = normalize(ahead * focal + right * uv.x + up * uv.y) + 0.00001;
            float3 col = float3(0.0);
            float best = 900.0;
            float found = 0.0;

            // The towers: from where the streets of houses end, block by block.
            float s = rd.x > 0.0 ? 1.0 : -1.0;
            float start = (91.0 - s * eye.x) / abs(rd.x);
            if (start < 600.0) {
                float3 from = eye + rd * (start + 0.01);
                from.z += blocks.x;
                from.x -= s * 91.0;
                float2 cell = floor(from.xz / 26.0);
                float2 way = float2(s, rd.z > 0.0 ? 1.0 : -1.0);
                float2 inv = 1.0 / abs(rd.xz);
                float2 next = (0.5 + way * (0.5 - from.xz / 26.0 + cell)) * 26.0 * inv;
                float3 met = float3(0.0);
                float3 size = float3(1.0);
                float2 which = float2(0.0);
                for (int i = 0; i < 16; i++) {
                    float id = rest(cell.x * s * 13.0 + (s > 0.0 ? 5.0 : 0.0) + (cell.y + blocks.y) * 7.0, 997.0);
                    float h = hash1(id + 0.5);
                    float tall = 12.0 + 48.0 * h * h + 5.0 * abs(cell.x);
                    float3 o = from - float3((cell.x + 0.5) * 26.0, tall, (cell.y + 0.5) * 26.0);
                    float3 b = float3(7.5 + 3.0 * hash1(id + 9.0), tall, 7.5 + 3.0 * hash1(id + 4.0));
                    float2 hit = hitBox(o, rd, b);
                    // A narrower part on top.
                    float3 o2 = o - float3(0.0, tall * 1.25, 0.0);
                    float3 b2 = float3(b.x * 0.62, tall * 0.25, b.z * 0.62);
                    float2 hit2 = h > 0.45 ? hitBox(o2, rd, b2) : float2(-1.0, 0.0);
                    if (hit2.x > 0.0 && (hit.x < 0.0 || hit2.x < hit.x)) {
                        hit = hit2;
                        o = o2;
                        b = b2;
                    }
                    if (hit.x > 0.0) {
                        best = start + hit.x;
                        met = o + rd * hit.x;
                        size = b;
                        which = float2(hit.y, id);
                        found = 1.0;
                        break;
                    }
                    if (next.x < next.y) {
                        next.x += 26.0 * inv.x;
                        cell.x += way.x;
                    } else {
                        next.y += 26.0 * inv.y;
                        cell.y += way.y;
                    }
                }
                if (found > 0.5) {
                    col = tower(met, size, which.x, which.y, best);
                }
            }

            if (found < 0.5 && rd.y < -0.05) {
                // Beyond the streets, the snowy ground, as far as the foot of downtown.
                best = -eye.y / rd.y;
                col = float3(0.16, 0.19, 0.3);
                found = 1.0;
            }
            // Far things fade into the city's haze.
            col = found > 0.5 ? mix(col, haze(rd), 1.0 - exp(-best * best * 0.000018 - best * 0.0006)) : sky(rd);
            col *= edges(uv);
            col = 1.0 - exp(-col * 1.55);
            col = mix(col, col * col * (3.0 - 2.0 * col), 0.35);
            col += (hash(at + fract(time) * 61.0) - 0.5) / 220.0;
            return half4(half3(clamp(col, 0.0, 1.0)), 1.0);
        }
        """;

    // The distance to the streets of houses.
    private const string TownCode = """
        // ---- The city --------------------------------------------------------------------------

        // Streets lie 56 m apart: x across the nearest one.
        float across(float x) {
            return x - 56.0 * floor(x / 56.0 + 0.5);
        }

        // Each group of things is worked out only near it: further from it than away, the distance to
        // a box round it will do. The shadows need the things' own a little further off than the rays do.
        float2 town(float3 p, float away) {
            float street = floor(p.x / 56.0 + 0.5);
            float x = p.x - 56.0 * street;
            float s = x >= 0.0 ? 1.0 : -1.0;
            float ax = abs(x);
            float cell = floor(p.z / 18.0);
            float z = p.z - (cell + 0.5) * 18.0;
            float kind = kindOf(cell + cell0 + street * 3.0, s);
            float odd = rest(kind, 2.0);

            // Snow: ploughed off the street into banks, deep on the gardens.
            float2 d = float2(p.y - 0.9, 1.0);
            if (d.x < away) {
                float lump = noise(p.xz * 0.9) * 0.16;
                float ground = 0.32 * ease(4.6, 5.3, ax) + 0.32 * exp(-(ax - 5.4) * (ax - 5.4) * 5.0) * (0.6 + lump * 4.0) + lump * ease(5.0, 8.5, ax);
                d.x = (p.y - ground) * 0.85;
            }

            // The house: walls, a roof over them, a chimney.
            float3 h = float3(ax - 17.0, p.y, z);
            float wall = odd > 0.5 ? 7.2 : 4.6;
            // The eaves are the widest of it: 7.2 m to each side where they face the next house.
            float off = box(h - float3(-0.4, 0.5 * wall + 2.2, 0.0), float3(7.0, 0.5 * wall + 2.2, 7.3));
            if (off > away) {
                d.x = min(d.x, off);
            } else {
                float d1 = box(h - float3(0.0, wall * 0.5, 0.0), float3(4.6, wall * 0.5, 5.6));
                // A lower wing toward the street, on some.
                if (kind > 1.5 && kind < 3.5) {
                    d1 = min(d1, box(h - float3(-5.4, 1.45, 2.6), float3(1.6, 1.45, 2.4)));
                    d = nearer(d, box(h - float3(-5.4, 3.08, 2.6), float3(1.9, 0.18, 2.7)), 3.0);
                }
                d = nearer(d, d1, 2.0);
                float3 r = kind < 2.5 ? h : h.zyx;
                float2 half2 = kind < 2.5 ? float2(5.2, 6.2) : float2(6.2, 5.2);
                float slope = 3.1 / half2.x;
                float roof = (abs(r.x) * slope + (r.y - wall) - 3.1) / sqrt(1.0 + slope * slope);
                // A shell on top, open under the eaves; the gables under it are wall.
                float shell = max(max(roof - 0.12, -roof - 0.16), max(abs(r.z) - half2.y, wall - 0.35 - r.y));
                d = nearer(d, shell, 3.0);
                d = nearer(d, max(max(roof, abs(r.z) - half2.y + 0.6), wall - 0.2 - r.y), 2.0);
                float3 c = h - float3(0.0, wall - 2.1, 0.0) - chimney(cell + cell0 + street * 3.0, s, kind).xyz;
                float stack = max(box(c, float3(0.62, 2.1, 0.62)), -box(c - float3(0.0, 2.1, 0.0), float3(0.38, 0.7, 0.38)));
                d = nearer(d, stack, 4.0);
                d = nearer(d, max(box(c - float3(0.0, 1.85, 0.0), float3(0.76, 0.12, 0.76)), -box(c - float3(0.0, 2.1, 0.0), float3(0.38, 0.7, 0.38))), 4.0);
                // The porch: a step, a small roof on two posts.
                d = nearer(d, box(h - float3(-5.5, 2.75, -1.6), float3(1.1, 0.12, 1.5)), 3.0);
                d = nearer(d, max(length(float2(h.x + 6.4, abs(h.z + 1.6) - 1.3)) - 0.09, p.y - 2.7), 8.0);
            }

            // A fir in the garden, hung with lights; a snowman on some lots.
            float3 f = float3(ax - 9.6, p.y - 0.2, z - 6.0);
            float fr = length(f.xz);
            off = max(fr - 2.3, f.y - 5.3);
            if (off > away) {
                d.x = min(d.x, off);
            } else {
                float tier = fract(f.y * 0.95);
                float fir = (fr - max(0.0, 1.0 - f.y / 5.2) * (1.55 + 0.5 * (1.0 - tier) + 0.1 * sin(f.x * 7.0 + f.y * 3.0) * sin(f.z * 7.0))) * 0.5;
                d = nearer(d, max(fir, max(0.5 - f.y, f.y - 5.2)), 5.0);
                d = nearer(d, max(fr - 0.16, f.y - 0.8), 6.0);
            }
            if (kind > 0.5 && kind < 2.5) {
                float3 m = float3(ax - 9.4, p.y - 0.75, z + 4.2);
                off = length(m - float3(0.0, 0.7, 0.0)) - 1.5;
                if (off > away) {
                    d.x = min(d.x, off);
                } else {
                    float man = blend(blend(length(m) - 0.62, length(m - float3(0.0, 0.8, 0.0)) - 0.44, 0.1), length(m - float3(0.0, 1.42, 0.0)) - 0.3, 0.06);
                    d = nearer(d, man, 14.0);
                    d = nearer(d, max(length((m - float3(0.0, 1.8, 0.0)).xz) - (m.y < 1.7 ? 0.36 : 0.22), abs(m.y - 1.86) - 0.2), 13.0);
                }
            }

            // A palm by the pavement, lights wound round its trunk, snow on its leaves.
            float3 t = float3(ax - 7.6 - 0.25 * sin(p.y * 0.35), p.y, z + 6.6);
            float tr = length(t.xz);
            off = max(tr - 3.0, p.y - 8.4);
            if (off > away) {
                d.x = min(d.x, off);
            } else {
                d = nearer(d, max(tr - 0.2 + 0.03 * sin(p.y * 9.0), p.y - 7.4), 7.0);
                if (p.y > 4.5 && tr < 4.5) {
                    float a = angle(t.z, t.x) * 9.0 / 6.28318;
                    float leaf = (abs(fract(a) - 0.5) / 9.0 * 6.28318) * tr;
                    float droop = 7.5 + 0.55 * tr - 0.3 * tr * tr + 0.25 * sin(floor(a) * 2.4) * tr * 0.5;
                    float blade = max(max(abs(p.y - droop) - 0.07 + leaf * 0.12, leaf - 0.34 * ease(2.9, 0.6, tr) - 0.02), tr - 2.9);
                    d = nearer(d, blade * 0.5, 15.0);
                }
            }

            off = max(ax - 6.7, p.y - 6.8);
            if (off > away) {
                d.x = min(d.x, off);
            } else {
                // A street lamp, and lights hung over the street from it to the one across.
                float pole = max(length(float2(ax - 6.5, z)) - 0.09, p.y - 6.6);
                pole = min(pole, box(float3(ax - 5.7, p.y - 6.6, z), float3(0.85, 0.06, 0.06)));
                d = nearer(d, pole, 8.0);
                d = nearer(d, box(float3(ax - 5.0, p.y - 6.5, z), float3(0.4, 0.07, 0.16)), 9.0);
                float hang = 5.5 + ax * ax * 0.042;
                d = nearer(d, max((length(float2(p.y - hang, z)) - 0.06 - 0.05 * abs(sin(x * 5.0))) * 0.7, ax - 5.1), 10.0);
                if (ax < 1.5) {
                    // A star in the middle.
                    float2 q = float2(x, p.y - 5.2);
                    float a = angle(q.x, q.y);
                    float star = length(q) * (0.8 + 0.42 * abs(fract(a * 5.0 / 6.28318 + 0.5) - 0.5) * 2.0) - 0.62;
                    d = nearer(d, max(star * 0.6, abs(z) - 0.07), 16.0);
                }

                // Cars, one way on each side.
                off = p.y - 1.6;
                if (off > away) {
                    d.x = min(d.x, off);
                } else {
                    float where = s > 0.0 ? cars.x : cars.z;
                    float cz = p.z - where;
                    cz = cz - 36.0 * floor(cz / 36.0 + 0.5);
                    float3 v = float3(ax - 2.4, p.y, cz * s);
                    float body = box(v - float3(0.0, 0.62, 0.0), float3(0.82, 0.2, 2.1)) - 0.12;
                    float cabin = box(float3(v.x * (1.0 + 0.28 * max(0.0, v.y - 0.9)), v.y - 1.12, v.z * (1.0 + 0.5 * max(0.0, v.y - 0.85)) + 0.25), float3(0.74, 0.3, 1.15)) - 0.06;
                    d = nearer(d, body, 11.0);
                    d = nearer(d, cabin * 0.85, 12.0);
                    float3 wheel = float3(abs(v.x) - 0.84, v.y - 0.34, abs(v.z) - 1.35);
                    d = nearer(d, max(length(wheel.yz) - 0.34, abs(wheel.x) - 0.12), 13.0);
                }
            }

            // What stands on the next lot, over the street or on the next one is not known here:
            // no longer steps than to there. The next lot's garden is lower and nearer than its house.
            float edge = min(min(10.8 - abs(z), max(9.7 - abs(z), max(ax - 10.6, p.y - 8.4))),
                             min(min(ax + 9.6, 32.4 - ax), max(ax + 1.3, p.y - 7.4)));
            d.x = min(d.x, max(edge, 0.25));
            return d;
        }

        // How far along a ray the houses begin, coming from above: under the highest chimney.
        float roofs(float down) {
            return eye.y > 11.6 ? (down < 0.0 ? (11.6 - eye.y) / down : 1000.0) : 0.0;
        }

        """;

    // How far the rays of a small square of the picture all go before the first of them can meet
    // anything, as a share of 300 m in two bytes: one ray for the square, as wide as the square is.
    private const string ReachSource = Common + TownCode + """
        half4 main(float2 at) {
            at = floor(at) * SQUARE + 0.5 * SQUARE;
            float2 uv = float2(at.x - 0.5 * resolution.x, 0.5 * resolution.y - at.y) / resolution.y;
            float3 rd = normalize(ahead * focal + right * uv.x + up * uv.y) + 0.00001;
            float wide = 0.75 * SQUARE / (resolution.y * focal);
            float t = roofs(rd.y - wide);
            float last = min(300.0, (91.0 - (rd.x > 0.0 ? 1.0 : -1.0) * eye.x) / max(abs(rd.x) - wide, 0.0001));
            if (t < last) {
                for (int i = 0; i < 80; i++) {
                    float d = town(eye + rd * t, 0.6).x;
                    float r = wide * t;
                    if (d < r * 1.15 + 0.02) {
                        break;
                    }
                    t += sqrt(d * d - r * r);
                    if (t > last) {
                        break;
                    }
                }
            }
            float far = t > last ? 65535.0 : floor(t / 300.0 * 65535.0);
            float high1 = floor(far / 256.0);
            return half4(half(high1 / 255.0), half((far - high1 * 256.0) / 255.0), 0.0, 1.0);
        }
        """;

    // The streets of houses, laid over the sky and the towers.
    private const string CitySource = Common + "uniform shader clear;\n" + TownCode + """
        half4 main(float2 at) {
            float2 uv = float2(at.x - 0.5 * resolution.x, 0.5 * resolution.y - at.y) / resolution.y;
            float3 rd = normalize(ahead * focal + right * uv.x + up * uv.y);
            rd += (float3(1.0) - abs(float3(rd.x == 0.0 ? 0.0 : 1.0, rd.y == 0.0 ? 0.0 : 1.0, rd.z == 0.0 ? 0.0 : 1.0))) * 0.0001;
            float3 moon = normalize(float3(-0.42, 0.36, 1.0));
            float3 col = float3(0.0);

            // The streets of houses end where the towers begin.
            float start = (91.0 - (rd.x > 0.0 ? 1.0 : -1.0) * eye.x) / abs(rd.x);
            // The streets of houses: only under the highest chimney, only where the houses are.
            // From where the small picture made first says that the air is clear to.
            float2 ahead1 = floor(sample(clear, floor(at / SQUARE) + 0.5).rg * 255.0 + 0.5);
            float t = max(roofs(rd.y), (ahead1.x * 256.0 + ahead1.y) / 65535.0 * 300.0);
            float last = min(300.0, start);
            float made = 0.0;
            // One loop does it all, and town() is written in it once: first along the ray until it
            // meets something, then round that point for its face, then outward for how open it lies,
            // then toward the moon for its shadow. Written out in each place it would take the
            // graphics card's compiler half a minute.
            float stage = 0.0;
            float3 p = float3(0.0);
            float3 n = float3(0.0);
            float dark = 0.0;
            float free = 1.0;
            float far = 0.25;
            float small = 0.0;
            if (t < last) {
                for (int i = 0; i < 136; i++) {
                    float3 corner = stage < 1.5 ? float3(1.0, -1.0, -1.0) : stage < 2.5 ? float3(-1.0, -1.0, 1.0) : stage < 3.5 ? float3(-1.0, 1.0, -1.0) : float3(1.0);
                    float3 q = stage < 0.5 ? eye + rd * t : stage < 4.5 ? p + corner * small : stage < 5.5 ? p + n * 0.5 : stage < 6.5 ? p + n * 1.6 : p + n * 0.05 + moon * far;
                    float2 d = town(q, stage < 4.5 ? 0.6 : 2.4);
                    if (stage < 0.5) {
                        if (d.x < 0.0007 * t || i > 112) {
                            made = d.y;
                            p = q;
                            small = 0.0012 * t + 0.004;
                            stage = 1.0;
                        } else {
                            t += d.x;
                            if (t > last) {
                                break;
                            }
                        }
                    } else if (stage < 4.5) {
                        n += corner * d.x;
                        stage += 1.0;
                        if (stage > 4.5) {
                            n = normalize(n);
                        }
                    } else if (stage < 5.5) {
                        dark = clamp(d.x / 0.5, 0.0, 1.0) * 0.5;
                        stage = 6.0;
                    } else if (stage < 6.5) {
                        dark += clamp(d.x / 1.6, 0.0, 1.0) * 0.5;
                        stage = 7.0;
                        if (t > 90.0 || dot(n, moon) <= 0.0) {
                            break;
                        }
                    } else {
                        free = min(free, 7.0 * d.x / far);
                        far += clamp(d.x, 0.25, 2.4);
                        // Over the highest chimney there is nothing left to be in the way.
                        if (far > 16.0 || free < 0.02 || p.y + moon.y * far > 11.6) {
                            break;
                        }
                    }
                }
            }
            if (made < 0.5) {
                return half4(0.0);
            }
            {
                float street = floor(p.x / 56.0 + 0.5);
                float x = p.x - 56.0 * street;
                float side1 = x >= 0.0 ? 1.0 : -1.0;
                float ax = abs(x);
                float lot = floor(p.z / 18.0);
                float z = p.z - (lot + 0.5) * 18.0;
                float cell = lot + cell0 + street * 3.0;
                float kind = kindOf(cell, side1);
                float wall = rest(kind, 2.0) > 0.5 ? 7.2 : 4.6;
                float3 h = float3(ax - 17.0, p.y, z);
                float own = hash(float2(cell, side1 + 5.0 + street * 3.0));
                // Has this house had its parcel?
                float had = 0.0;
                if (abs(street) < 0.5) {
                    for (int i = 0; i < 6; i++) {
                        if (abs(given[i].x - lot) < 0.5 && given[i].y * side1 > 0.0) {
                            had = max(had, given[i].z);
                        }
                    }
                }
                float3 snow = float3(0.80, 0.87, 1.0) * (0.93 + 0.07 * noise(p.xz * 6.0));
                float3 skin = snow;
                float3 shine = float3(0.0);
                float gloss = 0.0;
                // The bulb it lies by in a string of lights, and how brightly that lights it.
                float2 string = float2(0.0);
                // Snow lies on all that faces up.
                float lies = ease(0.45, 0.75, n.y);

                if (made < 1.5) {
                    if (ax < 5.0) {
                        // The street: wet asphalt between two wheel tracks of slush, a dashed line.
                        float track = abs(abs(ax - 2.4) - 0.85);
                        float slush = noise(float2(p.x * 3.0, p.z * 0.5)) * 0.6 + noise(p.xz * 5.0) * 0.4;
                        float cover = ease(0.25, 0.7, slush + 0.55 * ease(0.2, 0.7, track) - 0.35 + 0.5 * ease(3.9, 4.8, ax));
                        skin = mix(float3(0.05, 0.055, 0.075), snow * 0.72, cover);
                        if (ax < 0.09 && fract((p.z + cell0 * 18.0) / 4.5) < 0.5) {
                            skin = mix(skin, float3(0.8, 0.6, 0.2), 0.7);
                        }
                        gloss = 1.0 - cover;
                        // The cars' lights on the road.
                        float cz = p.z - (side1 > 0.0 ? cars.x : cars.z);
                        cz = (cz - 36.0 * floor(cz / 36.0 + 0.5)) * side1;
                        float beam = ease(2.0, 4.0, cz) * exp(-(cz - 3.0) * 0.16) * exp(-(ax - 2.4) * (ax - 2.4) / (0.6 + 0.12 * max(cz, 0.0)));
                        shine += float3(1.0, 0.9, 0.7) * beam * 0.55 * (cz > 0.0 ? 1.0 : 0.0);
                        shine += float3(1.0, 0.05, 0.03) * exp(-(cz + 3.2) * (cz + 3.2) * 0.5) * exp(-(ax - 2.4) * (ax - 2.4) * 0.8) * 0.5;
                    } else if (abs(z + 1.6) < 0.75 && ax < 11.5) {
                        skin = mix(snow * 0.55, float3(0.32, 0.27, 0.26), 0.55);
                    }
                    // Windows' light on the snow in front of the house.
                    shine += float3(1.0, 0.55, 0.22) * snow * exp(-max(12.4 - ax, 0.0) * 0.55) * (abs(z) < 5.6 ? 1.0 : exp(-(abs(z) - 5.6) * 1.2)) * (0.14 + 0.28 * had) * (ax < 14.0 ? 1.0 : 0.0);
                    // The fir's lights on the snow round it.
                    shine += (float3(0.9, 0.4, 0.3)) * 0.16 * exp(-length(float2(ax - 9.6, z - 6.0)) * 0.7);
                } else if (made < 2.5) {
                    // Walls in the pastels of a seaside town, boarded; windows with white frames.
                    skin = own < 0.2 ? float3(0.78, 0.42, 0.42) : own < 0.4 ? float3(0.38, 0.62, 0.6) : own < 0.6 ? float3(0.8, 0.68, 0.45) : own < 0.8 ? float3(0.42, 0.5, 0.75) : float3(0.75, 0.72, 0.7);
                    skin *= 0.82 + 0.18 * ease(0.0, 0.25, abs(fract(p.y * 3.5) - 0.5));
                    float u = abs(n.x) > abs(n.z) ? z : h.x;
                    float floors = floor(p.y / 2.75);
                    float2 w = float2((fract(u / 2.5) - 0.5) * 2.5, p.y - floors * 2.75 - 1.5);
                    float2 e = abs(w) - float2(0.62, 0.8);
                    float frame = max(e.x, e.y);
                    bool front = n.x < -0.5 && ax < 16.0;
                    if (front && abs(z + 1.6) < 0.62 && p.y < 2.35) {
                        // The door, with a wreath.
                        skin = own > 0.5 ? float3(0.5, 0.05, 0.06) : float3(0.05, 0.28, 0.14);
                        float wreath = abs(length(float2(z + 1.6, p.y - 1.6)) - 0.26);
                        if (wreath < 0.085) {
                            skin = float3(0.05, 0.3, 0.08);
                            string = float2(floor(angle(z + 1.6, p.y - 1.6) * 3.0) + 9.0, 0.5);
                        }
                    } else if (p.y < wall - 0.25 && frame < 0.13 && !(front && abs(z + 1.6) < 1.9 && p.y < 2.75)) {
                        if (frame > 0.0 || min(abs(w.x), abs(w.y - 0.1)) < 0.035) {
                            skin = float3(0.85);
                        } else {
                            float who = hash(float2(floor(u / 2.5) + cell * 7.0, floors + side1 * 3.0 + (abs(n.x) > abs(n.z) ? 20.0 : 40.0)));
                            float on = max(who > 0.38 ? 0.55 + 0.35 * who : 0.05, min(had, 1.6));
                            // Curtains at the sides, lighter toward the lamp inside.
                            float curtain = ease(0.3, 0.55, abs(w.x)) * 0.45;
                            float3 glow = mix(float3(1.0, 0.62, 0.26), float3(1.0, 0.8, 0.5), exp(-dot(w, w) * 2.0));
                            skin = float3(0.03);
                            shine += glow * on * (1.0 - curtain);
                            gloss = 0.3;
                        }
                    }
                    lies = 0.0;
                } else if (made < 3.5) {
                    // The roof: snow on it, white boards at its edges, lights along them.
                    skin = float3(0.75, 0.76, 0.8);
                    float3 r = kind < 2.5 ? h : h.zyx;
                    if (lies < 0.5) {
                        // The bulbs hang where the roof ends.
                        float along1 = abs(n.y) > 0.3 ? length(r.xy) : (abs(kind < 2.5 ? n.z : n.x) > 0.6 ? r.x * 1.17 : r.z);
                        float g = fract(along1 / 0.42) - 0.5;
                        string = float2(floor(along1 / 0.42) + cell, exp(-g * g * 26.0) * (p.y > wall - 0.5 ? 1.4 + had : 0.5));
                    }
                    // Seen from above: a row of them along the snow's edge, too.
                    float upper = p.y > wall - 0.5 ? 1.0 : 0.0;
                    float rim = kind < 2.5 ? 6.2 - abs(h.z) : 6.2 - abs(h.x);
                    float eave = p.y - wall + 0.3;
                    float edge = min(abs(rim), max(eave, 0.0) * 1.6);
                    float2 g = float2(fract((rim < eave * 1.6 ? r.x * 1.17 : r.z) / 0.55) - 0.5, edge);
                    float c = floor((rim < eave * 1.6 ? r.x * 1.17 : r.z) / 0.55) + cell;
                    string += float2(lies > 0.5 ? c - string.x : 0.0, exp(-g.x * g.x * 22.0 - g.y * g.y * 60.0) * lies * upper * (1.1 + had));
                } else if (made < 4.5) {
                    float row = floor(p.y / 0.22);
                    float2 b = float2(fract((h.x + h.z) / 0.5 + 0.5 * rest(row, 2.0)), fract(p.y / 0.22));
                    skin = mix(float3(0.42, 0.16, 0.12), float3(0.6, 0.55, 0.5), b.x < 0.08 || b.y < 0.14 ? 1.0 : 0.0);
                    float4 stack = chimney(cell, side1, kind);
                    // While someone plays, some on the street flown over are of gold: a light runs up them.
                    float gold1 = abs(street) < 0.5 ? stack.w * game : 0.0;
                    float up1 = fract(p.y * 0.4 - time * 0.7);
                    skin = mix(skin, float3(1.0, 0.7, 0.22) * (b.x < 0.08 || b.y < 0.14 ? 0.6 : 1.0), gold1);
                    shine += float3(1.0, 0.6, 0.14) * gold1 * (0.35 + 0.35 * beat + 0.7 * exp(-up1 * up1 * 30.0));
                    lies *= 1.0 - 0.8 * gold1;
                    // The fire's glow in it, golden when a parcel has come down.
                    shine += float3(1.0, 0.5, 0.15) * (p.y > wall + stack.y - 0.6 ? 1.0 : 0.0) * (0.05 + 0.6 * had);
                } else if (made < 5.5) {
                    skin = float3(0.05, 0.17, 0.09);
                    lies = ease(0.2, 0.6, n.y + 0.4 * noise(p.xz * 5.0) - 0.25) * 0.85;
                    float a = angle(z - 6.0, ax - 9.6);
                    float2 g = float2(a * 3.2 + p.y * 2.2, p.y * 2.6);
                    float2 e = fract(g) - 0.5;
                    string = float2(floor(g.x) + floor(g.y) * 3.0, exp(-dot(e, e) * 26.0) * 1.7);
                    shine += float3(1.0, 0.8, 0.35) * ease(4.7, 5.2, p.y) * 1.5;
                } else if (made < 7.5) {
                    skin = float3(0.3, 0.22, 0.16);
                    lies = 0.0;
                    if (made > 6.5) {
                        float a = angle(z + 6.6, ax - 7.6) / 6.28318 + p.y * 1.6;
                        float line = abs(fract(a) - 0.5);
                        shine += float3(1.0, 0.7, 0.35) * exp(-line * line * 90.0) * (0.7 + 0.8 * lowBands.z);
                    }
                } else if (made < 8.5) {
                    skin = float3(0.1, 0.11, 0.14);
                } else if (made < 9.5) {
                    skin = float3(0.1);
                    shine += n.y < 0.0 ? float3(1.0, 0.75, 0.42) * 2.2 : float3(0.0);
                } else if (made < 10.5) {
                    lies = 0.0;
                    skin = float3(0.04, 0.14, 0.06);
                    string = float2(floor(x * 1.6), exp(-(fract(x * 1.6) - 0.5) * (fract(x * 1.6) - 0.5) * 14.0) * 1.6);
                } else if (made < 13.5) {
                    float cz = p.z - (side1 > 0.0 ? cars.x : cars.z);
                    float number = floor(cz / 36.0 + 0.5) - (side1 > 0.0 ? cars.y : cars.w);
                    cz = (cz - 36.0 * floor(cz / 36.0 + 0.5)) * side1;
                    float paint = hash(float2(number, side1 + 3.0));
                    if (made < 11.5) {
                        skin = paint < 0.25 ? float3(0.7, 0.05, 0.08) : paint < 0.5 ? float3(0.05, 0.45, 0.5) : paint < 0.7 ? float3(0.75, 0.75, 0.78) : paint < 0.85 ? float3(0.85, 0.5, 0.05) : float3(0.08, 0.08, 0.1);
                        gloss = 0.8;
                        float lamp = exp(-dot(float2(abs(ax - 2.4) - 0.65, p.y - 0.68), float2(abs(ax - 2.4) - 0.65, p.y - 0.68)) * 60.0);
                        shine += (cz > 2.0 ? float3(1.0, 0.95, 0.8) * 2.5 : cz < -2.0 ? float3(1.0, 0.06, 0.04) * 1.8 : float3(0.0)) * lamp;
                        lies *= 0.35;
                    } else {
                        skin = made < 12.5 ? float3(0.03, 0.04, 0.06) : float3(0.03);
                        gloss = made < 12.5 ? 1.0 : 0.0;
                        lies *= made < 12.5 ? 0.8 : 0.4;
                    }
                } else if (made < 14.5) {
                    lies = 1.0;
                    // Coal eyes and buttons.
                    float2 c = float2(abs(z + 4.2) - 0.1, p.y - 2.24);
                    if (n.x < -0.3 && (dot(c, c) < 0.0022 || (abs(z + 4.2) < 0.05 && p.y < 1.85 && p.y > 1.2 && fract(p.y * 4.0) < 0.4))) {
                        lies = 0.0;
                        skin = float3(0.02);
                    }
                    if (n.x < -0.3 && length(float2(z + 4.2, p.y - 2.14)) < 0.05) {
                        lies = 0.0;
                        skin = float3(0.9, 0.35, 0.05);
                    }
                } else if (made < 15.5) {
                    skin = float3(0.1, 0.3, 0.13);
                    lies = n.y > 0.0 ? 0.75 : 0.1;
                    shine += float3(0.25, 0.14, 0.05) * 0.5;
                } else {
                    lies = 0.0;
                    skin = float3(0.3, 0.2, 0.05);
                    shine += float3(1.0, 0.72, 0.25) * (0.9 + 0.9 * beat);
                }
                shine += bulb(string.x) * string.y;
                skin = mix(skin, snow, lies);

                // The light: the sky's blue, the moon ahead, the street lamps' gold, the sleigh's
                // own passing over the roofs. Darker in the corners.
                float3 light = mix(float3(0.07, 0.06, 0.12), float3(0.29, 0.35, 0.56), 0.5 + 0.5 * n.y) * (0.35 + 0.65 * dark);
                light += float3(0.62, 0.72, 1.02) * max(0.0, dot(n, moon)) * clamp(free, 0.0, 1.0);
                float3 lamp = float3(5.0, 6.3, 0.0) - float3(ax, p.y, z);
                float d2 = dot(lamp, lamp);
                float below = 0.35 + 0.65 * ease(-0.2, 0.7, lamp.y / sqrt(d2));
                light += float3(1.0, 0.56, 0.22) * (0.25 + 0.75 * max(0.0, dot(n, lamp) / sqrt(d2))) * below * 13.0 / (6.0 + d2) * (0.6 + 0.4 * dark);
                float3 gold = sleigh + along * 3.0 - p;
                float g2 = dot(gold, gold);
                light += float3(1.0, 0.66, 0.32) * max(0.0, dot(n, gold) / sqrt(g2)) * (30.0 + 32.0 * beat) / (30.0 + g2);
                col = skin * light + shine;
                // Wet and shining things show the sky; snow glitters.
                float3 mirror = rd - 2.0 * dot(n, rd) * n;
                float edge = pow(1.0 - max(0.0, -dot(n, rd)), 4.0);
                col += gloss * (haze(float3(mirror.x, abs(mirror.y), mirror.z)) * (0.25 + 0.75 * edge) + float3(1.0, 0.6, 0.25) * exp(-(ax - 5.0) * (ax - 5.0) * 0.5 - z * z * 0.03) * 0.25);
                float glint = hash(floor(p.xz * 14.0) + floor(rd.xz * 40.0));
                col += lies * (glint > 0.994 ? 0.5 : 0.0) * (t < 45.0 ? 1.0 : 0.0) * (0.4 + high);
            }

            // Far things fade into the city's haze.
            col = mix(col, haze(rd), 1.0 - exp(-t * t * 0.000018 - t * 0.0006));
            col *= edges(uv);
            // Bright light rolls off softly; a grain finer than one step hides the steps in the dark.
            col = 1.0 - exp(-col * 1.55);
            col = mix(col, col * col * (3.0 - 2.0 * col), 0.35);
            col += (hash(at + fract(time) * 61.0) - 0.5) / 220.0;
            return half4(half3(clamp(col, 0.0, 1.0)), 1.0);
        }
        """;

    // Laid over the city: what covers it with 1 in w, light in the air with 0.
    private const string TeamSource = Common + """
        // ---- The sleigh, Santa and the reindeer, in their own directions: z on, y up -----------

        float2 deer(float3 p, float n) {
            float lead = n > 3.5 ? 1.0 : 0.0;
            float beat1 = gallop + n * 1.35;
            p.y -= 0.13 * sin(beat1);
            float pitch = 0.1 * cos(beat1);
            p = float3(p.x, p.y + pitch * p.z, p.z);
            float ax = abs(p.x);
            float3 q = float3(ax, p.y, p.z);
            float d1 = stick(p, float3(0.0, 0.62, -0.42), float3(0.0, 0.66, 0.42), 0.23, 0.25);
            d1 = blend(d1, stick(p, float3(0.0, 0.75, 0.48), float3(0.0, 1.2, 0.78), 0.17, 0.11), 0.12);
            d1 = blend(d1, stick(p, float3(0.0, 1.27, 0.8), float3(0.0, 1.15, 1.13), 0.125, 0.07), 0.05);
            d1 = min(d1, stick(q, float3(0.08, 1.34, 0.74), float3(0.25, 1.42, 0.66), 0.045, 0.015));
            // Legs thrown forward and back in turn, bent at the knee.
            float f = sin(beat1 + (p.x > 0.0 ? 0.5 : 0.0));
            float g = sin(beat1 + 2.4 + (p.x > 0.0 ? 0.5 : 0.0));
            float3 k1 = float3(0.13, 0.34 + 0.08 * f, 0.42 + 0.3 * f);
            d1 = blend(d1, stick(q, float3(0.12, 0.62, 0.38), k1, 0.1, 0.055), 0.06);
            float2 legs = float2(d1, 21.0);
            float3 k2 = float3(0.13, 0.32 - 0.05 * g, -0.46 + 0.28 * g);
            legs.x = blend(legs.x, stick(q, float3(0.12, 0.6, -0.4), k2, 0.13, 0.055), 0.06);
            legs = nearer(legs, stick(q, k1, k1 + float3(0.0, -0.36 + 0.14 * f, -0.08 - 0.2 * (1.0 - f) * 0.5), 0.05, 0.035), 22.0);
            legs = nearer(legs, stick(q, k2, k2 + float3(0.0, -0.36 - 0.05 * g, -0.12 + 0.14 * g), 0.05, 0.035), 22.0);
            legs = nearer(legs, length(p - float3(0.0, 0.78, -0.68)) - 0.085, 23.0);
            // Antlers.
            float horn = stick(q, float3(0.05, 1.36, 0.74), float3(0.24, 1.66, 0.6), 0.032, 0.026);
            horn = min(horn, stick(q, float3(0.24, 1.66, 0.6), float3(0.3, 1.98, 0.74), 0.026, 0.012));
            horn = min(horn, stick(q, float3(0.17, 1.55, 0.65), float3(0.2, 1.74, 0.92), 0.024, 0.01));
            horn = min(horn, stick(q, float3(0.24, 1.66, 0.6), float3(0.44, 1.86, 0.52), 0.024, 0.01));
            legs = nearer(legs, horn, 24.0);
            // The harness round the chest, and the nose: Rudolph's shines.
            float ring = max(abs(p.z - 0.24 + 0.2 * (p.y - 0.6)) - 0.045, stick(p, float3(0.0, 0.62, -0.42), float3(0.0, 0.66, 0.42), 0.255, 0.275));
            legs = nearer(legs, ring, 25.0);
            legs = nearer(legs, length(p - float3(0.0, 1.16, 1.2)) - 0.045 - 0.05 * lead, lead > 0.5 ? 27.0 : 26.0);
            return legs;
        }

        float2 team(float3 p) {
            float ax = abs(p.x);
            float3 q = float3(ax, p.y, p.z);
            // The reins and the shaft between the pairs.
            float2 d = float2(stick(q, float3(0.24, 1.4, 0.9), float3(0.3, 0.98, 9.2), 0.014, 0.014), 25.0);
            d = nearer(d, stick(p, float3(0.0, 0.45, 1.3), float3(0.0, 0.72, 10.6), 0.03, 0.02), 31.0);
            // The sleigh and Santa, and a reindeer, only near them: else the distance to a box round them.
            float off = box(p - float3(0.0, 1.12, 0.12), float3(1.2, 1.55, 2.0));
            if (off > 0.3) {
                d.x = min(d.x, off);
            } else {
                // The sleigh: a tub open at the top, higher behind, its front curled up.
                float rise = 0.5 + 0.34 * ease(0.1, -1.2, p.z) + 0.1 * ease(0.6, 1.4, p.z);
                float3 b = p - float3(0.0, 0.42 + rise * 0.5, 0.0);
                float wide = 0.72 + 0.1 * (p.y - 0.4);
                float outer = box(b, float3(wide, rise, 1.28 + 0.16 * (p.y - 0.4))) - 0.08;
                float inner = box(b - float3(0.0, 0.35, 0.0), float3(wide - 0.04, rise + 0.1, 1.2));
                float tub = max(outer, -inner);
                d = nearer(d, tub * 0.85, 30.0);
                float curl = max(abs(length(p.yz - float2(1.22, 1.5)) - 0.24) - 0.05, ax - 0.84);
                d = nearer(d, curl, 31.0);
                d = nearer(d, max(abs(outer) - 0.045, abs(b.y - rise - 0.03) - 0.05), 31.0);
                // The runners, their fronts curled too.
                float run = stick(q, float3(0.66, -0.3, -1.7), float3(0.66, -0.3, 1.5), 0.05, 0.05);
                float3 r = q - float3(0.66, 0.16, 1.5);
                run = min(run, max(length(float2(length(r.yz) - 0.46, r.x)) - 0.05, -r.z - 0.02));
                run = min(run, min(stick(q, float3(0.66, -0.3, -0.8), float3(0.6, 0.15, -0.7), 0.035, 0.035), stick(q, float3(0.66, -0.3, 0.8), float3(0.6, 0.15, 0.7), 0.035, 0.035)));
                d = nearer(d, run, 31.0);
                // The sack behind him, parcels out of it.
                float sack = length((p - float3(0.0, 1.3, -0.68)) * float3(0.95, 0.85, 1.15)) - 0.6 + 0.025 * sin(p.x * 11.0) * sin(p.y * 9.0);
                d = nearer(d, sack * 0.85, 32.0);
                d = nearer(d, box(p - float3(-0.3, 1.98, -0.75), float3(0.2, 0.2, 0.2)), 33.0);
                d = nearer(d, box(p - float3(0.2, 2.03, -0.85), float3(0.17, 0.27, 0.17)), 34.0);
                // Santa.
                float coat = blend(length((p - float3(0.0, 1.18, 0.22)) * float3(1.0, 1.0, 1.0)) - 0.47, length(p - float3(0.0, 1.6, 0.16)) - 0.33, 0.25);
                float3 hand = mix(float3(0.24, 1.42, 0.86), float3(1.02, 2.1, 0.0), toss);
                float3 elbow = mix(float3(0.5, 1.3, 0.5), float3(0.74, 1.62, 0.02), toss);
                float arm = min(stick(p, float3(0.33, 1.68, 0.16), elbow, 0.14, 0.12), stick(p, elbow, hand, 0.12, 0.1));
                arm = min(arm, min(stick(p, float3(-0.33, 1.68, 0.16), float3(-0.5, 1.3, 0.5), 0.14, 0.12), stick(p, float3(-0.5, 1.3, 0.5), float3(-0.24, 1.42, 0.84), 0.12, 0.1)));
                coat = blend(coat, arm, 0.08);
                coat = min(coat, stick(q, float3(0.2, 0.95, 0.4), float3(0.24, 0.92, 0.98), 0.17, 0.15));
                d = nearer(d, coat, 35.0);
                d = nearer(d, min(length(p - hand) - 0.115, length(p - float3(-0.24, 1.42, 0.86)) - 0.115), 36.0);
                d = nearer(d, max(abs(p.y - 1.22) - 0.055, length(p - float3(0.0, 1.18, 0.22)) - 0.485), 36.0);
                d = nearer(d, box(p - float3(0.0, 1.22, 0.7), float3(0.08, 0.075, 0.02)), 31.0);
                float head = length(p - float3(0.0, 2.02, 0.22)) - 0.215;
                d = nearer(d, min(head, length(p - float3(0.0, 2.02, 0.45)) - 0.05), 37.0);
                float beard = blend(length((p - float3(0.0, 1.84, 0.34)) * float3(1.0, 0.85, 1.2)) - 0.2, length((p - float3(0.0, 1.95, 0.38)) * float3(0.8, 1.5, 1.0)) - 0.13, 0.05);
                float trim = length(float2(length((p - float3(0.0, 2.13, 0.2)).xz) - 0.2, p.y - 2.13)) - 0.065;
                float white = min(beard, min(trim, length(p - float3(0.05, 2.36, -0.32)) - 0.085));
                white = min(white, length(p - mix(elbow, hand, 0.8)) - 0.125);
                white = min(white, length(p - float3(-0.3, 1.4, 0.76)) - 0.125);
                white = min(white, max(abs(p.x) - 0.06, length(p - float3(0.0, 1.18, 0.22)) - 0.49));
                d = nearer(d, white, 38.0);
                d = nearer(d, min(stick(p, float3(0.0, 2.16, 0.2), float3(0.02, 2.46, 0.02), 0.19, 0.1), stick(p, float3(0.02, 2.46, 0.02), float3(0.05, 2.38, -0.28), 0.1, 0.05)), 35.0);
            }
            // The team before him: four pairs, and Rudolph alone in front.
            float n = clamp(floor((p.z - 3.3) / 1.95 + 0.5), 0.0, 4.0);
            float3 e = float3(p.x, p.y - 0.12, p.z - 3.3 - n * 1.95);
            if (n < 3.5) {
                e.x = ax - 0.58;
            }
            off = box(e - float3(0.0, 0.98, 0.15), float3(0.5, 1.3, 1.25));
            if (off > 0.3) {
                d.x = min(d.x, off);
            } else {
                float2 a = deer(e, n);
                if (a.x < d.x) {
                    d = a;
                }
            }
            return d;
        }

        float3 paper(float n) {
            return n < 0.5 ? float3(0.85, 0.05, 0.07) : n < 1.5 ? float3(0.05, 0.5, 0.16) : n < 2.5 ? float3(0.9, 0.92, 1.0) : n < 3.5 ? float3(0.95, 0.12, 0.45) : float3(0.95, 0.6, 0.1);
        }

        half4 main(float2 at) {
            float2 uv = float2(at.x - 0.5 * resolution.x, 0.5 * resolution.y - at.y) / resolution.y;
            float3 rd = normalize(ahead * focal + right * uv.x + up * uv.y) + 0.00001;
            float3 moon = normalize(float3(-0.42, 0.36, 1.0));
            float3 col = float3(0.0);
            float solid = 0.0;
            float best = 900.0;

            // Parcels on their way down.
            for (int i = 0; i < 4; i++) {
                float size = parcelAt[i].w;
                if (size > 0.0) {
                    float3 o = eye - parcelAt[i].xyz;
                    float c1 = cos(parcelTurn[i].x);
                    float s1 = sin(parcelTurn[i].x);
                    float c2 = cos(parcelTurn[i].y);
                    float s2 = sin(parcelTurn[i].y);
                    o = float3(c1 * o.x + s1 * o.z, o.y, c1 * o.z - s1 * o.x);
                    o = float3(o.x, c2 * o.y + s2 * o.z, c2 * o.z - s2 * o.y);
                    float3 r = float3(c1 * rd.x + s1 * rd.z, rd.y, c1 * rd.z - s1 * rd.x);
                    r = float3(r.x, c2 * r.y + s2 * r.z, c2 * r.z - s2 * r.y);
                    float2 hit = hitBox(o, r, float3(size));
                    if (hit.x > 0.0 && hit.x < best) {
                        best = hit.x;
                        solid = 1.0;
                        float3 q = (o + r * hit.x) / size;
                        float2 f = hit.y < 0.5 ? q.yz : hit.y < 1.5 ? q.xz : q.xy;
                        float ribbon = min(abs(f.x), abs(f.y)) < 0.17 ? 1.0 : 0.0;
                        col = mix(paper(parcelTurn[i].z), float3(1.0, 0.8, 0.35), ribbon) * (hit.y < 0.5 ? 0.55 : hit.y < 1.5 ? 0.72 : 0.4);
                        col += float3(0.12, 0.07, 0.02) * (0.4 + beat);
                    }
                    // Golden light round it.
                    float near1 = dot(parcelAt[i].xyz - eye, rd);
                    if (near1 > 0.0 && near1 < best + 1.0) {
                        float off = length(eye + rd * near1 - parcelAt[i].xyz);
                        col += float3(1.0, 0.62, 0.22) * 0.32 * exp(-off * off * 1.3);
                    }
                }
            }

            // Balloons and airships over the houses: higher than any chimney, so nothing of the city is before them.
            for (int i = 0; i < 4; i++) {
                if (balloonAt[i].w > 0.0) {
                    float ship = balloonAt[i].w > 1.5 ? 1.0 : 0.0;
                    float3 o = eye - balloonAt[i].xyz;
                    float3 size = mix(float3(5.4, 6.4, 5.4), float3(4.4, 4.4, 11.0), ship) * balloonLook[i].z;
                    float3 a = o / size;
                    float3 b = rd / size;
                    float bb = dot(b, b);
                    float ab = dot(a, b);
                    float under = ab * ab - bb * (dot(a, a) - 1.0);
                    float what = 0.0;
                    float met = best;
                    float3 n = float3(0.0);
                    if (under > 0.0) {
                        float t = (-ab - sqrt(under)) / bb;
                        if (t > 0.0 && t < met) {
                            met = t;
                            what = 1.0;
                            n = normalize((a + b * t) / size);
                        }
                    }
                    // The basket under a balloon, or the cabin under an airship; and the airship's fins.
                    float2 hit = hitBox(o - mix(float3(0.0, -8.0, 0.0), float3(0.0, -4.7, 2.0), ship) * balloonLook[i].z, rd, mix(float3(0.75, 0.6, 0.75), float3(0.9, 0.7, 2.6), ship) * balloonLook[i].z);
                    if (hit.x > 0.0 && hit.x < met) {
                        met = hit.x;
                        what = 2.0;
                        n = hit.y < 0.5 ? float3(-sign(rd.x), 0.0, 0.0) : hit.y < 1.5 ? float3(0.0, -sign(rd.y), 0.0) : float3(0.0, 0.0, -sign(rd.z));
                    }
                    if (ship > 0.5) {
                        float2 fin = hitBox(o - float3(0.0, 0.0, -9.0), rd, float3(0.14, 4.6, 1.7));
                        float2 fin2 = hitBox(o - float3(0.0, 0.0, -9.0), rd, float3(4.6, 0.14, 1.7));
                        if (fin2.x > 0.0 && (fin.x < 0.0 || fin2.x < fin.x)) {
                            fin = fin2;
                        }
                        if (fin.x > 0.0 && fin.x < met) {
                            met = fin.x;
                            what = 3.0;
                            n = fin.y < 0.5 ? float3(-sign(rd.x), 0.0, 0.0) : fin.y < 1.5 ? float3(0.0, -sign(rd.y), 0.0) : float3(0.0, 0.0, -sign(rd.z));
                        }
                    }
                    if (what > 0.5) {
                        best = met;
                        solid = 1.0;
                        float3 p = o + rd * met;
                        float c = balloonLook[i].x;
                        float3 one = c < 0.5 ? float3(0.80, 0.04, 0.06) : c < 1.5 ? float3(0.04, 0.42, 0.17) : c < 2.5 ? float3(0.10, 0.20, 0.72) : float3(0.55, 0.08, 0.50);
                        float3 two = c < 0.5 ? float3(0.95, 0.93, 0.92) : c < 1.5 ? float3(0.95, 0.66, 0.20) : c < 2.5 ? float3(0.80, 0.86, 0.98) : float3(0.98, 0.76, 0.30);
                        float3 skin = one;
                        float3 shine = float3(0.0);
                        if (what < 1.5) {
                            // Cloth in long strips, a seam between them and each a little rounded.
                            float round1 = ship > 0.5 ? angle(p.y, p.x) : angle(p.z, p.x) + balloonLook[i].y;
                            float g = round1 * 16.0 / 6.28318;
                            float in1 = abs(fract(g) - 0.5);
                            skin = rest(floor(g), 2.0) < 1.0 ? one : two;
                            skin *= 0.72 + 0.28 * ease(0.5, 0.3, in1);
                            float where = ship > 0.5 ? p.z : p.y + 0.6;
                            // A belt round it with a row of lights.
                            if (abs(where) < 0.75) {
                                skin = two * 0.9;
                                float2 e = float2(fract(g * 2.0) - 0.5, where * 1.2);
                                shine += bulb(floor(g * 2.0)) * exp(-dot(e, e) * 16.0) * 1.8;
                            }
                            // The burner's flame shines through the cloth from below; snow lies on top.
                            shine += skin * float3(1.0, 0.55, 0.2) * (ship > 0.5 ? 0.12 : ease(1.5, -6.0, p.y) * (0.75 + 0.7 * beat));
                            skin = mix(skin, float3(0.80, 0.87, 1.0), ease(0.62, 0.86, n.y + 0.12 * noise(p.xz * 1.3)));
                        } else if (what < 2.5) {
                            skin = float3(0.34, 0.2, 0.1) * (0.8 + 0.2 * sin(p.y * 22.0) * sin((p.x + p.z) * 22.0));
                            if (ship > 0.5 && abs(n.y) < 0.5 && abs(p.y + 4.6) < 0.28 && abs(fract((p.z + p.x) * 0.9) - 0.5) < 0.34) {
                                shine += float3(1.0, 0.72, 0.36) * 1.2;
                            }
                        }
                        float3 light = mix(float3(0.30, 0.17, 0.20), float3(0.27, 0.32, 0.52), 0.5 + 0.5 * n.y);
                        light += float3(0.75, 0.82, 1.05) * max(0.0, dot(n, moon));
                        light += float3(1.0, 0.82, 0.62) * max(0.0, dot(n, normalize(float3(0.3, 0.7, 0.0) - rd))) * 0.65;
                        float edge = pow(1.0 - max(0.0, -dot(n, rd)), 3.0);
                        col = skin * light + shine + edge * float3(0.14, 0.17, 0.3);
                        col = mix(col, haze(rd), 1.0 - exp(-met * met * 0.000018 - met * 0.0006));
                    }
                }
            }

            // The sleigh and its team, looked for only in the box of air they fly in.
            float3 o = eye - sleigh;
            o = float3(dot(o, side), dot(o, over), dot(o, along));
            float3 r = float3(dot(rd, side), dot(rd, over), dot(rd, along));
            float3 middle = float3(0.0, 1.05, 5.0);
            float3 room = float3(1.35, 1.75, 7.4);
            float2 in1 = hitBox(o - middle, r, room);
            if (in1.x != -1.0 && in1.x < best) {
                float tt = max(in1.x, 0.02);
                float end = min(best, tt + 17.0);
                float what = 0.0;
                // As in the city: along the ray, then the face, then how open it lies.
                float stage = 0.0;
                float3 p = float3(0.0);
                float3 n = float3(0.0);
                float dark = 1.0;
                for (int i = 0; i < 88; i++) {
                    float3 corner = stage < 1.5 ? float3(1.0, -1.0, -1.0) : stage < 2.5 ? float3(-1.0, -1.0, 1.0) : stage < 3.5 ? float3(-1.0, 1.0, -1.0) : float3(1.0);
                    float2 d = team(stage < 0.5 ? o + r * tt : stage < 4.5 ? p + corner * 0.006 : p + n * 0.16);
                    if (stage < 0.5) {
                        if (d.x < 0.0008 * tt) {
                            what = d.y;
                            p = o + r * tt;
                            stage = 1.0;
                        } else {
                            tt += d.x * 0.85;
                            if (tt > end) {
                                break;
                            }
                        }
                    } else if (stage < 4.5) {
                        n += corner * d.x;
                        stage += 1.0;
                        if (stage > 4.5) {
                            n = normalize(n);
                        }
                    } else {
                        dark = 0.4 + 0.6 * clamp(d.x / 0.16, 0.0, 1.0);
                        break;
                    }
                }
                if (what > 0.5 && stage > 4.5) {
                    solid = 1.0;
                    float3 skin = float3(0.33, 0.2, 0.12);
                    float3 shine = float3(0.0);
                    float gloss = 0.1;
                    if (what < 21.5) {
                        // Fur, paler under the belly and on the chest.
                        skin = mix(float3(0.36, 0.21, 0.12), float3(0.72, 0.6, 0.48), ease(0.1, 0.9, -n.y) * 0.8);
                        skin *= 0.85 + 0.3 * noise(p.zy * 24.0 + p.x * 9.0);
                    } else if (what < 22.5) {
                        skin = float3(0.2, 0.12, 0.08);
                    } else if (what < 23.5) {
                        skin = float3(0.85, 0.8, 0.75);
                    } else if (what < 24.5) {
                        skin = float3(0.62, 0.48, 0.34);
                    } else if (what < 25.5) {
                        skin = float3(0.72, 0.05, 0.06);
                        shine = float3(1.0, 0.7, 0.2) * (fract(p.y * 9.0) < 0.3 ? 0.35 : 0.0);
                    } else if (what < 26.5) {
                        skin = float3(0.03);
                        gloss = 0.6;
                    } else if (what < 27.5) {
                        shine = float3(1.0, 0.08, 0.05) * (1.4 + 2.2 * beat);
                    } else if (what < 30.5) {
                        // Red lacquer with gold scrolls and a row of lights.
                        skin = float3(0.62, 0.025, 0.04);
                        gloss = 0.8;
                        if (abs(n.z) > 0.7 && p.z < 0.0) {
                            // A star in gold on its back.
                            float2 q = float2(p.x, p.y - 0.72);
                            float a = angle(q.x, q.y) * 5.0 / 6.28318;
                            float star = length(q) * (0.8 + 0.84 * abs(fract(a + 0.5) - 0.5));
                            float board = max(abs(p.x) / 0.62, abs(p.y - 0.72) / 0.62);
                            skin = star < 0.3 || abs(board - 0.95) < 0.035 ? float3(0.95, 0.62, 0.18) : skin;
                        }
                        if (abs(n.x) > 0.7) {
                            float2 q = float2(fract(p.z * 1.6) - 0.5, (p.y - 0.62) * 1.6);
                            float scroll = abs(length(q) - 0.26);
                            skin = scroll < 0.05 || abs(p.y - 0.3) < 0.03 ? float3(0.95, 0.62, 0.18) : skin;
                            float2 e = float2(fract(p.z * 3.2) - 0.5, (p.y - 0.98) * 3.2);
                            shine = bulb(floor(p.z * 3.2)) * exp(-dot(e, e) * 40.0) * 1.8;
                        }
                    } else if (what < 31.5) {
                        skin = float3(1.0, 0.66, 0.22);
                        gloss = 1.0;
                    } else if (what < 32.5) {
                        skin = float3(0.36, 0.22, 0.12) * (0.85 + 0.15 * sin(p.y * 60.0) * sin((p.x + p.z) * 60.0));
                    } else if (what < 34.5) {
                        float3 q = what < 33.5 ? p - float3(-0.3, 1.98, -0.75) : p - float3(0.2, 2.03, -0.85);
                        skin = min(abs(q.x), abs(q.z)) < 0.04 ? float3(1.0, 0.8, 0.4) : what < 33.5 ? float3(0.06, 0.5, 0.2) : float3(0.12, 0.25, 0.85);
                    } else if (what < 35.5) {
                        skin = float3(0.78, 0.03, 0.045);
                    } else if (what < 36.5) {
                        skin = float3(0.03, 0.03, 0.035);
                        gloss = 0.4;
                    } else if (what < 37.5) {
                        skin = float3(0.9, 0.55, 0.42);
                        // Eyes and red cheeks.
                        float2 q = float2(abs(p.x) - 0.075, p.y - 2.07);
                        if (p.z > 0.3 && dot(q, q) < 0.0007) {
                            skin = float3(0.02);
                        }
                        skin = mix(skin, float3(0.95, 0.25, 0.2), exp(-dot(float2(abs(p.x) - 0.12, p.y - 2.0), float2(abs(p.x) - 0.12, p.y - 2.0)) * 300.0) * 0.6);
                    } else {
                        skin = float3(0.95, 0.95, 0.97) * (0.9 + 0.1 * noise(p.xy * 40.0));
                    }
                    float3 m = float3(dot(moon, side), dot(moon, over), dot(moon, along));
                    // The moon from ahead, the city's glow from below, and light from beside the camera
                    // so that they are seen against the night.
                    float3 light = mix(float3(0.42, 0.2, 0.2), float3(0.27, 0.32, 0.52), 0.5 + 0.5 * n.y) * dark;
                    light += float3(0.75, 0.82, 1.05) * max(0.0, dot(n, m));
                    float3 key = normalize(-r + float3(0.5, 0.75, 0.0));
                    light += float3(1.0, 0.82, 0.62) * max(0.0, dot(n, key)) * 0.75 * dark;
                    float edge = pow(1.0 - max(0.0, -dot(n, r)), 3.0);
                    float3 mirror = r - 2.0 * dot(n, r) * n;
                    float hot = pow(max(0.0, dot(mirror, key)), 24.0) + pow(max(0.0, dot(mirror, m)), 24.0);
                    col = skin * light + shine + gloss * (hot * 0.7 * mix(float3(1.0), skin, 0.5) + edge * float3(0.18, 0.16, 0.26)) + edge * float3(0.16, 0.18, 0.3) * dark;
                    // Rudolph's nose lights the ones near it.
                    col += float3(1.0, 0.08, 0.04) * exp(-length(p - float3(0.0, 1.28, 12.3)) * 6.0) * (0.5 + beat);
                }
            }
            // The nose's light in the air.
            float3 nose = sleigh + along * 12.3 + over * 1.28;
            float past = dot(nose - eye, rd);
            if (past > 0.0) {
                float off = length(eye + rd * past - nose);
                col += float3(1.0, 0.1, 0.05) * (0.35 + 0.65 * beat) * exp(-off * off * 32.0) * (past < best + 1.0 ? 1.0 : 0.0);
            }

            // Bright light rolls off softly, as in the city.
            col = 1.0 - exp(-col * 1.55);
            col = mix(col, col * col * (3.0 - 2.0 * col), 0.35);
            return half4(half3(clamp(col, 0.0, 1.0)), solid);
        }
        """;

    // The last pass: stair-steps along edges smoothed, and the glow of what is bright laid on.
    private const string FilmSource = """
        uniform shader scene;
        uniform shader near;
        uniform shader far;

        float bright(float3 c) {
            return dot(c, float3(0.3, 0.59, 0.11));
        }

        half4 main(float2 at) {
            float3 m = sample(scene, at).rgb;
            float a = bright(sample(scene, at + float2(-0.75, -0.75)).rgb);
            float b = bright(sample(scene, at + float2(0.75, -0.75)).rgb);
            float c = bright(sample(scene, at + float2(-0.75, 0.75)).rgb);
            float d = bright(sample(scene, at + float2(0.75, 0.75)).rgb);
            float e = bright(m);
            float low = min(e, min(min(a, b), min(c, d)));
            float top = max(e, max(max(a, b), max(c, d)));
            if (top - low > max(0.04, top * 0.12)) {
                // Along the edge, half a pixel and two each way.
                float2 way = float2((c + d) - (a + b), (a + c) - (b + d));
                float less = max((a + b + c + d) * 0.03, 0.008);
                way = clamp(way / (min(abs(way.x), abs(way.y)) + less), -6.0, 6.0);
                float3 one = 0.5 * (sample(scene, at - way * 0.1667).rgb + sample(scene, at + way * 0.1667).rgb);
                float3 two = 0.5 * one + 0.25 * (sample(scene, at - way * 0.5).rgb + sample(scene, at + way * 0.5).rgb);
                float l = bright(two);
                m = l < low || l > top ? one : two;
            }
            float3 glow = sample(near, at * 0.5).rgb * 0.55 + sample(far, at * 0.125).rgb * 0.6;
            return half4(half3(1.0 - (1.0 - m) * (1.0 - clamp(glow, 0.0, 1.0))), 1.0);
        }
        """;
}
