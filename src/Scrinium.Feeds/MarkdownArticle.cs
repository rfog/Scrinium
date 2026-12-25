using System.Globalization;
using System.Text.RegularExpressions;

namespace Scrinium.Feeds;

/// <summary>
/// A Markdown file as an article, so «A PDF» prints it as it prints a feed's: with its formatting, its images and the article's header. Scrinium's own notes
/// (captures, translations, summaries) say in their YAML header where they came from; that header gives the source, author, date and address.
/// </summary>
public static class MarkdownArticle
{
    // Above this the note is not a note: the rest is left out rather than freezing the renderer
    const int MaxChars = 5 * 1024 * 1024;

    static readonly Regex FrontMatter = new Regex(@"\A﻿?---[ \t]*\r?\n(?<fields>.*?)\r?\n---[ \t]*(\r?\n|\z)", RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex Field = new Regex(@"^(?<key>[A-Za-z_áéíóúñ]+):[ \t]*(?<value>.*?)[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.Compiled);
    static readonly Regex FirstHeading = new Regex(@"\A\s*#[ \t]+(?<title>.+?)[ \t#]*\r?(\n|\z)", RegexOptions.Compiled);
    static readonly Regex SourceLine = new Regex(@"\A\s*Fuente:[ \t]*(?:\r?\n)?<(?<url>[^>\s]+)>[ \t]*\r?(\n|\z)", RegexOptions.Compiled);

    public static FeedEntry FromFile(string path)
    {
        string text;
        using (var reader = new StreamReader(path))
        {
            // Room for the images a capture carries at its end (MarkdownImages, a few MB), which a cut of the file would lose instead of the text
            var buffer = new char[MaxChars + (int)Math.Min(MarkdownImages.MaxTotalBytes * 2, int.MaxValue / 4)];
            text = MarkdownImages.Shorten(new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length)), MaxChars);
        }
        return FromText(text, path, File.GetLastWriteTime(path));
    }

    /// <param name="path">The file: its folder is where images written with a relative path are looked for, and its name the title when there is no other.</param>
    public static FeedEntry FromText(string markdown, string path, DateTimeOffset? modified = null)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var header = FrontMatter.Match(markdown ?? "");
        var body = markdown ?? "";
        if (header.Success)
        {
            foreach (Match field in Field.Matches(header.Groups["fields"].Value))
                fields[field.Groups["key"].Value] = field.Groups["value"].Value.Trim().Trim('"', '\'');
            body = body.Substring(header.Length);
        }

        // The note's own heading is the article's title: printed twice it would be in the header and again under it. A translation has it translated, the YAML header not
        var title = "";
        var heading = FirstHeading.Match(body);
        if (heading.Success)
        {
            title = heading.Groups["title"].Value.Trim();
            body = body.Substring(heading.Length);
        }
        if (title.Length == 0) title = Value(fields, "titulo", "title");
        if (title.Length == 0) title = Path.GetFileNameWithoutExtension(path);

        var link = Value(fields, "url", "origen", "source_url");
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) link = "";

        // The «Fuente:» line a capture writes under its title (MarkdownExport): the page's header already shows that address
        var sourceLine = SourceLine.Match(body);
        if (sourceLine.Success && link.Length > 0 && sourceLine.Groups["url"].Value == link) body = body.Substring(sourceLine.Length);

        DateTimeOffset? published = modified;
        if (DateTimeOffset.TryParse(Value(fields, "publicado", "date", "fecha"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date)) published = date;

        var source = Value(fields, "fuente", "source");
        var folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        var html = MarkdownView.ToArticleBody(body, new Uri(folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar).AbsoluteUri);
        return new FeedEntry(path, title, link, published, Value(fields, "autor", "author"), html, source.Length > 0 ? source : "Documento");
    }

    static string Value(Dictionary<string, string> fields, params string[] keys)
    {
        foreach (var key in keys)
            if (fields.TryGetValue(key, out var value) && value.Length > 0) return value;
        return "";
    }
}
