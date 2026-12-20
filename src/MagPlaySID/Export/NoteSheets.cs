using MagPlay.Amiga;
using MagPlay.Audio;
using MagPlay.Score;

namespace MagPlaySid.Export;

/// <summary>
/// The notes of a module and of a recording put on a <see cref="NoteSheet"/>'s grid, as a .sid's
/// transcription is, for the sheet music and MusicXML. A module's are what its player plays, a row a
/// sixteenth note; a recording's are the notes heard in it, on a beat found from where they start.
/// </summary>
internal static class NoteSheets
{
    /// <summary>A module's notes as its player plays them through <paramref name="length"/>: each
    /// channel's, from row to row as they are heard - the rows in the order played, a pattern played
    /// twice written twice - leaving out the channels that play none.</summary>
    public static NoteSheet FromModule(ITrackerModule module, string path, TimeSpan length, CancellationToken cancel = default)
    {
        const int Rate = 4000, Chunk = 4000;
        int channels = module.Channels;
        var player = module.CreatePlayer(Rate, 0);
        var left = new float[Chunk];
        var right = new float[Chunk];
        var states = new int[channels][];
        for (int c = 0; c < channels; c++)
            states[c] = new int[Chunk];
        var rows = new int[Chunk];

        var notes = new List<SheetNote>[channels];
        var sheetRows = new List<SheetRow>[channels];
        var open = new (int Start, int Pitch)?[channels];
        var lastState = new int[channels];
        var wasStruck = new bool[channels];
        for (int c = 0; c < channels; c++)
        {
            notes[c] = [];
            sheetRows[c] = [];
            lastState[c] = -1;
        }

        int row = -1, place = -1;
        long sample = 0, total = (long)(length.TotalSeconds * Rate);

        void Close(int c, int at)
        {
            if (open[c] is { } note && at > note.Start)
                notes[c].Add(new SheetNote(note.Start, at - note.Start, note.Pitch));
            open[c] = null;
        }

        while (sample < total && !player.Stopped)
        {
            cancel.ThrowIfCancellationRequested();
            int n = (int)Math.Min(Chunk, total - sample);
            player.Render(left.AsSpan(0, n), right.AsSpan(0, n), null, states, rows);
            for (int i = 0; i < n; i++, sample++)
            {
                int at = rows[i] & 0xFFFF;
                if (at != place)
                {
                    place = at;
                    row++;
                }
                for (int c = 0; c < channels; c++)
                {
                    int state = states[c][i];
                    if (state == lastState[c])
                        continue;
                    // A note struck - or, starting silent, heard - as the MIDI export reads it.
                    var (instrument, pitch, _, sounding) = TrackerModules.Unpack(state);
                    var last = lastState[c] < 0 ? default : TrackerModules.Unpack(lastState[c]);
                    bool struck = TrackerModules.Struck(state);
                    bool strikes = struck && sounding && (!wasStruck[c] || instrument != last.Sample || Math.Round(pitch) != Math.Round(last.Note));
                    lastState[c] = state;
                    wasStruck[c] = struck;
                    if (strikes || (open[c] is null && sounding))
                    {
                        Close(c, row);
                        int key = (int)Math.Round(pitch);
                        open[c] = (row, key);
                        sheetRows[c].Add(new SheetRow(row, (int)(sample * 1000 / Rate), NoteTables.Name(key), $"{instrument:X2}", ""));
                    }
                    else if (!sounding && open[c] is not null)
                    {
                        Close(c, row);
                        sheetRows[c].Add(new SheetRow(row, (int)(sample * 1000 / Rate), "===", "", ""));
                    }
                }
            }
        }
        int end = Math.Max(1, row + 1);
        for (int c = 0; c < channels; c++)
            Close(c, end);

        var playing = Enumerable.Range(0, channels).Where(c => notes[c].Count > 0).ToList();
        if (playing.Count == 0)
            playing.Add(0);
        double seconds = Math.Max(0.001, (double)sample / Rate);
        string title = string.IsNullOrWhiteSpace(module.Title) ? Path.GetFileNameWithoutExtension(path) : module.Title.Trim();
        return new NoteSheet
        {
            Title = title.Length == 0 ? "Untitled" : title,
            Author = "",
            Released = "",
            Song = 1,
            Songs = 1,
            Grid = "",
            // Times in milliseconds, a row on average as long as the rows played were.
            CallsPerSecond = 1000,
            CallsPerStep = seconds * 1000 / end,
            Rows = [.. playing.Select(c => (IReadOnlyList<SheetRow>)sheetRows[c])],
            Notes = [.. playing.Select(c => (IReadOnlyList<SheetNote>)notes[c])],
            Names = [.. playing.Select(c => $"Channel {c + 1}")],
            Steps = (end + NoteSheet.StepsPerBar - 1) / NoteSheet.StepsPerBar * NoteSheet.StepsPerBar,
            Origin = $"from the {module.Kind}, as {module.TrackerName} plays it - a row a sixteenth note",
        };
    }

    /// <summary>A recording's beat: how long one is, and where one falls - in seconds.</summary>
    public readonly record struct Beat(double Seconds, double Origin);

