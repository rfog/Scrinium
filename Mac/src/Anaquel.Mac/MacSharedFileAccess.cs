using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Anaquel.Mac;

/// <summary>Coordinates shared-file reads, writes and guarded replacements with macOS File Providers.</summary>
internal static class MacSharedFileAccess
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(20);
    private static readonly string HelperPath = Path.Combine(AppContext.BaseDirectory, "AnaquelMacSharedFileAccess");

    public static byte[]? ReadBytes(string path)
    {
        if (!OperatingSystem.IsMacOS())
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        var response = Execute(new Request("read", Path.GetFullPath(path), null, false, false, null));
        if (response.Missing) return null;
        if (response.Data is null)
            throw new IOException("El auxiliar no devolvió bytes válidos para el perfil compartido.");
        try { return Convert.FromBase64String(response.Data); }
        catch (FormatException ex) { throw new IOException("El auxiliar no devolvió bytes válidos para el perfil compartido.", ex); }
    }

    public static void WriteBytes(string path, byte[] content, bool enforceExpected, byte[]? expectedContent)
    {
        if (!OperatingSystem.IsMacOS())
        {
            var current = File.Exists(path) ? File.ReadAllBytes(path) : null;
            if (enforceExpected && !BytesEqual(current, expectedContent))
                throw SharedRevisionConflict();
            var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(directory);
            var temporary = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temporary, content);
                File.Move(temporary, path, overwrite: true);
            }
            finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } }
            return;
        }

        var request = new Request("write", Path.GetFullPath(path), Convert.ToBase64String(content), enforceExpected,
            expectedContent is not null, expectedContent is null ? null : Convert.ToBase64String(expectedContent));
        var response = Execute(request);
        if (response.Conflict) throw SharedRevisionConflict();
    }

    /// <summary>Atomically replaces a coordinated file only if its bytes still match the captured SHA-256.</summary>
    public static void ReplaceFileIfUnchanged(string path, string replacementPath, string expectedSha256)
    {
        var target = Path.GetFullPath(path);
        var replacement = Path.GetFullPath(replacementPath);
        if (!PathSemantics.PathsEqual(Path.GetDirectoryName(target)!, Path.GetDirectoryName(replacement)!))
            throw new IOException("El PDF de reemplazo debe estar en la misma carpeta que el original.");
        if (!File.Exists(target) || !File.Exists(replacement))
            throw new FileNotFoundException("El PDF original o su reemplazo temporal ya no existe.");
        if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(replacement) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("No se reemplazan PDFs mediante enlaces simbólicos.");

        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("El reemplazo coordinado de documentos requiere macOS.");

        var response = Execute(new Request("replaceFile", target, null, false, false, null, replacement, expectedSha256),
            TimeSpan.FromMinutes(5));
        if (response.Conflict) throw FileRevisionConflict();
    }

    private static IOException FileRevisionConflict() =>
        new("El PDF cambió mientras se preparaba la anotación. Se conservó la versión más reciente y no se reemplazó.");

    private static bool BytesEqual(byte[]? left, byte[]? right) =>
        left is null ? right is null : right is not null && CryptographicOperations.FixedTimeEquals(left, right);

    private static InvalidOperationException SharedRevisionConflict() =>
        new("scrinium-shared.json cambió desde que se cargó. Se guardó la configuración local; vuelve a abrir Ajustes de sincronización para cargar el perfil nuevo o elige reemplazarlo expresamente.");

    private static Response Execute(Request request, TimeSpan? operationTimeout = null)
    {
        if (!File.Exists(HelperPath))
            throw new IOException("No se encuentra el auxiliar nativo de acceso coordinado al perfil compartido.");
        var start = new ProcessStartInfo(HelperPath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false, false),
            StandardErrorEncoding = new UTF8Encoding(false, false),
            CreateNoWindow = true,
        };
        using var process = Process.Start(start) ?? throw new IOException("No se pudo iniciar el auxiliar de acceso coordinado.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        try
        {
            var requestBytes = JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions);
            process.StandardInput.BaseStream.Write(requestBytes);
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(operationTimeout ?? OperationTimeout);
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw new TimeoutException("La coordinación de archivos superó el plazo configurado.");
        }
        catch
        {
            TryKill(process);
            throw;
        }

        var output = outputTask.GetAwaiter().GetResult();
        var error = errorTask.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            var response = TryParseResponse(output);
            throw new IOException("Falló el acceso coordinado al perfil compartido. " +
                (response?.Error ?? error.Trim()));
        }
        var result = TryParseResponse(output)
            ?? throw new IOException("El auxiliar devolvió una respuesta no válida al acceder al perfil compartido.");
        if (!result.Success)
            throw new IOException("Falló el acceso coordinado al perfil compartido. " + (result.Error ?? error.Trim()));
        return result;
    }

    private static Response? TryParseResponse(string json)
    {
        try { return JsonSerializer.Deserialize<Response>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private sealed record Request(string Operation, string Path, string? Data, bool CheckExpected, bool ExpectedExists, string? ExpectedData,
        string? StagingPath = null, string? ExpectedSha256 = null);
    private sealed record Response(bool Success, bool Missing = false, bool Conflict = false, string? Data = null, string? Error = null);
}
