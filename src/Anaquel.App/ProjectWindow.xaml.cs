using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using Scrinium.Core.Projects;
using Scrinium.Search;

namespace Anaquel
{
    /// <summary>A topic as it is edited: its terms in one box, separated by commas.</summary>
    internal sealed class ProjectTopicRow
    {
        public readonly ProjectTopic Topic;
        readonly Action _changed;
        string _terms;

        public ProjectTopicRow(ProjectTopic topic, Action changed)
        {
            Topic = topic;
            _changed = changed;
            _terms = string.Join(", ", topic.Terms);
        }

        public string Title { get => Topic.Title; set { Topic.Title = value; _changed(); } }
        public bool Enabled { get => Topic.Enabled; set { Topic.Enabled = value; _changed(); } }

        public string Terms
        {
            get => _terms;
            set
            {
                _terms = value;
                Topic.Terms = ProjectTopics.CleanTerms(value.Split(',', ';', '\n'));
                _changed();
            }
        }
    }

    /// <summary>A line of the results: a topic with its documents, or a document.</summary>
    internal sealed class ProjectResultRow : INotifyPropertyChanged
    {
        string _label;
        public string Label { get => _label; set { _label = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label))); } }
        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>Which of the two groups that are not a topic.</summary>
        public string Group;

        /// <summary>The title of a topic, which its label has with the number of documents.</summary>
        public string Title;

        /// <summary>What it says without documents.</summary>
        public string Empty = "nada";
        public string Detail { get; set; } = "";
        public bool IsExpanded { get; set; }
        public ObservableCollection<ProjectResultRow> Children { get; } = new ObservableCollection<ProjectResultRow>();

        /// <summary>The document (null in a topic).</summary>
        public string FullPath;
        public ProjectHit Hit;

        /// <summary>How the project names a discarded document, which may not be on this computer.</summary>
        public string DiscardedName;

        /// <summary>A source of the project, in the group of what the user keeps.</summary>
        public ProjectSource Source;

        public bool IsDocument => Hit != null || DiscardedName != null || Source != null;
        public FontWeight Weight => IsDocument ? FontWeights.Normal : FontWeights.SemiBold;
        public Visibility DetailVisibility => Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public override string ToString() => Label;
    }

    /// <summary>
    /// «Documentalista» of a project: the topics the model sees in what the user is writing, which the user corrects, and the documents of the chosen
    /// bases about each one. What is chosen here is kept in the project's own file.
    /// </summary>
    internal sealed partial class ProjectWindow : Window
    {
        readonly Config _config;
        readonly SecretStore _secrets;
        readonly IndexService _index;
        readonly Func<string, bool> _settleEdits;
        readonly Action<string> _show;
        DateTime? _lastReport;
        readonly ObservableCollection<ProjectTopicRow> _topics = new ObservableCollection<ProjectTopicRow>();
        readonly ObservableCollection<ProjectResultRow> _results = new ObservableCollection<ProjectResultRow>();
        readonly List<CheckBox> _bases = new List<CheckBox>();
        readonly List<(CheckBox Heading, List<CheckBox> Bases)> _groups = new List<(CheckBox, List<CheckBox>)>();
        readonly DispatcherTimer _saveSoon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        readonly ProjectPlaces _places = new ProjectPlaces(MachineSettings.Current.Roots, Config.InboxPath);
        Project _project;
        CancellationTokenSource _cts;
        bool _loading, _cloudAccepted;
        const string Discarded = "Descartados", Kept = "Sirven";

        public string Folder => _project.Folder;

        /// <param name="settleEdits">Called with the folder before it is read: offers to save what is being edited in it; false = the user wants to stop.</param>
        /// <param name="show">Shows a document in the main window.</param>
        /// <param name="ask">Opens «Preguntar» with those files as the only place to look.</param>
        /// <param name="archive">Asks where to and moves the project there, closing this window.</param>
        public ProjectWindow(Config config, SecretStore secrets, IndexService index, Project project, Func<string, bool> settleEdits, Action<string> show, Action<List<string>> ask, Func<string, Task> archive)
        {
            InitializeComponent();
            _config = config;
            _secrets = secrets;
            _index = index;
            _settleEdits = settleEdits;
            _show = show;

            TopicsList.ItemsSource = _topics;
            ResultsTree.ItemsSource = _results;
            ShowProject(project);

            _saveSoon.Tick += (_, __) => SaveNow();
            InstructionsBox.TextChanged += (_, __) => { if (_loading) return; _project.Instructions = InstructionsBox.Text; Changed(); };
            SubjectBox.TextChanged += (_, __) => { if (_loading) return; _project.Subject = ProjectTopics.CleanTerms(SubjectBox.Text.Split(',', ';', '\n')); Changed(); };
            IdeasBox.TextChanged += (_, __) => { if (_loading) return; _project.Ideas = ProjectTopics.IdeasIn(IdeasBox.Text); Changed(); };
            MeaningBasesButton.Click += (_, __) =>
            {
                if (!MeaningBasesWindow.Open(this, _config, MachineSettings.Current.VerifyServer, () => _secrets.Get(VerifyServer.PasswordSecret)))
                    StatusText.Text = "Pon antes la dirección y la contraseña del servidor en Configuración › Servidor.";
            };
            MeaningBox.Click += (_, __) => { _project.Meaning = MeaningBox.IsChecked == true; Changed(); };
            AllBasesBox.Click += (_, __) => BasesChanged();
            AddTopicButton.Click += (_, __) =>
            {
                var topic = new ProjectTopic();
                _project.Topics.Add(topic);
                _topics.Add(new ProjectTopicRow(topic, Changed));
                TopicsChanged();
            };
            ProposeButton.Click += async (_, __) => await RunAsync(ProposeAsync);
            SearchButton.Click += async (_, __) => await RunAsync(SearchAsync);
            ReportButton.Click += async (_, __) => await RunAsync(ReportAsync);
            CancelButton.Click += (_, __) => _cts?.Cancel();
            AskButton.Click += (_, __) =>
            {
                var files = _project.Sources.Select(s => _places.Resolve(s.Path)).Where(p => p != null && File.Exists(p)).ToList();
                if (files.Count == 0) { StatusText.Text = _project.Sources.Count == 0 ? "Para preguntar, marca antes con «Sirve» algún documento." : "Ninguna de las fuentes está en este equipo."; return; }
                if (files.Count < _project.Sources.Count) StatusText.Text = "Sin contar con " + (_project.Sources.Count - files.Count) + " fuente(s) que no están en este equipo.";
                ask(files);
            };
            CloseProjectButton.Click += async (_, __) =>
            {
                if (_cts != null || !_settleEdits(_project.Folder)) return;
                if (_saveSoon.IsEnabled) SaveNow();
                await archive(_project.Folder);
            };
            ResultsTree.SelectedItemChanged += (_, __) => ShowSelected();
            ResultsTree.MouseDoubleClick += (_, e) => { if (Selected is { IsDocument: true }) { ShowInMain(); e.Handled = true; } };
            ResultsTree.KeyDown += (_, e) => { if (e.Key == Key.Enter && Selected is { IsDocument: true }) { ShowInMain(); e.Handled = true; } };
            // In the whole side of the results, so that they still work after pressing one of its buttons; there is nowhere to write in it
            ResultsPane.KeyDown += (_, e) =>
            {
                if (e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None || Selected is not { IsDocument: true } row) return;
                if (e.Key == Key.S && row.DiscardedName == null) { ToggleKept(); e.Handled = true; }
                else if ((e.Key == Key.D || e.Key == Key.Delete) && row.Hit != null) { ToggleDiscarded(); e.Handled = true; }
            };
            ShowButton.Click += (_, __) => ShowInMain();
            OpenButton.Click += (_, __) => OpenOutside();
            DiscardButton.Click += (_, __) => ToggleDiscarded();
            KeepButton.Click += (_, __) => ToggleKept();
            NoteButton.Click += (_, __) =>
            {
                var note = ProjectNote.PathIn(_project.Folder);
                if (File.Exists(note)) _show(note); else StatusText.Text = "Todavía no hay nota: marca con «Sirve» algún documento.";
            };

            // Another computer may have changed the project while this window was open
            Activated += (_, __) =>
            {
                if (_cts != null || _saveSoon.IsEnabled || !_project.ChangedOutside()) return;
                try { ShowProject(Project.Load(_project.Folder)); StatusText.Text = "El proyecto ha cambiado en otro equipo: se muestra como está ahora."; }
                catch (Exception ex) { App.Log("Proyecto.Recargar", ex); StatusText.Text = ex.Message; }
            };
            Closing += (_, __) => { _cts?.Cancel(); if (_saveSoon.IsEnabled) SaveNow(); };
        }

        // ---- the project ----

        void ShowProject(Project project)
        {
            _loading = true;
            _project = project;
            Title = project.Name + " · Documentalista";
            InstructionsBox.Text = project.Instructions;
            SubjectBox.Text = string.Join(", ", project.Subject);
            IdeasBox.Text = string.Join("\n", project.Ideas.Select(i => string.Join(", ", i)));
            MeaningBox.IsChecked = project.Meaning;
            _topics.Clear();
            foreach (var topic in project.Topics) _topics.Add(new ProjectTopicRow(topic, Changed));
            FillBases();
            _results.Clear();
            var last = ProjectResults.Load(project, _places);
            ShowWarnings(last?.Findings.Warnings ?? new List<string>());
            ShowFindings(last?.Findings ?? new ProjectFindings());
            _loading = false;
            TopicsChanged(save: false);
            ShowSelected();
            ShowLastReport();
            NewOnlyBox.IsChecked = _lastReport != null && last?.Saved.Since != null;
            StatusText.Text = last != null ? (last.Value.Saved.Since is { } since ? "Lo nuevo desde el " + since.ToLocalTime().ToString("dd/MM/yyyy") + ", buscado el " : "Lo que se encontró el ") + last.Value.Saved.At.ToLocalTime().ToString("dd/MM/yyyy 'a las' HH:mm") + ". Para ponerlo al día, «Buscar documentos»." : project.Topics.Count == 0 ? "Empieza por «Proponer temas»." : "Revisa los temas y pulsa «Buscar documentos».";
        }

        void ShowLastReport()
        {
            _lastReport = ProjectReport.Last(_project.Folder);
            NewOnlyBox.IsEnabled = _lastReport != null;
            NewOnlyBox.Content = "Solo lo nuevo desde el último informe" + (_lastReport is { } at ? " (" + at.ToString("dd/MM/yyyy HH:mm") + ")" : "");
        }

        void FillBases()
        {
            BasesPanel.Children.Clear();
            _bases.Clear();
            _groups.Clear();
            AllBasesBox.IsChecked = _project.Bases.Count == 0;
            var definitions = _index.Definitions(_config);
            CheckBox Add(IndexDefinition definition, double indent)
            {
                var ready = _index.MetadataFor(definition) != null;
                return AddBase(definition.Name + (ready ? "" : " (sin índice)"), _places.Name(definition.BaseRoot), definition.BaseRoot, _places.Contains(_project.Bases, definition.BaseRoot), indent);
            }
            // As in the tree: the Inbox, the groups with their bases, and the rest
            var rest = definitions.ToList();
            if (rest.Count > 0 && rest[0].PortableId == "{Inbox}") { Add(rest[0], 0); rest.RemoveAt(0); }
            foreach (var group in _config.BaseGroups)
            {
                var members = rest.Where(d => group.Bases.Any(b => FileOps.SamePath(b, d.BaseRoot))).ToList();
                if (members.Count == 0) continue;
                rest.RemoveAll(members.Contains);
                var heading = new CheckBox { Content = new TextBlock { Text = "Grupo «" + group.Name + "»" }, ToolTip = "Marca o desmarca todas las bases del grupo", Margin = new Thickness(0, 2, 0, 2) };
                BasesPanel.Children.Add(heading);
                var boxes = members.Select(d => Add(d, 22)).ToList();
                _groups.Add((heading, boxes));
                heading.Click += (_, __) =>
                {
                    var tick = boxes.Any(b => b.IsChecked != true);
                    foreach (var box in boxes) box.IsChecked = tick;
                    BasesChanged();
                };
            }
            foreach (var definition in rest) Add(definition, 0);
            // Chosen on another computer and not here: shown, so that it is not a surprise, and kept
            foreach (var name in _project.Bases.Where(b => _places.Resolve(b) is not { } local || !definitions.Any(d => FileOps.SamePath(d.BaseRoot, local))))
                AddBase(name + " (no está en este equipo)", name, name, true);
            UpdateBases();
        }

        CheckBox AddBase(string label, string name, string tip, bool chosen, double indent = 0)
        {
            var box = new CheckBox { Content = label, Tag = name, ToolTip = tip, IsChecked = chosen, Margin = new Thickness(indent, 2, 0, 2) };
            box.Click += (_, __) => BasesChanged();
            _bases.Add(box);
            BasesPanel.Children.Add(box);
            return box;
        }

        void BasesChanged()
        {
            _project.Bases = AllBasesBox.IsChecked == true ? new List<string>() : _bases.Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToList();
            UpdateBases();
            Changed();
        }

        void UpdateBases()
        {
            BasesPanel.IsEnabled = AllBasesBox.IsChecked != true;
            foreach (var (heading, boxes) in _groups)
            {
                var chosen = boxes.Count(b => b.IsChecked == true);
                heading.IsChecked = chosen == boxes.Count ? true : chosen == 0 ? false : (bool?)null;
            }
        }

        void TopicsChanged(bool save = true)
        {
            NoTopicsText.Visibility = _topics.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ProposeText.Text = _topics.Count == 0 ? "Proponer temas" : "Proponer más temas";
            if (save) Changed();
        }

        void OnRemoveTopic(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is ProjectTopicRow row)) return;
            _project.Topics.Remove(row.Topic);
            _topics.Remove(row);
            TopicsChanged();
        }

        void Changed()
        {
            if (_loading) return;
            _saveSoon.Stop();
            _saveSoon.Start();
        }

        void SaveNow()
        {
            _saveSoon.Stop();
            try
            {
                // Moved or deleted with the window open: writing would bring the folder back with only this file in it
                if (!Directory.Exists(_project.Folder)) { StatusText.Text = "La carpeta del proyecto ya no está en " + _project.Folder + ": cierra esta ventana y ábrela desde su sitio nuevo."; return; }
                _project.Save();
            }
            catch (Exception ex) { App.Log("Proyecto.Guardar", ex); StatusText.Text = "No se pudo guardar el proyecto: " + ex.Message; }
        }

        // ---- the work ----

        async Task RunAsync(Func<CancellationToken, Task> work)
        {
            if (_cts != null) return;
            if (_saveSoon.IsEnabled) SaveNow();
            _cts = new CancellationTokenSource();
            ProposeButton.IsEnabled = SearchButton.IsEnabled = ReportButton.IsEnabled = AddTopicButton.IsEnabled = DiscardButton.IsEnabled = KeepButton.IsEnabled = SubjectBox.IsEnabled = TopicsList.IsEnabled = AskButton.IsEnabled = CloseProjectButton.IsEnabled = false;
            Busy.Visibility = CancelButton.Visibility = Visibility.Visible;
            try { await work(_cts.Token); }
            catch (OperationCanceledException) { StatusText.Text = "Parado."; }
            catch (Exception ex) { App.Log("Documentalista", ex); StatusText.Text = ex.Message; }
            finally
            {
                _cts.Dispose();
                _cts = null;
                ProposeButton.IsEnabled = SearchButton.IsEnabled = ReportButton.IsEnabled = AddTopicButton.IsEnabled = SubjectBox.IsEnabled = TopicsList.IsEnabled = AskButton.IsEnabled = CloseProjectButton.IsEnabled = true;
                Busy.Visibility = CancelButton.Visibility = Visibility.Collapsed;
                ShowSelected();
            }
        }

        void Progress(string message) => Dispatcher.BeginInvoke(new Action(() => { if (_cts != null) StatusText.Text = message; }));

        async Task ProposeAsync(CancellationToken ct)
        {
            if (!_settleEdits(_project.Folder)) { StatusText.Text = "Parado."; return; }
            var (client, model) = Model("el texto de la carpeta del proyecto");
            if (client == null) return;

            StatusText.Text = "Leyendo la carpeta del proyecto…";
            var started = Stopwatch.StartNew();
            var folder = _project.Folder;
            var text = await Task.Run(() => ProjectText.Read(_index, folder, ct), ct);
            if (text.Files.Count == 0) { StatusText.Text = "La carpeta del proyecto no tiene todavía ningún texto. Escribe algo en ella y vuelve a probar."; return; }
            var (topics, subject, ideas, cut) = await ProjectTopics.ProposeAsync(client, model, text, _project.Instructions, Progress, ct);
            ct.ThrowIfCancellationRequested();

            var added = ProjectTopics.Merge(_project.Topics, topics);
            foreach (var topic in _project.Topics.Skip(_project.Topics.Count - added)) _topics.Add(new ProjectTopicRow(topic, Changed));
            var newSubject = _project.Subject.Count == 0 && subject.Count > 0;
            if (newSubject) SubjectBox.Text = string.Join(", ", subject); // what the user has written there is left alone
            var newIdeas = _project.Ideas.Count == 0 && ideas.Count > 0;
            if (newIdeas) IdeasBox.Text = string.Join("\n", ideas.Select(i => string.Join(", ", i)));
            TopicsChanged();
            SaveNow();
            AppLog.Info("Documentalista: «" + _project.Name + "», " + added + " tema(s) nuevos de " + text.Files.Count + " fichero(s), con " + client.DisplayName + " (" + Scrinium.Ai.LlmModels.Used(client, model) + ") en " + started.Elapsed.TotalSeconds.ToString("0") + " s");
            StatusText.Text = (added == 0 ? "No ha salido ningún tema que no estuviera ya." : added + (added == 1 ? " tema nuevo" : " temas nuevos") + " en " + started.Elapsed.TotalSeconds.ToString("0") + " s.") +
                (newSubject ? " También ha propuesto las palabras del asunto: son las que más deciden lo que sale." : "") + (newIdeas ? " Y las ideas que deben estar a la vez en «" + Project.CentralName + "»." : "") + " Corrígelo y pulsa «Buscar documentos»." +
                (cut ? " Había ficheros muy largos: de esos solo se ha leído el principio." : "") +
                (text.WithoutText.Count > 0 ? " Sin texto que leer: " + string.Join(", ", text.WithoutText.Take(3)) + (text.WithoutText.Count > 3 ? "…" : "") + "." : "");
        }

        /// <summary>The model of the «Documentalista»; null when there is none, or it is in the cloud and the user does not want to send it <paramref name="what"/>.</summary>
        (Scrinium.Ai.ILlmClient Client, string Model) Model(string what)
        {
            if (!AiClientFactory.UsesLocalModel(_config.Ai, AiTasks.Projects) && !_cloudAccepted)
            {
                if (MessageBox.Show(this, "El modelo elegido para el Documentalista no está en tu equipo, sino en la nube: se le enviará " + what + ".\n\n¿Seguir?\n\n(El modelo se elige en Configuración › IA.)",
                    "Documentalista", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) { StatusText.Text = "No se ha enviado nada."; return (null, null); }
                _cloudAccepted = true;
            }
            var problems = new List<string>();
            var (client, model) = AiSetup.Create(_config, _secrets, problems, AiTasks.Projects);
            if (client == null || problems.Count > 0) { StatusText.Text = string.Join(" ", problems); return (null, null); }
            return (client, model);
        }

        async Task ReportAsync(CancellationToken ct)
        {
            if (_project.Sources.Count == 0) { StatusText.Text = "Para hacer el informe, marca antes con «Sirve» los documentos que quieras en él."; return; }
            if (!_settleEdits(_project.Folder)) { StatusText.Text = "Parado."; return; }
            var (client, model) = Model("el texto de la carpeta del proyecto y fragmentos de los documentos marcados con «Sirve»");
            if (client == null) return;

            StatusText.Text = "Leyendo el borrador…";
            var started = Stopwatch.StartNew();
            var folder = _project.Folder;
            var draft = await Task.Run(() => ProjectText.Read(_index, folder, ct), ct);
            // The links are made here, on the window's thread: they write the documents' ids in the relations file
            var path = await ProjectReport.WriteAsync(_index, _project, _places, draft, client, model, p => (string)Dispatcher.Invoke(new Func<string>(() => LinkTo(p))), Progress, ct);
            AppLog.Info("Documentalista: informe de «" + _project.Name + "» con " + _project.Sources.Count + " fuente(s), con " + client.DisplayName + " (" + Scrinium.Ai.LlmModels.Used(client, model) + ") en " +
                        started.Elapsed.TotalSeconds.ToString("0") + " s: " + path);
            StatusText.Text = "Informe hecho en " + FormatTime(started.Elapsed) + ": Informes/" + Path.GetFileName(path) + ". Comprueba los datos en sus fuentes antes de usarlos.";
            ShowLastReport();
            _show(path);
        }

        static string FormatTime(TimeSpan time) => time.TotalMinutes >= 1 ? ((int)time.TotalMinutes) + " min " + time.Seconds + " s" : time.TotalSeconds.ToString("0") + " s";

        async Task SearchAsync(CancellationToken ct)
        {
            if (_project.Ideas.Count < 2 && !_project.Topics.Any(t => t.Enabled && t.Terms.Count > 0)) { StatusText.Text = "No hay ningún tema marcado que tenga palabras que buscar."; return; }
            if (AllBasesBox.IsChecked != true && _project.Bases.Count == 0) { StatusText.Text = "Marca al menos una base, o «Todas las bases y el Inbox»."; return; }
            FillBases(); // the indexes may have been made since the window was opened
            var started = Stopwatch.StartNew();
            var warnings = new List<string>();
            var scope = ProjectFinder.Scope(_project, _places, _index.Definitions(_config), _index.MetadataFor, warnings);
            if (scope.Count == 0) { ShowWarnings(warnings); StatusText.Text = "No hay ningún índice en el que buscar: créalos desde «Índices…»."; return; }

            ShowLastReport();
            var since = NewOnlyBox.IsChecked == true && _lastReport is { } at ? new DateTimeOffset(at) : (DateTimeOffset?)null;
            using var server = _project.Meaning ? MeaningServer.For(MachineSettings.Current.VerifyServer, () => _secrets.Get(VerifyServer.PasswordSecret)) : null;
            var findings = await ProjectFinder.FindAsync(_index, scope, _project, _places, Progress, ct, server == null ? null : server.AskAsync, since);
            if (since != null && findings.NewFiles == 0) { StatusText.Text = "No ha llegado ni cambiado ningún documento desde el " + since.Value.ToString("dd/MM/yyyy") + ". Se deja lo que había." + string.Concat(findings.Warnings.Select(w => " " + w)); return; }
            if (server?.Problem != null) warnings.Add("Solo por palabras, porque no se ha podido buscar por el significado: " + server.Problem);
            else if (_project.Meaning && server == null) warnings.Add("Solo por palabras: para buscar también por el significado, pon la dirección y la contraseña del servidor en Configuración › Servidor.");
            warnings.AddRange(findings.Warnings);
            ShowWarnings(warnings);
            ShowFindings(findings);
            var kept = "";
            try { ProjectResults.Save(_project.Folder, findings, warnings, _places); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { App.Log("Proyecto.Resultados", ex); kept = " No se han podido guardar los resultados: " + ex.Message; }
            var documents = findings.Topics.SelectMany(t => t.Hits).Select(h => h.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            AppLog.Info("Documentalista: «" + _project.Name + "», " + findings.Topics.Count + " tema(s) en " + scope.Count + " índice(s): " + documents + " documento(s) en " + started.Elapsed.TotalSeconds.ToString("0.0") + " s");
            StatusText.Text = documents + (documents == 1 ? " documento" : " documentos") + " en " + started.Elapsed.TotalSeconds.ToString("0.0") + " s" + (since != null ? ", entre " + findings.NewFiles + (findings.NewFiles == 1 ? " fichero nuevo o cambiado" : " ficheros nuevos o cambiados") + " desde el último informe" : "") + ". Marca con «Sirve» los que quieras guardar como fuentes y descarta los que no: no volverán a salir." + kept;
        }

        void ShowWarnings(List<string> warnings)
        {
            WarningsText.Text = string.Join("\n", warnings);
            WarningsText.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- the results ----

        ProjectResultRow Selected => ResultsTree.SelectedItem as ProjectResultRow;

        void ShowFindings(ProjectFindings findings)
        {
            var topicsOf = findings.Topics.SelectMany(t => t.Hits.Select(h => (h.FullPath, t.Topic.Title))).ToLookup(x => x.FullPath, x => x.Title, StringComparer.OrdinalIgnoreCase);
            _results.Clear();
            foreach (var topic in findings.Topics)
            {
                var row = new ProjectResultRow { Title = topic.Topic.Title, IsExpanded = findings.Topics.Count <= 3 || topic.Topic.Title.StartsWith(Project.CentralName, StringComparison.Ordinal) };
                foreach (var hit in topic.Hits)
                {
                    var others = topicsOf[hit.FullPath].Where(t => t != topic.Topic.Title).ToList();
                    row.Children.Add(new ProjectResultRow
                    {
                        Label = LabelOf(hit), Hit = hit, FullPath = hit.FullPath,
                        Detail = hit.IndexName + (hit.Terms.Count > 0 ? " · " + string.Join(", ", hit.Terms.Take(6)) : hit.ByMeaning ? " · por el significado" : " · solo por el nombre") + (others.Count > 0 ? " · también en «" + string.Join("», «", others) + "»" : "") +
                                 (hit.Copies.Count > 0 ? " · " + (hit.Copies.Count == 1 ? "otra copia" : hit.Copies.Count + " copias más") : ""),
                    });
                }
                // With every one of its documents already in «Lo central», «nada» would say the opposite of what happens
                if (row.Children.Count == 0 && findings.Topics[0] is { Hits.Count: > 0 } first && first.Topic.Title.StartsWith(Project.CentralName, StringComparison.Ordinal))
                    row.Empty = "nada más que lo central";
                SetTopicLabel(row);
                _results.Add(row);
            }
            ShowKept();
            ShowDiscarded();
        }

        ProjectSource SourceOf(string path) => _project.Sources.FirstOrDefault(s => _places.Resolve(s.Path) is { } local && FileOps.SamePath(local, path));

        string LabelOf(ProjectHit hit) => (SourceOf(hit.FullPath) != null ? "✓ " : "") + hit.FileName;

        /// <summary>The first line of the results: what the user keeps, whether or not the last search brings it.</summary>
        void ShowKept()
        {
            var old = _results.FirstOrDefault(r => r.Group == Kept);
            if (old != null) _results.Remove(old);
            if (_project.Sources.Count == 0) return;
            var row = new ProjectResultRow { Group = Kept, Label = Kept + " (" + _project.Sources.Count + ")", IsExpanded = old?.IsExpanded == true };
            foreach (var source in _project.Sources)
                row.Children.Add(new ProjectResultRow { Label = source.Name, Detail = source.Base + " · " + source.Topic, Source = source, FullPath = _places.Resolve(source.Path) });
            _results.Insert(0, row);
        }

        static void SetTopicLabel(ProjectResultRow row) => row.Label = (row.Title.Trim().Length > 0 ? row.Title : "(sin título)") + " (" + (row.Children.Count == 0 ? row.Empty : row.Children.Count.ToString()) + ")";

        /// <summary>The last line of the results: what was discarded, to be able to bring it back.</summary>
        void ShowDiscarded()
        {
            var old = _results.FirstOrDefault(r => r.Group == Discarded);
            if (old != null) _results.Remove(old);
            if (_project.Discarded.Count == 0) return;
            var row = new ProjectResultRow { Group = Discarded, Label = Discarded + " (" + _project.Discarded.Count + ")", IsExpanded = old?.IsExpanded == true };
            foreach (var name in _project.Discarded)
                row.Children.Add(new ProjectResultRow { Label = Path.GetFileName(name.Replace('/', '\\')), Detail = name, DiscardedName = name, FullPath = _places.Resolve(name) });
            _results.Add(row);
        }

        void ShowSelected()
        {
            var row = Selected;
            var document = row is { IsDocument: true };
            ShowButton.IsEnabled = OpenButton.IsEnabled = document && row.FullPath != null;
            DiscardButton.IsEnabled = document && _cts == null;
            DiscardText.Text = row?.DiscardedName != null ? "Recuperar" : "Descartar";
            DiscardButton.Visibility = row?.Source != null ? Visibility.Collapsed : Visibility.Visible;
            var kept = row?.Source != null || row?.Hit != null && SourceOf(row.FullPath) != null;
            KeepButton.IsEnabled = (row?.Hit != null || row?.Source != null) && _cts == null;
            KeepText.Text = kept ? "Ya no sirve" : "Sirve";
            KeepIcon.Kind = kept ? MaterialDesignThemes.Wpf.PackIconKind.Undo : MaterialDesignThemes.Wpf.PackIconKind.CheckBold;

            PassageText.Inlines.Clear();
            PassageScroll.ScrollToTop();
            var passage = row?.Hit?.Passage ?? row?.Source?.Passage;
            if (passage == null) { PassageText.Inlines.Add(new Run(document ? row.Detail : "Elige un documento para ver el fragmento en el que más se habla del tema.") { Foreground = System.Windows.Media.Brushes.Gray }); return; }
            if (passage.Length == 0) { PassageText.Inlines.Add(new Run("Sale por el nombre: su texto no se ha podido leer.") { Foreground = System.Windows.Media.Brushes.Gray }); return; }
            foreach (var (text, marked) in new TermSet((row.Hit?.Terms ?? row.Source.Terms ?? new List<string>()).Concat(_project.Words)).Mark(Regex.Replace(passage, @"[ \t]*\r?\n[ \t]*(?:\r?\n[ \t]*)+", "\n\n")))
                PassageText.Inlines.Add(marked ? new Run(text) { FontWeight = FontWeights.Bold } : new Run(text));
        }

        void ShowInMain()
        {
            if (Selected?.FullPath is not { } path) return;
            if (!File.Exists(path)) { StatusText.Text = "El fichero ya no existe: " + path; return; }
            _show(path);
        }

        void OpenOutside()
        {
            if (Selected?.FullPath is not { } path) return;
            if (!File.Exists(path)) { StatusText.Text = "El fichero ya no existe: " + path; return; }
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { StatusText.Text = "No se pudo abrir: " + ex.Message; }
        }

        void ToggleDiscarded()
        {
            var row = Selected;
            if (_cts != null || row is not { IsDocument: true, Source: null }) return;
            if (row.DiscardedName != null)
            {
                _project.Discarded.Remove(row.DiscardedName);
                StatusText.Text = "«" + row.Label + "» volverá a salir la próxima vez que busques.";
            }
            else
            {
                if (SourceOf(row.FullPath) != null && !Unkeep(SourceOf(row.FullPath))) return;
                // The copies too: without this one, the next search would bring one of them in its place
                foreach (var name in row.Hit.Copies.Prepend(row.FullPath).Select(_places.Name)) if (!_project.Discarded.Contains(name)) _project.Discarded.Add(name);
                // Out of every topic it was in, and the next one of this topic takes its place, to go through a list with one key
                foreach (var topic in _results.ToList())
                {
                    var gone = topic.Children.FirstOrDefault(c => c.Hit != null && FileOps.SamePath(c.FullPath, row.FullPath));
                    if (gone == null) continue;
                    var at = topic.Children.IndexOf(gone);
                    topic.Children.Remove(gone);
                    SetTopicLabel(topic);
                    if (ReferenceEquals(gone, row)) Select(topic, topic.Children.Count > 0 ? topic.Children[Math.Min(at, topic.Children.Count - 1)] : null);
                }
                StatusText.Text = "«" + row.Label + "» descartado en este proyecto. Para recuperarlo, está al final de la lista, en «Descartados».";
            }
            SaveNow();
            ShowDiscarded();
            ShowSelected();
        }

        /// <summary>Keeps the selected document as a source of the project, or stops keeping it: in the project's file and in its note.</summary>
        void ToggleKept()
        {
            var row = Selected;
            if (_cts != null || row == null || row.Hit == null && row.Source == null) return;
            var source = row.Source ?? SourceOf(row.FullPath);
            var at = row.Source == null ? -1 : _results.FirstOrDefault(r => r.Group == Kept)?.Children.IndexOf(row) ?? -1;
            if (source != null) { if (!Unkeep(source)) return; }
            else
            {
                if (!_settleEdits(Path.GetDirectoryName(ProjectNote.PathIn(_project.Folder)))) return;
                var topic = _results.FirstOrDefault(t => t.Children.Contains(row));
                source = ProjectSource.Of(row.Hit, topic?.Title ?? "", _places);
                try { ProjectNote.Add(_project, source, LinkTo(row.FullPath)); }
                catch (Exception ex) { App.Log("Proyecto.Fuente", ex); StatusText.Text = "No se pudo escribir en la nota de fuentes: " + ex.Message; return; }
                _project.Sources.Add(source);
                StatusText.Text = "«" + source.Name + "» guardado como fuente, en la nota del proyecto (Informes/Fuentes.md).";
            }
            SaveNow();
            RefreshKept();
            // The group is made again: without this the keyboard is left nowhere
            if (row.Source != null && _results.FirstOrDefault(r => r.Group == Kept) is { } kept) Select(kept, kept.Children[Math.Clamp(at, 0, kept.Children.Count - 1)]);
        }

        /// <summary>False when the user wants to stop, or the note could not be written.</summary>
        bool Unkeep(ProjectSource source)
        {
            if (!_settleEdits(Path.GetDirectoryName(ProjectNote.PathIn(_project.Folder)))) return false;
            try
            {
                var gone = ProjectNote.Remove(_project, source, _places.Resolve(source.Path) is { } path ? LinkTo(path) : null);
                _project.Sources.Remove(source);
                StatusText.Text = "«" + source.Name + "» ya no es una fuente del proyecto." + (gone ? "" : " En la nota sigue, porque la has cambiado: quítalo tú si sobra.");
                RefreshKept();
                return true;
            }
            catch (Exception ex) { App.Log("Proyecto.Fuente", ex); StatusText.Text = "No se pudo cambiar la nota de fuentes: " + ex.Message; return false; }
        }

        void RefreshKept()
        {
            foreach (var row in _results.SelectMany(t => t.Children).Where(r => r.Hit != null)) row.Label = LabelOf(row.Hit);
            ShowKept();
            ShowSelected();
        }

        static string LinkTo(string path) => File.Exists(path) ? DocLinks.Url(path) : null;

        /// <param name="document">Null for the topic itself.</param>
        void Select(ProjectResultRow topic, ProjectResultRow document)
        {
            ResultsTree.UpdateLayout();
            if (!(ResultsTree.ItemContainerGenerator.ContainerFromItem(topic) is TreeViewItem parent)) return;
            if (document == null) { parent.IsSelected = true; parent.Focus(); return; }
            parent.UpdateLayout();
            if (parent.ItemContainerGenerator.ContainerFromItem(document) is TreeViewItem item) { item.IsSelected = true; item.Focus(); }
        }
    }
}
