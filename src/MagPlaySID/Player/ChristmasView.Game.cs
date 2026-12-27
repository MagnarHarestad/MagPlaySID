using System.Numerics;
using Avalonia.Controls;
using Avalonia.Media;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// The game in the Christmas meter: a joystick or gamepad that is moved takes the reins. The stick
/// steers the sleigh from side to side and up and down, any button drops a parcel, and one that goes
/// down a chimney scores. Santa throws it on over the reindeer, so that it can be seen all the way, and a
/// ring before the team shows where one thrown now would come to the roofs. The first down a chimney is
/// worth 100, the next one in a row 200, up to 500, and a chimney of gold 500 more; one that misses costs nothing but
/// the row, but one that comes down on a car costs points, and the ring is red where it would. Balloons and airships
/// hang over the one row of houses or the other, too large to get past there: the sleigh has to go over to the houses
/// on the other side of the street, or is knocked over to them, which costs points too.
/// When nobody has touched the stick for a while, Santa flies himself again.
/// Only with a graphics card: the plain picture shows the street from the side, where there is
/// nothing to aim at.
/// </summary>
internal sealed partial class ChristmasView
{
    /// <summary>The seconds without a touch until Santa has the reins back, and how long that takes.</summary>
    private const float Patience = 15, Handover = 3;

    /// <summary>How far the stick has to be moved to begin.</summary>
    private const float Meant = 0.35f;

    /// <summary>How far to a side the sleigh can fly, over the outermost chimneys, and how high.</summary>
    private const float Widest = 22, Lowest = 13.4f, Highest = 21;

    /// <summary>The metres a second the stick held out gives, to a side and up.</summary>
    private static readonly Vector2 Steering = new(15, 7);

    /// <summary>How far beside the chimney and before or after it a parcel still finds its way in.</summary>
    private const float Beside = 1.6f, Along = 2.4f;

    /// <summary>What a parcel down a chimney is worth, up to so many times that in a row, and what one of gold gives
    /// more; and what it costs to hit a car, and to fly into a balloon.</summary>
    private const int Each = 100, MostInRow = 5, Gold = 500, CarCosts = 300, BalloonCosts = 200;

    /// <summary>The camera while someone plays: behind and above, the chimneys to come under the team.</summary>
    private static readonly Shot Playing = new(180, 30, 26, 8.5f, 1.1f);

    /// <summary>How far to a side the camera goes of what the sleigh does: it stays nearer the middle of the
    /// street, so the sleigh does not hide the chimneys it flies over.</summary>
    private const float CameraToSide = 0.6f;

    /// <summary>A parcel thrown: how fast forwards from the sleigh, how fast up, and how fast it is pulled
    /// down again.</summary>
    private const float ThrownOn = 20, ThrownUp = 8, Pull = 44;

    private readonly Gamepads _pads = new();
    private volatile bool _inFront = true;
    private bool _playing;
    private int _pressed = -1;
    private float _touchedAt, _begunAt = -100, _endedAt = -100;

    /// <summary>The most ever scored: set as the meter is made, told by <see cref="BestBeaten"/> as it grows.</summary>
    public int Best { get; set; }

    /// <summary>There is a new high score: this one. Told on the render thread.</summary>
    public event Action<int>? BestBeaten;

    /// <summary>A stick held in another program is not meant for this one.</summary>
    public override void Render(DrawingContext context)
    {
        _inFront = TopLevel.GetTopLevel(this) is not Window { IsActive: false };
        base.Render(context);
    }

    // ---------------------------------------------------------------------------------------------
    // The way flown by hand.

    /// <summary>How much of the way is the player's: all of it while they play, less and less as Santa
    /// takes over.</summary>
    private float _share;

    /// <summary>The same coming on softly, for the camera and how the team leans.</summary>
    private float _calm;
    private Vector2 _at, _drift;

    /// <summary>Where the sleigh was at each of the last metres along the street, and the last of them.</summary>
    private readonly Vector2[] _flown = new Vector2[64];
    private long _flownTo;

    /// <summary>Where the sleigh was, is or is on its way to, by how far along the street.</summary>
    private Vector2 At(double z)
    {
        if (_share <= 0)
            return Way(z);
        var own = z >= _z ? _at + (_drift * (float)((z - _z) / _speed)) : Flown(z);
        return _share >= 1 ? own : Vector2.Lerp(Way(z), own, _share * _share * (3 - (2 * _share)));
    }

