using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Scrinium.Core;

namespace Anaquel.Mac;

/// <summary>«Trabajos»: the queue of slow work (OCR, summaries, translations…), to see how it goes and to take something out of it.</summary>
internal sealed class JobsWindow : Window
{
    private static JobsWindow? _open;

    private sealed record Row(Control View, TextBlock Detail, ProgressBar Progress, Button Cancel);

    private readonly JobService _jobs;
    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly Dictionary<string, Row> _rows = new(StringComparer.Ordinal);
    private readonly TextBlock _empty = new() { Text = "No hay trabajos. El OCR y lo que pidas en «En segundo plano» aparece aquí y se hace de uno en uno.", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.7 };
    private readonly Button _forget = new() { Content = "Quitar los terminados" };
    private int _refreshQueued;

    public static void ShowSingle(Window owner, JobService jobs)
    {
        if (_open is { IsVisible: true }) { _open.Activate(); return; }
        var window = new JobsWindow(jobs);
        _open = window;
        window.Closed += (_, _) => { if (ReferenceEquals(_open, window)) _open = null; };
        window.Show(owner);
    }

    private JobsWindow(JobService jobs)
    {
        _jobs = jobs;
        Title = "Trabajos";
        Width = 620;
        Height = 440;
        MinWidth = 420;
        MinHeight = 240;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _forget.Click += (_, _) => _jobs.ForgetFinished();
        MacIcons.WithIcon(_forget, "PlaylistRemove");
        var bar = MacIcons.Bar(_forget);
        DockPanel.SetDock(bar, Dock.Top);
        var body = new StackPanel { Margin = new Avalonia.Thickness(14, 10), Children = { _empty, _list } };
        Content = new DockPanel { LastChildFill = true, Children = { bar, new ScrollViewer { Content = body } } };
        _jobs.Changed += QueueRefresh;
        Closed += (_, _) => _jobs.Changed -= QueueRefresh;
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) Close(); };
        Refresh();
    }

    // Raised with the queue locked and from any thread, and several times a second while a page is read
    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 0) Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Background);
    }

    private void Refresh()
    {
        Interlocked.Exchange(ref _refreshQueued, 0);
        var jobs = _jobs.InTurn();
        // The rows are kept and only their text changes: a row made again under the pointer would lose the click on «Cancelar»
        foreach (var job in jobs)
        {
            if (!_rows.TryGetValue(job.Id, out var row)) _rows[job.Id] = row = CreateRow(job);
            row.Detail.Text = job.Describe();
            row.Progress.IsVisible = job.State == JobStates.Running;
            row.Progress.IsIndeterminate = job.Percent < 0;
            row.Progress.Value = Math.Max(0, job.Percent);
            row.Cancel.IsVisible = !job.Finish;
        }
        foreach (var gone in _rows.Keys.Except(jobs.Select(job => job.Id)).ToList()) _rows.Remove(gone);
        var wanted = jobs.Select(job => _rows[job.Id].View).ToList();
        if (!_list.Children.SequenceEqual(wanted))
        {
            _list.Children.Clear();
            _list.Children.AddRange(wanted);
        }
        _empty.IsVisible = jobs.Count == 0;
        _forget.IsEnabled = jobs.Any(job => job.Finish);
    }

    private Row CreateRow(JobInfo job)
    {
        var cancel = new Button { Content = "Cancelar", VerticalAlignment = VerticalAlignment.Center, Margin = new Avalonia.Thickness(10, 0, 0, 0) };
        cancel.Click += (_, _) => { cancel.IsEnabled = false; _jobs.Cancel(job.Id); };
        var detail = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.75 };
        var progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4, MinHeight = 4 };
        var text = new StackPanel
        {
            Spacing = 3,
            Children = { new TextBlock { Text = job.Title, TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontWeight = Avalonia.Media.FontWeight.SemiBold }, detail, progress },
        };
        DockPanel.SetDock(cancel, Dock.Right);
        return new Row(new DockPanel { LastChildFill = true, Children = { cancel, text } }, detail, progress, cancel);
    }
}
