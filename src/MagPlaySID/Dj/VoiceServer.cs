using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace MagPlaySid.Dj;

/// <summary>
/// The DJ voice's own process - MagPlaySID started again with --voice - which speaks for the window:
/// a line of text in on its standard input, the voice's samples out on its standard output. The
/// engine's libraries are loaded here and nowhere else, so one that fails, or brings its process
/// down, takes nothing of the music with it. It ends when its input does - the window gone.
/// </summary>
internal static class VoiceServer
{
    /// <summary>Marks each answer, so one that is not - a library writing to the output - is known.</summary>
    public const int Magic = 0x4A44504D;

    public const string Argument = "--voice";

    /// <summary>Runs the voice with the engine in <paramref name="engine"/> and the voice in
    /// <paramref name="voice"/> - <c>--voice engine voice</c> - till its input ends.</summary>
    public static int Run(string[] args)
    {
        var output = Console.OpenStandardOutput();
        var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        Speaker? speaker = null;
        string? failed = null;
        try
        {
            speaker = new Speaker(args[1], args[2]);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
                                       or IOException or InvalidOperationException or IndexOutOfRangeException or JsonException)
        {
            failed = ex.Message;
        }

        for (string? line; (line = input.ReadLine()) is not null;)
        {
            float[]? samples = null;
            string? why = failed;
            if (speaker is not null)
            {
                try
                {
                    samples = speaker.Say(line);
                }
                catch (InvalidOperationException ex)
                {
                    why = ex.Message;
                }
            }
            Answer(output, samples, speaker?.SampleRate ?? 0, why);
        }
        return 0;
    }

