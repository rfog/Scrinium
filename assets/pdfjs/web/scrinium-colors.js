// Colours of the pages in Scrinium's pdf.js viewer (the web, the Windows app and the Mac use this same file). A classic script loaded before the viewer's modules,
// so it hears «webviewerloaded» before the viewer reads its options.
//   claro     as printed
//   oscuro    dark pages with the pictures as they are, like the smart dark mode of Apple's apps
//   invertido the whole page dark, pictures too: for scans, which are one big picture that «oscuro» would leave white
// Every document opens as the device is (dark → oscuro, light → claro) and follows it while it is open; the button changes only the document on screen.
//
// The dark modes change the pixels of each page once pdf.js has drawn it («pagerendered»): the lightness is turned round keeping hue and saturation, so white
// paper goes black, black text light grey, and a yellow highlight a dark yellow with the text still readable over it. A CSS invert cannot do that: it turns
// yellow almost black, so saved highlights vanished. In «oscuro» the boxes of the pictures (pdf.js records them with imagesRightClickMinSize) keep their pixels.
// pdf.js's own page colours (forcePageColors) are not used: in pdf.js 6.3 they pass the whole canvas, pictures included, through a grey filter.
(() => {
  'use strict';
  const MODES = ['claro', 'oscuro', 'invertido'];
  const GLYPHS = { claro: '○', oscuro: '●', invertido: '◑' };
  const NAMES = { claro: 'claro', oscuro: 'oscuro', invertido: 'invertido (para escaneados)' };
  const DONE = 'scrinium-done';
  const PICTURE = 'scrinium-picture'; // a page that keeps its light paper in «oscuro» because it is one picture: a scan
  const darkDevice = window.matchMedia('(prefers-color-scheme: dark)');
  const root = document.documentElement;
  let chosen = null; // what the button chose for this document; null = as the device

  // The rules are in a sheet next to this file: the viewer's policy does not take a <style> written by a script. With this script's version, because the web
  // keeps the viewer's files for a day and an old sheet does not know these classes
  const sheet = document.createElement('link');
  sheet.rel = 'stylesheet';
  sheet.href = 'scrinium-colors.css' + (document.currentScript ? new URL(document.currentScript.src).search : '');
  document.head.appendChild(sheet);

  const current = () => chosen || (darkDevice.matches ? 'oscuro' : 'claro');

  // Lightness L (0..1, as in HSL) → new lightness, keeping hue and saturation. Greys are turned round: white 0 (black), black .77 (#c4c4c4, the text of the
  // rest of Scrinium in dark mode: white glares on black), a grey header in between. Colours, the highlights, go to .2 (pure) down to .12 (pale), so the
  // light text over them still reads and they still show on black; the target slides from one curve to the other with the saturation. Indexed by max+min of the pixel (0..510 = 2L·255), in 0..255.
  const GREY = new Float32Array(511), COLOUR = new Float32Array(511);
  for (let sum = 0; sum <= 510; sum++) {
    const l = sum / 510;
    GREY[sum] = 0.77 * (1 - l) * 255;
    COLOUR[sum] = (l <= 0.5 ? 0.77 - (0.77 - 0.2) * (l / 0.5) : 0.2 - 0.08 * (l - 0.5) / 0.5) * 255; // pale highlights (pdf.js's yellow is #FFFF98) stay visible
  }
  const darken = data => {
    for (let i = 0; i < data.length; i += 4) {
      const r = data[i], g = data[i + 1], b = data[i + 2];
      const max = r > g ? (r > b ? r : b) : (g > b ? g : b);
      const min = r < g ? (r < b ? r : b) : (g < b ? g : b);
      const sum = max + min, l = sum / 2;
      const room = 255 - (sum > 255 ? sum - 255 : 255 - sum); // the largest max-min this lightness allows
      if (room <= 0 || max === min) { data[i] = data[i + 1] = data[i + 2] = GREY[sum]; continue; }
      // A slight tint is the anti-aliasing of the letters (coloured on screens that draw text by subpixels): grey, or it shows as coloured fringes
      const raw = (max - min) / room;
      if (raw < 0.25) { data[i] = data[i + 1] = data[i + 2] = GREY[sum]; continue; }
      const s = (raw - 0.25) / 0.75, t = GREY[sum] + s * (COLOUR[sum] - GREY[sum]);
      const k = (255 - Math.abs(2 * t - 255)) / room;
      data[i] = t + (r - l) * k; data[i + 1] = t + (g - l) * k; data[i + 2] = t + (b - l) * k; // the array clamps and rounds
    }
  };

  // The boxes of the pictures in canvas pixels. pdf.js gives three corners of each, as fractions of the page; a detail canvas (high zoom) covers only a part of it
  const pictureBoxes = (coords, canvas, area) => {
    const boxes = [];
    if (!coords) return boxes;
    for (let i = 0; i + 5 < coords.length; i += 6) {
      const [x1, y1, x2, y2, x3, y3] = coords.subarray ? coords.subarray(i, i + 6) : coords.slice(i, i + 6);
      const xs = [x1, x2, x3, x2 + x3 - x1], ys = [y1, y2, y3, y2 + y3 - y1];
      const toX = f => (f - area.left) / area.width * canvas.width, toY = f => (f - area.top) / area.height * canvas.height;
      const left = Math.max(0, Math.floor(toX(Math.min(...xs)))), top = Math.max(0, Math.floor(toY(Math.min(...ys))));
      const right = Math.min(canvas.width, Math.ceil(toX(Math.max(...xs)))), bottom = Math.min(canvas.height, Math.ceil(toY(Math.max(...ys))));
      if (right > left && bottom > top) boxes.push([left, top, right - left, bottom - top]);
    }
    return boxes;
  };
  const areaOf = canvas => {
    const s = canvas.style, pc = v => (parseFloat(v) || 0) / 100;
    return s.width && s.width.endsWith('%') ? { left: pc(s.left), top: pc(s.top), width: pc(s.width) || 1, height: pc(s.height) || 1 } : { left: 0, top: 0, width: 1, height: 1 };
  };

  const paint = (canvas, coords, isDetail) => {
    if (!canvas || canvas.classList.contains(DONE)) return;
    try {
      const mode = current();
      if (mode === 'claro' || !canvas.width || !canvas.height) return;
      const ctx = canvas.getContext('2d');
      const kept = mode === 'oscuro' ? pictureBoxes(coords, canvas, isDetail ? areaOf(canvas) : { left: 0, top: 0, width: 1, height: 1 }).map(([x, y, w, h]) => [x, y, ctx.getImageData(x, y, w, h)]) : [];
      if (!isDetail) canvas.closest('.page')?.classList.toggle(PICTURE, kept.some(([, , p]) => p.width * p.height > canvas.width * canvas.height / 2));
      const all = ctx.getImageData(0, 0, canvas.width, canvas.height);
      darken(all.data);
      ctx.putImageData(all, 0, 0);
      for (const [x, y, pixels] of kept) ctx.putImageData(pixels, x, y);
    } catch (e) {
      console.warn('scrinium-colors:', e);
    } finally {
      canvas.classList.add(DONE); // shown even if it failed: a light page is better than none
    }
  };

  document.addEventListener('webviewerloaded', () => {
    const options = window.PDFViewerApplicationOptions;
    const app = window.PDFViewerApplication;
    if (!options || !app) return;
    // pdf.js records where the pictures are only with this option. It is a preference, and the stored ones are applied after «webviewerloaded», so it is set
    // again once they are read (before the viewer starts: initialize waits for them too)
    const pictures = () => { if (options.get('imagesRightClickMinSize') < 0) options.set('imagesRightClickMinSize', 1); };
    pictures();
    app.preferences?.initializedPromise?.then(pictures, () => {});
    app.initializedPromise?.then(() => {
      app.eventBus.on('pagerendered', ({ source, isDetailView, cssTransform }) => {
        if (cssTransform || !source) return; // zoomed by CSS: the same pixels, already done
        if (isDetailView) paint(source.canvas, source.pageView?.imageCoordinates ?? source.pageView?.pdfPage?.imageCoordinates, true);
        else paint(source.canvas, source.imageCoordinates ?? source.pdfPage?.imageCoordinates, false);
      });
    });
  });

  const apply = (redraw) => {
    const mode = current();
    root.classList.toggle('scrinium-dark', mode !== 'claro');
    const b = document.getElementById('scriniumColors');
    if (b) {
      const label = 'Colores de las páginas: ' + NAMES[mode] + '. Pulsa para cambiar (claro, oscuro, invertido para escaneados)';
      b.title = label; b.setAttribute('aria-label', label);
      b.textContent = GLYPHS[mode];
    }
    // The pixels are changed when a page is drawn, so the pages are drawn again (the annotations being edited are not lost)
    if (!redraw) return;
    for (const c of document.querySelectorAll('.canvasWrapper canvas.' + DONE)) c.classList.remove(DONE);
    const box = document.getElementById('viewerContainer'), top = box?.scrollTop, left = box?.scrollLeft;
    window.PDFViewerApplication?.pdfViewer?.refresh();
    if (box) { box.scrollTop = top; box.scrollLeft = left; } // refresh scrolls to its idea of the current page
  };
  apply(false);

  const make = () => {
    const right = document.getElementById('toolbarViewerRight');
    if (!right || document.getElementById('scriniumColors')) return !!right;
    const b = document.createElement('button');
    b.id = 'scriniumColors'; b.type = 'button'; b.className = 'toolbarButton';
    b.style.cssText = 'font:20px/1 system-ui,sans-serif;width:36px;color:inherit';
    b.addEventListener('click', () => {
      chosen = MODES[(MODES.indexOf(current()) + 1) % MODES.length];
      apply(true);
    });
    right.insertBefore(b, right.firstChild);
    apply(false);
    return true;
  };
  const wait = () => { if (!make()) setTimeout(wait, 100); };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', wait); else wait();

  // Following the device while nothing was chosen here
  const follow = () => { if (!chosen) apply(true); };
  if (darkDevice.addEventListener) darkDevice.addEventListener('change', follow); else if (darkDevice.addListener) darkDevice.addListener(follow);

  // Clean up what earlier versions kept: the choice was remembered per device and a dark one stuck to every document
  try { localStorage.removeItem('scrinium-pdf-colors'); } catch (e) { /* private window */ }
})();
