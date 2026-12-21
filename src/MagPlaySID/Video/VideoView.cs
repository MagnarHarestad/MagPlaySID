using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using MagPlaySid.Player;
using SkiaSharp;

namespace MagPlaySid.Video;

/// <summary>
/// A film's picture, where the meter is - fitted in, black beside it - and, full screen, a player's
/// controls over its foot as VLC has them: play and pause, the time to jump in, the volume, the
/// soundtrack and the subtitles. They show when the mouse moves and fade when it rests, the pointer
/// with them.
/// </summary>
internal sealed class VideoView : Grid
{
    private readonly Picture _picture = new();
    private readonly Border _bar;
    private readonly TransportButton _playPause = new(TransportGlyph.Pause) { Round = true, Width = 44, Height = 44 };
    private readonly TransportButton _leave = new(TransportGlyph.LeaveFullScreen) { Quiet = true };
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 1, Width = 110, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 64, TextAlignment = TextAlignment.Right };
    private readonly TextBlock _length = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 64 };
    private readonly Button _sound = Choice("Soundtrack");
    private readonly Button _subtitles = Choice("Subtitles");
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private bool _fullScreen, _seeking, _setting, _menuOpen;
    private TimeSpan? _filmLength;
    private Point _lastPointer;

    public VideoView()
    {
        ClipToBounds = true;
        Background = Brushes.Black;
        Children.Add(_picture);

        var light = SidPlayerPalette.Brush(SidPlayerPalette.Title);
        _time.Foreground = _length.Foreground = light;
        var back = Small("−10 s", () => Skip?.Invoke(-10));
        var ahead = Small("+10 s", () => Skip?.Invoke(10));
        var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 4, 0, 0) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        left.Children.Add(_playPause);
        left.Children.Add(back);
        left.Children.Add(ahead);
        left.Children.Add(new TextBlock { Text = "Volume", Foreground = light, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) });
        left.Children.Add(_volume);
        DockPanel.SetDock(left, Dock.Left);
        buttons.Children.Add(left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        right.Children.Add(_sound);
        right.Children.Add(_subtitles);
        right.Children.Add(_leave);
        DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(right);

        var seekRow = new DockPanel();
        DockPanel.SetDock(_time, Dock.Left);
        DockPanel.SetDock(_length, Dock.Right);
        _time.Margin = new Thickness(0, 0, 10, 0);
        _length.Margin = new Thickness(10, 0, 0, 0);
        seekRow.Children.Add(_time);
        seekRow.Children.Add(_length);
        seekRow.Children.Add(_seek);

        _bar = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(24, 10, 24, 14),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Color.FromArgb(0xD8, 0x08, 0x08, 0x10), 0.45) },
            },
            Child = new StackPanel { Children = { seekRow, buttons } },
            IsVisible = false,
            Opacity = 0,
            Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(350) }],
        };
        Children.Add(_bar);

        _playPause.Click += () => PlayPause?.Invoke();
        _leave.Click += () => LeaveFullScreen?.Invoke();
        ToolTip.SetTip(_leave, "Leave full screen (Esc)");
        _sound.Click += (_, _) => OpenMenu(_sound, SoundMenu());
        _subtitles.Click += (_, _) => OpenMenu(_subtitles, SubtitleMenu());

        // The time bar jumps when it is let go of, not at each step of a drag: each jump starts the film again there.
        _seek.AddHandler(PointerPressedEvent, (_, _) => _seeking = true, handledEventsToo: true);
        _seek.AddHandler(PointerReleasedEvent, (_, _) => Seeked(), handledEventsToo: true);
        _seek.AddHandler(PointerCaptureLostEvent, (_, _) => Seeked(), handledEventsToo: true);
        _seek.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && _seeking && _filmLength is { } length)
                _time.Text = Clock(length * _seek.Value);
        };
        _volume.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_setting)
                VolumeChanged?.Invoke((float)_volume.Value);
        };

        _rest.Tick += (_, _) => Rest();
        PointerMoved += (_, e) =>
        {
            // A pointer that has not moved - the screen redrawn under it - does not wake the controls.
            var at = e.GetPosition(this);
            if (Math.Abs(at.X - _lastPointer.X) + Math.Abs(at.Y - _lastPointer.Y) < 2)
                return;
            _lastPointer = at;
            Wake();
        };
        // The picture's own clicks stay here: a meter's click goes on to the next tune, a film's does not.
        // A double click goes full screen and back, as in a film player.
        // Nothing pressed on the film goes through to the meter beneath, which would change meter.
        PointerPressed += (_, e) => e.Handled = true;
        _picture.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2)
                ToggleFullScreen?.Invoke();
            else
                Wake();
        };
    }

    /// <summary>Asked of the window: to pause or play on, jump by seconds or to a share of the film,
    /// set the volume, and go full screen or leave it.</summary>
    public event Action? PlayPause;
    public event Action<double>? Skip;
    public event Action<double>? SeekTo;
    public event Action<float>? VolumeChanged;
    public event Action? LeaveFullScreen;
    public event Action? ToggleFullScreen;

    /// <summary>Another soundtrack chosen: the film to be played on with it from where it is.</summary>
    public event Action? SoundtrackChosen;

    /// <summary>The film shown: its frames and its tracks.</summary>
    public VideoDecoder? Decoder { get; set; }

    /// <summary>The picture for the sound heard now - the film's sample <paramref name="heard"/> -
    /// and where it is in the film, for the controls.</summary>
    public void Update(long heard, TimeSpan position, TimeSpan? length, bool paused)
    {
        // The subtitles risen above the controls while they show.
        float lift = _bar.IsVisible && _bar.Opacity > 0 ? (float)_bar.Bounds.Height : 0;
        if (Decoder is { } decoder && _picture.Take(decoder, heard / (double)AudioTune.SampleRate, lift))
            _picture.InvalidateVisual();
        if (!_bar.IsVisible)
            return;
        _filmLength = length;
        _playPause.Glyph = paused ? TransportGlyph.Play : TransportGlyph.Pause;
        if (_seeking)
            return;
        _time.Text = Clock(position);
        _length.Text = length is { } total ? Clock(total) : "";
        _seek.IsEnabled = length is { TotalSeconds: > 0 };
        if (length is { TotalSeconds: > 0 } whole)
            _seek.Value = Math.Clamp(position / whole, 0, 1);
    }

    /// <summary>The listener's volume, 0-1, shown on the controls' slider.</summary>
    public float Volume
    {
        set
        {
            _setting = true;
            _volume.Value = value;
            _setting = false;
        }
    }

    /// <summary>Full screen: the controls come with the mouse. Not: the picture alone, the window's own
    /// controls below it.</summary>
    public bool FullScreen
    {
        get => _fullScreen;
        set
        {
            _fullScreen = value;
            if (value)
            {
                Wake();
            }
            else
            {
                _rest.Stop();
                _bar.IsVisible = false;
                _bar.Opacity = 0;
                Cursor = Cursor.Default;
            }
        }
    }

    /// <summary>The picture let go of: no film, or another.</summary>
    public void Clear()
    {
        Decoder = null;
        _picture.Clear();
        _picture.InvalidateVisual();
    }

    private void Wake()
    {
        if (!_fullScreen)
            return;
        _bar.IsVisible = true;
        _bar.Opacity = 1;
        Cursor = Cursor.Default;
        _rest.Stop();
        _rest.Start();
    }

    /// <summary>The mouse at rest a while: the controls fade and the pointer goes - unless it is on
    /// the controls, or one of their menus is open.</summary>
    private void Rest()
    {
        if (_bar.IsPointerOver || _menuOpen || _seeking)
            return;
        _rest.Stop();
        _bar.Opacity = 0;
        Cursor = new Cursor(StandardCursorType.None);
        DispatcherTimer.RunOnce(() =>
        {
            if (_bar.Opacity == 0)
                _bar.IsVisible = false;
        }, TimeSpan.FromMilliseconds(400));
    }

    private void Seeked()
    {
        if (!_seeking)
            return;
        _seeking = false;
        if (_seek.IsEnabled)
            SeekTo?.Invoke(_seek.Value);
    }

    private static string Clock(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    private static Button Choice(string text) => new()
    {
        Content = text + "  ▾",
        Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
        Foreground = SidPlayerPalette.Brush(SidPlayerPalette.Title),
        VerticalAlignment = VerticalAlignment.Center,
        Padding = new Thickness(12, 5),
    };

    private static Button Small(string text, Action click)
    {
        var button = Choice(text);
        button.Content = text;
        button.Click += (_, _) => click();
        return button;
    }

    private void OpenMenu(Control at, MenuFlyout menu)
    {
        _menuOpen = true;
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            Wake();
        };
        menu.ShowAt(at);
    }

    /// <summary>The film's soundtracks - its languages - the one playing checked. Another chosen
    /// plays on from where the film is, made again with it.</summary>
    private MenuFlyout SoundMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.Top };
        if (Decoder is not { } decoder)
            return menu;
        var (sound, chosen, _, _) = decoder.Tracks;
        if (sound.Count == 0)
            menu.Items.Add(new MenuItem { Header = "No soundtrack", IsEnabled = false });
        foreach (var (id, name) in sound)
        {
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.Radio, IsChecked = id == chosen };
            item.Click += (_, _) =>
            {
                if (id == chosen)
                    return;
                decoder.ChooseSound(id);
                SoundtrackChosen?.Invoke();
            };
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>The film's subtitles and any beside it or added from a file, none, one added, and
    /// shown sooner or later.</summary>
    private MenuFlyout SubtitleMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.Top };
        if (Decoder is not { } decoder)
            return menu;
        var (_, _, subtitles, chosen) = decoder.Tracks;
        var off = new MenuItem { Header = "None", ToggleType = MenuItemToggleType.Radio, IsChecked = chosen.Length == 0 };
        off.Click += (_, _) => decoder.ChooseSubtitles("");
        menu.Items.Add(off);
        foreach (var (key, name) in subtitles)
        {
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.Radio, IsChecked = key == chosen };
            item.Click += (_, _) => decoder.ChooseSubtitles(key);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var add = new MenuItem { Header = "Add subtitle file..." };
        add.Click += async (_, _) => await AddSubtitlesAsync(decoder);
        menu.Items.Add(add);
        long delay = decoder.SubtitleDelay;
        var sooner = new MenuItem { Header = "Show them sooner (−0.5 s)" };
        sooner.Click += (_, _) => decoder.SubtitleDelay -= 500;
        var later = new MenuItem { Header = "Show them later (+0.5 s)" };
        later.Click += (_, _) => decoder.SubtitleDelay += 500;
        menu.Items.Add(sooner);
        menu.Items.Add(later);
        if (delay != 0)
        {
            var reset = new MenuItem { Header = $"On time again (now {delay / 1000.0:+0.0;−0.0} s)" };
            reset.Click += (_, _) => decoder.SubtitleDelay = 0;
            menu.Items.Add(reset);
        }
        return menu;
    }

    private async Task AddSubtitlesAsync(VideoDecoder decoder)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return;
        _menuOpen = true;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Add subtitles",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Subtitles") { Patterns = ["*.srt", "*.vtt", "*.ass", "*.ssa"] },
                    new FilePickerFileType("Every file") { Patterns = ["*"] },
                ],
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path && !decoder.AddSubtitles(path))
                _picture.Say("These subtitles could not be read");
        }
        finally
        {
            _menuOpen = false;
            Wake();
        }
    }

    /// <summary>
    /// The frame drawn, fitted into the view with black beside it, and the subtitles over it - white
    /// edged in black, near its foot, risen above the controls while they show.
    /// </summary>
    private sealed class Picture : Control
    {
        private SKImage? _image;
        private string? _words;
        private double _aspect = 1;
        private float _lift;
        private readonly object _lock = new();

        // Images replaced are let go of a few frames later: one may still be drawing on the render thread.
        private readonly Queue<SKImage> _retired = new();

        /// <summary>The frame and words for <paramref name="seconds"/> into the film: true when either changed.</summary>
        public bool Take(VideoDecoder decoder, double seconds, float lift)
        {
            string? words = decoder.SubtitleAt(seconds);
            lock (_lock)
            {
                bool changed = words != _words || lift != _lift;
                (_words, _lift, _aspect) = (words, lift, decoder.PixelAspect);
                if (decoder.FrameAt(seconds) is not { } frame)
                    return changed;
                if (_image is not null)
                    _retired.Enqueue(_image);
                _image = frame;
                while (_retired.Count > 3)
                    _retired.Dequeue().Dispose();
                return true;
            }
        }

        /// <summary>A few words shown where the subtitles go, for a moment.</summary>
        public void Say(string words)
        {
            lock (_lock)
                _words = words;
            InvalidateVisual();
        }

        public void Clear()
        {
            lock (_lock)
            {
                if (_image is not null)
                    _retired.Enqueue(_image);
                _image = null;
                _words = null;
            }
        }

        public override void Render(DrawingContext context)
        {
            SKImage? image;
            string? words;
            lock (_lock)
                (image, words) = (_image, _words);
            if (image is not null || words is not null)
                context.Custom(new Paint(new Rect(Bounds.Size), image, words, _aspect, _lift, _lock));
        }

        private sealed class Paint(Rect bounds, SKImage? image, string? words, double aspect, float lift, object guard) : ICustomDrawOperation
        {
            private static readonly SKTypeface Face = SKTypeface.FromFamilyName(null, SKFontStyle.Bold) ?? SKTypeface.Default;

            public Rect Bounds => bounds;

            public bool HitTest(Point p) => false;

            public bool Equals(ICustomDrawOperation? other) => false;

            public void Dispose() { }

            public void Render(ImmediateDrawingContext context)
            {
                if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                    return;
                using var lease = feature.Lease();
                var canvas = lease.SkCanvas;
                float width = (float)bounds.Width, height = (float)bounds.Height;
                var to = SKRect.Create(0, 0, width, height);
                lock (guard)
                {
                    if (image is not null && image.Handle != IntPtr.Zero)
                    {
                        float shown = (float)(image.Width * aspect);
                        float scale = Math.Min(width / shown, height / image.Height);
                        float w = shown * scale, h = image.Height * scale;
                        to = SKRect.Create((width - w) / 2, (height - h) / 2, w, h);
                        using var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium, IsAntialias = false };
                        canvas.DrawImage(image, to, paint);
                    }
                }
                if (!string.IsNullOrWhiteSpace(words))
                    DrawWords(canvas, words, to, height, lift);
            }

            /// <summary>The words wrapped to the picture's width, each line centred, the last near its foot.</summary>
            private static void DrawWords(SKCanvas canvas, string words, SKRect picture, float height, float lift)
            {
                float size = Math.Clamp(picture.Height * 0.055f, 13, 54);
                using var fill = new SKPaint { Typeface = Face, TextSize = size, IsAntialias = true, Color = SKColors.White };
                using var edge = new SKPaint
                {
                    Typeface = Face, TextSize = size, IsAntialias = true, Color = new SKColor(0, 0, 0, 230),
                    Style = SKPaintStyle.Stroke, StrokeWidth = size * 0.16f, StrokeJoin = SKStrokeJoin.Round,
                };
                float most = picture.Width * 0.9f;
                var lines = new List<string>();
                foreach (string line in words.Split('\n'))
                    Wrap(line.Trim(), fill, most, lines);
                float spacing = size * 1.25f;
                float bottom = Math.Min(picture.Bottom, height - lift) - (size * 0.7f);
                float y = bottom - ((lines.Count - 1) * spacing);
                foreach (string line in lines)
                {
                    float x = picture.MidX - (fill.MeasureText(line) / 2);
                    canvas.DrawText(line, x, y, edge);
                    canvas.DrawText(line, x, y, fill);
                    y += spacing;
                }
            }

            private static void Wrap(string line, SKPaint paint, float most, List<string> lines)
            {
                if (paint.MeasureText(line) <= most)
                {
                    lines.Add(line);
                    return;
                }
                var current = "";
                foreach (string word in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    string longer = current.Length == 0 ? word : current + " " + word;
                    if (current.Length > 0 && paint.MeasureText(longer) > most)
                    {
                        lines.Add(current);
                        current = word;
                    }
                    else
                        current = longer;
                }
                if (current.Length > 0)
                    lines.Add(current);
            }
        }
    }
}
