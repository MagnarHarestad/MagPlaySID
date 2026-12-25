using System.Diagnostics;

namespace MagPlaySid;

/// <summary>
/// The whole program a step above others on Windows, so that a build that takes every core does not
/// hold the music. Within it, first to last: the sound (its device's thread, among the system's own
/// sound threads, see PortAudioOutput), the window's buttons and sliders, the drawing, and last the notes
/// being worked out (<see cref="WindowPriority"/>).
///
/// The last must never be starved outright, though. .NET stops every thread for a moment to tidy its
/// memory, and waits for each to come to a place it can stop at: a thread working out notes that got no
/// time on a busy computer kept all the others waiting for seconds, the sound with them. So while notes
/// are worked out - on half the cores at most, for some seconds - the program is a step higher still.
/// </summary>
internal static class ProgramPriority
{
    private static readonly object Lock = new();
    private static int _working;
    private static bool _raised;

    /// <summary>As the program starts. One started at another priority than the usual keeps it: someone
    /// chose that.</summary>
    public static void Raise()
    {
        if (!OperatingSystem.IsWindows())
            return;
        lock (Lock)
        {
            try
            {
                using var self = Process.GetCurrentProcess();
                _raised = self.PriorityClass is ProcessPriorityClass.Normal or ProcessPriorityClass.AboveNormal;
            }
            catch (Exception ex) when (Refused(ex))
            {
            }
            Set();
        }
    }

    /// <summary>Notes are worked out on a thread of low priority until what this gives is disposed.</summary>
    public static IDisposable Working()
    {
        lock (Lock)
        {
            if (_working++ == 0)
                Set();
        }
        return new Work();
    }

    private static void Set()
    {
        if (!_raised)
            return;
        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = _working > 0 ? ProcessPriorityClass.High : ProcessPriorityClass.AboveNormal;
        }
        catch (Exception ex) when (Refused(ex))
        {
        }
    }

    private static bool Refused(Exception ex) =>
        ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException;

    private sealed class Work : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0)
                return;
            lock (Lock)
            {
                if (--_working == 0)
                    Set();
            }
        }
    }
}
