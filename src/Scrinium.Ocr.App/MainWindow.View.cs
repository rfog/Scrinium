using Avalonia.Controls;
using Scrinium.Ocr;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr.App;

/// <summary>The page in the middle: as it was, as it will be, both, or its text.</summary>
internal sealed partial class MainWindow
{
    /// <summary>In pixels: enough to judge the letters when the page is enlarged.</summary>
    const int ViewWidth = 2000;
    static readonly double[] Zooms = { 1, 1.25, 1.5, 2, 2.5, 3, 4, 5, 6 };

    CancellationTokenSource _view;

    /// <summary>The button of what is on view, kept apart because a button tells it is on before the other one is off.</summary>
    RadioButton _mode;
    double _zoom = 1;

    void InitializeView()
    {
        _mode = ResultMode;
        foreach (var mode in new[] { ResultMode, OriginalMode, CompareMode, TextMode }) mode.IsCheckedChanged += (_, _) => { if (mode.IsChecked == true) { _mode = mode; ShowMode(); RefreshView(); } };
        foreach (var view in new[] { OriginalView, ResultView }) view.ZoomAsked += ChangeZoom;
        OriginalView.Moved += v => Follow(v, ResultView);
        ResultView.Moved += v => Follow(v, OriginalView);
        ZoomInButton.Click += (_, _) => ChangeZoom(1);
        ZoomOutButton.Click += (_, _) => ChangeZoom(-1);
        ZoomFitButton.Click += (_, _) => ChangeZoom(0);
        ShowMode();
    }

    void ShowMode()
    {
        bool text = _mode == TextMode, both = _mode == CompareMode;
        Pictures.IsVisible = !text;
        TextPanel.IsVisible = text;
        if (!text) _reviewingWords = false;
        OriginalSide.IsVisible = both || _mode == OriginalMode;
        ResultSide.IsVisible = both || _mode == ResultMode;
        OriginalCaption.IsVisible = ResultCaption.IsVisible = both;
        Pictures.ColumnDefinitions = both ? new("*,*") : ResultSide.IsVisible ? new("0,*") : new("*,0");
    }

    void Follow(PageView moved, PageView other) { if (_mode == CompareMode) other.Place = moved.Place; }

    /// <param name="step">1 nearer, -1 further, 0 the whole page.</param>
    void ChangeZoom(int step)
    {
        var at = Array.FindLastIndex(Zooms, z => z <= _zoom + 0.001);
        _zoom = step == 0 ? 1 : Zooms[Math.Clamp(at + step, 0, Zooms.Length - 1)];
        OriginalView.Zoom = ResultView.Zoom = WordView.Zoom = _zoom;
        if (_mode == TextMode) ShowMarks(); // the word stays on view
        ZoomFitButton.Content = _zoom == 1 ? "Ajustar" : $"{_zoom * 100:0} %";
    }

    void StopView() { _view?.Cancel(); _view = null; Busy.IsVisible = false; }

    /// <summary>Draws the page again a moment later, so that several changes in a row are one.</summary>
    async void RefreshView()
    {
        LeaveFrame(refresh: false); // it is of the page that was on view
        StopView();
        if (_process is not { } process || _work != null && StatusText.Text?.StartsWith("Guardando") == true) return;
        var source = _view = new CancellationTokenSource();
        var ct = source.Token;
        var page = _current;
        bool text = _mode == TextMode, original = OriginalSide.IsVisible && !text, result = ResultSide.IsVisible && !text;
        try
        {
            await Task.Delay(120, ct);
            var needsReading = process.NeedsReading(page);
            BusyText.Text = needsReading && !(original && !result) ? "Leyendo la página " + (page + 1) + "…" : "Preparando la página " + (page + 1) + "…";
            Busy.IsVisible = true;
            ViewProblem.IsVisible = false;
            PagePreview preview = null;
            if (result)
            {
                preview = await Task.Run(() => process.PreviewAsync(page, ViewWidth, ct), ct);
                ct.ThrowIfCancellationRequested();
                ResultView.Show(PageItem.ToBitmap(preview.Picture));
            }
            if (original)
            {
                // Beside the result it goes the same way up; its turn is known by now
                var turns = result ? process.Project.TurnsOf(page) : 0;
                var picture = await Task.Run(async () =>
                {
                    var drawn = await process.OriginalAsync(page, ViewWidth * _items[page].Across, ct);
                    return turns % 4 == 0 ? drawn : new RgbPicture(drawn).Turned(turns, int.MaxValue);
                }, ct);
                ct.ThrowIfCancellationRequested();
                OriginalView.Show(PageItem.ToBitmap(picture));
                OriginalCaption.Text = turns % 4 == 0 ? "Original" : "Original (girado para compararlo)";
            }
            if (text)
                await ShowTextAsync(process, page, ct);
            PageInfo.Text = Describe(process, page, preview);
            ShowRead(_items[page]);
            ShowPrepared();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            OcrLog.Current.Error("Vista de la página " + (page + 1), ex);
            OriginalView.Show(null);
            WordView.Show(null);
            WordView.Marks = null;
            ResultView.Show(null);
            ViewProblem.Text = "No se pudo preparar la página " + (page + 1) + ": " + ex.Message;
            ViewProblem.IsVisible = true;
            PageInfo.Text = "";
        }
        finally { if (ReferenceEquals(_view, source)) Busy.IsVisible = false; }
    }

    static string Describe(OcrProcess process, int page, PagePreview preview)
    {
        var about = process.Project.Pages[page];
        var settings = process.Project.SettingsOf(page);
        var parts = new List<string> { about.Joined == null ? $"Página {page + 1} de {process.Project.Pages.Count}" : $"Páginas {process.Project.NumberOf(page)} de {process.Project.Pages.Count}, unidas" };
        if (about.Half is { } half) parts.Add(half.Second ? "mitad derecha" : "mitad izquierda");
        if (about.Type is { } type) parts.Add(type switch { PageType.Blank => "en blanco", PageType.Text => "de texto", PageType.Mixed => "mixta, con texto e imágenes", _ => "de imagen" });
        if (settings.Skip == true) parts.Add("fuera del PDF nuevo");
        if (about.Problem != null) parts.Add("no se pudo leer: " + about.Problem);
        else if (settings.Recognise == false) parts.Add("sin reconocer el texto");
        else if (about.Reading is { } reading && !process.NeedsReading(page))
            parts.Add(about.HasItsText ? "ya tiene su propio texto, que se conserva" : reading.WordCount == 0 ? "sin texto" : reading.FromBefore ? "con el texto que ya tenía" : "texto en " + reading.LanguageName);
        if (preview?.Layers == true && preview.Angle != 0) parts.Add((settings.Angle == null ? "enderezada " : "inclinada a mano ") + Ocr.App.FrameEditor.Say(preview.Angle));
        if (settings.Crop != null && preview?.Layers == true) parts.Add("recortada a mano");
        if (preview?.Layers == true)
            parts.Add(PageChoice.Compressed(preview.Saved, process.Project.IsPdf && settings.Layers == null));
        else if (preview != null)
            parts.Add(preview.WhyNotLayers != null ? "se queda la original porque " + preview.WhyNotLayers : "se queda la original");
        return string.Join(" · ", parts);
    }
}
