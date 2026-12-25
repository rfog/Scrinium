using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Scrinium.Ocr;

/// <summary>What goes in the book. The pictures are files, each with the name it has inside.</summary>
internal sealed class EpubBook
{
    public string Title = "", Author = "", Language = "es";
    public List<EpubBlock> Blocks = new();

    /// <summary>The place of a picture is that of its block in <see cref="Blocks"/>.</summary>
    public Dictionary<EpubBlock, (string File, int Width, int Height)> Pictures = new();

    /// <summary>Null = none.</summary>
    public (string File, int Width, int Height)? Cover;
}

/// <summary>An ePub 3 that the readers of ePub 2 also open: it has the two indexes.</summary>
internal static class EpubWriter
{
    /// <summary>The old readers turn the pages slowly, or not at all, in a file larger than some 300 KB.</summary>
    const int MostText = 220_000;

    sealed class Part { public string Name; public StringBuilder Body = new(); public string Title; }

    const string Css = """
        body { margin: 0 4%; line-height: 1.4; }
        p { margin: 0; text-indent: 1.3em; text-align: justify; }
        h1, h2, h3 { text-align: center; line-height: 1.25; page-break-after: avoid; break-after: avoid; font-weight: bold; }
        h1 { font-size: 1.4em; margin: 2.5em 0 1.8em; }
        h2 { font-size: 1.2em; margin: 2em 0 1.2em; }
        h3 { font-size: 1.05em; margin: 1.6em 0 .8em; }
        p.first { text-indent: 0; }
        p.centred { text-align: center; text-indent: 0; margin: .8em 0; }
        p.break { text-align: center; text-indent: 0; margin: 1.2em 0; }
        p.note { font-size: .85em; text-indent: 0; margin: .6em 0 .6em 1.3em; }
        p.caption { font-size: .85em; text-align: center; text-indent: 0; margin: .3em 0 1.2em; }
        div.picture { text-align: center; margin: 1em 0; page-break-inside: avoid; break-inside: avoid; }
        div.picture img { max-width: 100%; max-height: 95vh; height: auto; }
        body.cover { margin: 0; text-align: center; }
        body.cover img { max-width: 100%; max-height: 100vh; }
        """;

    public static void Write(Stream target, EpubBook book)
    {
        var (parts, index) = Split(book);
        var language = string.IsNullOrWhiteSpace(book.Language) ? "es" : book.Language;
        var id = "urn:uuid:" + Guid.NewGuid();
        var title = string.IsNullOrWhiteSpace(book.Title) ? "Sin título" : book.Title.Trim();
        using var zip = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true);
        // The first one, and not compressed: that is how a file is known to be an ePub
        Put(zip, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
        Put(zip, "META-INF/container.xml", """<?xml version="1.0" encoding="UTF-8"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/book.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""");
        Put(zip, "OEBPS/book.css", Css);

        var manifest = new StringBuilder(); var spine = new StringBuilder();
        if (book.Cover is { } cover)
        {
            PutFile(zip, "OEBPS/images/cover.jpg", cover.File);
            Put(zip, "OEBPS/cover.xhtml", Page(title, language, $"<div><img src=\"images/cover.jpg\" alt=\"Cubierta\"/></div>", "cover"));
            manifest.Append("<item id=\"cover-image\" href=\"images/cover.jpg\" media-type=\"image/jpeg\" properties=\"cover-image\"/><item id=\"cover\" href=\"cover.xhtml\" media-type=\"application/xhtml+xml\"/>");
            spine.Append("<itemref idref=\"cover\"/>");
        }
        foreach (var picture in book.Blocks.Where(book.Pictures.ContainsKey).Select(b => book.Pictures[b].File).Distinct())
        {
            var name = Path.GetFileName(picture);
            PutFile(zip, "OEBPS/images/" + name, picture);
            manifest.Append($"<item id=\"i{Path.GetFileNameWithoutExtension(name)}\" href=\"images/{name}\" media-type=\"image/jpeg\"/>");
        }
        foreach (var part in parts)
        {
            Put(zip, "OEBPS/" + part.Name + ".xhtml", Page(part.Title ?? title, language, part.Body.ToString()));
            manifest.Append($"<item id=\"{part.Name}\" href=\"{part.Name}.xhtml\" media-type=\"application/xhtml+xml\"/>");
            spine.Append($"<itemref idref=\"{part.Name}\"/>");
        }
        if (index.Count == 0) index.Add((title, parts[0].Name + ".xhtml", 0));

        Put(zip, "OEBPS/nav.xhtml", Page("Índice", language, "<nav epub:type=\"toc\"><h1>Índice</h1>" + Tree(index, "<ol>", "</ol>", e => $"<li><a href=\"{e.Href}\">{Text(e.Title)}</a>", _ => "</li>") + "</nav>"));
        var order = 0;
        Put(zip, "OEBPS/toc.ncx", $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\" version=\"2005-1\"><head><meta name=\"dtb:uid\" content=\"{id}\"/><meta name=\"dtb:depth\" content=\"{index.Max(e => e.Level) + 1}\"/><meta name=\"dtb:totalPageCount\" content=\"0\"/><meta name=\"dtb:maxPageNumber\" content=\"0\"/></head><docTitle><text>{Text(title)}</text></docTitle><navMap>"
            + Tree(index, "", "", e => $"<navPoint id=\"n{++order}\" playOrder=\"{order}\"><navLabel><text>{Text(e.Title)}</text></navLabel><content src=\"{e.Href}\"/>", _ => "</navPoint>") + "</navMap></ncx>");
        Put(zip, "OEBPS/book.opf", $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"id\" xml:lang=\"{language}\"><metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:identifier id=\"id\">{id}</dc:identifier><dc:title>{Text(title)}</dc:title>"
            + (string.IsNullOrWhiteSpace(book.Author) ? "" : $"<dc:creator>{Text(book.Author.Trim())}</dc:creator>") + $"<dc:language>{language}</dc:language><meta property=\"dcterms:modified\">{DateTime.UtcNow:yyyy-MM-dd'T'HH:mm:ss'Z'}</meta>" + (book.Cover == null ? "" : "<meta name=\"cover\" content=\"cover-image\"/>")
            + $"</metadata><manifest><item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/><item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/><item id=\"css\" href=\"book.css\" media-type=\"text/css\"/>{manifest}</manifest><spine toc=\"ncx\">{spine}</spine></package>");
    }

