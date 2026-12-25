using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;

namespace Scrinium.Feeds;

/// <summary>
/// The images of a captured article inside its Markdown note, at the end of the file. Limits: <see cref="MaxImageBytes"/> per image and
/// <see cref="MaxTotalBytes"/> in all, so the note stays under the 5 MB the Inbox editor and the preview accept (base64 adds a third); what does not fit,
/// in the order of the article, stays as its web address. Only images: the answer must say so, or its first bytes must be those of an image format.
/// </summary>
public static class MarkdownImages
{
    public const long MaxImageBytes = 1_500_000;
    public const long MaxTotalBytes = 3_000_000;
    const int MaxImages = 60;

    // An address no page uses, put in place of each downloaded image while ReverseMarkdown converts the article
    const string Placeholder = "https://scrinium.invalid/aq-img/";
    static readonly Regex PlaceholderLink = new Regex(@"\]\(" + Regex.Escape(Placeholder) + @"(\d+)(?:\s+""([^""]*)"")?\)", RegexOptions.Compiled);
    static readonly Regex LeftoverPlaceholder = new Regex(Regex.Escape(Placeholder) + @"(\d+)", RegexOptions.Compiled);

    /// <summary>An article whose downloaded images point at placeholders, with what goes at the end of the note.</summary>
    public sealed class Embedded
    {
        public string Html { get; set; }
        internal List<(string Original, string DataUri)> Images { get; } = new();
    }

    public static async Task<Embedded> DownloadAsync(string html, string pageUrl, HttpClient http, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(html) || http == null || html.IndexOf("<img", StringComparison.OrdinalIgnoreCase) < 0) return new Embedded { Html = html };
        Uri.TryCreate(pageUrl, UriKind.Absolute, out var page);
        var document = new HtmlParser().ParseDocument("<body>" + html + "</body>");
        var images = document.Body.QuerySelectorAll("img").ToList();

        // Each address once, in the order of the article
        var addresses = new List<string>();
        foreach (var img in images)
        {
            var address = Absolute(img.GetAttribute("src"), page);
            if (address != null && !addresses.Contains(address) && addresses.Count < MaxImages) addresses.Add(address);
        }
        var downloads = new Dictionary<string, Task<(string Type, byte[] Bytes)>>();
        using (var gate = new SemaphoreSlim(4))
        {
            foreach (var address in addresses) downloads[address] = FetchAsync(address, page, http, gate, ct);
            try { await Task.WhenAll(downloads.Values).ConfigureAwait(false); }
            catch when (!ct.IsCancellationRequested) { } // each failure is looked at below: that image stays as its address
        }
        ct.ThrowIfCancellationRequested();

        var result = new Embedded();
        var numbers = new Dictionary<string, int>();
        long total = 0;
        foreach (var address in addresses)
        {
            var task = downloads[address];
            if (!task.IsCompletedSuccessfully || task.Result.Bytes == null) continue;
            var (type, bytes) = task.Result;
            if (total + bytes.Length > MaxTotalBytes) continue; // a smaller one further on may still fit
            total += bytes.Length;
            result.Images.Add((address, "data:" + type + ";base64," + Convert.ToBase64String(bytes)));
            numbers[address] = result.Images.Count;
        }
        if (result.Images.Count == 0) return new Embedded { Html = html };

