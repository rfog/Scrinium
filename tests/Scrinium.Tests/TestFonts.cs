extern alias PdfNotesSmoke;
global using TestFontResolver = PdfNotesSmoke::TestFontResolver;
using System.Runtime.CompilerServices;

static class TestFonts
{
    /// <summary>PDFsharp takes a resolver only before the first text of the process, and which test writes it first is not known.</summary>
    [ModuleInitializer]
    internal static void Use() => TestFontResolver.Use();
}
