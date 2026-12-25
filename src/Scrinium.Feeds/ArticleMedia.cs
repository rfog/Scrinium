using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Scrinium.Feeds;

/// <summary>
/// What the article extraction loses of a page's pictures and videos, put back before the article is sanitized: images that only load from a script
/// (<c>data-src</c>, <c>srcset</c>), the lead image, which most sites place above the article and Readability leaves out, and video players, which the
/// sanitizer must drop (an <c>iframe</c> runs someone else's page) and become a link to the video.
/// </summary>
public static class ArticleMedia
{
    static readonly string[] LazySources = { "data-src", "data-lazy-src", "data-original", "data-lazy", "data-url", "data-hi-res-src" };
    static readonly string[] LazySourceSets = { "data-srcset", "data-lazy-srcset", "srcset" };

    /// <summary>The page with a real <c>src</c> on images that only had a placeholder (or nothing) and the picture in a data attribute or a <c>srcset</c>.</summary>
    public static string FixLazyImages(string html)
    {
        if (string.IsNullOrEmpty(html) || (html.IndexOf("<img", StringComparison.OrdinalIgnoreCase) < 0 && html.IndexOf("<picture", StringComparison.OrdinalIgnoreCase) < 0)) return html;
        var document = new HtmlParser().ParseDocument(html);
        var changed = false;
        foreach (var img in document.QuerySelectorAll("img"))
        {
            var src = img.GetAttribute("src")?.Trim() ?? "";
            if (src.Length > 0 && !src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            var found = LazySources.Select(img.GetAttribute).FirstOrDefault(IsWebAddress)
                        ?? LazySourceSets.Select(a => FirstOfSrcSet(img.GetAttribute(a))).FirstOrDefault(IsWebAddress)
                        ?? (img.ParentElement?.LocalName == "picture"
                            ? img.ParentElement.QuerySelectorAll("source").Select(s => FirstOfSrcSet(s.GetAttribute("srcset") ?? s.GetAttribute("data-srcset"))).FirstOrDefault(IsWebAddress)
                            : null);
            if (found == null) continue;
            img.SetAttribute("src", found.Trim());
            changed = true;
        }
        // The sanitizer does not know <picture> and drops it with everything inside, its <img> too (Scientific American lost every image of the
        // article that way): the picture becomes its image
        foreach (var picture in document.QuerySelectorAll("picture").ToList())
        {
            var img = picture.QuerySelector("img");
            if (img == null || picture.Ancestors<IElement>().Any(a => a.LocalName == "picture")) continue;
            picture.Replace(img);
            changed = true;
        }
        return changed ? document.DocumentElement.OuterHtml : html;
    }

    /// <summary>
    /// Each video player of the article (an <c>iframe</c>, <c>embed</c> or <c>object</c> of a video site, or a <c>video</c> with its address) becomes a paragraph
    /// «▶ Vídeo:» and, on the next line, the address linking to the page where it is watched. Other frames are left for the sanitizer, which removes them.
    /// </summary>
    public static string ReplaceVideos(string html, string baseUrl)
    {
        if (string.IsNullOrEmpty(html)) return html;
        if (html.IndexOf("<iframe", StringComparison.OrdinalIgnoreCase) < 0 && html.IndexOf("<video", StringComparison.OrdinalIgnoreCase) < 0
            && html.IndexOf("<embed", StringComparison.OrdinalIgnoreCase) < 0 && html.IndexOf("<object", StringComparison.OrdinalIgnoreCase) < 0) return html;

        var document = new HtmlParser().ParseDocument("<body>" + html + "</body>");
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var page);
        var changed = false;
        foreach (var element in document.Body.QuerySelectorAll("iframe, embed, object, video").ToList())
        {
            if (element.Ancestors<IElement>().Any(a => a.LocalName is "video" or "object")) continue; // the outer one decides
            string address;
            if (element.LocalName == "video")
            {
                var raw = element.GetAttribute("src") ?? element.QuerySelectorAll("source").Select(s => s.GetAttribute("src")).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                address = Absolute(raw, page);
            }
            else
            {
                var raw = element.LocalName == "object" ? element.GetAttribute("data") : element.GetAttribute("src");
                if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) raw = element.GetAttribute("data-src") ?? element.GetAttribute("data-lazy-src");
                address = WatchAddress(Absolute(raw, page));
            }
            if (address == null) continue;

            var paragraph = document.CreateElement("p");
            paragraph.ClassName = "aq-video";
            // The address on a line of its own: after the label, a justified paragraph would stretch «▶ Vídeo:» across the line before it
            paragraph.AppendChild(document.CreateTextNode("▶ Vídeo:"));
            paragraph.AppendChild(document.CreateElement("br"));
            var link = document.CreateElement("a");
            link.SetAttribute("href", address);
            link.TextContent = address;
            paragraph.AppendChild(link);
            element.Replace(paragraph);
            changed = true;
        }
        return changed ? document.Body.InnerHtml : html;
    }

    /// <summary>The page where a player's video is watched, or null when the frame is not one of a known video site.</summary>
    public static string WatchAddress(string player)
    {
        if (player == null || !Uri.TryCreate(player, UriKind.Absolute, out var uri)) return null;
        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        if (host.StartsWith("m.")) host = host[2..];
        var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);

        if (host is "youtube.com" or "youtube-nocookie.com")
        {
            if (segments.Length >= 2 && segments[0] is "embed" or "v" or "shorts" or "live")
            {
                if (segments[1] == "videoseries") return query["list"] is { Length: > 0 } list ? "https://www.youtube.com/playlist?list=" + Uri.EscapeDataString(list) : null;
                return YouTube(segments[1]);
            }
            return segments.Length == 1 && segments[0] == "watch" ? YouTube(query["v"]) : null;
        }
        if (host == "youtu.be" && segments.Length >= 1) return YouTube(segments[0]);
        if (host == "player.vimeo.com" && segments.Length >= 2 && segments[0] == "video") return "https://vimeo.com/" + segments[1];
        if (host == "vimeo.com") return player;
        if (host == "dailymotion.com" && segments.Length >= 3 && segments[0] == "embed" && segments[1] == "video") return "https://www.dailymotion.com/video/" + segments[2];
        if (host == "geo.dailymotion.com" && query["video"] is { Length: > 0 } dm) return "https://www.dailymotion.com/video/" + Uri.EscapeDataString(dm);
        if (host == "player.twitch.tv")
        {
            if (query["video"] is { Length: > 0 } tv) return "https://www.twitch.tv/videos/" + Uri.EscapeDataString(tv.TrimStart('v'));
            if (query["channel"] is { Length: > 0 } channel) return "https://www.twitch.tv/" + Uri.EscapeDataString(channel);
            return null;
        }
        if (host == "rumble.com" && segments.Length >= 2 && segments[0] == "embed") return player;
        if (host is "embed.ted.com" or "ted.com" && segments.Length >= 2 && segments[0] == "talks") return "https://www.ted.com/talks/" + segments[1];
        if (host == "archive.org" && segments.Length >= 2 && segments[0] == "embed") return "https://archive.org/details/" + segments[1];
        if (host == "facebook.com" && segments.Length >= 2 && segments[0] == "plugins" && segments[1] == "video.php" && IsWebAddress(query["href"])) return query["href"];
        if (host == "streamable.com" && segments.Length >= 2 && segments[0] is "e" or "o") return "https://streamable.com/" + segments[1];
        return null;
    }

    /// <summary>
    /// The article with the page's lead image (its <c>og:image</c>) on top, when the article does not already show it. Two addresses are the same picture
    /// when they share the folder (sites serve each size from the same place: <c>…/camara/500_333.jpeg</c> and <c>…/camara/840_560.jpeg</c>) or the file.
    /// </summary>
    public static string AddLeadImage(string html, string image, string title)
    {
        if (!IsWebAddress(image) || !Uri.TryCreate(image.Trim(), UriKind.Absolute, out var lead)) return html;
        if (lead.AbsolutePath.Contains("logo", StringComparison.OrdinalIgnoreCase) || lead.AbsolutePath.Contains("default", StringComparison.OrdinalIgnoreCase)) return html;
        var document = new HtmlParser().ParseDocument("<body>" + (html ?? "") + "</body>");
        foreach (var img in document.Body.QuerySelectorAll("img"))
        {
            var addresses = new[] { img.GetAttribute("src") }.Concat((img.GetAttribute("srcset") ?? "").Split(',').Select(c => c.Trim().Split(' ')[0]));
            if (addresses.Any(a => SamePicture(a, lead))) return html;
        }
        var figure = "<figure class=\"aq-lead\"><img src=\"" + Attribute(lead.AbsoluteUri) + "\" alt=\"" + Attribute(title ?? "") + "\"></figure>";
        return figure + (html ?? "");
    }

    // Only what breaks an attribute: WebUtility.HtmlEncode would also turn every accent into an entity
    static string Attribute(string text) => text.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

    static bool SamePicture(string address, Uri lead)
    {
        if (string.IsNullOrWhiteSpace(address) || !Uri.TryCreate(lead, address.Trim(), out var other) || (other.Scheme != "http" && other.Scheme != "https")) return false;
        if (!string.Equals(Bare(other.Host), Bare(lead.Host), StringComparison.OrdinalIgnoreCase)) return false;
        var a = other.AbsolutePath;
        var b = lead.AbsolutePath;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        var folderA = a[..(a.LastIndexOf('/') + 1)];
        var folderB = b[..(b.LastIndexOf('/') + 1)];
        if (folderA.Length > 1 && string.Equals(folderA, folderB, StringComparison.OrdinalIgnoreCase)) return true;
        return string.Equals(a[(a.LastIndexOf('/') + 1)..], b[(b.LastIndexOf('/') + 1)..], StringComparison.OrdinalIgnoreCase) && a.Length - a.LastIndexOf('/') > 12;
    }

    static string YouTube(string id) =>
        id != null && System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_-]{11}$") ? "https://www.youtube.com/watch?v=" + id : null;

    static string Bare(string host) => host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;

    static string Absolute(string address, Uri page)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        address = address.Trim();
        if (address.StartsWith("//")) address = "https:" + address;
        var ok = page != null ? Uri.TryCreate(page, address, out var uri) : Uri.TryCreate(address, UriKind.Absolute, out uri);
        return ok && (uri.Scheme == "http" || uri.Scheme == "https") ? uri.AbsoluteUri : null;
    }

    static string FirstOfSrcSet(string srcset)
    {
        if (string.IsNullOrWhiteSpace(srcset)) return null;
        // The largest candidate: the one with the highest width or density descriptor, or the last one listed
        string best = null;
        double bestSize = -1;
        foreach (var candidate in srcset.Split(','))
        {
            var parts = candidate.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            var size = 0d;
            if (parts.Length > 1 && parts[1].Length > 1) double.TryParse(parts[1][..^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out size);
            if (size >= bestSize) { best = parts[0]; bestSize = size; }
        }
        return best;
    }

    static bool IsWebAddress(string address)
    {
        if (string.IsNullOrWhiteSpace(address)) return false;
        address = address.Trim();
        return address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || address.StartsWith("//")
               || (address.StartsWith('/') && !address.StartsWith("//"));
    }
}