    private Vector2 Flown(double z)
    {
        long metre = (long)Math.Floor(z);
        if (metre >= _flownTo)
            return Vector2.Lerp(_flown[_flownTo & 63], _at, (float)((z - _flownTo) / Math.Max(0.001, _z - _flownTo)));
        metre = Math.Max(metre, _flownTo - 63);
        return Vector2.Lerp(_flown[metre & 63], _flown[(metre + 1) & 63], (float)Math.Clamp(z - metre, 0, 1));
    }

    /// <summary>What the player does: at each picture, before the sleigh is moved.</summary>
    private (Vector2 Stick, bool Drop) Hands()
    {
        if (_inFront)
            _pads.Want();
        var (x, y, presses) = _pads.Now;
        bool drop = _pressed >= 0 && presses != _pressed;
        _pressed = presses;
        var stick = new Vector2(x, y);
        if (drop || stick.Length() > (_playing ? 0 : Meant))
        {
            _touchedAt = _now;
            if (!_playing)
                Begin();
        }
        else if (_playing && _now - _touchedAt > Patience)
            End();
        return (stick, drop);
    }

    private void Begin()
    {
        // From where the sleigh is and as it moves: nothing jumps.
        var way = new Vector2[_flown.Length];
        long to = (long)Math.Floor(_z);
        for (int i = 0; i < way.Length; i++)
            way[(to - i) & 63] = At(to - i);
        (var at, _drift) = (At(_z), (At(_z) - At(_z - 1)) * _speed);
        way.CopyTo(_flown, 0);
        (_flownTo, _at, _share) = (to, at, 1);
        _playing = true;
        (_score, _row, _shown) = (0, 0, 0);
        _begunAt = _now;
        // The first balloon so far off that there is time to see it.
        _balloonsFrom = (int)Math.Floor((Cell0 + 5.0) / Balloonless);
        Array.Clear(_bumps);
        (_shotFrom, _shot, _shotAt, _shotTakes) = (Now(), Playing, _now, 1.8f);
    }

    private void End()
    {
        _playing = false;
        _endedAt = _now;
        NextShot();
    }

    /// <summary>The sleigh moved to the side and up or down, as it went from <paramref name="was"/> to
    /// where it is now along the street.</summary>
    private void Steer(Vector2 stick, double was, float step)
    {
        _calm = _playing || _calm > 0.001f ? _calm + (((_playing ? 1 : 0) - _calm) * (1 - MathF.Exp(-step / 0.6f))) : 0;
        if (_share <= 0 || step <= 0)
            return;
        var wanted = _playing ? stick * Steering : Vector2.Zero;
        // Just knocked away by a balloon: the reins do nothing yet.
        if (_playing && _now - _knockedAt < 0.5f)
            wanted = new Vector2(_knockedTo * Steering.X, 0);
        // Slower towards the edges of the sky it has, so it comes to rest there.
        wanted = Vector2.Clamp(wanted, (new Vector2(-Widest, Lowest) - _at) / 0.25f, (new Vector2(Widest, Highest) - _at) / 0.25f);
        _drift += (wanted - _drift) * (1 - MathF.Exp(-step / 0.16f));
        var from = _at;
        _at += _drift * step;
        for (long metre = _flownTo + 1; metre <= _z; metre++)
        {
            _flown[metre & 63] = Vector2.Lerp(from, _at, (float)((metre - was) / Math.Max(0.001, _z - was)));
            _flownTo = metre;
        }
        if (!_playing)
            _share = Math.Max(0, _share - (step / Handover));
    }

    // ---------------------------------------------------------------------------------------------
    // The parcels dropped by hand.

    /// <summary>A parcel that came down beside a chimney, in a puff of snow - or of sparks, on a car.</summary>
    private struct Miss
    {
        public Vector3 Down;
        public double Z;
        public float At;
        public bool OnCar;
    }

    /// <summary>What a parcel was worth or cost, going up from where it came down: Z is how far along the street that
    /// is, and Moves how fast it goes on there, for a car.</summary>
    private struct Worth
    {
        public Vector3 From;
        public double Z;
        public int Points;
        public bool Golden;
        public float At, Moves;
    }

