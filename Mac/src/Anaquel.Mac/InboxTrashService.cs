using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Layout;
using Scrinium.Audio;

namespace Anaquel.Mac;

internal static class InboxTrashService
{
    internal static bool IsInboxChild(string path, string inbox)
    {
        return PathSemantics.IsWithinRoot(path, inbox) && !PathsEqual(path, inbox);
    }

    internal static bool PathsEqual(string left, string right) =>
        PathSemantics.PathsEqual(left, right);

    public static async Task TrashAsync(IEnumerable<string> paths, string inbox)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("La Papelera de Finder solo está disponible en macOS.");
        var candidates = PrepareTrashPaths(paths, inbox);
        var helperPath = GetTrashHelperPath();
        await TrashPreparedAsync(candidates, path => TrashOneAsync(path, helperPath));
    }

    public static async Task TrashManagedPathsAsync(IEnumerable<string> paths, IReadOnlyList<string> managedRoots)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("La Papelera de Finder solo está disponible en macOS.");
        var candidates = PrepareManagedTrashPaths(paths, managedRoots);
        var helperPath = GetTrashHelperPath();
        await TrashPreparedAsync(candidates, path => TrashOneAsync(path, helperPath));
    }

    /// <summary>Sends one file or folder to Finder's Trash, wherever it is (the paired folders: FolderSync checked it before). Throws if it cannot.</summary>
    public static Task TrashAnyAsync(string path)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("La Papelera de Finder solo está disponible en macOS.");
        return TrashOneAsync(path, GetTrashHelperPath());
    }

    /// <summary>Moves explicitly selected audio sources to Finder Trash after a successful processing run.</summary>
    public static async Task TrashAudioSourcesAsync(IEnumerable<string> paths)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("La Papelera de Finder solo está disponible en macOS.");
        var candidates = PrepareAudioSourcePaths(paths);
        var helperPath = GetTrashHelperPath();
        await TrashPreparedAsync(candidates, path => TrashOneAsync(path, helperPath));
    }

    internal static IReadOnlyList<string> PrepareAudioSourcePaths(IEnumerable<string> paths)
    {
        var prepared = new List<string>();
        foreach (var candidate in paths.Distinct(PathSemantics.Comparer))
        {
            var path = Path.GetFullPath(candidate);
            if (!File.Exists(path) || !AudioFileTypes.IsAudio(path))
                throw new InvalidOperationException("Solo se pueden mover a la Papelera los archivos de audio seleccionados que sigan disponibles.");
            var parent = Path.GetDirectoryName(path);
            if (parent is null || HasLinkedAncestor(path, parent))
                throw new InvalidOperationException("No se puede mover a la Papelera un audio que atraviese enlaces simbólicos.");
            prepared.Add(path);
        }
        return prepared;
    }

    internal static async Task TrashPreparedAsync(IReadOnlyList<string> candidates, Func<string, Task> trashOne)
    {
        for (var index = 0; index < candidates.Count; index++)
        {
            try { await trashOne(candidates[index]); }
            catch (Exception ex)
            {
                throw new TrashBatchException(index, candidates.Count, candidates[index], ex);
            }
        }
    }

    private static async Task TrashOneAsync(string path, string helperPath)
    {
        var start = new ProcessStartInfo(helperPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(path);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el auxiliar nativo de Papelera.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            throw new TimeoutException("macOS no respondió en 30 segundos al mover el elemento a la Papelera.");
        }
        if (process.ExitCode != 0)
        {
            var details = (await stderr).Trim();
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(details)
                ? "macOS no pudo mover el elemento a la Papelera."
                : details.Length <= 500 ? details : details[..500]);
        }
        await stdout;
    }

    private static string GetTrashHelperPath()
    {
        var helperPath = Path.Combine(AppContext.BaseDirectory, "AnaquelMacTrash");
        if (!File.Exists(helperPath))
            throw new FileNotFoundException("La aplicación no incluye el auxiliar nativo de Papelera. Vuelve a compilar ScriniumMac en macOS.", helperPath);
        return helperPath;
    }

    internal static IReadOnlyList<string> PrepareTrashPaths(IEnumerable<string> paths, string inbox)
        => PrepareManagedTrashPaths(paths, new[] { inbox });

    internal static IReadOnlyList<string> PrepareManagedTrashPaths(IEnumerable<string> paths, IReadOnlyList<string> managedRoots)
    {
        var roots = managedRoots.Select(Path.GetFullPath).Distinct(PathSemantics.Comparer).ToArray();
        if (roots.Length == 0) throw new InvalidOperationException("No hay bases configuradas ni Inbox disponibles.");
        var prepared = new List<string>();
        foreach (var candidate in paths.Distinct(PathSemantics.Comparer))
        {
            var path = Path.GetFullPath(candidate);
            var root = roots.Where(value => IsSameOrWithin(path, value))
                .OrderByDescending(value => Path.GetFullPath(value).Length).FirstOrDefault();
            if (root is null || PathsEqual(path, root))
                throw new InvalidOperationException("Solo se pueden enviar a la Papelera elementos de bases configuradas o del Inbox; sus carpetas raíz están protegidas.");
            if (!File.Exists(path) && !Directory.Exists(path)) continue;
            if (HasLinkedAncestor(path, root))
                throw new InvalidOperationException("No se pueden enviar enlaces simbólicos a la Papelera desde aquí.");
            prepared.Add(path);
        }
        return prepared;
    }

    internal static bool HasLinkedAncestor(string path, string root)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return true;
        var current = new DirectoryInfo(Directory.Exists(path) ? path : Path.GetDirectoryName(path)!);
        var fullRoot = Path.GetFullPath(root);
        while (current is not null && IsSameOrWithin(current.FullName, fullRoot))
        {
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0) return true;
            if (PathsEqual(current.FullName, fullRoot)) break;
            current = current.Parent;
        }
        return false;
    }

    private static bool IsSameOrWithin(string path, string root) => PathsEqual(path, root) || IsInboxChild(path, root);
}

internal sealed class TrashBatchException : Exception
{
    public int CompletedCount { get; }
    public int TotalCount { get; }
    public string FailedPath { get; }

    public TrashBatchException(int completedCount, int totalCount, string failedPath, Exception innerException)
        : base(innerException.Message, innerException)
    {
        CompletedCount = completedCount;
        TotalCount = totalCount;
        FailedPath = failedPath;
    }
}

internal sealed class TrashConfirmationDialog : Window
{
    public TrashConfirmationDialog(int count, string? details = null)
    {
        Title = "Mover a la Papelera";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;

        var message = new TextBlock
        {
            Text = (count == 1
                ? "¿Quieres mover este elemento a la Papelera de Finder?"
                : $"¿Quieres mover estos {count} elementos a la Papelera de Finder?") +
                (string.IsNullOrWhiteSpace(details) ? string.Empty : "\n\n" + details),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(16),
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Avalonia.Thickness(16, 0, 16, 16),
        };
        var cancel = new Button { Content = "Cancelar" };
        cancel.Click += (_, _) => Close(false);
        var confirm = new Button { Content = "Mover a la Papelera" };
        confirm.Click += (_, _) => Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);

        var root = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(message);
        Content = root;
    }
}
