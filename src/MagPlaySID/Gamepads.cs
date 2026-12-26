using System.Buffers.Binary;
using System.Runtime.InteropServices;
using MagPlaySid.Video;

namespace MagPlaySid;

/// <summary>
/// The joysticks and gamepads of the computer, all of them read as one: a stick that leans to the
/// right and down as far as it is held, and a button that is pressed, whichever it is. The hat - the
/// cross under the thumb - counts as a stick.
/// They are read on a thread of their own, as asking for one that is not there can take a while, and
/// only as long as someone goes on saying <see cref="Want"/>. One plugged in later is found within
/// a few seconds.
/// Windows: XInput for the Xbox kind and winmm for every other. One that both know is read twice, which
/// does no harm: the stick held furthest counts, and two presses at the same moment are one. Linux: the
/// kernel's /dev/input/js files. macOS: Apple's GameController, which knows gamepads but no
/// joysticks; it has only been compiled, never run on a Mac.
/// </summary>
internal sealed class Gamepads
{
    /// <summary>The milliseconds between two readings, how long they go on after the last
    /// <see cref="Want"/>, and between two looks for one that has been plugged in.</summary>
    private const int Apart = 8, Lasting = 600, LooksApart = 2500;

    private readonly IReadOnlyList<Source>? _given;
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _lock = new();
    private Thread? _reader;
    private long _until;
    private float _x, _y;
    private int _presses;

    /// <summary>Those of this computer, or for a test the ones given.</summary>
    public Gamepads(IReadOnlyList<Source>? sources = null) => _given = sources;

    /// <summary>How the stick is held, -1 to 1: to the right, and up. And how many times a button has
    /// been pressed since the program started.</summary>
    public (float X, float Y, int Presses) Now
    {
        get
        {
            lock (_lock)
                return (_x, _y, _presses);
        }
    }

    /// <summary>They are to be read for a moment more: said again for every picture that uses them.</summary>
    public void Want()
    {
        long now = Environment.TickCount64;
        bool asleep = now > Interlocked.Exchange(ref _until, now + Lasting);
        if (_reader is null)
        {
            _reader = new Thread(Read) { IsBackground = true, Name = "Gamepads" };
            _reader.Start();
        }
        else if (asleep)
            _wake.Set();
    }

