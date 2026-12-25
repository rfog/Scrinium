using System;
using System.Collections.Generic;
using System.Windows;
using Scrinium.Core.Config;

namespace Anaquel
{
    public partial class MainWindow
    {
        /// <summary>The open web windows (the server's reader, CruciGramix, rePub), one each, by name.</summary>
        readonly Dictionary<string, ReaderWindow> _webWindows = new Dictionary<string, ReaderWindow>();

        /// <summary>The server's reader in its window. The first time, or with <paramref name="askAddress"/> (right click on the button), it asks where the server is.</summary>
        void OpenReader(bool askAddress) => OpenWebWindow("Lector", "Lector del servidor",
            "Dirección del servidor (por ejemplo mi-servidor:8787; se completa con https:// y /lector):", "/lector",
            () => _config.ReaderUrl, value => _config.ReaderUrl = value, askAddress, reader: true);

        /// <summary>CruciGramix, the generator of crosswords, word searches and acrostics that runs in the NAS, in a window like the reader's.</summary>
        void OpenCrucigramix(bool askAddress) => OpenWebWindow("CruciGramix", "CruciGramix",
            "Dirección de CruciGramix (por ejemplo mi-nas:5543; se completa con https://):", "/",
            () => _config.CrucigramixUrl, value => _config.CrucigramixUrl = value, askAddress, reader: false);

        /// <summary>rePub, the ePub reader that runs in the NAS, in a window like the reader's.</summary>
        void OpenRepub(bool askAddress) => OpenWebWindow("rePub", "rePub",
            "Dirección de rePub (por ejemplo mi-nas:5443; se completa con https://):", "/",
            () => _config.RepubUrl, value => _config.RepubUrl = value, askAddress, reader: false);

        void OpenWebWindow(string name, string promptTitle, string prompt, string defaultPath, Func<string> stored, Action<string> store, bool askAddress, bool reader)
        {
            var address = ReaderAddress.Normalize(stored(), defaultPath);
            _webWindows.TryGetValue(name, out var window);
            if (askAddress || address == null)
            {
                var typed = PromptWindow.Ask(this, promptTitle, prompt, stored() ?? "");
                if (typed == null) return;
                address = ReaderAddress.Normalize(typed, defaultPath);
                if (address == null) { Status.Text = "Esa no es una dirección web: escribe el nombre o la IP del servidor y su puerto."; return; }
                if (address != stored())
                {
                    store(address);
                    _config.Save();
                    App.Info(name + ": dirección " + address);
                    if (window != null) { window.Close(); window = null; }
                }
            }

            if (window != null)
            {
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
                return;
            }
            // Not owned: it is a window of its own, which stays when the main one goes to the tray
            window = new ReaderWindow(address, name, reader);
            Restore(window, name);
            _webWindows[name] = window;
            window.Closed += (sender, __) => { if (_webWindows.TryGetValue(name, out var open) && ReferenceEquals(open, sender)) _webWindows.Remove(name); };
            window.Show();
        }

        /// <summary>Where the window was the last time, if that place is still on a screen (a monitor may be gone); it is saved when the window closes.</summary>
        void Restore(Window window, string name)
        {
            if (_config.WebWindows != null && _config.WebWindows.TryGetValue(name, out var place) && place.Width >= 200 && place.Height >= 150)
            {
                var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
                var bounds = new Rect(place.Left, place.Top, place.Width, place.Height);
                // At least its title bar on some screen, or it would open where nobody can reach it
                if (screen.IntersectsWith(new Rect(place.Left, place.Top, place.Width, 40)))
                {
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = bounds.Left; window.Top = bounds.Top; window.Width = bounds.Width; window.Height = bounds.Height;
                    if (place.Maximized) window.WindowState = WindowState.Maximized;
                }
            }
            window.Closing += (_, __) =>
            {
                var normal = window.WindowState == WindowState.Normal ? new Rect(window.Left, window.Top, window.Width, window.Height) : window.RestoreBounds;
                if (normal.IsEmpty || normal.Width < 200) return;
                if (_config.WebWindows == null) _config.WebWindows = new Dictionary<string, WindowPlace>();
                _config.WebWindows[name] = new WindowPlace { Left = normal.Left, Top = normal.Top, Width = normal.Width, Height = normal.Height, Maximized = window.WindowState == WindowState.Maximized };
                try { _config.Save(); } catch (Exception ex) { App.Log("Guardar la ventana " + name, ex); }
            };
        }
    }
}
