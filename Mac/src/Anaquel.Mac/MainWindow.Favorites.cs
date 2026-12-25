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
    private void RebuildFavoritesTree()
    {
        if (_favoritesNode is null) return;
        _favoritesNode.Items.Clear();
        foreach (var path in _config.FavoriteFolders.Where(Directory.Exists).Distinct(PathComparer())
                     .OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase))
        {
            var definition = _config.Bases.Where(baseDefinition => IsWithinRoot(path, baseDefinition.BaseRoot))
                .OrderByDescending(baseDefinition => baseDefinition.BaseRoot.Length).FirstOrDefault();
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if (string.IsNullOrEmpty(name)) name = path;
            _favoritesNode.Items.Add(CreateTreeItem(path, name, definition));
        }
    }

    private void ToggleCurrentFolderFavorite()
    {
        var path = _currentFolderPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        ToggleFavoritePath(path);
    }

    private void ToggleFavoritePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        var existing = _config.FavoriteFolders.FirstOrDefault(candidate => PathsEqual(candidate, path));
        if (existing is null)
        {
            _config.FavoriteFolders.Add(Path.GetFullPath(path));
            _status.Text = $"Carpeta añadida a Favoritos: {Path.GetFileName(Path.TrimEndingDirectorySeparator(path))}.";
        }
        else
        {
            _config.FavoriteFolders.Remove(existing);
            _status.Text = $"Carpeta quitada de Favoritos: {Path.GetFileName(Path.TrimEndingDirectorySeparator(path))}.";
        }
        SaveConfig();
        RebuildFavoritesTree();
        UpdateFavoriteButton();
    }

    private void UpdateFavoriteButton()
    {
        _favoriteButton.IsEnabled = !string.IsNullOrWhiteSpace(_currentFolderPath) && Directory.Exists(_currentFolderPath);
        var favorite = !string.IsNullOrWhiteSpace(_currentFolderPath) && _config.FavoriteFolders.Any(path =>
            PathsEqual(path, _currentFolderPath));
        _favoriteButton.Content = favorite ? "★ Favorito" : "☆ Favorito";
    }
}
