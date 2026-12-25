using System.Net;
using System.Text;
using AngleSharp.Dom;
using Ganss.Xss;
using Markdig;

namespace Scrinium.Feeds
{
    /// <summary>Markdown notes (the AI summaries, captured web pages) as a readable page for the preview pane.</summary>
    public static class MarkdownView
    {
        // Raw HTML in a note is dropped: the preview must never run what a captured page contained
        static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
            .UseAdvancedExtensions().UseYamlFrontMatter().DisableHtml().Build();

        // The closing line of the AI summaries, in the saved notes too. With HTML disabled it would show its tags, so it becomes emphasis in Markdown
        static readonly System.Text.RegularExpressions.Regex SummaryFooter = new System.Text.RegularExpressions.Regex(
            @"^<small><em>(.+?)</em></small>[ \t]*(?=\r?$)", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.Compiled);

        // A backslash before a parenthesis is an escape for Markdown, and an underscore inside a formula would start emphasis: \( … \) and \[ … \] go through Markdig as a word
        static readonly System.Text.RegularExpressions.Regex Formula = new System.Text.RegularExpressions.Regex(
            @"(?<!\\)\\\((.+?)(?<!\\)\\\)|(?<!\\)\\\[(.+?)(?<!\\)\\\]", System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.Compiled);

        static string HideFormulas(string markdown, List<string> hidden) => Formula.Replace(markdown, match =>
        {
            hidden.Add(match.Value);
            return "SCRINIUMFORMULA" + (hidden.Count - 1) + "X";
        });

        static string ShowFormulas(string text, List<string> hidden, bool encode)
        {
            for (var i = hidden.Count - 1; i >= 0; i--)
                text = text.Replace("SCRINIUMFORMULA" + i + "X", encode ? WebUtility.HtmlEncode(hidden[i]) : hidden[i]);
            return text;
        }

        public const string Policy = "default-src 'none'; img-src * data: file:; style-src 'unsafe-inline'";

        public static bool IsMarkdown(string path) =>
            path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase);

        /// <summary>The style the notes have unless the user edits it (Configuración › Markdown). Light/dark follows the system through Canvas/CanvasText.</summary>
        public const string DefaultCss =
            ":root { color-scheme: light dark; }\n" +
            "body { font: 15px/1.6 'Segoe UI', sans-serif; margin: 0 auto; padding: 0 20px 24px; max-width: 860px; background: Canvas; color: CanvasText; word-wrap: break-word; }\n" +
            "header { position: sticky; top: 0; background: Canvas; color: GrayText; padding: 8px 0; border-bottom: 1px solid GrayText; margin-bottom: 12px; font-size: 13px; }\n" +
            "h1, h2, h3 { line-height: 1.25; }\n" +
            "h1 { font-size: 1.7em; text-align: center; }\n" +
            "h2 { font-size: 1.35em; border-bottom: 1px solid #8884; padding-bottom: 3px; }\n" +
            "p, li { text-align: justify; }\n" +
            "a { color: #2f7fd1; overflow-wrap: anywhere; }\n" + // a long address (a captured video's) would otherwise leave a justified line full of gaps
            "img { max-width: 100%; }\n" +
            "blockquote { margin: 0; padding: 2px 14px; border-left: 4px solid #8886; color: GrayText; }\n" +
            "code, pre { font: 13px Consolas, monospace; background: #8882; border-radius: 3px; }\n" +
            "code { padding: 1px 4px; }\n" +
            "pre { padding: 10px; overflow: auto; }\n" +
            "pre code { background: none; padding: 0; }\n" +
            "table { border-collapse: collapse; }\n" +
            "td, th { border: 1px solid #8886; padding: 4px 8px; }\n";

        /// <summary>
        /// The «Contenido» list of the Markdown and ePub previews: a <c>details.aq-toc</c> at the right of the fixed title bar (<c>.aq-head</c>, with the
        /// title in <c>.aq-name</c>) whose list drops down over the text. The app's injected script closes it after a jump, on Esc or a click elsewhere.
        /// </summary>
        public const string ContentsCss =
            ".aq-head{display:flex;align-items:center;gap:12px}.aq-name{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}" +
            ".aq-toc{position:relative;flex:none;font:600 13px 'Segoe UI',sans-serif}" +
            ".aq-toc summary{cursor:pointer;color:#2f7fd1;list-style:none;padding:2px 6px;border-radius:4px;user-select:none}" +
            ".aq-toc summary::-webkit-details-marker{display:none}.aq-toc summary::after{content:' \\25BE'}.aq-toc[open] summary{background:#2f7fd122}" +
            ".aq-toc ol{position:absolute;right:0;top:calc(100% + 8px);width:min(28em,85vw);max-height:70vh;overflow:auto;margin:0;padding:8px 12px;list-style:none;" +
            "background:Canvas;color:CanvasText;border:1px solid #8886;border-radius:6px;box-shadow:0 6px 20px #0003;font:14px/1.4 'Segoe UI',sans-serif}" +
            ".aq-toc li{text-align:left;margin:3px 0}.aq-toc a{text-decoration:none;color:#2f7fd1}.aq-toc a:hover{text-decoration:underline}" +
            ".aq-toc .l2{margin-left:1.2em}.aq-toc .l3{margin-left:2.4em}.aq-toc .l4{margin-left:3.6em}";

