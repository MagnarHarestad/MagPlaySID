using System.Diagnostics;
using SkiaSharp;

namespace MagPlaySid.Player;

/// <summary>
/// How many pixels a meter that is heavy for the graphics card may make, so that it keeps up with the
/// screen. A picture is timed now and then, to the end of the card's own work: when it takes too
/// long, fewer pixels are made and the picture is stretched; when there is plenty of time, more. Timing it is the
/// only way to know: a fast card given little to do runs at a tenth of its speed, and may then be
/// slower than a small one.
/// </summary>
internal sealed class PixelBudget(int most)
{
    /// <summary>The milliseconds a picture may take: a screen shows sixty a second, 16.7 ms each, and
    /// the rest of the window and the desktop are to be drawn too. Fewer pixels above the one, more
    /// only if it would stay below the other.</summary>
    private const double TooLong = 12.5, Aim = 10.5;

    /// <summary>From one number of pixels to the next, and the fewest there can be of them.</summary>
    private const double Step = 0.8;
    private const int Fewest = 250_000;

    /// <summary>The pictures from one that is timed to the next, and to the next when it was too slow
    /// or the number has just been changed.</summary>
    private const int Apart = 30, SoonApart = 5;

    /// <summary>The seconds before more pixels are tried again after there were too many: twice as many each
    /// time, or the picture would keep changing between two sizes.</summary>
    private double _wait = 15;
    private const double LongestWait = 300;

    private readonly Stopwatch _clock = new();
    private int _next = SoonApart, _slow, _quick;
    private double _lastSlow;
    private long _fewerAt;

    /// <summary>The most pixels to make now.</summary>
    public int Most { get; private set; } = most;

    /// <summary>Before a picture: whether it is to be timed. What is left to do for the card is then waited for.</summary>
    public bool Begin(GRContext gpu)
    {
        if (--_next > 0)
            return false;
        gpu.Flush(true, true);
        _clock.Restart();
        return true;
    }

    /// <summary>After one that is timed, of <paramref name="pixels"/> pixels.</summary>
    public void End(GRContext gpu, int pixels)
    {
        gpu.Flush(true, true);
        Took(_clock.Elapsed.TotalMilliseconds, pixels);
    }

    private void Took(double ms, int pixels)
    {
        _next = Apart;
        if (ms > TooLong)
        {
            _quick = 0;
            _next = SoonApart;
            // Twice in a row, as another program may have had the card for a moment; the quicker of the two counts.
            if (++_slow < 2)
            {
                _lastSlow = ms;
                return;
            }
            ms = Math.Min(ms, _lastSlow);
            _slow = 0;
            double fewer = Math.Min(Most, pixels);
            for (double left = ms; left > Aim && fewer > Fewest; left *= Step)
                fewer *= Step;
            fewer = Math.Max(Fewest, fewer);
            if (fewer < Most)
            {
                if (_fewerAt != 0)
                    _wait = Math.Min(LongestWait, _wait * 2);
                _fewerAt = Stopwatch.GetTimestamp();
                Most = (int)fewer;
            }
            return;
        }

        _slow = 0;
        // Only when it is this that keeps the picture small, not the window's own size.
        if (Most >= most || pixels < Most * 0.95 || ms / Step > Aim || Stopwatch.GetElapsedTime(_fewerAt).TotalSeconds < _wait)
        {
            _quick = 0;
            return;
        }
        if (++_quick < 3)
            return;
        _quick = 0;
        _next = SoonApart;
        Most = (int)Math.Min(most, Most / Step);
    }
}
