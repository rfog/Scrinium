using System;
using System.Collections.Generic;

namespace Anaquel
{
    /// <summary>Duplicate finder: groups the indexed files by the SHA-256 already stored in the Lucene indexes.</summary>
    public partial class MainWindow
    {
        DuplicatesWindow _duplicates;

        void OpenDuplicates()
        {
            if (_duplicates != null) { _duplicates.Activate(); return; }
            _duplicates = new DuplicatesWindow(_config, _index, removed => { if (removed.Count > 0) _ = IndexAfterTransferAsync(removed, true); }) { Owner = this };
            _duplicates.Closed += (_, __) => _duplicates = null;
            _duplicates.Show();
        }

        PdfTextsWindow _pdfTexts;

        void OpenPdfTexts()
        {
            if (_pdfTexts != null) { _pdfTexts.Activate(); return; }
            _pdfTexts = new PdfTextsWindow(_config, _index, _ocr, OnPdfSaved, pdf => _pdfWindows.ContainsKey(pdf) || _annotating && string.Equals(_annotPath, pdf, StringComparison.OrdinalIgnoreCase)) { Owner = this };
            _pdfTexts.Closed += (_, __) => _pdfTexts = null;
            _pdfTexts.Show();
        }

        MacJunkWindow _macJunk;

        void OpenMacJunk()
        {
            if (_macJunk != null) { _macJunk.Activate(); return; }
            _macJunk = new MacJunkWindow(_config, _index, removed => { if (removed.Count > 0) _ = IndexAfterTransferAsync(removed, true); }) { Owner = this };
            _macJunk.Closed += (_, __) => _macJunk = null;
            _macJunk.Show();
        }
    }
}
