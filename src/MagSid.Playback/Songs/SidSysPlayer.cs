using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MagSid.Playback;

/// <summary>
/// Plays a <see cref="SidSysSong"/> as SIDSys 1.0's player does.
///
/// Each voice has a track of sequences, and a sequence is a stream of bytes: a sound, a note, how it
/// follows the one before, a glide, a length, each only where it changes. On a beat a voice takes what is
/// next of its sequence; between them its sound plays on: a glide or a vibrato, the pulse width, the
/// filter, and a program of waveforms and notes.
/// </summary>
internal sealed class SidSysPlayer(int place, SidSysSong song) : SongPlayer(place)
{
    private const int Voices = 3, NoteCount = 96;

    /// <summary>The sounds' columns.</summary>
    private enum Sound
    {
        Waveform, WaveDelay, AttackDecay, SustainRelease, WaveProgram, FilterProgram, GateOff, PulseDelay,
        PulseStart, PulseSpeed, PulseFrames, VibratoDelay, VibratoSpeed, VibratoWidth, RiseWhen, Rise,
    }

    // A track's bytes, but for the sequences' numbers, below $80, and a transpose, from $80.
    private const byte TrackRepeats = 0xC0, TrackSound = 0xF9, TrackCutoff = 0xFA, TrackFilterOff = 0xFB, TrackFade = 0xFC,
        TrackTempo = 0xFD, TrackStop = 0xFE, TrackLoop = 0xFF;

    // A sequence's, but for the notes, below $60.
    private const byte GateOffNow = 0x60, GlideTo = 0x61, KeepsWaveform = 0x62, SetsWaves = 0x63, KeepsPrograms = 0x64, OnlyNote = 0x65,
        SequenceEnd = 0x6F, FirstLength = 0x70, FirstSound = 0xB0;

    private const byte FilterEnd = 0x6F;

    /// <summary>A waveform with nothing on but its test bit, which stops a voice.</summary>
    private const byte Silent = 0x08;

