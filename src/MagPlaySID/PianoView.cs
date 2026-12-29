using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Media.TextFormatting;
using MagPlay.C64;
using MagPlaySid.Player;
using Avalonia.Platform;
using Avalonia.Rendering;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;

namespace MagPlaySid;

/// <summary>
/// A keyboard of the SID's eight octaves, C-0 to B-7, playing what the chip plays: each voice's
/// key lights in the voice's colour - the scopes' - as bright as its envelope, so a note's release
/// fades on the key. Read from the chip itself at the sample being heard, so it shows what sounds -
/// an arpeggio, a slide, a drum - in any tune, whatever the transcription makes of it. A 2SID or
/// 3SID tune's other chips light keys too, each voice in its own colour. The
/// keys can be struck, too - and slid across - for the window to do with as it will. How they look is
/// <see cref="PianoPainter"/>'s; the lamps over them move all the time, whether a tune plays or not.
/// </summary>
internal sealed class PianoView : Control, ICustomHitTest
{
    /// <summary>Under the pointer anywhere in its bounds: tested so, not against each of the
    /// lines and shapes it last drew - every move of the mouse tested them all.</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    private const int Octaves = PianoPainter.Octaves, Keys = PianoPainter.Keys;

    /// <summary>How brightly each key is lit by each voice, 0-1; and the frame's being worked out,
    /// to draw again only when a key's light has changed.</summary>
    private double[,] _lit = new double[Keys, PianoPainter.Colours];
    private double[,] _next = new double[Keys, PianoPainter.Colours];

    /// <summary>Whether the lights are a recording's notes, coloured by how high they are and not by their voice.</summary>
    private bool _byHeight;

    /// <summary>The octaves' names, laid out once for the text's size - as TextLayouts, which keep
    /// their layout when drawn.</summary>
    private TextLayout[]? _labels;
    private double _textScale = 1;

    /// <summary>How brightly each struck key glows, 0-1, fading; the timer runs only while one does.</summary>
    private readonly double[] _glow = new double[Keys];
    private readonly DispatcherTimer _glowTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _glowClock = new();
    private int _held = -1;

    /// <summary>A key struck - or slid onto while the button is held: its number, C-0 as 0, and the
    /// middle of its top edge.</summary>
    public event Action<int, Point>? KeyStruck;

    /// <summary>1 for the small text, more for bigger: the octaves' names under the keys.</summary>
    public double TextScale
    {
        get => _textScale;
        set
        {
            _textScale = value;
            foreach (var label in _labels ?? [])
                label.Dispose();
            _labels = null;
            InvalidateVisual();
        }
    }

    public PianoView()
    {
        Height = 64;
        _paints = [new(this), new(this), new(this)];
        _glowTimer.Tick += (_, _) => Fade();
    }

    /// <summary>A key lit as struck, fading over half a second.</summary>
    public void Glow(int key)
    {
        if (key is < 0 or >= Keys)
            return;
        _glow[key] = 1;
        if (!_glowTimer.IsEnabled)
        {
            _glowClock.Restart();
            _glowTimer.Start();
        }
        InvalidateVisual();
    }

    private void Fade()
    {
        double dt = _glowClock.Elapsed.TotalSeconds;
        _glowClock.Restart();
        bool any = false;
        for (int key = 0; key < Keys; key++)
        {
            _glow[key] = Math.Max(0, _glow[key] - dt / 0.55);
            any |= _glow[key] > 0;
        }
        if (!any)
            _glowTimer.Stop();
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || KeyAt(e.GetPosition(this)) is not { } key)
            return;
        _held = key;
        KeyStruck?.Invoke(key, TopOf(key));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_held < 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (KeyAt(e.GetPosition(this)) is { } key && key != _held)
        {
            _held = key;
            KeyStruck?.Invoke(key, TopOf(key));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _held = -1;
    }

    // ------------------------------------------------------------------ where the keys are

    private Rect KeyRect(int key)
    {
        var (left, top, width, height) = PianoPainter.KeyAt(key, (float)Bounds.Width, (float)Bounds.Height);
        return new Rect(left, top, width, height);
    }

    /// <summary>The key under a point: a black one first, as it lies over the white.</summary>
    private int? KeyAt(Point point)
    {
        for (int key = 0; key < Keys; key++)
            if (PianoPainter.IsBlack(key) && KeyRect(key).Contains(point))
                return key;
        for (int key = 0; key < Keys; key++)
            if (!PianoPainter.IsBlack(key) && KeyRect(key).Contains(point))
                return key;
        return null;
    }

    private Point TopOf(int key)
    {
        var rect = KeyRect(key);
        return new Point(rect.Center.X, rect.Y + 2);
    }

