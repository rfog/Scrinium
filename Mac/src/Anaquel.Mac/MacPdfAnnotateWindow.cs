using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Anaquel.Mac;

/// <summary>
/// «Anotar PDF» (Anaquel for Windows, PdfAnnotateWindow): the PDF in pdf.js with its editors and Anaquel's underline and strike-out, one window per PDF.
/// Closing with changes not saved asks first; saving writes into the PDF itself.
/// </summary>
internal sealed class MacPdfAnnotateWindow : Window
{
    private static readonly Dictionary<string, MacPdfAnnotateWindow> Open = new(StringComparer.Ordinal);
    private readonly MacPdfJsView _viewer;
    private bool _closingConfirmed;

    public static bool IsOpen(string path) => Open.Keys.Contains(Path.GetFullPath(path), PathSemantics.Comparer);

    /// <summary>Opens the PDF, or brings forward the window that already has it (at the page asked for, if any).</summary>
    public static MacPdfAnnotateWindow Show(Window owner, string path, MacPdfAnnotationSettings settings, int page, string? search,
        Action<string> saved, Action<string, int, int>? closedAtPage)
    {
        var key = Path.GetFullPath(path);
        if (Open.TryGetValue(key, out var existing))
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            if (page > 1) _ = existing._viewer.GoToPageAsync(page);
            return existing;
        }
        var window = new MacPdfAnnotateWindow(path, settings, page, search, saved, closedAtPage);
        Open[key] = window;
        window.Closed += (_, _) => Open.Remove(key);
        window.Show(owner);
        return window;
    }

    private MacPdfAnnotateWindow(string path, MacPdfAnnotationSettings settings, int page, string? search,
        Action<string> saved, Action<string, int, int>? closedAtPage)
    {
        Title = "Anotar — " + Path.GetFileName(path);
        Width = 1100;
        Height = 860;
        MinWidth = 640;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _viewer = new MacPdfJsView(annotate: true, () => settings);
        _viewer.Saved += saved;
        Content = _viewer;
        _viewer.Load(path, page, search);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.W && e.KeyModifiers == KeyModifiers.Meta) { Close(); e.Handled = true; }
        };
        Closing += async (_, e) =>
        {
            if (_closingConfirmed) return;
            e.Cancel = true;
            if (!await ResolveUnsavedChangesAsync()) return;
            var position = await _viewer.GetPageAsync();
            if (position.Page > 0) closedAtPage?.Invoke(path, position.Page, position.Total);
            _viewer.Clear();
            _closingConfirmed = true;
            Close();
        };
    }

    /// <summary>False only when the person chose to keep editing, or the save failed.</summary>
    private async Task<bool> ResolveUnsavedChangesAsync()
    {
        if (!await _viewer.HasUnsavedChangesAsync()) return true;
        var answer = await new UnsavedChangesDialog(Path.GetFileName(_viewer.CurrentPath ?? "")).ShowDialog<string?>(this);
        if (answer is null or "cancel") return false;
        if (answer == "discard") return true;
        if (await _viewer.SaveAsync(reloadAfterSave: false)) return true;
        await new UnsavedChangesDialog(null).ShowDialog<string?>(this);
        return false;
    }

    /// <summary>Guardar / No guardar / Cancelar, in the order of macOS; with no name, the notice that the save failed.</summary>
    private sealed class UnsavedChangesDialog : Window
    {
        public UnsavedChangesDialog(string? name)
        {
            Title = "Scrinium";
            Width = 440;
            SizeToContent = SizeToContent.Height;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var panel = new StackPanel { Spacing = 14, Margin = new Avalonia.Thickness(20) };
            panel.Children.Add(new TextBlock
            {
                Text = name is null
                    ? "No se pudo guardar el PDF. Los cambios siguen sin guardar."
                    : $"«{name}» tiene anotaciones sin guardar. ¿Guardarlas en el PDF?",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            });
            var buttons = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            DockPanel.SetDock(right, Dock.Right);
            buttons.Children.Add(right);
            if (name is null)
            {
                var ok = new Button { Content = "Aceptar", IsDefault = true };
                ok.Click += (_, _) => Close("cancel");
                right.Children.Add(ok);
            }
            else
            {
                var discard = new Button { Content = "No guardar", HorizontalAlignment = HorizontalAlignment.Left };
                var cancel = new Button { Content = "Cancelar" };
                var save = new Button { Content = "Guardar" };
                discard.Click += (_, _) => Close("discard");
                cancel.Click += (_, _) => Close("cancel");
                save.Click += (_, _) => Close("save");
                MacDialogLayout.MarkButtons(cancel, save);
                buttons.Children.Add(discard);
                right.Children.Add(cancel);
                right.Children.Add(save);
            }
            panel.Children.Add(buttons);
            Content = panel;
        }
    }
}
