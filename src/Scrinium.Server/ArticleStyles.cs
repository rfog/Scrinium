using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Feeds;

namespace Scrinium.Server;

/// <summary>The style sheets of the reader's articles: those of the data folder and the shared one, the ones built into the server, and the extra one of the shared profile.</summary>
sealed class ArticleStyles
{
    const string BuiltInCssPrefix = "Scrinium.Server.css.";

    // Only for when the sheet cannot be read
    const string FallbackCss = "body{font:16px/1.6 system-ui,sans-serif;margin:0;color:#1d1d1f;background:#fff}img,video,iframe{max-width:100%;height:auto}pre{overflow:auto}";

    /// <summary>Lines of about 75 characters, centred, however wide the screen: on a tablet or on a monitor they would otherwise be too long to read. Only on screen; the page of a PDF sets its own width.</summary>
    public const string ColumnCss = "\nbody{max-width:34em;margin-left:auto;margin-right:auto}";

    /// <summary>
    /// The Markdown notes bigger in the webapps: their sheet is the one of the desktop apps, 15 px, small on a phone or tablet. Always, with no media query:
    /// only the server's pages carry it, and the desktop apps show their notes with their own renderer, so «served by the server» is what tells the webapp
    /// apart. A font size and not <c>zoom</c> (3.0.9 to 3.6.1): the iPad mini ignored the zoom and kept 15 px (its line pitch measured on a screenshot, 24 px),
    /// while the Fold applied it and its text came out too big (26/11/2026); a size is the same everywhere. 18 px for the text, the headings follow in em;
    /// the title bar, its contents list and code a little smaller. <c>html</c> in front so it outweighs the sheet and the contents list's rules, which come later.
    /// A sheet of the user that sets each element in px keeps those. <c>text-size-adjust</c> stops Safari on iOS from enlarging some blocks on its own when
    /// pinching, which made the text jump.
    /// </summary>
    public const string WebScaleCss = "\n@media screen{html{-webkit-text-size-adjust:100%;text-size-adjust:100%}html body{font-size:18px}" +
        "html body>header,html .aq-toc{font-size:15px}html .aq-toc ol{font-size:16px}html code,html pre{font-size:.86em}}";

    /// <summary>
    /// With the device in dark mode, black (OLED pixels off) and light grey text, like the rest of the web. It goes after every sheet, the chosen one too,
    /// because those are light pages for print: on screen their colors, and those a feed writes in its own markup, give way. Only on screen: never in a PDF.
    /// </summary>
    public const string DarkCss = "\n@media screen and (prefers-color-scheme: dark){" +
        ":root{color-scheme:dark;--ink:#c4c4c4;--muted:#80858c;--line:#26282c;--accent:#3aa8bb}" +
        // The title bar of a note stays on top while scrolling: it must stay opaque (the id in :not only raises its weight over the rule below)
        "html,body,html body>header:not(#aq-none){background:#000 !important;color:#c4c4c4 !important}" +
        "body *:not(a):not(mark):not(pre):not(code){color:inherit !important;background-color:transparent !important;border-color:#26282c !important}" +
        ".dp-meta,figcaption,blockquote{color:#80858c !important}" +
        "a{color:#3aa8bb !important}" +
        "pre,code{background-color:#121315 !important;color:inherit !important}" +
        "mark{background:#4d4200 !important;color:#c4c4c4 !important}" +
        "img,video{filter:brightness(.85)}" +
        "}";

    // The sheet is meant for a page with its margins set by the PDF profile; a frame has none
    const string FrameCss = "\nbody{padding:12px;word-wrap:break-word}" + ColumnCss + DarkCss;

    readonly ServerContext _context;
    readonly FeedCss _css;

    public ArticleStyles(ServerContext context)
    {
        _context = context;
        _css = new FeedCss(context.DataDir, () => context.Machine.SharedFolder, BuiltInSheets);
    }

    static IEnumerable<BuiltInCss> BuiltInSheets()
    {
        var assembly = typeof(ArticleStyles).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(BuiltInCssPrefix, StringComparison.Ordinal)))
            yield return new BuiltInCss(resource.Substring(BuiltInCssPrefix.Length), () => assembly.GetManifestResourceStream(resource));
    }

    /// <summary>The style of the articles in the apps: the default sheet plus the extra one of the shared profile.</summary>
    /// <param name="chosen">A sheet that takes the place of the extra one, as the style menu of the apps does; null for the profile's.</param>
    public string ArticleCss(string chosen = null) => Sheet("default.css", chosen) + FrameCss;

    /// <summary>For a PDF: the sheet of the page profile with the chosen one over it, and without the frame's margin, since the page has its own.</summary>
    public string PrintCss(string profileSheet, string chosen) => Sheet(profileSheet, chosen);

    string Sheet(string baseSheet, string chosen)
    {
        var css = "";
        try
        {
            var extra = string.IsNullOrEmpty(chosen) ? _context.Shared()?.FeedCustomCss : chosen;
            css = _css.LoadAsync(baseSheet, extra).GetAwaiter().GetResult();
            // A profile whose sheet this server does not have keeps the default one under the chosen style
            if (_css.Load(baseSheet).Length == 0 && baseSheet != "default.css") css = _css.LoadAsync("default.css", extra).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { PlatformServices.Log.Warn("No se pudo leer el CSS de los feeds", ex); }
        // The sheets may come from a shared folder: they cannot close their element and start writing markup
        return (string.IsNullOrWhiteSpace(css) ? FallbackCss : css).Replace("</style", "<\\/style", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The sheets an article can be shown with besides the default one.</summary>
    public IReadOnlyList<string> CssChoices() => _css.Files().Where(n => !n.Equals("default.css", StringComparison.OrdinalIgnoreCase)).ToList();
}
