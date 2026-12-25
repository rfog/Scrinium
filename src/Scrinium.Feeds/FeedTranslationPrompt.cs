using System.Net;
using System.Text.Json;

namespace Scrinium.Feeds;

/// <summary>The prompt that translates the text segments of a feed entry, and the helpers around its JSON answer.</summary>
public static class FeedTranslationPrompt
{
    /// <summary>
    /// Used while the user has not customised it. Placeholders: {idioma} (the detected original language), {n} (how many
    /// segments) and {segmentos} (the numbered list to translate). The format of the answer is not said here but in <see cref="NumberedProtocol"/>:
    /// that is what lets the translation go back into the page without touching its markup.
    /// </summary>
    public const string Default = """
        Traduce al español los siguientes {n} fragmentos de un texto. El idioma original es {idioma}.

        Reglas:
        - Los fragmentos son partes de un mismo texto y varios seguidos pueden formar una sola frase; traduce con coherencia entre ellos.
        - Conserva tal cual los nombres propios, marcas, direcciones web, correos, código, cifras y emojis.
        - Mantén el tono y el registro del original. No resumas, no omitas nada, no expliques ni añadas comentarios.

        FRAGMENTOS:
        {segmentos}
        """;

    /// <summary>
    /// How the answer comes, added by the program to any prompt that does not ask for JSON itself. Numbered lines and not JSON: a quote the model forgets to escape
    /// ruins a whole array, and a missing line only itself.
    /// </summary>
    internal const string NumberedProtocol =
        "\nEl texto llega como una lista numerada, un fragmento por línea, con la forma «[n] texto». Devuelve la misma lista, con los mismos números y en el mismo orden: " +
        "cada fragmento traducido, en una sola línea que empiece por su [n]. No juntes, partas, omitas ni reordenes fragmentos, y no escribas nada más.";

    /// <summary>The default until 3.23, which asked for JSON. The Mac saved it in its settings and in the shared profile, so it still turns up and is not a customised one.</summary>
    internal const string OldDefault = """
        Traduce al español los siguientes fragmentos de un artículo. El idioma original es {idioma}.

        Reglas:
        - Responde ÚNICAMENTE con un array JSON de cadenas con exactamente {n} elementos, en el mismo orden: ni uno más ni uno menos, y sin texto fuera del array.
        - Los fragmentos son partes de un mismo texto y varios seguidos pueden formar una sola frase; traduce con coherencia entre ellos.
        - Conserva tal cual los nombres propios, marcas, direcciones web, correos, código, cifras y emojis.
        - Mantén el tono y el registro del original. No resumas, no omitas nada, no expliques ni añadas comentarios.

        FRAGMENTOS:
        {segmentos}
        """;

    /// <summary>The user's own prompt, or null when it is empty or one of the defaults (today's or the old one).</summary>
    public static string Custom(string template)
    {
        static string Flat(string text) => text.Replace("\r\n", "\n").Trim();
        if (string.IsNullOrWhiteSpace(template)) return null;
        var flat = Flat(template);
        return flat == Flat(Default) || flat == Flat(OldDefault) ? null : template;
    }

    /// <summary>A prompt customised when the answer was a JSON array says so, and keeps getting one.</summary>
    internal static bool AsksForJson(string template) => template != null && template.Contains("JSON", StringComparison.OrdinalIgnoreCase);

    public const string SystemMessage =
        "Eres un traductor profesional al español. Eres fiel al original: no resumes, no omites y no añades nada. " +
        // Gemma 4 dropped note calls and mistranslated the titles of works
        "Conserva sin cambios las llamadas de nota, las cifras, las fechas, las referencias entre corchetes o paréntesis y las fórmulas en LaTeX, como \\( x^2 \\). " +
        "Usa el título español establecido de una obra solo si estás seguro de él; si no, deja el título original. " +
        // Taken for the title of a work, that of the document stayed in its language
        "Eso vale para las obras que se citan: el título y los apartados del propio texto se traducen siempre. " +
        // Markdown documents: addresses and code are swapped for numbered marks, and the formatting symbols belong to the text
        "Si un fragmento lleva marcas numeradas como ⟦1⟧, cópialas sin cambios y en su sitio; conserva también los símbolos de formato (**, _, #, [ ]) tal cual.";

