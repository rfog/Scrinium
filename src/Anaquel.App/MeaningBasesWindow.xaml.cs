using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Scrinium.Core;
using Scrinium.Core.Projects;

namespace Anaquel
{
    internal sealed class MeaningBaseRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        string _detail = "";
        bool? _chosen = false;
        public string Name { get; set; }

        /// <summary>The Inbox, which the server keeps apart from the bases.</summary>
        public bool IsInbox { get; set; }

        /// <summary>The bases under this row when it is a group: its box ticks them all at once.</summary>
        public List<MeaningBaseRow> Members { get; set; }

        /// <summary>The row of the group this base is under.</summary>
        public MeaningBaseRow Group { get; set; }

        /// <summary>For a group, null when only some of its bases are chosen.</summary>
        public bool? Chosen
        {
            get => _chosen;
            set
            {
                if (Members == null) { _chosen = value == true; Group?.Recount(); }
                else
                {
                    // What the box says of itself is not enough: from «some», WPF goes to none, and the user means all
                    var able = Members.Where(m => m.CanChoose).ToList();
                    var tick = able.Any(m => m._chosen != true);
                    foreach (var member in able) { member._chosen = tick; member.Raise(nameof(Chosen)); }
                    Recount();
                }
            }
        }

        public void Recount()
        {
            var able = Members.Where(m => m.CanChoose).ToList();
            CanChoose = able.Count > 0;
            var chosen = able.Count(m => m._chosen == true);
            _chosen = chosen == 0 ? false : chosen == able.Count ? true : (bool?)null;
            Raise(nameof(Chosen));
        }

