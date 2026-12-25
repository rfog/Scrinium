using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Scrinium.Core.Config;

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    /// <summary>The server's reader in its window. The first time, or with <paramref name="askAddress"/> (Feeds ▸ Dirección del lector…), it asks where the server is.</summary>
    private Task OpenReaderAsync(bool askAddress) => OpenWebWindowAsync("Lector", "Lector del servidor",
        "Dirección del servidor (por ejemplo mi-servidor:8787; se completa con https:// y /lector)", "/lector",
        () => _config.ReaderUrl, value => _config.ReaderUrl = value, askAddress);

    /// <summary>CruciGramix, the generator of crosswords, word searches and acrostics that runs in the NAS, in a window like the reader's.</summary>
    private Task OpenCrucigramixAsync(bool askAddress) => OpenWebWindowAsync("CruciGramix", "CruciGramix",
        "Dirección de CruciGramix (por ejemplo mi-nas:5543; se completa con https://)", "/",
        () => _config.CrucigramixUrl, value => _config.CrucigramixUrl = value, askAddress);

    /// <summary>rePub, the ePub reader that runs in the NAS, in a window like the reader's.</summary>
    private Task OpenRepubAsync(bool askAddress) => OpenWebWindowAsync("rePub", "rePub",
        "Dirección de rePub (por ejemplo mi-nas:5443; se completa con https://)", "/",
        () => _config.RepubUrl, value => _config.RepubUrl = value, askAddress);

    private async Task OpenWebWindowAsync(string name, string promptTitle, string prompt, string defaultPath, Func<string?> stored, Action<string> store, bool askAddress)
    {
        var address = ReaderAddress.Normalize(stored() ?? "", defaultPath);
        if (askAddress || address is null)
        {
            var typed = await new TextPromptDialog(promptTitle, prompt, stored() ?? "").ShowDialog<string?>(this);
            if (typed is null) return;
            address = ReaderAddress.Normalize(typed, defaultPath);
            if (address is null) { _status.Text = "Esa no es una dirección web: escribe el nombre o la IP del servidor y su puerto."; return; }
            if (address != stored())
            {
                store(address);
                SaveConfig();
                MacAppLog.Info(name + ": dirección " + address);
            }
        }
        _config.WebWindows ??= new();
        _config.WebWindows.TryGetValue(name, out var place);
        ReaderWindow.ShowSingle(address, name, place, saved => { _config.WebWindows[name] = saved; SaveConfig(); });
    }

    /// <summary>
    /// The apps of the side rail in one button: the server's reader, the ePub translator, CruciGramix and rePub, and changing their addresses, so the rail does not
    /// grow by one button for each.
    /// </summary>
    private Button AppsRailButton()
    {
        var button = MacIcons.Create("Apps", "Aplicaciones", "El lector de feeds del servidor, el traductor de ePub, CruciGramix y rePub (y cambiar sus direcciones)", MacIcons.RailClass);
        var flyout = new MenuFlyout { Placement = PlacementMode.RightEdgeAlignedTop };
        MenuItem Item(string header, Action run)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => run();
            return item;
        }
        flyout.Items.Add(Item("Lector del servidor", () => _ = OpenReaderAsync(false)));
        flyout.Items.Add(Item("Traductor de ePub", () => _ = LaunchTranslatorAsync()));
        flyout.Items.Add(Item("CruciGramix", () => _ = OpenCrucigramixAsync(false)));
        flyout.Items.Add(Item("rePub", () => _ = OpenRepubAsync(false)));
        flyout.Items.Add(new Separator());
        var addresses = new MenuItem { Header = "Cambiar la dirección" };
        addresses.Items.Add(Item("Del lector del servidor…", () => _ = OpenReaderAsync(true)));
        addresses.Items.Add(Item("De CruciGramix…", () => _ = OpenCrucigramixAsync(true)));
        addresses.Items.Add(Item("De rePub…", () => _ = OpenRepubAsync(true)));
        flyout.Items.Add(addresses);
        button.Flyout = flyout;
        return button;
    }

    /// <summary>The right-click menu of a rail button that opens a web app: where it is can change (another network, a name instead of the IP).</summary>
    private static ContextMenu AddressMenu(Action change)
    {
        var item = new MenuItem { Header = "Cambiar la dirección…" };
        item.Click += (_, _) => change();
        var menu = new ContextMenu();
        menu.Items.Add(item);
        return menu;
    }
}
