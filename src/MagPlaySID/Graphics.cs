using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace MagPlaySid;

/// <summary>How the window is drawn on Windows - Menu > Graphics.</summary>
public enum GraphicsMode
{
    /// <summary>The graphics card's, the window handed to Windows' compositor as a visual of its own:
    /// Avalonia's usual way, the smoothest.</summary>
    Gpu,

    /// <summary>The graphics card's, drawn into the window's own surface as an ordinary window is.</summary>
    Compatible,

    /// <summary>The processor's alone.</summary>
    Software,
}

/// <summary>
/// The window drawn as <see cref="Settings.Graphics"/> asks, and kept from staying see-through. On some
/// computers - a Samsung notebook with Windows 11 - the graphics card's way opens a window whose title
/// bar is all that shows: clicks land and tunes play, but what is drawn never reaches the screen, and the
/// desktop shows through. A window drawn the usual way gives no sign of it, so the screen itself is read
/// a moment after the window opens, at points no other window covers, and set beside the window drawn
/// by the processor. When next to nothing matches, twice, MagPlaySID starts again a step plainer -
/// compatible, then software - and remembers it.
/// </summary>
internal static class Graphics
{
    /// <summary>The option on the command line that chooses the way: --graphics=gpu, compatible or
    /// software. It is remembered, so that a window that cannot be seen can be put right without it.</summary>
    private const string Option = "--graphics=";

    /// <summary>The way this run draws, read from the settings and the command line before the window opens.</summary>
    public static GraphicsMode Mode { get; private set; }

    /// <summary>Set to 1, the screen is taken to show nothing of the window: the fall back tried
    /// where every window shows.</summary>
    private const string PretendSeeThrough = "MAGPLAYSID_PRETEND_SEE_THROUGH";

    /// <summary>The way to draw, from the command line if it names one - remembered then - or as
    /// last chosen; the command line given back without the option.</summary>
    public static string[] Choose(string[] args)
    {
        var settings = Settings.Load();
        var mode = settings.Graphics;
        var rest = new List<string>();
        foreach (var arg in args)
        {
            if (ModeIn(arg) is { } chosen)
                mode = chosen;
            else
                rest.Add(arg);
        }
        if (mode != settings.Graphics)
        {
            settings.Graphics = mode;
            settings.Save();
        }
        Mode = Enum.IsDefined(mode) ? mode : GraphicsMode.Gpu;
        return [.. rest];
    }

    /// <summary>Whether the command line asks for another way than the one remembered.</summary>
    public static bool Changes(string[] args) =>
        args.Select(ModeIn).LastOrDefault(m => m is not null) is { } asked && asked != Settings.Load().Graphics;

    /// <summary>The way an argument names, if it is the option.</summary>
    private static GraphicsMode? ModeIn(string arg) =>
        arg.StartsWith(Option, StringComparison.OrdinalIgnoreCase)
        && Enum.TryParse<GraphicsMode>(arg[Option.Length..], ignoreCase: true, out var mode)
        && Enum.IsDefined(mode) ? mode : null;

