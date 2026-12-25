using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Anaquel
{
    /// <summary>
    /// The system-wide shortcuts for the volume, mute and turning the screens off (Configuración › Atajos), as DeskPanel had them.
    /// Windows only by nature: the Mac and Linux have their own keys for this.
    /// </summary>
    internal sealed class SystemKeys : IDisposable
    {
        const int WmSysCommand = 0x0112, ScMonitorPower = 0xF170, MonitorOff = 2;
        const uint SmtoAbortIfHung = 0x0002;
        static readonly IntPtr HwndBroadcast = new IntPtr(0xFFFF);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        readonly GlobalHotkey _up = new GlobalHotkey(), _down = new GlobalHotkey(), _mute = new GlobalHotkey(), _screenOff = new GlobalHotkey();

        public SystemKeys()
        {
            _up.Pressed += () => Run("Subir el volumen", SystemVolume.StepUp);
            _down.Pressed += () => Run("Bajar el volumen", SystemVolume.StepDown);
            _mute.Pressed += () => Run("Silenciar", SystemVolume.ToggleMute);
            _screenOff.Pressed += () => Run("Apagar las pantallas", TurnScreensOff);
        }

        /// <summary>Registers the shortcuts (none when they are off); returns the ones another program already owns.</summary>
        public List<string> Apply(Config config)
        {
            Release();
            var taken = new List<string>();
            if (!config.SystemKeysEnabled) return taken;
            // The volume repeats while the keys are held, like the keyboard's own keys; mute and screen-off must not
            Register(_up, config.VolumeUpHotkey, true, "subir el volumen", taken);
            Register(_down, config.VolumeDownHotkey, true, "bajar el volumen", taken);
            Register(_mute, config.MuteHotkey, false, "silenciar", taken);
            Register(_screenOff, config.ScreenOffHotkey, false, "apagar las pantallas", taken);
            return taken;
        }

        public void Release()
        {
            _up.Unregister();
            _down.Unregister();
            _mute.Unregister();
            _screenOff.Unregister();
        }

        static void Register(GlobalHotkey hotkey, KeyChord chord, bool repeat, string name, List<string> taken)
        {
            if (chord == null || !chord.IsValid) return;
            if (hotkey.Register(chord.ModifierKeys, chord.KeyCode, repeat)) return;
            AppLog.Warn("Atajo de " + name + " (" + chord + ") no disponible: lo usa otro programa");
            taken.Add(name + " (" + chord + ")");
        }

        static void Run(string name, Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException || ex is InvalidOperationException)
            {
                // No playback device, or the audio service is stopped
                AppLog.Warn(name + ": " + ex.Message);
            }
        }

        // Not locking: the screens go to sleep and wake on the next input. A short pause first, because the keys of the chord itself are still
        // being released and that input would wake the screens straight away
        static void TurnScreensOff() => _ = Task.Run(async () =>
        {
            await Task.Delay(700);
            SendMessageTimeout(HwndBroadcast, WmSysCommand, new IntPtr(ScMonitorPower), new IntPtr(MonitorOff), SmtoAbortIfHung, 2000, out _);
        });

        public void Dispose()
        {
            _up.Dispose();
            _down.Dispose();
            _mute.Dispose();
            _screenOff.Dispose();
        }
    }
}
