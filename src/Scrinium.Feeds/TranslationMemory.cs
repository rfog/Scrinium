using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scrinium.Feeds;

/// <summary>
/// The fragments of a document already translated, one per line, so a translation that stopped half way (cancelled, the model went away) goes on where it was.
/// The file is named after the text itself and goes away when the document is finished. Not being able to write it never stops a translation.
/// </summary>
internal sealed class TranslationMemory
{
    const int KeepDays = 30;

    readonly string _path; // null: nothing is kept
    readonly Dictionary<string, string> _items = new Dictionary<string, string>(StringComparer.Ordinal);
    bool _broken;

    TranslationMemory(string path) { _path = path; }

    /// <param name="folder">Where they are kept; null or empty keeps nothing.</param>
    public static TranslationMemory Open(string folder, IEnumerable<string> segments, Action<string> log)
    {
        if (string.IsNullOrWhiteSpace(folder)) return new TranslationMemory(null);
        var memory = new TranslationMemory(Path.Combine(folder, Hash(string.Join("\n", segments)) + ".jsonl"));
        try
        {
            Directory.CreateDirectory(folder);
            foreach (var old in Directory.EnumerateFiles(folder, "*.jsonl"))
                if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-KeepDays)) File.Delete(old);
            if (!File.Exists(memory._path)) return memory;
            foreach (var line in File.ReadLines(memory._path))
            {
                try { if (JsonSerializer.Deserialize<string[]>(line) is { Length: 2 } pair) memory._items[pair[0]] = pair[1]; }
                catch (JsonException) { } // a line half written when the program was closed
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { memory.Break(ex, log); }
        return memory;
    }

    /// <summary>What a translation depends on: the instructions, the model and the text.</summary>
    public static string Key(string instructions, string model, string text) => Hash(instructions + "\0" + model + "\0" + text);

    public bool Keeps => _path != null && !_broken;
    public bool TryGet(string key, out string translated) => _items.TryGetValue(key, out translated);

    public void Add(IReadOnlyCollection<KeyValuePair<string, string>> translated, Action<string> log)
    {
        if (!Keeps || translated.Count == 0) return;
        try { File.AppendAllText(_path, string.Concat(translated.Select(t => JsonSerializer.Serialize(new[] { t.Key, t.Value }) + "\n"))); }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Break(ex, log); }
    }

    public void Forget()
    {
        if (_path == null) return;
        try { File.Delete(_path); }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
    }

    void Break(Exception ex, Action<string> log)
    {
        _broken = true;
        log?.Invoke("Traducción: no se puede guardar el avance (" + ex.Message + "); se sigue sin guardarlo.");
    }

    static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
}
