using System;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Fonts;

namespace Scrinium.Search.Extraction
{
    internal static class PdfFontTolerance
    {
        /// <summary>
        /// Reads a PDF as usual and, only if one of its fonts is damaged (e.g. a TrueType font without /FirstChar, which PdfPig refuses), again tolerating
        /// it: one bad font must not cost the whole document, and its text still comes out. Fonts are read lazily, so the failure comes from reading the
        /// pages and <paramref name="read"/> starts over. Other PDFs keep the strict reading.
        /// </summary>
        public static T Read<T>(Func<ParsingOptions, T> read)
        {
            try { return read(null); }
            catch (InvalidFontFormatException) { return read(new ParsingOptions { SkipMissingFonts = true }); }
        }
    }
}
