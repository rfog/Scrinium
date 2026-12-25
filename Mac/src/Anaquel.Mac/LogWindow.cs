using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Anaquel.Mac;

internal sealed class LogWindow : Window
{
    private static LogWindow? _open;
    private readonly ComboBox _files = new() { MinWidth = 220 };
    private readonly CheckBox _follow = new() { Content = "Seguir en directo", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _problemsOnly = new() { Content = "Solo avisos y errores", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _text = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = Avalonia.Media.TextWrapping.NoWrap,
        FontFamily = "Menlo, monospace",
        FontSize = 12,
        MinHeight = 220,
    };
    private readonly TextBlock _path = new() { Opacity = 0.65, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? _selectedPath;

    public static void ShowSingle(Window owner)
    {
        if (_open is { IsVisible: true }) { _open.Activate(); return; }
        var window = new LogWindow();
        _open = window;
        window.Closed += (_, _) => { if (ReferenceEquals(_open, window)) _open = null; };
        window.Show(owner);
    }

    private LogWindow()
    {
        Title = "Registro de Scrinium";
        Width = 1000;
        Height = 650;
        MinWidth = 620;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var tools = new List<Control> { _files };
        var refresh = new Button { Content = "Actualizar" };
        refresh.Click += (_, _) => RefreshFiles();
        tools.Add(MacIcons.Iconize(refresh, "Refresh"));
        tools.Add(MacIcons.Separator());
        tools.Add(_follow);
        tools.Add(_problemsOnly);
        tools.Add(MacIcons.Separator());
        var copy = new Button { Content = "Copiar" };
        copy.Click += async (_, _) =>
        {
            try { if (Clipboard is not null) await Clipboard.SetTextAsync(_text.Text ?? string.Empty); }
            catch { }
        };
        ToolTip.SetTip(copy, "Copiar el registro que se ve");
        tools.Add(MacIcons.Iconize(copy, "ContentCopy"));
        var openFolder = new Button { Content = "Abrir carpeta" };
        openFolder.Click += (_, _) => OpenLogFolder();
        tools.Add(MacIcons.Iconize(openFolder, "FolderOpenOutline"));
        var toolbar = MacIcons.Bar(tools.ToArray());

        var body = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Avalonia.Thickness(12, 8, 12, 12), RowSpacing = 8 };
        var scroll = new ScrollViewer
        {
            Content = _text,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        body.Children.Add(scroll);
        Grid.SetRow(_path, 1);
        body.Children.Add(_path);
        Content = new DockPanel { LastChildFill = true, Children = { toolbar, body } };
        DockPanel.SetDock(toolbar, Dock.Top);

        _files.SelectionChanged += (_, _) =>
        {
            _selectedPath = (_files.SelectedItem as ComboBoxItem)?.Tag as string;
            RefreshText(follow: true);
        };
        _problemsOnly.IsCheckedChanged += (_, _) => RefreshText(follow: true);
        _timer.Tick += (_, _) => { if (_follow.IsChecked == true) RefreshText(follow: true); };
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) Close(); };
        RefreshFiles();
    }

    private void RefreshFiles()
    {
        var previous = _selectedPath;
        var files = MacAppLog.Files();
        _files.Items.Clear();
        foreach (var file in files)
            _files.Items.Add(new ComboBoxItem { Content = Path.GetFileName(file), Tag = file });
        _selectedPath = files.FirstOrDefault(path => string.Equals(path, previous, StringComparison.Ordinal))
            ?? files.FirstOrDefault(path => string.Equals(path, MacAppLog.TodayFile, StringComparison.Ordinal))
            ?? files.FirstOrDefault();
        _files.SelectedItem = _files.Items.Cast<ComboBoxItem>().FirstOrDefault(item =>
            string.Equals(item.Tag as string, _selectedPath, StringComparison.Ordinal));
        RefreshText(follow: true);
    }

    private void RefreshText(bool follow)
    {
        var oldLength = _text.Text?.Length ?? 0;
        var content = _selectedPath is null ? string.Empty : MacAppLog.Tail(_selectedPath);
        if (_problemsOnly.IsChecked == true)
            content = string.Join(Environment.NewLine, content.Split('\n')
                .Where(line => line.Contains("[WRN]", StringComparison.Ordinal) || line.Contains("[ERR]", StringComparison.Ordinal)));
        if (!string.Equals(_text.Text, content, StringComparison.Ordinal))
        {
            _text.Text = content;
            if (follow && (_follow.IsChecked == true || oldLength == 0)) _text.CaretIndex = content.Length;
        }
        _path.Text = _selectedPath ?? "No hay registros todavía. Se guardan en el perfil activo y se rotan tras 30 días.";
    }

    private static void OpenLogFolder()
    {
        try
        {
            var folder = MacAppLog.Folder;
            if (folder.Length == 0) return;
            Directory.CreateDirectory(folder);
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(folder);
            Process.Start(start);
        }
        catch { }
    }
}
