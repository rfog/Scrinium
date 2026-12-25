namespace Anaquel.Mac;

/// <summary>
/// The OCR languages (port of Anaquel 1.24.0): the same two-letter keys as Windows keeps in the shared «Ocr.Active» list, mapped to the codes Vision
/// recognises on this Mac. At most three are active: each one more is another reading of every scanned page, and close languages (es, pt, it) confuse
/// the detection. The old Spanish/English/French flags are still kept in step, because older readers (Linux) only know those.
/// </summary>
internal static class MacOcrLanguages
{
    public const int MaxActive = OcrSettings.MaxActive;

    private static readonly Dictionary<string, string> VisionCodes = new()
    {
        ["es"] = "es-ES", ["en"] = "en-US", ["fr"] = "fr-FR", ["de"] = "de-DE", ["it"] = "it-IT", ["pt"] = "pt-BR", ["nl"] = "nl-NL",
    };

    public static readonly (string Key, string Name, string Vision)[] Known =
        OcrLanguages.Known.Select(known => (known.Key, known.Name, VisionCodes[known.Key])).ToArray();

    public static List<string> Normalize(IEnumerable<string>? keys) => OcrLanguages.Normalize(keys);

    public static List<string> Effective(IEnumerable<string>? active, bool spanish, bool english, bool french) =>
        OcrLanguages.Effective(active, spanish, english, french);

    public static string? VisionCode(string key) => VisionCodes.GetValueOrDefault(key);

    public static string NameOf(string key) => OcrLanguages.NameOf(key);
}