    static (List<Part> Parts, List<(string Title, string Href, int Level)> Index) Split(EpubBook book)
    {
        var parts = new List<Part>(); var index = new List<(string, string, int)>();
        var first = true; // the paragraph after a title has no indent
        void New(string title) => parts.Add(new Part { Name = $"part{parts.Count + 1:000}", Title = title });
        for (var i = 0; i < book.Blocks.Count; i++)
        {
            var block = book.Blocks[i];
            if (parts.Count == 0 || block.Kind == EpubPiece.Chapter && (block.Level == 0 || parts[^1].Body.Length > MostText / 4) && parts[^1].Body.Length > 0) New(block.Kind == EpubPiece.Chapter ? block.Text : null);
            else if (parts[^1].Body.Length > MostText && block.Kind == EpubPiece.Paragraph) New(parts[^1].Title);
            var body = parts[^1].Body;
            var text = Text(block.Text).Replace("\n", "<br/>");
            switch (block.Kind)
            {
                case EpubPiece.Chapter:
                    var level = index.Count == 0 ? 0 : block.Level;
                    parts[^1].Title ??= block.Text;
                    index.Add((block.Text, $"{parts[^1].Name}.xhtml#c{index.Count + 1}", level));
                    body.Append($"<h{level + 1} id=\"c{index.Count}\">{text}</h{level + 1}>\n");
                    break;
                case EpubPiece.Heading: body.Append($"<h3>{text}</h3>\n"); break;
                case EpubPiece.Break: body.Append("<p class=\"break\">* * *</p>\n"); break;
                case EpubPiece.Picture when book.Pictures.TryGetValue(block, out var picture):
                    body.Append($"<div class=\"picture\"><img src=\"images/{Path.GetFileName(picture.File)}\" alt=\"\" width=\"{picture.Width}\" height=\"{picture.Height}\"/></div>\n"); break;
                case EpubPiece.Picture: break;
                case EpubPiece.Paragraph: body.Append(first ? "<p class=\"first\">" : "<p>").Append(text).Append("</p>\n"); break;
                default: body.Append($"<p class=\"{block.Kind.ToString().ToLowerInvariant()}\">{text}</p>\n"); break;
            }
            if (block.Kind != EpubPiece.Picture) first = block.Kind is EpubPiece.Chapter or EpubPiece.Heading or EpubPiece.Break;
        }
        if (parts.Count == 0) New(null);
        if (parts[0].Body.Length == 0) parts[0].Body.Append("<p></p>");
        return (parts, index);
    }

    /// <summary>What is of level 1, inside the one before of level 0.</summary>
    static string Tree(List<(string Title, string Href, int Level)> index, string open, string close, Func<(string Title, string Href, int Level), string> begin, Func<int, string> end)
    {
        var text = new StringBuilder(open);
        for (var i = 0; i < index.Count; i++)
        {
            var next = i + 1 < index.Count ? index[i + 1].Level : 0;
            text.Append(begin(index[i]));
            if (index[i].Level == 0 && next == 1) text.Append(open);
            else text.Append(end(0));
            if (index[i].Level == 1 && next == 0) text.Append(close).Append(end(0));
        }
        return text.Append(close).ToString();
    }

    static string Page(string title, string language, string body, string kind = null) =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE html>\n<html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\" lang=\"{language}\" xml:lang=\"{language}\"><head><meta charset=\"UTF-8\"/><title>{Text(title)}</title><link rel=\"stylesheet\" type=\"text/css\" href=\"book.css\"/></head><body{(kind == null ? "" : $" class=\"{kind}\"")}>\n{body}</body></html>";

    static string Text(string text) => new StringBuilder(new string((text ?? "").Where((c, i) => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c) && Paired(text, i)).ToArray())).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").ToString();

    static bool Paired(string text, int i) => char.IsHighSurrogate(text[i]) ? i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) : i > 0 && char.IsHighSurrogate(text[i - 1]);

    static void Put(ZipArchive zip, string name, string text, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var stream = zip.CreateEntry(name, level).Open();
        stream.Write(new UTF8Encoding(false).GetBytes(text));
    }

    static void PutFile(ZipArchive zip, string name, string file)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
        using var source = File.OpenRead(file);
        source.CopyTo(stream);
    }
}
