using System.Numerics;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// The dancer's bow: a long one with curled tips and thorns, as elves have, and a quiver of arrows, both on her
/// back while she dances and in the same black as she is, with the same lines over them. Now and then - every
/// fifteen to twenty-five seconds - she reaches over her shoulders for the bow and an arrow, goes down on a knee
/// with a leg stretched far out or into another fighter's stance, draws, and looses on a beat. The arrow's point
/// catches fire as it leaves the string, and the way it flew stays in the air as flames and glows that die away.
/// </summary>
internal sealed partial class FaceView
{
    // ---------------------------------------------------------------------------------------------
    // The stances.

    /// <summary>A stance to shoot from. She stands facing away from where she shoots by <paramref name="Open"/>, her
    /// left side and the bow toward it. Measured from the floor right under her pelvis: x to her left, y behind her.</summary>
    /// <param name="Height">How high her pelvis is, in metres.</param>
    /// <param name="FootL">Where her left ankle is; <paramref name="KneeL"/> the way that knee is bent.</param>
    /// <param name="Low">The lowest she shoots from it, and <paramref name="High"/> the highest, in radians above level.</param>
    /// <param name="Cant">How far the bow is tipped over.</param>
    /// <param name="Whirls">Whether she may whirl round once on her way into it.</param>
    private sealed record Stance(string Name, float Height, Vector3 FootL, Vector3 KneeL, Vector3 FootR, Vector3 KneeR,
        float PointL, float PointR, float ToesL, float ToesR, float Lean, float Side, float Open, float Low, float High, float Cant, bool Whirls);

    private static readonly Stance[] Stances =
    [
        new("on a knee, a leg far out", 0.635f, new(0.84f, -0.34f, 0.078f), new(0.2f, -1, 0.6f), new(-0.2f, 0.5f, 0.1f), new(-0.2f, -1, -0.4f),
            0, 1, 1, 0, 0.05f, -0.06f, 1.15f, 0.02f, 0.45f, 0.25f, false),
        new("low, a leg along the floor", 0.42f, new(0.94f, -0.34f, 0.078f), new(0.2f, -1, 0.6f), new(-0.24f, -0.04f, 0.078f), new(-0.85f, -0.75f, 0.2f),
            0, 0, 1, 1, 0.3f, -0.05f, 1.2f, 0.05f, 0.4f, 0.75f, false),
        new("lunge", 0.72f, new(0.56f, -0.26f, 0.078f), new(0.9f, -0.45f, 0.5f), new(-0.78f, 0.32f, 0.078f), new(-0.2f, -1, 0.3f),
            0, 0, 1, 1, 0, 0, 1.15f, -0.05f, 0.35f, 0.2f, true),
        new("crane", 1.15f, new(0.3f, -0.26f, 0.66f), new(0.8f, -0.6f, 0.6f), new(-0.07f, 0.0f, 0.13f), new(0, -1, 0.2f),
            1, 0.45f, 0, 1, -0.05f, -0.05f, 1.1f, 0.1f, 0.45f, 0.2f, true),
        new("a kick held high", 1.13f, new(0.92f, -0.4f, 1.27f), new(0, -0.3f, 1), new(-0.09f, 0.0f, 0.1f), new(0, -1, 0.2f),
            1, 0, 0, 1, 0, -0.5f, 1.2f, 0.22f, 0.42f, 0.35f, true),
        new("on both knees, bent back", 0.625f, new(0.24f, 0.44f, 0.1f), new(0.25f, -1, -0.3f), new(-0.24f, 0.44f, 0.1f), new(-0.25f, -1, -0.3f),
            1, 1, 0, 0, -0.62f, -0.1f, 1.0f, 0.5f, 0.75f, 0.15f, false),
    ];

    /// <summary>Two bones, <paramref name="a"/> and <paramref name="b"/> long, from one place to another, bent toward
    /// <paramref name="pole"/>: the ways they point. Farther than they reach, they are stretched toward it.</summary>
    private static (Vector3 First, Vector3 Second) TwoBones(Vector3 from, Vector3 to, Vector3 pole, float a, float b)
    {
        var way = to - from;
        float far = way.Length();
        way = far > 1e-5f ? way / far : -Vector3.UnitZ;
        far = Math.Clamp(far, MathF.Abs(a - b) + 0.02f, (a + b) * 0.998f);
        float cos = Math.Clamp(((a * a) + (far * far) - (b * b)) / (2 * a * far), -1, 1);
        var outward = pole - (way * Vector3.Dot(pole, way));
        outward = outward.LengthSquared() > 1e-8f ? Vector3.Normalize(outward) : Vector3.Normalize(Vector3.Cross(way, Vector3.UnitX + (0.1f * Vector3.UnitY)));
        var first = (way * cos) + (outward * MathF.Sqrt(1 - (cos * cos)));
        return (first, Vector3.Normalize((way * far) - (first * a)));
    }

    /// <summary>The stance as a step of the dance, tipped back as far as she shoots upward.</summary>
    private static Step Pose(Stance stance, Dancer d, float upward)
    {
        float side = stance.Side - (0.4f * upward);
        var tilt = Quaternion.Conjugate(Bend(stance.Lean * 0.25f, side * 0.3f));
        (Vector3 Thigh, Vector3 Shin) Leg(int thigh, Vector3 foot, Vector3 knee)
        {
            var hip = new Vector3(d.Start[thigh].X, 0, stance.Height - (d.Start[Pelvis].Z - d.Start[thigh].Z));
            var (first, second) = TwoBones(hip, foot, knee, Vector3.Distance(d.Start[thigh], d.Start[thigh + 1]), Vector3.Distance(d.Start[thigh + 1], d.Start[thigh + 2]));
            return (Vector3.Transform(first, tilt), Vector3.Transform(second, tilt));
        }
        var (thighL, shinL) = Leg(ThighL, stance.FootL, stance.KneeL);
        var (thighR, shinR) = Leg(ThighR, stance.FootR, stance.KneeR);
        return new(stance.Name, 0, 0, 0, stance.Lean, side,
            V(0.9f, -0.35f, -0.1f), V(0.75f, -0.6f, 0), V(-0.8f, -0.1f, -0.5f), V(-0.3f, -0.9f, 0.1f),
            thighL, shinL, thighR, shinR, stance.PointL, stance.PointR, stance.ToesL, stance.ToesR);
    }

    // How long each part of a shot takes, in seconds: her hands reaching over her shoulders; bow and arrow brought
    // round; the arrow laid on the string; drawn; held, until a beat comes; stood still after it; the bow put back.
    private const float Reaching = 0.6f, Bringing = 0.7f, Laying = 0.3f, Drawing = 0.85f, HeldLeast = 0.35f, HeldMost = 1.0f, Following = 0.8f, PuttingBack = 0.85f;
    private const float FullyDrawn = Reaching + Bringing + Laying + Drawing;

