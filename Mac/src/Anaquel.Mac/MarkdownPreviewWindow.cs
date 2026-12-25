using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anaquel.Mac;

/// <summary>A local, non-executing Markdown reader for Inbox notes and indexed Markdown files.</summary>
internal sealed class MarkdownPreviewWindow : Window
{
    private static readonly Regex InlinePattern = new(@"(\*\*[^*]+\*\*|~~[^~]+~~|`[^`]+`|(?<!\*)\*[^*]+\*(?!\*))", RegexOptions.Compiled);

    public MarkdownPreviewWindow(string title, string markdown)
    {
        Title = "Markdown — " + title;
        Width = 820;
        Height = 760;
        MinWidth = 520;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var content = new StackPanel { Spacing = 7, Margin = new Avalonia.Thickness(26, 18) };
        var inCodeBlock = false;
        var codeLines = new List<string>();
        foreach (var line in (markdown ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (inCodeBlock) AddCodeBlock(content, codeLines);
                codeLines.Clear();
                inCodeBlock = !inCodeBlock;
                continue;
            }
            if (inCodeBlock) { codeLines.Add(line); continue; }
            AddMarkdownLine(content, line);
        }
        if (inCodeBlock) AddCodeBlock(content, codeLines);
        Content = new ScrollViewer
        {
            Content = content,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
    }

    private static void AddMarkdownLine(StackPanel panel, string source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            panel.Children.Add(new Border { Height = 3 });
            return;
        }

        var line = source.TrimEnd();
        var heading = Regex.Match(line, @"^\s{0,3}(#{1,6})\s+(.+?)\s*#*\s*$");
        if (heading.Success)
        {
            var depth = heading.Groups[1].Length;
            panel.Children.Add(CreateText(heading.Groups[2].Value, 29 - (depth - 1) * 3, FontWeight.Bold,
                new Avalonia.Thickness(0, depth == 1 ? 10 : 6, 0, 2)));
            return;
        }

        if (Regex.IsMatch(line, @"^\s{0,3}([-*_])(?:\s*\1){2,}\s*$"))
        {
            panel.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(80, 128, 128, 128)), Margin = new Avalonia.Thickness(0, 7) });
            return;
        }

        var quote = Regex.Match(line, @"^\s{0,3}>\s?(.*)$");
        if (quote.Success)
        {
            var text = CreateText(quote.Groups[1].Value, 15, FontWeight.Normal, new Avalonia.Thickness(10, 3));
            panel.Children.Add(new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(92, 145, 190)), BorderThickness = new Avalonia.Thickness(3, 0, 0, 0), Child = text });
            return;
        }

        var list = Regex.Match(line, @"^(\s*)([-+*]|\d+[.)])\s+(.+)$");
        if (list.Success)
        {
            var depth = Math.Min(6, list.Groups[1].Length / 2);
            var marker = Regex.IsMatch(list.Groups[2].Value, @"^\d") ? list.Groups[2].Value : "•";
            var text = CreateText(marker + "  " + list.Groups[3].Value, 15, FontWeight.Normal,
                new Avalonia.Thickness(18 + depth * 18, 1, 0, 1));
            panel.Children.Add(text);
            return;
        }

        if (line.TrimStart().StartsWith("<", StringComparison.Ordinal))
        {
            // Embedded HTML is deliberately displayed as text, never interpreted.
            panel.Children.Add(CreateText(line, 14, FontWeight.Normal, new Avalonia.Thickness(0, 1)));
            return;
        }

        panel.Children.Add(CreateText(line, 15, FontWeight.Normal, new Avalonia.Thickness(0, 1)));
    }

    private static TextBlock CreateText(string text, double size, FontWeight weight, Avalonia.Thickness margin)
    {
        var block = new TextBlock { FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap, Margin = margin, LineHeight = size * 1.55 };
        var inlines = block.Inlines!;
        var position = 0;
        foreach (Match match in InlinePattern.Matches(text))
        {
            if (match.Index > position) inlines.Add(new Run(text[position..match.Index]));
            var value = match.Value;
            if (value.StartsWith("**", StringComparison.Ordinal))
                inlines.Add(new Run(value[2..^2]) { FontWeight = FontWeight.Bold });
            else if (value.StartsWith("~~", StringComparison.Ordinal))
                inlines.Add(new Run(value[2..^2]) { TextDecorations = TextDecorations.Strikethrough });
            else if (value.StartsWith('`'))
                inlines.Add(new Run(value[1..^1]) { FontFamily = new FontFamily("Menlo, monospace"), Background = new SolidColorBrush(Color.FromArgb(28, 128, 128, 128)) });
            else
                inlines.Add(new Run(value[1..^1]) { FontStyle = FontStyle.Italic });
            position = match.Index + match.Length;
        }
        if (position < text.Length) inlines.Add(new Run(text[position..]));
        return block;
    }

    private static void AddCodeBlock(StackPanel panel, IReadOnlyList<string> lines)
    {
        var code = new TextBlock
        {
            Text = string.Join(Environment.NewLine, lines),
            FontFamily = new FontFamily("Menlo, monospace"),
            FontSize = 13,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Avalonia.Thickness(12, 8),
        };
        panel.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(24, 128, 128, 128)),
            CornerRadius = new Avalonia.CornerRadius(6),
            Child = new ScrollViewer { Content = code, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto },
        });
    }
}
