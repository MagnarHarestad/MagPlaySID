using System.IO.Compression;
using System.Numerics;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// A woman's face, close up, as glowing white dots on black: lit from the left, so the right of her
/// face is black but for its highlights and her white eyes, her long hair blown about by a wind. She
/// drifts from side to side, turning her head the way she goes, the hair streaming the other way.
/// The music moves her: she smiles with lively, bright music, frowns with dark heavy bass, raises her
/// brows when it suddenly swells, nods on beats, blinks and glances about - faster when it is busy.
/// A camera moves slowly in and out, from her eyes to her whole figure, when the music's mood changes.
/// The figure is Blender Studio's realistic female base mesh (CC0), as dots: 3d-objects/export-face.py.
/// Drawn as many small glowing quads in a few batches, with or without the graphics card.
/// </summary>
internal sealed class FaceView : ShaderMeterView
{
    protected override SKRuntimeEffect? Effect => null;

    private const int Nodes = 34;          // dots along a hair
    private const int Batch = 4096;        // dots drawn in one go

    // --- the music, as she feels it ---
    private double _time = double.NaN;
    private readonly Random _random = new(7);
    private float _energyFast, _energySlow, _energyLong, _bright, _brightLong, _bassSlow, _highSlow, _lively, _lastBeat;
    private readonly Queue<double> _beats = new();
    private float _smile, _brow, _jaw, _nod;
    private double _blinkAt = -10, _nextBlink = 2, _nextSaccade;
    private Vector2 _gaze, _gazeTarget;
    private double _drift;
    private float _headYaw, _headPitch, _headRoll;
    private Vector3 _wind = new(0, 0.6f, 0);
    private Vector3 _pose, _poseVelocity, _poseTarget;
    private double _nextPose;
    private float _lastPoseBeat;

    // --- her hair's swing: trailing her head's turns, past and back, as heavy hair does ---
    private Vector3 _swing, _swingVelocity, _lastPoseVelocity;

    // --- the camera: extent seen (log), focus x y z, yaw, pitch, side; each eased in two steps ---
    private readonly float[] _camera = new float[7], _cameraMid = new float[7], _cameraTarget = new float[7];
    private int _shot = -1;
    private double _shotAt;
    private float _lastHeight;

    private static readonly (float Extent, Vector3 Focus)[] Shots =
    [
        (0.20f, new(0, -0.10f, 1.527f)),   // her eyes
        (0.32f, new(0, -0.06f, 1.515f)),   // her face
        (0.58f, new(0, -0.02f, 1.47f)),    // head and hair
        (1.00f, new(0, -0.01f, 1.33f)),    // to the waist
        (2.05f, new(0, -0.01f, 0.88f)),    // all of her
    ];

