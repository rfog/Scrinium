using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Remote;
using Scrinium.Search;

namespace Scrinium.Server;

/// <summary>
/// scrinium-server: the web interface and the indexes of a Scrinium installation without a window, to run on an always-on computer (a Windows service, a Linux
/// unit, a container). One data folder holds machine.json (shared folder, path aliases, web settings), the indexes, the Inbox and the logs.
/// </summary>
static class Program
{
    const string Usage = @"scrinium-server [--data CARPETA] [--verbose] ORDEN

  run [--port N] [--lan] [--publish NOMBRE]...   Sirve la web (Ctrl+C para parar). Sin --lan solo escucha en este equipo.
  index [--rebuild] [NOMBRE]...                  Crea o actualiza los índices (todos si no se indica ninguno).
  password                                       Define la contraseña de la web (solo se guarda su hash).
  token [--remove]                               Crea la clave de subida para atajos y extensiones (se muestra una vez).
  cert [--ca FICHERO.pfx | --new-ca] [--names a,b]   Crea o renueva el certificado HTTPS (server.pfx) y deja ca.cer para los dispositivos.
  secret NOMBRE                                  Guarda una clave (gemini-key, claude-key, lmstudio-token) leyéndola de la entrada.
  status                                         Muestra la configuración y los índices.
  pdf-task [--user CUENTA] [--remove]            Windows, como administrador: crea la tarea que genera los PDF del lector con una cuenta de persona, sin guardar su contraseña.
  pdf-worker                                     Genera los PDF pendientes del lector (lo lanza esa tarea).
  restart-service                                Para y arranca el servicio de esta carpeta de datos (lo lanza el propio servicio cuando se lo pide la aplicación).

La carpeta de datos es --data, la variable SCRINIUM_SERVER_DATA o ~/.ScriniumServer. machine.json lleva «SharedFolder», «Roots» y «Web»
(PublishedIndexes, AllowDownloads, AllowUploads, AllowInbox, Https…); sin carpeta compartida, la lista «Bases» de machine.json.";

    static async Task<int> Main(string[] args)
    {
#if WINDOWS
        if (args.Length == 1 && args[0] == DrawingProcess.Argument) { Scrinium.Drawing.WindowsPdf.Serve(); return 0; } // opened by PdfRasterizer
#endif
        var list = args.ToList();
        string Take(string name)
        {
            var at = list.IndexOf(name);
            if (at < 0 || at + 1 >= list.Count) return null;
            var value = list[at + 1];
            list.RemoveRange(at, 2);
            return value;
        }
        bool Flag(string name) => list.Remove(name);
        List<string> TakeAll(string name)
        {
            var all = new List<string>();
            for (var value = Take(name); value != null; value = Take(name)) all.Add(value);
            return all;
        }

        var data = Take("--data") ?? Environment.GetEnvironmentVariable("SCRINIUM_SERVER_DATA")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ScriniumServer");
        data = Path.GetFullPath(data);
        var verbose = Flag("--verbose");
        var port = Take("--port");
        var lan = Flag("--lan");
        var publish = TakeAll("--publish");
        var rebuild = Flag("--rebuild");
        var remove = Flag("--remove");
        var caFile = Take("--ca");
        var newCa = Flag("--new-ca");
        var certNames = Take("--names");
        var taskUser = Take("--user");
        if (list.Count == 0 || list[0] is "-h" or "--help" or "help") { Console.WriteLine(Usage); return list.Count == 0 ? 2 : 0; }

        Directory.CreateDirectory(data);
        PlatformServices.Paths = new ServerPaths(data);
        PlatformServices.Log = new ServerLog(data, verbose);
        PlatformServices.Secrets = new FileSecretStore(data);
        PlatformServices.RecycleBin = new TrashFolder(data);
        if (list[0] == "restart-service") return OperatingSystem.IsWindows() ? WindowsService.Restart(data) : 2;
        if (list[0] == "pdf-task") return Reader.ReaderPdfSpool.InstallTask(data, taskUser, remove);
        if (list[0] == "pdf-worker")
        {
            var extra = MachineSettings.Load(data).Extra;
            var configured = extra != null && extra.TryGetValue("Browser", out var chosen) && chosen.ValueKind == System.Text.Json.JsonValueKind.String ? chosen.GetString() : null;
            return await Reader.ReaderPdfWorker.RunAsync(data, Reader.ReaderPdf.FindBrowser(configured), CancellationToken.None);
        }
        var context = new ServerContext(data);
        Directory.CreateDirectory(context.InboxPath);
        if (context.Machine.LoadError != null) { Console.Error.WriteLine("machine.json no se puede leer: " + context.Machine.LoadError); return 1; }

        var cancel = new CancellationTokenSource(); // not disposed: the exit handler may still call Cancel
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { cancel.Cancel(); } catch (ObjectDisposedException) { } };

