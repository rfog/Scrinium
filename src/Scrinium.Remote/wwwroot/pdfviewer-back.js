// A way back from the pdf.js viewer of the web interface. The viewer opens in a window of its own; on iOS the edge swipe goes back, but an installed app in Android has no
// back button in it, and the only way out was closing the whole app. The button leaves with «atrás» when there is somewhere to go back to, and to the page otherwise.
// With annotations not saved yet it asks first (save and leave, leave without saving, stay). pdf.js's own question is the browser's «beforeunload», which an app
// installed on iOS does not show: leaving annotated or after deleting a highlight did not ask, did not save, and could leave the app hung (seen by the user,
// 30/11/2026). pdf.js also asks whenever the document has any annotation, saved or not, so once the choice is made here its question is skipped.
(() => {
  'use strict';
  let leaving = false;
  // Before pdf.js's own listener, which is added when the viewer starts: listeners on the same target run in the order they were added
  window.addEventListener('beforeunload', e => { if (leaving) e.stopImmediatePropagation(); });

  // In the Inbox of the home page the viewer is in a frame: that page has its own way back, and asks here before it goes on to another document
  const framed = window.top !== window;
  if (framed) document.documentElement.classList.add('scriniumFramed');
  // pdf.js announces «webviewerloaded» to the document of the page around, not to its own: in the frame nothing of ours heard it, so its settings were not
  // applied and a dark page stayed hidden waiting to be darkened (all black, seen by the user 14/12/2026). It is passed on to this document, where they listen
  if (framed) try {
    const outside = window.parent.document;
    const relay = e => {
      if (!e.detail || e.detail.source !== window) return; // another viewer's
      outside.removeEventListener('webviewerloaded', relay);
      document.dispatchEvent(new CustomEvent('webviewerloaded', { detail: e.detail }));
    };
    outside.addEventListener('webviewerloaded', relay);
  } catch (e) { /* a page of another origin: pdf.js tells its own document then */ }
  window.scriniumHasUnsaved = () => unsaved();
  window.scriniumLeaving = () => { leaving = true; };

  const go = () => {
    leaving = true;
    if (window.opener && !window.opener.closed) { try { window.close(); } catch (e) { /* not allowed */ } }
    if (history.length > 1) history.back(); else location.href = '/';
  };

  const unsaved = () => { const app = window.PDFViewerApplication; return !!(window.scriniumUnsaved || (app && app._annotationStorageModified)); }; // the first is a failed upload (pdfviewer-edit.js)

  // The question, in the page: confirm() offers two answers and this needs three. Its look is in pdfviewer-edit.css (only an editable viewer has anything to save)
  const ask = () => new Promise(resolve => {
    const shade = document.createElement('div');
    shade.id = 'scriniumLeave';
    shade.setAttribute('role', 'dialog'); shade.setAttribute('aria-modal', 'true'); shade.setAttribute('aria-labelledby', 'scriniumLeaveText');
    const box = document.createElement('div');
    const text = document.createElement('p');
    text.id = 'scriniumLeaveText';
    text.textContent = 'Hay cambios en las anotaciones sin guardar.';
    box.appendChild(text);
    const row = document.createElement('div');
    const done = answer => { shade.remove(); resolve(answer); };
    for (const [answer, label, main] of [['save', 'Guardar y salir', true], ['discard', 'Salir sin guardar', false], ['stay', 'Seguir aquí', false]]) {
      const b = document.createElement('button');
      b.type = 'button'; b.textContent = label;
      if (main) b.className = 'main';
      b.addEventListener('click', () => done(answer));
      row.appendChild(b);
    }
    box.appendChild(row);
    shade.appendChild(box);
    shade.addEventListener('click', e => { if (e.target === shade) done('stay'); });
    document.body.appendChild(shade);
    row.firstChild.focus({ preventScroll: true });
  });

  const back = async () => {
    if (!unsaved() || typeof window.scriniumSave !== 'function') { go(); return; }
    const answer = await ask();
    if (answer === 'stay') return;
    if (answer === 'save' && !(await window.scriniumSave())) return; // the toast says why; nothing is lost by staying
    go();
  };

  const make = () => {
    const left = document.getElementById('toolbarViewerLeft');
    if (!left || document.getElementById('scriniumBack')) return !!left;
    const b = document.createElement('button');
    b.id = 'scriniumBack'; b.type = 'button'; b.className = 'toolbarButton';
    b.title = 'Volver a la lista'; b.setAttribute('aria-label', 'Volver a la lista');
    b.textContent = '‹'; // ‹
    b.style.cssText = 'font:600 30px/1 system-ui,sans-serif;width:40px;color:inherit;margin-inline-end:4px';
    b.addEventListener('click', back);
    left.insertBefore(b, left.firstChild);
    return true;
  };
  if (framed) return;
  const wait = () => { if (!make()) setTimeout(wait, 100); };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', wait); else wait();
})();