        void Raise(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        public Thickness Indent => new Thickness(Group != null ? 22 : 0, 5, 0, 5);
        public bool CanChoose { get; set; } = true;
        public string Detail { get => _detail; set { _detail = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Detail))); } }
        public override string ToString() => Name;
    }

    /// <summary>What the server prepares to be searched by meaning, with what each base would take and how far it has got. The same choice as in its web page, in «Preguntar».</summary>
    internal sealed partial class MeaningBasesWindow : Window
    {
        readonly MeaningServer _server;
        readonly Config _config;
        readonly CancellationTokenSource _closed = new CancellationTokenSource();
        readonly DispatcherTimer _again = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        List<MeaningBaseRow> _rows;
        bool _busy;

        MeaningBasesWindow(MeaningServer server, Config config)
        {
            InitializeComponent();
            _server = server;
            _config = config;
            _again.Tick += async (_, __) => await RefreshAsync();
            SaveButton.Click += async (_, __) => await SaveAsync();
            CloseButton.Click += (_, __) => Close();
            Loaded += async (_, __) => await RefreshAsync();
            Closed += async (_, __) =>
            {
                _again.Stop();
                _closed.Cancel();
                await _server.LeaveAsync();
                _server.Dispose();
            };
        }

        /// <summary>False when there is no server to ask: the address or the password is missing.</summary>
        public static bool Open(Window owner, Config config, string address, Func<string> password)
        {
            if (MeaningServer.For(address, password) is not { } server) return false;
            new MeaningBasesWindow(server, config) { Owner = owner }.ShowDialog();
            return true;
        }

        async Task RefreshAsync()
        {
            if (_busy) return;
            _busy = true;
            _again.Stop();
            try
            {
                var setup = await _server.SetupAsync(_closed.Token);
                if (setup == null)
                {
                    StateText.Text = "No se ha podido preguntar al servidor: " + _server.Problem;
                    if (_rows != null) _again.Start(); // it answered before: it may be restarting
                    return;
                }
                Show(setup);
                _again.Start();
            }
            catch (OperationCanceledException) { }
            finally { _busy = false; }
        }

        void Show(MeaningSetup setup)
        {
            var status = setup.Status;
            var chosen = new HashSet<string>(status.Bases, StringComparer.OrdinalIgnoreCase);
            if (_rows == null)
            {
                // Only once: afterwards what is ticked is the user's, and only the details change
                _rows = setup.Available.Select(b => new MeaningBaseRow { Name = b.Name, Chosen = chosen.Contains(b.Name), CanChoose = chosen.Contains(b.Name) || b.Indexed && !b.TooBig }).ToList();
                _rows = UnderGroups(_rows);
                _rows.Insert(0, new MeaningBaseRow { Name = "Inbox", IsInbox = true, Chosen = status.Inbox, Detail = "Lo que está por ordenar, con tus proyectos" });
                BasesList.ItemsSource = _rows;
                SaveButton.IsEnabled = true;
            }
            foreach (var b in setup.Available)
                if (_rows.FirstOrDefault(r => !r.IsInbox && r.Members == null && r.Name == b.Name) is { } row) row.Detail = DetailOf(b, chosen.Contains(b.Name));
            StateText.Text = !status.Model ? "Falta el modelo en el servidor: instálalo con «Instalar ffmpeg y Whisper para el servidor», en el menú Inicio de su equipo."
                : status.Running ? "Preparando: quedan " + status.Pending.ToString("N0") + " documentos y artículos."
                : !string.IsNullOrEmpty(status.Problem) ? status.Problem : "Todo lo elegido está al día.";
        }

        /// <summary>The rows of the bases, as in the tree: each group with its bases under it, then the rest. The server only knows names, so the groups are the ones of this computer.</summary>
        List<MeaningBaseRow> UnderGroups(List<MeaningBaseRow> bases)
        {
            var result = new List<MeaningBaseRow>();
            foreach (var group in _config.BaseGroups)
            {
                var names = BaseGrouping.Members(group, _config.Bases).Select(_config.BaseName).ToList();
                var members = bases.Where(r => r.Group == null && names.Contains(r.Name, StringComparer.OrdinalIgnoreCase)).ToList();
                if (members.Count == 0) continue;
                var heading = new MeaningBaseRow { Name = "Grupo «" + group.Name + "»", Members = members };
                foreach (var member in members) member.Group = heading;
                heading.Recount();
                result.Add(heading);
                result.AddRange(members);
            }
            result.AddRange(bases.Where(r => r.Group == null));
            return result;
        }

        static string DetailOf(MeaningBase b, bool chosen)
        {
            if (!b.Indexed) return "Sin índice en el servidor: créalo antes desde «Índices…»";
            if (b.Documents == 0) return "";
            var documents = b.Documents == 1 ? "1 documento" : b.Documents.ToString("N0") + " documentos";
            if (b.TooBig && !chosen) return documents + " · demasiado grande: no cabría en la memoria del servidor";
            if (chosen) return documents + (b.Done >= b.Documents ? " · preparada" : " · " + b.Done.ToString("N0") + " preparados");
            var minutes = Math.Max(1, Math.Round(b.Hours * 60));
            return documents + " · tardará " + (minutes < 2 ? "menos de 2 min" : minutes < 50 ? "unos " + minutes + " min" : b.Hours < 48 ? "unas " + Math.Max(1, Math.Round(b.Hours)) + " h" : "unos " + Math.Round(b.Hours / 24) + " días");
        }

        async Task SaveAsync()
        {
            if (_rows == null) return;
            SaveButton.IsEnabled = false;
            ResultText.Text = "Guardando…";
            while (_busy) await Task.Delay(50); // a look at how it goes is under way: the click must not be lost
            _busy = true;
            _again.Stop();
            try
            {
                var bases = _rows.Where(r => !r.IsInbox && r.Members == null && r.Chosen == true).Select(r => r.Name).ToList();
                var saved = await _server.SaveSetupAsync(bases, _rows.First(r => r.IsInbox).Chosen == true, _closed.Token);
                ResultText.Text = saved ? "Guardado: el servidor ya se pone a ello." : "No se ha guardado: " + _server.Problem;
                if (saved) AppLog.Info("Servidor: bases por significado: " + (bases.Count == 0 ? "ninguna" : string.Join(", ", bases)));
            }
            catch (OperationCanceledException) { return; }
            finally { _busy = false; SaveButton.IsEnabled = true; }
            await Task.Delay(1500);
            if (!_closed.IsCancellationRequested) await RefreshAsync();
        }
    }
}
