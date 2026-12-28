using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MagSid.Playback;

/// <summary>
/// Plays a <see cref="SidSysSong"/> as SIDSys 18.4's player does, or 18.6's.
///
/// Each voice has a track of sequences, and a sequence is a stream of bytes: a sound, a note, how it
/// follows the one before, a glide, a length, each only where it changes. A voice takes what is next of its
/// sequence a frame before the note is to be heard, and strikes it in the next; until then its sound plays
/// on: programs of pulse widths, waveforms and notes, a glide or a vibrato, and the first voice's filter.
///
/// The two read the same song in the same way but for what a glide's speed and a vibrato's depth mean,
/// when in a beat it is that a voice takes a note, and how the note before it is let go.
/// </summary>
internal sealed class SidSysOlderPlayer(int place, SidSysSong song) : SongPlayer(place)
{
    private const int Voices = 3, NoteCount = 96;

    /// <summary>The sounds' columns.</summary>
    internal enum Sound
    {
        Waveform, WaveProgram, NoteProgram, AttackDecay, SustainRelease, Delays, Vibrato, PulseProgram, FilterAndGate,
    }

    /// <summary>What a voice's part of a call leaves for the filter, which follows the first voice.</summary>
    private enum Filter { GoesOn, Waits, Started }

    // A track's bytes, but for the sequences' numbers, below $80, and a transpose, from $80.
    private const byte TrackRepeats = 0xC0, TrackTempo = 0xE0, TrackRelease = 0xF0, TrackSounds = 0xFB, TrackFade = 0xFC,
        TrackRest = 0xFD, TrackStop = 0xFE, TrackLoop = 0xFF;

    // A sequence's, but for the notes, below $5F.
    private const byte LetsGo = 0x5F, GateOffNow = 0x60, GlideTo = 0x61, Follows = 0x62, SetsNotes = 0x63, Joins = 0x64, OnlyWaves = 0x65,
        SequenceEnd = 0x6F, FirstLength = 0x70, FirstSound = 0xB0;

    // A program's.
    private const byte SetsPulse = 0xFD, ProgramEnd = 0xFE, ProgramJump = 0xFF, FilterJump = 0x6E, FilterEnd = 0x6F;

    /// <summary>A waveform with nothing on but its test bit, which stops a voice.</summary>
    private const byte Silent = 0x08;

    private const byte GateOff = 0xFE, GateOn = 0xFF;

    /// <summary>The opcode of an increment, which the player puts in its own code for a fade upwards.</summary>
    private const byte Upwards = 0xC8;

    /// <summary>A sound's gate time that lets it go at once, for 18.6.</summary>
    private const byte AtOnce = 0x0E;

    /// <summary>The SID's frequencies from C-0 up. The player has them for an NTSC C64, as many did.</summary>
    private static readonly ushort[] Frequencies =
        [.. Enumerable.Range(0, NoteCount).Select(note => (ushort)(440.0 * Math.Pow(2, (note - 57) / 12.0) * 0x1000000 / 1022729))];

