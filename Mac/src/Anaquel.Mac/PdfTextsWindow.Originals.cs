using System.Runtime.InteropServices;
using Avalonia.Controls;
using Scrinium.Core;
using Scrinium.Search.Indexing;

namespace Anaquel.Mac;

/// <summary>A replaced PDF whose original is kept.</summary>
internal sealed class OriginalItem(OriginalFile source)
{
    public OriginalFile Source { get; } = source;
    public string Name => Source.Path.Length == 0 ? Source.File : Path.GetFileName(Source.Path);
    public string DateText => Source.Replaced.ToString("g");
    public string Detail => string.Join(" · ", new[] { Source.Note, "ocupa " + IndexStorage.FormatSize(Source.Size), Source.Path.Length == 0 ? "(no se sabe dónde estaba)" : Path.GetDirectoryName(Source.Path)! }.Where(part => part.Length > 0));
    public override string ToString() => Name;
}

/// <summary>Replacing a PDF by a copy with our text, and going back to the one it had.</summary>
internal sealed partial class PdfTextsWindow
{
    private readonly OriginalsStore _originals;
    private readonly ListBox _originalsList = new() { SelectionMode = SelectionMode.Multiple, IsVisible = false };
    private readonly Button _openOriginal = new() { Content = "Abrir el original" };
    private readonly Button _openCurrent = new() { Content = "Abrir el actual" };
    private readonly Button _recover = new() { Content = "Recuperar el anterior" };
    private readonly Button _deleteOriginal = new() { Content = "Eliminar definitivamente" };

    internal static string OriginalsFolder(string dataDirectory) => Path.Combine(dataDirectory, "Originales");

    private bool ShowingOriginals => _kind.SelectedIndex == Kinds.Length - 1;
    private List<OriginalItem> ChosenOriginals => _originalsList.SelectedItems?.OfType<OriginalItem>().ToList() ?? new List<OriginalItem>();

    private static bool CanReplace(PdfTextItem item) => item.Problem is null && item.Pages is not null && PdfTextComparison.Of(item.Pages) == PdfTextVerdict.OursBetter;

    private void InitOriginals()
    {
        _replace.Click += async (_, _) => { if (!Stop(_replace)) await ReplaceAsync(); };
        _originalsList.SelectionChanged += (_, _) => UpdateButtons();
        _openOriginal.Click += (_, _) => { if (_originalsList.SelectedItem is OriginalItem item) OpenFile(_originals.FullPath(item.Source)); };
        _openCurrent.Click += (_, _) => { if (_originalsList.SelectedItem is OriginalItem item) OpenFile(item.Source.Path); };
        _recover.Click += async (_, _) => { if (!Stop(_recover)) await RecoverAsync(); };
        _deleteOriginal.Click += async (_, _) => await DeleteOriginalsAsync();
    }

    private void ShowOriginals()
    {
        try
        {
            var items = _originals.List().Select(file => new OriginalItem(file)).ToList();
            _originalsList.ItemsSource = items;
            _kindHelp.Text = items.Count == 0 ? "No hay ninguno" : Count(items.Count, "original guardado, ocupa ", "originales guardados, ocupan ") + IndexStorage.FormatSize(items.Sum(item => item.Source.Size));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MacAppLog.Error("Originales: " + ex); _kindHelp.Text = "No se puede leer la carpeta de originales: " + ex.Message; }
        ToolTip.SetTip(_kindHelp, _originals.Folder);
    }

    private async Task<bool> AskAsync(string title, string message, string accept) =>
        await new FallbackConfirmationDialog(message, accept) { Title = title }.ShowDialog<bool?>(this) == true;