    private readonly Miss[] _misses = new Miss[Parcels];
    private readonly Worth[] _worths = new Worth[Parcels];
    private int _nextMiss, _nextWorth, _score, _row;

    private Parcel InHand() => new()
    {
        Alive = true,
        ByHand = true,
        Thrown = _now,
        Z = _z,
        Speed = _speed + ThrownOn,
        From = Sleigh with { Z = 0 } + new Vector3(0.9f, 1.9f, -0.2f),
    };

    /// <summary>A parcel dropped by hand, so many seconds later: out of Santa's hand, in over the reindeer
    /// and down before them. Told from the lot the sleigh is over.</summary>
    private Vector3 Falling(in Parcel parcel, float age)
    {
        float hand = Math.Max(0, 1 - (age / 0.4f));
        return new Vector3(parcel.From.X - (0.9f * (1 - (hand * hand))), parcel.From.Y + (ThrownUp * age) - (Pull / 2 * age * age),
            parcel.From.Z + (float)(parcel.Z - Origin) + (parcel.Speed * age));
    }

    /// <summary>The parcel followed down to the first thing it meets: into a chimney if it comes near
    /// one that has had none, else on a roof or the ground.</summary>
    private void Land(ref Parcel parcel)
    {
        const float step = 1 / 60f;
        float above = float.MaxValue;
        for (float age = 0; age < 3; age += step)
        {
            var p = Falling(parcel, age);
            int lot = (int)MathF.Floor(p.Z / Lot), side = p.X >= 0 ? 1 : -1;
            var chimney = Chimney(Cell0 + lot, side);
            if (above > chimney.Y && p.Y <= chimney.Y && Near(p, chimney) && !Had(Cell0 + lot, side))
            {
                (parcel.Takes, parcel.Cell, parcel.Side) = (age, Cell0 + lot, side);
                return;
            }
            above = p.Y;
            if (p.Y <= 1.5f && Math.Abs(Math.Abs(p.X) - 2.4f) < 1.2f && FromCar(p.X, p.Z + Origin, parcel.Thrown + age) < 2.6)
            {
                (parcel.Takes, parcel.Side, parcel.OnCar) = (age, 0, true);
                return;
            }
            if (InBalloon(p, 0.2f) >= 0)
            {
                (parcel.Takes, parcel.Side) = (age, 0);
                return;
            }
            if (p.Y <= Ground(p.X, p.Z - ((lot + 0.5f) * Lot), KindOf(Cell0 + lot, side)))
            {
                (parcel.Takes, parcel.Side) = (age, 0);
                return;
            }
        }
        (parcel.Takes, parcel.Side) = (3, 0);
    }

    /// <summary>Where one of the cars on a side of the street is at a time; the others are a whole number of
    /// <see cref="CarsApart"/> from it.</summary>
    private static double Cars(float x, double time) => x >= 0 ? time * 9 : (-time * 10.5) + 13;

    private static double FromCar(float x, double z, double time)
    {
        double from = z - Cars(x, time);
        return Math.Abs(from - (CarsApart * Math.Round(from / CarsApart)));
    }

    private static bool Near(Vector3 p, Vector3 chimney)
    {
        float x = (p.X - chimney.X) / Beside, z = (p.Z - chimney.Z) / Along;
        return (x * x) + (z * z) < 1;
    }

    /// <summary>How high the roof or the ground is, <paramref name="z"/> from the middle of a lot: as in the shader.</summary>
    private static float Ground(float x, float z, int kind)
    {
        float across = Math.Abs(x) - HouseAt, wall = kind % 2 == 1 ? 7.2f : 4.6f;
        // The ridge goes along the street on some, across it on the others.
        var (off, end) = kind <= 2 ? (Math.Abs(across) / 5.2f, Math.Abs(z) / 6.2f) : (Math.Abs(z) / 6.2f, Math.Abs(across) / 5.2f);
        return off < 1 && end < 1 ? wall + (3.1f * (1 - off)) + 0.3f : 0.6f;
    }

    private void Drop()
    {
        int free = Array.FindIndex(_parcels, p => !p.Alive);
        if (free < 0 || _now - _thrownAt < 0.2f)
            return;
        var parcel = InHand();
        parcel.Colour = _random.Next(5);
        Land(ref parcel);
        _parcels[free] = parcel;
        _thrownAt = _now;
    }

