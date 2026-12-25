namespace Anaquel.Mac;

/// <summary>
/// The scripts that MacPdfJsServer adds to the pdf.js viewer page, as files of its own origin (the page's policy refuses inline scripts and styles).
/// «highlight.js» and «marks.js» are the scripts of Anaquel for Windows (PdfViewerControl) as they are; «common.js», «preview.js» and «save.js» do on
/// the Mac what WebView2 did there: report the page, hide the editing tools in the preview, and send the save to the app instead of downloading it.
/// </summary>
internal static class MacPdfJsScripts
{
    public static string? Get(string name) => name switch
    {
        "common.js" => Common,
        "preview.js" => Preview,
        "save.js" => Save,
        "highlight.js" => HighlightFollowsText,
        "marks.js" => MarkTools,
        _ => null,
    };

    /// <summary>Messages to the app (Avalonia's invokeCSharpAction) and the page being read, with the token of the document.</summary>
    private const string Common = """
        (() => {
          const send = m => { try { if (typeof invokeCSharpAction === 'function') invokeCSharpAction(m); } catch (e) {} };
          window.__aqSend = send;
          const tok = ((new URLSearchParams(location.search).get('file') || '').match(/\/doc\/([0-9a-f]{32})\.pdf/) || [])[1] || '';
          window.__aqToken = tok;
          const hook = () => {
            const a = window.PDFViewerApplication;
            if (!a || !a.eventBus) { setTimeout(hook, 50); return; }
            const page = () => send('pdfpage:' + a.page + '/' + a.pagesCount + '/' + tok);
            a.eventBus.on('pagechanging', page);
            a.eventBus.on('pagesloaded', page);
          };
          hook();
        })();
        """;

    /// <summary>The preview only reads: no editing, saving, printing or opening other files (the annotator is for that), as in Anaquel for Windows.</summary>
    private const string Preview = """
        (() => {
          const hide = () => {
            for (const id of ['editorModeButtons', 'editorModeSeparator', 'downloadButton', 'printButton', 'secondaryDownload', 'secondaryPrint', 'secondaryOpenFile'])
            { const e = document.getElementById(id); if (e) e.style.setProperty('display', 'none', 'important'); }
          };
          document.addEventListener('DOMContentLoaded', hide);
          const hook = () => { const a = window.PDFViewerApplication; if (!a || !a.eventBus) { setTimeout(hook, 50); return; } hide(); };
          hook();
        })();
        """;

    /// <summary>
    /// pdf.js saves by «downloading» the new PDF; here the bytes go to the app (first the underline/strike-out marks, then the PDF), which writes them over
    /// the original. ⌘S is pdf.js' own save.
    /// </summary>
    private const string Save = """
        (() => {
          const hook = () => {
            const a = window.PDFViewerApplication;
            if (!a || !a.downloadManager) { setTimeout(hook, 50); return; }
            a.downloadManager.download = async data => {
              const tok = window.__aqToken, send = window.__aqSend || (() => {});
              try {
                if (!data) { send('pdfsaved:fail:' + tok); return; }
                await fetch('/aq/save/' + tok + '?part=marks', { method: 'POST', body: JSON.stringify(window.__aqMarks || []) });
                const r = await fetch('/aq/save/' + tok, { method: 'POST', body: data });
                send((r.ok ? 'pdfsaved:ok:' : 'pdfsaved:fail:') + tok);
              } catch (e) { send('pdfsaved:fail:' + tok); }
            };
          };
          hook();
        })();
        """;

