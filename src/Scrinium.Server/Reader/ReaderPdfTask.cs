using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Feeds;

namespace Scrinium.Server.Reader;

/// <summary>Turns an article's HTML into a PDF, here or through another process.</summary>
interface IReaderPdfRenderer : IAsyncDisposable
{
    Task RenderAsync(string html, string outputPath, PdfProfile profile, string headerText, CancellationToken ct);
}

/// <summary>
/// Edge closes at once under the SYSTEM account the service runs as, with its sandbox or without it. So the service hands each PDF to «scrinium-server pdf-worker», started through a scheduled
/// task that runs as a person's account without storing a password. They talk through a folder inside the data folder: a request, then the PDF and a mark that says how it went. The
/// worker takes no paths from a request, only ids it checks, and writes only into that folder; the service moves the finished PDF to the Inbox.
/// </summary>
static class ReaderPdfSpool
{
    public static string Folder(string dataDir) => Path.Combine(dataDir, "pdf-spool");

    public static readonly Regex RequestName = new(@"^[0-9a-f]{32}\.json$", RegexOptions.Compiled);

    public sealed class Request
    {
        public PdfProfile Profile { get; set; }
        public string Header { get; set; }
    }

    /// <summary>One task per data folder, so a test installation has its own.</summary>
    public static string TaskName(string dataDir)
    {
        var key = Encoding.UTF8.GetBytes(Path.GetFullPath(dataDir).TrimEnd('\\', '/').ToLowerInvariant());
        return "ScriniumPdf-" + Convert.ToHexString(SHA256.HashData(key))[..8].ToLowerInvariant();
    }

    internal static string TaskXml(string user, string executable, string dataDir)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var document = new XDocument(new XDeclaration("1.0", "UTF-16", null), new XElement(ns + "Task", new XAttribute("version", "1.2"),
            new XElement(ns + "RegistrationInfo", new XElement(ns + "Description", "Genera los PDF del lector de Scrinium Server, que el servicio no puede generar con su cuenta.")),
            new XElement(ns + "Principals", new XElement(ns + "Principal", new XAttribute("id", "Author"),
                new XElement(ns + "UserId", user), new XElement(ns + "LogonType", "S4U"), new XElement(ns + "RunLevel", "LeastPrivilege"))),
            new XElement(ns + "Settings",
                new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"), new XElement(ns + "DisallowStartIfOnBatteries", "false"), new XElement(ns + "StopIfGoingOnBatteries", "false"),
                new XElement(ns + "AllowHardTerminate", "true"), new XElement(ns + "StartWhenAvailable", "false"), new XElement(ns + "RunOnlyIfNetworkAvailable", "false"),
                new XElement(ns + "AllowStartOnDemand", "true"), new XElement(ns + "Enabled", "true"), new XElement(ns + "Hidden", "false"), new XElement(ns + "RunOnlyIfIdle", "false"),
                new XElement(ns + "ExecutionTimeLimit", "PT1H"), new XElement(ns + "Priority", "7")),
            new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(ns + "Exec", new XElement(ns + "Command", executable), new XElement(ns + "Arguments", "--data \"" + dataDir + "\" pdf-worker")))));
        using var writer = new StringWriter();
        document.Save(writer);
        return writer.ToString();
    }

    /// <summary>«pdf-task»: creates or removes the task. Needs an administrator's console.</summary>
    public static int InstallTask(string dataDir, string user, bool remove)
    {
        if (!OperatingSystem.IsWindows()) { Console.Error.WriteLine("Esta orden solo hace falta en Windows: en los demás sistemas el servidor genera el PDF él mismo."); return 2; }
        var name = TaskName(dataDir);
        if (remove)
        {
            Run(new[] { "/Delete", "/TN", name, "/F" });
            Console.WriteLine("Tarea " + name + " quitada.");
            return 0;
        }
        user = string.IsNullOrWhiteSpace(user) ? System.Security.Principal.WindowsIdentity.GetCurrent().Name : user;
        if (user.EndsWith("\\SYSTEM", StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("Tiene que ser una cuenta de persona: Edge no funciona con SYSTEM. Indícala con --user."); return 2; }
        Directory.CreateDirectory(Folder(dataDir));
        var definition = Path.Combine(Path.GetTempPath(), name + ".xml");
        try
        {
            File.WriteAllText(definition, TaskXml(user, Environment.ProcessPath, Path.GetFullPath(dataDir)), Encoding.Unicode);
            var (code, said) = Run(new[] { "/Create", "/TN", name, "/XML", definition, "/F" });
            if (code != 0) { Console.Error.WriteLine("No se pudo crear la tarea (¿consola de administrador?): " + said); return 1; }
        }
        finally { File.Delete(definition); }
        Console.WriteLine("Tarea " + name + " creada: los PDF del lector se generarán con la cuenta " + user + ", sin guardar su contraseña.");
        return 0;
    }

    public static (int Code, string Said) Run(IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, (error.Result + " " + output.Result).Trim());
    }
}

/// <summary>The service's side: leaves the request, wakes the task, waits for the answer and takes the PDF.</summary>
sealed class TaskPdfRenderer : IReaderPdfRenderer
{
    readonly string _folder;
    readonly Action _wake;
    readonly TimeSpan _wait;
    static readonly TimeSpan WakeAgain = TimeSpan.FromSeconds(15);
    static readonly TimeSpan OldLeftovers = TimeSpan.FromDays(1);

