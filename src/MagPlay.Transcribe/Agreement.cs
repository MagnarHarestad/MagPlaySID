using MagPlay.Score;

namespace MagPlay.Transcribe;

/// <summary>
/// How far a score's writes are a recording's - measured by playing the score, never by trusting
/// how it was made. A call's own writes are compared register by register: the values each
/// register takes in the call, in order, a write that changes nothing left out, as the SID
/// itself leaves it out. Where in its call a write falls is not compared - the music writes
/// on the call's cycle, a player across the hundreds it runs for. The writes between calls are
/// compared outright, cycle for cycle: a digi is its timing.
/// </summary>
public static class Agreement
{
    /// <param name="CallGroups">A register's writes in a call, wherever either side makes one.</param>
    /// <param name="CallGroupsSame">Of those, the ones where the score's are the tune's.</param>
    /// <param name="Between">Writes between calls in the recording.</param>
    /// <param name="BetweenSame">Of those, made by the score on the same cycle with the same value -
    /// all of them, and nothing else.</param>
    public readonly record struct Result(int CallGroups, int CallGroupsSame, int Between, int BetweenSame, bool BetweenExact)
    {
        public bool Exact => CallGroups == CallGroupsSame && BetweenExact;
    }

    public static Result Measure(Recording recording, MagPlay.Score.Score score)
    {
        var player = new ScorePlayer(score);
        var between = new List<TimedWrite>(player.Init);
        var tuneState = NewState(score.Chips);
        var scoreState = NewState(score.Chips);
        var tune = new RegisterValues(score.Chips);
        var played = new RegisterValues(score.Chips);
        int groups = 0, same = 0;

        for (int call = 0; call < recording.Calls.Count || player.Cycle <= recording.End; call++)
        {
            player.Call();
            between.AddRange(player.BetweenWrites);
            if (call >= recording.Calls.Count)
                continue;

            tune.Read(recording.CallWrites[call], tuneState);
            played.Read(player.CallWrites, scoreState);
            foreach (int register in ScorePlayer.Registers(score.Chips))
            {
                if (tune[register].Count == 0 && played[register].Count == 0)
                    continue;
                groups++;
                if (tune[register].SequenceEqual(played[register]))
                    same++;
            }
        }

        between.RemoveAll(w => w.Cycle > recording.End);
        var wanted = recording.Between.ToHashSet();
        int betweenSame = between.Count(wanted.Contains);
        bool exact = between.SequenceEqual(recording.Between);
        return new Result(groups, same, recording.Between.Count, betweenSame, exact);
    }

    /// <summary>The registers as the SIDs start: all 0, $20 a chip.</summary>
    internal static int[] NewState(int chips = 1) => new int[0x20 * chips];

}

/// <summary>
/// The values each register takes in a call's writes, a write that leaves it as it was left out. One is kept and
/// read into for every call of a tune: there are tens of thousands of them, and most registers are not written.
/// </summary>
internal sealed class RegisterValues(int chips)
{
    private readonly List<int>[] _values = [.. Enumerable.Range(0, 0x20 * chips).Select(_ => new List<int>())];

    /// <summary>What <paramref name="register"/> took in the call last read, in order.</summary>
    public List<int> this[int register] => _values[register];

    /// <summary>The values of <paramref name="writes"/>; <paramref name="state"/>, the registers as they were
    /// before it, carried on.</summary>
    public void Read(IReadOnlyList<TimedWrite> writes, int[] state)
    {
        foreach (var values in _values)
            values.Clear();
        for (int i = 0; i < writes.Count; i++)
        {
            var write = writes[i];
            if (write.Register < 0 || write.Register >= _values.Length)
                continue;
            int value = write.Value & ScorePlayer.UsedBits(write.Register);
            if (value != state[write.Register])
                _values[write.Register].Add(value);
            state[write.Register] = value;
        }
    }
}
