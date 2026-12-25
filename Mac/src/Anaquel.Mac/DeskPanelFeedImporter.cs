using System.Text.Json;
using Scrinium.Feeds;

namespace Anaquel.Mac;

internal static class DeskPanelFeedImporter
{
    private const int MaximumBytes = 10 * 1024 * 1024;
    private const int MaximumFeeds = 5000;

    public static IReadOnlyList<FeedSource> Read(Stream input)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[32 * 1024];
        int read;
        while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + read > MaximumBytes)
                throw new InvalidDataException("El archivo de DeskPanel supera el límite de 10 MB.");
            buffer.Write(chunk, 0, read);
        }
        buffer.Position = 0;
        // DeskPanel's checked-in sample and hand-maintained configs use JSONC comments.
        using var document = JsonDocument.Parse(buffer, new JsonDocumentOptions { MaxDepth = 32, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !TryGetProperty(document.RootElement, "Feeds", out var feeds) || feeds.ValueKind != JsonValueKind.Object ||
            !TryGetProperty(feeds, "Sources", out var sources) || sources.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("No encuentro las fuentes RSS dentro de Feeds → Sources.");
        if (sources.GetArrayLength() > MaximumFeeds)
            throw new InvalidDataException("El archivo de DeskPanel supera el máximo de 5000 fuentes.");

        var result = new List<FeedSource>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources.EnumerateArray())
        {
            if (source.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Una fuente de DeskPanel no es un objeto JSON.");
            var urlText = TryGetProperty(source, "Url", out var urlValue) && urlValue.ValueKind == JsonValueKind.String
                ? urlValue.GetString()?.Trim() : null;
            if (string.IsNullOrWhiteSpace(urlText)) continue;
            if (!Uri.TryCreate(urlText, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new InvalidDataException("Una fuente de DeskPanel contiene una URL que no usa HTTP o HTTPS.");
            if (!seen.Add(uri.ToString())) continue;
            var name = TryGetProperty(source, "Name", out var nameValue) && nameValue.ValueKind == JsonValueKind.String
                ? nameValue.GetString()?.Trim() : null;
            result.Add(new FeedSource { Name = string.IsNullOrWhiteSpace(name) ? uri.Host : name, Url = uri.ToString() });
            if (result.Count > MaximumFeeds) throw new InvalidDataException("El archivo de DeskPanel supera el máximo de 5000 fuentes.");
        }
        return result;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}
