using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Anaquel
{
    /// <summary>«Crear una base por cada subcarpeta»: which subfolders, and the group they go into.</summary>
    internal sealed class SubfolderBasesWindow : Window
    {
        readonly ComboBox _group = new ComboBox { IsEditable = true, Margin = new Thickness(0, 4, 0, 10) };
        readonly List<(CheckBox Box, BaseGrouping.Candidate Folder)> _folders = new List<(CheckBox, BaseGrouping.Candidate)>();
        readonly Button _ok = new Button { IsDefault = true, Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 4, 0) };

        readonly CheckBox _removeParent = new CheckBox { Content = "Quitar de la lista la base grande", Margin = new Thickness(0, 10, 0, 0) };

        SubfolderBasesWindow(string folder, string suggestedGroup, List<BaseGrouping.Candidate> folders, int looseFiles, bool isBase, IEnumerable<string> groups)
        {
            Title = "Una base por cada subcarpeta";
            Width = 520;
            Height = 600;
            MinWidth = 400;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            AutomationProperties.SetAutomationId(_group, "GroupBox");
            AutomationProperties.SetName(_group, "Grupo");
            AutomationProperties.SetAutomationId(_ok, "CreateButton");
            _group.ItemsSource = groups.ToList();
            _group.Text = suggestedGroup;

            TextBlock Note(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.7, FontSize = 11, Margin = new Thickness(0, 8, 0, 0) };

            var top = new StackPanel();
            top.Children.Add(new TextBlock { Text = folder, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = folder, Margin = new Thickness(0, 0, 0, 10) });
            top.Children.Add(new TextBlock { Text = "Grupo en el que se ponen (vacío = en ninguno)" });
            top.Children.Add(_group);

            var all = new CheckBox { Content = "Todas", IsChecked = true, Margin = new Thickness(11, 0, 0, 6) };
            AutomationProperties.SetAutomationId(all, "AllBox");
            top.Children.Add(all);

            var list = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
            foreach (var candidate in folders)
            {
                var box = new CheckBox { Content = new TextBlock { Text = candidate.Name + (candidate.IsBase ? "  (ya es una base: solo entra en el grupo)" : "") }, ToolTip = candidate.Path, IsChecked = true, Margin = new Thickness(0, 3, 0, 3) };
                AutomationProperties.SetName(box, candidate.Name);
                box.Click += (_, __) => Update(all);
                _folders.Add((box, candidate));
                list.Children.Add(box);
            }
            all.Click += (_, __) =>
            {
                var tick = _folders.Any(f => f.Box.IsChecked != true);
                foreach (var (box, _) in _folders) box.IsChecked = tick;
                Update(all);
            };

            var bottom = new StackPanel();
            bottom.Children.Add(Note("No se mueve ni se cambia ningún fichero. Cada base nueva necesita su propio índice, que se crea después en «Índices…»."));
            if (isBase)
            {
                AutomationProperties.SetAutomationId(_removeParent, "RemoveParentBox");
                bottom.Children.Add(_removeParent);
                bottom.Children.Add(Note("Si la quitas, se borra también su índice, y no podrás buscar en esos documentos hasta crear los de las bases nuevas. Si la dejas, todo saldrá dos veces al buscar hasta que la quites."));
            }
            if (looseFiles > 0) bottom.Children.Add(Note((looseFiles == 1 ? "Hay 1 fichero suelto" : "Hay " + looseFiles.ToString("N0") + " ficheros sueltos") + " en la carpeta, fuera de las subcarpetas: no estará en ninguna de estas bases."));
            var cancel = new Button { Content = "Cancelar", IsCancel = true, Padding = new Thickness(14, 3, 14, 3) };
            _ok.Click += (_, __) => DialogResult = true;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(_ok);
            buttons.Children.Add(cancel);
            bottom.Children.Add(buttons);

            var panel = new DockPanel { Margin = new Thickness(16) };
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            panel.Children.Add(top);
            panel.Children.Add(bottom);
            var border = new Border { BorderThickness = new Thickness(1), Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list } };
            border.SetResourceReference(Border.BorderBrushProperty, "AnaquelDivider");
            panel.Children.Add(border);
            Content = panel;
            Update(all);
        }

        void Update(CheckBox all)
        {
            var chosen = _folders.Count(f => f.Box.IsChecked == true);
            all.IsChecked = chosen == _folders.Count ? true : chosen == 0 ? false : (bool?)null;
            _ok.IsEnabled = chosen > 0;
            var made = _folders.Count(f => f.Box.IsChecked == true && !f.Folder.IsBase);
            _ok.Content = made == 0 ? "Poner en el grupo" : made == 1 ? "Crear 1 base" : "Crear " + made + " bases";
        }

        /// <summary>The group typed (null = none), the subfolders ticked and whether the base of the whole folder goes; null when cancelled.</summary>
        public static (string Group, List<BaseGrouping.Candidate> Chosen, bool RemoveParent)? Ask(Window owner, string folder, string suggestedGroup, List<BaseGrouping.Candidate> folders, int looseFiles, bool isBase, IEnumerable<string> groups)
        {
            var window = new SubfolderBasesWindow(folder, suggestedGroup, folders, looseFiles, isBase, groups) { Owner = owner };
            if (window.ShowDialog() != true) return null;
            var group = window._group.Text?.Trim();
            return (string.IsNullOrEmpty(group) ? null : group, window._folders.Where(f => f.Box.IsChecked == true).Select(f => f.Folder).ToList(), isBase && window._removeParent.IsChecked == true);
        }
    }
}
