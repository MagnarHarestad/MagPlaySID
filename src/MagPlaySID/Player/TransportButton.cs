using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Rendering;

namespace MagPlaySid.Player;

internal enum TransportGlyph
{
    Previous,
    Play,
    Pause,
    FastForward,
    Next,
    Repeat,
    Crossfade,
    Shuffle,
    Dj,
    FullScreen,
    LeaveFullScreen,
}

/// <summary>One transport control, drawn rather than imaged, so it is sharp at any scale.</summary>
internal sealed class TransportButton : Control, ICustomHitTest
{
    /// <summary>Under the pointer anywhere in its bounds: tested so, not against each of the
    /// lines and shapes it last drew - every move of the mouse tested them all.</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    private TransportGlyph _glyph;
    private bool _hovered;
    private bool _pressed;
    private bool _lit;
    private string? _badge;
    private TextLayout? _badgeText;

    public TransportButton(TransportGlyph glyph)
    {
        _glyph = glyph;
        Width = 46;
        Height = 40;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public event Action? Click;

    /// <summary>The button pressed, and let go - or the press lost: for what lasts as long as it is
    /// held, as fast-forward does.</summary>
    public event Action? Held;

    public event Action? LetGo;

    public TransportGlyph Glyph
    {
        get => _glyph;
        set
        {
            _glyph = value;
            InvalidateVisual();
        }
    }

    /// <summary>The main button: a round disc in the accent with the glyph cut out of it, as a
    /// player's play button is - not a glyph alone.</summary>
    public bool Round { get; init; }

    /// <summary>A setting beside the controls, not one of them - shuffle, crossfade, repeat, the DJ:
    /// small, grey and without a background until it is on, then the accent on a dark accent disc.</summary>
    public bool Quiet
    {
        get => _quiet;
        init
        {
            _quiet = value;
            if (value)
                Width = Height = 30;
        }
    }

    private readonly bool _quiet;

    /// <summary>Drawn in the accent while what it stands for is on - fast-forward, say.</summary>
    public bool Lit
    {
        get => _lit;
        set
        {
            _lit = value;
            InvalidateVisual();
        }
    }

    /// <summary>A few characters in its corner while it is lit - the speed of a fast-forward.</summary>
    public string? Badge
    {
        get => _badge;
        set
        {
            if (_badge == value)
                return;
            _badge = value;
            _badgeText = value is { Length: > 0 }
                ? new TextLayout(value, Typeface.Default, 9, SidPlayerPalette.Brush(SidPlayerPalette.VoiceColour(1)))
                : null;
            InvalidateVisual();
        }
    }

    /// <summary>How far the glow under the pointer has come, 0-1: eased in and out over about 150 ms.</summary>
    private double _glow;

    private Avalonia.Threading.DispatcherTimer? _timer;

    /// <summary>When the pointer last did anything over the button, in <see cref="Environment.TickCount64"/> ms.</summary>
    private long _stirred;

    /// <summary>When the raster-bar demo began, in ms; 0 while there is none.</summary>
    private long _demoFrom;

    /// <summary>How long the pointer holds still over the round button before the demo, and how long it plays.</summary>
    private const long IdleMs = 10_000, DemoMs = 10_000;

    private void Animate()
    {
        _timer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(16), Avalonia.Threading.DispatcherPriority.Render, (_, _) =>
        {
            double was = _glow;
            _glow = _hovered ? Math.Min(1, _glow + 0.12) : Math.Max(0, _glow - 0.12);
            long now = Environment.TickCount64;
            if (Round && _hovered && IsEnabled)
            {
                if (_demoFrom == 0 && now - _stirred >= IdleMs)
                    _demoFrom = now;
                else if (_demoFrom != 0 && now - _demoFrom >= DemoMs)
                {
                    // Played through: back to normal until the pointer stirs and rests again.
                    _demoFrom = 0;
                    _stirred = now;
                    InvalidateVisual();
                }
            }
            if (_glow != was || _demoFrom != 0)
                InvalidateVisual();
            if (!_hovered && _glow == 0 && _demoFrom == 0)
                _timer!.Stop();
        });
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    /// <summary>The pointer did something over the button: the idle time starts again, and a demo ends.</summary>
    private void Stir()
    {
        _stirred = Environment.TickCount64;
        if (_demoFrom != 0)
        {
            _demoFrom = 0;
            InvalidateVisual();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Stir();
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        _hovered = true;
        Stir();
        Animate();
        InvalidateVisual();
        base.OnPointerEntered(e);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _hovered = _pressed = false;
        _demoFrom = 0;
        Animate();
        InvalidateVisual();
        base.OnPointerExited(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        // A right-click is not a click: some buttons show their choices on it.
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
        Stir();
        InvalidateVisual();
        base.OnPointerPressed(e);
        if (IsEnabled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _held = true;
            Held?.Invoke();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        bool click = _pressed && _hovered && IsEnabled;
        _pressed = false;
        InvalidateVisual();
        base.OnPointerReleased(e);
        EndHold();
        if (click)
            Click?.Invoke();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndHold();
    }

    private bool _held;

    /// <summary>Let go wherever the pointer is - a hold ends with the press, not with the pointer
    /// leaving the button.</summary>
    private void EndHold()
    {
        if (!_held)
            return;
        _held = false;
        LetGo?.Invoke();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsEnabledProperty)
            InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        // Transparent fill, so the whole box takes the pointer and not only the glyph.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        var colour = !IsEnabled ? SidPlayerPalette.ControlDisabled
            : _lit ? SidPlayerPalette.VoiceColour(1)
            : _hovered ? SidPlayerPalette.ControlHover
            : Quiet ? SidPlayerPalette.Subtitle : SidPlayerPalette.Control;
        double w = Bounds.Width, h = Bounds.Height;
        double inset = _pressed ? 2 : 0;
        if (Round)
        {
            // The disc, lighter under the pointer; the glyph in the window's background on it.
            var accent = SidPlayerPalette.VoiceColour(1);
            var disc = !IsEnabled ? SidPlayerPalette.ControlDisabled
                : _hovered ? Color.FromRgb((byte)Math.Min(255, accent.R + 24), (byte)Math.Min(255, accent.G + 24), (byte)Math.Min(255, accent.B + 24)) : accent;
            double radius = (Math.Min(w, h) / 2) - 1 - inset;
            if (_glow > 0 && IsEnabled)
                Halo(context, new Point(w / 2, h / 2), radius, 10, 1);
            context.DrawEllipse(SidPlayerPalette.Brush(disc), null, new Point(w / 2, h / 2), radius, radius);
            colour = SidPlayerPalette.Background;
            if (_demoFrom != 0 && IsEnabled)
            {
                Rasterbars(context, new Point(w / 2, h / 2), radius);
                colour = Colors.White;
            }
        }

        var brush = SidPlayerPalette.Brush(colour);
        // Under the pointer a setting glows: a soft wash of the accent spreading from its middle.
        if (Quiet && _glow > 0 && IsEnabled)
        {
            var accent = SidPlayerPalette.VoiceColour(1);
            var glow = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                RadiusX = RelativeScalar.Parse("50%"),
                RadiusY = RelativeScalar.Parse("50%"),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb((byte)((_lit ? 120 : 90) * _glow), accent.R, accent.G, accent.B), 0.35),
                    new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1),
                ],
            };
            context.DrawEllipse(glow, null, new Point(w / 2, h / 2), w / 2, h / 2);
            // The glyph takes the accent as the glow comes.
            colour = Color.FromRgb((byte)(colour.R + (accent.R - colour.R) * _glow), (byte)(colour.G + (accent.G - colour.G) * _glow), (byte)(colour.B + (accent.B - colour.B) * _glow));
            brush = SidPlayerPalette.Brush(colour);
        }
        // A setting that is on sits on a disc of its own: the accent, mostly the window's own colour.
        if (Quiet && _lit && IsEnabled)
        {
            var accent = SidPlayerPalette.VoiceColour(1);
            var bg = SidPlayerPalette.Background;
            var disc = Color.FromRgb((byte)(bg.R + (accent.R - bg.R) * 0.2), (byte)(bg.G + (accent.G - bg.G) * 0.2), (byte)(bg.B + (accent.B - bg.B) * 0.2));
            double r = (Math.Min(w, h) / 2) - 1 - inset;
            context.DrawEllipse(SidPlayerPalette.Brush(_hovered ? Color.FromRgb((byte)(disc.R + 10), (byte)(disc.G + 10), (byte)(disc.B + 10)) : disc), null, new Point(w / 2, h / 2), r, r);
        }
        double glyph = Round ? 0.4 : Quiet ? 0.55 : 0.56;
        var box = new Rect((w * (1 - glyph) / 2) + inset, (h * (1 - glyph) / 2) + inset, (w * glyph) - (inset * 2), (h * glyph) - (inset * 2));
        // A play triangle sits a little right of the middle, to look centred.
        if (Round && _glyph == TransportGlyph.Play)
            box = box.Translate(new Vector(w * 0.04, 0));

