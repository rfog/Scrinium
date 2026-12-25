using Avalonia.Threading;

namespace Anaquel.Mac;

/// <summary>
/// PDF in pdf.js, as in Anaquel for Windows: the preview shows the PDF itself (read only; a PDF of the Inbox opens where its reading stopped, a search
/// result at its words), and «Anotar PDF» opens it with pdf.js' editors in its own window.
/// </summary>
internal sealed partial class MainWindow
{
    private MacPdfJsView? _pdfPreviewView;
    private (string Path, int Page, int Total)? _pdfPreviewPosition;
    private DispatcherTimer? _pdfPositionTimer;
    private bool _pdfJsFailed;

    private MacPdfJsView GetPdfPreviewView()
    {
        if (_pdfPreviewView is not null) return _pdfPreviewView;
        _pdfPreviewView = new MacPdfJsView(annotate: false);
        // If WebKit cannot load the viewer, the preview goes back to the text of the PDF for the rest of the session
        _pdfPreviewView.LoadFailed += () => Dispatcher.UIThread.Post(() =>
        {
            if (_pdfJsFailed) return;
            _pdfJsFailed = true;
            if (ReferenceEquals(_previewHost.Content, _pdfPreviewView)) _ = ShowSelectedPreviewAsync();
        });
        _pdfPreviewView.PageChanged += (path, page, total) =>
        {
            if (!PdfPositions.IsInboxPdf(path)) return;
            // Kept a moment after the last page change, so turning pages does not write the shared file on every page
            _pdfPreviewPosition = (path, page, total);
            _pdfPositionTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => FlushPdfPreviewPosition());
            _pdfPositionTimer.Stop();
            _pdfPositionTimer.Start();
        };
        return _pdfPreviewView;
    }

    private void FlushPdfPreviewPosition()
    {
        _pdfPositionTimer?.Stop();
        if (_pdfPreviewPosition is not { } position) return;
        _pdfPreviewPosition = null;
        if (File.Exists(position.Path)) _ = Task.Run(() => PdfPositions.Remember(position.Path, position.Page, position.Total));
    }

    /// <summary>Shows the PDF in the preview; false when pdf.js is not available (the text is shown then).</summary>
    private async Task<bool> TryShowPdfPreviewAsync(string path, string? search, int version)
    {
        if (!OperatingSystem.IsMacOS() || !MacPdfJsView.IsAvailable || _pdfJsFailed) return false;
        FlushPdfPreviewPosition();
        var page = search is null && PdfPositions.IsInboxPdf(path) ? await Task.Run(() => PdfPositions.PageFor(path)) : 0;
        if (version != Volatile.Read(ref _previewVersion)) return true;
        var view = GetPdfPreviewView();
        view.Load(path, page, search);
        _previewHost.Content = view;
        SetPreviewMatches(null);
        _status.Text = $"Vista previa de {Path.GetFileName(path)}" + (page > 1 ? $", en la página {page} donde lo dejaste" : "") +
            ". Para anotarlo, «Anotar PDF». El original solo se leyó.";
        return true;
    }

    /// <summary>The annotator window of the PDF; an Inbox PDF opens where its reading stopped unless a page is asked for.</summary>
    private async Task OpenPdfAnnotatorAsync(string path, int page = 0, string? search = null)
    {
        if (!MacPdfJsView.IsAvailable)
        {
            _status.Text = "No se encontró el visor pdf.js en la aplicación.";
            return;
        }
        if (!await CanReadManagedSourceAsync(path)) return;
        FlushPdfPreviewPosition();
        if (page <= 1 && search is null && PdfPositions.IsInboxPdf(path)) page = await Task.Run(() => PdfPositions.PageFor(path));
        MacPdfAnnotateWindow.Show(this, path, _config.PdfAnnotations.Copy(), page, search,
            saved: changed => Dispatcher.UIThread.Post(async () =>
            {
                await RefreshIndexesForPathsAsync(new[] { changed });
                ShowCurrentFolder();
                _status.Text = $"Anotaciones guardadas en «{Path.GetFileName(changed)}».";
            }),
            closedAtPage: (closed, closedPage, total) =>
            {
                if (PdfPositions.IsInboxPdf(closed) && File.Exists(closed)) _ = Task.Run(() => PdfPositions.Remember(closed, closedPage, total));
            });
    }
}
