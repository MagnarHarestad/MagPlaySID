using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MagSid.Playback;

/// <summary>
/// Plays the songs of a <see cref="SdiSongFile"/> as SID Duzz' It 2.1's editor does.
///
/// A sequence is a page of rows, one a beat: a command and a note. A voice reads its next row two calls
/// before the beat, or as many as the tempo has when that is fewer, and there it takes the sound that is
/// playing off - a hard restart; on the beat the new one strikes. Between the beats its sound's programs
/// run: one of waveforms and notes, one of pulse widths, a vibrato, and the filter's, which the voices
/// share. A song called several times a frame plays the whole of this once, and in the other calls only
/// the waveforms and pulse widths of the voices its author chose.
/// </summary>
public sealed class SdiSongPlayer(int place, int callsPerFrame) : SongPlayer(place, callsPerFrame)
{
    // Where the editor has the song's tables. A pulse or filter program's number counts from 1.
    private const int Sequences = 0x5000, SequenceLength = 0x100;
    private const int Waves = 0xE000, WaveNotes = 0xE100, Pulses = 0xE200 - 4, Arpeggios = 0xE300, ArpeggioStarts = 0xE400;
    private const int Vibratos = 0xE500 - 3, Filters = 0xE600 - 4;
    private const int FirstWave = 0xE700, AttackDecay = 0xE730, SustainRelease = 0xE760, GateTime = 0xE790, Vibrato = 0xE7C0;
    private const int Pulse = 0xE7F0, Filter = 0xE820, FilterSetting = 0xE850, DetuneHigh = 0xE880, DetuneLow = 0xE8B0;
    private const int FastVoices = 0xE971, TempoPrograms = 0xE980;
    private const int Tempo = 0xED00, TempoStarts = 0xED40, Volume = 0xEDC0, FilterStart = 0xEDE0;

    /// <summary>A row's note, and its command, that is none.</summary>
    private const byte Nothing = 0x5F;

    private const byte GateOn = 0xFF, GateOff = 0xFE, None = 0xFF;

    private const int Conductor = 3, NoteCount = 96;

    /// <summary>The SID's frequencies from C-0 up. The editor has them for an NTSC C64, as many did.</summary>
    private static readonly int[] Frequencies =
        [.. Enumerable.Range(0, NoteCount).Select(note => (int)(440.0 * Math.Pow(2, (note - 57) / 12.0) * 0x1000000 / 1022729))];

