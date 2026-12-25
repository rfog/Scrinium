using Scrinium.Feeds;
using Scrinium.Search;
using Avalonia.Threading;

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    private CancellationTokenSource? _epubCts;

    /// <summary>Calibre's converter (ebook-convert, inside calibre.app), or null when Calibre is not installed.</summary>
    private static string? FindCalibreConverter() => CalibreConverter.Find(
        new[] { "/Applications", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications") }
            .Select(folder => Path.Combine(folder, "calibre.app", "Contents", "MacOS", "ebook-convert")));

    private bool SelectionHasConvertible() => GetSelectedCopyPaths().Any(path => File.Exists(path) && CalibreConverter.CanConvert(path));

    /// <summary>
    /// «Convertir a ePub (Calibre)» (port of Anaquel 2.5.0): the selected files become ePubs in the Inbox. One file, or files of different types: one ePub
    /// each. Several of the same type: the person chooses between a single ePub with all of them (in the order of the list) and one per file. A second
    /// use while it runs cancels.
    /// </summary>
    private async Task ConvertToEpubAsync()
    {
        if (_epubCts is { } running) { running.Cancel(); return; }
        var converter = FindCalibreConverter();
        if (converter is null) { _status.Text = "Calibre no está instalado en /Applications ni en ~/Applications (https://calibre-ebook.com): hace falta ebook-convert."; return; }
        var files = GetSelectedCopyPaths().Where(File.Exists).ToList();
        if (files.Count == 0) return;

        var single = false;
        var sameType = files.Count > 1 && files.All(f => string.Equals(Path.GetExtension(f), Path.GetExtension(files[0]), StringComparison.OrdinalIgnoreCase));
        if (sameType)
        {
            var answer = await new EpubChoiceDialog($"Has elegido {files.Count} ficheros del mismo tipo ({Path.GetExtension(files[0]).ToLowerInvariant()}).\n\n" +
                "¿Quieres hacer UN solo ePub con todos, en el orden de la lista, o uno por fichero?").ShowDialog<bool?>(this);
            if (answer is null) return;
            single = answer == true;
        }

        var cts = _epubCts = new CancellationTokenSource();
        var ct = cts.Token;
        var created = new List<string>();
        var problems = new List<string>();
        try
        {
            Directory.CreateDirectory(_inboxDirectory);
            Action<string> progress = message => Dispatcher.UIThread.Post(() => _status.Text = "ePub: " + message);
            if (single)
            {
                var parts = files.Where(CalibreConverter.CanMerge).ToList();
                if (parts.Count < 2) { _status.Text = "Calibre no convierte este tipo de fichero."; return; }
                var title = CalibreConverter.MergedName(parts);
                var target = UniqueIn(_inboxDirectory, FileNames.Sanitize(title), ".epub");
                var work = Path.Combine(Path.GetTempPath(), "anaquel-epub");
                Directory.CreateDirectory(work);
                MacAppLog.Info($"ePub: {parts.Count} ficheros en uno ({title})");
                await CalibreConverter.MergeAsync(converter, parts, target, title, work, ct, progress);
                created.Add(target);
                foreach (var part in parts) Relate(target, part, "epub");
            }
            else
            {
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(file);
                    if (string.Equals(Path.GetExtension(file), ".epub", StringComparison.OrdinalIgnoreCase)) { problems.Add(name + ": ya es un ePub"); continue; }
                    if (!CalibreConverter.CanConvert(file)) { problems.Add(name + ": Calibre no convierte este tipo de fichero"); continue; }
                    var target = UniqueIn(_inboxDirectory, FileNames.Sanitize(Path.GetFileNameWithoutExtension(file)), ".epub");
                    try
                    {
                        _status.Text = $"ePub: convirtiendo «{name}» ({created.Count + problems.Count + 1}/{files.Count})…";
                        await CalibreConverter.ConvertAsync(converter, file, target, null, ct, line => progress($"«{name}»: {line}"));
                        created.Add(target);
                        Relate(target, file, "epub");
                        MacAppLog.Info($"ePub: «{name}» → {target}");
                    }
                    catch (InvalidOperationException ex) { MacAppLog.Warn($"ePub «{name}»: {ex.Message}"); problems.Add(name + ": " + ex.Message); }
                }
            }
        }
        catch (OperationCanceledException) { problems.Add("cancelado"); }
        catch (Exception ex) { MacAppLog.Warn("ePub: " + ex.Message); problems.Add(ex.Message); }
        finally { _epubCts = null; cts.Dispose(); }

        foreach (var target in created) MirrorGeneratedFile(target);
        if (created.Count > 0) { RefreshTree(); ShowCurrentFolder(); }
        _status.Text = (created.Count > 0 ? created.Count + " ePub creado(s) en el Inbox" : "No se creó ningún ePub") +
                       (problems.Count > 0 ? " — " + string.Join("; ", problems) : ".");
    }
}
