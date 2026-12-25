using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scrinium.Core;

namespace Anaquel
{
    /// <summary>«Trabajos»: the queue of slow work (OCR, summaries, translations…), to see how it goes and to take something out of it.</summary>
    internal sealed class JobsWindow : Window
    {
        static JobsWindow _open;

        sealed class Row { public UIElement View; public TextBlock Detail; public ProgressBar Progress; public Button Cancel; }

        readonly JobService _jobs;
        readonly StackPanel _list = new StackPanel();
        readonly Dictionary<string, Row> _rows = new Dictionary<string, Row>(StringComparer.Ordinal);
        readonly TextBlock _empty = new TextBlock { Text = "No hay trabajos. El OCR y lo que pidas en «En segundo plano» aparece aquí y se hace de uno en uno.", TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
        readonly Button _forget = new Button { Content = "Quitar los terminados", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
        int _refreshQueued;

        public static void ShowSingle(Window owner, JobService jobs)
        {
            if (_open != null) { _open.Activate(); return; }
            _open = new JobsWindow(jobs) { Owner = owner };
            _open.Closed += (_, __) => _open = null;
            _open.Show();
        }

        JobsWindow(JobService jobs)
        {
            _jobs = jobs;
            Title = "Trabajos";
            Width = 620; Height = 440; MinWidth = 420; MinHeight = 240;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            _forget.Click += (_, __) => _jobs.ForgetFinished();
            var body = new StackPanel();
            body.Children.Add(_empty);
            body.Children.Add(_list);
            var layout = new DockPanel { Margin = new Thickness(14, 10, 14, 10) };
            DockPanel.SetDock(_forget, Dock.Top);
            layout.Children.Add(_forget);
            layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = layout;
            _jobs.Changed += QueueRefresh;
            Closed += (_, __) => _jobs.Changed -= QueueRefresh;
            PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
            Refresh();
        }

        // Raised with the queue locked and from any thread, and several times a second while a page is read
        void QueueRefresh()
        {
            if (Interlocked.Exchange(ref _refreshQueued, 1) == 0) Dispatcher.BeginInvoke(new Action(Refresh), DispatcherPriority.Background);
        }

        void Refresh()
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            var jobs = _jobs.InTurn();
            // The rows are kept and only their text changes: a row made again under the pointer would lose the click on «Cancelar»
            foreach (var job in jobs)
            {
                if (!_rows.TryGetValue(job.Id, out var row)) _rows[job.Id] = row = CreateRow(job);
                row.Detail.Text = job.Describe();
                row.Progress.Visibility = job.State == JobStates.Running ? Visibility.Visible : Visibility.Collapsed;
                row.Progress.IsIndeterminate = job.Percent < 0 && job.State == JobStates.Running;
                row.Progress.Value = Math.Max(0, job.Percent);
                row.Cancel.Visibility = job.Finish ? Visibility.Collapsed : Visibility.Visible;
            }
            foreach (var gone in _rows.Keys.Except(jobs.Select(job => job.Id)).ToList()) _rows.Remove(gone);
            var wanted = jobs.Select(job => _rows[job.Id].View).ToList();
            if (!_list.Children.Cast<UIElement>().SequenceEqual(wanted))
            {
                _list.Children.Clear();
                foreach (var view in wanted) _list.Children.Add(view);
            }
            _empty.Visibility = jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _forget.IsEnabled = jobs.Any(job => job.Finish);
        }

        Row CreateRow(JobInfo job)
        {
            var cancel = new Button { Content = "Cancelar", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            cancel.Click += (_, __) => { cancel.IsEnabled = false; _jobs.Cancel(job.Id); };
            var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 2, 0, 3) };
            var progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4 };
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = job.Title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
            text.Children.Add(detail);
            text.Children.Add(progress);
            var view = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(cancel, Dock.Right);
            view.Children.Add(cancel);
            view.Children.Add(text);
            return new Row { View = view, Detail = detail, Progress = progress, Cancel = cancel };
        }
    }
}
