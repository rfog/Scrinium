using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Collections;
using System.Collections.ObjectModel;
using System.Security;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scrinium.Ai;
using Scrinium.Search;
using Scrinium.Feeds;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    private static string GetAvailablePath(string folder, string name, bool isDirectory)
    {
        var destination = Path.Combine(folder, name);
        var stem = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
        var extension = isDirectory ? "" : Path.GetExtension(name);
        for (var suffix = 2; File.Exists(destination) || Directory.Exists(destination); suffix++)
            destination = Path.Combine(folder, $"{stem} ({suffix}){extension}");
        return destination;
    }

    private bool IsManagedDataPath(string path) =>
        IsWithinRoot(path, _inboxDirectory) || _config.Bases.Any(definition => IsWithinRoot(path, definition.BaseRoot)) ||
        _machineSettings.Roots.Values.Any(root => IsWithinRoot(path, root));

    private static string RemapPathWithin(string oldRoot, string newRoot, string path)
    {
        var relative = Path.GetRelativePath(oldRoot, path);
        return relative == "." ? newRoot : Path.Combine(newRoot, relative);
    }

    private static bool PathEqualsOrWithin(string path, string root) =>
        PathsEqual(path, root) ||
        IsWithinRoot(path, root);

    private static bool IsWithinRoot(string path, string root)
        => PathSemantics.IsWithinRoot(path, root);

    private static bool PathsEqual(string first, string second) =>
        PathSemantics.PathsEqual(first, second);

    private static string GetRelativePathWithinRoot(string root, string path)
        => PathSemantics.GetRelativePathWithinRoot(root, path);

    private static bool ContainsDirectorySymlink(string path, string root)
    {
        if (!IsWithinRoot(path, root)) return true;
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        if (relative == ".") return false;
        var current = Path.GetFullPath(root);
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (segment.Length == 0 || segment == ".") continue;
            current = Path.Combine(current, segment);
            try { if (new DirectoryInfo(current).LinkTarget is not null) return true; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }
        return false;
    }
}
