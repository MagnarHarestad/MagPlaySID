using Avalonia;
using Avalonia.Media;
using MagPlay.Score;
using MagPlay.Transcribe;
using MagPlaySid.Player;

namespace MagPlaySid;

/// <summary>
/// The digi beside the voices: samples played straight through the volume in one column, or, where the tune mixes
/// several channels in software, a column for each of them, with its notes. A voice that is only what such a mix is
/// heard through has no notes of its own, and leaves its place to them.
/// </summary>
internal sealed partial class ScoreView
{
    /// <summary>What a column shows from a cycle on, and when each sample sounds in it.</summary>
    private sealed record DigiColumn(string Name, long[] Cycles, string[] Texts, (long From, long To, int Sample)[] Sounding)
    {
        /// <summary>The call each text is on in the timeline shown, worked out again when that changes.</summary>
        public int[] Calls = [];
        public ScoreTimeline? CallsFor;
    }

    private DigiColumn[] _digi = [];

    /// <summary>How the digi is played, and its samples, each a line in the panel: made once, not every frame.</summary>
    private string _digiHow = "";
    private string[] _sampleLines = [];

    /// <summary>The digi's own rows, for a tune whose voices play no notes to have rows by.</summary>
    private IReadOnlyList<PlayedRow> _digiRows = [];

    /// <summary>The voices with a column.</summary>
    private int[] _shown = [0, 1, 2];

    private double DigiWidth => 8 * _charWidth;

    private double VoiceLeft(int place) => place * (VoiceWidth + Gap);

    private double DigiLeft(int column) => VoiceLeft(_shown.Length) + column * (DigiWidth + Gap);

    /// <summary>The samples a digi plays, in a column of their own: the row each starts on named by its number, S01 the
    /// first heard.</summary>
    public void ShowSamples(IReadOnlyList<MagPlay.C64.DataRun> samples)
    {
        var numbers = new Dictionary<int, int>();
        var bytes = new Dictionary<int, int>();
        foreach (var sample in samples)
        {
            numbers.TryAdd(sample.Start, numbers.Count);
            bytes[sample.Start] = Math.Max(bytes.GetValueOrDefault(sample.Start), sample.Address - sample.Start + 1);
        }
        Show(samples.Count == 0 ? [] : [new DigiColumn("DIGI", [.. samples.Select(s => s.Cycle)], [.. samples.Select(s => SampleName(numbers[s.Start]))],
                                                       [.. samples.Select(s => (s.Cycle, s.LastCycle, numbers[s.Start]))])],
             "Samples through the volume", [.. numbers.Select(n => SampleLine(n.Value, n.Key, bytes[n.Key], loops: false))], []);
    }

    /// <summary>The channels a digi mixes, each in a column of its own. <paramref name="rows"/> are the calls its rows start
    /// on, for when no voice has any.</summary>
    public void ShowDigi(MixedDigi digi, IReadOnlyList<int> rows)
    {
        string Text(DigiNote note)
        {
            string pitch = digi.PitchOf(note) is { } hz && Note(hz) is >= 0 and var number ? NoteTables.Name(number).PadRight(4) : "    ";
            return note.Starts ? pitch + SampleName(note.Sample) : pitch;
        }
        Show([.. digi.Channels.Select((notes, c) =>
             {
                 // A slide in a sample without a pitch has nothing to say.
                 var told = notes.Where(n => n.Starts || digi.PitchOf(n) is not null).ToList();
                 return new DigiColumn(digi.Channels.Length == 1 ? "DIGI" : $"DIGI {c + 1}", [.. told.Select(n => n.Cycle)], [.. told.Select(Text)],
                                       [.. digi.Soundings[c].Select(s => (s.From, s.To, s.Sample))]);
             })],
             digi.ThroughVolume ? "Mixed, through the volume" : "Mixed, through a voice",
             [.. digi.Samples.Select((s, n) => SampleLine(n, s.Address, s.Bytes, s.Loops))], [.. rows.Select(call => new PlayedRow(call, 0, 0, 0, 0))]);
    }

    /// <summary>The note a pitch is nearest to, C-0 the first; less than 0 below it.</summary>
    private static int Note(double hz) => (int)Math.Round(57 + 12 * Math.Log2(hz / 440));

    private static string SampleName(int sample) => $"S{sample + 1:D2}";

    private static string SampleLine(int sample, int address, int bytes, bool loops) =>
        $"{SampleName(sample)}  ${address:X4}  {bytes,5} bytes{(loops ? "  loop" : "")}";

