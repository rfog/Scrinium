using System.Globalization;
using Avalonia.Threading;
using Scrinium.Feeds;

namespace Anaquel.Mac;

/// <summary>
/// .md files of the preview show a «Contenido» list of their headings in the fixed title bar, and the notes of the Inbox reopen where the reading
/// stopped (port of Anaquel 2.1.0). The place is kept in the same file as the PDF pages (<see cref="ReadingPositionStore"/>), so it is shared with Windows
/// and follows renames and moves.
/// </summary>
internal sealed partial class MainWindow
{
    private string? _positionMd;       // the Inbox note in the preview whose place is being followed (null = none)
    private string? _positionMdToken;  // ties the page's messages to that note: a message of an older page is ignored
    private (int Block, int Total, double Within)? _positionMdSpot;
    private DispatcherTimer? _positionMdTimer;

    /// <summary>The page of a Markdown file for the preview; for an Inbox note, also where to resume and the token of its messages.</summary>
    private async Task<string> MarkdownPreviewPageAsync(string path, string markdown, string title)
    {
        FlushMarkdownPosition();
        string? reading = null;
        if (PdfPositions.IsInboxMarkdown(path))
        {
            var spot = await Task.Run(() => PdfPositions.SpotFor(path));
            var token = Guid.NewGuid().ToString("N");
            reading = token + "/" + spot.Block + "/" + spot.Within.ToString("0.####", CultureInfo.InvariantCulture);
            _positionMd = path;
            _positionMdToken = token;
            _positionMdSpot = null; // nothing heard yet: leaving before the page reports keeps what was stored
        }
        return MarkdownView.ToPage(markdown, title, _config.MarkdownCss!, contents: true, reading: reading);
    }

    /// <summary>The place message of a note: «mdpos:token/block/total/within». Messages of another page are ignored.</summary>
    private bool HandleMarkdownPositionMessage(string? message)
    {
        if (message is null || !message.StartsWith("mdpos:", StringComparison.Ordinal)) return false;
        var parts = message["mdpos:".Length..].Split('/');
        if (_positionMd is not null && parts.Length == 4 && parts[0] == _positionMdToken
            && int.TryParse(parts[1], out var block) && int.TryParse(parts[2], out var total)
            && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var within) && block >= 0 && total > 0)
        {
            _positionMdSpot = (block, total, within);
            // Kept a moment after the last scroll, so reading does not write the shared file on every line (as the PDF pages)
            _positionMdTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => SaveMarkdownPosition());
            _positionMdTimer.Stop();
            _positionMdTimer.Start();
        }
        return true;
    }

    private void SaveMarkdownPosition()
    {
        _positionMdTimer?.Stop();
        if (_positionMd is not { } file || _positionMdSpot is not { } spot) return;
        _positionMdSpot = null;
        if (File.Exists(file)) _ = Task.Run(() => PdfPositions.RememberSpot(file, spot.Block, spot.Total, spot.Within));
    }

    /// <summary>The preview leaves the note: what it last reported is stored now, and its messages stop counting.</summary>
    private void FlushMarkdownPosition()
    {
        SaveMarkdownPosition();
        _positionMd = null;
        _positionMdToken = null;
    }

    /// <summary>Installs the «Contenido» and reading-place scripts in the page just loaded in the preview (the page itself forbids scripts).</summary>
    private async Task InstallPreviewPageScriptsAsync(Avalonia.Controls.NativeWebView webView)
    {
        try { await webView.InvokeScript(ContentsScript + MarkdownReadingScript); }
        catch (Exception ex) { MacAppLog.Warn("Vista previa: no se pudieron preparar el índice ni la posición de lectura: " + ex.Message); }
    }

    /// <summary>
    /// The «Contenido» drop-down of the Markdown and ePub previews (<see cref="MarkdownView.ContentsCss"/>) closes after a jump, on Esc and on a click
    /// outside it.
    /// </summary>
    private const string ContentsScript =
        "(() => { if (window.__aqContents) return; window.__aqContents = true;" +
        " const close = keep => { for (const d of document.querySelectorAll('details.aq-toc[open]')) if (d !== keep) d.open = false; };" +
        " document.addEventListener('click', e => { const t = e.target instanceof Element ? e.target : null; const d = t && t.closest('details.aq-toc');" +
        "   close(d && !t.closest('a') ? d : null); }, true);" +
        " document.addEventListener('keydown', e => { if (e.key === 'Escape') close(null); }, true); })();";

    /// <summary>
    /// Acts only on a note that carries the «aq-reading» meta (token/block/within, written by Anaquel; the note's own HTML is dropped by the sanitizer).
    /// Blocks are the body's top-level elements after the title bar; the line read is just under the sticky title bar. Installed after the page has
    /// loaded, so it restores at once and once more a moment later, when the images have their size, unless the reader has already moved.
    /// </summary>
    private const string MarkdownReadingScript =
        "(() => { if (window.__aqReading) return; window.__aqReading = true;" +
        " const meta = document.querySelector('meta[name=\"aq-reading\"]');" +
        " if (!meta || typeof invokeCSharpAction !== 'function') return;" +
        " const [tok, b, w] = meta.content.split('/'); const block = +b || 0, within = +w || 0;" +
        " const blocks = () => Array.from(document.body.children).filter(e => e.tagName !== 'HEADER' && !e.classList.contains('aq-toc'));" +
        " const bar = () => { const h = document.querySelector('body > header'); return h ? h.getBoundingClientRect().height : 0; };" +
        " let moved = false;" +
        " for (const ev of ['wheel', 'keydown', 'mousedown', 'touchstart']) window.addEventListener(ev, () => moved = true, { passive: true, capture: true });" +
        " const restore = () => { if (moved || block <= 0) return; const list = blocks(); const el = list[Math.min(block, list.length) - 1]; if (!el) return;" +
        "   const r = el.getBoundingClientRect(); window.scrollTo(0, r.top + window.scrollY - bar() + within * r.height); };" +
        " const report = () => { const list = blocks(); if (!list.length) return; const line = bar() + 1; let i = 0;" +
        "   for (; i < list.length - 1; i++) if (list[i].getBoundingClientRect().bottom > line) break;" +
        "   const r = list[i].getBoundingClientRect(); const into = r.height > 0 ? Math.max(0, Math.min(1, (line - r.top) / r.height)) : 0;" +
        "   invokeCSharpAction('mdpos:' + tok + '/' + (window.scrollY <= 0 ? 0 : i + 1) + '/' + list.length + '/' + into.toFixed(4)); };" +
        " let timer = 0; window.addEventListener('scroll', () => { clearTimeout(timer); timer = setTimeout(report, 250); }, { passive: true });" +
        " restore(); if (document.readyState !== 'complete') window.addEventListener('load', restore); else setTimeout(restore, 300); })();";
}
