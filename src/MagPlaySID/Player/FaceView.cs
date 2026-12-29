using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// A dark dancer lit from behind, so only her edges catch the light, fine contour lines running over
/// her like a fingerprint; lashes and hazel eyes; her mouth opening as a singer's to the notes, dark
/// inside; and long black hair with a white sheen, parted and combed close to her head,
/// falling down her back, thousands of fine strands whose ends the wind and her turns throw about.
/// She dances ballet to the music - first position, fifth en haut, passé and pirouettes, arabesques,
/// développés, pliés, a grand jeté when it is lively - a new step every few beats, slow and wide when
/// it is calm. She wears a small torn bikini and a short ragged skirt that flutter in the wind and
/// as she moves (FaceView.Clothes.cs), and on her back a bow and a quiver: now and then she takes them and shoots
/// a burning arrow (FaceView.Bow.cs). Dark cubes break off her on the beats and drift away; streaks
/// run down from her; the picture glitches: bands of it jump sideways.
/// Behind her a halo of light, a web of thin threads and sparks; the room black when the music is
/// dark and heavy, grey when it is light. A camera moves slowly from her face to all of her.
/// The figure is Blender Studio's realistic female base mesh (CC0) with a skeleton of our own:
/// 3d-objects/export-dancer.py. With the graphics card the contour lines are drawn by a shader;
/// without it she is drawn the same but for them, with fewer hairs.
/// </summary>
internal sealed partial class FaceView : ShaderMeterView
{
    protected override SKRuntimeEffect? Effect => null;

    private static readonly SKRuntimeEffect? Lines = Compile(LinesSource);

    // The bones, as the figure's file has them.
    private const int Pelvis = 0, Belly = 1, Chest = 2, Neck = 3, Head = 4;
    private const int UpperL = 5, ForeL = 6, HandL = 7, ThighL = 8, ShinL = 9, FootL = 10, ToesL = 11;
    private const int UpperR = 12, ForeR = 13, HandR = 14, ThighR = 15, ShinR = 16, FootR = 17, ToesR = 18;
    private const int Bones = 19;

    // ---------------------------------------------------------------------------------------------
    // The music, as she feels it.

    private double _time = double.NaN;
    private float _now;
    private readonly Random _random = new(7);
    private float _energyFast, _energySlow, _energyLong, _bright, _brightLong, _bassSlow, _highSlow, _lively, _lastBeat, _beatPulse;
    private readonly Queue<double> _beats = new();
    private float _smile, _brow, _jaw, _lid, _midAvg;
    private double _blinkAt = -10, _nextBlink = 2, _nextSaccade;
    private Vector2 _gaze, _gazeTarget;
    private Vector3 _headPose, _headVelocity, _headTarget;
    private double _nextHeadPose;
    private Vector3 _wind = new(0.5f, 0.3f, 0), _windWorld = new(0.5f, 0.3f, 0);
    private float _paper;          // the room: 0 black, 1 grey

    protected override bool DrawSelf(SKCanvas canvas, GRContext? gpu, float width, float height, Look look)
    {
        if (Dancer.Shared.Value is not { } dancer)
        {
            canvas.DrawColor(new SKColor(0x10, 0x10, 0x12));
            Say(canvas, "The dancer could not be read: " + (Dancer.Failure ?? "no reason given"));
            return true;
        }
        try
        {
            Think(look, height, dancer, gpu is not null);
            // Something gone wrong in her motion - a NaN would leave her lost for good: started afresh.
            if (!float.IsFinite(_at[Pelvis].Z) || !float.IsFinite(_camera[0]) || !float.IsFinite(_wind.X) || !float.IsFinite(_smile))
            {
                Restart();
                Think(look, height, dancer, gpu is not null);
            }
            Picture(canvas, gpu, dancer, width, height);
        }
        catch (Exception ex)
        {
            // Said on the meter, and written down once, rather than a blank meter and no word why.
            Say(canvas, "The dancer failed: " + ex.GetType().Name + ": " + ex.Message);
            if (!_told)
            {
                _told = true;
                try
                {
                    File.WriteAllText(Path.Combine(Settings.Folder, "face-meter-error.txt"), $"MagPlaySID {UpdateCheck.Describe(UpdateCheck.Current)}, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, graphics card: {gpu is not null}\n{ex}");
                }
                catch (Exception)
                {
                }
            }
        }
        return true;
    }

    private bool _told;

    private static void Say(SKCanvas canvas, string text)
    {
        using var paint = new SKPaint { Color = new SKColor(0xE0, 0x70, 0x70), TextSize = 13, IsAntialias = true };
        canvas.DrawText(text.Length > 160 ? text[..160] : text, 10, 20, paint);
    }

    /// <summary>All of it back as at the start.</summary>
    private void Restart()
    {
        _time = double.NaN;
        _energyFast = _energySlow = _energyLong = _bright = _brightLong = _bassSlow = _highSlow = _lively = _lastBeat = _beatPulse = 0;
        _smile = _brow = _jaw = _lid = _midAvg = 0;
        _gaze = _gazeTarget = Vector2.Zero;
        _headPose = _headVelocity = _headTarget = Vector3.Zero;
        _wind = new(0.5f, 0.3f, 0);
        Array.Clear(_poseNow);
        Array.Clear(_poseSpeed);
        Array.Clear(_poseAccel);
        Array.Clear(_moveLen);
        Array.Clear(_poseAim);
        _spin = _spinFrom = _spinTo = 0;
        _spinLen = 0;
        _jumpAt = -1;
        _hairFresh = _clothFresh = true;
        _cubes.Clear();
        _drips.Clear();
        _glitches.Clear();
        Array.Clear(_camera);
        Array.Clear(_cameraMid);
        Array.Clear(_cameraTarget);
    }

    private static void Approach(ref float value, float wanted, float seconds, float dt) =>
        value += (wanted - value) * (1 - MathF.Exp(-dt / Math.Max(seconds, 1e-3f)));

    private float Random(float from, float to) => from + ((to - from) * (float)_random.NextDouble());

