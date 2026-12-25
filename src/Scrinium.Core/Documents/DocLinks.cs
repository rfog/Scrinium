using System.Globalization;

namespace Scrinium.Core;

/// <summary>
/// Links to documents: <c>scrinium://doc/&lt;uuid&gt;</c> (plus <c>#page=N</c> for a PDF). The UUID is the document's id in <see cref="DocRelationStore"/>, which
/// follows the file when it is moved or renamed, so a link written in a note keeps working. Opening one is up to each platform (Windows registers the
/// scheme per user, macOS declares it in the bundle).
/// </summary>
public static class DocLinks
{
    public const string Scheme = "scrinium";
    private const string Prefix = "scrinium://doc/";

    public static bool IsLink(string? text) => text != null && text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    public static string Compose(string id, int page) => Prefix + id + (page > 1 ? "#page=" + page.ToString(CultureInfo.InvariantCulture) : "");

    /// <summary>The link to a document (its UUID is created if it has none), optionally to a page of a PDF; null when it cannot have one.</summary>
    public static string? Url(DocRelationStore relations, string path, int page = 0) =>
        relations.IdsFor(new[] { path }).TryGetValue(path, out var id) ? Compose(id, page) : null;

    public static bool TryParse(string? url, out string id, out int page)
    {
        id = "";
        page = 0;
        if (!IsLink(url)) return false;
        var rest = url!.Substring(Prefix.Length);
        var hash = rest.IndexOf('#');
        if (hash >= 0)
        {
            var fragment = rest.Substring(hash + 1);
            rest = rest.Substring(0, hash);
            if (fragment.StartsWith("page=", StringComparison.OrdinalIgnoreCase)) int.TryParse(fragment.Substring(5), NumberStyles.None, CultureInfo.InvariantCulture, out page);
        }
        if (!Guid.TryParse(rest.Trim('/', ' '), out var parsed)) return false;
        id = parsed.ToString("D");
        return true;
    }
}
