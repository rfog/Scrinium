namespace Scrinium.Core.Platform;

/// <summary>
/// The platform services of the running app. Each app sets them once at startup; the services of the core read them from here until they take
/// them by constructor (a later step). The defaults never throw: the log is silent and the paths point to the user's temp folder.
/// </summary>
public static class PlatformServices
{
    /// <summary>The same one the OCR library writes to.</summary>
    public static IAppLog Log { get => Scrinium.Ocr.OcrLog.Current; set => Scrinium.Ocr.OcrLog.Current = value; }
    public static IAppPaths Paths { get; set; } = new TempAppPaths();
    public static ISecretStore Secrets { get; set; }
    public static IRecycleBin RecycleBin { get; set; }

    sealed class TempAppPaths : IAppPaths
    {
        public string DataDir => Path.Combine(Path.GetTempPath(), "scrinium");
        public string TempDir => Path.GetTempPath();
    }
}

/// <summary>An <see cref="IAppLog"/> that writes to the error output (warnings and errors always, information only when asked).</summary>
public sealed class ConsoleAppLog : IAppLog
{
    readonly bool _verbose;
    public ConsoleAppLog(bool verbose = false) { _verbose = verbose; }
    public void Info(string message) { if (_verbose) Console.Error.WriteLine(message); }
    public void Warn(string message, Exception ex = null) => Console.Error.WriteLine("Aviso: " + message + (ex == null ? "" : " (" + ex.Message + ")"));
    public void Error(string message, Exception ex = null) => Console.Error.WriteLine("Error: " + message + (ex == null ? "" : " (" + ex + ")"));
}
