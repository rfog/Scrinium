(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const el = (tag, className, text) => { const e = document.createElement(tag); if (className) e.className = className; if (text != null) e.textContent = text; return e; };

  const api = async (path, options) => {
    const res = await fetch(path, Object.assign({ credentials: 'same-origin', headers: { 'X-Anaquel': '1', 'Content-Type': 'application/json' } }, options));
    if (res.status === 401) { location.replace('/?ir=lector'); throw new Error('login'); }
    const data = await res.json().catch(() => ({}));
    if (!res.ok) throw new Error(data.error || ('Error ' + res.status));
    return data;
  };
  const post = (path, body) => api('/api/v1/reader' + path, { method: 'POST', body: JSON.stringify(body || {}) });
  const quiet = (target, err) => { if (err.message !== 'login') target.textContent = err.message; };

  let session = {}, state = null;
  // What the list is showing. Its articles stay on it when they are marked read, so «Anterior» can go back to them
  let list = { view: 'unread', feed: null, folder: null, title: 'Sin leer' };
  let items = [], total = 0, index = -1, article = null, openedAt = Date.now();

  const showPane = pane => { document.body.dataset.pane = pane; };

  // 100dvh can be taller than the visible page (Galaxy Fold on its side), so the height comes from the smallest of what the browser says. A pinch zoom shrinks the
  // visual viewport without the page having changed size, so it only counts unzoomed
  // An installed app on an iPad mini turned from its side to upright kept a height of its side among those values (the smallest wins), and stayed at half the
  // screen until it was restarted. A height that does not fit the orientation the page is laid out in (CSS knows it at once) is one of those, and is left out;
  // with none left, the page goes back to 100dvh
  const upright = window.matchMedia('(orientation: portrait)');
  function fitHeight() {
    const heights = [window.innerHeight, document.documentElement.clientHeight, screen.availHeight];
    const seen = window.visualViewport;
    if (seen && seen.scale <= 1.01) heights.push(seen.height);
    // With a margin: on the iPad mini the height of its side (about 724) is almost its upright width (744). A nearly square window keeps none, and 100dvh is right there
    const widths = [window.innerWidth, document.documentElement.clientWidth].filter(w => w > 0);
    const fits = h => h > 0 && (upright.matches ? h > Math.min(...widths) * 1.1 : h < Math.max(...widths) * 0.9);
    const usable = heights.filter(fits);
    const root = document.documentElement.style;
    if (usable.length === 0) { root.removeProperty('--app-height'); return; }
    root.setProperty('--app-height', Math.round(Math.min(...usable)) + 'px');
  }
  // A tablet turned to upright kept the height it had on its side: the events of a turn can come before the browser has the new sizes, and nothing comes after
  // them. So a turn is measured again a few times while it settles
  let settling = [];
  function refit() {
    fitHeight();
    requestAnimationFrame(fitHeight);
    settling.forEach(clearTimeout);
    settling = [100, 300, 700, 1500].map(ms => setTimeout(fitHeight, ms));
  }
  fitHeight();
  window.addEventListener('resize', refit);
  window.addEventListener('orientationchange', refit);
  if (window.screen && screen.orientation && screen.orientation.addEventListener) screen.orientation.addEventListener('change', refit);
  if (window.visualViewport) window.visualViewport.addEventListener('resize', refit);
  if (upright.addEventListener) upright.addEventListener('change', refit);

  // ---- the places ----

  function place(label, count, current, onClick, failed) {
    const button = el('button', 'place' + (failed ? ' failed' : ''));
    button.type = 'button';
    button.appendChild(el('span', '', label));
    if (count) button.appendChild(el('b', '', String(count)));
    if (current) button.setAttribute('aria-current', 'true');
    button.addEventListener('click', e => { hidePlaces(); onClick(e); });
    return button;
  }

  // A tablet on its side shows the places only until one is chosen: then list and article get the width (lector.css, «placesHidden»; elsewhere the class does nothing)
  const hidePlaces = () => document.body.classList.add('placesHidden');

  // Each feed with a square of its initial, in a colour of its own that stays the same from one visit to the next
  const FEED_COLORS = ['#0b6b7d', '#b4541a', '#4a4fb0', '#2f6b3a', '#b3261e', '#5b4fb3', '#8a5a00', '#56636a'];
  function initialOf(title) {
    let hash = 0;
    for (const c of title) hash = (hash * 31 + c.codePointAt(0)) >>> 0;
    const box = el('i', 'initial', (title.trim()[0] || '·').toUpperCase());
    box.style.background = FEED_COLORS[hash % FEED_COLORS.length];
    box.setAttribute('aria-hidden', 'true');
    return box;
  }

  const isCurrent = (folder, feed) => !document.body.classList.contains('inSettings') && list.folder === folder && list.feed === feed && (folder !== null || feed !== null);

  function renderPlaces() {
    const inSettings = document.body.classList.contains('inSettings');
    $('unreadCount').textContent = state.unread || '';
    $('favoriteCount').textContent = state.favorites || '';
    $('failingCount').textContent = state.failing ? '⚠ ' + state.failing : '';
    const general = !inSettings && list.feed === null && list.folder === null && !list.q;
    const mark = (id, on) => { if (on) $(id).setAttribute('aria-current', 'true'); else $(id).removeAttribute('aria-current'); };
    mark('placeUnread', general && list.view === 'unread');
    mark('placeFavorites', general && list.view === 'favorites');
    mark('placeSettings', inSettings);

    const openNow = new Set([...document.querySelectorAll('#folders details[open]')].map(d => d.dataset.id));
    const box = $('folders');
    box.replaceChildren();
    const feedButton = f => {
      const button = place(f.title, f.unread, isCurrent(null, f.id), () => openList({ view: f.unread ? 'unread' : 'all', feed: f.id, folder: null, title: f.title }), !!f.error && !f.paused);
      button.classList.toggle('paused', !!f.paused);
      button.prepend(initialOf(f.title));
      return button;
    };
    for (const folder of state.folders) {
      const details = el('details');
      details.dataset.id = String(folder.id);
      details.open = openNow.has(String(folder.id)) || folder.feeds.some(f => f.id === list.feed);
      const summary = el('summary');
      const chevron = el('span', 'chevron', '›');
      summary.appendChild(chevron);
      const opener = place(folder.name, folder.unread, isCurrent(folder.id, null), e => {
        e.preventDefault();
        details.open = true;
        openList({ view: folder.unread ? 'unread' : 'all', feed: null, folder: folder.id, title: folder.name });
      });
      summary.appendChild(opener);
      details.appendChild(summary);
      const feeds = el('div', 'feeds');
      for (const f of folder.feeds) feeds.appendChild(feedButton(f));
      details.appendChild(feeds);
      box.appendChild(details);
    }
    for (const f of state.loose) box.appendChild(feedButton(f));

    const names = $('folderNames');
    names.replaceChildren();
    for (const folder of state.folders) { const option = document.createElement('option'); option.value = folder.name; names.appendChild(option); }

    const css = $('css'), chosen = css.value;
    css.replaceChildren(new Option('Por defecto', ''));
    for (const name of state.css) css.appendChild(new Option(styleName(name), name));
    css.value = article ? article.css : chosen;
    nameFeedStyle();
  }

  const articles = n => n + (n === 1 ? ' artículo' : ' artículos');
  const styleName = name => name.replace(/\.css$/i, '');

  // An article without a style of its own takes the one of its feed, and the list says so
  function nameFeedStyle() {
    const first = $('css').options[0];
    if (first) first.textContent = article && article.feedCss ? 'El del feed: ' + styleName(article.feedCss) : 'Por defecto';
  }

  async function loadState() {
    state = await api('/api/v1/reader/state');
    renderPlaces();
    if (document.body.classList.contains('inSettings')) renderSettings();
    return state;
  }

  // ---- the list ----

  const entriesUrl = after => {
    const q = new URLSearchParams({ view: list.view, max: '100' });
    if (list.feed !== null) q.set('feed', String(list.feed));
    if (list.folder !== null) q.set('folder', String(list.folder));
    if (after) q.set('after', after);
    if (list.q) q.set('q', list.q);
    return '/api/v1/reader/entries?' + q;
  };

  // The words found, marked by the server with U+0001 and U+0002; text, never HTML: it comes from the articles
  function snippetOf(text) {
    const box = el('div', 'snippet');
    let open = false;
    for (const part of text.split(/([\u0001\u0002])/)) {
      if (part === '\u0001') open = true;
      else if (part === '\u0002') open = false;
      else if (part) box.appendChild(open ? el('mark', '', part) : document.createTextNode(part));
    }
    return box;
  }

  function renderItem(entry, i) {
    const li = el('li', (entry.read ? 'read' : '') + (i === index ? ' current' : ''));
    // The feed and the date above the title; the dot of the unread is drawn by lector.css
    const where = el('div', 'where');
    where.appendChild(el('span', 'feed', entry.feed));
    if (entry.published) where.appendChild(el('span', 'when', '· ' + entry.published));
    if (entry.favorite) { const star = el('span', 'star', '★'); star.title = 'Favorito'; where.appendChild(star); }
    li.appendChild(where);
    li.appendChild(el('div', 'name', entry.title));
    if (entry.snippet) li.appendChild(snippetOf(entry.snippet));
    li.addEventListener('click', () => { hidePlaces(); openArticle(i); }); // reading one is choosing too: on a tablet on its side the places step aside
    return li;
  }

  function renderList() {
    const box = $('items');
    box.replaceChildren();
    items.forEach((entry, i) => box.appendChild(renderItem(entry, i)));
    if (items.length === 0) box.appendChild(el('li', 'empty', list.q ? 'Ningún artículo lo dice.' : list.view === 'favorites' ? 'No hay favoritos.' : list.view === 'unread' ? 'Nada sin leer.' : 'No hay artículos.'));
    $('more').hidden = items.length >= total;
    $('listTitle').textContent = list.title;
    $('listCount').textContent = total ? articles(total) : '';
    const browsing = list.feed !== null || list.folder !== null;
    $('unreadOnlyBox').hidden = !browsing;
    $('unreadOnly').checked = list.view === 'unread';
    $('markAll').hidden = list.view === 'favorites' || !total || !!list.q;
  }

  async function openList(next, keepPane) {
    document.body.classList.remove('inSettings');
    $('settings').hidden = true;
    list = next;
    $('find').value = list.q || '';
    $('listMsg').textContent = '';
    try {
      const data = await api(entriesUrl());
      items = data.entries;
      total = data.total;
      index = -1;
      openedAt = Date.now();
      renderList();
      renderPlaces();
      // Sin leer and Favoritos are worked through, so they open at the article; a folder or a feed is browsed, so it opens at its list
      const browsing = list.feed !== null || list.folder !== null || !!list.q;
      if (data.preparing) $('listMsg').textContent = 'Todavía se están preparando ' + articles(data.preparing) + ' para poder buscar en ellos: puede faltar alguno de los más antiguos.';
      if (items.length) await openArticle(0, keepPane || browsing); else showNothing();
      if (!keepPane && (browsing || !items.length)) showPane('list');
    } catch (err) { quiet($('listMsg'), err); }
  }

  async function openCited(id) {
    try {
      const data = await api('/api/v1/reader/article?id=' + id);
      list = { view: 'all', feed: null, folder: null, title: 'Artículo' };
      items = [{ id: data.id, title: data.title, feed: data.feed, published: data.published, read: data.read, favorite: data.favorite, css: data.css, sortAt: 0 }];
      total = 1;
      index = -1;
      renderList();
      renderPlaces();
      await openArticle(0);
    } catch (err) { quiet($('listMsg'), err); await openList({ view: 'unread', feed: null, folder: null, title: 'Sin leer' }); }
  }

  async function loadMore() {
    const last = items[items.length - 1];
    if (!last || items.length >= total) return false;
    const data = await api(entriesUrl(last.sortAt + ':' + last.id));
    if (!data.entries.length) return false;
    const from = items.length;
    items = items.concat(data.entries);
    const box = $('items');
    data.entries.forEach((entry, i) => box.appendChild(renderItem(entry, from + i)));
    $('more').hidden = items.length >= total;
    return true;
  }

  function showNothing() {
    article = null;
    $('frame').hidden = true;
    $('frame').removeAttribute('src');
    showPlayer(null);
    $('summaryBox').hidden = true;
    $('empty').hidden = false;
    $('empty').textContent = state && state.feedCount === 0
      ? 'Todavía no hay feeds. Entra en «Ajustes y estado» e importa tu OPML.'
      : list.q ? 'Ningún artículo tiene esas palabras. Sirven «frases entre comillas», OR y -excluir.' : 'No hay nada que leer aquí.';
    $('articleFeed').textContent = '';
    $('position').textContent = '';
    $('bar').hidden = true;
  }

  // ---- the article ----

  function frameUrl(entry) {
    return '/api/v1/reader/frame?id=' + entry.id + '&v=' + encodeURIComponent(entry.css || entry.feedCss || '') + '-' + (entry.full ? 1 : 0) + '-' + (entry.showTranslated ? 1 : 0);
  }

  async function openArticle(i, stayInPane) {
    if (i < 0 || i >= items.length) return;
    index = i;
    for (const [n, li] of [...$('items').children].entries()) li.classList.toggle('current', n === i);
    const shown = $('items').children[i];
    if (shown && shown.scrollIntoView) shown.scrollIntoView({ block: 'nearest' });
    const entry = items[i];
    $('jobMsg').textContent = '';
    $('summaryBox').hidden = true;
    $('summaryFrame').removeAttribute('src');
    $('menu').open = false;
    $('empty').hidden = true;
    $('frame').hidden = false;
    $('bar').hidden = false;
    $('articleFeed').textContent = entry.feed + (entry.published ? ' · ' + entry.published : '');
    $('position').textContent = (i + 1) + ' de ' + total;
    try {
      const data = await api('/api/v1/reader/article?id=' + entry.id);
      if (items[index] !== entry) return; // another one was opened meanwhile
      article = data;
      if (window.ScriniumSpeak) ScriniumSpeak.stop(); // what was being read is of the article left
      showPlayer(article.videoId);
      $('frame').src = frameUrl(article);
      if (!stayInPane) showPane('article');
      renderBar();
      if (article.wantFull) bringWhole(article);
    } catch (err) { quiet($('jobMsg'), err); }
  }

  // A feed that wants its articles whole, and this one has not come down yet: what the feed brings is on screen meanwhile
  async function bringWhole(shown) {
    const stillHere = () => article && article.id === shown.id;
    $('jobMsg').textContent = 'Bajando el artículo completo…';
    try {
      const data = await post('/full-auto', { id: shown.id });
      if (!stillHere()) return;
      $('jobMsg').textContent = data.full ? '' : 'No se pudo bajar el artículo completo: se ve lo que trae el feed.';
      if (data.full) {
        await reloadArticle(shown);
        if (stillHere()) $('frame').src = frameUrl(article);
      }
    } catch (err) { if (stillHere()) quiet($('jobMsg'), err); }
  }

  // YouTube's player without its cookies, in place of opening the video elsewhere. It needs to know which page it is in (with no referrer at all it refuses to play),
  // so it gets the origin of this server and nothing more. The same video stays playing when only the bar or the text change
  function showPlayer(videoId) {
    const box = $('player');
    if (!videoId) { box.hidden = true; box.replaceChildren(); delete box.dataset.video; return; }
    if (box.dataset.video === videoId) return;
    const frame = document.createElement('iframe');
    frame.src = 'https://www.youtube-nocookie.com/embed/' + encodeURIComponent(videoId) + '?rel=0&playsinline=1&modestbranding=1';
    frame.title = 'Vídeo';
    frame.referrerPolicy = 'strict-origin';
    frame.allow = 'autoplay; encrypted-media; picture-in-picture; fullscreen';
    frame.allowFullscreen = true;
    box.replaceChildren(frame);
    box.dataset.video = videoId;
    box.hidden = false;
  }

  // A video has only its description until its words come down: «Transcribir» takes the place of «Resumen» until then
  const untranscribed = shown => shown && shown.video && !shown.transcribed;

  function renderBar() {
    if (!article) return;
    $('favorite').setAttribute('aria-pressed', String(article.favorite));
    $('favorite').querySelector('span').textContent = article.favorite ? 'Es favorito' : 'Favorito';
    // A video only has a description: there is nothing to summarize, print or translate until it is transcribed
    $('pdf').hidden = !state.canPdf || untranscribed(article) || !article.hasText;
    $('summarize').hidden = !state.canWork || (untranscribed(article) && !article.videoId);
    $('summarize').title = untranscribed(article) ? 'Transcribir el vídeo: sus subtítulos o, si no tiene, lo que se oye (S)' : 'Resumir al Inbox (S)';
    $('translate').hidden = !state.canWork || !article.hasText || untranscribed(article);
    const mark = (id, kind, label) => {
      const w = workOf(article, kind), button = $(id);
      button.classList.toggle('busy', !!onItsWay(w)); // undefined would flip it, not remove it
      button.classList.toggle('done', !!w && w.state === 'done');
      button.classList.toggle('failed', !!w && w.state === 'failed');
      button.querySelector('span').textContent = onItsWay(w) ? (w.state === 'running' ? 'Activo' : 'En cola') : label;
    };
    mark('pdf', 'pdf', 'PDF');
    if (untranscribed(article)) mark('summarize', 'transcribe', 'Transcribir');
    else mark('summarize', 'summary', article.hasSummary ? 'Ver resumen' : 'Resumen');
    mark('translate', 'translate', article.showTranslated ? 'Original' : article.hasTranslation ? 'Traducción' : 'Traducir');
    $('css').value = article.css || '';
    nameFeedStyle();
    renderFeedStyle();
    $('full').hidden = !article.canFull;
    $('full').textContent = article.full ? 'Volver a lo que trae el feed' : 'Bajar el artículo completo';
    $('feedFull').hidden = !article.canFull;
    $('feedFull').textContent = article.alwaysFull ? 'Dejar de bajar completo este feed' : 'Bajar siempre completo este feed';
    $('saveHtml').hidden = !state.canWork;
    $('readAloud').hidden = !(window.ScriniumSpeak && ScriniumSpeak.supported);
    $('readAloud').textContent = window.ScriniumSpeak && ScriniumSpeak.speaking ? 'Dejar de leer en voz alta' : 'Leer en voz alta';
    $('listen').hidden = !state.canWork || !article.videoId;
    $('open').hidden = !article.link;
    $('open').href = article.link || '#';
    $('toggleRead').textContent = article.read ? 'Marcar como no leído' : 'Marcar como leído';
    $('prev').disabled = index <= 0;
  }

  // Offered when what is chosen for this article could become the style of its whole feed, or when the feed has one that «Por defecto» here would not remove
  function renderFeedStyle() {
    const chosen = $('css').value, button = $('feedStyle');
    button.hidden = !article || (chosen ? chosen === article.feedCss : !article.feedCss);
    button.textContent = chosen ? 'Usar «' + styleName(chosen) + '» en todo este feed' : 'Quitar el estilo de este feed';
  }

  async function setFeedStyle() {
    if (!article) return;
    const shown = article, css = $('css').value;
    $('menu').open = false;
    try {
      await post('/feed/options', { id: shown.feedId, css });
      if (shown.css) await post('/css', { id: shown.id, css: '' }); // from now on it just follows its feed
      await reloadArticle(shown);
      if (article && article.id === shown.id) $('frame').src = frameUrl(article);
      await loadState();
    } catch (err) { quiet($('jobMsg'), err); }
  }

  async function setFeedFull() {
    if (!article) return;
    const shown = article, on = !shown.alwaysFull;
    $('menu').open = false;
    try {
      await post('/feed/options', { id: shown.feedId, alwaysFull: on });
      const data = await reloadArticle(shown);
      $('jobMsg').textContent = on ? 'Los artículos sin leer de este feed se bajarán completos.' : '';
      if (data.wantFull && article && article.id === data.id) bringWhole(article);
      await loadState();
    } catch (err) { quiet($('jobMsg'), err); }
  }

  // A sideways swipe over the article: to the left the next one, which marks this one read as the button does; to the right the previous one. Not from the edges, which belong to the
  // gestures of the phone, nor zoomed in or over something that scrolls sideways, where the finger means something else
  const SWIPE_DISTANCE = 80, SWIPE_EDGE = 24, SWIPE_TIME = 700;

  function scrollsSideways(doc, node) {
    const root = doc.documentElement;
    if (root.scrollWidth > root.clientWidth + 1) return true;
    for (; node && node.nodeType === 1 && node !== root; node = node.parentElement)
      if (node.scrollWidth > node.clientWidth + 1 && /auto|scroll/.test(doc.defaultView.getComputedStyle(node).overflowX)) return true;
    return false;
  }

  function listenForSwipes(doc) {
    const zoomed = () => window.visualViewport && window.visualViewport.scale > 1.01;
    let start = null;
    doc.addEventListener('touchstart', e => {
      const touch = e.touches[0];
      const fits = e.touches.length === 1 && !zoomed() && touch.clientX >= SWIPE_EDGE && touch.clientX <= doc.defaultView.innerWidth - SWIPE_EDGE;
      start = fits && !scrollsSideways(doc, e.target) ? { x: touch.clientX, y: touch.clientY, at: Date.now() } : null;
    }, { passive: true });
    doc.addEventListener('touchcancel', () => { start = null; }, { passive: true });
    doc.addEventListener('touchend', e => {
      const from = start;
      start = null;
      if (!from || Date.now() - from.at > SWIPE_TIME) return;
      const touch = e.changedTouches[0], dx = touch.clientX - from.x, dy = touch.clientY - from.y;
      if (Math.abs(dx) < SWIPE_DISTANCE || Math.abs(dx) < Math.abs(dy) * 2.5) return;
      const selected = doc.getSelection();
      if (selected && !selected.isCollapsed) return;
      if (dx < 0) next(); else prev();
    }, { passive: true });
    doc.documentElement.style.overscrollBehaviorX = 'none';
  }

  // The article's links open apart, and the keys work with the focus inside it. The frame runs no scripts of its own; this page reaches in (allow-same-origin)
  function dress(frame) {
    try {
      const doc = frame.contentDocument;
      for (const a of doc.querySelectorAll('a[href]')) { a.target = '_blank'; a.rel = 'noopener noreferrer'; }
      doc.addEventListener('keydown', onKey);
      if (frame === $('frame')) listenForSwipes(doc);
    } catch (err) { /* a page that cannot be reached: it just keeps its behaviour */ }
  }
  $('frame').addEventListener('load', () => dress($('frame')));
  $('summaryFrame').addEventListener('load', () => dress($('summaryFrame')));

  function showRead(entry, read) {
    entry.read = read;
    const li = $('items').children[items.indexOf(entry)];
    if (li) li.classList.toggle('read', read);
    if (article && article.id === entry.id) { article.read = read; renderBar(); }
  }

  // Shown at once; put back when the server did not get it, so that trying again sends it again
  async function setRead(entry, read) {
    showRead(entry, read);
    try { await post('/read', { ids: [entry.id], read }); }
    catch (err) { showRead(entry, !read); throw err; }
  }

  let advancing = false;
  async function next() {
    if (advancing) return;
    advancing = true;
    try {
      const entry = items[index], last = index + 1 >= items.length && items.length >= total;
      const marking = entry && !entry.read;
      if (marking) {
        if (last) $('jobMsg').textContent = 'Marcando como leído…'; // nothing else moves on the last one
        await setRead(entry, true);
        if (last) loadState().catch(() => {}); else refreshCounts();
      }
      if (index + 1 >= items.length && !(await loadMore())) {
        $('jobMsg').textContent = (marking ? 'Marcado como leído. ' : '') + 'No hay más: has llegado al final de la lista.';
        return;
      }
      await openArticle(index + 1);
    } catch (err) { quiet($('jobMsg'), err); }
    finally { advancing = false; }
  }
  const prev = () => { if (index > 0) openArticle(index - 1); };

  let countsTimer = 0;
  function refreshCounts() {
    clearTimeout(countsTimer);
    countsTimer = setTimeout(() => loadState().catch(() => {}), 800);
  }

  async function toggleFavorite() {
    if (!article) return;
    const entry = items[index], on = !article.favorite;
    article.favorite = on;
    entry.favorite = on;
    renderBar();
    const li = $('items').children[index];
    if (li) li.replaceWith(renderItem(entry, index));
    try { await post('/favorite', { id: article.id, on }); refreshCounts(); }
    catch (err) { quiet($('jobMsg'), err); }
  }

  async function toggleRead() {
    if (!article) return;
    $('jobMsg').textContent = ''; // it may say the opposite
    try { await setRead(items[index], !article.read); refreshCounts(); }
    catch (err) { quiet($('jobMsg'), err); }
  }

  async function toggleFull() {
    if (!article || !article.canFull) return;
    const shown = article, full = !shown.full;
    $('menu').open = false;
    $('jobMsg').textContent = full ? 'Bajando el artículo completo…' : '';
    try {
      await post('/full', { id: shown.id, full });
      shown.full = full;
      if (article === shown) {
        const data = await api('/api/v1/reader/article?id=' + shown.id);
        article = data;
        $('jobMsg').textContent = '';
        $('frame').src = frameUrl(article);
        renderBar();
      }
    } catch (err) { if (article === shown) quiet($('jobMsg'), err); }
  }

  // ---- work for the server: it is kept there and goes on while the reading goes on ----

  const workOf = (shown, kind) => (shown && shown.work || []).find(w => w.kind === kind);
  const onItsWay = w => w && (w.state === 'pending' || w.state === 'running');

  async function ask(kind) {
    const shown = article;
    if (!shown) return;
    try {
      await post('/work', { id: shown.id, kind });
      await reloadArticle(shown);
      $('jobMsg').textContent = 'En cola: puedes seguir leyendo.';
      watchWork();
    } catch (err) { quiet($('jobMsg'), err); }
  }

  async function reloadArticle(shown) {
    const data = await api('/api/v1/reader/article?id=' + shown.id);
    if (article && article.id === data.id) { article = data; renderBar(); }
    return data;
  }

  // The page as it is shown, into the Inbox at once: no queue, it is only writing a file
  async function saveHtml() {
    const shown = article;
    if (!shown || $('saveHtml').hidden) return;
    const stillHere = () => article && article.id === shown.id;
    $('menu').open = false;
    $('jobMsg').textContent = 'Guardando…';
    try {
      const saved = await post('/save-html', { id: shown.id });
      if (stillHere()) $('jobMsg').textContent = 'Guardado en el Inbox: ' + saved.file;
    } catch (err) { if (stillHere()) quiet($('jobMsg'), err); }
  }

  function pdf() {
    if (!article || $('pdf').hidden) return;
    const last = workOf(article, 'pdf');
    if (onItsWay(last)) return;
    if (last && last.state === 'done' && !confirm('Ya hiciste un PDF de este artículo: «' + last.result + '». ¿Otro?')) return;
    ask('pdf');
  }

  function showSummary() {
    $('summaryBox').hidden = false;
    $('summaryFrame').src = '/api/v1/reader/frame?id=' + article.id + '&summary=1';
  }

  function summarize() {
    if (!article || $('summarize').hidden) return;
    if (untranscribed(article)) { if (!onItsWay(workOf(article, 'transcribe'))) ask('transcribe'); return; }
    if (onItsWay(workOf(article, 'summary'))) return;
    if (article.hasSummary) { if ($('summaryBox').hidden) showSummary(); else $('summaryBox').hidden = true; return; }
    ask('summary');
  }

  async function translate() {
    if (!article || $('translate').hidden) return;
    if (onItsWay(workOf(article, 'translate'))) return;
    if (!article.hasTranslation) { ask('translate'); return; }
    const shown = article;
    try {
      await post('/view', { id: shown.id, translated: !shown.showTranslated });
      const data = await reloadArticle(shown);
      if (article && article.id === data.id) $('frame').src = frameUrl(article);
    } catch (err) { quiet($('jobMsg'), err); }
  }

  const KIND = { pdf: 'PDF', summary: 'Resumen', translate: 'Traducción', transcribe: 'Transcripción' };
  const STATE = { pending: 'en cola', running: 'en marcha', done: 'hecho', failed: 'falló' };
  let watchingWork = 0, lastActive = -1, workItems = [];

  function renderWork(data) {
    $('workCount').textContent = data.active || '';
    $('workNote').textContent = data.aiWaiting ? 'La IA local no responde: lo que la necesita espera y se hará solo cuando vuelva.' : '';
    $('workBox').hidden = !data.items.length;
    $('workClear').hidden = !data.items.some(w => w.state !== 'running');
    workItems = data.items;
    const box = $('workList');
    box.replaceChildren();
    for (const w of data.items) {
      const li = el('li', '', w.title || '(artículo quitado)');
      const note = w.state === 'failed' ? w.error : w.state === 'done' ? w.result : w.error ? 'Se volverá a intentar: ' + w.error : '';
      li.appendChild(el('small', '', KIND[w.kind] + ' · ' + STATE[w.state]));
      if (note) li.appendChild(el('small', w.state === 'done' ? '' : 'bad', note));
      const action = (label, path) => {
        const button = el('button', 'link', label);
        button.type = 'button';
        button.addEventListener('click', async () => {
          try { await post(path, { id: w.id }); await refreshWork(); watchWork(); }
          catch (err) { quiet($('settingsMsg'), err); }
        });
        li.appendChild(button);
      };
      if (w.state === 'failed') action('Reintentar', '/work/retry');
      if (w.state !== 'running') action(w.state === 'pending' ? 'Cancelar' : 'Quitar', '/work/forget');
      box.appendChild(li);
    }
  }

  // What is running ends on its own and stays. Only cancelling what waits needs asking: the rest has already ended
  $('workClear').addEventListener('click', async () => {
    const waiting = workItems.filter(w => w.state === 'pending').length;
    if (waiting && !confirm(waiting === 1 ? 'Hay un trabajo en cola y se cancelará. ¿Quitar todos?' : 'Hay ' + waiting + ' trabajos en cola y se cancelarán. ¿Quitar todos?')) return;
    try { await post('/work/forget-all'); await refreshWork(); watchWork(); }
    catch (err) { quiet($('settingsMsg'), err); }
  });

  async function refreshWork() {
    const data = await api('/api/v1/reader/work');
    renderWork(data);
    return data;
  }

  // While there is work on its way, the bar of the open article and the list keep up with it
  function watchWork() {
    clearTimeout(watchingWork);
    watchingWork = setTimeout(async () => {
      try {
        const data = await refreshWork();
        if (article) {
          const before = article, had = { summary: before.hasSummary, translation: before.hasTranslation, shown: before.showTranslated, transcribed: before.transcribed };
          const now = await reloadArticle(before);
          if (article && article.id === now.id) {
            if (now.hasSummary && !had.summary) { showSummary(); $('jobMsg').textContent = 'Resumen guardado en el Inbox.'; }
            if (now.hasTranslation && !had.translation) $('frame').src = frameUrl(article);
            if (now.transcribed && !had.transcribed) { $('frame').src = frameUrl(article); $('jobMsg').textContent = 'Ya está la transcripción: puedes leerla, traducirla, resumirla o pasarla a PDF.'; }
            const last = (now.work || []).find(w => w.state === 'failed');
            if (last && !(before.work || []).some(w => w.id === last.id && w.state === 'failed')) $('jobMsg').textContent = KIND[last.kind] + ': ' + last.error;
            const retrying = (now.work || []).find(w => w.state === 'pending' && w.error);
            if (retrying) $('jobMsg').textContent = KIND[retrying.kind] + ': ' + retrying.error + ' Se volverá a intentar.';
            const made = workOf(now, 'pdf');
            if (made && made.state === 'done' && lastActive > data.active) $('jobMsg').textContent = 'PDF en el Inbox: ' + made.result;
          }
        }
        if (lastActive > 0 && data.active === 0) refreshCounts();
        lastActive = data.active;
        if (data.active > 0) watchWork();
      } catch (err) { watchWork(); }
    }, 3000);
  }

  async function chooseCss() {
    if (!article) return;
    const shown = article;
    shown.css = $('css').value;
    items[index].css = shown.css;
    renderFeedStyle();
    try {
      await post('/css', { id: shown.id, css: shown.css });
      if (article === shown) $('frame').src = frameUrl(shown);
    } catch (err) { quiet($('jobMsg'), err); }
  }

  function scrollOrNext() {
    try {
      const page = $('frame').contentWindow, root = page.document.documentElement;
      if (root.scrollTop + page.innerHeight < root.scrollHeight - 4) { page.scrollBy({ top: page.innerHeight * 0.9 }); return; }
    } catch (err) { /* nothing to scroll */ }
    next();
  }

  function onKey(e) {
    if (e.key === '/' && !e.ctrlKey && !e.metaKey && !e.altKey && !document.querySelector('dialog[open]') && !(e.target && /^(INPUT|TEXTAREA|SELECT)$/.test(e.target.tagName))) {
      e.preventDefault();
      document.body.classList.remove('placesHidden');
      showPane('side');
      $('find').focus();
      $('find').select();
      return;
    }
    if (e.ctrlKey || e.metaKey || e.altKey || document.querySelector('dialog[open]')) return;
    const target = e.target;
    if (target && /^(INPUT|TEXTAREA|SELECT)$/.test(target.tagName)) return;
    if (document.body.classList.contains('inSettings')) return;
    const action = {
      j: next, k: prev, f: toggleFavorite, p: pdf, h: saveHtml, s: summarize, t: translate, w: toggleFull, m: toggleRead, l: readAloud,
      o: () => { if (article && article.link) window.open(article.link, '_blank', 'noopener,noreferrer'); },
      g: () => openArticle(0), G: async () => { while (await loadMore()); openArticle(items.length - 1); },
      ' ': scrollOrNext, Escape: () => { $('menu').open = false; showPane('list'); },
    }[e.key];
    if (!action) return;
    e.preventDefault();
    action();
  }

  // ---- settings ----

  function renderSettings() {
    $('hours').value = state.hours;
    const formats = $('pdfProfile');
    formats.replaceChildren(...state.pdfProfiles.map(name => new Option(name, name)));
    formats.value = state.pdfProfile;
    if (document.activeElement !== $('keepMonths')) $('keepMonths').value = state.keepMonths;
    $('keepInfo').textContent = articles(state.articles) + ' en total, ' + (state.databaseBytes / 1048576).toFixed(1).replace('.', ',') + ' MB.';
    const all = state.folders.flatMap(f => f.feeds).concat(state.loose);
    const paused = all.filter(f => f.paused).length;
    $('status').textContent = state.feedCount + ' feeds' + (paused ? ' (' + paused + (paused === 1 ? ' suspendido' : ' suspendidos') + ')' : '') + ' · ' + (state.refreshing ? 'leyendo los feeds ahora…' : state.lastRefresh ? 'última lectura: ' + state.lastRefresh : 'sin leer todavía');
    const failing = all.filter(f => f.error && !f.paused);
    $('problemsBox').hidden = !failing.length;
    const problems = $('problems');
    problems.replaceChildren();
    for (const f of failing) {
      const li = el('li', '', f.title);
      li.appendChild(el('small', '', f.error + (f.lastSuccess ? ' Última vez bien: ' + f.lastSuccess : ' Nunca se ha podido leer.')));
      li.addEventListener('click', () => editFeed(f));
      problems.appendChild(li);
    }
    const box = $('organize');
    box.replaceChildren();
    const row = f => {
      const button = el('button', 'feedRow', f.title + (f.paused ? ' · suspendido' : '') + (f.newest ? ' · último: ' + f.newest.slice(0, 10) : ''));
      button.type = 'button';
      button.dataset.title = plainText(f.title);
      button.addEventListener('click', () => editFeed(f));
      return button;
    };
    for (const folder of state.folders) {
      const title = el('h4', '', folder.name);
      const rename = el('button', 'link', 'Renombrar');
      rename.type = 'button';
      rename.addEventListener('click', async () => {
        const name = prompt('Nombre de la carpeta', folder.name);
        if (!name || name.trim() === folder.name) return;
        try { await post('/folder/rename', { id: folder.id, name }); await loadState(); }
        catch (err) { quiet($('settingsMsg'), err); }
      });
      const remove = el('button', 'link danger', 'Quitar');
      remove.type = 'button';
      remove.addEventListener('click', async () => {
        if (!confirm('¿Quitar la carpeta «' + folder.name + '»? Sus feeds se quedan, sin carpeta.')) return;
        try { await post('/folder/delete', { id: folder.id }); await loadState(); }
        catch (err) { quiet($('settingsMsg'), err); }
      });
      title.append(rename, remove);
      box.appendChild(title);
      folder.feeds.forEach(f => box.appendChild(row(f)));
    }
    if (state.loose.length) {
      box.appendChild(el('h4', '', 'Sin carpeta'));
      state.loose.forEach(f => box.appendChild(row(f)));
    }
    filterFeeds();
  }

  // Without caring about capitals or accents. On what is drawn: the list is drawn again every few seconds while the settings are open, and each time goes through here
  const plainText = text => text.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
  function filterFeeds() {
    const wanted = plainText($('feedSearch').value.trim());
    let found = false, heading = null;
    for (const item of $('organize').children) {
      if (item.tagName === 'H4') {
        heading = item;
        heading.hidden = !!wanted; // until one of its feeds shows it
      } else {
        item.hidden = !item.dataset.title.includes(wanted);
        if (!item.hidden) { found = true; if (heading) heading.hidden = false; }
      }
    }
    $('feedSearchNone').hidden = !wanted || found;
  }
  $('feedSearch').addEventListener('input', filterFeeds);

  async function showSettings() {
    document.body.classList.add('inSettings');
    $('settings').hidden = false;
    $('settingsMsg').textContent = '';
    renderPlaces();
    renderSettings();
    renderScreen();
    refreshWork().catch(() => {});
    watchRefresh();
  }

  // What the browser says about the screen, to tell why a layout does not fit on a given device
  function renderScreen() {
    const probe = document.createElement('div');
    probe.style.cssText = 'position:absolute;visibility:hidden;height:100dvh;width:1px';
    document.body.appendChild(probe);
    const dvh = Math.round(probe.getBoundingClientRect().height);
    probe.remove();
    const seen = window.visualViewport;
    $('screenInfo').textContent = 'Ventana ' + window.innerWidth + '×' + window.innerHeight + ', visible ' + (seen ? Math.round(seen.height) : '?') + ', dvh ' + dvh
      + ', página ' + document.documentElement.clientHeight + ', pantalla ' + screen.width + '×' + screen.height + ' (útil ' + screen.availHeight + '), usada ' + getComputedStyle(document.documentElement).getPropertyValue('--app-height') + '.';
  }

  let watching = 0;
  function watchRefresh() {
    clearTimeout(watching);
    watching = setTimeout(async () => {
      try {
        const before = state.unread;
        await loadState();
        if (state.refreshing || document.body.classList.contains('inSettings')) watchRefresh();
        if (before === 0 && state.unread > 0 && !items.length && list.view === 'unread') openList(list, true);
      } catch (err) { /* the next look will tell */ }
    }, 3000);
  }

  let editing = null, listIsStale = false;
  function editFeed(feed) {
    editing = feed;
    $('feedName').value = feed.title;
    const folder = state.folders.find(f => f.id === feed.folderId);
    $('feedFolder').value = folder ? folder.name : '';
    const styles = $('feedCss');
    styles.replaceChildren(new Option('Por defecto', ''), ...state.css.map(name => new Option(styleName(name), name)));
    styles.value = feed.css || '';
    $('feedAlways').checked = !!feed.alwaysFull;
    $('feedPaused').checked = !!feed.paused;
    $('feedInfo').textContent = feed.error ? feed.error : feed.lastSuccess ? 'Última lectura correcta: ' + feed.lastSuccess : '';
    $('feedError').textContent = '';
    $('feedDialog').showModal();
  }

  $('feedForm').addEventListener('submit', async e => {
    e.preventDefault();
    try {
      await post('/feed/edit', { id: editing.id, title: $('feedName').value, folder: $('feedFolder').value });
      await post('/feed/options', { id: editing.id, css: $('feedCss').value, alwaysFull: $('feedAlways').checked, paused: $('feedPaused').checked });
      $('feedDialog').close();
      await loadState();
    } catch (err) { quiet($('feedError'), err); }
  });
  $('feedCancel').addEventListener('click', () => $('feedDialog').close());
  $('feedDelete').addEventListener('click', async () => {
    if (!confirm('¿Quitar «' + editing.title + '» y todos sus artículos, favoritos incluidos? No se puede deshacer.')) return;
    try {
      await post('/feed/delete', { id: editing.id });
      $('feedDialog').close();
      await loadState();
    } catch (err) { quiet($('feedError'), err); }
  });

  $('hoursForm').addEventListener('submit', async e => {
    e.preventDefault();
    try { await post('/settings', { hours: Number($('hours').value) }); $('settingsMsg').textContent = 'Guardado.'; await loadState(); }
    catch (err) { quiet($('settingsMsg'), err); }
  });
  $('keepForm').addEventListener('submit', async e => {
    e.preventDefault();
    try { await post('/settings', { keepMonths: Number($('keepMonths').value) }); $('settingsMsg').textContent = 'Guardado.'; await loadState(); }
    catch (err) { quiet($('settingsMsg'), err); }
  });
  $('cleanNow').addEventListener('click', async () => {
    const months = Number($('keepMonths').value);
    try {
      const { count } = await post('/cleanup', { months, preview: true });
      if (!count) { $('keepInfo').textContent = 'No hay artículos leídos de más de ' + months + ' meses que borrar.'; return; }
      if (!confirm('¿Borrar ' + articles(count) + ' ya leídos, de más de ' + months + ' meses? Los favoritos y lo que está sin leer se quedan. No se puede deshacer.')) return;
      $('keepInfo').textContent = 'Borrando…';
      const done = await post('/cleanup', { months });
      listIsStale = true;
      await loadState();
      $('keepInfo').textContent = 'Borrados: ' + articles(done.count) + '. Quedan: ' + articles(state.articles) + '.';
    } catch (err) { quiet($('keepInfo'), err); }
  });
  $('refreshNow').addEventListener('click', async () => {
    try { await post('/refresh'); $('settingsMsg').textContent = 'Leyendo los feeds…'; watchRefresh(); }
    catch (err) { quiet($('settingsMsg'), err); }
  });
  $('opmlFile').addEventListener('change', async e => {
    const file = e.target.files[0];
    if (!file) return;
    $('settingsMsg').textContent = 'Importando…';
    try {
      const data = await api('/api/v1/reader/import', { method: 'POST', body: await file.text(), headers: { 'X-Anaquel': '1', 'Content-Type': 'text/xml' } });
      $('settingsMsg').textContent = data.added + ' feeds nuevos, ' + data.folders + ' carpetas nuevas' + (data.already ? ' (' + data.already + ' ya estaban o se repetían)' : '') + '. Leyéndolos ahora: puede tardar unos minutos.';
      await loadState();
      watchRefresh();
    } catch (err) { quiet($('settingsMsg'), err); }
    e.target.value = '';
  });
  $('addForm').addEventListener('submit', async e => {
    e.preventDefault();
    try {
      await post('/feed/add', { url: $('addUrl').value, folder: $('addFolder').value });
      $('addUrl').value = '';
      $('settingsMsg').textContent = 'Añadido. Leyéndolo ahora.';
      await loadState();
      watchRefresh();
    } catch (err) { quiet($('settingsMsg'), err); }
  });

  // ---- wiring ----

  $('placeUnread').addEventListener('click', () => { hidePlaces(); openList({ view: 'unread', feed: null, folder: null, title: 'Sin leer' }); });
  $('placeFavorites').addEventListener('click', () => { hidePlaces(); openList({ view: 'favorites', feed: null, folder: null, title: 'Favoritos' }); });
  $('placeSettings').addEventListener('click', showSettings);
  $('placeWork').addEventListener('click', async () => { await showSettings(); await refreshWork().catch(() => {}); $('settings').scrollTop = 0; });
  $('pdfProfile').addEventListener('change', async e => {
    try { await post('/settings', { pdfProfile: e.target.value }); $('settingsMsg').textContent = 'Guardado.'; await loadState(); }
    catch (err) { quiet($('settingsMsg'), err); }
  });
  $('settingsBack').addEventListener('click', () => {
    document.body.classList.remove('inSettings', 'placesHidden'); // back from the settings to the places they were opened from
    $('settings').hidden = true;
    clearTimeout(watching);
    renderPlaces();
    if (listIsStale) { listIsStale = false; openList(list); }
    else if (state.unread && !items.length) openList(list); else showPane('side');
  });
  // Searching: the articles found are a list like any other, so whatever is done with an article can be done with them
  const openSearch = text => openList({ view: 'all', feed: null, folder: null, q: text, title: '«' + text + '»' });
  $('findForm').addEventListener('submit', e => {
    e.preventDefault();
    const text = $('find').value.trim();
    if (!text) { openList({ view: 'unread', feed: null, folder: null, title: 'Sin leer' }); return; }
    $('find').blur(); // the phone's keyboard goes away
    hidePlaces();
    openSearch(text);
  });
  // On a phone «Lugares» goes to that pane; on a tablet on its side it brings the column of places back beside the list and the article
  $('toPlaces').addEventListener('click', () => {
    if (document.body.classList.contains('placesHidden') && getComputedStyle($('side')).display === 'none' && getComputedStyle($('reader')).display !== 'none') document.body.classList.remove('placesHidden');
    else showPane('side');
  });
  // On a phone «Más» is a sheet over a veil (lector.css): a tap on the veil lands on the details element itself, and closes it
  $('menu').addEventListener('click', e => { if (e.target === $('menu')) $('menu').open = false; });
  $('toList').addEventListener('click', () => showPane('list'));
  $('next').addEventListener('click', next);
  $('prev').addEventListener('click', prev);
  $('favorite').addEventListener('click', toggleFavorite);
  $('pdf').addEventListener('click', pdf);
  $('saveHtml').addEventListener('click', saveHtml);
  $('summarize').addEventListener('click', summarize);
  $('translate').addEventListener('click', translate);

  // The article out loud, with the device's voices, from what is on screen (the frame is of this origin, so its text and marks can be reached from here)
  function readAloud() {
    $('menu').open = false;
    if (!window.ScriniumSpeak || !article) return;
    if (ScriniumSpeak.speaking) { ScriniumSpeak.stop(); renderBar(); return; }
    const doc = $('frame').contentDocument;
    if (!doc || !doc.body) return;
    if (!ScriniumSpeak.start(doc, doc.body, article.showTranslated ? 'es' : null)) $('jobMsg').textContent = 'No hay nada que leer en voz alta.';
    renderBar();
  }
  $('readAloud').addEventListener('click', readAloud);

  // The audio of the video, to the podcasts: the server downloads it in the background and puts it at the end of «A continuación»
  $('listen').addEventListener('click', async () => {
    if (!article || !article.videoId) return;
    const shown = article;
    $('menu').open = false;
    try {
      await api('/api/v1/podcasts/video', { method: 'POST', body: JSON.stringify({ url: shown.link, title: shown.title }) });
      $('jobMsg').textContent = 'El servidor está bajando su audio; irá al final de «A continuación» en Podcasts.';
    } catch (err) { quiet($('jobMsg'), err); }
  });
  $('full').addEventListener('click', toggleFull);
  $('feedFull').addEventListener('click', setFeedFull);
  $('feedStyle').addEventListener('click', setFeedStyle);
  $('toggleRead').addEventListener('click', () => { $('menu').open = false; toggleRead(); });
  $('css').addEventListener('change', chooseCss);
  $('more').addEventListener('click', () => loadMore().catch(err => quiet($('listMsg'), err)));
  $('summaryClose').addEventListener('click', () => { $('summaryBox').hidden = true; });
  $('unreadOnly').addEventListener('change', e => openList(Object.assign({}, list, { view: e.target.checked ? 'unread' : 'all' }), 'list'));
  $('markAll').addEventListener('click', async () => {
    if (!confirm('¿Marcar como leídos los ' + total + ' artículos de «' + list.title + '»?')) return;
    try {
      await post('/read-all', { view: list.view, feed: list.feed === null ? '' : String(list.feed), folder: list.folder === null ? '' : String(list.folder), upTo: openedAt });
      await loadState();
      await openList(list);
    } catch (err) { quiet($('listMsg'), err); }
  });
  document.addEventListener('keydown', onKey);
  // A new look at the counts now and then, without disturbing what is being read
  setInterval(() => { if (!document.hidden) loadState().catch(() => {}); }, 120000);

  (async () => {
    try {
      const res = await fetch('/api/session', { credentials: 'same-origin' });
      session = await res.json();
      if (!session.authenticated) { location.replace('/?ir=lector'); return; }
      if (!session.reader) { document.body.textContent = 'Este servidor no tiene lector.'; return; }
      await loadState();
      refreshWork().then(data => { lastActive = data.active; if (data.active) watchWork(); }).catch(() => {});
      if (state.feedCount === 0) { showNothing(); await showSettings(); return; }
      // «Preguntar» cites articles with a link here: that one opens, on its own in the list
      const asked = new URLSearchParams(location.search), cited = asked.get('articulo'), words = (asked.get('buscar') || '').trim().slice(0, 200);
      // «Buscar» of the home page comes with its words, and maybe with one of the articles found
      if (words) {
        history.replaceState(null, '', '/lector');
        hidePlaces();
        await openSearch(words);
        const at = items.findIndex(i => String(i.id) === cited);
        if (at >= 0) await openArticle(at); else if (cited && /^\d+$/.test(cited)) await openCited(Number(cited));
        return;
      }
      if (cited && /^\d+$/.test(cited)) { history.replaceState(null, '', '/lector'); await openCited(Number(cited)); return; }
      await openList(list);
      if (state.refreshing) watchRefresh();
    } catch (err) { if (err.message !== 'login') $('listMsg').textContent = err.message; }
  })();
})();
