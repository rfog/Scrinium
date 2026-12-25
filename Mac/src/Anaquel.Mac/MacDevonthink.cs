using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Scrinium.Core;

namespace Anaquel.Mac;

/// <summary>How this Mac reaches DEVONthink (local to the Mac: Windows and Linux have no DEVONthink). The token lives in the Keychain.</summary>
internal sealed class MacDevonthinkSettings
{
    public const string TransportHttp = "Http";
    public const string TransportStdio = "Stdio";

    /// <summary>Shows the «DEVONthink» branch under the local Inbox.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary><see cref="TransportHttp"/>: DEVONthink's MCP server on <see cref="Port"/> with the token; <see cref="TransportStdio"/>: its MCP helper as a child process (no port, no token).</summary>
    public string Transport { get; set; } = TransportHttp;
    public int Port { get; set; } = 8420;

    /// <summary>The MCP helper for the stdio transport; empty = the one inside DEVONthink.app.</summary>
    public string StdioCommand { get; set; } = "";
    public int MaxResults { get; set; } = 200;

    /// <summary>The databases read last time, and which of them the tree shows. Empty = read them when the branch opens, and show all.</summary>
    public List<MacDevonthinkDatabase> Databases { get; set; } = new();
}

internal sealed class MacDevonthinkDatabase
{
    public string Name { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string RootUuid { get; set; } = "";
    public bool Show { get; set; } = true;
}

/// <summary>A record of DEVONthink in the file list: a group to go into, or a document to preview and open in DEVONthink.</summary>
internal sealed record DevonthinkItem(string Uuid, string Name, string Type, string Kind, DateTime Modified,
    string DatabaseUuid, string DatabaseName, string Location)
{
    /// <summary>Groups and smart groups (whose type DEVONthink spells in more than one way): they hold records instead of being a document.</summary>
    public bool IsGroup => Type.Contains("group", StringComparison.OrdinalIgnoreCase) || Kind.Contains("group", StringComparison.OrdinalIgnoreCase);
    public string SearchText => Name;
    public string ItemUrl => "x-devonthink-item://" + Uuid;
}

internal sealed record DevonthinkSearchResult(List<DevonthinkItem> Items, int Total);

/// <summary>
/// DEVONthink through its MCP server, as DeskPanel for macOS does: read-only tools only (databases, children of a group, search, the file of a record).
/// Each operation opens its own session and closes it. Records are opened in DEVONthink with their x-devonthink-item link.
/// </summary>
internal static class MacDevonthinkService
{
    public const string TokenSecret = "devonthink-mcp-token";
    public const string AppPath = "/Applications/DEVONthink.app";

    public static bool IsInstalled => Directory.Exists(AppPath);
    public static bool IsRunning() => Process.GetProcessesByName("DEVONthink").Length > 0;

    /// <summary>The core's view of this Mac's settings: DEVONthink is local, so the HTTP transport goes to localhost.</summary>
    private static DevonthinkSettings ToCore(MacDevonthinkSettings settings) => new()
    {
        Enabled = settings.Enabled, Host = "localhost", Port = settings.Port, MaxResults = settings.MaxResults,
        Transport = settings.Transport == MacDevonthinkSettings.TransportStdio ? DevonthinkSettings.TransportStdio : DevonthinkSettings.TransportHttp,
        StdioCommand = settings.StdioCommand,
    };

    public static Task<McpClient> ConnectAsync(MacDevonthinkSettings settings, string? token, CancellationToken ct) =>
        DevonthinkService.ConnectAsync(ToCore(settings), token, ct);

    public static async Task<List<MacDevonthinkDatabase>> ReadDatabasesAsync(MacDevonthinkSettings settings, string? token, CancellationToken ct) =>
        (await DevonthinkService.ReadDatabasesAsync(ToCore(settings), token, ct))
        .Select(database => new MacDevonthinkDatabase { Name = database.Name, Uuid = database.Uuid, RootUuid = database.RootUuid }).ToList();

    /// <summary>Everything inside a group (pages of 500 until the total), groups first.</summary>
    public static async Task<List<DevonthinkItem>> ChildrenAsync(MacDevonthinkSettings settings, string? token, string groupUuid, CancellationToken ct) =>
        (await DevonthinkService.ChildrenAsync(ToCore(settings), token, groupUuid, ct)).Select(ToItem).ToList();

    /// <param name="databaseUuid">Null = every open database.</param>
    /// <param name="groupUuid">Only inside this group (and its subgroups), or null.</param>
    public static async Task<DevonthinkSearchResult> SearchAsync(MacDevonthinkSettings settings, string? token, string query,
        string? databaseUuid, string? groupUuid, CancellationToken ct)
    {
        var result = await DevonthinkService.SearchAsync(ToCore(settings), token, query, databaseUuid, groupUuid, ct);
        return new DevonthinkSearchResult(result.Items.Select(ToItem).ToList(), result.Total);
    }

    /// <summary>Where the record's file is on disk (inside the database package for imported ones): read only, for the preview.</summary>
    public static async Task<string?> FilePathAsync(MacDevonthinkSettings settings, string? token, string uuid, CancellationToken ct)
    {
        await using var client = await ConnectAsync(settings, token, ct);
        var answer = JsonNode.Parse(await client.CallToolAsync("get_imported_record_path", new JsonObject { ["uuid"] = uuid }, ct));
        return answer?["path"]?.GetValue<string>() is { Length: > 0 } path && File.Exists(path) ? path : null;
    }

    /// <summary>Opens the record in DEVONthink (its own link, as DeskPanel does).</summary>
    public static void Open(DevonthinkItem item)
    {
        var info = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        info.ArgumentList.Add(item.ItemUrl);
        Process.Start(info)?.Dispose();
    }

    /// <summary>Starts DEVONthink in the background (focus stays in Anaquel) and waits until it can answer.</summary>
    public static async Task<bool> LaunchAsync()
    {
        var info = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        foreach (var argument in new[] { "-g", "-a", "DEVONthink" }) info.ArgumentList.Add(argument);
        Process.Start(info)?.Dispose();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(40);
        while (!IsRunning() && DateTime.UtcNow < deadline) await Task.Delay(500);
        if (!IsRunning()) return false;
        // The process exists before it can answer MCP calls; give it a moment to open its databases
        await Task.Delay(4_000);
        return true;
    }

    private static DevonthinkItem ToItem(Scrinium.Core.DevonthinkItem item) =>
        new(item.Uuid, item.Name, item.Type, item.Kind, item.Modified, item.DatabaseUuid, item.DatabaseName, item.Location);
}