    /// <summary>
    /// The beat the notes heard keep best: of the tempos from 70 up to 140 beats a minute - an octave
    /// of them, so a beat and its half or double are not both in the running - the one whose beat the
    /// notes' starts fall on most, the louder counting the more. A start counts by how near it is to
    /// a beat, as a point on a circle the beat goes round once; where on it they gather is where the
    /// beats fall.
    /// </summary>
    public static Beat BeatOf(IReadOnlyList<HeardNote> notes)
    {
        if (notes.Count == 0)
            return new Beat(0.5, 0);
        double best = 0, bestSeconds = 0.5, bestPhase = 0;
        for (double perMinute = 70; perMinute < 140; perMinute += 0.25)
        {
            double beat = 60 / perMinute, re = 0, im = 0, weight = 0;
            // A sixteenth's place counts too, a little: music moves on the beat's quarters.
            double subRe = 0, subIm = 0;
            foreach (var note in notes)
            {
                double w = 0.2 + note.Strength;
                double angle = 2 * Math.PI * note.Start / beat;
                re += w * Math.Cos(angle);
                im += w * Math.Sin(angle);
                subRe += w * Math.Cos(4 * angle);
                subIm += w * Math.Sin(4 * angle);
                weight += w;
            }
            double score = (Math.Sqrt(re * re + im * im) + 0.5 * Math.Sqrt(subRe * subRe + subIm * subIm)) / weight;
            if (score > best)
                (best, bestSeconds, bestPhase) = (score, beat, Math.Atan2(im, re));
        }
        double origin = bestPhase / (2 * Math.PI) * bestSeconds;
        // The first beat at or before the first note.
        double first = notes.Min(n => n.Start);
        origin -= Math.Ceiling((origin - first) / bestSeconds) * bestSeconds;
        return new Beat(bestSeconds, origin);
    }

    /// <summary>The most parts a recording's notes are shared among: more at once are rare, and a
    /// note that finds no part free shortens the one in its way.</summary>
    private const int MostParts = 8;

    /// <summary>A recording's notes in parts of one note at a time, each in the free part whose last
    /// note was nearest it - so a part follows a line, as a voice does, rather than leaping from the
    /// bass to the tune and back - and the parts highest first. Each note as the grid has it: its
    /// start and end on the nearest sixteenth.</summary>
    public static List<List<(HeardNote Note, int Start, int End)>> Parts(IReadOnlyList<HeardNote> notes, Beat beat)
    {
        double step = beat.Seconds / NoteSheet.StepsPerBeat;
        var parts = new List<List<(HeardNote Note, int Start, int End)>>();
        foreach (var note in notes.OrderBy(n => n.Start).ThenByDescending(n => n.Pitch))
        {
            int start = Math.Max(0, (int)Math.Round((note.Start - beat.Origin) / step));
            int end = Math.Max(start + 1, (int)Math.Round((note.End - beat.Origin) / step));
            var free = parts.Where(p => p[^1].End <= start).MinBy(p => Math.Abs(p[^1].Note.Pitch - note.Pitch));
            if (free is null && parts.Count < MostParts)
            {
                free = [];
                parts.Add(free);
            }
            if (free is null)
            {
                // The part whose note ends soonest gives way, if it started before this one.
                var soonest = parts.MinBy(p => p[^1].End)!;
                if (soonest[^1].Start >= start)
                    continue;
                soonest[^1] = soonest[^1] with { End = start };
                free = soonest;
            }
            free.Add((note, start, end));
        }
        // The highest part first, as a score has them: each then reads in the clef of its own range.
        return [.. parts.OrderByDescending(p => p.Select(n => n.Note.Pitch).Order().ElementAt(p.Count / 2))];
    }

    /// <summary>A recording's notes on the grid of its beat, a staff for each part.</summary>
    public static NoteSheet FromRecording(IReadOnlyList<HeardNote> notes, string path, AudioTags tags)
    {
        var beat = BeatOf(notes);
        var parts = Parts(notes, beat);
        if (parts.Count == 0)
            parts.Add([]);
        double step = beat.Seconds / NoteSheet.StepsPerBeat;
        int end = Math.Max(1, parts.Max(p => p.Count == 0 ? 0 : p[^1].End));
        string title = string.IsNullOrWhiteSpace(tags.Title) ? Path.GetFileNameWithoutExtension(path) : tags.Title.Trim();
        return new NoteSheet
        {
            Title = title.Length == 0 ? "Untitled" : title,
            Author = tags.Artist?.Trim() ?? "",
            Released = tags.Year?.Trim() ?? "",
            Song = 1,
            Songs = 1,
            Grid = "",
            CallsPerSecond = 1000,
            CallsPerStep = step * 1000,
            // The app's pitches have middle C as 48; a recording's are MIDI's, with it as 60.
            Notes = [.. parts.Select(p => (IReadOnlyList<SheetNote>)p.Select(n => new SheetNote(n.Start, n.End - n.Start, n.Note.Pitch - 12)).ToList())],
            Rows = [.. parts.Select(p => (IReadOnlyList<SheetRow>)p.Select(n => new SheetRow(n.Start, (int)Math.Round(n.Note.Start * 1000), NoteTables.Name(n.Note.Pitch - 12), "", "")).ToList())],
            Names = [.. Enumerable.Range(1, parts.Count).Select(p => $"Part {p}")],
            Steps = (end + NoteSheet.StepsPerBar - 1) / NoteSheet.StepsPerBar * NoteSheet.StepsPerBar,
            Origin = "from the notes heard in the recording",
        };
    }
}
