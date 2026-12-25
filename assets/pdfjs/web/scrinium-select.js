// Select first, then tap: highlighting in pdf.js the way underline and strike-out already work in Scrinium. The colours sit in the toolbar (and, on a touch screen,
// in a bar at the bottom that appears while some text is selected); tapping one highlights the selected text at once, without opening the highlight tool and its panel.
// One file for every place that annotates (the Mac app, the Windows app, the web); it is only loaded where editing is allowed. A classic script.
(() => {
  'use strict';
  if (window.__scriniumSelect) return;
  window.__scriniumSelect = true;

  const HIGHLIGHT_COLOR = 31; // AnnotationEditorParamsType.HIGHLIGHT_COLOR of pdf.js
  const app = () => window.PDFViewerApplication;
  let manager = null;
  const uiManager = () => {
    if (manager) return manager;
    try { const a = app(); manager = (a && a.pdfViewer && a.pdfViewer._layerProperties && a.pdfViewer._layerProperties.annotationEditorUIManager) || null; } catch (e) { manager = null; } // when this script came after the viewer started
    return manager;
  };

  // The palette the highlight tool offers (settings can replace it): «yellow=#FFFF98,green=#53FFBC,…», without the high-contrast twins
  const palette = () => {
    let text = '';
    try { text = String(window.PDFViewerApplicationOptions.get('highlightEditorColors') || ''); } catch (e) { /* not ready */ }
    const colors = [];
    for (const part of text.split(',')) {
      const at = part.indexOf('=');
      if (at < 1) continue;
      const name = part.slice(0, at).trim(), value = part.slice(at + 1).trim();
      if (/_HCM$/i.test(name) || !/^#[0-9a-f]{6}$/i.test(value)) continue;
      colors.push({ name, value });
    }
    return colors.length ? colors : [{ name: 'yellow', value: '#FFFF98' }, { name: 'green', value: '#53FFBC' }, { name: 'blue', value: '#80EBFF' }, { name: 'pink', value: '#FFCBE6' }, { name: 'red', value: '#FF4F5F' }];
  };
  const NAMES = { yellow: 'amarillo', green: 'verde', blue: 'azul', pink: 'rosa', red: 'rojo' };
  const label = name => NAMES[name.toLowerCase()] || name;

  const toast = text => {
    let t = document.getElementById('aqSelToast');
    if (!t) {
      t = document.createElement('div'); t.id = 'aqSelToast';
      t.style.cssText = 'position:fixed;top:56px;left:50%;transform:translateX(-50%);background:#323232;color:#fff;padding:7px 14px;border-radius:6px;font:13px system-ui,sans-serif;z-index:99999;transition:opacity .3s';
      document.body.appendChild(t);
    }
    t.textContent = text; t.style.opacity = 1; clearTimeout(t._h); t._h = setTimeout(() => { t.style.opacity = 0; }, 2200);
  };

  const hasSelection = () => {
    const sel = getSelection();
    if (!sel || sel.rangeCount === 0 || sel.isCollapsed) return false;
    const node = sel.anchorNode && (sel.anchorNode.nodeType === 1 ? sel.anchorNode : sel.anchorNode.parentElement);
    return !!(node && node.closest && node.closest('.textLayer'));
  };

  function highlight(color) {
    const m = uiManager();
    if (!m) { toast('El visor aún no está listo'); return; }
    if (!hasSelection()) { toast('Selecciona primero el texto'); return; }
    try { m.updateParams(HIGHLIGHT_COLOR, color); } catch (e) { /* the colour of the next one is the tool's own */ }
    m.highlightSelection('scrinium_toolbar');
    // highlightSelection leaves the highlight tool on (with its panel open) when none was; this is a one-shot action, so give the tool back
    const a = app();
    if (wasIdle && a && a.eventBus) setTimeout(() => a.eventBus.dispatch('switchannotationeditormode', { source: a, mode: 0 }), 250);
  }
  let wasIdle = true;
  const idle = () => { const a = app(); try { return !a || !a.pdfViewer || a.pdfViewer.annotationEditorMode <= 0; } catch (e) { return true; } };

  const dots = (className, extra) => {
    const group = document.createElement('div');
    group.className = className;
    for (const c of palette()) {
      const b = document.createElement('button');
      b.type = 'button'; b.className = 'aqDot'; b.style.backgroundColor = c.value;
      b.title = 'Resaltar el texto seleccionado en ' + label(c.name); b.setAttribute('aria-label', b.title);
      b.addEventListener('mousedown', e => e.preventDefault());     // keep the text selected
      b.addEventListener('pointerdown', e => e.preventDefault());
      b.addEventListener('click', () => { wasIdle = idle(); highlight(c.value); });
      group.appendChild(b);
    }
    if (extra) extra(group);
    return group;
  };

  // The page's policy refuses inline styles: the sheet is a file next to this script
  const sheet = document.createElement('link');
  sheet.rel = 'stylesheet';
  sheet.href = (document.currentScript ? document.currentScript.src : '/pdfjs/web/scrinium-select.js').replace(/\.js(\?.*)?$/, '.css$1'); // with the script's version, so a phone does not keep an old sheet
  document.head.appendChild(sheet);

  // The toolbar group, next to the editing tools (and the underline and strike-out buttons where they exist)
  const putInToolbar = () => {
    if (document.getElementById('aqHighlightButtons')) return true;
    const host = document.getElementById('editorModeButtons');
    if (!host || !host.parentNode) return false;
    const group = dots('aqToolbarDots');
    group.id = 'aqHighlightButtons';
    host.parentNode.insertBefore(group, document.getElementById('aqMarkButtons') || host);
    return true;
  };

  // The bar for a touch screen: the editing tools may be folded away there, and the selection handles are the natural way to choose the text
  let bar = null;
  const touch = () => matchMedia('(pointer: coarse)').matches || innerWidth <= 700;
  const refreshBar = () => {
    if (!bar) {
      bar = document.createElement('div'); bar.id = 'aqSelBar'; bar.setAttribute('role', 'toolbar'); bar.setAttribute('aria-label', 'Marcar el texto seleccionado');
      bar.appendChild(dots('aqBarDots', group => {
        // underline and strike-out are Scrinium's own buttons where the app saves them (the web has none)
        for (const [id, text, cls] of [['aqUnderline', 'U', 'u'], ['aqStrike', 'S', 's']]) {
          const b = document.createElement('button'); b.type = 'button'; b.className = 'aqBarMark ' + cls; b.textContent = text; b.dataset.target = id;
          b.addEventListener('mousedown', e => e.preventDefault()); b.addEventListener('pointerdown', e => e.preventDefault());
          b.addEventListener('click', () => { const t = document.getElementById(id); if (t) t.click(); });
          group.appendChild(b);
        }
      }));
      document.body.appendChild(bar);
    }
    for (const b of bar.querySelectorAll('.aqBarMark')) b.hidden = !document.getElementById(b.dataset.target);
    bar.classList.toggle('on', touch() && hasSelection());
  };
  let pending = 0;
  document.addEventListener('selectionchange', () => { clearTimeout(pending); pending = setTimeout(refreshBar, 200); });
  document.addEventListener('pointerup', () => { clearTimeout(pending); pending = setTimeout(refreshBar, 120); }, true);

  // On an iPad the toolbar sometimes stopped being drawn while annotating (after selecting text or deleting a highlight) though its buttons still answered, and
  // turning the device drew it again: WebKit not repainting it. A change of its transform makes it draw again, in the moments it went missing.
  let repaintQueued = false;
  const repaint = () => {
    if (repaintQueued) return;
    repaintQueued = true;
    requestAnimationFrame(() => {
      const bar = document.getElementById('toolbarContainer');
      repaintQueued = false;
      if (!bar) return;
      bar.style.transform = 'translateZ(0)';
      requestAnimationFrame(() => requestAnimationFrame(() => { bar.style.transform = ''; }));
    });
  };
  document.addEventListener('selectionchange', () => setTimeout(repaint, 250));
  document.addEventListener('focusin', repaint);
  if (window.visualViewport) { visualViewport.addEventListener('resize', repaint); visualViewport.addEventListener('scroll', repaint); }

  // Tapping a saved highlight selects it and turns the highlight tool on without its button being pressed. After deleting it the tool stayed on, so touching the
  // page highlighted instead of answering as usual, and with the toolbar not drawn nothing said why. The tool goes off again a few seconds after deleting what
  // turned it on, once «Deshacer» has had its moment (turning it off closes that bar), unless the tool was chosen with its button.
  let chosenAt = 0, chosen = false, offTimer = 0;
  document.addEventListener('pointerdown', e => { if (e.target.closest && e.target.closest('#editorModeButtons, #aqHighlightButtons, #aqSelBar')) chosenAt = Date.now(); }, true);
  document.addEventListener('keydown', () => { chosenAt = Date.now(); }, true);
  const watchUndo = () => {
    const undo = document.getElementById('editorUndoBar');
    if (!undo) { setTimeout(watchUndo, 200); return; }
    // pdf.js moves the focus to this bar a tenth of a second after showing it, and on the iPad that is when the toolbar stopped being drawn until the device
    // was turned (the repaint above was not enough; seen by the user, 30/11/2026). Without the focus the bar still shows and «Deshacer» still answers a tap;
    // only a keyboard no longer lands on it by itself. Its own buttons keep their focus.
    undo.focus = () => {};
    new MutationObserver(() => {
      repaint();
      clearTimeout(offTimer);
      if (undo.hidden || chosen || idle()) return;
      offTimer = setTimeout(() => { const a = app(); if (!chosen && !idle() && a && a.eventBus) a.eventBus.dispatch('switchannotationeditormode', { source: a, mode: 0 }); }, 4000);
    }).observe(undo, { attributes: true, attributeFilter: ['hidden'] });
  };

  const start = () => {
    const a = app();
    if (!a || !a.eventBus || !document.body) { setTimeout(start, 50); return; }
    a.eventBus.on('annotationeditoruimanager', e => { manager = e.uiManager; });
    a.eventBus.on('annotationeditormodechanged', ({ mode }) => {
      chosen = mode > 0 && Date.now() - chosenAt < 1500;
      if (mode <= 0) clearTimeout(offTimer);
      repaint();
    });
    watchUndo();
    const wait = () => { if (!putInToolbar()) setTimeout(wait, 100); };
    wait();
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
})();
