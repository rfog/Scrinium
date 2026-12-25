namespace Scrinium.Audio;

public static class AudioFileTypes
{
    static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".m4a", ".mp3", ".wav", ".flac", ".ogg", ".opus", ".aac", ".wma", ".mp4", ".m4b", ".aiff", ".aif", ".amr",
    };

    public static bool IsAudio(string path) => Extensions.Contains(Path.GetExtension(path));

    // Audio a rule or the web can transcribe: phone voice memos (m4a, WhatsApp's opus/ogg, Android's amr/3gp), recordings and the sound of a video
    static readonly HashSet<string> Transcribable = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".m4a", ".mp3", ".aac", ".ogg", ".oga", ".opus", ".flac", ".wma", ".webm", ".caf", ".amr", ".3gp", ".m4b", ".mp4", ".mov", ".mkv", ".aiff", ".aif",
    };

    public static bool IsTranscribable(string path) => Transcribable.Contains(Path.GetExtension(path));
}
