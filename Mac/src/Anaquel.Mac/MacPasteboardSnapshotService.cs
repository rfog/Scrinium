using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Anaquel.Mac;

internal sealed record MacPasteboardSnapshot(byte[] Data, int ChangeCount);

/// <summary>Temporarily preserves every general-pasteboard item and type around a quick capture.</summary>
internal sealed class MacPasteboardSnapshotService
{
    private const int MaximumSnapshotBytes = 72 * 1024 * 1024;
    private readonly string _helperPath;
    private readonly string _sourcePath;
    private readonly string _dataDirectory;
    private readonly string? _pasteboardName;
    private readonly SemaphoreSlim _compileLock = new(1, 1);

    internal MacPasteboardSnapshotService(string dataDirectory, string? helperPath = null, string? sourcePath = null,
        string? pasteboardName = null)
    {
        _dataDirectory = Path.GetFullPath(dataDirectory);
        _helperPath = helperPath ?? Path.Combine(_dataDirectory, "Tools", "AnaquelMacPasteboard");
        _sourcePath = sourcePath ?? Path.Combine(AppContext.BaseDirectory, "MacPasteboardSnapshot.swift");
        _pasteboardName = string.IsNullOrWhiteSpace(pasteboardName) ? null : pasteboardName;
    }

    internal async Task<MacPasteboardSnapshot> CaptureAsync(CancellationToken cancellationToken)
    {
        await EnsureHelperAsync(cancellationToken).ConfigureAwait(false);
        var output = await RunAsync(Arguments("snapshot"), input: null, cancellationToken).ConfigureAwait(false);
        var result = System.Text.Json.JsonDocument.Parse(output);
        try
        {
            var count = result.RootElement.GetProperty("changeCount").GetInt32();
            return new MacPasteboardSnapshot(output, count);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { throw new InvalidDataException("macOS devolvió una copia temporal del portapapeles no válida.", ex); }
        finally { result.Dispose(); }
    }

    internal async Task<int> ReadChangeCountAsync(CancellationToken cancellationToken)
    {
        await EnsureHelperAsync(cancellationToken).ConfigureAwait(false);
        var output = await RunAsync(Arguments("generation"), input: null, cancellationToken).ConfigureAwait(false);
        if (!int.TryParse(Encoding.UTF8.GetString(output).Trim(), out var generation))
            throw new InvalidDataException("macOS devolvió una generación de portapapeles no válida.");
        return generation;
    }

    internal async Task<bool> RestoreIfUnchangedAsync(MacPasteboardSnapshot snapshot, int expectedChangeCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await EnsureHelperAsync(cancellationToken).ConfigureAwait(false);
        var output = await RunAsync(Arguments("restore-if-generation", expectedChangeCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            snapshot.Data, cancellationToken).ConfigureAwait(false);
        var response = Encoding.UTF8.GetString(output).Trim();
        return response switch
        {
            "restored" => true,
            "preserved" => false,
            _ => throw new InvalidDataException("macOS devolvió una respuesta de restauración del portapapeles no válida.")
        };
    }

    private IReadOnlyList<string> Arguments(params string[] operation)
    {
        if (_pasteboardName is null) return operation;
        return new[] { "--named-pasteboard", _pasteboardName }.Concat(operation).ToArray();
    }

    private async Task EnsureHelperAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("La preservación del portapapeles requiere macOS.");
        if (!File.Exists(_sourcePath)) throw new FileNotFoundException("No se encuentra el auxiliar de preservación del portapapeles.", _sourcePath);
        var stampPath = _helperPath + ".sha256";
        using var source = File.OpenRead(_sourcePath);
        var sourceHash = Convert.ToHexString(await SHA256.HashDataAsync(source, cancellationToken).ConfigureAwait(false));
        bool IsCurrent()
        {
            try { return File.Exists(_helperPath) && File.ReadAllText(stampPath).Trim().Equals(sourceHash, StringComparison.Ordinal); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        if (IsCurrent()) return;

        await _compileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsCurrent()) return;
            Directory.CreateDirectory(Path.GetDirectoryName(_helperPath)!);
            var cache = Path.Combine(_dataDirectory, "Temp", "SwiftPasteboardModuleCache");
            Directory.CreateDirectory(cache);
            var temporary = _helperPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var start = new ProcessStartInfo("xcrun")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                };
                start.ArgumentList.Add("swiftc");
                start.ArgumentList.Add("-module-cache-path");
                start.ArgumentList.Add(cache);
                start.ArgumentList.Add("-O");
                start.ArgumentList.Add("-o");
                start.ArgumentList.Add(temporary);
                start.ArgumentList.Add(_sourcePath);
                await RunCompilerAsync(start, cancellationToken).ConfigureAwait(false);
                File.Move(temporary, _helperPath, overwrite: true);
                File.WriteAllText(stampPath, sourceHash, new UTF8Encoding(false));
                if (OperatingSystem.IsMacOS()) File.SetUnixFileMode(_helperPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { _compileLock.Release(); }
    }

    private static async Task RunCompilerAsync(ProcessStartInfo start, CancellationToken cancellationToken)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar swiftc para el portapapeles.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException("No se pudo compilar el auxiliar del portapapeles: " + stderr.Trim() + " " + stdout.Trim());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new TimeoutException("La compilación del auxiliar del portapapeles superó un minuto.");
        }
        catch { TryKill(process); throw; }
    }

    private async Task<byte[]> RunAsync(IReadOnlyList<string> arguments, byte[]? input, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(_helperPath)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el auxiliar del portapapeles.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var outputTask = ReadBoundedAsync(process.StandardOutput.BaseStream, MaximumSnapshotBytes, timeout.Token);
        var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            if (input is not null) await process.StandardInput.BaseStream.WriteAsync(input, timeout.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var output = await outputTask.ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException("Falló el auxiliar del portapapeles. " + error.Trim());
            return output;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new TimeoutException("El auxiliar del portapapeles superó quince segundos.");
        }
        catch { TryKill(process); throw; }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int maximumBytes, CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) return output.ToArray();
            if (output.Length + read > maximumBytes) throw new InvalidDataException("La copia temporal del portapapeles supera 72 MB.");
            output.Write(buffer, 0, read);
        }
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
