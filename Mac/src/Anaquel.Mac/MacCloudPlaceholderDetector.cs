using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Anaquel.Mac;

/// <summary>Finds remote-only files from provider metadata and system dataless flags without reading their contents.</summary>
internal sealed class MacCloudPlaceholderDetector
{
    private const int BatchSize = 2048;
    private readonly string _dataDirectory;
    private readonly string _userHome;
    private readonly string _helperPath;
    private readonly string _sourcePath;
    private readonly string _swiftCompiler;
    private readonly SemaphoreSlim _compileLock = new(1, 1);

    public MacCloudPlaceholderDetector(string dataDirectory, string? userHome = null, string? swiftCompiler = null)
    {
        _dataDirectory = dataDirectory;
        _userHome = userHome ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _helperPath = Path.Combine(dataDirectory, "Tools", "AnaquelMacCloudMetadata");
        _sourcePath = Path.Combine(AppContext.BaseDirectory, "MacCloudMetadata.swift");
        _swiftCompiler = string.IsNullOrWhiteSpace(swiftCompiler) ? "xcrun" : swiftCompiler;
    }

    public IReadOnlySet<string> Find(IReadOnlyList<FileInfo> files, CancellationToken cancellationToken)
    {
        var empty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsMacOS() || files.Count == 0) return empty;
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Provider roots identify places where metadata must be inspected without
        // opening content. Other File Provider clients don't expose iCloud's URL
        // download status; the helper uses the system dataless flag for them.
        var paths = files.Select(file => file.FullName)
            .Where(path => CloudProviderPathPolicy.IsPotentialOnlineOnlyFile(path, _userHome))
            .ToArray();
        if (paths.Length == 0) return result;

        EnsureHelper(cancellationToken);
        foreach (var batch in paths.Chunk(BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(_helperPath)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false, false),
                StandardErrorEncoding = new UTF8Encoding(false, false),
                CreateNoWindow = true,
            };
            using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el auxiliar de metadatos iCloud.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                process.StandardInput.Write(JsonSerializer.Serialize(batch));
                process.StandardInput.Close();
                process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
                var output = outputTask.GetAwaiter().GetResult();
                var error = errorTask.GetAwaiter().GetResult();
                if (process.ExitCode != 0) throw new InvalidOperationException("No se pudo consultar el estado de descarga de iCloud. " + error.Trim());
                var placeholders = JsonSerializer.Deserialize<string[]>(output) ?? Array.Empty<string>();
                result.UnionWith(placeholders);
            }
            catch
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw;
            }
        }
        return result;
    }

    private void EnsureHelper(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(_sourcePath)) throw new FileNotFoundException("No se encuentra el auxiliar de metadatos iCloud.", _sourcePath);
        var stampPath = _helperPath + ".sha256";
        var sourceHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_sourcePath)));
        bool IsCurrent()
        {
            try { return File.Exists(_helperPath) && File.ReadAllText(stampPath).Trim().Equals(sourceHash, StringComparison.Ordinal); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        if (IsCurrent()) return;
        _compileLock.Wait(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsCurrent()) return;
            Directory.CreateDirectory(Path.GetDirectoryName(_helperPath)!);
            var cache = Path.Combine(_dataDirectory, "Temp", "SwiftCloudModuleCache");
            Directory.CreateDirectory(cache);
            var temporaryHelper = _helperPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var start = new ProcessStartInfo(_swiftCompiler)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("swiftc");
            start.ArgumentList.Add("-module-cache-path");
            start.ArgumentList.Add(cache);
            start.ArgumentList.Add("-O");
            start.ArgumentList.Add("-o");
            start.ArgumentList.Add(temporaryHelper);
            start.ArgumentList.Add(_sourcePath);
            try
            {
                using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar swiftc para iCloud.");
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(60));
                var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
                var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
                try
                {
                    process.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult();
                    if (process.ExitCode != 0)
                        throw new InvalidOperationException("No se pudo compilar el auxiliar de metadatos iCloud: " + stderr.GetAwaiter().GetResult().Trim() + " " + stdout.GetAwaiter().GetResult().Trim());
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    TryKill(process);
                    throw new TimeoutException("La compilación del auxiliar iCloud superó un minuto.");
                }
                catch
                {
                    TryKill(process);
                    throw;
                }
                File.Move(temporaryHelper, _helperPath, overwrite: true);
                File.WriteAllText(stampPath, sourceHash, new UTF8Encoding(false));
            }
            finally { try { if (File.Exists(temporaryHelper)) File.Delete(temporaryHelper); } catch (IOException) { } }
        }
        finally { _compileLock.Release(); }
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
