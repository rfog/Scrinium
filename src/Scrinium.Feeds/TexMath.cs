using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Jint;
using Jint.Native;

namespace Scrinium.Feeds;

/// <summary>
/// LaTeX formulas as the web writes them for MathJax (\( … \), \[ … \], $$ … $$ and bare environments), turned into MathML. Articles are shown and printed
/// with scripts off, so MathJax never runs; MathML needs no script, no font of ours and works in every browser and PDF renderer the apps use. KaTeX does the
/// conversion inside the process (Jint, no browser). A formula it cannot read stays as it was written.
/// </summary>
public static class TexMath
{
    const int MaxFormulaChars = 4000;
    const int MaxFormulas = 2000;
    static readonly TimeSpan PageBudget = TimeSpan.FromSeconds(20);

    // Not after a backslash: «\\[2pt]» is a line break with a gap inside a formula, and «\\(» a line break and a parenthesis
    static readonly Regex Formula = new Regex(
        @"(?<!\\)\\\((?<inline>.+?)(?<!\\)\\\)" +
        @"|(?<!\\)\\\[(?<display>.+?)(?<!\\)\\\]" +
        @"|\$\$(?<display>.+?)\$\$" +
        @"|(?<display>\\begin\{(?<env>equation|align|alignat|gather|multline|flalign)\*?\}.+?\\end\{\k<env>\*?\})",
        RegexOptions.Singleline | RegexOptions.Compiled);

    // Inside these a formula's source is what the author wants to show
    static readonly HashSet<string> Literal = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "pre", "code", "kbd", "samp", "script", "style", "textarea", "math", "svg", "title",
    };

    // WordPress rewrites the text of a post, formulas included: <br> at line ends, typographic dashes and quotes. This stands for the <br> while a run is searched
    const char LineBreak = '';

    static readonly object Gate = new object();
    static Engine? _engine;
    static JsValue? _render;
    static bool _unavailable;

    public static bool MayHaveMath(string? html) =>
        !string.IsNullOrEmpty(html) && (html.Contains("\\(", StringComparison.Ordinal) || html.Contains("\\[", StringComparison.Ordinal)
            || html.Contains("$$", StringComparison.Ordinal) || html.Contains("\\begin{", StringComparison.Ordinal));

    /// <summary>The HTML fragment with its formulas as MathML. It comes back untouched when it has none.</summary>
    public static string Render(string? html)
    {
        if (html == null || !MayHaveMath(html)) return html ?? "";
        try
        {
            var document = new HtmlParser().ParseDocument("<!DOCTYPE html><html><body>" + html + "</body></html>");
            var body = document.Body;
            if (body == null) return html;
            var parents = body.Descendants<IText>().Where(t => MayHaveMath(t.Data)).Select(t => t.Parent).OfType<IElement>().Distinct().ToList();
            var budget = new Budget();
            var changed = false;
            foreach (var parent in parents)
                if (!IsLiteral(parent) && RenderChildren(document, parent, budget)) changed = true;
            return changed ? body.InnerHtml : html;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return html; } // an article with its formulas unformatted is still the article
    }

    static bool IsLiteral(IElement element)
    {
        for (var e = element; e != null; e = e.ParentElement)
            if (Literal.Contains(e.LocalName)) return true;
        return false;
    }

    // A run is text with only <br> in between: the most a formula can span, because anything else inside it was not written as part of the formula
    static bool RenderChildren(IDocument document, IElement parent, Budget budget)
    {
        var changed = false;
        var run = new List<INode>();
        foreach (var child in parent.ChildNodes.ToArray().Append(null))
        {
            if (child is IText || (child is IElement { LocalName: "br" } && run.Count > 0)) { run.Add(child); continue; }
            if (RenderRun(document, parent, run, child, budget)) changed = true;
            run.Clear();
        }
        return changed;
    }

    static bool RenderRun(IDocument document, IElement parent, List<INode> run, INode? next, Budget budget)
    {
        if (run.Count == 0) return false;
        var text = new StringBuilder();
        foreach (var node in run) text.Append(node is IText t ? t.Data : LineBreak.ToString());
        var source = text.ToString();
        if (!MayHaveMath(source)) return false;

        var html = new StringBuilder();
        var position = 0;
        var converted = false;
        foreach (Match match in Formula.Matches(source))
        {
            var display = match.Groups["display"].Success;
            var math = budget.Allows() ? ToMathMl(Clean((display ? match.Groups["display"] : match.Groups["inline"]).Value), display) : null;
            if (math == null) continue;
            html.Append(EncodeText(source.Substring(position, match.Index - position))).Append(math);
            position = match.Index + match.Length;
            converted = true;
        }
        if (!converted) return false;
        html.Append(EncodeText(source.Substring(position)));

        var holder = document.CreateElement("span");
        holder.InnerHtml = html.ToString();
        foreach (var node in holder.ChildNodes.ToArray()) parent.InsertBefore(node, run[0]);
        foreach (var node in run) parent.RemoveChild(node);
        return true;
    }

    static string EncodeText(string text) => WebUtility.HtmlEncode(text).Replace(LineBreak.ToString(), "<br>");

    static string Clean(string tex) => tex.Replace(LineBreak, '\n').Replace(' ', ' ')
        .Replace('–', '-').Replace('—', '-').Replace('’', '\'').Replace('‘', '\'').Replace('“', '"').Replace('”', '"')
        .Replace("…", "\\dots ").Trim();

    /// <summary>The MathML of a formula, or null when KaTeX cannot read it. Its output has no links or styles from the source: «trust» stays off.</summary>
    static string? ToMathMl(string tex, bool display)
    {
        if (tex.Length == 0 || tex.Length > MaxFormulaChars) return null;
        lock (Gate)
        {
            try
            {
                if (!EnsureEngine()) return null;
                var result = _engine!.Invoke(_render!, tex, display);
                return result.IsString() ? result.AsString() : null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; } // a formula it does not know, or one that takes too long
        }
    }

    static bool EnsureEngine()
    {
        if (_render != null) return true;
        if (_unavailable) return false;
        try
        {
            using var stream = typeof(TexMath).Assembly.GetManifestResourceStream("Scrinium.Feeds.katex.min.js")
                ?? throw new InvalidOperationException("Falta katex.min.js");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            // The formula comes from a third party's feed: the limits are for one that was written to hang whoever reads it
            var engine = new Engine(options => options.LimitRecursion(2000).LimitMemory(256L * 1024 * 1024).TimeoutInterval(TimeSpan.FromSeconds(15)));
            engine.Execute(reader.ReadToEnd());
            engine.Execute("function scriniumMath(tex, display) { return katex.renderToString(tex, { displayMode: display, output: 'mathml', throwOnError: true, strict: 'ignore', trust: false, maxExpand: 1000, maxSize: 20 }); }");
            _render = engine.GetValue("scriniumMath");
            _engine = engine;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _unavailable = true;
            Trace.TraceWarning("TexMath: " + ex.Message);
            return false;
        }
    }

    sealed class Budget
    {
        readonly Stopwatch _clock = Stopwatch.StartNew();
        int _count;
        public bool Allows() => ++_count <= MaxFormulas && _clock.Elapsed < PageBudget;
    }
}
