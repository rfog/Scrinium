using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core;
using Scrinium.Feeds;
using Windows.Data.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Scrinium.Ocr
{
    internal sealed class OcrLanguage
    {
        public string Tag;       // es-ES
        public string Name;      // español (the name LanguageGuess uses)
        public bool Installed;

        /// <summary>It has a list of common words, so a document can be recognised as being in it; the others are only used when chosen by hand.</summary>
        public bool Detectable;

        /// <summary>One of the languages the settings offer (with an install command), as opposed to another pack that happens to be installed.</summary>
        public bool Offered;

        /// <summary>Two letters: "es" for es-ES, es-MX…</summary>
        public string Key => Tag.Substring(0, 2).ToLowerInvariant();
        public string Title => Name.Length > 0 ? char.ToUpperInvariant(Name[0]) + Name.Substring(1) : Name;
        public string Capability => "Language.OCR~~~" + Tag + "~0.0.1.0";
    }

    internal sealed class OcrOutcome
    {
        public string Text = "";
        public string Language = "";
        public int Pages;

        /// <summary>«OCR a PDF» of a PDF kept its original pages: why; empty when they were compressed.</summary>
        public string NotCompressed = "";
    }

    /// <summary>
    /// Text recognition with the OCR engine of Windows (Windows.Media.Ocr): local, no extra software. The language is chosen per
    /// document among the enabled ones (Spanish, English, French) by recognising the first page with each and keeping the one whose
    /// result looks most like that language. PDF pages are drawn with Windows.Data.Pdf.
    /// </summary>
    internal sealed partial class OcrService
    {
        public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".gif" };

        static readonly OcrLanguage[] Known =
        {
            new OcrLanguage { Tag = "es-ES", Name = "español" },
            new OcrLanguage { Tag = "en-US", Name = "inglés" },
            new OcrLanguage { Tag = "fr-FR", Name = "francés" },
            new OcrLanguage { Tag = "de-DE", Name = "alemán" },
            new OcrLanguage { Tag = "it-IT", Name = "italiano" },
            new OcrLanguage { Tag = "pt-PT", Name = "portugués" },
            new OcrLanguage { Tag = "nl-NL", Name = "neerlandés" },
        };

        readonly Func<OcrSettings> _settings;
        readonly Action<string, string> _recognised;
        readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1); // the engine is heavy: one document at a time

        /// <param name="recognised">Takes the path of a document and all the text read in it, for a program that keeps it.</param>
        public OcrService(Func<OcrSettings> settings, Action<string, string> recognised = null) { _settings = settings; _recognised = recognised; }

        /// <summary>
        /// The languages the settings offer (Spanish, English, French, German, Italian, Portuguese, Dutch) with whether their OCR pack is installed in this Windows,
        /// followed by any other pack that is installed (Polish, Japanese…): those cannot be told apart by their common words, so they are only used when chosen
        /// by hand with «OCR en un idioma concreto».
        /// </summary>
        public static List<OcrLanguage> Languages()
        {
            var installed = new List<string>();
            try { installed = OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList(); }
            catch (Exception ex) { OcrLog.Warn("OCR: no se pudieron listar los idiomas", ex); }

            var list = Known.Select(k => new OcrLanguage
            {
                Tag = k.Tag, Name = k.Name, Offered = true, Detectable = LanguageGuess.Supports(k.Name),
                Installed = installed.Any(t => t.StartsWith(k.Key, StringComparison.OrdinalIgnoreCase)),
            }).ToList();

            foreach (var tag in installed)
            {
                if (tag.Length < 2 || list.Any(l => tag.StartsWith(l.Key, StringComparison.OrdinalIgnoreCase))) continue;
                string name;
                try { name = new Language(tag).DisplayName.ToLowerInvariant(); } catch (Exception) { name = tag; }
                list.Add(new OcrLanguage { Tag = tag, Name = name, Installed = true });
            }
            return list;
        }

        /// <summary>The engines to try: the active languages (at most <see cref="OcrSettings.MaxActive"/>), or only <paramref name="forcedKey"/> when a language was chosen by hand.</summary>
        List<KeyValuePair<OcrLanguage, OcrEngine>> Engines(string forcedKey = null) => EnginesOf(forcedKey != null ? new List<string> { forcedKey } : _settings().ActiveKeys());

        static List<KeyValuePair<OcrLanguage, OcrEngine>> EnginesOf(IReadOnlyList<string> wanted)
        {
            var engines = new List<KeyValuePair<OcrLanguage, OcrEngine>>();
            foreach (var language in Languages().Where(l => l.Installed && wanted.Contains(l.Key)))
            {
                var engine = OcrEngine.AvailableRecognizerLanguages.Where(l => l.LanguageTag.StartsWith(language.Key, StringComparison.OrdinalIgnoreCase))
                    .Select(l => OcrEngine.TryCreateFromLanguage(l)).FirstOrDefault(e => e != null);
                if (engine != null) engines.Add(new KeyValuePair<OcrLanguage, OcrEngine>(language, engine));
            }
            return engines;
        }

        static InvalidOperationException NoEngine(string forcedKey) => new InvalidOperationException(forcedKey != null
            ? "El idioma elegido no está instalado en Windows (Configuración › OCR explica cómo instalarlo)."
            : "No hay ningún idioma de OCR activo e instalado (Configuración › OCR explica cómo elegirlos e instalarlos).");

        public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());
        public static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

        // ---- Recognition ----

        /// <param name="language">Two-letter key of a language chosen by hand; null = the active ones, told apart by the first page.</param>
        public async Task<OcrOutcome> RecognizeAsync(string path, IProgress<string> progress, CancellationToken ct, string language = null)
        {
            await _one.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var engines = Engines(language);
                if (engines.Count == 0) throw NoEngine(language);

                var name = Path.GetFileName(path);
                var started = System.Diagnostics.Stopwatch.StartNew();
                var outcome = IsPdf(path) ? await RecognizePdfAsync(path, name, engines, progress, ct).ConfigureAwait(false)
                                          : await RecognizeImageAsync(path, engines, ct).ConfigureAwait(false);
                _recognised?.Invoke(path, outcome.Text);
                OcrLog.Info("OCR «" + name + "»: " + outcome.Pages + " página(s), idioma " + outcome.Language + ", " + outcome.Text.Length + " caracteres (" + started.Elapsed.TotalSeconds.ToString("0.0") + " s)");
                return outcome;
            }
            finally { _one.Release(); }
        }

        async Task<OcrOutcome> RecognizeImageAsync(string path, List<KeyValuePair<OcrLanguage, OcrEngine>> engines, CancellationToken ct)
        {
            var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct).ConfigureAwait(false);
            using (var stream = await file.OpenAsync(FileAccessMode.Read).AsTask(ct).ConfigureAwait(false))
            {
                var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
                using (var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(ct).ConfigureAwait(false))
                {
                    var (language, text) = await PickLanguageAsync(engines, bitmap, ct).ConfigureAwait(false);
                    return new OcrOutcome { Text = text.Trim(), Language = language.Name, Pages = 1 };
                }
            }
        }

        async Task<OcrOutcome> RecognizePdfAsync(string path, string name, List<KeyValuePair<OcrLanguage, OcrEngine>> engines, IProgress<string> progress, CancellationToken ct)
        {
            var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct).ConfigureAwait(false);
            var pdf = await PdfDocument.LoadFromFileAsync(file).AsTask(ct).ConfigureAwait(false);
            var total = (int)pdf.PageCount;
            var limit = _settings().MaxPages;
            if (limit > 0 && limit < total) total = limit;

            var text = new StringBuilder();
            KeyValuePair<OcrLanguage, OcrEngine>? engine = null;
            OcrLanguage chosen = null;
            int hint = 0, turned = 0;
            using (var pages = new PageReader(this, path))
            for (var i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report("OCR «" + name + "»: página " + (i + 1) + " de " + total);
                using (var page = pdf.GetPage((uint)i))
                using (var drawn = await pages.ReadAsync(page, i, 0, engines, engine, hint, ct).ConfigureAwait(false))
                {
                    var read = drawn.Read;
                    if (read.Confident.HasValue) { engine = read.Confident; hint = read.Rotation; }
                    if (chosen == null || read.Confident.HasValue) chosen = read.Read.Engine?.Key;
                    if (read.Rotation != 0) turned++;
                    text.AppendLine(read.Read.Result?.Text ?? "").AppendLine();
                }
            }
            if (turned > 0) OcrLog.Info("OCR «" + name + "»: " + turned + " página(s) estaban de lado o boca abajo; se han leído giradas");
            return new OcrOutcome { Text = text.ToString().Trim(), Language = chosen?.Name ?? "", Pages = total };
        }

        /// <summary>Recognises the bitmap with every engine and keeps the language whose text looks most like that language.</summary>
        static async Task<(OcrLanguage, string)> PickLanguageAsync(List<KeyValuePair<OcrLanguage, OcrEngine>> engines, SoftwareBitmap bitmap, CancellationToken ct)
        {
            if (engines.Count == 1)
            {
                var only = await engines[0].Value.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
                return (engines[0].Key, only.Text);
            }

            OcrLanguage best = engines[0].Key;
            var bestText = "";
            var bestScore = -1.0;
            foreach (var pair in engines)
            {
                var result = await pair.Value.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
                var score = LanguageGuess.Score(result.Text, pair.Key.Name);
                if (score > bestScore) { best = pair.Key; bestText = result.Text; bestScore = score; }
            }
            return (best, bestText);
        }
    }
}
