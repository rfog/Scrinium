using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrinium.Core
{
    internal enum PdfTextVerdict { OursBetter, Similar, CurrentBetter, NotScanned, NothingToRead }

    /// <summary>One page read again: the text the PDF has for it and the one of our OCR.</summary>
    internal sealed class PdfPageTexts
    {
        const double Clearly = 0.05;

        /// <summary>One-based.</summary>
        public int Page { get; set; }

        /// <summary>A picture covers the page, so its text can only come from an OCR.</summary>
        public bool Scanned { get; set; }
        public string Current { get; set; } = "";
        public string Ours { get; set; } = "";

        /// <summary>The page as it was read, as JPEG.</summary>
        public byte[] Picture { get; set; }

        /// <summary>Null = neither text says enough to compare (a photo, a blank page).</summary>
        public PdfTextVerdict? Verdict
        {
            get
            {
                TextScore current = TextScore.Of(Current), ours = TextScore.Of(Ours);
                const int few = 10, enough = 30;
                if (!Scanned)
                {
                    // Letters drawn as such can still carry others («&RQWUD» for «Contra»). Formulas also score low, so only what is plainly noise counts
                    var noise = current.WellFormed < 0.5 || current.Words >= few && current.Common < 0.05 && ours.Common >= 0.15;
                    return noise && ours.Words >= enough && ours.WellFormed >= 0.85 ? PdfTextVerdict.OursBetter : PdfTextVerdict.NotScanned;
                }
                if (current.Words < few) return ours.Words >= enough ? PdfTextVerdict.OursBetter : (PdfTextVerdict?)null;
                if (ours.Words < few) return current.Words >= enough ? PdfTextVerdict.CurrentBetter : (PdfTextVerdict?)null;
                // A cleaner text can be so for having left half of the page out. Noise comes in any amount, so it is not counted against ours
                if (current.WellFormed >= 0.7 && current.Common >= 0.05 && ours.Words < current.Words * 0.7) return PdfTextVerdict.CurrentBetter;
                var gain = ours.Total - current.Total;
                return gain > Clearly || ours.Words > current.Words * 1.5 && gain > -Clearly ? PdfTextVerdict.OursBetter : gain < -Clearly ? PdfTextVerdict.CurrentBetter : PdfTextVerdict.Similar;
            }
        }
    }

    internal static class PdfTextComparison
    {
        /// <summary>One-based pages spread over the document, leaving the covers out when there are enough.</summary>
        public static List<int> PickPages(int count, int wanted)
        {
            if (count <= wanted) return Enumerable.Range(1, Math.Max(0, count)).ToList();
            return Enumerable.Range(0, wanted).Select(i => Math.Min(count, 1 + (int)((i + 0.5) * count / wanted))).Distinct().ToList();
        }

        /// <summary>Ours must win in at least half of the pages that can be compared and lose in none to be called better: replacing a good text is worse than keeping a poor one.</summary>
        public static PdfTextVerdict Of(IReadOnlyCollection<PdfPageTexts> pages)
        {
            var verdicts = pages.Select(p => p.Verdict).Where(v => v != null).Select(v => v.Value).ToList();
            if (verdicts.Count == 0) return PdfTextVerdict.NothingToRead;
            var scanned = verdicts.Where(v => v != PdfTextVerdict.NotScanned).ToList();
            if (scanned.Count * 2 < verdicts.Count) return PdfTextVerdict.NotScanned;
            int ours = scanned.Count(v => v == PdfTextVerdict.OursBetter), current = scanned.Count(v => v == PdfTextVerdict.CurrentBetter);
            if (ours * 2 >= scanned.Count && current == 0) return PdfTextVerdict.OursBetter;
            return current > ours ? PdfTextVerdict.CurrentBetter : PdfTextVerdict.Similar;
        }

        public static string Describe(PdfTextVerdict verdict) => verdict switch
        {
            PdfTextVerdict.OursBetter => "El nuestro es mejor",
            PdfTextVerdict.CurrentBetter => "El actual es mejor",
            PdfTextVerdict.Similar => "Parecidos",
            PdfTextVerdict.NotScanned => "No es un escaneado",
            _ => "Sin texto que leer",
        };
    }
}