    private double _nextShot = double.PositiveInfinity, _shotFrom, _loosedAt = double.NaN;
    private Stance? _shooting;
    private int _lastStance = -1;
    private Vector3 _aim = Vector3.UnitX;
    private bool _atViewer, _loosing, _rising;

    /// <summary>From when, until when, the camera takes in all of her and some of where the arrow goes.</summary>
    private bool _wide;

    private void ForgetShots(double t)
    {
        _shooting = null;
        _loosedAt = double.NaN;
        _loosing = _wide = _flying = _late = false;
        _arrowShown = true;
        _flameCount = 0;
        _fireLight = _bloom = _pull = 0;
        _nextShot = t + Random(15, 25);
    }

    /// <summary>Into a stance, with where she is to shoot chosen: mostly across the picture, sometimes away into it,
    /// and about one time in seven straight at whoever is watching.</summary>
    private void StartShot(double t, Dancer d)
    {
        _atViewer = _random.NextDouble() < 0.15;
        int chosen;
        do
            chosen = _random.Next(Stances.Length);
        while (chosen == _lastStance || (_atViewer && Stances[chosen].Low > 0.2f));
        _lastStance = chosen;
        StartShot(t, d, Stances[chosen], Random(0, 1));
    }

    private void StartShot(double t, Dancer d, Stance stance, float how)
    {
        float upward = Random(stance.Low, stance.High), side = _random.NextDouble() < 0.6 ? 1 : -1;
        // Along the floor, from straight across the picture: toward who is watching, or away.
        float toward = how < 0.3f ? Random(-0.95f, -0.5f) : Random(-0.3f, 0.45f);
        var ahead = Vector3.Normalize(new Vector3(_forward.X, _forward.Y, 0));
        var across = Vector3.Normalize(Vector3.Cross(ahead, Vector3.UnitZ));
        var level = (across * side * MathF.Cos(toward)) - (ahead * MathF.Sin(toward));
        if (_atViewer)
            (upward, level) = (0, -ahead);
        _aim = (level * MathF.Cos(upward)) + (Vector3.UnitZ * MathF.Sin(upward));
        _shooting = stance;
        _shotFrom = t;
        _loosedAt = double.NaN;
        _rising = false;
        _wide = true;

        // Turned so that her left side is toward it, the shortest way round from how she stands.
        float now = _poseNow[ITurn] + _spin;
        float turn = MathF.Atan2(level.Y, level.X) - MathF.Atan2(-MathF.Cos(stance.Open), MathF.Sin(stance.Open));
        turn = now + MathF.IEEERemainder(turn - now, MathF.Tau);
        Aim(Pose(stance, d, upward), false, turn - _spin);
        _moveTime = 1.35f;
        Move(t, _moveTime);
        StepOver(t);
        if (stance.Whirls && _random.NextDouble() < 0.45)
        {
            _spinFrom = _spin;
            _spinTo = _spin + (MathF.Tau * (_random.NextDouble() < 0.5 ? -1 : 1));
            _spinAt = t + 0.15;
            _spinLen = 1.15f;
        }
        _nextStep = double.PositiveInfinity;
    }

    /// <summary>The shot moved on: loosed on a beat once she has drawn, and the dance taken up again after it.</summary>
    private void Shoot(double t, Dancer d, bool beat)
    {
        if (_shooting is null)
        {
            if (t >= _nextShot && _jumpAt < 0 && _spinLen <= 0 && (t >= _nextStep || t > _nextShot + 1.5))
                StartShot(t, d);
            return;
        }
        double held = t - _shotFrom - FullyDrawn;
        if (double.IsNaN(_loosedAt))
        {
            if (held > HeldMost || (held > HeldLeast && beat))
            {
                _loosedAt = t;
                _loosing = true;
            }
        }
        else if (t > _loosedAt + Following + PuttingBack)
        {
            _shooting = null;
            _nextShot = _shotFrom + Random(15, 25);
            _nextStep = t;
        }
        else if (t > _loosedAt + Following && !_rising)
        {
            // Up into the dance again while the bow goes back.
            Aim(Steps[0], false, _poseNow[ITurn] + Random(-0.4f, 0.4f));
            Move(t, 1.2f);
            StepOver(t);
            _rising = true;
        }
    }

    /// <summary>How far something has come that starts at <paramref name="from"/> and takes <paramref name="length"/>
    /// seconds, 0 to 1, gently away and gently there.</summary>
    private static float Eased(double at, double from, float length)
    {
        float u = Math.Clamp((float)((at - from) / length), 0, 1);
        return u * u * u * (10 + (u * (-15 + (6 * u))));
    }

    // ---------------------------------------------------------------------------------------------
    // Her arms and head as she shoots, and where the bow, the arrow and the string are.

    /// <summary>Where a thing is and how it is turned.</summary>
    private readonly record struct Place(Vector3 At, Quaternion Turn)
    {
        public Vector3 Of(Vector3 p) => At + Vector3.Transform(p, Turn);

        public static Place Between(Place a, Place b, float share) => new(Vector3.Lerp(a.At, b.At, share), Quaternion.Slerp(a.Turn, b.Turn, share));
    }

    private Place _bow, _arrow;
    /// <summary>Where the string is held, in the bow's own measures, and how far drawn it is.</summary>
    private Vector3 _stringAt;
    private float _pull, _bend;
    private bool _arrowShown = true;

