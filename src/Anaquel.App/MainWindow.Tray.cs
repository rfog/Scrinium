using System;
using System.Windows;
using System.Windows.Forms;
using Application = System.Windows.Application;

namespace Anaquel
{
    public partial class MainWindow
    {
        NotifyIcon _tray;
        GlobalHotkey _hotkey, _captureHotkey, _shotHotkey;
        readonly SystemKeys _systemKeys = new SystemKeys();
        bool _exiting;

        void InitTray()
        {
            Icon = AppIcon.CreateImageSource();

            var menu = new ContextMenuStrip();
            menu.Items.Add("Abrir Scrinium", null, (_, __) => ShowFromTray());
            menu.Items.Add("Configuración…", null, (_, __) => { ShowFromTray(); OpenSettings("general"); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Salir", null, (_, __) => ExitApp());

            _tray = new NotifyIcon { Icon = AppIcon.CreateIcon(SystemInformation.SmallIconSize.Width), Text = "Scrinium", ContextMenuStrip = menu, Visible = true };
            _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };

            _hotkey = new GlobalHotkey();
            _hotkey.Pressed += ToggleFromHotkey;
            _captureHotkey = new GlobalHotkey();
            _captureHotkey.Pressed += () => { var ignored = QuickCaptureAsync(); };
            _shotHotkey = new GlobalHotkey();
            _shotHotkey.Pressed += QuickScreenshot;
            ApplyGlobalHotkey();

            // Closing the window hides it (when configured) so the folder watcher and the shortcut keep working
            Closing += (_, e) =>
            {
                if (!_exiting && _config.CloseToTray)
                {
                    e.Cancel = true;
                    HideToTray();
                    return;
                }
                SaveLayout();
            };
            Application.Current.SessionEnding += (_, __) => _exiting = true; // logging off must not be blocked by a hidden window
            Closed += (_, __) =>
            {
                _hotkey.Dispose();
                _captureHotkey.Dispose();
                _shotHotkey.Dispose();
                _systemKeys.Dispose();
                _tray.Visible = false;
                _tray.Dispose();
                // The app only ends explicitly, so a window that really closed (tray option off, or "Salir") must end it here
                Application.Current.Shutdown();
            };
        }

        /// <summary>Starts with no visible window but fully initialised (the Explorer view only builds itself once shown).</summary>
        public void StartHidden()
        {
            var restored = WindowState;
            WindowState = WindowState.Minimized;
            ShowInTaskbar = false;
            Show();
            Hide();
            ShowInTaskbar = true;
            WindowState = restored;
        }

        public void ShowFromTray()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true; // brings it above other windows; the flag is dropped at once so it does not stay on top
            Topmost = false;
            Focus();
        }

        void HideToTray()
        {
            SaveLayout();
            Hide();
            if (_config.TrayHintShown) return;
            _config.TrayHintShown = true;
            try { _config.Save(); } catch (Exception ex) { App.Log("TrayHint", ex); }
            _tray.ShowBalloonTip(5000, "Scrinium sigue activo",
                "Vigila la carpeta monitorizada y espera el atajo " + _config.GlobalHotkey + ". Para salir, usa «Salir» en este icono.", ToolTipIcon.Info);
        }

        void ToggleFromHotkey()
        {
            if (IsVisible && IsActive && WindowState != WindowState.Minimized) HideToTray();
            else ShowFromTray();
        }

        /// <summary>(Re)registers the global shortcut from the settings; says so when another program already owns it.</summary>
        /// <summary>
        /// Every system-wide shortcut of ours is released while the settings are open: the settings check whether a combination is free, and
        /// ours would show as «taken by another program».
        /// </summary>
        void ReleaseGlobalHotkeys()
        {
            _hotkey.Unregister();
            _captureHotkey.Unregister();
            _shotHotkey.Unregister();
            _systemKeys.Release();
        }

        void ApplyGlobalHotkey()
        {
            ApplyCaptureHotkeys();
            var taken = _systemKeys.Apply(_config);
            if (taken.Count > 0)
                _tray.ShowBalloonTip(6000, "Atajos de volumen o pantalla no disponibles",
                    "Otro programa (¿DeskPanel?) ya usa " + string.Join(", ", taken) + ". Cámbialos o desactívalos en Configuración › Atajos.", ToolTipIcon.Warning);
            _hotkey.Unregister();
            var chord = _config.GlobalHotkey;
            if (chord == null || !chord.IsValid) return;
            if (!_hotkey.Register(chord.ModifierKeys, chord.KeyCode))
            {
                _tray.ShowBalloonTip(6000, "Atajo global no disponible",
                    "Otro programa ya usa " + chord + ". Elige otro en Configuración › General.", ToolTipIcon.Warning);
            }
        }

        /// <summary>Registers the two capture shortcuts; one owned by another program is reported, the others keep working.</summary>
        void ApplyCaptureHotkeys()
        {
            foreach (var (hotkey, chord, name) in new[] { (_captureHotkey, _config.CaptureHotkey, "captura rápida"), (_shotHotkey, _config.ScreenshotHotkey, "captura de pantalla") })
            {
                hotkey.Unregister();
                if (chord == null || !chord.IsValid) continue;
                if (!hotkey.Register(chord.ModifierKeys, chord.KeyCode))
                    _tray.ShowBalloonTip(6000, "Atajo de " + name + " no disponible", "Otro programa ya usa " + chord + ". Elige otro en Configuración › Atajos.", ToolTipIcon.Warning);
            }
        }

        public void ExitApp(bool interactive = true)
        {
            if (!ConfirmEditorOnExit(interactive)) return; // unsaved edits: save, discard or stay
            if (_annotating && interactive) { ExitAfterAnnotation(); return; } // the PDF being annotated asks first (asynchronously), then exits again
            _exiting = true;
            _backgroundJobs.CancelAll();
            Close();
            Application.Current.Shutdown();
        }
    }
}