    /// <summary>The builder told how to draw on Windows; elsewhere as it is.</summary>
    public static AppBuilder Apply(AppBuilder builder) => !OperatingSystem.IsWindows() ? builder : Mode switch
    {
        GraphicsMode.Compatible => builder.With(new Win32PlatformOptions
        {
            RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software],
            CompositionMode = [Win32CompositionMode.RedirectionSurface],
        }),
        GraphicsMode.Software => builder.With(new Win32PlatformOptions
        {
            RenderingMode = [Win32RenderingMode.Software],
            CompositionMode = [Win32CompositionMode.RedirectionSurface],
        }),
        _ => builder,
    };

    /// <summary>MagPlaySID started again drawing as <paramref name="mode"/>, with the same command line;
    /// false if it could not be.</summary>
    public static bool Restart(GraphicsMode mode)
    {
        try
        {
            var args = Environment.GetCommandLineArgs().Skip(1).Where(a => !a.StartsWith(Option, StringComparison.OrdinalIgnoreCase));
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            foreach (var arg in args)
                start.ArgumentList.Add(arg);
            start.ArgumentList.Add(Option + mode.ToString().ToLowerInvariant());
            return Process.Start(start) is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>The next way down from <paramref name="mode"/>; null below software.</summary>
    public static GraphicsMode? Plainer(GraphicsMode mode) => mode switch
    {
        GraphicsMode.Gpu => GraphicsMode.Compatible,
        GraphicsMode.Compatible => GraphicsMode.Software,
        _ => null,
    };

    /// <summary>
    /// <paramref name="window"/> watched once it has opened, while it is drawn by the graphics card:
    /// <paramref name="seeThrough"/> called if the screen shows next to nothing of it twice running.
    /// The looks are a second and a half apart and stop at the first that sees the window, or after
    /// half a minute; one where too few points can be read - other windows over it, another program
    /// in front - counts for neither.
    /// </summary>
    public static void Watch(Window window, Action seeThrough)
    {
        if (!OperatingSystem.IsWindows() || Mode == GraphicsMode.Software)
            return;
        bool pretend = Environment.GetEnvironmentVariable(PretendSeeThrough) == "1";
        int looks = 0, misses = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) =>
        {
            if (++looks > 20 || !window.IsVisible)
            {
                timer.Stop();
                return;
            }
            var seen = pretend ? 0.0 : Seen(window);
            if (seen is null)
                return;
            if (seen >= 0.5)
            {
                timer.Stop();
                return;
            }
            if (seen <= 0.1 && ++misses >= 2)
            {
                timer.Stop();
                seeThrough();
            }
        };
        timer.Start();
    }

    /// <summary>How much of <paramref name="window"/> the screen shows: of a grid of points over it that no
    /// other window covers, the share whose colour on the screen is the colour the window has there,
    /// drawn by the processor. Null when it cannot be told - too few points to read, or another program's
    /// window in front.</summary>
    private static double? Seen(Window window)
    {
        if (window.TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == 0 || IsIconic(hwnd))
            return null;
        GetWindowThreadProcessId(GetForegroundWindow(), out uint front);
        if (front != (uint)Environment.ProcessId)
            return null;
        double scale = window.RenderScaling;
        var size = new PixelSize((int)(window.ClientSize.Width * scale), (int)(window.ClientSize.Height * scale));
        if (size.Width < 64 || size.Height < 64)
            return null;

        // Drawn at half size: enough to compare colours at a few points, and half the work - this
        // runs on the window's thread while a tune may have just begun.
        var half = new PixelSize(size.Width / 2, size.Height / 2);
        byte[] drawn;
        try
        {
            using var bitmap = new RenderTargetBitmap(half, new Vector(48 * scale, 48 * scale));
            bitmap.Render(window);
            drawn = new byte[half.Width * half.Height * 4];
            var pin = GCHandle.Alloc(drawn, GCHandleType.Pinned);
            try
            {
                bitmap.CopyPixels(new PixelRect(half), pin.AddrOfPinnedObject(), drawn.Length, half.Width * 4);
            }
            finally
            {
                pin.Free();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return null;
        }

        var origin = new Point32();
        if (!ClientToScreen(hwnd, ref origin))
            return null;
        // The screen under the window copied once: a pixel read from the screen at a time waits on the
        // desktop's composing each time, and 63 of them held the window half a second.
        if (Screen(origin, size) is not { } shown)
            return null;
        int read = 0, alike = 0;
        const int Across = 9, Down = 7;
        for (int j = 1; j <= Down; j++)
        {
            for (int i = 1; i <= Across; i++)
            {
                int x = size.Width * i / (Across + 1), y = size.Height * j / (Down + 1);
                var at = new Point32 { X = origin.X + x, Y = origin.Y + y };
                // Only where the window itself is on top: not under a menu, a dialog or another program.
                if (GetAncestor(WindowFromPoint(at), RootAncestor) != hwnd)
                    continue;
                read++;
                int s = ((y * size.Width) + x) * 4, k = (((y / 2) * half.Width) + (x / 2)) * 4;
                if (Near(drawn[k + 2], shown[s + 2]) && Near(drawn[k + 1], shown[s + 1]) && Near(drawn[k], shown[s]))
                    alike++;
            }
        }
        return read >= 12 ? (double)alike / read : null;
    }

    /// <summary>The screen's pixels over <paramref name="size"/> from <paramref name="origin"/>, as
    /// blue, green, red, unused - copied in one go. Null when they cannot be read.</summary>
    private static byte[]? Screen(Point32 origin, PixelSize size)
    {
        nint screen = GetDC(0);
        if (screen == 0)
            return null;
        nint memory = 0, bits = 0, old = 0;
        try
        {
            memory = CreateCompatibleDC(screen);
            var info = new BitmapInfoHeader
            {
                Size = Marshal.SizeOf<BitmapInfoHeader>(),
                Width = size.Width,
                Height = -size.Height,
                Planes = 1,
                BitCount = 32,
            };
            bits = CreateDIBSection(screen, ref info, 0, out nint pixels, 0, 0);
            if (memory == 0 || bits == 0 || pixels == 0)
                return null;
            old = SelectObject(memory, bits);
            if (!BitBlt(memory, 0, 0, size.Width, size.Height, screen, origin.X, origin.Y, 0x00CC0020))
                return null;
            var copy = new byte[size.Width * size.Height * 4];
            Marshal.Copy(pixels, copy, 0, copy.Length);
            return copy;
        }
        finally
        {
            if (old != 0)
                SelectObject(memory, old);
            if (bits != 0)
                DeleteObject(bits);
            if (memory != 0)
                DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, ref BitmapInfoHeader info, uint usage, out nint bits, nint section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint thing);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(nint dc, int x, int y, int width, int height, nint from, int fromX, int fromY, uint op);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint thing);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint dc);

    /// <summary>Two colour values alike - the graphics card's smoothing and a screen's colour
    /// settings may move them a little.</summary>
    private static bool Near(byte a, byte b) => Math.Abs(a - b) <= 40;

    private const uint RootAncestor = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint hwnd, ref Point32 point);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point32 point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hwnd, nint dc);

}
