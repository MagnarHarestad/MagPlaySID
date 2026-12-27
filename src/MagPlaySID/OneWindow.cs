using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Threading;

namespace MagPlaySid;

/// <summary>
/// One window at a time. Windows and Linux start MagPlaySID again for every tune double-clicked, and two of
/// them would play over each other and write their settings over each other's. So the first to start keeps a
/// file beside the settings locked for as long as it runs - the system lets go of it however the program
/// ends - and listens on a pipe. One started after it finds the file locked, sends its files through the
/// pipe and ends without a window of its own. Should nobody answer, it starts as usual: a second window is
/// better than none. A Mac gives the files to the running program by itself.
/// </summary>
internal static class OneWindow
{
    /// <summary>The pipe's name: one for each folder of settings, as that is what is shared.</summary>
    private static readonly string Pipe =
        "MagPlaySID-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Settings.Folder)))[..16];

    /// <summary>How long one that is closing, or has only just started, is waited for.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    /// <summary>How long the running one may take to answer, before it is taken to hang.</summary>
    private static readonly TimeSpan Answer = TimeSpan.FromSeconds(5);

    /// <summary>Several tunes opened at once in Windows' Explorer come one by one, each from a start of its
    /// own: those that follow one another within this time are opened together. The window is often there
    /// before the last of them has come, so that holds for the files of the first start too.</summary>
    private static readonly TimeSpan Together = TimeSpan.FromMilliseconds(300);

    /// <summary>The longest message taken: far more than the paths a command line has room for.</summary>
    private const int Longest = 4 << 20;

    private static readonly object Gate = new();
    private static readonly CancellationTokenSource Stop = new();
    private static readonly List<IReadOnlyList<string>> Early = [];
    private static readonly List<IReadOnlyList<string>> Gathered = [];
    private static FileStream? _held;
    private static PlayerWindow? _window;
    private static bool _shown;
    private static IDisposable? _quiet;

    /// <summary>When the last files came, by <see cref="Environment.TickCount64"/>: those of the first start
    /// as the program started.</summary>
    private static long _came = Environment.TickCount64;

    /// <summary>The files and folders named on a command line, those that are there, by their full paths:
    /// the running program may have been started in another folder.</summary>
    public static IReadOnlyList<string> FilesIn(IEnumerable<string> args) =>
        [.. args.Where(a => File.Exists(a) || Directory.Exists(a)).Select(Path.GetFullPath)];

    /// <summary>As MagPlaySID starts: true when one is running already and has taken the files of
    /// <paramref name="args"/>, so that this one is to end. Otherwise this is the one that runs.</summary>
    public static bool HandedOver(string[] args)
    {
        // Asked to draw another way than the last time, it starts whatever is running: that is how a window
        // that cannot be seen is put right.
        if (Graphics.Changes(args))
        {
            Claim();
            return false;
        }
        var clock = Stopwatch.StartNew();
        byte[]? message = null;
        while (!Claim())
        {
            if (Send(message ??= Pack(FilesIn(args))) is { } taken)
                return taken;
            if (clock.Elapsed > Patience)
                return false;
            Thread.Sleep(50);
        }
        return false;
    }

    /// <summary>This one made the one that runs, and listening; false while another is.</summary>
    private static bool Claim()
    {
        if (OperatingSystem.IsMacOS())
            return true;
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            _held = new FileStream(Path.Combine(Settings.Folder, "running.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
        }
        catch (UnauthorizedAccessException)
        {
            // No writing in the settings' folder: nothing to hold on to, so every start has its window.
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        _ = Task.Run(ListenAsync);
        return true;
    }

    /// <summary>As the window closes: the next to start is the one that runs.</summary>
    public static void Release()
    {
        Stop.Cancel();
        _held?.Dispose();
        _held = null;
    }

    /// <summary>The window is made: it gets the files this start was given and those that have come since,
    /// and all that come later.</summary>
    public static void Attend(PlayerWindow window, IReadOnlyList<string> files)
    {
        lock (Gate)
        {
            _window = window;
            Gathered.AddRange([files, .. Early]);
        }
        window.FilesComing = Gathered.Any(f => f.Count > 0);
        window.Opened += (_, _) =>
        {
            _shown = true;
            OpenGathered(window);
        };
    }

    /// <summary>The files of several starts as one list: by name, as the starts come in any order. Those of
    /// a single start as they are.</summary>
    private static IReadOnlyList<string> Joined(IReadOnlyList<IReadOnlyList<string>> starts) =>
        starts.Where(s => s.Count > 0).ToList() switch
        {
            [] => [],
            [var one] => one,
            var several => [.. several.SelectMany(s => s).Distinct(Playlist.PathComparer).Order(StringComparer.OrdinalIgnoreCase)],
        };

    /// <summary>The files sent to the one running. True when it has taken them, false when it is not to be
    /// asked again, null when it was not there to answer - closing, or not listening yet.</summary>
    private static bool? Send(byte[] message)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pipe.Connect(200);
            // Windows lets only the program last used put a window in front. That is this one, just
            // started by the user, and it may pass that on.
            if (OperatingSystem.IsWindows())
                AllowSetForegroundWindow(AnyProcess);
            using var patience = new CancellationTokenSource(Answer);
            pipe.WriteAsync(message, patience.Token).AsTask().GetAwaiter().GetResult();
            return pipe.ReadAsync(new byte[1], patience.Token).AsTask().GetAwaiter().GetResult() == 1 ? true : null;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException)
        {
            return null;
        }
        catch (Exception ex) when (ex is OperationCanceledException or UnauthorizedAccessException)
        {
            // It hangs, or runs as another user - as administrator.
            return false;
        }
    }

