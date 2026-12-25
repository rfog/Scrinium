namespace Scrinium.Core;

/// <summary>
/// The OCR languages every app offers, as the two-letter keys the shared «Ocr.Active» list holds. Each platform maps a key to the code its engine takes
/// (Windows language tag, Vision code, Tesseract name). At most <see cref="OcrSettings.MaxActive"/> are active.
/// </summary>
public static class OcrLanguages
{
    public static readonly (string Key, string Name)[] Known =
    {
        ("es", "Español"), ("en", "Inglés"), ("fr", "Francés"), ("de", "Alemán"), ("it", "Italiano"), ("pt", "Portugués"), ("nl", "Neerlandés"),
    };

    /// <summary>The valid keys, without repeats, in the order given, at most <see cref="OcrSettings.MaxActive"/>.</summary>
    public static List<string> Normalize(IEnumerable<string>? keys) => (keys ?? Array.Empty<string>())
        .Select(key => (key ?? "").Trim().ToLowerInvariant())
        .Where(key => Known.Any(known => known.Key == key))
        .Distinct().Take(OcrSettings.MaxActive).ToList();

    /// <summary>The active languages: the list when there is one, else the old flags (settings from before the list existed).</summary>
    public static List<string> Effective(IEnumerable<string>? active, bool spanish, bool english, bool french)
    {
        var list = Normalize(active);
        if (list.Count > 0) return list;
        var flags = new List<string>();
        if (spanish) flags.Add("es");
        if (english) flags.Add("en");
        if (french) flags.Add("fr");
        return flags;
    }

    public static string NameOf(string key) => Known.FirstOrDefault(known => known.Key == key).Name ?? key;
}

/// <summary>Guards a recognition result against a source that changed while it was being read.</summary>
public static class OcrCachePolicy
{
    public static void EnsureSourcesUnchanged(IReadOnlyList<string> paths, IReadOnlyList<string> expectedCachePaths, IReadOnlyList<string> currentCachePaths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(expectedCachePaths);
        ArgumentNullException.ThrowIfNull(currentCachePaths);
        if (paths.Count != expectedCachePaths.Count || paths.Count != currentCachePaths.Count)
            throw new ArgumentException("El número de fuentes y huellas OCR no coincide.");
        for (var index = 0; index < paths.Count; index++)
        {
            if (string.Equals(expectedCachePaths[index], currentCachePaths[index], StringComparison.Ordinal)) continue;
            throw new IOException($"«{Path.GetFileName(paths[index])}» cambió mientras se reconocía; no se guardó el resultado OCR. Repite la operación.");
        }
    }
}
