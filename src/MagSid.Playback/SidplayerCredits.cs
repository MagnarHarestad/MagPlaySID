namespace MagSid.Playback;

/// <summary>One character on the C64's screen: its screen code (0-127 in the character set), its
/// colour, whether it is reversed, and whether the set is the one with small letters.</summary>
public readonly record struct ScreenCell(byte Code, byte Colour, bool Reverse, bool Lower);

/// <summary>
/// The credits a .mus carries - and its .str - as the C64 prints them: PETSCII on a screen 40
/// columns wide, with its colours, reverse, graphics and cursor moves, so the frames and pictures
/// people drew round their names come out as they drew them.
/// </summary>
public static class SidplayerCredits
{
    public const int Columns = 40;

    /// <summary>Sidplayer's words are five lines a file; a stereo tune has two files.</summary>
    private const int MostReturns = 5, MostRows = 12, MostBytes = 600;

    /// <summary>The text colour a line starts in until the words set one: light blue.</summary>
    private const byte UsualColour = 14;

    private static readonly byte[] ColourCodes = [0x90, 0x05, 0x1C, 0x9F, 0x9C, 0x1E, 0x1F, 0x9E, 0x81, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0x9B];

    /// <summary>The rows of <paramref name="music"/>'s words, each <see cref="Columns"/> cells with
    /// null where nothing is printed; empty rows at the start and end left out. None for music with
    /// no words, or what is not Sidplayer music.</summary>
    public static IReadOnlyList<ScreenCell?[]> Of(byte[] music)
    {
        var rows = new List<ScreenCell?[]>();
        foreach (var (from, _) in SidplayerMus.WordsAt(music))
            rows.AddRange(Print(music.AsSpan(from)));
        return rows;
    }

    /// <summary>One file's words printed, up to the 0 that ends them.</summary>
    public static IReadOnlyList<ScreenCell?[]> Print(ReadOnlySpan<byte> words)
    {
        var screen = new ScreenCell?[MostRows][];
        for (int r = 0; r < MostRows; r++)
            screen[r] = new ScreenCell?[Columns];
        int row = 0, column = 0, returns = 0;
        byte colour = UsualColour;
        bool reverse = false, lower = false;

        for (int i = 0; i < words.Length && i < MostBytes && words[i] != 0 && returns < MostReturns && row < MostRows; i++)
        {
            byte b = words[i];
            int code = ColourCodes.AsSpan().IndexOf(b);
            if (code >= 0)
                colour = (byte)code;
            else if (b is 0x0D or 0x8D)
                (row, column, reverse, returns) = (row + 1, 0, false, returns + 1);
            else if (b == 0x12)
                reverse = true;
            else if (b == 0x92)
                reverse = false;
            else if (b == 0x0E)
                lower = true;
            else if (b == 0x8E)
                lower = false;
            else if (b == 0x11)
                row++;
            else if (b == 0x91)
                row = Math.Max(0, row - 1);
            else if (b == 0x1D)
                column++;
            else if (b is 0x9D or 0x14)
            {
                if (--column < 0)
                    (row, column) = row > 0 ? (row - 1, Columns - 1) : (0, 0);
                if (b == 0x14)
                    screen[Math.Min(row, MostRows - 1)][column] = null;
            }
            else if (b == 0x13)
                (row, column) = (0, 0);
            else if (b == 0x93)
            {
                foreach (var line in screen)
                    Array.Clear(line);
                (row, column) = (0, 0);
            }
            else if (ScreenCode(b) is { } screenCode)
            {
                if (column >= Columns)
                    (row, column) = (row + 1, column - Columns);
                if (row < MostRows)
                    screen[row][column++] = new ScreenCell(screenCode, colour, reverse, lower);
            }
            if (column > Columns)
                (row, column) = (row + 1, column - Columns);
        }

        int first = Array.FindIndex(screen, Shows), last = Array.FindLastIndex(screen, Shows);
        return first < 0 ? [] : screen[first..(last + 1)];

        static bool Shows(ScreenCell?[] line) => line.Any(c => c is { } cell && (cell.Reverse || (cell.Code != 32 && cell.Code != 96)));
    }

    /// <summary>The screen code the KERNAL prints a PETSCII byte as; null for a control code.</summary>
    private static byte? ScreenCode(byte b) => b switch
    {
        < 0x20 => null,
        < 0x40 => b,
        < 0x60 => (byte)(b - 0x40),
        < 0x80 => (byte)(b - 0x20),
        < 0xA0 => null,
        < 0xC0 => (byte)(b - 0x40),
        0xFF => 94,
        _ => (byte)(b - 0x80),
    };
}