    private bool Later => song.Version == SidSysVersion.V18_6;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Voice
    {
        // Its place in the song.
        public ushort Track;
        public byte TrackAt, At, Transpose, SoundTranspose, Release;
        public sbyte Repeats;
        /// <summary>The beats its notes last, and those left of this one.</summary>
        public byte Length;
        public sbyte Left;

        /// <summary>What the note to strike was given as: a note, or one of the bytes that stand for none.</summary>
        public byte Given;
        public byte Sound, Note;
        public ushort Frequency;
        /// <summary>The frames since the note began, up to 255.</summary>
        public byte Age;

        public byte Waveform, Gate;
        /// <summary>The notes are joined to one another; this one is to the one before; only its waveforms
        /// start afresh, not the pulse and the filter.</summary>
        public bool Joined, Follows, OnlyWaves;

        public byte WaveProgram, WaveAt, NoteProgram, NoteAt, NoteWait;
        public byte PulseProgram, PulseAt, PulseFrame;
        public bool PulseFalls;
        public ushort Pulse;

        public byte Glide, Target;
        /// <summary>The vibrato's step is worked out, as 18.6 does when it is to begin.</summary>
        public bool VibratoSet;
        public byte VibratoAt;
        public ushort VibratoStep;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Common
    {
        public bool Stopped;
        /// <summary>The frames left of the beat, how many there are in one, less one, and at which of them a
        /// sound of 18.4's is let go.</summary>
        public sbyte Beat, Tempo, GateBeat;
        /// <summary>One frame of so many, and one more, is left out of the beats; and those left until then.</summary>
        public byte Skips, SkipWait;
        public byte FirstVoice;
        public byte Volume, Fade;
        public bool FadesUp;
        public sbyte FadeWait;
        public byte FilterMode, FilterVoices, Resonance, Cutoff, FilterProgram, FilterAt, FilterFrame;
    }

    private Span<Voice> VoicesIn(byte[] ram) => Memory<Voice>(ram, 0, Voices);

    private ref Common CommonIn(byte[] ram) => ref Memory<Common>(ram, Unsafe.SizeOf<Voice>() * Voices, 1)[0];

    private byte Of(byte[] ram, Sound column, byte sound) => At(ram, song.Sounds + ((int)column * song.SoundCount) + sound);

    /// <summary>A note's frequency. For one past the last, which the SID cannot reach, the player took what
    /// followed its table, and so the song has always sounded: the first numbers it has for its voices. The
    /// notes past those are played in the highest octave there is.</summary>
    private ushort Frequency(byte[] ram, byte note)
    {
        const int numbers = 7, lastOfThem = NoteCount + (numbers * Voices / 2);
        if (note < NoteCount)
            return Frequencies[note];
        if (note > lastOfThem)
            return Frequencies[NoteCount - 12 + (note % 12)];
        int at = (note - NoteCount) * 2;
        return (ushort)((Number(at) << 8) | Number(at + 1));

        byte Number(int at)
        {
            if (at-- == 0)
                return (byte)CommonIn(ram).FadeWait;
            int voice = at / numbers, bit = 1 << voice;
            ref var v = ref VoicesIn(ram)[voice];
            return (at % numbers) switch
            {
                0 => EntryOf(v.WaveProgram),
                1 => (byte)bit,
                2 => (byte)(0x0F ^ bit),
                // The voice after it, by its place in the SID.
                3 => (byte)(voice == 0 ? 0xF0 : (voice - 1) * 7),
                4 => EntryOf(v.PulseProgram),
                5 => v.SoundTranspose,
                _ => (byte)v.Repeats,
            };
        }

        static byte EntryOf(byte program) => (byte)((program - 1) * 2);
    }

    private const int None = -1;

    private static byte Transposed(byte note, byte by) => (byte)((note + by) & 0x7F);

    /// <summary>The program of a number, counted from 1, by a table of where they are; <see cref="None"/>
    /// when it is of none. One past the table's end is wherever what follows the table says.</summary>
    private static int Program(byte[] ram, int table, byte number)
    {
        const byte last = 0x40;
        int entry = table + ((number - 1) * 2);
        return number is 0 or > last ? None : At(ram, entry) | (At(ram, entry + 1) << 8);
    }

    /// <summary>On to the entry a program is at, past its jumps; false at its end.</summary>
    private bool Entry(byte[] ram, int program, ref byte at)
    {
        // A jump to itself would go round for good.
        for (int steps = 0; At(ram, program + at) == ProgramJump && steps < 0x100; steps++)
        {
            at = At(ram, program + (byte)(at + 1));
            // 18.6 takes what it comes to as it is, be it a jump or an end.
            if (Later)
                return true;
        }
        return At(ram, program + at) < ProgramEnd;
    }

    protected override void Start(byte[] ram, int number)
    {
        int at = song.Songs + (Math.Min(number, song.LastSong) * SidSysSong.SongLength);
        byte tempo = At(ram, at + 6);
        ref var common = ref CommonIn(ram);
        common = new Common
        {
            Tempo = (sbyte)(tempo & 0x0F),
            GateBeat = (sbyte)((tempo & 0x0F) - 1),
            Beat = Later ? (sbyte)0 : (sbyte)1,
            Skips = (byte)(tempo >> 4),
            // The last voice of those the song has, by its place in the SID.
            FirstVoice = (byte)Math.Min(At(ram, at + 7) / 7, Voices - 1),
            Volume = 0x0F,
        };
        var voices = VoicesIn(ram);
        for (int x = 0; x < Voices; x++)
            voices[x] = new Voice { Track = (ushort)(At(ram, at + x) | (At(ram, at + Voices + x) << 8)), NoteAt = ProgramEnd };
        Write(ram, 0x17, 0);
        for (int x = common.FirstVoice; Later && x >= 0; x--)
            Write(ram, (x * 7) + 6, 0xFF);
        Silence(ram);
    }

    private void Silence(byte[] ram)
    {
        for (int x = 0; x < Voices; x++)
            Write(ram, (x * 7) + 4, Silent);
    }

    protected override void Play(byte[] ram)
    {
        ref var common = ref CommonIn(ram);
        var voices = VoicesIn(ram);
        if (common.Stopped)
        {
            Silence(ram);
            return;
        }
        Write(ram, 0x18, common.Volume | common.FilterMode);
        FadeStep(ref common);
        if (common.Stopped)
        {
            Silence(ram);
            return;
        }
        CountBeat(ref common, voices);

        // The last voice first.
        for (int x = common.FirstVoice; x >= 0; x--)
        {
            var filter = Later ? PlayLater(ram, ref voices[x], x, ref common) : PlayEarlier(ram, ref voices[x], x, ref common);
            if (common.Stopped)
            {
                Silence(ram);
                return;
            }
            if (x > 0)
                continue;
            if (filter == Filter.GoesOn)
                FilterStep(ram, ref common);
            else if (filter == Filter.Waits && common.FilterVoices != 0)
                Write(ram, 0x17, common.Resonance | common.FilterVoices);
        }
    }

    /// <summary>The volume a step up or down every so many frames, until it is full or silent - and then, for
    /// a fade that says so, the song's end.</summary>
    private static void FadeStep(ref Common common)
    {
        if (common.Fade == 0)
            return;
        byte volume = (byte)(common.Volume + (common.FadesUp ? 1 : -1));
        if (volume > 0x0F)
        {
            common.Stopped = common.Fade >= 0x80;
            common.Fade = 0;
        }
        else if (--common.FadeWait < 0)
        {
            common.FadeWait = (sbyte)(common.Fade & 0x7F);
            common.Volume = volume;
        }
    }

    private static void CountBeat(ref Common common, Span<Voice> voices)
    {
        if (common.SkipWait == 0)
        {
            common.SkipWait = common.Skips;
            if (common.Skips != 0)
                return;
        }
        else
        {
            common.SkipWait--;
        }
        if (--common.Beat >= 0)
            return;
        common.Beat = common.Tempo;
        foreach (ref var voice in voices)
            voice.Left--;
    }

    // ------------------------------------------------------------------ 18.4

    private Filter PlayEarlier(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        bool skips = common.Skips != 0;
        if (skips && common.SkipWait == 0)
            return GoOnEarlier(ram, ref v, voice, ref common);
        // A frame before it takes the next note, a sound that asks for it is let go hard.
        bool ends = v.Left < 0 ? common.Beat == 2 : v.Left == 0 && skips && common.Beat == 0;
        if (ends && Of(ram, Sound.Vibrato, v.Sound) >= 0x80)
        {
            int sustain = Of(ram, Sound.SustainRelease, v.Sound) & 0xF0;
            Write(ram, (voice * 7) + 5, sustain);
            Write(ram, (voice * 7) + 6, sustain | v.Release);
        }
        if (v.Left < 0 && common.Beat == 1)
        {
            if (NextSequence(ram, ref v, voice, ref common, out int sequence))
            {
                NextNoteEarlier(ram, ref v, voice, ref common, sequence);
                return Filter.Waits;
            }
            // A rest in the track, or the song's end.
            return common.Stopped ? Filter.Waits : FollowEarlier(ram, ref v, voice, ref common);
        }
        if (v.Left < 0 && common.Beat <= 0)
        {
            v.Left = (sbyte)v.Length;
            if (v.Glide != 0 || v.Given is not (GateOffNow or LetsGo))
                return StrikeEarlier(ram, ref v, voice, ref common);
            if (v.Given == GateOffNow)
                return Filter.Waits;
        }
        return GoOnEarlier(ram, ref v, voice, ref common);
    }

    private void NextNoteEarlier(byte[] ram, ref Voice v, int voice, ref Common common, int sequence)
    {
        byte Here(ref Voice at) => At(ram, sequence + at.At);
        int sid = voice * 7;
        v.Glide = 0;
        v.OnlyWaves = false;
        NextSound(ram, ref v, sequence);

        byte first = v.Given = Here(ref v);
        if (first == GateOffNow)
        {
            v.Gate = 0;
            Write(ram, sid + 6, 0);
            Write(ram, sid + 5, 0);
            if (Of(ram, Sound.FilterAndGate, v.Sound) < 0x10)
                common.FilterVoices &= (byte)~(1 << voice);
            v.At++;
        }
        else if (first < LetsGo)
        {
            v.Note = Transposed(first, v.Transpose);
            if (!v.Joined)
                v.Gate = GateOff;
            v.At++;
        }
        byte how = first == GateOffNow ? (byte)0 : Here(ref v);
        // Right after a note, one that lets go is the next.
        if (how is Follows or Joins || first == LetsGo)
        {
            v.Joined = how == Joins && !v.Joined;
            v.Gate = how == Follows || v.Joined ? GateOn : GateOff;
            Write(ram, sid + 5, Of(ram, Sound.AttackDecay, v.Sound));
            Write(ram, sid + 6, Of(ram, Sound.SustainRelease, v.Sound));
            v.At++;
        }
        else if (how == OnlyWaves)
        {
            v.Joined = false;
            v.OnlyWaves = true;
            v.At++;
        }
        if (first != GateOffNow)
            NextGlide(ram, ref v, sequence);
        if (Here(ref v) is >= FirstLength and < FirstSound)
        {
            v.Length = (byte)(Here(ref v) - FirstLength);
            v.At++;
        }
        EndSequence(ref v, Here(ref v) == SequenceEnd);
        Write(ram, sid + 4, v.Waveform & v.Gate);
    }

    private Filter StrikeEarlier(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        int sid = voice * 7;
        v.Frequency = Frequency(ram, v.Note);
        Write(ram, sid, (byte)v.Frequency);
        Write(ram, sid + 1, v.Frequency >> 8);
        byte vibrato = Of(ram, Sound.Vibrato, v.Sound);
        if ((vibrato & 0x0F) != 0)
        {
            v.VibratoAt = HalfOf(vibrato);
            // From a semitone's distance down to a sixteenth of it.
            v.VibratoStep = (ushort)((v.Frequency - (v.Note == 0 ? 0 : Frequency(ram, (byte)(v.Note - 1)))) >> Math.Min((vibrato >> 4) & 7, 4));
        }
        v.Age = v.NoteWait = 0;
        if (v.Gate == GateOn)
            return Filter.Waits;
        v.WaveAt = v.NoteAt = 0;
        v.Gate = GateOn;
        v.WaveProgram = Of(ram, Sound.WaveProgram, v.Sound);
        Write(ram, sid + 5, Of(ram, Sound.AttackDecay, v.Sound));
        Write(ram, sid + 6, Of(ram, Sound.SustainRelease, v.Sound));
        v.Waveform = Of(ram, Sound.Waveform, v.Sound);
        Write(ram, sid + 4, v.Waveform);
        if (v.OnlyWaves)
            return Filter.Waits;
        StartPulse(ram, ref v, voice);
        return StartFilter(ram, ref v, voice, ref common);
    }

    private Filter GoOnEarlier(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        PulseStep(ram, ref v, voice);
        WaveStep(ram, ref v, voice);
        // The notes keep a pace of their own, and what is instead of them keeps it too - but for noise's.
        if (v.Waveform < 0x80 && v.NoteWait-- != 0)
        {
            LetGoEarlier(ram, ref v, voice, ref common);
            return Filter.GoesOn;
        }
        if (v.Waveform < 0x80)
            v.NoteWait = (byte)(Of(ram, Sound.Delays, v.Sound) & 0x0F);
        int program = v.NoteAt >= 0x80 ? None : Program(ram, song.Waves, v.NoteProgram);
        if (program == None)
        {
            if (v.Age != 0xFF)
                v.Age++;
            return FollowEarlier(ram, ref v, voice, ref common);
        }
        if (Entry(ram, program, ref v.NoteAt))
        {
            ushort frequency = NoteOf(ram, ref v, At(ram, program + v.NoteAt++), out bool played);
            if (played)
                v.Frequency = frequency;
            Write(ram, (voice * 7) + 1, frequency >> 8);
            Write(ram, voice * 7, (byte)frequency);
        }
        else
        {
            v.NoteAt = ProgramEnd;
        }
        LetGoEarlier(ram, ref v, voice, ref common);
        return Filter.GoesOn;
    }

    /// <summary>A frame of the voice's glide or its vibrato, and of its gate.</summary>
    private Filter FollowEarlier(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        int sid = voice * 7;
        byte vibrato = Of(ram, Sound.Vibrato, v.Sound), width = (byte)(vibrato & 0x0F);
        if (v.Glide != 0 && At(ram, song.Glides + song.GlideCount + v.Glide - 1) < v.Age)
        {
            bool there = GlideStep(ram, ref v, At(ram, song.Glides + v.Glide - 1) * 4, out ushort gone);
            Write(ram, sid, (byte)gone);
            Write(ram, sid + 1, gone >> 8);
            if (there)
            {
                Write(ram, sid + 1, v.Frequency >> 8);
                Write(ram, sid, (byte)v.Frequency);
                v.VibratoAt = HalfOf(vibrato);
            }
        }
        else if (width != 0 && VibratoDelay(ram, ref v) < v.Age)
        {
            byte at = (byte)(v.VibratoAt - 1);
            v.Frequency += (ushort)(at < 0x80 ? v.VibratoStep : -v.VibratoStep);
            v.VibratoAt = Turned(at, width);
            Write(ram, sid, (byte)v.Frequency);
            Write(ram, sid + 1, v.Frequency >> 8);
        }
        LetGoEarlier(ram, ref v, voice, ref common);
        return Filter.GoesOn;
    }

    private void LetGoEarlier(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        int beats = Of(ram, Sound.FilterAndGate, v.Sound) & 0x0F;
        if (v.Left == 0 || common.Beat != common.GateBeat || beats == 0 || beats < (byte)v.Left)
            return;
        v.Gate = GateOff;
        Write(ram, (voice * 7) + 4, v.Waveform & GateOff);
    }

    // ------------------------------------------------------------------ 18.6

    private Filter PlayLater(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        int sid = voice * 7;
        if (common.Skips != 0 && common.SkipWait == 0)
            return GoOnLater(ram, ref v, voice, ref common);
        if (v.Left == 0 && common.Beat == 0)
        {
            // A frame before it takes the next note, the voice is let go hard.
            Write(ram, sid + 5, 0x0F);
            Write(ram, sid + 6, 0x0F);
        }
        if (v.Left >= 0)
            return GoOnLater(ram, ref v, voice, ref common);
        if (common.Beat != common.Tempo)
            return StrikeLater(ram, ref v, voice, ref common);

        Write(ram, sid + 5, Of(ram, Sound.AttackDecay, v.Sound));
        Write(ram, sid + 6, Of(ram, Sound.SustainRelease, v.Sound));
        if (NextSequence(ram, ref v, voice, ref common, out int sequence))
        {
            NextNoteLater(ram, ref v, voice, sequence);
            return Filter.Waits;
        }
        // A rest in the track, or the song's end.
        return common.Stopped ? Filter.Waits : FollowLater(ram, ref v, voice, ref common);
    }

    private void NextNoteLater(byte[] ram, ref Voice v, int voice, int sequence)
    {
        byte Here(ref Voice at) => At(ram, sequence + at.At);
        int sid = voice * 7;
        NextSound(ram, ref v, sequence);

        byte first = Here(ref v);
        bool strikes = first is < LetsGo or GateOffNow;
        if (first == LetsGo)
        {
            v.Gate = GateOff;
            Write(ram, sid + 4, v.Waveform & GateOff);
            v.At++;
        }
        else
        {
            v.Given = first;
        }
        if (strikes)
        {
            v.Glide = 0;
            v.At++;
        }
        if (first < LetsGo)
        {
            v.Note = Transposed(first, v.Transpose);
            v.Follows = false;
            byte how = Here(ref v);
            if (how is Follows or Joins or OnlyWaves)
            {
                v.Follows = how == Follows;
                v.Joined = how == Joins;
                v.OnlyWaves = how == OnlyWaves && !v.OnlyWaves;
                v.At++;
            }
        }
        if (first is not (LetsGo or GateOffNow))
            NextGlide(ram, ref v, sequence);
        if (Here(ref v) is >= FirstLength and < FirstSound)
        {
            v.Length = (byte)(Here(ref v) - FirstLength);
            // With nothing to strike the beats are counted from here.
            if (!strikes)
                v.Left = (sbyte)v.Length;
            v.At++;
        }
        EndSequence(ref v, Here(ref v) == SequenceEnd);
        if (!strikes || v.Joined || v.Follows || Of(ram, Sound.Vibrato, v.Sound) < 0x80)
            return;
        Write(ram, sid + 6, 0);
        Write(ram, sid + 4, v.Waveform & GateOff);
    }

    private Filter StrikeLater(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        int sid = voice * 7;
        v.Left = (sbyte)v.Length;
        if (v.Glide == 0 && v.Given == GateOffNow)
        {
            v.Waveform = 0;
            Write(ram, sid + 4, 0);
            Write(ram, sid + 6, 0);
            return StartFilter(ram, ref v, voice, ref common);
        }
        v.Frequency = Frequency(ram, v.Note);
        Write(ram, sid, (byte)v.Frequency);
        Write(ram, sid + 1, v.Frequency >> 8);
        v.VibratoSet = false;
        v.Age = v.NoteWait = 0;
        if (v.Joined || v.Follows)
            return Filter.Waits;
        v.WaveAt = v.NoteAt = 0;
        Write(ram, sid + 5, 0xFE);
        Write(ram, sid + 4, v.Waveform & GateOff);
        v.WaveProgram = Of(ram, Sound.WaveProgram, v.Sound);
        v.Waveform = Of(ram, Sound.Waveform, v.Sound);
        Write(ram, sid + 4, v.Waveform);
        Write(ram, sid + 5, Of(ram, Sound.AttackDecay, v.Sound));
        Write(ram, sid + 6, Of(ram, Sound.SustainRelease, v.Sound));
        v.Gate = GateOn;
        if (v.OnlyWaves)
            return Filter.Waits;
        StartPulse(ram, ref v, voice);
        return StartFilter(ram, ref v, voice, ref common);
    }

    private Filter GoOnLater(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        // A voice without a waveform rests - and with the first of them the filter.
        if (v.Waveform == 0)
            return Filter.Waits;
        PulseStep(ram, ref v, voice);
        WaveStep(ram, ref v, voice);
        int program = v.NoteAt >= 0x80 ? None : Program(ram, song.Waves, v.NoteProgram);
        if (program != None && !Entry(ram, program, ref v.NoteAt))
        {
            v.NoteAt = ProgramEnd;
            program = None;
        }
        if (program == None)
        {
            if (v.Age != 0xFF)
                v.Age++;
            return FollowLater(ram, ref v, voice, ref common);
        }
        // A vibrato or a glide after the program goes on from the voice's own note.
        ushort frequency = NoteOf(ram, ref v, At(ram, program + v.NoteAt), out bool played);
        Write(ram, voice * 7, (byte)frequency);
        Write(ram, (voice * 7) + 1, frequency >> 8);
        // The notes keep a pace of their own, but for noise's.
        if (played && v.NoteWait-- == 0)
            v.NoteWait = (byte)(Of(ram, Sound.Delays, v.Sound) & 0x0F);
        if (!played || v.NoteWait == 0)
            v.NoteAt++;
        LetGoLater(ram, ref v, voice, ref common);
        return Filter.GoesOn;
    }

    /// <summary>A frame of the voice's glide or its vibrato, and of its gate.</summary>
    private Filter FollowLater(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        byte vibrato = Of(ram, Sound.Vibrato, v.Sound);
        if (v.Glide != 0 && At(ram, song.Glides + song.GlideCount + v.Glide - 1) < v.Age)
        {
            if (GlideStep(ram, ref v, StepBy(v.Note, At(ram, song.Glides + v.Glide - 1)), out _))
                v.VibratoSet = false;
        }
        else if ((vibrato & 0x7F) != 0 && !v.VibratoSet)
        {
            v.VibratoSet = true;
            v.VibratoAt = (byte)((vibrato & 0x0F) >> 1);
            v.VibratoStep = StepBy(v.Note, (vibrato & 0x70) + 0x18);
        }
        else if ((vibrato & 0x7F) != 0 && VibratoDelay(ram, ref v) < v.Age)
        {
            // Not up past the highest frequency there is.
            if (v.VibratoAt >= 0x80)
                v.Frequency -= v.VibratoStep;
            else if (v.Frequency + v.VibratoStep <= 0xFFFF)
                v.Frequency += v.VibratoStep;
            v.VibratoAt = Turned((byte)(v.VibratoAt - 1), (byte)(vibrato & 0x0F));
        }
        Write(ram, voice * 7, (byte)v.Frequency);
        Write(ram, (voice * 7) + 1, v.Frequency >> 8);
        LetGoLater(ram, ref v, voice, ref common);
        return Filter.GoesOn;
    }

    private void LetGoLater(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        int beats = Of(ram, Sound.FilterAndGate, v.Sound) & 0x0F;
        if (v.Joined || common.Beat != 1 || (byte)(v.Left + 1) >= v.Length || beats == 0 || (beats != AtOnce && beats < (byte)v.Left))
            return;
        v.Gate = GateOff;
        Write(ram, (voice * 7) + 4, v.Waveform & GateOff);
    }

    /// <summary>How much a glide or a vibrato of 18.6's changes a frequency by: that of a note half as high
    /// as this one and a value together, from the highest values on, and a 256th of it for the others.</summary>
    private static ushort StepBy(byte note, int value)
    {
        int at = ((note + value) & 0xFE) / 2;
        return at < NoteCount ? (ushort)(Frequencies[at] >> 8) : Frequencies[at - NoteCount];
    }

    // ------------------------------------------------------------------ the song

    /// <summary>On by the voice's track to its next sequence, and where that is; false for a rest in place of
    /// one, and at the song's end.</summary>
    private bool NextSequence(byte[] ram, ref Voice v, int voice, ref Common common, out int sequence)
    {
        sequence = 0;
        // A track without a sequence in it would go round for good.
        for (int steps = 0; steps < 0x200; steps++)
        {
            byte what = At(ram, v.Track + v.TrackAt);
            byte Next(ref Voice at) => At(ram, at.Track + at.TrackAt++);
            if (what < 0x80)
            {
                int entry = song.Sequences + (what * 2);
                sequence = At(ram, entry) | (At(ram, entry + 1) << 8);
                return true;
            }
            v.TrackAt++;
            // 18.6 keeps to a fade that ends the song.
            bool fadesOut = Later && common.Fade >= 0x80;
            switch (what)
            {
                case TrackLoop:
                    v.TrackAt = 0;
                    if (voice == 0 && !fadesOut)
                    {
                        common.Volume = 0x0F;
                        if (Later)
                            common.Fade = 0;
                    }
                    break;
                case TrackStop:
                    common.Stopped = true;
                    return false;
                case TrackRest:
                    v.Left = (sbyte)Next(ref v);
                    return false;
                case TrackFade:
                    byte way = Next(ref v), fade = Next(ref v);
                    if (!fadesOut)
                        (common.FadesUp, common.Fade) = (way == Upwards, fade);
                    break;
                case TrackSounds:
                    v.SoundTranspose = Next(ref v);
                    break;
                case >= TrackRelease when !Later:
                    v.Release = (byte)(what & 0x07);
                    break;
                case >= TrackTempo:
                    common.Skips = (byte)(what & 0x0F);
                    common.Tempo = (sbyte)Next(ref v);
                    if (Later)
                        (common.SkipWait, common.Beat) = (3, common.Tempo);
                    break;
                case >= TrackRepeats:
                    v.Repeats = (sbyte)(what & 0x1F);
                    break;
                default:
                    v.Transpose = (byte)(what & 0x3F);
                    break;
            }
        }
        common.Stopped = true;
        return false;
    }

    /// <summary>A sequence's next sound and program of notes, where it changes them.</summary>
    private void NextSound(byte[] ram, ref Voice v, int sequence)
    {
        if (At(ram, sequence + v.At) >= FirstSound)
        {
            v.Sound = (byte)(At(ram, sequence + v.At++) - FirstSound + v.SoundTranspose);
            v.NoteProgram = Of(ram, Sound.NoteProgram, v.Sound);
        }
        if (At(ram, sequence + v.At) == SetsNotes)
        {
            v.At++;
            v.NoteProgram = At(ram, sequence + v.At++);
        }
    }

    private static void NextGlide(byte[] ram, ref Voice v, int sequence)
    {
        if (At(ram, sequence + v.At) != GlideTo)
            return;
        v.At++;
        v.Glide = At(ram, sequence + v.At++);
        v.Target = Transposed(At(ram, sequence + v.At++), v.Transpose);
        v.Given = GlideTo;
    }

    /// <summary>After a sequence's last note, back to its beginning, and on by the track when it has been
    /// repeated as often as it should.</summary>
    private static void EndSequence(ref Voice v, bool ends)
    {
        if (!ends)
            return;
        v.At = 0;
        if (--v.Repeats < 0)
        {
            v.Repeats = 0;
            v.TrackAt++;
        }
    }

    // ------------------------------------------------------------------ the sound

    private static byte HalfOf(byte vibrato) => (byte)(((vibrato & 0x0F) + 1) / 2);

    /// <summary>A vibrato's count of the frames left on the way up, or from $80 on the way down, turned round
    /// when it has passed 0.</summary>
    private static byte Turned(byte at, byte width) => (at & 0x40) == 0 ? at : (byte)((at ^ 0x7F) | width);

    private int VibratoDelay(byte[] ram, ref Voice v) => (Of(ram, Sound.Delays, v.Sound) >> 4) * 2;

    /// <summary>A frame of a glide to another note; true when it is there.</summary>
    /// <param name="gone">How far the glide went, before it was put at the note it is to.</param>
    private bool GlideStep(byte[] ram, ref Voice v, int step, out ushort gone)
    {
        ushort to = Frequency(ram, v.Target);
        bool up = v.Target >= v.Note;
        // One further down, as the player leaves the carry.
        v.Frequency += (ushort)(up ? step : -step - 1);
        gone = v.Frequency;
        if (up ? v.Frequency < to : v.Frequency >= to)
            return false;
        v.Frequency = to;
        v.Note = v.Target;
        v.Glide = 0;
        return true;
    }

    /// <summary>The frequency of a program's note: of one to add to the voice's or, from $80 and for noise,
    /// the frequency itself.</summary>
    private ushort NoteOf(byte[] ram, ref Voice v, byte note, out bool played)
    {
        played = v.Waveform < 0x80 && note < 0x80;
        if (played)
            return Frequency(ram, Transposed(note, v.Note));
        int high = v.Waveform >= 0x80 ? note : note & 0x7F;
        return (ushort)(high | (high << 8));
    }

    private void WaveStep(byte[] ram, ref Voice v, int voice)
    {
        int program = Program(ram, song.Waves, v.WaveProgram);
        if (program == None)
            return;
        if (!Entry(ram, program, ref v.WaveAt))
        {
            v.WaveProgram = 0;
            return;
        }
        v.Waveform = (byte)(At(ram, program + v.WaveAt++) & v.Gate);
        Write(ram, (voice * 7) + 4, v.Waveform);
    }

    /// <summary>A sound's pulse width: a program with a width to start at, how narrow and how wide it is to
    /// be, and then for how many frames to change it by how much.</summary>
    private void StartPulse(byte[] ram, ref Voice v, int voice)
    {
        byte pulse = Of(ram, Sound.PulseProgram, v.Sound);
        v.PulseFalls = pulse >= 0x80;
        v.PulseProgram = (byte)(pulse & 0x7F);
        int program = Program(ram, song.Waves, v.PulseProgram);
        if (program == None)
            return;
        v.PulseAt = 2;
        v.PulseFrame = 0;
        SetPulse(ref v, At(ram, program));
        Write(ram, (voice * 7) + 2, (byte)v.Pulse);
        Write(ram, (voice * 7) + 3, v.Pulse >> 8);
    }

    private static void SetPulse(ref Voice v, byte width) => v.Pulse = (ushort)(width | ((width & 0x0F) << 8));

    private void PulseStep(byte[] ram, ref Voice v, int voice)
    {
        int program = Program(ram, song.Waves, v.PulseProgram);
        if (program == None)
            return;
        if (!Entry(ram, program, ref v.PulseAt))
        {
            v.PulseProgram = 0;
            return;
        }
        byte frames = At(ram, program + v.PulseAt), value = At(ram, program + (byte)(v.PulseAt + 1)), limits = At(ram, program + 1);
        if (frames == SetsPulse)
        {
            SetPulse(ref v, value);
            v.PulseAt += 2;
            return;
        }
        if (++v.PulseFrame > frames)
        {
            v.PulseFrame = 0;
            v.PulseAt += 2;
        }
        v.Pulse += (ushort)(v.PulseFalls ? -value : value);
        Write(ram, (voice * 7) + 2, (byte)v.Pulse);
        Write(ram, (voice * 7) + 3, v.Pulse >> 8);
        if (v.PulseFalls ? v.Pulse >> 8 < limits >> 4 : v.Pulse >> 8 >= (limits & 0x0F))
            v.PulseFalls = !v.PulseFalls;
    }

    /// <summary>Whether the voice is filtered, by its sound; and, for the first voice's, the filter program
    /// from its beginning: a mode, a resonance and a cutoff.</summary>
    private Filter StartFilter(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        byte number = (byte)(Of(ram, Sound.FilterAndGate, v.Sound) >> 4), bit = (byte)(1 << voice);
        if (number == 0)
        {
            common.FilterVoices &= (byte)~bit;
            if (common.FilterVoices == 0)
            {
                common.FilterProgram = 0;
                Write(ram, 0x16, 0xFF);
            }
            return Filter.Waits;
        }
        common.FilterVoices |= bit;
        if (voice != 0)
            return Filter.Waits;
        int program = Program(ram, song.Filters, number);
        common.FilterProgram = number;
        common.FilterMode = At(ram, program);
        common.Resonance = At(ram, program + 1);
        common.Cutoff = At(ram, program + 2);
        common.FilterAt = 3;
        common.FilterFrame = 0;
        Write(ram, 0x18, common.FilterMode | common.Volume);
        Write(ram, 0x17, common.Resonance | common.FilterVoices);
        if (Later)
            Write(ram, 0x16, common.Cutoff);
        return Filter.Started;
    }

    /// <summary>A frame of the filter program: for how many frames to add how much to the cutoff, a jump to
    /// another entry, or a cutoff to stay at.</summary>
    private void FilterStep(byte[] ram, ref Common common)
    {
        int program = Program(ram, song.Filters, common.FilterProgram);
        if (program == None)
            return;
        byte frames = At(ram, program + common.FilterAt), value = At(ram, program + (byte)(common.FilterAt + 1));
        switch (frames)
        {
            case FilterEnd:
                if (value != 0)
                    Write(ram, 0x16, value);
                return;
            case FilterJump:
                common.FilterAt = (byte)(value + 3);
                return;
        }
        if (++common.FilterFrame == frames)
        {
            common.FilterFrame = 0;
            common.FilterAt += 2;
        }
        common.Cutoff += value;
        Write(ram, 0x16, common.Cutoff);
    }
}
