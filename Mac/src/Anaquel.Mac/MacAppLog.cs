using System.Text;

namespace Anaquel.Mac;

internal static class MacAppLog
{
    private static readonly object Gate = new();
    private static string _folder = string.Empty;
    private static bool _initialized;
    private const int MaxLines = 3000;

    public static string Folder { get { lock (Gate) return _folder; } }
    public static string TodayFile
    {
        get
        {
            var folder = Folder;
            return folder.Length == 0 ? string.Empty : Path.Combine(folder, $"scrinium-{DateTime.Now:yyyyMMdd}.log");
        }
    }

    public static void Initialize(string dataDirectory)
    {
        lock (Gate)
        {
            if (_initialized) return;
            _initialized = true;
            try
            {
                _folder = Path.Combine(Path.GetFullPath(dataDirectory), "logs");
                Directory.CreateDirectory(_folder);
                RestrictPermissions(_folder, directory: true);
            }
            catch { _folder = string.Empty; }
        }
    }

    public static void Info(string message) => Write("INF", message);
    public static void Warn(string message) => Write("WRN", message);
    public static void Error(string message) => Write("ERR", message);

    public static void Prune()
    {
        try
        {
            var folder = Folder;
            if (folder.Length == 0 || !Directory.Exists(folder)) return;
            var cutoff = DateTime.UtcNow.AddDays(-30);
            foreach (var path in Directory.EnumerateFiles(folder, "scrinium-*.log"))
            {
                try { if (File.GetLastWriteTimeUtc(path) < cutoff) File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch { }
    }

    public static IReadOnlyList<string> Files()
    {
        try
        {
            var folder = Folder;
            if (folder.Length == 0 || !Directory.Exists(folder)) return Array.Empty<string>();
            return Directory.EnumerateFiles(folder, "scrinium-*.log")
                .Where(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToArray();
        }
        catch { return Array.Empty<string>(); }
    }

    public static string Tail(string path, int maxLines = MaxLines)
    {
        try
        {
            var folder = Folder;
            if (folder.Length == 0 || maxLines < 1) return string.Empty;
            var fullPath = Path.GetFullPath(path);
            if (!PathSemantics.PathsEqual(Path.GetDirectoryName(fullPath) ?? "", folder) ||
                (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0) return string.Empty;

            var tail = new Queue<string>(Math.Min(maxLines, 512));
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            while (reader.ReadLine() is { } line)
            {
                if (tail.Count == maxLines) tail.Dequeue();
                tail.Enqueue(line);
            }
            return string.Join(Environment.NewLine, tail);
        }
        catch { return string.Empty; }
    }

    private static void Write(string level, string message)
    {
        lock (Gate)
        {
            if (_folder.Length == 0) return;
            try
            {
                var path = Path.Combine(_folder, $"scrinium-{DateTime.Now:yyyyMMdd}.log");
                var safeMessage = (message ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
                using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
                    writer.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {safeMessage}");
                RestrictPermissions(path, directory: false);
            }
            catch { }
        }
    }

    private static void RestrictPermissions(string path, bool directory)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) return;
        try
        {
            File.SetUnixFileMode(path, directory
                ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                : UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch { }
    }

}
