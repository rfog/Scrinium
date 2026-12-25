using System.Text;
using Scrinium.Core.Platform;

namespace Scrinium.Server;

/// <summary>Headless stand-ins for the platform seams: a log to stderr and a daily file, the data folder, secrets in a private file, and a trash folder.</summary>
sealed class ServerPaths : IAppPaths
{
    public ServerPaths(string dataDir) { DataDir = dataDir; TempDir = Path.Combine(dataDir, "temp"); Directory.CreateDirectory(TempDir); }
    public string DataDir { get; }
    public string TempDir { get; }
}

sealed class ServerLog : IAppLog
{
    readonly string _folder;
    readonly bool _verbose;
    readonly object _gate = new();

    public ServerLog(string dataDir, bool verbose) { _folder = Path.Combine(dataDir, "logs"); _verbose = verbose; Directory.CreateDirectory(_folder); }

    void Write(string level, string message, Exception ex)
    {
        var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + level + "] " + message + (ex == null ? "" : " — " + ex.GetType().Name + ": " + ex.Message);
        lock (_gate)
        {
            try { File.AppendAllText(Path.Combine(_folder, "scrinium-server-" + DateTime.Now.ToString("yyyyMMdd") + ".log"), line + Environment.NewLine, new UTF8Encoding(false)); }
            catch (IOException) { }
        }
        if (_verbose || level != "INF") Console.Error.WriteLine(line);
    }

    public void Info(string message) => Write("INF", message, null);
    public void Warn(string message, Exception ex = null) => Write("WRN", message, ex);
    public void Error(string message, Exception ex = null) => Write("ERR", message, ex);
}

/// <summary>Secrets as one file per name that only this user can read. The server keeps nothing but hashes and keys it needs to give to the AI client.</summary>
sealed class FileSecretStore : ISecretStore
{
    readonly string _folder;
    public FileSecretStore(string dataDir) { _folder = Path.Combine(dataDir, "secrets"); }

    string PathOf(string name) => Path.Combine(_folder, new string(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray()));

    public bool Has(string name) => File.Exists(PathOf(name));
    public string Get(string name) => Has(name) ? File.ReadAllText(PathOf(name)).Trim() : null;

    public void Set(string name, string value)
    {
        Directory.CreateDirectory(_folder);
        var path = PathOf(name);
        File.WriteAllText(path, value, new UTF8Encoding(false));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public void Remove(string name) { if (Has(name)) File.Delete(PathOf(name)); }
}

/// <summary>A server has no desktop trash: what is "deleted" from the web goes to a folder inside the data folder, never to be lost silently.</summary>
sealed class TrashFolder : IRecycleBin
{
    readonly string _folder;
    public TrashFolder(string dataDir) { _folder = Path.Combine(dataDir, "Trash"); }

    public bool Send(string path)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            var target = Scrinium.Core.FileOps.UniquePath(Path.Combine(_folder, Path.GetFileName(path.TrimEnd('/', '\\'))), Directory.Exists(path));
            if (Directory.Exists(path)) Directory.Move(path, target); else File.Move(path, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