        switch (list[0])
        {
            case "run":
                if (OperatingSystem.IsWindows() && WindowsService.IsServiceProcess) return WindowsService.Host(token => RunAsync(context, port, lan, publish, token));
                return await RunAsync(context, port, lan, publish, cancel.Token);
            case "index": return await IndexAsync(context, list.Skip(1).ToList(), rebuild, cancel.Token);
            case "password": return SetPassword(context);
            case "token": return MakeToken(context, remove);
            case "status": return Status(context);
            case "secret": return SetSecret(list.Skip(1).ToList());
            case "cert": return MakeCertificate(context, caFile, newCa, certNames);
            default: Console.Error.WriteLine("Orden desconocida: " + list[0]); Console.Error.WriteLine(Usage); return 2;
        }
    }

    static async Task<int> RunAsync(ServerContext context, string portOption, bool lanOption, List<string> publish, CancellationToken ct)
    {
        var web = context.Machine.Web ?? new WebSettings();
        if (publish.Count > 0) web.PublishedIndexes = publish;
        context.Machine.Web = web;
        var port = portOption != null && int.TryParse(portOption, out var parsed) ? parsed : web.Port;
        var lan = lanOption || web.Lan;

        if (context.PasswordHash.Length == 0 && context.UploadTokenHash.Length == 0)
            Console.Error.WriteLine("Aviso: no hay contraseña ni clave de subida, así que nadie podrá entrar. Ejecuta «password» o «token».");
        if ((web.PublishedIndexes ?? new()).Count == 0 && !web.AllowUploads && !web.AllowInbox)
        { Console.Error.WriteLine("No hay nada que publicar: pon «Web.PublishedIndexes» en machine.json o usa --publish NOMBRE. Nada se publica por defecto."); return 2; }

        X509Certificate2 certificate = null, ca = null;
        if (web.Https)
        {
            try { ServerCertificates.RenewIfNeeded(context.DataDir); }
            catch (Exception ex) { Console.Error.WriteLine("No se pudo renovar el certificado: " + ex.Message); }
            var pfx = Path.Combine(context.DataDir, "server.pfx");
            if (!File.Exists(pfx)) { Console.Error.WriteLine("Está marcado HTTPS pero falta " + pfx + " (certificado del servidor, firmado por tu autoridad). No se sirve sin cifrar."); return 1; }
            var password = Environment.GetEnvironmentVariable("SCRINIUM_PFX_PASSWORD") ?? PlatformServices.Secrets.Get("server-pfx-password") ?? "";
            try { certificate = X509CertificateLoader.LoadPkcs12FromFile(pfx, password); }
            catch (Exception ex) { Console.Error.WriteLine("No se pudo abrir el certificado: " + ex.Message); return 1; }
            var caFile = Path.Combine(context.DataDir, "ca.cer");
            if (File.Exists(caFile)) ca = X509CertificateLoader.LoadCertificateFromFile(caFile);
        }

        var backend = new ServerBackend(context, ca);
        var pdfjs = Path.Combine(AppContext.BaseDirectory, "pdfjs");
        if (Directory.Exists(pdfjs)) backend.PdfViewerFolder = pdfjs;

        using var server = new WebServer(backend) { Log = m => PlatformServices.Log.Info(m), SessionFile = Path.Combine(context.DataDir, "web-sessions.json") };
        try { server.Start(lan, port, certificate); }
        catch (Exception ex) { Console.Error.WriteLine("No se pudo abrir el puerto " + port + ": " + ex.Message); return 1; }

        var scheme = certificate == null ? "http" : "https";
        Console.WriteLine("Servidor: " + scheme + "://" + (lan ? LocalAddress() : "localhost") + ":" + port + (lan ? "  (red local)" : "  (solo este equipo)"));
        Console.WriteLine("Publicado: " + (backend.PublishedIndexes().Count == 0 ? "(ningún índice listo)" : string.Join(", ", backend.PublishedIndexes())) +
            (web.AllowDownloads ? "  [descargas]" : "") + (web.AllowUploads ? "  [subidas]" : "") + (web.AllowInbox ? "  [Inbox]" : "") + ". Ctrl+C para parar.");
        PlatformServices.Log.Info("Servidor iniciado en el puerto " + port);
        if (context.CloudFallback)
        {
            var cloud = AiClientFactory.OnlineLabel(context.Ai(), context.OnlineSecret);
            if (cloud != null) PlatformServices.Log.Info("IA: si LM Studio no responde, se usa el modelo online de respaldo (" + cloud + ")");
            else PlatformServices.Log.Warn("IA: el respaldo en la nube está activado, pero el servidor no tiene la clave de Gemini ni de Claude: no se usará");
        }
        ServerRestart.Started(context.DataDir, web, port, lan);
        var restart = WindowsService.IsServiceProcess ? ServerRestart.WatchAsync(context.DataDir, ct) : Task.CompletedTask;
        var reader = context.Reader.RunAsync(ct);
        var podcasts = context.Podcasts.RunAsync(ct);
        var semantic = context.Semantic.RunAsync(ct);
        try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
        await restart;
        await reader;
        await podcasts;
        await semantic;
        PlatformServices.Log.Info("Servidor parado");
        return 0;
    }

    static async Task<int> IndexAsync(ServerContext context, List<string> names, bool rebuild, CancellationToken ct)
    {
        var all = context.Catalog.Definitions();
        var chosen = names.Count == 0 ? all.ToList() : all.Where(d => names.Contains(d.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        var missing = names.Where(n => !all.Any(d => string.Equals(d.Name, n, StringComparison.OrdinalIgnoreCase))).ToList();
        if (missing.Count > 0) { Console.Error.WriteLine("No hay ninguna base con ese nombre: " + string.Join(", ", missing)); return 2; }
        if (context.Catalog.ReadOnly) { Console.Error.WriteLine("Los índices los escribe la aplicación de este equipo (IndexReadOnly en machine.json): no se actualizan desde aquí."); return 1; }
        if (!context.Catalog.TryBeginUpdate()) { Console.Error.WriteLine("Ya hay una actualización en curso."); return 1; }
        try
        {
            foreach (var definition in chosen)
            {
                if (!Directory.Exists(definition.BaseRoot)) { Console.Error.WriteLine(definition.Name + ": la carpeta no existe (" + definition.BaseRoot + ")"); continue; }
                Console.WriteLine(definition.Name + ": " + (rebuild ? "reconstruyendo…" : "actualizando…"));
                var result = await context.Catalog.UpdateAsync(definition, rebuild, null, ct);
                Console.WriteLine("  " + result);
            }
        }
        catch (OperationCanceledException) { Console.WriteLine("Cancelado: lo ya procesado queda guardado."); }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Console.Error.WriteLine("No se pudo escribir el índice (¿lo tiene abierto otro programa?): " + ex.Message);
            return 1;
        }
        finally { context.Catalog.EndUpdate(); }
        return 0;
    }

    /// <summary>cert: makes or renews the HTTPS certificate with the kept authority, importing one (--ca) or making a new one (--new-ca) when asked.</summary>
    static int MakeCertificate(ServerContext context, string caFile, bool newCa, string namesText)
    {
        var dataDir = context.DataDir;
        var extra = ServerCertificates.ParseNames(namesText, out var problem);
        if (extra == null) { Console.Error.WriteLine(problem); return 2; }
        if (caFile != null && newCa) { Console.Error.WriteLine("Usa --ca o --new-ca, no los dos."); return 2; }
        try
        {
            var newAuthority = false;
            if (caFile != null)
            {
                if (!File.Exists(caFile)) { Console.Error.WriteLine("No existe " + caFile); return 2; }
                var password = Environment.GetEnvironmentVariable("SCRINIUM_CA_PASSWORD");
                if (password == null)
                {
                    Console.Error.Write("Contraseña del fichero de la autoridad: ");
                    password = Console.ReadLine() ?? "";
                }
                ServerCertificates.ImportCa(dataDir, caFile, password);
                Console.WriteLine("Autoridad importada: los dispositivos que ya la tienen instalada seguirán confiando.");
            }
            else if (newCa)
            {
                ServerCertificates.CreateCa(dataDir);
                newAuthority = true;
                Console.WriteLine("Autoridad nueva creada: hay que instalar ca.cer otra vez en los dispositivos.");
            }
            else if (!ServerCertificates.HasCa(dataDir))
            {
                Console.Error.WriteLine("No hay autoridad guardada. Usa --ca FICHERO.pfx (la que ya tienen los dispositivos) o --new-ca (una nueva).");
                return 1;
            }

            var renewed = !newAuthority && caFile == null && File.Exists(ServerCertificates.ServerPfx(dataDir)) && extra.Count == 0 ? ServerCertificates.RenewIfNeeded(dataDir) : null;
            if (renewed == null && (newAuthority || caFile != null || extra.Count > 0 || !File.Exists(ServerCertificates.ServerPfx(dataDir))))
                ServerCertificates.Issue(dataDir, extra);
            else if (renewed == null) Console.WriteLine("El certificado del servidor está al día: no hace falta cambiar nada.");

            using var server = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(ServerCertificates.ServerPfx(dataDir),
                Environment.GetEnvironmentVariable("SCRINIUM_PFX_PASSWORD") ?? PlatformServices.Secrets.Get("server-pfx-password") ?? "");
            Console.WriteLine("Certificado del servidor: " + ServerCertificates.ServerPfx(dataDir) + " (válido hasta el " + server.NotAfter.ToString("dd/MM/yyyy") + ")");
            Console.WriteLine("Para los dispositivos: " + ServerCertificates.CaCer(dataDir));
            Console.WriteLine("Pon «Https»: true en «Web» de machine.json para servir por HTTPS.");
            return 0;
        }
        catch (InvalidOperationException ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    static int SetPassword(ServerContext context)
    {
        string Ask(string prompt)
        {
            Console.Error.Write(prompt);
            if (Console.IsInputRedirected) return Console.In.ReadLine() ?? "";
            var typed = new System.Text.StringBuilder();
            ConsoleKeyInfo key;
            while ((key = Console.ReadKey(true)).Key != ConsoleKey.Enter)
            {
                if (key.Key == ConsoleKey.Backspace) { if (typed.Length > 0) typed.Length--; }
                else if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
            }
            Console.Error.WriteLine();
            return typed.ToString();
        }
        var password = Ask("Contraseña nueva (mínimo 10 caracteres): ");
        if (password.Length < 10) { Console.Error.WriteLine("Demasiado corta: mínimo 10 caracteres."); return 2; }
        if (!Console.IsInputRedirected && Ask("Repítela: ") != password) { Console.Error.WriteLine("No coinciden."); return 2; }
        context.WritePrivate(context.PasswordFile, PasswordHasher.Hash(password));
        Console.WriteLine("Contraseña guardada (solo su hash) en " + context.PasswordFile);
        return 0;
    }

    static int MakeToken(ServerContext context, bool remove)
    {
        if (remove) { if (File.Exists(context.TokenFile)) File.Delete(context.TokenFile); Console.WriteLine("Clave de subida quitada."); return 0; }
        var token = UploadToken.Create();
        context.WritePrivate(context.TokenFile, UploadToken.Hash(token));
        Console.WriteLine("Clave de subida (guárdala: no se vuelve a mostrar; se usa como «Authorization: Bearer CLAVE»):");
        Console.WriteLine(token);
        return 0;
    }

    static int SetSecret(List<string> args)
    {
        if (args.Count != 1) { Console.Error.WriteLine("Uso: secret NOMBRE (gemini-key, claude-key o lmstudio-token); la clave se lee de la entrada."); return 2; }
        Console.Error.Write("Valor de " + args[0] + ": ");
        var value = (Console.In.ReadLine() ?? "").Trim();
        if (value.Length == 0) { Console.Error.WriteLine("Vacío: no se guarda nada."); return 2; }
        PlatformServices.Secrets.Set(args[0], value);
        Console.WriteLine("Guardada (solo este usuario puede leerla).");
        return 0;
    }

    static int Status(ServerContext context)
    {
        var web = context.Machine.Web ?? new WebSettings();
        Console.WriteLine("Datos:             " + context.DataDir);
        Console.WriteLine("Carpeta compartida: " + (string.IsNullOrWhiteSpace(context.Machine.SharedFolder) ? "(ninguna)" : context.Machine.SharedFolder));
        Console.WriteLine("Inbox:             " + context.InboxPath);
        Console.WriteLine("Índices:           " + context.Catalog.StorageFolder);
        Console.WriteLine("Web:               puerto " + web.Port + (web.Lan ? ", red local" : ", solo este equipo") + (web.Https ? ", HTTPS" : ", HTTP") +
            "; descargas " + (web.AllowDownloads ? "sí" : "no") + ", subidas " + (web.AllowUploads ? "sí" : "no") + ", Inbox " + (web.AllowInbox ? "sí" : "no"));
        Console.WriteLine("Contraseña:        " + (context.PasswordHash.Length > 0 ? "definida" : "NO definida") + "; clave de subida: " + (context.UploadTokenHash.Length > 0 ? "definida" : "no"));
        Console.WriteLine("Bases e índices:");
        foreach (var d in context.Catalog.Definitions())
        {
            var meta = context.Catalog.MetadataFor(d);
            var published = BaseNaming.IsNamed(d, web.PublishedIndexes ?? new());
            Console.WriteLine("  " + d.Name.PadRight(22) + (Directory.Exists(d.BaseRoot) ? "" : "[falta la carpeta] ") + (meta == null ? "sin índice" : "indexada") + (published ? "  (publicada)" : "") + "  " + d.BaseRoot);
        }
        return 0;
    }

    static string LocalAddress()
    {
        try
        {
            foreach (var address in Dns.GetHostEntry(Dns.GetHostName()).AddressList)
                if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address)) return address.ToString();
        }
        catch (SocketException) { }
        return "localhost";
    }
}
