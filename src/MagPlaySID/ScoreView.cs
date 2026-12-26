using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using MagPlay.Score;
using MagPlaySid.Player;
using Avalonia.Rendering;

namespace MagPlaySid;

/// <summary>
/// The Retro view of a score: each voice's rows - pattern row, note, instrument, effects -
/// scrolling with the music past a line where they sound, and beside them the selected voice's
/// instrument with its wave and pulse programs, and the filter program, the step sounding lit.
/// Rows are placed by when they play, so a row a note splits off its grid row is as tall as it is
/// long; where notes come so fast that rows after rows would run together, the view scrolls faster
/// through them, all voices alike, so each is written in full. A better reading of the tune while it
/// plays takes over below what is on screen, so nothing the listener can see changes. Clicking a
/// voice's rows selects it. A 2SID or 3SID tune shows every chip's voices, in narrower columns.
/// </summary>
internal sealed class ScoreView : Control, ICustomHitTest
{
    /// <summary>Under the pointer anywhere in its bounds: tested so, not against each of the
    /// lines and shapes it last drew - every move of the mouse tested them all.</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    /// <summary>How much larger than the small size the text is - the rows, their spacing and the
    /// columns all grow with it.</summary>
    private double _scale = 1;

    private double RowHeight => 17 * _scale;
    private double FontSize => 13 * _scale;
    private double HeaderHeight => 26 * _scale;
    /// <summary>Characters a voice's column has: fewer, the more voices there are.</summary>
    private int VoiceChars => Voices switch { <= 3 => 24, <= 6 => 17, _ => 11 };
    private double Gap => 14 * _scale;

    /// <summary>Rows closer than this, in rows, cannot both be written.</summary>
    private const double TooClose = 0.75;

    private static readonly Typeface Mono = new(new FontFamily("Menlo, Consolas, DejaVu Sans Mono, monospace"));
    private static readonly Typeface Bold = new(new FontFamily("Menlo, Consolas, DejaVu Sans Mono, monospace"), FontStyle.Normal, FontWeight.Bold);

    private double _charWidth;

    /// <summary>Text laid out once and drawn again on every frame it shows: a row scrolling past is
    /// the same text for as long as it is on screen. Emptied for a new tune or a new size. A
    /// TextLayout, not a FormattedText: drawing one of those lays it out again every time - 11 KB a
    /// draw, measured, against a TextLayout's 4 bytes.</summary>
    private readonly Dictionary<(string Text, Color Ink, bool Bold), TextLayout> _laidOut = [];

    /// <summary>A played row's text, by its pattern, row and transpose: made once, not every frame.</summary>
    private Dictionary<(int Pattern, int Row, int Transpose), string> _rowTexts = [];

    /// <summary>The score whose rows are still on screen above <see cref="_seam"/>, with its
    /// timeline and row texts, until they have scrolled away; null when there is none.</summary>
    private MagPlay.Score.Score? _before;
    private ScoreTimeline? _beforeTimeline;
    private Dictionary<(int Pattern, int Row, int Transpose), string> _beforeTexts = [];

    /// <summary>The call from which the rows are the score's own; before it, <see cref="_before"/>'s.</summary>
    private int _seam;

    /// <summary>Each voice's rows as drawn: <see cref="_firstOwn"/> of the score before, then its own.</summary>
    private IReadOnlyList<PlayedRow>[] _rows = [];
    private int[] _firstOwn = [];

    private MagPlay.Score.Score? _score;
    private ScoreTimeline? _timeline;
    private double _call;
    private int _selected;

    /// <summary>How far down the rows each call of the tune lies, counted in rows.</summary>
    private double[] _placed = [0];

    /// <summary>A digi's samples as played, each with its number - S01 the first heard - and the
    /// call it starts on in the timeline shown, worked out again when that changes.</summary>
    private IReadOnlyList<MagPlay.C64.DataRun> _samples = [];
    private int[] _sampleNumbers = [];
    private int[] _sampleCalls = [];
    private ScoreTimeline? _sampleCallsFor;

    /// <summary>Each sample's name, S01 on, and its line in the panel: made once, not every frame.</summary>
    private string[] _sampleNames = [];
    private string[] _sampleLines = [];

    /// <summary>The column of the digi's samples, after the voices': there when the tune plays one.</summary>
    private bool HasDigi => _samples.Count > 0;

    private double DigiWidth => 7 * _charWidth;

    /// <summary>The width the rows and the panel take.</summary>
    public double ContentWidth => TrackerWidth + Gap + PanelWidth;

    private double VoiceWidth => VoiceChars * _charWidth;

    private int Voices => _score?.Voices.Length ?? 3;

    private double TrackerWidth => Voices * VoiceWidth + (Voices - 1) * Gap + (HasDigi ? Gap + DigiWidth : 0);

    private double DigiLeft => Voices * (VoiceWidth + Gap);

    private double PanelWidth => 30 * _charWidth;

    public ScoreView() => _charWidth = Measure("0").WidthIncludingTrailingWhitespace;

    /// <summary>1 for the small text, more for bigger: the view is as wide again as it needs.</summary>
    public double TextScale
    {
        get => _scale;
        set
        {
            _scale = value;
            Forget();
            _charWidth = Measure("0").WidthIncludingTrailingWhitespace;
            Width = ContentWidth;
            InvalidateVisual();
        }
    }

    public void SetScore(MagPlay.Score.Score? score, ScoreTimeline? timeline)
    {
        _score = score;
        _timeline = timeline;
        Forget();
        _rowTexts.Clear();
        _before = null;
        _beforeTimeline = null;
        _beforeTexts.Clear();
        _rows = timeline?.Rows ?? [];
        _firstOwn = new int[_rows.Length];
        _placed = score is not null && timeline is not null ? Placed(score, timeline) : [0];
        _call = 0;
        ShowSamples([]);
        _selected = Math.Min(_selected, Voices - 1);
        Width = ContentWidth;
        InvalidateVisual();
    }

