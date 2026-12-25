using System;
using System.Windows.Threading;
using Scrinium.Core.Config;
using Scrinium.Core.Platform;

namespace Anaquel
{
    /// <summary>
    /// The optional daily update of every index (Configuración › Índices), at the hour chosen, with what «Actualizar todos los índices» does (when it is due:
    /// <see cref="DailySchedule"/>). Not while on battery (it waits for the mains, that same day), and never on top of an update in progress: a second call of <see cref="UpdateAllIndexesAsync"/> would pause it.
    /// </summary>
    public partial class MainWindow
    {
        readonly DispatcherTimer _indexDaily = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        string _indexDailyBatteryDay = ""; // the day it was put off for the battery

        void InitIndexDaily()
        {
            _indexDaily.Tick += async (_, __) =>
            {
                var now = DateTime.Now;
                if (!DailySchedule.Due(_config.IndexDailyUpdate, _config.IndexDailyTime, _config.IndexDailyLast, now) || _updateAllCts != null) return;
                if (PowerSource.OnBattery() == true)
                {
                    // Not marked as done: it runs when the mains come back, still that day. Said once a day, not every minute
                    if (_indexDailyBatteryDay != DailySchedule.Today(now)) AppLog.Info("Actualización diaria de los índices aplazada: el equipo funciona con batería. Se hará hoy en cuanto se conecte a la corriente.");
                    _indexDailyBatteryDay = DailySchedule.Today(now);
                    return;
                }
                var postponed = _indexDailyBatteryDay == DailySchedule.Today(now);
                _config.IndexDailyLast = DailySchedule.Today(now);
                _config.Save();
                AppLog.Info("Actualización diaria de los índices (" + _config.IndexDailyTime + (postponed ? "; aplazada hasta conectar el equipo a la corriente" : "") + ")");
                await UpdateAllIndexesAsync();
            };
            _indexDaily.Start();
        }
    }
}
