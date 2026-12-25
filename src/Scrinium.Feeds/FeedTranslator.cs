using Scrinium.Ai;

namespace Scrinium.Feeds;

/// <param name="Entry">The entry with its title and text in Spanish and the closing note; the images and markup are the original's.</param>
public sealed class FeedTranslation
{
    public FeedTranslation(FeedEntry entry, string language, string provider, int untranslated)
    {
        Entry = entry; Language = language; Provider = provider; Untranslated = untranslated;
    }

    public FeedEntry Entry { get; }
    /// <summary>The detected original language, in Spanish ("inglés").</summary>
    public string Language { get; }
    public string Provider { get; }
    /// <summary>Segments the model could not translate reliably; they stay in the original language.</summary>
    public int Untranslated { get; }
}

/// <param name="Result">Null when nothing was translated (then <see cref="Status"/> says why).</param>
public sealed class FeedTranslationOutcome
{
    public FeedTranslationOutcome(FeedTranslation result, string status) { Result = result; Status = status; }
    public FeedTranslation Result { get; }
    public string Status { get; }
}

/// <summary>
/// Translates a feed entry to Spanish. Only the text nodes of the HTML go to the model (numbered, in order); the
/// answer is put back node by node, so images, links and layout are untouched.
/// </summary>
public static class FeedTranslator
{
    public static async Task<FeedTranslationOutcome> TranslateAsync(
        ILlmClient client, string model, string template, double configuredTemperature, FeedEntry entry, CancellationToken ct,
        Action<string> progress = null, Action<string> log = null, string resumeFolder = null)
    {
        try
        {
            var document = HtmlTextSegments.Parse(entry.ContentHtml);
            if (document.Segments.Sum(s => s.Length) < 80)
                return new FeedTranslationOutcome(null, "Hay muy poco texto para traducir. Descarga antes el artículo completo.");

            // The title travels as the first segment, so it is translated in the same context as the text.
            var all = new List<string> { entry.Title };
            all.AddRange(document.Segments);

            var run = await TranslateSegmentsAsync(client, model, template, configuredTemperature, all, ct, progress, log, resumeFolder);
            if (run.Translated == null) return new FeedTranslationOutcome(null, run.Failure);
            var translated = run.Translated;
            var language = run.Language;
            var provider = run.Provider;
            var untranslated = run.Untranslated;

            for (var i = 1; i < all.Count; i++)
            {
                if (!string.IsNullOrEmpty(translated[i])) document.Replace(i - 1, translated[i]);
            }

            var title = !string.IsNullOrEmpty(translated[0]) ? translated[0].Replace('\n', ' ').Trim() : entry.Title;
            var result = entry.WithTitleAndContent(title, document.ToHtml() + FeedTranslationPrompt.BuildNote(language, provider));
            var status = "Traducido del " + language + " con " + provider + "."
                         + (untranslated > 0 ? " " + untranslated + " fragmento(s) se han quedado sin traducir." : "");
            return new FeedTranslationOutcome(new FeedTranslation(result, language, provider, untranslated), status);
        }
        catch (LlmException ex)
        {
            return new FeedTranslationOutcome(null, "Error de la IA: " + ex.Message);
        }
    }

    /// <summary>The outcome of translating a list of segments: one translation per segment (null or empty = left as it was), or the reason there is none.</summary>
    public sealed class SegmentsResult
    {
        public string[] Translated { get; set; }
        public string Language { get; set; }
        public string Provider { get; set; }
        public int Untranslated { get; set; }
        public string Failure { get; set; }
        public bool UsedFallback { get; set; }
    }

    /// <summary>
    /// Translates the segments to Spanish, in order (<see cref="SegmentTranslator"/>). Shared by feed articles and by whole documents (html, text, Markdown).
    /// </summary>
    /// <param name="resumeFolder">Where the progress is kept, so a translation that stops goes on where it was; null keeps nothing.</param>
    /// <param name="language">When it is already known; null finds it out.</param>
    public static Task<SegmentsResult> TranslateSegmentsAsync(
        ILlmClient client, string model, string template, double configuredTemperature, List<string> all, CancellationToken ct,
        Action<string> progress = null, Action<string> log = null, string resumeFolder = null, string language = null) =>
        new SegmentTranslator(client, model, template, configuredTemperature, progress, log, ct).RunAsync(all, resumeFolder, language);

    /// <summary>The folder of a program's data where the translations in progress are kept.</summary>
    public static string ResumeFolder(string dataFolder) => Path.Combine(dataFolder, "Translations");

    internal static async Task<string> DetectLanguageAsync(ILlmClient client, string model, List<string> segments, CancellationToken ct)
    {
        var sample = string.Join(" ", segments);

        // Counting common words beats asking: a model tuned for translation may not answer a plain question at all.
        var guessed = LanguageGuess.Detect(sample.Length > 4_000 ? sample.Substring(0, 4_000) : sample);
        if (guessed != null) return guessed;

        sample = sample.Length > 800 ? sample.Substring(0, 800) : sample;
        var answer = await client.CompleteAsync(
            "Eres un detector de idiomas. Respondes solo con el nombre del idioma.",
            "Indica en qué idioma está escrito el siguiente texto. Responde únicamente con el nombre del idioma en español y en minúsculas " +
            "(por ejemplo: inglés, francés, alemán), sin nada más.\n\nTEXTO:\n" + sample,
            model, 0, ct);

        var line = answer.Trim().Split('\n')[0].Trim().Trim('.', '"', '\'', ' ', '«', '»');
        if (line.Length == 0 || line.Length > 30)
        {
            // A chatty answer: the first word is the language more often than not.
            line = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim('.', ',', '"') ?? "idioma original";
        }

        return line.ToLowerInvariant();
    }
}
