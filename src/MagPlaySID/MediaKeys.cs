using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;
using Tmds.DBus.Protocol;

namespace MagPlaySid;

/// <summary>What a media key asks for.</summary>
internal enum MediaKey { Play, Pause, PlayOrPause, Next, Previous, ComeForward }

/// <summary>What the system is told of the tune: its name and whose it is, whether it is paused, and
/// whether there is a tune after it.</summary>
internal sealed record NowPlaying(string Title, string? Artist, bool Paused, bool HasNext);

/// <summary>
/// The media keys - on the keyboard, on headphones, on the lock screen - working whatever window is in
/// front. The system has them and gives them to the program that plays: that one says what it is playing,
/// which the system shows beside its volume or in its panel, and is told of the keys. On Windows through its
/// media transport controls, on Linux as an MPRIS player on the session's D-Bus. A Mac has not got it yet.
/// All of it is done away from the window's thread, in order; a system without any of it goes without.
/// </summary>
internal sealed class MediaKeys
{
    private readonly Source _source;
    private Task _telling = Task.CompletedTask;
    private volatile NowPlaying? _now;
    private volatile bool _dead;

    private MediaKeys(Source source) => _source = source;

    /// <summary>The media keys for <paramref name="window"/>, once it is open: <paramref name="pressed"/> is
    /// called on its thread. Null where there are none to be had.</summary>
    public static MediaKeys? For(Window window, Action<MediaKey> pressed)
    {
        void Pressed(MediaKey key) => Dispatcher.UIThread.Post(() => pressed(key));
        if (OperatingSystem.IsWindows())
            return window.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle ? new(new WindowsControls(handle.Handle, Pressed)) : null;
        return OperatingSystem.IsLinux() ? OnLinux(Pressed) : null;
    }

    /// <summary>On its own, so that nothing of the D-Bus library is loaded elsewhere.</summary>
    private static MediaKeys? OnLinux(Action<MediaKey> pressed) =>
        Address.Session is { Length: > 0 } bus ? new(new LinuxPlayer(bus, pressed)) : null;