    /// <param name="wake">Starts the worker if it is not running; throws when it cannot.</param>
    public TaskPdfRenderer(string dataDir, Action wake = null, TimeSpan? wait = null)
    {
        _folder = ReaderPdfSpool.Folder(dataDir);
        _wake = wake ?? (() =>
        {
            var name = ReaderPdfSpool.TaskName(dataDir);
            var (code, _) = ReaderPdfSpool.Run(new[] { "/Run", "/TN", name });
            if (code != 0) throw new InvalidOperationException("Falta la tarea que genera los PDF. Créala una vez, como administrador, con: scrinium-server --data \"" + dataDir + "\" pdf-task");
        });
        _wait = wait ?? TimeSpan.FromMinutes(3);
    }

    public async Task RenderAsync(string html, string outputPath, PdfProfile profile, string headerText, CancellationToken ct)
    {
        Directory.CreateDirectory(_folder);
        ClearOld();
        var id = Guid.NewGuid().ToString("N");
        string Part(string extension) => Path.Combine(_folder, id + extension);
        try
        {
            await File.WriteAllTextAsync(Part(".html"), html, new UTF8Encoding(false), ct).ConfigureAwait(false);
            // The request appears in one step, once all of it is there
            await File.WriteAllTextAsync(Part(".tmp"), JsonSerializer.Serialize(new ReaderPdfSpool.Request { Profile = profile, Header = headerText }), new UTF8Encoding(false), ct).ConfigureAwait(false);
            File.Move(Part(".tmp"), Part(".json"));

            var deadline = DateTime.UtcNow + _wait;
            var nextWake = DateTime.MinValue;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (File.Exists(Part(".ok")))
                {
                    var staging = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPath)), "~" + id + ".tmp");
                    try
                    {
                        File.Copy(Part(".pdf"), staging);
                        File.Move(staging, outputPath);
                    }
                    finally { if (File.Exists(staging)) File.Delete(staging); }
                    return;
                }
                if (File.Exists(Part(".error"))) throw new InvalidOperationException(await File.ReadAllTextAsync(Part(".error"), ct).ConfigureAwait(false));
                if (DateTime.UtcNow > deadline) throw new InvalidOperationException("La tarea que genera los PDF no respondió a tiempo.");
                // Again now and then: the worker may have been on its way out when this request arrived
                if (DateTime.UtcNow >= nextWake) { _wake(); nextWake = DateTime.UtcNow + WakeAgain; }
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            foreach (var extension in new[] { ".html", ".tmp", ".json", ".working", ".pdf", ".ok", ".error" })
            {
                try { if (File.Exists(Part(extension))) File.Delete(Part(extension)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    void ClearOld()
    {
        foreach (var file in Directory.GetFiles(_folder))
        {
            try { if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > OldLeftovers) File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>The other side, «scrinium-server pdf-worker»: makes the PDFs waiting in the folder with this account's browser, and ends after a while with nothing to do so the browser's memory goes back.</summary>
static class ReaderPdfWorker
{
    static readonly TimeSpan DefaultIdle = TimeSpan.FromSeconds(45);

    public static async Task<int> RunAsync(string dataDir, string browserPath, CancellationToken ct, TimeSpan? idle = null)
    {
        var folder = ReaderPdfSpool.Folder(dataDir);
        Directory.CreateDirectory(folder);
        var lastWork = DateTime.UtcNow;
        var limit = idle ?? DefaultIdle;
        ReaderPdf renderer = null;
        try
        {
            while (!ct.IsCancellationRequested && DateTime.UtcNow - lastWork < limit)
            {
                var requests = Directory.GetFiles(folder, "*.json").Where(f => ReaderPdfSpool.RequestName.IsMatch(Path.GetFileName(f))).ToList();
                if (requests.Count == 0)
                {
                    try { await Task.Delay(250, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                    continue;
                }
                foreach (var request in requests)
                {
                    if (browserPath == null) { Answer(request, ".error", "Este equipo no tiene Edge, Chrome ni Chromium para generar PDF."); continue; }
                    renderer ??= new ReaderPdf(dataDir, browserPath);
                    await HandleAsync(request, renderer, ct).ConfigureAwait(false);
                    // A browser that failed may be left in a bad state: the next request opens another
                    if (File.Exists(Path.ChangeExtension(request, ".error"))) { await renderer.DisposeAsync().ConfigureAwait(false); renderer = null; }
                }
                lastWork = DateTime.UtcNow;
            }
        }
        finally { if (renderer != null) await renderer.DisposeAsync().ConfigureAwait(false); }
        return 0;
    }

    static void Answer(string request, string extension, string text)
    {
        var mark = Path.ChangeExtension(request, extension);
        File.WriteAllText(mark + ".tmp", text, new UTF8Encoding(false));
        File.Move(mark + ".tmp", mark);
        File.Delete(request);
    }

    static async Task HandleAsync(string request, ReaderPdf renderer, CancellationToken ct)
    {
        var working = Path.ChangeExtension(request, ".working");
        try { File.Move(request, working); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException) { return; } // somebody else took it
        var pdf = Path.ChangeExtension(request, ".pdf");
        try
        {
            var asked = JsonSerializer.Deserialize<ReaderPdfSpool.Request>(await File.ReadAllTextAsync(working, ct).ConfigureAwait(false));
            var html = await File.ReadAllTextAsync(Path.ChangeExtension(request, ".html"), ct).ConfigureAwait(false);
            await renderer.RenderAsync(html, pdf, asked.Profile ?? new PdfProfile(), asked.Header, ct).ConfigureAwait(false);
            Answer(working, ".ok", "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            PlatformServices.Log.Warn("PDF: no se pudo generar", ex);
            Answer(working, ".error", ex.Message);
        }
    }
}
