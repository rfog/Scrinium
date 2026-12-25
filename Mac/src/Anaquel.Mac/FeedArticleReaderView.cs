using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Scrinium.Feeds;

namespace Anaquel.Mac;

internal static class FeedArticleReaderView
{
    private const int MaximumHtmlCharacters = 2 * 1024 * 1024;

    public static Control Build(FeedEntry entry)
    {
        var content = entry.ContentHtml ?? string.Empty;
        if (content.Length > MaximumHtmlCharacters) content = content[..MaximumHtmlCharacters];
        var safeHtml = FullArticleFetcher.Sanitize(content, entry.Link);
        var document = new HtmlParser().ParseDocument("<!doctype html><html><body>" + safeHtml + "</body></html>");
        var article = new StackPanel { Spacing = 10, Margin = new Avalonia.Thickness(18) };
        article.Children.Add(new TextBlock
        {
            Text = entry.Title,
            FontSize = 25,
            FontWeight = FontWeight.Bold,
            TextWrapping = TextWrapping.Wrap,
        });
        var meta = string.Join(" · ", new[]
        {
            entry.SourceName,
            entry.Author,
            entry.Published?.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture),
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (meta.Length > 0)
            article.Children.Add(new TextBlock { Text = meta, Opacity = 0.72, TextWrapping = TextWrapping.Wrap });
        if (Uri.TryCreate(entry.Link, UriKind.Absolute, out var entryLink) && entryLink.Scheme is "http" or "https")
            article.Children.Add(LinkButton(entryLink, entry.Link));
        if (string.IsNullOrWhiteSpace(content))
        {
            article.Children.Add(new TextBlock { Text = "Este feed no incluye contenido de artículo. Usa «Descargar artículo completo» para obtenerlo.", TextWrapping = TextWrapping.Wrap });
            return article;
        }
        if (content.Length > MaximumHtmlCharacters)
            article.Children.Add(new TextBlock { Text = "El artículo supera el límite de vista previa; se muestra el primer tramo.", Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        if (document.Body is not null)
            foreach (var node in document.Body.ChildNodes) AppendBlock(article, node);
        return article;
    }

    private static void AppendBlock(StackPanel parent, INode node)
    {
        if (node is IText text)
        {
            if (!string.IsNullOrWhiteSpace(text.Data)) parent.Children.Add(new TextBlock { Text = text.Data.Trim(), TextWrapping = TextWrapping.Wrap });
            return;
        }
        if (node is not IElement element) return;
        var tag = element.LocalName.ToLowerInvariant();
        if (tag is "script" or "style" or "noscript" or "template" or "svg" or "math") return;
        if (tag is "ul" or "ol")
        {
            var index = 0;
            foreach (var child in element.Children)
            {
                if (child.LocalName.Equals("li", StringComparison.OrdinalIgnoreCase))
                {
                    index++;
                    var item = CreateTextBlock(child, tag == "ol" ? index + ". " : "• ");
                    parent.Children.Add(item);
                }
                else AppendBlock(parent, child);
            }
            return;
        }
        if (tag == "li") { parent.Children.Add(CreateTextBlock(element, "• ")); return; }
        if (tag == "img")
        {
            var alt = element.GetAttribute("alt");
            parent.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(alt) ? "[Imagen del artículo]" : "[Imagen: " + alt + "]", Opacity = 0.72, TextWrapping = TextWrapping.Wrap });
            return;
        }
        if (tag == "hr") { parent.Children.Add(new Separator { Margin = new Avalonia.Thickness(0, 6) }); return; }
        if (tag is "p" or "div" or "section" or "article" or "header" or "footer" or "main" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "blockquote" or "pre")
        {
            var block = CreateTextBlock(element);
            if (tag.StartsWith('h'))
            {
                block.FontWeight = FontWeight.Bold;
                block.FontSize = tag switch { "h1" => 22, "h2" => 19, "h3" => 17, _ => 15 };
            }
            if (tag == "pre") block.FontFamily = new FontFamily("Menlo, monospace");
            if (tag == "blockquote")
                parent.Children.Add(new Border { BorderBrush = Brushes.Gray, BorderThickness = new Avalonia.Thickness(3, 0, 0, 0), Padding = new Avalonia.Thickness(12, 2), Child = block });
            else parent.Children.Add(block);
            return;
        }
        foreach (var child in element.ChildNodes) AppendBlock(parent, child);
    }

    private static TextBlock CreateTextBlock(IElement element, string prefix = "")
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 23 };
        if (prefix.Length > 0) block.Inlines!.Add(new Run(prefix));
        AppendInline(block, element, bold: false, italic: false, code: false);
        return block;
    }

    private static void AppendInline(TextBlock block, INode node, bool bold, bool italic, bool code)
    {
        if (node is IText text)
        {
            if (text.Data.Length == 0) return;
            var run = new Run(text.Data)
            {
                FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
                FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
            };
            if (code) run.FontFamily = new FontFamily("Menlo, monospace");
            block.Inlines!.Add(run);
            return;
        }
        if (node is not IElement element) return;
        var tag = element.LocalName.ToLowerInvariant();
        if (tag is "script" or "style" or "noscript" or "svg" or "math") return;
        if (tag == "br") { block.Inlines!.Add(new LineBreak()); return; }
        if (tag == "img")
        {
            var alt = element.GetAttribute("alt");
            block.Inlines!.Add(new Run(string.IsNullOrWhiteSpace(alt) ? "[imagen]" : "[imagen: " + alt + "]") { FontStyle = FontStyle.Italic });
            return;
        }
        if (tag == "a" && Uri.TryCreate(element.GetAttribute("href"), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            var label = string.IsNullOrWhiteSpace(element.TextContent) ? uri.Host : element.TextContent.Trim();
            block.Inlines!.Add(new InlineUIContainer { Child = LinkButton(uri, label) });
            return;
        }
        var nestedBold = bold || tag is "b" or "strong";
        var nestedItalic = italic || tag is "i" or "em";
        var nestedCode = code || tag is "code" or "kbd" or "samp";
        foreach (var child in element.ChildNodes) AppendInline(block, child, nestedBold, nestedItalic, nestedCode);
    }

    private static HyperlinkButton LinkButton(Uri uri, string label)
    {
        var button = new HyperlinkButton
        {
            Content = label,
            NavigateUri = uri,
            Padding = new Avalonia.Thickness(0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
        };
        return button;
    }
}
