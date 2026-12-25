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
    private async Task AskSearchResultsAsync()
    {
        if (!HasAiModel("ask")) return;
        var visibleHits = (_items.ItemsSource as IEnumerable<SearchHit>)?.Take(12).ToArray() ?? Array.Empty<SearchHit>();
        if (visibleHits.Length == 0) { _status.Text = "Primero busca en una o varias bases indexadas."; return; }
        var selectedHit = _items.SelectedItem as SearchHit;
        try
        {
            SetBusy(true, "Preparando la búsqueda de documentos…");
            var targets = _lastTargets.ToArray();
            var folderPrefix = _lastFolderPrefix;
            var selection = _lastSelectionScope;
            async Task<IReadOnlyList<(SearchHit Hit, string Content)>> Retrieve(string question, CancellationToken ct)
            {
                var hits = selectedHit is not null
                    ? new[] { selectedHit }
                    : await FindQuestionHitsAsync(targets, question, folderPrefix, ct, selection);
                var sources = new List<(SearchHit Hit, string Content)>();
                foreach (var hit in hits)
                {
                    ct.ThrowIfCancellationRequested();
                    var target = targets.FirstOrDefault(t => t.IndexName == hit.IndexName &&
                        PathsEqual(hit.FullPath, Path.Combine(t.ResolvedBaseRoot, hit.RelativePath.Replace('/', Path.DirectorySeparatorChar))));
                    if (target is null) continue;
                    string? content;
                    var definition = GetSearchIndexDefinitions().FirstOrDefault(item => string.Equals(item.Name, target.IndexName, StringComparison.OrdinalIgnoreCase));
                    try { content = definition is null ? null : (await ReadIndexedDocumentAsync(definition, hit.FullPath, ct)).Content; }
                    catch (IOException) { content = null; }
                    catch (UnauthorizedAccessException) { content = null; }
                    content ??= hit.Snippet.Replace(SearchHit.HighlightStart.ToString(), "").Replace(SearchHit.HighlightEnd.ToString(), "");
                    if (!string.IsNullOrWhiteSpace(content)) sources.Add((hit, content));
                }
                return sources;
            }

            var window = new AskDocumentsWindow(visibleHits.Length, selectedHit is null, Retrieve, () => CreateAiClientAsync("ask"), _config.AiLanguage,
                (question, answer, sourcesUsed) =>
                {
                    var title = question.Length > 60 ? question[..60] : question;
                    var sourcesNote = string.Join("\n", sourcesUsed.Select(source => "- " + source));
                    var saved = SaveInboxNote(title + " - Respuesta", $"# {question}\n\n{answer}\n\n## Fuentes\n{sourcesNote}\n");
                    _status.Text = "Respuesta guardada en el Inbox local: " + saved;
                    return saved;
                }, revealSource: RevealQuestionSource);
            await window.ShowDialog(this);
        }
        catch (Exception ex) { _status.Text = "No se pudo preparar la pregunta: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private Task AskAllDocumentsAsync()
    {
        if (_askAllDocumentsWindow is { IsVisible: true } openWindow)
        {
            openWindow.Activate();
            return Task.CompletedTask;
        }
        if (!HasAiModel("ask")) return Task.CompletedTask;
        var definitions = GetSearchIndexDefinitions().Where(definition => Directory.Exists(definition.BaseRoot) &&
            IndexMetadata.TryLoad(GetIndexDirectory(definition)) is not null).ToArray();
        if (definitions.Length == 0) { _status.Text = "No hay índices disponibles. Créalo desde «Administrar índices…» primero."; return Task.CompletedTask; }
        try
        {
            var targets = definitions.Select(definition => new SearchTarget(definition.Name, GetIndexDirectory(definition), definition.BaseRoot)).ToArray();
            var scopes = new List<(string Name, SearchTarget[] Targets, string FolderPrefix)>
            {
                ("Todos los índices", targets, ""),
            };
            var currentFolder = _currentFolderPath;
            if (!string.IsNullOrWhiteSpace(currentFolder))
            {
                var folderDefinition = definitions.Where(definition => IsWithinRoot(currentFolder, definition.BaseRoot))
                    .OrderByDescending(definition => Path.GetFullPath(definition.BaseRoot).Length).FirstOrDefault();
                if (folderDefinition is not null && !PathsEqual(currentFolder, folderDefinition.BaseRoot))
                {
                    var folderTarget = targets.First(target => string.Equals(target.IndexName, folderDefinition.Name, StringComparison.OrdinalIgnoreCase));
                    var prefix = Path.GetRelativePath(folderDefinition.BaseRoot, currentFolder).Replace(Path.DirectorySeparatorChar, '/');
                    scopes.Add(("Carpeta abierta y subcarpetas", new[] { folderTarget }, prefix));
                }
            }
            foreach (var group in _config.BaseGroups)
            {
                var members = targets.Where(target => group.Bases.Any(root => PathsEqual(root, target.ResolvedBaseRoot))).ToArray();
                if (members.Length > 0) scopes.Add(($"Grupo «{group.Name}»", members, ""));
            }
            scopes.AddRange(definitions.Select(definition =>
                (definition.Name, targets.Where(target => string.Equals(target.IndexName, definition.Name, StringComparison.OrdinalIgnoreCase)).ToArray(), "")));

            async Task<IReadOnlyList<(SearchHit Hit, string Content)>> RetrieveByScope(int scopeIndex, string question, CancellationToken ct)
            {
                var scope = scopes[Math.Clamp(scopeIndex, 0, scopes.Count - 1)];
                var hits = await FindQuestionHitsAsync(scope.Targets, question, scope.FolderPrefix, ct);
                var sources = new List<(SearchHit Hit, string Content)>();
                foreach (var hit in hits)
                {
                    ct.ThrowIfCancellationRequested();
                    var target = scope.Targets.FirstOrDefault(candidate => candidate.IndexName == hit.IndexName &&
                        PathsEqual(hit.FullPath, Path.Combine(candidate.ResolvedBaseRoot, hit.RelativePath.Replace('/', Path.DirectorySeparatorChar))));
                    if (target is null) continue;
                    var definition = definitions.FirstOrDefault(item => string.Equals(item.Name, target.IndexName, StringComparison.OrdinalIgnoreCase));
                    string? content = null;
                    try { content = definition is null ? null : (await ReadIndexedDocumentAsync(definition, hit.FullPath, ct)).Content; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    content ??= hit.Snippet.Replace(SearchHit.HighlightStart.ToString(), "").Replace(SearchHit.HighlightEnd.ToString(), "");
                    if (!string.IsNullOrWhiteSpace(content)) sources.Add((hit, content));
                }
                return sources;
            }
            Task<IReadOnlyList<(SearchHit Hit, string Content)>> Retrieve(string question, CancellationToken ct)
                => RetrieveByScope(0, question, ct);

            var window = new AskDocumentsWindow(0, true, Retrieve, () => CreateAiClientAsync("ask"), _config.AiLanguage,
                (question, answer, sourcesUsed) =>
                {
                    var title = question.Length > 60 ? question[..60] : question;
                    var sourcesNote = string.Join("\n", sourcesUsed.Select(source => "- " + source));
                    var saved = SaveInboxNote(title + " - Respuesta", $"# {question}\n\n{answer}\n\n## Fuentes\n{sourcesNote}\n");
                    _status.Text = "Respuesta guardada en el Inbox local: " + saved;
                    return saved;
                }, RetrieveByScope, scopes.Select(scope => scope.Name).ToArray(), RevealQuestionSource);
            _askAllDocumentsWindow = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_askAllDocumentsWindow, window)) _askAllDocumentsWindow = null;
            };
            window.Show(this);
            window.Activate();
        }
        catch (Exception ex) { _status.Text = "No se pudo preparar la pregunta: " + ex.Message; }
        return Task.CompletedTask;
    }

    private async Task AskSelectionAsync()
    {
        if (!HasAiModel("ask")) return;
        var paths = SelectEligibleDocumentPaths(GetSelectedCopyPaths(), path => File.Exists(path) &&
            GetSearchIndexDefinitions().Any(definition => IsWithinRoot(path, definition.BaseRoot)));
        if (paths.Length == 0) { _status.Text = "Selecciona uno o varios ficheros de una base indexada o del Inbox."; return; }
        await AskFilesAsync(paths);
    }

    private async Task AskFilesAsync(IReadOnlyList<string> paths)
    {
        if (!HasAiModel("ask")) return;
        try
        {
            SetBusy(true, "Preparando los ficheros seleccionados…");
            var definitions = GetSearchIndexDefinitions();
            var sources = new List<(SearchHit Hit, string Content)>();
            var problems = new List<string>();
            foreach (var path in paths)
            {
                var definition = definitions.Where(candidate => IsWithinRoot(path, candidate.BaseRoot))
                    .OrderByDescending(candidate => Path.GetFullPath(candidate.BaseRoot).Length).FirstOrDefault();
                if (definition is null) continue;
                var name = Path.GetFileName(path);
                string? content;
                try
                {
                    var read = await ReadIndexedDocumentAsync(definition, path, CancellationToken.None);
                    content = read.Content;
                    // As Scrinium for Windows: a file that is not in the index (or changed since) is read here, so asking does not need the base indexed
                    if (string.IsNullOrWhiteSpace(content) && read.MayReadSource && _extractors.TryGet(Path.GetExtension(path), out var extractor))
                        content = await Task.Run(() => ReadManagedSourceWithPolicy(path, () => extractor.ExtractFile(path)));
                    if (string.IsNullOrWhiteSpace(content))
                    {
                        problems.Add(name + (read.MayReadSource ? ": sin texto (si es un escaneo, ejecuta OCR)" : ": solo en la nube, sin permiso de lectura"));
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    MacAppLog.Warn($"Preguntar a la selección: no se pudo leer «{name}»: {ex.GetType().Name}: {ex.Message}");
                    problems.Add(name + ": " + ex.Message);
                    continue;
                }
                var relative = Path.GetRelativePath(definition.BaseRoot, path).Replace(Path.DirectorySeparatorChar, '/');
                sources.Add((new SearchHit(definition.Name, relative, path, Path.GetExtension(path), 1f, content.Length > 500 ? content[..500] : content), content));
            }
            if (problems.Count > 0) MacAppLog.Info("Preguntar a la selección, ficheros omitidos: " + string.Join("; ", problems));
            if (sources.Count == 0) { _status.Text = "No se puede preguntar a la selección. " + string.Join("; ", problems); return; }
            _status.Text = problems.Count == 0 ? $"Preguntar a {sources.Count} fichero(s)." : "No entran en la pregunta: " + string.Join("; ", problems);
            Task<IReadOnlyList<(SearchHit Hit, string Content)>> Retrieve(string _, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult<IReadOnlyList<(SearchHit Hit, string Content)>>(sources);
            }
            var window = new AskDocumentsWindow(sources.Count, false, Retrieve, () => CreateAiClientAsync("ask"), _config.AiLanguage,
                (question, answer, sourceLabels) =>
                {
                    var title = question.Length > 60 ? question[..60] : question;
                    var labels = string.Join("\n", sourceLabels.Select(source => "- " + source));
                    return SaveInboxNote(title + " - Respuesta", $"# {question}\n\n{answer}\n\n## Fuentes\n{labels}\n");
                }, revealSource: RevealQuestionSource);
            await window.ShowDialog(this);
        }
        catch (Exception ex) { MacAppLog.Warn("Preguntar a la selección: " + ex); _status.Text = "No se pudo preparar la pregunta: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private void RevealQuestionSource(SearchHit hit)
    {
        var definition = GetSearchIndexDefinitions()
            .Where(candidate => IsWithinRoot(hit.FullPath, candidate.BaseRoot))
            .OrderByDescending(candidate => Path.GetFullPath(candidate.BaseRoot).Length)
            .FirstOrDefault();
        if (definition is null || !File.Exists(hit.FullPath))
        { _status.Text = "La fuente ya no está disponible en una base indexada."; return; }
        try
        {
            var path = Path.GetFullPath(hit.FullPath);
            if (ContainsDirectorySymlink(path, definition.BaseRoot) ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            { _status.Text = "La fuente atraviesa un enlace simbólico y no se puede revelar."; return; }
            Process.Start(MacFinderService.CreateRevealStartInfo(path));
            _status.Text = "Fuente seleccionada en Finder.";
        }
        catch (Exception ex) { _status.Text = "No se pudo revelar la fuente: " + ex.Message; }
    }

    private async Task<IReadOnlyList<SearchHit>> FindQuestionHitsAsync(IReadOnlyList<SearchTarget> targets, string question,
        string folderPrefix, CancellationToken ct, SelectionScope? selection = null)
    {
        var query = BuildQuestionSearchQuery(question);
        if (query.Length == 0) return Array.Empty<SearchHit>();
        var result = await _search.SearchAsync(targets, query, 12, ct, folderPrefix, selection?.Files!, selection?.Folders!);
        return result.Hits;
    }

    private static string BuildQuestionSearchQuery(string question)
    {
        var stopwords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "que", "qué", "como", "cómo", "donde", "dónde", "cuando", "cuándo", "quien", "quién", "cual", "cuál", "para", "por", "con", "sin", "sobre", "entre", "desde", "hasta", "esta", "este", "esto", "esos", "esas", "los", "las", "una", "uno", "unos", "unas", "del", "de", "la", "el", "en", "y", "o", "un", "al", "me", "mi", "mis", "tus", "sus", "son", "ser", "hay", "the", "and", "for", "from", "with", "what", "when", "where", "who", "how", "why", "which", "this", "that", "those", "these", "are", "was", "were", "has", "have", "had", "does", "did", "into", "about", "not", "but", "les", "des", "une", "dans", "pour", "avec", "sur", "qui", "quoi", "est", "sont", "aux", "par", "plus", "pas", "sans", "ce", "ces", "du", "ou"
        };
        var terms = System.Text.RegularExpressions.Regex.Matches(question.ToLowerInvariant(), @"[\p{L}\p{N}]{3,}")
            .Select(match => match.Value).Where(term => !stopwords.Contains(term)).Distinct(StringComparer.Ordinal).Take(30).ToArray();
        return terms.Length == 0 ? "" : "(" + string.Join(" OR ", terms) + ")";
    }
}
