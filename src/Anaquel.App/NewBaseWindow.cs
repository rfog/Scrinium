using System.Windows;
using System.Windows.Controls;

namespace Anaquel
{
    /// <summary>When a base is added: the name it will show (its folder's by default) and whether it stays on this computer only.</summary>
    internal sealed class NewBaseWindow : Window
    {
        readonly TextBox _name = new TextBox { Margin = new Thickness(0, 6, 0, 12) };
        readonly CheckBox _local = new CheckBox { Content = "Solo en este equipo (no se comparte con los demás)", Margin = new Thickness(0, 0, 0, 4) };

        NewBaseWindow(string root, bool sharing)
        {
            Title = "Nueva base";
            Width = 460;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            _name.Text = BaseNaming.FolderName(root);

            var ok = new Button { Content = "Añadir", IsDefault = true, Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 4, 0) };
            var cancel = new Button { Content = "Cancelar", IsCancel = true, Padding = new Thickness(14, 3, 14, 3) };
            ok.Click += (_, __) => DialogResult = true;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);

            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = root, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = root, Margin = new Thickness(0, 0, 0, 10) });
            panel.Children.Add(new TextBlock { Text = "Nombre (por defecto, el de la carpeta)" });
            panel.Children.Add(_name);
            panel.Children.Add(_local);
            panel.Children.Add(new TextBlock
            {
                Text = sharing ? "Las bases normales se ven en todos los equipos que comparten la configuración; una de este equipo solo se ve aquí."
                               : "Este equipo no comparte la configuración. Si la compartes más adelante, una base de este equipo seguirá viéndose solo aquí.",
                TextWrapping = TextWrapping.Wrap, Opacity = 0.7, FontSize = 11,
            });
            panel.Children.Add(buttons);
            Content = panel;
            Loaded += (_, __) => { _name.Focus(); _name.SelectAll(); };
        }

        /// <summary>The name typed (empty = the folder's) and whether the base is of this computer only; null when cancelled.</summary>
        public static (string Name, bool Local)? Ask(Window owner, string root, bool sharing)
        {
            var window = new NewBaseWindow(root, sharing) { Owner = owner };
            return window.ShowDialog() == true ? (window._name.Text, window._local.IsChecked == true) : ((string, bool)?)null;
        }
    }
}