    private async Task ReplaceAsync()
    {
        var chosen = Chosen.Where(CanReplace).ToList();
        if (chosen.Count == 0) return;
        var one = chosen.Count == 1;
        if (!await AskAsync("Reemplazar PDF", (one ? $"«{chosen[0].Name}» se cambiará por una copia igual, pero con nuestro texto." : $"{chosen.Count} PDF se cambiarán por copias iguales, pero con nuestro texto.")
                + "\n\nSe leen todas las páginas, así que puede tardar. " + (one ? "El original se guarda" : "Los originales se guardan") + $" ({IndexStorage.FormatSize(chosen.Sum(item => item.Source.Size))}) y podrás recuperarlo"
                + (one ? "" : "s") + " en «Reemplazados».", "Reemplazar") || _running is not null) return;

        var source = Start(_replace, chosen.Count);
        var progress = new Progress<string>(text => { if (_running == source) _status.Text = (chosen.Count > 1 ? $"({(int)_progress.Value + 1} de {chosen.Count}) " : "") + text; });
        var done = new List<string>();
        var problems = new List<string>();
        var stopped = false;
        try
        {
            foreach (var item in chosen)
            {
                try
                {
                    done.Add(await ReplaceOneAsync(item, progress, source.Token));
                    _items.Remove(item);
                    await _host.Changed(item.Source.FullPath);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    MacAppLog.Warn($"Texto de los PDF: no se reemplazó {item.Source.FullPath}: {ex.Message}");
                    problems.Add(item.Name + ": " + ex.Message);
                }
                _progress.Value++;
            }
        }
        catch (OperationCanceledException) { stopped = true; }
        finally { Finish(); }
        Rebuild();
        _status.Text = (stopped ? "Detenido. " : "") + (done.Count == 1 ? $"1 PDF reemplazado: {done[0]}. " : done.Count > 1 ? $"{done.Count} PDF reemplazados. " : "")
            + (problems.Count > 0 ? (problems.Count == 1 ? "Sin cambiar, " : problems.Count + " sin cambiar: ") + string.Join(" · ", problems) : "");
    }

    private async Task<string> ReplaceOneAsync(PdfTextItem item, IProgress<string> progress, CancellationToken ct)
    {
        var path = item.Source.FullPath;
        if (!File.Exists(path)) throw new FileNotFoundException("ya no está en su sitio");
        void EnsureClosed() { if (_host.IsOpen(path)) throw new InvalidOperationException("está abierto para anotar; ciérralo antes"); }
        EnsureClosed();
        // Beside the target, so that taking its place is one step; the name is one that sync clients and the Inbox leave alone
        var fresh = Path.Combine(Path.GetDirectoryName(path)!, "~" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var layer = await Task.Run(() => _host.Ocr.MakeNewTextLayerAsync(path, fresh, progress, ct), ct);
            ct.ThrowIfCancellationRequested();
            EnsureClosed();
            static string Of(TextScore score) => score.Words == 0 ? "sin texto" : $"{score.WellFormed * 100:0} % bien, {Count(score.Words, "palabra", "palabras")}";
            var note = $"{Count(layer.Changed, "página", "páginas")} de {layer.Pages}; antes {Of(layer.Before)}; ahora {Of(layer.After)}";
            var kept = await Task.Run(() => { Scrinium.Search.Extraction.ExtractionServices.Handwriting?.Carry(path, fresh); KeepAttributes(path, fresh); return _originals.Replace(path, fresh, layer.SourceHash, note); });
            MacAppLog.Info($"Texto de los PDF: reemplazado {path} ({note}); el original, en {_originals.FullPath(kept)}");
            AcceptNew(item);
            return note;
        }
        finally { if (File.Exists(fresh)) File.Delete(fresh); }
    }

    /// <summary>The new file takes the Finder tags and comments, the permissions and the creation date («Archivar por fecha» goes by it). Windows does it on its own when one file replaces another.</summary>
    internal static void KeepAttributes(string from, string to)
    {
        const uint AclAndExtended = 1 | 4;
        if (CopyFile(from, to, IntPtr.Zero, AclAndExtended) != 0) MacAppLog.Warn($"No se copiaron las etiquetas de {from} (error {Marshal.GetLastPInvokeError()}).");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(to, File.GetUnixFileMode(from));
        File.SetCreationTimeUtc(to, File.GetCreationTimeUtc(from));
    }

