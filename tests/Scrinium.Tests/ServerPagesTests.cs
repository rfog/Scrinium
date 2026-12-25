using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Scrinium.Core.Platform;
using Scrinium.Server;
using Xunit;

namespace Scrinium.Core.Tests;

/// <summary>What the web shows with a style: the Markdown notes of the Inbox and the feed articles, and asking for the whole article.</summary>
[Collection("server")]
public sealed class ServerPagesTests : IDisposable
{
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "tmp-pages-" + Guid.NewGuid().ToString("N"));

    public ServerPagesTests()
    {
        PlatformServices.Paths = new ServerPaths(Path.Combine(_root, "data"));
        PlatformServices.RecycleBin = new TrashFolder(Path.Combine(_root, "data"));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    (ServerContext Context, ServerBackend Backend) Start()
    {
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "machine.json"), JsonSerializer.Serialize(new
        {
            Web = new { Enabled = true, AllowInbox = true },
        }));
        var context = new ServerContext(data);
        Directory.CreateDirectory(context.InboxPath);
        return (context, new ServerBackend(context, null));
    }

    [Fact]
    public async Task InboxMarkdownIsAStyledPage()
    {
        var (context, backend) = Start();
        File.WriteAllText(Path.Combine(context.InboxPath, "nota.md"), "# Título\n\nCon **negrita** y <script>alert(1)</script>");
        File.WriteAllText(Path.Combine(context.InboxPath, "nota.txt"), "# no es Markdown");

        var page = await backend.InboxMarkdownPageAsync("nota.md", default);
        Assert.Contains("<h1", page);
        Assert.Contains("<strong>negrita</strong>", page);
        Assert.Contains("color-scheme: light dark", page); // the default style
        Assert.DoesNotContain("<script", page);

        Assert.Null(await backend.InboxMarkdownPageAsync("nota.txt", default));
        Assert.Null(await backend.InboxMarkdownPageAsync("no-existe.md", default));
        Assert.Null(await backend.InboxMarkdownPageAsync("..\\nota.md", default));
    }

    [Fact]
    public async Task TheStylesCopiedFromTheAppAreUsed()
    {
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(Path.Combine(data, "css"));
        File.WriteAllText(Path.Combine(data, "css", "default.css"), "body { color: rebeccapurple }");
        File.WriteAllText(Path.Combine(data, "machine.json"), JsonSerializer.Serialize(new { Web = new { Enabled = true, AllowInbox = true }, MarkdownCss = "h1 { color: tomato }" }));
        var context = new ServerContext(data);
        Directory.CreateDirectory(context.InboxPath);
        File.WriteAllText(Path.Combine(context.InboxPath, "nota.md"), "# Título");

        var page = await new ServerBackend(context, null).InboxMarkdownPageAsync("nota.md", default);
        Assert.Contains("h1 { color: tomato }", page);
        Assert.DoesNotContain("color-scheme: light dark", page);

        // Reading its sheets must not put the built-in one back over the copy
        var sheets = new FeedCss(data, () => null, () => new[] { new BuiltInCss("default.css", () => new MemoryStream(Encoding.UTF8.GetBytes("distinto"))) });
        Assert.Equal("body { color: rebeccapurple }", sheets.Load("default.css"));
    }

    [Fact]
    public void ArticlesUseTheDefaultSheetInAColumnThatAPdfDoesNotHave()
    {
        var (context, _) = Start();
        var screen = context.Styles.ArticleCss();
        Assert.Contains("--accent: #16656e", screen); // default.css, embedded in the server
        Assert.Contains(ArticleStyles.ColumnCss, screen);
        Assert.DoesNotContain(ArticleStyles.ColumnCss, context.Styles.PrintCss("default.css", null));
    }
}
