namespace MagPlaySid.Player;

/// <summary>
/// The C64's characters, 8 by 8, drawn for MagPlaySID - no Commodore ROM comes with it: letters
/// and signs from a 5 by 7 font, the graphics from the shapes they are - bars, lines, blocks,
/// corners and the card suits. By screen code, 0-127.
/// </summary>
internal static class C64Glyphs
{
    /// <summary>The glyph's eight rows, the leftmost pixel in a row's high bit.</summary>
    public static byte[] Rows(int code, bool lower)
    {
        var rows = new byte[8];
        char? letter = Letter(code, lower);
        if (letter is { } c)
        {
            if (Font.TryGetValue(c, out var five))
                for (int y = 0; y < five.Length; y++)
                    // Two pixels to a stroke, as the C64's own letters have.
                    rows[y] = (byte)((five[y] << 2) | (five[y] << 1));
            return rows;
        }
        if (Pictures.TryGetValue(code, out var picture))
            return picture;
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                if (Graphic(code, x, y))
                    rows[y] |= (byte)(0x80 >> x);
        return rows;
    }

    private static char? Letter(int code, bool lower) => code switch
    {
        0 => '@',
        >= 1 and <= 26 => (char)((lower ? 'a' : 'A') + code - 1),
        27 => '[',
        28 => '£',
        29 => ']',
        30 => '↑',
        31 => '←',
        < 64 => (char)code,
        >= 65 and <= 90 when lower => (char)('A' + code - 65),
        _ => null,
    };

    private static bool Graphic(int code, int x, int y)
    {
        bool Across(int top) => y == top || y == top + 1;
        bool Down(int left) => x == left || x == left + 1;
        bool middleX = x is 3 or 4, middleY = y is 3 or 4;
        bool checker = ((x / 2) + (y / 2)) % 2 == 0;
        return code switch
        {
            64 or 67 => middleY,
            66 or 93 => middleX,
            68 => Across(2),
            69 => Across(1),
            70 => Across(4),
            71 => Down(2),
            72 => Down(4),
            73 => (middleY && x <= 2) || (middleX && y >= 5) || (x is 2 or 3 && y == 4) || (x == 3 && y == 5) || (x == 4 && y == 4),
            74 => (middleX && y <= 2) || (middleY && x >= 5) || (x is 4 or 5 && y == 4) || (x == 4 && y == 3) || (x == 3 && y == 3),
            75 => (middleX && y <= 2) || (middleY && x <= 2) || (x is 2 or 3 && y == 3) || (x == 3 && y == 4) || (x == 4 && y == 3),
            76 => x <= 1 || y >= 6,
            77 => x == y || x == y + 1,
            78 => x + y == 7 || x + y == 8,
            79 => x <= 1 || y <= 1,
            80 => x >= 6 || y <= 1,
            82 => Across(5),
            84 => Down(1),
            85 => (middleY && x >= 5) || (middleX && y >= 5) || (x is 4 or 5 && y == 4) || (x == 4 && y == 5) || (x == 3 && y == 4),
            86 => Math.Abs(x - y) == 0 || x + y == 7 || x == y + 1 || x + y == 8,
            89 => Down(5),
            91 => middleX || middleY,
            92 => x < 4 && checker,
            95 => x >= y,
            97 => x < 4,
            98 => y >= 4,
            99 => y == 0,
            100 => y == 7,
            101 => x <= 1,
            102 => checker,
            103 => x >= 6,
            104 => y >= 4 && checker,
            105 => x + y <= 7,
            106 => x >= 6,
            107 => middleX || (middleY && x >= 3),
            108 => x >= 4 && y >= 4,
            109 => (middleX && y <= 4) || (middleY && x >= 3),
            110 => (middleY && x <= 4) || (middleX && y >= 3),
            111 => y >= 6,
            112 => (middleY && x >= 3) || (middleX && y >= 3),
            113 => middleY || (middleX && y <= 4),
            114 => middleY || (middleX && y >= 3),
            115 => middleX || (middleY && x <= 4),
            116 => x <= 1,
            117 => x <= 2,
            118 => x >= 5,
            119 => y <= 1,
            120 => y <= 2,
            121 => y >= 5,
            122 => x >= 6 || y >= 6,
            123 => x < 4 && y >= 4,
            124 => x >= 4 && y < 4,
            125 => (middleX && y <= 4) || (middleY && x <= 4),
            126 => x < 4 && y < 4,
            127 => (x < 4) == (y < 4),
            _ => false,
        };
    }

    /// <summary>The graphics that are pictures: the suits, the disc and the ring, and pi.</summary>
    private static readonly Dictionary<int, byte[]> Pictures = new()
    {
        [65] = [0x10, 0x38, 0x7C, 0xFE, 0xFE, 0x54, 0x10, 0x38],
        [81] = [0x00, 0x3C, 0x7E, 0x7E, 0x7E, 0x7E, 0x3C, 0x00],
        [83] = [0x00, 0x6C, 0xFE, 0xFE, 0x7C, 0x38, 0x10, 0x00],
        [87] = [0x00, 0x3C, 0x66, 0x42, 0x42, 0x66, 0x3C, 0x00],
        [88] = [0x10, 0x38, 0x10, 0x6C, 0xFE, 0x6C, 0x10, 0x38],
        [90] = [0x10, 0x38, 0x7C, 0xFE, 0x7C, 0x38, 0x10, 0x00],
        [94] = [0x00, 0x02, 0x7C, 0xA8, 0x28, 0x28, 0x4C, 0x00],
    };