    /// <summary>The samples a digi plays, shown in a column of their own beside the voices: the
    /// row each starts on named by its number.</summary>
    public void ShowSamples(IReadOnlyList<MagPlay.C64.DataRun> samples)
    {
        _samples = samples;
        var numbers = new Dictionary<int, int>();
        var starts = new List<int>();
        var bytes = new List<int>();
        _sampleNumbers = new int[samples.Count];
        for (int i = 0; i < samples.Count; i++)
        {
            if (!numbers.TryGetValue(samples[i].Start, out int number))
            {
                numbers[samples[i].Start] = number = numbers.Count + 1;
                starts.Add(samples[i].Start);
                bytes.Add(0);
            }
            _sampleNumbers[i] = number;
            bytes[number - 1] = Math.Max(bytes[number - 1], samples[i].Address - samples[i].Start + 1);
        }
        // Index 0 unused: a sample's number is its place.
        _sampleNames = ["", .. starts.Select((_, n) => $"S{n + 1:D2}")];
        _sampleLines = [.. starts.Select((start, n) => $"S{n + 1:D2}  ${start:X4}  {bytes[n],5} bytes")];
        _sampleCallsFor = null;
        if (!HasDigi && _selected >= Voices)
            _selected = Voices - 1;
        Width = ContentWidth;
        InvalidateVisual();
    }

    /// <summary>The call each sample starts on, by the timeline shown.</summary>
    private int[] SampleCalls(ScoreTimeline timeline)
    {
        if (_sampleCallsFor != timeline)
        {
            _sampleCalls = [.. _samples.Select(s => Math.Max(0, timeline.CallAt(s.Cycle)))];
            _sampleCallsFor = timeline;
        }
        return _sampleCalls;
    }

    /// <summary>
    /// A better reading of the same tune, taking over where it cannot be seen: what is on screen
    /// stays as it is and scrolls away, and the rows coming up from below are <paramref name="score"/>'s,
    /// from the first of its rows past the view's bottom.
    /// </summary>
    public void ContinueWith(MagPlay.Score.Score score, ScoreTimeline timeline)
    {
        if (_score is not { } was || _timeline is not { } wasTimeline || was.Voices.Length != score.Voices.Length)
        {
            double at = _call;
            SetScore(score, timeline);
            _call = at;
            return;
        }

        // The first call past the bottom of the view, and the new score's first row from there.
        double now = PlacedAt(_call);
        double last = _placed.Length - 1;
        int below = Math.Max(0, (int)Math.Floor(_call));
        double reach = (Bounds.Height - LineAt(Bounds.Height) + RowHeight) / RowHeight;
        while (below < last && _placed[below] - now < reach)
            below++;
        int seam = Math.Max(0, timeline.CallAt(wasTimeline.CycleOf(below)));
        if (timeline.Rows.FirstOrDefault(r => r.Count > 0) is { } grid)
        {
            int row = 0;
            while (row < grid.Count && grid[row].Call < seam)
                row++;
            seam = row < grid.Count ? grid[row].Call : timeline.Calls;
        }

        // Calls by the new timeline, should its calls fall otherwise: the old rows at their own times.
        int Same(int call) => Math.Max(0, timeline.CallAt(wasTimeline.CycleOf(call)));
        var rows = new IReadOnlyList<PlayedRow>[timeline.Rows.Length];
        var firstOwn = new int[rows.Length];
        for (int v = 0; v < rows.Length; v++)
        {
            var kept = _rows[v].Select(r => r with { Call = Same(r.Call) }).Where(r => r.Call < seam).ToList();
            firstOwn[v] = kept.Count;
            kept.AddRange(timeline.Rows[v].Where(r => r.Call >= seam));
            rows[v] = kept;
        }

        // Where the calls lie: as they did up to the seam, then as the new score has them.
        var own = Placed(score, timeline);
        var placed = new double[own.Length];
        int upTo = Math.Min(seam, own.Length - 1);
        for (int call = 0; call <= upTo; call++)
            placed[call] = _placed[Math.Clamp(wasTimeline.CallAt(timeline.CycleOf(call)), 0, _placed.Length - 1)];
        for (int call = upTo + 1; call < own.Length; call++)
            placed[call] = placed[upTo] + own[call] - own[upTo];

        double into = _call - Math.Floor(_call);
        int nowCall = Same((int)Math.Floor(_call));
        (_beforeTexts, _rowTexts) = (_rowTexts, []);
        (_before, _beforeTimeline, _seam) = (was, wasTimeline, seam);
        (_score, _timeline, _rows, _firstOwn, _placed) = (score, timeline, rows, firstOwn, placed);
        _call = nowCall + into;
        Width = ContentWidth;
        InvalidateVisual();
    }

    /// <summary>The score before let go, once its rows have left the view or the tune has gone back to them.</summary>
    private void LetGoOfBefore(double goingTo)
    {
        if (_before is null || _score is not { } score || _timeline is not { } timeline)
            return;
        bool back = goingTo < _call;
        double seamAt = (PlacedAt(_seam) - PlacedAt(goingTo)) * RowHeight + LineAt(Bounds.Height);
        if (!back && seamAt > HeaderHeight - RowHeight)
            return;

        _before = null;
        _beforeTimeline = null;
        _beforeTexts.Clear();
        _rows = timeline.Rows;
        _firstOwn = new int[_rows.Length];
        _placed = Placed(score, timeline);
    }

    /// <summary>The line where rows sound, in a view <paramref name="height"/> high.</summary>
    private double LineAt(double height) => HeaderHeight + Math.Round((height - HeaderHeight) / 3);

