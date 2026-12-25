using System.Reflection;
using System.Text.Json;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Ocr;

namespace Scrinium.Ocr.App;

internal static class AppInfo
{
    /// <summary>From AppName.props.</summary>
    public static string Name { get; } = Assembly.GetExecutingAssembly().GetName().Name;
    public static string Version { get; } = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

    /// <summary>Settings and log. The tests give another one in OCR_APP_DATA.</summary>
    public static string DataFolder { get; } = Environment.GetEnvironmentVariable("OCR_APP_DATA") is { Length: > 0 } other
        ? Path.GetFullPath(other)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);
}

/// <summary>What is remembered from one day to the next: how the pages are made, not what was chosen for a document.</summary>
internal sealed class AppSettings
{
    public List<string> Languages { get; set; }
    public int Thickness { get; set; } = 1;
    public int Blackness { get; set; }
    public int Background { get; set; } = 1;
    public bool RemoveSpecks { get; set; } = true;
    public int Paper { get; set; }
    public bool Straighten { get; set; } = true;
    public int Margins { get; set; }
    /// <summary>The blank pages are turned as most of the others.</summary>
    public bool GuessBlanks { get; set; }

    /// <summary>The groups of settings that are closed.</summary>
    public List<string> Folded { get; set; } = new() { "Text", "File" };

    /// <summary>Width of the pages in the review of the turns.</summary>
    public double TurnSize { get; set; } = 200;
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximised { get; set; }

    static string FilePath => Path.Combine(AppInfo.DataFolder, "settings.json");

    public static AppSettings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { OcrLog.Warn("No se pudieron leer los ajustes; se usan los de serie", ex); }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppInfo.DataFolder);
            var work = FilePath + ".tmp";
            File.WriteAllText(work, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(work, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { OcrLog.Warn("No se pudieron guardar los ajustes", ex); }
    }

    public OcrSettings ForOcr()
    {
        var settings = new OcrSettings { ScanThickness = Math.Clamp(Thickness, 0, 2), ScanBackground = Math.Clamp(Background, 0, 2), ScanRemoveSpecks = RemoveSpecks };
        settings.SetActive(Languages);
        return settings;
    }
}

/// <summary>One file a day, thirty days. The texts of the documents are never written.</summary>
internal sealed class AppLogFile : IAppLog
{
    readonly object _lock = new();
    static string Folder => Path.Combine(AppInfo.DataFolder, "logs");

    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            foreach (var old in Directory.GetFiles(Folder, "*.log").Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-30))) File.Delete(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        OcrLog.Current = new AppLogFile();
        OcrLog.Info(AppInfo.Name + " " + AppInfo.Version);
    }

    public void Info(string message) => Write("INF", message, null);
    public void Warn(string message, Exception ex = null) => Write("WRN", message, ex);
    public void Error(string message, Exception ex = null) => Write("ERR", message, ex);

    void Write(string level, string message, Exception ex)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{(ex == null ? "" : Environment.NewLine + ex)}{Environment.NewLine}";
        try { lock (_lock) File.AppendAllText(Path.Combine(Folder, $"{DateTime.Now:yyyyMMdd}.log"), line); }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException) { }
    }
}
