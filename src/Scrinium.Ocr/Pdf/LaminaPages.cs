using LaminaPdf;

namespace Scrinium.Search.Extraction;

/// <summary>
/// The pages of a PDF drawn by LaminaPDF, for those the drawing of the system leaves without their text: Windows.Data.Pdf paints only the paper of some layered
/// scans (JPEG 2000 and JBIG2, as those of the Internet Archive). Not the first choice: it blurs the letters of other layered scans.
/// It does not depend on the setting of the text extraction, only on the native library being there.
/// </summary>
public sealed class LaminaPages : IDisposable
{
    readonly string _name;
    FileStream _file;
    LaminaPdf.PdfDocument _document;

    LaminaPages(string name) => _name = name;

    public static bool Available => LaminaText.CanDraw;

    /// <summary>Null when this computer has no LaminaPDF or it cannot read the document.</summary>
    public static LaminaPages Open(string path, CancellationToken ct)
    {
        if (!Available) return null;
        var pages = new LaminaPages(Path.GetFileName(path));
        try
        {
            pages._file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            pages._document = LaminaText.Guarded(_ => LaminaText.Open(pages._file), pages._name, ct);
        }
        catch (IOException) { }
        if (pages._document != null) return pages;
        pages.Dispose();
        return null;
    }

    /// <summary>The page as it is displayed, in RGBA rows with no padding; null when it cannot be drawn.</summary>
    /// <param name="index">Zero-based.</param>
    public RenderedImage Draw(int index, int width, CancellationToken ct)
    {
        if (!Available || index < 0 || index >= _document.PageCount) return null;
        return LaminaText.Guarded(progress =>
        {
            using var page = _document.LoadPage(index);
            progress.Step();
            return page.Render(width);
        }, _name, ct);
    }

    public void Dispose()
    {
        if (!LaminaText.CanDraw) return; // a thread that never came back may still be using them
        _document?.Dispose();
        _file?.Dispose();
    }
}
