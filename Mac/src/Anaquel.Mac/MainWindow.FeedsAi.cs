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
    private async Task SummarizeSelectedEntryAsync()
    {
        if (_items.SelectedItem is not FeedListItem item) return;
        if (!HasAiModel("summary")) return;
        var title = ArticleHtmlBuilder.SuggestFileName(item.Entry) + " - Resumen";
        var outputDirectory = GetFeedSummaryDirectory();
        var window = new FeedSummaryWindow(item.Entry.Title,
            async cancellationToken =>
            {
                var ai = await CreateAiClientAsync("summary");
                var result = await FeedSummarizer.GenerateAsync(ai.Client, ai.Model, _config.AiSummaryPrompt,
                    ai.Temperature, _config.AiLanguage, item.Entry, cancellationToken,
                    message => Dispatcher.UIThread.Post(() => _status.Text = message));
                return (result.Markdown, result.Status);
            },
            (markdown, overwriteName) => SaveNote(title, markdown, outputDirectory, overwriteName));
        await window.ShowDialog(this);
    }

    private async Task TranslateSelectedEntryAsync()
    {
        if (_feedTranslationCancellation is { } activeCancellation)
        {
            activeCancellation.Cancel();
            _status.Text = "Cancelando traducción…";
            return;
        }
        if (_items.SelectedItem is not FeedListItem item) return;
        if (_feedTranslations.Remove(item.Entry.Id))
        {
            _status.Text = "Mostrando el artículo original.";
            await ShowSelectedPreviewAsync();
            return;
        }
        if (!HasAiModel("translate")) return;
        var cancellation = new CancellationTokenSource();
        _feedTranslationCancellation = cancellation;
        _translateButton.Content = "Cancelar traducción";
        try
        {
            _status.Text = "Preparando traducción…";
            var ai = await CreateAiClientAsync("translate");
            var result = await FeedTranslator.TranslateAsync(ai.Client, ai.Model, _config.AiTranslationPrompt, ai.Temperature, item.Entry,
                cancellation.Token, message => Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_feedTranslationCancellation, cancellation)) _status.Text = message;
                }), MacAppLog.Info, FeedTranslator.ResumeFolder(_dataDirectory));
            cancellation.Token.ThrowIfCancellationRequested();
            _status.Text = result.Status;
            if (result.Result is not null) _feedTranslations[item.Entry.Id] = result.Result;
            if (_items.SelectedItem is FeedListItem selected && selected.Entry.Id == item.Entry.Id)
                await ShowSelectedPreviewAsync();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { _status.Text = "Traducción cancelada."; }
        catch (Exception ex) { _status.Text = "No se pudo traducir la entrada: " + ex.Message; }
        finally
        {
            if (ReferenceEquals(_feedTranslationCancellation, cancellation))
            {
                _feedTranslationCancellation = null;
                cancellation.Dispose();
                if (_items.SelectedItem is FeedListItem selected && selected.Entry.Id == item.Entry.Id)
                    await ShowSelectedPreviewAsync();
                else _translateButton.Content = "Traducir al español";
            }
        }
    }
}