    /// <summary>Five pixels wide, the leftmost in bit 4; seven rows.</summary>
    private static readonly Dictionary<char, byte[]> Font = Glyphs(
        "!04 04 04 04 04 00 04;\"0A 0A 0A 00 00 00 00;#0A 0A 1F 0A 1F 0A 0A;$04 0F 14 0E 05 1E 04;%18 19 02 04 08 13 03;" +
        "&0C 12 14 08 15 12 0D;'04 04 08 00 00 00 00;(02 04 08 08 08 04 02;)08 04 02 02 02 04 08;*00 04 15 0E 15 04 00;" +
        "+00 04 04 1F 04 04 00;,00 00 00 00 0C 04 08;-00 00 00 1F 00 00 00;.00 00 00 00 00 0C 0C;/00 01 02 04 08 10 00;" +
        "00E 11 13 15 19 11 0E;104 0C 04 04 04 04 0E;20E 11 01 02 04 08 1F;31F 02 04 02 01 11 0E;402 06 0A 12 1F 02 02;" +
        "51F 10 1E 01 01 11 0E;606 08 10 1E 11 11 0E;71F 01 02 04 08 08 08;80E 11 11 0E 11 11 0E;90E 11 11 0F 01 02 0C;" +
        ":00 0C 0C 00 0C 0C 00;;00 0C 0C 00 0C 04 08;<02 04 08 10 08 04 02;=00 00 1F 00 1F 00 00;>08 04 02 01 02 04 08;" +
        "?0E 11 01 02 04 00 04;@0E 11 17 15 17 10 0E;[0E 08 08 08 08 08 0E;]0E 02 02 02 02 02 0E;£06 09 08 1C 08 08 1F;" +
        "↑04 0E 15 04 04 04 04;←00 04 08 1F 08 04 00;" +
        "A0E 11 11 1F 11 11 11;B1E 11 11 1E 11 11 1E;C0E 11 10 10 10 11 0E;D1C 12 11 11 11 12 1C;E1F 10 10 1E 10 10 1F;" +
        "F1F 10 10 1E 10 10 10;G0E 11 10 17 11 11 0F;H11 11 11 1F 11 11 11;I0E 04 04 04 04 04 0E;J07 02 02 02 02 12 0C;" +
        "K11 12 14 18 14 12 11;L10 10 10 10 10 10 1F;M11 1B 15 15 11 11 11;N11 11 19 15 13 11 11;O0E 11 11 11 11 11 0E;" +
        "P1E 11 11 1E 10 10 10;Q0E 11 11 11 15 12 0D;R1E 11 11 1E 14 12 11;S0F 10 10 0E 01 01 1E;T1F 04 04 04 04 04 04;" +
        "U11 11 11 11 11 11 0E;V11 11 11 11 11 0A 04;W11 11 11 15 15 15 0A;X11 11 0A 04 0A 11 11;Y11 11 11 0A 04 04 04;" +
        "Z1F 01 02 04 08 10 1F;" +
        "a00 00 0E 01 0F 11 0F;b10 10 16 19 11 11 1E;c00 00 0E 10 10 11 0E;d01 01 0D 13 11 11 0F;e00 00 0E 11 1F 10 0E;" +
        "f06 09 08 1C 08 08 08;g00 0F 11 11 0F 01 0E;h10 10 16 19 11 11 11;i04 00 0C 04 04 04 0E;j02 00 06 02 02 12 0C;" +
        "k10 10 12 14 18 14 12;l0C 04 04 04 04 04 0E;m00 00 1A 15 15 11 11;n00 00 16 19 11 11 11;o00 00 0E 11 11 11 0E;" +
        "p00 00 1E 11 1E 10 10;q00 00 0D 13 0F 01 01;r00 00 16 19 10 10 10;s00 00 0E 10 0E 01 1E;t08 08 1C 08 08 09 06;" +
        "u00 00 11 11 11 13 0D;v00 00 11 11 11 0A 04;w00 00 11 11 15 15 0A;x00 00 11 0A 04 0A 11;y00 00 11 11 0F 01 0E;" +
        "z00 00 1F 02 04 08 1F");

    private static Dictionary<char, byte[]> Glyphs(string table)
    {
        // Each: the character, then its seven rows in hex, a space between; a ; before the next.
        var font = new Dictionary<char, byte[]>();
        for (int at = 0; at + 21 <= table.Length; at += 22)
            font[table[at]] = table.Substring(at + 1, 20).Split(' ').Select(h => Convert.ToByte(h, 16)).ToArray();
        return font;
    }
}
