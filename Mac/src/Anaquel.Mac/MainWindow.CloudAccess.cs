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
    /// <summary>Checks provider metadata/settings without opening file content.</summary>
    private async Task<bool> CanReadCloudSourceAsync(IndexDefinition definition, string path, CancellationToken cancellationToken)
    {
        if (IndexSettingsDialog.IsDownloadCloudEnabled(definition)) return true;
        if (definition.TreatAsCloudManaged) return false;
        var potentiallyRemote = definition.TreatAsCloudManaged || CloudProviderPathPolicy.IsPotentialOnlineOnlyFile(
            path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (!potentiallyRemote) return true;
        try
        {
            var placeholders = await Task.Run(() => _indexer.CloudPlaceholderDetector?.Invoke(
                new[] { new FileInfo(path) }, cancellationToken)
                ?? throw new InvalidOperationException("No hay verificador de disponibilidad cloud."), cancellationToken).ConfigureAwait(false);
            return !placeholders.Contains(Path.GetFullPath(path));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            MacAppLog.Warn($"No se pudo comprobar si «{Path.GetFileName(path)}» está descargado: {ex.GetType().Name}.");
            return false;
        }
    }

    /// <summary>Reads stored index text first, and opens a provider-backed source only when its settings and metadata permit it.</summary>
    private async Task<(string? Content, bool MayReadSource)> ReadIndexedDocumentAsync(
        IndexDefinition definition, string path, CancellationToken cancellationToken)
    {
        var indexDirectory = GetIndexDirectory(definition);
        if (!await CanReadCloudSourceAsync(definition, path, cancellationToken).ConfigureAwait(false))
            return (await Task.Run(() => IndexContentReader.TryGetStoredContent(indexDirectory, definition.BaseRoot, path), cancellationToken).ConfigureAwait(false), false);
        return (await Task.Run(() => IndexContentReader.TryGetContent(indexDirectory, definition.BaseRoot, path, cancellationToken), cancellationToken).ConfigureAwait(false), true);
    }

    private async Task<bool> CanReadManagedSourceAsync(string path)
    {
        if (!ManagedFileTransferService.IsSafeSourcePath(path))
        {
            _status.Text = $"No se abrió «{Path.GetFileName(path)}»: la ruta no existe o atraviesa un enlace simbólico.";
            return false;
        }
        var definition = GetSearchIndexDefinitions().Where(item => IsWithinRoot(path, item.BaseRoot))
            .OrderByDescending(item => Path.GetFullPath(item.BaseRoot).Length).FirstOrDefault();
        if (definition is null || await CanReadCloudSourceAsync(definition, path, CancellationToken.None)) return true;
        _status.Text = $"No se abrió «{Path.GetFileName(path)}»: está solo en la nube o no se pudo comprobar su estado. Autoriza la lectura en los ajustes de la base.";
        return false;
    }

    private bool CanCopyManagedSource(string path)
    {
        if (!ManagedFileTransferService.IsSafeSourcePath(path)) return false;
        var definition = GetSearchIndexDefinitions().Where(item => IsWithinRoot(path, item.BaseRoot))
            .OrderByDescending(item => Path.GetFullPath(item.BaseRoot).Length).FirstOrDefault();
        if (definition is not null)
            return CanReadCloudSourceAsync(definition, path, CancellationToken.None).GetAwaiter().GetResult();
        if (!CloudProviderPathPolicy.IsPotentialOnlineOnlyFile(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
            return true;
        try
        {
            var placeholders = _indexer.CloudPlaceholderDetector?.Invoke(new[] { new FileInfo(path) }, CancellationToken.None);
            return placeholders is not null && !placeholders.Contains(Path.GetFullPath(path));
        }
        catch (Exception ex)
        {
            MacAppLog.Warn($"No se pudo comprobar si «{Path.GetFileName(path)}» se puede copiar: {ex.GetType().Name}.");
            return false;
        }
    }

    private void EnsureManagedSourceReadable(string path)
    {
        if (!CanCopyManagedSource(path))
            throw new IOException($"No se abrió «{Path.GetFileName(path)}»: está solo en la nube o no se pudo comprobar su estado. Autoriza la lectura en los ajustes de la base.");
    }

    private T ReadManagedSourceWithPolicy<T>(string path, Func<T> read)
    {
        EnsureManagedSourceReadable(path);
        return read();
    }

    private async Task<string> ReadManagedSourceTextWithPolicyAsync(string path, CancellationToken cancellationToken = default)
    {
        EnsureManagedSourceReadable(path);
        return await File.ReadAllTextAsync(path, cancellationToken);
    }

    private async Task<bool> CanReadAudioSourceAsync(string path, CancellationToken cancellationToken)
    {
        var definition = GetSearchIndexDefinitions().Where(item => IsWithinRoot(path, item.BaseRoot))
            .OrderByDescending(item => Path.GetFullPath(item.BaseRoot).Length).FirstOrDefault();
        if (definition is not null)
            return await CanReadCloudSourceAsync(definition, path, cancellationToken).ConfigureAwait(false);
        if (!CloudProviderPathPolicy.IsPotentialOnlineOnlyFile(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
            return true;
        try
        {
            var placeholders = await Task.Run(() => _indexer.CloudPlaceholderDetector?.Invoke(
                new[] { new FileInfo(path) }, cancellationToken)
                ?? throw new InvalidOperationException("No hay verificador de disponibilidad cloud."), cancellationToken).ConfigureAwait(false);
            return !placeholders.Contains(Path.GetFullPath(path));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            MacAppLog.Warn($"No se pudo comprobar si «{Path.GetFileName(path)}» está disponible para audio: {ex.GetType().Name}.");
            return false;
        }
    }
}