    private void Think(Look look, float height, Dancer dancer, bool gpu)
    {
        double t = look.Time;
        bool fresh = double.IsNaN(_time) || t < _time - 0.5;
        float dt = fresh ? 0 : (float)Math.Clamp(t - _time, 0, 0.1);
        _time = t;
        _now = (float)(t % 10000);
        if (fresh)
        {
            _beats.Clear();
            _nextStep = t;
            _nextHeadPose = t + 2;
            _nextBlink = t + 1.5;
            _nextSaccade = t;
            _shotAt = t;
            _hairFresh = true;
            Seed();
            ForgetShots(t);
        }

        float energy = (look.Bass + look.Mid + look.High) / 3;
        Approach(ref _energyFast, energy, 0.15f, dt);
        Approach(ref _energySlow, energy, 1.5f, dt);
        Approach(ref _energyLong, energy, 14f, dt);
        float bright = look.High - (0.5f * look.Bass);
        Approach(ref _bright, bright, 2f, dt);
        Approach(ref _brightLong, bright, 16f, dt);
        Approach(ref _bassSlow, look.Bass, 0.8f, dt);
        Approach(ref _highSlow, look.High, 0.8f, dt);
        bool beat = look.Beat > _lastBeat + 0.3f;
        if (beat)
            _beats.Enqueue(t);
        _lastBeat = look.Beat;
        while (_beats.Count > 0 && _beats.Peek() < t - 6)
            _beats.Dequeue();
        Approach(ref _lively, Math.Clamp(_beats.Count / 6f / 2.2f, 0, 1), 2f, dt);
        _beatPulse = Math.Max(_beatPulse * MathF.Exp(-dt / 0.18f), look.Beat * (0.4f + energy));

        // The room: black with dark, heavy music; grey with light, bright music - slowly.
        float dark = Math.Clamp(_bassSlow - _highSlow - 0.15f, 0, 1);
        Approach(ref _paper, Math.Clamp(0.5f + (2.2f * (_brightLong + 0.05f)) - (1.5f * dark), 0, 1), 6f, dt);

        // Her face.
        float smile = 0.05f + (0.6f * _lively) + (0.6f * (_bright - 0.1f)) + (0.3f * _energySlow) - (0.9f * dark);
        Approach(ref _smile, Math.Clamp(smile, -0.6f, 1f), 1.2f, dt);
        float swell = Math.Clamp((_energyFast - _energySlow) * 4, 0, 1);
        float brow = swell - (0.8f * dark);
        Approach(ref _brow, brow, brow > _brow ? 0.2f : 1.1f, dt);
        // Her mouth as a singer's: opening as notes come in the middle of the sound, quickly, and
        // closing between them, slower - not hanging open with it, nor shaking with every change.
        Approach(ref _midAvg, look.Mid, 0.3f, dt);
        float sing = Math.Clamp(0.04f + (2.2f * Math.Max(0, look.Mid - _midAvg) * (0.6f + energy)) + (0.25f * look.Mid * energy), 0, 0.6f);
        Approach(ref _jaw, sing, sing > _jaw ? 0.05f : 0.14f, dt);
        if (t >= _nextBlink)
        {
            _blinkAt = t;
            _nextBlink = t + Random(1.5f, 6f - (2.5f * _energySlow));
        }
        double since = t - _blinkAt;
        float blink = since is >= 0 and < 0.17 ? 1 - MathF.Abs(((float)since / 0.085f) - 1) : 0;
        _lid = Math.Max(blink, 0.3f * Math.Max(0, _smile));
        if (t >= _nextSaccade)
        {
            _gazeTarget = _random.NextDouble() < 0.45 ? new(0, 0.02f) : new(Random(-0.35f, 0.35f), Random(-0.15f, 0.18f));
            _nextSaccade = t + Random(0.35f, 2.6f - (1.6f * _energySlow));
        }
        _gaze += (_gazeTarget - _gaze) * (1 - MathF.Exp(-dt / 0.035f));

        // Her head on top of the dance: from pose to pose on a spring, a nod on the beats.
        if (t >= _nextHeadPose)
        {
            float side = _random.NextDouble() < 0.5 ? -1 : 1;
            _headTarget = _random.Next(4) switch
            {
                0 => new(Random(-0.1f, 0.1f), Random(-0.05f, 0.05f), 0),
                1 => new(side * Random(0.25f, 0.5f), Random(-0.05f, 0.1f), side * Random(0, 0.1f)),
                2 => new(Random(-0.2f, 0.2f), Random(0.15f, 0.35f) + (0.15f * dark), Random(-0.1f, 0.1f)),
                _ => new(Random(-0.2f, 0.2f), Random(-0.25f, -0.1f), side * Random(0.05f, 0.18f)),
            };
            _nextHeadPose = t + (Random(2f, 5.5f) * (1.25f - (0.6f * _energySlow)));
        }
        if (beat)
            _headVelocity.Y += 0.25f * (0.25f + energy);
        float stiffness = 2f + (2.5f * _energySlow);
        for (float left = dt; left > 1e-5f; left -= 1 / 120f)
        {
            float h = Math.Min(left, 1 / 120f);
            _headVelocity += ((stiffness * stiffness * (_headTarget - _headPose)) - (2 * 0.72f * stiffness * _headVelocity)) * h;
            _headPose += _headVelocity * h;
        }

        // The wind, in metres a second, as she feels it: from in front of her and a side, so her hair
        // streams back and away and not over her face; gusting with the bass and the beats.
        float ft = _now;
        float gust = 0.2f + (0.8f * look.Bass) + (0.5f * look.Beat) + (0.2f * MathF.Sin(ft * 1.3f));
        float from = 0.75f * MathF.Sin(ft * 0.07f);
        var wind = new Vector3(MathF.Sin(from) * gust, (MathF.Cos(from) * gust) + 0.15f, (0.15f * look.Bass) + (0.1f * look.Beat));
        _wind += (wind - _wind) * (1 - MathF.Exp(-dt / 0.6f));

        Shoot(t, dancer, beat);
        Dance(t, dt);
        PoseBody(dancer);
        Fly(dt);
        Track(t, dt, height, fresh);
        _windWorld = Vector3.Transform(_wind, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, _poseNow[ITurn] + _spin));
        Parallel.Invoke(() => Hair(dancer, dt, gpu), () => Clothes(dancer, dt));
        Cubes(dancer, dt, beat, look);
        Glitches(t, dt, beat, look);
    }

    // ---------------------------------------------------------------------------------------------
    // The dance: steps of ballet, each a pose she moves into on springs; pirouettes and leaps.

    /// <summary>A pose: arms as directions in her chest's frame, legs in her pelvis's - x to her left,
    /// y behind her, z up - how far each foot is pointed and whether its toes stay flat (demi-pointe).</summary>
    private sealed record Step(string Name, float Calm, float Lively, int Kind, float Lean, float Side,
        Vector3 UpperL, Vector3 ForeL, Vector3 UpperR, Vector3 ForeR,
        Vector3 ThighL, Vector3 ShinL, Vector3 ThighR, Vector3 ShinR,
        float PointL, float PointR, float ToesL, float ToesR);

    private static Vector3 V(float x, float y, float z) => Vector3.Normalize(new Vector3(x, y, z));

    private const int Spins = 1, Leaps = 2;

    private static readonly Step[] Steps =
    [
        new("first position, bras bas", 2, 0.3f, 0, 0, 0,
            V(0.18f, -0.12f, -0.98f), V(-0.35f, -0.55f, -0.76f), V(-0.18f, -0.12f, -0.98f), V(0.35f, -0.55f, -0.76f),
            V(0.03f, 0, -1), V(0.02f, 0, -1), V(-0.03f, 0, -1), V(-0.02f, 0, -1), 0, 0, 1, 1),
        new("fifth en haut, relevé", 2, 1, 0, 0, 0,
            V(0.35f, -0.15f, 0.92f), V(-0.62f, -0.25f, 0.74f), V(-0.35f, -0.15f, 0.92f), V(0.62f, -0.25f, 0.74f),
            V(0.01f, 0, -1), V(0, 0, -1), V(-0.01f, 0, -1), V(0, 0, -1), 0.55f, 0.55f, 1, 1),
        new("passé", 0.8f, 2.5f, Spins, 0, 0,
            V(0.3f, -0.12f, 0.95f), V(-0.6f, -0.2f, 0.77f), V(-0.3f, -0.94f, 0.1f), V(0.6f, -0.78f, 0.1f),
            V(0.72f, -0.38f, -0.58f), V(-0.72f, 0.12f, -0.68f), V(-0.03f, 0, -1), V(-0.02f, 0, -1), 1, 1, 0, 0),
        new("arabesque", 2, 1.5f, 0, 0.3f, 0,
            V(0.92f, 0.3f, 0.2f), V(0.95f, 0.3f, 0.1f), V(-0.05f, -0.92f, 0.38f), V(0, -0.85f, 0.5f),
            V(0.1f, 0.93f, 0.35f), V(0.1f, 0.9f, 0.42f), V(-0.03f, 0, -1), V(-0.02f, 0, -1), 1, 1, 0, 0),
        new("à la seconde", 1, 1.5f, 0, 0, -0.15f,
            V(0.96f, -0.15f, 0.05f), V(0.96f, -0.28f, -0.05f), V(-0.96f, -0.15f, 0.05f), V(-0.96f, -0.28f, -0.05f),
            V(0.82f, -0.12f, 0.55f), V(0.82f, -0.12f, 0.56f), V(-0.03f, 0, -1), V(-0.02f, 0, -1), 1, 1, 0, 0),
        new("attitude devant", 1, 1, 0, 0, 0,
            V(0.3f, -0.12f, 0.95f), V(-0.6f, -0.2f, 0.77f), V(-0.96f, -0.15f, 0.05f), V(-0.96f, -0.28f, -0.05f),
            V(0.3f, -0.82f, 0.48f), V(0, -0.55f, -0.83f), V(-0.03f, 0, -1), V(-0.02f, 0, -1), 1, 1, 0, 0),
        new("grand plié à la seconde", 1, 0.8f, 0, 0, 0,
            V(0.85f, -0.3f, -0.43f), V(0.8f, -0.5f, -0.33f), V(-0.85f, -0.3f, -0.43f), V(-0.8f, -0.5f, -0.33f),
            V(0.6f, -0.3f, -0.74f), V(0.32f, -0.08f, -0.94f), V(-0.6f, -0.3f, -0.74f), V(-0.32f, -0.08f, -0.94f), 0, 0, 1, 1),
        new("cambré", 1.5f, 0.3f, 0, -0.45f, 0,
            V(0.35f, -0.15f, 0.92f), V(-0.62f, -0.25f, 0.74f), V(-0.35f, -0.15f, 0.92f), V(0.62f, -0.25f, 0.74f),
            V(0.01f, 0, -1), V(0, 0, -1), V(-0.01f, 0, -1), V(0, 0, -1), 0, 0, 1, 1),
        new("penché", 1.2f, 0.5f, 0, 1.0f, 0,
            V(0.5f, 0.6f, 0.62f), V(0.45f, 0.6f, 0.66f), V(-0.05f, -0.6f, -0.8f), V(0, -0.5f, -0.86f),
            V(0.05f, 0.6f, 0.8f), V(0.05f, 0.55f, 0.83f), V(-0.03f, 0, -1), V(-0.02f, 0, -1), 1, 0, 0, 1),
        new("grand jeté", 0, 1.6f, Leaps, 0.1f, 0,
            V(0.15f, -0.9f, 0.4f), V(0.1f, -0.8f, 0.58f), V(-0.9f, 0.35f, 0.25f), V(-0.92f, 0.3f, 0.2f),
            V(0.05f, -0.97f, 0.22f), V(0.05f, -0.97f, 0.2f), V(-0.05f, 0.94f, 0.3f), V(-0.05f, 0.93f, 0.35f), 1, 1, 0, 0),
        new("développé devant", 1.5f, 0.6f, 0, 0, 0,
            V(0.3f, -0.12f, 0.95f), V(-0.6f, -0.2f, 0.77f), V(-0.96f, -0.15f, 0.05f), V(-0.96f, -0.28f, -0.05f),
            V(0.12f, -0.75f, 0.65f), V(0.12f, -0.74f, 0.66f), V(-0.03f, 0, -1), V(-0.02f, 0, -1), 1, 0.55f, 0, 1),
    ];

    // The pose as numbers, eased from where she is to where the step wants her.
    private const int ITurn = 0, ILean = 1, ISide = 2, IUpperL = 3, IForeL = 6, IUpperR = 9, IForeR = 12;
    private const int IThighL = 15, IShinL = 18, IThighR = 21, IShinR = 24, IPointL = 27, IPointR = 28, IToesL = 29, IToesR = 30, PoseSize = 31;
    private readonly float[] _poseNow = new float[PoseSize], _poseSpeed = new float[PoseSize], _poseAim = new float[PoseSize];

    // Each number moves as a person moves a limb: from rest it speeds up gently and slows down
    // gently into the new pose (the least jerk), starting from how it was already moving. A move
    // is a fifth-order curve over its own time; arms take longer than legs, so they follow through.
    private readonly float[] _poseAccel = new float[PoseSize], _moveFrom = new float[PoseSize * 6], _moveLen = new float[PoseSize];
    private readonly double[] _moveAt = new double[PoseSize];
    private double _nextStep;
    private int _step = -1;
    private float _moveTime = 0.8f;
    private float _spin, _spinFrom, _spinTo, _spinLen;
    private double _spinAt;
    private double _jumpAt = -1;
    private float _jumpLen, _jumpHeight, _lift;
    // Leaping: how much she is off the floor (0 to 1), the height she pushed off from, the leg she
    // lands on, and whether it has reached down for the floor yet.
    private float _air, _groundZ;
    private int _jumpFront;
    private bool _landing;

    private float BeatInterval()
    {
        if (_beats.Count < 3)
            return 0.9f;
        double first = _beats.Peek(), last = first;
        foreach (double b in _beats)
            last = b;
        return Math.Clamp((float)((last - first) / (_beats.Count - 1)), 0.3f, 1.5f);
    }

    private void Aim(Step step, bool mirror, float turn)
    {
        Vector3 M(Vector3 v) => mirror ? new Vector3(-v.X, v.Y, v.Z) : v;
        void Put(int at, Vector3 v)
        {
            _poseAim[at] = v.X;
            _poseAim[at + 1] = v.Y;
            _poseAim[at + 2] = v.Z;
        }
        _poseAim[ITurn] = turn;
        _poseAim[ILean] = step.Lean;
        _poseAim[ISide] = mirror ? -step.Side : step.Side;
        Put(mirror ? IUpperR : IUpperL, M(step.UpperL));
        Put(mirror ? IForeR : IForeL, M(step.ForeL));
        Put(mirror ? IUpperL : IUpperR, M(step.UpperR));
        Put(mirror ? IForeL : IForeR, M(step.ForeR));
        Put(mirror ? IThighR : IThighL, M(step.ThighL));
        Put(mirror ? IShinR : IShinL, M(step.ShinL));
        Put(mirror ? IThighL : IThighR, M(step.ThighR));
        Put(mirror ? IShinL : IShinR, M(step.ShinR));
        _poseAim[mirror ? IPointR : IPointL] = step.PointL;
        _poseAim[mirror ? IPointL : IPointR] = step.PointR;
        _poseAim[mirror ? IToesR : IToesL] = step.ToesL;
        _poseAim[mirror ? IToesL : IToesR] = step.ToesR;
    }

    private void Dance(double t, float dt)
    {
        if (_step < 0)
        {
            Aim(Steps[0], false, 0.9f);
            Array.Copy(_poseAim, _poseNow, PoseSize);
            _step = 0;
        }
        if (t >= _nextStep)
            NextStep(t);

        // A leap: up and down again as a thrown thing goes, off the floor from the push to the landing;
        // past the top her front leg reaches down for the floor and she lands on it, the other still
        // raised behind her, as a grand jeté is landed.
        _lift = _air = 0;
        if (_jumpAt >= 0)
        {
            float s = (float)((t - _jumpAt) / _jumpLen);
            if (s >= 1)
            {
                _jumpAt = -1;
            }
            else if (s > 0)
            {
                _lift = 4 * _jumpHeight * s * (1 - s);
                float up = Math.Clamp(s / 0.12f, 0, 1), down = Math.Clamp((1 - s) / 0.12f, 0, 1);
                _air = up * up * (3 - (2 * up)) * down * down * (3 - (2 * down));
                if (s >= 0.45f && !_landing)
                {
                    _landing = true;
                    int f = _jumpFront;
                    float x = f == 0 ? 1 : -1;
                    int thigh = f == 0 ? IThighL : IThighR, shin = f == 0 ? IShinL : IShinR;
                    var th = V(0.03f * x, -0.15f, -1);
                    var sh = V(0.02f * x, -0.06f, -1);
                    (_poseAim[thigh], _poseAim[thigh + 1], _poseAim[thigh + 2]) = (th.X, th.Y, th.Z);
                    (_poseAim[shin], _poseAim[shin + 1], _poseAim[shin + 2]) = (sh.X, sh.Y, sh.Z);
                    _poseAim[f == 0 ? IPointL : IPointR] = 0.3f;
                    _poseAim[f == 0 ? IToesL : IToesR] = 1;
                    MoveLeg(f, t, (1 - s) * _jumpLen * 0.9f);
                }
            }
        }
        // A pirouette: eased round once or twice.
        if (_spinLen > 0)
        {
            float s = Math.Clamp((float)((t - _spinAt) / _spinLen), 0, 1);
            _spin = _spinFrom + ((_spinTo - _spinFrom) * s * s * (3 - (2 * s)));
            if (s >= 1)
            {
                _spinLen = 0;
                _spin %= MathF.Tau;
            }
        }

        // Along each number's move.
        for (int i = 0; i < PoseSize; i++)
        {
            float len = _moveLen[i];
            if (len <= 0)
            {
                _poseNow[i] = _poseAim[i];
                _poseSpeed[i] = _poseAccel[i] = 0;
                continue;
            }
            float u = Math.Clamp((float)((t - _moveAt[i]) / len), 0, 1);
            int c = i * 6;
            float c0 = _moveFrom[c], c1 = _moveFrom[c + 1], c2 = _moveFrom[c + 2], c3 = _moveFrom[c + 3], c4 = _moveFrom[c + 4], c5 = _moveFrom[c + 5];
            _poseNow[i] = c0 + (u * (c1 + (u * (c2 + (u * (c3 + (u * (c4 + (u * c5)))))))));
            if (u >= 1)
            {
                _poseSpeed[i] = _poseAccel[i] = 0;
                continue;
            }
            _poseSpeed[i] = (c1 + (u * ((2 * c2) + (u * ((3 * c3) + (u * ((4 * c4) + (u * 5 * c5)))))))) / len;
            _poseAccel[i] = ((2 * c2) + (u * ((6 * c3) + (u * ((12 * c4) + (u * 20 * c5)))))) / (len * len);
        }
    }

    /// <summary>Starts every number of the pose toward <see cref="_poseAim"/>, the whole move
    /// taking <paramref name="time"/> seconds for the legs; from where it is, at the speed it has.</summary>
    private void Move(double t, float time)
    {
        for (int i = 0; i < PoseSize; i++)
        {
            // The body turns first, the legs carry the step, the arms follow and finish last.
            float len = i switch
            {
                ITurn or ILean or ISide => time * 0.9f,
                >= IUpperL and < IThighL => time * 1.18f,
                _ => time,
            };
            MoveOne(i, t, t, len);
        }
    }

    /// <summary>Starts number <paramref name="i"/> of the pose toward its aim at time
    /// <paramref name="at"/>, taking <paramref name="len"/> seconds; one waiting for its time is still.</summary>
    private void MoveOne(int i, double t, double at, float len)
    {
        bool still = at > t;
        float p0 = _poseNow[i], d = _poseAim[i] - p0;
        float v = still ? 0 : _poseSpeed[i] * len, a = still ? 0 : _poseAccel[i] * len * len;
        int c = i * 6;
        _moveFrom[c] = p0;
        _moveFrom[c + 1] = v;
        _moveFrom[c + 2] = a / 2;
        _moveFrom[c + 3] = (10 * d) - (6 * v) - (1.5f * a);
        _moveFrom[c + 4] = (-15 * d) + (8 * v) + (1.5f * a);
        _moveFrom[c + 5] = (6 * d) - (3 * v) - (0.5f * a);
        _moveAt[i] = at;
        _moveLen[i] = len;
    }

    /// <summary>A leg's numbers - thigh, shin, foot - started toward their aim at <paramref name="at"/>.</summary>
    private void MoveLeg(int side, double t, float len, double at = double.NaN)
    {
        if (double.IsNaN(at))
            at = t;
        int thigh = side == 0 ? IThighL : IThighR, shin = side == 0 ? IShinL : IShinR;
        for (int k = 0; k < 3; k++)
        {
            MoveOne(thigh + k, t, at, len);
            MoveOne(shin + k, t, at, len);
        }
        MoveOne(side == 0 ? IPointL : IPointR, t, at, len);
        MoveOne(side == 0 ? IToesL : IToesR, t, at, len);
    }

    /// <summary>Whether a leg of <paramref name="pose"/> is down under her, to stand on: thigh and
    /// shin both pointing mostly down (a deep plié still is).</summary>
    private static bool Stands(float[] pose, int side)
    {
        int thigh = side == 0 ? IThighL : IThighR, shin = side == 0 ? IShinL : IShinR;
        var a = new Vector3(pose[thigh], pose[thigh + 1], pose[thigh + 2]);
        var b = new Vector3(pose[shin], pose[shin + 1], pose[shin + 2]);
        if (a.LengthSquared() < 1e-6f || b.LengthSquared() < 1e-6f)
            return false;
        return Vector3.Normalize(a).Z + Vector3.Normalize(b).Z < -1.6f;
    }

    /// <summary>How far the pose has to go, in turns of a limb (radians, the most of any).</summary>
    private float Distance()
    {
        float most = 0;
        for (int i = IUpperL; i < IPointL; i += 3)
        {
            var now = new Vector3(_poseNow[i], _poseNow[i + 1], _poseNow[i + 2]);
            var aim = new Vector3(_poseAim[i], _poseAim[i + 1], _poseAim[i + 2]);
            if (now.LengthSquared() < 1e-6f || aim.LengthSquared() < 1e-6f)
                continue;
            float cos = Math.Clamp(Vector3.Dot(Vector3.Normalize(now), Vector3.Normalize(aim)), -1, 1);
            most = Math.Max(most, MathF.Acos(cos));
        }
        return most;
    }

    private void NextStep(double t)
    {
        float lively = Math.Clamp((_energySlow * 1.3f) + (_lively * 0.5f), 0, 1);
        float total = 0;
        Span<float> weights = stackalloc float[Steps.Length];
        for (int i = 0; i < Steps.Length; i++)
        {
            var s = Steps[i];
            float w = i == _step ? 0 : (s.Calm * (1 - lively)) + (s.Lively * lively);
            if (s.Kind == Leaps && lively < 0.5f)
                w = 0;
            weights[i] = w;
            total += w;
        }
        float pick = Random(0, total);
        int chosen = 0;
        while (chosen < Steps.Length - 1 && pick > weights[chosen])
            pick -= weights[chosen++];
        var step = Steps[chosen];
        _step = chosen;
        bool mirror = _random.NextDouble() < 0.5;
        // Mostly seen from the side, as a dancer's line is shown best; sometimes facing out.
        float turn = _random.NextDouble() < 0.65 ? (_random.NextDouble() < 0.5 ? -1 : 1) * Random(0.8f, 1.5f) : Random(-0.5f, 0.5f);
        Aim(step, mirror, turn);

        float interval = BeatInterval();
        int beats = lively > 0.6f ? 2 : lively > 0.3f ? 3 : 4;
        float length = Math.Clamp(interval * beats, 1.0f, 5.0f);
        // A leg raised from the floor high up takes its time: longer the farther it goes, a little
        // quicker in lively music, never snapped.
        float far = Distance();
        _moveTime = Math.Clamp((0.55f + (0.5f * far)) * (1.3f - (0.45f * lively)), 0.6f, 2.2f);
        _moveTime = Math.Max(_moveTime, Math.Min(length * 0.6f, 1.8f));
        length = Math.Max(length, (_moveTime * 1.18f) + 0.35f);
        if (step.Kind == Spins && lively > 0.35f && _random.NextDouble() < 0.4 + (0.4 * lively))
        {
            int turns = lively > 0.7f && _random.NextDouble() < 0.5 ? 2 : 1;
            _spinFrom = _spin;
            _spinTo = _spin + (turns * MathF.Tau * (mirror ? -1 : 1));
            _spinAt = t + (_moveTime * 0.45f);
            _spinLen = 0.55f * turns * (1.2f - (0.4f * lively));
            length = Math.Max(length, (_moveTime * 0.45f) + _spinLen + 0.5f);
        }
        if (step.Kind == Leaps)
        {
            _jumpAt = t + 0.12;
            _jumpLen = 0.62f;
            _jumpHeight = 0.22f + (0.2f * lively);
            _jumpFront = mirror ? 1 : 0;
            _landing = false;
            _moveTime = 0.5f;
            length = 1.1f;
        }
        Move(t, _moveTime);
        if (step.Kind == Leaps)
        {
            // The front leg thrown up first; the back one pushes off the floor, then rises behind.
            MoveLeg(1 - _jumpFront, t, 0.45f, _jumpAt);
        }
        else
        {
            length = Math.Max(length, StepOver(t));
        }
        _nextStep = t + length;
    }

    /// <summary>A leg rising off the floor while the other is still up waits for that one to come down to stand on: she
    /// steps onto it, not sinks between the two. How long the step then takes at the least; 0 where neither waits.</summary>
    private float StepOver(double t)
    {
        float length = 0;
        for (int s = 0; s < 2; s++)
        {
            int o = 1 - s;
            if (Stands(_poseNow, s) && !Stands(_poseAim, s) && !Stands(_poseNow, o) && Stands(_poseAim, o))
            {
                float down = _moveTime * 0.7f;
                MoveLeg(o, t, down);
                MoveLeg(s, t, _moveTime, t + (down * 0.8f));
                length = (down * 0.8f) + (_moveTime * 1.18f) + 0.35f;
            }
        }
        return length;
    }

    // ---------------------------------------------------------------------------------------------
    // Her skeleton posed: each bone's turn, and where its joint now is.

    private readonly Quaternion[] _rot = new Quaternion[Bones];
    private readonly Vector3[] _at = new Vector3[Bones];
    private readonly Matrix4x4[] _skin = new Matrix4x4[Bones];

    /// <summary>For each bone, one turned halfway between its parent and it, about its joint: skin
    /// between two bones goes through it, so a joint bent far keeps its roundness.</summary>
    private readonly Matrix4x4[] _halfway = new Matrix4x4[Bones];
    private Vector3 _stance;

    private static Quaternion Bend(float forward, float sideways) =>
        Quaternion.CreateFromAxisAngle(Vector3.UnitX, forward) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, sideways);

    /// <summary>The least turn taking direction <paramref name="a"/> to <paramref name="b"/>.</summary>
    private static Quaternion Arc(Vector3 a, Vector3 b)
    {
        float d = Vector3.Dot(a, b);
        if (d < -0.9999f)
        {
            var axis = Vector3.Cross(a, Vector3.UnitX);
            if (axis.LengthSquared() < 1e-4f)
                axis = Vector3.Cross(a, Vector3.UnitY);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        var c = Vector3.Cross(a, b);
        return Quaternion.Normalize(new Quaternion(c.X, c.Y, c.Z, 1 + d));
    }

    /// <summary>A bone turned from its parent's turn the least way to point along <paramref name="world"/>:
    /// so it keeps the parent's twist, and the joint between them does not pinch.</summary>
    private static Quaternion Follow(Quaternion parent, Vector3 rest, Vector3 world)
    {
        var local = Vector3.Transform(world, Quaternion.Conjugate(parent));
        return Quaternion.Normalize(parent * Arc(rest, Vector3.Normalize(local)));
    }

    private Vector3 Aimed(int at)
    {
        var v = new Vector3(_poseNow[at], _poseNow[at + 1], _poseNow[at + 2]);
        return v.LengthSquared() > 1e-6f ? Vector3.Normalize(v) : -Vector3.UnitZ;
    }

    private void PoseBody(Dancer d)
    {
        var rot = _rot;
        float turn = _poseNow[ITurn] + _spin;
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, turn);
        float breathe = 0.02f * MathF.Sin(_now * 1.1f);
        float lean = _poseNow[ILean] + breathe, side = _poseNow[ISide];
        rot[Pelvis] = yaw * Bend(lean * 0.25f, side * 0.3f);
        rot[Belly] = rot[Pelvis] * Bend(lean * 0.35f, side * 0.35f);
        rot[Chest] = rot[Belly] * Bend((lean * 0.4f) - breathe, side * 0.35f);
        var head = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, _headPose.X + (0.2f * _gaze.X))
                   * Quaternion.CreateFromAxisAngle(Vector3.UnitX, _headPose.Y - (0.1f * _gaze.Y) - (0.03f * _brow))
                   * Quaternion.CreateFromAxisAngle(Vector3.UnitY, _headPose.Z);
        rot[Neck] = rot[Chest] * Quaternion.Slerp(Quaternion.Identity, head, 0.4f);
        rot[Head] = rot[Chest] * head;

        // Arms from the chest, legs from the pelvis, a gentle sway in the arms as in a port de bras.
        float sway = 0.07f * MathF.Sin(_now * 0.9f);
        rot[UpperL] = rot[Chest] * Arc(d.Rest[UpperL], Vector3.Normalize(Aimed(IUpperL) + new Vector3(0, sway, sway)));
        rot[ForeL] = Follow(rot[UpperL], d.Rest[ForeL], Vector3.Transform(Vector3.Normalize(Aimed(IForeL) + new Vector3(0, sway, 1.3f * sway)), rot[Chest]));
        rot[HandL] = rot[ForeL];
        rot[UpperR] = rot[Chest] * Arc(d.Rest[UpperR], Vector3.Normalize(Aimed(IUpperR) + new Vector3(0, -sway, -sway)));
        rot[ForeR] = Follow(rot[UpperR], d.Rest[ForeR], Vector3.Transform(Vector3.Normalize(Aimed(IForeR) + new Vector3(0, -sway, -1.3f * sway)), rot[Chest]));
        rot[HandR] = rot[ForeR];
        for (int s = 0; s < 2; s++)
        {
            int thigh = s == 0 ? ThighL : ThighR, shin = thigh + 1, foot = thigh + 2, toes = thigh + 3;
            rot[thigh] = rot[Pelvis] * Arc(d.Rest[thigh], Aimed(s == 0 ? IThighL : IThighR));
            rot[shin] = Follow(rot[thigh], d.Rest[shin], Vector3.Transform(Aimed(s == 0 ? IShinL : IShinR), rot[Pelvis]));
            // A flat foot stands on the floor, turned out; a pointed one goes on from the shin.
            var flat = yaw * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, s == 0 ? 0.4f : -0.4f);
            var pointed = rot[shin] * d.FootToShin[s];
            rot[foot] = Quaternion.Normalize(Quaternion.Slerp(flat, pointed, Math.Clamp(_poseNow[s == 0 ? IPointL : IPointR], 0, 1)));
            rot[toes] = Quaternion.Normalize(Quaternion.Slerp(rot[foot], flat, Math.Clamp(_poseNow[s == 0 ? IToesL : IToesR], 0, 1)));
        }

        HoldBow(d);

        var at = _at;
        at[Pelvis] = d.Start[Pelvis];
        for (int b = 1; b < Bones; b++)
        {
            int p = d.Parent[b];
            at[b] = at[p] + Vector3.Transform(d.Start[b] - d.Start[p], rot[p]);
        }
        // On the floor: her lowest heel, ball, toe or knee on it - or above it, leaping.
        Vector3 On(int bone, Vector3 rest) => at[bone] + Vector3.Transform(rest - d.Start[bone], rot[bone]);
        Span<Vector3> touch = [On(FootL, d.Heel[0]), On(FootR, d.Heel[1]), at[ToesL], at[ToesR], On(ToesL, d.Toe[0]), On(ToesR, d.Toe[1]),
            at[ShinL] - new Vector3(0, 0, 0.055f), at[ShinR] - new Vector3(0, 0, 0.055f)];
        var low = touch[0];
        foreach (var p in touch)
        {
            if (p.Z < low.Z)
                low = p;
        }
        // Leaping, she keeps the height she pushed off from, rising and falling from it, her legs where
        // they like - not lowered till a foot is on the floor; and never through it.
        float ground = -low.Z;
        if (_air <= 0)
            _groundZ = ground;
        var shift = new Vector3(0, 0, Math.Max(ground, ground + ((_groundZ - ground) * _air)) + _lift);
        for (int b = 0; b < Bones; b++)
        {
            at[b] += shift;
            var m = Matrix4x4.CreateFromQuaternion(rot[b]);
            m.Translation = at[b] - Vector3.Transform(d.Start[b], rot[b]);
            _skin[b] = m;
        }
        for (int b = 1; b < Bones; b++)
        {
            var half = Quaternion.Normalize(Quaternion.Slerp(rot[d.Parent[b]], rot[b], 0.5f));
            var m = Matrix4x4.CreateFromQuaternion(half);
            m.Translation = at[b] - Vector3.Transform(d.Start[b], half);
            _halfway[b] = m;
        }
        _stance = new Vector3(low.X, low.Y, 0) * (1 - _down);
        SetDown(shift);
    }

    // ---------------------------------------------------------------------------------------------
    // The camera: from her face to all of her, easing slowly to a new shot when the music's mood turns.

    private readonly float[] _camera = new float[5], _cameraMid = new float[5], _cameraTarget = new float[5];
    private int _shot = -1;
    private double _shotAt;
    private Vector3 _focus;
    private float _lastHeight;

    private static readonly float[] ShotExtent = [0.52f, 1.1f, 2.65f, 3.35f];

    private Vector3 FocusOf(int shot) => shot switch
    {
        0 => Vector3.Transform(Dancer.Shared.Value!.Map(Head, new Vector3(0, -0.05f, 1.53f)), _skin[Head]),
        1 => _at[Chest] + new Vector3(0, 0, 0.13f),
        // A little over halfway up her.
        _ => new Vector3(_at[Pelvis].X * 0.7f, _at[Pelvis].Y * 0.7f, (0.524f * Dancer.Shared.Value!.Tall) + (_lift * 0.5f)),
    };

    private void Track(double t, float dt, float height, bool fresh)
    {
        bool sizeChanged = height < 260 != _lastHeight < 260 || (height >= 420) != (_lastHeight >= 420);
        _lastHeight = height;
        if (_wide)
        {
            // All of her, and room for the arrow on the side she shoots to; a shot of the dance's own after it.
            _shot = ShotExtent.Length - 1;
            _shotAt = t - (height < 420 ? 23 : 12);
            // On her feet the bow reaches well over her head: from a little higher and further off then.
            bool standing = _shooting is { Height: > 1 };
            _cameraTarget[0] = MathF.Log(standing ? 3.7f : 3.1f);
            _cameraTarget[2] = 0.05f;
            _cameraTarget[3] = _shooting is null || _atViewer ? 0 : -0.24f * Vector3.Dot(_aim, _right);
            _cameraTarget[4] = standing ? 0.33f : 0;
        }
        float turn = MathF.Abs(_energySlow - _energyLong) + (0.7f * MathF.Abs(_bright - _brightLong));
        if (fresh || (sizeChanged && !_wide) || (turn > 0.14f && t - _shotAt > 9) || t - _shotAt > 26)
        {
            int allowed = height < 260 ? 2 : height < 420 ? 3 : 4;
            float calm = 1 - Math.Clamp(_energySlow * 1.4f, 0, 1);
            float[] weights = [0.3f + (1.2f * calm), 0.6f + (1.2f * calm), 3, 1.5f];
            int shot;
            do
            {
                float pick = Random(0, weights.Take(allowed).Sum());
                shot = 0;
                while (shot < allowed - 1 && pick > weights[shot])
                    pick -= weights[shot++];
            }
            while (shot == _shot && allowed > 1 && !fresh);
            _shot = shot;
            _shotAt = t;
            _energyLong += (_energySlow - _energyLong) * 0.6f;
            _brightLong += (_bright - _brightLong) * 0.6f;
            float[] target = [MathF.Log(ShotExtent[shot]), Random(-0.6f, 0.6f), shot == 0 ? Random(-0.04f, 0.08f) : Random(-0.02f, 0.12f), Random(-0.12f, 0.12f), 0];
            target.CopyTo(_cameraTarget, 0);
            if (fresh)
            {
                target.CopyTo(_cameraMid, 0);
                target.CopyTo(_camera, 0);
            }
        }
        for (int i = 0; i < _camera.Length; i++)
        {
            Approach(ref _cameraMid[i], _cameraTarget[i], 1.7f, dt);
            Approach(ref _camera[i], _cameraMid[i], 1.7f, dt);
        }
        // Where it looks follows her, a little behind.
        var focus = FocusOf(Math.Max(0, _shot)) + new Vector3(0, 0, _camera[4]);
        if (fresh)
            _focus = focus;
        else
            _focus += (focus - _focus) * (1 - MathF.Exp(-dt / (_shot <= 1 ? 0.18f : 0.5f)));
    }

    // The camera and the light for this picture.
    private Vector3 _eye, _right, _up, _forward, _keyLight, _half;
    private float _focal, _cx, _cy, _width, _height;

    private void Camera(float width, float height)
    {
        _width = width;
        _height = height;
        float extent = MathF.Exp(_camera[0]);
        float yaw = _camera[1] + (0.25f * MathF.Sin(_now * 0.05f)), pitch = _camera[2];
        _focal = 1.25f * height;
        float distance = extent * 1.25f;
        _forward = new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Cos(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch));
        _right = Vector3.Normalize(Vector3.Cross(_forward, Vector3.UnitZ));
        _up = Vector3.Cross(_right, _forward);
        _eye = _focus - (_forward * distance);
        // Never inside her: an arm reaching toward the camera pushes it back.
        float nearest = float.MaxValue;
        foreach (var joint in _at)
            nearest = Math.Min(nearest, Vector3.Dot(joint - _eye, _forward));
        if (nearest < 0.45f)
            _eye -= _forward * (0.45f - nearest);
        _cx = (width / 2) + (_camera[3] * width * 0.5f * Math.Min(1, width / height / 1.8f));
        _cy = height / 2;
        _keyLight = Vector3.Normalize((-0.4f * _right) + (0.7f * _up) - (0.6f * _forward));
        _half = Vector3.Normalize(_keyLight - _forward);
    }

    /// <summary>How near the camera hairs, threads and cubes may come and still be drawn: nearer,
    /// a point flies across the screen and a hair would be drawn as a long sliver.</summary>
    private const float Close = 0.2f;

    /// <summary>Where <paramref name="p"/> is on the screen, how deep, and how many pixels a metre is
    /// there; false behind the camera.</summary>
    private bool Project(Vector3 p, out float x, out float y, out float depth, out float scale)
    {
        var d = p - _eye;
        depth = Vector3.Dot(d, _forward);
        if (depth < 0.05f)
        {
            x = y = scale = 0;
            return false;
        }
        scale = _focal / depth;
        x = _cx + (Vector3.Dot(d, _right) * scale);
        y = _cy - (Vector3.Dot(d, _up) * scale);
        return true;
    }

    // ---------------------------------------------------------------------------------------------
    // Drawing.

    private SKSurface? _layer;
    private GRContext? _layerGpu;

    private void Picture(SKCanvas canvas, GRContext? gpu, Dancer d, float width, float height)
    {
        Camera(width, height);
        if (_glitches.Count == 0)
        {
            Scene(canvas, gpu, d);
            return;
        }
        // Glitching: the picture made off the screen, then put on it in bands, some moved sideways.
        float scale = Math.Max(0.5f, canvas.TotalMatrix.ScaleX);
        int pw = Math.Max(1, (int)(width * scale)), ph = Math.Max(1, (int)(height * scale));
        if (_layer is null || _layerGpu != gpu || _layer.Canvas.DeviceClipBounds.Width != pw || _layer.Canvas.DeviceClipBounds.Height != ph)
        {
            _layer?.Dispose();
            var info = new SKImageInfo(pw, ph, SKColorType.Rgba8888, SKAlphaType.Premul);
            _layer = gpu is not null ? SKSurface.Create(gpu, false, info) : SKSurface.Create(info);
            _layerGpu = gpu;
        }
        if (_layer is null)
        {
            Scene(canvas, gpu, d);
            return;
        }
        var lc = _layer.Canvas;
        lc.ResetMatrix();
        lc.Clear(SKColors.Black);
        lc.Scale(scale);
        Scene(lc, gpu, d);
        lc.Flush();
        using var image = _layer.Snapshot();
        canvas.DrawImage(image, SKRect.Create(0, 0, pw, ph), SKRect.Create(0, 0, width, height));
        using var plain = new SKPaint { FilterQuality = SKFilterQuality.None };
        using var ghost = new SKPaint();
        using var inverted = new SKPaint();
        using var invert = SKColorFilter.CreateColorMatrix([-1, 0, 0, 0, 1, 0, -1, 0, 0, 1, 0, 0, -1, 0, 1, 0, 0, 0, 1, 0]);
        using var tick = new SKPaint { StrokeWidth = 1 };
        using var bar = new SKPaint();
        double now = _clock;
        foreach (var g in _glitches)
        {
            float on = g.Strength(now);
            if (on <= 0.003f)
                continue;
            float age = (float)(now - g.Start);
            // The jitter steps a dozen times a second, as a bad signal does.
            int stepNo = (int)(age * 12);
            for (int b = 0; b < g.Bands.Length; b++)
            {
                var band = g.Bands[b];
                float slide = band.Dx * (0.6f + (0.4f * MathF.Sin(band.Phase + (age * band.Rate))));
                float y = (band.Y + (band.Drift * age)) * height, h = band.H * height * (0.55f + (0.45f * on));
                byte alpha = (byte)(255 * Math.Min(1, on * 1.4f));
                plain.Color = SKColors.White.WithAlpha(alpha);
                inverted.ColorFilter = invert;
                inverted.Color = SKColors.White.WithAlpha((byte)(alpha * 0.85f));
                // Torn into slices, each thrown a little differently.
                for (int sl = 0; sl < band.Slices; sl++)
                {
                    float sy = y + (h * sl / band.Slices), sh = h / band.Slices;
                    float jitter = (Hash01((b * 31) + (sl * 7) + (stepNo * 131)) - 0.5f) * 0.03f;
                    float dx = (slide + (jitter * (sl + 1))) * width * on;
                    var src = SKRect.Create(0, sy * scale, pw, sh * scale);
                    canvas.DrawImage(image, src, SKRect.Create(dx, sy, width, sh), band.Invert ? inverted : plain);
                    if (band.Ghost)
                    {
                        ghost.Color = SKColors.White.WithAlpha((byte)(90 * on));
                        canvas.DrawImage(image, src, SKRect.Create(dx * 2.2f, sy, width, sh), ghost);
                    }
                }
                if (band.Bar)
                {
                    bar.Color = new SKColor(0xD8, 0xD8, 0xDC, (byte)(170 * on));
                    canvas.DrawRect((band.BarX + (0.05f * MathF.Sin(age * 1.7f + band.Phase))) * width, y + (h * 0.3f), band.BarW * width * (0.3f + (0.7f * on)), Math.Max(2, h * 0.25f), bar);
                }
                // Scan lines: thin bright dashes along the band's edges, running sideways.
                tick.Color = new SKColor(0xF0, 0xF0, 0xF0, (byte)(200 * on));
                float x = ((band.TickX + (age * 0.12f * (band.Dx > 0 ? 1 : -1))) % 1) * width;
                for (int i = 0; i < 4; i++)
                {
                    float len = width * (0.02f + (0.11f * (((band.TickX * 7.3f) + (i * 0.37f)) % 1)));
                    canvas.DrawLine(x, y, x + len, y, tick);
                    x += len + (width * 0.05f);
                }
            }
        }
    }

    private void Scene(SKCanvas canvas, GRContext? gpu, Dancer d)
    {
        Backdrop(canvas, d);
        FireOnFloor(canvas);
        Threads(canvas);
        DrawCubes(canvas, behind: true);
        // Her hair behind her first, for her to cover; the rest over her.
        LayBody(gpu, d);
        LayHair();
        LayFire();
        DrawFire(canvas, _fireBehind);
        _hairBehind!.Draw(canvas, SKBlendMode.SrcOver);
        DrawBody(canvas, gpu);
        Frayed(canvas, d);
        Eyes(canvas, d);
        _hairFront!.Draw(canvas, SKBlendMode.SrcOver);
        DrawString(canvas);
        DrawDrips(canvas);
        DrawCubes(canvas, behind: false);
        DrawFire(canvas, _fireBefore);
        Sparks(canvas);
        Bloom(canvas);
    }

    private static SKColor Grey(float v, float alpha = 1)
    {
        byte g = (byte)Math.Clamp(v * 255, 0, 255);
        return new SKColor(g, g, (byte)Math.Clamp((v * 255) + 3, 0, 255), (byte)Math.Clamp(alpha * 255, 0, 255));
    }

    // --- the room -------------------------------------------------------------------------------

    /// <summary>The halo on the screen: x, y and its radius; no radius when out of sight.</summary>
    private Vector3 _halo;

    private void Backdrop(SKCanvas canvas, Dancer d)
    {
        _halo = Vector3.Zero;
        float w = _width, h = _height, paper = _paper;
        // The floor's far line, where the camera's level look meets it.
        var flat = Vector3.Normalize(new Vector3(_forward.X, _forward.Y, 0));
        float horizon = Project(new Vector3(_eye.X, _eye.Y, 0) + (flat * 60), out _, out float hy, out _, out _) ? hy : h * 0.75f;
        horizon = Math.Clamp(horizon, -h, 2 * h);
        float top = 0.025f + (0.33f * paper), mid = 0.04f + (0.55f * paper), floor = 0.03f + (0.42f * paper);
        using (var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h),
                   [Grey(top), Grey(mid), Grey(floor * 0.8f)],
                   [0, Math.Clamp(horizon / h, 0.05f, 0.95f), 1], SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { Shader = sky })
            canvas.DrawRect(0, 0, w, h, paint);
        // A haze along the floor's line.
        if (horizon > 0 && horizon < h)
        {
            using var haze = SKShader.CreateLinearGradient(new SKPoint(0, horizon - (h * 0.06f)), new SKPoint(0, horizon + (h * 0.06f)),
                [SKColors.Transparent, Grey(1, 0.18f * paper), SKColors.Transparent], [0, 0.5f, 1], SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = haze };
            canvas.DrawRect(0, horizon - (h * 0.06f), w, h * 0.12f, paint);
        }

        // The halo behind her head, rings in it, swelling with the bass.
        var head = Vector3.Transform(d.Map(Head, new Vector3(0, 0.05f, 1.56f)), _skin[Head]) + (_forward * 0.4f);
        if (Project(head, out float x, out float y, out _, out float scale))
        {
            float r = 0.42f * scale * (1 + (0.12f * _bassSlow) + (0.08f * _beatPulse));
            _halo = new Vector3(x, y, r * 1.6f);
            using (var glow = SKShader.CreateRadialGradient(new SKPoint(x, y), r * 1.6f,
                       [Grey(1, 0.95f), Grey(0.92f, 0.75f), Grey(0.7f, 0.25f), SKColors.Transparent], [0, 0.28f, 0.6f, 1], SKShaderTileMode.Clamp))
            using (var paint = new SKPaint { Shader = glow, BlendMode = paper > 0.5f ? SKBlendMode.Screen : SKBlendMode.SrcOver })
                canvas.DrawCircle(x, y, r * 1.6f, paint);
            using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1, Color = Grey(1, 0.07f) };
            for (int i = 1; i <= 6; i++)
                canvas.DrawCircle(x, y, r * (0.5f + (0.17f * i) + (0.03f * MathF.Sin((_now * 0.7f) + i))), ring);
        }
        // Her shadow on the floor, under her feet.
        if (Project(_stance, out float sx, out float sy, out _, out float ss))
        {
            float rw = (0.45f + (0.4f * _down)) * ss, rh = Math.Max(2, rw * 0.22f * Math.Max(0.15f, Math.Abs(_forward.Z) + 0.15f));
            float a = (0.2f + (0.3f * paper)) / (1 + (_lift * 4));
            using var shade = SKShader.CreateRadialGradient(new SKPoint(sx, sy), rw, [new SKColor(0, 0, 0, (byte)(a * 255)), new SKColor(0, 0, 0, 0)], SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = shade };
            canvas.Save();
            canvas.Scale(1, rh / rw, sx, sy);
            canvas.DrawCircle(sx, sy, rw, paint);
            canvas.Restore();
        }
    }

    // --- thin threads all about, and sparks ----------------------------------------------------

    private const int ThreadCount = 70, ThreadNodes = 40;
    private readonly (Vector3 Start, Vector3 Along, Vector3 A, Vector3 B, float Length, float Phase, float Speed)[] _threads = new (Vector3, Vector3, Vector3, Vector3, float, float, float)[ThreadCount];
    private const int SparkCount = 320;
    private readonly (Vector3 At, float Phase, float Rate, float Size)[] _sparks = new (Vector3, float, float, float)[SparkCount];
    private bool _seeded;

    private void Seed()
    {
        if (_seeded)
            return;
        _seeded = true;
        for (int i = 0; i < ThreadCount; i++)
        {
            var along = Vector3.Normalize(new Vector3(Random(-1, 1), Random(-0.6f, 0.6f), Random(-0.7f, 0.7f)));
            var a = Vector3.Normalize(Vector3.Cross(along, Vector3.UnitZ + new Vector3(0.1f, 0, 0)));
            var b = Vector3.Cross(along, a);
            float length = Random(1.6f, 3.6f);
            var middle = new Vector3(Random(-2.6f, 2.6f), Random(-1.2f, 2.6f), Random(0.1f, 2.6f));
            _threads[i] = (middle - (along * length / 2), along, a, b, length, Random(0, 50), Random(0.15f, 0.5f));
        }
        for (int i = 0; i < SparkCount; i++)
        {
            float r = Random(0.4f, 3.2f), a = Random(0, MathF.Tau);
            _sparks[i] = (new Vector3(MathF.Cos(a) * r, (MathF.Sin(a) * r) + 0.6f, Random(0, 2.8f)), Random(0, 30), Random(0.5f, 3f), Random(0.6f, 1.6f));
        }
    }

    private readonly Strips _threadStrips = new(ThreadNodes);

    private void Threads(SKCanvas canvas)
    {
        var strips = _threadStrips;
        strips.Begin(ThreadCount);
        float wiggle = 0.06f + (0.1f * _energySlow) + (0.05f * _beatPulse);
        float paper = _paper;
        // Light threads on black, dark on grey.
        float tone = paper > 0.5f ? 0.12f : 0.75f;
        float alpha = 0.16f + (0.1f * _energySlow);
        Span<SKPoint> screen = stackalloc SKPoint[ThreadNodes];
        Span<float> depths = stackalloc float[ThreadNodes];
        for (int i = 0; i < ThreadCount; i++)
        {
            var (start, along, a, b, length, phase, speed) = _threads[i];
            float time = (_now * speed) + phase;
            bool any = false;
            for (int k = 0; k < ThreadNodes; k++)
            {
                float s = (float)k / (ThreadNodes - 1) * length;
                var p = start + (along * s)
                        + (a * (wiggle * 3 * MathF.Sin((s * 1.7f) + time)))
                        + (b * (wiggle * 2 * MathF.Sin((s * 2.3f) - (time * 0.8f) + 1)))
                        + (a * (0.35f * MathF.Sin((s * 0.6f) + (time * 0.3f))));
                any |= Project(p, out float sx, out float sy, out depths[k], out _);
                screen[k] = new SKPoint(sx, sy);
                if (depths[k] < Close)
                    depths[k] = -1;
            }
            if (any)
                strips.Strand(i, screen, depths, k => Grey(tone, alpha * MathF.Sin(MathF.PI * k / (ThreadNodes - 1))), 0.9f);
        }
        strips.Draw(canvas, SKBlendMode.SrcOver);
    }

    private SKImage? _spark;
    private readonly Tris _sparkTris = new(SparkCount * 6 + 64);

    private void Sparks(SKCanvas canvas)
    {
        _spark ??= Glow();
        var tris = _sparkTris;
        tris.Clear();
        float bright = 0.45f + (0.6f * _highSlow) + (0.4f * _beatPulse);
        for (int i = 0; i < SparkCount; i++)
        {
            var (at, phase, rate, size) = _sparks[i];
            var p = at + new Vector3(0.08f * MathF.Sin((_now * 0.2f) + phase), 0, 0.05f * MathF.Sin((_now * 0.31f) + phase));
            if (!Project(p, out float x, out float y, out _, out float scale))
                continue;
            float twinkle = 0.5f + (0.5f * MathF.Sin((_now * rate) + phase));
            float r = Math.Clamp(0.006f * size * scale, 1.2f, 6f);
            float a = Math.Clamp(bright * twinkle, 0, 1);
            if (a > 0.03f)
                tris.Quad(x, y, r, Grey(1, a));
        }
        using var shader = _spark.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, BlendMode = SKBlendMode.Plus };
        tris.Draw(canvas, paint);
    }

    /// <summary>A glowing dot, 64 pixels: a bright core in a soft halo.</summary>
    private static SKImage Glow()
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = ((x + 0.5f) / size * 2) - 1, dy = ((y + 0.5f) / size * 2) - 1;
                float r = MathF.Sqrt((dx * dx) + (dy * dy));
                float a = r >= 1 ? 0 : (MathF.Exp(-(r / 0.22f) * (r / 0.22f)) * 0.95f) + (MathF.Exp(-(r / 0.5f) * (r / 0.5f)) * 0.25f * (1 - r));
                byte v = (byte)Math.Clamp(a * 255, 0, 255);
                int i = ((y * size) + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = v;
            }
        }
        return SKImage.FromPixelCopy(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul), pixels);
    }

    // --- her body ----------------------------------------------------------------------------

    private Vector3[] _world = [];
    private float[] _depth = [];
    private SKPoint[] _vp = [], _vt = [];
    private SKColor[] _vc = [];
    private int[] _order = [], _bucketOf = [], _counts = [], _shownIn = new int[Chunks];
    private float[] _keys = [];
    private readonly float[] _nearIn = new float[Chunks], _farIn = new float[Chunks];
    private const int IndexStep = 3 * 8192;
    private ushort[] _indices = [];
    private ushort[]?[] _indexArrays = [];
    private readonly Tris _patchTris = new(3);
    private const int Chunks = 8;

    private int _bodyShown;

    private static float Power30(float x)
    {
        float x2 = x * x, x4 = x2 * x2, x8 = x4 * x4;
        return x8 * x8 * x8 * x4 * x2;
    }

    /// <summary>Her skin as the camera sees it now: posed, lit, its triangles in order from the farthest,
    /// and how deep it is at each place on the screen, for her hair to be laid behind or before.</summary>
    private void LayBody(GRContext? gpu, Dancer d)
    {
        int n = d.Points.Length;
        bool lines = gpu is not null && Lines is not null;
        if (_world.Length != n)
        {
            _world = new Vector3[n];
            _depth = new float[n];
            _vp = new SKPoint[n];
            _vt = new SKPoint[n];
            _vc = new SKColor[n];
        }
        // The contour lines: shells about a point slowly wandering in front of her, flowing outwards.
        var centre = new Vector3(0.35f * MathF.Sin(_now * 0.05f), -0.7f + (0.2f * MathF.Sin(_now * 0.037f)), 1.75f + (0.35f * MathF.Sin(_now * 0.061f)));
        // Over the clothes they run another way, so that cloth and skin are told apart.
        var clothCentre = new Vector3(-1.1f - centre.X, -0.5f, 0.35f);
        float flow = _now * 0.35f;
        const float period = 0.0105f;
        var glowSide = Vector3.Normalize(_forward + (0.35f * _up) + (0.2f * _right));
        float jawCos = MathF.Cos(0.2f * _jaw), jawSin = MathF.Sin(0.2f * _jaw);
        var gear = d.Bow;
        bool burning = _fireLight > 0.01f;
        Parallel.For(0, Chunks, part =>
        {
            int from = n * part / Chunks, to = n * (part + 1) / Chunks;
            for (int i = from; i < to; i++)
            {
                var rest = d.Points[i];
                var p = rest;
                if (d.Expressive[i])
                    p += Expression(d, i, rest, jawCos, jawSin);
                Vector3 world, normal;
                if (i >= gear.First)
                {
                    Carried(d, i, out world, out normal);
                }
                else if (i < d.Worn.FirstLoose)
                {
                    Posed(d, i, p, out world, out normal);
                }
                else
                {
                    var (one, other, share) = d.Worn.Cut[i - d.SkinPoints];
                    world = Vector3.Lerp(_fine[one], _fine[other], share);
                    normal = Vector3.Normalize(Vector3.Lerp(_fineNormal[one], _fineNormal[other], share));
                    // Loose cloth is seen from both its sides.
                    if (Vector3.Dot(normal, _eye - world) < 0)
                        normal = -normal;
                }
                _world[i] = world;
                Project(world, out float x, out float y, out _depth[i], out _);
                _vp[i] = new SKPoint(x, y);
                var view = Vector3.Normalize(_eye - world);
                float toward = Vector3.Dot(normal, view);
                float facing = Math.Clamp(toward, 0, 1);
                // Dark, lit from behind: only her edges bright, more on the side the light comes from.
                // Skin folded so it faces away (an armpit with the arm up) is no edge: it stays dark.
                float edge = 1 - facing;
                float rim = edge * edge * edge * Math.Clamp(1 + (toward * 4), 0, 1) * (0.45f + (0.55f * Math.Max(0, Vector3.Dot(normal, glowSide) + 0.3f)));
                float key = Math.Max(0, Vector3.Dot(normal, _keyLight));
                float shine = Power30(Math.Max(0, Vector3.Dot(normal, _half)));
                float shade = Math.Clamp(0.035f + (0.06f * key) + (0.25f * shine) + (1.05f * rim), 0, 1);
                // Inside her mouth darker, and without the lines: an opening.
                float inside = Math.Clamp(d.MouthIn[i] / 0.003f, 0, 1);
                shade *= 1 - (0.6f * inside);
                // Cloth: its torn edges, worn thin, catch the light. Skin: in the shadow of the cloth over it.
                bool cloth = i >= d.SkinPoints;
                shade = i >= gear.First ? shade : cloth ? Math.Min(1, shade + (0.2f * d.Worn.Hem[i - d.SkinPoints])) : shade * (1 - d.Worn.Shadow[i]);
                float warm = burning ? Firelight(world, normal) : 0;
                _vc[i] = warm > 0.004f ? Rgb(shade + warm, shade + (0.42f * warm), shade + (0.12f * warm)) : Grey(shade);
                // The contour lines, brightest where she is darkest.
                if (lines)
                    _vt[i] = new SKPoint((Vector3.Distance(rest, cloth ? clothCentre : centre) / period) - flow,
                        (1 - inside) * (0.25f + (0.75f * (1 - shade))) * (cloth ? 1 : 1 - d.Worn.Shadow[i]));
            }
        });

        // Her triangles that face the camera, from the farthest to the nearest: found on all cores,
        // then sorted by depth into buckets.
        var tris = d.Triangles;
        int count = tris.Length / 3;
        if (_keys.Length != count)
        {
            _keys = new float[count];
            _order = new int[count];
            _bucketOf = new int[count];
        }
        if (_indexArrays.Length != ((tris.Length + IndexStep - 1) / IndexStep) + 1)
            _indexArrays = new ushort[]?[((tris.Length + IndexStep - 1) / IndexStep) + 1];
        const int buckets = 4096;
        if (_counts.Length != buckets + 1)
            _counts = new int[buckets + 1];
        var eye = _eye;
        float winding = d.Winding, right = _width, bottom = _height;
        Parallel.For(0, Chunks, part =>
        {
            int from = count * part / Chunks, to = count * (part + 1) / Chunks, shown = from;
            float nearest = float.MaxValue, farthest = float.MinValue;
            for (int t = from; t < to; t++)
            {
                if (t >= gear.ArrowTriangle && !_arrowShown)
                    break;
                int i0 = tris[t * 3], i1 = tris[(t * 3) + 1], i2 = tris[(t * 3) + 2];
                if (_depth[i0] < Close || _depth[i1] < Close || _depth[i2] < Close)
                    continue;
                // Nor what is wholly beside the picture.
                SKPoint a = _vp[i0], b = _vp[i1], c = _vp[i2];
                if ((a.X < 0 && b.X < 0 && c.X < 0) || (a.Y < 0 && b.Y < 0 && c.Y < 0) ||
                    (a.X > right && b.X > right && c.X > right) || (a.Y > bottom && b.Y > bottom && c.Y > bottom))
                    continue;
                var w0 = _world[i0];
                // Skin, what is worn close to it and what she carries from outside only; loose cloth from both its sides.
                bool cloth = t >= d.SkinTriangles && t < gear.FirstTriangle;
                if ((!cloth || i0 < d.Worn.FirstLoose) && Vector3.Dot(Vector3.Cross(_world[i1] - w0, _world[i2] - w0), eye - w0) * winding <= 0)
                    continue;
                // Cloth lies on her: put a little nearer, so that the skin under it is always drawn first.
                float key = _depth[i0] + _depth[i1] + _depth[i2] - (cloth ? 0.024f : 0);
                // An arrow far off is only farther than all of her.
                if (t < gear.ArrowTriangle)
                {
                    nearest = Math.Min(nearest, key);
                    farthest = Math.Max(farthest, key);
                }
                _keys[shown] = key;
                _order[shown++] = t;
            }
            _shownIn[part] = shown - from;
            _nearIn[part] = nearest;
            _farIn[part] = farthest;
        });
        int total = 0;
        float near = float.MaxValue, far = float.MinValue;
        for (int part = 0; part < Chunks; part++)
        {
            near = Math.Min(near, _nearIn[part]);
            far = Math.Max(far, _farIn[part]);
            int from = count * part / Chunks;
            if (total != from)
            {
                Array.Copy(_keys, from, _keys, total, _shownIn[part]);
                Array.Copy(_order, from, _order, total, _shownIn[part]);
            }
            total += _shownIn[part];
        }
        Array.Clear(_counts);
        float perDepth = (buckets - 1) / Math.Max(1e-5f, far - near);
        for (int s = 0; s < total; s++)
        {
            int bucket = Math.Clamp(buckets - 1 - (int)((_keys[s] - near) * perDepth), 0, buckets - 1);
            _bucketOf[s] = bucket;
            _counts[bucket + 1]++;
        }
        for (int b = 0; b < buckets; b++)
            _counts[b + 1] += _counts[b];
        // Skia takes whole arrays only: one just big enough, of a few sizes kept.
        int size = Math.Min(_indexArrays.Length - 1, ((total * 3) + IndexStep - 1) / IndexStep);
        var indices = _indices = _indexArrays[size] ??= new ushort[Math.Min(size * IndexStep, tris.Length)];
        var patches = _patchTris;
        patches.Clear();
        // Now and then patches of her catch the light flat, as cut facets: chosen anew on the beats.
        int epoch = _beats.Count + (int)(_now * 0.5f);
        uint patchChance = (uint)MathF.Ceiling((0.0025f + (0.03f * _beatPulse)) * 65536);
        for (int s = 0; s < total; s++)
        {
            int t = _order[s];
            int at = _counts[_bucketOf[s]]++ * 3;
            int i0 = tris[t * 3], i1 = tris[(t * 3) + 1], i2 = tris[(t * 3) + 2];
            indices[at] = (ushort)i0;
            indices[at + 1] = (ushort)i1;
            indices[at + 2] = (ushort)i2;
            uint hash = (uint)((d.Cells[t] * 73856093) ^ (epoch * 19349663));
            hash ^= hash >> 13;
            hash *= 0x5bd1e995;
            hash ^= hash >> 15;
            if ((hash & 0xFFFF) < patchChance && d.MouthIn[i0] + d.MouthIn[i1] + d.MouthIn[i2] <= 0)
            {
                float lit = (_vc[i0].Red + _vc[i1].Red + _vc[i2].Red) / 765f;
                patches.Solid(_vp[i0], _vp[i1], _vp[i2], Grey(lit + 0.16f + (0.14f * ((hash >> 16) & 0xFF) / 255f), 0.85f));
            }
        }
        // What is left from another picture: triangles of no size.
        Array.Clear(indices, total * 3, indices.Length - (total * 3));
        _bodyShown = total;
        MapSkin(total);
    }

    private float[] _skinDepth = [];
    private int _mapWidth, _mapHeight;
    private float _mapScale = 1;

    /// <summary>How deep her nearest skin is at each place on the screen, in a picture of at most 360
    /// lines: near enough for a hair.</summary>
    private void MapSkin(int total)
    {
        _mapScale = Math.Min(1, 360 / _height);
        _mapWidth = Math.Max(1, (int)MathF.Ceiling(_width * _mapScale));
        _mapHeight = Math.Max(1, (int)MathF.Ceiling(_height * _mapScale));
        if (_skinDepth.Length <= _mapWidth * _mapHeight)
            _skinDepth = new float[(_mapWidth * _mapHeight) + 1];
        var map = _skinDepth;
        // One place more, for all beside the picture.
        map[_mapWidth * _mapHeight] = float.MaxValue;
        var indices = _indices;
        int width = _mapWidth, height = _mapHeight;
        float scale = _mapScale;
        // Which places each triangle may be on: most are so small that no place's middle is in them.
        if (_placed.Length < total)
            _placed = new Placed[_order.Length];
        var placed = _placed;
        var most = new Vector2(width - 1, height - 1);
        Parallel.For(0, Chunks, part =>
        {
            var at = MemoryMarshal.Cast<SKPoint, Vector2>(_vp);
            int from = total * part / Chunks, found = from;
            for (int t = from; t < total * (part + 1) / Chunks; t++)
            {
                Vector2 a = at[indices[t * 3]], b = at[indices[(t * 3) + 1]], c = at[indices[(t * 3) + 2]];
                // The middles of the places are what is looked at, so half a place off.
                var low = Vector2.Max(Vector2.Zero, (Vector2.Min(a, Vector2.Min(b, c)) * scale) - new Vector2(0.5f));
                var high = Vector2.Min(most, (Vector2.Max(a, Vector2.Max(b, c)) * scale) - new Vector2(0.5f));
                int left = (int)MathF.Ceiling(low.X), right = (int)MathF.Floor(high.X), first = (int)MathF.Ceiling(low.Y), last = (int)MathF.Floor(high.Y);
                if (first <= last && left <= right)
                    placed[found++] = new Placed(t, (ushort)left, (ushort)right, (ushort)first, (ushort)last);
            }
            _shownIn[part] = found - from;
        });
        int held = 0;
        for (int part = 0; part < Chunks; part++)
        {
            Array.Copy(placed, total * part / Chunks, placed, held, _shownIn[part]);
            held += _shownIn[part];
        }
        // Each core its own lines of the picture, so that no two write the same place.
        const int bands = 16;
        Parallel.For(0, bands, band =>
        {
            int top = height * band / bands, bottom = height * (band + 1) / bands;
            Array.Fill(map, float.MaxValue, top * width, (bottom - top) * width);
            var at = MemoryMarshal.Cast<SKPoint, Vector2>(_vp);
            foreach (ref readonly var on in placed.AsSpan(0, held))
            {
                if (on.First >= bottom || on.Last < top)
                    continue;
                int i0 = indices[on.Triangle * 3], i1 = indices[(on.Triangle * 3) + 1], i2 = indices[(on.Triangle * 3) + 2];
                var corner = (at[i0] * scale) - new Vector2(0.5f);
                Vector2 one = (at[i1] - at[i0]) * scale, two = (at[i2] - at[i0]) * scale;
                float area = (one.X * two.Y) - (two.X * one.Y);
                if (MathF.Abs(area) < 1e-6f)
                    continue;
                // The shares of the second and the third corner, and the depth, change evenly along a line.
                float per = 1 / area, bStep = two.Y * per, cStep = -one.Y * per;
                float d0 = _depth[i0], d1 = _depth[i1] - d0, d2 = _depth[i2] - d0, deepStep = (bStep * d1) + (cStep * d2);
                float fromLeft = on.Left - corner.X;
                int across = on.Right - on.Left + 1;
                for (int y = Math.Max(top, on.First); y <= Math.Min(bottom - 1, (int)on.Last); y++)
                {
                    float down = y - corner.Y, b = ((fromLeft * two.Y) - (two.X * down)) * per, c = ((one.X * down) - (fromLeft * one.Y)) * per;
                    float deep = d0 + (b * d1) + (c * d2);
                    var line = map.AsSpan((y * width) + on.Left, across);
                    for (int x = 0; x < line.Length; x++)
                    {
                        if (b >= 0 && c >= 0 && b + c <= 1 && deep < line[x])
                            line[x] = deep;
                        b += bStep;
                        c += cStep;
                        deep += deepStep;
                    }
                }
            }
        });
    }

    /// <summary>A triangle and the places on the map of her skin it may be on.</summary>
    private readonly record struct Placed(int Triangle, ushort Left, ushort Right, ushort First, ushort Last);

    private Placed[] _placed = [];

    /// <summary>How deep her nearest skin is at <paramref name="at"/> on the screen; float.MaxValue
    /// where she is not.</summary>
    private float SkinAt(SKPoint at)
    {
        float x = at.X * _mapScale, y = at.Y * _mapScale;
        return x >= 0 && y >= 0 && x < _mapWidth && y < _mapHeight ? _skinDepth[((int)y * _mapWidth) + (int)x] : float.MaxValue;
    }

    private void DrawBody(SKCanvas canvas, GRContext? gpu)
    {
        if (_bodyShown == 0)
            return;
        bool lines = gpu is not null && Lines is not null;
        var indices = _indices;
        var patches = _patchTris;
        using var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, _vp, lines ? _vt : null, _vc, indices);
        if (lines)
        {
            var uniforms = new SKRuntimeEffectUniforms(Lines!)
            {
                ["strength"] = 0.2f + (0.55f * _beatPulse) + (0.1f * _energySlow),
            };
            using var shader = Lines!.ToShader(true, uniforms, new SKRuntimeEffectChildren(Lines));
            using var paint = new SKPaint { Shader = shader };
            // The lines added to her colours.
            canvas.DrawVertices(vertices, SKBlendMode.Plus, paint);
        }
        else
        {
            using var paint = new SKPaint();
            canvas.DrawVertices(vertices, SKBlendMode.Modulate, paint);
        }
        using (var flat = new SKPaint())
            patches.Draw(canvas, flat, texs: false);
    }

    /// <summary>How far a point of her face moves with her smile, jaw, brows and lids.</summary>
    private Vector3 Expression(Dancer d, int i, Vector3 p, float jawCos, float jawSin)
    {
        var e = d.Expression;
        int w = i * 6;
        var move = Vector3.Zero;
        float side = MathF.Sign(p.X);
        float smile = _smile;
        if (e[w] != 0)
            move += e[w] / 255f * new Vector3(side * 0.0035f * smile, 0.002f * Math.Max(0, smile), 0.0045f * smile);
        if (e[w + 1] != 0 && smile > 0)
            move += e[w + 1] / 255f * new Vector3(0, -0.0015f * smile, 0.0025f * smile);
        if (e[w + 2] != 0 && _jaw > 0.001f)
        {
            float k = e[w + 2] / 255f;
            float dy = p.Y - d.Jaw.Y, dz = p.Z - d.Jaw.Z;
            float y = (dy * jawCos) - (dz * jawSin), z = (dz * jawCos) + (dy * jawSin);
            move += k * new Vector3(0, y - dy, z - dz);
        }
        float brows = (e[w + 3] + e[w + 4]) / 255f;
        if (brows > 0)
            move += brows * (_brow > 0 ? new Vector3(0, 0, 0.0045f * _brow) : new Vector3(side * 0.0025f * _brow, 0, 0.003f * _brow));
        if (e[w + 5] != 0 && _lid > 0)
            move += e[w + 5] / 255f * new Vector3(0, -0.001f * _lid, -0.0075f * _lid);
        return move;
    }

    // --- her eyes ------------------------------------------------------------------------------
    // The model's skin closes over the sockets, so her eyes are drawn on it: the opening between the
    // lids, the white shaded under the upper lid, the iris and pupil turned where she looks, a glint,
    // her lashes.

    private static SKColor Rgb(float r, float g, float b, float alpha = 1) =>
        new((byte)Math.Clamp(r * 255, 0, 255), (byte)Math.Clamp(g * 255, 0, 255), (byte)Math.Clamp(b * 255, 0, 255), (byte)Math.Clamp(alpha * 255, 0, 255));

    private Vector3 OnHead(Dancer d, int e, float x, float y, float z) =>
        Vector3.Transform(d.Eyes[e] + new Vector3(x, y, z), _skin[Head]);

    private bool Screen(Vector3 p, out SKPoint at)
    {
        bool ok = Project(p, out float x, out float y, out float depth, out _);
        at = new SKPoint(x, y);
        return ok && depth > Close;
    }

    private void Eyes(SKCanvas canvas, Dancer d)
    {
        float open = Math.Clamp(1 - _lid + (0.2f * Math.Max(0, _brow)), 0.04f, 1.15f);
        var look = Vector3.Normalize(Vector3.Transform(-Vector3.UnitY, _rot[Head]));
        float r = d.EyeRadius;
        using var path = new SKPath();
        using var white = new SKPaint { IsAntialias = true };
        using var iris = new SKPaint { IsAntialias = true };
        using var flat = new SKPaint { IsAntialias = true };
        using var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke };
        for (int e = 0; e < 2; e++)
        {
            var front = OnHead(d, e, 0, -r * 0.92f, 0);
            if (!Screen(front, out var mid))
                continue;
            // Seen from the front, not through her head: the eye's own side of her face must face the camera.
            var toCamera = Vector3.Normalize(_eye - front);
            float toward = Vector3.Dot(look, toCamera);
            float side = Vector3.Dot(Vector3.Normalize(front - _colliders[0].Centre), toCamera);
            if (toward < 0.05f || side < 0.15f)
                continue;
            float a = Math.Clamp((toward - 0.05f) * 4, 0, 1) * Math.Clamp((side - 0.15f) * 5, 0, 1);
            // The opening: corners at the sides, the upper lid arched higher than the lower.
            float w = r * 1.02f, h = r * 0.46f * open, bulge = -r * 0.78f;
            float outer = d.Eyes[e].X < 0 ? -1 : 1;
            bool ok = Screen(OnHead(d, e, -w * outer, -r * 0.7f, -r * 0.02f), out var inner)
                      & Screen(OnHead(d, e, w * outer, -r * 0.62f, r * 0.08f), out var corner)
                      & Screen(OnHead(d, e, -w * 0.5f * outer, bulge, h * 1.3f), out var top1)
                      & Screen(OnHead(d, e, w * 0.45f * outer, bulge, h * 1.35f), out var top2)
                      & Screen(OnHead(d, e, -w * 0.5f * outer, bulge, -h * 0.95f), out var low1)
                      & Screen(OnHead(d, e, w * 0.45f * outer, bulge, -h * 0.9f), out var low2)
                      & Screen(OnHead(d, e, 0, bulge, h), out var topMid)
                      & Screen(OnHead(d, e, 0, bulge, -h * 0.75f), out var lowMid);
            if (!ok)
                continue;
            float size = SKPoint.Distance(inner, corner);
            if (size < 1.2f)
                continue;
            path.Reset();
            path.MoveTo(inner);
            path.CubicTo(top1, top2, corner);
            path.CubicTo(low2, low1, inner);
            path.Close();
            byte alpha = (byte)(255 * a);
            canvas.Save();
            canvas.ClipPath(path, antialias: true);
            // The white - never quite white - in shadow under the upper lid, warmer toward the corners.
            using (var shade = SKShader.CreateLinearGradient(topMid, lowMid,
                       [Rgb(0.42f, 0.36f, 0.36f, a), Rgb(0.86f, 0.84f, 0.82f, a), Rgb(0.78f, 0.74f, 0.72f, a)], [0, 0.5f, 1], SKShaderTileMode.Clamp))
            {
                white.Shader = shade;
                canvas.DrawPath(path, white);
                white.Shader = null;
            }
            using (var corners = SKShader.CreateRadialGradient(mid, Math.Max(1, size * 0.62f),
                       [SKColors.Transparent, Rgb(0.45f, 0.26f, 0.24f, a * 0.55f)], [0.5f, 1], SKShaderTileMode.Clamp))
            {
                white.Shader = corners;
                canvas.DrawPath(path, white);
                white.Shader = null;
            }
            // The iris on the eyeball's front, turned where she looks.
            var dir = Vector3.Normalize(new Vector3(Math.Clamp(_gaze.X, -1, 1) * 0.3f, -1, Math.Clamp(_gaze.Y, -1, 1) * 0.2f));
            float ri = r * 0.47f;
            var ax = Vector3.Normalize(Vector3.Cross(dir, Vector3.UnitZ));
            var ay = Vector3.Cross(ax, dir);
            var irisAt = dir * r * 0.95f;
            if (Screen(OnHead(d, e, irisAt.X, irisAt.Y, irisAt.Z), out var ic)
                & Screen(OnHead(d, e, irisAt.X + (ax.X * ri), irisAt.Y + (ax.Y * ri), irisAt.Z + (ax.Z * ri)), out var ix)
                & Screen(OnHead(d, e, irisAt.X + (ay.X * ri), irisAt.Y + (ay.Y * ri), irisAt.Z + (ay.Z * ri)), out var iy))
            {
                var m = new SKMatrix(ix.X - ic.X, iy.X - ic.X, ic.X, ix.Y - ic.Y, iy.Y - ic.Y, ic.Y, 0, 0, 1);
                canvas.Save();
                canvas.Concat(ref m);
                // Hazel: amber about the pupil, green out to a dark rim.
                using (var ring = SKShader.CreateRadialGradient(SKPoint.Empty, 1,
                           [Rgb(0.36f, 0.24f, 0.1f, a), Rgb(0.56f, 0.42f, 0.2f, a), Rgb(0.3f, 0.42f, 0.28f, a), Rgb(0.2f, 0.3f, 0.2f, a), Rgb(0.06f, 0.08f, 0.06f, a)],
                           [0, 0.42f, 0.62f, 0.84f, 1], SKShaderTileMode.Clamp))
                {
                    iris.Shader = ring;
                    canvas.DrawCircle(0, 0, 1, iris);
                    iris.Shader = null;
                }
                flat.Color = Grey(0.02f, a);
                canvas.DrawCircle(0, 0, 0.42f + (0.08f * (1 - _paper)), flat);
                canvas.Restore();
                // The light caught in it.
                flat.Color = Grey(1, a * 0.9f);
                var glint = new SKPoint(ic.X + ((ix.X - ic.X) * -0.32f) + ((iy.X - ic.X) * 0.38f), ic.Y + ((ix.Y - ic.Y) * -0.32f) + ((iy.Y - ic.Y) * 0.38f));
                canvas.DrawCircle(glint, Math.Max(0.6f, size * 0.045f), flat);
            }
            canvas.Restore();
            // Her lashes: a full dark line along the upper lid, swept up a little past the outer
            // corner, fine lashes curling out of it; a fainter line along the lower lid.
            var lash = Rgb(0.07f, 0.045f, 0.04f, a * 0.95f);
            line.StrokeCap = SKStrokeCap.Round;
            line.Color = lash.WithAlpha((byte)(alpha * 0.4f));
            line.StrokeWidth = Math.Max(0.5f, size * 0.03f);
            path.Reset();
            path.MoveTo(inner);
            path.CubicTo(low1, low2, corner);
            canvas.DrawPath(path, line);
            var outward = new SKPoint(corner.X - inner.X, corner.Y - inner.Y);
            var upward = new SKPoint(topMid.X - lowMid.X, topMid.Y - lowMid.Y);
            float ul = Math.Max(1e-3f, MathF.Sqrt((upward.X * upward.X) + (upward.Y * upward.Y)));
            upward = new SKPoint(upward.X / ul, upward.Y / ul);
            var wing = new SKPoint(corner.X + (outward.X * 0.14f) + (upward.X * size * 0.07f), corner.Y + (outward.Y * 0.14f) + (upward.Y * size * 0.07f));
            line.Color = lash;
            line.StrokeWidth = Math.Max(0.9f, size * 0.085f);
            path.Reset();
            path.MoveTo(inner);
            path.CubicTo(top1, top2, corner);
            path.LineTo(wing);
            canvas.DrawPath(path, line);
            line.StrokeWidth = Math.Max(0.5f, size * 0.022f);
            for (int k = 1; k <= 9; k++)
            {
                // Along the upper lid; longer toward the outer corner, and swept that way.
                float t = k / 10f, s = 1 - t;
                var on = new SKPoint((s * s * s * inner.X) + (3 * s * s * t * top1.X) + (3 * s * t * t * top2.X) + (t * t * t * corner.X),
                                     (s * s * s * inner.Y) + (3 * s * s * t * top1.Y) + (3 * s * t * t * top2.Y) + (t * t * t * corner.Y));
                float length = size * (0.07f + (0.08f * t));
                float sweep = (t - 0.35f) * 0.6f;
                float ox = outward.X / size, oy = outward.Y / size;
                var end = new SKPoint(on.X + (((upward.X * 0.9f) + (ox * sweep)) * length), on.Y + (((upward.Y * 0.9f) + (oy * sweep)) * length));
                var bend = new SKPoint(on.X + ((upward.X + (ox * sweep * 0.3f)) * length * 0.6f), on.Y + ((upward.Y + (oy * sweep * 0.3f)) * length * 0.6f));
                path.Reset();
                path.MoveTo(on);
                path.QuadTo(bend, end);
                canvas.DrawPath(path, line);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Her hair: guide hairs moving as hair does - weight, the air dragging on them, bumping off her
    // head and shoulders, pulled after her as she turns, held to how it is combed - and many fine hairs
    // following them.

    private const int Nodes = 15;
    // Each hair drawn as a smooth curve through its points, Fine points to each piece of it.
    private const int Fine = 2, Drawn = ((Nodes - 1) * Fine) + 1;
    private Vector3[] _guide = [], _guideSpeed = [], _guidePred = [], _guideFix = [], _guidePush = [];
    private bool _hairFresh = true;
    private Vector3 _lastRoot;
    /// <summary>How her head was when her hair last moved.</summary>
    private Matrix4x4 _headWas;
    /// <summary>The most a piece of a hair turns from the piece before it: 60 degrees, as its cosine and sine.</summary>
    private const float BendCos = 0.5f, BendSin = 0.8660254f;
    /// <summary>What her hair bumps off: egg shapes, each with the square of how far from its middle it reaches.</summary>
    private readonly (Vector3 Centre, Quaternion Back, Vector3 Radii, float Reach2)[] _colliders = new (Vector3, Quaternion, Vector3, float)[6];
    /// <summary>The quiver on her back, which her hair bumps off too: its two ends, and how far from the line between them
    /// the hair is kept.</summary>
    private Vector3 _quiverFoot, _quiverMouth;
    private const float QuiverWide = 0.052f;
    private int _hairCount;

    private void Colliders(Dancer d)
    {
        (Vector3 Centre, Vector3 Radii, int Bone)[] rest =
        [
            (d.HeadCentre, d.HeadRadii, Head),
            (new(0, -0.01f, 1.43f), new(0.055f, 0.055f, 0.08f), Neck),
            (new(0, 0.005f, 1.25f), new(0.15f, 0.1f, 0.15f), Chest),
            (new(0, 0, 1.05f), new(0.13f, 0.1f, 0.15f), Belly),
            (new(0.17f, 0.01f, 1.29f), new(0.055f, 0.055f, 0.06f), UpperL),
            (new(-0.17f, 0.01f, 1.29f), new(0.055f, 0.055f, 0.06f), UpperR),
        ];
        for (int i = 0; i < rest.Length; i++)
        {
            var (centre, radii, bone) = rest[i];
            if (i > 0)
            {
                centre = d.Map(bone, centre);
                radii *= Dancer.Shape(bone).Wide;
            }
            float reach = Math.Max(radii.X, Math.Max(radii.Y, radii.Z));
            _colliders[i] = (Vector3.Transform(centre, _skin[bone]), Quaternion.Conjugate(_rot[bone]), radii, reach * reach);
        }
        (_quiverFoot, _quiverMouth) = (Vector3.Transform(d.Bow.QuiverFoot, _skin[Chest]), Vector3.Transform(d.Bow.QuiverMouth, _skin[Chest]));
        _faceFrom = _colliders[0].Centre;
        var turned = Quaternion.Conjugate(_colliders[0].Back);
        (_faceX, _faceY, _faceZ) = (Vector3.Transform(Vector3.UnitX, turned), Vector3.Transform(Vector3.UnitY, turned), Vector3.Transform(Vector3.UnitZ, turned));
    }

    private Vector3 Collide(Vector3 p, float side = 0)
    {
        p = BesideFace(p, side);
        for (int i = 0; i < _colliders.Length; i++)
        {
            var (centre, back, radii, reach2) = _colliders[i];
            if ((p - centre).LengthSquared() >= reach2)
                continue;
            var local = Vector3.Transform(p - centre, back) / radii;
            float l = local.Length();
            if (l < 1 && l > 1e-5f)
                p = centre + Vector3.Transform(local / l * radii, Quaternion.Conjugate(back));
        }
        // Off the quiver straight out from its length. Pushed from its middle, as off the egg shapes, a hair was thrown
        // along so long and thin a thing, back and forth without end.
        var along = _quiverMouth - _quiverFoot;
        var on = _quiverFoot + (along * Math.Clamp(Vector3.Dot(p - _quiverFoot, along) / along.LengthSquared(), 0, 1));
        float off = Vector3.Distance(p, on);
        if (off is < QuiverWide and > 1e-5f)
            p = on + ((p - on) / off * QuiverWide);
        if (p.Z < 0.005f)
            p.Z = 0.005f;
        return p;
    }

    private Vector3 Turbulence(Vector3 p, float t) => new(
        MathF.Sin((p.Z * 7.1f) + (p.Y * 3.3f) + (t * 2.3f)) + (0.5f * MathF.Sin((p.X * 11) + (t * 3.7f))),
        MathF.Sin((p.X * 6.3f) + (p.Z * 4.1f) + (t * 1.9f) + 1.3f),
        0.6f * MathF.Sin((p.X * 5.3f) + (p.Y * 6.7f) + (t * 2.9f) + 2.1f));

    private void Hair(Dancer d, float dt, bool gpu)
    {
        int guides = d.Guides.Length;
        if (_guide.Length != guides * Nodes)
        {
            _guide = new Vector3[guides * Nodes];
            _guideSpeed = new Vector3[guides * Nodes];
            _guidePred = new Vector3[guides * Nodes];
            _guideFix = new Vector3[guides * Nodes];
            _guidePush = new Vector3[guides * Nodes];
            _hairFresh = true;
        }
        _hairCount = !gpu ? 1500 : _height is > 0 and < 400 ? 1800 : 3000;
        Colliders(d);
        var headSkin = _skin[Head];
        var root0 = Vector3.Transform(d.Roots[d.Guides[0]], headSkin);
        if (Vector3.Distance(root0, _lastRoot) > 0.6f)
            _hairFresh = true;
        _lastRoot = root0;

        int steps;
        float h;
        bool settling = _hairFresh;
        if (_hairFresh)
        {
            // As combed, then let settle.
            for (int i = 0; i < guides * Nodes; i++)
            {
                _guide[i] = Vector3.Transform(d.Groom[i], headSkin);
                _guideSpeed[i] = Vector3.Zero;
            }
            steps = 120;
            h = 1 / 120f;
            _hairFresh = false;
        }
        else
        {
            steps = Math.Clamp((int)MathF.Ceiling(dt * 120), 0, 6);
            h = steps > 0 ? dt / steps : 0;
        }
        if (steps == 0)
            return;

        var wind = _windWorld;
        float time = _now;
        float turbulence = 0.15f + (0.45f * _energySlow) + (0.3f * _beatPulse);
        var gravity = new Vector3(0, 0, -9.8f);
        // How firmly each point is held to the combed hair, a step at a time: much by the root, none
        // from about the middle on, where the hair swings free.
        Span<float> hold = stackalloc float[Nodes];
        for (int k = 0; k < Nodes; k++)
        {
            float free = Math.Clamp(1 - ((float)k / (Nodes - 1) / 0.55f), 0, 1);
            hold[k] = 0.45f * free * free;
        }
        var holds = hold.ToArray();
        // Her head moves a little at each step. With all of a picture's movement in the first, the hair was jerked
        // along and let go again at every picture.
        var heads = new Matrix4x4[steps];
        for (int step = 0; step < steps; step++)
            heads[step] = settling ? headSkin : Matrix4x4.Lerp(_headWas, headSkin, (step + 1f) / steps);
        var headBefore = settling ? headSkin : _headWas;
        _headWas = headSkin;
        // How much of its own speed a point takes from those beside it in a step.
        float rub = 1 - MathF.Exp(-12 * h);
        Parallel.For(0, 8, part =>
        {
            int from = guides * part / 8, to = guides * (part + 1) / 8;
            for (int g = from; g < to; g++)
            {
                int r = d.Guides[g];
                int o = g * Nodes;
                float seg = d.Lengths[r] / (Nodes - 1);
                var first = Vector3.Transform(d.Groom[o + 1], headBefore);
                float side = SideOfFace(Vector3.Transform(d.Roots[r], headSkin));
                for (int step = 0; step < steps; step++)
                {
                    float st = time + (step * h);
                    var head = heads[step];
                    var firstWas = first;
                    first = Vector3.Transform(d.Groom[o + 1], head);
                    _guide[o] = _guidePred[o] = Vector3.Transform(d.Roots[r], head);
                    _guide[o + 1] = _guidePred[o + 1] = first;
                    for (int k = 2; k < Nodes; k++)
                    {
                        var p = _guide[o + k];
                        var v = _guideSpeed[o + k];
                        var air = wind + (Turbulence(p, st) * turbulence);
                        v += (gravity + ((air - v) * 2.2f)) * h;
                        v *= 0.998f;
                        var next = p + (v * h);
                        // Held to how it is combed, turning with her head.
                        if (holds[k] > 0)
                            next = Vector3.Lerp(next, Vector3.Transform(d.Groom[o + k], head), holds[k]);
                        _guidePred[o + k] = next;
                    }
                    // Each piece its length again, from the root out; pushed out of her. A hair bends, but does not
                    // fold: in quick moves it was laid in zigzag, seen as frizz where it passes her shoulder.
                    for (int k = 2; k < Nodes; k++)
                    {
                        var want = _guidePred[o + k] - _guidePred[o + k - 1];
                        float l = want.Length();
                        want = l > 1e-6f ? want / l : -Vector3.UnitZ;
                        if (k > 2)
                        {
                            var before = Vector3.Normalize(_guidePred[o + k - 1] - _guidePred[o + k - 2]);
                            float bend = Vector3.Dot(want, before);
                            var across = want - (before * bend);
                            float wide = across.Length();
                            if (bend < BendCos && wide > 1e-5f)
                                want = (before * BendCos) + (across / wide * BendSin);
                        }
                        var loose = _guidePred[o + k - 1] + (want * seg);
                        var placed = Collide(loose, side);
                        _guideFix[o + k] = loose - _guidePred[o + k];
                        _guidePush[o + k] = placed - loose;
                        _guidePred[o + k] = placed;
                    }
                    for (int k = 2; k < Nodes; k++)
                    {
                        var fix = k + 1 < Nodes ? _guideFix[o + k + 1] : Vector3.Zero;
                        var v = ((_guidePred[o + k] - _guide[o + k]) / h) - (0.9f * fix / h);
                        // What pushes a hair out of her stops it, but does not throw it.
                        var push = _guidePush[o + k];
                        float far = push.Length();
                        if (far > 1e-6f)
                        {
                            push /= far;
                            float outward = Vector3.Dot(v, push), unpushed = outward - (far / h);
                            v -= push * Math.Max(0, outward - Math.Max(0, unpushed));
                        }
                        _guideSpeed[o + k] = v;
                        _guide[o + k] = _guidePred[o + k];
                    }
                    // A hair rubs against itself and those it lies among: a point does not shake by itself, but
                    // moves as the hair on both sides of it does.
                    var last = (first - firstWas) / h;
                    for (int k = 2; k < Nodes; k++)
                    {
                        var own = _guideSpeed[o + k];
                        var beside = k + 1 < Nodes ? (last + _guideSpeed[o + k + 1]) / 2 : last;
                        _guideSpeed[o + k] = Vector3.Lerp(own, beside, rub);
                        last = own;
                    }
                }
            }
        });
    }

    private Strips? _hairBehind, _hairFront;

    /// <summary>Her hair, each hair in two parts: where any of her - head, arms, chest - is nearer the
    /// camera, to be drawn before her - she then covers it - and the rest, drawn over her.</summary>
    private void LayHair()
    {
        var d = Dancer.Shared.Value!;
        var behind = _hairBehind ??= new Strips(Drawn, fibres: true);
        var before = _hairFront ??= new Strips(Drawn, fibres: true);
        int count = _hairCount;
        behind.Begin(count);
        before.Begin(count);
        int every = d.Roots.Length / Math.Max(1, count);
        Parallel.For(0, _strands.Length, part =>
        {
            var strand = _strands[part];
            for (int s = count * part / _strands.Length; s < count * (part + 1) / _strands.Length; s++)
            {
                if (LayStrand(d, strand, s, s * every))
                {
                    behind.Strand(s, strand.Screen, strand.Depth, strand.Back, strand.Width, taper: 0.75f);
                    before.Strand(s, strand.Fore, strand.Depth, strand.Front, strand.Width, taper: 0.75f);
                }
                else
                {
                    // Out of sight: none of it left from the last picture.
                    behind.Strand(s, ReadOnlySpan<SKPoint>.Empty, ReadOnlySpan<float>.Empty, (SKColor[]?)null, 0);
                    before.Strand(s, ReadOnlySpan<SKPoint>.Empty, ReadOnlySpan<float>.Empty, (SKColor[]?)null, 0);
                }
            }
        });
    }

    /// <summary>So many numbers for a hair that any computer's vectors go evenly into them.</summary>
    private const int Whole = 32;

    private readonly HairStrand[] _strands = [.. Enumerable.Range(0, 16).Select(_ => new HairStrand())];

    /// <summary>One hair as it is laid: its points side by side, to be worked out many at a time. Those with a point
    /// more at each end, the same as the end one, begin at 1.</summary>
    private sealed class HairStrand
    {
        public readonly Vector3[] Node = new Vector3[Nodes];
        public readonly float[] X = new float[Whole + 2], Y = new float[Whole + 2], Z = new float[Whole + 2];
        public readonly float[] ScreenX = new float[Whole + 2], ScreenY = new float[Whole + 2], Depth = new float[Whole];
        public readonly float[] Skin = new float[Whole], AcrossX = new float[Whole], AcrossY = new float[Whole];
        public readonly int[] Place = new int[Whole], One = new int[Whole], Other = new int[Whole], Beside = new int[Whole];
        public readonly bool[] Over = new bool[Whole], Hidden = new bool[Whole], Covered = new bool[Whole], Shown = new bool[Whole];
        public readonly float[] Grey = new float[Whole], Blue = new float[Whole], Alpha = new float[Whole];
        public readonly SKPoint[] Screen = new SKPoint[Drawn], Fore = new SKPoint[Drawn];
        public readonly SKColor[] Back = new SKColor[Drawn], Front = new SKColor[Drawn];
        public float Width;
    }

    /// <summary>One hair, grown from root <paramref name="r"/>, worked out: false if none of it is in sight.</summary>
    private bool LayStrand(Dancer d, HairStrand hair, int s, int r)
    {
        float own = Hash01((r * 7) + 1), own2 = Hash01((r * 13) + 5);
        // A few strays fly loose of their lock; the rest gather into locks toward the ends.
        bool stray = own < 0.04f;
        float gather = stray ? 0.1f : 0.8f;
        var root = Vector3.Transform(d.Roots[r], _skin[Head]);
        var (waveSin, waveCos) = MathF.SinCos(own * 6.28f);
        int g0 = d.GuideOf[r * 3] * Nodes, g1 = d.GuideOf[(r * 3) + 1] * Nodes, g2 = d.GuideOf[(r * 3) + 2] * Nodes;
        float w0 = d.GuideWeight[r * 3], w1 = d.GuideWeight[(r * 3) + 1], w2 = d.GuideWeight[(r * 3) + 2];
        var frizz = d.Frizz[r] * (stray ? 4 : 1);
        var wave = frizz.LengthSquared() > 1e-10f ? Vector3.Normalize(frizz) : Vector3.UnitX;
        var node = hair.Node;
        for (int k = 0; k < Nodes; k++)
        {
            float t = (float)k / (Nodes - 1);
            var a = _guide[g0 + k] - _guide[g0];
            var off = (a * w0) + ((_guide[g1 + k] - _guide[g1]) * w1) + ((_guide[g2 + k] - _guide[g2]) * w2);
            off = Vector3.Lerp(off, a, gather * Gathered[k]);
            // A soft wave along it, each strand its own.
            node[k] = root + off + (frizz * t * t) + (wave * (0.004f * t * ((Waves[k].Sin * waveCos) + (Waves[k].Cos * waveSin))));
        }
        // One smooth curve through those points, as a hair is, not pieces meeting at corners: a point more
        // halfway along each piece.
        var (x, y, z) = (hair.X, hair.Y, hair.Z);
        for (int k = 0; k < Nodes; k++)
        {
            (x[1 + (2 * k)], y[1 + (2 * k)], z[1 + (2 * k)]) = (node[k].X, node[k].Y, node[k].Z);
            if (k == Nodes - 1)
                break;
            var half = ((9 * (node[k] + node[k + 1])) - node[Math.Max(0, k - 1)] - node[Math.Min(Nodes - 1, k + 2)]) / 16;
            (x[2 + (2 * k)], y[2 + (2 * k)], z[2 + (2 * k)]) = (half.X, half.Y, half.Z);
        }
        OverHead(hair, 1.04f + (0.03f * own2), SideOfFace(root));
        (x[0], y[0], z[0]) = (x[1], y[1], z[1]);
        (x[Drawn + 1], y[Drawn + 1], z[Drawn + 1]) = (x[Drawn], y[Drawn], z[Drawn]);
        var (screenX, screenY, depth) = (hair.ScreenX, hair.ScreenY, hair.Depth);
        (screenX[0], screenY[0]) = (screenX[1], screenY[1]);
        (screenX[Drawn + 1], screenY[Drawn + 1]) = (screenX[Drawn], screenY[Drawn]);
        if (depth[0] <= 0)
            return false;
        // A lock some millimetres across, so wider on the screen the nearer it is; thinning to the tip.
        hair.Width = Math.Clamp(0.0042f * _focal / depth[0], 0.9f, 8f) * (stray ? 0.45f : 1);
        if (!Hidden(hair))
            return false;

        var screen = hair.Screen;
        for (int k = 0; k < Drawn; k++)
            screen[k] = new SKPoint(screenX[k + 1], screenY[k + 1]);
        // Where a hair lying on her goes in behind her - from her chest in under her arm - its
        // front part ends right there, not at its next point, on the arm.
        var (fore, hidden, over, shown) = (hair.Fore, hair.Hidden, hair.Over, hair.Shown);
        screen.CopyTo(fore, 0);
        for (int k = 0; k < Drawn; k++)
        {
            if (!hidden[k])
                continue;
            bool entering = k > 0 && !hidden[k - 1] && over[k - 1], leaving = k + 1 < Drawn && !hidden[k + 1] && over[k + 1];
            if (entering == leaving)
                continue;
            int near = entering ? k - 1 : k + 1;
            float seen = 0, gone = 1;
            for (int cut = 0; cut < 4; cut++)
            {
                float f = (seen + gone) / 2;
                var at = new SKPoint(float.Lerp(screen[near].X, screen[k].X, f), float.Lerp(screen[near].Y, screen[k].Y, f));
                if (SkinAt(at) < float.Lerp(depth[near], depth[k], f) - Slack[k])
                    gone = f;
                else
                    seen = f;
            }
            fore[k] = new SKPoint(float.Lerp(screen[near].X, screen[k].X, seen), float.Lerp(screen[near].Y, screen[k].Y, seen));
        }

        LightHair(hair, 0.8f + (0.4f * own2));
        for (int k = 0; k < Drawn; k++)
        {
            if (!shown[k] && (k == 0 || !shown[k - 1]))
            {
                hair.Back[k] = hair.Front[k] = SKColors.Transparent;
                continue;
            }
            // Behind her where she hides it, and next to such a point: so the hair fades from
            // one part to the other outside her, not over her. Lying on her it stays in front
            // up to where she hides it.
            bool far = hidden[k] || hidden[Math.Max(0, k - 1)] || hidden[Math.Min(Drawn - 1, k + 1)];
            var colour = Rgb(hair.Grey[k], hair.Grey[k], hair.Blue[k], hair.Alpha[k]);
            hair.Back[k] = far ? colour : SKColors.Transparent;
            hair.Front[k] = hidden[k] || (far && !over[k]) ? SKColors.Transparent : colour;
        }
        return true;
    }

    /// <summary>A hair laid over her head, not into it, and beside her face; and where its points are on the screen.
    /// Its root stays where it is.</summary>
    /// <param name="layer">How far out from her head it lies, as a share of the head's size.</param>
    /// <param name="side">The side of her face it grows on, -1 or 1.</param>
    private void OverHead(HairStrand hair, float layer, float side)
    {
        var (zero, one) = (Vector<float>.Zero, Vector<float>.One);
        var (centre, back, radii, _) = _colliders[0];
        var turned = Quaternion.Conjugate(back);
        radii *= layer;
        var headX = Directions.All(Vector3.Transform(Vector3.UnitX, turned) / radii.X);
        var headY = Directions.All(Vector3.Transform(Vector3.UnitY, turned) / radii.Y);
        var headZ = Directions.All(Vector3.Transform(Vector3.UnitZ, turned) / radii.Z);
        var middle = Directions.All(centre);
        var (faceX, faceY, faceZ) = (Directions.All(_faceX), Directions.All(_faceY), Directions.All(_faceZ));
        var face = Directions.All(_faceFrom);
        var (eye, forward, right, up) = (Directions.All(_eye), Directions.All(_forward), Directions.All(_right), Directions.All(_up));
        for (int k = 0; k < Drawn; k += Vector<float>.Count)
        {
            var p = Directions.From(hair.X, hair.Y, hair.Z, k + 1);
            var moves = new Vector<float>(NotRoot, k);
            // Out of her head, straight away from its middle.
            var from = p - middle;
            var (lx, ly, lz) = (from.Dot(headX), from.Dot(headY), from.Dot(headZ));
            var deep = Vector.SquareRoot((lx * lx) + (ly * ly) + (lz * lz));
            var within = Vector.BitwiseAnd(Vector.LessThan(deep, one), Vector.GreaterThan(deep, new Vector<float>(1e-5f)));
            p += from * (Vector.ConditionalSelect(within, (one / Vector.Max(deep, new Vector<float>(1e-5f))) - one, zero) * moves);
            // Beside her face: see BesideFace.
            from = p - face;
            var (qx, qy, qz) = (from.Dot(faceX), from.Dot(faceY), from.Dot(faceZ));
            var edge = new Vector<float>(0.072f) + (Between(-qz / new Vector<float>(0.15f)) * 0.02f);
            var before = Vector.BitwiseAnd(
                Vector.BitwiseAnd(Vector.LessThanOrEqual(qy, new Vector<float>(0.01f)), Vector.LessThan(Vector.Abs(qx), edge)),
                Vector.BitwiseAnd(Vector.GreaterThanOrEqual(qz, new Vector<float>(-0.2f)), Vector.LessThanOrEqual(qz, new Vector<float>(0.07f))));
            var share = Between((new Vector<float>(0.01f) - qy) / new Vector<float>(0.03f)) * Between((new Vector<float>(0.07f) - qz) / new Vector<float>(0.03f));
            share = Vector.ConditionalSelect(before, share, zero) * moves;
            p += faceX * (((edge * side) - qx) * share);
            p += faceY * (Vector.Max(zero, new Vector<float>(-0.03f) - qy) * share);
            p.To(hair.X, hair.Y, hair.Z, k + 1);
            // On the screen: see Project.
            from = p - eye;
            var away = from.Dot(forward);
            var ahead = Vector.GreaterThanOrEqual(away, new Vector<float>(Close));
            var scale = Vector.ConditionalSelect(ahead, new Vector<float>(_focal) / Vector.Max(away, new Vector<float>(Close)), zero);
            (new Vector<float>(_cx) + (from.Dot(right) * scale)).CopyTo(hair.ScreenX, k + 1);
            (new Vector<float>(_cy) - (from.Dot(up) * scale)).CopyTo(hair.ScreenY, k + 1);
            Vector.ConditionalSelect(ahead, away, -one).CopyTo(hair.Depth, k);
        }

        static Vector<float> Between(Vector<float> share) => Vector.Min(Vector<float>.One, Vector.Max(Vector<float>.Zero, share));
    }

    private static readonly float[] NotRoot = [.. Enumerable.Range(0, Whole).Select(k => k == 0 ? 0f : 1f)];

    /// <summary>Which of a hair's points she hides, and which pieces of it can be seen: not those beside the
    /// picture, nor those all behind her. False if none can.</summary>
    private bool Hidden(HairStrand hair)
    {
        var (x, y, depth, skin) = (hair.ScreenX, hair.ScreenY, hair.Depth, hair.Skin);
        float width = hair.Width;
        var map = _skinDepth;
        for (int k = 0; k < Drawn; k += Vector<float>.Count)
            PlacesOf(new Vector<float>(x, k + 1), new Vector<float>(y, k + 1)).CopyTo(hair.Place, k);
        for (int k = 0; k < Drawn; k++)
            skin[k] = map[hair.Place[k]];
        var (left, right, bottom) = (new Vector<float>(-width), new Vector<float>(_width + width), new Vector<float>(_height + width));
        for (int k = 0; k < Drawn; k += Vector<float>.Count)
        {
            // Beside her, but the lock's edge may reach in over her; behind her, all its width may be.
            var wide = Vector.ConditionalSelect(Vector.Equals(new Vector<float>(skin, k), new Vector<float>(float.MaxValue)), new Vector<float>(0.6f * width), new Vector<float>(width));
            var (hereX, hereY, nextX, nextY) = (new Vector<float>(x, k + 1), new Vector<float>(y, k + 1), new Vector<float>(x, k + 2), new Vector<float>(y, k + 2));
            var (dx, dy) = (nextX - new Vector<float>(x, k), nextY - new Vector<float>(y, k));
            wide /= Vector.Max(new Vector<float>(1e-3f), Vector.SquareRoot((dx * dx) + (dy * dy)));
            PlacesOf(hereX - (dy * wide), hereY + (dx * wide)).CopyTo(hair.One, k);
            PlacesOf(hereX + (dy * wide), hereY - (dx * wide)).CopyTo(hair.Other, k);
            Vector.BitwiseOr(
                Vector.BitwiseOr(Vector.LessThan(Vector.Max(hereX, nextX), left), Vector.GreaterThan(Vector.Min(hereX, nextX), right)),
                Vector.BitwiseOr(Vector.LessThan(Vector.Max(hereY, nextY), left), Vector.GreaterThan(Vector.Min(hereY, nextY), bottom))).CopyTo(hair.Beside, k);
        }
        var (over, hidden, covered, shown) = (hair.Over, hair.Hidden, hair.Covered, hair.Shown);
        for (int k = 0; k < Drawn; k++)
        {
            float deep = depth[k] - Slack[k];
            over[k] = skin[k] != float.MaxValue;
            hidden[k] = skin[k] < deep;
            covered[k] = false;
            if (over[k] && !hidden[k])
                continue;
            bool one = map[hair.One[k]] < deep, other = map[hair.Other[k]] < deep;
            if (over[k])
                covered[k] = one && other;
            else
                hidden[k] = one || other;
        }
        bool some = false;
        for (int k = 0; k < Drawn - 1; k++)
        {
            shown[k] = hair.Beside[k] == 0
                       && !(covered[k] && covered[k + 1] && SkinAt(new SKPoint((x[k + 1] + x[k + 2]) / 2, (y[k + 1] + y[k + 2]) / 2)) < Math.Min(depth[k], depth[k + 1]) - Slack[k]);
            some |= shown[k];
        }
        shown[Drawn - 1] = false;
        return some;
    }

    /// <summary>Where in the map of her skin places on the screen are; its last place, where nothing of her is, for
    /// those beside the picture.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Vector<int> PlacesOf(Vector<float> x, Vector<float> y)
    {
        x *= _mapScale;
        y *= _mapScale;
        var on = Vector.BitwiseAnd(
            Vector.BitwiseAnd(Vector.GreaterThanOrEqual(x, Vector<float>.Zero), Vector.LessThan(x, new Vector<float>(_mapWidth))),
            Vector.BitwiseAnd(Vector.GreaterThanOrEqual(y, Vector<float>.Zero), Vector.LessThan(y, new Vector<float>(_mapHeight))));
        return Vector.ConditionalSelect(on, (Vector.ConvertToInt32(y) * _mapWidth) + Vector.ConvertToInt32(x), new Vector<int>(_mapWidth * _mapHeight));
    }

    /// <summary>A hair's light and how solid it is at each of its points.</summary>
    private void LightHair(HairStrand hair, float shade)
    {
        var (zero, one) = (Vector<float>.Zero, Vector<float>.One);
        // Black, a shade lighter on black than on grey so it still shows; a white sheen, and the halo
        // shining through.
        float dark = shade * (0.8f + (0.5f * (1 - _paper)));
        var (eye, lit, head) = (Directions.All(_eye), Directions.All(_keyLight), Directions.All(_colliders[0].Centre));
        float perHalo = 1 / Math.Max(1, _halo.Z);
        for (int k = 0; k < Drawn; k += Vector<float>.Count)
        {
            var p = Directions.From(hair.X, hair.Y, hair.Z, k + 1);
            var tangent = (Directions.From(hair.X, hair.Y, hair.Z, k + 2) - Directions.From(hair.X, hair.Y, hair.Z, k)).One();
            var view = (eye - p).One();
            var normal = (p - head).One();
            var half = (lit + view).One();
            // Kajiya-Kay with two shifted highlights: a white one toward the root and a broader,
            // dimmer one toward the tip (light gone through the hair and back), as real hair shows -
            // black hair little of the second, the hair taking up the light that goes into it.
            var along = tangent.Dot(lit);
            var diffuse = Vector.SquareRoot(Vector.Max(zero, one - (along * along)));
            var first = (tangent - (normal * new Vector<float>(0.08f))).One().Dot(half);
            var second = (tangent + (normal * new Vector<float>(0.12f))).One().Dot(half);
            var spec = (Power100(Vector.Max(zero, one - (first * first))) * 1.3f) + (Power12(Vector.Max(zero, one - (second * second))) * 0.08f);
            // Shadowed inside the mass and on the side away from the light; darker at the roots.
            var toLight = Vector.Min(one, Vector.Max(zero, (normal.Dot(lit) * 0.5f) + new Vector<float>(0.5f)));
            var occlusion = (new Vector<float>(0.35f) + (toLight * 0.65f)) * new Vector<float>(RootShadow, k);
            // The halo behind her shines through the thin hair against it, most at the ends:
            // black hair little, and only at its outline.
            var through = zero;
            if (_halo.Z > 0)
            {
                var ax = (new Vector<float>(hair.ScreenX, k + 1) - new Vector<float>(_halo.X)) * perHalo;
                var ay = (new Vector<float>(hair.ScreenY, k + 1) - new Vector<float>(_halo.Y)) * perHalo;
                var edge = one - Vector.Abs(normal.Dot(view));
                edge *= edge;
                through = Falling(((ax * ax) + (ay * ay)) * 2.4f) * edge * edge * new Vector<float>(Thinning, k) * (one - (Vector.Abs(tangent.Dot(view)) * 0.5f));
            }
            var tone = (new Vector<float>(0.4f) + (diffuse * 0.6f)) * occlusion * dark;
            var white = (spec * occlusion) + (through * 0.35f);
            ((tone * 0.055f) + white).CopyTo(hair.Grey, k);
            ((tone * 0.06f) + white).CopyTo(hair.Blue, k);
            Vector.Min(one, new Vector<float>(Thickness, k) * (one + (spec * 0.4f) + (through * 0.3f)) * 0.9f).CopyTo(hair.Alpha, k);
        }
    }

    /// <summary>Along a hair: darker at the roots; thinner to the ends, where light comes through; and how thick it is -
    /// thick at the roots, where all of it grows, so that her scalp shows only through the first centimetre
    /// or so, and thinning to the ends.</summary>
    private static readonly float[] RootShadow = Along(t => 0.45f + (0.55f * Math.Min(1, t * 4))),
        Thinning = Along(t => 0.15f + (0.85f * t * t)),
        Thickness = Along(t => Math.Min(1, 0.55f + (t * 25)) * (1 - (0.5f * t * t * t * t)));

    private static float[] Along(Func<float, float> value) => [.. Enumerable.Range(0, Whole).Select(k => value(Math.Min(1, (float)k / (Drawn - 1))))];

    /// <summary>As many directions, or places, as the computer works out at once.</summary>
    private readonly struct Directions(Vector<float> x, Vector<float> y, Vector<float> z)
    {
        private readonly Vector<float> _x = x, _y = y, _z = z;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Directions All(Vector3 v) => new(new Vector<float>(v.X), new Vector<float>(v.Y), new Vector<float>(v.Z));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Directions From(float[] x, float[] y, float[] z, int at) => new(new Vector<float>(x, at), new Vector<float>(y, at), new Vector<float>(z, at));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void To(float[] x, float[] y, float[] z, int at)
        {
            _x.CopyTo(x, at);
            _y.CopyTo(y, at);
            _z.CopyTo(z, at);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Directions operator +(Directions a, Directions b) => new(a._x + b._x, a._y + b._y, a._z + b._z);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Directions operator -(Directions a, Directions b) => new(a._x - b._x, a._y - b._y, a._z - b._z);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Directions operator *(Directions a, Vector<float> by) => new(a._x * by, a._y * by, a._z * by);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector<float> Dot(Directions b) => (_x * b._x) + (_y * b._y) + (_z * b._z);

        /// <summary>Each made one long.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Directions One()
        {
            var per = Vector<float>.One / Vector.SquareRoot(Vector.Max(new Vector<float>(1e-20f), Dot(this)));
            return new Directions(_x * per, _y * per, _z * per);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<float> Power12(Vector<float> x)
    {
        var x2 = x * x;
        var x4 = x2 * x2;
        return x4 * x4 * x4;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<float> Power100(Vector<float> x)
    {
        var x2 = x * x;
        var x4 = x2 * x2;
        var x8 = x4 * x4;
        var x16 = x8 * x8;
        var x32 = x16 * x16;
        return x32 * x32 * x32 * x4;
    }

    /// <summary>e to the power of minus <paramref name="x"/>, near enough for light.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<float> Falling(Vector<float> x)
    {
        var y = Vector.Max(Vector<float>.Zero, Vector<float>.One - (x * (1 / 256f)));
        for (int k = 0; k < 8; k++)
            y *= y;
        return y;
    }

    /// <summary>How much a hair is drawn to its lock at each point, and the wave along it.</summary>
    private static readonly float[] Gathered = [.. Enumerable.Range(0, Nodes).Select(k => MathF.Pow((float)k / (Nodes - 1), 0.8f))];
    private static readonly (float Sin, float Cos)[] Waves = [.. Enumerable.Range(0, Nodes).Select(k => MathF.SinCos(k * 0.8f))];

    /// <summary>How much nearer than each of a hair's points her skin must be to hide it, in
    /// metres: hair lying on her sinks in a little, most at its roots.</summary>
    private static readonly float[] Slack = [.. Enumerable.Range(0, Drawn).Select(k => 0.012f + (0.015f * Math.Max(0, 1 - (6f * k / (Drawn - 1)))))];

    /// <summary>Hair kept beside her face and off it: a point in front of her face, below her brow,
    /// moved out to the side - the side its hair grows on (side -1 her right, 1 her left), else the
    /// side the point is on. A hair kept to its own side does not jump across her face.</summary>
    private Vector3 BesideFace(Vector3 p, float side = 0)
    {
        var from = p - _faceFrom;
        var q = new Vector3(0, Vector3.Dot(from, _faceY), Vector3.Dot(from, _faceZ));
        if (q.Y > 0.01f || q.Z < -0.2f || q.Z > 0.07f)
            return p;
        q.X = Vector3.Dot(from, _faceX);
        // Wider down at her jaw and neck than at her temples.
        float edge = 0.072f + (0.02f * Math.Clamp(-q.Z / 0.15f, 0, 1));
        float fromFront = Math.Clamp((0.01f - q.Y) / 0.03f, 0, 1) * Math.Clamp((0.07f - q.Z) / 0.03f, 0, 1);
        if (Math.Abs(q.X) >= edge)
            return p;
        float x = (side != 0 ? side : q.X >= 0 ? 1 : -1) * edge;
        q.X += (x - q.X) * fromFront;
        // And back, behind the line of her eyes.
        if (q.Y < -0.03f)
            q.Y += (-0.03f - q.Y) * fromFront;
        return _faceFrom + (_faceX * q.X) + (_faceY * q.Y) + (_faceZ * q.Z);
    }

    private Vector3 _faceFrom;
    private Vector3 _faceX = Vector3.UnitX, _faceY = Vector3.UnitY, _faceZ = Vector3.UnitZ;

    /// <summary>The side of her face a point is on: -1 her right, 1 her left.</summary>
    private float SideOfFace(Vector3 p) => Vector3.Dot(p - _faceFrom, _faceX) >= 0 ? 1 : -1;

    private static Vector3 CatmullRom(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float f)
    {
        float f2 = f * f, f3 = f2 * f;
        return 0.5f * ((2 * b) + ((c - a) * f) + (((2 * a) - (5 * b) + (4 * c) - d) * f2) + (((3 * b) - a - (3 * c) + d) * f3));
    }

    // ---------------------------------------------------------------------------------------------
    // Cubes breaking off her, and streaks running down.

    private sealed class Cube
    {
        public Vector3 At, Speed, Axis;
        public float Angle, Spin, Size, Age, Life;
        public bool Floating;
    }

    private readonly List<Cube> _cubes = [];
    private readonly List<(Vector3 Top, float Length, float Age, float Life)> _drips = [];
    private float _cubeDebt, _dripDebt;

    private void Cubes(Dancer d, float dt, bool beat, Look look)
    {
        // A few always floating about, far and near.
        while (_cubes.Count(c => c.Floating) < 70)
        {
            float r = Random(0.5f, 3f), a = Random(0, MathF.Tau);
            _cubes.Add(new Cube
            {
                At = new Vector3(MathF.Cos(a) * r, (MathF.Sin(a) * r) + 0.5f, Random(0, 2.4f)),
                Speed = new Vector3(Random(-0.03f, 0.03f), Random(-0.03f, 0.03f), Random(-0.02f, 0.03f)),
                Axis = Vector3.Normalize(new Vector3(Random(-1, 1), Random(-1, 1), Random(-1, 1))),
                Angle = Random(0, 6),
                Spin = Random(-1, 1),
                Size = Random(0.012f, 0.035f),
                Life = Random(8, 20),
                Floating = true,
            });
        }
        // Breaking off her on the beats, more with the bass; a trickle when the music is busy.
        _cubeDebt += dt * 25 * _energySlow * _energySlow;
        if (beat)
            _cubeDebt += 10 + (40 * look.Bass);
        var points = _world;
        while (_cubeDebt >= 1 && points.Length > 0)
        {
            _cubeDebt -= 1;
            if (_cubes.Count > 700)
                continue;
            int i = _random.Next(points.Length);
            var normal = Vector3.Normalize(points[i] - (_at[Chest] + new Vector3(0, 0, -0.1f)));
            _cubes.Add(new Cube
            {
                At = points[i],
                Speed = (normal * Random(0.1f, 0.5f)) + (_windWorld * Random(0.1f, 0.35f)) + new Vector3(0, 0, Random(-0.1f, 0.25f)),
                Axis = Vector3.Normalize(new Vector3(Random(-1, 1), Random(-1, 1), Random(-1, 1))),
                Angle = Random(0, 6),
                Spin = Random(-4, 4),
                Size = Random(0.004f, 0.02f),
                Life = Random(1.2f, 3.5f),
            });
        }
        for (int i = _cubes.Count - 1; i >= 0; i--)
        {
            var c = _cubes[i];
            c.Age += dt;
            if (c.Age > c.Life)
            {
                _cubes.RemoveAt(i);
                continue;
            }
            if (!c.Floating)
            {
                c.Speed += ((_windWorld * 0.25f) - (c.Speed * 0.6f) + new Vector3(0, 0, -0.25f)) * dt;
                c.Spin *= MathF.Exp(-dt * 0.5f);
            }
            c.At += c.Speed * dt;
            c.Angle += c.Spin * dt;
        }

        // Streaks: a line running down from her, then fading.
        _dripDebt += dt * (0.8f + (3 * _energySlow));
        if (beat)
            _dripDebt += 1 + (3 * look.Bass);
        while (_dripDebt >= 1 && points.Length > 0)
        {
            _dripDebt -= 1;
            if (_drips.Count < 50)
            {
                var top = points[_random.Next(points.Length)];
                _drips.Add((top, top.Z * Random(0.3f, 1f), 0, Random(1.8f, 3.5f)));
            }
        }
        for (int i = _drips.Count - 1; i >= 0; i--)
        {
            var dr = _drips[i];
            dr.Age += dt;
            if (dr.Age > dr.Life)
                _drips.RemoveAt(i);
            else
                _drips[i] = dr;
        }
    }

    private readonly Tris _cubeTris = new(3);

    private static readonly Vector3[] CubeCorners =
    [
        new(-1, -1, -1), new(1, -1, -1), new(1, 1, -1), new(-1, 1, -1),
        new(-1, -1, 1), new(1, -1, 1), new(1, 1, 1), new(-1, 1, 1),
    ];

    private static readonly (int A, int B, int C, int D, Vector3 Normal)[] CubeFaces =
    [
        (0, 1, 2, 3, new(0, 0, -1)), (4, 7, 6, 5, new(0, 0, 1)), (0, 4, 5, 1, new(0, -1, 0)),
        (2, 6, 7, 3, new(0, 1, 0)), (1, 5, 6, 2, new(1, 0, 0)), (0, 3, 7, 4, new(-1, 0, 0)),
    ];

    private void DrawCubes(SKCanvas canvas, bool behind)
    {
        var tris = _cubeTris;
        tris.Clear();
        float middle = Vector3.Dot(_at[Chest] - _eye, _forward);
        var glow = Vector3.Normalize(_forward + (0.3f * _up));
        Span<SKPoint> corners = stackalloc SKPoint[8];
        // The farthest first.
        var list = _cubes.Where(c => Vector3.Dot(c.At - _eye, _forward) > middle == behind)
                         .OrderByDescending(c => Vector3.Dot(c.At - _eye, _forward));
        foreach (var c in list)
        {
            float fade = Math.Min(1, Math.Min(c.Age * 4, (c.Life - c.Age) * 1.5f));
            float size = c.Size * (c.Floating ? 1 : 0.4f + (0.6f * (1 - (c.Age / c.Life))));
            var turn = Quaternion.CreateFromAxisAngle(c.Axis, c.Angle);
            bool ok = true;
            for (int k = 0; k < 8 && ok; k++)
            {
                ok = Project(c.At + Vector3.Transform(CubeCorners[k] * size, turn), out float cx, out float cy, out float depth, out _) && depth > Close;
                corners[k] = new SKPoint(cx, cy);
            }
            if (!ok)
                continue;
            foreach (var (a, b, cc, dd, normal) in CubeFaces)
            {
                var n = Vector3.Transform(normal, turn);
                if (Vector3.Dot(n, _eye - c.At) <= 0)
                    continue;
                float lit = 0.05f + (0.22f * Math.Max(0, Vector3.Dot(n, _keyLight))) + (0.5f * MathF.Pow(Math.Max(0, Vector3.Dot(n, glow) + 0.2f), 3));
                var colour = Grey(lit, fade);
                tris.Solid(corners[a], corners[b], corners[cc], colour);
                tris.Solid(corners[a], corners[cc], corners[dd], colour);
            }
        }
        using var paint = new SKPaint { IsAntialias = true };
        tris.Draw(canvas, paint, texs: false);
    }

    private void DrawDrips(SKCanvas canvas)
    {
        if (_drips.Count == 0)
            return;
        float tone = _paper > 0.5f ? 0.05f : 0.7f;
        using var paint = new SKPaint { IsAntialias = true, StrokeWidth = 1 };
        foreach (var (top, length, age, life) in _drips)
        {
            float grown = length * Math.Min(1, age / (life * 0.4f));
            float a = 0.4f * Math.Min(1, (life - age) * 1.2f);
            if (!Project(top, out float x, out float y, out _, out _) || !Project(top - new Vector3(0, 0, grown), out float x2, out float y2, out _, out _))
                continue;
            paint.Shader = SKShader.CreateLinearGradient(new SKPoint(x, y), new SKPoint(x2, y2), [Grey(tone, a), Grey(tone, 0)], SKShaderTileMode.Clamp);
            canvas.DrawLine(x, y, x2, y2, paint);
            paint.Shader.Dispose();
        }
        paint.Shader = null;
    }

    // ---------------------------------------------------------------------------------------------
    // Glitches: bands of the picture thrown sideways for a moment.

    private sealed record Band(float Y, float H, float Dx, bool Ghost, bool Invert, bool Bar, float BarX, float BarW, float TickX,
        float Phase, float Rate, float Drift, int Slices);

    /// <summary>A glitch eases in over <see cref="Rise"/> seconds and out over <see cref="Fall"/>;
    /// while it is on, its bands slide, drift up or down and tear into slices.</summary>
    private sealed class Glitch
    {
        public double Start, Until;
        public float Rise, Fall;
        public Band[] Bands = [];

        public float Strength(double t)
        {
            float a = Math.Clamp((float)((t - Start) / Rise), 0, 1), b = Math.Clamp((float)((Until - t) / Fall), 0, 1);
            a = a * a * (3 - (2 * a));
            b = b * b * (3 - (2 * b));
            return a * b;
        }
    }

    private readonly List<Glitch> _glitches = [];

    private static float Hash01(int n)
    {
        uint h = (uint)n * 0x9E3779B1u;
        h ^= h >> 15;
        h *= 0x85EBCA77u;
        h ^= h >> 13;
        return (h & 0xFFFF) / 65535f;
    }

    private double _clock;

    private void Glitches(double t, float dt, bool beat, Look look)
    {
        _clock = t;
        _glitches.RemoveAll(g => g.Until <= t);
        bool start = (beat && look.Bass > 0.5f && _random.NextDouble() < 0.25 + (0.45 * _energySlow))
                     || _random.NextDouble() < dt * (0.08 + (0.5 * _energySlow));
        if (!start || _glitches.Count > 1)
            return;
        int bands = _random.Next(2, 6);
        var list = new Band[bands];
        for (int i = 0; i < bands; i++)
        {
            float h = Random(0.012f, 0.12f);
            list[i] = new Band(Random(0, 1 - h), h, Random(-0.09f, 0.09f), _random.NextDouble() < 0.3, _random.NextDouble() < 0.08,
                _random.NextDouble() < 0.25, Random(-0.05f, 0.6f), Random(0.1f, 0.5f), Random(0, 0.8f),
                Random(0, MathF.Tau), Random(1.5f, 6f), Random(-0.05f, 0.05f), _random.Next(1, 4));
        }
        float rise = Random(0.12f, 0.45f), fall = Random(0.2f, 0.7f);
        _glitches.Add(new Glitch { Start = t, Until = t + rise + fall + Random(0.1f, 1.2f), Rise = rise, Fall = fall, Bands = list });
    }

    // ---------------------------------------------------------------------------------------------
    // Triangles to draw, gathered in arrays kept from picture to picture.

    private sealed class Tris(int capacity)
    {
        public SKPoint[] P = new SKPoint[Round(capacity)], T = new SKPoint[Round(capacity)];
        public SKColor[] C = new SKColor[Round(capacity)];
        public int Count, Used;

        private static int Round(int n) => Math.Max(3, (n + 2) / 3 * 3);

        public void Clear() => Count = 0;

        public void Reserve(int more)
        {
            if (Count + more <= P.Length)
                return;
            int size = Round(Math.Max(Count + more, P.Length * 3 / 2));
            Array.Resize(ref P, size);
            Array.Resize(ref T, size);
            Array.Resize(ref C, size);
        }

        public void Body(float x, float y, float field, float shade, bool lines)
        {
            int i = Count++;
            P[i] = new SKPoint(x, y);
            if (lines)
                T[i] = new SKPoint(field, shade);
            else
                C[i] = Grey(shade);
        }

        public void Solid(SKPoint a, SKPoint b, SKPoint c, SKColor colour)
        {
            Reserve(3);
            P[Count] = a;
            C[Count++] = colour;
            P[Count] = b;
            C[Count++] = colour;
            P[Count] = c;
            C[Count++] = colour;
        }

        /// <summary>A square of the glow sprite about (x, y).</summary>
        public void Quad(float x, float y, float r, SKColor colour)
        {
            Reserve(6);
            SKPoint a = new(x - r, y - r), b = new(x + r, y - r), c = new(x + r, y + r), d = new(x - r, y + r);
            SKPoint ta = new(0, 0), tb = new(64, 0), tc = new(64, 64), td = new(0, 64);
            Put(a, ta, colour);
            Put(b, tb, colour);
            Put(c, tc, colour);
            Put(a, ta, colour);
            Put(c, tc, colour);
            Put(d, td, colour);
        }

        /// <summary>A square about (x, y), turned by <paramref name="turn"/>, of picture <paramref name="number"/> of a row
        /// of them, each 64 pixels.</summary>
        public void Quad(float x, float y, float r, SKColor colour, int number, float turn)
        {
            Reserve(6);
            var (sin, cos) = MathF.SinCos(turn);
            (sin, cos) = (sin * r, cos * r);
            SKPoint a = new(x - cos + sin, y - sin - cos), b = new(x + cos + sin, y + sin - cos), c = new(x + cos - sin, y + sin + cos), d = new(x - cos - sin, y - sin + cos);
            float u = number * 64;
            SKPoint ta = new(u, 0), tb = new(u + 64, 0), tc = new(u + 64, 64), td = new(u, 64);
            Put(a, ta, colour);
            Put(b, tb, colour);
            Put(c, tc, colour);
            Put(a, ta, colour);
            Put(c, tc, colour);
            Put(d, td, colour);
        }

        private void Put(SKPoint p, SKPoint t, SKColor c)
        {
            P[Count] = p;
            T[Count] = t;
            C[Count++] = c;
        }

        public void Draw(SKCanvas canvas, SKPaint paint, bool colours = true, bool texs = true)
        {
            if (Count == 0)
                return;
            // What is left from a busier picture: nothing, as triangles of no size.
            for (int i = Count; i < Used; i++)
            {
                P[i] = default;
                T[i] = default;
                C[i] = default;
            }
            Used = Count;
            using var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, P, texs ? T : null, colours ? C : null);
            canvas.DrawVertices(vertices, SKBlendMode.Modulate, paint);
        }
    }

    /// <summary>Fine lines - hairs, threads - drawn as strips a pixel or so wide, soft at their sides. Only the
    /// pieces of them that are seen are given to Skia, which works through every point it is given.</summary>
    private sealed class Strips
    {
        private readonly int _nodes;
        private int _strands;

        // The strips' two sides at each node, and the colour there.
        private SKPoint[] _sides = [];
        private SKColor[] _colours = [];

        // What is drawn: strips after one another, each begun and ended with a point given twice, so that
        // nothing shows between them.
        private const int Batch = 8192;
        private readonly List<(SKPoint[] P, SKPoint[] T, SKColor[] C)> _batches = [];
        private readonly bool _fibres;
        private static readonly Lazy<SKImage> Profile = new(MakeProfile);
        private static readonly Lazy<SKImage> Fibres = new(MakeFibres);
        private const int FibreLength = 128, FibreWidth = 16, FibreKinds = 4;

        /// <param name="fibres">Each strip a lock of hair: a dozen fine fibres side by side, ending
        /// at different lengths; otherwise one soft line.</param>
        public Strips(int nodes, bool fibres = false)
        {
            _nodes = nodes;
            _fibres = fibres;
            _places = new SKPoint[(fibres ? FibreKinds : 1) * nodes * 2];
            for (int v = 0; v < _places.Length; v++)
            {
                float along = (float)(v / 2 % nodes) / (nodes - 1);
                int kind = v / (nodes * 2);
                _places[v] = fibres
                    ? new SKPoint(0.5f + (along * (FibreLength - 1)), (kind * FibreWidth) + ((v & 1) == 0 ? 0.5f : FibreWidth - 0.5f))
                    : new SKPoint(0.5f + (3f * along), (v & 1) == 0 ? 0 : 32);
            }
        }

        /// <summary>Where in the picture of a line, or of each kind of lock, its nodes' two sides are.</summary>
        private readonly SKPoint[] _places;

        private static SKImage MakeProfile()
        {
            const int size = 32;
            var pixels = new byte[4 * size * 4];
            for (int y = 0; y < size; y++)
            {
                float d = ((y + 0.5f) / size * 2) - 1;
                byte v = (byte)Math.Clamp(MathF.Exp(-d * d * 3.2f) * 255 * (1 - (d * d)), 0, 255);
                for (int x = 0; x < 4; x++)
                {
                    int i = ((y * 4) + x) * 4;
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = v;
                }
            }
            return SKImage.FromPixelCopy(new SKImageInfo(4, size, SKColorType.Rgba8888, SKAlphaType.Premul), pixels);
        }

        /// <summary>Locks of hair: four kinds stacked, each fibres along x, across y, premultiplied white.</summary>
        private static SKImage MakeFibres()
        {
            int height = FibreWidth * FibreKinds;
            var light = new float[FibreLength * height];
            var random = new Random(5);
            for (int kind = 0; kind < FibreKinds; kind++)
            {
                for (int f = 0; f < 6; f++)
                {
                    float centre = 2.5f + ((float)random.NextDouble() * (FibreWidth - 5));
                    float bright = 0.45f + (0.55f * (float)random.NextDouble());
                    float end = 0.7f + (0.3f * (float)random.NextDouble());
                    float wobble = 0.3f + (0.6f * (float)random.NextDouble()), phase = (float)random.NextDouble() * 6.28f;
                    float drift = ((float)random.NextDouble() - 0.5f) * 2;
                    for (int x = 0; x < FibreLength; x++)
                    {
                        float a = (x + 0.5f) / FibreLength;
                        float length = Math.Clamp((end - a) / 0.08f, 0, 1) * Math.Clamp(a / 0.03f, 0, 1);
                        if (length <= 0)
                            continue;
                        float c = centre + (drift * a) + (wobble * MathF.Sin((a * 9) + phase));
                        for (int y = 0; y < FibreWidth; y++)
                        {
                            float dy = (y + 0.5f - c) / 0.8f;
                            float v = bright * length * MathF.Exp(-dy * dy);
                            int i = (((kind * FibreWidth) + y) * FibreLength) + x;
                            light[i] = Math.Max(light[i], v);
                        }
                    }
                }
            }
            var pixels = new byte[4 * light.Length];
            for (int i = 0; i < light.Length; i++)
                pixels[(i * 4)] = pixels[(i * 4) + 1] = pixels[(i * 4) + 2] = pixels[(i * 4) + 3] = (byte)Math.Clamp(light[i] * 255, 0, 255);
            return SKImage.FromPixelCopy(new SKImageInfo(FibreLength, height, SKColorType.Rgba8888, SKAlphaType.Premul), pixels);
        }

        public void Begin(int strands)
        {
            _strands = strands;
            if (_colours.Length < strands * _nodes)
            {
                _sides = new SKPoint[strands * _nodes * 2];
                _colours = new SKColor[strands * _nodes];
            }
        }

        public void Strand(int s, ReadOnlySpan<SKPoint> screen, ReadOnlySpan<float> depths, Func<int, SKColor> colour, float width)
        {
            Span<SKColor> colours = stackalloc SKColor[_nodes];
            for (int k = 0; k < _nodes; k++)
                colours[k] = colour(k);
            Strand(s, screen, depths, colours, width);
        }

        public void Strand(int s, ReadOnlySpan<SKPoint> screen, ReadOnlySpan<float> depths, ReadOnlySpan<SKColor> colours, float width, float taper = 0)
        {
            var c = _colours.AsSpan(s * _nodes, _nodes);
            c.Clear();
            if (screen.Length == 0)
                return;
            var p = _sides.AsSpan(s * _nodes * 2, _nodes * 2);
            float half = width / 2 * 1.6f;
            for (int k = 0; k < _nodes; k++)
            {
                if (colours[k].Alpha == 0 && (k == 0 || colours[k - 1].Alpha == 0) && (k == _nodes - 1 || colours[k + 1].Alpha == 0))
                    continue;
                var a = screen[Math.Max(0, k - 1)];
                var b = screen[Math.Min(_nodes - 1, k + 1)];
                float dx = b.X - a.X, dy = b.Y - a.Y, l = MathF.Sqrt((dx * dx) + (dy * dy));
                float f = (float)k / (_nodes - 1), across = half * (1 - (taper * f * f)) * (taper > 0 ? 0.75f + (0.25f * Math.Min(1, f * 20)) : 1);
                float nx = l > 1e-4f ? -dy / l * across : 0, ny = l > 1e-4f ? dx / l * across : 0;
                var at = screen[k];
                bool shown = depths[k] > 0 && depths[Math.Max(0, k - 1)] > 0 && depths[Math.Min(_nodes - 1, k + 1)] > 0;
                p[2 * k] = new SKPoint(at.X + nx, at.Y + ny);
                p[(2 * k) + 1] = new SKPoint(at.X - nx, at.Y - ny);
                c[k] = shown ? colours[k] : SKColors.Transparent;
            }
        }

        public void Strand(int s, ReadOnlySpan<SKPoint> screen, ReadOnlySpan<float> depths, SKColor[]? colours, float width) =>
            Strand(s, screen, depths, colours is null ? ReadOnlySpan<SKColor>.Empty : colours, width);

        public void Draw(SKCanvas canvas, SKBlendMode blend)
        {
            int batches = Gather();
            if (batches == 0)
                return;
            using var shader = (_fibres ? Fibres : Profile).Value.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = shader, BlendMode = blend, FilterQuality = _fibres ? SKFilterQuality.Medium : SKFilterQuality.Low };
            for (int b = 0; b < batches; b++)
            {
                var (p, t, c) = _batches[b];
                using var vertices = SKVertices.CreateCopy(SKVertexMode.TriangleStrip, p, t, c);
                canvas.DrawVertices(vertices, SKBlendMode.Modulate, paint);
            }
        }

        /// <summary>The pieces that are seen, one strip after another, into as many batches as it takes.</summary>
        private int Gather()
        {
            int batches = 0, used = Batch;
            SKPoint[] p = [], t = [];
            SKColor[] c = [];
            for (int s = 0; s < _strands; s++)
            {
                var colours = _colours.AsSpan(s * _nodes, _nodes);
                var sides = _sides.AsSpan(s * _nodes * 2, _nodes * 2);
                var places = _places.AsSpan(_fibres ? s % FibreKinds * _nodes * 2 : 0, _nodes * 2);
                for (int from = 0, to; from < _nodes - 1; from = to + 1)
                {
                    to = from;
                    while (to < _nodes - 1 && (colours[to].Alpha | colours[to + 1].Alpha) != 0)
                        to++;
                    if (to == from)
                        continue;
                    int points = (to - from + 1) * 2;
                    if (used + points + 2 > Batch)
                    {
                        // Nothing more in this one: the rest of it points of no size.
                        p.AsSpan(Math.Min(used, p.Length)).Clear();
                        if (_batches.Count == batches)
                            _batches.Add((new SKPoint[Batch], new SKPoint[Batch], new SKColor[Batch]));
                        (p, t, c) = _batches[batches++];
                        used = 0;
                    }
                    sides.Slice(from * 2, points).CopyTo(p.AsSpan(used + 1));
                    places.Slice(from * 2, points).CopyTo(t.AsSpan(used + 1));
                    for (int k = 0; k < points; k++)
                        c[used + 1 + k] = colours[from + (k / 2)];
                    p[used] = p[used + 1];
                    p[used + points + 1] = p[used + points];
                    used += points + 2;
                }
            }
            p.AsSpan(Math.Min(used, p.Length)).Clear();
            return batches;
        }
    }

    // The contour lines over her: fine bright rings, added to her dark colour. The coordinate's x is
    // how far along the rings, its y how strong they are there - none inside her mouth.
    // SkiaSharp 2.88's shading language: no smoothstep.
    private const string LinesSource = """
        uniform float strength;

        half4 main(float2 p) {
            float f = fract(p.x);
            float d = min(f, 1.0 - f);
            float line = clamp(1.0 - d / 0.075, 0.0, 1.0);
            float c = line * line * strength * clamp(p.y, 0.0, 1.0);
            return half4(half3(c * 0.97, c * 0.98, c), c);
        }
        """;

    // ---------------------------------------------------------------------------------------------

    /// <summary>The dancer, from the resource Face.dancer.gz (3d-objects/export-dancer.py).</summary>
    private sealed partial class Dancer
    {
        public static readonly Lazy<Dancer?> Shared = new(Load);

        /// <summary>Why the dancer could not be read, if it could not.</summary>
        public static string? Failure;

        public readonly int[] Parent = new int[Bones];
        public readonly Vector3[] Start = new Vector3[Bones], Rest = new Vector3[Bones];
        public readonly Quaternion[] FootToShin = new Quaternion[2];
        public readonly Vector3[] Heel = new Vector3[2], Toe = new Vector3[2], Eyes = new Vector3[2];
        public float EyeRadius, Winding = 1;
        public Vector3 Jaw, HeadCentre, HeadRadii;
        public Vector3[] Points = [], Normals = [];
        public byte[] BoneA = [], BoneB = [], Expression = [];
        public float[] Weight = [];
        public bool[] Expressive = [];
        public ushort[] Triangles = [];
        public int[] Cells = [];
        public Vector3[] Roots = [], RootDirs = [], Frizz = [];
        public float[] Lengths = [];
        public Vector3[] Groom = []; // each guide hair's points as combed, standing still
        public int[] Guides = [], GuideOf = [];
        public float[] GuideWeight = [];

        /// <summary>Her proportions: each bone's length and thickness against the model's. A grown
        /// dancer's long line, and tall: body and limbs a good deal longer and a little slimmer, head as it is.</summary>
        public static (float Long, float Wide) Shape(int bone) => bone switch
        {
            Head => (1, 1),
            Neck => (1f, 0.966f),
            HandL or HandR or FootL or FootR => (0.98f, 0.966f),
            ToesL or ToesR => (0.935f, 0.966f),
            _ => (1.3125f, 0.945f),
        };

        /// <summary>How tall she stands, in her new proportions: the soles of her feet to the top of her head.</summary>
        public float Tall { get; private set; }

        /// <summary>Where each bone now starts, its proportions changed.</summary>
        private readonly Vector3[] _shapedStart = new Vector3[Bones];

        /// <summary>A point of the model as bone <paramref name="bone"/> carries it, in her new
        /// proportions: along the bone stretched, across it slimmed.</summary>
        public Vector3 Map(int bone, Vector3 p)
        {
            var (along, across) = Shape(bone);
            var axis = Rest[bone];
            var rel = p - (_modelStart ?? Start)[bone];
            float a = Vector3.Dot(rel, axis);
            return _shapedStart[bone] + (axis * a * along) + ((rel - (axis * a)) * across);
        }

        private Vector3 MapNormal(int bone, Vector3 n)
        {
            var (along, across) = Shape(bone);
            var axis = Rest[bone];
            float a = Vector3.Dot(n, axis);
            return (axis * a / along) + ((n - (axis * a)) / across);
        }

        /// <summary>The foremost point of her chest on <paramref name="side"/>: the tip of that breast.</summary>
        private int BustTip(int side)
        {
            int tip = -1;
            for (int i = 0; i < Points.Length; i++)
            {
                var p = Points[i];
                if (p.X * side < 0.03f || p.X * side > 0.16f || p.Z < 1.08f || p.Z > 1.36f || BoneA[i] > Chest)
                    continue;
                if (tip < 0 || p.Y < Points[tip].Y)
                    tip = i;
            }
            return tip;
        }

        /// <summary>Her breasts made again on her chest: the model's are broad and flat, a cushion
        /// hardly standing out from it. The skin over each, and a little round it, first laid flat as
        /// her chest wall under it: her ribcage, as far forward at each height as her breastbone between
        /// them, falling back to her sides as an oval does; the skin round it held still, and its small
        /// differences from that carried in smoothly. Her chest is round, so there each faces somewhat
        /// out to its side. Then each breast stood out on it, along the way her chest faces: a long upper
        /// slope that her chest runs into without an edge, a full round lower curve ending in a fold
        /// under it, the outer side round as well, swinging out to her side; its tip turned a little
        /// more forward than her chest there, and up. Her breastbone between them flat. Her skin's
        /// normals there found again from the new shape, for the light to fall on it as it is. In the
        /// model's own measures.</summary>
        private void Breasts()
        {
            // Its base on her chest wall, from the middle of it: across, out and in, then up and down.
            const float rIn = 0.0527f, rOut = 0.0553f, rUp = 0.0765f, rDown = 0.0553f;
            // How far it stands out, and how far its tip turns back toward forward and up from the way
            // her chest faces.
            const float height = 0.0561f, forward = 0.55f, upward = 0.22f;
            // Her ribcage across: an oval falling back from her breastbone, this wide and this deep.
            const float ribWidth = 0.155f, ribDepth = 0.13f;

            // Her breastbone: how far forward at each height, a centimetre apart - the mean of the skin
            // over it, nearer counting more, then smoothed: her skin's points are farther apart than
            // that, and taken one by one would ripple.
            const float boneLow = 0.9f, boneStep = 0.01f;
            var bone = new float[61];
            for (int b = 0; b < bone.Length; b++)
            {
                float z = boneLow + (b * boneStep);
                double sum = 0, weights = 0;
                for (int i = 0; i < Points.Length; i++)
                {
                    var p = Points[i];
                    float w = (1 - (MathF.Abs(p.X) / 0.02f)) * (1 - (MathF.Abs(p.Z - z) / 0.015f));
                    if (w <= 0 || MathF.Abs(p.Z - z) >= 0.015f || Normals[i].Y > -0.5f || p.Y > -0.03f)
                        continue;
                    sum += w * p.Y;
                    weights += w;
                }
                bone[b] = weights > 0 ? (float)(sum / weights) : b > 0 ? bone[b - 1] : 0;
            }
            for (int pass = 0; pass < 4; pass++)
            {
                var last = (float[])bone.Clone();
                for (int b = 1; b < bone.Length - 1; b++)
                    bone[b] = (last[b - 1] + (2 * last[b]) + last[b + 1]) / 4;
            }
            float Bone(float z)
            {
                float f = Math.Clamp((z - boneLow) / boneStep, 0, bone.Length - 1.001f);
                int b = (int)f;
                return float.Lerp(bone[b], bone[b + 1], f - b);
            }
            float Rib(float x, float z) => Bone(z) + (ribDepth * (1 - MathF.Sqrt(1 - Math.Min(0.95f, x * x / (ribWidth * ribWidth)))));
            // The way her ribcage faces at a point: forward, out to her side and up.
            Vector3 Facing(float x, float z)
            {
                float q = Math.Min(0.95f, x * x / (ribWidth * ribWidth));
                float dx = ribDepth * x / (ribWidth * ribWidth) / MathF.Sqrt(1 - q);
                float dz = (Bone(z + 0.01f) - Bone(z - 0.01f)) / 0.02f;
                return Vector3.Normalize(new Vector3(dx, -1, dz));
            }

            var fresh = new float[Points.Length];
            for (int side = -1; side <= 1; side += 2)
            {
                int tip = BustTip(side);
                if (tip < 0)
                    continue;
                var t = Points[tip];
                float xb = t.X + (0.012f * side), zb = t.Z + 0.015f;

                // The skin laid flat: round the base, wider than it, its front only.
                var index = new Dictionary<int, int>();
                var skin = new List<int>();
                for (int i = 0; i < Points.Length; i++)
                {
                    var p = Points[i];
                    if (Trunk(i) < 0.5f || p.Y > t.Y + 0.12f || Normals[i].Y > -0.15f)
                        continue;
                    float dx = (p.X - xb) * side, dz = p.Z - zb;
                    dx /= dx >= 0 ? 0.065f : 0.07f;
                    dz /= dz >= 0 ? 0.115f : 0.085f;
                    float reach = MathF.Sqrt((dx * dx) + (dz * dz));
                    if (reach >= 1)
                        continue;
                    // Its normals found from the new shape, the model's kept toward the edge.
                    float inner = Math.Clamp((1 - reach) / 0.3f, 0, 1);
                    fresh[i] = inner * inner * (3 - (2 * inner));
                    index[i] = skin.Count;
                    skin.Add(i);
                }
                var round = new List<int>[skin.Count];
                for (int k = 0; k < skin.Count; k++)
                    round[k] = [];
                for (int c = 0; c < Triangles.Length; c += 3)
                {
                    for (int j = 0; j < 3; j++)
                    {
                        if (!index.TryGetValue(Triangles[c + j], out int k))
                            continue;
                        int a = Triangles[c + ((j + 1) % 3)], b = Triangles[c + ((j + 2) % 3)];
                        if (!round[k].Contains(a))
                            round[k].Add(a);
                        if (!round[k].Contains(b))
                            round[k].Add(b);
                    }
                }

                // The skin's differences from her ribcage all round, carried in smoothly: each point
                // the mean of those round it, again and again, so the wall meets that skin exactly.
                var off = new float[skin.Count];
                for (int pass = 0; pass < 400; pass++)
                {
                    for (int k = 0; k < skin.Count; k++)
                    {
                        float sum = 0;
                        foreach (int j in round[k])
                            sum += index.TryGetValue(j, out int kj) ? off[kj] : Points[j].Y - Rib(Points[j].X, Points[j].Z);
                        if (round[k].Count > 0)
                            off[k] = sum / round[k].Count;
                    }
                }

                // The middle of the base, on the wall, and the way across and up it there.
                var centre = new Vector3(xb, Rib(xb, zb), zb);
                var facing = Facing(xb, zb);
                var acrossDir = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, facing));
                if (acrossDir.X * side < 0)
                    acrossDir = -acrossDir;
                var upDir = Vector3.Normalize(Vector3.Cross(facing, acrossDir));
                if (upDir.Z < 0)
                    upDir = -upDir;
                var axis = Vector3.Normalize(new Vector3(facing.X * forward, facing.Y, facing.Z + upward));

                for (int k = 0; k < skin.Count; k++)
                {
                    int i = skin[k];
                    var p = Points[i];
                    var onWall = new Vector3(p.X, Rib(p.X, p.Z) + off[k], p.Z);
                    var rel = onWall - centre;
                    float u = Vector3.Dot(rel, acrossDir), v = Vector3.Dot(rel, upDir);
                    float shape = BreastProfile(u / (u >= 0 ? rOut : rIn), v / (v >= 0 ? rUp : rDown));
                    float arm = Math.Clamp((Trunk(i) - 0.5f) / 0.4f, 0, 1);
                    float h = height * shape * arm * arm * (3 - (2 * arm));
                    var way = Vector3.Normalize(Vector3.Lerp(Facing(p.X, p.Z), axis, shape));
                    Points[i] = onWall + (way * h);
                }
            }
            Renormal(fresh);
        }

        /// <summary>A breast's height over her chest wall, from 1 at its tip to 0 at the edge of its
        /// base, at <paramref name="u"/> across it (outward +) and <paramref name="v"/> up it, each
        /// measured in its base's own reach that way. Above, a long slope rising from her chest without
        /// an edge, straight in the middle and rounding over to the tip; below and at the sides, round,
        /// falling away at the edge into the fold under it; the inner side between, softer.</summary>
        private static float BreastProfile(float u, float v)
        {
            float rr = (u * u) + (v * v);
            if (rr >= 1)
                return 0;
            float r = MathF.Sqrt(rr);
            float up = r > 1e-4f ? v / r : 0, inward = r > 1e-4f ? Math.Max(0, -u / r) : 0;
            float s = 1 - r;
            float slope = s * s * (3 - (2 * s));
            float full = MathF.Pow(1 - rr, 0.5f + (0.2f * (1 - Math.Max(0, -up))));
            float a = Math.Clamp((up + 0.1f) / 0.7f, 0, 1);
            a = Math.Max(a * a * (3 - (2 * a)), 0.6f * inward);
            return float.Lerp(full, slope, a);
        }

        /// <summary>How much of point <paramref name="i"/> is her trunk's: all of it on her chest, none on
        /// her arms, and between on the skin round her shoulders that goes partly with an arm - moved by
        /// as much, so her chest's shaping fades into it, without a seam where it starts.</summary>
        private float Trunk(int i) =>
            BoneA[i] > Chest ? 0 : BoneB[i] > Chest && BoneB[i] != BoneA[i] ? 1 - Weight[i] : 1;

        /// <summary>Normals found again from the new shape, by <paramref name="fresh"/> of each point: the
        /// way the triangles round it face, smoothed a few times over the points round it - her skin's
        /// triangles are coarse, and taken alone would show as facets - and blended over the model's own
        /// by that much.</summary>
        private void Renormal(float[] fresh)
        {
            var sum = new Vector3[Points.Length];
            var near = new Dictionary<int, HashSet<int>>();
            for (int t = 0; t < Triangles.Length; t += 3)
            {
                int a = Triangles[t], b = Triangles[t + 1], c = Triangles[t + 2];
                if (fresh[a] <= 0 && fresh[b] <= 0 && fresh[c] <= 0)
                    continue;
                var n = Vector3.Cross(Points[b] - Points[a], Points[c] - Points[a]) * Winding;
                sum[a] += n;
                sum[b] += n;
                sum[c] += n;
                foreach (var (i, j, k) in (ReadOnlySpan<(int, int, int)>)[(a, b, c), (b, c, a), (c, a, b)])
                {
                    if (fresh[i] <= 0)
                        continue;
                    if (!near.TryGetValue(i, out var round))
                        near[i] = round = [];
                    round.Add(j);
                    round.Add(k);
                }
            }
            var found = new Dictionary<int, Vector3>();
            foreach (int i in near.Keys)
                found[i] = sum[i].LengthSquared() > 1e-14f ? Vector3.Normalize(sum[i]) : Normals[i];
            for (int pass = 0; pass < 3; pass++)
            {
                var next = new Dictionary<int, Vector3>();
                foreach (var (i, round) in near)
                {
                    var s = found[i];
                    foreach (int j in round)
                        s += found.TryGetValue(j, out var nj) ? nj : Normals[j];
                    next[i] = Vector3.Normalize(s);
                }
                found = next;
            }
            foreach (var (i, n) in found)
                Normals[i] = Vector3.Normalize(Vector3.Lerp(Normals[i], n, fresh[i]));
        }

        /// <summary>Her hips and bottom a tenth fuller: wider, and her bottom further back - from her
        /// waist, which stays as it is, down to the tops of her thighs. Above her crotch her body grows
        /// out from its middle; below it each leg from its own thigh bone, so her legs stay on their
        /// bones. Her belly and groin not brought forward. Her skin's normals turned with the stretch,
        /// so the light falls on it as it was. In the model's own measures.</summary>
        private void Hips()
        {
            const float more = 0.1f;
            static float Ease(float from, float to, float x)
            {
                float t = Math.Clamp((x - from) / (to - from), 0, 1);
                return t * t * (3 - (2 * t));
            }

            Vector3 Grown(Vector3 p)
            {
                float grow = more * Ease(1.03f, 0.9f, p.Z) * Ease(0.58f, 0.74f, p.Z);
                if (grow <= 0)
                    return p;
                int thigh = p.X >= 0 ? ThighL : ThighR;
                var bone = Start[thigh] + (Rest[thigh] * ((p.Z - Start[thigh].Z) / Rest[thigh].Z));
                float legs = Ease(0.8f, 0.7f, p.Z) * Ease(0, 0.04f, Math.Abs(p.X));
                float cx = bone.X * legs, cy = Start[Pelvis].Y + ((bone.Y - Start[Pelvis].Y) * legs);
                float x = p.X - cx, y = p.Y - cy;
                float back = Ease(-0.03f, 0.03f, y);
                return new Vector3(cx + (x * (1 + grow)), cy + (y * (1 + (grow * back))), p.Z);
            }

            static bool Body(int bone) => bone is Pelvis or Belly or ThighL or ThighR;
            const float h = 0.001f;
            for (int i = 0; i < Points.Length; i++)
            {
                if (!Body(BoneA[i]) || (Weight[i] > 0 && !Body(BoneB[i])))
                    continue;
                var p = Points[i];
                var q = Grown(p);
                if (q == p)
                    continue;
                // The stretch round the point, a column for each way; a normal goes by its inverse transpose.
                var a = (Grown(p + new Vector3(h, 0, 0)) - Grown(p - new Vector3(h, 0, 0))) / (2 * h);
                var b = (Grown(p + new Vector3(0, h, 0)) - Grown(p - new Vector3(0, h, 0))) / (2 * h);
                var c = (Grown(p + new Vector3(0, 0, h)) - Grown(p - new Vector3(0, 0, h))) / (2 * h);
                var n = Normals[i];
                var turned = (Vector3.Cross(b, c) * n.X) + (Vector3.Cross(c, a) * n.Y) + (Vector3.Cross(a, b) * n.Z);
                Points[i] = q;
                if (turned.LengthSquared() > 1e-12f)
                    Normals[i] = Vector3.Normalize(turned);
            }
        }

        /// <summary>Gives her the new proportions: bones, skin, feet, eyes, jaw and hair roots.</summary>
        private void Reshape()
        {
            Breasts();
            Hips();
            for (int b = 0; b < Bones; b++)
                _shapedStart[b] = Parent[b] < 0 ? Start[b] : Map(Parent[b], Start[b]);
            for (int i = 0; i < Points.Length; i++)
            {
                int a = BoneA[i], b = BoneB[i];
                float w = Weight[i];
                var p = Map(a, Points[i]);
                var n = MapNormal(a, Normals[i]);
                if (w > 0 && a != b)
                {
                    p = Vector3.Lerp(p, Map(b, Points[i]), w);
                    n = Vector3.Lerp(n, MapNormal(b, Normals[i]), w);
                }
                Points[i] = p;
                Normals[i] = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitZ;
            }
            for (int s = 0; s < 2; s++)
            {
                int foot = s == 0 ? FootL : FootR;
                Heel[s] = Map(foot, Heel[s]);
                Toe[s] = Map(foot, Toe[s]);
                Eyes[s] = Map(Head, Eyes[s]);
            }
            Jaw = Map(Head, Jaw);
            for (int i = 0; i < Roots.Length; i++)
                Roots[i] = Map(Head, Roots[i]);
            float top = float.MinValue, sole = float.MaxValue;
            foreach (var p in Points)
            {
                top = Math.Max(top, p.Z);
                sole = Math.Min(sole, p.Z);
            }
            Tall = top - sole;
            var moved = (Vector3[])_shapedStart.Clone();
            // Kept for Map: the model's own starts, so points given later in its terms still map.
            _modelStart = (Vector3[])Start.Clone();
            Array.Copy(moved, Start, Bones);
        }

        private Vector3[]? _modelStart;

        /// <summary>The skin between her legs her pelvis's, going over to each thigh's away from her middle
        /// and down the thigh. export-dancer.py gives the trunk round each hip to that side's leg, all of
        /// it below the hip joint the thigh's: so the skin just left of her middle went with her left
        /// thigh and the skin just right of it with her right, and as she opened her legs - à la
        /// seconde, a grand jeté - the triangles across her crotch were torn open into a loose flap.
        /// In the model's own measures, before her proportions change.</summary>
        private void Groin()
        {
            const float crotch = 0.762f;
            for (int i = 0; i < Points.Length; i++)
            {
                if (BoneA[i] != Pelvis || (BoneB[i] != ThighL && BoneB[i] != ThighR))
                    continue;
                var p = Points[i];
                float m = Math.Clamp(Math.Abs(p.X) / 0.035f, 0, 1);
                float down = Math.Clamp((crotch - p.Z) / 0.05f, 0, 1);
                m = m * m * (3 - (2 * m));
                down = down * down * (3 - (2 * down));
                Weight[i] *= m + ((1 - m) * down);
            }
        }

        /// <summary>Her face and jaw all her head's. export-dancer.py blends her trunk's bones by height,
        /// and her neck meets her head at the height of her mouth: so her upper lip and the base of her
        /// nose were for the most part her neck's, and stayed behind as she turned or tipped her head,
        /// while her lower lip and chin, all her head's, went with it - her lips sheared apart. Now only
        /// what lies over her neck - throat and nape - bends between the two; outside it, her head's.</summary>
        private void HeadWhole()
        {
            for (int i = 0; i < Points.Length; i++)
            {
                if (BoneA[i] != Neck || BoneB[i] != Head)
                    continue;
                var p = Points[i];
                float x = p.X / 0.055f, y = (p.Y + 0.03f) / 0.048f;
                float t = Math.Clamp((MathF.Sqrt((x * x) + (y * y)) - 1) / 0.35f, 0, 1);
                Weight[i] = Math.Max(Weight[i], t * t * (3 - (2 * t)));
                if (Weight[i] >= 1)
                    (BoneA[i], Weight[i]) = (Head, 0);
            }
        }

        /// <summary>How far inside her mouth each point of her lips and mouth is, in metres: 0 on her face.</summary>
        public float[] MouthIn = [];

        /// <summary>Her lips parted where they meet, so her jaw opens her mouth: they meet in a fold
        /// that runs back into her mouth, closed - nothing open between them - so each point near them
        /// goes with the lower lip or stays with the upper, whichever it is nearer over her skin. The
        /// lower lip goes with her jaw, less toward the corners, so her mouth opens to a lens shape; her
        /// cheeks stretch. And how deep in the fold, or in her mouth behind it, each point is.</summary>
        private void PartLips()
        {
            const float line = 1.466f;
            int n = Points.Length;
            static float Smooth(float a, float b, float x)
            {
                float t = Math.Clamp((x - a) / (b - a), 0, 1);
                return t * t * (3 - (2 * t));
            }

            var near = new bool[n];
            var region = new List<int>();
            for (int i = 0; i < n; i++)
            {
                var p = Points[i];
                if (Math.Abs(p.X) < 0.034f && Math.Abs(p.Z - line) < 0.014f && p.Y < -0.035f && (BoneA[i] == Head || BoneB[i] == Head))
                {
                    near[i] = true;
                    region.Add(i);
                }
            }
            var links = new List<int>[n];
            foreach (int i in region)
                links[i] = [];
            for (int t = 0; t < Triangles.Length; t += 3)
            {
                for (int e = 0; e < 3; e++)
                {
                    int a = Triangles[t + e], b = Triangles[t + ((e + 1) % 3)];
                    if (near[a] && near[b])
                    {
                        links[a].Add(b);
                        links[b].Add(a);
                    }
                }
            }
            // Over her skin from below her lips and from above them at once: each point takes the side
            // that reaches it first.
            var dist = new float[n];
            var lower = new bool[n];
            var queue = new PriorityQueue<int, float>();
            Array.Fill(dist, float.MaxValue);
            foreach (int i in region)
            {
                float z = Points[i].Z;
                if (Math.Abs(z - line) > 0.009f)
                {
                    dist[i] = 0;
                    lower[i] = z < line;
                    queue.Enqueue(i, 0);
                }
            }
            while (queue.TryDequeue(out int i, out float at))
            {
                if (at > dist[i])
                    continue;
                foreach (int j in links[i])
                {
                    float to = at + Vector3.Distance(Points[i], Points[j]);
                    if (to < dist[j])
                    {
                        dist[j] = to;
                        lower[j] = lower[i];
                        queue.Enqueue(j, to);
                    }
                }
            }

            for (int i = 0; i < n; i++)
            {
                var p = Points[i];
                if (BoneA[i] != Head && BoneB[i] != Head)
                    continue;
                if (p.Z < 1.395f || p.Z > line + 0.03f || p.Y > -0.015f)
                    continue;
                float ax = Math.Abs(p.X);
                bool below = near[i] && dist[i] < float.MaxValue ? lower[i] : p.Z < line;
                // Not her throat, not behind her jaw, less out on her cheeks.
                float regional = Math.Clamp((p.Z - 1.395f) / 0.03f, 0, 1) * Math.Clamp((-0.015f - p.Y) / 0.03f, 0, 1)
                    * Math.Clamp(1 - ((ax - 0.03f) / 0.03f), 0, 1);
                // Beside her mouth her cheeks stretch smoothly; her lips part.
                float cheek = Math.Clamp((line + 0.006f - p.Z) / 0.02f, 0, 1);
                float corner = 1 - (0.8f * Smooth(0.006f, 0.026f, ax));
                float lip = below ? corner + ((1 - corner) * Math.Clamp((line - p.Z) / 0.012f, 0, 1)) : 0;
                float mouth = 1 - Smooth(0.022f, 0.028f, ax);
                float w = regional * (cheek + ((lip - cheek) * mouth));
                Expression[(i * 6) + 2] = (byte)Math.Clamp(MathF.Round(w * 255), 0, 255);
                Expressive[i] |= w > 0;
            }

            // How deep: how far behind the front of her face there - in the fold between her lips, on a
            // surface not facing forward; deeper in, the inside of her mouth, which runs back some
            // centimetres and up and down past her lips, any way it faces. Not under her nose, the
            // skin there behind her nose's tip.
            MouthIn = new float[n];
            var box = new List<int>();
            for (int i = 0; i < n; i++)
            {
                var p = Points[i];
                if (Math.Abs(p.X) < 0.034f && Math.Abs(p.Z - line) < 0.035f && p.Y > -0.17f && p.Y < -0.035f && (BoneA[i] == Head || BoneB[i] == Head))
                    box.Add(i);
            }
            foreach (int i in box)
            {
                var p = Points[i];
                float close = p.Y, wide = p.Y;
                foreach (int j in box)
                {
                    var q = Points[j];
                    if (q.Y >= wide)
                        continue;
                    float dx = Math.Abs(q.X - p.X), dz = Math.Abs(q.Z - p.Z);
                    if (dx < 0.003f && dz < 0.003f)
                    {
                        wide = q.Y;
                        if (dx < 0.0012f && dz < 0.0012f && q.Y < close)
                            close = q.Y;
                    }
                }
                float shallow = 0;
                if (near[i])
                {
                    float facing = Math.Clamp((Normals[i].Y + 0.6f) / 0.3f, 0, 1);
                    float depth = Math.Max(0, p.Y - close - 0.0015f);
                    shallow = depth * Math.Max(facing, Math.Clamp((depth - 0.003f) / 0.003f, 0, 1));
                }
                float deep = p.Y - wide;
                float deepEnough = p.Z > line + 0.014f ? 0.025f : 0.015f;
                MouthIn[i] = Math.Max(shallow, deep > deepEnough ? deep : 0);
            }
            // And the points where one side joins the other: what stretches between them as her mouth
            // opens is its inside.
            foreach (int i in region)
            {
                float mouth = 1 - Smooth(0.02f, 0.027f, Math.Abs(Points[i].X));
                if (mouth <= 0 || dist[i] == float.MaxValue)
                    continue;
                foreach (int j in links[i])
                {
                    if (dist[j] < float.MaxValue && lower[j] != lower[i])
                    {
                        MouthIn[i] = Math.Max(MouthIn[i], 0.003f * mouth);
                        break;
                    }
                }
            }
        }

        private static Dancer? Load()
        {
            try
            {
                var assembly = typeof(Dancer).Assembly;
                using var raw = assembly.GetManifestResourceStream("Face.dancer.gz");
                if (raw is null)
                {
                    Failure = "no Face.dancer.gz among " + assembly.GetManifestResourceNames().Length + " resources ("
                        + string.Join(", ", assembly.GetManifestResourceNames().Where(n => n.StartsWith("Face", StringComparison.OrdinalIgnoreCase))) + ")";
                    return null;
                }
                using var unpacked = new MemoryStream();
                using (var gz = new GZipStream(raw, CompressionMode.Decompress))
                    gz.CopyTo(unpacked);
                unpacked.Position = 0;
                using var r = new BinaryReader(unpacked);
                // The header as bytes: no text decoder between the file and the check.
                var magic = r.ReadBytes(4);
                if (magic.Length != 4 || magic[0] != 'M' || magic[1] != 'P' || magic[2] != 'D' || magic[3] != '1')
                {
                    Failure = $"Face.dancer.gz unpacked to {unpacked.Length} bytes starting {Convert.ToHexString(magic)}, not MPD1";
                    return null;
                }
                Vector3 Vec() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var d = new Dancer();
                int bones = r.ReadInt32();
                if (bones != Bones)
                    throw new InvalidDataException($"{bones} bones, not {Bones}");
                var end = new Vector3[Bones];
                for (int b = 0; b < Bones; b++)
                {
                    d.Parent[b] = r.ReadInt32();
                    d.Start[b] = Vec();
                    end[b] = Vec();
                    d.Rest[b] = Vector3.Normalize(end[b] - d.Start[b]);
                }
                d.Heel[0] = Vec();
                d.Heel[1] = Vec();
                d.Toe[0] = Vec();
                d.Toe[1] = Vec();
                for (int e = 0; e < 2; e++)
                {
                    d.Eyes[e] = Vec();
                    d.EyeRadius = r.ReadSingle();
                }
                d.Jaw = Vec();
                d.FootToShin[0] = Arc(d.Rest[FootL], d.Rest[ShinL]);
                d.FootToShin[1] = Arc(d.Rest[FootR], d.Rest[ShinR]);

                int n = r.ReadInt32();
                var q = new short[n * 3];
                var raw16 = r.ReadBytes(n * 6);
                Buffer.BlockCopy(raw16, 0, q, 0, raw16.Length);
                var qn = r.ReadBytes(n * 3);
                d.Points = new Vector3[n];
                d.Normals = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    d.Points[i] = new Vector3(q[i * 3], q[(i * 3) + 1], q[(i * 3) + 2]) * 0.0001f;
                    var nn = new Vector3((sbyte)qn[i * 3], (sbyte)qn[(i * 3) + 1], (sbyte)qn[(i * 3) + 2]);
                    d.Normals[i] = nn.LengthSquared() > 0 ? Vector3.Normalize(nn) : Vector3.UnitZ;
                }
                d.BoneA = r.ReadBytes(n);
                d.BoneB = r.ReadBytes(n);
                var weights = r.ReadBytes(n);
                d.Weight = new float[n];
                for (int i = 0; i < n; i++)
                    d.Weight[i] = weights[i] / 255f;
                d.Expression = r.ReadBytes(n * 6);
                d.Expressive = new bool[n];
                for (int i = 0; i < n; i++)
                {
                    for (int k = 0; k < 6; k++)
                        d.Expressive[i] |= d.Expression[(i * 6) + k] != 0;
                }
                int tris = r.ReadInt32();
                var tb = r.ReadBytes(tris * 6);
                d.Triangles = new ushort[tris * 3];
                Buffer.BlockCopy(tb, 0, d.Triangles, 0, tb.Length);
                // Which way round her triangles go, seen from outside: as her normals say.
                double sum = 0;
                d.Cells = new int[tris];
                for (int t = 0; t < tris; t++)
                {
                    var a = d.Points[d.Triangles[t * 3]];
                    var b = d.Points[d.Triangles[(t * 3) + 1]];
                    var c = d.Points[d.Triangles[(t * 3) + 2]];
                    if (t % 7 == 0)
                        sum += Vector3.Dot(Vector3.Cross(b - a, c - a), d.Normals[d.Triangles[t * 3]]);
                    var m = (a + b + c) / 3 / 0.03f;
                    d.Cells[t] = ((int)MathF.Floor(m.X) * 92837111) ^ ((int)MathF.Floor(m.Y) * 689287499) ^ ((int)MathF.Floor(m.Z) * 283923481);
                }
                d.Winding = sum >= 0 ? 1 : -1;

                int roots = r.ReadInt32();
                d.Roots = new Vector3[roots];
                var normals = new Vector3[roots];
                for (int i = 0; i < roots; i++)
                    d.Roots[i] = Vec();
                for (int i = 0; i < roots; i++)
                    normals[i] = Vec();
                d.Lengths = new float[roots];
                for (int i = 0; i < roots; i++)
                    d.Lengths[i] = r.ReadSingle();
                d.HeadWhole();
                d.Groin();
                d.PartLips();
                d.Reshape();
                d.Dress();
                d.MakeBow();
                d.Hair(normals);
                return d;
            }
            catch (Exception e)
            {
                Failure = e.GetType().Name + ": " + e.Message;
                return null;
            }
        }

        /// <summary>Her hair worked out once: how each lies from its root, which guide hairs each
        /// follows, the ellipsoid of her head that keeps them off it.</summary>
        private void Hair(Vector3[] normals)
        {
            int roots = Roots.Length;
            HeadCentre = Map(Head, new Vector3(0, -0.03f, 1.55f));
            var shape = new Vector3(0.08f, 0.1f, 0.1f);
            // The ellipsoid as large as it may be and still be inside most of her scalp.
            var sizes = new float[roots];
            for (int i = 0; i < roots; i++)
                sizes[i] = ((Roots[i] - HeadCentre) / shape).Length();
            Array.Sort(sizes);
            HeadRadii = shape * sizes[roots / 4] * 0.97f;

            RootDirs = new Vector3[roots];
            Frizz = new Vector3[roots];
            var random = new Random(9);
            var back = Vector3.UnitY;
            for (int i = 0; i < roots; i++)
            {
                // Along the scalp from the root: away from the crown and down, never forward over her face.
                var n = normals[i];
                var away = Roots[i] - HeadCentre;
                away.Z = 0;
                away += back * (0.45f - (Math.Min(0, Vector3.Dot(away, back)) * 1.2f));
                away = away.LengthSquared() > 1e-8f ? Vector3.Normalize(away) : back;
                var fall = (away * 0.55f) + new Vector3(0, 0.25f, -1);
                fall -= n * Vector3.Dot(fall, n);
                RootDirs[i] = Vector3.Normalize((fall.LengthSquared() > 1e-6f ? Vector3.Normalize(fall) : away) + (n * 0.05f));
                Frizz[i] = new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f) * 0.03f;
            }

            // Guide hairs spread as evenly as can be: each next the one farthest from those chosen.
            const int guides = 340;
            Guides = new int[guides];
            var nearest = new float[roots];
            Array.Fill(nearest, float.MaxValue);
            int next = 0;
            for (int g = 0; g < guides; g++)
            {
                Guides[g] = next;
                float best = -1;
                for (int i = 0; i < roots; i++)
                {
                    float dd = Vector3.DistanceSquared(Roots[i], Roots[Guides[g]]);
                    if (dd < nearest[i])
                        nearest[i] = dd;
                    if (nearest[i] > best)
                    {
                        best = nearest[i];
                        next = i;
                    }
                }
            }
            // Each hair follows its three nearest guides, mostly the nearest.
            GuideOf = new int[roots * 3];
            GuideWeight = new float[roots * 3];
            Span<int> pick = stackalloc int[3];
            Span<float> dist = stackalloc float[3];
            Span<float> w = stackalloc float[3];
            for (int i = 0; i < roots; i++)
            {
                dist.Fill(float.MaxValue);
                pick.Fill(0);
                for (int g = 0; g < guides; g++)
                {
                    float dd = Vector3.DistanceSquared(Roots[i], Roots[Guides[g]]);
                    for (int k = 0; k < 3; k++)
                    {
                        if (dd < dist[k])
                        {
                            for (int m = 2; m > k; m--)
                            {
                                dist[m] = dist[m - 1];
                                pick[m] = pick[m - 1];
                            }
                            dist[k] = dd;
                            pick[k] = g;
                            break;
                        }
                    }
                }
                float total = 0;
                for (int k = 0; k < 3; k++)
                {
                    w[k] = 1 / MathF.Pow(MathF.Sqrt(dist[k]) + 0.002f, 3);
                    total += w[k];
                }
                for (int k = 0; k < 3; k++)
                {
                    GuideOf[(i * 3) + k] = pick[k];
                    GuideWeight[(i * 3) + k] = w[k] / total;
                }
            }
            Comb();
        }

        /// <summary>Her hair combed, as it lies while she stands still: each guide hair from its root
        /// along her scalp the way it is combed, bending down as it goes and as her head curves under
        /// it, until it leaves her head at its widest and hangs close to her neck, shoulders and back.
        /// Moving, the hair is held to this - firmly by the roots, less and less toward the ends - as
        /// hair keeps its style (AMD's TressFX, and Tomb Raider's hair, hold theirs so).</summary>
        private void Comb()
        {
            const float layer = 1.05f;
            (Vector3 Centre, Vector3 Radii)[] body =
            [
                (Map(Neck, new(0, -0.01f, 1.43f)), new Vector3(0.055f, 0.055f, 0.08f) * Shape(Neck).Wide),
                (Map(Chest, new(0, 0.005f, 1.25f)), new Vector3(0.15f, 0.1f, 0.15f) * Shape(Chest).Wide),
                (Map(UpperL, new(0.17f, 0.01f, 1.29f)), new Vector3(0.055f, 0.055f, 0.06f) * Shape(UpperL).Wide),
                (Map(UpperR, new(-0.17f, 0.01f, 1.29f)), new Vector3(0.055f, 0.055f, 0.06f) * Shape(UpperR).Wide),
            ];
            var head = HeadRadii * layer;
            Groom = new Vector3[Guides.Length * Nodes];
            for (int g = 0; g < Guides.Length; g++)
            {
                int r = Guides[g], o = g * Nodes;
                float seg = Lengths[r] / (Nodes - 1);
                var p = Roots[r];
                var dir = RootDirs[r];
                Groom[o] = p;
                for (int k = 1; k < Nodes; k++)
                {
                    // Its weight turns it down, and a little back, piece by piece.
                    dir = Vector3.Normalize(dir + new Vector3(0, 0.08f, -0.35f));
                    var next = p + (dir * seg);
                    // Over her head - down to about its widest - it lies on it; never in it.
                    var local = (next - HeadCentre) / head;
                    float l = local.Length();
                    if (l > 1e-5f)
                    {
                        float over = Math.Clamp(((local.Z / l) + 0.25f) / 0.25f, 0, 1);
                        var onto = HeadCentre + (local / l * head);
                        next = l < 1 ? onto : Vector3.Lerp(next, onto, over);
                    }
                    foreach (var (centre, radii) in body)
                    {
                        var q = (next - centre) / radii;
                        float m = q.Length();
                        if (m < 1 && m > 1e-5f)
                            next = centre + (q / m * radii);
                    }
                    var step = next - p;
                    dir = step.LengthSquared() > 1e-12f ? Vector3.Normalize(step) : -Vector3.UnitZ;
                    p += dir * seg;
                    Groom[o + k] = p;
                }
            }
        }
    }
}
