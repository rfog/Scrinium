using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core;

namespace Scrinium.Ocr
{
    /// <summary>Windows' own OCR (Windows.Media.Ocr and Windows.Data.Pdf) as the core's engine for the jobs, with the languages and page limit set in «OCR».</summary>
    internal sealed class WindowsOcrEngine : IOcrEngine
    {
        readonly OcrService _service;

        public WindowsOcrEngine(OcrService service) { _service = service; }

        public bool IsAvailable => OcrService.Languages().Any(l => l.Installed);
        public bool CanRead(string path) => OcrService.IsPdf(path) || OcrService.IsImage(path);
        public string PdfNeeds => "Windows.Data.Pdf";

        public async Task<int> MakeSearchablePdfAsync(string path, string output, IReadOnlyList<string> languageKeys, int maxPages, CancellationToken ct, Action<string> progress)
        {
            // The service reads the languages and the page limit from the same settings the environment reports
            var outcome = await _service.MakeSearchablePdfAsync(path, output, new Progress<string>(m => progress?.Invoke(m)), ct).ConfigureAwait(false);
            if (outcome.Text.Length == 0)
            {
                try { File.Delete(output); } catch (IOException) { }
                throw new InvalidOperationException("No se reconoció texto.");
            }
            return outcome.Pages;
        }
    }
}
