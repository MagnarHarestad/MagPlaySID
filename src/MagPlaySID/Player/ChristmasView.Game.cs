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
/// worth 100, the next one in a row 200, up to 500; one that misses costs nothing but the row. When nobody has touched the stick for a while, Santa flies himself again.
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
    private const float Beside = 1.8f, Along = 2.7f;

    private const int Each = 100, MostInRow = 5;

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

    /// <summary>A parcel that came down beside a chimney, in a puff of snow.</summary>
    private struct Miss
    {
        public Vector3 Down;
        public double Z;
        public float At;
    }

    /// <summary>What a parcel was worth, going up from its chimney.</summary>
    private struct Worth
    {
        public int Cell, Side, Points;
        public float At;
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
            if (p.Y <= Ground(p.X, p.Z - ((lot + 0.5f) * Lot), KindOf(Cell0 + lot, side)))
            {
                (parcel.Takes, parcel.Side) = (age, 0);
                return;
            }
        }
        (parcel.Takes, parcel.Side) = (3, 0);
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
            _misses[_nextMiss] = new Miss { Down = Falling(parcel, parcel.Takes) with { Z = parcel.From.Z + (parcel.Speed * parcel.Takes) }, Z = parcel.Z, At = _now };
            _nextMiss = (_nextMiss + 1) % _misses.Length;
            return;
        }
        // One still in the air as the game ended lights its house, but the score is told.
        if (!_playing)
            return;
        _row++;
        int points = Each * Math.Min(MostInRow, _row);
        _score += points;
        _worths[_nextWorth] = new Worth { Cell = parcel.Cell, Side = parcel.Side, Points = points, At = _now };
        _nextWorth = (_nextWorth + 1) % _worths.Length;
        if (_score > Best)
        {
            Best = _score;
            BestBeaten?.Invoke(Best);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // The ring to aim with, and the snow that a miss throws up.

    /// <summary>The height the ring lies at, between that of the low chimneys and the high ones.</summary>
    private const float RingAt = 10.1f;
    private float _onTarget;
    private Vector3 _ring;

    /// <summary>Where a parcel dropped now would come to the roofs, on to a chimney when it would go in.</summary>
    private void Aim(float step)
    {
        if (!_playing)
            return;
        var parcel = InHand();
        Land(ref parcel);
        bool goesIn = parcel.Side != 0;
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
                    if (ahead > -2 && Project(mouth, width, height, out float x, out float y, out float depth))
                        Dust(at, colours, x, y, 0.85f * _focal * height / depth, shown * 1.1f * Math.Clamp((ahead + 2) / 4, 0, 1) * Math.Clamp((95 - ahead) / 30, 0, 1), false);
                }
            }
            var middle = Vector3.Lerp(_ring, _target, _onTarget);
            const int dots = 30;
            for (int i = 0; i < dots; i++)
            {
                var (sin, cos) = MathF.SinCos((i * MathF.Tau / dots) + (_now * 0.6f));
                float round = 1.25f + (0.25f * _onTarget);
                if (Project(middle + new Vector3(cos * round, 0, sin * round), width, height, out float x, out float y, out float depth))
                    Dust(at, colours, x, y, 0.17f * _focal * height / depth, shown * (1.1f + (0.6f * _onTarget)), _onTarget < 0.5f);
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
                {
                    at.Fill(new SKPoint(x, y));
                    colours.Fill(Light(0.8f, 0.88f, 1, (1 - (age / 0.9f)) * 0.7f));
                    _streaks.Add(at, colours, Math.Max(1.2f, 0.11f * _focal * height / depth));
                }
            }
        }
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
        if (_score - _shown < 1)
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
        SKColor white = new(0xF6, 0xF8, 0xFF), pale = new(0xB8, 0xC8, 0xE8), gold = new(0xFF, 0xC8, 0x5A);
        float first = edge + (small * 0.75f), second = first + (size * 1.02f), right = width - Math.Max(56, edge);
        int now = (int)MathF.Round(_shown);
        Write("SCORE", edge, first, small, pale, shown);
        float wrote = Write(now.ToString("N0", Spaced), edge, second, size, white, shown);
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
            var from = Chimney(worth.Cell, worth.Side) + new Vector3(0, 0.8f + (2.2f * age), 0);
            if (Project(from, width, height, out float x, out float y, out _))
                Write($"+{worth.Points}", x, y, size * 0.8f, gold, shown * Math.Clamp((1.3f - age) / 0.5f, 0, 1), 0.5f);
        }

        float told = _playing ? Math.Clamp((7 - (_now - _begunAt)) / 1.2f, 0, 1) : 0;
        if (told > 0)
            Write("Steer with the stick - any button drops a parcel at the ring", width / 2, height - edge, Math.Min(size * 0.55f, width / 34), white, shown * told, 0.5f);
    }

    /// <summary>12 300, whatever the computer's own way of writing it is.</summary>
    private static readonly System.Globalization.NumberFormatInfo Spaced = new() { NumberGroupSeparator = " ", NumberDecimalDigits = 0 };
}