    /// <summary>The view at <paramref name="cycle"/> of the tune: between two calls, as far from
    /// the one as the cycle is, so the rows scroll smoothly.</summary>
    public void SetCycle(long cycle)
    {
        if (_timeline is not { } timeline)
            return;

        int call = timeline.CallAt(cycle);
        double into = 0;
        if (call >= 0 && call + 1 < timeline.Calls)
        {
            long from = timeline.CycleOf(call), to = timeline.CycleOf(call + 1);
            into = to > from ? Math.Clamp((cycle - from) / (double)(to - from), 0, 1) : 0;
        }
        // Drawn again only when the rows move: paused, they stand still.
        double now = call + into;
        if (now == _call)
            return;
        LetGoOfBefore(now);
        _call = now;
        InvalidateVisual();
    }

    /// <summary>Where each call lies, in rows: as far as its share of a row, and further where a
    /// voice has rows too close to write, one after another. One row split off its grid row is left
    /// as it is: stretched, it would jolt the scrolling for one note.</summary>
    private static double[] Placed(MagPlay.Score.Score score, ScoreTimeline timeline)
    {
        double plain = 1.0 / (score.FunkTempo is { } funk ? (score.Tempo + funk) / 2.0 : Math.Max(1, score.Tempo));
        var share = new double[timeline.Calls];
        Array.Fill(share, plain);
        foreach (var rows in timeline.Rows)
        {
            bool Close(int row) => row >= 0 && row + 1 < rows.Count && (rows[row + 1].Call - rows[row].Call) * plain < TooClose;
            for (int row = 0; row + 1 < rows.Count; row++)
            {
                if (!Close(row) || !(Close(row - 1) || Close(row + 1)))
                    continue;
                int from = rows[row].Call, to = Math.Min(rows[row + 1].Call, share.Length);
                for (int call = from; call < to; call++)
                    share[call] = Math.Max(share[call], 1.0 / (to - from));
            }
        }

        var placed = new double[share.Length + 1];
        for (int call = 0; call < share.Length; call++)
            placed[call + 1] = placed[call] + share[call];
        return placed;
    }

