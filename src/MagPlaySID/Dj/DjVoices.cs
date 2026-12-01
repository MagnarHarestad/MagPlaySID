namespace MagPlaySid.Dj;

/// <summary>One voice the DJ can speak with: Piper's LJ Speech, or one of Kokoro's speakers.</summary>
/// <param name="Id">Kept in the settings: Kokoro's own name for the speaker - af_heart - or ljspeech.</param>
/// <param name="Speaker">Kokoro's speaker number in its voices.bin; 0 for LJ Speech.</param>
/// <param name="Accent">The espeak-ng voice its phonemes are made with: American or British.</param>
internal sealed record DjVoice(string Id, string Name, string About, bool Kokoro, int Speaker, string Accent)
{
    /// <summary>As the menu has it: its name and what it is.</summary>
    public string Shown => $"{Name} - {About}";
}

/// <summary>
/// The voices of Menu > DJ voice > Voice. LJ Speech comes with the engine; Kokoro's - Kokoro-82M
/// v1.0's English speakers, as packed by sherpa-onnx, speaker numbers as its page gives them - are
/// one more download, all of them at once.
/// </summary>
internal static class DjVoices
{
    public const string American = "en-us";

    /// <summary>espeak-ng's Received Pronunciation: its plain "en" is not the British Kokoro was taught.</summary>
    public const string British = "en-gb-x-rp";

    public static readonly DjVoice LjSpeech = new("ljspeech", "LJ", "the first voice, calm", false, 0, American);

    public static readonly DjVoice[] All =
    [
        LjSpeech,
        new("af_heart", "Heart", "American woman", true, 3, American),
        new("af_bella", "Bella", "American woman", true, 2, American),
        new("af_nicole", "Nicole", "American woman, soft", true, 6, American),
        new("af_sky", "Sky", "American woman", true, 10, American),
        new("af_nova", "Nova", "American woman", true, 7, American),
        new("am_puck", "Puck", "American man", true, 18, American),
        new("am_fenrir", "Fenrir", "American man, deep", true, 14, American),
        new("am_michael", "Michael", "American man", true, 16, American),
        new("am_adam", "Adam", "American man", true, 11, American),
        new("am_eric", "Eric", "American man", true, 13, American),
        new("am_echo", "Echo", "American man", true, 12, American),
        new("bf_emma", "Emma", "British woman", true, 21, British),
        new("bf_isabella", "Isabella", "British woman", true, 22, British),
        new("bm_george", "George", "British man", true, 26, British),
        new("bm_lewis", "Lewis", "British man", true, 27, British),
        new("bm_fable", "Fable", "British man", true, 25, British),
    ];

    /// <summary>The voice kept in the settings - LJ Speech for one not known, or one of Kokoro's while
    /// Kokoro is not downloaded.</summary>
    public static DjVoice Chosen(string? id) =>
        All.FirstOrDefault(v => v.Id == id) is { } voice && (!voice.Kokoro || VoiceFiles.KokoroInstalled) ? voice : LjSpeech;
}
