using System.IO;

namespace Anaquel
{
    /// <summary>The web interface left the app (D12): it lives in Scrinium Server. Someone who had it on is told once, since their phone no longer reaches it.</summary>
    public partial class MainWindow
    {
        void NoticeWebMoved()
        {
            try
            {
                if (MachineSettings.Current.Web?.Enabled != true) return;
                var marker = Path.Combine(Config.Dir, "web-moved-notice");
                if (File.Exists(marker)) return;
                File.WriteAllText(marker, "1");
                AppLog.Warn("La interfaz web ya no la sirve la aplicación: la sirve Scrinium Server (docs/SERVIDOR.md). Instálalo con el instalador (componente opcional) o con scrinium-server.");
                Loaded += (_, __) => System.Windows.MessageBox.Show(this,
                    "La interfaz web para el móvil y la extensión del navegador ya no las sirve esta aplicación: ahora las sirve Scrinium Server, un programa aparte que se instala con el instalador (componente opcional «Scrinium Server»).\n\n" +
                    "Tus ajustes de la web siguen en machine.json y el servidor los lee.", "Interfaz web", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
            catch (System.Exception ex) { App.Log("NoticeWebMoved", ex); }
        }
    }
}