    /// <summary>Fills the template. {segmentos} goes last so braces inside the article are never taken for placeholders.</summary>
    public static string Render(string template, string language, IReadOnlyList<string> segments)
    {
        template = Custom(template);
        var prompt = template ?? Default;

        // A template that forgot {segmentos} would send the instructions with nothing to translate.
        if (prompt.IndexOf("{segmentos}", StringComparison.Ordinal) < 0) prompt += "\n\nFRAGMENTOS:\n{segmentos}";

        var list = AsksForJson(template)
            ? JsonSerializer.Serialize(segments, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            : string.Join("\n", segments.Select((s, i) => "[" + (i + 1) + "] " + s));
        return prompt
            .Replace("{idioma}", language)
            .Replace("{n}", segments.Count.ToString())
            .Replace("{segmentos}", list);
    }

    /// <summary>
    /// The translations of an answer by their position (from 0), whichever of them came. The numbered lines, or a JSON array with as many strings as asked
    /// (some models answer with one whatever they are told).
    /// </summary>
    internal static Dictionary<int, string> ParseSegments(string answer, int expected, bool json)
    {
        var numbered = json ? new Dictionary<int, string>() : ParseNumbered(answer, expected);
        if (numbered.Count > 0) return numbered;
        var array = ParseAnswer(answer);
        return array != null && array.Length == expected ? array.Select((t, i) => (t, i)).ToDictionary(p => p.i, p => p.t) : new Dictionary<int, string>();
    }

    static readonly System.Text.RegularExpressions.Regex Numbered = new(@"^\[(\d{1,4})\]\s?(.*)$");
    static readonly System.Text.RegularExpressions.Regex Thinking = new(@"<think>.*?</think>",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The «[n] text» lines of an answer, by position from 0. A line that does not carry the next number on belongs to the one before.</summary>
    public static Dictionary<int, string> ParseNumbered(string answer, int expected = int.MaxValue)
    {
        var result = new Dictionary<int, string>();
        var current = 0;
        foreach (var raw in Thinking.Replace(answer, "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("```", StringComparison.Ordinal)) continue;
            var match = Numbered.Match(line);
            var number = match.Success ? int.Parse(match.Groups[1].Value) : 0;
            if (number > current && number <= expected) result[(current = number) - 1] = match.Groups[2].Value.Trim();
            else if (current > 0) result[current - 1] = (result[current - 1] + " " + line).Trim(); // the model broke the line, or it is a note call: [2]
        }
        return result;
    }

    static readonly System.Text.RegularExpressions.Regex Mark = new(@"⟦\d+⟧");

    /// <summary>Whether the protected spans of a Markdown text (⟦0⟧, ⟦1⟧…) are all in its translation, once each.</summary>
    internal static bool SameMarks(string source, string translated)
    {
        static IEnumerable<string> Marks(string text) => Mark.Matches(text).Select(m => m.Value).OrderBy(m => m, StringComparer.Ordinal);
        return Marks(source).SequenceEqual(Marks(translated));
    }

    /// <summary>The strings of the first JSON array in a model's answer (it may wrap it in a code fence or add a sentence), or null.</summary>
    public static string[] ParseAnswer(string answer)
    {
        // Reasoning models print their thinking first, and it may contain brackets
        answer = Thinking.Replace(answer, "");

        var end = answer.LastIndexOf(']');
        // A sentence before the array can hold a "[" of its own: try each opening bracket until one parses as an array
        for (var start = answer.IndexOf('['); start >= 0 && start < end; start = answer.IndexOf('[', start + 1))
        {
            try
            {
                using (var document = JsonDocument.Parse(answer.Substring(start, end - start + 1)))
                {
                    if (document.RootElement.ValueKind != JsonValueKind.Array) continue;
                    return document.RootElement.EnumerateArray()
                        .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.ToString())
                        .ToArray();
                }
            }
            catch (JsonException) { }
        }

        return null;
    }

    /// <summary>True when a detected language name means Spanish.</summary>
    public static bool IsSpanish(string language)
    {
        var name = language.Trim().ToLowerInvariant();
        return name.StartsWith("español") || name.StartsWith("espanol") || name.StartsWith("castellano") || name.StartsWith("spanish");
    }

    /// <summary>The closing paragraph of a translated document, in the page's own style hook.</summary>
    public static string BuildNote(string language, string provider) =>
        "<p class=\"dp-translation-note\"><em>Este PDF ha sido traducido del " + WebUtility.HtmlEncode(language.Trim().ToLowerInvariant()) +
        " con " + WebUtility.HtmlEncode(provider) + ".</em></p>";
}
