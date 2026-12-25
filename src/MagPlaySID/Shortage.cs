namespace MagPlaySid;

/// <summary>
/// Whether the computer is too busy for the window to draw as often as it wants to, told from how far
/// apart its pictures come - against how far apart they usually do here. Then the notes are drawn less
/// often, and if that is not enough the meters are too, so that the buttons and sliders still answer.
/// </summary>
internal sealed class Shortage
{
    // Milliseconds between pictures: now, and at the best this computer has done for a while.
    private double _now, _usual = double.MaxValue;
    private int _count, _level;

    /// <summary>Longer than this between two pictures counts as this: one long wait, as the computer
    /// waking from sleep, is not a shortage.</summary>
    private const double Longest = 250;

    /// <summary>0 when there is time for all; 1 when the notes are to be drawn less often; 2 when the
    /// meters are too.</summary>
    public int Level => _level;

    /// <summary>One more time round, <paramref name="ms"/> after the last.</summary>
    public void Passed(double ms)
    {
        ms = Math.Min(ms, Longest);
        _count++;
        _now = _count == 1 ? ms : _now + ((ms - _now) * 0.08);
        // Not from the first moments, while the window is still being made.
        if (_count < 60)
            return;
        _usual = Math.Min(_usual, _now);
        double usual = Math.Clamp(_usual, 15, 34), slower = _now / usual;
        // Not as soon left as entered, so that it does not go to and fro.
        _level = slower > (_level == 2 ? 2.4 : 3.2) ? 2 : slower > (_level >= 1 ? 1.4 : 1.8) ? 1 : 0;
    }

    /// <summary>Whether the notes are drawn this time.</summary>
    public bool Notes => _level == 0 || _count % 4 == 0;

    /// <summary>Whether the meters are.</summary>
    public bool Meters => _level < 2 || _count % 2 == 0;
}