    /// <summary>The keys the voices are on at sample <paramref name="at"/>; a muted voice lights none.</summary>
    public void Update(ITunePlayback engine, long at, IReadOnlyList<bool> muted)
    {
        Array.Clear(_next);
        _byHeight = engine is IPolyphonicTune;
        if (engine is IPolyphonicTune polyphonic)
        {
            // Every note heard at once, coloured by how high it is.
            Span<(int Key, float Strength)> keys = stackalloc (int, float)[32];
            int count = polyphonic.KeysAt(at, keys);
            for (int i = 0; i < count; i++)
            {
                int key = keys[i].Key;
                if (key is >= 0 and < Keys)
                    _next[key, 0] = Math.Max(_next[key, 0], Math.Sqrt(keys[i].Strength));
            }
        }
        for (int voice = 0; voice < Math.Min(engine is IPolyphonicTune ? 0 : engine.Voices, muted.Count); voice++)
        {
            if (muted[voice])
                continue;

            var (frequency, control, envelope) = engine.VoiceAt(voice, at);
            bool sounds = envelope > 0 && (control & 0xF0) != 0 && (control & 0x08) == 0;
            double note = engine.NoteOf(frequency);
            if (!sounds || double.IsNaN(note))
                continue;

            int key = (int)Math.Round(note);
            if (key is >= 0 and < Keys)
                _next[key, voice % PianoPainter.Colours] = Math.Max(_next[key, voice % PianoPainter.Colours], Math.Sqrt(envelope / 255.0));
        }

        // Drawn again only when a light has changed: for the lamps, see MoveLamps.
        bool changed = false;
        for (int key = 0; key < Keys && !changed; key++)
            for (int voice = 0; voice < PianoPainter.Colours; voice++)
                if (Math.Abs(_next[key, voice] - _lit[key, voice]) > 0.004)
                {
                    changed = true;
                    break;
                }
        if (!changed)
            return;
        (_lit, _next) = (_next, _lit);
        InvalidateVisual();
    }

    /// <summary>The lamps moved on by the time that has passed, but not by all of a long one, as while the window was
    /// minimised: they would jump. The piano is drawn again when they have come a little further.</summary>
    public void MoveLamps()
    {
        double passed = _lampClock.IsRunning ? _lampClock.Elapsed.TotalSeconds : 0;
        _lampClock.Restart();
        _lamps += Math.Min(passed, 0.1);
        if (_lamps - _lampsDrawn >= _painter.LampStep)
            InvalidateVisual();
    }

    public void Clear()
    {
        Array.Clear(_lit);
        InvalidateVisual();
    }

    /// <summary>How long the lamps have moved, and had when the piano was last drawn.</summary>
    private readonly Stopwatch _lampClock = new();
    private double _lamps, _lampsDrawn;

    /// <summary>The keys as they are to be painted, three in turn: the renderer may still be painting the one before.</summary>
    private readonly Paint[] _paints;
    private int _nextPaint;
    private readonly PianoPainter _painter = new();

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1)
            return;

        var paint = _paints[_nextPaint];
        _nextPaint = (_nextPaint + 1) % _paints.Length;
        paint.Bounds = new Rect(Bounds.Size);
        var frame = paint.Frame;
        frame.ByHeight = _byHeight;
        (frame.Width, frame.Height, frame.Lamps, _lampsDrawn) = ((float)Bounds.Width, (float)Bounds.Height, _lamps, _lamps);
        for (int key = 0; key < Keys; key++)
        {
            for (int voice = 0; voice < PianoPainter.Colours; voice++)
                frame.Lit[key * PianoPainter.Colours + voice] = (float)_lit[key, voice];
            frame.Struck[key] = (float)_glow[key];
        }
        context.Custom(paint);
        context.DrawRectangle(SidPlayerPalette.Pen(SidPlayerPalette.PanelBorder), new Rect(Bounds.Size).Deflate(0.5));

        // C of each octave named under its key, as on the rows: C-0 to C-7.
        _labels ??= Enumerable.Range(0, Octaves)
            .Select(octave => new TextLayout($"C{octave}", Typeface.Default, 9 * _textScale, SidPlayerPalette.Brush(SidPlayerPalette.Subtitle)))
            .ToArray();
        for (int octave = 0; octave < Octaves; octave++)
        {
            var (label, key) = (_labels[octave], KeyRect(octave * 12));
            double top = key.Bottom - PianoPainter.Front - label.Height;
            // In the middle of its key; where the black keys reach down to it, clear of them to the left.
            double left = top < KeyRect(1).Bottom ? 2 : (key.Width - label.Width) / 2;
            label.Draw(context, new Point(key.X + left, top));
        }
    }

    private sealed class Paint(PianoView view) : ICustomDrawOperation
    {
        public readonly PianoPainter.Frame Frame = new();

        public Rect Bounds { get; set; }

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) => false;

        public void Dispose()
        {
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                return;
            using var lease = feature.Lease();
            view._painter.Paint(lease.SkCanvas, Frame, lease.GrContext is not null);
        }
    }
}
