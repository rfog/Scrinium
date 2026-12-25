using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MaterialDesignThemes.Wpf;

namespace Anaquel
{
    /// <summary>
    /// The apps button of the side rail: the server's reader, Traductor, CruciGramix and rePub hang from it in a menu, so the rail does not grow by one button
    /// for each. The addresses are changed from the same menu (they used to be the right click of each button).
    /// </summary>
    public partial class MainWindow
    {
        void InitAppsButton()
        {
            AppsRailButton.Click += (_, __) => ShowAppsMenu();
            AppsRailButton.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowAppsMenu(); };
        }

        void ShowAppsMenu()
        {
            var menu = new ContextMenu { PlacementTarget = AppsRailButton, Placement = PlacementMode.Right };
            MenuItem Item(string header, PackIconKind icon, Action run)
            {
                var item = new MenuItem { Header = header, Icon = new PackIcon { Kind = icon } };
                item.Click += (_, __) => run();
                return item;
            }

            menu.Items.Add(Item("Lector del servidor", PackIconKind.RssBox, () => OpenReader(false)));
            // Looked for again each time: Traductor may have been installed or removed since Scrinium started
            _translatorPath = FindTranslator();
            var translator = Item("Traductor de ePub", PackIconKind.Translate, LaunchTranslator);
            translator.IsEnabled = _translatorPath != null;
            translator.ToolTip = _translatorPath != null
                ? "Traducir un ePub con modelos de lenguaje (programa independiente)"
                : "Traductor no está instalado junto a Scrinium (se busca en «..\\Traductor»). Instálalo con Traductor-<versión>-win-<arquitectura>-setup.exe";
            ToolTipService.SetShowOnDisabled(translator, true);
            menu.Items.Add(translator);
            menu.Items.Add(Item("CruciGramix", PackIconKind.PuzzleOutline, () => OpenCrucigramix(false)));
            menu.Items.Add(Item("rePub", PackIconKind.Bookshelf, () => OpenRepub(false)));
            menu.Items.Add(new Separator());
            var addresses = new MenuItem { Header = "Cambiar la dirección", Icon = new PackIcon { Kind = PackIconKind.PencilOutline } };
            addresses.Items.Add(Item("Del lector del servidor…", PackIconKind.RssBox, () => OpenReader(true)));
            addresses.Items.Add(Item("De CruciGramix…", PackIconKind.PuzzleOutline, () => OpenCrucigramix(true)));
            addresses.Items.Add(Item("De rePub…", PackIconKind.Bookshelf, () => OpenRepub(true)));
            menu.Items.Add(addresses);
            menu.IsOpen = true;
        }
    }
}