    /// <summary>The highlighter follows the text also when the drag starts between lines or in the margin (Anaquel for Windows).</summary>
    private const string HighlightFollowsText = """
        (() => { if (location.pathname.indexOf('/pdfjs/') !== 0) return; document.addEventListener('DOMContentLoaded', () => { if (!document.getElementById('aqCss')) { const l = document.createElement('link'); l.id = 'aqCss'; l.rel = 'stylesheet';   l.href = '/pdfjs/web/anaquel.css'; document.head.appendChild(l); } }); const root = document.documentElement; const mark = e => root.classList.toggle('aq-pen', e.pointerType === 'pen'); for (const type of ['pointerover', 'pointermove', 'pointerdown']) document.addEventListener(type, mark, true); const caret = (x, y) => { if (document.caretPositionFromPoint) { const p = document.caretPositionFromPoint(x, y); return p ? { node: p.offsetNode, off: p.offset } : null; }   const r = document.caretRangeFromPoint && document.caretRangeFromPoint(x, y); return r ? { node: r.startContainer, off: r.startOffset } : null; }; let pen = null; document.addEventListener('pointerdown', e => {   const t = e.target; const layer = t && t.closest ? t.closest('.textLayer.highlighting') : null; if (!layer || e.button !== 0) return;   const blank = t === layer || t.classList.contains('endOfContent') || t.classList.contains('textLayerImages') || t.classList.contains('textLayerImagePlaceholder') || t.getAttribute('role') === 'img';   if (blank) e.stopPropagation();   if (e.pointerType === 'pen') { const c = caret(e.clientX, e.clientY); if (c && c.node) { pen = { id: e.pointerId, node: c.node, off: c.off };     getSelection().setBaseAndExtent(c.node, c.off, c.node, c.off); } } }, true); document.addEventListener('pointermove', e => { if (!pen || e.pointerId !== pen.id) return; const c = caret(e.clientX, e.clientY);   if (c && c.node) getSelection().setBaseAndExtent(pen.node, pen.off, c.node, c.off); }, true); const end = e => { if (pen && e.pointerId === pen.id) pen = null; }; document.addEventListener('pointerup', end, true); document.addEventListener('pointercancel', end, true);})();
        """;

