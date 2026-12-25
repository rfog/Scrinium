using System.IO;
using System.Linq;
using PdfSharp.Fonts;

/// <summary>The core build of PDFsharp has no GDI to find fonts: this finds a TrueType Arial (or a stand-in) on Windows, macOS or Linux to draw the test text.</summary>
public sealed class TestFontResolver : IFontResolver
{
    /// <summary>PDFsharp only takes it before the first text of the process, so every test that writes text calls this.</summary>
    public static void Use() { lock (Candidates) if (GlobalFontSettings.FontResolver == null) GlobalFontSettings.FontResolver = new TestFontResolver(); }

    static readonly string[] Candidates =
    {
        @"C:\Windows\Fonts\arial.ttf", "/System/Library/Fonts/Supplemental/Arial.ttf", "/Library/Fonts/Arial.ttf", "/usr/share/fonts/truetype/msttcorefonts/Arial.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
        "/usr/share/fonts/liberation/LiberationSans-Regular.ttf", "/usr/share/fonts/TTF/DejaVuSans.ttf",
        // Arch with only noto-fonts (KDE's default): no Liberation or DejaVu
        "/usr/share/fonts/noto/NotoSans-Regular.ttf", "/usr/share/fonts/Adwaita/AdwaitaSans-Regular.ttf",
    };
    public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) => new FontResolverInfo("test-font");
    public byte[] GetFont(string faceName) => File.ReadAllBytes(Candidates.First(File.Exists));
}