    private static Quaternion Axes(Vector3 x, Vector3 y, Vector3 z) =>
        Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));

    /// <summary>An arm bent so that its wrist is at <paramref name="wrist"/>, <paramref name="share"/> of the way there
    /// from how the dance has it.</summary>
    private void Arm(Dancer d, int upper, Vector3 wrist, Vector3 elbow, float share)
    {
        var rot = _rot;
        int fore = upper + 1, hand = upper + 2;
        var (first, second) = TwoBones(_at[upper], wrist, elbow, Vector3.Distance(d.Start[upper], d.Start[fore]), Vector3.Distance(d.Start[fore], d.Start[hand]));
        var bent = rot[Chest] * Arc(d.Rest[upper], Vector3.Normalize(Vector3.Transform(first, Quaternion.Conjugate(rot[Chest]))));
        rot[upper] = Quaternion.Normalize(Quaternion.Slerp(rot[upper], bent, share));
        rot[fore] = Quaternion.Normalize(Quaternion.Slerp(rot[fore], Follow(bent, d.Rest[fore], second), share));
        rot[hand] = rot[fore];
    }

    /// <summary>
    /// Bow, arrow, arms and head for this picture: called while she is posed, her trunk turned and her arms as the
    /// dance has them, before she is set down on the floor.
    /// </summary>
    private void HoldBow(Dancer d)
    {
        var gear = d.Bow;
        var rot = _rot;
        var at = _at;
        at[Pelvis] = d.Start[Pelvis];
        ReadOnlySpan<int> trunk = [Belly, Chest, Neck, Head, UpperL, UpperR];
        foreach (int b in trunk)
            at[b] = at[d.Parent[b]] + Vector3.Transform(d.Start[b] - d.Start[d.Parent[b]], rot[d.Parent[b]]);
        Place OnBack(Place rest) => new(at[Chest] + Vector3.Transform(rest.At - d.Start[Chest], rot[Chest]), rot[Chest] * rest.Turn);
        Vector3 InChest(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), rot[Chest]);

        var carried = OnBack(gear.Carried);
        var kept = OnBack(gear.Slots[^1]);
        _stringAt = new Vector3(Dancer.Brace, 0, 0);
        _pull = _down = 0;
        if (_shooting is not { } stance)
        {
            _bow = carried;
            if (!_flying)
                _arrow = kept;
            Steady(_late);
            return;
        }

        double t = _time, loosed = double.IsNaN(_loosedAt) ? double.PositiveInfinity : _loosedAt;
        float reach = Eased(t, _shotFrom, Reaching), bring = Eased(t, _shotFrom + Reaching, Bringing), draw = Eased(t, _shotFrom + FullyDrawn - Drawing, Drawing);
        float back = Eased(t, loosed + Following, PuttingBack * 0.65f), rest = Eased(t, loosed + Following + (PuttingBack * 0.5f), PuttingBack * 0.5f);
        float look = Eased(t, _shotFrom + 0.3f, 0.9f) * (1 - Eased(t, loosed + Following, 0.6f));
        float holding = Eased(t, _shotFrom, 0.4f) * (1 - rest);

        // Her head toward where she shoots, as far as a neck turns.
        var aim = _aim;
        var behind = -aim;
        var left = Vector3.Normalize(Vector3.Cross(behind, Vector3.UnitZ));
        var facing = Axes(left, behind, Vector3.Cross(left, behind));
        var turned = Quaternion.Conjugate(rot[Chest]) * facing;
        float far = 2 * MathF.Acos(Math.Clamp(MathF.Abs(turned.W), 0, 1));
        facing = Quaternion.Slerp(rot[Chest], facing, far > 1.25f ? 1.25f / far : 1);
        rot[Head] = Quaternion.Normalize(Quaternion.Slerp(rot[Head], facing, look * 0.94f));
        rot[Neck] = Quaternion.Normalize(Quaternion.Slerp(rot[Neck], Quaternion.Slerp(rot[Chest], rot[Head], 0.45f), look));
        at[Head] = at[Neck] + Vector3.Transform(d.Start[Head] - d.Start[Neck], rot[Neck]);

        // The bow held out: her hand on it as far from her shoulder as her arm goes, so that the arrow's line runs from
        // the corner of her jaw past it. Tipped over a little, as a bow without a sight is held.
        var jaw = at[Head] + Vector3.Transform(gear.Jaw - d.Start[Head], rot[Head]);
        var up = Vector3.Normalize(Vector3.UnitZ - (aim * aim.Z));
        var across = Vector3.Cross(up, aim);
        (up, across) = ((up * MathF.Cos(stance.Cant)) - (across * MathF.Sin(stance.Cant)), (across * MathF.Cos(stance.Cant)) + (up * MathF.Sin(stance.Cant)));
        var beside = (up * Dancer.ArrowRest.Z) + (across * Dancer.ArrowRest.Y);
        float arm = (0.985f * (Vector3.Distance(d.Start[UpperL], d.Start[ForeL]) + Vector3.Distance(d.Start[ForeL], d.Start[HandL]))) + Palm;
        var from = jaw - beside - at[UpperL];
        float along = Vector3.Dot(from, aim);
        float length = -along + MathF.Sqrt(Math.Max(0.01f, (along * along) - from.LengthSquared() + (arm * arm)));
        var held = new Place(jaw - beside + (aim * length), Axes(aim, across, up));

        // Out over her left shoulder and back the same way.
        float taken = Math.Min(bring, 1 - back);
        _bow = Place.Between(carried, held, taken);
        _bow = _bow with { At = _bow.At + (InChest(0.3f, 0.02f, 0.2f) * MathF.Sin(MathF.PI * taken)) };
        var grip = Vector3.Lerp(at[UpperL] + InChest(0.06f, 0.06f, 0.2f), _bow.At, Math.Clamp(taken * 1.6f, 0, 1));
        var toGrip = grip - at[UpperL];
        Arm(d, UpperL, grip - (Vector3.Normalize(toGrip) * Palm), InChest(0.6f, -0.1f, 0.2f - (0.5f * taken)), holding);

        // The string: drawn to her jaw, and after the shot trembling a moment.
        float toJaw = Vector3.Dot(jaw - held.At, aim);
        _pull = t <= loosed ? draw : 0;
        float stretched = float.Lerp(Dancer.Brace, toJaw, _pull);
        if (t > loosed)
        {
            float since = (float)(t - loosed);
            stretched += 0.035f * MathF.Exp(-since * 9) * MathF.Sin(since * 75);
        }
        _stringAt = _pull > 0 ? new Vector3(stretched, Dancer.ArrowRest.Y * _pull, Dancer.ArrowRest.Z * _pull) : new Vector3(stretched, 0, 0);

        // The arrow: up out of the quiver, round, and on the string.
        var nocked = new Place(_bow.Of(new Vector3(stretched, Dancer.ArrowRest.Y, Dancer.ArrowRest.Z)), _bow.Turn);
        if (t <= loosed)
        {
            float pulled = Eased(t, _shotFrom + Reaching, Bringing * 0.5f), over = Eased(t, _shotFrom + Reaching + (Bringing * 0.3f), (Bringing * 0.7f) + (Laying * 0.8f));
            var drawnOut = kept with { At = kept.At - (Vector3.Transform(Vector3.UnitX, kept.Turn) * 0.36f * pulled) };
            _arrow = Place.Between(drawnOut, nocked, over);
            _arrow = _arrow with { At = _arrow.At + (InChest(-0.25f, -0.05f, 0.2f) * MathF.Sin(MathF.PI * over)) };
        }

        // Her right hand: to the arrow, with it to the string and back; flung open behind her as it flies.
        var fingers = _arrow.At;
        var way = Vector3.Transform(Vector3.UnitX, _arrow.Turn);
        if (t >= loosed)
        {
            float flung = Eased(t, loosed, 0.22f);
            fingers = jaw - (aim * 0.2f * flung) + (InChest(-0.1f, 0.1f, 0.02f) * flung);
            way = aim;
        }
        else if (reach < 1)
        {
            way = Vector3.Normalize(fingers - at[UpperR]);
        }
        else
        {
            way = Vector3.Normalize(Vector3.Lerp(Vector3.Normalize(fingers - at[UpperR]), way, bring));
        }
        Arm(d, UpperR, fingers - (way * Fingers), Vector3.Lerp(InChest(-0.8f, -0.2f, 0.7f), -aim - (0.6f * Vector3.UnitZ), bring), holding);
        _stringTaut = _pull;
        _down = look;
        Steady(true);
    }

    /// <summary>How her head and arms were turned from her chest in the picture before, and when that was; and whether
    /// they are still on their way to where they ought to be.</summary>
    private readonly Quaternion[] _turnedBefore = new Quaternion[6];
    private double _turnedAt;
    private bool _late;

    /// <summary>
    /// Keeps her head and arms from turning quicker than a body can. Between the dance and a stance an arm goes the
    /// shortest way round, and where the two are half a turn apart, which way that is changes from one picture to the
    /// next: without this it would be on her other side at once.
    /// </summary>
    private void Steady(bool hold)
    {
        const float Quickest = 13;
        var rot = _rot;
        ReadOnlySpan<int> bones = [Neck, Head, UpperL, ForeL, UpperR, ForeR];
        var unturn = Quaternion.Conjugate(rot[Chest]);
        float most = Quickest * (float)Math.Clamp(_time - _turnedAt, 0, 0.1);
        _turnedAt = _time;
        _late = false;
        for (int i = 0; i < bones.Length; i++)
        {
            var turned = unturn * rot[bones[i]];
            if (hold)
            {
                float far = 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(_turnedBefore[i], turned)), 0, 1));
                if (far > most)
                {
                    turned = Quaternion.Normalize(Quaternion.Slerp(_turnedBefore[i], turned, most / far));
                    rot[bones[i]] = Quaternion.Normalize(rot[Chest] * turned);
                    _late = true;
                }
            }
            _turnedBefore[i] = turned;
        }
        (rot[HandL], rot[HandR]) = (rot[ForeL], rot[ForeR]);
    }

    private float _stringTaut;

    /// <summary>How far she is in a stance, 0 to 1: her weight is then over the floor between her feet and knees.</summary>
    private float _down;

    /// <summary>From her wrist to the middle of her palm, and to her fingers on the string.</summary>
    private const float Palm = 0.075f, Fingers = 0.1f;

    /// <summary>Everything held set down with her, by <paramref name="shift"/>; and the arrow gone, if she has just let go.</summary>
    private void SetDown(Vector3 shift)
    {
        _bow = _bow with { At = _bow.At + shift };
        if (!_flying)
            _arrow = _arrow with { At = _arrow.At + shift };
        // The limbs bent as far as the string asks, which is as long as ever.
        float half = Vector3.Distance(Dancer.Nock, new Vector3(Dancer.Brace, 0, 0)), low = 0, high = 1.1f;
        for (int i = 0; i < 18 && _stringTaut > 0; i++)
        {
            float mid = (low + high) / 2;
            if (Vector3.Distance(Dancer.Bent(Dancer.Nock, mid), _stringAt) > half)
                low = mid;
            else
                high = mid;
        }
        _bend = _stringTaut > 0 ? low : 0;
        _stringTaut = 0;
        if (!_loosing)
            return;
        _loosing = false;
        _flying = true;
        _arrowShown = true;
        _flight = _aim * (_atViewer ? 5.2f : 7f);
        if (_atViewer)
        {
            // Past the eye, close by it; aimed a little high, as it falls on its way.
            float takes = Vector3.Distance(_eye, _arrow.At) / 5.2f;
            var by = _eye + (_right * 0.17f) + (_up * 0.06f) + new Vector3(0, 0, Falls / 2 * takes * takes);
            _flight = Vector3.Normalize(by - _arrow.At) * 5.2f;
        }
        _flownFrom = _arrow.At;
        _owed = 0;
        // It catches.
        var tip = _arrow.Of(new Vector3(Dancer.ArrowLength - 0.02f, 0, 0));
        for (int i = 0; i < 46; i++)
            Burn(tip, (_flight * Random(0.02f, 0.3f)) + (Any() * Random(0.2f, 1.1f)), Random(0.35f, 1.1f), Random(0.003f, 0.007f), Ember);
        for (int i = 0; i < 14; i++)
            Burn(tip, (_flight * Random(0, 0.12f)) + (Any() * 0.3f), Random(0.25f, 0.6f), Random(0.03f, 0.06f), Flame);
    }

    private Vector3 Any() => new(Random(-1, 1), Random(-1, 1), Random(-1, 1));

    // ---------------------------------------------------------------------------------------------
    // The arrow in flight and its fire.

    private bool _flying;
    private Vector3 _flight, _flownFrom;
    private float _owed;

    /// <summary>How fast an arrow falls, in metres a second for each second: less than a real one, as it flies slower.</summary>
    private const float Falls = 0.7f;

    private const byte Flame = 0, Ember = 1, Trace = 2;
    private const int FlamesMost = 2400;
    private readonly (Vector3 At, Vector3 Speed, float Age, float Life, float Size, float Seed, byte Kind)[] _flames = new (Vector3, Vector3, float, float, float, float, byte)[FlamesMost];
    private int _flameCount;

    /// <summary>The light of the fire: where its middle is and how strong, for her skin and the floor to be lit by; and
    /// what is left on the eye of an arrow gone right past it.</summary>
    private Vector3 _fireAt;
    private float _fireLight, _bloom;

    private void Burn(Vector3 at, Vector3 speed, float life, float size, byte kind)
    {
        if (_flameCount < FlamesMost)
            _flames[_flameCount++] = (at, speed, 0, life, size, Random(0, 100), kind);
    }

    private void Fly(float dt)
    {
        if (_flying)
        {
            var before = _arrow.Of(new Vector3(Dancer.ArrowLength, 0, 0));
            _flight.Z -= Falls * dt;
            var way = Vector3.Normalize(_flight);
            var side = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, way));
            _arrow = new Place(_arrow.At + (_flight * dt), Axes(way, side, Vector3.Cross(way, side)));
            var tip = _arrow.Of(new Vector3(Dancer.ArrowLength, 0, 0));
            // Fire left all along the way, as close however fast it flies.
            float flown = Vector3.Distance(before, tip);
            _owed += flown / (_atViewer ? 0.04f : 0.014f);
            float all = Math.Max(1, _owed);
            for (; _owed >= 1; _owed--)
            {
                var at = Vector3.Lerp(before, tip, 1 - (_owed / all)) + (Any() * 0.006f);
                Burn(at, (_flight * Random(0.02f, 0.14f)) + (Any() * 0.14f) + new Vector3(0, 0, Random(0.05f, 0.3f)), Random(0.45f, 1.7f), Random(0.02f, 0.045f), Flame);
                if (_random.NextDouble() < 0.6)
                    Burn(at, (Any() * 0.03f) + new Vector3(0, 0, 0.05f), Random(1.6f, 3.6f), Random(0.045f, 0.095f), Trace);
                if (_random.NextDouble() < 0.3)
                    Burn(at, (_flight * Random(0, 0.2f)) + (Any() * 0.45f), Random(0.7f, 2.2f), Random(0.0025f, 0.006f), Ember);
            }
            float depth = Vector3.Dot(tip - _eye, _forward);
            if (_atViewer && depth < 0.35f)
                _bloom = 1;
            if (depth < 0.1f || Vector3.Distance(_arrow.At, _flownFrom) > 22 || tip.Z < 0)
            {
                _flying = _arrowShown = false;
                // Another in its place, out of sight.
                _arrow = default;
            }
        }
        _bloom *= MathF.Exp(-dt / 0.28f);

        float light = 0;
        var middle = Vector3.Zero;
        for (int i = _flameCount - 1; i >= 0; i--)
        {
            ref var f = ref _flames[i];
            f.Age += dt;
            if (f.Age >= f.Life || f.At.Z < 0)
            {
                _flames[i] = _flames[--_flameCount];
                continue;
            }
            float slow = f.Kind == Ember ? 1.1f : 3.2f, rise = f.Kind == Ember ? -0.55f : f.Kind == Trace ? 0.1f : 1.1f;
            f.Speed += ((-f.Speed * slow) + new Vector3(0, 0, rise) + (_windWorld * (f.Kind == Trace ? 0.1f : 0.35f)) + (Turbulence(f.At * 2.2f, _now + f.Seed) * (f.Kind == Ember ? 0.5f : 0.35f))) * dt;
            f.At += f.Speed * dt;
            if (f.Kind == Ember)
                continue;
            float left = 1 - (f.Age / f.Life), much = left * left;
            // What burns far off lights nothing here.
            much /= 1 + (0.5f * Vector3.DistanceSquared(f.At, _at[Chest]));
            light += much;
            middle += f.At * much;
        }
        if (light > 1e-3f)
            _fireAt = middle / light;
        Approach(ref _fireLight, Math.Min(1.1f, light / 30), 0.05f, dt);

        // Her next arrow is in the quiver again when the bow is on her back.
        if (!_flying && !_arrowShown && _shooting is null)
            _arrowShown = true;
        _wide = _shooting is not null || _flying || _flameCount > 60 || _time > _nextShot - 3;
    }

    /// <summary>The colour of fire: white-hot at 1, yellow, orange, and a dark red as it dies.</summary>
    private static SKColor Hot(float heat, float alpha) =>
        Rgb((1.9f * heat) + 0.15f, (1.25f * heat * heat) + (0.2f * heat), 1.1f * heat * heat * heat * heat, alpha);

    private readonly Tris _fireBehind = new(600), _fireBefore = new(6000);

    /// <summary>The fire laid out for this picture, each piece of it behind her or before her.</summary>
    private void LayFire()
    {
        _fireBehind.Clear();
        _fireBefore.Clear();
        void Put(Vector3 at, float size, SKColor colour, int picture, float turn = 0, float least = 0.8f)
        {
            if (!Project(at, out float x, out float y, out float depth, out float scale) || depth < 0.12f)
                return;
            float r = Math.Clamp(size * scale, least, _height * 0.7f);
            if (x < -r || y < -r || x > _width + r || y > _height + r)
                return;
            // Fading as it comes up to the eye, not cut off.
            // And thinner the larger it is on the screen, as they then lie over one another.
            float near = Math.Clamp((depth - 0.12f) / 0.4f, 0, 1) * Math.Min(1, 0.16f * _height / r);
            (SkinAt(new SKPoint(x, y)) < depth ? _fireBehind : _fireBefore).Quad(x, y, r, colour.WithAlpha((byte)(colour.Alpha * near)), picture, turn);
        }
        // Seen along the way it flew, its fire lies all in one place: thinner then, for the arrow to be seen in it.
        float thin = _atViewer ? 0.45f : 1;
        for (int i = 0; i < _flameCount; i++)
        {
            ref readonly var f = ref _flames[i];
            float k = f.Age / f.Life, left = 1 - k;
            switch (f.Kind)
            {
                case Flame:
                    // Swelling as it catches, then drawn in; flickering.
                    float swell = (0.55f + (1.1f * MathF.Sin(MathF.PI * MathF.Sqrt(k)))) * (0.85f + (0.15f * MathF.Sin((_now * 31) + f.Seed)));
                    Put(f.At, f.Size * swell * 2.1f, Hot(0.74f - (0.54f * k), 0.62f * thin * MathF.Pow(left, 1.2f)), Lick, f.Seed + (k * 2));
                    break;
                case Trace:
                    // The glow that hangs in the air where it flew.
                    float breath = 0.8f + (0.2f * MathF.Sin((_now * 5) + f.Seed));
                    Put(f.At, f.Size * (0.8f + (0.9f * k)) * 2.3f, Hot(0.44f - (0.24f * k), 0.42f * thin * left * MathF.Sqrt(left) * breath * Math.Min(1, k * 14)), Lick, f.Seed - k);
                    break;
                default:
                    Put(f.At, f.Size * 1.8f, Hot(0.8f - (0.5f * k), left * (0.55f + (0.45f * MathF.Sin((_now * 23) + (f.Seed * 7))))), Point, least: 1.1f);
                    break;
            }
        }
        // The burning head itself, and an ember at the point while she holds it drawn.
        if (_flying)
        {
            var tip = _arrow.Of(new Vector3(Dancer.ArrowLength - 0.03f, 0, 0));
            float flicker = 0.9f + (0.1f * MathF.Sin(_now * 47));
            Put(tip, 0.42f * flicker, Hot(0.42f, 0.3f), Haze);
            Put(tip, 0.13f * flicker, Hot(0.62f, 0.8f), Lick, _now * 9, 3);
            Put(tip, 0.06f, Hot(0.95f, 1), Point, least: 2);
        }
        else if (_shooting is not null && double.IsNaN(_loosedAt))
        {
            float glows = Eased(_time, _shotFrom + FullyDrawn - 0.25, 0.6f) * (0.8f + (0.2f * MathF.Sin(_now * 37)));
            if (glows > 0.01f)
            {
                var tip = _arrow.Of(new Vector3(Dancer.ArrowLength - 0.02f, 0, 0));
                Put(tip, 0.08f * glows, Hot(0.5f, 0.6f * glows), Haze);
                Put(tip, 0.022f, Hot(0.9f, 0.9f * glows), Point);
            }
        }
    }

    private const int Point = 0, Haze = 1, Lick = 2;
    private SKImage? _fire;

    /// <summary>What the fire is drawn with, three pictures beside each other, 64 pixels each: a point of light, a soft
    /// haze, and a lick of flame, torn at its edges.</summary>
    private static SKImage Fire()
    {
        const int size = 64;
        var pixels = new byte[size * 3 * size * 4];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size * 3; x++)
            {
                float dx = (((x % size) + 0.5f) / size * 2) - 1, dy = ((y + 0.5f) / size * 2) - 1, r = MathF.Sqrt((dx * dx) + (dy * dy));
                float soft = MathF.Exp(-r * r * 4) * Math.Clamp((1 - r) * 3, 0, 1);
                float torn = (0.6f * Dancer.Noise(dx * 3, dy * 3, 5)) + (0.4f * Dancer.Noise(dx * 7, dy * 7, 9));
                float a = (x / size) switch
                {
                    Point => r >= 1 ? 0 : MathF.Exp(-r * r * 20) + (0.2f * soft),
                    Haze => soft * 0.8f,
                    _ => soft * Math.Clamp(0.75f + (1.3f * torn) - (0.35f * r), 0, 1.2f),
                };
                int i = ((y * size * 3) + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = (byte)Math.Clamp(a * 255, 0, 255);
            }
        }
        return SKImage.FromPixelCopy(new SKImageInfo(size * 3, size, SKColorType.Rgba8888, SKAlphaType.Premul), pixels);
    }

    private void DrawFire(SKCanvas canvas, Tris fire)
    {
        if (fire.Count == 0)
            return;
        _fire ??= Fire();
        using var shader = _fire.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, BlendMode = SKBlendMode.Plus, FilterQuality = SKFilterQuality.Low };
        fire.Draw(canvas, paint);
    }

    /// <summary>The light of the fire on the floor under it.</summary>
    private void FireOnFloor(SKCanvas canvas)
    {
        if (_fireLight < 0.01f || !Project(new Vector3(_fireAt.X, _fireAt.Y, 0), out float x, out float y, out float depth, out float scale) || depth < 0.4f)
            return;
        float high = Math.Max(0.15f, _fireAt.Z), wide = (0.5f + high) * scale, flat = Math.Max(0.06f, Math.Abs(_forward.Z) + 0.08f);
        float a = 0.5f * _fireLight / (0.5f + high);
        using var glow = SKShader.CreateRadialGradient(new SKPoint(x, y), wide, [Rgb(1, 0.45f, 0.13f, a), Rgb(0.8f, 0.25f, 0.06f, a * 0.35f), Rgb(0.8f, 0.25f, 0.06f, 0)], [0, 0.45f, 1], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = glow, BlendMode = SKBlendMode.Plus };
        canvas.Save();
        canvas.Scale(1, flat, x, y);
        canvas.DrawCircle(x, y, wide, paint);
        canvas.Restore();
    }

    /// <summary>An arrow gone right by: its glow over all of the picture, fading.</summary>
    private void Bloom(SKCanvas canvas)
    {
        if (_bloom < 0.01f)
            return;
        float r = Math.Max(_width, _height) * 0.75f;
        var from = new SKPoint(_width * 0.56f, _height * 0.42f);
        using var glow = SKShader.CreateRadialGradient(from, r, [Rgb(1, 0.62f, 0.25f, 0.5f * _bloom), Rgb(1, 0.32f, 0.08f, 0.3f * _bloom), Rgb(0.5f, 0.08f, 0.02f, 0.08f * _bloom)], [0, 0.45f, 1], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = glow, BlendMode = SKBlendMode.Plus };
        canvas.DrawRect(0, 0, _width, _height, paint);
    }

    /// <summary>How much the fire lights a point of her, by which way it faces.</summary>
    private float Firelight(Vector3 world, Vector3 normal)
    {
        var to = _fireAt - world;
        float far2 = to.LengthSquared();
        float toward = Vector3.Dot(normal, to) / MathF.Sqrt(far2 + 1e-4f);
        return _fireLight * Math.Max(0, toward + 0.15f) * 0.75f / (0.35f + far2);
    }

    // ---------------------------------------------------------------------------------------------
    // FullyDrawn with her.

    /// <summary>Point <paramref name="i"/> of what she carries, where it is now.</summary>
    private void Carried(Dancer d, int i, out Vector3 world, out Vector3 normal)
    {
        var gear = d.Bow;
        int k = i - gear.First;
        Vector3 p = gear.Local[k], n = gear.Facing[k];
        if (k < gear.BowEnd)
        {
            if (_bend > 0)
            {
                var tip = Dancer.Bent(p + (n * 0.001f), _bend);
                p = Dancer.Bent(p, _bend);
                n = tip - p;
            }
            world = _bow.Of(p);
            normal = Vector3.Normalize(Vector3.Transform(n, _bow.Turn));
        }
        else if (k < gear.QuiverEnd)
        {
            // In the model's own measures, on her chest.
            world = Vector3.Transform(p, _skin[Chest]);
            normal = Vector3.TransformNormal(n, _skin[Chest]);
        }
        else
        {
            world = _arrow.Of(p);
            normal = Vector3.Transform(n, _arrow.Turn);
        }
    }

    private const int StringNodes = 33;
    private readonly Strips _string = new(StringNodes);

    /// <summary>The bowstring, a fine light line from tip to tip by way of her fingers; not where she is before it.</summary>
    private void DrawString(SKCanvas canvas)
    {
        var strips = _string;
        strips.Begin(2);
        Span<SKPoint> screen = stackalloc SKPoint[StringNodes];
        Span<float> depths = stackalloc float[StringNodes];
        Span<SKColor> colours = stackalloc SKColor[StringNodes];
        var held = _bow.Of(_stringAt);
        for (int half = 0; half < 2; half++)
        {
            var nock = Dancer.Bent(Dancer.Nock * new Vector3(1, 1, half == 0 ? 1 : -1), _bend);
            var tip = _bow.Of(nock);
            float scale = 0;
            for (int k = 0; k < StringNodes; k++)
            {
                var p = Vector3.Lerp(tip, held, k / (StringNodes - 1f));
                Project(p, out float x, out float y, out depths[k], out float s);
                scale = Math.Max(scale, s);
                screen[k] = new SKPoint(x, y);
                bool hidden = SkinAt(screen[k]) < depths[k] - 0.012f;
                if (depths[k] < Close)
                    depths[k] = -1;
                float lit = 0.55f + (0.35f * _pull);
                float warm = _fireLight > 0.01f ? Firelight(p, Vector3.Normalize(_fireAt - p)) : 0;
                colours[k] = hidden ? SKColors.Transparent : Rgb(lit + warm, lit + (0.42f * warm), lit + (0.12f * warm), 0.85f);
            }
            strips.Strand(half, screen, depths, colours, Math.Clamp(0.0028f * scale, 0.9f, 3));
        }
        strips.Draw(canvas, SKBlendMode.SrcOver);
    }

    // ---------------------------------------------------------------------------------------------

    /// <summary>What she carries, as it is made: the bow, the quiver with its arrows, and the arrow she shoots.</summary>
    private sealed class Gear
    {
        /// <summary>The first of the drawn points and triangles that are the bow's; the first triangle of the arrow she shoots.</summary>
        public int First = int.MaxValue, FirstTriangle = int.MaxValue, ArrowTriangle = int.MaxValue;

        /// <summary>Each point in the measures of what it is part of, and which way the surface faces there: the bow's up to
        /// <see cref="BowEnd"/>, the quiver's up to <see cref="QuiverEnd"/>, then the arrow's.</summary>
        public Vector3[] Local = [], Facing = [];
        public int BowEnd, QuiverEnd;

        /// <summary>The bow on her back, and the arrows in the quiver, the last of them the one she shoots; where the string
        /// comes to when it is drawn. All as the model stands.</summary>
        public Place Carried;
        public Place[] Slots = [];
        public Vector3 Jaw, QuiverFoot, QuiverMouth;
    }

    private sealed partial class Dancer
    {
        public readonly Gear Bow = new();

        // The bow's own measures: its grip in the middle, x toward where it shoots, z up along it.

        /// <summary>How far behind the grip the string is, undrawn; where it is tied to the upper limb; and where the arrow
        /// lies against the grip.</summary>
        public const float Brace = -0.185f;
        public static readonly Vector3 Nock = new(Brace, 0, 0.79f), ArrowRest = new(0, 0.017f, 0.04f);
        public const float ArrowLength = 0.93f;

        /// <summary>A point of the bow with its limbs drawn back by <paramref name="angle"/>, more the farther out.</summary>
        public static Vector3 Bent(Vector3 p, float angle)
        {
            float z = MathF.Abs(p.Z), up = z - 0.13f;
            if (up <= 0 || angle <= 0)
                return p;
            float share = Math.Min(1, up / 0.62f), turn = angle * share * (2 - share) * 0.75f;
            float x = p.X - 0.02f, cos = MathF.Cos(turn), sin = MathF.Sin(turn);
            return new Vector3(0.02f + (x * cos) - (up * sin), p.Y, MathF.CopySign(0.13f + (up * cos) + (x * sin), p.Z));
        }

        /// <summary>The bow, the quiver and the arrows made, and put after her clothes among her points and triangles.</summary>
        private void MakeBow()
        {
            var gear = Bow;
            var local = new List<Vector3>();
            var facing = new List<Vector3>();
            var triangles = new List<int>();

            // A tube along points, as wide as given at each: across the way it goes, and along `flat`.
            void Tube(IReadOnlyList<Vector3> spine, Func<int, (float Wide, float Thick)> size, Vector3 flat, int sides, Func<Vector3, Vector3>? put = null, bool inward = false)
            {
                int from = local.Count, count = spine.Count;
                for (int s = 0; s < count; s++)
                {
                    var way = Vector3.Normalize(spine[Math.Min(count - 1, s + 1)] - spine[Math.Max(0, s - 1)]);
                    var up = Vector3.Normalize(Vector3.Cross(flat, way));
                    var side = Vector3.Cross(way, up);
                    var (wide, thick) = size(s);
                    for (int k = 0; k < sides; k++)
                    {
                        var (sin, cos) = MathF.SinCos(MathF.Tau * k / sides);
                        var p = spine[s] + (up * cos * wide) + (side * sin * thick);
                        var n = Vector3.Normalize((up * cos / Math.Max(wide, 1e-4f)) + (side * sin / Math.Max(thick, 1e-4f)));
                        if (inward)
                            n = -n;
                        if (put is not null)
                            (p, n) = (put(p), Vector3.Normalize(put(p + (n * 0.001f)) - put(p)));
                        local.Add(p);
                        facing.Add(n);
                    }
                }
                for (int s = 0; s < count - 1; s++)
                {
                    for (int k = 0; k < sides; k++)
                    {
                        int a = from + (s * sides) + k, b = from + (s * sides) + ((k + 1) % sides), c = a + sides, e = b + sides;
                        Corner(a, b, e);
                        Corner(a, e, c);
                    }
                }
            }
            // The corners the way round that shows its outside.
            void Corner(int a, int b, int c)
            {
                var n = Vector3.Cross(local[b] - local[a], local[c] - local[a]);
                bool right = Vector3.Dot(n, facing[a] + facing[b] + facing[c]) * Winding > 0;
                triangles.Add(a);
                triangles.Add(right ? b : c);
                triangles.Add(right ? c : b);
            }
            // A smooth line through points.
            static List<Vector3> Smooth(Vector3[] through, int pieces)
            {
                var line = new List<Vector3>();
                for (int i = 0; i < through.Length - 1; i++)
                {
                    Vector3 a = through[Math.Max(0, i - 1)], b = through[i], c = through[i + 1], d = through[Math.Min(through.Length - 1, i + 2)];
                    for (int k = 0; k < pieces; k++)
                        line.Add(CatmullRom(a, b, c, d, (float)k / pieces));
                }
                line.Add(through[^1]);
                return line;
            }

            // The bow: each limb sweeps forward from the grip, back, and curls forward again at its tip; a thorn on it
            // where it turns, and another by the grip.
            Vector3[] limb =
            [
                new(0.004f, 0, 0), new(0.008f, 0, 0.06f), new(0.03f, 0, 0.15f), new(0.05f, 0, 0.27f), new(0.028f, 0, 0.41f), new(-0.035f, 0, 0.55f),
                new(-0.12f, 0, 0.68f), new(-0.178f, 0, 0.77f), new(-0.18f, 0, 0.83f), new(-0.145f, 0, 0.872f), new(-0.1f, 0, 0.868f), new(-0.085f, 0, 0.838f),
            ];
            var smooth = Smooth(limb, 4);
            float whole = smooth.Count - 1;
            for (int half = 1; half >= -1; half -= 2)
            {
                Vector3 Way(Vector3 p) => new(p.X, p.Y, p.Z * half);
                Tube(smooth, s =>
                {
                    // The grip wound with cord, broadest where the limb leaves it, and narrowing all the way out.
                    float u = s / whole, z = smooth[s].Z;
                    float wide = u < 0.12f ? 0.0155f + (0.0014f * MathF.Sin(z * 700)) : float.Lerp(0.0175f, 0.0035f, MathF.Pow((u - 0.12f) / 0.88f, 1.15f));
                    float thick = u < 0.12f ? 0.0135f : float.Lerp(0.0215f, 0.0035f, MathF.Pow((u - 0.12f) / 0.88f, 0.9f));
                    return (wide, thick);
                }, Vector3.UnitY, 10, Way);
                Vector3[] thorn = [new(0.042f, 0, 0.2f), new(0.075f, 0, 0.27f), new(0.092f, 0, 0.35f), new(0.088f, 0, 0.44f)];
                var one = Smooth(thorn, 3);
                Tube(one, s => (0.011f * MathF.Pow(1 - (s / (one.Count - 1f)), 0.8f) + 0.0006f, 0.0055f * (1 - (s / (one.Count - 1f))) + 0.0006f), Vector3.UnitY, 6, Way);
                Vector3[] barb = [new(-0.05f, 0, 0.57f), new(-0.035f, 0, 0.64f), new(-0.045f, 0, 0.72f)];
                var two = Smooth(barb, 4);
                Tube(two, s => (0.0075f * (1 - (s / (two.Count - 1f))) + 0.0005f, 0.004f * (1 - (s / (two.Count - 1f))) + 0.0005f), Vector3.UnitY, 6, Way);
            }
            gear.BowEnd = local.Count;
            // On her back, its upper end over her left shoulder, lying flat.
            var along = Vector3.Normalize(new Vector3(0.48f, 0, 0.877f));
            var over = new Vector3(along.Z, 0, -along.X);
            gear.Carried = new Place(new Vector3(0.035f, 0.178f, 1.335f), Axes(over, Vector3.Cross(along, over), along));

            // The quiver: its mouth behind her right shoulder. In the model's measures.
            Vector3 foot = new(0.135f, 0.098f, 0.99f), mouth = new(-0.155f, 0.122f, 1.5f);
            (gear.QuiverFoot, gear.QuiverMouth) = (foot, mouth);
            var axis = Vector3.Normalize(mouth - foot);
            float deep = Vector3.Distance(foot, mouth);
            var hull = new List<Vector3>();
            float[] places = [0, 0.004f, 0.012f, 0.03f, 0.045f, 0.06f, 0.14f, 0.24f, 0.34f, 0.42f, 0.435f, 0.45f, 0.465f, 0.48f, 0.53f, deep - 0.03f, deep - 0.02f, deep - 0.004f, deep];
            foreach (float z in places)
                hull.Add(foot + (axis * z));
            Tube(hull, s =>
            {
                float z = places[s], r = float.Lerp(0.034f, 0.047f, z / deep);
                // Its foot closed; bands round it, and a lip at its mouth.
                if (s < 3)
                    r *= new[] { 0.02f, 0.6f, 0.9f }[s];
                else if (s is 4 or 11 or 12 or 16 or 17)
                    r += 0.004f;
                return (r, r * 0.86f);
            }, Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitX)), 20);
            Tube([mouth, mouth - (axis * 0.04f), mouth - (axis * 0.08f)], _ => (0.043f, 0.037f), Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitX)), 20, inward: true);

            // An arrow: nock, three feathers, shaft, and a leaf of a point.
            void Arrow(Func<Vector3, Vector3>? put, bool whole)
            {
                const float shaft = 0.0045f;
                float end = whole ? ArrowLength - 0.075f : 0.36f;
                var line = new List<Vector3>();
                for (int k = 0; k <= (whole ? 16 : 7); k++)
                    line.Add(new Vector3(end * k / (whole ? 16f : 7f), 0, 0));
                Tube(line, _ => (shaft, shaft), Vector3.UnitY, 6, put);
                for (int f = 0; f < 3; f++)
                {
                    var (sin, cos) = MathF.SinCos((MathF.Tau * f / 3) + 0.5f);
                    var outward = new Vector3(0, sin, cos);
                    var feather = new List<Vector3>();
                    for (int k = 0; k <= 7; k++)
                    {
                        float u = k / 7f, high = 0.013f * MathF.Sin(MathF.PI * MathF.Pow(1 - u, 0.6f) * 0.92f);
                        feather.Add(new Vector3(0.022f + (0.13f * u), 0, 0) + (outward * (shaft + high)));
                    }
                    Tube(feather, k => (Math.Max(0.0006f, 0.013f * MathF.Sin(MathF.PI * MathF.Pow(1 - (k / 7f), 0.6f) * 0.92f)), 0.0011f), Vector3.Cross(Vector3.UnitX, outward), 6, put);
                }
                if (!whole)
                    return;
                float[] leaf = [0.004f, 0.0075f, 0.0125f, 0.0145f, 0.012f, 0.0075f, 0.0005f];
                var head = new List<Vector3>();
                for (int k = 0; k < leaf.Length; k++)
                    head.Add(new Vector3(end + ((ArrowLength - end) * k / (leaf.Length - 1f)), 0, 0));
                Tube(head, k => (leaf[k], Math.Min(0.0045f, leaf[k])), Vector3.UnitY, 8, put);
            }
            var random = new Random(41);
            var down = -axis;
            var level = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, down));
            gear.Slots = new Place[8];
            for (int a = 0; a < gear.Slots.Length; a++)
            {
                float round = a * 2.4f, apart = a == 7 ? 0.004f : 0.026f;
                var lean = Vector3.Normalize(down + (level * MathF.Cos(round) * -0.05f) + (Vector3.UnitY * MathF.Sin(round) * -0.04f));
                var side = Vector3.Normalize(Vector3.Cross(level, lean));
                var put = mouth + (level * MathF.Cos(round) * apart) + (Vector3.UnitY * MathF.Sin(round) * apart * 0.8f) - (lean * (0.2f + (0.05f * (float)random.NextDouble())));
                var spun = Quaternion.CreateFromAxisAngle(lean, (float)random.NextDouble() * 6.28f) * Axes(lean, side, Vector3.Cross(lean, side));
                gear.Slots[a] = new Place(put, spun);
                if (a < 7)
                    Arrow(gear.Slots[a].Of, false);
            }
            gear.QuiverEnd = local.Count;
            int before = triangles.Count / 3;
            Arrow(null, true);
            gear.Local = [.. local];
            gear.Facing = [.. facing];
            gear.Jaw = Map(Head, new Vector3(-0.042f, -0.088f, 1.432f));

            int first = Points.Length, corners = Triangles.Length, all = first + local.Count;
            if (all > ushort.MaxValue)
                throw new InvalidDataException($"The bow has too many points: {local.Count}.");
            (gear.First, gear.FirstTriangle, gear.ArrowTriangle) = (first, corners / 3, (corners / 3) + before);
            Array.Resize(ref Points, all);
            Array.Resize(ref Normals, all);
            Array.Resize(ref BoneA, all);
            Array.Resize(ref BoneB, all);
            Array.Resize(ref Weight, all);
            Array.Resize(ref Expressive, all);
            var mouthIn = MouthIn;
            Array.Resize(ref mouthIn, all);
            MouthIn = mouthIn;
            for (int i = 0; i < local.Count; i++)
            {
                Points[first + i] = local[i];
                Normals[first + i] = facing[i];
                BoneA[first + i] = BoneB[first + i] = Chest;
            }
            Array.Resize(ref Triangles, corners + triangles.Count);
            Array.Resize(ref Cells, Triangles.Length / 3);
            for (int i = 0; i < triangles.Count; i++)
                Triangles[corners + i] = (ushort)(first + triangles[i]);
            for (int t = corners / 3; t < Cells.Length; t++)
                Cells[t] = t * 92837111;
        }
    }
}
