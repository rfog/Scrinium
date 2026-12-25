using Scrinium.Search;
using System.Security.Cryptography;

namespace Anaquel.Mac;

/// <summary>Applies the cloud-read policy at the boundary of source PDF page operations.</summary>
internal static class MacPdfPageService
{
    public static PdfPagesInfo Inspect(string path, string? password, Func<string, bool>? canReadSource)
    {
        EnsureReadable(path, canReadSource);
        return PdfPages.Inspect(path, password ?? string.Empty);
    }

    public static int Combine(IEnumerable<PdfPageSource> sources, string output, string? outputPassword,
        Func<string, bool>? canReadSource)
    {
        var inputs = sources.ToArray();
        foreach (var source in inputs) EnsureReadable(source.Path, canReadSource);
        return PdfPages.Combine(inputs, output, outputPassword ?? string.Empty);
    }

    public static int Extract(string source, IReadOnlyList<int> pages, string output, string? password,
        Func<string, bool>? canReadSource)
    {
        EnsureReadable(source, canReadSource);
        return PdfPages.Extract(source, pages, output, password ?? string.Empty);
    }

    /// <summary>A new PDF with these pages, of <paramref name="source"/> and maybe of other PDFs, in the order given; none of them is changed.</summary>
    public static int Assemble(string source, IReadOnlyList<PdfPagePick> pages, string output, string? password,
        Func<string, bool>? canReadSource)
    {
        foreach (var path in pages.Select(pick => pick.Source.Path).Distinct()) EnsureReadable(path, canReadSource);
        return PdfPages.Assemble(pages.ToList(), output, password ?? string.Empty, source);
    }

    public static void Rotate(string source, IReadOnlyList<int> pages, int degrees, string? password, string output,
        Func<string, bool>? canReadSource)
    {
        EnsureReadable(source, canReadSource);
        PdfPages.Rotate(source, pages, degrees, password ?? string.Empty, output);
    }

    public static void RotateAndReplace(string source, IReadOnlyList<int> pages, int degrees, string? password,
        Func<string, bool>? canReadSource)
    {
        EnsureReadable(source, canReadSource);
        if (!ManagedFileTransferService.IsSafeSourcePath(source))
            throw new IOException("El PDF original no existe o su ruta atraviesa un enlace simbólico.");
        var fullPath = Path.GetFullPath(source);
        var expectedHash = HashFile(fullPath);
        var info = PdfPages.Inspect(source, password ?? string.Empty);
        if (info.Signed) throw new PdfPagesException(PdfPagesProblem.Signed, "El PDF está firmado digitalmente: guarda una copia para conservar el original.");
        if (info.ReadOnly) throw new PdfPagesException(PdfPagesProblem.ReadOnly, "El PDF es de solo lectura: guarda una copia con las páginas giradas.");

        var directory = Path.GetDirectoryName(fullPath)!;
        var staging = Path.Combine(directory, "." + Path.GetFileName(fullPath) + ".anaquel-rotate-" + Guid.NewGuid().ToString("N") + ".tmp.pdf");
        try
        {
            PdfPages.Rotate(fullPath, pages, degrees, password ?? string.Empty, staging);
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
                File.SetUnixFileMode(staging, File.GetUnixFileMode(fullPath));
            EnsureReadable(fullPath, canReadSource);
            if (!ManagedFileTransferService.IsSafeSourcePath(fullPath))
                throw new IOException("La ruta del PDF original cambió o ahora atraviesa un enlace simbólico; no se reemplazó.");
            MacSharedFileAccess.ReplaceFileIfUnchanged(fullPath, staging, expectedHash);
        }
        finally
        {
            try { if (File.Exists(staging)) File.Delete(staging); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 128 * 1024,
            FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void EnsureReadable(string path, Func<string, bool>? canReadSource)
    {
        if (canReadSource is not null && !canReadSource(path))
            throw new UnauthorizedAccessException($"La política cloud no autoriza leer «{Path.GetFileName(path)}».");
    }
}
