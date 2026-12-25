using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;
using Scrinium.Audio;

namespace Anaquel
{
    /// <summary>
    /// The «Scrinium Server» service installed on this computer, as the app sees it: it finds it in the registry, copies the app's settings into its machine.json and restarts it.
    /// The installer gives whoever installs it permission to modify the service's data folder, so the file is written directly and the service restarts itself when a request
    /// file appears there. Administrator rights (UAC) are only asked for what that cannot do: start a stopped service, an older server, or a folder this user cannot write to.
    /// </summary>
    internal sealed class ServerLink
    {
        const string ServiceName = "ScriniumServer";
        const string FirewallRule = "Scrinium Server (web)";

        // Copied only when asked: on the server they are protected by the folder's permissions, not encrypted for one user
        static readonly string[] SecretNamesToCopy = { SecretNames.GeminiKey, SecretNames.ClaudeKey, SecretNames.LmStudioToken };

        public string DataDir { get; private set; }
        public string ExePath { get; private set; }
        bool _isTest;

        /// <summary>The service of this computer, or null when it is not installed. With isolated test data only the folder of SCRINIUM_TEST_SERVER_DATA counts: tests never touch the real one.</summary>
        public static ServerLink Find()
        {
            var testData = Environment.GetEnvironmentVariable("SCRINIUM_TEST_SERVER_DATA");
            if (!string.IsNullOrEmpty(testData)) return new ServerLink { DataDir = testData, ExePath = "", _isTest = true };
            if (!Config.IsDefaultDir) return null;
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName))
                {
                    if (!(key?.GetValue("ImagePath") is string image)) return null;
                    var exe = Regex.Match(image, "^\"([^\"]+)\"");
                    var data = Regex.Match(image, "--data\\s+\"([^\"]+)\"");
                    return data.Success ? new ServerLink { DataDir = data.Groups[1].Value, ExePath = exe.Success ? exe.Groups[1].Value : "" } : null;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException) { App.Log("ServerLink.Find", ex); return null; }
        }

        public string MachinePath => MachineSettings.PathIn(DataDir);
        public string LogsFolder => Path.Combine(DataDir, "logs");
        public bool HasCertificate => File.Exists(Path.Combine(DataDir, "server.pfx"));
        public ServerStatus ReadStatus() => ServerStatus.Read(DataDir);
        public JsonObject ReadMachine() => ServerConfig.Read(DataDir);

        /// <summary>True when the service is running; null when it cannot be asked (a test folder without a service).</summary>
        public bool? IsRunning
        {
            get
            {
                if (_isTest) return ProcessAlive(ReadStatus()?.Pid ?? 0);
                try { using (var service = new ServiceController(ServiceName)) return service.Status == ServiceControllerStatus.Running; }
                catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception) { return null; }
            }
        }

        static bool ProcessAlive(int pid)
        {
            if (pid <= 0) return false;
            try { using (var process = Process.GetProcessById(pid)) return !process.HasExited; }
            catch (ArgumentException) { return false; }
        }

        /// <summary>The settings saved after the server last started, so it does not use them yet.</summary>
        public bool WaitingForRestart
        {
            get
            {
                var status = ReadStatus();
                return status != null && File.Exists(MachinePath) && File.GetLastWriteTimeUtc(MachinePath) > status.StartedUtc;
            }
        }

        /// <summary>What the server must get from the app, with the paths as they really are on this computer.</summary>
        public static ServerConfigSource SourceFrom(Config config)
        {
            var machine = MachineSettings.Load();
            var tools = string.IsNullOrWhiteSpace(config.Audio?.ToolsFolder) ? AudioTools.DefaultToolsFolder(Config.Dir) : config.Audio.ToolsFolder;
            return new ServerConfigSource
            {
                InboxFolder = Config.InboxPath,
                IndexFolder = IndexService.Effective(config.IndexFolder),
                SharedFolder = machine.SharedFolder ?? "",
                Roots = machine.Roots,
                DownloadOnlineFiles = machine.DownloadOnlineFiles,
                NamesFirst = machine.NamesFirst,
                LaminaPdfText = machine.LaminaPdfText,
                Ai = config.Ai,
                ToolsFolder = Directory.Exists(tools) ? tools : "",
                VerifyFolder = IntegrityStore.Folder,
                MarkdownCss = config.MarkdownCss ?? "",
                Bases = config.SharedBases,
                BaseNames = config.SharedBases.Select(b => new { b, name = BaseNaming.Lookup(config.BaseNames, b) }).Where(x => x.name != null).ToDictionary(x => x.b, x => x.name, StringComparer.OrdinalIgnoreCase),
                LocalBases = config.LocalBases.Select(b => new LocalBase { Path = b.Path, Name = b.Name }).ToList(),
            };
        }

        /// <summary>The differences of settings, plus the key the chosen AI provider needs when the server does not have it.</summary>
        public List<ServerConfigChange> Differences(Config config)
        {
            var changes = ServerConfig.Differences(ReadMachine(), SourceFrom(config));
            changes.AddRange(ServerStyles.Differences(DataDir, FeedsService.AllCss()));
            var needed = AiSetup.SecretFor(config.Ai?.Provider);
            if (config.Ai?.Provider != Scrinium.Ai.LlmClientFactory.LmStudio && !File.Exists(SecretPath(needed)))
                changes.Add(new ServerConfigChange { Label = "Clave de " + config.Ai?.Provider, From = "el servidor no la tiene", To = "cópiala con la casilla de esta pestaña" });
            return changes;
        }

        string SecretPath(string name) => Path.Combine(DataDir, "secrets", name);

        /// <summary>Hands the app's AI keys to the server, in the plain files its secret store reads. Returns how many.</summary>
        public int CopySecrets(SecretStore store)
        {
            var copied = 0;
            foreach (var name in SecretNamesToCopy)
            {
                var value = store.Get(name);
                if (string.IsNullOrEmpty(value)) continue;
                Directory.CreateDirectory(Path.Combine(DataDir, "secrets"));
                File.WriteAllText(SecretPath(name), value, new UTF8Encoding(false));
                copied++;
            }
            return copied;
        }

        /// <summary>Writes the server's settings and restarts it. Returns the sentence to show; it never throws for what the person can act on.</summary>
        public async Task<(bool Ok, string Message)> ApplyAsync(JsonObject machine, bool portChanged, int port)
        {
            var styles = CopyStyles();
            var result = await WriteAndRestartAsync(machine, portChanged, port);
            return (result.Ok, result.Message + styles);
        }

        /// <summary>The feed style sheets. Not being able to is no reason to stop the rest, so it only returns what to add to the sentence.</summary>
        string CopyStyles()
        {
            try
            {
                var copied = ServerStyles.Copy(DataDir, FeedsService.AllCss());
                if (copied == 0) return "";
                AppLog.Info("Servidor: estilos copiados: " + copied);
                return " Estilos copiados: " + copied + ".";
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
            {
                AppLog.Warn("Servidor: no se pudieron copiar los estilos", ex);
                return " Los estilos no se han copiado: " + ex.Message;
            }
        }

        async Task<(bool Ok, string Message)> WriteAndRestartAsync(JsonObject machine, bool portChanged, int port)
        {
            try
            {
                ServerConfig.Write(DataDir, machine);
                AppLog.Info("Servidor: configuración copiada a " + MachinePath);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
            {
                // Installed by another user: only an administrator can write there
                AppLog.Warn("Servidor: no se pudo escribir " + MachinePath + " sin permisos de administrador", ex);
                var temp = Path.Combine(Config.Dir, "temp", "server-machine-" + Guid.NewGuid().ToString("N") + ".json");
                Directory.CreateDirectory(Path.GetDirectoryName(temp));
                File.WriteAllText(temp, machine.ToJsonString(ServerConfig.Indented), new UTF8Encoding(false));
                try { return await ElevatedAsync("copy /y \"" + temp + "\" \"" + MachinePath + "\" >nul && " + RestartCommand(portChanged, port)); }
                finally { try { File.Delete(temp); } catch (IOException) { } }
            }
            // A new port needs the firewall too, and that is an administrator's
            return portChanged ? await ElevatedAsync(RestartCommand(true, port)) : await RestartAsync();
        }

        /// <summary>Asks a running service to restart itself; anything else goes through UAC.</summary>
        public async Task<(bool Ok, string Message)> RestartAsync()
        {
            if (_isTest) return (false, "Carpeta de prueba: no hay servicio que reiniciar.");
            var status = ReadStatus();
            if (IsRunning != true || status == null || !status.RunsAsService) return await ElevatedAsync(RestartCommand(false, 0));

            var asked = DateTime.UtcNow;
            File.WriteAllText(Path.Combine(DataDir, ServerStatus.RestartRequestFile), "");
            AppLog.Info("Servidor: reinicio pedido al servicio");
            for (var i = 0; i < 90; i++) // stopping waits up to 20 s for the jobs in progress
            {
                await Task.Delay(1000);
                var now = ReadStatus();
                if (now == null) continue;
                if (now.RestartRefusedUtc > asked) return (false, "El servidor no se ha reiniciado: " + now.RestartRefused + " Sigue funcionando con la configuración anterior.");
                if (now.StartedUtc > asked && IsRunning == true) { AppLog.Info("Servidor: reiniciado"); return (true, "Servidor reiniciado con la configuración nueva."); }
            }
            AppLog.Warn("Servidor: no ha vuelto a arrancar tras pedir el reinicio");
            return (false, IsRunning == true
                ? "El servidor no ha atendido la petición (quizá es una versión anterior): pulsa «Reiniciar el servicio» otra vez o actualízalo con el instalador."
                : "El servidor no ha vuelto a arrancar: mira su registro. Lo más probable es que algo de la configuración no le sirva (puerto ocupado, carpeta inexistente…).");
        }

        static string RestartCommand(bool portChanged, int port)
        {
            var firewall = portChanged ? "netsh advfirewall firewall set rule name=\"" + FirewallRule + "\" new localport=" + port + " >nul & " : "";
            return firewall + "net stop " + ServiceName + " >nul & net start " + ServiceName + " >nul";
        }

        /// <summary>Runs a command as administrator: this is what makes the UAC window appear. The last command's result is the result.</summary>
        async Task<(bool Ok, string Message)> ElevatedAsync(string command)
        {
            if (_isTest) return (false, "Carpeta de prueba: no se pide permiso de administrador.");
            try
            {
                var start = new ProcessStartInfo("cmd.exe", "/c \"" + command + "\"") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                using (var process = Process.Start(start))
                {
                    await process.WaitForExitAsync();
                    AppLog.Info("Servidor: orden con permisos de administrador, código " + process.ExitCode);
                    return process.ExitCode == 0 && IsRunning == true
                        ? (true, "Servidor reiniciado con la configuración nueva.")
                        : (false, "El servicio no ha arrancado (código " + process.ExitCode + "): mira su registro.");
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // the person said no in the UAC window
            {
                return (false, "Has cancelado el permiso de administrador: el servidor no se ha reiniciado.");
            }
            catch (Win32Exception ex)
            {
                AppLog.Error("Servidor: no se pudo pedir permiso de administrador", ex);
                return (false, "No se pudo reiniciar el servicio: " + ex.Message);
            }
        }
    }
}
