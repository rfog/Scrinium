(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const HS = '\u0001', HE = '\u0002';
  let session = {}, lastQuery = '', shown = 50, current = -1, marks = [], shownItem = null;

  // A saved answer from the service worker (no connection): said once at the top until the server answers again
  const offline = on => { $('offlineBanner').hidden = !on; };
  window.addEventListener('online', () => offline(false));

  const api = async (path, options) => {
    const res = await fetch(path, Object.assign({ credentials: 'same-origin', headers: { 'X-Anaquel': '1', 'Content-Type': 'application/json' } }, options));
    offline(res.headers.get('X-Scrinium-Cached') === '1');
    if (res.status === 401 && path !== '/api/login') { showLogin(); throw new Error('login'); }
    const data = await res.json().catch(() => ({}));
    if (!res.ok) throw new Error(data.error || ('Error ' + res.status));
    return data;
  };

  const el = (tag, className, text) => { const e = document.createElement(tag); if (className) e.className = className; if (text != null) e.textContent = text; return e; };

  // Text with U+0001/U+0002 markers → DOM nodes (never innerHTML: the text comes from documents)
  const highlight = (parent, text) => {
    let open = false;
    for (const part of text.split(new RegExp('([' + HS + HE + '])'))) {
      if (part === HS) open = true;
      else if (part === HE) open = false;
      else if (part) parent.appendChild(open ? el('mark', '', part) : document.createTextNode(part));
    }
  };

  function showLogin() {
    $('app').hidden = true;
    $('login').hidden = false;
    $('loginNote').textContent = session.hasPassword === false ? 'Todavía no se ha puesto contraseña: quien administre el servidor la pone con «scrinium-server password».' : '';
    $('password').focus();
  }

  // ---- the places: Buscar, Inbox, Preguntar and Más, one at a time; the tabs of the reader and the podcasts leave for their own pages ----
  const VIEWS = ['search', 'inbox', 'ask', 'more'];
  const coarse = () => window.matchMedia && matchMedia('(pointer: coarse)').matches; // a finger: do not raise the keyboard by itself
  const badge = (id, n) => { const b = $(id); b.textContent = n > 99 ? '99+' : String(n); b.hidden = !n; };

  // Where a document goes beside its list (the same condition as app.css)
  const beside = window.matchMedia('(min-width: 900px) and (orientation: landscape), (pointer: coarse) and (orientation: landscape) and (min-width: 760px) and (min-height: 560px)');

  async function showView(name) {
    if (!(await leaveDoc())) return;
    if (name === 'reader') { location.href = '/lector'; return; }
    if (name === 'podcasts') { location.href = '/podcasts'; return; } // its own page too: Chrome installs one app per origin, so on Android this is the way in
    for (const v of VIEWS) $('view-' + v).hidden = v !== name;
    for (const tab of document.querySelectorAll('.tab')) {
      if (tab.dataset.view === name) tab.setAttribute('aria-current', 'page'); else tab.removeAttribute('aria-current');
    }
    $('preview').hidden = true; // what was open belongs to the place left
    keep('tab', name);
    if (name === 'inbox') {
      // Beside the list there is always a document to deal with: the first one comes up by itself
      if (session.inbox) loadInbox().then(() => { const first = inboxRows()[0]; if (first && beside.matches && atInbox() && $('preview').hidden && !selecting) openRow(first); });
      if (load('noteText') && ![...document.querySelectorAll('.panel')].some(p => !p.hidden) && session.uploads) openPanel('noteBox'); // a draft was left: back to it
    }
    if (name === 'search' && !$('query').value && !coarse()) $('query').focus();
    if (name === 'ask' && !coarse()) $('askQuestion').focus();
    if (name === 'ask') loadAskSetup();
    window.scrollTo(0, 0);
  }

  // Adding to the Inbox: one panel at a time under the row of ways to add
  function openPanel(id) {
    const wasOpen = id && !$(id).hidden;
    for (const panel of document.querySelectorAll('.panel')) panel.hidden = true;
    for (const chip of document.querySelectorAll('[data-add]')) chip.setAttribute('aria-pressed', 'false');
    if (!id || wasOpen) return;
    $(id).hidden = $('addBar').hidden = false;
    $('addToggle').setAttribute('aria-expanded', 'true');
    document.querySelector('[data-add="' + id + '"]').setAttribute('aria-pressed', 'true');
    if (id === 'noteBox' && !coarse()) $('noteText').focus();
    if (id === 'inkBox') requestAnimationFrame(sizeInk);
    $(id).scrollIntoView({ block: 'nearest' });
  }

  for (const tab of document.querySelectorAll('.tab')) tab.addEventListener('click', () => showView(tab.dataset.view));
  for (const chip of document.querySelectorAll('[data-add]')) chip.addEventListener('click', () => openPanel(chip.dataset.add));
  // «+» shows the ways to add
  $('addToggle').addEventListener('click', () => {
    $('addBar').hidden = !$('addBar').hidden;
    $('addToggle').setAttribute('aria-expanded', String(!$('addBar').hidden));
    if ($('addBar').hidden) openPanel(null);
  });
  for (const close of document.querySelectorAll('[data-close]')) close.addEventListener('click', () => openPanel(null));

  // A document open: over the screen on a phone, beside the list on a wide one (the stylesheet tells by this class)
  const syncDetail = () => {
    const open = !$('preview').hidden;
    $('app').classList.toggle('withDetail', open); // not «detail»: that is the class of the document pane itself, and #app would take its fixed, scrolling box
    document.body.classList.toggle('noscroll', open);
    if (open) return;
    for (const li of document.querySelectorAll('#list li.current, .items li.current')) li.classList.remove('current');
    dropPdf();
    openName = null;
  };
  new MutationObserver(syncDetail).observe($('preview'), { attributes: true, attributeFilter: ['hidden'] });
  // The row whose document is open stays tinted in its list (app.css, «current»); the Inbox marks its own (markOpen)
  document.addEventListener('click', e => {
    const li = e.target.closest && e.target.closest('#list li');
    if (!li) return;
    for (const other of li.parentElement.querySelectorAll('li.current')) other.classList.remove('current');
    li.classList.add('current');
  }, true);

  const capability = (label, on) => {
    const li = el('li');
    li.appendChild(el('span', '', label));
    li.appendChild(el('span', on ? 'yes' : 'no', on ? 'sí' : 'no'));
    return li;
  };

  async function showApp() {
    $('login').hidden = true;
    $('app').hidden = false;
    const indexes = await api('/api/indexes');
    showBases(indexes);
    loadSavedSearches();

    const kinds = session.jobs || [];
    const canAdd = !!session.uploads;
    const available = { search: true, inbox: !!session.inbox || canAdd, reader: !!session.reader, podcasts: !!session.podcasts, ask: kinds.includes('ask'), more: true };
    for (const tab of document.querySelectorAll('.tab')) tab.hidden = !available[tab.dataset.view];

    // What may be added to the Inbox decides the row of ways to add
    const allowed = { uploadBox: canAdd, noteBox: canAdd, voiceBox: canAdd, inkBox: canAdd, captureBox: kinds.includes('capture') };
    for (const chip of document.querySelectorAll('[data-add]')) chip.hidden = !allowed[chip.dataset.add];
    $('addToggle').hidden = !Object.values(allowed).some(Boolean);
    $('inboxSection').hidden = !session.inbox;
    const canRecord = window.isSecureContext && !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia) && typeof MediaRecorder !== 'undefined';
    $('voiceUnsupported').hidden = canRecord;
    $('voiceControls').hidden = !canRecord;
    $('noteTitle').value = load('noteTitle') || '';
    $('noteText').value = load('noteText') || '';

    const caps = $('caps');
    caps.replaceChildren();
    for (const [label, on] of [['Buscar y leer', true], ['Descargar documentos', session.downloads], ['Ver PDF', session.pdfViewer && session.downloads], ['Anotar PDF', session.annotate],
      ['Enviar al Inbox', canAdd], ['Ordenar el Inbox', session.inbox], ['Lector de feeds', session.reader], ['Podcasts', session.podcasts], ['Preguntar a tus documentos', kinds.includes('ask')],
      ['Resumir, traducir, OCR, transcribir', kinds.includes('summarize')]]) caps.appendChild(capability(label, !!on));

    // The counts on the bar are known before the places are opened
    if (session.inbox) loadInbox();
    const saved = load('tab');
    showView(saved && available[saved] ? saved : 'search');
  }

  // Who came from /lector or /podcasts without a session goes back there once inside
  const backTo = () => ({ lector: '/lector', podcasts: '/podcasts' })[new URLSearchParams(location.search).get('ir')];
  function backToReader() {
    if (!backTo()) return false;
    location.replace(backTo());
    return true;
  }

  async function start() {
    // Installed as an app, Android's «Compartir» goes through the service worker, which comes back here with what it did
    if ('serviceWorker' in navigator && window.isSecureContext) navigator.serviceWorker.register('/sw.js').catch(() => {});
    const shared = new URLSearchParams(location.search).get('compartido');
    if (shared !== null) history.replaceState(null, '', '/');

    const sessionResponse = await fetch('/api/session', { credentials: 'same-origin' });
    const cached = sessionResponse.headers.get('X-Scrinium-Cached') === '1';
    offline(cached);
    session = await sessionResponse.json();
    // The reader sends people here because the server turned them away, so a saved «you are in» is stale: trusting it would send them back, for ever, as fast as the pages load
    if (cached && backTo()) session.authenticated = false;
    if (session.authenticated && backToReader()) return;
    if (session.authenticated) await showApp(); else showLogin();
    if (shared === 'login') $('loginNote').textContent = 'La sesión había caducado y lo compartido no se guardó: entra y vuelve a compartirlo.';
    else if (shared) { $('shareMsg').textContent = shared; $('shareMsg').hidden = false; }
  }

  $('loginForm').addEventListener('submit', async e => {
    e.preventDefault();
    $('loginError').textContent = '';
    try {
      await api('/api/login', { method: 'POST', body: JSON.stringify({ password: $('password').value }) });
      $('password').value = '';
      session.authenticated = true;
      if (backToReader()) return;
      await showApp();
    } catch (err) { $('loginError').textContent = err.message; }
  });

  $('logout').addEventListener('click', async () => { await api('/api/logout', { method: 'POST', body: '{}' }).catch(() => {}); if (navigator.serviceWorker && navigator.serviceWorker.controller) navigator.serviceWorker.controller.postMessage({ type: 'clear' }); session.authenticated = false; showLogin(); });

  const READER = '@reader'; // not a name an index can have: they come from the server, and this one never goes to it

  // ---- what the search is limited to. The bases left out and «only names» are remembered on this device; the type, the date and the order last while the page is open ----
  let scope = null;      // the base and the folder (or the group) of a saved search, instead of the ticked ones
  let searchRun = 0;

  const baseBoxes = () => [...document.querySelectorAll('#bases input')];
  function showBases(indexes) {
    let off = [];
    try { off = JSON.parse(load('searchOff') || '[]'); } catch (e) { }
    const box = $('bases');
    box.replaceChildren();
    for (const [value, label] of [...indexes.map(name => [name, name]), ...(session.reader ? [[READER, 'Artículos del lector']] : [])]) {
      const row = el('label', 'check'), input = el('input');
      input.type = 'checkbox'; input.value = value; input.checked = !off.includes(value);
      row.append(input, el('span', '', label));
      box.appendChild(row);
    }
    $('namesOnly').checked = load('searchNames') === '1';
    filtersChanged(false);
  }

  const limited = () => !!($('typeFilter').value || $('daysFilter').value);
  function filtersChanged(again) {
    const boxes = baseBoxes(), off = boxes.filter(b => !b.checked).map(b => b.value);
    keep('searchOff', off.length ? JSON.stringify(off) : '');
    keep('searchNames', $('namesOnly').checked ? '1' : '');
    // The reader's articles have no file name, type or folder to look at
    const reader = boxes.find(b => b.value === READER);
    if (reader) { reader.disabled = $('namesOnly').checked || limited(); reader.parentElement.classList.toggle('off', reader.disabled); }
    const count = [off.length, $('namesOnly').checked, $('typeFilter').value, $('daysFilter').value, $('orderFilter').value].filter(Boolean).length;
    $('filtersCount').textContent = count; $('filtersCount').hidden = !count;
    $('filtersClear').hidden = !count;
    $('scopeChip').hidden = !scope;
    $('bases').classList.toggle('off', !!scope); // a saved search looks in its own place; ticking one goes back to these
    if (scope) $('scopeName').textContent = 'Solo en ' + [scope.group ? 'el grupo ' + scope.group : scope.indexes[0], scope.folder].filter(Boolean).join(' › ');
    if (again && lastQuery && $('query').value.trim()) search(50);
  }
  $('filters').addEventListener('change', e => { if (e.target.closest('#bases')) scope = null; filtersChanged(true); });
  for (const [id, on] of [['basesAll', true], ['basesNone', false]]) $(id).addEventListener('click', () => { scope = null; for (const b of baseBoxes()) b.checked = on; filtersChanged(true); });
  $('filtersClear').addEventListener('click', () => {
    scope = null;
    for (const b of baseBoxes()) b.checked = true;
    $('namesOnly').checked = false;
    $('typeFilter').value = $('daysFilter').value = $('orderFilter').value = '';
    filtersChanged(true);
  });
  $('scopeClear').addEventListener('click', () => { scope = null; filtersChanged(true); });
  const openFilters = open => { $('filters').classList.toggle('open', open); $('filtersToggle').setAttribute('aria-expanded', String(open)); };
  $('filtersToggle').addEventListener('click', () => openFilters(!$('filters').classList.contains('open')));

  // The searches saved in the desktop app: each with its words and, if it had one, its base and folder
  async function loadSavedSearches() {
    let saved = [];
    try { saved = await api('/api/saved-searches'); } catch (err) { /* without a connection, or an older server: the search goes on without them */ }
    $('savedList').replaceChildren();
    for (const item of saved) {
      const button = el('button', 'saved', item.name);
      button.type = 'button';
      button.title = item.query;
      button.addEventListener('click', () => {
        $('query').value = item.query;
        scope = item.index ? { indexes: [item.index], folder: item.folder } : item.group ? { indexes: item.indexes, group: item.group } : null;
        // It has to find what it finds in the app, whatever was ticked here
        $('namesOnly').checked = false;
        $('typeFilter').value = $('daysFilter').value = '';
        if (!scope) for (const b of baseBoxes()) b.checked = true;
        openFilters(false);
        filtersChanged(false);
        search(50);
      });
      $('savedList').appendChild(button);
    }
    $('savedSearches').hidden = !saved.length;
  }

  // The articles of the reader with those words, the newest first: each opens in the reader, on the list of what was found, where it can be made a favourite
  async function searchArticles(q) {
    const boxes = baseBoxes(), reader = boxes.find(b => b.value === READER), only = !boxes.some(b => b.checked && b !== reader), box = $('articles'), run = searchRun;
    box.hidden = true;
    if (!reader || !reader.checked || reader.disabled || scope) return 0;
    const data = await api('/api/v1/reader/entries?max=' + (only ? 100 : 5) + '&q=' + encodeURIComponent(q.slice(0, 200)));
    if (run !== searchRun) return 0;
    const list = $('articleList'), address = '/lector?buscar=' + encodeURIComponent(q.slice(0, 200));
    list.replaceChildren();
    for (const entry of data.entries) {
      const li = el('li'), a = el('a'), text = el('span', 'text');
      a.href = address + '&articulo=' + entry.id;
      text.append(el('div', 'name', (entry.favorite ? '★ ' : '') + entry.title), el('div', 'where', [entry.feed, entry.published].filter(Boolean).join(' · ')));
      if (entry.snippet) { const snippet = el('div', 'snippet'); highlight(snippet, entry.snippet); text.appendChild(snippet); }
      const kind = el('i', 'kind article', entry.video ? 'VÍD' : 'RSS');
      kind.setAttribute('aria-hidden', 'true');
      a.append(kind, text);
      li.appendChild(a);
      list.appendChild(li);
    }
    $('articlesAll').hidden = data.total <= data.entries.length;
    $('articlesAll').href = address;
    $('articlesAll').textContent = 'Ver los ' + data.total;
    box.hidden = !data.entries.length;
    return data.total;
  }

  async function search(max) {
    const q = $('query').value.trim();
    if (!q) return;
    lastQuery = q;
    const run = ++searchRun, names = $('namesOnly').checked;
    const boxes = baseBoxes().filter(b => b.value !== READER), ticked = boxes.filter(b => b.checked).map(b => b.value);
    $('summary').className = 'found';
    $('summary').textContent = 'Buscando…';
    // Apart: one of the two failing must not take the other's results away
    const found = searchArticles(q).catch(err => { if (err.message !== 'login') toast('Artículos: ' + err.message); return 0; });
    if (!scope && !ticked.length) {
      $('list').replaceChildren();
      $('docsHead').hidden = $('more').hidden = true;
      const reader = baseBoxes().find(b => b.value === READER), n = await found;
      if (run !== searchRun) return;
      $('summary').textContent = !reader || !reader.checked || reader.disabled ? 'No hay dónde buscar: marca alguna base en «Dónde buscar».'
        : n ? n + (n === 1 ? ' artículo' : ' artículos') : 'Ningún artículo del lector tiene esas palabras.';
      return;
    }
    try {
      const where = scope ? scope.indexes : ticked.length === boxes.length ? [] : ticked;
      const asked = { q, idx: where.join('\n'), max, dir: scope && scope.folder, names: names ? '1' : '', ext: $('typeFilter').value, days: $('daysFilter').value, order: $('orderFilter').value };
      const data = await api('/api/search?' + Object.entries(asked).filter(([key, value]) => value || key === 'idx').map(([key, value]) => key + '=' + encodeURIComponent(value)).join('&'));
      if (run !== searchRun) return; // the filters or the words changed meanwhile
      const list = $('list');
      list.replaceChildren();
      $('summary').className = 'found';
      $('summary').textContent = data.hits.length === 0 ? (names ? 'Ningún fichero se llama así.' : 'Sin resultados.') + ($('filtersCount').hidden && !scope ? ' Prueba con otras palabras.' : ' Prueba con otras palabras o quita filtros.') : (data.total > data.hits.length ? data.hits.length + ' de ' + data.total : data.hits.length) + (data.total === 1 ? ' resultado' : ' resultados');
      for (const hit of data.hits) {
        const li = el('li');
        li.appendChild(el('div', 'name', hit.name));
        li.appendChild(el('div', 'where', [hit.index, hit.folder, hit.modified].filter(Boolean).join(' · ')));
        if (hit.snippet) { const snippet = el('div', 'snippet'); highlight(snippet, hit.snippet); li.appendChild(snippet); }
        hit.byName = names; // its words are in the name, not in the text: nothing to mark or to go to
        li.addEventListener('click', () => openPreview(hit));
        list.appendChild(li);
      }
      $('more').hidden = !(data.total > data.hits.length && max < 200);
      const articles = await found;
      if (run !== searchRun) return;
      $('docsHead').hidden = !articles || !data.hits.length;
      if (articles) $('summary').textContent = (data.hits.length ? $('summary').textContent + ' en documentos' : 'Nada en los documentos') + ' · ' + articles + (articles === 1 ? ' artículo' : ' artículos');
      shown = max;
    } catch (err) { if (run === searchRun && err.message !== 'login') $('summary').textContent = err.message; }
  }

  $('searchForm').addEventListener('submit', e => {
    e.preventDefault();
    if (scope && $('query').value.trim() !== lastQuery) { scope = null; filtersChanged(false); } // other words are another search, not the saved one
    openFilters(false);
    search(50);
  });
  $('more').addEventListener('click', () => search(Math.min(200, shown + 50)));

  async function openPreview(hit) {
    if (window.ScriniumSpeak) ScriniumSpeak.stop(); // what was being read is of the document left
    $('readAloud').hidden = true;
    shownItem = hit;
    $('preview').hidden = false;
    $('previewName').textContent = hit.name;
    $('text').textContent = 'Cargando…';
    $('count').textContent = '';
    $('preview').classList.toggle('triaging', !!hit.inbox);
    openName = hit.inbox ? hit.name : null;
    $('partTabs').hidden = $('triage').hidden = true;
    showJobActions(hit);
    if (hit.inbox) { showTriage(); markOpen(); }
    dropPdf();
    $('fullPdf').hidden = !pdfInPane(hit);
    $('docBody').scrollTop = 0;
    const download = $('download');
    download.hidden = !session.downloads || !!hit.inbox; // /api/file serves the published indexes only
    download.href = '/api/file?id=' + encodeURIComponent(hit.id);
    // A PDF opens at once, full screen, in the pdf.js viewer in a tab of its own (fetched in pieces, so a big one starts showing at once); from a search, looking for
    // its words. Here, behind it, stays its preview with the actions (move, rename, trash…) for when the viewer is closed. It has to be opened now, in the touch
    // that chose it: after an await, a browser takes it for a pop-up. Without the viewer, or without downloads (reading it puts its bytes on the device), only the text
    if (!hit.inbox && session.downloads && session.pdfViewer && (hit.extension || '').toLowerCase() === '.pdf') {
      const words = hit.byName ? '' : searchWords();
      window.open('/pdfjs/web/viewer.html?file=' + encodeURIComponent('/api/pdf?id=' + encodeURIComponent(hit.id)) + (words ? '#search=' + encodeURIComponent(words) : ''), '_blank', 'noopener');
    }
    // In the Inbox a PDF is read in the pane, to go through it without leaving (the button of the bar opens the viewer apart)
    if (pdfInPane(hit)) {
      $('text').hidden = $('mdFrame').hidden = true;
      $('mdFrame').removeAttribute('src');
      marks = [];
      $('prev').hidden = $('next').hidden = true;
      $('fullPdf').href = viewerUrl(hit);
      showPdf(hit);
      return;
    }
    // A Markdown note of the Inbox is read with its style; a search result stays as text, where the matches are marked
    const styled = !!hit.inbox && /\.(md|markdown)$/i.test(hit.name);
    const page = $('mdFrame');
    $('text').hidden = styled;
    page.hidden = !styled;
    if (styled) {
      marks = [];
      current = -1;
      page.src = '/api/preview-page?id=' + encodeURIComponent(hit.id);
      $('prev').hidden = $('next').hidden = true;
      $('readAloud').hidden = !(window.ScriniumSpeak && ScriniumSpeak.supported);
      return;
    }
    page.removeAttribute('src');
    try {
      const data = await api('/api/preview?id=' + encodeURIComponent(hit.id) + '&t=' + encodeURIComponent(hit.inbox || hit.byName ? '' : lastQuery));
      if (shownItem !== hit) return; // another one was opened meanwhile
      const text = $('text');
      text.replaceChildren();
      let position = 0;
      marks = [];
      for (let i = 0; i < data.matches.length; i += 2) {
        const start = data.matches[i], length = data.matches[i + 1];
        if (start < position) continue;
        text.appendChild(document.createTextNode(data.text.slice(position, start)));
        const mark = el('mark', '', data.text.slice(start, start + length));
        text.appendChild(mark);
        marks.push(mark);
        position = start + length;
      }
      text.appendChild(document.createTextNode(data.text.slice(position) + (data.truncated ? '\n\n… (texto recortado)' : '')));
      current = -1;
      if (!hit.inbox && !hit.byName) step(1); // an Inbox file is read, not searched
      $('readAloud').hidden = !(window.ScriniumSpeak && ScriniumSpeak.supported) || !data.text.trim();
    } catch (err) { if (err.message !== 'login') $('text').textContent = err.message; }
    $('prev').hidden = $('next').hidden = !!(hit.inbox || hit.byName);
  }


  // ---- background jobs (/api/v1/jobs): summary, translation, OCR, transcription and capture, followed through server-sent events ----
  const AUDIO = ['.m4a', '.mp3', '.wav', '.aac', '.flac', '.ogg', '.opus', '.aiff', '.aif', '.mp4', '.mov'];
  const IMAGES = ['.png', '.jpg', '.jpeg', '.tif', '.tiff', '.bmp', '.webp', '.gif', '.heic'];
  const JOBS = {
    summarize: { label: 'Resumir', fits: ext => !AUDIO.includes(ext) && !IMAGES.includes(ext) },
    translate: { label: 'Traducir', fits: ext => ['.pdf', '.html', '.htm', '.txt', '.md', '.markdown'].includes(ext) },
    ocr: { label: 'OCR a PDF', fits: ext => ext === '.pdf' || IMAGES.includes(ext) },
    transcribe: { label: 'Transcribir', fits: ext => AUDIO.includes(ext) },
  };
  let jobSource = null;

  function extensionOf(hit) {
    const ext = (hit.extension || '').toLowerCase();
    if (ext) return ext;
    const dot = (hit.name || '').lastIndexOf('.');
    return dot >= 0 ? hit.name.slice(dot).toLowerCase() : '';
  }

  function showJobActions(hit) {
    const box = $('jobActions');
    box.replaceChildren();
    $('jobMsg').hidden = true;
    const ext = extensionOf(hit);
    for (const kind of hit.inbox ? [] : session.jobs || []) { // in the Inbox they are in «Más» (showMore)
      const job = JOBS[kind];
      if (!job || !job.fits(ext)) continue;
      const button = el('button', '', job.label);
      button.type = 'button';
      button.addEventListener('click', () => runJob({ kind, id: hit.id }, job.label + ' «' + hit.name + '»', $('jobMsg')));
      box.appendChild(button);
    }
    // «Preguntar» opens the question box of this document instead of starting a job at once
    const form = $('docAskForm');
    form.hidden = true;
    $('docAskMsg').textContent = '';
    $('docAskAnswer').hidden = true;
    $('docAskOnline').checked = false; // a cloud model is asked for each time, never by habit
    if (canAsk(ext)) {
      const button = el('button', '', 'Preguntar');
      button.type = 'button';
      button.addEventListener('click', () => {
        form.hidden = !form.hidden;
        if (!form.hidden) $('docAskQuestion').focus();
      });
      box.appendChild(button);
      $('docAskOnline').disabled = !session.askOnline;
      $('docAskOnlineLabel').textContent = session.askOnline
        ? 'Usar el modelo online (' + session.askOnline + '): el texto del documento sale de tu red'
        : 'Usar el modelo online (este servidor no tiene clave de Gemini ni de Claude)';
    }
    box.hidden = !!hit.inbox || box.childElementCount === 0;
  }
  const canAsk = ext => (session.jobs || []).includes('ask') && !AUDIO.includes(ext) && !IMAGES.includes(ext);

  $('docAskForm').addEventListener('submit', async e => {
    e.preventDefault();
    const question = $('docAskQuestion').value.trim(), hit = shownItem;
    if (!question || !hit) return;
    const answer = $('docAskAnswer');
    answer.hidden = true;
    // Text, never HTML: it comes from a model reading a document
    await runJob({ kind: 'ask', id: hit.id, question, online: $('docAskOnline').checked }, 'Preguntar', $('docAskMsg'),
      text => { if (shownItem !== hit) return; answer.hidden = false; answer.textContent = text; });
  });

  // Starts a job and follows it: progress in <target>, a «Cancelar» while it runs, and what it made when it ends (the Inbox list is read again)
  async function runJob(request, title, target, done) {
    if (jobSource) { jobSource.close(); jobSource = null; }
    target.hidden = false;
    target.textContent = title + '…';
    let job;
    try { job = await api('/api/v1/jobs', { method: 'POST', body: JSON.stringify(request) }); }
    catch (err) { if (err.message !== 'login') target.textContent = err.message; return; }
    const cancel = el('button', 'link', 'Cancelar');
    cancel.type = 'button';
    cancel.addEventListener('click', () => api('/api/v1/jobs/' + encodeURIComponent(job.id) + '/cancel', { method: 'POST', body: '{}' }).catch(() => {}));
    const paint = j => {
      target.replaceChildren();
      const percent = j.percent >= 0 ? ' ' + j.percent + ' %' : '';
      if (j.state === 'done' && done) { target.textContent = ''; done(j.result, j); }
      else if (j.state === 'done') target.textContent = title + ': hecho. Está en el Inbox como «' + j.result + '».';
      else if (j.state === 'failed') target.textContent = title + ': ' + (j.error || 'falló');
      else if (j.state === 'cancelled') target.textContent = title + ': cancelado.';
      else {
        target.appendChild(document.createTextNode(title + (j.state === 'queued' ? ': en cola' : ': ' + (j.message || 'trabajando') + percent) + ' '));
        target.appendChild(cancel);
      }
    };
    paint(job);
    const source = new EventSource('/api/v1/jobs/' + encodeURIComponent(job.id) + '/events');
    jobSource = source;
    source.addEventListener('job', e => {
      const j = JSON.parse(e.data);
      paint(j);
      if (j.state === 'done' || j.state === 'failed' || j.state === 'cancelled') {
        source.close();
        if (jobSource === source) jobSource = null;
        if (j.state === 'done' && !done && session.inbox) loadInbox();
      }
    });
    source.onerror = () => { source.close(); if (jobSource === source) jobSource = null; };
  }


  // The answer is text with [n] citations: shown as text, never as HTML (it comes from a model reading documents). Its sources come apart, to be opened:
  // a file of a published base or of the Inbox in the preview, an article in the reader
  function showAnswer(text, job) {
    const links = (job && job.links) || [];
    const box = $('askAnswer');
    box.hidden = false;
    box.textContent = links.length ? text.replace(/\n+\*\*Documentos:\*\*[\s\S]*$/, '') : text;
    const list = $('askSources');
    list.replaceChildren();
    list.hidden = !links.length;
    for (const link of links) {
      const li = el('li');
      li.value = link.number;
      if (link.kind === 'article' && link.entryId != null) {
        const a = el('a', '', link.name);
        a.href = '/lector?articulo=' + encodeURIComponent(link.entryId);
        li.append(a, el('span', 'muted', ' · artículo del lector'));
      } else if (link.id) {
        const b = el('button', 'link', link.name);
        b.type = 'button';
        b.addEventListener('click', () => openPreview({ id: link.id, name: link.name, extension: link.extension, inbox: link.inInbox }));
        li.appendChild(b);
      } else li.append(document.createTextNode(link.name), el('span', 'muted', ' · de una base sin publicar en la web'));
      list.appendChild(li);
    }
  }

  // ---- what goes into the search by meaning ----
  let setupTimer = 0;
  async function loadAskSetup() {
    clearTimeout(setupTimer);
    let data;
    try { data = await api('/api/v1/semantic'); } catch (err) { $('askSetup').hidden = true; return; }
    $('askSetup').hidden = false;
    const s = data.status;
    $('askStatus').textContent = !s.model ? 'Falta el modelo en el servidor: instálalo con «Instalar ffmpeg y Whisper para el servidor» (menú Inicio del equipo del servidor). Mientras, se busca solo por palabras.'
      : s.running ? 'Preparando: «' + s.working + '» (quedan ' + s.pending + '). Ya hay ' + s.sources + ' documentos y artículos.'
      : s.problem ? s.problem
      : s.sources ? s.sources + ' documentos y artículos preparados (' + s.chunks + ' fragmentos).' : 'Todavía no hay nada preparado: marca qué entra y guarda.';
    const box = $('askBases');
    if (!box.dataset.filled || !$('askSetup').open) {
      box.replaceChildren();
      for (const base of data.available) {
        const label = el('label', 'check');
        const check = el('input'); check.type = 'checkbox'; check.value = base.name; check.checked = s.bases.includes(base.name); check.disabled = !base.indexed || base.tooBig && !check.checked;
        const time = !base.hours || check.checked ? '' : base.hours < 0.8 ? ', unos ' + Math.max(1, Math.round(base.hours * 60)) + ' min' : base.hours < 48 ? ', unas ' + Math.round(base.hours) + ' h' : ', unos ' + Math.round(base.hours / 24) + ' días';
        label.append(check, document.createTextNode(' ' + base.name + (!base.indexed ? ' (sin índice)' : base.tooBig ? ' (demasiado grande)' : ' (' + base.documents + (base.documents === 1 ? ' documento' : ' documentos') + time + ')')));
        box.appendChild(label);
      }
      box.dataset.filled = '1';
      $('askInbox').checked = s.inbox;
      $('askReader').value = s.reader;
      $('askReader').disabled = !data.reader;
    }
    if (s.running) setupTimer = setTimeout(loadAskSetup, 5000);
  }
  $('askSave').addEventListener('click', async () => {
    const bases = [...document.querySelectorAll('#askBases input:checked')].map(c => c.value);
    try {
      await api('/api/v1/semantic/settings', { method: 'POST', body: JSON.stringify({ bases, inbox: $('askInbox').checked, reader: $('askReader').value }) });
      $('askSetupMsg').textContent = 'Guardado. El servidor empieza a prepararlo; puede tardar, según lo que hayas marcado.';
      setTimeout(loadAskSetup, 1500);
    } catch (err) { if (err.message !== 'login') $('askSetupMsg').textContent = err.message; }
  });

  $('askForm').addEventListener('submit', async e => {
    e.preventDefault();
    const question = $('askQuestion').value.trim();
    if (!question) return;
    $('askAnswer').hidden = true;
    $('askSources').hidden = true;
    await runJob({ kind: 'ask', question }, 'Preguntar', $('askMsg'), showAnswer);
  });

  $('captureForm').addEventListener('submit', async e => {
    e.preventDefault();
    const url = $('captureUrl').value.trim();
    if (!url) return;
    await runJob({ kind: 'capture', url }, 'Capturar', $('captureMsg'));
  });

  // The plain words of the query for pdf.js's search: no operators (OR, -word, field:, quotes, wildcards)
  function searchWords() {
    return lastQuery.split(/\s+/)
      .filter(w => w && !/^(OR|AND|NOT)$/.test(w) && !w.startsWith('-') && !w.includes(':'))
      .map(w => w.replace(/^\+/, '').replace(/["*?~^()]/g, ''))
      .filter(w => w.length > 1)
      .join(' ');
  }

  function step(delta) {
    if (marks.length === 0) { $('count').textContent = 'sin coincidencias'; return; }
    if (marks[current]) marks[current].classList.remove('current');
    current = (current + delta + marks.length) % marks.length;
    marks[current].classList.add('current');
    marks[current].scrollIntoView({ block: 'center' });
    $('count').textContent = (current + 1) + ' de ' + marks.length;
  }

  // Files go to the Inbox as the raw body of the request (the name in the address), one request each
  $('uploadForm').addEventListener('submit', async e => {
    e.preventDefault();
    const files = Array.from($('uploadFiles').files), msg = $('uploadMsg');
    msg.textContent = '';
    let done = 0;
    for (const file of files) {
      msg.textContent = 'Subiendo ' + file.name + ' (' + (done + 1) + ' de ' + files.length + ')…';
      try {
        const res = await fetch('/api/upload?name=' + encodeURIComponent(file.name), {
          method: 'POST', credentials: 'same-origin', body: file,
          headers: { 'X-Anaquel': '1', 'Content-Type': file.type || 'application/octet-stream' }
        });
        const data = await res.json().catch(() => ({}));
        if (res.status === 401) { showLogin(); return; }
        if (!res.ok) throw new Error(data.error || ('Error ' + res.status));
        done++;
      } catch (err) { msg.textContent = 'No se pudo subir «' + file.name + '»: ' + err.message; return; }
    }
    msg.textContent = done + (done === 1 ? ' fichero subido al Inbox.' : ' ficheros subidos al Inbox.');
    $('uploadFiles').value = '';
  });

  // The note being written stays in this browser until it is saved: a dropped connection (VPN, Wi-Fi) must not lose what was dictated
  const load = key => { try { return localStorage.getItem('anaquel.' + key); } catch (e) { return null; } };
  const keep = (key, value) => { try { if (value) localStorage.setItem('anaquel.' + key, value); else localStorage.removeItem('anaquel.' + key); } catch (e) { } };

  $('noteTitle').addEventListener('input', () => keep('noteTitle', $('noteTitle').value));
  $('noteText').addEventListener('input', () => keep('noteText', $('noteText').value));
  $('noteText').addEventListener('keydown', e => { if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); $('noteForm').requestSubmit(); } });

  function clearNote() {
    $('noteTitle').value = ''; $('noteText').value = '';
    keep('noteTitle', ''); keep('noteText', '');
  }

  $('noteClear').addEventListener('click', () => {
    if ($('noteText').value.trim() && !confirm('¿Borrar la nota sin guardarla?')) return;
    clearNote();
    $('noteMsg').textContent = '';
    $('noteText').focus();
  });

  $('noteForm').addEventListener('submit', async e => {
    e.preventDefault();
    const title = $('noteTitle').value.trim(), body = $('noteText').value.trim(), msg = $('noteMsg');
    if (!body) return;
    msg.textContent = 'Guardando…';
    try {
      // A title becomes the note's heading, so it also names the file
      const data = await api('/api/note', { method: 'POST', body: JSON.stringify({ text: (title ? '# ' + title + '\n\n' : '') + body }) });
      clearNote();
      msg.textContent = data.message || 'Nota guardada en el Inbox.';
    } catch (err) {
      if (err.message === 'login') return;
      msg.textContent = 'No se pudo guardar (la nota sigue aquí): ' + (err instanceof TypeError ? 'no hay conexión con Anaquel; prueba otra vez cuando vuelva la red o la VPN.' : err.message);
    }
  });

  // ---- handwritten note: a pen (or a finger) on white paper, saved as a PNG in the Inbox (a rule can then make a searchable PDF of it) ----

  const canvas = $('inkCanvas'), ctx = canvas.getContext('2d');
  const ink = { strokes: [], current: null, color: '#1d1d1f', penSeen: false, saved: true };

  // The canvas is drawn at the screen's real pixels; the strokes are kept in CSS pixels, so a resize (turning the tablet) only redraws them
  function sizeInk() {
    const ratio = window.devicePixelRatio || 1, width = canvas.clientWidth, height = canvas.clientHeight;
    if (!width || !height) return; // closed box
    canvas.width = Math.round(width * ratio);
    canvas.height = Math.round(height * ratio);
    ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
    redrawInk();
  }

  function segment(a, b, color) {
    ctx.strokeStyle = color;
    ctx.lineWidth = (a.w + b.w) / 2;
    ctx.lineCap = 'round';
    ctx.beginPath(); ctx.moveTo(a.x, a.y); ctx.lineTo(b.x, b.y); ctx.stroke();
  }

  function dot(p, color) { ctx.fillStyle = color; ctx.beginPath(); ctx.arc(p.x, p.y, p.w / 2, 0, Math.PI * 2); ctx.fill(); }

  function redrawInk() {
    ctx.fillStyle = '#fff';
    ctx.fillRect(0, 0, canvas.clientWidth, canvas.clientHeight);
    for (const stroke of ink.strokes) {
      if (stroke.points.length === 1) dot(stroke.points[0], stroke.color);
      for (let i = 1; i < stroke.points.length; i++) segment(stroke.points[i - 1], stroke.points[i], stroke.color);
    }
  }

  function inkButtons() {
    const empty = ink.strokes.length === 0;
    $('inkUndo').disabled = $('inkClear').disabled = $('inkSave').disabled = empty;
  }

  function addPoint(e) {
    const r = canvas.getBoundingClientRect();
    const pressure = e.pointerType === 'pen' && e.pressure > 0 ? e.pressure : 0.5; // a finger or a mouse writes at middle width
    const point = { x: e.clientX - r.left, y: e.clientY - r.top, w: 1.2 + pressure * 3.2 };
    const points = ink.current.points;
    if (points.length) segment(points[points.length - 1], point, ink.current.color); else dot(point, ink.current.color);
    points.push(point);
  }

  canvas.addEventListener('pointerdown', e => {
    if (e.pointerType === 'pen') ink.penSeen = true;
    else if (e.pointerType === 'touch' && ink.penSeen) return; // the hand resting on the glass while writing with the pen
    if (ink.current) return;
    e.preventDefault();
    try { canvas.setPointerCapture(e.pointerId); } catch (err) { } // without it the stroke still draws inside the canvas
    ink.current = { id: e.pointerId, color: ink.color, points: [] };
    ink.strokes.push(ink.current);
    ink.saved = false;
    addPoint(e);
  });
  canvas.addEventListener('pointermove', e => {
    if (!ink.current || e.pointerId !== ink.current.id) return;
    const samples = e.getCoalescedEvents ? e.getCoalescedEvents() : [];
    for (const each of (samples.length ? samples : [e])) addPoint(each); // every sample of a fast pen, not one per frame (the list can come empty)
  });
  const endStroke = e => { if (ink.current && e.pointerId === ink.current.id) { ink.current = null; inkButtons(); } };
  canvas.addEventListener('pointerup', endStroke);
  canvas.addEventListener('pointercancel', endStroke);

  for (const swatch of document.querySelectorAll('.swatch'))
    swatch.addEventListener('click', () => {
      ink.color = swatch.dataset.color;
      for (const other of document.querySelectorAll('.swatch')) other.classList.toggle('on', other === swatch);
    });

  $('inkUndo').addEventListener('click', () => { ink.strokes.pop(); redrawInk(); inkButtons(); });
  $('inkClear').addEventListener('click', () => {
    if (!ink.saved && !confirm('¿Borrar la nota a mano sin guardarla?')) return;
    ink.strokes = []; ink.saved = true; redrawInk(); inkButtons(); $('inkMsg').textContent = '';
  });
  window.addEventListener('resize', () => { if (!$('inkBox').hidden) sizeInk(); });
  window.addEventListener('beforeunload', e => { if (!ink.saved && ink.strokes.length) { e.preventDefault(); e.returnValue = ''; } });

  const stamp = () => { const d = new Date(), two = n => String(n).padStart(2, '0'); return d.getFullYear() + '-' + two(d.getMonth() + 1) + '-' + two(d.getDate()) + ' ' + two(d.getHours()) + '.' + two(d.getMinutes()); };

  $('inkSave').addEventListener('click', () => {
    const msg = $('inkMsg');
    msg.textContent = 'Guardando…';
    canvas.toBlob(async blob => {
      const name = 'Nota a mano ' + stamp() + '.png';
      try {
        const res = await fetch('/api/upload?name=' + encodeURIComponent(name), { method: 'POST', credentials: 'same-origin', body: blob, headers: { 'X-Anaquel': '1', 'Content-Type': 'image/png' } });
        const data = await res.json().catch(() => ({}));
        if (res.status === 401) { showLogin(); return; }
        if (!res.ok) throw new Error(data.error || ('Error ' + res.status));
        ink.strokes = []; ink.saved = true; redrawInk(); inkButtons();
        msg.textContent = 'Guardada en el Inbox: ' + (data.name || name);
      } catch (err) { msg.textContent = 'No se pudo guardar (la nota sigue aquí): ' + (err instanceof TypeError ? 'no hay conexión con Anaquel.' : err.message); }
    }, 'image/png');
  });

  // ---- voice note: the microphone, recorded in the browser's own format (m4a on the iPhone, webm elsewhere), sent to the Inbox ----
  // A rule «Transcribir» on those extensions turns it into text by itself. The browser only lets a secure page (HTTPS or this computer) use the microphone.

  const voice = { recorder: null, chunks: [], blob: null, type: '', started: 0, elapsed: 0, timer: 0 };

  function voiceExtension(type) {
    type = (type || '').toLowerCase();
    return type.includes('mp4') || type.includes('aac') ? '.m4a' : type.includes('ogg') ? '.ogg' : type.includes('webm') ? '.webm' : type.includes('wav') ? '.wav' : '.m4a';
  }

  function voiceReset() {
    if (voice.blob) URL.revokeObjectURL($('voicePlayer').src);
    voice.blob = null; voice.chunks = [];
    $('voicePlayer').hidden = true; $('voicePlayer').removeAttribute('src');
    $('voiceDone').hidden = true;
    $('voiceRecord').disabled = false;
    $('voiceTime').textContent = '0:00';
  }

  // What has been recorded, without the pauses
  const voiceElapsed = () => voice.elapsed + (voice.started ? Date.now() - voice.started : 0);
  function voiceTick() { const s = Math.floor(voiceElapsed() / 1000); $('voiceTime').textContent = Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0'); }

  // The note goes on in the same file after a pause; «Parar» also works while paused
  function voicePaused(paused) {
    if (paused) { voice.elapsed = voiceElapsed(); voice.started = 0; } else voice.started = Date.now();
    $('voicePause').textContent = paused ? 'Reanudar' : 'Pausar';
    $('voiceRecord').classList.toggle('recording', !paused);
    $('voiceMsg').textContent = paused ? 'En pausa.' : '';
    voiceTick();
  }
  $('voicePause').addEventListener('click', () => {
    const recorder = voice.recorder;
    if (!recorder) return;
    if (recorder.state === 'recording') { recorder.pause(); voicePaused(true); }
    else if (recorder.state === 'paused') { recorder.resume(); voicePaused(false); }
  });

  $('voiceRecord').addEventListener('click', async () => {
    const msg = $('voiceMsg');
    if (voice.recorder) { voice.recorder.stop(); return; }
    voiceReset();
    msg.textContent = '';
    let stream;
    try { stream = await navigator.mediaDevices.getUserMedia({ audio: true }); }
    catch (err) { msg.textContent = 'No se pudo usar el micrófono: ' + (err.name === 'NotAllowedError' ? 'el navegador no tiene permiso (dáselo en los ajustes del navegador o del sitio).' : err.message); return; }
    const preferred = ['audio/mp4', 'audio/webm;codecs=opus', 'audio/webm', 'audio/ogg;codecs=opus'].find(t => MediaRecorder.isTypeSupported && MediaRecorder.isTypeSupported(t));
    const recorder = preferred ? new MediaRecorder(stream, { mimeType: preferred }) : new MediaRecorder(stream);
    voice.recorder = recorder; voice.chunks = []; voice.type = recorder.mimeType || preferred || '';
    recorder.addEventListener('dataavailable', e => { if (e.data && e.data.size) voice.chunks.push(e.data); });
    recorder.addEventListener('stop', () => {
      stream.getTracks().forEach(t => t.stop()); // the phone's «recording» indicator goes off
      clearInterval(voice.timer);
      voice.recorder = null;
      $('voicePause').hidden = true; msg.textContent = '';
      $('voiceRecord').textContent = '● Grabar'; $('voiceRecord').classList.remove('recording');
      voice.blob = new Blob(voice.chunks, { type: voice.type || 'audio/mp4' });
      if (!voice.blob.size) { msg.textContent = 'No se grabó nada.'; return; }
      $('voicePlayer').src = URL.createObjectURL(voice.blob);
      $('voicePlayer').hidden = false;
      $('voiceDone').hidden = false;
    });
    recorder.start(1000); // a piece every second: a long note is not held in one block
    voice.elapsed = 0;
    voicePaused(false);
    voice.timer = setInterval(voiceTick, 500);
    $('voiceRecord').textContent = '■ Parar';
    $('voicePause').hidden = !recorder.pause;
  });

  $('voiceDiscard').addEventListener('click', () => { voiceReset(); $('voiceMsg').textContent = 'Descartada.'; });

  $('voiceSave').addEventListener('click', async () => {
    if (!voice.blob) return;
    const msg = $('voiceMsg'), name = 'Nota de voz ' + stamp() + voiceExtension(voice.type);
    msg.textContent = 'Guardando…';
    $('voiceSave').disabled = true;
    try {
      const res = await fetch('/api/upload?name=' + encodeURIComponent(name), { method: 'POST', credentials: 'same-origin', body: voice.blob, headers: { 'X-Anaquel': '1', 'Content-Type': (voice.type || 'audio/mp4').split(';')[0] } });
      const data = await res.json().catch(() => ({}));
      if (res.status === 401) { showLogin(); return; }
      if (!res.ok) throw new Error(data.error || ('Error ' + res.status));
      voiceReset();
      msg.textContent = 'Guardada en el Inbox: ' + (data.name || name);
    } catch (err) { msg.textContent = 'No se pudo guardar (la grabación sigue aquí): ' + (err instanceof TypeError ? 'no hay conexión con Anaquel.' : err.message); }
    finally { $('voiceSave').disabled = false; }
  });

  window.addEventListener('beforeunload', e => { if (voice.blob || voice.recorder) { e.preventDefault(); e.returnValue = ''; } });

  // ---- filing the Inbox: read a file, then move it into a base, rename it or send it to the Recycle Bin ----

  const size = n => n < 1024 ? n + ' B' : n < 1048576 ? Math.round(n / 1024) + ' KB' : (n / 1048576).toFixed(1).replace('.', ',') + ' MB';

  // A square with the extension, coloured by kind as the apps do (app.css, .kind)
  const KINDS = { pdf: 'pdf', md: 'md', markdown: 'md', txt: 'plain', log: 'plain', rtf: 'plain', csv: 'sheet', png: 'image', jpg: 'image', jpeg: 'image', gif: 'image', webp: 'image',
    heic: 'image', heif: 'image', tif: 'image', tiff: 'image', bmp: 'image', svg: 'image', m4a: 'audio', mp3: 'audio', wav: 'audio', ogg: 'audio', opus: 'audio', aac: 'audio',
    doc: 'word', docx: 'word', odt: 'word', xls: 'sheet', xlsx: 'sheet', ods: 'sheet', ppt: 'slides', pptx: 'slides', odp: 'slides', html: 'web', htm: 'web', epub: 'book', mobi: 'book' };
  function kindOf(name) {
    const dot = name.lastIndexOf('.');
    const ext = dot > 0 ? name.slice(dot + 1).toLowerCase() : '';
    const box = el('i', 'kind' + (KINDS[ext] ? ' ' + KINDS[ext] : ''), (ext || '·').slice(0, 4).toUpperCase());
    box.setAttribute('aria-hidden', 'true');
    return box;
  }

  // ---- the Inbox, to be emptied: each row (a document, with its summary when it has one) is read, filed or thrown away, and the next one comes up ----
  let selecting = false, selected = new Set(), inboxItems = [], openName = null, rowTargets = null, lastAct = 0;
  const gone = new Set();   // names on their way out (waiting for «Deshacer», or being sent): not shown, even if the server still lists them
  const SUMMARY = / - resumen( \(\d+\))?\.md$/i;
  const isSummary = name => SUMMARY.test(name);
  const stemOf = name => { const dot = name.lastIndexOf('.'); return dot > 0 ? name.slice(0, dot) : name; };
  const kindName = item => ({ '.pdf': 'PDF', '.md': 'Nota', '.html': 'Artículo', '.htm': 'Artículo' })[extensionOf(item)] || extensionOf(item).slice(1).toUpperCase() || 'Fichero';

  // «X - resumen.md» goes with X (the PDF first, if several files are called X). The reader's summaries carry no date and its PDFs do, so that is tried too
  function inboxRows() {
    const items = inboxItems.filter(i => !gone.has(i.name));
    const mains = items.filter(i => !isSummary(i.name));
    const find = base => {
      const same = mains.filter(m => stemOf(m.name).toLowerCase() === base);
      const dated = same.length ? same : mains.filter(m => stemOf(m.name).toLowerCase().replace(/^\d{4}-\d{2}-\d{2} - /, '') === base);
      return dated.find(m => extensionOf(m) === '.pdf') || dated[0];
    };
    const summaryOf = new Map(), paired = new Set();
    for (const s of items.filter(i => isSummary(i.name))) {
      const main = find(s.name.replace(SUMMARY, '').toLowerCase());
      if (main && !summaryOf.has(main.name)) { summaryOf.set(main.name, s); paired.add(s.name); }
    }
    return items.filter(i => !paired.has(i.name)).map(main => {
      const summary = summaryOf.get(main.name);
      return { key: main.name, main, summary, parts: summary ? [summary, main] : [main] };
    });
  }
  const rowOf = name => inboxRows().find(r => r.parts.some(p => p.name === name));
  const atInbox = () => !$('view-inbox').hidden;

  async function loadInbox() {
    try {
      const data = await api('/api/inbox');
      inboxItems = data.items;
      for (const name of [...gone]) if (!waiting(name) && !data.items.some(i => i.name === name)) gone.delete(name);
      renderInbox();
    } catch (err) { if (err.message !== 'login') $('inboxMsg').textContent = err.message; }
  }

  function renderInbox() {
    const list = $('inboxList'), rows = inboxRows();
    selected = new Set([...selected].filter(key => rows.some(r => r.key === key)));
    if (!rows.length) selecting = false;
    badge('inboxCount', rows.length);
    $('inboxTotal').textContent = rows.length ? rows.length + ' por despachar' : '';
    $('selectToggle').hidden = !rows.length;
    list.replaceChildren();
    if (!rows.length) list.appendChild(el('li', 'empty', 'Inbox a cero.'));
    for (const row of rows) list.appendChild(renderRow(row));
    renderSelection();
    markOpen();
    if (!$('preview').hidden && shownItem && shownItem.inbox) showTriage();
  }

  function markOpen() {
    const row = !$('preview').hidden && openName ? rowOf(openName) : null;
    for (const li of $('inboxList').querySelectorAll('li[data-key]')) li.classList.toggle('current', !!row && li.dataset.key === row.key);
  }

  function renderRow(row) {
    const li = el('li', 'swipe');
    li.dataset.key = row.key;
    const under = el('span', 'under');
    under.setAttribute('aria-hidden', 'true');
    const face = el('div', 'face'), open = el('button', 'rowOpen');
    open.type = 'button';
    const tick = el('i', 'tick');
    tick.setAttribute('aria-hidden', 'true');
    const text = el('span', 'text');
    text.append(el('span', 'name', row.main.name), el('span', 'where', (row.summary ? kindName(row.main) + ' + resumen · ' : '') + size(row.main.size) + ' · ' + row.main.modified));
    open.append(tick, kindOf(row.main.name), text);
    const menu = el('button', 'rowMenu', '⋯');
    menu.type = 'button';
    menu.setAttribute('aria-label', 'Acciones de «' + row.main.name + '»');
    menu.addEventListener('click', () => showMore(row));
    face.append(open, menu);
    li.append(under, face);

    let held = false, moved = false, x0 = 0, y0 = 0, dx = 0;
    open.addEventListener('click', e => {
      if (moved) { moved = false; e.preventDefault(); return; }
      if (selecting) { if (selected.has(row.key)) selected.delete(row.key); else selected.add(row.key); renderSelection(); }
      else openRow(row);
    });
    // Swiping with a finger: to the right it is filed, to the left it goes to the trash. Not from the very edge, which is the system's «back»
    const place = (x, ease) => { face.style.transition = ease ? 'transform .18s' : 'none'; face.style.transform = x ? 'translateX(' + x + 'px)' : ''; };
    open.addEventListener('pointerdown', e => { moved = false; held = e.pointerType !== 'mouse' && !selecting && e.clientX > 24; x0 = e.clientX; y0 = e.clientY; dx = 0; });
    open.addEventListener('pointermove', e => {
      if (!held) return;
      const d = e.clientX - x0;
      if (!moved) {
        if (Math.abs(d) < 12 || Math.abs(e.clientY - y0) > Math.abs(d)) return;
        moved = true;
        try { open.setPointerCapture(e.pointerId); } catch (err) { /* it has ended */ }
      }
      dx = Math.max(-190, Math.min(190, d));
      under.className = 'under ' + (dx > 0 ? 'right' : 'left') + (Math.abs(dx) > 96 ? ' armed' : '');
      under.textContent = dx > 0 ? (session.archive ? 'Archivar' : 'Mover') : 'Papelera';
      place(dx, false);
    });
    const end = cancelled => {
      if (!held) return;
      held = false;
      const d = cancelled ? 0 : dx;
      place(0, true);
      setTimeout(() => { moved = false; under.className = 'under'; }, 200); // the click of this same touch comes first
      if (d > 96) archive(row.parts); else if (d < -96) trash(row);
    };
    open.addEventListener('pointerup', () => end(false));
    open.addEventListener('pointercancel', () => end(true));
    return li;
  }

  async function openRow(row, part) {
    if (!(await leaveDoc())) return;
    openPreview(Object.assign({ inbox: true }, part || row.parts[0]));
  }

  // ---- going out: what is done waits a few seconds in this page, so «Deshacer» only has to forget it. Nothing comes back into the Inbox of the server, where the
  // rules of the apps would take it for something that has just arrived. Leaving the page, or doing something else, sends it at once ----
  let pending = null;
  const waiting = name => !!pending && pending.ops.some(o => o.name === name);

  function toast(text, undo) {
    clearTimeout(toast.timer);
    $('toast').hidden = !text;
    $('toastText').textContent = text || '';
    $('toastUndo').hidden = !undo;
    if (text && !undo) toast.timer = setTimeout(() => toast(''), 6000);
  }

  async function flushPending(leaving) {
    const batch = pending;
    if (!batch) return;
    pending = null;
    clearTimeout(batch.timer);
    toast('');
    const failed = [];
    const send = async o => {
      try { await api(o.path, { method: 'POST', body: JSON.stringify(o.body), keepalive: !!leaving }); }
      catch (err) { gone.delete(o.name); if (err.message !== 'login') failed.push(err.message); }
    };
    if (leaving) await Promise.all(batch.ops.map(send)); // all must be on their way before the page stops
    else for (const o of batch.ops) await send(o);
    if (failed.length) toast('No se pudo: ' + failed[0]);
    await loadInbox();
  }

  async function fileAway(items, path, text, extra) {
    if (!items.length || Date.now() - lastAct < 450) return; // a second tap must not fall on the document that has just come up
    lastAct = Date.now();
    const names = items.map(i => i.name), opened = !$('preview').hidden && names.includes(openName);
    if (opened && !(await leaveDoc())) return;
    const before = inboxRows(), at = before.findIndex(r => r.parts.some(p => p.name === openName)), was = openName;
    flushPending();
    for (const name of names) gone.add(name);
    pending = { ops: items.map(i => ({ name: i.name, path, body: Object.assign({ id: i.id }, extra) })), was: opened ? was : null };
    pending.timer = setTimeout(() => flushPending(), 7000);
    selecting = false;
    selected.clear();
    toast(text, true);
    if (opened) {
      const rows = inboxRows(), rest = at >= 0 ? before[at].parts.find(p => !gone.has(p.name)) : null;
      const next = atInbox() ? (rest ? rowOf(rest.name) : rows[Math.min(Math.max(at, 0), rows.length - 1)]) : null;
      if (next) openPreview(Object.assign({ inbox: true }, rest || next.parts[0])); else { $('preview').hidden = true; openName = null; }
    }
    renderInbox();
  }

  $('toastUndo').addEventListener('click', () => {
    const batch = pending;
    if (!batch) return;
    pending = null;
    clearTimeout(batch.timer);
    for (const o of batch.ops) gone.delete(o.name);
    toast('');
    renderInbox();
    const row = batch.was && atInbox() && rowOf(batch.was);
    if (row) openRow(row, row.parts.find(p => p.name === batch.was));
  });
  window.addEventListener('pagehide', () => flushPending(true));
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) { flushPending(true); return; }
    if (session.inbox && !$('app').hidden) loadInbox(); // what arrived meanwhile (summaries, PDFs of the reader)
    if (fullOpened && shownItem && !$('preview').hidden) { fullOpened = false; showPdf(shownItem); } // annotated in the viewer apart
  });

  const several = (items, one, many) => items.length === 1 ? one : many.replace('#', items.length);
  const archive = items => session.archive ? fileAway(items, '/api/inbox/archive', several(items, 'Archivado.', 'Archivados #.')) : showMove(items);
  const throwAway = items => fileAway(items, '/api/inbox/trash', several(items, 'En la Papelera.', '# en la Papelera.'));

  // A document and its summary are filed together, but thrown away apart as often as not: that is asked
  function trash(row) {
    if (!row.summary) { throwAway(row.parts); return; }
    showRows('A la Papelera', row.main.name, [
      ['Los dos', '', () => throwAway(row.parts), 'danger'],
      ['Solo el ' + kindName(row.main), 'El resumen se queda en el Inbox', () => throwAway([row.main])],
      ['Solo el resumen', 'El ' + kindName(row.main) + ' se queda en el Inbox', () => throwAway([row.summary])],
    ]);
  }

  function showRows(title, subtitle, rows) {
    $('moreTitle').textContent = title;
    $('moreName').textContent = subtitle;
    const list = $('moreList');
    list.replaceChildren();
    for (const [label, hint, run, className] of rows) {
      const b = el('button', 'moreRow ' + (className || ''));
      b.type = 'button';
      b.appendChild(el('span', 'name', label));
      if (hint) b.appendChild(el('span', 'where', hint));
      b.addEventListener('click', () => { $('moreDialog').close(); run(); });
      list.appendChild(b);
    }
    if (!$('moreDialog').open) $('moreDialog').showModal();
  }

  function showMore(row) {
    const shown = !$('preview').hidden && row.parts.some(p => p.name === openName);
    const item = shown ? row.parts.find(p => p.name === openName) : row.main;
    const rows = [], apart = row.summary ? [row.main, row.summary] : [], called = part => part === row.summary ? 'resumen' : kindName(part);
    if (session.archive) rows.push([row.summary ? 'Archivar los dos' : 'Archivar', 'Por fecha', () => archive(row.parts)]);
    if (session.archive) for (const part of apart) rows.push(['Archivar solo el ' + called(part), '', () => archive([part])]);
    rows.push([row.summary ? 'Mover los dos…' : 'Mover…', 'A una carpeta de las bases', () => showMove(row.parts)]);
    for (const part of apart) rows.push(['Mover solo el ' + called(part) + '…', '', () => showMove([part])]);
    rows.push(['Cambiar nombre…', row.summary ? 'También al resumen' : '', () => showRename(row)]);
    const ext = extensionOf(item);
    for (const kind of session.jobs || []) {
      const job = JOBS[kind];
      if (!job || !job.fits(ext)) continue;
      rows.push([job.label, '', () => runJob({ kind, id: item.id }, job.label + ' «' + item.name + '»', shown ? $('jobMsg') : $('inboxMsg'))]);
    }
    if (canAsk(ext)) rows.push(['Preguntar', 'A este documento', async () => { if (!shown) await openRow(row, item); $('docAskForm').hidden = false; $('docAskQuestion').focus(); }]);
    rows.push(['A la Papelera', '', () => trash(row), 'danger']);
    showRows('Acciones', row.main.name, rows);
  }
  $('moreClose').addEventListener('click', () => $('moreDialog').close());
  for (const id of ['moreDialog', 'moveDialog']) $(id).addEventListener('click', e => { // a tap outside
    const r = $(id).getBoundingClientRect();
    if (e.target === $(id) && (e.clientY < r.top || e.clientY > r.bottom || e.clientX < r.left || e.clientX > r.right)) $(id).close();
  });

  // ---- under the document: where it usually goes, and what to do with it ----
  let suggestedFor = null;
  function showTriage() {
    const row = rowOf(shownItem.name), box = $('partTabs');
    $('triage').hidden = !row;
    box.hidden = !row || !row.summary;
    if (!row) return;
    const rows = inboxRows();
    $('count').textContent = atInbox() ? (rows.findIndex(r => r.key === row.key) + 1) + ' de ' + rows.length : '';
    $('archiveButton').textContent = session.archive ? 'Archivar' : 'Mover…';
    $('moveButton').hidden = !session.archive;
    box.replaceChildren();
    if (row.summary) for (const part of row.parts) {
      const b = el('button', '', part === row.summary ? 'Resumen' : kindName(part));
      b.type = 'button';
      b.setAttribute('aria-pressed', String(part.name === openName));
      b.addEventListener('click', () => { if (part.name !== openName) openRow(row, part); });
      box.appendChild(b);
    }
    if (suggestedFor === row.key) return;
    suggestedFor = row.key;
    const chips = $('suggested');
    chips.replaceChildren();
    api('/api/inbox/suggest?id=' + encodeURIComponent(row.main.id)).then(folders => {
      if (suggestedFor !== row.key) return;
      chips.replaceChildren();
      for (const folder of folders.slice(0, 4)) {
        const b = el('button', 'chip', folder.name);
        b.type = 'button';
        b.title = folder.where;
        b.addEventListener('click', () => { const now = openRowNow(); if (now) moveItems(now.parts, folder); });
        chips.appendChild(b);
      }
    }).catch(() => {});
  }
  const openRowNow = () => openName && rowOf(openName);
  $('archiveButton').addEventListener('click', () => { const row = openRowNow(); if (row) archive(row.parts); });
  $('moveButton').addEventListener('click', () => { const row = openRowNow(); if (row) showMove(row.parts); });
  $('moreButton').addEventListener('click', () => { const row = openRowNow(); if (row) showMore(row); });
  $('trashButton').addEventListener('click', () => { const row = openRowNow(); if (row) trash(row); });

  // ---- several at once ----
  function renderSelection() {
    $('inboxList').classList.toggle('selecting', selecting);
    $('selectToggle').textContent = selecting ? 'Cancelar' : 'Seleccionar';
    $('selectBar').hidden = !selecting;
    const n = selected.size, rows = inboxRows();
    $('selectCount').textContent = n === 1 ? '1 seleccionado' : n + ' seleccionados';
    $('selectAll').textContent = n && n === rows.length ? 'Ninguno' : 'Todos';
    $('selectArchive').hidden = !session.archive;
    $('selectArchive').disabled = $('selectMove').disabled = $('selectTrash').disabled = n === 0;
    for (const li of $('inboxList').querySelectorAll('li[data-key]')) {
      const on = selected.has(li.dataset.key), open = li.querySelector('.rowOpen');
      li.classList.toggle('picked', on);
      if (selecting) open.setAttribute('aria-pressed', String(on)); else open.removeAttribute('aria-pressed');
    }
  }
  const picked = () => inboxRows().filter(r => selected.has(r.key)).flatMap(r => r.parts);
  $('selectToggle').addEventListener('click', () => { selecting = !selecting; selected.clear(); renderSelection(); });
  $('selectAll').addEventListener('click', () => { const rows = inboxRows(); selected = selected.size === rows.length ? new Set() : new Set(rows.map(r => r.key)); renderSelection(); });
  $('selectArchive').addEventListener('click', () => archive(picked()));
  $('selectMove').addEventListener('click', () => showMove(picked()));
  $('selectTrash').addEventListener('click', () => throwAway(picked()));

  // Moving: the suggestions first (similar documents, favourites, recent folders); typing searches every folder of the bases by name
  let folderTimer = 0;
  function showFolders(folders, empty) {
    const list = $('folderList');
    list.replaceChildren();
    $('folderMsg').textContent = folders.length === 0 ? empty : '';
    for (const folder of folders) {
      const li = el('li');
      const button = el('button', 'folder');
      button.type = 'button';
      const top = el('span', 'name', folder.name);
      if (folder.kind) top.appendChild(el('span', 'tag tag-' + folder.kind, folder.kind === 'parecido' ? 'sugerida' : folder.kind));
      button.appendChild(top);
      button.appendChild(el('span', 'where', folder.where));
      if (folder.reason) button.appendChild(el('span', 'reason', folder.reason));
      button.addEventListener('click', () => { $('moveDialog').close(); moveItems(rowTargets, folder); });
      li.appendChild(button);
      list.appendChild(li);
    }
  }
  const moveItems = (items, folder) => fileAway(items, '/api/inbox/move', several(items, 'Movido a ', '# movidos a ') + folder.name + '.', { dest: folder.id });

  async function suggest() {
    const targets = rowTargets;
    $('folderMsg').textContent = 'Buscando dónde suele ir algo así…';
    try {
      const folders = await api('/api/inbox/suggest?id=' + encodeURIComponent(targets[targets.length - 1].id)); // the document rather than its summary
      if (rowTargets === targets && !$('folderQuery').value.trim()) showFolders(folders, 'Sin sugerencias: busca la carpeta por su nombre.');
    } catch (err) { if (err.message !== 'login') $('folderMsg').textContent = err.message; }
  }

  function showMove(items) {
    if (!items.length) return;
    rowTargets = items;
    $('moveTitle').textContent = 'Mover ' + (items.length === 1 ? '«' + items[0].name + '»' : items.length + ' ficheros') + ' a…';
    $('folderQuery').value = '';
    $('folderList').replaceChildren();
    $('moveDialog').showModal();
    suggest();
  }

  $('folderQuery').addEventListener('input', () => {
    clearTimeout(folderTimer);
    folderTimer = setTimeout(async () => {
      const text = $('folderQuery').value.trim();
      if (!text) { suggest(); return; }
      try { showFolders(await api('/api/inbox/folders?q=' + encodeURIComponent(text)), 'Ninguna carpeta de las bases se llama así.'); }
      catch (err) { if (err.message !== 'login') $('folderMsg').textContent = err.message; }
    }, 250);
  });
  $('folderQuery').addEventListener('keydown', e => { if (e.key === 'Enter') e.preventDefault(); }); // Enter must not close the dialog

  // Renaming: the name without its extension, which stays as it is. The summary of a document follows it
  let renaming = null;
  function showRename(row) {
    renaming = row;
    const name = row.main.name, stem = stemOf(name);
    $('renameInput').value = stem;
    $('renameExt').textContent = stem !== name ? 'Nombre (sin «' + name.slice(stem.length) + '», que se conserva):' : 'Nombre:';
    $('renameMsg').textContent = '';
    $('renameDialog').showModal();
    $('renameInput').focus();
  }
  $('renameCancel').addEventListener('click', () => $('renameDialog').close());

  $('renameForm').addEventListener('submit', async e => {
    e.preventDefault();
    const row = renaming, name = $('renameInput').value.trim().replace(/\.+$/, '');
    const opened = !$('preview').hidden && row.parts.some(p => p.name === openName);
    if (opened && !(await leaveDoc())) return;
    $('renameMsg').textContent = 'Guardando…';
    try {
      await api('/api/inbox/rename', { method: 'POST', body: JSON.stringify({ id: row.main.id, name }) });
      let problem = '';
      if (row.summary) await api('/api/inbox/rename', { method: 'POST', body: JSON.stringify({ id: row.summary.id, name: name + ' - resumen' }) }).catch(err => { problem = 'El resumen conserva su nombre: ' + err.message; });
      $('renameDialog').close();
      await loadInbox();
      if (problem) toast(problem);
      if (opened) {
        const now = inboxRows().find(r => stemOf(r.main.name) === name);
        if (now) openPreview(Object.assign({ inbox: true }, now.parts[0])); else $('preview').hidden = true;
      }
    } catch (err) { if (err.message !== 'login') $('renameMsg').textContent = err.message; }
  });

  // ---- a PDF of the Inbox in the pane itself: the viewer in a frame of its own each time (changing the address of one would add to the history) ----
  let fullOpened = false;
  function dropPdf() { const frame = $('pdfFrame'); if (frame) frame.remove(); }
  const viewerUrl = hit => '/pdfjs/web/viewer.html?file=' + encodeURIComponent('/api/pdf?id=' + encodeURIComponent(hit.id));
  const pdfInPane = hit => !!hit && !!hit.inbox && !!session.downloads && !!session.pdfViewer && extensionOf(hit) === '.pdf';
  function showPdf(hit) {
    dropPdf();
    if (!pdfInPane(hit)) return;
    const frame = el('iframe');
    frame.id = 'pdfFrame';
    frame.title = hit.name;
    frame.src = viewerUrl(hit);
    $('docBody').appendChild(frame);
  }

  // Annotations not saved go to the server before another document takes the place of this one. False = stay
  async function leaveDoc() {
    const frame = $('pdfFrame'), view = frame && frame.contentWindow;
    if (!view || !view.scriniumHasUnsaved) return true;
    if (view.scriniumHasUnsaved() && view.scriniumSave && !(await view.scriniumSave()) && !confirm('No se pudieron guardar las anotaciones. ¿Seguir sin guardarlas?')) return false;
    view.scriniumLeaving();
    return true;
  }
  // The viewer apart must not read a file whose annotations are still here: they are saved first, and the next tap opens it
  $('fullPdf').addEventListener('click', async e => {
    const frame = $('pdfFrame'), view = frame && frame.contentWindow;
    if (view && view.scriniumHasUnsaved && view.scriniumHasUnsaved() && view.scriniumSave) {
      e.preventDefault();
      if (await view.scriniumSave()) toast('Anotaciones guardadas. Pulsa otra vez para verlo a pantalla completa.');
      return;
    }
    fullOpened = true;
  });

  $('next').addEventListener('click', () => step(1));
  $('prev').addEventListener('click', () => step(-1));
  const closePreview = async () => { if (!(await leaveDoc())) return; $('preview').hidden = true; if (window.ScriniumSpeak) ScriniumSpeak.stop(); };
  $('back').addEventListener('click', closePreview);
  $('listBack').addEventListener('click', closePreview);

  // The document shown, out loud with the device's voices: a Markdown note in its frame (of this origin), any other text as it is shown
  $('readAloud').addEventListener('click', () => {
    if (!window.ScriniumSpeak) return;
    if (ScriniumSpeak.speaking) { ScriniumSpeak.stop(); return; }
    const frame = $('mdFrame');
    const doc = !frame.hidden && frame.contentDocument && frame.contentDocument.body ? frame.contentDocument : document;
    if (!ScriniumSpeak.start(doc, doc === document ? $('text') : doc.body)) { $('jobMsg').hidden = false; $('jobMsg').textContent = 'No hay nada que leer en voz alta.'; }
  });
  document.addEventListener('keydown', e => {
    if (e.key === 'Escape' && !document.querySelector('dialog[open]')) { closePreview(); } // Esc in a dialog closes the dialog only
    else if (e.key === 'F3' && !$('preview').hidden) { e.preventDefault(); step(e.shiftKey ? -1 : 1); }
  });

  start();
})();
