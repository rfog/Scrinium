using System.Globalization;
using System.Text;
using Scrinium.Feeds;
using Scrinium.Search;

namespace Scrinium.Core;

/// <summary>An episode to transcribe. <see cref="VideoId"/> is that of a YouTube video, or null.</summary>
public sealed record EpisodeAudio(string Title, string Show, string Link, DateTimeOffset? Published, string Description, double Duration, string AudioUrl, string VideoId);

/// <summary>The note the words of an episode become: the header the articles' notes have (so that «A PDF» and «Resumir» know where it comes from), the title and the text.</summary>
public static class EpisodeNote
{
    public static string FileStem(EpisodeAudio episode)
    {
        var name = string.Join(" - ", new[] { episode.Show, episode.Title }.Select(OneLine).Where(t => t.Length > 0));
        if (name.Length > 120) name = name[..120].TrimEnd();
        if (episode.Published is { } date) name = date.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " - " + name;
        return FileNames.Sanitize(name);
    }

    public static string Build(EpisodeAudio episode, string text, string source, double seconds)
    {
        var title = OneLine(episode.Title);
        var link = Uri.TryCreate(episode.Link, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri.AbsoluteUri : "";
        var note = new StringBuilder("---\n").Append("titulo: \"").Append(title.Replace("\"", "'")).Append("\"\n");
        if (link.Length > 0) note.Append("url: ").Append(link).Append('\n');
        if (OneLine(episode.Show).Length > 0) note.Append("fuente: ").Append(OneLine(episode.Show)).Append('\n');
        if (episode.Published is { } date) note.Append("publicado: ").Append(date.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('\n');
        if (seconds > 0) note.Append("duracion: ").Append(((long)seconds / 3600).ToString(CultureInfo.InvariantCulture)).Append(TimeSpan.FromSeconds(seconds).ToString(@"\:mm\:ss", CultureInfo.InvariantCulture)).Append('\n');
        note.Append("transcrito: ").Append(source).Append("\n---\n\n# ").Append(title).Append("\n\n");
        if (link.Length > 0) note.Append("Fuente:  \n<").Append(link).Append(">\n\n");
        return note.Append(Paragraphs(text)).Append('\n').ToString();
    }

    const int LongParagraph = 600;

    /// <summary>Whisper only starts a paragraph after a pause, and people talking over each other leave none for an hour: a long one is cut at the end of a sentence.</summary>
    public static string Paragraphs(string text)
    {
        var all = new List<string>();
        foreach (var block in (text ?? "").Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var start = 0;
            for (var i = 0; i < block.Length - 1; i++)
                if (i - start >= LongParagraph && ".?!…".Contains(block[i]) && char.IsWhiteSpace(block[i + 1]) && i + 2 < block.Length && !char.IsLower(block[i + 2]))
                {
                    all.Add(block[start..(i + 1)].Trim());
                    start = i + 1;
                }
            all.Add(block[start..].Trim());
        }
        return string.Join("\n\n", all.Where(p => p.Length > 0));
    }

    /// <summary>The language of the episode's own notes for Whisper («es»), or «auto»: guessing it from the sound takes the first seconds, which are often music or an advert.</summary>
    public static string WhisperLanguage(string notes) => LanguageGuess.Detect(notes) switch
    {
        "español" => "es", "inglés" => "en", "francés" => "fr", "alemán" => "de", "italiano" => "it", "portugués" => "pt", "catalán" => "ca", _ => "auto",
    };

    static string OneLine(string text) => string.Join(" ", (text ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
}