    /// <summary>The SID's frequencies from C-0 up. The player has them for an NTSC C64, as many did.</summary>
    private static readonly ushort[] Frequencies =
        [.. Enumerable.Range(0, NoteCount).Select(note => (ushort)(440.0 * Math.Pow(2, (note - 57) / 12.0) * 0x1000000 / 1022729))];

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Voice
    {
        // Its place in the song.
        public ushort Track;
        public byte TrackAt, At, Transpose;
        public sbyte Repeats;
        /// <summary>The beats its notes last, and those left of this one.</summary>
        public byte Length;
        public sbyte Left;

        public byte Sound, Note;
        public ushort Frequency;
        /// <summary>The frames since the note began, up to 255.</summary>
        public byte Age;

        public byte Waveform, SoundWaveform, Gate, Sustain, GateOffBeats;
        /// <summary>The note is not let go before the next.</summary>
        public bool Holds;

        public byte WaveProgram, WaveAt, WaveNote;
        /// <summary>The frequency's high byte for a sound that has it rise, or fall, by itself.</summary>
        public byte RisingHigh;

        public bool Glides, GlidesUp;
        public byte GlideSpeed, Target;
        public bool VibratoWaits, VibratoUp;
        public byte VibratoAt;

        public ushort Pulse;
        public bool PulseFalls;
        public byte PulseAt;
        public byte FilterAt;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Common
    {
        public bool Stopped;
        /// <summary>The frames left of the beat, and how many there are in one, less one.</summary>
        public sbyte Beat;
        public byte Tempo;
        public byte StartVolume, FilterMode, FilterVoices, Cutoff;
        public sbyte Volume, Fade, FadeWait;
        public byte FadeSpeed;
        public ushort FilterProgram;
        public byte FilterFrames, FilterFrame, FilterStep;
    }

    private Span<Voice> VoicesIn(byte[] ram) => Memory<Voice>(ram, 0, Voices);

    private ref Common CommonIn(byte[] ram) => ref Memory<Common>(ram, Unsafe.SizeOf<Voice>() * Voices, 1)[0];

    private byte Of(byte[] ram, Sound column, byte sound) => At(ram, song.Sounds + ((int)column * song.SoundCount) + sound);

    /// <summary>A note's frequency. One past the last - which the SID cannot reach, and for which the player
    /// took whatever followed its table - is played in the highest octave there is.</summary>
    private static ushort Frequency(byte note) => Frequencies[note < NoteCount ? note : NoteCount - 12 + (note % 12)];

    protected override void Start(byte[] ram, int number)
    {
        int at = song.Songs + (Math.Min(number, song.LastSong) * SidSysSong.SongLength);
        CommonIn(ram) = new Common
        {
            Tempo = 2,
            StartVolume = (byte)(At(ram, at + 6) & 0x0F),
            Volume = (sbyte)(At(ram, at + 6) & 0x0F),
            FilterMode = (byte)(At(ram, at + 6) & 0xF0),
        };
        var voices = VoicesIn(ram);
        for (int x = 0; x < Voices; x++)
            voices[x] = new Voice { Track = (ushort)(At(ram, at + x) | (At(ram, at + Voices + x) << 8)), Gate = 0xFE };
        for (int register = 0x15; register >= 0; register--)
            Write(ram, register, 0);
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
        if (common.Stopped)
        {
            Silence(ram);
            return;
        }
        if (--common.Beat < 0)
            common.Beat = (sbyte)common.Tempo;
        // The last voice first; a track can set the tempo, and those after it are then not on the beat.
        for (int x = Voices - 1; x >= 0; x--)
        {
            ref var v = ref VoicesIn(ram)[x];
            bool beat = common.Beat == common.Tempo;
            if (beat && --v.Left < 0)
            {
                if (!NextSequence(ram, ref v, ref common, out int sequence, out bool given))
                {
                    common.Stopped = true;
                    Silence(ram);
                    return;
                }
                NextNote(ram, ref v, x, sequence, given);
            }
            else
            {
                if (beat && !v.Holds)
                    v.Gate = v.Left == 0 || v.Left < v.GateOffBeats ? (byte)0xFE : (byte)0xFF;
                GoOn(ram, ref v, x, ref common);
                if (Rises(ram, ref v))
                {
                    TakeOwnWaveform(ram, ref v);
                    PlayWaveform(ram, ref v, x, v.RisingHigh);
                    continue;
                }
            }
            if (v.Waveform != 0)
            {
                WaveStep(ram, ref v);
                TakeOwnWaveform(ram, ref v);
            }
            PlayWaveform(ram, ref v, x, (byte)(v.Frequency >> 8));
        }
        Write(ram, 0x18, (byte)common.Volume | common.FilterMode);
        Write(ram, 0x17, common.FilterVoices);
        Write(ram, 0x16, common.Cutoff);
        FadeStep(ref common);
    }

    // ------------------------------------------------------------------ the song

    /// <summary>On by the voice's track to its next sequence, and where that is; false at the song's end.</summary>
    /// <param name="given">The track has given the sequence a sound, in place of the one it starts with.</param>
    private bool NextSequence(byte[] ram, ref Voice v, ref Common common, out int sequence, out bool given)
    {
        sequence = 0;
        given = false;
        // A track without a sequence in it would go round for good.
        for (int steps = 0; steps < 0x200; steps++)
        {
            byte what = At(ram, v.Track + v.TrackAt);
            byte Next(ref Voice voice) => At(ram, voice.Track + ++voice.TrackAt);
            switch (what)
            {
                case < 0x80:
                    int entry = song.Sequences + (what * 2);
                    sequence = At(ram, entry) | (At(ram, entry + 1) << 8);
                    return true;
                case TrackLoop:
                    common.Volume = (sbyte)common.StartVolume;
                    v.TrackAt = 0;
                    v.Repeats = 0;
                    continue;
                case TrackStop:
                    return false;
                case TrackTempo:
                    common.Tempo = Next(ref v);
                    break;
                case TrackSound:
                    v.Sound = Next(ref v);
                    given = true;
                    break;
                case TrackFilterOff:
                    common.FilterVoices &= 0xF0;
                    break;
                case TrackCutoff:
                    common.Cutoff = Next(ref v);
                    break;
                case TrackFade:
                    common.FadeSpeed = Next(ref v);
                    byte fade = Next(ref v);
                    common.Volume = (sbyte)(fade >> 4);
                    common.Fade = (fade & 0x0F) == 0x0F ? (sbyte)-1 : (sbyte)1;
                    break;
                case >= TrackRepeats:
                    v.Repeats = (sbyte)(what & 0x3F);
                    break;
                default:
                    v.Transpose = (byte)(what & 0x7F);
                    break;
            }
            v.TrackAt++;
        }
        return false;
    }

    /// <summary>The next note of a sequence, or what there is instead of one, and how long it lasts.</summary>
    private void NextNote(byte[] ram, ref Voice v, int voice, int sequence, bool given)
    {
        byte Here(ref Voice at) => At(ram, sequence + at.At);
        int sid = voice * 7;
        v.Glides = v.Holds = false;
        v.WaveNote = 0;
        if (given)
        {
            v.At++;
        }
        else if (Here(ref v) >= FirstSound)
        {
            v.Sound = (byte)(Here(ref v) - FirstSound);
            v.At++;
        }
        bool setsWaves = false;
        if (Here(ref v) == SetsWaves)
        {
            v.At++;
            v.WaveProgram = Here(ref v);
            v.WaveAt = 0;
            v.At++;
            setsWaves = v.WaveProgram < 0x80;
        }

        if (Here(ref v) < NoteCount)
        {
            v.Note = (byte)(Here(ref v) + v.Transpose);
            v.At++;
            v.Frequency = Frequency(v.Note);
            v.RisingHigh = (byte)(v.Frequency >> 8);
            if (!setsWaves)
                v.WaveProgram = Of(ram, Sound.WaveProgram, v.Sound);
            if (Here(ref v) == OnlyNote)
            {
                v.At++;
                v.Holds = true;
            }
            else
            {
                StartSound(ram, ref v, voice, sequence);
            }
        }
        else if (Here(ref v) == GateOffNow)
        {
            v.At++;
            v.Waveform = 0;
            Write(ram, sid + 5, 0);
            // The first voice keeps its sustain level. The player kept the others' where it keeps something
            // else: the second's is gone by now, and the third's is how early its notes are let go.
            Write(ram, sid + 6, voice switch { 0 => v.Sustain, 1 => 0, _ => v.GateOffBeats });
        }

        if (Here(ref v) == GlideTo)
        {
            v.At++;
            v.GlideSpeed = Here(ref v);
            v.At++;
            v.Target = (byte)(Here(ref v) + v.Transpose);
            v.At++;
            v.Glides = true;
            v.GlidesUp = v.Target >= v.Note;
            v.Holds = false;
            v.Gate = 0xFF;
        }
        if (Here(ref v) is >= FirstLength and < FirstSound)
        {
            v.Length = (byte)(Here(ref v) - FirstLength);
            v.At++;
        }
        if (Here(ref v) == SequenceEnd)
        {
            v.At = 0;
            if (--v.Repeats < 0)
            {
                v.Repeats = 0;
                v.TrackAt++;
            }
        }
        v.Left = (sbyte)v.Length;
    }

    /// <summary>A note's sound from its beginning - or its envelope only, the waveform or the programs going
    /// on from the note before.</summary>
    private void StartSound(byte[] ram, ref Voice v, int voice, int sequence)
    {
        int sid = voice * 7;
        bool goesOn = At(ram, sequence + v.At) == KeepsPrograms;
        if (goesOn)
            v.At++;
        if (At(ram, sequence + v.At) == KeepsWaveform)
        {
            v.At++;
            v.Holds = true;
        }
        else
        {
            v.Waveform = v.SoundWaveform = Of(ram, Sound.Waveform, v.Sound);
        }
        byte release = Of(ram, Sound.SustainRelease, v.Sound);
        Write(ram, sid + 5, Of(ram, Sound.AttackDecay, v.Sound));
        Write(ram, sid + 6, release);
        v.Sustain = (byte)(release & 0xF0);
        if (voice == Voices - 1)
            v.GateOffBeats = v.Sustain;
        if (goesOn)
            return;
        byte width = Of(ram, Sound.PulseStart, v.Sound);
        v.Pulse = (ushort)((width & 0xF0) | ((width & 0x0F) << 8));
        v.PulseFalls = v.VibratoUp = false;
        v.PulseAt = v.FilterAt = v.WaveAt = v.Age = 0;
        v.VibratoWaits = true;
        v.VibratoAt = 1;
        v.Gate = 0xFF;
    }

    // ------------------------------------------------------------------ the sound

    /// <summary>A frame of the sound that is playing, but for its waveform.</summary>
    private void GoOn(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        byte gateOff = Of(ram, Sound.GateOff, v.Sound), filter = Of(ram, Sound.FilterProgram, v.Sound);
        v.GateOffBeats = (byte)(gateOff & 0x0F);
        // Two frames before the next note another release, for a sound that asks for it, and with it the
        // sustain level, which the player finds for its first voice only.
        if (filter >= 0x80 && v.Left == 0 && common.Beat == 1)
            Write(ram, (voice * 7) + 6, (voice == 0 ? v.Sustain : 0) + (gateOff >> 4));

        if (v.WaveNote >= 0x80 || !v.Glides || GlideStep(ram, ref v))
            VibratoStep(ram, ref v);
        PulseStep(ram, ref v);
        if ((filter & 0x7F) != 0)
            FilterStep(ram, ref v, ref common, filter & 0x7F);
    }

    /// <summary>A frame of a glide to another note, once the note is as old as the glide's speed asks for;
    /// true when it is there.</summary>
    private bool GlideStep(byte[] ram, ref Voice v)
    {
        int speed = song.Glides + (byte)(v.GlideSpeed - 1);
        byte high = At(ram, speed + song.GlideCount);
        if (v.Age < (high >> 4) * 2)
            return false;
        int step = At(ram, speed) | ((high & 0x0F) << 8), to = Frequency(v.Target);
        bool there = v.GlidesUp ? GlideUp(ref v.Frequency, step, to) : GlideDown(ref v.Frequency, step, to);
        if (!there)
            return false;
        v.Frequency = (ushort)to;
        v.Note = v.Target;
        v.Glides = false;
        return true;
    }

    // Both stop at the note, or past it - told, as the player tells it, by the high bytes and their
    // difference's sign, so that a frequency gone past the ends is not past the note.

    private static bool GlideUp(ref ushort frequency, int step, int to)
    {
        frequency += (ushort)step;
        byte low = (byte)frequency, high = (byte)(frequency >> 8), toLow = (byte)to, toHigh = (byte)(to >> 8), past = (byte)(toHigh + 1);
        if (high >= past && (sbyte)(high - past) >= 0)
            return true;
        if (high >= toHigh)
            (low, high) = (Math.Min(low, toLow), toHigh);
        frequency = (ushort)(low | (high << 8));
        return frequency == to;
    }

    private static bool GlideDown(ref ushort frequency, int step, int to)
    {
        frequency -= (ushort)step;
        byte low = (byte)frequency, high = (byte)(frequency >> 8), toLow = (byte)to, toHigh = (byte)(to >> 8), past = (byte)(toHigh - 1);
        if (high < 0x80 && (high == past || (high < past && (sbyte)(high - past) >= 0)))
            return true;
        if (high <= toHigh)
            (low, high) = (Math.Max(low, toLow), toHigh);
        bool arrived = high == toHigh;
        frequency = (ushort)(low | (high << 8));
        // To one of the highest notes the player goes on into its way up from here.
        if (arrived && toHigh >= 0x80 && high <= toHigh)
            return GlideUp(ref frequency, step, to);
        return frequency == to;
    }

    private void VibratoStep(byte[] ram, ref Voice v)
    {
        byte width = Of(ram, Sound.VibratoWidth, v.Sound), speed = Of(ram, Sound.VibratoSpeed, v.Sound);
        if (width == 0 || (v.VibratoWaits && v.Age < Of(ram, Sound.VibratoDelay, v.Sound)))
            return;
        v.VibratoWaits = false;
        int step = (byte)((speed << 2) | (speed >> 7)) | ((speed & 0x40) << 2);
        if (v.VibratoUp)
        {
            if (v.VibratoAt == width)
                v.VibratoUp = false;
            v.VibratoAt++;
            v.Frequency += (ushort)step;
            // A frequency in the upper half goes down again at once.
            if (v.Frequency < 0x8000)
                return;
        }
        if (v.VibratoAt == 0)
            v.VibratoUp = true;
        v.VibratoAt--;
        v.Frequency -= (ushort)step;
    }

    private void PulseStep(byte[] ram, ref Voice v)
    {
        byte speed = Of(ram, Sound.PulseSpeed, v.Sound);
        if (speed == 0 || v.Age < Of(ram, Sound.PulseDelay, v.Sound))
            return;
        if (v.PulseFalls)
        {
            v.Pulse -= speed;
            if (--v.PulseAt == 0)
                v.PulseFalls = false;
        }
        else
        {
            v.Pulse += speed;
            v.PulseFalls = v.PulseAt == Of(ram, Sound.PulseFrames, v.Sound);
            v.PulseAt++;
        }
    }

    /// <summary>A frame of the voice's filter program: a mode, the voices it filters and a cutoff, then for
    /// how many frames to add how much to it, and at the end a cutoff to stay at.</summary>
    private void FilterStep(byte[] ram, ref Voice v, ref Common common, int program)
    {
        if (v.FilterAt == 0)
        {
            int entry = song.Filters + ((program - 1) * 2);
            common.FilterProgram = (ushort)(At(ram, entry) | (At(ram, entry + 1) << 8));
            common.FilterMode = (byte)(At(ram, common.FilterProgram) & 0xF0);
            common.FilterVoices = At(ram, common.FilterProgram + 1);
            common.Cutoff = At(ram, common.FilterProgram + 2);
            v.FilterAt = 3;
        }
        else if (v.FilterAt == FilterEnd)
        {
            return;
        }
        else if (common.FilterFrame < common.FilterFrames)
        {
            common.Cutoff += common.FilterStep;
            common.FilterFrame++;
            return;
        }
        byte frames = At(ram, common.FilterProgram + v.FilterAt), value = At(ram, common.FilterProgram + (byte)(v.FilterAt + 1));
        if (frames == FilterEnd)
        {
            v.FilterAt = FilterEnd;
            common.Cutoff = value;
            return;
        }
        (common.FilterFrames, common.FilterFrame, common.FilterStep) = (frames, 0, value);
        v.FilterAt += 2;
    }

    /// <summary>Whether the sound's frequency rises by itself, or falls, in place of its waveforms' notes: by
    /// so much in every frame, or only in some, from an age on.</summary>
    private bool Rises(byte[] ram, ref Voice v)
    {
        byte rise = Of(ram, Sound.Rise, v.Sound), when = Of(ram, Sound.RiseWhen, v.Sound);
        if (rise == 0 || v.Age < when >> 4 || (v.Age & when & 0x0F) != 0)
            return false;
        v.RisingHigh += rise;
        return true;
    }

    /// <summary>A step of the sound's program of waveforms, each with a note to add to the voice's or, from
    /// $80, a frequency.</summary>
    private void WaveStep(byte[] ram, ref Voice v)
    {
        const byte end = 0xFE, jump = 0xFF;
        if (v.WaveProgram == 0)
            return;
        int entry = song.Waves + (byte)((v.WaveProgram - 1) * 2);
        int program = At(ram, entry) | (At(ram, entry + 1) << 8);
        // A jump to itself would go round for good.
        for (int steps = 0; At(ram, program + v.WaveAt) == jump && steps < 0x100; steps++)
            v.WaveAt = At(ram, program + (byte)(v.WaveAt + 1));
        byte waveform = At(ram, program + v.WaveAt), note = At(ram, program + (byte)(v.WaveAt + 1));
        if (waveform >= end)
            return;
        v.Waveform = waveform;
        v.WaveNote = note;
        v.Frequency = note is >= 0x80 and < 0xE0 ? (ushort)((note & 0x7F) << 8) : Frequency((byte)(note + v.Note));
        v.WaveAt += 2;
    }

    /// <summary>From a certain age on the sound has the waveform that is its own, whatever its program says.</summary>
    private void TakeOwnWaveform(byte[] ram, ref Voice v)
    {
        if (v.Age >= Of(ram, Sound.WaveDelay, v.Sound))
            v.Waveform = v.SoundWaveform;
    }

    private void PlayWaveform(byte[] ram, ref Voice v, int voice, byte high)
    {
        int sid = voice * 7;
        Write(ram, sid + 4, v.Waveform & v.Gate);
        Write(ram, sid, (byte)v.Frequency);
        Write(ram, sid + 1, high);
        Write(ram, sid + 2, (byte)v.Pulse);
        Write(ram, sid + 3, v.Pulse >> 8);
        if (v.Age != 0xFF)
            v.Age++;
    }

    /// <summary>The volume a step up or down, until it is full or silent.</summary>
    private static void FadeStep(ref Common common)
    {
        if (common.Fade == 0 || --common.FadeWait >= 0)
            return;
        common.FadeWait = (sbyte)common.FadeSpeed;
        common.Volume += common.Fade;
        if (common.Volume is < 0 or > 0x0F)
        {
            common.Volume = Math.Clamp(common.Volume, (sbyte)0, (sbyte)0x0F);
            common.Fade = 0;
        }
    }
}
