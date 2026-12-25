using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using Scrinium.Ocr;

namespace Anaquel
{
    /// <summary>«Abrir en Pedefinator»: hands the selection to the OCR application, a separate program with its own installer.</summary>
    public partial class MainWindow
    {
        // AppId of installer\OcrApp.iss: the uninstall key it leaves says where it went
        const string OcrAppUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{B0B7E5D2-6C1F-4E0A-9D43-7A5C2F81E6B3}_is1";

        /// <summary>Where its installer registered it, else the two folders it proposes; null when it is not installed.</summary>
        static string FindOcrApp()
        {
            var exe = OcrAppLink.Name + ".exe";
            var folders = new List<string>();
            try
            {
                foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                    using (var key = hive.OpenSubKey(OcrAppUninstallKey))
                        if (key?.GetValue("InstallLocation") is string folder && folder.Length > 0) folders.Add(folder);
            }
            catch (Exception ex) { App.Log("FindOcrApp", ex); }
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", OcrAppLink.Name));
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), OcrAppLink.Name));
            return folders.Select(folder => Path.Combine(folder, exe)).FirstOrDefault(File.Exists);
        }

        List<string> SelectionForOcrApp()
        {
            var paths = _list.SelectedEntries.Select(e => e.FullPath).ToList();
            return OcrAppLink.Accepts(paths, OcrService.ImageExtensions) ? paths : new List<string>();
        }

        void OpenInOcrApp()
        {
            var app = FindOcrApp();
            if (app == null) { Status.Text = OcrAppLink.Name + " no está instalado."; return; }
            var paths = SelectionForOcrApp();
            if (paths.Count == 0) { Status.Text = "Selecciona un PDF, un comprimido con imágenes, una carpeta de imágenes o varias imágenes."; return; }
            try
            {
                var start = new ProcessStartInfo(app) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(app) };
                foreach (var path in paths) start.ArgumentList.Add(path);
                using (Process.Start(start)) { }
                var what = paths.Count == 1 ? "«" + Path.GetFileName(paths[0]) + "»" : paths.Count + " imágenes";
                AppLog.Info(OcrAppLink.Name + ": " + what);
                Status.Text = "Abriendo " + what + " en " + OcrAppLink.Name + "…";
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 206) // the command line of Windows holds some 32,000 characters
            {
                Status.Text = "Son demasiadas imágenes para pasarlas de una vez: ponlas en una carpeta y ábrela en " + OcrAppLink.Name + ".";
            }
            catch (Exception ex)
            {
                App.Log("OpenInOcrApp", ex);
                Status.Text = "No se pudo abrir " + OcrAppLink.Name + ": " + ex.Message;
            }
        }
    }
}
