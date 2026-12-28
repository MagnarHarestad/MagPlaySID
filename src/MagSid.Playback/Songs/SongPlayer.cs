using System.Runtime.InteropServices;

namespace MagSid.Playback;

/// <summary>
/// Plays a song that its editor saved without a player: only the song's data lies in the C64's memory,
/// and what a player would have done with it each call is done here instead.
///
/// The C64 still plays the tune as it plays any other. In four pages beside the song lies a small routine
/// with an init and a play address, and each time the 6510 comes to <see cref="Trap"/> in it,
/// <see cref="Call"/> works the call out: its SID writes, in the player's order, are put in a list, and
/// the routine writes them to the chip. What the player remembers from one call to the next is in those
/// pages too, and nothing of it here - so that a place in the tune that is kept, gone back to or compared
/// with another, for a jump or to find where the song comes round, is the C64's memory alone, and one
/// player serves any number of C64s.
/// </summary>
/// <param name="place">Where the four pages are.</param>
/// <param name="callsPerFrame">How many times a frame play is called; more than once, on CIA 1's timer.</param>
public abstract class SongPlayer(int place, int callsPerFrame = 1)
{
    /// <summary>The bytes from its place on that are the player's: a page for the routine, one for the
    /// call's SID writes, and two for what it remembers.</summary>
    public const int Length = 0x400;

    private const int PlayAt = 0x03, TrapAt = 0x1C, SongAt = 0x30, StartsAt = 0x31, WrittenAt = 0x32;
    private const int ListAt = 0x100, MemoryAt = 0x200, MemoryLength = Length - MemoryAt;

    /// <summary>PAL's cycles a frame, which the calls of a song called several times share.</summary>
    private const int CyclesPerFrame = 63 * 312;

    /// <summary>A register no write is to: the end of the list.</summary>
    private const byte End = 0xFF;

    public int CallsPerFrame { get; } = callsPerFrame;

    public int InitAddress => place;

    public int PlayAddress => place + PlayAt;

    /// <summary>The address <see cref="Call"/> is to be called at, each time the 6510 is about to run it.</summary>
    public int Trap => place + TrapAt;

    /// <summary>What the four pages hold before the song starts.</summary>
    public byte[] Pages()
    {
        byte page = (byte)(place >> 8), list = (byte)(page + 1);
        int timer = (CyclesPerFrame / CallsPerFrame) - 1;
        byte[] routine =
        [
            0x4C, 0x06, page,                   // init:  jmp start
            0x4C, 0x17, page,                   // play:  jmp again
            0x8D, SongAt, page,                 // start: sta song
            0xA9, (byte)(timer >> 8),           //        CIA 1's timer - which a song played once a
            0x8D, 0x05, 0xDC,                   //        frame leaves alone, its interrupt being off
            0xA9, (byte)timer,
            0x8D, 0x04, 0xDC,
            0xA9, 0x01,                         //        lda #1
            0xD0, 0x02,                         //        bne call
            0xA9, 0x00,                         // again: lda #0
            0x8D, StartsAt, page,               // call:  sta starts
            0xA2, 0x00,                         // trap:  ldx #0
            0xBC, 0x00, list,                   // next:  ldy list,x
            0x30, 0x0A,                         //        bmi done
            0xBD, 0x01, list,                   //        lda list+1,x
            0x99, 0x00, 0xD4,                   //        sta $d400,y
            0xE8, 0xE8,                         //        inx / inx
            0xD0, 0xF1,                         //        bne next
            0x60,                               // done:  rts
        ];
        var pages = new byte[Length];
        routine.CopyTo(pages, 0);
        pages[ListAt] = End;
        return pages;
    }

    /// <summary>The 6510 is at <see cref="Trap"/>, come from init or from play: the call worked out in
    /// <paramref name="ram"/>, the C64's memory.</summary>
    public void Call(byte[] ram)
    {
        ram[place + WrittenAt] = 0;
        ram[place + ListAt] = End;
        if (ram[place + StartsAt] != 0)
        {
            Array.Clear(ram, place + MemoryAt, MemoryLength);
            Start(ram, ram[place + SongAt]);
        }
        else
        {
            Play(ram);
        }
    }

    /// <summary>Sets <paramref name="song"/>, counted from 0, up from its beginning; what is remembered is all 0.</summary>
    protected abstract void Start(byte[] ram, int song);

    /// <summary>One call of the player.</summary>
    protected abstract void Play(byte[] ram);

    /// <summary>What the player remembers of itself, in the C64's memory: <typeparamref name="T"/>'s fields,
    /// as they lie one after the other, from <paramref name="from"/> bytes on.</summary>
    protected Span<T> Memory<T>(byte[] ram, int from, int count) where T : unmanaged =>
        MemoryMarshal.Cast<byte, T>(ram.AsSpan(place + MemoryAt, MemoryLength)[from..])[..count];

    /// <summary>What is at an address of the song's. In a damaged file that can be past the memory's end, where
    /// it begins again, as it does for the 6510.</summary>
    protected static byte At(byte[] ram, int address) => ram[(ushort)address];

    /// <summary>A write to the SID, after those before it in the call.</summary>
    protected void Write(byte[] ram, int register, int value)
    {
        int written = ram[place + WrittenAt];
        if (written > 0xFC)
            throw new InvalidOperationException("The call writes more than its list holds.");
        int at = place + ListAt + written;
        ram[at] = (byte)register;
        ram[at + 1] = (byte)value;
        ram[at + 2] = End;
        ram[place + WrittenAt] = (byte)(written + 2);
    }
}