    protected override bool DrawSelf(SKCanvas canvas, GRContext? gpu, float width, float height, Look look)
    {
        canvas.DrawColor(SKColors.Black);
        if (Figure.Shared.Value is not { } figure)
        {
            Say(canvas, "The face could not be read: " + (Figure.Failure ?? "no Face.face.bin.gz in the program"));
            return true;
        }
        try
        {
            Think(look, height);
            // Something gone wrong in her motion - a NaN would leave her black for good: started afresh.
            if (!float.IsFinite(_headYaw) || !float.IsFinite(_camera[0]) || !float.IsFinite(_wind.X) || !float.IsFinite(_smile))
            {
                Restart();
                Think(look, height);
            }
            Paint(canvas, figure, width, height, look, gpu is null ? 3 : height < 400 ? 2 : 1);
        }
        catch (Exception ex)
        {
            // Said on the meter, and written down once, rather than a black meter and no word why.
            Say(canvas, "The face meter failed: " + ex.GetType().Name + ": " + ex.Message);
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

    /// <summary>Her motion back as at the start.</summary>
    private void Restart()
    {
        _time = double.NaN;
        _energyFast = _energySlow = _energyLong = _bright = _brightLong = _bassSlow = _highSlow = _lively = _lastBeat = 0;
        _smile = _brow = _jaw = _nod = 0;
        _gaze = _gazeTarget = Vector2.Zero;
        _drift = 0;
        _headYaw = _headPitch = _headRoll = 0;
        _wind = new(0, 0.6f, 0);
        _pose = _poseVelocity = _poseTarget = Vector3.Zero;
        _nextPose = 0;
        _swing = _swingVelocity = _lastPoseVelocity = Vector3.Zero;
        Array.Clear(_camera);
        Array.Clear(_cameraMid);
        Array.Clear(_cameraTarget);
    }

    private static void Approach(ref float value, float wanted, float seconds, float dt) =>
        value += (wanted - value) * (1 - MathF.Exp(-dt / Math.Max(seconds, 1e-3f)));

    private float Random(float from, float to) => from + ((to - from) * (float)_random.NextDouble());

    // ---------------------------------------------------------------------------------------------
    // What the music makes her do.

    private void Think(Look look, float height)
    {
        double t = look.Time;
        bool fresh = double.IsNaN(_time) || t < _time - 0.5;
        float dt = fresh ? 0 : (float)Math.Clamp(t - _time, 0, 0.1);
        _time = t;
        if (fresh)
        {
            _beats.Clear();
            _nextPose = t + 2;
            _nextBlink = t + 1.5;
            _nextSaccade = t;
            _shotAt = t;
            ChooseShot(height, 1, true);
        }
        else if (height < 260 != _lastHeight < 260 || (height >= 420) != (_lastHeight >= 420))
            ChooseShot(height, _shot, false);
        _lastHeight = height;

        float energy = (look.Bass + look.Mid + look.High) / 3;
        Approach(ref _energyFast, energy, 0.15f, dt);
        Approach(ref _energySlow, energy, 1.5f, dt);
        Approach(ref _energyLong, energy, 14f, dt);
        float bright = look.High - (0.5f * look.Bass);
        Approach(ref _bright, bright, 2f, dt);
        Approach(ref _brightLong, bright, 16f, dt);
        Approach(ref _bassSlow, look.Bass, 0.8f, dt);
        Approach(ref _highSlow, look.High, 0.8f, dt);
        if (look.Beat > _lastBeat + 0.3f)
            _beats.Enqueue(t);
        _lastBeat = look.Beat;
        while (_beats.Count > 0 && _beats.Peek() < t - 6)
            _beats.Dequeue();
        Approach(ref _lively, Math.Clamp(_beats.Count / 6f / 2.2f, 0, 1), 2f, dt);

        // Her face.
        float dark = Math.Clamp(_bassSlow - _highSlow - 0.15f, 0, 1);
        float smile = 0.05f + (0.6f * _lively) + (0.6f * (_bright - 0.1f)) + (0.3f * _energySlow) - (0.9f * dark);
        Approach(ref _smile, Math.Clamp(smile, -0.6f, 1f), 1.2f, dt);
        float swell = Math.Clamp((_energyFast - _energySlow) * 4, 0, 1);
        float brow = swell - (0.8f * dark);
        Approach(ref _brow, brow, brow > _brow ? 0.2f : 1.1f, dt);
        Approach(ref _jaw, Math.Clamp((0.45f * look.Mid * (0.4f + energy)) + (0.25f * look.Beat * energy), 0, 0.8f), 0.07f, dt);
        Approach(ref _nod, look.Beat * (0.3f + energy), 0.08f, dt);
        if (t >= _nextBlink)
        {
            _blinkAt = t;
            _nextBlink = t + Random(1.5f, 6f - (2.5f * _energySlow));
        }
        if (t >= _nextSaccade)
        {
            _gazeTarget = _random.NextDouble() < 0.45
                ? new(-_headYaw * 0.8f, 0.02f)                    // at you
                : new(Random(-0.38f, 0.38f), Random(-0.16f, 0.2f));
            _nextSaccade = t + Random(0.35f, 2.6f - (1.6f * _energySlow));
        }
        _gaze += (_gazeTarget - _gaze) * (1 - MathF.Exp(-dt / 0.035f));

        // Drifting slowly from side to side, the wind against her.
        _drift += dt * (0.03 + (0.04 * _energySlow)) * 2 * Math.PI;
        float going = MathF.Cos((float)_drift);
        float ft = (float)t;

        // Her head goes from pose to pose as a person's does: eased there by a spring, a little past
        // and back - bowed and slow when the music is calm or dark, turning and tossing when it is lively.
        bool beatNow = look.Beat > 0.95f && _lastPoseBeat <= 0.95f;
        _lastPoseBeat = look.Beat;
        if (t >= _nextPose || (beatNow && _energySlow > 0.45f && _random.NextDouble() < 0.12))
        {
            _poseTarget = ChoosePose(dark);
            _nextPose = t + (Random(2.4f, 6.5f) * (1.25f - (0.6f * _energySlow)));
        }
        if (beatNow)
            _poseVelocity.Y += 0.22f * (0.25f + energy);       // a nod, given as a push: she follows it through
        float stiffness = 1.5f + (1.9f * _energySlow);
        for (float left = dt; left > 1e-5f; left -= 1 / 120f)
        {
            float h = Math.Min(left, 1 / 120f);
            var aim = _poseTarget + new Vector3(0.12f * going, 0, -0.04f * going);
            var pull = (stiffness * stiffness * (aim - _pose)) - (2 * 0.72f * stiffness * _poseVelocity);
            _poseVelocity += pull * h;
            _pose += _poseVelocity * h;
        }
        _headYaw = _pose.X + (0.2f * _gaze.X);
        _headPitch = _pose.Y - (0.1f * _gaze.Y) - (0.03f * _brow);
        _headRoll = _pose.Z;

        float gust = 0.35f + (0.8f * look.Bass) + (0.6f * look.Beat) + (0.2f * MathF.Sin(ft * 1.3f));
        var wind = new Vector3((-going * gust) + (0.25f * MathF.Sin((ft * 0.31f) + 2)), 0.35f + (0.2f * MathF.Sin(ft * 0.23f)), (0.2f * look.Bass) + (0.2f * look.Beat));
        _wind += (wind - _wind) * (1 - MathF.Exp(-dt / 0.4f));

        // The hair trails her head: a turn throws it the other way, then it swings back and settles.
        var turned = _poseVelocity - _lastPoseVelocity;
        _lastPoseVelocity = _poseVelocity;
        // yaw turns her face to +x: the hair is thrown to -x; a nod down throws it forward-up, a toss back.
        _swingVelocity += new Vector3(-turned.X * 1.1f, turned.Y * 0.5f, MathF.Abs(turned.X) * 0.3f);
        for (float left = dt; left > 1e-5f; left -= 1 / 120f)
        {
            float h = Math.Min(left, 1 / 120f);
            const float swingStiffness = 4.2f;
            _swingVelocity += ((-swingStiffness * swingStiffness * _swing) - (2 * 0.35f * swingStiffness * _swingVelocity)) * h;
            _swing += _swingVelocity * h;
        }
        _swing = Vector3.Clamp(_swing, new Vector3(-1.2f), new Vector3(1.2f));

        // A new shot when the music's mood turns, else now and then; the camera eases there slowly.
        float turn = MathF.Abs(_energySlow - _energyLong) + (0.7f * MathF.Abs(_bright - _brightLong));
        if ((turn > 0.14f && t - _shotAt > 9) || t - _shotAt > 32)
        {
            ChooseShot(height, -1, false);
            _shotAt = t;
            _energyLong += (_energySlow - _energyLong) * 0.6f;
            _brightLong += (_bright - _brightLong) * 0.6f;
        }
        float slow = 1.7f;
        for (int i = 0; i < _camera.Length; i++)
        {
            Approach(ref _cameraMid[i], _cameraTarget[i], slow, dt);
            Approach(ref _camera[i], _cameraMid[i], slow, dt);
        }
    }

    /// <summary>Where her head goes next: yaw, pitch (down), roll.</summary>
    private Vector3 ChoosePose(float dark)
    {
        float calm = 1 - Math.Clamp(_energySlow * 1.6f, 0, 1);
        float side = _random.NextDouble() < 0.5 ? -1 : 1;
        float[] weights = [2, 2, 1 + (2 * calm) + (2 * dark), 0.3f + (2.5f * (1 - calm)), 1.2f];
        float pick = Random(0, weights.Sum());
        int kind = 0;
        while (kind < weights.Length - 1 && pick > weights[kind])
            pick -= weights[kind++];
        return kind switch
        {
            0 => new(Random(-0.12f, 0.12f), Random(-0.04f, 0.06f), Random(-0.06f, 0.06f)),             // at you
            1 => new(side * Random(0.3f, 0.55f), Random(-0.05f, 0.1f), side * Random(0, 0.1f)),        // turned away
            2 => new(Random(-0.3f, 0.3f), Random(0.25f, 0.45f), Random(-0.15f, 0.15f)),                 // bowed
            3 => new(Random(-0.25f, 0.25f), Random(-0.3f, -0.15f), Random(-0.12f, 0.12f)),              // thrown back
            _ => new(Random(-0.2f, 0.2f), Random(0, 0.1f), side * Random(0.14f, 0.24f)),                // tilted
        };
    }

    private void ChooseShot(float height, int shot, bool jump)
    {
        int allowed = height < 260 ? 3 : height < 420 ? 4 : 5;
        if (shot < 0 || shot >= allowed)
        {
            int was = _shot;
            do
                shot = _random.Next(allowed);
            while (shot == was && allowed > 1);
        }
        _shot = shot;
        var (extent, focus) = Shots[shot];
        float turnable = shot == 4 ? 0.3f : 0.5f;
        float[] target = [MathF.Log(extent), focus.X, focus.Y, focus.Z, Random(-turnable, turnable), Random(-0.06f, 0.1f), Random(-0.16f, 0.16f)];
        target.CopyTo(_cameraTarget, 0);
        if (jump)
        {
            target.CopyTo(_cameraMid, 0);
            target.CopyTo(_camera, 0);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Drawing.

    private readonly SKPoint[] _positions = new SKPoint[Batch * 4];
    private readonly SKColor[] _colours = new SKColor[Batch * 4];
    private int _count;
    private SKCanvas? _canvas;
    private SKPaint? _paint;
    private float _width, _height;

    private static readonly ushort[] Indices = MakeIndices();
    private static readonly SKPoint[] Corners = MakeCorners();
    private static readonly Lazy<SKImage> Sprite = new(MakeSprite);
    private const int SpriteSize = 64;

    private static ushort[] MakeIndices()
    {
        var indices = new ushort[Batch * 6];
        for (int q = 0; q < Batch; q++)
        {
            int v = q * 4, i = q * 6;
            indices[i] = (ushort)v;
            indices[i + 1] = (ushort)(v + 1);
            indices[i + 2] = (ushort)(v + 2);
            indices[i + 3] = (ushort)v;
            indices[i + 4] = (ushort)(v + 2);
            indices[i + 5] = (ushort)(v + 3);
        }
        return indices;
    }

    private static SKPoint[] MakeCorners()
    {
        var corners = new SKPoint[Batch * 4];
        for (int q = 0; q < Batch; q++)
        {
            corners[q * 4] = new(0, 0);
            corners[(q * 4) + 1] = new(SpriteSize, 0);
            corners[(q * 4) + 2] = new(SpriteSize, SpriteSize);
            corners[(q * 4) + 3] = new(0, SpriteSize);
        }
        return corners;
    }

    /// <summary>One glowing dot: a bright core in a soft halo.</summary>
    private static SKImage MakeSprite()
    {
        var info = new SKImageInfo(SpriteSize, SpriteSize, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = new byte[SpriteSize * SpriteSize * 4];
        for (int y = 0; y < SpriteSize; y++)
        {
            for (int x = 0; x < SpriteSize; x++)
            {
                float dx = ((x + 0.5f) / SpriteSize * 2) - 1, dy = ((y + 0.5f) / SpriteSize * 2) - 1;
                float r = MathF.Sqrt((dx * dx) + (dy * dy));
                float a = r >= 1 ? 0 : (MathF.Exp(-(r / 0.28f) * (r / 0.28f)) * 0.95f) + (MathF.Exp(-(r / 0.5f) * (r / 0.5f)) * 0.22f * (1 - r));
                byte v = (byte)Math.Clamp(a * 255, 0, 255);
                int i = ((y * SpriteSize) + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = v;
            }
        }
        return SKImage.FromPixelCopy(info, pixels);
    }

    // The camera and the light, for this picture: set before the dots are worked out, read by all.
    private Vector3 _eye, _right, _up, _forward, _key, _rimLight, _half, _neck, _headCentre;
    private float _focal, _cx, _cy, _lid, _jawCos, _jawSin, _now;
    private Rotation3 _head;
    private int _stride;

    /// <summary>Dots worked out by one thread: where on the screen, how big, what colour.</summary>
    private sealed class Dots(int capacity)
    {
        public readonly float[] X = new float[capacity], Y = new float[capacity], R = new float[capacity];
        /// <summary>Where a streak (a piece of a hair) ends; NaN for a round dot.</summary>
        public readonly float[] X2 = new float[capacity], Y2 = new float[capacity];
        public readonly SKColor[] C = new SKColor[capacity];
        public int Count;
    }

    private const int Parts = 12;
    private Dots[]? _dots;

    /// <summary>Where <paramref name="p"/> is on the screen, and how many pixels a metre is there;
    /// false behind the camera.</summary>
    private bool Project(Vector3 p, out float x, out float y, out float scale)
    {
        var d = p - _eye;
        float z = Vector3.Dot(d, _forward);
        if (z < 0.05f)
        {
            x = y = scale = 0;
            return false;
        }
        scale = _focal / z;
        x = _cx + (Vector3.Dot(d, _right) * scale);
        y = _cy - (Vector3.Dot(d, _up) * scale);
        return true;
    }

    private void Dot(Dots into, Vector3 p, float worldRadius, float alpha, byte r = 255, byte g = 255, byte b = 255)
    {
        if (alpha >= 0.02f && Project(p, out float x, out float y, out float scale))
            Add(into, x, y, float.NaN, 0, Math.Clamp(worldRadius * scale, 0.5f, 3.6f) * 2.4f, alpha, r, g, b);
    }

    private void Add(Dots into, float x, float y, float x2, float y2, float radius, float alpha, byte r, byte g, byte b)
    {
        if (x < -radius || y < -radius || x > _width + radius || y > _height + radius || into.Count == into.X.Length)
            return;
        int i = into.Count++;
        into.X[i] = x;
        into.Y[i] = y;
        into.X2[i] = x2;
        into.Y2[i] = y2;
        into.R[i] = radius;
        into.C[i] = new SKColor(r, g, b, (byte)Math.Min(255, alpha * 255));
    }

    private void Flush()
    {
        if (_count == 0 || _canvas is null || _paint is null)
            return;
        for (int v = _count * 4; v < _positions.Length; v++)
        {
            _positions[v] = default;
            _colours[v] = SKColors.Transparent;
        }
        using var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, _positions, Corners, _colours, Indices);
        _canvas.DrawVertices(vertices, SKBlendMode.Modulate, _paint);
        _count = 0;
    }

    private void Paint(SKCanvas canvas, Figure figure, float width, float height, Look look, int stride)
    {
        _width = width;
        _height = height;
        _stride = stride;
        float wide = width / height;

        // The camera.
        float extent = MathF.Exp(_camera[0]);
        var focus = new Vector3(_camera[1], _camera[2], _camera[3]);
        float yaw = _camera[4], pitch = _camera[5];
        // She drifts across: further in a wide picture, and less when close (her face must stay in it).
        float across = MathF.Sin((float)_drift) * extent * Math.Min(0.32f * wide, 0.5f) * (extent < 0.25f ? 0.5f : 1);
        focus.X -= across;
        _focal = 1.25f * height;
        float distance = extent * 1.25f;
        _forward = new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Cos(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch));
        _right = Vector3.Normalize(Vector3.Cross(_forward, Vector3.UnitZ));
        _up = Vector3.Cross(_right, _forward);
        _eye = focus - (_forward * distance);
        _cx = (width / 2) + (_camera[6] * width * 0.5f * Math.Min(1, wide / 1.8f));
        _cy = height / 2;

        // Light from the left and a little above, a rim of light from behind on the right.
        _key = Vector3.Normalize((-0.95f * _right) + (0.45f * _up) - (0.3f * _forward));
        _rimLight = Vector3.Normalize((0.85f * _right) + (0.25f * _up) + (0.6f * _forward));
        _half = Vector3.Normalize(_key - _forward);

        // Her head, turned about her neck; her lids and jaw.
        _head = Rotation(_headYaw, _headPitch, _headRoll);
        _neck = figure.Neck;
        _headCentre = _neck + Apply(_head, new Vector3(0, -0.035f, 1.55f) - _neck);
        _now = look.Time;
        double since = _time - _blinkAt;
        float blink = since is >= 0 and < 0.17 ? 1 - MathF.Abs(((float)since / 0.085f) - 1) : 0;
        _lid = Math.Max(blink, 0.3f * Math.Max(0, _smile));
        float jawAngle = 0.2f * _jaw;
        _jawCos = MathF.Cos(jawAngle);
        _jawSin = MathF.Sin(jawAngle);

        // The dots, worked out on all the processor's cores: skin in some parts, hair in the others.
        if (_dots is null)
        {
            _dots = new Dots[Parts + 1];
            int skinEach = (figure.Points.Length / (Parts / 2)) + 1, hairEach = ((figure.Roots.Length / (Parts / 2)) + 1) * Nodes;
            for (int i = 0; i < Parts; i++)
                _dots[i] = new Dots(i < Parts / 2 ? skinEach : hairEach);
            _dots[Parts] = new Dots(512);
        }
        var dots = _dots;
        Parallel.For(0, Parts + 1, part =>
        {
            var into = dots[part];
            into.Count = 0;
            if (part == Parts)
            {
                Eyes(into, figure);
                return;
            }
            int half = Parts / 2;
            if (part < half)
            {
                int each = (figure.Points.Length / half) + 1;
                Skin(into, figure, part * each, Math.Min(figure.Points.Length, (part + 1) * each));
            }
            else
            {
                int each = (figure.Roots.Length / half) + 1;
                Hair(into, figure, (part - half) * each, Math.Min(figure.Roots.Length, (part - half + 1) * each));
            }
        });

        // Then drawn, a batch at a time.
        _canvas = canvas;
        using var sprite = Sprite.Value.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = sprite, BlendMode = SKBlendMode.Plus, IsAntialias = false, FilterQuality = SKFilterQuality.Low };
        _paint = paint;
        _count = 0;
        foreach (var part in dots)
        {
            for (int i = 0; i < part.Count; i++)
            {
                float x = part.X[i], y = part.Y[i], r = part.R[i], x2 = part.X2[i];
                int v = _count * 4;
                if (float.IsNaN(x2))
                {
                    _positions[v] = new(x - r, y - r);
                    _positions[v + 1] = new(x + r, y - r);
                    _positions[v + 2] = new(x + r, y + r);
                    _positions[v + 3] = new(x - r, y + r);
                }
                else
                {
                    // A streak: the glow stretched from one point to the next.
                    float dx = x2 - x, dy = part.Y2[i] - y, length = MathF.Max(1e-3f, MathF.Sqrt((dx * dx) + (dy * dy)));
                    float ux = dx / length * r, uy = dy / length * r;
                    _positions[v] = new(x - ux + uy, y - uy - ux);
                    _positions[v + 1] = new(x2 + ux + uy, part.Y2[i] + uy - ux);
                    _positions[v + 2] = new(x2 + ux - uy, part.Y2[i] + uy + ux);
                    _positions[v + 3] = new(x - ux - uy, y - uy + ux);
                }
                _colours[v] = _colours[v + 1] = _colours[v + 2] = _colours[v + 3] = part.C[i];
                if (++_count == Batch)
                    Flush();
            }
        }
        Flush();
        _canvas = null;
        _paint = null;
    }

    private void Skin(Dots into, Figure figure, int from, int to)
    {
        var points = figure.Points;
        var normals = figure.Normals;
        var weights = figure.Weights;
        var kinds = figure.Kinds;
        float time = _now;
        for (int i = from; i < to; i += _stride)
        {
            var p = points[i];
            var n = normals[i];
            int kind = kinds[i];
            int w = i * 7;
            float worldRadius = 0.0010f, strength = 1;
            if (kind == 3)
            {
                // The skirt, swinging in the wind.
                float down = weights[w] / 255f, reach = MathF.Pow(down, 1.6f);
                float around = MathF.Atan2(p.X, -(p.Y + 0.01f));
                float ripple = 1 + (0.05f * down * MathF.Sin((3 * around) - (2.1f * time)));
                p = new Vector3(p.X * ripple, ((p.Y + 0.01f) * ripple) - 0.01f, p.Z);
                p += new Vector3((_wind.X * 0.09f * reach) + (0.012f * down * MathF.Sin((2 * around) + (1.3f * time))), _wind.Y * 0.03f * reach, 0);
                worldRadius = 0.0034f;
                strength = 0.6f;
            }
            else if (kind != 0)
            {
                worldRadius = 0.0016f;
                strength = kind == 2 ? 0.4f : 0.55f;
            }
            else
            {
                // The mesh's own eyeballs: the eyes are drawn by themselves.
                if (Vector3.DistanceSquared(p, figure.Eyes[0]) < figure.EyeHole || Vector3.DistanceSquared(p, figure.Eyes[1]) < figure.EyeHole)
                    continue;
                p += Expression(p, weights, w, figure.Jaw);
            }
            float onHead = weights[w] / 255f;
            if (kind != 3 && onHead > 0)
            {
                p = Vector3.Lerp(p, _neck + Apply(_head, p - _neck), onHead);
                n = Vector3.Lerp(n, Apply(_head, n), onHead);
            }
            // Only what faces the camera; lit as a drawing is.
            var view = Vector3.Normalize(_eye - p);
            float facing = Vector3.Dot(n, view);
            if (facing < -0.05f)
                continue;
            float lambert = Vector3.Dot(n, _key);
            float lit = Ease((lambert - 0.12f) / 0.16f);
            float shine = MathF.Pow(Math.Max(0, Vector3.Dot(n, _half)), 28);
            float rim = Math.Max(0, Vector3.Dot(n, _rimLight)) * MathF.Pow(1 - Math.Max(0, facing), 2);
            float alpha = ((0.85f * lit) + (0.8f * shine) + (0.7f * rim)) * strength;
            Dot(into, p, worldRadius, alpha, 235, 242, 255);
        }
    }

    private static float Ease(float x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - (2 * x));
    }

    /// <summary>How far a point of her face moves with her smile, jaw, brows and lids.</summary>
    private Vector3 Expression(Vector3 p, byte[] weights, int w, Vector3 jaw)
    {
        var move = Vector3.Zero;
        float side = MathF.Sign(p.X);
        float smile = _smile;
        if (weights[w + 1] != 0)
            move += weights[w + 1] / 255f * new Vector3(side * 0.0035f * smile, 0.002f * Math.Max(0, smile), 0.0045f * smile);
        if (weights[w + 2] != 0 && smile > 0)
            move += weights[w + 2] / 255f * new Vector3(0, -0.0015f * smile, 0.0025f * smile);
        if (weights[w + 3] != 0 && _jaw > 0.001f)
        {
            float k = weights[w + 3] / 255f;
            float dy = p.Y - jaw.Y, dz = p.Z - jaw.Z;
            float y = (dy * _jawCos) - (dz * _jawSin), z = (dz * _jawCos) + (dy * _jawSin);
            move += k * new Vector3(0, y - dy, z - dz);
        }
        float brows = (weights[w + 4] + weights[w + 5]) / 255f;
        if (brows > 0)
        {
            float b = _brow;
            move += brows * (b > 0 ? new Vector3(0, 0, 0.0045f * b) : new Vector3(side * 0.0025f * b, 0, 0.003f * b));
        }
        if (weights[w + 6] != 0 && _lid > 0)
            move += weights[w + 6] / 255f * new Vector3(0, -0.001f * _lid, -0.0075f * _lid);
        return move;
    }

    private void Eyes(Dots into, Figure figure)
    {
        float open = Math.Clamp((1 - _lid) + (0.25f * Math.Max(0, _brow)), 0.04f, 1.2f);
        float radius = figure.EyeRadius * 1.3f;   // on the socket's surface
        var gaze = Apply(_head, Apply(Rotation(_gaze.X, -_gaze.Y, 0), -Vector3.UnitY));
        for (int e = 0; e < 2; e++)
        {
            var centre = _neck + Apply(_head, figure.Eyes[e] - _neck);
            const int across = 21, down = 8;
            for (int i = 0; i <= across; i++)
            {
                for (int j = 0; j <= down; j++)
                {
                    float a = ((float)i / across * 2) - 1, b = ((float)j / down * 2) - 1;
                    if ((a * a) + (b * b) > 1)
                        continue;
                    // The opening between the lids: wide, low, and narrow at the corners.
                    float h = a * 0.78f, v = (b * 0.3f * open * (1 - (0.7f * a * a))) - 0.02f;
                    var d = Apply(_head, Apply(Rotation(h, -v, 0), -Vector3.UnitY));
                    var p = centre + (d * radius);
                    if (Vector3.Dot(d, Vector3.Normalize(_eye - p)) < 0)
                        continue;
                    float angle = MathF.Acos(Math.Clamp(Vector3.Dot(d, gaze), -1, 1));
                    float alpha = angle < 0.27f ? 0.05f * Ease((angle - 0.16f) / 0.11f) : 0.95f;
                    Dot(into, p, 0.0006f, 0.75f * alpha * Math.Min(1, open * 1.5f));
                }
            }
            // A catch-light.
            if (open > 0.3f)
            {
                var c = Apply(_head, Vector3.Normalize(new Vector3(-0.22f, -1, 0.2f)));
                Dot(into, centre + (c * radius * 1.02f), 0.0016f, 1);
            }
        }
    }

    private void Hair(Dots into, Figure figure, int from, int to)
    {
        var headCentre = _headCentre;
        var radii = new Vector3(0.084f, 0.104f, 0.104f);
        var hidden = radii * 0.93f;
        float strength = _wind.Length();
        // Its weight first; the wind and her head's swing on it.
        var pull = new Vector3((_wind.X * 0.75f) + _swing.X, (_wind.Y * 0.5f) + _swing.Y, (_wind.Z * 0.5f) - 1.5f + _swing.Z);
        float time = _now;
        float flow = 1.3f + (0.8f * strength);
        float ripple = 0.25f + (0.55f * strength);
        var back = Apply(_head, Vector3.UnitY);
        var roots = figure.Roots;
        for (int s = from; s < to; s += _stride)
        {
            var root = _neck + Apply(_head, roots[s] - _neck);
            // Hair lies along the scalp from its root: away from the crown and down, never forward
            // over her face - from the hairline back and to the sides, as combed.
            var n = Apply(_head, figure.RootNormals[s]);
            var away = root - headCentre;
            away.Z = 0;
            away += back * (0.45f - (Math.Min(0, Vector3.Dot(away, back)) * 1.2f));
            away = away.LengthSquared() > 1e-8f ? Vector3.Normalize(away) : back;
            var fall = (away * 0.55f) + new Vector3(0, 0.25f, -1);
            fall -= n * Vector3.Dot(fall, n);
            var dir = Vector3.Normalize((fall.LengthSquared() > 1e-6f ? Vector3.Normalize(fall) : away) + (n * 0.12f));
            float step = figure.Lengths[s] / Nodes;
            var (c1, c2, c3) = figure.Phases[s];
            float sparkle = figure.Sparkle[s];
            var pos = root;
            bool shown = Project(pos, out float lastX, out float lastY, out _);
            for (int k = 1; k <= Nodes; k++)
            {
                float t = (float)k / Nodes;
                // Waves running down it, alike in a lock, slower and smaller near the root.
                var wave = new Vector3(
                    MathF.Sin((t * 4.6f) - (time * flow) + c1),
                    0.6f * MathF.Sin((t * 3.8f) - (time * flow * 0.83f) + c2),
                    0.5f * MathF.Sin((t * 3.1f) - (time * flow * 0.7f) + c3)) * (ripple * t);
                var force = (pull * (0.2f + (1.2f * t))) + wave;
                dir = Vector3.Normalize(dir + (force * 0.2f));
                pos = Body(Outside(pos + (dir * step), headCentre, radii));
                bool on = Project(pos, out float x, out float y, out float scale);
                bool drawn = shown && on && !Behind(pos, headCentre, hidden);   // not behind her head
                shown = on;
                if (drawn)
                {
                    var outward = Vector3.Normalize(pos - headCentre);
                    float lit = 0.25f + (0.75f * Ease((Vector3.Dot(outward, _key) + 0.1f) / 0.5f));
                    float glint = 0.7f + (0.3f * MathF.Sin((time * 2.7f) + (sparkle * 40) + (t * 9)));
                    float alpha = 0.4f * lit * glint * (1 - (0.6f * t * t * t));
                    Add(into, lastX, lastY, x, y, Math.Clamp(0.0006f * scale, 0.45f, 2.2f) * 2.4f, alpha, 240, 244, 255);
                }
                lastX = x;
                lastY = y;
            }
        }
    }

    /// <summary>A point of hair pushed out of her neck and body: the neck a cylinder, the body below
    /// it widening into sloping shoulders, so hair slides off them and falls down her back and front.</summary>
    private static Vector3 Body(Vector3 p)
    {
        if (p.Z > 1.5f)
            return p;
        float ramp = Math.Clamp((1.41f - p.Z) / 0.11f, 0, 1);
        float rx = Math.Max(0.06f, 0.175f * ramp), ry = Math.Max(0.06f, 0.11f * ramp);
        float dx = p.X / rx, dy = (p.Y + 0.01f) / ry;
        float l = MathF.Sqrt((dx * dx) + (dy * dy));
        if (l >= 1 || l < 1e-5f)
            return p;
        return new Vector3(dx / l * rx, (dy / l * ry) - 0.01f, p.Z);
    }

    /// <summary>A point pushed out of an ellipsoid onto its surface.</summary>
    private static Vector3 Outside(Vector3 p, Vector3 centre, Vector3 radii)
    {
        var q = (p - centre) / radii;
        float l = q.Length();
        return l >= 1 || l < 1e-5f ? p : centre + (q / l * radii);
    }

    /// <summary>Whether the ellipsoid stands between the point and the camera.</summary>
    private bool Behind(Vector3 p, Vector3 centre, Vector3 radii)
    {
        var o = (p - centre) / radii;
        var d = (_eye - p) / radii;
        float a = Vector3.Dot(d, d), b = 2 * Vector3.Dot(o, d), c = Vector3.Dot(o, o) - 1;
        float disc = (b * b) - (4 * a * c);
        if (disc < 0)
            return false;
        float t = (-b - MathF.Sqrt(disc)) / (2 * a);
        return t > 0.001f && t < 1;
    }

    // --- rotations ---

    private readonly record struct Rotation3(Vector3 X, Vector3 Y, Vector3 Z);

    private static Vector3 Apply(Rotation3 m, Vector3 v) => new(Vector3.Dot(m.X, v), Vector3.Dot(m.Y, v), Vector3.Dot(m.Z, v));

    /// <summary>Turned by <paramref name="yaw"/> about the upright (to +x), <paramref name="pitch"/>
    /// about the sideways axis (looking down), <paramref name="roll"/> about the forward one.</summary>
    private static Rotation3 Rotation(float yaw, float pitch, float roll)
    {
        float cy = MathF.Cos(yaw), sy = MathF.Sin(yaw), cp = MathF.Cos(pitch), sp = MathF.Sin(pitch), cr = MathF.Cos(roll), sr = MathF.Sin(roll);
        // Rz(yaw) * Rx(pitch) * Ry(roll); Rz turns -y towards +x.
        var rz = new Rotation3(new(cy, -sy, 0), new(sy, cy, 0), new(0, 0, 1));
        var rx = new Rotation3(new(1, 0, 0), new(0, cp, -sp), new(0, sp, cp));
        var ry = new Rotation3(new(cr, 0, sr), new(0, 1, 0), new(-sr, 0, cr));
        return Multiply(rz, Multiply(rx, ry));
    }

    private static Rotation3 Multiply(Rotation3 a, Rotation3 b)
    {
        var bx = new Vector3(b.X.X, b.Y.X, b.Z.X);
        var by = new Vector3(b.X.Y, b.Y.Y, b.Z.Y);
        var bz = new Vector3(b.X.Z, b.Y.Z, b.Z.Z);
        return new(new(Vector3.Dot(a.X, bx), Vector3.Dot(a.X, by), Vector3.Dot(a.X, bz)),
                   new(Vector3.Dot(a.Y, bx), Vector3.Dot(a.Y, by), Vector3.Dot(a.Y, bz)),
                   new(Vector3.Dot(a.Z, bx), Vector3.Dot(a.Z, by), Vector3.Dot(a.Z, bz)));
    }

    // ---------------------------------------------------------------------------------------------

    /// <summary>The figure as dots, from the resource Face.face.bin.gz (3d-objects/export-face.py).</summary>
    private sealed class Figure
    {
        public static readonly Lazy<Figure?> Shared = new(Load);

        /// <summary>Why the figure could not be read, if it could not.</summary>
        public static string? Failure;

        public Vector3 Neck, Jaw;
        public readonly Vector3[] Eyes = new Vector3[2];
        public float EyeRadius, EyeHole;
        public Vector3[] Points = [], Normals = [];
        public byte[] Kinds = [], Weights = [];
        public Vector3[] Roots = [], RootNormals = [];
        public float[] Lengths = [], Sparkle = [];
        public (float, float, float)[] Phases = [];

        private static Figure? Load()
        {
            try
            {
                using var raw = typeof(Figure).Assembly.GetManifestResourceStream("Face.face.bin.gz");
                if (raw is null)
                    return null;
                using var unpacked = new MemoryStream();
                using (var gz = new GZipStream(raw, CompressionMode.Decompress))
                    gz.CopyTo(unpacked);
                unpacked.Position = 0;
                using var r = new BinaryReader(unpacked);
                if (new string(r.ReadChars(4)) != "MPF1")
                    return null;
                Vector3 Vec() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                Vector3 Half3() => new((float)r.ReadHalf(), (float)r.ReadHalf(), (float)r.ReadHalf());
                var f = new Figure { Neck = Vec(), Jaw = Vec() };
                for (int e = 0; e < 2; e++)
                {
                    f.Eyes[e] = Vec();
                    f.EyeRadius = r.ReadSingle();
                }
                f.EyeHole = f.EyeRadius * f.EyeRadius * 1.38f * 1.38f;
                for (int m = 0; m < 6; m++)
                    Vec();
                int count = r.ReadInt32();
                f.Points = new Vector3[count];
                f.Normals = new Vector3[count];
                f.Kinds = new byte[count];
                f.Weights = new byte[count * 7];
                for (int i = 0; i < count; i++)
                {
                    f.Points[i] = Half3();
                    f.Normals[i] = Vector3.Normalize(Half3());
                    f.Kinds[i] = r.ReadByte();
                    r.ReadByte();
                    r.Read(f.Weights, i * 7, 7);
                }
                int hairs = r.ReadInt32();
                f.Roots = new Vector3[hairs];
                f.RootNormals = new Vector3[hairs];
                f.Lengths = new float[hairs];
                f.Phases = new (float, float, float)[hairs];
                f.Sparkle = new float[hairs];
                for (int i = 0; i < hairs; i++)
                {
                    var root = Half3();
                    f.Roots[i] = root;
                    f.RootNormals[i] = Vector3.Normalize(Half3());
                    f.Lengths[i] = (float)r.ReadHalf();
                    // Neighbouring hairs move alike, as locks.
                    float own = ((i * 0.7548777f) % 1) - 0.5f;
                    f.Phases[i] = ((root.X * 11) + (root.Z * 7) + (0.5f * own), (root.Y * 9) + (root.Z * 8) + 1.7f + (0.4f * own), (root.X * 6) - (root.Y * 8) + 3.1f + (0.5f * own));
                    f.Sparkle[i] = (i * 0.618034f) % 1;
                }
                return f;
            }
            catch (Exception e)
            {
                Failure = e.GetType().Name + ": " + e.Message;
                return null;
            }
        }
    }
}
