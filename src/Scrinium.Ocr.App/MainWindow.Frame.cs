using Scrinium.Core;
using Scrinium.Ocr;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr.App;

/// <summary>Straightening and cutting the page on view by hand.</summary>
internal sealed partial class MainWindow
{
    /// <summary>The page being framed; -1 = none.</summary>
    int _framed = -1;
    int _frameTurns;
    double _foundAngle;

    /// <summary>What it had when it was opened: only what is changed is chosen by hand.</summary>
    double _angleBefore;
    PageBox _boxBefore;

    void InitializeFrame()
    {
        FrameButton.Click += (_, _) => OpenFrame();
        FrameCancelButton.Click += (_, _) => LeaveFrame();
        FrameApplyButton.Click += (_, _) => ApplyFrame(new[] { _framed });
        FrameAllButton.Click += (_, _) => ApplyFrame(Chosen());
        FrameAutoButton.Click += (_, _) =>
        {
            var page = _framed;
            LeaveFrame(refresh: false);
            _process.Project.Change(new[] { page }, own => (own.Angle, own.Crop) = (null, null));
            Changed();
        };
        AngleSlider.ValueChanged += (_, _) => ShowAngle();
        AngleLessButton.Click += (_, _) => AngleSlider.Value = Math.Round(AngleSlider.Value - 0.1, 2);
        AngleMoreButton.Click += (_, _) => AngleSlider.Value = Math.Round(AngleSlider.Value + 0.1, 2);
        AngleFoundButton.Click += (_, _) => AngleSlider.Value = _foundAngle;
    }

    void ShowAngle()
    {
        FrameEditor.Angle = AngleSlider.Value;
        AngleText.Text = Ocr.App.FrameEditor.Say(AngleSlider.Value);
    }

    /// <summary>It can only be done to a page that is rebuilt.</summary>
    bool CanFrame(int page) => _process?.Project is { } project && project.Pages[page].WhyNotLayers == null && project.SettingsOf(page) is { } s && s.Layers != false && s.Skip != true;

    async void OpenFrame()
    {
        if (_process is not { } process || _work != null || !CanFrame(_current)) return;
        StopView();
        var source = _view = new CancellationTokenSource();
        var page = _current;
        BusyText.Text = "Preparando la página " + (page + 1) + "…";
        Busy.IsVisible = true;
        try
        {
            var upright = await Task.Run(() => process.UprightAsync(page, ViewWidth, source.Token), source.Token);
            source.Token.ThrowIfCancellationRequested();
            (_framed, _frameTurns, _foundAngle, _boxBefore) = (page, upright.Turns, upright.Found, upright.Kept);
            FrameEditor.Show(PageItem.ToBitmap(upright.Picture));
            FrameEditor.Box = upright.Kept;
            AngleSlider.Value = upright.Angle;
            _angleBefore = AngleSlider.Value;
            ShowAngle();
            AngleFoundButton.IsEnabled = _foundAngle != 0;
            var chosen = Chosen().Count(CanFrame);
            FrameAllButton.IsVisible = chosen > 1;
            FrameAllButton.Content = $"Recortar igual las {chosen} elegidas";
            var own = process.Project.Pages[page].Own;
            FrameAutoButton.IsEnabled = own.Angle != null || own.Crop != null;
            (FrameBar.IsVisible, CutBar.IsVisible) = (true, false);
            FramePanel.IsVisible = true;
            FrameEditor.Focus();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            OcrLog.Current.Error("Recorte de la página " + (page + 1), ex);
            Say("No se pudo preparar la página " + (page + 1) + ": " + ex.Message);
        }
        finally { if (ReferenceEquals(_view, source)) Busy.IsVisible = false; }
    }

    void LeaveFrame(bool refresh = true)
    {
        if (_framed < 0) return;
        _framed = -1;
        FramePanel.IsVisible = false;
        FrameEditor.Show(null);
        FrameEditor.Cut = null;
        if (refresh) RefreshView();
    }

    /// <summary>The cut can be that of several pages; the angle is of each one.</summary>
    void ApplyFrame(IReadOnlyList<int> pages)
    {
        var project = _process.Project;
        double angle = Math.Round(AngleSlider.Value, 2);
        if (Math.Abs(angle - _angleBefore) > 0.005) project.Pages[_framed].Own.Angle = angle;
        if (pages.Count > 1 || FrameEditor.Box != _boxBefore)
        {
            var crop = new PageCrop(FrameEditor.Box, _frameTurns);
            // Each page with its own turn: those scanned lying to the other side are cut as they are seen
            foreach (var page in pages.Where(CanFrame)) project.Pages[page].Own.Crop = page == _framed ? crop : crop with { Turns = project.TurnsOf(page) };
        }
        LeaveFrame(refresh: false);
        Changed();
    }
}