    /// <summary>One of a voice's two pulse programs: a second one can take turns with the sound's own.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct PulseState
    {
        public byte Program;
        /// <summary>2 on the way to the program's second limit, 1 on the way back; 0 before it starts.</summary>
        public byte Phase;
        public byte Low, High;
        public byte Wait;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Voice
    {
        // Its place in the song.
        public ushort Song, Track;
        public byte Repeats, Transpose, Sequence, Row;

        // The row read, for the beat to come.
        public byte NextNote, NextGlide, NextArpeggio, NextWaveBits;
        public bool Strikes;
        /// <summary>The attack or sustain a row asks its note for, in the high four bits.</summary>
        public byte Attack, Sustain;
        /// <summary>A row's release, until it has been used; its low bit is set while the sound is held.</summary>
        public byte Release;

        // The sound.
        public byte Sound, LastSound, FilterProgram;
        public byte GateFrames, Gate, Waveform, WaveBits, SustainLevel;
        public byte Wave, WaveHold, WaveRepeats;
        public byte Arpeggio, ArpeggioTime, ArpeggioAt;

        // The pitch: its note, and what is added to its frequency.
        public byte Note, Target;
        /// <summary>A glide's speed, with its high bit set once it is on its way.</summary>
        public byte Glide;
        public ushort Bend, Step, Detune;
        public byte VibratoAt, VibratoFrames, VibratoWidth, VibratoCount;

        // The pulse width.
        public PulseState OwnPulse, SecondPulse;
        public byte PulseTurn, PulseTurnTime, SecondsTurn;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Common
    {
        public byte VoicesOn, Call, Frame;
        /// <summary>The frames left of the beat, and how many are left when the next row is read.</summary>
        public sbyte Beat;
        public byte ReadsAt;
        /// <summary>A tempo program's number, or a tempo with its high bit set.</summary>
        public byte Tempo, TempoAt;
        public byte Transpose;
        public byte Volume, FadeSpeed, FadeWait, FadeVoices;
        public byte FilterProgram, FilterPhase, FilterSpeed, FilterSound, Cutoff, HeldCutoff;
        public sbyte FilterWait;
        public bool FilterReturns;
        public byte FilterVoices, FilterOwnVoices, Resonance, FilterMode;
    }

    protected override void Start(byte[] ram, int song)
    {
        if (SdiSongFile.TracksOf(ram, song) is not { } tracks)
            return;
        for (int register = 0x14; register >= 0; register--)
            Write(ram, register, 0);
        Write(ram, 0x15, 7);

        CommonIn(ram) = new Common
        {
            VoicesOn = ram[SdiSongFile.VoicesOn + song],
            FadeVoices = ram[SdiSongFile.VoicesOn + song],
            Tempo = ram[Tempo + song],
            Beat = 1,
            ReadsAt = 1,
            Volume = (byte)(ram[Volume + song] & 0x0F),
            FadeSpeed = (byte)(ram[Volume + song] & 0xF0),
            FadeWait = (byte)(ram[Volume + song] & 0xF0),
            FilterSpeed = (byte)(ram[FilterStart + song] & 0x0F),
            FilterOwnVoices = (byte)(ram[FilterStart + song] >> 4),
        };
        var voices = VoicesIn(ram);
        for (int x = 0; x < voices.Length; x++)
        {
            voices[x] = new Voice
            {
                Song = (ushort)tracks[x],
                Track = (ushort)tracks[x],
                Repeats = 1,
                Gate = GateOff,
                LastSound = GateOff,
                Release = x == Conductor ? (byte)0 : None,
                NextArpeggio = None,
                Arpeggio = None,
            };
        }
    }

    protected override void Play(byte[] ram)
    {
        var voices = VoicesIn(ram);
        ref var common = ref CommonIn(ram);
        bool whole = common.Call == 0;
        common.Call = (byte)((common.Call + 1) % CallsPerFrame);
        if (whole)
        {
            PlayFrame(ram, voices, ref common);
            return;
        }
        for (int x = Conductor - 1; x >= 0; x--)
        {
            if (common.VoicesOn != 0 && (ram[FastVoices] & (1 << x)) != 0)
            {
                PulseStep(ram, ref voices[x], x);
                WaveStep(ram, ref voices[x], x);
            }
        }
    }

    /// <summary>The voices, the conductor last.</summary>
    private Span<Voice> VoicesIn(byte[] ram) => Memory<Voice>(ram, 0, SdiSongFile.Voices);

    private ref Common CommonIn(byte[] ram) => ref Memory<Common>(ram, Unsafe.SizeOf<Voice>() * SdiSongFile.Voices, 1)[0];

    private void PlayFrame(byte[] ram, Span<Voice> voices, ref Common common)
    {
        if (common.VoicesOn == 0)
        {
            for (int x = 0; x < Conductor; x++)
                Write(ram, (x * 7) + 4, 0);
        }
        else
        {
            Conduct(ram, voices, ref common);
            for (int x = Conductor - 1; x >= 0; x--)
                PlayVoice(ram, ref voices[x], x, ref common);
        }
        common.Frame = (byte)((common.Frame + 1) & 3);
        FadeIn(ref common);
        FilterStep(ram, ref common);
        Write(ram, 0x17, common.FilterVoices | common.FilterOwnVoices | common.Resonance);
        Write(ram, 0x18, common.Volume | common.FilterMode);
        NextFrame(ram, ref common);
    }

    // ------------------------------------------------------------------ the song

    /// <summary>The conductor's part of a beat: what its row says of the filter on the beat, and its tempo
    /// and transpose as the row is read, for the notes that are read after it.</summary>
    private static void Conduct(byte[] ram, Span<Voice> voices, ref Common common)
    {
        ref var conductor = ref voices[Conductor];
        if (common.Beat == 0)
        {
            common.HeldCutoff = (byte)(conductor.Release << 4);
            byte program = conductor.NextGlide;
            if (program < 0x80)
            {
                conductor.NextGlide = None;
                if (program == 0)
                {
                    for (int x = 0; x < Conductor; x++)
                        voices[x].FilterProgram = 0;
                }
                else
                {
                    StartFilter(ref common, program >> 2, None);
                }
            }
        }
        else if (common.Beat == common.ReadsAt)
        {
            const byte noTempo = 0x7F;
            conductor.NextArpeggio = noTempo;
            if (ReadRow(ram, ref conductor, Conductor, ref common, out byte note, out _) && note != Nothing)
                conductor.NextNote = (byte)(note & 0x7F);
            if ((common.VoicesOn & 0x80) == 0)
            {
                (conductor.NextNote, conductor.Transpose, common.Transpose) = (0, 0, 0);
                return;
            }
            // A command that asks a voice for a sound is a tempo here, or one of the filter's modes.
            byte command = conductor.NextArpeggio;
            if (command is >= 0x40 and < noTempo)
                common.FilterMode = (byte)(command << 3);
            else if (command != noTempo)
                (common.Tempo, common.TempoAt) = (command < 0x80 ? (byte)(command >> 1) : command, 0);
            common.Transpose = (byte)(conductor.NextNote + conductor.Transpose);
        }
    }

    /// <summary>The next row of <paramref name="voice"/>'s song: its command carried out, and its note.
    /// False for an empty one.</summary>
    /// <param name="filters">The row's note only says whether the filter has the voice.</param>
    private static bool ReadRow(byte[] ram, ref Voice v, int voice, ref Common common, out byte note, out bool filters)
    {
        if (v.Row == 0)
            NextSequence(ram, ref v);
        byte on = voice == Conductor ? (byte)0x80 : (byte)(1 << voice);
        if (v.Sequence >= 0x80)
            common.VoicesOn &= (byte)~on;
        int rows = Sequences + ((v.Sequence & 0x7F) * SequenceLength);
        byte command = At(ram, rows + v.Row);
        note = At(ram, rows + (byte)(v.Row + 1));
        filters = false;
        v.NextWaveBits = None;
        v.Row += 2;
        if (At(ram, rows + v.Row) == 0)
            v.Row = 0;
        if ((command == Nothing && note == Nothing) || (common.VoicesOn & on) == 0)
            return false;
        switch (command)
        {
            case >= 0xF0:
                v.Release = (byte)(command & 0x0F);
                break;
            case >= 0xC0:
                v.NextArpeggio = (byte)((command & 0x3F) * 2);
                SetSound(ref v, ram[ArpeggioStarts + 1 + v.NextArpeggio]);
                break;
            case >= 0xA0:
                v.NextGlide = (byte)((command & 0x1F) << 2);
                filters = v.NextGlide == 0;
                break;
            case >= 0x80:
                v.NextArpeggio = command;
                v.NextWaveBits = (byte)(command & 0x3F);
                SetSound(ref v, command);
                break;
        }
        return true;
    }

    private static void SetSound(ref Voice v, byte sound)
    {
        v.Sound = v.FilterProgram = (byte)(sound & 0x3F);
        v.WaveBits = v.Sustain = 0;
    }

    /// <summary>On to the voice's next sequence - or the same once more - by its track: a transpose, or how
    /// many times more to play, before a sequence's number; a stop or a jump, to so far from where the song
    /// starts, at its end.</summary>
    private static void NextSequence(byte[] ram, ref Voice v)
    {
        if (v.Repeats-- == 0)
        {
            v.Repeats = 0;
            v.Track++;
        }
        const byte stop = 0xF7, repeats = 0xC0, noTranspose = 0xA0;
        byte stops = 0, value = ram[v.Track];
        if (value >= stop)
        {
            stops = value == stop ? (byte)0x80 : (byte)0;
            v.Track = (ushort)(v.Song + (value == stop ? 0 : (value & 7) << 8) + At(ram, v.Track + 1));
            value = ram[v.Track];
        }
        if (value >= repeats)
        {
            v.Repeats = (byte)(value & 0x3F);
            value = ram[++v.Track];
        }
        if (value >= 0x80)
        {
            v.Transpose = (byte)(value - noTranspose);
            value = ram[++v.Track];
        }
        v.Sequence = (byte)(value | stops);
    }

    // ------------------------------------------------------------------ a voice

    private void PlayVoice(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        if (v.GateFrames != 0 && --v.GateFrames == 0)
            v.Gate = GateOff;
        if (common.Beat == 0)
        {
            Beat(ram, ref v, voice, ref common);
        }
        else if (common.Beat == common.ReadsAt)
        {
            v.NextGlide = 0;
            if (ReadRow(ram, ref v, voice, ref common, out byte note, out bool filters))
            {
                Prepare(ram, ref v, voice, ref common, note, filters);
            }
            else
            {
                v.NextNote = Nothing;
                GoOn(ram, ref v, voice, common.Frame);
            }
        }
        else
        {
            GoOn(ram, ref v, voice, common.Frame);
        }
    }

    /// <summary>What a row does as it is read, before its beat: a release, or the sound that is playing taken
    /// off for the one to come.</summary>
    private void Prepare(byte[] ram, ref Voice v, int voice, ref Common common, byte note, bool filters)
    {
        int sid = voice * 7;
        bool ties = note >= 0x80;
        int tone = note & 0x7F;
        if (note == Nothing)
        {
            v.NextNote = Nothing;
            if (v.Release < 0x80)
            {
                Write(ram, sid + 6, v.Release | v.SustainLevel);
                v.Gate = v.Release = GateOff;
            }
        }
        else if (filters)
        {
            v.NextNote = Nothing;
            common.FilterOwnVoices = (byte)((note & 1) != 0 ? common.FilterOwnVoices & ~(1 << voice) : common.FilterOwnVoices | (1 << voice));
        }
        else if (tone == 0)
        {
            v.NextNote = ties ? GateOff : GateOn;
        }
        else
        {
            v.NextNote = (byte)(tone + common.Transpose + v.Transpose);
            if (!ties || v.Release < 0x80)
            {
                if (ties)
                    (v.Attack, v.Sustain) = ((byte)(v.Release << 4), 0xF0);
                else if (v.Release < 0x80)
                    v.Sustain = (byte)(v.Release << 4);
                v.Release = None;
                v.Strikes = true;
                TakeOff(ram, ref v, sid);
                return;
            }
            if (v.NextWaveBits < 0x80)
                v.WaveBits = v.NextWaveBits;
        }
        WaveStep(ram, ref v, voice);
    }

    /// <summary>The sound that is playing taken off as the next one asks: not at all, let go, or silenced.</summary>
    private void TakeOff(byte[] ram, ref Voice v, int sid)
    {
        byte how = ram[GateTime + v.Sound];
        if ((how & 0x40) != 0)
            return;
        if ((how & 0x20) != 0)
        {
            Write(ram, sid + 6, 0x20 | (how >> 7));
            Write(ram, sid + 5, 0x0F);
        }
        v.Gate = GateOff;
        Write(ram, sid + 4, (v.Waveform & GateOff) | v.WaveBits);
    }

    /// <summary>The beat a row was read for.</summary>
    private void Beat(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        byte note = v.NextNote;
        if ((common.VoicesOn & (1 << voice)) == 0)
        {
            GoOn(ram, ref v, voice, common.Frame);
        }
        else if (note >= 0x80)
        {
            v.Gate = note;
            GoOn(ram, ref v, voice, common.Frame);
        }
        else if (note == Nothing)
        {
            if (v.NextGlide == 0)
            {
                GoOn(ram, ref v, voice, common.Frame);
                return;
            }
            // A glide without a note is a vibrato for the note that is playing.
            v.VibratoAt = (byte)(v.NextGlide >> 2);
            v.VibratoFrames = 0;
            PitchStep(ram, ref v, voice, common.Frame);
        }
        else
        {
            v.Glide = v.NextGlide;
            if (v.Glide != 0)
                v.Target = note;
            else
                (v.Note, v.Bend) = (note, 0);
            v.VibratoFrames = 0;
            v.Arpeggio = v.NextArpeggio;
            if (v.Arpeggio < 0x80)
                (v.ArpeggioTime, v.ArpeggioAt) = (v.Arpeggio, ram[ArpeggioStarts + v.Arpeggio]);
            if (v.Strikes)
                Strike(ram, ref v, voice, ref common);
            else
                WaveStep(ram, ref v, voice);
        }
    }

    /// <summary>A sound started from its beginning.</summary>
    private void Strike(byte[] ram, ref Voice v, int voice, ref Common common)
    {
        int sid = voice * 7, sound = v.Sound;
        int release = ram[SustainRelease + sound];
        if (v.Sustain != 0)
            release = (release & 0x0F) | v.Sustain;
        v.Gate = GateOn;
        v.SustainLevel = (byte)(release & 0xF0);
        Write(ram, sid + 6, v.SustainLevel | 0x0F);
        Write(ram, sid + 4, v.Waveform | 1);
        v.Detune = (ushort)((ram[DetuneHigh + sound] << 8) | ram[DetuneLow + sound]);
        v.GateFrames = (byte)((ram[GateTime + sound] & 0x1F) << 1);

        // The filter's program, or for 0 the voice out of the filter; from $80 only as the sound is asked
        // for, not with each of its notes.
        if (v.FilterProgram < 0x80)
        {
            v.FilterProgram = ram[Filter + sound];
            if ((v.FilterProgram & 0x7F) != 0)
            {
                StartFilter(ref common, v.FilterProgram & 0x7F, (byte)sound);
                common.FilterVoices |= (byte)(1 << voice);
            }
            else if (v.FilterProgram == 0)
            {
                common.FilterVoices &= (byte)~(1 << voice);
            }
        }
        v.VibratoAt = ram[Vibrato + sound];
        StartPulse(ram, ref v, sid, ram[Pulse + sound]);

        int attack = v.Attack != 0 ? v.Attack : v.Sustain != 0 ? 0 : ram[AttackDecay + sound];
        if (v.Attack != 0)
            v.Attack = v.Sustain = v.GateFrames = 0;
        Write(ram, sid + 5, attack);
        Write(ram, sid + 6, release);
        v.Strikes = false;
        v.WaveHold = v.WaveRepeats = 0;
        v.LastSound = (byte)sound;

        // The first step of its waveforms, a plain one.
        byte wave = ram[Waves + ram[FirstWave + sound]], played = ram[WaveNotes + ram[FirstWave + sound]];
        v.Wave = (byte)(ram[FirstWave + sound] + 1);
        Write(ram, sid + 4, wave >= 0x90 ? wave & 0x7F : wave);
        int frequency = Frequency(played >= 0x80 ? played : played + v.Note) + v.Detune;
        Write(ram, sid + 1, frequency >> 8);
        Write(ram, sid, frequency);
    }

    /// <summary>A sound's pulse widths: a program, from $40 one that goes on through its next notes; from $80
    /// a width that stays; 0 for the width there is.</summary>
    private void StartPulse(byte[] ram, ref Voice v, int sid, byte pulse)
    {
        if (pulse is 0 or >= 0x80)
        {
            if (pulse != 0)
            {
                Write(ram, sid + 2, pulse & 0x7F);
                Write(ram, sid + 3, pulse & 0x7F);
                v.SecondPulse.Program = 0;
            }
            v.OwnPulse.Program |= 0x80;
            return;
        }
        if (pulse >= 0x40 && v.Sound == v.LastSound)
            return;
        v.SecondPulse.Program = 0;
        v.OwnPulse.Program = (byte)(pulse & 0x3F);
        v.OwnPulse.Phase = 0;
        byte width = ram[Pulses + (v.OwnPulse.Program * 4)];
        Write(ram, sid + 2, width);
        Write(ram, sid + 3, width);
    }

    /// <summary>A frame of the sound that is playing.</summary>
    private void GoOn(byte[] ram, ref Voice v, int voice, byte frame)
    {
        PulseStep(ram, ref v, voice);
        PitchStep(ram, ref v, voice, frame);
    }

    // ------------------------------------------------------------------ the pitch

    /// <summary>A note's frequency. Past the last the editor reads on in its table: the high byte is there
    /// the low one of the note 96 below.</summary>
    private static int Frequency(int note)
    {
        note &= 0x7F;
        return note < NoteCount ? Frequencies[note] : (byte)Frequencies[note - NoteCount] << 8;
    }

    /// <summary>How far a glide or vibrato of <paramref name="speed"/> goes in a frame from
    /// <paramref name="note"/>: further the higher the note.</summary>
    private static ushort StepFrom(int note, int speed)
    {
        int at = (note >> 1) + (speed & 0x7F);
        return (ushort)(at < NoteCount ? Frequencies[at] >> 8 : Frequencies[at & 0x1F]);
    }

    private void PitchStep(byte[] ram, ref Voice v, int voice, byte frame)
    {
        bool plain = false;
        if (v.Glide >= 0x80)
        {
            Glide(ref v);
        }
        else if (v.Glide != 0)
        {
            v.Step = StepFrom(v.Note, v.Glide);
            v.Glide |= 0x80;
        }
        else if (v.VibratoAt != 0)
        {
            plain = VibratoStep(ram, ref v, frame);
        }
        WaveStep(ram, ref v, voice, plain);
    }

    private static void Glide(ref Voice v)
    {
        int from = Frequency(v.Note), to = Frequency(v.Target);
        bool down = (ushort)(from + v.Bend) >= to;
        v.Bend = (ushort)(down ? v.Bend - v.Step : v.Bend + v.Step);
        // Whether it is at the note yet, or past it: worked out a byte at a time, the carries of the low bytes'
        // sum and comparison each going into the other's high byte - so that a glide so fast that it goes
        // below 0 has arrived too.
        int low = (from & 0xFF) + (v.Bend & 0xFF);
        int high = (byte)((from >> 8) + (v.Bend >> 8) + ((byte)low >= (byte)to ? 1 : 0));
        bool above = high - (to >> 8) - (low > 0xFF ? 0 : 1) >= 0;
        if (above != down)
            (v.Note, v.Glide, v.Bend) = (v.Target, 0, 0);
    }

    /// <summary>A frame of the vibrato: entries of three bytes, each for so many frames - $FF for good - with
    /// how wide and how fast it is; for 0 frames, or $FE and there it stays, a detune instead.</summary>
    /// <returns>Whether this frame has the note as it is, not bent nor detuned: an entry can ask for that in
    /// some of its frames.</returns>
    private static bool VibratoStep(byte[] ram, ref Voice v, byte frame)
    {
        // A vibrato without an end goes on through the entries after it, and there are not 128 of them: from there
        // on the editor is a byte off.
        int entry = Vibratos + (byte)((v.VibratoAt * 3) + (v.VibratoAt >> 7));
        byte frames = ram[entry], width = ram[entry + 1], speed = ram[entry + 2];
        if (v.VibratoFrames == 0)
        {
            v.Bend = 0;
            if (frames is 0 or 0xFE)
            {
                if (frames == 0)
                    v.VibratoAt++;
                v.Detune = (ushort)(width | (speed << 8));
                return false;
            }
            v.VibratoFrames = frames;
            v.VibratoWidth = (byte)(width & 0x7F);
            v.VibratoCount = (byte)((width & 0x80) | (v.VibratoWidth >> 1));
            v.Step = StepFrom(v.Note, speed);
            return false;
        }
        if (v.VibratoFrames != 0xFF && --v.VibratoFrames == 0)
            v.VibratoAt++;
        if (speed >= 0x80 && (speed & 3 & frame) == 0)
            return true;
        v.Bend = (ushort)(v.VibratoCount >= 0x80 ? v.Bend - v.Step : v.Bend + v.Step);
        // It turns, the high bit, when the count has run out.
        v.VibratoCount--;
        if ((v.VibratoCount & 0x40) != 0)
            v.VibratoCount = (byte)((v.VibratoCount ^ 0x7F) | v.VibratoWidth);
        return false;
    }

    // ------------------------------------------------------------------ the waveforms

    /// <summary>
    /// A step of the sound's program of waveforms and notes. Before the step's waveform may stand, in this
    /// order: a jump, one that is only taken so many times, how long to stay at the step, a new envelope, a
    /// second pulse program to take turns with, a number of times for the next jump, the cutoff's low bits,
    /// and a pulse width or a step of one.
    /// </summary>
    /// <param name="plain">The note as it is, not bent nor detuned.</param>
    private void WaveStep(byte[] ram, ref Voice v, int voice, bool plain = false)
    {
        int sid = voice * 7;
        byte at = v.Wave, wave = ram[Waves + at];
        while (wave == 0xFF)
        {
            bool over = v.WaveRepeats != 0 && --v.WaveRepeats == 0;
            at = over ? (byte)(at + 1) : ram[WaveNotes + at];
            wave = ram[Waves + at];
            if (!over)
                break;
        }
        if (wave == 0xFE)
        {
            v.WaveHold = ram[WaveNotes + at];
            v.Wave = ++at;
            wave = ram[Waves + at];
        }
        if (wave >= 0xFD)
        {
            // Not for a sound that has been let go.
            if ((v.Release & 1) != 0)
            {
                byte gate = ram[WaveNotes + at];
                v.GateFrames = (byte)(gate & 0x7F);
                if (gate < 0x80)
                    v.Gate = GateOn;
                Write(ram, sid + 5, ram[Waves + (byte)(at + 1)]);
                Write(ram, sid + 6, ram[WaveNotes + (byte)(at + 1)]);
            }
            at += 2;
            wave = ram[Waves + at];
        }
        if (wave == 0xFB)
        {
            v.SecondPulse.Program = ram[WaveNotes + at];
            v.SecondPulse.Phase = 0;
            v.PulseTurn = 1;
            at++;
            v.SecondsTurn = ram[Waves + at];
            v.PulseTurnTime = ram[WaveNotes + at];
            wave = ram[Waves + ++at];
        }
        if (wave == 0xFA)
        {
            v.WaveRepeats = ram[WaveNotes + at];
            wave = ram[Waves + ++at];
        }
        if (wave >= 0xF0)
        {
            Write(ram, 0x15, wave);
            wave = ram[Waves + ++at];
        }
        if (wave is >= 0xEB and <= 0xEE)
        {
            PulseWidth(ram, ref v.OwnPulse, sid, wave, ram[WaveNotes + at]);
            wave = ram[Waves + ++at];
        }

        // From $90 a waveform takes its note from the arpeggio when there is one, and is the one $80 below
        // it, but for the noises from $E2.
        bool arpeggio = wave >= 0x90 && v.Arpeggio < 0x80;
        if (wave is >= 0x90 and < 0xE2)
            wave &= 0x7F;
        v.Waveform = wave;
        Write(ram, sid + 4, (wave & v.Gate) | v.WaveBits);
        if (v.WaveHold != 0)
            v.WaveHold--;
        else
            v.Wave = (byte)(at + 1);

        int note = arpeggio ? ArpeggioStep(ram, ref v) : ram[WaveNotes + at];
        if (arpeggio || note < 0x80)
            note += v.Note;
        int frequency = Frequency(note) + (plain ? 0 : v.Bend + v.Detune);
        Write(ram, sid, frequency);
        Write(ram, sid + 1, frequency >> 8);
    }

    /// <summary>The arpeggio's note for this frame: each stays for a number of frames, and the last has its
    /// high bit set.</summary>
    private static int ArpeggioStep(byte[] ram, ref Voice v)
    {
        if (v.ArpeggioTime >= 0x40)
        {
            v.ArpeggioTime -= 0x40;
            return ram[Arpeggios + v.ArpeggioAt];
        }
        v.ArpeggioTime = ram[ArpeggioStarts + 1 + v.Arpeggio];
        byte note = ram[Arpeggios + v.ArpeggioAt++];
        if (note >= 0x80)
            v.ArpeggioAt = ram[ArpeggioStarts + v.Arpeggio];
        return note;
    }

    // ------------------------------------------------------------------ the pulse widths

    /// <summary>A pulse width in the program of waveforms: set for good, taken from, added to, or set for
    /// this frame.</summary>
    private void PulseWidth(byte[] ram, ref PulseState pulse, int sid, byte what, byte value)
    {
        int width = pulse.Low | (pulse.High << 8), before = pulse.High;
        switch (what)
        {
            case 0xEE:
                width = value | ((value & 0x0F) << 8);
                before = -1;
                break;
            case 0xED:
                width -= value;
                break;
            case 0xEC:
                width += value;
                break;
            default:
                Write(ram, sid + 2, value);
                Write(ram, sid + 3, value);
                return;
        }
        (pulse.Low, pulse.High) = ((byte)width, (byte)(width >> 8));
        Write(ram, sid + 2, pulse.Low);
        if (pulse.High != before)
            Write(ram, sid + 3, pulse.High);
    }

    /// <summary>
    /// A frame of the pulse program whose turn it is. An entry is four bytes: the width it starts from; the
    /// two limits it goes between, in steps of 256; how far each frame; and the entry after it, which with
    /// its high bit set follows after one way and not after there and back. Without limits it is a width for
    /// so many frames.
    /// </summary>
    private void PulseStep(byte[] ram, ref Voice v, int voice)
    {
        if (v.SecondPulse.Program != 0 && --v.PulseTurn == 0)
        {
            v.PulseTurn = v.PulseTurnTime;
            v.SecondsTurn ^= 1;
        }
        ref var pulse = ref v.OwnPulse;
        if (v.SecondPulse.Program != 0 && v.SecondsTurn != 0)
            pulse = ref v.SecondPulse;
        if (pulse.Program is 0 or >= 0x80)
            return;
        int entry = Pulses + ((pulse.Program & 0x3F) * 4);
        byte limits = ram[entry + 1], speed = ram[entry + 2], next = ram[entry + 3];
        if (pulse.Phase == 0)
        {
            pulse.Phase = 2;
            pulse.Wait = 0;
            // One from $40 goes on from the width there is.
            if (pulse.Program < 0x40)
            {
                if (limits == 0)
                    pulse.Wait = speed;
                pulse.Low = (byte)(ram[entry] & 0xF0);
                pulse.High = (byte)(ram[entry] & 0x0F);
            }
            else if (Sweep(ref pulse, limits, speed))
            {
                NextPulse(ref pulse, next);
            }
        }
        else if (pulse.Wait != 0 ? --pulse.Wait == 0 : Sweep(ref pulse, limits, speed))
        {
            NextPulse(ref pulse, next);
        }
        Write(ram, (voice * 7) + 2, pulse.Low);
        Write(ram, (voice * 7) + 3, pulse.High);
    }

    /// <summary>A step towards the limit that is ahead; whether it is reached.</summary>
    private static bool Sweep(ref PulseState pulse, byte limits, byte speed)
    {
        int first = limits >> 4, second = limits & 0x0F;
        int width = pulse.Low | (pulse.High << 8);
        bool reached;
        if ((pulse.Phase == 1) != (second >= first))
        {
            width += speed;
            reached = (byte)(width >> 8) >= Math.Max(first, second);
        }
        else
        {
            width -= speed;
            reached = width < Math.Min(first, second) << 8;
            if (reached)
                width += 0x100;
        }
        (pulse.Low, pulse.High) = (reached ? (byte)0 : (byte)width, (byte)(width >> 8));
        return reached;
    }

    private static void NextPulse(ref PulseState pulse, byte next)
    {
        if (next >= 0x80)
            pulse.Phase--;
        if (--pulse.Phase == 0)
            pulse.Program = (byte)(next & 0x7F);
    }

    // ------------------------------------------------------------------ what the voices share

    private static void FadeIn(ref Common common)
    {
        if (common.FadeSpeed == 0 || --common.FadeWait < 0x80)
            return;
        common.FadeWait = (byte)(common.FadeSpeed >> 1);
        common.VoicesOn = common.FadeVoices;
        if (common.Volume < 0x0F)
            common.Volume++;
        else
            common.FadeSpeed = 0;
    }

    private static void StartFilter(ref Common common, int program, byte sound)
    {
        common.FilterProgram = (byte)program;
        common.FilterSound = sound;
        common.FilterPhase = 0;
        common.FilterWait = 0;
    }

    /// <summary>A step of the filter's program, whose entries are as a pulse program's: the cutoff it starts
    /// from, its two limits in steps of 16, how far each step, and the entry after it. Without limits the
    /// cutoff stays, and the third byte is a mode and resonance rather than the sound's.</summary>
    private void FilterStep(byte[] ram, ref Common common)
    {
        if (common.HeldCutoff != 0)
        {
            common.FilterWait = 0;
            Write(ram, 0x16, common.HeldCutoff);
            return;
        }
        if (--common.FilterWait >= 0)
            return;
        common.FilterWait = (sbyte)common.FilterSpeed;
        if ((common.FilterProgram & 0x7F) == 0)
            return;
        int entry = Filters + (byte)(common.FilterProgram * 4);
        byte limits = ram[entry + 1], speed = ram[entry + 2], next = ram[entry + 3];
        if (common.FilterPhase == 0)
        {
            common.FilterPhase = 2;
            common.FilterReturns = false;
            if ((common.FilterProgram & 0x40) == 0)
            {
                if (common.FilterSound < 0x80)
                {
                    byte setting = limits == 0 && speed != 0 ? speed : ram[FilterSetting + common.FilterSound];
                    common.Resonance = (byte)(setting << 4);
                    common.FilterMode = (byte)(setting & 0xF0);
                }
                common.Cutoff = ram[entry];
            }
        }
        int first = limits & 0xF0, second = (limits & 0x0F) << 4;
        bool reached = true;
        if (limits != 0 && common.FilterReturns == (first >= second))
        {
            common.Cutoff += speed;
            reached = common.Cutoff >= Math.Max(first, second);
        }
        else if (limits != 0)
        {
            reached = common.Cutoff - speed < Math.Min(first, second);
            if (!reached)
                common.Cutoff -= speed;
        }
        if (reached)
        {
            if (next >= 0x80)
                common.FilterPhase--;
            if (--common.FilterPhase == 0)
                common.FilterProgram = next;
            common.FilterReturns = true;
        }
        Write(ram, 0x16, common.Cutoff);
    }

    /// <summary>A frame of the beat gone, and after its last the next beat's length: the tempo, or the next
    /// step of a tempo program, whose last has its high bit set.</summary>
    private static void NextFrame(byte[] ram, ref Common common)
    {
        if (common.VoicesOn == 0 || --common.Beat >= 0)
            return;
        byte tempo = common.Tempo;
        if (tempo < 0x80)
        {
            tempo = ram[TempoPrograms + (byte)(ram[TempoStarts + tempo] + common.TempoAt)];
            common.TempoAt = tempo >= 0x80 ? (byte)0 : (byte)(common.TempoAt + 1);
        }
        common.Beat = (sbyte)(tempo & 0x7F);
        common.ReadsAt = Math.Min((byte)2, (byte)common.Beat);
    }
}
