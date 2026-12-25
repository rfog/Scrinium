using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Scrinium.Core;

/// <summary>Path equality and containment semantics for the filesystem that actually stores each path: ignoring case on Windows, exact on Linux, and on macOS whatever the volume says (APFS is usually case-insensitive, but not always).</summary>
public static class PathSemantics
{
    private const int PcCaseSensitive = 11; // _PC_CASE_SENSITIVE from Darwin sys/unistd.h
    private const int MaxCachedDirectories = 4096;
    private static readonly ConcurrentDictionary<string, StringComparison> DirectoryComparisons = new(StringComparer.Ordinal);
    private static readonly StringComparer PathsComparer = new VolumeAwarePathComparer();

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "pathconf", SetLastError = true)]
    private static extern long PathConf([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int name);

    public static StringComparer Comparer => PathsComparer;

    public static StringComparison ComparisonForPath(string path)
    {
        if (OperatingSystem.IsWindows()) return StringComparison.OrdinalIgnoreCase;
        if (!OperatingSystem.IsMacOS()) return StringComparison.Ordinal;

        var directory = FindNearestExistingDirectory(path);
        if (directory is null) return StringComparison.Ordinal;
        if (DirectoryComparisons.Count >= MaxCachedDirectories) DirectoryComparisons.Clear();
        return DirectoryComparisons.GetOrAdd(directory, static candidate =>
            ComparisonForProbeResult(PathConf(candidate, PcCaseSensitive)));
    }

    internal static StringComparison ComparisonForProbeResult(long caseSensitive) => caseSensitive switch
    {
        0 => StringComparison.OrdinalIgnoreCase,
        1 => StringComparison.Ordinal,
        _ => StringComparison.Ordinal, // Unknown filesystem behavior: use exact comparisons to fail closed.
    };

    public static bool PathsEqual(string first, string second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second)) return false;
        var fullFirst = Path.TrimEndingDirectorySeparator(Path.GetFullPath(first));
        var fullSecond = Path.TrimEndingDirectorySeparator(Path.GetFullPath(second));
        var firstComparison = ComparisonForPath(fullFirst);
        var secondComparison = ComparisonForPath(fullSecond);
        var comparison = firstComparison == secondComparison ? firstComparison : StringComparison.Ordinal;
        return string.Equals(fullFirst, fullSecond, comparison);
    }

    public static bool IsWithinRoot(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var normalizedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var comparison = ComparisonForPath(normalizedRoot);
        if (string.Equals(normalizedRoot, Path.GetPathRoot(normalizedRoot), StringComparison.Ordinal))
            return normalizedPath.StartsWith(normalizedRoot, comparison);
        return string.Equals(normalizedPath, normalizedRoot, comparison) ||
               normalizedPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, comparison);
    }

    public static bool IsWithinRoot(string path, string root, StringComparison comparison)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var normalizedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (string.Equals(normalizedRoot, Path.GetPathRoot(normalizedRoot), StringComparison.Ordinal))
            return normalizedPath.StartsWith(normalizedRoot, comparison);
        return string.Equals(normalizedPath, normalizedRoot, comparison) ||
               normalizedPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, comparison);
    }

    public static string GetRelativePathWithinRoot(string root, string path)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var normalizedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var comparison = ComparisonForPath(normalizedRoot);
        if (string.Equals(normalizedRoot, normalizedPath, comparison)) return ".";
        var prefix = normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedPath.StartsWith(prefix, comparison)
            ? normalizedPath[prefix.Length..]
            : Path.GetRelativePath(normalizedRoot, normalizedPath);
    }

    private static string? FindNearestExistingDirectory(string path)
    {
        string current;
        try { current = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
        if (File.Exists(current)) current = Path.GetDirectoryName(current) ?? current;
        while (!Directory.Exists(current))
        {
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current));
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal)) return null;
            current = parent;
        }
        return Path.TrimEndingDirectorySeparator(current);
    }

    private sealed class VolumeAwarePathComparer : StringComparer
    {
        public override int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;
            return string.Compare(x, y, PairComparison(x, y));
        }

        public override bool Equals(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null) return false;
            return string.Equals(x, y, PairComparison(x, y));
        }

        public override int GetHashCode(string value)
        {
            ArgumentNullException.ThrowIfNull(value);
            return ComparisonForPath(value) == StringComparison.OrdinalIgnoreCase
                ? StringComparer.OrdinalIgnoreCase.GetHashCode(value)
                : StringComparer.Ordinal.GetHashCode(value);
        }

        private static StringComparison PairComparison(string first, string second)
        {
            var firstComparison = ComparisonForPath(first);
            var secondComparison = ComparisonForPath(second);
            return firstComparison == secondComparison ? firstComparison : StringComparison.Ordinal;
        }
    }
}