    /// <summary>Where <paramref name="call"/> lies, in rows, between two calls too; before the
    /// first and past the last at the rate next to them.</summary>
    private double PlacedAt(double call)
    {
        int last = _placed.Length - 1;
        if (last < 1)
            return 0;
        int whole = Math.Clamp((int)Math.Floor(call), 0, last - 1);
        return _placed[whole] + (call - whole) * (_placed[whole + 1] - _placed[whole]);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        double x = e.GetPosition(this).X;
        for (int v = 0; v < Voices; v++)
        {
            double left = v * (VoiceWidth + Gap);
            if (x >= left && x < left + VoiceWidth)
            {
                _selected = v;
                InvalidateVisual();
            }
        }
        if (HasDigi && x >= DigiLeft && x < DigiLeft + DigiWidth)
        {
            _selected = Voices;
            InvalidateVisual();
        }
        base.OnPointerPressed(e);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.PanelBackground), bounds);
        if (_score is not { } score || _timeline is not { } timeline)
            return;

        double line = LineAt(bounds.Height);

        using (context.PushClip(new Rect(0, HeaderHeight, TrackerWidth, bounds.Height - HeaderHeight)))
        {
            context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(SidPlayerPalette.Title, 18)),
                                  new Rect(0, line, TrackerWidth, RowHeight));
            for (int v = 0; v < Voices; v++)
                DrawVoice(context, score, timeline, v, v * (VoiceWidth + Gap), line, bounds.Height);
            if (HasDigi)
                DrawDigi(context, timeline, line, bounds.Height);
        }

        for (int v = 0; v < Voices; v++)
        {
            double left = v * (VoiceWidth + Gap);
            var colour = SidPlayerPalette.VoiceColour(v % 3);
            Text(context, Name(v), left + 4, 5 * _scale, v == _selected ? colour : SidPlayerPalette.WithAlpha(colour, 140), bold: true);
            if (v == _selected)
                context.FillRectangle(SidPlayerPalette.Brush(colour), new Rect(left, HeaderHeight - 3, VoiceWidth, 2));
        }
        if (HasDigi)
        {
            bool chosen = _selected == Voices;
            Text(context, "DIGI", DigiLeft + 4, 5 * _scale, chosen ? SidPlayerPalette.Digi : SidPlayerPalette.WithAlpha(SidPlayerPalette.Digi, 140), bold: true);
            if (chosen)
                context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.Digi), new Rect(DigiLeft, HeaderHeight - 3, DigiWidth, 2));
        }

        if (_selected >= Voices)
            DrawSamplePanel(context, timeline, TrackerWidth + Gap);
        else
            DrawPanel(context, score, timeline, TrackerWidth + Gap, bounds.Height);
    }

    // ------------------------------------------------------------------ the digi

    /// <summary>The digi's column: on the rows of the voice with the most, each sample by its number
    /// on the row it starts in, and the rows between dotted as a tracker's empty rows are.</summary>
    private void DrawDigi(DrawingContext context, ScoreTimeline timeline, double line, double height)
    {
        var rows = _rows.MaxBy(r => r.Count);
        if (rows is not { Count: > 0 })
            return;

        var calls = SampleCalls(timeline);
        int now = Math.Max(0, RowAt(rows, (int)Math.Floor(_call)));
        double at = PlacedAt(_call);
        double Y(int i) => line + (PlacedAt(rows[i].Call) - at) * RowHeight;
        int first = now;
        while (first > 0 && Y(first - 1) > HeaderHeight - RowHeight)
            first--;

        // The first sample starting on or after the first row drawn, and on from there.
        int sample = 0;
        while (sample < calls.Length && calls[sample] < rows[first].Call)
            sample++;
        double last = double.NegativeInfinity;
        for (int i = first; i < rows.Count && Y(i) < height; i++)
        {
            int end = i + 1 < rows.Count ? rows[i + 1].Call : int.MaxValue;
            int starts = -1;
            while (sample < calls.Length && calls[sample] < end)
            {
                if (starts < 0)
                    starts = sample;
                sample++;
            }

            double y = Y(i);
            if (y - last < RowHeight * TooClose)
                continue;
            last = y;
            bool sounding = i == now;
            if (starts >= 0)
                Text(context, _sampleNames[_sampleNumbers[starts]], DigiLeft + 4, y + 1, sounding ? SidPlayerPalette.Title : SidPlayerPalette.Digi, bold: sounding);
            else
                Text(context, "...", DigiLeft + 4, y + 1, sounding ? SidPlayerPalette.Title : SidPlayerPalette.WithAlpha(SidPlayerPalette.Subtitle, 110), bold: sounding);
        }
    }

    /// <summary>The digi's samples listed, the one playing lit: each where it is in the tune's
    /// memory and how many bytes it is, at the longest it was played.</summary>
    private void DrawSamplePanel(DrawingContext context, ScoreTimeline timeline, double left)
    {
        double y = 5 * _scale;
        Text(context, "DIGI", left, y, SidPlayerPalette.Digi, bold: true);
        y += RowHeight;
        Text(context, "Samples through the volume", left, y, SidPlayerPalette.Subtitle);
        y += RowHeight * 1.5;

        // The last sample started by now, if it is still being read.
        long cycle = timeline.CycleOf((int)Math.Floor(_call));
        int low = 0, high = _samples.Count - 1, latest = -1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (_samples[middle].Cycle <= cycle)
            {
                latest = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }
        int playing = latest >= 0 && cycle <= _samples[latest].LastCycle ? _sampleNumbers[latest] : -1;

        for (int n = 0; n < _sampleLines.Length && y < Bounds.Height - RowHeight; n++)
        {
            bool lit = playing == n + 1;
            if (lit)
                context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(SidPlayerPalette.Digi, 60)), new Rect(left - 4, y, PanelWidth, RowHeight));
            Text(context, _sampleLines[n], left, y + 1, lit ? SidPlayerPalette.Title : SidPlayerPalette.Control, bold: lit);
            y += RowHeight;
        }
    }

    // ------------------------------------------------------------------ the rows

    private void DrawVoice(DrawingContext context, MagPlay.Score.Score score, ScoreTimeline timeline, int v,
                           double left, double line, double height)
    {
        var rows = _rows[v];
        if (rows.Count == 0)
            return;

        var colour = SidPlayerPalette.VoiceColour(v % 3);
        int now = Math.Max(0, RowAt(rows, (int)Math.Floor(_call)));
        using var clip = context.PushClip(new Rect(left - 6, HeaderHeight, VoiceWidth + 6, height - HeaderHeight));
        double at = PlacedAt(_call);
        double Y(int i) => line + (PlacedAt(rows[i].Call) - at) * RowHeight;

        // From the row sounding up and down, as far as the view reaches; a row too close to the one
        // drawn before it - split off its grid row - is marked, not written over it.
        int first = now;
        while (first > 0 && Y(first - 1) > HeaderHeight - RowHeight)
            first--;
        double last = double.NegativeInfinity;
        for (int i = first; i < rows.Count && Y(i) < height; i++)
        {
            double y = Y(i);
            var played = rows[i];
            // Too close to the row before to be written, it is marked - and gets no pattern's line,
            // which would cross that row's text: Pirates Blade's first P01.
            if (y - last < RowHeight * TooClose)
            {
                context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(colour, 120)), new Rect(left - 5, y, 3, 2));
                continue;
            }
            last = y;
            if (played.Row == 0 && y > HeaderHeight)
            {
                var pen = SidPlayerPalette.Pen(SidPlayerPalette.WithAlpha(colour, 70));
                context.DrawLine(pen, new Point(left, y - 1), new Point(left + VoiceWidth, y - 1));
            }

            bool before = i < _firstOwn[v];
            var row = (before ? _before! : score).PatternNumber(played.Pattern)?.Rows.ElementAtOrDefault(played.Row) ?? Row.Hold;
            var texts = before ? _beforeTexts : _rowTexts;
            bool sounding = i == now;
            bool empty = row.Note.Kind == RowNoteKind.Hold && row.Instrument == 0 && row.Effects.Count == 0;
            var ink = sounding ? SidPlayerPalette.Title
                : empty ? SidPlayerPalette.WithAlpha(SidPlayerPalette.Subtitle, 110)
                : SidPlayerPalette.WithAlpha(colour, 220);
            if (!texts.TryGetValue((played.Pattern, played.Row, played.Transpose), out var text))
                texts[(played.Pattern, played.Row, played.Transpose)] = text = RowText(row, played);
            Text(context, text, left + 4, y + 1, ink, bold: sounding);
            if (played.Row == 0)
            {
                // At the column's end, and only where the row's own text leaves it room.
                string entry = EntryText(played);
                if (text.Length + entry.Length < VoiceChars)
                    Text(context, entry, left + VoiceWidth - entry.Length * _charWidth, y + 1, SidPlayerPalette.WithAlpha(colour, 150));
            }
        }
    }

    /// <summary>The row of <paramref name="rows"/> playing on <paramref name="call"/>; -1 before the first.</summary>
    private static int RowAt(IReadOnlyList<PlayedRow> rows, int call)
    {
        int low = 0, high = rows.Count - 1, found = -1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (rows[middle].Call <= call)
            {
                found = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }
        return found;
    }

    /// <summary>A row as a tracker writes it: its number in the pattern, the note, the instrument,
    /// the effects.</summary>
    private static string RowText(Row row, PlayedRow played)
    {
        string note = row.Note.Kind switch
        {
            RowNoteKind.Note => NoteTables.Name(row.Note.Note + played.Transpose).PadRight(3),
            RowNoteKind.GateOff => "===",
            RowNoteKind.GateOn => "+++",
            _ => "...",
        };
        string instrument = row.Instrument > 0 ? row.Instrument.ToString("X2") : "..";
        string effects = string.Join(" ", row.Effects.Select(e => e.Label));
        return $"{played.Row:X2} {note} {instrument} {effects}";
    }

    /// <summary>A voice by its place: VOICE 1-3 on one chip; with more, which SID it is on too.</summary>
    private string Name(int voice) => Voices <= 3 ? $"VOICE {voice + 1}" : $"SID{voice / 3 + 1} V{voice % 3 + 1}";

    private static string EntryText(PlayedRow played) =>
        played.Transpose == 0 ? $"P{played.Pattern:X2}" : $"P{played.Pattern:X2}{(played.Transpose > 0 ? "+" : "-")}{Math.Abs(played.Transpose)}";

    // ------------------------------------------------------------------ the instrument and programs

    /// <summary>The most rows a wave or pulse program is given, and the fewest; the height left over is the
    /// filter's curve's.</summary>
    private const int MostSteps = 8, FewestSteps = 3;

    /// <summary>The rows of text of the filter's part, and the fewest its curve is as high as.</summary>
    private const int FilterRows = 4, CurveRows = 4;

    /// <summary>
    /// The instrument of the voice chosen: its envelope, and what its wave, its pulse and the filter are set to and
    /// going through. Each part has its own place, and as many rows whatever is in it - so what is
    /// looked at stays where it is, from one instrument to the next. A tune changes these up to fifty times a second
    /// and more, which is only flashing to look at: what is shown is held long enough to be read.
    /// </summary>
    private void DrawPanel(DrawingContext context, MagPlay.Score.Score score, ScoreTimeline timeline, double left, double height)
    {
        double at = Math.Max(0, _call);
        int call = (int)Math.Floor(at);
        // The instruments the rows sounding name: the score before's until its rows have played.
        if (_before is { } before && _beforeTimeline is { } beforeTimeline && call < _seam)
        {
            (score, timeline, call) = (before, beforeTimeline, Math.Max(0, beforeTimeline.CallAt(timeline.CycleOf(call))));
            at = call;
        }
        double rate = timeline.Calls > 1 ? (timeline.Calls - 1) / Math.Max(1e-9, (timeline.CycleOf(timeline.Calls - 1) - timeline.CycleOf(0)) / Machines.ClockHz(score.Machine)) : 50;
        // The numbers are read a few times a second.
        int read = call - call % Math.Max(1, (int)(rate / ReadingsASecond));
        var position = timeline.PositionOf(_selected, call);
        var colour = SidPlayerPalette.VoiceColour(_selected % 3);
        var dim = SidPlayerPalette.Subtitle;
        double top = 5 * _scale, gap = 8 * _scale;

        var instrument = score.InstrumentNumber(Held(timeline, call, position.Instrument, rate));
        if (position.Instrument == _held)
            _heldPulse = Start(score.PulseTable, position.PulseStep);
        if (instrument is null)
        {
            Text(context, Name(_selected), left, top, colour, bold: true);
            Text(context, "No instrument yet", left, top + RowHeight, dim);
        }
        else
        {
            Text(context, $"INSTRUMENT {instrument.Number:X2}", left, top, colour, bold: true);
            Text(context, $"AD {instrument.AttackDecay:X2}  SR {instrument.SustainRelease:X2}" +
                 (instrument.FirstControl is { } first ? $"  first {first:X2}" : ""), left, top + RowHeight, SidPlayerPalette.Control);
            Text(context, instrument.HardRestart switch
            {
                HardRestartKind.Envelope when instrument.GateTimer > 0 => $"hard restart {instrument.HardRestartEnvelope:X4}, {instrument.GateTimer} before",
                HardRestartKind.GateOff when instrument.GateTimer > 0 => $"gate off {instrument.GateTimer} before",
                _ => "no hard restart",
            }, left, top + 2 * RowHeight, dim);
        }

        // The places, by the view's height alone.
        double wave = top + 3 * RowHeight + gap;
        int free = (int)((height - wave - 2 * gap) / RowHeight);
        int steps = Math.Clamp((free - 2 - FilterRows - CurveRows) / 2, FewestSteps, MostSteps);
        double PulseAt() => wave + (1 + steps) * RowHeight + gap;
        double FilterAt() => PulseAt() + (1 + steps) * RowHeight + gap;
        // In a low view a row less for each program, where the filter's curve would have next to no height.
        if (height - gap - FilterAt() - FilterRows * RowHeight < 2 * RowHeight)
            steps--;
        // And only one row, where that makes the room the filter's own rows need: big text in a low window.
        double Lacking() => FilterAt() + FilterRows * RowHeight - height;
        if (Lacking() > 0 && Lacking() <= 2 * RowHeight)
            steps--;
        double pulse = PulseAt(), filter = FilterAt();

        Array.Clear(_lit);
        for (int back = 0; back <= call && Afterglow(back / rate) is > 0 and var glow; back++)
            LightUp(timeline.SoundAt(_selected, call - back).Control >> 4, 0, glow);
        Text(context, "WAVE", left, wave, colour, bold: true);
        Lamp(context, "TRI", 6, left, wave, _lit[0], colour);
        Lamp(context, "SAW", 10, left, wave, _lit[1], colour);
        Lamp(context, "PULSE", 14, left, wave, _lit[2], colour);
        Lamp(context, "NOISE", 20, left, wave, _lit[3], colour);
        Program(context, score.WaveTable, instrument?.WaveProgram ?? -1, timeline, call, rate, left, wave + RowHeight, steps, pulse: false);

        // The width as a share of the period, as a pulse is thought of: 800 is half.
        Text(context, "PULSE", left, pulse, colour, bold: true);
        int width = timeline.SoundAt(_selected, read).Pulse;
        var ink = Mixed(dim, SidPlayerPalette.Title, _lit[2]);
        Text(context, width.ToString("X3"), left + 6 * _charWidth, pulse, ink, bold: _lit[2] >= 0.5);
        Text(context, $"{width * 100 / 4096,2}%", left + 10 * _charWidth, pulse, ink);
        // The bar glides: the middle of the widths just heard.
        int heard = Math.Min(call + 1, Math.Max(1, (int)(rate * 0.25)));
        double widths = 0;
        for (int back = 0; back < heard; back++)
            widths += timeline.SoundAt(_selected, call - back).Pulse;
        Bar(context, left + 14 * _charWidth, pulse, 15 * _charWidth, widths / heard / 4095.0, Mixed(dim, colour, _lit[2]));
        int program = instrument is { PulseProgram: >= 0 } own ? own.PulseProgram : _heldPulse;
        Program(context, score.PulseTable, program, timeline, call, rate, left, pulse + RowHeight, steps, pulse: true);

        DrawFilter(context, score, timeline, at, read, rate, left, filter, height - gap);
    }

    // ------------------------------------------------------------------ holding what is shown

    /// <summary>How many times a second the numbers in the panel are read.</summary>
    private const int ReadingsASecond = 5;

    /// <summary>The seconds an instrument stays in the panel at the least, and a page of a program after the last of
    /// its steps has sounded.</summary>
    private const double Stay = 0.5;

    /// <summary>The instrument in the panel, and the call, voice and tune it came there in.</summary>
    private int _held, _heldSince, _heldVoice = -1;
    private ScoreTimeline? _heldIn;

    /// <summary>Where the pulse program heard with that instrument starts: one without its own goes on with the one before.</summary>
    private int _heldPulse = -1;

    /// <summary>The first step shown of the wave program, and of the pulse program.</summary>
    private int _wavePage = -1, _pulsePage = -1;

    /// <summary>How bright the lamps of a part are, worked out for each part in turn.</summary>
    private readonly double[] _lit = new double[8];

    /// <summary>The instrument to show: the one sounding, once the one before has been there for a while - in a voice
    /// with a new instrument on every row, one of them at a time.</summary>
    private int Held(ScoreTimeline timeline, int call, int sounding, double rate)
    {
        bool other = timeline != _heldIn || _selected != _heldVoice || call < _heldSince;
        if (other || (sounding != _held && call - _heldSince >= Stay * rate))
            (_held, _heldSince, _heldVoice, _heldIn) = (sounding, call, _selected, timeline);
        return _held;
    }

    /// <summary>How bright a lamp is so many seconds after it was last on: as bright for a while, then fading.
    /// What goes on and off many times a second is steadily lit. In sixteenths, for few colours.</summary>
    private static double Afterglow(double seconds) => Math.Ceiling(Math.Clamp((0.7 - seconds) / 0.4, 0, 1) * 16) / 16;

    /// <summary>The lamps of the four lowest bits of a value, the first of them lamp <paramref name="from"/>, at least
    /// as bright as <paramref name="glow"/> where the bit is set.</summary>
    private void LightUp(int bits, int from, double glow)
    {
        for (int bit = 0; bit < 4; bit++)
        {
            if ((bits & (1 << bit)) != 0 && _lit[from + bit] < glow)
                _lit[from + bit] = glow;
        }
    }

    /// <summary>A colour <paramref name="share"/> of the way from one to another.</summary>
    private static Color Mixed(Color from, Color to, double share)
    {
        byte Between(byte a, byte b) => (byte)Math.Round(a + (b - a) * share);
        return Color.FromArgb(Between(from.A, to.A), Between(from.R, to.R), Between(from.G, to.G), Between(from.B, to.B));
    }

    // ------------------------------------------------------------------ the filter

    /// <summary>The most calls from one move of the cutoff to the next in a sweep.</summary>
    private const int SlowestSweep = 16;

    /// <summary>The seconds of the cutoff's curve before now, and after.</summary>
    private const double CurveBefore = 3, CurveAfter = 1.5;

    /// <summary>
    /// The filter, from <paramref name="y"/> down to <paramref name="bottom"/>: the types it is set to and the
    /// voices that go through it, lit; its resonance, 0 to F; its cutoff, 000 to 7FF, and how much that moves a call,
    /// both as they were at the call <paramref name="read"/>; and the cutoff's curve.
    /// </summary>
    private void DrawFilter(DrawingContext context, MagPlay.Score.Score score, ScoreTimeline timeline, double at, int read, double rate,
                            double left, double y, double bottom)
    {
        int chip = Math.Min(_selected / 3, score.Chips - 1), call = (int)at;
        var (cutoff, control, _) = timeline.FilterAt(read, chip);
        var colour = SidPlayerPalette.Digi;
        var dim = SidPlayerPalette.Subtitle;

        // The voices are lamps 0 to 3, the types 4 to 7.
        Array.Clear(_lit);
        for (int back = 0; back <= call && Afterglow(back / rate) is > 0 and var glow; back++)
        {
            var then = timeline.FilterAt(call - back, chip);
            LightUp(then.Control, 0, glow);
            LightUp(then.Mode >> 4, 4, glow);
        }
        double used = Math.Max(Math.Max(_lit[0], _lit[1]), Math.Max(_lit[2], _lit[3]));

        Text(context, score.Chips > 1 ? $"FILTER{chip + 1}" : "FILTER", left, y, colour, bold: true);
        Lamp(context, "LOW", 10, left, y, _lit[4], colour);
        Lamp(context, "BAND", 14, left, y, _lit[5], colour);
        Lamp(context, "HIGH", 19, left, y, _lit[6], colour);
        // Voice 3 taken out of the sound, but for what of it goes through the filter.
        if (_lit[7] > 0)
            Lamp(context, "3 OFF", 24, left, y, _lit[7], dim);
        y += RowHeight;

        Text(context, "voices", left, y, dim);
        for (int voice = 0; voice < 3; voice++)
            Lamp(context, $"{voice + 1}", 10 + 3 * voice, left, y, _lit[voice], SidPlayerPalette.VoiceColour(voice));
        Lamp(context, "EXT", 19, left, y, _lit[3], dim);
        y += RowHeight;

        int resonance = control >> 4;
        var ink = Mixed(dim, SidPlayerPalette.Title, used);
        Text(context, "resonance", left, y, dim);
        Text(context, resonance.ToString("X"), left + 10 * _charWidth, y, ink, bold: used >= 0.5);
        Bar(context, left + 14 * _charWidth, y, 15 * _charWidth, resonance / 15.0, Mixed(dim, colour, used));
        y += RowHeight;

        // How it last moved, and how many calls after it had moved before: a slow sweep moves every few.
        int Moved(int from)
        {
            int moves = from;
            while (moves > 0 && from - moves < SlowestSweep && timeline.FilterAt(moves, chip).Cutoff == timeline.FilterAt(moves - 1, chip).Cutoff)
                moves--;
            return moves > 0 && from - moves < SlowestSweep ? moves : -1;
        }
        int movedAt = Moved(read), movedBefore = movedAt > 0 ? Moved(movedAt - 1) : -1;
        int moved = movedAt < 0 ? 0 : timeline.FilterAt(movedAt, chip).Cutoff - timeline.FilterAt(movedAt - 1, chip).Cutoff;
        int every = movedBefore < 0 ? 1 : movedAt - movedBefore;
        // One call's leap, once that call is over, is no sweep.
        if (movedAt < read && read - movedAt >= every)
            moved = 0;
        Text(context, "cutoff", left, y, dim);
        Text(context, cutoff.ToString("X3"), left + 10 * _charWidth, y, ink, bold: used >= 0.5);
        Text(context, moved == 0 ? "steady" : every == 1 ? $"{Add(moved)} a call" : $"{Add(moved)} in {every} calls", left + 14 * _charWidth, y, moved != 0 ? Mixed(dim, SidPlayerPalette.Control, used) : dim);
        y += RowHeight + 3 * _scale;

        if (bottom - y >= RowHeight)
            DrawCurve(context, timeline, chip, at, rate, left, y, bottom - y);
    }

    /// <summary>
    /// The cutoff's curve: what has been heard of it, now, and what is to come, fainter - by the square root, as most
    /// tunes keep to the lower part of its range. Each call has its own column, on the screen's pixels, and the
    /// whole curve glides by as one: were the columns fixed and the calls looked up for them, a cutoff that
    /// moves on every call would look different at each of them.
    /// </summary>
    private void DrawCurve(DrawingContext context, ScoreTimeline timeline, int chip, double at, double rate, double left, double y, double tall)
    {
        double wide = PanelWidth - _charWidth, right = left + wide, step = Math.Max(1, 2 * _scale);
        context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.Background), new Rect(left, y, wide, tall));

        double pixels = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double Snapped(double x) => Math.Round(x * pixels) / pixels;
        double callWide = wide / ((CurveBefore + CurveAfter) * rate), now = Snapped(left + wide * CurveBefore / (CurveBefore + CurveAfter));
        double PlaceOf(int call) => now + Snapped(call * callWide) - Snapped(at * callWide);
        double Top(int value) => y + (tall - step) * (1 - Math.Sqrt(value / 2047.0));
        // Several calls to a column in a tune with many a second: always the same ones.
        int together = Math.Max(1, (int)Math.Ceiling(_scale / callWide - 0.01));

        double last = double.NaN;
        int first = Math.Max(0, (int)Math.Floor((at - CurveBefore * rate) / together) * together);
        for (int call = first; call < timeline.Calls && PlaceOf(call) < right;)
        {
            // As far as it stays the same it is one piece.
            var then = Then(call);
            int next = call + together;
            while (next < timeline.Calls && (next <= at) == (call <= at) && PlaceOf(next) < right && Then(next) == then)
                next += together;
            int fainter = call <= at ? 1 : 2;
            double from = Math.Max(left, PlaceOf(call)), to = Math.Min(right, PlaceOf(next));
            call = next;
            if (to <= from)
                continue;

            var shade = then.Heard ? SidPlayerPalette.Digi : SidPlayerPalette.Subtitle;
            var line = SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(shade, (then.Heard ? 255 : 90) / fainter));
            double top = Top(then.Cutoff);
            context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(shade, (then.Heard ? 60 : 25) / fainter)), new Rect(from, top, to - from, y + tall - top));
            context.FillRectangle(line, new Rect(from, top, to - from, step));
            // Up or down to it from the one before, so a leap is a line as well.
            if (!double.IsNaN(last) && last != top)
                context.FillRectangle(line, new Rect(from, last < top ? last : top + step, Math.Min(step, right - from), Math.Abs(last - top)));
            last = top;
        }
        context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(SidPlayerPalette.Title, 150)), new Rect(now, y, 1, tall));

        (int Cutoff, bool Heard) Then(int call)
        {
            var then = timeline.FilterAt(call, chip);
            return (then.Cutoff, (then.Control & 0x0F) != 0 && (then.Mode & 0x70) != 0);
        }
    }

    /// <summary>A word that is lit when what it names is on: <paramref name="column"/> characters from
    /// <paramref name="left"/>, always there, so what is on is seen by its place; <paramref name="lit"/> is how brightly, 0 to 1.</summary>
    private void Lamp(DrawingContext context, string word, int column, double left, double y, double lit, Color colour)
    {
        double x = left + column * _charWidth;
        if (lit > 0)
            context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.WithAlpha(colour, (int)(90 * lit))),
                                  new Rect(x - 2 * _scale, y, word.Length * _charWidth + 4 * _scale, RowHeight - 2 * _scale), (float)(3 * _scale));
        Text(context, word, x, y, Mixed(SidPlayerPalette.WithAlpha(SidPlayerPalette.Subtitle, 110), SidPlayerPalette.Title, lit), bold: lit >= 0.5);
    }

    /// <summary>A value as a bar, <paramref name="share"/> of it full, in a row's middle.</summary>
    private void Bar(DrawingContext context, double x, double y, double wide, double share, Color colour)
    {
        var place = new Rect(x, y + 5 * _scale, wide, 6 * _scale);
        context.FillRectangle(SidPlayerPalette.Brush(SidPlayerPalette.PanelBorder), place);
        context.FillRectangle(SidPlayerPalette.Brush(colour), place.WithWidth(wide * Math.Clamp(share, 0, 1)));
    }

    /// <summary>Where the program a step is in starts: the step after the end before it.</summary>
    private static int Start(List<TableStep> table, int step)
    {
        if (step < 0)
            return -1;
        int start = step;
        while (start > 0 && table[start - 1] is not JumpStep)
            start--;
        return start;
    }

    /// <summary>
    /// A program's steps, from <paramref name="start"/> to its end; of one longer than <paramref name="lines"/>, a page.
    /// Which of them sounds is not marked: most sound for a fiftieth of a second, and a mark that moves that fast only
    /// flashes. The page is turned to where the program has got to when no step on it has sounded for a while, so
    /// one that goes round over two pages stays on one of them.
    /// </summary>
    private void Program(DrawingContext context, List<TableStep> table, int start, ScoreTimeline timeline, int call, double rate,
                         double left, double y, int lines, bool pulse)
    {
        if (start < 0 || start >= table.Count)
        {
            Text(context, "none", left, y, SidPlayerPalette.Subtitle);
            return;
        }

        int end = start;
        while (end < table.Count - 1 && table[end] is not JumpStep)
            end++;

        ref int page = ref pulse ? ref _pulsePage : ref _wavePage;
        // Another program, or other room for it: from its top.
        if (page < start || page > end || (page - start) % lines != 0)
            page = start;
        bool sounded = false;
        for (int back = 0; back <= Math.Min(call, Stay * rate) && !sounded; back++)
            sounded = Step(call - back) is var step && step >= page && step < page + lines;
        if (!sounded && Step(call) is var sounding && sounding >= start && sounding <= end)
            page = start + (sounding - start) / lines * lines;

        for (int step = page; step <= end && step < page + lines; step++)
        {
            Text(context, $"{step - start:X2} {Describe(table[step], start)}", left, y, SidPlayerPalette.Control);
            y += RowHeight;
        }

        int Step(int then) => timeline.PositionOf(_selected, then) is var place && pulse ? place.PulseStep : place.WaveStep;
    }

    /// <summary>A step in columns: what it sets, what it does to it, and for how many calls. A loop goes to a
    /// step as the program from <paramref name="start"/> numbers them.</summary>
    private static string Describe(TableStep step, int start) => step switch
    {
        WaveStep w => $"{(w.Control is { } c ? $"{c:X2} {Waveform(c)}" : ".."),-13} {Pitch(w.Pitch),-6} {Calls(w.Calls)}",
        PulseStep p => $"{(p.Width is { } width ? $"={width:X3}" : ""),-4} {(p.Add != 0 ? $"{Add(p.Add)} a call" : p.Width is null ? "hold" : ""),-15} {Calls(p.Calls)}",
        EffectStep { Effect: SetAttackDecay e } => $"AD {e.Value:X2}",
        EffectStep { Effect: SetSustainRelease e } => $"SR {e.Value:X2}",
        EffectStep e => e.Effect.Label,
        JumpStep { To: < 0 } => "end",
        JumpStep j => $"loop to {j.To - start:X2}",
        RawStep r => $"{$"raw, {r.Writes.Count} writes",-20} {Calls(r.Calls)}",
        _ => "",
    };

    /// <summary>What a control register's value sounds as, in the ten characters there are for it.</summary>
    private static string Waveform(int control)
    {
        string waves = (control >> 4) switch
        {
            0 => "none",
            1 => "tri",
            2 => "saw",
            4 => "pulse",
            8 => "noise",
            3 => "tri+saw",
            5 => "tri+pul",
            6 => "saw+pul",
            7 => "t+s+p",
            _ => "noise+",
        };
        string how = (control & 0x08) != 0 ? "test" : (control & 0x04) != 0 ? "ring" : (control & 0x02) != 0 ? "sync" : "";
        return how.Length == 0 ? waves : waves.Length > 5 ? $"{waves} {how[0]}" : $"{waves} {how}";
    }

    private static string Pitch(Pitch? pitch) => pitch switch
    {
        null => "",
        { Kind: PitchKind.Relative, Value: var semitones } => semitones >= 0 ? $"+{semitones}" : $"{semitones}",
        { Kind: PitchKind.Absolute, Value: var note } => NoteTables.Name(note),
        { Kind: PitchKind.Offset, Value: var offset } => offset >= 0 ? $"f+{offset:X}" : $"f-{-offset:X}",
        { Value: var frequency } => $"f={frequency:X4}",
    };

    private static string Add(int add) => add == 0 ? "" : add > 0 ? $"+{add:X}" : $"-{-add:X}";

    private static string Calls(int calls) => calls switch
    {
        1 => "",
        >= int.MaxValue / 4 => "on",
        _ => $"x{calls}",
    };

    // ------------------------------------------------------------------ text

    private TextLayout Measure(string text, Color? ink = null, bool bold = false)
    {
        var key = (text, ink ?? SidPlayerPalette.Control, bold);
        if (_laidOut.TryGetValue(key, out var laidOut))
            return laidOut;
        // A bound on what is kept: a long tune's rows, not every row of every tune heard.
        if (_laidOut.Count >= 4096)
            Forget();
        laidOut = new TextLayout(text, bold ? Bold : Mono, FontSize, SidPlayerPalette.Brush(key.Item2));
        _laidOut[key] = laidOut;
        return laidOut;
    }

    /// <summary>The text laid out so far let go: a new tune's rows, or a new size.</summary>
    private void Forget()
    {
        foreach (var laidOut in _laidOut.Values)
            laidOut.Dispose();
        _laidOut.Clear();
    }

    private void Text(DrawingContext context, string text, double x, double y, Color ink, bool bold = false) =>
        Measure(text, ink, bold).Draw(context, new Point(x, y));
}
