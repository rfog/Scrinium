using System.Diagnostics;
using Scrinium.Core;

namespace Anaquel.Mac;

/// <summary>
/// Thumbnails on the Mac through the AnaquelMacThumbnails helper (CoreGraphics, built with the app from MacThumbnails.swift). One helper process serves
/// every request, one at a time, so a base of thousands of PDF does not start thousands of processes. If it dies or hangs, the next request starts another.
/// </summary>
internal sealed class MacThumbnailRenderer : IThumbnailRenderer, IDisposable
{
    private readonly string _helperPath = Path.Combine(AppContext.BaseDirectory, "AnaquelMacThumbnails");
    private readonly string _workDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _helper;

    public MacThumbnailRenderer(string dataDirectory)
    {
        _workDirectory = Path.Combine(dataDirectory, "Temp", "Thumbnails");
    }

    public async Task<byte[]> RenderPdfAsync(string path, int maxSide, CancellationToken ct) => await RequestAsync("pdf", path, maxSide, ct).ConfigureAwait(false);

    /// <summary>One page of a PDF (from 1), or a picture, at the size asked for; null when there is nothing to draw.</summary>
    public async Task<byte[]?> RenderPageAsync(string path, bool isPdf, int page, int maxSide, CancellationToken ct) =>
        await RequestAsync(isPdf ? "pdf" : "image", path, maxSide, ct, page).ConfigureAwait(false);

    public byte[] ShrinkImage(byte[] image, int maxSide)
    {
        Directory.CreateDirectory(_workDirectory);
        var input = Path.Combine(_workDirectory, Guid.NewGuid().ToString("N") + ".img");
        File.WriteAllBytes(input, image);
        try { return RequestAsync("image", input, maxSide, CancellationToken.None).GetAwaiter().GetResult(); }
        finally { TryDelete(input); }
    }

    private async Task<byte[]> RequestAsync(string kind, string input, int maxSide, CancellationToken ct, int page = 1)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Las miniaturas del Mac necesitan macOS.");
        if (input.Contains('\t') || input.Contains('\n') || input.Contains('\r')) throw new ArgumentException("La ruta contiene caracteres que el auxiliar no admite.");
        Directory.CreateDirectory(_workDirectory);
        var output = Path.Combine(_workDirectory, Guid.NewGuid().ToString("N") + ".jpg");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var helper = EnsureHelper();
            await helper.StandardInput.WriteLineAsync($"{kind}\t{input}\t{output}\t{maxSide}" + (page > 1 ? "\t" + page : "")).ConfigureAwait(false);
            await helper.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            string? answer;
            try { answer = await helper.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                // A request that takes too long (the maker's limit) leaves the helper busy: it is replaced
                Stop();
                throw;
            }
            if (answer is null) { Stop(); throw new InvalidOperationException("El auxiliar de miniaturas terminó sin responder."); }
            if (answer == "none") return null!;
            if (answer != "ok") throw new InvalidOperationException(answer.StartsWith("err ", StringComparison.Ordinal) ? answer[4..] : answer);
            return await File.ReadAllBytesAsync(output, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            TryDelete(output);
        }
    }

    private Process EnsureHelper()
    {
        if (_helper is { HasExited: false }) return _helper;
        if (!File.Exists(_helperPath)) throw new FileNotFoundException("Falta el auxiliar de miniaturas junto a la aplicación.", _helperPath);
        var start = new ProcessStartInfo(_helperPath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = false,
            CreateNoWindow = true,
        };
        _helper = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el auxiliar de miniaturas.");
        return _helper;
    }

    private void Stop()
    {
        try { if (_helper is { HasExited: false }) _helper.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        _helper?.Dispose();
        _helper = null;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        Stop();
        _gate.Dispose();
    }
}
