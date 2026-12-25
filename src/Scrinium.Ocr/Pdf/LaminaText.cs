using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using LaminaPdf;

namespace Scrinium.Search.Extraction;

/// <summary>
/// The text of a PDF with LaminaPDF, when this computer chose it and has its native library; otherwise, or when it cannot read a
/// document, <see cref="PdfTextExtractor"/> uses PdfPig.
/// </summary>
public static class LaminaText
{
    /// <summary>The setting of this computer (<c>LaminaPdfText</c> of machine.json), applied by each app at start and when it is saved.</summary>
    public static bool Enabled { get; set; }

    /// <summary>Where a document LaminaPDF could not read, or a missing library, is written down.</summary>
    public static Action<string> Log { get; set; }

    /// <summary>With no page finished in this time the document is given up (10 s is the most a whole one took in the tests).</summary>
    internal static TimeSpan StallLimit { get; set; } = TimeSpan.FromMinutes(2);

    // LaminaPDF holds the whole file in memory: the large ones (there are some of 2 GB) go one at a time
    const long LargeFile = 256L << 20;
    static readonly SemaphoreSlim OneLargeFile = new(1, 1);

    /// <summary>
    /// Decoded pictures kept per open document. By default all of them stay until it is closed: the «OCR a PDF» of a scan of 116 pages held 50-95 MB more with
    /// each page LaminaPDF drew. This leaves room for a picture repeated on every page; one page alone may go over it while it is drawn.
    /// </summary>
    internal const long PictureCache = 32L << 20;

    static readonly Lazy<LaminaContext> Context = new(Load);
    static volatile bool _stalled;

    /// <summary>This computer has the native library and it loads.</summary>
    public static bool Available => Context.Value != null;

    internal static bool InUse => Enabled && CanDraw;

    internal static bool CanDraw => !_stalled && Available;

    // From the stream and not from the path: the library maps a file opened by its path, and one that a sync client cuts meanwhile would end the process
    internal static LaminaPdf.PdfDocument Open(Stream stream) => LaminaPdf.PdfDocument.Open(Context.Value, stream, leaveOpen: true);

    [DllImport("libc", EntryPoint = "mallopt")]
    static extern int MallOpt(int parameter, int value);

    /// <summary>
    /// glibc raises by itself the size from which a block goes back to the system when freed: after the first big picture the others stayed in the process
    /// (15 MB more per page, 1 GB after 36). Setting it stops that.
    /// </summary>
    static void ReturnBigBlocks()
    {
        const int mmapThreshold = -3; // M_MMAP_THRESHOLD
        if (!OperatingSystem.IsLinux()) return;
        try { MallOpt(mmapThreshold, 1 << 20); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { } // another C library, without that
    }

    static LaminaContext Load()
    {
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(LaminaContext).Assembly, Resolve);
            ReturnBigBlocks();
            // The indexer already reads several documents at once
            return new LaminaContext(threads: 1, cacheBudget: PictureCache);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or LaminaException or TypeInitializationException)
        {
            Log?.Invoke("LaminaPDF no está disponible en este equipo; el texto de los PDF se saca con PdfPig: " + ex.Message);
            return null;
        }
    }

    static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? search)
    {
        if (name != "laminapdf") return IntPtr.Zero;
        var (system, file) = OperatingSystem.IsWindows() ? ("win", "laminapdf.dll") : OperatingSystem.IsMacOS() ? ("osx", "liblaminapdf.dylib") : ("linux", "liblaminapdf.so");
        var rid = system + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        return NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", file), out var handle) ? handle : IntPtr.Zero;
    }

    /// <summary>The text of every page as running text, or null when LaminaPDF cannot give it (PdfPig is next).</summary>
    internal static IReadOnlyList<string> TryReadPages(Stream stream, string fileName, CancellationToken ct)
    {
        if (!InUse) return null;
        IReadOnlyList<string> pages;
        if (stream.Length < LargeFile) pages = Guarded(progress => ReadPages(stream, progress), fileName, ct);
        else
        {
            OneLargeFile.Wait(ct);
            try { pages = InUse ? Guarded(progress => ReadPages(stream, progress), fileName, ct) : null; }
            finally { OneLargeFile.Release(); }
        }
        if (pages == null || !WordsRunTogether(pages)) return pages;
        Log?.Invoke($"LaminaPDF junta palabras en «{fileName}», se usa PdfPig.");
        return null;
    }

    static IReadOnlyList<string> ReadPages(Stream stream, Progress progress)
    {
        using var document = Open(stream);
        progress.Step();
        var pages = new List<string>(document.PageCount);
        for (var i = 0; i < document.PageCount; i++)
        {
            using var page = document.LoadPage(i);
            using var text = page.Text();
            // U+FFFD stands for glyphs with no Unicode equivalent (formulas): nobody searches for it and it would split words
            pages.Add(text.Plain(0, text.Count).Replace("\uFFFD", ""));
            progress.Step();
        }
        return pages;
    }

    internal sealed class Progress
    {
        long _last = Environment.TickCount64;
        volatile bool _stop;
        public TimeSpan Idle => TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _last));
        public void Stop() => _stop = true;
        public void Step()
        {
            if (_stop) throw new OperationCanceledException();
            Interlocked.Exchange(ref _last, Environment.TickCount64);
        }
    }

    /// <summary>
    /// Runs <paramref name="read"/> on its own thread. Native code that never returns cannot be stopped, and it would hold the whole index update: its thread is left
    /// behind and the rest of the session uses PdfPig, so only one can be lost.
    /// </summary>
    internal static T Guarded<T>(Func<Progress, T> read, string fileName, CancellationToken ct) where T : class
    {
        var progress = new Progress();
        T result = null;
        Exception error = null;
        var thread = new Thread(() =>
        {
            try { result = read(progress); }
            catch (Exception ex) { error = ex; }
        }, 8 << 20) { IsBackground = true, Name = "LaminaPDF" };
        thread.Start();
        while (!thread.Join(200))
        {
            if (ct.IsCancellationRequested) progress.Stop();
            if (progress.Idle <= StallLimit) continue;
            progress.Stop();
            _stalled = true;
            Log?.Invoke($"LaminaPDF no responde con «{fileName}»: no se vuelve a usar hasta reiniciar.");
            ct.ThrowIfCancellationRequested();
            return null;
        }
        ct.ThrowIfCancellationRequested();
        if (error == null) return result;
        Log?.Invoke($"LaminaPDF no pudo leer «{fileName}»: {error.Message}");
        return null;
    }

    static readonly Regex Words = new(@"\p{L}{3,}", RegexOptions.Compiled);

    /// <summary>
    /// LaminaPDF takes a narrow gap as no space (under 0.18 of the font size, or 0.08 on lines set tight since 0.6.0), and some scans have tighter text layers: their words come out stuck together and could not be found.
    /// Those have 2-10 % of words with 20 letters or more; the rest, under 1 % but for a few short ones that lose nothing by going to PdfPig.
    /// </summary>
    internal static bool WordsRunTogether(IReadOnlyList<string> pages)
    {
        int words = 0, huge = 0;
        foreach (var page in pages)
            foreach (var match in Words.EnumerateMatches(page))
            {
                words++;
                if (match.Length >= 20) huge++;
            }
        return huge >= 3 && huge > words * 0.01;
    }

    internal static void ResetForTests() => _stalled = false;
}
