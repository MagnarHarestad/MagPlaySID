using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;
using MagSid.Playback;
using Avalonia.Rendering;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// One SID voice's own waveform, before the filter and the mix, triggered on a rising zero crossing
/// so a steady note stands still. A click mutes the voice. A port of the Windows editor's view.
/// Each voice and channel has a colour of its own (<see cref="SidPlayerPalette.VoiceColour"/>).
/// </summary>
internal sealed class VoiceScopeView : Control, ICustomHitTest
{
    /// <summary>Under the pointer anywhere in its bounds: tested so, not against each of the
    /// lines and shapes it last drew - every move of the mouse tested them all.</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    private const int VisibleSamples = 620;
    private const int TriggerSearch = SidFilePlaybackEngine.ScopeSamples - VisibleSamples - 1;

    private static readonly Typeface LabelFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);

    private readonly float[] _samples = new float[SidFilePlaybackEngine.ScopeSamples];
    private readonly int _voice;
    private readonly string _name;

    /// <summary>What the label shortens to where the scope is too narrow for the name: a module's
    /// channel number alone, when there are many.</summary>
    private readonly string _shortName;
    private readonly bool _digi;
    private Color _colour;
    private readonly IBrush _fill = SidPlayerPalette.PanelFill();
    private readonly IPen _border = SidPlayerPalette.Pen(SidPlayerPalette.PanelBorder);
    private readonly IPen _centre = SidPlayerPalette.Pen(Color.FromRgb(0x20, 0x20, 0x30));

    /// <summary>The screen behind the trace, drawn for the scope's size and the screen's scaling.</summary>
    private RenderTargetBitmap? _screen;
    private (PixelSize Size, double Scale) _screenFor;

    /// <summary>The trace as it is to be painted, three in turn: the renderer may still be painting the one before.</summary>
    private readonly Trace[] _traces;
    private int _nextTrace;
    private readonly SmoothMesh _mesh = new() { Pointed = true };

    /// <summary>The label, laid out once - again only when muting or the text's size changes it.</summary>
    private TextLayout? _label;
    private (bool Muted, double Scale, double Width) _labelFor;

    private bool _muted;

    /// <summary>1 for the small text, more for bigger: the voice's name in the corner.</summary>
    public double TextScale { get; set; } = 1;
    private float _level;

    /// <param name="name">What the scope is labelled; VOICE and the voice's number when left out.</param>
    /// <param name="digi">Whether it is a digi's, in a colour of its own; a click does not mute it, as it plays through
    /// the volume.</param>
    /// <param name="shortName">The label where the name does not fit; the name when left out.</param>
    public VoiceScopeView(int voice, string? name = null, bool digi = false, string? shortName = null)
    {
        _voice = voice;
        _digi = digi;
        _name = name ?? $"VOICE {voice + 1}";
        _shortName = shortName ?? _name;
        _colour = Colour;
        _traces = [new(this), new(this), new(this)];
        if (Mutable)
        {
            Cursor = new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(this, "Click to mute, right-click to hear it alone");
        }
    }

    /// <summary>A click: the voice muted, or heard again.</summary>
    public event Action<int, bool>? MuteToggled;

    /// <summary>A right-click: the voice to be heard alone - or, alone already, with the rest again.</summary>
    public event Action<int>? SoloAsked;

    public bool Mutable => !_digi;

    private Color Colour => _digi ? SidPlayerPalette.Digi : SidPlayerPalette.VoiceColour(_voice);

    /// <summary>Other colours have been chosen: all of it drawn anew in them.</summary>
    public void Recolour()
    {
        _colour = Colour;
        _screenFor = default;
        _labelFor = default;
        InvalidateVisual();
    }

    /// <summary>Whether the voice is muted - set by the window too, for a solo.</summary>
    public bool Muted
    {
        get => _muted;
        set
        {
            if (_muted == value)
                return;
            _muted = value;
            InvalidateVisual();
        }
    }

    public void Update(IScopeSource engine, long atSample)
    {
        engine.CaptureVoiceScope(_voice, _samples, atSample);

        // AC coupling: a 6581 voice sits on a large DC offset, which a scope's input removes.
        float mean = 0f;
        for (int i = 0; i < _samples.Length; i++)
            mean += _samples[i];
        mean /= _samples.Length;

        float peak = 0f;
        for (int i = 0; i < _samples.Length; i++)
        {
            _samples[i] -= mean;
            peak = Math.Max(peak, Math.Abs(_samples[i]));
        }

        _level = peak > _level ? peak : Math.Max(peak, _level - 0.04f);
        InvalidateVisual();
    }

    public void Clear()
    {
        Array.Clear(_samples);
        _level = 0f;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var properties = e.GetCurrentPoint(this).Properties;
        if (Mutable && properties.IsLeftButtonPressed)
        {
            _muted = !_muted;
            MuteToggled?.Invoke(_voice, _muted);
            InvalidateVisual();
            e.Handled = true;
        }
        else if (Mutable && properties.IsRightButtonPressed)
        {
            SoloAsked?.Invoke(_voice);
            e.Handled = true;
        }

        base.OnPointerPressed(e);
    }

    private int FindTrigger()
    {
        for (int i = 1; i < TriggerSearch; i++)
        {
            if (_samples[i - 1] <= 0f && _samples[i] > 0f)
                return i;
        }

        return 0;
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Math.Max(1, Bounds.Width), Math.Max(1, Bounds.Height));
        var screen = Screen(bounds);
        context.DrawImage(screen, new Rect(screen.PixelSize.ToSize(1)), new Rect(screen.Size));

        double midY = bounds.Height / 2;
        context.DrawLine(_centre, new Point(0, midY), new Point(bounds.Width, midY));

        // The voice's level down the left edge, so a silent or muted voice is obvious.
        context.FillRectangle(SidPlayerPalette.Brush(Color.FromRgb(0x1A, 0x1A, 0x28)), new Rect(1, 1, 3, bounds.Height - 2));
        double level = bounds.Height * Math.Clamp(_level, 0f, 1f);
        if (level > 1 && !_muted)
            context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(_colour, 190)), new Rect(1, bounds.Height - 1 - level, 3, level));

        if (!_muted)
            DrawTrace(context, bounds, midY);

        context.DrawRectangle(_border, bounds.Deflate(0.5));

        if (_label is null || _labelFor != (_muted, TextScale, bounds.Width))
        {
            _labelFor = (_muted, TextScale, bounds.Width);
            _label?.Dispose();
            // The longest that fits: the name and MUTED, the name, the short name - which is drawn
            // even where it does not fit, as the least there is to say.
            var brush = SidPlayerPalette.Brush(_muted ? SidPlayerPalette.ControlDisabled : SidPlayerPalette.WithAlpha(_colour, 170));
            string[] texts = _muted ? [$"{_name}  MUTED", _name, _shortName] : [_name, _shortName];
            foreach (string text in texts)
            {
                _label?.Dispose();
                _label = new TextLayout(text, LabelFace, 10 * TextScale, brush);
                if (_label.Width + 12 <= bounds.Width)
                    break;
            }
        }
        _label!.Draw(context, new Point(8, bounds.Height - _label.Height - 4));
    }

    /// <summary>The distance between two dots of the screen, and how many of them there are to a line of its grid.</summary>
    private const int DotsApart = 5, DotsToALine = 5;

    /// <summary>
    /// The screen behind the trace: glass with a fine grid of dots in it, as an old oscilloscope's, lit from behind by a
    /// little of the voice's colour. The dots are strongest at the middle, where the trace is, and die away towards the
    /// edges; a line of brighter ones divides the screen as a scope's divisions do. It is drawn once and kept, on whole
    /// pixels, so the dots are as sharp at any scaling.
    /// </summary>
    private RenderTargetBitmap Screen(Rect bounds)
    {
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var size = PixelSize.FromSize(bounds.Size, scale);
        if (_screen is not null && _screenFor == (size, scale))
            return _screen;
        _screen?.Dispose();
        _screenFor = (size, scale);
        _screen = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        using var context = _screen.CreateDrawingContext();
        context.FillRectangle(_fill, bounds);
        var glow = new RadialGradientBrush { RadiusX = new RelativeScalar(0.62, RelativeUnit.Relative), RadiusY = new RelativeScalar(0.85, RelativeUnit.Relative) };
        glow.GradientStops.Add(new GradientStop(SidPlayerPalette.WithAlpha(_colour, 26), 0));
        glow.GradientStops.Add(new GradientStop(SidPlayerPalette.WithAlpha(_colour, 0), 1));
        context.FillRectangle(glow, bounds);

        // A dot is a whole number of the screen's pixels, and so is the way to the next one.
        double pixel = 1 / scale, dot = Math.Max(1, Math.Round(scale)) * pixel, apart = Math.Round(DotsApart * scale) * pixel;
        double middleX = Math.Round(bounds.Width / 2 * scale) * pixel, middleY = Math.Round(bounds.Height / 2 * scale) * pixel;
        int across = (int)(middleX / apart), down = (int)(middleY / apart);
        for (int j = -down; j <= down; j++)
        {
            for (int i = -across; i <= across; i++)
            {
                double x = middleX + (i * apart), y = middleY + (j * apart), away = Math.Pow((x - middleX) / middleX, 2) * 0.8 + (Math.Pow((y - middleY) / middleY, 2) * 0.9);
                bool line = i % DotsToALine == 0 || j % DotsToALine == 0;
                // In steps, so the brushes are a handful.
                int alpha = (int)(Math.Clamp(1 - away, 0.15, 1) * (line ? 96 : 48) / 6) * 6;
                context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(SidPlayerPalette.Blend(SidPlayerPalette.Subtitle, _colour, 0.45f), alpha)), new Rect(x, y, dot, dot));
            }
        }
        return _screen;
    }

    private void DrawTrace(DrawingContext context, Rect bounds, double midY)
    {
        int start = FindTrigger();
        double scale = (bounds.Height / 2) - 6;
        double step = (bounds.Width - 10) / (VisibleSamples - 1);

        // Where the samples are closer than a pixel apart, only each pixel column's lowest and
        // highest, in the order they come: the same picture, with fewer lines to stroke - a module's
        // spiky samples cost three times a smooth wave's.
        var trace = _traces[_nextTrace];
        _nextTrace = (_nextTrace + 1) % _traces.Length;
        trace.Bounds = bounds;
        trace.Count = 0;
        void To(int i)
        {
            double value = Math.Clamp(_samples[start + i], -1f, 1f);
            trace.Points[trace.Count++] = new SKPoint((float)(6 + (i * step)), (float)(midY - (value * scale)));
        }

        int column = int.MinValue, low = 0, high = 0;
        for (int i = 0; i < VisibleSamples; i++)
        {
            int at = (int)(i * step);
            if (at != column)
            {
                if (column != int.MinValue)
                    Flush(low, high);
                (column, low, high) = (at, i, i);
            }
            else if (_samples[start + i] < _samples[start + low])
                low = i;
            else if (_samples[start + i] > _samples[start + high])
                high = i;
        }
        Flush(low, high);

        void Flush(int a, int b)
        {
            To(Math.Min(a, b));
            if (a != b)
                To(Math.Max(a, b));
        }

        context.Custom(trace);
    }

    /// <summary>The trace: a fine bright line in a wider, faint one.</summary>
    private sealed class Trace(VoiceScopeView view) : ICustomDrawOperation
    {
        /// <summary>How much of the voice's colour is in the faint line.</summary>
        private const float Glow = 40 / 255f;

        public readonly SKPoint[] Points = new SKPoint[VisibleSamples];
        private readonly SKColor[] _faint = new SKColor[VisibleSamples];
        public int Count;

        public Rect Bounds { get; set; }

        public bool HitTest(Avalonia.Point p) => false;

        public bool Equals(ICustomDrawOperation? other) => false;

        public void Dispose()
        {
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (Count < 2 || context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                return;
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            var points = Points.AsSpan(0, Count);
            var colour = new SKColor(view._colour.R, view._colour.G, view._colour.B);
            var mesh = view._mesh;
            mesh.ByCard = lease.GrContext is not null;
            mesh.Begin(canvas);
            if (mesh.ByCard)
            {
                // The faint one is not see-through, but in the panel's own colours with a little of the voice's in
                // them: where it goes over itself it is no brighter.
                for (int k = 0; k < Count; k++)
                    _faint[k] = Faint(colour, points[k].Y / (float)Bounds.Height);
                mesh.Line(points, 3.5f, _faint.AsSpan(0, Count));
            }
            else
            {
                mesh.Line(points, 3.5f, colour.WithAlpha((byte)(Glow * 255)));
            }
            mesh.Line(points, 1.4f, colour);
            mesh.End();
        }

        private static SKColor Faint(SKColor colour, float down)
        {
            byte Mixed(byte voice, byte top, byte foot)
            {
                float panel = top + ((foot - top) * down);
                return (byte)(panel + ((voice - panel) * Glow) + 0.5f);
            }
            var (above, below) = (SidPlayerPalette.PanelTop, SidPlayerPalette.PanelFoot);
            return new SKColor(Mixed(colour.Red, above.R, below.R), Mixed(colour.Green, above.G, below.G), Mixed(colour.Blue, above.B, below.B));
        }
    }
}