    /// <summary>The answer: the magic number, the number of samples - -1 for none - and the rate, then
    /// the samples as 32-bit floats, or why there are none as UTF-8 with its length before it.</summary>
    private static void Answer(Stream output, float[]? samples, int rate, string? why)
    {
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write(samples?.Length ?? -1);
            writer.Write(rate);
            if (samples is not null)
                writer.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
            else
            {
                var text = Encoding.UTF8.GetBytes(why ?? "the voice could not say it");
                writer.Write(text.Length);
                writer.Write(text);
            }
        }
        bytes.Position = 0;
        bytes.CopyTo(output);
        output.Flush();
    }

    /// <summary>The engine and the voice, loaded: text in, samples out.</summary>
    private sealed class Speaker
    {
        private readonly IntPtr _tts;
        private readonly Native _native;
        private readonly string _espeakVoice;

        public int SampleRate { get; }

        public Speaker(string engine, string voice)
        {
            _native = new Native(engine);
            if (_native.PhonemizeInitialize(Utf8(Path.Combine(voice, "espeak-ng-data"))) < 0)
                throw new InvalidOperationException("espeak-ng's data could not be read");

            // The voice's own settings, as Piper keeps them beside it.
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(voice, "en_US-ljspeech-medium.onnx.json")));
            var inference = json.RootElement.TryGetProperty("inference", out var i) ? i : default;
            float Setting(string name, float usual) =>
                inference.ValueKind == JsonValueKind.Object && inference.TryGetProperty(name, out var v) && v.TryGetSingle(out var f) ? f : usual;
            _espeakVoice = "en-us";

            var strings = new List<IntPtr>();
            IntPtr Keep(string text)
            {
                var p = Marshal.StringToCoTaskMemUTF8(text);
                strings.Add(p);
                return p;
            }
            try
            {
                var config = new OfflineTtsConfig();
                config.Model.Vits.Model = Keep(Path.Combine(voice, "en_US-ljspeech-medium.onnx"));
                config.Model.Vits.Tokens = Keep(Path.Combine(voice, "tokens.txt"));
                config.Model.Vits.NoiseScale = Setting("noise_scale", 0.667f);
                config.Model.Vits.NoiseScaleW = Setting("noise_w", 0.8f);
                config.Model.Vits.LengthScale = Setting("length_scale", 1f);
                // One thread: the voice is the background's work, the music comes first.
                config.Model.NumThreads = 1;
                config.Model.Provider = Keep("cpu");
                config.MaxNumSentences = 1;
                config.SilenceScale = 0.2f;
                _tts = _native.CreateOfflineTts(ref config);
            }
            finally
            {
                foreach (var p in strings)
                    Marshal.FreeCoTaskMem(p);
            }
            if (_tts == IntPtr.Zero)
                throw new InvalidOperationException("the voice could not be loaded");
            SampleRate = _native.OfflineTtsSampleRate(_tts);
        }

        public float[] Say(string text)
        {
            // The text as phonemes, sentence by sentence - espeak-ng's, as Piper's voices were trained on.
            var result = _native.PhonemizeText(Utf8(text), Utf8(_espeakVoice));
            if (result == IntPtr.Zero)
                throw new InvalidOperationException("the text could not be turned into phonemes");
            var codepoints = new List<int>();
            var lengths = new List<int>();
            try
            {
                int sentences = _native.PhonemizeResultGetNumSentences(result);
                for (int s = 0; s < sentences; s++)
                {
                    int count = _native.PhonemizeResultGetNumPhonemes(result, s);
                    var phonemes = _native.PhonemizeResultGetPhonemes(result, s);
                    if (count <= 0 || phonemes == IntPtr.Zero)
                        continue;
                    var these = new int[count];
                    Marshal.Copy(phonemes, these, 0, count);
                    codepoints.AddRange(these);
                    lengths.Add(count);
                }
            }
            finally
            {
                _native.PhonemizeDestroyResult(result);
            }
            if (lengths.Count == 0)
                return [];

            var points = GCHandle.Alloc(codepoints.ToArray(), GCHandleType.Pinned);
            var lens = GCHandle.Alloc(lengths.ToArray(), GCHandleType.Pinned);
            var empty = Marshal.StringToCoTaskMemUTF8("");
            try
            {
                var config = new GenerationConfig
                {
                    SilenceScale = 0.2f,
                    Speed = 1,
                    PhonemeCodepoints = points.AddrOfPinnedObject(),
                    PhonemeCodepointsLens = lens.AddrOfPinnedObject(),
                    PhonemeCodepointsNumSentences = lengths.Count,
                };
                var audio = _native.OfflineTtsGenerateWithConfig(_tts, empty, ref config, IntPtr.Zero, IntPtr.Zero);
                if (audio == IntPtr.Zero)
                    throw new InvalidOperationException("the voice could not say it");
                try
                {
                    var generated = Marshal.PtrToStructure<GeneratedAudio>(audio);
                    var samples = new float[Math.Max(0, generated.N)];
                    if (samples.Length > 0)
                        Marshal.Copy(generated.Samples, samples, 0, samples.Length);
                    return samples;
                }
                finally
                {
                    _native.DestroyOfflineTtsGeneratedAudio(audio);
                }
            }
            finally
            {
                points.Free();
                lens.Free();
                Marshal.FreeCoTaskMem(empty);
            }
        }

        private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + '\0');
    }

    /// <summary>The engine's functions, from its libraries loaded by their full paths: ONNX Runtime
    /// first, so sherpa-onnx finds that one and not another the system may have.</summary>
    private sealed class Native
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int InitializeFn(byte[] dataDir);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr TextFn(byte[] text, byte[] voice);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int CountFn(IntPtr result);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int CountOfFn(IntPtr result, int sentence);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr PhonemesFn(IntPtr result, int sentence);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void DestroyFn(IntPtr p);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr CreateFn(ref OfflineTtsConfig config);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int RateFn(IntPtr tts);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr GenerateFn(IntPtr tts, IntPtr text, ref GenerationConfig config, IntPtr callback, IntPtr arg);

        public readonly InitializeFn PhonemizeInitialize;
        public readonly TextFn PhonemizeText;
        public readonly CountFn PhonemizeResultGetNumSentences;
        public readonly CountOfFn PhonemizeResultGetNumPhonemes;
        public readonly PhonemesFn PhonemizeResultGetPhonemes;
        public readonly DestroyFn PhonemizeDestroyResult;
        public readonly CreateFn CreateOfflineTts;
        public readonly RateFn OfflineTtsSampleRate;
        public readonly GenerateFn OfflineTtsGenerateWithConfig;
        public readonly DestroyFn DestroyOfflineTtsGeneratedAudio;

        public Native(string engine)
        {
            string Lib(string name) => Path.Combine(engine, OperatingSystem.IsWindows() ? $"{name}.dll"
                : OperatingSystem.IsMacOS() ? $"lib{name}.dylib" : $"lib{name}.so");
            NativeLibrary.Load(Lib("onnxruntime"));
            var sherpa = NativeLibrary.Load(Lib("sherpa-onnx-c-api"));
            var phonemize = NativeLibrary.Load(Lib("piper_phonemize_core"));
            T Get<T>(IntPtr lib, string name) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));
            PhonemizeInitialize = Get<InitializeFn>(phonemize, "PiperPhonemizeInitialize");
            PhonemizeText = Get<TextFn>(phonemize, "PiperPhonemizeText");
            PhonemizeResultGetNumSentences = Get<CountFn>(phonemize, "PiperPhonemizeResultGetNumSentences");
            PhonemizeResultGetNumPhonemes = Get<CountOfFn>(phonemize, "PiperPhonemizeResultGetNumPhonemes");
            PhonemizeResultGetPhonemes = Get<PhonemesFn>(phonemize, "PiperPhonemizeResultGetPhonemes");
            PhonemizeDestroyResult = Get<DestroyFn>(phonemize, "PiperPhonemizeDestroyResult");
            CreateOfflineTts = Get<CreateFn>(sherpa, "SherpaOnnxCreateOfflineTts");
            OfflineTtsSampleRate = Get<RateFn>(sherpa, "SherpaOnnxOfflineTtsSampleRate");
            OfflineTtsGenerateWithConfig = Get<GenerateFn>(sherpa, "SherpaOnnxOfflineTtsGenerateWithConfig");
            DestroyOfflineTtsGeneratedAudio = Get<DestroyFn>(sherpa, "SherpaOnnxDestroyOfflineTtsGeneratedAudio");
        }
    }

    // sherpa-onnx 2.0.3's c-api.h, field for field. Only the VITS model's are filled in; the others
    // are left zero, as the header asks.

    [StructLayout(LayoutKind.Sequential)]
    private struct VitsConfig
    {
        public IntPtr Model, Lexicon, Tokens, DataDir;
        public float NoiseScale, NoiseScaleW, LengthScale;
        public IntPtr DictDir;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MatchaConfig
    {
        public IntPtr AcousticModel, Vocoder, Lexicon, Tokens, DataDir;
        public float NoiseScale, LengthScale;
        public IntPtr DictDir;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KokoroConfig
    {
        public IntPtr Model, Voices, Tokens, DataDir;
        public float LengthScale;
        public IntPtr DictDir, Lexicon, Lang;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KittenConfig
    {
        public IntPtr Model, Voices, Tokens, DataDir;
        public float LengthScale;
        public IntPtr Lexicon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ZipvoiceConfig
    {
        public IntPtr Tokens, Encoder, Decoder, Vocoder, DataDir, Lexicon;
        public float FeatScale, TShift, TargetRms, GuidanceScale;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PocketConfig
    {
        public IntPtr LmFlow, LmMain, Encoder, Decoder, TextConditioner, VocabJson, TokenScoresJson;
        public int VoiceEmbeddingCacheCapacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SupertonicConfig
    {
        public IntPtr DurationPredictor, TextEncoder, VectorEstimator, Vocoder, TtsJson, UnicodeIndexer, VoiceStyle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ModelConfig
    {
        public VitsConfig Vits;
        public int NumThreads;
        public int Debug;
        public IntPtr Provider;
        public MatchaConfig Matcha;
        public KokoroConfig Kokoro;
        public KittenConfig Kitten;
        public ZipvoiceConfig Zipvoice;
        public PocketConfig Pocket;
        public SupertonicConfig Supertonic;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OfflineTtsConfig
    {
        public ModelConfig Model;
        public IntPtr RuleFsts;
        public int MaxNumSentences;
        public IntPtr RuleFars;
        public float SilenceScale;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GenerationConfig
    {
        public float SilenceScale;
        public float Speed;
        public int Sid;
        public IntPtr ReferenceAudio;
        public int ReferenceAudioLen;
        public int ReferenceSampleRate;
        public IntPtr ReferenceText;
        public int NumSteps;
        public IntPtr Extra;
        public IntPtr PhonemeCodepoints;
        public IntPtr PhonemeCodepointsLens;
        public int PhonemeCodepointsNumSentences;
        public IntPtr Tokens;
        public IntPtr TokensLens;
        public int TokensNumSentences;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GeneratedAudio
    {
        public IntPtr Samples;
        public int N;
        public int SampleRate;
    }
}