    /// <summary>Underline and strike-out buttons for pdf.js' toolbar, with the marks kept until the save writes them (Anaquel for Windows).</summary>
    private const string MarkTools = """
        (() => { if (location.pathname.indexOf('/pdfjs/') !== 0) return; window.__aqMarks = []; const colorOf = kind => Object.assign({ underline: '#1e66d0', strike: '#d92b2b' }, window.__aqColors || {})[kind]; const app = () => window.PDFViewerApplication; const toast = text => { let t = document.getElementById('aqToast'); if (!t) { t = document.createElement('div'); t.id = 'aqToast';   t.style.cssText = 'position:fixed;top:56px;left:50%;transform:translateX(-50%);background:#323232;color:#fff;padding:7px 14px;border-radius:6px;font:13px -apple-system,sans-serif;z-index:99999;transition:opacity .3s'; document.body.appendChild(t); }   t.textContent = text; t.style.opacity = 1; clearTimeout(t._h); t._h = setTimeout(() => { t.style.opacity = 0; }, 2200); }; const textRects = (layer, range) => { const out = []; const walker = document.createTreeWalker(layer, NodeFilter.SHOW_TEXT); let n;   while ((n = walker.nextNode())) { if (!range.intersectsNode(n)) continue; const r = document.createRange(); r.selectNodeContents(n);     if (n === range.startContainer) r.setStart(n, range.startOffset); if (n === range.endContainer) r.setEnd(n, range.endOffset); if (r.collapsed) continue;     for (const c of r.getClientRects()) if (c.width > 0.5 && c.height > 0.5) out.push({ l: c.left, t: c.top, r: c.right, b: c.bottom }); } return out; }; const lines = rects => { rects.sort((a, b) => (a.t - b.t) || (a.l - b.l)); const out = [];   for (const q of rects) { const last = out[out.length - 1]; const h = q.b - q.t;     if (last && Math.min(last.b, q.b) - Math.max(last.t, q.t) > 0.6 * h && q.l - last.r < h) { last.r = Math.max(last.r, q.r); last.t = Math.min(last.t, q.t); last.b = Math.max(last.b, q.b); } else out.push({ l: q.l, t: q.t, r: q.r, b: q.b }); } return out; }; const draw = pageNumber => { const a = app(); const view = a && a.pdfViewer && a.pdfViewer.getPageView(pageNumber - 1); if (!view || !view.div || !view.viewport) return;   const layer = view.div.querySelector('.textLayer'); if (!layer) return; const old = view.div.querySelector('.aqMarks'); if (old) old.remove();   const mine = window.__aqMarks.filter(m => m.page === pageNumber); if (!mine.length) return; const vp = view.viewport; const ns = 'http://www.w3.org/2000/svg';   const svg = document.createElementNS(ns, 'svg'); svg.setAttribute('class', 'aqMarks');   svg.style.cssText = 'position:absolute;pointer-events:none;z-index:3;left:' + layer.offsetLeft + 'px;top:' + layer.offsetTop + 'px;width:' + layer.offsetWidth + 'px;height:' + layer.offsetHeight + 'px';   for (const m of mine) for (const q of m.quads) {     const TL = vp.convertToViewportPoint(q[0], q[1]), TR = vp.convertToViewportPoint(q[2], q[3]), BL = vp.convertToViewportPoint(q[4], q[5]), BR = vp.convertToViewportPoint(q[6], q[7]);     const from = m.kind === 'strike' ? [(TL[0] + BL[0]) / 2, (TL[1] + BL[1]) / 2] : BL; const to = m.kind === 'strike' ? [(TR[0] + BR[0]) / 2, (TR[1] + BR[1]) / 2] : BR;     const line = document.createElementNS(ns, 'line'); line.setAttribute('x1', from[0]); line.setAttribute('y1', from[1]); line.setAttribute('x2', to[0]); line.setAttribute('y2', to[1]);     line.setAttribute('stroke', m.color); line.setAttribute('stroke-width', '1.6'); svg.appendChild(line); }   view.div.appendChild(svg); }; const refreshUndo = () => { const b = document.getElementById('aqMarkUndo'); if (b) b.classList.toggle('aqHidden', !window.__aqMarks.length); }; const addMark = kind => { const sel = getSelection(); if (!sel || sel.rangeCount === 0 || sel.isCollapsed) { toast('Selecciona primero el texto'); return; }   const a = app(); const range = sel.getRangeAt(0); let added = 0;   for (const page of document.querySelectorAll('.page[data-page-number]')) { const layer = page.querySelector('.textLayer'); if (!layer) continue;     const number = parseInt(page.getAttribute('data-page-number'), 10); const view = a.pdfViewer.getPageView(number - 1); if (!view || !view.viewport) continue;     const box = layer.getBoundingClientRect(); const found = lines(textRects(layer, range)); if (!found.length) continue; const vp = view.viewport;     const quads = found.map(q => { const x1 = q.l - box.left, x2 = q.r - box.left, y1 = q.t - box.top, y2 = q.b - box.top;       const tl = vp.convertToPdfPoint(x1, y1), tr = vp.convertToPdfPoint(x2, y1), bl = vp.convertToPdfPoint(x1, y2), br = vp.convertToPdfPoint(x2, y2);       return [tl[0], tl[1], tr[0], tr[1], bl[0], bl[1], br[0], br[1]]; });     window.__aqMarks.push({ page: number, kind: kind, color: colorOf(kind), quads: quads }); draw(number); added++; }   if (!added) { toast('Selecciona texto del documento'); return; } sel.removeAllRanges(); refreshUndo(); toast((kind === 'strike' ? 'Tachado' : 'Subrayado') + ' añadido; se guarda con el PDF'); }; const undo = () => { const last = window.__aqMarks.pop(); if (last) draw(last.page); refreshUndo(); }; document.addEventListener('DOMContentLoaded', () => {   if (!document.getElementById('aqCss')) { const l = document.createElement('link'); l.id = 'aqCss'; l.rel = 'stylesheet'; l.href = '/pdfjs/web/anaquel.css'; document.head.appendChild(l); }   const host = document.getElementById('editorModeButtons'); if (!host || !host.parentNode) return;   const make = (id, title, html, click) => { const b = document.createElement('button'); b.type = 'button'; b.id = id; b.className = 'toolbarButton aqMarkButton'; b.title = title; b.innerHTML = html;     b.addEventListener('mousedown', e => e.preventDefault()); b.addEventListener('click', click); return b; };   const group = document.createElement('div'); group.className = 'splitToolbarButton'; group.id = 'aqMarkButtons';   group.appendChild(make('aqUnderline', 'Subrayar el texto seleccionado', '<span class="aqU">U</span>', () => addMark('underline')));   group.appendChild(make('aqStrike', 'Tachar el texto seleccionado', '<span class="aqS">S</span>', () => addMark('strike')));   group.appendChild(make('aqMarkUndo', 'Quitar el último subrayado o tachado (sin guardar)', '<span>&#8630;</span>', undo)); group.lastChild.classList.add('aqHidden');   host.parentNode.insertBefore(group, host);   const hook = () => { const a = app(); if (!a || !a.eventBus) { setTimeout(hook, 50); return; } a.eventBus.on('pagerendered', e => draw(e.pageNumber)); }; hook(); });})();
        """;
}
