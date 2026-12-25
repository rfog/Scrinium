using PdfSharp.Fonts;
using Scrinium.Search.Extraction;

namespace Scrinium.Ocr;

/// <summary>
/// The fonts of each system for what the program writes in a PDF. Windows needs nothing: PDFsharp finds its fonts by name. On the Mac and Linux the files are looked for
/// by their name; PDFsharp takes one resolver for the whole process, so this one also gives the Arial of the invisible text of the OCR.
/// </summary>
internal sealed class SystemFonts : IFontResolver
{
    static readonly object Gate = new();

    public static void Use()
    {
        if (OperatingSystem.IsWindows()) return;
        lock (Gate) GlobalFontSettings.FontResolver ??= new SystemFonts();
    }

    public static string Family(PdfFace face) => face switch { PdfFace.Serif => "Times New Roman", PdfFace.Mono => "Courier New", _ => "Arial" };

    // Its Arial has no accents of some languages the OCR reads
    const string MacArial = "/System/Library/Fonts/Supplemental/Arial Unicode.ttf";
    static readonly string[] Folders = OperatingSystem.IsMacOS()
        ? new[] { "/System/Library/Fonts/Supplemental", "/Library/Fonts" }
        : new[] { "/usr/share/fonts", "/usr/local/share/fonts", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/fonts") };

    readonly Lazy<Dictionary<string, string>> _files = new(() =>
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in Folders.Where(Directory.Exists))
            foreach (var file in Directory.EnumerateFiles(folder, "*.ttf", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })) files.TryAdd(Path.GetFileNameWithoutExtension(file), file);
        return files;
    });

    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic)
    {
        var plain = !isBold && !isItalic;
        if (OperatingSystem.IsMacOS() && plain && familyName == "Arial" && File.Exists(MacArial)) return new FontResolverInfo(MacArial);
        var (liberation, dejavu) = familyName switch { "Times New Roman" => ("LiberationSerif", "DejaVuSerif"), "Courier New" => ("LiberationMono", "DejaVuSansMono"), _ => ("LiberationSans", "DejaVuSans") };
        var spaced = (isBold ? " Bold" : "") + (isItalic ? " Italic" : "");
        var dashed = plain ? "-Regular" : "-" + (isBold ? "Bold" : "") + (isItalic ? "Italic" : "");
        var slanted = plain ? "" : "-" + (isBold ? "Bold" : "") + (isItalic ? "Oblique" : "");
        foreach (var name in new[] { familyName + spaced, liberation + dashed, dejavu + slanted, dejavu + dashed })
            if (_files.Value.TryGetValue(name, out var file)) return new FontResolverInfo(file);
        // Slanted and thickened by PDFsharp, rather than none
        foreach (var name in new[] { familyName, liberation + "-Regular", dejavu })
            if (_files.Value.TryGetValue(name, out var file)) return new FontResolverInfo(file, isBold, isItalic);
        return null;
    }

    public byte[] GetFont(string faceName) => File.ReadAllBytes(faceName);
}