    private void Show(DigiColumn[] digi, string how, string[] samples, IReadOnlyList<PlayedRow> rows)
    {
        // What is on screen when a better reading takes over stays as it is, as the voices' rows do.
        if (_before is not null && _timeline is { } timeline && _digi.Length == digi.Length)
        {
            long seam = timeline.CycleOf(_seam);
            for (int c = 0; c < digi.Length; c++)
            {
                int kept = _digi[c].Cycles.Count(cycle => cycle < seam), own = digi[c].Cycles.Count(cycle => cycle < seam);
                digi[c] = digi[c] with { Cycles = [.. _digi[c].Cycles[..kept], .. digi[c].Cycles[own..]], Texts = [.. _digi[c].Texts[..kept], .. digi[c].Texts[own..]] };
            }
        }
        (_digi, _digiHow, _sampleLines, _digiRows) = (digi, how, samples, rows);
        LayOut();
    }

    /// <summary>Which voices have a column, and the one chosen: one that is shown.</summary>
    private void LayOut()
    {
        bool mixed = _digiRows.Count > 0;
        _shown = [.. Enumerable.Range(0, Voices).Where(v => !mixed || (v < _rows.Length && _rows[v].Count > 0))];
        if (_selected >= Voices + _digi.Length)
            _selected = Voices - 1;
        if (_selected < Voices && !_shown.Contains(_selected))
            _selected = Voices;
        Width = ContentWidth;
        InvalidateVisual();
    }

    /// <summary>A digi's column: on the rows of the voice with the most, or its own, what starts in each, and the rows
    /// between dotted as a tracker's empty rows are.</summary>
    private void DrawDigi(DrawingContext context, ScoreTimeline timeline, int column, double line, double height)
    {
        var rows = _rows.MaxBy(r => r.Count) is { Count: > 0 } most ? most : _digiRows;
        if (rows.Count == 0)
            return;

        var digi = _digi[column];
        if (digi.CallsFor != timeline)
            (digi.Calls, digi.CallsFor) = ([.. digi.Cycles.Select(c => Math.Max(0, timeline.CallAt(c)))], timeline);
        var calls = digi.Calls;
        int now = Math.Max(0, RowAt(rows, (int)Math.Floor(_call)));
        double at = PlacedAt(_call), left = DigiLeft(column) + 4;
        double Y(int i) => line + (PlacedAt(rows[i].Call) - at) * RowHeight;
        int first = now;
        while (first > 0 && Y(first - 1) > HeaderHeight - RowHeight)
            first--;

        // The first to start on or after the first row drawn, and on from there.
        int next = Array.BinarySearch(calls, rows[first].Call);
        next = next < 0 ? ~next : next;
        while (next > 0 && calls[next - 1] == rows[first].Call)
            next--;
        double last = double.NegativeInfinity;
        for (int i = first; i < rows.Count && Y(i) < height; i++)
        {
            int end = i + 1 < rows.Count ? rows[i + 1].Call : int.MaxValue;
            int starts = next < calls.Length && calls[next] < end ? next : -1;
            while (next < calls.Length && calls[next] < end)
                next++;

            double y = Y(i);
            if (y - last < RowHeight * TooClose)
                continue;
            last = y;
            bool sounding = i == now;
            if (starts >= 0)
                Text(context, digi.Texts[starts], left, y + 1, sounding ? SidPlayerPalette.Title : SidPlayerPalette.Digi, bold: sounding);
            else
                Text(context, "...", left, y + 1, sounding ? SidPlayerPalette.Title : SidPlayerPalette.WithAlpha(SidPlayerPalette.Subtitle, 110), bold: sounding);
        }
    }

    /// <summary>The digi's samples listed, those the column plays lit, and their light going out after: each where it is in
    /// the tune's memory and how many bytes it is, at the longest it was played.</summary>
    private void DrawSamplePanel(DrawingContext context, MagPlay.Score.Score score, ScoreTimeline timeline, int column, double left)
    {
        var digi = _digi[column];
        double y = 5 * _scale;
        Text(context, digi.Name, left, y, SidPlayerPalette.Digi, bold: true);
        y += RowHeight;
        Text(context, _digiHow, left, y, SidPlayerPalette.Subtitle);
        y += RowHeight * 1.5;

        long cycle = timeline.CycleOf((int)Math.Floor(_call));
        double clock = Machines.ClockHz(score.Machine);
        int low = 0, high = digi.Sounding.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (digi.Sounding[middle].From <= cycle)
                low = middle + 1;
            else
                high = middle;
        }

        for (int n = 0; n < _sampleLines.Length && y < Bounds.Height - RowHeight; n++)
        {
            double light = 0;
            for (int s = low - 1; s >= 0 && Afterglow(Math.Max(0, cycle - digi.Sounding[s].To) / clock) is > 0 and var glow; s--)
                if (digi.Sounding[s].Sample == n)
                    light = Math.Max(light, glow);
            if (light > 0)
                context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(SidPlayerPalette.Digi, (int)(64 * light))), new Rect(left - 4, y, PanelWidth, RowHeight));
            Text(context, _sampleLines[n], left, y + 1, SidPlayerPalette.Control);
            y += RowHeight;
        }
    }
}
