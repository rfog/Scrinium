using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scrinium.Core;

namespace Anaquel
{
    /// <summary>
    /// Botón «Carpetas emparejadas» de la barra lateral: the pairs of folders of this computer that FolderSyncService keeps with the same files. Every change
    /// is saved at once (machine.json), as the list is what the service watches. Same window as the Mac's FolderPairsWindow.
    /// </summary>
    internal sealed class FolderPairsWindow : Window
    {
        readonly FolderSyncService _service;
        readonly Action<List<FolderPair>, int, int> _save;
        readonly Action<FolderSyncResult> _afterManual;
        readonly List<FolderPair> _pairs;
        readonly ListBox _list = new ListBox { Margin = new Thickness(16, 0, 16, 0) };
        readonly TextBox _minutes = new TextBox { Width = 70, VerticalContentAlignment = VerticalAlignment.Center };
        readonly TextBox _maxDeletes = new TextBox { Width = 70, VerticalContentAlignment = VerticalAlignment.Center };
        readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        readonly Button _edit = new Button { Content = "Editar…", Margin = new Thickness(0, 0, 8, 0) };
        readonly Button _remove = new Button { Content = "Quitar", Margin = new Thickness(0, 0, 20, 0) };
        readonly Button _preview = new Button { Content = "Ver qué haría", Margin = new Thickness(0, 0, 8, 0) };
        readonly Button _run = new Button { Content = "Sincronizar ahora" };
        bool _busy;

        public FolderPairsWindow(IEnumerable<FolderPair> pairs, int minutes, int maxDeletes, FolderSyncService service, Action<List<FolderPair>, int, int> save, Action<FolderSyncResult> afterManual)
        {
            _service = service;
            _save = save;
            _afterManual = afterManual;
            _pairs = pairs.Select(p => p.Clone()).ToList();
            Title = "Carpetas emparejadas";
            Width = 800;
            Height = 580;
            MinWidth = 600;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var top = new StackPanel { Margin = new Thickness(16, 14, 16, 10) };
            top.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.85,
                Text = "Dos carpetas de este equipo con los mismos ficheros: lo que cambia en una pasa a la otra unos segundos después, mientras Scrinium esté abierto. "
                    + "Pueden ser bases, carpetas dentro de ellas o carpetas externas. Lo borrado va a la Papelera; si un fichero cambió en las dos, se conservan las dos versiones.",
            });
            var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            var add = new Button { Content = "Añadir…", Margin = new Thickness(0, 0, 8, 0) };
            add.Click += (_, __) => Add();
            _edit.Click += (_, __) => Edit();
            _remove.Click += (_, __) => Remove();
            _preview.Click += async (_, __) => await RunAsync(true);
            _run.Click += async (_, __) => await RunAsync(false);
            foreach (var b in new[] { add, _edit, _remove, _preview, _run }) buttons.Children.Add(b);
            top.Children.Add(buttons);
            var minutesRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            minutesRow.Children.Add(new TextBlock { Text = "Revisar además cada (minutos, 0 = solo al cambiar algo): ", VerticalAlignment = VerticalAlignment.Center });
            minutesRow.Children.Add(_minutes);
            top.Children.Add(minutesRow);
            _minutes.Text = minutes.ToString();
            _minutes.LostFocus += (_, __) => Persist();
            var deletesRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            deletesRow.Children.Add(new TextBlock { Text = "Pedir sincronizar a mano si una pasada borraría más de (ficheros): ", VerticalAlignment = VerticalAlignment.Center });
            deletesRow.Children.Add(_maxDeletes);
            deletesRow.Children.Add(new TextBlock { Text = "  Solo en este equipo; también si se borraría más de la mitad.", Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center });
            top.Children.Add(deletesRow);
            _maxDeletes.Text = maxDeletes.ToString();
            _maxDeletes.LostFocus += (_, __) => Persist();

            var close = new Button { Content = "Cerrar", IsCancel = true };
            close.Click += (_, __) => Close();
            var footer = new DockPanel { Margin = new Thickness(16, 10, 16, 14) };
            DockPanel.SetDock(close, Dock.Right);
            footer.Children.Add(close);
            footer.Children.Add(_status);

            var root = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(footer);
            root.Children.Add(_list);
            Content = root;