        foreach (var img in images)
        {
            var address = Absolute(img.GetAttribute("src"), page);
            if (address == null || !numbers.TryGetValue(address, out var n)) continue;
            img.SetAttribute("src", Placeholder + n);
            img.RemoveAttribute("srcset");
        }
        result.Html = document.Body.InnerHtml;
        return result;
    }

    /// <summary>The note with each placeholder turned into a reference and the images' data at the end.</summary>
    public static string Attach(string markdown, Embedded embedded)
    {
        if (embedded.Images.Count == 0) return markdown;
        var titles = new Dictionary<int, string>();
        var used = new HashSet<int>();
        var text = PlaceholderLink.Replace(markdown, m =>
        {
            var n = int.Parse(m.Groups[1].Value);
            used.Add(n);
            if (m.Groups[2].Success && m.Groups[2].Value.Length > 0) titles.TryAdd(n, m.Groups[2].Value);
            return "][" + Id(n) + "]";
        });
        // A placeholder ReverseMarkdown wrote some other way (an image kept as HTML in a table, say) goes back to its web address
        text = LeftoverPlaceholder.Replace(text, m => embedded.Images[int.Parse(m.Groups[1].Value) - 1].Original);

        var newline = markdown.Contains("\r\n") ? "\r\n" : "\n";
        var builder = new StringBuilder(text.TrimEnd());
        builder.Append(newline).Append(newline);
        for (var n = 1; n <= embedded.Images.Count; n++)
        {
            if (!used.Contains(n)) continue;
            builder.Append('[').Append(Id(n)).Append("]: ").Append(embedded.Images[n - 1].DataUri);
            if (titles.TryGetValue(n, out var title)) builder.Append(" \"").Append(title.Replace("\"", "'")).Append('"');
            builder.Append(newline);
        }
        return builder.ToString();
    }

    static string Id(int n) => "aq-img-" + n;

    static readonly Regex TrailingImages = new Regex(@"(?:\r?\n[ ]{0,3}\[[^\]\r\n]+\]:[ \t]*<?data:[^\r\n]*)+\s*$", RegexOptions.Compiled);

    /// <summary>
    /// A note cut to <paramref name="maxChars"/> of text for a preview, keeping the images at its end: cutting the file as it is would leave the
    /// text whole and lose them, since they are what weighs.
    /// </summary>
    public static string Shorten(string markdown, int maxChars)
    {
        if (markdown == null || markdown.Length <= maxChars) return markdown;
        var images = TrailingImages.Match(markdown);
        if (!images.Success) return markdown[..maxChars];
        var text = markdown[..images.Index];
        return (text.Length > maxChars ? text[..maxChars] + "\n" : text) + markdown[images.Index..];
    }

    static async Task<(string Type, byte[] Bytes)> FetchAsync(string address, Uri page, HttpClient http, SemaphoreSlim gate, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            if (page != null) request.Headers.Referrer = page; // some image servers refuse a request that does not come from their page
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return (null, null);
            if (response.Content.Headers.ContentLength > MaxImageBytes) return (null, null);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxImageBytes) return (null, null);
                buffer.Write(chunk, 0, read);
            }
            var bytes = buffer.ToArray();
            var type = ImageType(bytes, response.Content.Headers.ContentType?.MediaType);
            return type == null ? (null, null) : (type, bytes);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return (null, null);
        }
        finally { gate.Release(); }
    }

    /// <summary>The media type of an image, from its first bytes (servers often answer «application/octet-stream»), or null when it is not one.</summary>
    public static string ImageType(byte[] bytes, string declared)
    {
        if (bytes == null || bytes.Length < 12) return null;
        bool Starts(params byte[] magic) => bytes.Length >= magic.Length && magic.Select((b, i) => bytes[i] == b).All(x => x);
        if (Starts(0xFF, 0xD8, 0xFF)) return "image/jpeg";
        if (Starts(0x89, 0x50, 0x4E, 0x47)) return "image/png";
        if (Starts(0x47, 0x49, 0x46, 0x38)) return "image/gif";
        if (Starts(0x52, 0x49, 0x46, 0x46) && bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50) return "image/webp";
        if (bytes[4] == 0x66 && bytes[5] == 0x74 && bytes[6] == 0x79 && bytes[7] == 0x70)
        {
            var brand = Encoding.ASCII.GetString(bytes, 8, 4);
            if (brand is "avif" or "avis") return "image/avif";
        }
        // An SVG is text: shown as an image it runs no script
        if (string.Equals(declared, "image/svg+xml", StringComparison.OrdinalIgnoreCase))
        {
            var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 1024));
            if (head.Contains("<svg", StringComparison.OrdinalIgnoreCase)) return "image/svg+xml";
        }
        return null;
    }

    static string Absolute(string address, Uri page)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var ok = page != null ? Uri.TryCreate(page, address.Trim(), out var uri) : Uri.TryCreate(address.Trim(), UriKind.Absolute, out uri);
        return ok && (uri.Scheme == "http" || uri.Scheme == "https") ? uri.AbsoluteUri : null;
    }
}
