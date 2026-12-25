using System.Diagnostics;
using System.Text;

namespace Anaquel.Mac;

internal static class MacOpenFileDiagnostics
{
    private const string LsofPath = "/usr/sbin/lsof";

    public static async Task<IReadOnlyList<string>> FindHoldersAsync(string path)
    {
        if (!OperatingSystem.IsMacOS() || !File.Exists(LsofPath)) return Array.Empty<string>();
        try
        {
            var fullPath = Path.GetFullPath(path);
            var start = new ProcessStartInfo(LsofPath)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false, false),
                StandardErrorEncoding = new UTF8Encoding(false, false),
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("-Fpc");
            start.ArgumentList.Add("--");
            start.ArgumentList.Add(fullPath);
            using var process = Process.Start(start);
            if (process is null) return Array.Empty<string>();

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                try { await process.WaitForExitAsync(cleanup.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                return Array.Empty<string>();
            }

            _ = await stderr.ConfigureAwait(false);
            if (process.ExitCode != 0) return Array.Empty<string>();
            return ParseOwners(await stdout.ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return Array.Empty<string>();
        }
    }

    internal static IReadOnlyList<string> ParseOwners(string output)
    {
        var owners = new List<string>();
        foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length < 2 || line[0] != 'c') continue;
            var name = line[1..].Trim();
            if (name.Length == 0 || owners.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            owners.Add(name);
            if (owners.Count == 5) break;
        }
        return owners;
    }
}