            _list.SelectionChanged += (_, __) => UpdateButtons();
            _list.MouseDoubleClick += (_, __) => Edit();
            _service.Completed += OnCompleted;
            Closed += (_, __) => { _service.Completed -= OnCompleted; Persist(); };
            Fill();
        }

        void OnCompleted(FolderSyncResult result) => Dispatcher.BeginInvoke(new Action(() => Fill(result.Pair.Id)));

        FolderPair Selected => (_list.SelectedItem as ListBoxItem)?.Tag as FolderPair;

        void Fill(string keepId = null)
        {
            keepId = keepId ?? Selected?.Id;
            _list.Items.Clear();
            ListBoxItem keep = null;
            foreach (var pair in _pairs)
            {
                var panel = new StackPanel { Margin = new Thickness(2, 4, 2, 4) };
                panel.Children.Add(new TextBlock { Text = pair.Title + (pair.Enabled ? "" : "  (en pausa)"), FontWeight = FontWeights.SemiBold });
                panel.Children.Add(new TextBlock { Text = "A: " + pair.Left, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis });
                panel.Children.Add(new TextBlock { Text = (pair.OneWay ? "B (copia de A): " : "B: ") + pair.Right, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis });
                panel.Children.Add(new TextBlock { Text = StatusOf(pair), Opacity = 0.65, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
                var item = new ListBoxItem { Content = panel, Tag = pair };
                _list.Items.Add(item);
                if (pair.Id == keepId) keep = item;
            }
            _list.SelectedItem = keep ?? (_list.Items.Count > 0 ? _list.Items[0] : null);
            if (_pairs.Count == 0) _status.Text = "No hay ninguna pareja. Pulsa «Añadir…».";
            UpdateButtons();
        }

        string StatusOf(FolderPair pair)
        {
            if (_service.IsRunning(pair.Id)) return "Sincronizando…";
            var last = _service.LastResult(pair.Id);
            if (last != null) return "Última pasada: " + last.When.ToString("HH:mm") + " · " + last.Summary;
            var when = FolderSync.LastSync(Config.Dir, pair);
            return when == null ? "Aún no se ha sincronizado." : "Última sincronización: " + when.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
        }

        void UpdateButtons()
        {
            var has = Selected != null && !_busy;
            _edit.IsEnabled = _remove.IsEnabled = _preview.IsEnabled = _run.IsEnabled = has;
        }

        int Minutes => int.TryParse(_minutes.Text, out var value) ? Math.Max(0, Math.Min(value, 24 * 60)) : 15;

        int MaxDeletes => int.TryParse(_maxDeletes.Text, out var value) ? FolderSyncOptions.ClampMaxDeletes(value) : FolderSyncOptions.DefaultMaxDeletes;

        void Persist() => _save(_pairs.Select(p => p.Clone()).ToList(), Minutes, MaxDeletes);

        void Add()
        {
            var pair = FolderPairDialog.Ask(this, new FolderPair(), _pairs, true);
            if (pair == null) return;
            _pairs.Add(pair);
            Persist();
            Fill(pair.Id);
            _status.Text = "Pareja añadida. La primera sincronización junta las dos carpetas sin borrar nada; pulsa «Ver qué haría» para verlo antes, o espera unos segundos.";
        }

        void Edit()
        {
            var selected = Selected;
            if (selected == null || _busy) return;
            var edited = FolderPairDialog.Ask(this, selected.Clone(), _pairs, false);
            if (edited == null) return;
            var index = _pairs.FindIndex(p => p.Id == edited.Id);
            if (index < 0) return;
            _pairs[index] = edited;
            Persist();
            Fill(edited.Id);
            _status.Text = "Guardado.";
        }

        void Remove()
        {
            var selected = Selected;
            if (selected == null || _busy) return;
            _pairs.RemoveAll(p => p.Id == selected.Id);
            FolderSync.ForgetState(Config.Dir, selected);
            Persist();
            Fill();
            _status.Text = "Pareja quitada. Las carpetas y sus ficheros siguen como estaban.";
        }

        async Task RunAsync(bool dryRun)
        {
            var pair = Selected;
            if (pair == null || _busy) return;
            var problem = FolderSync.Problem(pair, _pairs, Config.Dir);
            if (problem != null) { _status.Text = problem; return; }
            _busy = true;
            UpdateButtons();
            _status.Text = dryRun ? "Calculando…" : "Sincronizando «" + pair.Title + "»…";
            try
            {
                var result = await _service.RunAsync(pair, manual: true, dryRun: dryRun);
                if (!dryRun && result.Aborted && result.NeedsDeleteConfirmation)
                {
                    var preview = await _service.RunAsync(pair, manual: true, allowManyDeletes: true, dryRun: true);
                    var deletions = preview.Changes.Where(c => c.StartsWith("Papelera", StringComparison.Ordinal)).ToList();
                    var text = result.AbortReason + "\n\n" + string.Join("\n", deletions.Take(30)) + (deletions.Count > 30 ? "\n… y " + (deletions.Count - 30) + " más" : "")
                        + "\n\n¿Enviar estos " + deletions.Count + " a la Papelera?";
                    if (MessageBox.Show(this, text, "Carpetas emparejadas", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK)
                        result = await _service.RunAsync(pair, manual: true, allowManyDeletes: true);
                }
                if (dryRun)
                {
                    var lines = result.Aborted ? new List<string> { result.AbortReason } : result.Changes;
                    MessageBox.Show(this, lines.Count == 0 ? "Nada: las dos carpetas están al día." : string.Join("\n", lines.Take(60)) + (lines.Count > 60 ? "\n… y " + (lines.Count - 60) + " más" : ""),
                        "Lo que haría «" + pair.Title + "»", MessageBoxButton.OK, MessageBoxImage.Information);
                    _status.Text = "No se ha cambiado nada.";
                }
                else
                {
                    _status.Text = "«" + pair.Title + "»: " + result.Summary + (result.Problems.Count > 0 ? " — " + result.Problems[0] : "");
                    _afterManual(result);
                }
            }
            catch (Exception ex) { _status.Text = "No se pudo sincronizar: " + ex.Message; }
            finally
            {
                _busy = false;
                Fill(pair.Id);
            }
        }
    }

    /// <summary>Adding or changing one pair: its name, the two folders and the direction.</summary>
    internal sealed class FolderPairDialog : Window
    {
        readonly TextBox _name = new TextBox();
        readonly TextBox _left = new TextBox();
        readonly TextBox _right = new TextBox();
        readonly ComboBox _mode = new ComboBox { ItemsSource = new[] { "En los dos sentidos", "Solo de A a B (B es una copia de A)" } };
        readonly CheckBox _enabled = new CheckBox { Content = "Activa (desmárcala para dejarla en pausa sin quitarla)", Margin = new Thickness(0, 8, 0, 0) };
        readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed, Margin = new Thickness(0, 8, 0, 0) };
        readonly FolderPair _pair;
        readonly IReadOnlyList<FolderPair> _others;
        FolderPair _result;

        public static FolderPair Ask(Window owner, FolderPair pair, IReadOnlyList<FolderPair> others, bool adding)
        {
            var dialog = new FolderPairDialog(pair, others, adding) { Owner = owner };
            return dialog.ShowDialog() == true ? dialog._result : null;
        }

        FolderPairDialog(FolderPair pair, IReadOnlyList<FolderPair> others, bool adding)
        {
            _pair = pair;
            _others = others;
            Title = adding ? "Nueva pareja de carpetas" : "Pareja de carpetas";
            Width = 640;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            _name.Text = pair.Name;
            _left.Text = pair.Left;
            _right.Text = pair.Right;
            _mode.SelectedIndex = pair.OneWay ? 1 : 0;
            _enabled.IsChecked = pair.Enabled;

            var page = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
            page.Children.Add(new TextBlock { Text = "Nombre (vacío: los nombres de las carpetas)" });
            page.Children.Add(_name);
            page.Children.Add(new TextBlock { Text = "Carpeta A", Margin = new Thickness(0, 10, 0, 0) });
            page.Children.Add(PathRow(_left));
            page.Children.Add(new TextBlock { Text = "Carpeta B", Margin = new Thickness(0, 10, 0, 0) });
            page.Children.Add(PathRow(_right));
            page.Children.Add(new TextBlock { Text = "Sentido", Margin = new Thickness(0, 10, 0, 0) });
            page.Children.Add(_mode);
            page.Children.Add(Note("En los dos sentidos, lo nuevo, lo cambiado y lo borrado en cualquiera de las dos pasa a la otra. «Solo de A a B» copia a B lo que cambia en A y quita de B lo que se borra en A; lo que solo está en B se queda allí y nunca pasa a A."));
            page.Children.Add(_enabled);
            page.Children.Add(Note("No se copian ocultos, temporales, enlaces, ficheros de sistema ni lo que esté solo en la nube. Lo borrado va a la Papelera, que en Windows solo existe en los discos fijos: en una unidad de red o extraíble, lo borrado en el otro lado no se borra aquí. Si en una pasada hubiera que borrar muchos ficheros, se para y te lo pregunta al sincronizar a mano."));
            page.Children.Add(_status);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var cancel = new Button { Content = "Cancelar", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
            var ok = new Button { Content = adding ? "Añadir" : "Guardar", IsDefault = true };
            ok.Click += (_, __) => Save();
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            page.Children.Add(buttons);
            Content = page;
            Loaded += (_, __) => _name.Focus();
        }

        static TextBlock Note(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 8, 0, 0) };

        Grid PathRow(TextBox box)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var pick = new Button { Content = "Elegir…", Margin = new Thickness(8, 0, 0, 0) };
            pick.Click += (_, __) =>
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Multiselect = false };
                if (Directory.Exists(box.Text)) dialog.InitialDirectory = box.Text;
                if (dialog.ShowDialog(this) == true) box.Text = dialog.FolderName;
            };
            Grid.SetColumn(pick, 1);
            grid.Children.Add(box);
            grid.Children.Add(pick);
            return grid;
        }

        void Save()
        {
            var candidate = _pair.Clone();
            candidate.Name = (_name.Text ?? "").Trim();
            candidate.Left = (_left.Text ?? "").Trim().Trim('"');
            candidate.Right = (_right.Text ?? "").Trim().Trim('"');
            candidate.OneWay = _mode.SelectedIndex == 1;
            candidate.Enabled = _enabled.IsChecked == true;
            var problem = FolderSync.Problem(candidate, _others, Config.Dir);
            if (problem != null) { _status.Text = problem; return; }
            candidate.Left = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate.Left));
            candidate.Right = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate.Right));
            _result = candidate;
            DialogResult = true;
        }
    }
}
