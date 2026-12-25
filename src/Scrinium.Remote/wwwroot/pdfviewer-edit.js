// Scrinium's pdf.js viewer for the web when annotating is allowed: the same settings as pdfviewer.js (the document fetched in pieces) with the editing tools on, and the
// save button sends the annotated PDF to the server (POST /api/v1/pdf/save) instead of downloading it. pdf.js saves by appending to the original bytes, so the file
// is not recompressed and does not grow beyond the annotations. A classic script loaded before the viewer's modules.
(() => {
  'use strict';
  const fileParam = new URLSearchParams(location.search).get('file') || '';
  const id = new URLSearchParams(fileParam.split('?')[1] || '').get('id');

  document.addEventListener('webviewerloaded', () => {
    const options = window.PDFViewerApplicationOptions;
    if (!options) return;
    options.set('disablePreferences', true);
    options.set('disableStream', true);
    options.set('disableAutoFetch', true);
    options.set('enableScripting', false);
    options.set('enableAltText', false);
  });

  let toast;
  const say = (text, error) => {
    if (!toast) { toast = document.createElement('div'); toast.id = 'scriniumToast'; toast.setAttribute('role', 'status'); document.body.appendChild(toast); }
    toast.textContent = text;
    toast.className = error ? 'error' : '';
    toast.hidden = false;
    clearTimeout(say.timer);
    say.timer = setTimeout(() => { toast.hidden = true; }, error ? 8000 : 3000);
  };

  // Returns whether the server kept it. pdf.js marks the document as saved when it builds the file, before the server answers, so a failed upload is remembered
  // here (window.scriniumUnsaved): the back button asks again instead of losing the annotations
  const upload = async blob => { const ok = await send(blob); window.scriniumUnsaved = !ok; return ok; };
  async function send(blob) {
    if (!id) { say('No se sabe qué documento es: ábrelo desde la lista de resultados.', true); return false; }
    say('Guardando en el servidor…');
    try {
      const res = await fetch('/api/v1/pdf/save?id=' + encodeURIComponent(id), {
        method: 'POST', credentials: 'same-origin', body: blob, headers: { 'X-Anaquel': '1', 'Content-Type': 'application/pdf' },
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { say(data.error || 'Error ' + res.status, true); return false; }
      const app = window.PDFViewerApplication;
      try { app.pdfDocument.annotationStorage.resetModified(); } catch (e) { /* older viewers */ }
      say('Guardado.');
      return true;
    } catch (err) { say('No hay conexión con el servidor: no se guardó.', true); return false; }
  }
  let uploading = null;

  // Save and wait for the server, for leaving with the back button (pdfviewer-back.js): pdf.js's save only starts the «download», which here is the upload
  window.scriniumSave = async () => {
    const app = window.PDFViewerApplication;
    if (!app || !app.downloadManager) return false;
    uploading = null;
    await app.save();
    return uploading ? await uploading : false;
  };

  // Diagnosis on a touch screen (viewer URL with &debug=1): the last events (focus, pointers, touches, resizes) shown over the page, to see what takes the focus from a text
  // block when the keyboard comes up. It does not touch the events: it only listens in the capture phase.
  if (new URLSearchParams(location.search).get('debug') === '1') {
    const lines = [];
    const box = document.createElement('pre');
    box.id = 'scriniumDebug';
    const describe = node => !node ? '-' : (node.nodeName || String(node)) + (node.className && typeof node.className === 'string' ? '.' + node.className.split(' ')[0] : '');
    const add = (type, e) => {
      const at = new Date();
      const extra = e && e.pointerType ? ' ' + e.pointerType : e && e.relatedTarget !== undefined ? ' →' + describe(e.relatedTarget) : '';
      lines.push(at.toLocaleTimeString() + '.' + String(at.getMilliseconds()).padStart(3, '0') + ' ' + type + ' ' + describe(e && e.target) + extra);
      if (lines.length > 28) lines.shift();
      box.textContent = lines.join('\n') + '\nviewport ' + innerWidth + 'x' + innerHeight + (window.visualViewport ? ' visual ' + Math.round(visualViewport.width) + 'x' + Math.round(visualViewport.height) : '');
    };
    ['focusin', 'focusout', 'pointerdown', 'pointerup', 'pointercancel', 'touchstart', 'touchend', 'resize', 'blur'].forEach(type => window.addEventListener(type, e => add(type, e), true));
    if (window.visualViewport) visualViewport.addEventListener('resize', e => add('visualViewport.resize', e));
    document.addEventListener('DOMContentLoaded', () => document.body.appendChild(box));
  }

  // Once the viewer is ready, the save path (a download of the annotated blob) goes to the server instead
  const timer = setInterval(() => {
    const app = window.PDFViewerApplication;
    if (!app || !app.initialized || !app.downloadManager) return;
    clearInterval(timer);
    app.downloadManager.download = (blob) => { uploading = upload(blob); };
  }, 100);
})();
