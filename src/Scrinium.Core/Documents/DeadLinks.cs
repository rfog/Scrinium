using System.Text;
using System.Text.RegularExpressions;
using Scrinium.Core.Platform;

namespace Scrinium.Core;

/// <summary>
/// The links of a summary to a document that was deleted. A deleted document loses its UUID, so its <c>scrinium://doc/…</c> leads nowhere for good (also if the file
/// comes back from the Recycle Bin): the summary is left without it. The address of the original page, if it had one, stays.
/// </summary>
internal static class DeadLinks
{
    /// <summary>The text without the links to the document <paramref name="id"/>: the header's line, the one at the end, and the words of any other link to it.</summary>
    public static string Remove(string markdown, string id)
    {
        var link = Regex.Escape("scrinium://doc/" + id) + @"/?(?:#page=\d+)?";
        const RegexOptions options = RegexOptions.Multiline | RegexOptions.IgnoreCase;
        var text = Regex.Replace(markdown, @"^(?:url|documento):[ \t]*" + link + @"[ \t]*\r?\n", "", options);
        text = Regex.Replace(text, @"^\*\*(?:Documento|URL):\*\*[ \t]*<?" + link + @">?[ \t]*(?:\r?\n|\z)(?:[ \t]*\r?\n)?", "", options);
        return Regex.Replace(text, @"\[([^\]\r\n]*)\]\(<?" + link + @">?\)", "$1", options);
    }

    /// <summary>The same in a file, in place and with its dates as they were: it is filed by its creation date, and it is not a newer document for this.</summary>
    public static void RemoveFrom(string file, string id)
    {
        try
        {
            if (!file.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) return;
            var bytes = File.ReadAllBytes(file);
            var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true); // a mark at the start is kept as one more character
            var text = utf8.GetString(bytes);
            var cleaned = Remove(text, id);
            if (cleaned == text) return;
            var modified = File.GetLastWriteTimeUtc(file);
            File.WriteAllBytes(file, utf8.GetBytes(cleaned));
            File.SetLastWriteTimeUtc(file, modified);
            PlatformServices.Log.Info("Quitado de «" + Path.GetFileName(file) + "» el enlace a un documento borrado");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            PlatformServices.Log.Warn("No se pudo quitar de «" + Path.GetFileName(file) + "» el enlace a un documento borrado: " + ex.Message); // the deletion itself went well
        }
    }
}