        /// <summary>
        /// The images a captured note carries inside it (<see cref="MarkdownImages"/>): a <c>data:image/…</c> address, only in an image. Allowing the
        /// <c>data</c> scheme everywhere would also let a link of the note open a page written in its own address.
        /// </summary>
        static void AllowEmbeddedImages(HtmlSanitizer sanitizer) =>
            sanitizer.FilterUrl += (_, e) =>
            {
                if (e.SanitizedUrl == null && string.Equals(e.Tag?.LocalName, "img", StringComparison.OrdinalIgnoreCase)
                    && e.OriginalUrl != null && e.OriginalUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                    e.SanitizedUrl = e.OriginalUrl;
            };

        /// <summary>
        /// The note as the body of an article, for <see cref="MarkdownArticle"/>: no page, no style, no title bar. <paramref name="folder"/> (a file:// address ending in /)
        /// turns its relative images and links into addresses of that folder, the only file:// ones it keeps: the note is the user's own file, opened from there.
        /// </summary>
        public static string ToArticleBody(string markdown, string folder)
        {
            var sanitizer = new HtmlSanitizer();
            sanitizer.AllowedSchemes.Add("scrinium");
            sanitizer.AllowedSchemes.Add("file");
            AllowEmbeddedImages(sanitizer);
            var formulas = new List<string>();
            var written = HideFormulas(SummaryFooter.Replace(markdown ?? "", "*$1*"), formulas);
            return TexMath.Render(ShowFormulas(sanitizer.Sanitize(Markdown.ToHtml(written, Pipeline), folder), formulas, true));
        }

        /// <param name="css">The style sheet to use; null or blank = <see cref="DefaultCss"/>.</param>
        /// <param name="contents">Adds a «Contenido (n)» list of the headings at the top (with two or more), as the ePub preview has.</param>
        /// <param name="reading">Opaque value for the preview's reading-position script (a meta tag the page itself never runs); null = none.</param>
        public static string ToPage(string markdown, string title, string css = null, bool contents = false, string reading = null)
        {
            var sanitizer = new HtmlSanitizer();
            sanitizer.AllowedSchemes.Add("scrinium"); // links to documents (scrinium://doc/<id>), opened by the app
            AllowEmbeddedImages(sanitizer);
            var headings = new List<(int Level, string Id, string Text)>();
            if (contents)
            {
                // After sanitizing, so the ids are ours and not something the note wrote
                sanitizer.PostProcessNode += (_, e) =>
                {
                    if (e.Node is IElement element && element.LocalName.Length == 2 && element.LocalName[0] == 'h' && element.LocalName[1] >= '1' && element.LocalName[1] <= '4')
                    {
                        var id = "aq-h-" + (headings.Count + 1);
                        element.Id = id;
                        headings.Add((element.LocalName[1] - '0', id, element.TextContent.Trim()));
                    }
                };
            }
            var formulas = new List<string>();
            var written = HideFormulas(SummaryFooter.Replace(markdown ?? "", "*$1*"), formulas);
            // After sanitizing: MathML is not in its list, and this is made here, not by the note
            var body = TexMath.Render(ShowFormulas(sanitizer.Sanitize(Markdown.ToHtml(written, Pipeline)), formulas, true));
            for (var h = 0; h < headings.Count; h++) headings[h] = (headings[h].Level, headings[h].Id, ShowFormulas(headings[h].Text, formulas, false));
            // A style sheet cannot close its own element and start writing markup
            var sheet = (string.IsNullOrWhiteSpace(css) ? DefaultCss : css).Replace("</style", "<\\/style");
            var page = new StringBuilder("<!doctype html><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"" + Policy + "\">");
            if (reading != null) page.Append("<meta name=\"aq-reading\" content=\"").Append(WebUtility.HtmlEncode(reading)).Append("\">");
            page.Append("<base target=\"_blank\"><style>").Append(sheet).Append("</style>");
            if (headings.Count < 2)
                return page.Append("<body><header>").Append(WebUtility.HtmlEncode(title)).Append("</header>").Append(body).ToString();

            // The list lives in the title bar, which stays on top (even with a style sheet of the user's that does not fix it), so it is one click away anywhere
            page.Append("<style>body > header{position:sticky;top:0;z-index:5}").Append(ContentsCss)
                .Append("h1,h2,h3,h4{scroll-margin-top:52px}</style>"); // the bar would cover the heading
            page.Append("<body><header class=\"aq-head\"><span class=\"aq-name\">").Append(WebUtility.HtmlEncode(title)).Append("</span>");
            var top = headings.Min(h => h.Level);
            page.Append("<details class=\"aq-toc\"><summary>Contenido (").Append(headings.Count).Append(")</summary><ol>");
            foreach (var h in headings)
                page.Append("<li class=\"l").Append(h.Level - top + 1).Append("\"><a target=\"_self\" href=\"#").Append(h.Id).Append("\">")
                    .Append(WebUtility.HtmlEncode(h.Text.Length > 0 ? h.Text : "(sin título)")).Append("</a></li>");
            page.Append("</ol></details></header>");
            return page.Append(body).ToString();
        }
    }
}
