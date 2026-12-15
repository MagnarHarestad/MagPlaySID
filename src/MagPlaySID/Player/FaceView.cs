using System.IO.Compression;
using System.Numerics;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// A dancer, sculpted: a dark figure lit from behind, so only her edges catch the light, with fine
/// contour lines running over her like a fingerprint, white eyes, long hair of thousands of fine
/// strands that the wind and her turns throw about. She dances ballet to the music - first position,
/// fifth en haut, passé and pirouettes, arabesques, développés, pliés, a grand jeté when it is lively -
/// a new step every few beats, slow and wide when it is calm. Dark cubes break off her on the beats
/// and drift away; streaks run down from her; the picture glitches: bands of it jump sideways.
/// Behind her a halo of light, a web of thin threads and sparks; the room black when the music is
/// dark and heavy, grey when it is light. A camera moves slowly from her face to all of her.
/// The figure is Blender Studio's realistic female base mesh (CC0) with a skeleton of our own:
/// 3d-objects/export-dancer.py. With the graphics card the contour lines are drawn by a shader;
/// without it she is drawn the same but for them, with fewer hairs.
/// </summary>
internal sealed class FaceView : ShaderMeterView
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
    private float _smile, _brow, _jaw, _lid;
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
        _smile = _brow = _jaw = _lid = 0;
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
        _hairFresh = true;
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
        Approach(ref _jaw, Math.Clamp((0.45f * look.Mid * (0.4f + energy)) + (0.25f * look.Beat * energy), 0, 0.8f), 0.07f, dt);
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

        Dance(t, dt);
        PoseBody(dancer);
        Track(t, dt, height, fresh);
        Hair(dancer, dt, gpu);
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

        // A leap: up and down again as a thrown thing goes.
        _lift = 0;
        if (_jumpAt >= 0)
        {
            float s = (float)((t - _jumpAt) / _jumpLen);
            if (s >= 1)
                _jumpAt = -1;
            else if (s > 0)
                _lift = 4 * _jumpHeight * s * (1 - s);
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
            float p0 = _poseNow[i], d = _poseAim[i] - p0, v = _poseSpeed[i] * len, a = _poseAccel[i] * len * len;
            int c = i * 6;
            _moveFrom[c] = p0;
            _moveFrom[c + 1] = v;
            _moveFrom[c + 2] = a / 2;
            _moveFrom[c + 3] = (10 * d) - (6 * v) - (1.5f * a);
            _moveFrom[c + 4] = (-15 * d) + (8 * v) + (1.5f * a);
            _moveFrom[c + 5] = (6 * d) - (3 * v) - (0.5f * a);
            _moveAt[i] = t;
            _moveLen[i] = len;
        }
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
            _moveTime = 0.5f;
            length = 1.1f;
        }
        Move(t, _moveTime);
        _nextStep = t + length;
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

        var at = _at;
        at[Pelvis] = d.Start[Pelvis];
        for (int b = 1; b < Bones; b++)
        {
            int p = d.Parent[b];
            at[b] = at[p] + Vector3.Transform(d.Start[b] - d.Start[p], rot[p]);
        }
        // On the floor: her lowest heel, ball or toe on it - or above it, leaping.
        Vector3 On(int bone, Vector3 rest) => at[bone] + Vector3.Transform(rest - d.Start[bone], rot[bone]);
        Span<Vector3> touch = [On(FootL, d.Heel[0]), On(FootR, d.Heel[1]), at[ToesL], at[ToesR], On(ToesL, d.Toe[0]), On(ToesR, d.Toe[1])];
        var low = touch[0];
        foreach (var p in touch)
        {
            if (p.Z < low.Z)
                low = p;
        }
        var shift = new Vector3(0, 0, _lift - low.Z);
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
        _stance = new Vector3(low.X, low.Y, 0);
    }

    // ---------------------------------------------------------------------------------------------
    // The camera: from her face to all of her, easing slowly to a new shot when the music's mood turns.

    private readonly float[] _camera = new float[5], _cameraMid = new float[5], _cameraTarget = new float[5];
    private int _shot = -1;
    private double _shotAt;
    private Vector3 _focus;
    private float _lastHeight;

    private static readonly float[] ShotExtent = [0.52f, 1.1f, 2.45f, 3.2f];

    private Vector3 FocusOf(int shot) => shot switch
    {
        0 => Vector3.Transform(Dancer.Shared.Value!.Map(Head, new Vector3(0, -0.05f, 1.53f)), _skin[Head]),
        1 => _at[Chest] + new Vector3(0, 0, 0.1f),
        _ => new Vector3(_at[Pelvis].X * 0.7f, _at[Pelvis].Y * 0.7f, 1.04f + (_lift * 0.5f)),
    };

    private void Track(double t, float dt, float height, bool fresh)
    {
        bool sizeChanged = height < 260 != _lastHeight < 260 || (height >= 420) != (_lastHeight >= 420);
        _lastHeight = height;
        float turn = MathF.Abs(_energySlow - _energyLong) + (0.7f * MathF.Abs(_bright - _brightLong));
        if (fresh || sizeChanged || (turn > 0.14f && t - _shotAt > 9) || t - _shotAt > 26)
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
        var focus = FocusOf(Math.Max(0, _shot));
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
        Threads(canvas);
        DrawCubes(canvas, behind: true);
        Body(canvas, gpu, d);
        Eyes(canvas, d);
        DrawHair(canvas);
        DrawDrips(canvas);
        DrawCubes(canvas, behind: false);
        Sparks(canvas);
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
            float rw = 0.45f * ss, rh = Math.Max(2, rw * 0.22f * Math.Max(0.15f, Math.Abs(_forward.Z) + 0.15f));
            float a = (0.2f + (0.3f * paper)) / (1 + (_lift * 4));
            using var shade = SKShader.CreateRadialGradient(new SKPoint(sx, sy), rw, [new SKColor(0, 0, 0, (byte)(a * 255)), SKColors.Transparent], SKShaderTileMode.Clamp);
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
    private ushort[] _indices = [];
    private int _indicesUsed;
    private readonly Tris _patchTris = new(3);
    private const int Chunks = 8;

    private void Body(SKCanvas canvas, GRContext? gpu, Dancer d)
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
        float flow = _now * 0.35f;
        const float period = 0.0105f;
        var glowSide = Vector3.Normalize(_forward + (0.35f * _up) + (0.2f * _right));
        float jawCos = MathF.Cos(0.2f * _jaw), jawSin = MathF.Sin(0.2f * _jaw);
        var skin = _skin;
        Parallel.For(0, Chunks, part =>
        {
            int from = n * part / Chunks, to = n * (part + 1) / Chunks;
            for (int i = from; i < to; i++)
            {
                var rest = d.Points[i];
                var p = rest;
                if (d.Expressive[i])
                    p += Expression(d, i, rest, jawCos, jawSin);
                int a = d.BoneA[i], b = d.BoneB[i];
                float w = d.Weight[i];
                Vector3 world, normal;
                if (w <= 0 || a == b)
                {
                    world = Vector3.Transform(p, skin[a]);
                    normal = Vector3.TransformNormal(d.Normals[i], skin[a]);
                }
                else
                {
                    // From the parent to the halfway bone, then from it to the child.
                    ref var lower = ref w < 0.5f ? ref skin[a] : ref _halfway[b];
                    ref var upper = ref w < 0.5f ? ref _halfway[b] : ref skin[b];
                    float k = w < 0.5f ? w * 2 : (w * 2) - 1;
                    world = Vector3.Lerp(Vector3.Transform(p, lower), Vector3.Transform(p, upper), k);
                    normal = Vector3.Lerp(Vector3.TransformNormal(d.Normals[i], lower), Vector3.TransformNormal(d.Normals[i], upper), k);
                }
                normal = Vector3.Normalize(normal);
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
                float shine = MathF.Pow(Math.Max(0, Vector3.Dot(normal, _half)), 30);
                float shade = Math.Clamp(0.035f + (0.06f * key) + (0.25f * shine) + (1.05f * rim), 0, 1);
                if (lines)
                    _vt[i] = new SKPoint((Vector3.Distance(rest, centre) / period) - flow, shade);
                else
                    _vc[i] = Grey(shade);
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
            _indices = new ushort[count * 3];
            _indicesUsed = 0;
        }
        const int buckets = 4096;
        if (_counts.Length != buckets + 1)
            _counts = new int[buckets + 1];
        var eye = _eye;
        float winding = d.Winding;
        Parallel.For(0, Chunks, part =>
        {
            int from = count * part / Chunks, to = count * (part + 1) / Chunks, shown = from;
            for (int t = from; t < to; t++)
            {
                int i0 = tris[t * 3], i1 = tris[(t * 3) + 1], i2 = tris[(t * 3) + 2];
                if (_depth[i0] < Close || _depth[i1] < Close || _depth[i2] < Close)
                    continue;
                var w0 = _world[i0];
                if (Vector3.Dot(Vector3.Cross(_world[i1] - w0, _world[i2] - w0), eye - w0) * winding <= 0)
                    continue;
                _keys[shown] = _depth[i0] + _depth[i1] + _depth[i2];
                _order[shown++] = t;
            }
            _shownIn[part] = shown - from;
        });
        int total = 0;
        for (int part = 0; part < Chunks; part++)
        {
            int from = count * part / Chunks;
            if (total != from)
            {
                Array.Copy(_keys, from, _keys, total, _shownIn[part]);
                Array.Copy(_order, from, _order, total, _shownIn[part]);
            }
            total += _shownIn[part];
        }
        float near = float.MaxValue, far = float.MinValue;
        for (int s = 0; s < total; s++)
        {
            near = Math.Min(near, _keys[s]);
            far = Math.Max(far, _keys[s]);
        }
        Array.Clear(_counts);
        float span = Math.Max(1e-5f, far - near);
        for (int s = 0; s < total; s++)
        {
            int bucket = buckets - 1 - (int)((_keys[s] - near) / span * (buckets - 1));
            _bucketOf[s] = bucket;
            _counts[bucket + 1]++;
        }
        for (int b = 0; b < buckets; b++)
            _counts[b + 1] += _counts[b];
        var indices = _indices;
        var patches = _patchTris;
        patches.Clear();
        // Now and then patches of her catch the light flat, as cut facets: chosen anew on the beats.
        int epoch = _beats.Count + (int)(_now * 0.5f);
        float patchChance = 0.0025f + (0.03f * _beatPulse);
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
            if ((hash & 0xFFFF) / 65536f < patchChance)
            {
                float lit = lines ? (_vt[i0].Y + _vt[i1].Y + _vt[i2].Y) / 3 : (_vc[i0].Red + _vc[i1].Red + _vc[i2].Red) / 765f;
                patches.Solid(_vp[i0], _vp[i1], _vp[i2], Grey(lit + 0.16f + (0.14f * ((hash >> 16) & 0xFF) / 255f), 0.85f));
            }
        }
        // What is left from a busier picture: triangles of no size.
        Array.Clear(indices, total * 3, Math.Max(0, _indicesUsed - (total * 3)));
        _indicesUsed = total * 3;
        if (total == 0)
            return;
        using var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, _vp, lines ? _vt : null, lines ? null : _vc, indices);
        if (lines)
        {
            var uniforms = new SKRuntimeEffectUniforms(Lines!)
            {
                ["strength"] = 0.2f + (0.55f * _beatPulse) + (0.1f * _energySlow),
            };
            using var shader = Lines!.ToShader(true, uniforms, new SKRuntimeEffectChildren(Lines));
            using var paint = new SKPaint { Shader = shader };
            canvas.DrawVertices(vertices, SKBlendMode.Modulate, paint);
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
    // lids, the white shaded under the upper lid, the iris and pupil turned where she looks, a glint.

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
            // The white, in shadow under the upper lid and toward the corners.
            using (var shade = SKShader.CreateLinearGradient(topMid, lowMid,
                       [Grey(0.28f, a), Grey(0.72f, a), Grey(0.62f, a)], [0, 0.55f, 1], SKShaderTileMode.Clamp))
            {
                white.Shader = shade;
                canvas.DrawPath(path, white);
                white.Shader = null;
            }
            using (var corners = SKShader.CreateRadialGradient(mid, Math.Max(1, size * 0.62f),
                       [SKColors.Transparent, Grey(0.12f, a * 0.55f)], [0.55f, 1], SKShaderTileMode.Clamp))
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
                using (var ring = SKShader.CreateRadialGradient(SKPoint.Empty, 1,
                           [Grey(0.1f, a), Grey(0.36f, a), Grey(0.3f, a), Grey(0.08f, a)], [0, 0.45f, 0.8f, 1], SKShaderTileMode.Clamp))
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
            // The lid's edge and lashes: a dark line along the top.
            line.StrokeWidth = Math.Max(0.8f, size * 0.07f);
            line.Color = new SKColor(0, 0, 0, (byte)(alpha * 0.85f));
            path.Reset();
            path.MoveTo(inner);
            path.CubicTo(top1, top2, corner);
            canvas.DrawPath(path, line);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Her hair: guide hairs moving as hair does - weight, the air dragging on them, bumping off her
    // head and shoulders, pulled after her as she turns - and many fine hairs following them.

    private const int Nodes = 15;
    private Vector3[] _guide = [], _guideSpeed = [], _guidePred = [], _guideFix = [];
    private bool _hairFresh = true;
    private Vector3 _lastRoot;
    private readonly (Vector3 Centre, Quaternion Back, Vector3 Radii)[] _colliders = new (Vector3, Quaternion, Vector3)[7];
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
            // Her face: hides the hair behind it, but nothing collides with it.
            (new(0, -0.06f, 1.53f), new(0.068f, 0.07f, 0.11f), Head),
        ];
        for (int i = 0; i < rest.Length; i++)
        {
            var (centre, radii, bone) = rest[i];
            if (i > 0 && bone != Head)
            {
                centre = d.Map(bone, centre);
                radii *= 0.9f;
            }
            else if (i > 0)
            {
                centre = d.Map(bone, centre);
            }
            _colliders[i] = (Vector3.Transform(centre, _skin[bone]), Quaternion.Conjugate(_rot[bone]), radii);
        }
        _faceFrom = _colliders[0].Centre;
        _faceBack = _colliders[0].Back;
    }

    private Vector3 Collide(Vector3 p)
    {
        p = BesideFace(p);
        for (int i = 0; i < 6; i++)
        {
            var (centre, back, radii) = _colliders[i];
            var local = Vector3.Transform(p - centre, back) / radii;
            float l = local.Length();
            if (l < 1 && l > 1e-5f)
                p = centre + Vector3.Transform(local / l * radii, Quaternion.Conjugate(back));
        }
        if (p.Z < 0.005f)
            p.Z = 0.005f;
        return p;
    }

    private static readonly int[] Occluders = [0, 1, 2, 3, 6];

    private bool Hidden(Vector3 p)
    {
        foreach (int i in Occluders)
        {
            var (centre, back, radii) = _colliders[i];
            var o = Vector3.Transform(p - centre, back) / (radii * 0.95f);
            var dir = Vector3.Transform(_eye - p, back) / (radii * 0.95f);
            float a = Vector3.Dot(dir, dir), b = 2 * Vector3.Dot(o, dir), c = Vector3.Dot(o, o) - 1;
            float disc = (b * b) - (4 * a * c);
            if (disc < 0)
                continue;
            float t = (-b - MathF.Sqrt(disc)) / (2 * a);
            if (t > 0.001f && t < 1)
                return true;
        }
        return false;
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
            _hairFresh = true;
        }
        _hairCount = !gpu ? 1500 : _height is > 0 and < 400 ? 1800 : 3000;
        Colliders(d);
        var headSkin = _skin[Head];
        var headRot = _rot[Head];
        var root0 = Vector3.Transform(d.Roots[d.Guides[0]], headSkin);
        if (Vector3.Distance(root0, _lastRoot) > 0.6f)
            _hairFresh = true;
        _lastRoot = root0;

        int steps;
        float h;
        if (_hairFresh)
        {
            // Laid out hanging, then let fall into place.
            for (int g = 0; g < guides; g++)
            {
                int r = d.Guides[g];
                float seg = d.Lengths[r] / (Nodes - 1);
                var root = Vector3.Transform(d.Roots[r], headSkin);
                var dir = Vector3.Transform(d.RootDirs[r], headRot);
                var p = root;
                for (int k = 0; k < Nodes; k++)
                {
                    _guide[(g * Nodes) + k] = p;
                    _guideSpeed[(g * Nodes) + k] = Vector3.Zero;
                    var next = k == 0 ? dir : Vector3.Normalize((dir * 0.3f) - Vector3.UnitZ);
                    p = Collide(p + (next * seg));
                }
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

        var wind = _windWorld = Vector3.Transform(_wind, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, _poseNow[ITurn] + _spin));
        float time = _now;
        float turbulence = 0.15f + (0.45f * _energySlow) + (0.3f * _beatPulse);
        var gravity = new Vector3(0, 0, -9.8f);
        // Combed back off her face and behind her shoulders: a push toward the back of her head on the
        // hair in front of it, above the shoulders.
        var headCentre = _colliders[0].Centre;
        var headBack = Quaternion.Conjugate(headRot);
        Parallel.For(0, 8, part =>
        {
            int from = guides * part / 8, to = guides * (part + 1) / 8;
            for (int g = from; g < to; g++)
            {
                int r = d.Guides[g];
                int o = g * Nodes;
                float seg = d.Lengths[r] / (Nodes - 1);
                var root = Vector3.Transform(d.Roots[r], headSkin);
                var dir = Vector3.Transform(d.RootDirs[r], headRot);
                for (int step = 0; step < steps; step++)
                {
                    float st = time + (step * h);
                    _guide[o] = _guidePred[o] = root;
                    _guide[o + 1] = _guidePred[o + 1] = root + (dir * seg);
                    for (int k = 2; k < Nodes; k++)
                    {
                        var p = _guide[o + k];
                        var v = _guideSpeed[o + k];
                        var air = wind + (Turbulence(p, st) * turbulence);
                        var q = Vector3.Transform(p - headCentre, headBack);
                        var style = Vector3.Zero;
                        if (q.Z > -0.3f)
                        {
                            float front = Math.Clamp((0.06f - q.Y) / 0.08f, 0, 1) * Math.Clamp((q.Z + 0.3f) / 0.1f, 0, 1);
                            style = Vector3.Transform(new Vector3(MathF.Sign(q.X) * 2.5f, 9f, 0) * front, headRot);
                        }
                        v += (gravity + style + ((air - v) * 2.2f)) * h;
                        v *= 0.998f;
                        _guidePred[o + k] = p + (v * h);
                    }
                    // Stiff near the root, so it lies along her scalp before it falls.
                    for (int k = 2; k < 5; k++)
                    {
                        var along = Vector3.Normalize(_guidePred[o + k - 1] - _guidePred[o + k - 2]);
                        float stiff = k == 2 ? 0.6f : k == 3 ? 0.3f : 0.12f;
                        _guidePred[o + k] = Vector3.Lerp(_guidePred[o + k], _guidePred[o + k - 1] + (along * seg), stiff);
                    }
                    // Each piece its length again, from the root out; pushed out of her.
                    for (int k = 2; k < Nodes; k++)
                    {
                        var want = _guidePred[o + k] - _guidePred[o + k - 1];
                        float l = want.Length();
                        var placed = _guidePred[o + k - 1] + (l > 1e-6f ? want / l * seg : -Vector3.UnitZ * seg);
                        placed = Collide(placed);
                        _guideFix[o + k] = placed - _guidePred[o + k];
                        _guidePred[o + k] = placed;
                    }
                    for (int k = 2; k < Nodes; k++)
                    {
                        var fix = k + 1 < Nodes ? _guideFix[o + k + 1] : Vector3.Zero;
                        _guideSpeed[o + k] = ((_guidePred[o + k] - _guide[o + k]) / h) - (0.9f * fix / h);
                        _guide[o + k] = _guidePred[o + k];
                    }
                }
            }
        });
    }

    private Strips? _hairStrips;

    private void DrawHair(SKCanvas canvas)
    {
        var d = Dancer.Shared.Value!;
        var strips = _hairStrips ??= new Strips(Nodes, fibres: true);
        int count = _hairCount;
        strips.Begin(count);
        var headSkin = _skin[Head];
        var light = _keyLight;
        var headCentre = _colliders[0].Centre;
        float paper = _paper;
        // Dark hair on grey; paler on black. Glints and the halo shining through are near white.
        float baseTone = 0.05f + (0.3f * (1 - paper)), glintTone = 0.95f;
        float baseAlpha = 0.9f;
        var halo = _halo;
        float haloR = Math.Max(1, halo.Z);
        int every = d.Roots.Length / Math.Max(1, count);
        Parallel.For(0, 16, part =>
        {
            Span<Vector3> pts = stackalloc Vector3[Nodes];
            Span<SKPoint> screen = stackalloc SKPoint[Nodes];
            Span<float> depths = stackalloc float[Nodes];
            Span<SKColor> colours = stackalloc SKColor[Nodes];
            int from = count * part / 16, to = count * (part + 1) / 16;
            for (int s = from; s < to; s++)
            {
                int r = s * every;
                float own = Hash01((r * 7) + 1), own2 = Hash01((r * 13) + 5);
                // A few strays fly loose of their lock; the rest gather into locks toward the ends.
                bool stray = own < 0.04f;
                float gather = stray ? 0.1f : 0.8f;
                float shade = 0.8f + (0.4f * own2);
                var root = Vector3.Transform(d.Roots[r], headSkin);
                int g0 = d.GuideOf[r * 3], g1 = d.GuideOf[(r * 3) + 1], g2 = d.GuideOf[(r * 3) + 2];
                float w0 = d.GuideWeight[r * 3], w1 = d.GuideWeight[(r * 3) + 1], w2 = d.GuideWeight[(r * 3) + 2];
                var frizz = d.Frizz[r] * (stray ? 4 : 1);
                var wave = frizz.LengthSquared() > 1e-10f ? Vector3.Normalize(frizz) : Vector3.UnitX;
                bool any = false;
                for (int k = 0; k < Nodes; k++)
                {
                    float t = (float)k / (Nodes - 1);
                    var a = _guide[(g0 * Nodes) + k] - _guide[g0 * Nodes];
                    var off = (a * w0) + ((_guide[(g1 * Nodes) + k] - _guide[g1 * Nodes]) * w1) + ((_guide[(g2 * Nodes) + k] - _guide[g2 * Nodes]) * w2);
                    off = Vector3.Lerp(off, a, gather * MathF.Pow(t, 0.8f));
                    // A soft wave along it, each strand its own.
                    var p = root + off + (frizz * t * t) + (wave * (0.004f * t * MathF.Sin((k * 0.8f) + (own * 6.28f))));
                    if (k > 0)
                        p = BesideFace(OutOfHead(p, 1.04f + (0.03f * own2)));
                    pts[k] = p;
                    any |= Project(p, out float sx, out float sy, out depths[k], out _);
                    screen[k] = new SKPoint(sx, sy);
                    if (depths[k] < Close)
                        depths[k] = -1;
                }
                if (!any || depths[0] <= 0)
                    continue;
                for (int k = 0; k < Nodes; k++)
                {
                    float t = (float)k / (Nodes - 1);
                    var p = pts[k];
                    var tangent = Vector3.Normalize(pts[Math.Min(Nodes - 1, k + 1)] - pts[Math.Max(0, k - 1)]);
                    var view = Vector3.Normalize(_eye - p);
                    var normal = Vector3.Normalize(p - headCentre);
                    var half = Vector3.Normalize(light + view);
                    // Kajiya-Kay with two shifted highlights: a white one toward the root and a broader,
                    // dimmer one toward the tip (light gone through the hair and back), as real hair shows.
                    float tl = Vector3.Dot(tangent, light);
                    float diffuse = MathF.Sqrt(Math.Max(0, 1 - (tl * tl)));
                    float h1 = Vector3.Dot(Vector3.Normalize(tangent - (0.08f * normal)), half);
                    float h2 = Vector3.Dot(Vector3.Normalize(tangent + (0.12f * normal)), half);
                    float spec = (0.55f * MathF.Pow(Math.Max(0, 1 - (h1 * h1)), 40)) + (0.3f * MathF.Pow(Math.Max(0, 1 - (h2 * h2)), 9));
                    // Shadowed inside the mass and on the side away from the light; darker at the roots.
                    float occlusion = (0.35f + (0.65f * Math.Clamp((Vector3.Dot(normal, light) * 0.5f) + 0.5f, 0, 1))) * (0.45f + (0.55f * Math.Min(1, t * 4)));
                    // The halo behind her shines through the thin hair against it, most at the ends.
                    float through = 0;
                    if (halo.Z > 0)
                    {
                        float hx = (screen[k].X - halo.X) / haloR, hy = (screen[k].Y - halo.Y) / haloR;
                        float edge = 1 - Math.Abs(Vector3.Dot(normal, view));
                        through = MathF.Exp(-((hx * hx) + (hy * hy)) * 2.4f) * edge * edge * (0.15f + (0.85f * t * t)) * (1 - (0.5f * Math.Abs(Vector3.Dot(tangent, view))));
                    }
                    float tone = (baseTone * shade * (0.4f + (0.6f * diffuse)) * occlusion) + (glintTone * spec * occlusion) + (0.85f * through);
                    float fade = Hidden(p) ? 0 : Math.Min(1, 0.25f + (t * 6)) * (1 - (0.5f * t * t * t * t));
                    colours[k] = Grey(Math.Min(1, tone), Math.Min(1, baseAlpha * fade * (1 + (0.4f * spec) + (0.6f * through))));
                }
                // A lock some millimetres across, so wider on the screen the nearer it is; thinning to the tip.
                float width = Math.Clamp(0.0042f * _focal / depths[0], 0.9f, 8f) * (stray ? 0.45f : 1);
                strips.Strand(s, screen, depths, colours, width, taper: 0.75f);
            }
        });
        strips.Draw(canvas, SKBlendMode.SrcOver);
    }

    /// <summary>Hair kept beside her face and off it: a point in front of her face, below her brow,
    /// moved out to the side it is on.</summary>
    private Vector3 BesideFace(Vector3 p)
    {
        var q = Vector3.Transform(p - _faceFrom, _faceBack);
        if (q.Y > 0.01f || q.Z < -0.2f || q.Z > 0.07f)
            return p;
        // Wider down at her jaw and neck than at her temples.
        float edge = 0.072f + (0.02f * Math.Clamp(-q.Z / 0.15f, 0, 1));
        float fromFront = Math.Clamp((0.01f - q.Y) / 0.03f, 0, 1) * Math.Clamp((0.07f - q.Z) / 0.03f, 0, 1);
        if (Math.Abs(q.X) >= edge)
            return p;
        float x = q.X >= 0 ? edge : -edge;
        q.X += (x - q.X) * fromFront;
        // And back, behind the line of her eyes.
        if (q.Y < -0.03f)
            q.Y += (-0.03f - q.Y) * fromFront;
        return _faceFrom + Vector3.Transform(q, Quaternion.Conjugate(_faceBack));
    }

    private Vector3 _faceFrom;
    private Quaternion _faceBack = Quaternion.Identity;

    private Vector3 OutOfHead(Vector3 p, float layer = 1)
    {
        var (centre, back, radii) = _colliders[0];
        radii *= layer;
        var local = Vector3.Transform(p - centre, back) / radii;
        float l = local.Length();
        return l < 1 && l > 1e-5f ? centre + Vector3.Transform(local / l * radii, Quaternion.Conjugate(back)) : p;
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

    /// <summary>Fine lines - hairs, threads - drawn as strips a pixel or so wide, soft at their sides,
    /// in batches of as many as 16-bit indices reach.</summary>
    private sealed class Strips
    {
        private readonly int _nodes, _perBatch;
        private readonly ushort[] _indices;
        private readonly List<(SKPoint[] P, SKPoint[] T, SKColor[] C)> _batches = [];
        private int _strands = -1;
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
            _perBatch = 65000 / (2 * nodes);
            _indices = new ushort[_perBatch * (nodes - 1) * 6];
            int i = 0;
            for (int s = 0; s < _perBatch; s++)
            {
                for (int k = 0; k < nodes - 1; k++)
                {
                    int v = (s * nodes * 2) + (k * 2);
                    _indices[i++] = (ushort)v;
                    _indices[i++] = (ushort)(v + 1);
                    _indices[i++] = (ushort)(v + 3);
                    _indices[i++] = (ushort)v;
                    _indices[i++] = (ushort)(v + 3);
                    _indices[i++] = (ushort)(v + 2);
                }
            }
        }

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
            if (strands != _strands)
            {
                // Each batch just big enough: the last one only as long as the strands left for it,
                // as Skia works through every vertex it is given.
                _batches.Clear();
                _lastIndices = null;
                for (int left = strands; left > 0; left -= _perBatch)
                {
                    int n = Math.Min(left, _perBatch) * _nodes * 2;
                    var t = new SKPoint[n];
                    int first = strands - left;
                    for (int v = 0; v < n; v++)
                    {
                        float along = (float)(v / 2 % _nodes) / (_nodes - 1);
                        if (_fibres)
                        {
                            int kind = (first + (v / (_nodes * 2))) % FibreKinds;
                            t[v] = new SKPoint(0.5f + (along * (FibreLength - 1)), (kind * FibreWidth) + ((v & 1) == 0 ? 0.5f : FibreWidth - 0.5f));
                        }
                        else
                        {
                            t[v] = new SKPoint(0.5f + (3f * along), (v & 1) == 0 ? 0 : 32);
                        }
                    }
                    _batches.Add((new SKPoint[n], t, new SKColor[n]));
                }
                int rest = strands % _perBatch;
                if (rest != 0)
                    _lastIndices = _indices[..(rest * (_nodes - 1) * 6)];
            }
            _strands = strands;
        }

        private ushort[]? _lastIndices;

        public void Strand(int s, ReadOnlySpan<SKPoint> screen, ReadOnlySpan<float> depths, Func<int, SKColor> colour, float width)
        {
            Span<SKColor> colours = stackalloc SKColor[_nodes];
            for (int k = 0; k < _nodes; k++)
                colours[k] = colour(k);
            Strand(s, screen, depths, colours, width);
        }

        public void Strand(int s, ReadOnlySpan<SKPoint> screen, ReadOnlySpan<float> depths, ReadOnlySpan<SKColor> colours, float width, float taper = 0)
        {
            var (p, _, c) = _batches[s / _perBatch];
            int o = (s % _perBatch) * _nodes * 2;
            if (screen.Length == 0)
            {
                for (int v = 0; v < _nodes * 2; v++)
                {
                    p[o + v] = default;
                    c[o + v] = default;
                }
                return;
            }
            float half = width / 2 * 1.6f;
            for (int k = 0; k < _nodes; k++)
            {
                var a = screen[Math.Max(0, k - 1)];
                var b = screen[Math.Min(_nodes - 1, k + 1)];
                float dx = b.X - a.X, dy = b.Y - a.Y, l = MathF.Sqrt((dx * dx) + (dy * dy));
                float f = (float)k / (_nodes - 1), across = half * (1 - (taper * f * f)) * (taper > 0 ? 0.45f + (0.55f * Math.Min(1, f * 5)) : 1);
                float nx = l > 1e-4f ? -dy / l * across : 0, ny = l > 1e-4f ? dx / l * across : 0;
                var at = screen[k];
                bool shown = depths[k] > 0 && depths[Math.Max(0, k - 1)] > 0 && depths[Math.Min(_nodes - 1, k + 1)] > 0;
                p[o + (2 * k)] = new SKPoint(at.X + nx, at.Y + ny);
                p[o + (2 * k) + 1] = new SKPoint(at.X - nx, at.Y - ny);
                var colour = shown ? colours[k] : SKColors.Transparent;
                c[o + (2 * k)] = c[o + (2 * k) + 1] = colour;
            }
        }

        public void Strand(int s, ReadOnlySpan<SKPoint> screen, ReadOnlySpan<float> depths, SKColor[]? colours, float width) =>
            Strand(s, screen, depths, colours is null ? ReadOnlySpan<SKColor>.Empty : colours, width);

        public void Draw(SKCanvas canvas, SKBlendMode blend)
        {
            int batches = (_strands + _perBatch - 1) / _perBatch;
            using var shader = (_fibres ? Fibres : Profile).Value.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = shader, BlendMode = blend, FilterQuality = _fibres ? SKFilterQuality.Medium : SKFilterQuality.Low };
            for (int b = 0; b < batches; b++)
            {
                var (p, t, c) = _batches[b];
                using var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, p, t, c, b == batches - 1 && _lastIndices is not null ? _lastIndices : _indices);
                canvas.DrawVertices(vertices, SKBlendMode.Modulate, paint);
            }
        }
    }

    // The contour lines over her: fine bright rings on her dark skin. The coordinate's x is how far
    // along the rings, its y how lit she is there. SkiaSharp 2.88's shading language: no smoothstep.
    private const string LinesSource = """
        uniform float strength;

        half4 main(float2 p) {
            float shade = clamp(p.y, 0.0, 1.0);
            float f = fract(p.x);
            float d = min(f, 1.0 - f);
            float line = clamp(1.0 - d / 0.075, 0.0, 1.0);
            line = line * line;
            float c = shade + line * strength * (0.25 + 0.75 * (1.0 - shade));
            return half4(half3(c * 0.97, c * 0.98, c), 1.0);
        }
        """;

    // ---------------------------------------------------------------------------------------------

    /// <summary>The dancer, from the resource Face.dancer.bin.gz (3d-objects/export-dancer.py).</summary>
    private sealed class Dancer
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
        public int[] Guides = [], GuideOf = [];
        public float[] GuideWeight = [];

        /// <summary>Her proportions: each bone's length and thickness against the model's. A grown
        /// dancer's long line: body and limbs a quarter longer and a tenth slimmer, head as it is.</summary>
        private static (float Long, float Wide) Shape(int bone) => bone switch
        {
            Head => (1, 1),
            Neck => (1.12f, 0.92f),
            HandL or HandR or FootL or FootR => (1.1f, 0.92f),
            ToesL or ToesR => (1.05f, 0.92f),
            _ => (1.25f, 0.9f),
        };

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

        /// <summary>Her breasts made <paramref name="scale"/> times as large, each about a point on her
        /// chest wall behind its tip, fading out into her chest around it; and lifted by
        /// <paramref name="lift"/> of their height, the tips raised a little more than the base.</summary>
        private void Bust(float scale, float lift)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                // The tip: the foremost point of her chest on this side.
                int tip = -1;
                for (int i = 0; i < Points.Length; i++)
                {
                    var p = Points[i];
                    if (p.X * side < 0.03f || p.X * side > 0.16f || p.Z < 1.08f || p.Z > 1.36f || BoneA[i] > Chest)
                        continue;
                    if (tip < 0 || p.Y < Points[tip].Y)
                        tip = i;
                }
                if (tip < 0)
                    continue;
                var centre = Points[tip] + new Vector3(-0.004f * side, 0.065f, 0.012f);
                for (int i = 0; i < Points.Length; i++)
                {
                    if (BoneA[i] > Chest || (Weight[i] > 0 && BoneB[i] > Neck))
                        continue;
                    var rel = Points[i] - centre;
                    float dist = rel.Length();
                    float near = 1 - Math.Clamp((dist - 0.08f) / 0.045f, 0, 1);
                    float before = Math.Clamp(((-rel.Y) / 0.03f) + 0.4f, 0, 1);
                    float f = near * near * (3 - (2 * near)) * before;
                    if (f > 0)
                    {
                        var p = centre + (rel * (1 + ((scale - 1) * f)));
                        // About 15 cm tall: lifted by its share of that, the front tilted up as well.
                        p.Z += f * lift * (0.15f + (1.2f * Math.Max(0, -rel.Y)));
                        Points[i] = p;
                    }
                }
            }
        }

        /// <summary>Gives her the new proportions: bones, skin, feet, eyes, jaw and hair roots.</summary>
        private void Reshape()
        {
            Bust(1.25f, 0.1f);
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
            var moved = (Vector3[])_shapedStart.Clone();
            // Kept for Map: the model's own starts, so points given later in its terms still map.
            _modelStart = (Vector3[])Start.Clone();
            Array.Copy(moved, Start, Bones);
        }

        private Vector3[]? _modelStart;

        private static Dancer? Load()
        {
            try
            {
                var assembly = typeof(Dancer).Assembly;
                using var raw = assembly.GetManifestResourceStream("Face.dancer.bin.gz");
                if (raw is null)
                {
                    Failure = "no Face.dancer.bin.gz among " + assembly.GetManifestResourceNames().Length + " resources ("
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
                    Failure = $"Face.dancer.bin.gz unpacked to {unpacked.Length} bytes starting {Convert.ToHexString(magic)}, not MPD1";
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
                d.Reshape();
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
        }
    }
}
