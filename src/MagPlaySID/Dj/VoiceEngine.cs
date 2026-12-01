using System.Diagnostics;
using System.Text;

namespace MagPlaySid.Dj;

/// <summary>The DJ voice could not speak: the message says why, for the user.</summary>
internal sealed class VoiceException(string message) : Exception(message);

/// <summary>
/// The DJ voice as the window has it: text given, spoken by <see cref="VoiceServer"/> in a process of
/// its own - started at the first line and kept for the next, the voice loaded once - and the sound
/// handed back. One line at a time. A process that fails, answers what is not an answer or takes too
/// long is ended, and the next line starts another: whatever happens there, the music plays on.
/// </summary>
internal sealed class VoiceEngine
{
    /// <summary>The one voice the window speaks with.</summary>
    public static readonly VoiceEngine Shared = new();

    /// <summary>The program started as the voice, and what it is given before the folders: MagPlaySID
    /// itself, or - in a test - whatever stands in for it.</summary>
    public static Func<(string File, string[] Arguments)> Command { get; set; } = Self;

    /// <summary>How long a line may take to be said, the voice loading first: on a slow disk, a while.</summary>
    private static readonly TimeSpan FirstLine = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan NextLine = TimeSpan.FromSeconds(20);

    /// <summary>Kokoro's, longer: it loads for longer, and on an older processor speaks a line in about
    /// two and a half times as long as the line is - 10 s for 4 s on an i7-7700.</summary>
    private static readonly TimeSpan KokoroFirstLine = TimeSpan.FromSeconds(120);

    private static readonly TimeSpan KokoroNextLine = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly object _lock = new();
    private Process? _process;
    private bool _answered;

    /// <summary>Whether the process running was given Kokoro's voices; and whether it has loaded them.</summary>
    private bool _withKokoro, _kokoroLoaded;
    private readonly StringBuilder _errors = new();

    /// <summary><paramref name="text"/> spoken by <paramref name="voice"/> - LJ Speech when none is given -
    /// at <paramref name="speed"/>, 1 its own. Throws <see cref="VoiceException"/> saying why when it
    /// cannot be; cancelled, the line being said is let go of and the voice's process ended.</summary>
    public async Task<VoiceClip> SayAsync(string text, CancellationToken cancel = default, DjVoice? voice = null, float speed = 1)
    {
        text = text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        voice ??= DjVoices.LjSpeech;
        await _one.WaitAsync(cancel);
        try
        {
            if (!VoiceFiles.Installed)
                throw new VoiceException("the voice is not downloaded");
            if (voice.Kokoro && !VoiceFiles.KokoroInstalled)
                throw new VoiceException("Kokoro's voices are not downloaded");
            // Kokoro's downloaded since the voice started: started again, with them.
            if (voice.Kokoro && !_withKokoro)
                Stop();
            var process = Running();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(voice.Kokoro ? (_kokoroLoaded ? KokoroNextLine : KokoroFirstLine) : _answered ? NextLine : FirstLine);
            try
            {
                string request = new VoiceServer.Request(voice.Kokoro, voice.Speaker, speed, voice.Accent, text).Line();
                await process.StandardInput.WriteLineAsync(request.AsMemory(), timeout.Token);
                await process.StandardInput.FlushAsync(timeout.Token);
                var clip = await ReadAnswerAsync(process.StandardOutput.BaseStream, timeout.Token);
                _answered = true;
                _kokoroLoaded |= voice.Kokoro;
                return clip;
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                Stop();
                throw new VoiceException("the voice took too long to speak");
            }
            catch (OperationCanceledException)
            {
                Stop();
                throw;
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException or ObjectDisposedException or InvalidOperationException)
            {
                string said = LastError();
                Stop();
                throw new VoiceException(said.Length > 0 ? $"the voice stopped: {said}" : "the voice stopped");
            }
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>The voice's process ended, if it runs - before its files are taken away, or as the program closes.</summary>
    public void Stop()
    {
        Process? process;
        lock (_lock)
        {
            process = _process;
            _process = null;
            _answered = _kokoroLoaded = _withKokoro = false;
        }
        if (process is null)
            return;
        try
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(1000))
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }
        process.Dispose();
    }

    private Process Running()
    {
        lock (_lock)
        {
            if (_process is { HasExited: false } running)
                return running;
            _process?.Dispose();
            _process = null;
            _answered = _kokoroLoaded = false;
            lock (_errors)
                _errors.Clear();

            var (file, arguments) = Command();
            var start = new ProcessStartInfo(file)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
            };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            start.ArgumentList.Add(VoiceServer.Argument);
            start.ArgumentList.Add(VoiceFiles.EngineFolder);
            start.ArgumentList.Add(VoiceFiles.VoiceFolder);
            _withKokoro = VoiceFiles.KokoroInstalled;
            start.ArgumentList.Add(_withKokoro ? VoiceFiles.KokoroFolder : "");
            Process process;
            try
            {
                process = Process.Start(start) ?? throw new VoiceException("the voice could not be started");
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                throw new VoiceException($"the voice could not be started: {ex.Message}");
            }
            // At the usual priority, not below it: the window's transcription threads, below normal,
            // kept a voice below normal waiting 38 s for its first line where it needed 7. The sound's
            // and the window's threads are above normal, and the voice speaks in short bursts on one thread.
            try
            {
                process.PriorityClass = ProcessPriorityClass.Normal;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
            {
            }
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is { Length: > 0 } line)
                    lock (_errors)
                    {
                        _errors.AppendLine(line);
                        if (_errors.Length > 4000)
                            _errors.Remove(0, _errors.Length - 4000);
                    }
            };
            process.BeginErrorReadLine();
            _process = process;
            return process;
        }
    }

    private string LastError()
    {
        lock (_errors)
        {
            var lines = _errors.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return lines.Length > 0 ? lines[^1] : "";
        }
    }

    private static async Task<VoiceClip> ReadAnswerAsync(Stream from, CancellationToken cancel)
    {
        var head = new byte[12];
        await from.ReadExactlyAsync(head, cancel);
        int magic = BitConverter.ToInt32(head, 0), count = BitConverter.ToInt32(head, 4), rate = BitConverter.ToInt32(head, 8);
        if (magic != VoiceServer.Magic)
            throw new InvalidOperationException("the voice answered with something else");
        if (count < 0)
        {
            var length = new byte[4];
            await from.ReadExactlyAsync(length, cancel);
            int size = BitConverter.ToInt32(length);
            if (size is < 0 or > 10000)
                throw new InvalidOperationException("the voice answered with something else");
            var why = new byte[size];
            await from.ReadExactlyAsync(why, cancel);
            throw new VoiceException(Encoding.UTF8.GetString(why));
        }
        // A minute of speech at most - more is not an answer.
        if (rate is < 8000 or > 192000 || count > rate * 60)
            throw new InvalidOperationException("the voice answered with something else");
        var bytes = new byte[count * 4];
        await from.ReadExactlyAsync(bytes, cancel);
        var samples = new float[count];
        Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
        return new VoiceClip(samples, rate);
    }

    /// <summary>MagPlaySID started again: its own executable - or, run as a .dll, dotnet with it.</summary>
    private static (string, string[]) Self()
    {
        string process = Environment.ProcessPath ?? throw new VoiceException("MagPlaySID cannot tell where it was started from");
        if (Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return (process, [typeof(VoiceEngine).Assembly.Location]);
        return (process, []);
    }
}
