namespace Scrinium.Core
{
    /// <summary>OCR of scanned documents (the engine is each platform's: Windows OCR, Vision, Tesseract).</summary>
    internal sealed class OcrSettings
    {
        /// <summary>Recognise text-less PDFs while indexing (slow: seconds per page). Off: only on demand with the OCR button.</summary>
        public bool AutoOnIndex { get; set; }
        public bool Spanish { get; set; } = true;
        public bool English { get; set; } = true;
        public bool French { get; set; } = true;

        /// <summary>How many languages may be active at once: each one is another recognition of the first page of every document, and similar languages get confused.</summary>
        public const int MaxActive = 3;

        /// <summary>The languages tried on each document, as two-letter keys ("es", "de"…). Null = the three flags above (settings made before the list existed).</summary>
        public List<string> Active { get; set; }

        public List<string> ActiveKeys()
        {
            var keys = Active ?? new[] { Spanish ? "es" : null, English ? "en" : null, French ? "fr" : null }.Where(k => k != null).ToList();
            return keys.Distinct().Take(MaxActive).ToList();
        }

        /// <summary>Sets the active languages (no more than <see cref="MaxActive"/>) and keeps the three old flags in step, which the Linux reader still looks at.</summary>
        public void SetActive(IEnumerable<string> keys)
        {
            Active = keys.Distinct().Take(MaxActive).ToList();
            Spanish = Active.Contains("es");
            English = Active.Contains("en");
            French = Active.Contains("fr");
        }

        /// <summary>Pages recognised per PDF (0 = all).</summary>
        public int MaxPages { get; set; }

        /// <summary>Width in pixels the pages are drawn at before recognising (an A4 page at 2000 px is about 240 dpi).</summary>
        public int RenderWidth { get; set; } = 2000;

        /// <summary>PDF made from a folder of scanned pages: text weight, 0 thin, 1 normal, 2 bold (see MrcOptions.From).</summary>
        public int ScanThickness { get; set; } = 1;

        /// <summary>PDF made from a folder of scanned pages: background and picture quality, 0 compact, 1 normal, 2 fine.</summary>
        public int ScanBackground { get; set; } = 1;

        /// <summary>PDF made from a folder of scanned pages: drop dust and scanner noise from the ink.</summary>
        public bool ScanRemoveSpecks { get; set; } = true;
    }
}
