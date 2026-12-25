using Avalonia.Threading;
using Scrinium.Core.Config;
using Scrinium.Core.Platform;

namespace Anaquel.Mac;

/// <summary>
/// The optional daily update of every index (Ajustes › Carpetas), at the hour chosen, with what «Actualizar todos los índices» does (when it is due:
/// <see cref="DailySchedule"/>). Not while on battery (it waits for the mains, that same day), and never on top of an update in progress: a second call of <see cref="UpdateAllIndexesAsync"/> would pause it.
/// </summary>
internal sealed partial class MainWindow
{
    private DispatcherTimer? _indexDaily;
    private string _indexDailyBatteryDay = ""; // the day it was put off for the battery

    private void InitIndexDaily()
    {
        _indexDaily = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _indexDaily.Tick += async (_, _) =>
        {
            var now = DateTime.Now;
            if (!DailySchedule.Due(_config.IndexDailyUpdate, _config.IndexDailyTime, _config.IndexDailyLast, now) || _updateAllIndexesCts is not null) return;
            if (PowerSource.OnBattery() == true)
            {
                // Not marked as done: it runs when the mains come back, still that day. Said once a day, not every minute
                if (_indexDailyBatteryDay != DailySchedule.Today(now)) MacAppLog.Info("Actualización diaria de los índices aplazada: el equipo funciona con batería. Se hará hoy en cuanto se conecte a la corriente.");
                _indexDailyBatteryDay = DailySchedule.Today(now);
                return;
            }
            var postponed = _indexDailyBatteryDay == DailySchedule.Today(now);
            _config.IndexDailyLast = DailySchedule.Today(now);
            SaveConfig();
            MacAppLog.Info("Actualización diaria de los índices (" + _config.IndexDailyTime + (postponed ? "; aplazada hasta conectar el equipo a la corriente" : "") + ")");
            await UpdateAllIndexesAsync();
        };
        _indexDaily.Start();
    }
}
