namespace Anaquel.Mac;

internal sealed class AudioSettings
{
    public string InputFolder { get; set; } = "";
    public string ProcessedFolder { get; set; } = "";
    public bool CleanNoise { get; set; } = true;
    public bool Transcribe { get; set; } = true;
    public bool UseWhisperGpu { get; set; } = true;
    public bool Summarize { get; set; } = true;
    public bool CacheCleanAudio { get; set; } = true;
    public string Language { get; set; } = "es";
    public string WhisperModelFile { get; set; } = "ggml-large-v3-turbo.bin";
    public string ToolsFolder { get; set; } = "";
    public string SummaryPrompt { get; set; } = "";
    /// <summary>Audio notes recorded in Anaquel are transcribed with Whisper into a .md next to them (same key as Anaquel for Windows).</summary>
    public bool TranscribeNotes { get; set; } = true;
    /// <summary>The transcription of an audio note also gets an AI summary before the text.</summary>
    public bool SummarizeNotes { get; set; }

    public AudioSettings Copy() => (AudioSettings)MemberwiseClone();
}
