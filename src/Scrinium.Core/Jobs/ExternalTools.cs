using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;

namespace Scrinium.Core;

public sealed class ToolResult
{
    public int ExitCode { get; set; }
    public string Output { get; set; } = "";
    public string Error { get; set; } = "";
    public bool Ok => ExitCode == 0;
}

/// <summary>The programs the jobs lean on (tesseract, pdftoppm, ffmpeg): found on the PATH, run without a shell so paths need no quoting.</summary>
public static class ExternalTools
{
    /// <summary>
    /// Folders to look in after the PATH: a service runs with the system's PATH, not the one of the person who installed the tools, so the program that hosts the jobs
    /// adds the places it knows (its own tools folder, the usual install folder of Tesseract).
    /// </summary>
    public static List<string> ExtraFolders { get; } = new();

    public static string Find(string name)
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Concat(ExtraFolders);
        foreach (var dir in folders)
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), name);
                if (File.Exists(candidate)) return candidate;
                if (OperatingSystem.IsWindows() && File.Exists(candidate + ".exe")) return candidate + ".exe";
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    /// <summary>Runs a program and waits for it; a program that is missing or overruns the timeout is a failed result, never an exception.</summary>
    public static async Task<ToolResult> RunAsync(string program, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct, IDictionary<string, string> env = null)
    {
        var info = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        if (env != null) foreach (var pair in env) info.Environment[pair.Key] = pair.Value;

        Process process;
        try { process = Process.Start(info); }
        catch (Exception ex) { return new ToolResult { ExitCode = 127, Error = program + ": " + ex.Message }; }
        using (process)
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try { await process.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch (Exception) { }
                if (ct.IsCancellationRequested) throw;
                return new ToolResult { ExitCode = 124, Error = program + ": tiempo agotado (" + (int)timeout.TotalSeconds + " s)" };
            }
            return new ToolResult { ExitCode = process.ExitCode, Output = await output, Error = (await error).Trim() };
        }
    }
}

/// <summary>
/// OCR with the system's Tesseract (and an <see cref="IPdfRasterizer"/> to turn the pages of a PDF into images). Writes a PDF that looks like the original with the recognised text under it,
/// so it can be searched and selected. Languages are the wanted ones (default spa+eng+fra) that are installed: Tesseract refuses the whole run over one missing pack.
/// </summary>
internal sealed class TesseractOcr : IOcrEngine
{
    static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".webp", ".gif" };
    readonly IPdfRasterizer _pdf;
    readonly int _dpi;

    public TesseractOcr(IPdfRasterizer pdf, int dpi = 300) { _pdf = pdf; _dpi = dpi; }

    public bool IsAvailable => ExternalTools.Find("tesseract") != null;
    public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());
    public bool CanRead(string path) => IsImage(path) || (string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase) && _pdf.IsAvailable);
    public string PdfNeeds => _pdf.Needs;

    static string TesseractCode(string key) => key switch
    {
        "es" => "spa", "en" => "eng", "fr" => "fra", "de" => "deu", "it" => "ita", "pt" => "por", "nl" => "nld", _ => null,
    };

    static async Task<string> LanguagesAsync(string wanted, CancellationToken ct)
    {
        var listed = await ExternalTools.RunAsync(ExternalTools.Find("tesseract") ?? "tesseract", new[] { "--list-langs" }, TimeSpan.FromSeconds(20), ct);
        var installed = new HashSet<string>(listed.Output.Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0));
        var chosen = (string.IsNullOrWhiteSpace(wanted) ? "spa+eng+fra" : wanted).Split('+').Where(installed.Contains).ToList();
        var languages = chosen.Count == 0 ? (installed.Contains("eng") ? "eng" : "") : string.Join("+", chosen);
        if (languages.Length == 0) throw new InvalidOperationException("Tesseract no tiene ningún idioma instalado.");
        return languages;
    }

    /// <summary>Makes <paramref name="output"/> from the image or PDF. Returns the number of pages read.</summary>
    public async Task<int> MakeSearchablePdfAsync(string path, string output, IReadOnlyList<string> languageKeys, int maxPages, CancellationToken ct, Action<string> progress)
    {
        var languagesWanted = string.Join("+", (languageKeys ?? new string[0]).Select(TesseractCode).Where(c => c != null));
        var languages = await LanguagesAsync(languagesWanted, ct);
        var work = Path.Combine(Path.GetTempPath(), "scrinium-ocr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            List<string> images;
            if (IsImage(path)) images = new List<string> { path };
            else
            {
                progress?.Invoke("Preparando las páginas…");
                images = await _pdf.RenderAsync(path, work, _dpi, maxPages, ct);
            }
            if (images.Count == 0) throw new InvalidOperationException("No se pudo leer ninguna página.");

            progress?.Invoke("Reconociendo el texto de " + images.Count + (images.Count == 1 ? " página…" : " páginas…"));
            // One image path per line: Tesseract reads that as a multi-page input and writes a single PDF
            var list = Path.Combine(work, "pages.txt");
            await File.WriteAllLinesAsync(list, images, ct);
            var basePath = Path.Combine(work, "out");
            var run = await ExternalTools.RunAsync(ExternalTools.Find("tesseract") ?? "tesseract", new[] { list, basePath, "-l", languages, "pdf" }, TimeSpan.FromMinutes(Math.Max(5, images.Count * 2)), ct);
            if (!run.Ok || !File.Exists(basePath + ".pdf")) throw new InvalidOperationException("tesseract: " + FirstLine(run.Error));
            File.Copy(basePath + ".pdf", output, overwrite: false);
            return images.Count;
        }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } }
    }

    static string FirstLine(string text) => (text ?? "").Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "falló sin mensaje";
}

/// <summary>Turns the pages of a PDF into images for the OCR; each system has its own way.</summary>
internal interface IPdfRasterizer
{
    bool IsAvailable { get; }

    /// <summary>What a PDF needs on this system, for the message when it is missing.</summary>
    string Needs { get; }

    /// <summary>Writes one PNG per page (at most <paramref name="maxPages"/> when above 0) into <paramref name="folder"/>, named so that sorting them as text keeps the page order.</summary>
    Task<List<string>> RenderAsync(string pdf, string folder, int dpi, int maxPages, CancellationToken ct);
}