    [DllImport("libSystem", EntryPoint = "copyfile", SetLastError = true)]
    private static extern int CopyFile([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to, IntPtr state, uint flags);

    /// <summary>Our text can be doubtful too (formulas, tables), but there is nothing better to offer: it does not come back to the list.</summary>
    private static void AcceptNew(PdfTextItem item)
    {
        try
        {
            var info = new FileInfo(item.Source.FullPath);
            var accepted = PdfTextAccepted.Load(item.Source.BaseRoot);
            accepted.Set(new PdfTextSuspect { IndexName = item.Source.IndexName, BaseRoot = item.Source.BaseRoot, RelativePath = item.Source.RelativePath, Size = info.Length, ModifiedTicks = info.LastWriteTimeUtc.Ticks }, true);
            accepted.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MacAppLog.Warn("Texto de los PDF: aceptar el reemplazado: " + ex.Message); }
    }

    private async Task RecoverAsync()
    {
        var chosen = ChosenOriginals.Where(item => item.Source.Path.Length > 0).ToList();
        if (chosen.Count == 0) return;
        var source = Start(_recover, chosen.Count);
        var done = 0;
        var problems = new List<string>();
        try
        {
            _status.Text = "Mirando si han cambiado…";
            var changed = await Task.Run(() => chosen.Where(item => OriginalsStore.StateOf(item.Source) == OriginalState.Changed).ToList());
            var text = (chosen.Count == 1 ? $"«{chosen[0].Name}» volverá a ser el original" : $"{chosen.Count} PDF volverán a ser los originales") + " y el que hay ahora irá a la Papelera.";
            if (changed.Count > 0)
                text += "\n\nATENCIÓN: " + (changed.Count == 1 ? $"«{changed[0].Name}» se ha cambiado" : $"{changed.Count} se han cambiado") + " después de reemplazarlo. Lo añadido desde entonces (notas, subrayados) no está en el original.";
            if (!await AskAsync("Recuperar el anterior", text, "Recuperar")) { _status.Text = ""; return; }

            foreach (var item in chosen)
            {
                if (source.IsCancellationRequested) { problems.Add("detenido"); break; }
                try
                {
                    if (_host.IsOpen(item.Source.Path)) throw new InvalidOperationException("está abierto para anotar; ciérralo antes");
                    string? aside = null;
                    await Task.Run(() => _originals.Recover(item.Source, path => aside = path));
                    done++;
                    MacAppLog.Info("Texto de los PDF: recuperado el original de " + item.Source.Path);
                    if (aside is not null)
                        try { await InboxTrashService.TrashAnyAsync(aside); }
                        catch (Exception ex)
                        {
                            MacAppLog.Warn($"Originales: no fue a la Papelera {aside}: {ex.Message}");
                            problems.Add($"el que había queda al lado, como «{Path.GetFileName(aside)}»");
                        }
                    await _host.Changed(item.Source.Path);
                }
                catch (Exception ex)
                {
                    MacAppLog.Warn($"Texto de los PDF: no se recuperó {item.Source.Path}: {ex.Message}");
                    problems.Add(item.Name + ": " + ex.Message);
                }
                _progress.Value++;
            }
            _status.Text = (done > 0 ? Count(done, "PDF recuperado. ", "PDF recuperados. ") : "") + string.Join(" · ", problems);
        }
        finally { Finish(); Rebuild(); }
    }

    private async Task DeleteOriginalsAsync()
    {
        var chosen = ChosenOriginals;
        if (chosen.Count == 0) return;
        var size = IndexStorage.FormatSize(chosen.Sum(item => item.Source.Size));
        if (!await AskAsync("Eliminar originales", (chosen.Count == 1 ? $"El original de «{chosen[0].Name}» se borrará" : $"{chosen.Count} originales se borrarán")
                + $" para siempre ({size}), sin pasar por la Papelera. Los PDF que hay ahora en tus carpetas no se tocan.", "Eliminar definitivamente")) return;
        try
        {
            _originals.Delete(chosen.Select(item => item.Source));
            MacAppLog.Info("Originales: eliminados " + string.Join("; ", chosen.Select(item => item.Source.File)));
            _status.Text = Count(chosen.Count, "original eliminado", "originales eliminados") + $": {size} libres.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MacAppLog.Error("Originales: eliminar: " + ex); _status.Text = "No se pudo eliminar: " + ex.Message; }
        Rebuild();
    }
}
