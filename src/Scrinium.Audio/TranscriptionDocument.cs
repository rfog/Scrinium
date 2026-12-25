using System.Globalization;
using System.Text;

namespace Scrinium.Audio;

/// <summary>The note a transcription becomes: a small YAML header, the heading, the summary when there is one, and Whisper's text.</summary>
public static class TranscriptionDocument
{
    public static string Build(string audioName, string origin, DateTime date, double seconds, string modelFile, string heading, string transcript, string summary)
    {
        var markdown = new StringBuilder()
            .Append("---\n")
            .Append("audio: \"").Append(audioName).Append("\"\n")
            .Append("origen: ").Append(origin).Append('\n')
            .Append("fecha: ").Append(date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append('\n')
            .Append("duracion: ").Append(TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"mm\:ss", CultureInfo.InvariantCulture)).Append('\n')
            .Append("modelo: ").Append(modelFile).Append('\n')
            .Append("---\n\n")
            .Append("# ").Append(heading).Append("\n\n");
        if (!string.IsNullOrWhiteSpace(summary)) markdown.Append("## Resumen\n\n").Append(summary.Trim()).Append("\n\n## Transcripción\n\n");
        markdown.Append(transcript.Trim()).Append('\n');
        return markdown.ToString();
    }
}
