using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Search;
using Scrinium.Search.Extraction;

namespace Scrinium.Ocr;

/// <summary>
/// The images of a compressed file, in a folder of their own that goes away with this. A ZIP is read here; the others by the <c>tar</c> that Windows and macOS bring,
/// which reads 7z and RAR as well. All of it is taken out at once: in a 7z the files are usually one single block, and looking for them one by one would read it whole each time.
/// </summary>
public sealed class ImageArchive : IDisposable
{
    public static readonly IReadOnlyList<string> Extensions = new[] { ".zip", ".cbz", ".7z", ".cb7", ".rar", ".cbr", ".tar" };

    const string Prefix = "comprimido-", InUse = "en-uso";
    readonly string _folder;
    FileStream _lock;

    /// <summary>In order: by folder, and the numbers as numbers.</summary>
    public IReadOnlyList<string> Images { get; private set; } = Array.Empty<string>();

    ImageArchive(string folder) => _folder = folder;

    public static bool Is(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <param name="images">Extensions that can be read, with their dot and in lower case.</param>
    /// <exception cref="InvalidDataException">It cannot be read; the message is for the user.</exception>
    public static async Task<ImageArchive> OpenAsync(string path, IReadOnlyCollection<string> images, CancellationToken ct)
    {
        RemoveOld();
        var folder = Path.Combine(WorkFile.Folder, Prefix + Guid.NewGuid().ToString("N"));
        var content = Path.Combine(folder, "c");
        Directory.CreateDirectory(content);
        var archive = new ImageArchive(folder);
        try
        {
            archive._lock = new FileStream(Path.Combine(folder, InUse), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            if (Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".cbz") await Task.Run(() => Unzip(path, content, images, ct), ct).ConfigureAwait(false);
            else await UntarAsync(path, content, ct).ConfigureAwait(false);

            // Nothing that leads out of the folder is followed
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            archive.Images = Directory.EnumerateFiles(content, "*", options).Where(f => IsImage(Path.GetRelativePath(content, f), images))
                .Order(Comparer<string>.Create((a, b) => InOrder(Path.GetRelativePath(content, a), Path.GetRelativePath(content, b)))).ToList();
            return archive;
        }
        catch { archive.Dispose(); throw; }
    }

    /// <summary>What macOS adds to a ZIP (<c>__MACOSX/._page.jpg</c>) has the name of an image and is not one.</summary>
    static bool IsImage(string name, IReadOnlyCollection<string> images)
    {
        var parts = name.Split('/', '\\');
        return images.Contains(Path.GetExtension(name).ToLowerInvariant()) && !parts[^1].StartsWith('.') && !parts.Contains("__MACOSX");
    }

    static int InOrder(string a, string b)
    {
        var folders = ImageFolder.NaturalCompare(Path.GetDirectoryName(a) ?? "", Path.GetDirectoryName(b) ?? "");
        return folders != 0 ? folders : ImageFolder.NaturalCompare(Path.GetFileName(a), Path.GetFileName(b));
    }

    static void Unzip(string path, string folder, IReadOnlyCollection<string> images, CancellationToken ct)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var pages = zip.Entries.Where(e => IsImage(e.FullName, images)).ToList();
            NeedsRoom(folder, pages.Sum(e => e.Length));
            foreach (var entry in pages)
            {
                ct.ThrowIfCancellationRequested();
                var target = Path.GetFullPath(Path.Combine(folder, entry.FullName));
                if (!target.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                entry.ExtractToFile(target, overwrite: true);
            }
        }
        catch (InvalidDataException ex) { throw new InvalidDataException("está dañado, tiene contraseña o usa una compresión que no se conoce.", ex); }
    }

    static void NeedsRoom(string folder, long bytes)
    {
        long free;
        try { free = new DriveInfo(folder).AvailableFreeSpace; } catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return; }
        if (bytes > free - 200_000_000) throw new InvalidDataException($"descomprimido ocupa {bytes / 1_000_000:N0} MB y no hay sitio en el disco de los ficheros temporales.");
    }

    static async Task UntarAsync(string path, string folder, CancellationToken ct)
    {
        NeedsRoom(folder, new FileInfo(path).Length);
        var from = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows() && !System.Text.Ascii.IsValid(from))
        {
            // This tar opens only names in the code page of the system: it is given a copy with a plain one
            NeedsRoom(folder, new FileInfo(path).Length * 2);
            var plain = Path.Combine(Path.GetDirectoryName(folder), "a" + Path.GetExtension(path).ToLowerInvariant());
            await using (var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
            await using (var copy = new FileStream(plain, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
                await source.CopyToAsync(copy, 1 << 20, ct).ConfigureAwait(false);
            from = Path.Combine("..", Path.GetFileName(plain));
        }
        // By its full path: the one of Git for Windows is another program, and it does not read 7z
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "tar.exe") : "/usr/bin/tar")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true, WorkingDirectory = folder,
        };
        foreach (var argument in new[] { "-x", "-f", from, "--exclude", "__MACOSX", "--exclude", "._*" }) start.ArgumentList.Add(argument);
        if (!OperatingSystem.IsWindows()) start.Environment["LC_ALL"] = "en_US.UTF-8"; // an application opened from the Finder has none, and names with accents would fail
        Process process;
        try { process = Process.Start(start); }
        catch (System.ComponentModel.Win32Exception ex) { throw new InvalidDataException("este sistema no trae el programa «tar», que es el que lo lee. Descomprímelo y abre la carpeta.", ex); }
        using (process)
        {
            process.StandardInput.Close(); // it would ask for a password there
            var said = process.StandardError.ReadToEndAsync(CancellationToken.None);
            var rest = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); process.WaitForExit(5000); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                throw;
            }
            var error = await said.ConfigureAwait(false);
            await rest.ConfigureAwait(false);
            if (process.ExitCode == 0) return;
            OcrLog.Warn("tar no pudo leer «" + Path.GetFileName(path) + "»: " + error.Trim());
            throw new InvalidDataException("está dañado, tiene contraseña, o este sistema no conoce su compresión o los nombres de dentro. Descomprímelo y abre la carpeta.");
        }
    }

    /// <summary>What a crash left behind. One that is open somewhere keeps its lock.</summary>
    public static void RemoveOld()
    {
        if (!Directory.Exists(WorkFile.Folder)) return;
        foreach (var folder in Directory.GetDirectories(WorkFile.Folder, Prefix + "*"))
            try
            {
                var used = Path.Combine(folder, InUse);
                if (File.Exists(used)) using (new FileStream(used, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                else if (Directory.GetCreationTimeUtc(folder) > DateTime.UtcNow.AddMinutes(-5)) continue;
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _lock?.Dispose();
        try { Directory.Delete(_folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the next one opened removes it
    }
}
