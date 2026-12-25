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
    private readonly Button _similarToggle = new() { Content = "▸ Documentos parecidos", IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ListBox _similarList = new() { MaxHeight = 170, IsVisible = false };
    private CancellationTokenSource? _similarCts;
    private string? _similarFile;

    /// <summary>
    /// «Documentos parecidos» (port of Anaquel 1.12.0): under the preview, up to 8 documents of the indexes that look like the file in view (Lucene
    /// MoreLikeThis over its text and name). Folded by default; the choice is kept on this Mac. A double click goes to the document.
    /// </summary>
    private Control BuildSimilarPanel()
    {
        _similarList.ItemTemplate = new FuncDataTemplate<SimilarDocument>((document, _) => new TextBlock
        {
            Text = document is null ? "" : $"{Path.GetFileName(document.Path)}   —   {Path.GetDirectoryName(document.Path)}",
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
        });
        _similarToggle.Click += (_, _) =>
        {
            _config.ShowSimilar = !_config.ShowSimilar;
            SaveConfig(synchronizeSharedProfile: false);
            RefreshSimilar(_similarFile);
        };
        _similarList.DoubleTapped += (_, _) => OpenSimilar();
        _similarList.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; OpenSimilar(); } };
        ToolTip.SetTip(_similarToggle, "Documentos de las bases indexadas que se parecen al que estás viendo. Doble clic: ir a él.");
        var panel = new StackPanel { Spacing = 4, Margin = new Avalonia.Thickness(0, 6, 0, 0) };
        panel.Children.Add(_similarToggle);
        panel.Children.Add(_similarList);
        return panel;
    }

    private void OpenSimilar()
    {
        if (_similarList.SelectedItem is SimilarDocument document && File.Exists(document.Path)) RevealIndexedFile(document.Path);
    }

    /// <summary>Called when the file in view changes (null = nothing single to compare: a folder, search results, feeds).</summary>
    private void RefreshSimilar(string? file)
    {
        _similarCts?.Cancel();
        _similarFile = file;
        _similarToggle.IsVisible = file is not null;
        _similarList.IsVisible = file is not null && _config.ShowSimilar;
        _similarToggle.Content = (_config.ShowSimilar ? "▾" : "▸") + " Documentos parecidos";
        if (file is null || !_config.ShowSimilar) { _similarList.ItemsSource = null; return; }
        var source = _similarCts = new CancellationTokenSource();
        _similarList.ItemsSource = null;
        _similarToggle.Content = "▾ Documentos parecidos (buscando…)";
        _ = LoadSimilarAsync(file, source);
    }

    private async Task LoadSimilarAsync(string file, CancellationTokenSource source)
    {
        try
        {
            // Selecting quickly through a folder must not start a search per file
            await Task.Delay(350, source.Token);
            var targets = GetSearchIndexDefinitions()
                .Select(definition => new SearchTarget(definition.Name, GetIndexDirectory(definition), definition.BaseRoot))
                .Where(target => Directory.Exists(target.IndexDirectory)).ToArray();
            if (targets.Length == 0)
            {
                _similarToggle.Content = "▾ Documentos parecidos (no hay índices)";
                return;
            }
            var text = await ExtractSuggestionTextAsync(file);
            if (source.IsCancellationRequested) return;
            var found = await new SimilarityService().FindAsync(targets, text, Path.GetFileName(file),
                new HashSet<string>(new[] { Path.GetFullPath(file) }, PathSemantics.Comparer), 8, source.Token);
            if (source.IsCancellationRequested) return;
            _similarList.ItemsSource = found;
            _similarToggle.Content = found.Count == 0 ? "▾ Documentos parecidos (ninguno; ¿índices al día?)" : $"▾ Documentos parecidos ({found.Count})";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            MacAppLog.Warn($"Documentos parecidos de {file}: {ex.Message}");
            if (!source.IsCancellationRequested) _similarToggle.Content = "▾ Documentos parecidos (no disponible)";
        }
    }
}
