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
    private async Task OpenIntegrityWindowAsync()
    {
        var scopes = _config.Bases
            .Where(definition => Directory.Exists(definition.BaseRoot))
            .Select(definition => new IntegrityScope(definition.Name, definition.BaseRoot))
            .ToList();
        scopes.Add(new IntegrityScope("Inbox local", _inboxDirectory));
        await new IntegrityWindow(_dataDirectory, scopes, CanCopyManagedSource, Catalog.Journal, OpenVerifyServer, () => _machineSettings.Roots).ShowDialog(this);
    }

    /// <summary>The server of the Windows computer, whose accepted state rules; null = there is none to ask. Asks the Keychain: not for the interface thread.</summary>
    private VerifyServer? OpenVerifyServer()
    {
        try { return VerifyServer.For(_machineSettings.VerifyServer, () => _aiSecrets.Get(VerifyServer.PasswordSecret)); }
        catch (IOException ex) { MacAppLog.Warn("Verificar cambios: " + ex.Message); return null; }
    }

    private async Task ConfigureVerifyServerAsync()
    {
        string? stored;
        try { stored = await Task.Run(() => _aiSecrets.Get(VerifyServer.PasswordSecret)); }
        catch (Exception ex) { _status.Text = "No se pudo consultar el Llavero: " + ex.Message; return; }
        var address = _machineSettings.VerifyServer ?? "";
        // The reader's is the same server
        if (address.Length == 0 && string.IsNullOrEmpty(stored)) address = VerifyServer.Origin(_config.ReaderUrl) ?? "";
        var result = await new VerifyServerDialog(address, stored).ShowDialog<VerifyServerSettings?>(this);
        if (result is null) return;
        try
        {
            if (result.Address.Length == 0) { if (!string.IsNullOrEmpty(stored)) await Task.Run(() => _aiSecrets.Delete(VerifyServer.PasswordSecret)); }
            else if (result.NewPassword is not null) await Task.Run(() => _aiSecrets.Set(VerifyServer.PasswordSecret, result.NewPassword));
        }
        catch (Exception ex) { _status.Text = "No se pudo guardar la contraseña en el Llavero: " + ex.Message; return; }
        var previous = _machineSettings.VerifyServer;
        _machineSettings.VerifyServer = result.Address;
        try { SharedProfileService.SaveMachine(_dataDirectory, _machineSettings); }
        catch (Exception ex) { _machineSettings.VerifyServer = previous; _status.Text = "No se pudo guardar machine.json: " + ex.Message; return; }
        _status.Text = result.Address.Length == 0 ? "Este Mac verifica por su cuenta." : "«Verificar cambios» se compara con " + result.Address + ".";
    }

    private async Task OpenDuplicatesWindowAsync()
    {
        var scopes = GetSearchIndexDefinitions()
            .Select(definition => new DuplicateScope(definition.Name, definition.BaseRoot, GetIndexDirectory(definition)))
            .Where(scope => Directory.Exists(scope.Root) && IndexMetadata.TryLoad(scope.IndexDirectory) is not null)
            .ToArray();
        if (scopes.Length == 0)
        {
            _status.Text = "No hay índices disponibles para buscar duplicados. Añade una base y pulsa «Actualizar índice» primero.";
            return;
        }
        await new DuplicatesWindow(_dataDirectory, scopes, CanCopyManagedSource,
            paths => RefreshIndexesForPathsAsync(paths, reportStatus: false)).ShowDialog(this);
    }

    private PdfTextsWindow? _pdfTextsWindow;

    /// <summary>«Texto de los PDF»: one window, left open while it works.</summary>
    private void OpenPdfTextsWindow()
    {
        if (_pdfTextsWindow is { } open) { open.Activate(); return; }
        var definitions = GetSearchIndexDefinitions().Where(definition => Directory.Exists(definition.BaseRoot) && IndexMetadata.TryLoad(GetIndexDirectory(definition)) is not null).ToArray();
        _pdfTextsWindow = new PdfTextsWindow(new PdfTextsHost
        {
            DataDirectory = _dataDirectory,
            Scopes = definitions.Select(definition => new DuplicateScope(definition.Name, definition.BaseRoot, GetIndexDirectory(definition))).ToArray(),
            Ocr = _ocrProvider,
            IsOpen = MacPdfAnnotateWindow.IsOpen,
            Changed = async path =>
            {
                await RefreshIndexesForPathsAsync(new[] { path }, reportStatus: false);
                if (_currentFolderPath is { } current && PathsEqual(current, Path.GetDirectoryName(path)!)) ShowCurrentFolder();
            },
            Reread = async (root, files, progress, ct) =>
            {
                if (!await _indexUpdateLock.WaitAsync(0, ct)) return null;
                try { return await Catalog.RereadAsync(definitions.First(definition => PathsEqual(definition.BaseRoot, root)), files, progress, ct); }
                finally { _indexUpdateLock.Release(); }
            },
        });
        _pdfTextsWindow.Closed += (_, _) => _pdfTextsWindow = null;
        _pdfTextsWindow.Show(this);
    }

    /// <summary>Files moved by the program: the originals of the replaced PDFs must know where to go back.</summary>
    private void NoteOriginalsMoved(IEnumerable<KeyValuePair<string, string>> items)
    {
        try { new Scrinium.Core.OriginalsStore(PdfTextsWindow.OriginalsFolder(_dataDirectory)).Moved(items); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MacAppLog.Warn("Originales: no se anotó el cambio de sitio: " + ex.Message); }
    }

    private async Task OpenMacJunkWindowAsync()
    {
        var scopes = _config.Bases
            .Where(definition => Directory.Exists(definition.BaseRoot))
            .Select(definition => new Scrinium.Core.MacJunkScope(definition.Name, definition.BaseRoot))
            .Append(new Scrinium.Core.MacJunkScope("Inbox local", _inboxDirectory));
        await new MacJunkWindow(scopes, CanCopyManagedSource, paths => RefreshIndexesForPathsAsync(paths, reportStatus: false)).ShowDialog(this);
    }

    private async Task LaunchTranslatorAsync()
    {
        var app = _config.TranslatorAppPath;
        if (!MacAppBundleService.IsAppBundle(app))
        {
            _status.Text = "Configura la ubicación de EpubTranslator.app en Ajustes…";
            return;
        }
        try
        {
            await MacAppBundleService.LaunchAsync(app);
            _status.Text = "Traductor ePub abierto.";
        }
        catch (Exception ex) { _status.Text = "No se pudo abrir el traductor: " + ex.Message; }
    }
}
