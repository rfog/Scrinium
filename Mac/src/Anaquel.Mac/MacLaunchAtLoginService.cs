using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace Anaquel.Mac;

internal static class MacLaunchAtLoginService
{
    private const string Label = "com.rfog.Scrinium";
    private static readonly string LaunchAgentsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents");
    private static string PlistPath => Path.Combine(LaunchAgentsDirectory, Label + ".plist");

    /// <summary>The normal profile; a login item for it does not name it, so Anaquel starts at login as from Finder.</summary>
    internal static string DefaultDataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Scrinium");

    // A variable that names the normal profile (what the login item of earlier versions set) is not a test profile
    internal static bool CanConfigure(bool isMacOs, string? dataDirectoryOverride, string appBaseDirectory, string? executablePath) =>
        isMacOs && (string.IsNullOrWhiteSpace(dataDirectoryOverride) || PathSemantics.PathsEqual(Path.GetFullPath(dataDirectoryOverride), DefaultDataDirectory)) &&
        MacNotificationService.IsAppBundleDirectory(appBaseDirectory) && executablePath is not null &&
        IsBundleExecutable(executablePath, appBaseDirectory);

    internal static bool IsBundleExecutable(string executablePath, string appBaseDirectory)
    {
        try
        {
            var executable = Path.GetFullPath(executablePath);
            var baseDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appBaseDirectory));
            return File.Exists(executable) &&
                PathSemantics.PathsEqual(Path.GetDirectoryName(executable) ?? "", baseDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    public static string BuildPlist(string executablePath, string workingDirectory, string dataDirectory)
    {
        var environment = new XElement("dict");
        AddKeyValue(environment, "SCRINIUM_MAC_DATA_DIR", new XElement("string", Path.GetFullPath(dataDirectory)));
        var settings = new XElement("dict");
        AddKeyValue(settings, "Label", new XElement("string", Label));
        AddKeyValue(settings, "ProgramArguments", new XElement("array",
            new XElement("string", Path.GetFullPath(executablePath)),
            new XElement("string", "--background")));
        AddKeyValue(settings, "WorkingDirectory", new XElement("string", Path.GetFullPath(workingDirectory)));
        AddKeyValue(settings, "RunAtLoad", new XElement("true"));
        if (!PathSemantics.PathsEqual(Path.GetFullPath(dataDirectory), DefaultDataDirectory))
            AddKeyValue(settings, "EnvironmentVariables", environment);
        var plist = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement("plist", new XAttribute("version", "1.0"), settings));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + plist.ToString(SaveOptions.DisableFormatting);
    }

    public static async Task ApplyAsync(bool enabled, string executablePath, string workingDirectory, string dataDirectory)
    {
        if (enabled && (!MacNotificationService.IsAppBundleDirectory(workingDirectory) ||
                        !IsBundleExecutable(executablePath, workingDirectory)))
            throw new InvalidOperationException("El inicio de sesión solo puede registrar el ejecutable incluido en el bundle normal de ScriniumMac.");
        await ApplyAsync(enabled, executablePath, workingDirectory, dataDirectory, LaunchAgentsDirectory, "/bin/launchctl").ConfigureAwait(false);
    }

    internal static async Task ApplyAsync(bool enabled, string executablePath, string workingDirectory, string dataDirectory,
        string launchAgentsDirectory, string launchctlExecutable)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("El inicio de sesión automático solo está disponible en macOS.");
        var fullLaunchAgentsDirectory = Path.GetFullPath(launchAgentsDirectory);
        var plistPath = Path.Combine(fullLaunchAgentsDirectory, Label + ".plist");
        if (enabled)
        {
            if (!File.Exists(executablePath)) throw new FileNotFoundException("No se encuentra el ejecutable actual de Anaquel.", executablePath);
            Directory.CreateDirectory(fullLaunchAgentsDirectory);
            var content = BuildPlist(executablePath, workingDirectory, dataDirectory);
            var temp = plistPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, content, new UTF8Encoding(false));
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.Move(temp, plistPath, overwrite: true);
            }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }

            var domain = "gui/" + geteuid().ToString(System.Globalization.CultureInfo.InvariantCulture);
            _ = await RunLaunchctlAsync(launchctlExecutable, "bootout", domain, plistPath, ignoreFailure: true).ConfigureAwait(false);
            try { await RunLaunchctlAsync(launchctlExecutable, "bootstrap", domain, plistPath).ConfigureAwait(false); }
            catch
            {
                _ = await RunLaunchctlAsync(launchctlExecutable, "bootout", domain, plistPath, ignoreFailure: true).ConfigureAwait(false);
                try { if (File.Exists(plistPath)) File.Delete(plistPath); } catch (IOException) { }
                throw;
            }
            return;
        }

        if (File.Exists(plistPath))
        {
            var domain = "gui/" + geteuid().ToString(System.Globalization.CultureInfo.InvariantCulture);
            _ = await RunLaunchctlAsync(launchctlExecutable, "bootout", domain, plistPath, ignoreFailure: true).ConfigureAwait(false);
            File.Delete(plistPath);
        }
    }

    private static void AddKeyValue(XElement dictionary, string key, XElement value) => dictionary.Add(new XElement("key", key), value);

    private static async Task<bool> RunLaunchctlAsync(string executablePath, string verb, string domain, string plist, bool ignoreFailure = false)
    {
        var start = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false, false),
            StandardErrorEncoding = new UTF8Encoding(false, false),
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(verb);
        start.ArgumentList.Add(domain);
        start.ArgumentList.Add(plist);
        var result = await RunProcessAsync(start, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (result.ExitCode == 0 || ignoreFailure) return result.ExitCode == 0;
        throw new InvalidOperationException("launchctl " + verb + " falló: " + result.StandardError.Trim() + " " + result.StandardOutput.Trim());
    }

    internal static async Task<LaunchAgentCommandResult> RunProcessAsync(ProcessStartInfo start, TimeSpan timeout)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar launchctl.");
        using var timeoutSource = new CancellationTokenSource(timeout);
        var stdout = process.StandardOutput.ReadToEndAsync(timeoutSource.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeoutSource.Token);
        try { await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await process.WaitForExitAsync(cleanupTimeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            try { await Task.WhenAll(stdout, stderr).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
            throw new TimeoutException($"launchctl no respondió en {timeout.TotalSeconds:0} segundos.");
        }
        return new LaunchAgentCommandResult(process.ExitCode,
            await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint geteuid();
}

internal sealed record LaunchAgentCommandResult(int ExitCode, string StandardOutput, string StandardError);
