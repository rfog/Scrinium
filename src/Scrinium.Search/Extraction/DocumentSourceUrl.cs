using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Actions;
using UglyToad.PdfPig.Annotations;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace Scrinium.Search.Extraction
{
    /// <summary>
    /// The web page a saved document came from, as Scrinium writes it when it saves an article: the link under the title of a PDF, the header of a page
    /// saved as HTML, the «url:» of a Markdown capture. Empty when it has none: this only labels a summary, so a document it cannot read never stops one.
    /// </summary>
    public static class DocumentSourceUrl
    {
        const int HeadChars = 256 * 1024;

        // The article's link has to be in this share of the top of the page: lower down it is a link of the text, not of the header
        const double LinkArea = 0.4;
        // Above this height is the page header printed in the margin, for a style sheet that hides the link under the title
        const double PageHeader = 0.92;

        static readonly Regex HtmlLink = new Regex(@"class=""dp-link""[^>]*>\s*<a\s+href=""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex HtmlBase = new Regex(@"<base\s+href=""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex FrontMatter = new Regex(@"\A﻿?---\r?\n(.*?)^---", RegexOptions.Singleline | RegexOptions.Multiline | RegexOptions.Compiled);
        static readonly Regex FrontMatterUrl = new Regex(@"^url:[ \t]*(\S+)", RegexOptions.Multiline | RegexOptions.Compiled);

        public static string Find(string path)
        {
            try
            {
                switch ((Path.GetExtension(path) ?? "").ToLowerInvariant())
                {
                    case ".pdf": return FromPdf(path);
                    case ".html": case ".htm": return FromHtml(Head(path));
                    case ".md": case ".markdown": return FromMarkdown(Head(path));
                    default: return "";
                }
            }
            // PdfPig throws its own kinds on a damaged file
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return ""; }
        }

        static string Head(string path)
        {
            using (var reader = new StreamReader(path))
            {
                var buffer = new char[HeadChars];
                return new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
            }
        }

        static string FromHtml(string html)
        {
            var match = HtmlLink.Match(html);
            if (!match.Success) match = HtmlBase.Match(html);
            return match.Success ? WebAddress(WebUtility.HtmlDecode(match.Groups[1].Value)) : "";
        }

        static string FromMarkdown(string text)
        {
            var header = FrontMatter.Match(text);
            if (!header.Success) return "";
            var url = FrontMatterUrl.Match(header.Groups[1].Value);
            return url.Success ? WebAddress(url.Groups[1].Value) : "";
        }

        static string FromPdf(string path) => PdfFontTolerance.Read(options =>
        {
            using (var document = options == null ? PdfDocument.Open(path) : PdfDocument.Open(path, options))
            {
                var page = document.GetPage(1);
                var words = PdfLetters.WordsOf(page).ToList();
                var top = page.GetAnnotations().Where(a => a.Type == AnnotationType.Link && a.Action is UriAction)
                    .OrderByDescending(a => a.Rectangle.Top).FirstOrDefault();
                if (top != null && top.Rectangle.Top > page.Height * (1 - LinkArea))
                {
                    var uri = ((UriAction)top.Action).Uri ?? "";
                    // Only a link that shows its own address: «pulsa aquí» at the top of a page says nothing about where the document came from
                    var shown = words.Where(w => Inside(w, top.Rectangle)).Select(w => Plain(w.Text).TrimEnd('…')).FirstOrDefault(t => t.StartsWith("http", StringComparison.OrdinalIgnoreCase));
                    if (shown != null && uri.StartsWith(shown, StringComparison.OrdinalIgnoreCase)) return WebAddress(uri);
                }
                var header = words.Where(w => w.BoundingBox.Bottom > page.Height * PageHeader).Select(w => Plain(w.Text))
                    .FirstOrDefault(t => t.StartsWith("http", StringComparison.OrdinalIgnoreCase));
                return header == null || header.EndsWith("…", StringComparison.Ordinal) ? "" : WebAddress(header); // a long address is cut there: half of one is no use
            }
        });

        static bool Inside(Word word, PdfRectangle area)
        {
            var box = word.BoundingBox;
            var x = (box.Left + box.Right) / 2;
            var y = (box.Bottom + box.Top) / 2;
            return x >= area.Left && x <= area.Right && y >= area.Bottom && y <= area.Top;
        }

        // Some fonts turn the «fi» of an address into one glyph
        static string Plain(string text) => text.Replace("ﬁ", "fi").Replace("ﬂ", "fl").Replace("ﬀ", "ff").Replace("ﬃ", "ffi").Replace("ﬄ", "ffl");

        static string WebAddress(string text) =>
            Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? text : "";
    }
}