        // Under the pointer the controls glow cyan-blue round their own shape: its outline stroked in
        // layers, wide and faint to narrow and strong, the glyph itself drawn over them.
        if (!Quiet && !Round && _glow > 0 && IsEnabled && _glyph is TransportGlyph.Previous or TransportGlyph.Next or TransportGlyph.FastForward)
        {
            var cyan = Color.FromRgb(0x3F, 0xC8, 0xFF);
            foreach (var (width, alpha) in new[] { (9.0, 34), (6.0, 58), (3.5, 96), (1.8, 150) })
            {
                var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(alpha * _glow), cyan.R, cyan.G, cyan.B)), width, lineJoin: PenLineJoin.Round);
                Shape(context, null, pen, box);
            }
        }

        if (_glyph is TransportGlyph.Previous or TransportGlyph.Next or TransportGlyph.FastForward)
            Shape(context, brush, null, box);

        switch (_glyph)
        {
            case TransportGlyph.Play:
                Triangle(context, brush, box, pointingLeft: false);
                break;
            case TransportGlyph.Pause:
                double bar = box.Width * 0.3;
                context.FillRectangle(brush, new Rect(box.Left, box.Top, bar, box.Height));
                context.FillRectangle(brush, new Rect(box.Right - bar, box.Top, bar, box.Height));
                break;
            case TransportGlyph.Repeat:
                Loop(context, colour, brush, box);
                break;
            case TransportGlyph.Crossfade:
                Cross(context, colour, box);
                break;
            case TransportGlyph.Shuffle:
                Shuffled(context, colour, brush, box);
                break;
            case TransportGlyph.Dj:
                Face(context, colour, brush, box);
                break;
            case TransportGlyph.FullScreen:
            case TransportGlyph.LeaveFullScreen:
                Corners(context, colour, box, outward: _glyph == TransportGlyph.FullScreen);
                break;
        }

        if (_lit && _badgeText is { } badge)
            badge.Draw(context, new Point(w - badge.Width - 1, h - badge.Height + 1));
    }

    /// <summary>The shapes of previous, next and fast-forward, filled with <paramref name="brush"/> or
    /// outlined by <paramref name="pen"/> - the outline is what their glow is made of.</summary>
    private void Shape(DrawingContext context, IBrush? brush, IPen? pen, Rect box)
    {
        switch (_glyph)
        {
            case TransportGlyph.Previous:
                Triangle(context, brush, box, pointingLeft: true, pen);
                context.DrawRectangle(brush, pen, new Rect(box.Left - (box.Width * 0.22), box.Top, box.Width * 0.16, box.Height));
                break;
            case TransportGlyph.Next:
                Triangle(context, brush, box, pointingLeft: false, pen);
                context.DrawRectangle(brush, pen, new Rect(box.Right + (box.Width * 0.06), box.Top, box.Width * 0.16, box.Height));
                break;
            case TransportGlyph.FastForward:
                // Two triangles nose to tail, as a tape deck marks it.
                var half = new Rect(box.Left - (box.Width * 0.1), box.Top + (box.Height * 0.12), box.Width * 0.6, box.Height * 0.76);
                Triangle(context, brush, half, pointingLeft: false, pen);
                Triangle(context, brush, half.Translate(new Vector(box.Width * 0.6, 0)), pointingLeft: false, pen);
                break;
        }
    }

    /// <summary>A cyan-blue glow outside <paramref name="radius"/>, fading out over <paramref name="reach"/> more:
    /// as strong as the hover has come.</summary>
    private void Halo(DrawingContext context, Point centre, double radius, double reach, double strength)
    {
        double outer = radius + reach;
        var cyan = Color.FromRgb(0x3F, 0xC8, 0xFF);
        var glow = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = RelativeScalar.Parse("50%"),
            RadiusY = RelativeScalar.Parse("50%"),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(0, cyan.R, cyan.G, cyan.B), 0),
                new GradientStop(Color.FromArgb(0, cyan.R, cyan.G, cyan.B), (radius - 2) / outer),
                new GradientStop(Color.FromArgb((byte)(170 * _glow * strength), cyan.R, cyan.G, cyan.B), (radius + 1) / outer),
                new GradientStop(Color.FromArgb(0, cyan.R, cyan.G, cyan.B), 1),
            ],
        };
        context.DrawEllipse(glow, null, centre, outer, outer);
    }

    /// <summary>The classic C64 raster-bar demo inside the round button: copper bars - each a run of
    /// lines shading from dark to bright to dark - weaving up and down on sines over a dark blue
    /// screen, in the C64's colours.</summary>
    private void Rasterbars(DrawingContext context, Point centre, double radius)
    {
        double t = (Environment.TickCount64 - _demoFrom) / 1000.0;
        // The last second fades the demo out.
        double fade = Math.Clamp((DemoMs / 1000.0) - t, 0, 1);
        using var clip = context.PushGeometryClip(new EllipseGeometry(new Rect(centre.X - radius, centre.Y - radius, radius * 2, radius * 2)));
        context.FillRectangle(new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x40)), new Rect(centre.X - radius, centre.Y - radius, radius * 2, radius * 2));
        (byte R, byte G, byte B)[] palette = [(0xFF, 0x40, 0x40), (0xFF, 0xA0, 0x30), (0xFF, 0xF0, 0x50), (0x60, 0xE0, 0x60), (0x50, 0xD8, 0xFF), (0x60, 0x70, 0xFF), (0xC0, 0x60, 0xFF)];
        int lines = 9;
        for (int i = 0; i < palette.Length; i++)
        {
            double y = centre.Y + (radius * 0.55 * Math.Sin((t * 2.2) + (i * 0.8))) + (radius * 0.12 * Math.Sin((t * 5.1) + i));
            var (r, g, b) = palette[i];
            for (int l = 0; l < lines; l++)
            {
                double shade = 1 - (Math.Abs(l - ((lines - 1) / 2.0)) / (lines / 2.0) * 0.85);
                var c = Color.FromRgb((byte)((r * shade * fade) + (0x10 * (1 - fade))), (byte)((g * shade * fade) + (0x10 * (1 - fade))), (byte)((b * shade * fade) + (0x40 * (1 - fade))));
                context.FillRectangle(new SolidColorBrush(c), new Rect(centre.X - radius, y + l - (lines / 2.0), radius * 2, 1));
            }
        }
    }

    /// <summary>Four corners, as a player marks full screen: at the box's corners, opening inwards,
    /// to go full screen; drawn in towards the middle, opening outwards, to leave it.</summary>
    private static void Corners(DrawingContext context, Color colour, Rect box, bool outward)
    {
        var pen = new Pen(new SolidColorBrush(colour), Math.Max(1.4, box.Width * 0.11), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        double arm = box.Width * 0.34;
        foreach (var (corner, inX, inY) in new[] { (box.TopLeft, 1.0, 1.0), (box.TopRight, -1.0, 1.0), (box.BottomLeft, 1.0, -1.0), (box.BottomRight, -1.0, -1.0) })
        {
            // Leaving: the bend moved in from the corner, its arms reaching back out.
            var bend = outward ? corner : new Point(corner.X + (inX * arm), corner.Y + (inY * arm));
            double way = outward ? 1 : -1;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(bend.X + (way * inX * arm), bend.Y), false);
                g.LineTo(bend);
                g.LineTo(new Point(bend.X, bend.Y + (way * inY * arm)));
                g.EndFigure(false);
            }
            context.DrawGeometry(null, pen, geometry);
        }
    }

    /// <summary>Two arrows round a loop, as a player marks repeat: along the top to the right, and
    /// back along the bottom to the left.</summary>
    private static void Loop(DrawingContext context, Color colour, IBrush brush, Rect box)
    {
        var loop = box.Deflate(new Thickness(0, box.Height * 0.14));
        double round = loop.Height * 0.42, head = loop.Height * 0.36;
        var pen = SidPlayerPalette.Pen(colour, Math.Max(1.6, loop.Height * 0.15));
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(loop.Right - head, loop.Top), false);
            path.LineTo(new Point(loop.Left + round, loop.Top));
            path.ArcTo(new Point(loop.Left, loop.Top + round), new Size(round, round), 0, false, SweepDirection.CounterClockwise);
            path.LineTo(new Point(loop.Left, loop.Bottom - round));
            path.EndFigure(false);
            path.BeginFigure(new Point(loop.Left + head, loop.Bottom), false);
            path.LineTo(new Point(loop.Right - round, loop.Bottom));
            path.ArcTo(new Point(loop.Right, loop.Bottom - round), new Size(round, round), 0, false, SweepDirection.CounterClockwise);
            path.LineTo(new Point(loop.Right, loop.Top + round));
            path.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
        Triangle(context, brush, new Rect(loop.Right - head, loop.Top - (head / 2), head, head), pointingLeft: false);
        Triangle(context, brush, new Rect(loop.Left, loop.Bottom - (head / 2), head, head), pointingLeft: true);
    }

    /// <summary>One volume falling as another rises across it, over the line they stand on - as a
    /// mixer marks a crossfade, and not the crossed arrows of shuffle.</summary>
    private static void Cross(DrawingContext context, Color colour, Rect box)
    {
        var area = box.Deflate(new Thickness(0, box.Height * 0.1));
        var pen = SidPlayerPalette.Pen(colour, Math.Max(1.6, area.Height * 0.14));
        double floor = area.Bottom, top = area.Top;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(area.Left, top), false);
            path.LineTo(new Point(area.Right, floor));
            path.EndFigure(false);
            path.BeginFigure(new Point(area.Left, floor), false);
            path.LineTo(new Point(area.Right, top));
            path.EndFigure(false);
            path.BeginFigure(new Point(area.Left - area.Width * 0.08, floor), false);
            path.LineTo(new Point(area.Right + area.Width * 0.08, floor));
            path.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
    }

    /// <summary>Two arrows crossing on their way to the right, as a player marks shuffle.</summary>
    private static void Shuffled(DrawingContext context, Color colour, IBrush brush, Rect box)
    {
        var area = box.Deflate(new Thickness(0, box.Height * 0.14));
        double head = area.Height * 0.36;
        double end = area.Right - head * 0.9;
        var pen = SidPlayerPalette.Pen(colour, Math.Max(1.6, area.Height * 0.14));
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            double middle = area.Left + (end - area.Left) * 0.5;
            path.BeginFigure(new Point(area.Left, area.Top), false);
            path.CubicBezierTo(new Point(middle, area.Top), new Point(middle, area.Bottom), new Point(end, area.Bottom));
            path.EndFigure(false);
            path.BeginFigure(new Point(area.Left, area.Bottom), false);
            path.CubicBezierTo(new Point(middle, area.Bottom), new Point(middle, area.Top), new Point(end, area.Top));
            path.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
        Triangle(context, brush, new Rect(area.Right - head, area.Top - (head / 2), head, head), pointingLeft: false);
        Triangle(context, brush, new Rect(area.Right - head, area.Bottom - (head / 2), head, head), pointingLeft: false);
    }

    /// <summary>A smiling face - the DJ who introduces the tunes: its round outline, two eyes and the
    /// smile, under a pair of headphones.</summary>
    private static void Face(DrawingContext context, Color colour, IBrush brush, Rect box)
    {
        double w = box.Width, h = box.Height;
        var centre = new Point(box.Center.X, box.Center.Y + (h * 0.06));
        double radius = w * 0.4;
        double line = Math.Max(1.4, h * 0.1);
        var pen = SidPlayerPalette.Pen(colour, line);
        context.DrawEllipse(null, pen, centre, radius, radius);

        // The eyes, and the smile below them.
        double eye = Math.Max(1.1, w * 0.065);
        context.DrawEllipse(brush, null, new Point(centre.X - (radius * 0.38), centre.Y - (radius * 0.2)), eye, eye);
        context.DrawEllipse(brush, null, new Point(centre.X + (radius * 0.38), centre.Y - (radius * 0.2)), eye, eye);
        double smile = radius * 0.5;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(centre.X - smile, centre.Y + (radius * 0.18)), false);
            path.ArcTo(new Point(centre.X + smile, centre.Y + (radius * 0.18)), new Size(smile, smile), 0, false, SweepDirection.CounterClockwise);
            path.EndFigure(false);

            // The headphones' band, over the top of the head from ear to ear.
            double band = radius * 1.22;
            path.BeginFigure(new Point(centre.X - band, centre.Y), false);
            path.ArcTo(new Point(centre.X + band, centre.Y), new Size(band, band), 0, false, SweepDirection.Clockwise);
            path.EndFigure(false);
        }
        context.DrawGeometry(null, SidPlayerPalette.Pen(colour, line * 0.85), geometry);

        // Its cups over the ears.
        double cupW = w * 0.2, cupH = h * 0.42, cupR = cupW * 0.45;
        double reach = radius * 1.22;
        context.DrawRectangle(brush, null, new Rect(centre.X - reach - (cupW / 2), centre.Y - (cupH * 0.35), cupW, cupH), cupR, cupR);
        context.DrawRectangle(brush, null, new Rect(centre.X + reach - (cupW / 2), centre.Y - (cupH * 0.35), cupW, cupH), cupR, cupR);
    }

    private static void Triangle(DrawingContext context, IBrush? brush, Rect box, bool pointingLeft, IPen? pen = null)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            if (pointingLeft)
            {
                path.BeginFigure(new Point(box.Right, box.Top), true);
                path.LineTo(new Point(box.Right, box.Bottom));
                path.LineTo(new Point(box.Left, box.Top + (box.Height / 2)));
            }
            else
            {
                path.BeginFigure(new Point(box.Left, box.Top), true);
                path.LineTo(new Point(box.Left, box.Bottom));
                path.LineTo(new Point(box.Right, box.Top + (box.Height / 2)));
            }

            path.EndFigure(true);
        }

        context.DrawGeometry(brush, pen, geometry);
    }
}