    /// <summary>What plays now; null for nothing. Told on only when it has changed, so it may be called
    /// as often as the window likes.</summary>
    public void Tell(NowPlaying? now)
    {
        if (_dead || now == _now)
            return;
        _now = now;
        _telling = _telling.ContinueWith(_ => Show(now), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private void Show(NowPlaying? now)
    {
        // Another tune since: only the last is told.
        if (_dead || !ReferenceEquals(now, _now))
            return;
        try
        {
            _source.Show(now);
        }
        catch (Exception)
        {
            // Whatever the system has against it, the music plays on, without the keys.
            _dead = true;
        }
    }

    private abstract class Source
    {
        public abstract void Show(NowPlaying? now);
    }

    // ---------------------------------------------------------------------------------------------
    // Windows: the system media transport controls. They are WinRT, called here as the COM they are, so
    // that the program needs no Windows edition of .NET. The interfaces are written out as far as they
    // are used; a method not used only holds its place.

    [SupportedOSPlatform("windows")]
    private sealed class WindowsControls(IntPtr window, Action<MediaKey> pressed) : Source
    {
        private const int Music = 1;
        private const int Closed = 0, Playing = 3, Paused = 4;

        private readonly ButtonPressed _handler = new(pressed);
        private IControls? _controls;
        private IUpdater? _updater;
        private IMusic? _music;
        private (string Title, string? Artist)? _shown;

        public override void Show(NowPlaying? now)
        {
            if (_controls is null)
            {
                if (now is null)
                    return;
                Open();
            }
            var controls = _controls!;
            controls.SetIsEnabled(now is null ? (byte)0 : (byte)1);
            controls.SetPlaybackStatus(now is null ? Closed : now.Paused ? Paused : Playing);
            if (now is null)
                return;
            controls.SetIsNextEnabled(now.HasNext ? (byte)1 : (byte)0);
            if (_shown == (now.Title, now.Artist))
                return;
            _shown = (now.Title, now.Artist);
            _updater!.SetType(Music);
            WithString(now.Title, _music!.SetTitle);
            WithString(now.Artist ?? "", _music.SetArtist);
            _updater.Update();
        }

        private void Open()
        {
            IControlsInterop? factory = null;
            var id = typeof(IControlsInterop).GUID;
            WithString("Windows.Media.SystemMediaTransportControls", name => factory = RoGetActivationFactory(name, id));
            var controls = factory!.GetForWindow(window, typeof(IControls).GUID);
            controls.SetIsPlayEnabled(1);
            controls.SetIsPauseEnabled(1);
            controls.SetIsStopEnabled(1);
            controls.SetIsPreviousEnabled(1);
            controls.AddButtonPressed(_handler);
            _updater = controls.GetDisplayUpdater();
            _updater.SetType(Music);
            _music = _updater.GetMusicProperties();
            _controls = controls;
        }

        /// <summary><paramref name="text"/> as the kind of string WinRT takes, for as long as it is used.</summary>
        private static void WithString(string text, Action<IntPtr> use)
        {
            WindowsCreateString(text, (uint)text.Length, out var made);
            try
            {
                use(made);
            }
            finally
            {
                WindowsDeleteString(made);
            }
        }

        [DllImport("combase.dll", PreserveSig = false)]
        [return: MarshalAs(UnmanagedType.Interface)]
        private static extern IControlsInterop RoGetActivationFactory(IntPtr name, in Guid id);

        [DllImport("combase.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void WindowsCreateString(string text, uint length, out IntPtr made);

        [DllImport("combase.dll")]
        private static extern int WindowsDeleteString(IntPtr made);

        /// <summary>Called by Windows, on a thread of its own.</summary>
        [ClassInterface(ClassInterfaceType.None)]
        private sealed class ButtonPressed(Action<MediaKey> pressed) : IButtonPressed
        {
            public int Invoke(IntPtr sender, IButtonPressedArgs args)
            {
                // Windows' numbers for its buttons. A player here has no stop but a pause.
                MediaKey? key = args.GetButton() switch
                {
                    0 => MediaKey.Play,
                    1 or 2 => MediaKey.Pause,
                    6 => MediaKey.Next,
                    7 => MediaKey.Previous,
                    _ => null,
                };
                if (key is { } known)
                    pressed(known);
                return 0;
            }
        }

        [ComImport, Guid("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IControlsInterop
        {
            void Iids(); void ClassName(); void TrustLevel();
            IControls GetForWindow(IntPtr window, in Guid id);
        }

        [ComImport, Guid("99fa3ff4-1742-42a6-902e-087d41f965ec"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IControls
        {
            void Iids(); void ClassName(); void TrustLevel();
            int GetPlaybackStatus(); void SetPlaybackStatus(int status);
            IUpdater GetDisplayUpdater();
            int GetSoundLevel();
            byte GetIsEnabled(); void SetIsEnabled(byte on);
            byte GetIsPlayEnabled(); void SetIsPlayEnabled(byte on);
            byte GetIsStopEnabled(); void SetIsStopEnabled(byte on);
            byte GetIsPauseEnabled(); void SetIsPauseEnabled(byte on);
            byte GetIsRecordEnabled(); void SetIsRecordEnabled(byte on);
            byte GetIsFastForwardEnabled(); void SetIsFastForwardEnabled(byte on);
            byte GetIsRewindEnabled(); void SetIsRewindEnabled(byte on);
            byte GetIsPreviousEnabled(); void SetIsPreviousEnabled(byte on);
            byte GetIsNextEnabled(); void SetIsNextEnabled(byte on);
            byte GetIsChannelUpEnabled(); void SetIsChannelUpEnabled(byte on);
            byte GetIsChannelDownEnabled(); void SetIsChannelDownEnabled(byte on);
            long AddButtonPressed(IButtonPressed handler);
        }

        [ComImport, Guid("8abbc53e-fa55-4ecf-ad8e-c984e5dd1550"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUpdater
        {
            void Iids(); void ClassName(); void TrustLevel();
            int GetType_(); void SetType(int type);
            IntPtr GetAppMediaId(); void SetAppMediaId(IntPtr id);
            IntPtr GetThumbnail(); void SetThumbnail(IntPtr picture);
            IMusic GetMusicProperties();
            IntPtr GetVideoProperties();
            IntPtr GetImageProperties();
            IntPtr CopyFromFile(int type, IntPtr file);
            void ClearAll();
            void Update();
        }

        [ComImport, Guid("6bbf0c59-d0a0-4d26-92a0-f978e1d18e7b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMusic
        {
            void Iids(); void ClassName(); void TrustLevel();
            IntPtr GetTitle(); void SetTitle(IntPtr title);
            IntPtr GetAlbumArtist(); void SetAlbumArtist(IntPtr artist);
            IntPtr GetArtist(); void SetArtist(IntPtr artist);
        }

        /// <summary>WinRT's TypedEventHandler of the controls and this event: its id is worked out from theirs.</summary>
        [ComImport, Guid("0557e996-7b23-5bae-aa81-ea0d671143a4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IButtonPressed
        {
            [PreserveSig]
            int Invoke(IntPtr sender, IButtonPressedArgs args);
        }

        [ComImport, Guid("b7f47116-a56f-4dc8-9e11-92031f4a87c2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IButtonPressedArgs
        {
            void Iids(); void ClassName(); void TrustLevel();
            int GetButton();
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Linux: a media player on the session's D-Bus, as MPRIS has them. The desktop finds it by its name,
    // sends it the media keys and shows what it plays. Avalonia brings the D-Bus library along.

    private sealed class LinuxPlayer(string bus, Action<MediaKey> pressed) : Source, IMethodHandler
    {
        private const string Root = "org.mpris.MediaPlayer2", Player = Root + ".Player", Properties = "org.freedesktop.DBus.Properties";
        private const string NoTrack = "/org/mpris/MediaPlayer2/TrackList/NoTrack";

        private Connection? _connection;
        private volatile NowPlaying? _now;
        private volatile int _track;

        public string Path => "/org/mpris/MediaPlayer2";

        public bool RunMethodHandlerSynchronously(Message message) => true;

        public override void Show(NowPlaying? now)
        {
            if (_connection is null && now is null)
                return;
            if (now?.Title != _now?.Title || now?.Artist != _now?.Artist)
                _track++;
            _now = now;
            if (_connection is null)
                Open();
            else
                _connection.TrySendMessage(Changed(_connection));
        }

        private void Open()
        {
            var connection = new Connection(bus);
            connection.ConnectAsync().AsTask().GetAwaiter().GetResult();
            connection.AddMethodHandler(this);
            // The name taken, by a window that would not answer: one of its own.
            const uint Got = 1;
            if (Ask(connection, Root + ".MagPlaySID") != Got)
                Ask(connection, $"{Root}.MagPlaySID.instance{Environment.ProcessId}");
            _connection = connection;
        }

        private static uint Ask(Connection connection, string name)
        {
            const uint DoNotQueue = 4;
            MessageBuffer message;
            using (var writer = connection.GetMessageWriter())
            {
                writer.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "RequestName", "su");
                writer.WriteString(name);
                writer.WriteUInt32(DoNotQueue);
                message = writer.CreateMessage();
            }
            return connection.CallMethodAsync(message, (reply, _) => reply.GetBodyReader().ReadUInt32()).GetAwaiter().GetResult();
        }

        private MessageBuffer Changed(Connection connection)
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteSignalHeader(null, Path, Properties, "PropertiesChanged", "sa{sv}as");
            writer.WriteString(Player);
            writer.WriteDictionary(OfPlayer().Where(p => p.Key is "PlaybackStatus" or "Metadata" || p.Key.StartsWith("Can", StringComparison.Ordinal)));
            writer.WriteArray(Array.Empty<string>());
            return writer.CreateMessage();
        }

        private static Dictionary<string, VariantValue> OfRoot() => new()
        {
            ["CanQuit"] = false,
            ["CanRaise"] = true,
            ["HasTrackList"] = false,
            ["Identity"] = "MagPlaySID",
            ["DesktopEntry"] = "magplaysid",
            ["SupportedUriSchemes"] = VariantValue.Array(Array.Empty<string>()),
            ["SupportedMimeTypes"] = VariantValue.Array(Array.Empty<string>()),
        };

        private Dictionary<string, VariantValue> OfPlayer()
        {
            var now = _now;
            var about = new Dict<string, VariantValue> { ["mpris:trackid"] = new ObjectPath(now is null ? NoTrack : $"/org/magplaysid/track/{_track}") };
            if (now is not null)
            {
                about["xesam:title"] = now.Title;
                if (now.Artist is { } artist)
                    about["xesam:artist"] = VariantValue.Array(new[] { artist });
            }
            return new()
            {
                ["PlaybackStatus"] = now is null ? "Stopped" : now.Paused ? "Paused" : "Playing",
                ["Metadata"] = about.AsVariantValue(),
                ["Rate"] = 1.0,
                ["MinimumRate"] = 1.0,
                ["MaximumRate"] = 1.0,
                ["Volume"] = 1.0,
                ["Position"] = 0L,
                ["CanGoNext"] = now is { HasNext: true },
                ["CanGoPrevious"] = now is not null,
                ["CanPlay"] = now is not null,
                ["CanPause"] = now is not null,
                ["CanSeek"] = false,
                ["CanControl"] = true,
            };
        }

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            if (context.IsDBusIntrospectRequest)
            {
                context.ReplyIntrospectXml([Interfaces]);
                return default;
            }
            var request = context.Request;
            if (request.InterfaceAsString == Properties)
            {
                AnswerProperties(context);
                return default;
            }
            MediaKey? key = request.MemberAsString switch
            {
                "Play" => MediaKey.Play,
                "Pause" or "Stop" => MediaKey.Pause,
                "PlayPause" => MediaKey.PlayOrPause,
                "Next" => MediaKey.Next,
                "Previous" => MediaKey.Previous,
                "Raise" => MediaKey.ComeForward,
                _ => null,
            };
            // Asked for anything else, such as a jump, the library answers that there is no such thing.
            if (key is not { } known)
                return default;
            pressed(known);
            using var writer = context.CreateReplyWriter(null);
            context.Reply(writer.CreateMessage());
            return default;
        }

        private void AnswerProperties(MethodContext context)
        {
            var reader = context.Request.GetBodyReader();
            string of = reader.ReadString();
            var all = of switch { Root => OfRoot(), Player => OfPlayer(), _ => [] };
            switch (context.Request.MemberAsString)
            {
                case "GetAll":
                {
                    using var writer = context.CreateReplyWriter("a{sv}");
                    writer.WriteDictionary(all);
                    context.Reply(writer.CreateMessage());
                    break;
                }
                case "Get" when all.TryGetValue(reader.ReadString(), out var value):
                {
                    using var writer = context.CreateReplyWriter("v");
                    writer.WriteVariant(value);
                    context.Reply(writer.CreateMessage());
                    break;
                }
                case "Get":
                    context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", "There is no such property.");
                    break;
                case "Set":
                    context.ReplyError("org.freedesktop.DBus.Error.PropertyReadOnly", "This cannot be set from outside.");
                    break;
            }
        }

        private static readonly ReadOnlyMemory<byte> Interfaces = Encoding.UTF8.GetBytes("""
            <interface name="org.mpris.MediaPlayer2">
              <method name="Raise"/>
              <property name="CanQuit" type="b" access="read"/><property name="CanRaise" type="b" access="read"/>
              <property name="HasTrackList" type="b" access="read"/><property name="Identity" type="s" access="read"/>
              <property name="DesktopEntry" type="s" access="read"/>
              <property name="SupportedUriSchemes" type="as" access="read"/><property name="SupportedMimeTypes" type="as" access="read"/>
            </interface>
            <interface name="org.mpris.MediaPlayer2.Player">
              <method name="Next"/><method name="Previous"/><method name="Pause"/><method name="PlayPause"/><method name="Stop"/><method name="Play"/>
              <property name="PlaybackStatus" type="s" access="read"/><property name="Metadata" type="a{sv}" access="read"/>
              <property name="Rate" type="d" access="read"/><property name="MinimumRate" type="d" access="read"/><property name="MaximumRate" type="d" access="read"/>
              <property name="Volume" type="d" access="read"/><property name="Position" type="x" access="read"/>
              <property name="CanGoNext" type="b" access="read"/><property name="CanGoPrevious" type="b" access="read"/>
              <property name="CanPlay" type="b" access="read"/><property name="CanPause" type="b" access="read"/>
              <property name="CanSeek" type="b" access="read"/><property name="CanControl" type="b" access="read"/>
            </interface>
            <interface name="org.freedesktop.DBus.Properties">
              <method name="Get"><arg type="s" direction="in"/><arg type="s" direction="in"/><arg type="v" direction="out"/></method>
              <method name="GetAll"><arg type="s" direction="in"/><arg type="a{sv}" direction="out"/></method>
              <method name="Set"><arg type="s" direction="in"/><arg type="s" direction="in"/><arg type="v" direction="in"/></method>
              <signal name="PropertiesChanged"><arg type="s"/><arg type="a{sv}"/><arg type="as"/></signal>
            </interface>
            """);
    }
}
