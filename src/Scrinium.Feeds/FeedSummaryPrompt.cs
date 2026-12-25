using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Scrinium.Feeds;

/// <summary>The prompt that summarises a feed entry, and the plain-text conversion of its HTML.</summary>
public static class FeedSummaryPrompt
{
    /// <summary>
    /// Used while the user has not customised it. Placeholders: {texto} (the article), {titulo}, {url} (original page),
    /// {fuente} (feed name) and {idioma}.
    /// </summary>
    public const string Default = """
        Resume el siguiente artículo en {idioma}.

        Título: {titulo}
        Fuente: {fuente}

        Responde ÚNICAMENTE con Markdown y esta estructura exacta:

        # <Título del artículo>

        > <Una sola frase con el resumen general del artículo.>

        ## Resumen detallado
        <Resumen detallado en varios párrafos: los argumentos, datos, nombres y conclusiones, siguiendo el orden del artículo.>

        Reglas: no inventes nada que no esté en el texto, no omitas ideas importantes y no añadas texto antes ni después del Markdown. Si hay fórmulas, escríbelas en LaTeX entre \( y \), o entre \[ y \] si van en su propia línea.

        TEXTO:
        {texto}
        """;

    static readonly Regex Placeholder = new Regex(@"\{(texto|titulo|url|fuente|idioma)\}", RegexOptions.Compiled);

    /// <summary>Fills the template. {texto} goes last so braces inside the article are never taken for placeholders.</summary>
    public static string Render(string template, FeedEntry entry, string text, string language)
    {
        var prompt = string.IsNullOrWhiteSpace(template) ? Default : template;

        // A template that forgot {texto} would send the model instructions with nothing to summarise.
        if (prompt.IndexOf("{texto}", StringComparison.Ordinal) < 0) prompt += "\n\nTEXTO:\n{texto}";

        // One pass: a title or an article that itself contains "{texto}" must not be taken for a placeholder.
        return Placeholder.Replace(prompt, m =>
        {
            switch (m.Groups[1].Value)
            {
                case "titulo": return entry.Title;
                case "url": return entry.Link ?? "";
                case "fuente": return entry.SourceName;
                case "idioma": return language;
                default: return text;
            }
        });
    }

    static readonly Regex Dropped = new Regex(@"<(script|style|noscript)\b.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex BlockEnd = new Regex(@"</(p|div|h[1-6]|tr|blockquote|section|article|ul|ol|table|figure)\s*>|<br\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex ListItem = new Regex(@"<li\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Tags = new Regex(@"<[^>]+>", RegexOptions.Compiled);
    static readonly Regex Blanks = new Regex(@"[ \t ]+", RegexOptions.Compiled);
    static readonly Regex ManyNewlines = new Regex(@"\n\s*\n\s*\n+", RegexOptions.Compiled);

    /// <summary>Readable text of an HTML fragment: paragraphs and list items on their own lines, no markup.</summary>
    public static string ToPlainText(string html)
    {
        var text = Dropped.Replace(html, " ");
        text = ListItem.Replace(text, "\n- ");
        text = BlockEnd.Replace(text, "\n\n");
        text = Tags.Replace(text, "");
        text = WebUtility.HtmlDecode(text);
        text = Blanks.Replace(text, " ");
        text = string.Join("\n", text.Replace("\r", "").Split('\n').Select(l => l.Trim()));
        return ManyNewlines.Replace(text, "\n\n").Trim();
    }

    // Markdown only turns bare http addresses into links: a scrinium:// one has to be written as <scrinium://…>, unless the model already made it a link
    static string ClickableDocumentLink(string markdown, string link)
    {
        if (string.IsNullOrEmpty(link) || !link.StartsWith("scrinium://", StringComparison.OrdinalIgnoreCase)) return markdown;
        return Regex.Replace(markdown, @"(?<![<(\[])" + Regex.Escape(link) + @"(?![>)\]])", _ => "<" + link + ">");
    }

    // Written by prompts saved before the links went to the end: the summary closes with the real ones
    static readonly Regex ModelUrlLine = new Regex(@"^[ \t]*\*\*URL:\*\*[ \t]*\S*[ \t]*\r?(\n|\z)", RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>The summary plus a small YAML header (title, URL, date, model), the links to the original and a provenance footer, ready to save as .md.</summary>
    public static string BuildDocument(string summaryMarkdown, FeedEntry entry, string providerName, string model)
    {
        var markdown = ManyNewlines.Replace(ModelUrlLine.Replace(StripCodeFence(summaryMarkdown), "").Replace("\r", ""), "\n\n").Trim();
        markdown = ClickableDocumentLink(markdown, entry.Link);

        var document = !string.IsNullOrEmpty(entry.Link) && entry.Link.StartsWith("scrinium://", StringComparison.OrdinalIgnoreCase) ? entry.Link : "";
        var page = !string.IsNullOrEmpty(entry.OriginalUrl) ? entry.OriginalUrl : document.Length == 0 ? entry.Link ?? "" : "";

        var builder = new StringBuilder();
        builder.AppendLine("---");
        builder.AppendLine("titulo: \"" + entry.Title.Replace("\"", "'") + "\"");
        if (page.Length > 0 || document.Length > 0) builder.AppendLine("url: " + (page.Length > 0 ? page : document));
        if (page.Length > 0 && document.Length > 0) builder.AppendLine("documento: " + document);
        builder.AppendLine("fuente: " + entry.SourceName);
        if (entry.Published.HasValue) builder.AppendLine("publicado: " + entry.Published.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        builder.AppendLine("generado: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        builder.AppendLine("modelo: " + providerName + " / " + model);
        builder.AppendLine("---");
        builder.AppendLine();
        builder.AppendLine(markdown);
        builder.AppendLine();
        if (document.Length > 0) { builder.AppendLine("**Documento:** <" + document + ">"); builder.AppendLine(); }
        if (page.Length > 0) { builder.AppendLine("**URL:** " + page); builder.AppendLine(); }
        builder.AppendLine("---");
        builder.AppendLine("<small><em>Resumen generado automáticamente por " + providerName + " (" + model + "). Puede contener errores.</em></small>");
        return builder.ToString();
    }

    // Models like to wrap the answer in a code fence.
    static string StripCodeFence(string text)
    {
        var cleaned = text.Trim();
        if (cleaned.StartsWith("```"))
        {
            var firstNewline = cleaned.IndexOf('\n');
            cleaned = firstNewline >= 0 ? cleaned.Substring(firstNewline + 1) : cleaned;
            var fence = cleaned.LastIndexOf("```", StringComparison.Ordinal);
            cleaned = fence >= 0 ? cleaned.Substring(0, fence) : cleaned;
        }

        return cleaned.Trim();
    }
}