    /// <summary>A parcel dropped by hand has come down.</summary>
    private void Down(in Parcel parcel)
    {
        if (parcel.Side == 0)
        {
            _row = 0;
            var down = Falling(parcel, parcel.Takes);
            _misses[_nextMiss] = new Miss { Down = down with { Z = parcel.From.Z + (parcel.Speed * parcel.Takes) }, Z = parcel.Z, At = _now, OnCar = parcel.OnCar };
            _nextMiss = (_nextMiss + 1) % _misses.Length;
            if (parcel.OnCar && _playing)
                Count(-CarCosts, down, down.X >= 0 ? 9 : -10.5f);
            return;
        }
        // One still in the air as the game ended lights its house, but the score is told.
        if (!_playing)
            return;
        _row++;
        bool golden = Golden(parcel.Cell, parcel.Side);
        Count((Each * Math.Min(MostInRow, _row)) + (golden ? Gold : 0), Chimney(parcel.Cell, parcel.Side), 0, golden);
    }

    /// <summary>Points given or taken, told over the place they came from.</summary>
    private void Count(int points, Vector3 from, float moves = 0, bool golden = false)
    {
        _score += points;
        _worths[_nextWorth] = new Worth { From = from, Z = from.Z + Origin, Points = points, Golden = golden, At = _now, Moves = moves };
        _nextWorth = (_nextWorth + 1) % _worths.Length;
        if (_score > Best)
        {
            Best = _score;
            BestBeaten?.Invoke(Best);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // What is in the way.

    /// <summary>So many lots there are to each balloon, and the most of them seen at once: as in the shader.</summary>
    private const int Balloonless = 4, BalloonsSeen = 4;

    /// <summary>A balloon, or an airship: where it hangs, how large it is to each side, its number and on which side
    /// of the street. Nothing of it is there when its number is -1.</summary>
    private readonly record struct Balloon(Vector3 At, Vector3 Size, int Number, int Side, bool Ship);

    /// <summary>A balloon flown into: it swings away, up from the houses.</summary>
    private struct Bump
    {
        public int Number;
        public float At;
    }

    private readonly Bump[] _bumps = new Bump[4];
    private readonly float[] _balloonAt = new float[BalloonsSeen * 4], _balloonLook = new float[BalloonsSeen * 4];
    private readonly Balloon[] _balloons = new Balloon[BalloonsSeen];
    private int _balloonsFrom, _nextBump;
    private float _knockedAt = -100, _knockedTo;

    /// <summary>The balloon of a number: over the one row of houses or the other, mostly in turn. The same every time.</summary>
    private Balloon BalloonOf(int number)
    {
        // They come down out of the sky as a game begins and go up into it again after its end.
        float here = _playing ? _now - _begunAt : 100, gone = _playing ? 0 : _now - _endedAt;
        if (number < _balloonsFrom || gone > 4 || _endedAt < 0 && !_playing)
            return new Balloon(default, default, -1, 0, false);
        int chance = Shuffled((number * 31) + 11), side = (number % 2 == 0) == (chance % 5 != 0) ? 1 : -1;
        bool ship = Shuffled(chance + (number * 3)) % 5 < 2;
        int cell = (number * Balloonless) + 1 + (chance % 2);
        var at = new Vector3(side * (HouseAt + (ship ? 0.2f : 0)), (ship ? 17.4f : 19) + (0.4f * MathF.Sin((_now * 0.8f) + number)), (float)(((cell + 0.5) * Lot) - Origin));
        float come = 1 - Math.Clamp(here / 3, 0, 1);
        at.Y += (26 * come * come) + (5 * gone * gone);
        foreach (var bump in _bumps)
        {
            float age = _now - bump.At;
            if (bump.At > 0 && bump.Number == number)
                at += new Vector3(side * 7 * age, (4 * age) + (5 * age * age), 5 * age);
        }
        return new Balloon(at, ship ? new Vector3(4.4f, 4.4f, 11) : new Vector3(5.4f, 6.4f, 5.4f), number, side, ship);
    }

    /// <summary>The balloons near and ahead, for this picture.</summary>
    private void FindBalloons()
    {
        int first = (int)Math.Floor((Cell0 - 3.0) / Balloonless);
        for (int i = 0; i < BalloonsSeen; i++)
            _balloons[i] = BalloonOf(first + i);
    }

    /// <summary>The number of the balloon a point is in, or within so many metres of; -1 for none.</summary>
    private int InBalloon(Vector3 p, float near)
    {
        foreach (var balloon in _balloons)
            if (balloon.Number >= 0 && ((p - balloon.At) / (balloon.Size + new Vector3(near))).LengthSquared() < 1)
                return balloon.Number;
        return -1;
    }

    /// <summary>Whether the team flies into a balloon: it is knocked over to the other side of the street then.</summary>
    private void Meet()
    {
        FindBalloons();
        if (!_playing)
            return;
        for (float ahead = -1; ahead < 13; ahead += 2)
        {
            int number = InBalloon(Sleigh + new Vector3(_drift.X * 0.55f * ahead / _speed, 1, ahead), 1);
            if (number < 0 || Array.Exists(_bumps, b => b.At > 0 && b.Number == number))
                continue;
            var balloon = Array.Find(_balloons, b => b.Number == number);
            _bumps[_nextBump] = new Bump { Number = number, At = _now };
            _nextBump = (_nextBump + 1) % _bumps.Length;
            (_knockedAt, _knockedTo, _row) = (_now, -balloon.Side, 0);
            Count(-BalloonCosts, Sleigh + new Vector3(0, 2, 4), _speed);
            return;
        }
    }

    /// <summary>How the sleigh rocks after a knock.</summary>
    private float Tumble => _now - _knockedAt is >= 0 and < 2 and var age ? 0.22f * MathF.Sin(age * 11) * MathF.Exp(-age * 2.4f) : 0;

    /// <summary>The balloons told to the shader.</summary>
    private void Balloons()
    {
        for (int i = 0; i < BalloonsSeen; i++)
        {
            var (at, _, number, _, ship) = _balloons[i];
            (_balloonAt[i * 4], _balloonAt[(i * 4) + 1], _balloonAt[(i * 4) + 2], _balloonAt[(i * 4) + 3]) = (at.X, at.Y, at.Z, number < 0 ? 0 : ship ? 2 : 1);
            (_balloonLook[i * 4], _balloonLook[(i * 4) + 1], _balloonLook[(i * 4) + 2]) = (Whole(number, 4), (_now * 0.12f) + number, 1);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // The ring to aim with, and the snow that a miss throws up.

    /// <summary>The height the ring lies at, between that of the low chimneys and the high ones.</summary>
    private const float RingAt = 10.1f;
    private float _onTarget, _onCar;
    private Vector3 _ring;

    /// <summary>Where a parcel dropped now would come to the roofs, on to a chimney when it would go in.</summary>
    private void Aim(float step)
    {
        if (!_playing)
            return;
        var parcel = InHand();
        Land(ref parcel);
        bool goesIn = parcel.Side != 0;
        _onCar += ((parcel.OnCar ? 1 : 0) - _onCar) * (1 - MathF.Exp(-step / 0.05f));
        _onTarget += ((goesIn ? 1 : 0) - _onTarget) * (1 - MathF.Exp(-step / 0.05f));
        _ring = Falling(parcel, (ThrownUp + MathF.Sqrt((ThrownUp * ThrownUp) + (2 * Pull * Math.Max(0, parcel.From.Y - RingAt)))) / Pull);
        if (goesIn)
            _target = Chimney(parcel.Cell, parcel.Side) + new Vector3(0, 0.2f, 0);
    }

    private Vector3 _target;

    private void Marks(Span<SKPoint> at, Span<SKColor> colours, float width, float height)
    {
        float shown = Shown;
        if (_playing && shown > 0)
        {
            // The chimneys ahead that have had no parcel glow a little.
            for (int lot = 0; lot < 6; lot++)
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    if (Had(Cell0 + lot, side))
                        continue;
                    var mouth = Chimney(Cell0 + lot, side) + new Vector3(0, 0.15f, 0);
                    float ahead = mouth.Z - Sleigh.Z;
                    if (ahead <= -2 || !Project(mouth, width, height, out float x, out float y, out float depth) || Hidden(mouth))
                        continue;
                    float seen = shown * Math.Clamp((ahead + 2) / 4, 0, 1) * Math.Clamp((95 - ahead) / 30, 0, 1);
                    Dust(at, colours, x, y, 0.85f * _focal * height / depth, seen * 1.1f, false);
                    if (!Golden(Cell0 + lot, side))
                        continue;
                    // One of gold: a larger light, and sparks going round and up out of it.
                    Dust(at, colours, x, y, 1.7f * _focal * height / depth, seen * (0.55f + (0.25f * _kick)), false);
                    for (int i = 0; i < 9; i++)
                    {
                        float life = Wrap((_now * 0.55f) + (i / 9f), 1);
                        var (sin, cos) = MathF.SinCos((i * 2.4f) + (_now * 1.6f));
                        var spark = mouth + new Vector3(cos * (0.9f - (0.5f * life)), 3.2f * life, sin * (0.9f - (0.5f * life)));
                        if (Project(spark, width, height, out x, out y, out depth))
                            Dust(at, colours, x, y, 0.16f * _focal * height / depth, seen * 1.7f * (1 - life), i % 3 == 0);
                    }
                }
            }
            var middle = Vector3.Lerp(_ring, _target, _onTarget);
            const int dots = 30;
            for (int i = 0; i < dots; i++)
            {
                var (sin, cos) = MathF.SinCos((i * MathF.Tau / dots) + (_now * 0.6f));
                float round = 1.25f + (0.25f * _onTarget);
                if (!Project(middle + new Vector3(cos * round, 0, sin * round), width, height, out float x, out float y, out float depth))
                    continue;
                float half = 0.17f * _focal * height / depth;
                if (_onCar > 0.5f)
                    Spot(at, colours, x, y, half * 1.3f, Light(1, 0.16f, 0.1f, shown * 1.4f));
                else
                    Dust(at, colours, x, y, half, shown * (1.1f + (0.6f * _onTarget)), _onTarget < 0.5f);
            }
        }
        foreach (var miss in _misses)
        {
            float age = _now - miss.At;
            if (miss.At <= 0 || age > 0.9f)
                continue;
            var from = miss.Down with { Z = miss.Down.Z + (float)(miss.Z - Origin) };
            for (int i = 0; i < 22; i++)
            {
                float a = i * 2.39996f, r = 0.4f + LightStreaks.Hash(i + 300);
                var p = from + new Vector3(MathF.Cos(a) * r * 1.7f * age, (r * 3 * age) - (3.6f * age * age), MathF.Sin(a) * r * 1.7f * age);
                if (Project(p, width, height, out float x, out float y, out float depth))
                    Spot(at, colours, x, y, 0.11f * _focal * height / depth, miss.OnCar ? Light(1, 0.3f, 0.12f, (1 - (age / 0.9f)) * 1.3f) : Light(0.8f, 0.88f, 1, (1 - (age / 0.9f)) * 0.7f));
            }
        }
    }

    private void Spot(Span<SKPoint> at, Span<SKColor> colours, float x, float y, float half, SKColor colour)
    {
        at.Fill(new SKPoint(x, y));
        colours.Fill(colour);
        _streaks.Add(at, colours, Math.Max(1.2f, half));
    }

    /// <summary>Whether a balloon hides a place from the camera: the lights are laid over the picture, and would shine
    /// through it.</summary>
    private bool Hidden(Vector3 place)
    {
        foreach (var balloon in _balloons)
        {
            if (balloon.Number < 0)
                continue;
            Vector3 a = (_eye - balloon.At) / balloon.Size, b = (place - _eye) / balloon.Size;
            float along = Math.Clamp(-Vector3.Dot(a, b) / b.LengthSquared(), 0, 1);
            if ((a + (along * b)).LengthSquared() < 1)
                return true;
        }
        return false;
    }

    // ---------------------------------------------------------------------------------------------
    // The board.

    private static readonly SKTypeface Letters = SKTypeface.FromFamilyName(null, SKFontStyle.Bold) ?? SKTypeface.Default;
    private float _shown;

    /// <summary>How clearly the board is to be seen: it comes as a game begins and stays a while after its end.</summary>
    private float Shown => _playing
        ? Math.Clamp((_now - _begunAt) / 0.5f, 0, 1)
        : Math.Clamp(1 - ((_now - _endedAt - 4) / 1.5f), 0, 1);

    /// <summary>The score at the upper left and the high score at the upper right, left of the button for the
    /// full screen; what each parcel was worth, over its chimney; and, at first, how to play.</summary>
    private void Board(SKCanvas canvas, float width, float height, float step)
    {
        float shown = Shown;
        if (shown <= 0)
            return;
        // The numbers run up to what they are.
        _shown += (_score - _shown) * (1 - MathF.Exp(-step / 0.12f));
        if (Math.Abs(_score - _shown) < 1)
            _shown = _score;

        float size = Math.Clamp(height * 0.062f, 19, 60), small = Math.Max(10, size * 0.42f), edge = Math.Max(12, size * 0.5f);
        using var fill = new SKPaint { Typeface = Letters, IsAntialias = true };
        using var line = new SKPaint { Typeface = Letters, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round };
        // How wide what it wrote is; share is where in it x lies.
        float Write(string words, float x, float y, float tall, SKColor colour, float bright, float share = 0)
        {
            fill.TextSize = line.TextSize = tall;
            float wide = fill.MeasureText(words);
            fill.Color = colour.WithAlpha((byte)(255 * bright));
            line.Color = new SKColor(4, 8, 24, (byte)(170 * bright));
            line.StrokeWidth = tall * 0.16f;
            canvas.DrawText(words, x - (wide * share), y, line);
            canvas.DrawText(words, x - (wide * share), y, fill);
            return wide;
        }
        SKColor white = new(0xF6, 0xF8, 0xFF), pale = new(0xB8, 0xC8, 0xE8), gold = new(0xFF, 0xC8, 0x5A), red = new(0xFF, 0x6A, 0x58);
        float first = edge + (small * 0.75f), second = first + (size * 1.02f), right = width - Math.Max(56, edge);
        int now = (int)MathF.Round(_shown);
        Write("SCORE", edge, first, small, pale, shown);
        float wrote = Write(now.ToString("N0", Spaced), edge, second, size, now < 0 ? red : white, shown);
        if (_playing && _row > 1)
            Write($"{_row} in a row", edge + wrote + (size * 0.4f), second, small * 1.15f, gold, shown);
        // Beaten, it runs up with the score.
        bool beaten = _score >= Best && _score > 0;
        Write("HIGH SCORE", right, first, small, pale, shown, 1);
        Write((beaten ? now : Best).ToString("N0", Spaced), right, second, size, beaten ? gold : white, shown, 1);

        foreach (var worth in _worths)
        {
            float age = _now - worth.At;
            if (worth.At <= 0 || age > 1.3f)
                continue;
            var from = worth.From with { Z = (float)(worth.Z - Origin) } + new Vector3(0, 0.8f + (2.2f * age), worth.Moves * age);
            if (!Project(from, width, height, out float x, out float y, out _))
                continue;
            string points = worth.Points < 0 ? $"\u2212{-worth.Points}" : worth.Golden ? $"\u2605 +{worth.Points}" : $"+{worth.Points}";
            Write(points, x, y, size * (worth.Golden ? 1.15f : 0.8f), worth.Points < 0 ? red : gold, shown * Math.Clamp((1.3f - age) / 0.5f, 0, 1), 0.5f);
        }

        for (int i = 0; _playing && i < Told.Length; i++)
        {
            float into = _now - _begunAt - (i * 6), told = Math.Clamp(into / 0.6f, 0, 1) * Math.Clamp((6 - into) / 0.6f, 0, 1);
            if (told > 0)
                Write(Told[i], width / 2, height - edge, Math.Min(size * 0.55f, width / 34), white, shown * told, 0.5f);
        }
    }

    /// <summary>How to play, told one after the other as a game begins.</summary>
    private static readonly string[] Told =
    [
        "Steer with the stick - any button drops a parcel at the ring",
        "A balloon in the way? Go over to the houses across the street",
        "Gold chimneys give 500 more - a parcel on a car costs 300",
    ];

    /// <summary>12 300, whatever the computer's own way of writing it is.</summary>
    private static readonly System.Globalization.NumberFormatInfo Spaced = new() { NumberGroupSeparator = " ", NumberDecimalDigits = 0 };
}