    private void Read()
    {
        var sources = new List<Source>(_given ?? Ours());
        // What was done while nobody asked, in another program perhaps, is not meant for this one.
        bool first = true;
        while (sources.Count > 0)
        {
            var hands = new Hands();
            for (int i = sources.Count - 1; i >= 0; i--)
            {
                try
                {
                    sources[i].Read(ref hands);
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
                {
                    // This system does not have it.
                    sources.RemoveAt(i);
                }
            }
            if (first)
                hands = default;
            bool wanted = Environment.TickCount64 <= Interlocked.Read(ref _until);
            lock (_lock)
            {
                // Left alone, no stick is held any longer.
                (_x, _y) = wanted ? (hands.X, hands.Y) : (0, 0);
                if (hands.Pressed)
                    _presses++;
            }
            first = !wanted;
            if (wanted)
                Thread.Sleep(Apart);
            else
                _wake.WaitOne();
        }
    }

    private static List<Source> Ours() =>
        OperatingSystem.IsWindows() ? [new XInput(), new WinMm()]
        : OperatingSystem.IsLinux() ? [new LinuxJoysticks()]
        : OperatingSystem.IsMacOS() ? [new AppleControllers()]
        : [];

    /// <summary>What all the sticks and buttons do at one moment.</summary>
    internal struct Hands
    {
        public float X, Y;
        public bool Pressed;

        /// <summary>A stick held so: of several, the one held furthest each way.</summary>
        public void Stick(float x, float y)
        {
            if (Math.Abs(x) > Math.Abs(X))
                X = x;
            if (Math.Abs(y) > Math.Abs(Y))
                Y = y;
        }
    }

    /// <summary>One way of reading them.</summary>
    internal abstract class Source
    {
        public abstract void Read(ref Hands hands);
    }

    /// <summary>One way a stick goes. A stick never rests quite in the middle: a little to a side is
    /// no movement. And it counts only once it has been seen near the middle: some things that are no joysticks
    /// say they are, and lie at one end for good.</summary>
    private struct Way
    {
        private const float Still = 0.2f, Near = 0.35f;
        private bool _rested;

        public float Of(float held)
        {
            float far = Math.Abs(held);
            _rested |= far < Near;
            return !_rested || far <= Still ? 0 : Math.Sign(held) * Math.Min(1, (far - Still) / (1 - Still));
        }
    }

    /// <summary>One joystick: its stick and its hat, and which buttons were down the last time.</summary>
    private sealed class Pad
    {
        private Way _x, _y, _hatX, _hatY;
        private uint _down = uint.MaxValue;

        public void Say(ref Hands hands, float x, float y, float hatX, float hatY, uint down)
        {
            hands.Stick(_x.Of(x), _y.Of(y));
            hands.Stick(_hatX.Of(hatX), _hatY.Of(hatY));
            // Those down when it is first seen have not been pressed: a joystick can have switches.
            hands.Pressed |= (down & ~_down) != 0;
            _down = down;
        }
    }

    /// <summary>The joysticks a system numbers: each read as long as it is there, the others looked
    /// for now and then.</summary>
    private abstract class Numbered(int most) : Source
    {
        private readonly Pad?[] _pads = new Pad?[most];
        private long _look;

        /// <summary>Joystick number <paramref name="n"/> now; false when it is not there.</summary>
        protected abstract bool Read(int n, Pad pad, ref Hands hands);

        /// <summary>Before the others are looked for.</summary>
        protected virtual void Looking()
        {
        }

        public override void Read(ref Hands hands)
        {
            bool look = Environment.TickCount64 >= _look;
            if (look)
            {
                Looking();
                _look = Environment.TickCount64 + LooksApart;
            }
            for (int n = 0; n < _pads.Length; n++)
            {
                if (_pads[n] is null && !look)
                    continue;
                var pad = _pads[n] ?? new Pad();
                _pads[n] = Read(n, pad, ref hands) ? pad : null;
            }
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Windows.

    private sealed class XInput() : Numbered(4)
    {
        private const float Full = 32767;
        private const byte Pulled = 100;

        protected override bool Read(int n, Pad pad, ref Hands hands)
        {
            if (XInputGetState(n, out var now) != 0)
                return false;
            // The four lowest are the cross; the two triggers are buttons too.
            uint cross = now.Buttons & 0xFu, down = now.Buttons & ~0xFu;
            if (now.LeftTrigger > Pulled)
                down |= 1 << 16;
            if (now.RightTrigger > Pulled)
                down |= 1 << 17;
            pad.Say(ref hands, now.LeftX / Full, now.LeftY / Full,
                ((cross >> 3) & 1) - (float)((cross >> 2) & 1), (cross & 1) - (float)((cross >> 1) & 1), down);
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct State
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LeftX, LeftY, RightX, RightY;
        }

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetState(int user, out State state);
    }

    private sealed class WinMm() : Numbered(16)
    {
        private const uint X = 1, Y = 2, Hat = 0x40, Buttons = 0x80, HatAtRest = 36000;
        private const float Middle = 32767.5f;

        // It knows of one plugged in since the last time only after this.
        protected override void Looking() => joyConfigChanged(0);

        protected override bool Read(int n, Pad pad, ref Hands hands)
        {
            var now = new JoyInfo { Size = (uint)Marshal.SizeOf<JoyInfo>(), Flags = X | Y | Hat | Buttons };
            if (joyGetPosEx((uint)n, ref now) != 0)
                return false;
            // The hat in hundredths of a degree, clockwise from up.
            var (hatY, hatX) = now.Hat < HatAtRest ? MathF.SinCos((90 - (now.Hat / 100f)) * MathF.PI / 180) : (0f, 0f);
            pad.Say(ref hands, (now.X / Middle) - 1, 1 - (now.Y / Middle), hatX, hatY, now.Buttons);
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JoyInfo
        {
            public uint Size, Flags, X, Y, Z, R, U, V, Buttons, Number, Hat, Reserved1, Reserved2;
        }

        [DllImport("winmm.dll")]
        private static extern uint joyGetPosEx(uint id, ref JoyInfo info);

        [DllImport("winmm.dll")]
        private static extern uint joyConfigChanged(uint flags);
    }

    // ---------------------------------------------------------------------------------------------
    // Linux: every change comes as an event of eight bytes - when, how much, what kind, which one.

    internal sealed class LinuxJoysticks(string folder = "/dev/input") : Source
    {
        private const int ReadOnly = 0, NoWaiting = 0x800, CloseOnExec = 0x80000;
        private const byte Button = 1, Axis = 2, AsItIs = 0x80;
        private const byte HatX = 0x10, HatY = 0x11;

        /// <summary>The kernel's request for which axis is which: a byte for each of 64.</summary>
        private const nuint AxisMap = 0x80406A32;

        private sealed class Open(int file)
        {
            public readonly int File = file;
            public readonly Pad Pad = new();
            public readonly float[] Axes = new float[256];
            public int AcrossHat = -1, UpHat = -1;
        }

        private readonly Open?[] _open = new Open?[8];
        private readonly byte[] _events = new byte[8 * 64];
        private long _look;

        public override void Read(ref Hands hands)
        {
            bool look = Environment.TickCount64 >= _look;
            if (look)
                _look = Environment.TickCount64 + LooksApart;
            for (int n = 0; n < _open.Length; n++)
            {
                if (_open[n] is null && look)
                    _open[n] = OpenOne($"{folder}/js{n}");
                if (_open[n] is { } one && !Read(one, ref hands))
                {
                    close(one.File);
                    _open[n] = null;
                }
            }
        }

        private static Open? OpenOne(string path)
        {
            if (!File.Exists(path))
                return null;
            int file = open(path, ReadOnly | NoWaiting | CloseOnExec);
            if (file < 0)
                return null;
            var one = new Open(file);
            var map = new byte[64];
            if (ioctl(file, AxisMap, map) >= 0)
            {
                one.AcrossHat = Array.IndexOf(map, HatX);
                one.UpHat = Array.IndexOf(map, HatY);
            }
            return one;
        }

        private bool Read(Open one, ref Hands hands)
        {
            while (true)
            {
                int got = (int)read(one.File, _events, (nuint)_events.Length);
                if (got < 0 && Marshal.GetLastPInvokeError() is not (11 or 4))
                    return false; // It has been pulled out: 11 and 4 only say that there is nothing now.
                for (int at = 0; at + 8 <= got; at += 8)
                {
                    short value = BinaryPrimitives.ReadInt16LittleEndian(_events.AsSpan(at + 4));
                    byte kind = _events[at + 6], which = _events[at + 7];
                    // As it is opened it tells how everything is held, which is no press.
                    if ((kind & ~AsItIs) == Axis)
                        one.Axes[which] = value / 32767f;
                    else if (kind == Button && value != 0)
                        hands.Pressed = true;
                }
                if (got < _events.Length)
                    break;
            }
            one.Pad.Say(ref hands, one.Axes[0], -one.Axes[1],
                one.AcrossHat < 0 ? 0 : one.Axes[one.AcrossHat], one.UpHat < 0 ? 0 : -one.Axes[one.UpHat], 0);
            return true;
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

        [DllImport("libc", SetLastError = true)]
        private static extern nint read(int file, byte[] into, nuint most);

        [DllImport("libc")]
        private static extern int close(int file);

        [DllImport("libc", SetLastError = true)]
        private static extern int ioctl(int file, nuint request, byte[] into);
    }

    // ---------------------------------------------------------------------------------------------
    // macOS.

    private sealed class AppleControllers : Source
    {
        private static readonly string[] Buttons =
            ["buttonA", "buttonB", "buttonX", "buttonY", "leftShoulder", "rightShoulder", "leftTrigger", "rightTrigger"];

        private static readonly bool There =
            NativeLibrary.TryLoad("/System/Library/Frameworks/GameController.framework/GameController", out _);

        private readonly Pad[] _pads = [new(), new(), new(), new()];

        public override void Read(ref Hands hands)
        {
            if (!There)
                throw new DllNotFoundException();
            using var pool = new Objc.Pool();
            IntPtr all = Objc.Send(Objc.Class("GCController"), Objc.Sel("controllers"));
            nint count = Math.Min(Objc.SendNint(all, Objc.Sel("count")), _pads.Length);
            for (int n = 0; n < count; n++)
            {
                // Null for what is no whole gamepad, as a television's remote control.
                IntPtr pad = Objc.Send(Objc.SendIndex(all, Objc.Sel("objectAtIndex:"), n), Objc.Sel("extendedGamepad"));
                if (pad == IntPtr.Zero)
                    continue;
                uint down = 0;
                for (int b = 0; b < Buttons.Length; b++)
                    if (Objc.Bool(Objc.Send(pad, Objc.Sel(Buttons[b])), "isPressed"))
                        down |= 1u << b;
                IntPtr stick = Objc.Send(pad, Objc.Sel("leftThumbstick")), cross = Objc.Send(pad, Objc.Sel("dpad"));
                _pads[n].Say(ref hands, Held(stick, "xAxis"), Held(stick, "yAxis"), Held(cross, "xAxis"), Held(cross, "yAxis"), down);
            }
        }

        private static float Held(IntPtr stick, string way) =>
            Objc.SendFloat(Objc.Send(stick, Objc.Sel(way)), Objc.Sel("value"));
    }
}
