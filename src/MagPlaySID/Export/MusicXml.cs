using System.Globalization;
using System.Text;
using System.Xml;

namespace MagPlaySid.Export;

/// <summary>
/// A <see cref="NoteSheet"/> as MusicXML 4.0, the score format notation programs - MuseScore,
/// Sibelius, Finale, Dorico - open and engrave themselves: a part for each voice, a bar of 4/4 for
/// every sixteen rows, its notes split at the bar lines and into the values a beat allows, tied
/// together, as the PDF has them. Each part takes the clef its range sits best in over the whole
/// tune - the PDF may change clef from line to line, MusicXML leaves the line breaks to the program.
/// </summary>
internal static class MusicXml
{
    /// <summary>Divisions of a quarter note: a row, a sixteenth, is one.</summary>
    private const int Divisions = NoteSheet.StepsPerBeat;

    public static void Write(NoteSheet sheet, Stream stream, string product)
    {
        var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
        using var xml = XmlWriter.Create(stream, settings);
        xml.WriteStartDocument(standalone: false);
        xml.WriteDocType("score-partwise", "-//Recordare//DTD MusicXML 4.0 Partwise//EN", "http://www.musicxml.org/dtds/partwise.dtd", null);
        xml.WriteStartElement("score-partwise");
        xml.WriteAttributeString("version", "4.0");

        xml.WriteStartElement("work");
        xml.WriteElementString("work-title", sheet.Songs > 1 ? $"{sheet.Title} (song {sheet.Song})" : sheet.Title);
        xml.WriteEndElement();
        xml.WriteStartElement("identification");
        if (sheet.Author.Length > 0)
        {
            xml.WriteStartElement("creator");
            xml.WriteAttributeString("type", "composer");
            xml.WriteString(sheet.Author);
            xml.WriteEndElement();
        }
        if (sheet.Released.Length > 0)
            xml.WriteElementString("rights", sheet.Released);
        xml.WriteStartElement("encoding");
        xml.WriteElementString("software", product);
        xml.WriteElementString("encoding-date", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        xml.WriteEndElement();
        xml.WriteStartElement("miscellaneous");
        xml.WriteStartElement("miscellaneous-field");
        xml.WriteAttributeString("name", "description");
        xml.WriteString($"Transcribed by {product} {sheet.Origin}");
        xml.WriteEndElement();
        xml.WriteEndElement();
        xml.WriteEndElement();

        xml.WriteStartElement("part-list");
        for (int voice = 0; voice < sheet.Voices; voice++)
        {
            xml.WriteStartElement("score-part");
            xml.WriteAttributeString("id", PartId(voice));
            xml.WriteElementString("part-name", sheet.VoiceName(voice));
            xml.WriteEndElement();
        }
        xml.WriteEndElement();

        for (int voice = 0; voice < sheet.Voices; voice++)
            WritePart(xml, sheet, voice);

        xml.WriteEndElement();
        xml.WriteEndDocument();
    }

    private static string PartId(int voice) => $"P{voice + 1}";

    private static void WritePart(XmlWriter xml, NoteSheet sheet, int voice)
    {
        var pieces = SheetMusic.PiecesOf(sheet.Notes[voice], sheet.Steps);
        var clef = SheetMusic.ClefOf(sheet.Notes[voice]);
        xml.WriteStartElement("part");
        xml.WriteAttributeString("id", PartId(voice));
        int bar = -1;
        // Sharps and naturals hold for the bar, as the PDF has them: each line or space's last.
        var accidentals = new Dictionary<int, bool>();
        foreach (var piece in pieces)
        {
            int pieceBar = piece.At / NoteSheet.StepsPerBar;
            if (pieceBar != bar)
            {
                if (bar >= 0)
                    xml.WriteEndElement();
                bar = pieceBar;
                accidentals.Clear();
                xml.WriteStartElement("measure");
                xml.WriteAttributeString("number", (bar + 1).ToString(CultureInfo.InvariantCulture));
                if (bar == 0)
                    WriteAttributes(xml, clef, voice == 0 ? sheet.BeatsPerMinute : null);
            }
            WritePiece(xml, piece, accidentals);
        }
        if (bar >= 0)
            xml.WriteEndElement();
        xml.WriteEndElement();
    }

    private static void WriteAttributes(XmlWriter xml, SheetMusic.Clef clef, double? beatsPerMinute)
    {
        xml.WriteStartElement("attributes");
        xml.WriteElementString("divisions", Divisions.ToString(CultureInfo.InvariantCulture));
        xml.WriteStartElement("key");
        xml.WriteElementString("fifths", "0");
        xml.WriteEndElement();
        xml.WriteStartElement("time");
        xml.WriteElementString("beats", "4");
        xml.WriteElementString("beat-type", "4");
        xml.WriteEndElement();
        xml.WriteStartElement("clef");
        xml.WriteElementString("sign", clef.Treble ? "G" : "F");
        xml.WriteElementString("line", clef.Treble ? "2" : "4");
        if (clef.Shift != 0)
            xml.WriteElementString("clef-octave-change", (clef.Shift / 12).ToString(CultureInfo.InvariantCulture));
        xml.WriteEndElement();
        xml.WriteEndElement();

        if (beatsPerMinute is not { } tempo)
            return;
        string perMinute = Math.Round(tempo, 1).ToString("0.#", CultureInfo.InvariantCulture);
        xml.WriteStartElement("direction");
        xml.WriteAttributeString("placement", "above");
        xml.WriteStartElement("direction-type");
        xml.WriteStartElement("metronome");
        xml.WriteElementString("beat-unit", "quarter");
        xml.WriteElementString("per-minute", perMinute);
        xml.WriteEndElement();
        xml.WriteEndElement();
        xml.WriteStartElement("sound");
        xml.WriteAttributeString("tempo", perMinute);
        xml.WriteEndElement();
        xml.WriteEndElement();
    }

    /// <summary>A value's name and dots, by its length in sixteenths.</summary>
    private static (string Type, int Dots) Value(int steps) => steps switch
    {
        16 => ("whole", 0),
        12 => ("half", 1),
        8 => ("half", 0),
        6 => ("quarter", 1),
        4 => ("quarter", 0),
        3 => ("eighth", 1),
        2 => ("eighth", 0),
        _ => ("16th", 0),
    };

    private static void WritePiece(XmlWriter xml, SheetMusic.Piece piece, Dictionary<int, bool> accidentals)
    {
        xml.WriteStartElement("note");
        string? accidental = null;
        if (piece.Pitch is { } pitch)
        {
            // The app's pitches count from C-0 with middle C, C4, as 48: a sharp for each black key.
            int p = Math.Clamp(pitch, 0, 119);
            var (step, alter) = (p % 12) switch
            {
                0 => ("C", 0), 1 => ("C", 1), 2 => ("D", 0), 3 => ("D", 1), 4 => ("E", 0), 5 => ("F", 0),
                6 => ("F", 1), 7 => ("G", 0), 8 => ("G", 1), 9 => ("A", 0), 10 => ("A", 1), _ => ("B", 0),
            };
            xml.WriteStartElement("pitch");
            xml.WriteElementString("step", step);
            if (alter != 0)
                xml.WriteElementString("alter", "1");
            xml.WriteElementString("octave", (p / 12).ToString(CultureInfo.InvariantCulture));
            xml.WriteEndElement();

            // Shown where the bar has not had it on this line or space - a tied note carries its own on.
            int diatonic = (p / 12 * 7) + "CDEFGAB".IndexOf(step[0]);
            bool sharp = alter != 0;
            bool shown = accidentals.TryGetValue(diatonic, out bool before) ? before != sharp : sharp;
            if (shown && !piece.TiedFromBefore)
                accidental = sharp ? "sharp" : "natural";
            accidentals[diatonic] = sharp;
        }
        else
        {
            xml.WriteStartElement("rest");
            if (piece.Steps == NoteSheet.StepsPerBar)
                xml.WriteAttributeString("measure", "yes");
            xml.WriteEndElement();
        }
        xml.WriteElementString("duration", piece.Steps.ToString(CultureInfo.InvariantCulture));
        if (piece.TiedFromBefore)
            Tie(xml, "tie", "stop");
        if (piece.TiedOn)
            Tie(xml, "tie", "start");
        xml.WriteElementString("voice", "1");
        if (piece.Pitch is not null || piece.Steps != NoteSheet.StepsPerBar)
        {
            var (type, dots) = Value(piece.Steps);
            xml.WriteElementString("type", type);
            for (int d = 0; d < dots; d++)
                xml.WriteElementString("dot", "");
        }
        if (accidental is not null)
            xml.WriteElementString("accidental", accidental);
        if (piece.TiedFromBefore || piece.TiedOn)
        {
            xml.WriteStartElement("notations");
            if (piece.TiedFromBefore)
                Tie(xml, "tied", "stop");
            if (piece.TiedOn)
                Tie(xml, "tied", "start");
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
    }

    private static void Tie(XmlWriter xml, string element, string type)
    {
        xml.WriteStartElement(element);
        xml.WriteAttributeString("type", type);
        xml.WriteEndElement();
    }
}