    private static async Task ListenAsync()
    {
        try
        {
            var pipe = Open();
            while (true)
            {
                try
                {
                    await pipe.WaitForConnectionAsync(Stop.Token);
                }
                catch (IOException)
                {
                    // Gone again before it was let in.
                    await pipe.DisposeAsync();
                    pipe = Open();
                    continue;
                }
                catch (OperationCanceledException)
                {
                    await pipe.DisposeAsync();
                    return;
                }
                // The next one's pipe is there before this one is seen to, so none finds the door shut.
                var caller = pipe;
                pipe = Open();
                _ = TakeAsync(caller);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // No pipe to be had: those that start later have windows of their own.
        }
    }

    private static NamedPipeServerStream Open() =>
        new(Pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    /// <summary>One that has started since: its files taken, and told that they are.</summary>
    private static async Task TakeAsync(NamedPipeServerStream caller)
    {
        await using (caller)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(Stop.Token);
            patience.CancelAfter(Answer);
            try
            {
                var length = new byte[4];
                await caller.ReadExactlyAsync(length, patience.Token);
                int bytes = BinaryPrimitives.ReadInt32LittleEndian(length);
                if (bytes is < 0 or > Longest)
                    return;
                var text = new byte[bytes];
                await caller.ReadExactlyAsync(text, patience.Token);
                if (!await GiveAsync(Unpack(text), patience.Token))
                    return;
                await caller.WriteAsync(new byte[] { 1 }, patience.Token);
                // Until it has read the answer and closed its end.
                await caller.ReadAsync(length, patience.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
            }
        }
    }

    /// <summary>Files for the window: kept for it while the program is starting, else given to it on its own
    /// thread, so that a window that hangs gives no answer.</summary>
    private static async Task<bool> GiveAsync(IReadOnlyList<string> files, CancellationToken cancel)
    {
        PlayerWindow window;
        lock (Gate)
        {
            if (_window is null)
            {
                Early.Add(files);
                _came = Environment.TickCount64;
                return true;
            }
            window = _window;
        }
        return await Dispatcher.UIThread.InvokeAsync(() => Give(window, files), DispatcherPriority.Normal, cancel);
    }

    /// <summary>The window comes to the front at once; the files are opened when no more follow.</summary>
    private static bool Give(PlayerWindow window, IReadOnlyList<string> files)
    {
        if (!window.ComeForward())
            return false;
        if (files.Count == 0)
            return true;
        Gathered.Add(files);
        _came = Environment.TickCount64;
        if (_shown)
            OpenGathered(window);
        else
            window.FilesComing = true;
        return true;
    }

    /// <summary>What has been gathered opened, once nothing more has come for a while.</summary>
    private static void OpenGathered(PlayerWindow window)
    {
        _quiet?.Dispose();
        var left = Together - TimeSpan.FromMilliseconds(Environment.TickCount64 - _came);
        if (left > TimeSpan.Zero)
        {
            _quiet = DispatcherTimer.RunOnce(() => OpenGathered(window), left);
            return;
        }
        var files = Joined(Gathered);
        Gathered.Clear();
        window.OpenGiven(files);
    }

    /// <summary>The paths with a zero between them, which no path has in it, after their length in bytes.</summary>
    private static byte[] Pack(IReadOnlyList<string> files)
    {
        var text = Encoding.UTF8.GetBytes(string.Join('\0', files));
        var message = new byte[4 + text.Length];
        BinaryPrimitives.WriteInt32LittleEndian(message, text.Length);
        text.CopyTo(message, 4);
        return message;
    }

    private static string[] Unpack(byte[] text) => Encoding.UTF8.GetString(text).Split('\0', StringSplitOptions.RemoveEmptyEntries);

    private const uint AnyProcess = uint.MaxValue;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint process);
}
