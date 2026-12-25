(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const el = (tag, className, text) => { const e = document.createElement(tag); if (className) e.className = className; if (text != null) e.textContent = text; return e; };
  const BASE = '/api/v1/podcasts';

  // Away from home without the VPN the server cannot be reached: the service worker (sw.js) then answers /state with its last copy («X-Scrinium-Cached»), and
  // what must not be lost (where each episode was left, what was heard) waits in this device until the server answers again
  // A request gives up after WAIT: away from home with mobile data, a request to the server's private address does not fail, it hangs until the phone gives up (a
  // minute or more), and everything waiting on it waited too. sw.js answers /state from its copy after 4 s, inside this time.
  let offline = false;
  const WAIT = 10000;
  const unreachable = () => { setOffline(true); const e = new Error('Sin conexión con Scrinium.'); e.offline = true; return e; };
  const api = async (path, options) => {
    // In airplane mode nothing is tried, except /state: sw.js has its copy, and it is the only way to it. A page opened again in the air (iOS closes the ones it
    // has asleep) gave up here, and showed an empty queue with all its audio still on the device
    if (navigator.onLine === false && path !== '/state') throw unreachable();
    const stop = new AbortController(), timer = setTimeout(() => stop.abort(), WAIT);
    let res;
    try { res = await fetch(BASE + path, Object.assign({ credentials: 'same-origin', headers: { 'X-Anaquel': '1', 'Content-Type': 'application/json' }, signal: stop.signal }, options)); }
    catch (err) { throw unreachable(); }
    finally { clearTimeout(timer); }
    if (res.status === 401) { location.replace('/?ir=podcasts'); throw new Error('login'); }
    setOffline(res.headers.get('X-Scrinium-Cached') === '1' || res.status === 503);
    const data = await res.json().catch(() => ({}));
    if (!res.ok) { const e = new Error(data.error || ('Error ' + res.status)); e.offline = res.status === 503; throw e; }
    return data;
  };
  const post = (path, body) => api(path, { method: 'POST', body: JSON.stringify(body || {}) });
  const say = text => { $('msg').textContent = text || ''; };
  const quiet = err => { if (err.message !== 'login') say(err.message); };

  function setOffline(value) {
    offline = value;
    $('offline').hidden = !value;
  }

  // ---- what this device keeps (localStorage: small things; the audio goes to the Cache Storage, see «the device») ----
  const stored = (key, fallback) => { try { const v = localStorage.getItem(key); return v == null ? fallback : JSON.parse(v); } catch (e) { return fallback; } };
  const store = (key, value) => { try { localStorage.setItem(key, JSON.stringify(value)); } catch (e) { /* private window or full: it was only a convenience */ } };
  const PENDING = 'scrinium-podcasts-pending', PLACES = 'scrinium-podcasts-places', FETCHED = 'scrinium-podcasts-fetched', LAST = 'scrinium-podcasts-last', LOG = 'scrinium-podcasts-log';

  // What happened to the player, for «Comprobar lo bajado»: what iOS does to a page away from home cannot be watched from anywhere else. Never titles nor addresses
  const note = what => store(LOG, stored(LOG, []).concat([[Date.now(), what]]).slice(-60));

  // Kept in this device first and then sent (only where an episode was left and what was heard: the rest needs the server). Kept first, so that what was heard
  // counts at once, also while the request is still on its way, and nothing waits for it: the player never does.
  function record(path, body) {
    const list = stored(PENDING, []).filter(p => !(path === '/progress' && p.path === '/progress' && p.body.id === body.id));
    list.push({ path, body, n: Date.now() + Math.random() });
    store(PENDING, list.slice(-300));
    return flush();
  }

  // One at a time, in order; what the server refuses (the episode is gone) is dropped, and without connection it stops until the next time
  let flushing = null;
  function flush() {
    if (!flushing) flushing = (async () => {
      for (;;) {
        const item = stored(PENDING, [])[0];
        if (!item) return;
        try { await post(item.path, item.body); }
        catch (err) { if (err.message === 'login') throw err; if (err.offline) return; }
        store(PENDING, stored(PENDING, []).filter(p => p.n !== item.n));
      }
    })().finally(() => { flushing = null; });
    return flushing;
  }

  // What was heard and the server may not know yet: still waiting to be sent, or sent so recently that a /state asked at the same time may not have it
  const heardHere = new Map();
  const heardOffline = () => {
    const heard = new Set();
    for (const p of stored(PENDING, [])) if (p.path === '/played') { if (p.body.played) heard.add(p.body.id); else heard.delete(p.body.id); } // undone: the last one counts
    for (const [id, when] of heardHere) if (Date.now() - when < 120000) heard.add(id); else heardHere.delete(id);
    return heard;
  };
  function keepPlace(id, position, duration) {
    const places = stored(PLACES, {});
    places[id] = { p: position, d: duration, t: Date.now() };
    for (const key of Object.keys(places)) if (Date.now() - places[key].t > 30 * 86400000) delete places[key];
    store(PLACES, places);
  }

  const SPEEDS = [0.8, 0.9, 1, 1.1, 1.2, 1.3, 1.4, 1.5, 1.6, 1.8, 2, 2.2, 2.5, 3];
  const speedName = s => String(s).replace('.', ',') + '×';

  let state = { podcasts: [], queue: [], speed: 1, hours: 2 };
  let stateFresh = false; // whether «state» is the server's own answer, and not its last copy nor the empty one above: only then may audio be removed from the device
  let tab = 'queue', podcastShown = null, shown = [], offset = 0;
  let current = null; // the episode in the player

  // ---- times ----
  const clock = seconds => {
    seconds = Math.max(0, Math.round(seconds || 0));
    const h = Math.floor(seconds / 3600), m = Math.floor(seconds / 60) % 60, s = seconds % 60;
    return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(s).padStart(2, '0');
  };
  const minutes = seconds => seconds >= 3600 ? Math.floor(seconds / 3600) + ' h ' + Math.round((seconds % 3600) / 60) + ' min' : Math.max(1, Math.round(seconds / 60)) + ' min';
  const day = ms => ms ? new Date(ms).toLocaleDateString('es-ES', { day: 'numeric', month: 'short', year: new Date(ms).getFullYear() === new Date().getFullYear() ? undefined : 'numeric' }) : '';

  const podcastOf = episode => state.podcasts.find(p => p.id === episode.podcastId);
  const speedFor = episode => { const p = episode && podcastOf(episode); return p && p.speed > 0 ? p.speed : state.speed; };

  // ---- state and lists ----
  async function loadState() {
    flush().catch(() => {}); // not waited for: what it has not sent yet is applied below
    const asked = Date.now();
    const answer = await api('/state');
    if (!Array.isArray(answer.queue) || !Array.isArray(answer.podcasts)) throw unreachable(); // something else answered (an airport's wifi): not an empty queue
    state = answer;
    stateFresh = !offline;
    // The server's answer (or its last copy), with what was heard and listened to here and has not reached it yet
    const heard = heardOffline(), places = stored(PLACES, {}), fetched = stored(FETCHED, 0);
    state.queue = state.queue.filter(e => !heard.has(e.id));
    for (const e of state.queue) { const place = places[e.id]; if (place && place.t > fetched) { e.position = place.p; if (place.d) e.duration = place.d; } }
    if (stateFresh) store(FETCHED, asked);
    syncDevice(); // offline it only reads what is on the device
    $('queueCount').textContent = state.queue.length || '';
    $('newCount').textContent = state.newCount || '';
    $('videoForm').hidden = $('videoHint').hidden = !state.canVideos;
    fillSpeeds($('generalSpeed'), state.speed, false);
    const hours = $('hours');
    if (!hours.options.length) for (const h of [1, 2, 3, 4, 6, 8, 12, 24]) hours.appendChild(new Option(h === 1 ? '1 hora' : h + ' horas', h));
    hours.value = String(state.hours);
    if (current) {
      const fresh = state.queue.find(e => e.id === current.id);
      if (fresh) current = Object.assign(fresh, { position: current.position });
      fillSpeeds($('speed'), speedFor(current), true, current);
    } else if (state.queue.length) {
      // Offline the server could not put what was being heard at the top: the page opens again on it, where it was left
      const last = offline && stored(LAST, 0);
      prepare(state.queue.find(e => e.id === last) || state.queue[0]);
    }
  }

  function fillSpeeds(select, value, short, episode) {
    select.replaceChildren();
    if (episode) {
      const p = podcastOf(episode);
      select.appendChild(new Option('General (' + speedName(state.speed) + ')', '0'));
      for (const s of SPEEDS) select.appendChild(new Option(speedName(s), String(s)));
      select.value = p && p.speed > 0 ? String(p.speed) : '0';
      if (select.value === '' && p) { select.appendChild(new Option(speedName(p.speed), String(p.speed))); select.value = String(p.speed); }
      return;
    }
    for (const s of SPEEDS) select.appendChild(new Option(speedName(s), String(s)));
    select.value = String(value);
    if (select.value === '') { select.appendChild(new Option(speedName(value), String(value))); select.value = String(value); }
  }

  async function show(which, podcast) {
    tab = which;
    podcastShown = podcast || null;
    offset = 0;
    say('');
    showSummary(); // only «A continuación» has one
    for (const b of document.querySelectorAll('#tabs button')) b.setAttribute('aria-current', String(b.dataset.tab === (podcast ? 'podcasts' : which)));
    $('settings').hidden = which !== 'settings';
    if (which === 'settings') deviceInfo();
    $('podcastList').hidden = which !== 'podcasts' || !!podcast;
    $('episodes').hidden = which === 'settings' || (which === 'podcasts' && !podcast);
    $('podcastHead').hidden = !podcast;
    $('more').hidden = true;
    $('title').textContent = podcast ? podcast.title : { queue: 'A continuación', new: 'Nuevos', podcasts: 'Podcasts', settings: 'Ajustes' }[which];
    $('title').hidden = !!podcast; // its page has its own big title, by the cover
    try {
      await loadState();
      if (which === 'queue') renderEpisodes(state.queue, false);
      else if (which === 'new') await loadEpisodes('/episodes');
      else if (which === 'podcasts' && podcast) { renderPodcastHead(); await loadEpisodes('/episodes?podcast=' + podcast.id); }
      else if (which === 'podcasts') renderPodcasts();
    } catch (err) { quiet(err); }
  }

  async function loadEpisodes(path, more) {
    const data = await api(path + (path.includes('?') ? '&' : '?') + 'offset=' + offset);
    renderEpisodes(data.episodes, more);
    $('more').hidden = !data.more;
    $('more').onclick = async () => { offset += data.episodes.length; try { await loadEpisodes(path, true); } catch (err) { quiet(err); } };
  }

  function renderPodcasts() {
    const box = $('podcastList');
    box.replaceChildren();
    if (!state.podcasts.length) { box.appendChild(el('li', 'empty', 'Todavía no hay podcasts. En «Ajustes», importa el OPML de Overcast o añade uno.')); return; }
    for (const p of state.podcasts) {
      const li = el('li', 'podcast');
      const img = el('img'); img.alt = ''; img.loading = 'lazy'; if (p.image) img.src = p.image;
      const text = el('div');
      text.appendChild(el('div', 'name', p.title));
      text.appendChild(el('div', 'where', [p.author, p.speed > 0 ? speedName(p.speed) : '', p.autoQueue ? 'a la cola' : '', p.error ? '⚠ ' + p.error : ''].filter(Boolean).join(' · ')));
      li.append(img, text, el('span', 'count', p.unplayed ? String(p.unplayed) : ''));
      li.addEventListener('click', () => show('podcasts', p));
      box.appendChild(li);
    }
  }

  function renderPodcastHead() {
    const p = state.podcasts.find(x => x.id === podcastShown.id) || podcastShown;
    podcastShown = p;
    $('podcastImage').src = p.image || '';
    $('podcastTitle').textContent = p.title;
    $('podcastAuthor').textContent = p.author || '';
    $('podcastError').textContent = p.error || '';
    const speed = $('podcastSpeed');
    speed.replaceChildren(new Option('General (' + speedName(state.speed) + ')', '0'), ...SPEEDS.map(s => new Option(speedName(s), String(s))));
    speed.value = p.speed > 0 ? String(p.speed) : '0';
    $('podcastAutoQueue').checked = p.autoQueue;
    $('podcastLink').hidden = !p.link;
    $('podcastLink').href = p.link || '#';
    $('podcastUnsubscribe').textContent = p.videos ? 'Borrar todos' : 'Darse de baja';
  }

  function renderEpisodes(list, more) {
    if (dragging) { dragging.again = true; return; } // not under the finger: once it lets go
    const box = $('episodes');
    if (!more) { box.replaceChildren(); shown = []; }
    shown = shown.concat(list);
    showSummary();
    if (!shown.length) {
      box.appendChild(el('li', 'empty', tab === 'queue' ? 'No hay nada en la cola. Añade episodios desde «Nuevos» o desde cada podcast.' : 'No hay episodios.'));
      return;
    }
    list.forEach(e => box.appendChild(renderEpisode(e)));
  }

  // Under the title in «A continuación»: how many and how long is left of all of them, at each podcast's speed
  function showSummary() {
    if (tab !== 'queue' || podcastShown || !shown.length) { $('summary').textContent = ''; return; }
    const left = shown.reduce((sum, e) => sum + Math.max(0, (e.duration || 0) - (e.position || 0)) / speedFor(e), 0);
    $('summary').textContent = (shown.length === 1 ? '1 episodio' : shown.length + ' episodios') + (left > 0 ? ' · ' + minutes(left) : '');
  }

  function renderEpisode(e) {
    const li = el('li', 'episode' + (e.played ? ' played' : '') + (current && current.id === e.id ? ' current' : ''));
    li.dataset.id = e.id;
    episodeOf.set(li, e);
    const under = el('span', 'under'), face = el('div', 'face');
    under.setAttribute('aria-hidden', 'true');
    li.append(under, face);
    const img = el('img'); img.alt = ''; img.loading = 'lazy'; if (e.image) img.src = e.image;
    const text = el('div');
    if (!podcastShown && e.podcast) text.appendChild(el('div', 'kicker', e.podcast));
    const name = el('div', 'name', e.title);
    name.title = 'Ver las notas del episodio';
    name.addEventListener('click', () => toggleNotes(li, e));
    text.appendChild(name);
    const left = e.duration && e.position > 0 ? 'quedan ' + minutes(e.duration - e.position) : e.duration ? minutes(e.duration) : '';
    text.appendChild(el('div', 'where', [day(e.published), left].filter(Boolean).join(' · ')));
    if (e.duration && e.position > 0 && !e.played) { const bar = el('div', 'bar'), fill = el('i'); fill.style.width = Math.min(100, 100 * e.position / e.duration) + '%'; bar.appendChild(fill); text.appendChild(bar); }
    if (e.state === 'pending' || e.state === 'running') text.appendChild(el('div', 'where', e.state === 'running' ? 'Bajando el audio…' : e.error ? 'En espera: ' + e.error : 'En espera de bajar el audio'));
    if (e.state === 'failed') text.appendChild(el('div', 'bad', 'No se pudo bajar: ' + e.error));
    text.appendChild(el('div', 'where device', deviceLabel(e.id)));
    face.append(img, text);
    if (tab === 'queue' && e.state === 'ready') face.appendChild(grip(li, e));

    const actions = el('div', 'actions');
    const button = (label, action, title, className) => { const b = el('button', className || '', label); b.type = 'button'; if (title) b.title = title; b.addEventListener('click', ev => { ev.stopPropagation(); action(); }); actions.appendChild(b); return b; };
    if (e.state === 'ready') {
      button('▶ Escuchar', () => playEpisode(e, true), '', 'primary');
      if (tab === 'queue') {
        button('Quitar', () => act('/queue', { id: e.id, where: 'remove' }), 'Quitar de la cola');
      } else if (e.queued) button('Quitar de la cola', () => act('/queue', { id: e.id, where: 'remove' }));
      else {
        button('A continuación', () => act('/queue', { id: e.id, where: 'next' }, 'Sonará después del que está arriba de la cola.'), 'Después del que suena');
        button('Al final', () => act('/queue', { id: e.id, where: 'end' }, 'Al final de la cola.'), 'Al final de la cola');
      }
      button(e.played ? 'No escuchado' : 'Escuchado', () => act('/played', { id: e.id, played: !e.played }));
    }
    if (e.state === 'ready' && state.canTranscribe) {
      const b = button('', () => askTranscript(e), '', 'transcribe');
      text.appendChild(el('div', 'where transcript'));
      showTranscript(li, e, b);
    }
    if (e.state === 'failed') button('Reintentar', () => act('/video/retry', { id: e.id }));
    if (e.video && e.state !== 'running') button('Borrar', () => { if (confirm('¿Borrar el audio de «' + e.title + '»?')) act('/video/delete', { id: e.id }); });
    if (e.link) { const a = el('a', 'button', e.video ? 'YouTube' : 'Web'); a.href = e.link; a.target = '_blank'; a.rel = 'noopener noreferrer'; a.style.padding = '.35em .7em'; a.style.fontSize = '.85rem'; actions.appendChild(a); }
    face.appendChild(actions);
    if (e.state === 'ready') swipe(li, face, under, e);
    return li;
  }

  // ---- transcribing: the server listens and leaves the text in the Inbox ----
  const episodeOf = new WeakMap(); // row → its episode
  const busy = e => e.transcript === 'pending' || e.transcript === 'running';

  function showTranscript(li, e, b) {
    b = b || li.querySelector('.transcribe');
    const line = li.querySelector('.transcript');
    if (!b || !line) return;
    b.textContent = busy(e) ? 'No transcribir' : e.transcript === 'done' ? 'Transcribir otra vez' : 'Transcribir';
    b.title = busy(e) ? 'Cancelar su transcripción' : 'Pasar su audio a texto y dejarlo en el Inbox';
    line.classList.toggle('wrong', e.transcript === 'failed');
    line.textContent = e.transcript === 'running' ? (e.transcriptProgress || 'Transcripción en cola')
      : e.transcript === 'pending' ? (e.transcriptError ? 'Se volverá a intentar transcribir: ' + e.transcriptError : 'Transcripción en cola')
      : e.transcript === 'done' ? '✓ Transcrito, en el Inbox'
      : e.transcript === 'failed' ? 'No se pudo transcribir: ' + e.transcriptError : '';
  }

  async function askTranscript(e) {
    const cancel = busy(e);
    if (e.transcript === 'done' && !confirm('«' + e.title + '» ya se transcribió. ¿Transcribirlo otra vez?')) return;
    try { await post(cancel ? '/transcribe/cancel' : '/transcribe', { id: e.id }); } catch (err) { quiet(err); return; }
    Object.assign(e, { transcript: cancel ? '' : 'pending', transcriptError: '', transcriptProgress: '' });
    for (const li of document.querySelectorAll('.episode[data-id="' + e.id + '"]')) { const row = episodeOf.get(li); Object.assign(row, { transcript: e.transcript, transcriptError: '', transcriptProgress: '' }); showTranscript(li, row); }
    if (!cancel) toast('Se transcribe en el servidor; el texto quedará en el Inbox.');
  }

  // Every few seconds, only while the list in view has one waiting or under way
  let following = false;
  async function followTranscripts() {
    const rows = [...document.querySelectorAll('.episode')].filter(li => episodeOf.has(li) && busy(episodeOf.get(li)));
    if (following || !rows.length || offline || document.visibilityState === 'hidden') return;
    following = true;
    try {
      const now = new Map((await api('/transcripts')).transcripts.map(t => [t.id, t]));
      for (const li of rows) {
        const e = episodeOf.get(li), t = now.get(e.id);
        if (t) Object.assign(e, { transcript: t.state, transcriptError: t.error, transcriptProgress: t.progress });
        else { // it has ended: how, its episode says
          const ended = (await api('/episode?id=' + e.id)).episode;
          Object.assign(e, { transcript: ended.transcript, transcriptError: ended.transcriptError, transcriptProgress: '' });
        }
        showTranscript(li, e);
      }
    } catch (err) { /* the next time */ } finally { following = false; }
  }
  setInterval(followTranscripts, 5000);

  // ---- with a finger: to the right, to the end of the queue (one already in it, after the one that is on); to the left, heard (or not heard again) ----
  const inQueue = e => tab === 'queue' || e.queued;
  function swipe(li, face, under, e) {
    let held = false, moved = false, x0 = 0, y0 = 0, dx = 0;
    const place = (x, ease) => { face.style.transition = ease ? 'transform .18s' : 'none'; face.style.transform = x ? 'translateX(' + x + 'px)' : ''; };
    const toRight = !(tab === 'queue' && state.queue[0] && state.queue[0].id === e.id); // the first one is not after anything
    li.addEventListener('click', ev => { if (moved) { ev.preventDefault(); ev.stopPropagation(); } }, true); // the click of the same touch
    face.addEventListener('pointerdown', ev => {
      moved = false;
      // Not from the very edge (the system's «back»), nor on what has a gesture of its own
      held = ev.isPrimary && ev.pointerType !== 'mouse' && !dragging && ev.clientX > 24 && !ev.target.closest('.grip, .notes');
      x0 = ev.clientX; y0 = ev.clientY; dx = 0;
    });
    face.addEventListener('pointermove', ev => {
      if (!held || !ev.isPrimary) return;
      const d = ev.clientX - x0;
      if (!moved) {
        if (Math.abs(d) < 12 || Math.abs(ev.clientY - y0) > Math.abs(d)) return;
        moved = true;
        try { face.setPointerCapture(ev.pointerId); } catch (err) { /* it has ended */ }
      }
      dx = Math.max(-190, Math.min(toRight ? 190 : 0, d));
      under.className = 'under ' + (dx > 0 ? 'right' : 'left') + (Math.abs(dx) > 96 ? ' armed' : '');
      under.textContent = dx > 0 ? (inQueue(e) ? 'Después' : 'Al final') : e.played ? 'No escuchado' : 'Escuchado';
      place(dx, false);
    });
    const end = cancelled => {
      if (!held) return;
      held = false;
      const d = cancelled ? 0 : dx;
      place(0, true);
      setTimeout(() => { moved = false; under.className = 'under'; }, 200);
      if (d > 96) swipedRight(li, e); else if (d < -96) swipedHeard(li, e);
    };
    face.addEventListener('pointerup', ev => { if (ev.isPrimary) end(false); });
    face.addEventListener('pointercancel', ev => { if (ev.isPrimary) end(true); });
  }

  async function swipedRight(li, e) {
    const moves = inQueue(e);
    try { await post('/queue', { id: e.id, where: moves ? 'next' : 'end' }); } catch (err) { quiet(err); return; }
    toast(moves ? 'Sonará después del que está arriba de la cola.' : 'Al final de la cola.');
    await swiped(li, e, { queued: true, played: false });
  }

  async function swipedHeard(li, e) {
    const played = !e.played, at = state.queue.findIndex(x => x.id === e.id);
    const before = at >= 0 && state.queue[at + 1] ? state.queue[at + 1].id : null;
    const playing = current && current.id === e.id;
    const position = playing && audio.dataset.id === String(e.id) && pendingSeek == null ? audio.currentTime : e.position || 0;
    if (played) {
      // «Escuchado» forgets where it was and takes it out of the queue: a finger that slipped gets both back
      heardHere.set(e.id, Date.now());
      toast('Marcado como escuchado', async () => {
        heardHere.delete(e.id);
        keepPlace(e.id, position, e.duration || 0);
        try {
          record('/played', { id: e.id, played: false });
          await record('/progress', { id: e.id, position, duration: e.duration || 0 });
          if (at >= 0) await post('/queue/place', { id: e.id, before });
          await refreshView();
          const back = playing && audio.paused && state.queue.find(x => x.id === e.id);
          if (back) prepare(back); // in the player again, stopped where it was
        } catch (err) { quiet(err); }
      });
    } else heardHere.delete(e.id);
    const sent = record('/played', { id: e.id, played }).catch(() => {});
    if (played) { state.queue = state.queue.filter(x => x.id !== e.id); if (playing) stopCurrent(); }
    if (tab !== 'queue') await sent;
    await swiped(li, e, { played, queued: false });
  }

  // The list stays where it is (a long one, with more pages asked for, must not start again from the top): only this row changes or goes
  async function swiped(li, e, change) {
    if (tab === 'queue') { await refreshView(); return; }
    if (li.isConnected) {
      if (tab === 'new') {
        li.remove();
        shown = shown.filter(x => x.id !== e.id);
        offset--; // the pages that follow have moved up by one
        if (!shown.length) { await refreshView(); return; }
      } else { Object.assign(e, change); li.replaceWith(renderEpisode(e)); }
    }
    try { await loadState(); } catch (err) { quiet(err); }
  }

  function toast(text, undo) {
    clearTimeout(toast.timer);
    $('toastText').textContent = text;
    $('toastUndo').hidden = !undo;
    $('toastUndo').onclick = () => { $('toast').hidden = true; if (undo) undo(); };
    $('toast').hidden = false;
    toast.timer = setTimeout(() => { $('toast').hidden = true; }, 7000);
  }

  // ---- the queue, put in order with a finger (or the mouse) on the grip of each row: elsewhere the finger scrolls. With the keyboard, the arrows ----
  let dragging = null;

  function grip(li, e) {
    const b = el('button', 'grip');
    b.type = 'button';
    b.title = 'Arrastra para cambiarlo de sitio (o flechas ↑ y ↓)';
    b.setAttribute('aria-label', 'Mover «' + e.title + '»: arrastra, o flechas arriba y abajo');
    b.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 8h14M5 12h14M5 16h14"/></svg>';
    b.addEventListener('keydown', async ev => {
      if (ev.key !== 'ArrowUp' && ev.key !== 'ArrowDown') return;
      ev.preventDefault();
      ev.stopPropagation();
      await act('/queue/move', { id: e.id, by: ev.key === 'ArrowUp' ? -1 : 1 });
      const again = document.querySelector('.episode[data-id="' + e.id + '"] .grip');
      if (again) again.focus();
    });
    b.addEventListener('contextmenu', ev => ev.preventDefault());
    b.addEventListener('pointerdown', ev => {
      if (dragging || !ev.isPrimary || ev.button !== 0) return;
      try { b.setPointerCapture(ev.pointerId); } catch (err) { return; }
      dragging = { li, id: ev.pointerId, y: ev.clientY, base: ev.clientY + scrollY - li.offsetTop, before: order(), again: false };
      li.classList.add('dragging');
      dragging.frame = requestAnimationFrame(scrollWhileDragging);
    });
    b.addEventListener('pointermove', ev => { if (dragging && dragging.li === li && ev.pointerId === dragging.id) { dragging.y = ev.clientY; dragTo(); } });
    const end = cancelled => ev => { if (dragging && dragging.li === li && ev.pointerId === dragging.id) drop(e, cancelled); };
    b.addEventListener('pointerup', end(false));
    b.addEventListener('pointercancel', end(true));
    b.addEventListener('lostpointercapture', end(true)); // after pointerup there is nothing left to do here
    return b;
  }

  const order = () => [...$('episodes').querySelectorAll('.episode')].map(li => Number(li.dataset.id));

  // The others move out of its way; the one held stays in its place of the page (moving it would end the gesture) and only its drawing follows the finger
  function dragTo() {
    const li = dragging.li, box = $('episodes'), want = dragging.y + scrollY - dragging.base;
    for (let next; (next = li.nextElementSibling) && want + li.offsetHeight > next.offsetTop + next.offsetHeight / 2;) box.insertBefore(next, li);
    for (let prev; (prev = li.previousElementSibling) && want < prev.offsetTop + prev.offsetHeight / 2;) li.after(prev);
    li.style.transform = 'translateY(' + (want - li.offsetTop) + 'px)';
  }

  function scrollWhileDragging() {
    if (!dragging) return;
    const top = $('top').getBoundingClientRect().bottom + 60, bottom = innerHeight - parseFloat(getComputedStyle(document.body).paddingBottom) - 60;
    const by = dragging.y < top ? -Math.min(14, (top - dragging.y) / 5) : dragging.y > bottom ? Math.min(14, (dragging.y - bottom) / 5) : 0;
    if (by) { scrollBy(0, by); dragTo(); }
    dragging.frame = requestAnimationFrame(scrollWhileDragging);
  }

  async function drop(e, cancelled) {
    const was = dragging, now = order();
    cancelAnimationFrame(was.frame);
    dragging = null;
    was.li.classList.remove('dragging');
    was.li.style.transform = '';
    const changed = !cancelled && now.join() !== was.before.join();
    if (changed) {
      const rank = new Map(now.map((id, i) => [id, i]));
      state.queue.sort((a, b) => (rank.has(a.id) ? rank.get(a.id) : 1e6) - (rank.has(b.id) ? rank.get(b.id) : 1e6)); // at once: what plays next comes from here
    }
    if (tab === 'queue' && (changed || cancelled || was.again)) renderEpisodes(state.queue, false);
    if (!changed) return;
    const after = now[now.indexOf(e.id) + 1];
    try { await post('/queue/place', { id: e.id, before: after === undefined ? null : after }); }
    catch (err) { quiet(err); }
    // Also when it went well: a /state asked before it may have brought the old order meanwhile
    try { await loadState(); if (tab === 'queue') renderEpisodes(state.queue, false); } catch (err) { /* said already */ }
  }

  async function toggleNotes(li, e) {
    const open = li.querySelector('.notes');
    if (open) { open.remove(); return; }
    try {
      const data = await api('/episode?id=' + e.id);
      li.querySelector('.face').appendChild(el('div', 'notes', data.description || 'Este episodio no trae notas.'));
    } catch (err) { quiet(err); }
  }

  async function act(path, body, note) {
    try {
      if (path === '/played') { if (!body.played) heardHere.delete(body.id); record(path, body).catch(() => {}); } else await post(path, body);
      if (note) say(note);
      if (current && body.id === current.id && path === '/played' && body.played) { stopCurrent(); }
      await refreshView();
    } catch (err) { quiet(err); }
  }

  async function refreshView() {
    const keep = $('msg').textContent;
    await show(tab, podcastShown);
    say(keep);
  }

  // ---- the player ----
  const audio = $('audio');
  audio.preservesPitch = true;
  let pendingSeek = null, lastSaved = 0;

  function prepare(episode) {
    current = episode;
    $('player').hidden = false;
    $('playerTitle').textContent = episode.title;
    $('playerPodcast').textContent = episode.podcast || '';
    $('playerImage').src = episode.image || '';
    fillSpeeds($('speed'), speedFor(episode), true, episode);
    $('seek').max = String(Math.round(episode.duration || 0));
    $('seek').value = String(Math.round(episode.position || 0));
    showTime(episode.position || 0, episode.duration || 0);
    audio.removeAttribute('src'); // loaded when it is played, not before: nothing goes over the network for a paused bar
    audio.dataset.id = '';
    playButton();
    for (const li of document.querySelectorAll('.episode')) li.classList.toggle('current', li.dataset.id === String(episode.id));
  }

  // Nothing is awaited before play(): Safari only lets a tap start the sound if play() follows it at once, and with the screen locked iOS puts the page to sleep
  // as soon as nothing sounds, so whatever waited for the server (which away from home may hang for a minute) never got to play
  function playEpisode(episode, fromList) {
    if (!episode.audio) { say('Su audio todavía no está listo.'); return; }
    if (current && current.id !== episode.id) saveProgress(true);
    if (!current || current.id !== episode.id) prepare(episode);
    const loaded = audio.dataset.id === String(episode.id);
    load();
    applySpeed();
    store(LAST, episode.id);
    if (loaded) watchStart();
    audio.play().then(() => {
      if (fromList && !offline) post('/queue', { id: episode.id, where: 'top' }).then(() => loadState()).then(() => { if (tab === 'queue') renderEpisodes(state.queue, false); }).catch(quiet);
    }, err => { if (err && err.name !== 'AbortError') note('no arranca: ' + err.name); if (err && err.name !== 'AbortError') say('No se pudo reproducir: ' + err.message); });
  }

  // The source is set at the last moment, and where it was left is applied once the browser knows the length
  function load() {
    if (audio.dataset.id === String(current.id)) return;
    dropBlob();
    const kept = playsFromDevice(current.id);
    audio.src = kept ? keyOf(current.id) : current.audio;
    audio.dataset.id = String(current.id);
    audio.dataset.source = kept ? 'device' : 'web';
    const from = current.position || 0;
    pendingSeek = from > 5 && (!current.duration || from < current.duration - 10) ? from - 2 : null;
    setMetadata();
  }

  // After a long pause iOS may have let go of what the player had loaded: play() is accepted and nothing moves. Then the source is put again, once, where it was.
  let watching = 0;
  function watchStart() {
    clearTimeout(watching);
    const id = current.id, from = audio.currentTime, source = audio.dataset.source;
    if (source === 'web') return; // the network may just be slow
    watching = setTimeout(() => {
      if (!current || current.id !== id || audio.paused || audio.dataset.source !== source || audio.currentTime !== from) return;
      note('no avanzaba: se carga otra vez');
      audio.dataset.id = '';
      load();
      applySpeed();
      audio.play().catch(err => note('no arranca: ' + err.name));
    }, 4000);
  }

  // When the device's copy does not play (sw.js not answering, say), the same file straight from the Cache Storage, and then the podcast's web (reachable with
  // mobile data even without the VPN). The element was started by a tap already, so it may go on without another one
  let blobUrl = null;
  const dropBlob = () => { if (blobUrl) { URL.revokeObjectURL(blobUrl); blobUrl = null; } };
  const SOURCES = { device: 'desde el dispositivo', blob: 'desde el dispositivo, sin el service worker', web: 'desde la web del podcast' };
  function describeError() {
    const e = audio.error;
    const what = !e ? 'error' : { 1: 'cancelado', 2: 'fallo de red', 3: 'no se pudo descodificar', 4: 'formato o dirección no admitidos' }[e.code] || 'error ' + e.code;
    return what + (e && e.message ? ' («' + e.message + '»)' : '');
  }
  async function playFromElsewhere() {
    const episode = current, from = audio.dataset.source, at = pendingSeek != null ? pendingSeek : audio.currentTime || episode.position || 0, problem = describeError() + ', ' + SOURCES[from];
    const restart = (src, source) => {
      audio.src = src;
      audio.dataset.source = source;
      pendingSeek = at > 5 ? at : null;
      audio.play().catch(() => {});
      say('No sonaba (' + problem + '); ahora ' + SOURCES[source] + '.');
    };
    if (from === 'device') {
      try {
        const saved = await (await caches.open(AUDIO_CACHE)).match(keyOf(episode.id));
        const blob = saved && await saved.blob();
        if (blob && blob.size > 0 && current === episode) { dropBlob(); blobUrl = URL.createObjectURL(blob); restart(blobUrl, 'blob'); return; }
      } catch (err) { /* on to the web */ }
    }
    if (current !== episode) return;
    if (from !== 'web' && episode.audio && (/^https?:/i.test(episode.audio) ? navigator.onLine !== false : !offline)) { dropBlob(); restart(episode.audio, 'web'); return; }
    say(offline || navigator.onLine === false ? 'Sin conexión, y este episodio no suena desde el dispositivo (' + problem + ').' : 'No se pudo cargar el audio de este episodio (' + problem + ').');
  }

  function applySpeed() {
    const speed = speedFor(current);
    audio.defaultPlaybackRate = speed; // Safari goes back to this one with every new source
    audio.playbackRate = speed;
    audio.preservesPitch = true;
  }

  audio.addEventListener('loadedmetadata', () => {
    if (pendingSeek != null) { audio.currentTime = pendingSeek; pendingSeek = null; }
    applySpeed();
    if (isFinite(audio.duration)) { $('seek').max = String(Math.round(audio.duration)); current.duration = audio.duration; }
  });
  audio.addEventListener('play', () => { applySpeed(); playButton(); note('suena'); });
  audio.addEventListener('pause', () => { playButton(); saveProgress(true); note('pausa'); });
  audio.addEventListener('timeupdate', () => {
    if (!current || audio.dataset.id !== String(current.id)) return;
    if (pendingSeek != null) return; // a new source starts at 0 before it is taken to where it was left: that 0 is not a place
    current.position = audio.currentTime;
    if (!seeking) $('seek').value = String(Math.round(audio.currentTime));
    showTime(audio.currentTime, audio.duration || current.duration);
    if (Date.now() - lastSaved > 15000) saveProgress(false);
    if ('mediaSession' in navigator && navigator.mediaSession.setPositionState && isFinite(audio.duration))
      try { navigator.mediaSession.setPositionState({ duration: audio.duration, playbackRate: audio.playbackRate, position: Math.min(audio.currentTime, audio.duration) }); } catch (e) { /* not every browser takes it */ }
  });
  audio.addEventListener('ended', () => { if (current) playNext(current, true); });
  audio.addEventListener('error', () => {
    if (!audio.getAttribute('src') || !current) return;
    note(describeError() + (audio.paused ? ' (en pausa)' : ''));
    if (audio.paused) audio.dataset.id = ''; // lost while paused: nobody asked for sound now, the next play loads it again
    else playFromElsewhere();
  });

  // The next one starts here and now, from the queue this page has: with the screen locked, iOS stops the page soon after the sound does, and a request to the
  // server first (which away from home may hang) meant the next one never came, or the one that ended played again. The server hears of it afterwards.
  function playNext(done, heard) {
    const at = state.queue.findIndex(e => e.id === done.id);
    const after = at < 0 ? state.queue : state.queue.slice(at + 1).concat(state.queue.slice(0, at));
    const next = after.find(e => e.id !== done.id && e.state === 'ready' && e.audio);
    if (!heard) saveProgress(true); // before prepare(), while «current» is still the one left
    else {
      heardHere.set(done.id, Date.now());
      state.queue = state.queue.filter(e => e.id !== done.id);
      const places = stored(PLACES, {}); delete places[done.id]; store(PLACES, places);
    }
    if (next) { prepare(next); playEpisode(next, false); } else stopCurrent();
    $('queueCount').textContent = state.queue.length || '';
    if (tab === 'queue') renderEpisodes(state.queue, false);
    if (heard) record('/played', { id: done.id, played: true }).catch(() => {});
    setTimeout(() => loadState().then(() => { if (tab === 'queue') renderEpisodes(state.queue, false); }).catch(() => {}), 1000);
  }

  function stopCurrent() {
    audio.pause();
    audio.removeAttribute('src');
    audio.dataset.id = '';
    current = null;
    $('player').hidden = true;
    document.body.classList.remove('playerOpen');
    if (state.queue.length) prepare(state.queue[0]);
  }

  function showTime(at, length) {
    const speed = current ? speedFor(current) : 1;
    $('playerTime').textContent = clock(at) + ' / ' + clock(length) + (length ? ' · quedan ' + clock((length - at) / speed) : '');
  }

  function playButton() {
    const playing = !audio.paused && !audio.ended;
    $('play').dataset.playing = String(playing); // podcasts.css shows the pause or the play icon
    $('play').setAttribute('aria-label', playing ? 'Pausar' : 'Reproducir');
  }

  async function saveProgress(force) {
    if (!current || audio.dataset.id !== String(current.id)) return;
    if (!force && audio.paused) return;
    if (pendingSeek != null) return; // the new source is still at 0, not where it was left
    lastSaved = Date.now();
    const duration = isFinite(audio.duration) ? audio.duration : 0;
    keepPlace(current.id, audio.currentTime, duration);
    try { await record('/progress', { id: current.id, position: audio.currentTime, duration }); } catch (err) { /* the next one will do */ }
  }

  // ---- the device: the queue's audio kept here to listen without connection ----
  // Each episode of the queue is fetched whole through the server (/offline: most podcast sites do not let a page read their files) into the Cache Storage, under
  // /podcasts-offline/ID, which sw.js serves with ranges; what leaves the queue is removed. Per device, on by default (KEEP).
  const AUDIO_CACHE = 'scrinium-podcasts-audio-1', KEEP = 'scrinium-podcasts-keep';
  const keyOf = id => '/podcasts-offline/' + id;
  const deviceWorks = 'caches' in window && window.isSecureContext && 'serviceWorker' in navigator;
  let keepOnDevice = stored(KEEP, true);
  const onDevice = new Set(), failedOnDevice = new Map();
  const downloading = { id: null, done: 0, total: 0 };
  let syncing = false, syncAgain = false, shownAt = 0;

  const playsFromDevice = id => deviceWorks && onDevice.has(id) && !!navigator.serviceWorker.controller;

  function deviceLabel(id) {
    if (downloading.id === id) return '⬇ Bajando al dispositivo' + (downloading.total ? ' ' + Math.floor(100 * downloading.done / downloading.total) + ' %' : '… ' + (downloading.done / 1048576).toFixed(0) + ' MB');
    if (onDevice.has(id)) return '✓ En el dispositivo';
    if (failedOnDevice.has(id)) return 'No se pudo bajar al dispositivo: ' + failedOnDevice.get(id);
    return '';
  }

  function showDevice() {
    shownAt = Date.now();
    for (const li of document.querySelectorAll('.episode')) {
      const box = li.querySelector('.device');
      if (box) box.textContent = deviceLabel(Number(li.dataset.id));
    }
    if (!$('settings').hidden) deviceInfo();
  }

  async function knownOnDevice(cache) {
    onDevice.clear();
    for (const request of await cache.keys()) { const id = Number(new URL(request.url).pathname.split('/').pop()); if (id) onDevice.add(id); }
  }

  async function syncDevice() {
    if (!deviceWorks) return;
    if (syncing) { syncAgain = true; return; }
    syncing = true;
    try {
      const cache = await caches.open(AUDIO_CACHE);
      await knownOnDevice(cache);
      showDevice();
      if (offline || !stateFresh) return; // the queue in view is the last copy, or none yet: nothing is removed nor fetched
      const wanted = keepOnDevice ? new Set(state.queue.filter(e => e.state === 'ready').map(e => e.id)) : new Set();
      for (const id of [...onDevice]) {
        if (wanted.has(id) || (current && current.id === id && !audio.paused && playsFromDevice(id))) continue;
        await cache.delete(keyOf(id));
        onDevice.delete(id);
      }
      for (const e of state.queue) {
        if (!wanted.has(e.id) || onDevice.has(e.id) || failedOnDevice.has(e.id)) continue;
        await download(cache, e);
        if (offline) break;
      }
    } catch (err) { /* no storage here (a private window): the episodes play from the web as before */ }
    finally {
      syncing = false;
      downloading.id = null;
      showDevice();
      if (syncAgain) { syncAgain = false; syncDevice(); }
    }
  }

  async function download(cache, e) {
    Object.assign(downloading, { id: e.id, done: 0, total: 0 });
    showDevice();
    let res;
    const stop = new AbortController(), timer = setTimeout(() => stop.abort(), 20000); // until the answer starts; the file itself may take long
    try { res = await fetch(BASE + '/offline?id=' + e.id, { credentials: 'same-origin', headers: { 'X-Anaquel': '1' }, signal: stop.signal }); }
    catch (err) { setOffline(true); return; }
    finally { clearTimeout(timer); }
    if (!res.ok) { const data = await res.json().catch(() => ({})); failedOnDevice.set(e.id, data.error || 'error ' + res.status); return; }
    downloading.total = Number(res.headers.get('Content-Length')) || 0;
    const counter = new TransformStream({ transform(chunk, controller) { downloading.done += chunk.byteLength; if (Date.now() - shownAt > 1000) showDevice(); controller.enqueue(chunk); } });
    try {
      await cache.put(keyOf(e.id), new Response(res.body.pipeThrough(counter), { headers: { 'Content-Type': res.headers.get('Content-Type') || 'audio/mpeg' } }));
      onDevice.add(e.id);
    } catch (err) {
      // A cut connection is tried again the next time the list is loaded; a full device, not until the page is opened again
      if (err && err.name === 'QuotaExceededError') failedOnDevice.set(e.id, 'no queda sitio.');
      await cache.delete(keyOf(e.id)).catch(() => {});
    }
  }

  async function deviceInfo() {
    const box = $('deviceInfo');
    if (!deviceWorks) { box.textContent = 'Este navegador no deja guardar audio (hace falta HTTPS).'; $('keepOnDevice').disabled = $('clearDevice').disabled = true; return; }
    let text = onDevice.size === 1 ? '1 episodio en el dispositivo' : onDevice.size + ' episodios en el dispositivo';
    try { const e = await navigator.storage.estimate(); if (e && e.usage != null) text += ' · ' + (e.usage / 1048576).toFixed(0) + ' MB usados' + (e.quota ? ' de ' + (e.quota / 1073741824).toFixed(1) + ' GB' : ''); } catch (err) { /* not told */ }
    // Without this the system may delete it all when space runs short, and a page can only ask for it
    try { if (navigator.storage.persisted) text += await navigator.storage.persisted() ? ' · protegidos: el sistema no los borra por su cuenta' : ' · sin proteger: el sistema podría borrarlos si le falta sitio'; } catch (err) { /* not told */ }
    box.textContent = text + '.';
  }

  if (deviceWorks) {
    navigator.serviceWorker.register('/sw.js').catch(() => {});
    // Without this the browser may delete the stored audio when space runs short
    if (navigator.storage && navigator.storage.persist) navigator.storage.persist().catch(() => {});
  }
  window.addEventListener('online', () => { failedOnDevice.clear(); loadState().catch(() => {}); });

  function setMetadata() {
    if (!('mediaSession' in navigator) || !current) return;
    const artwork = current.image ? [{ src: current.image, sizes: '512x512' }] : [];
    navigator.mediaSession.metadata = new MediaMetadata({ title: current.title, artist: current.podcast, album: 'Scrinium', artwork });
  }

  const skip = seconds => { if (!current) return; if (audio.dataset.id !== String(current.id)) { load(); } audio.currentTime = Math.max(0, Math.min((audio.duration || Infinity) - 1, audio.currentTime + seconds)); };
  const toggle = () => { if (!current) return; if (audio.paused) playEpisode(current, false); else audio.pause(); };

  if ('mediaSession' in navigator) {
    const handlers = {
      play: () => playEpisode(current, false), pause: () => audio.pause(),
      seekbackward: d => skip(-(d && d.seekOffset || 15)), seekforward: d => skip(d && d.seekOffset || 30),
      seekto: d => { if (d && d.seekTime != null) audio.currentTime = d.seekTime; },
      nexttrack: () => { if (current) playNext(current, false); },
    };
    const listen = () => { for (const [action, handler] of Object.entries(handlers)) try { navigator.mediaSession.setActionHandler(action, handler); } catch (e) { /* not supported here */ } };
    listen();
    audio.addEventListener('playing', listen); // iOS may forget them when another app took the sound in between: the AirPods and the lock screen then do nothing
  }

  // Calls and other interruptions (Safari 16.4+, the Audio Session API): «playback» asks iOS to treat this as an audio app's sound rather than a page's, which
  // can be mixed and lowered under other sound; and when the session is interrupted the episode is paused here too, and goes on afterwards if it was playing,
  // as a podcast app does after a call. Siri reading a message only lowers other sound, and tells a page nothing: that one cannot be caught.
  const session = navigator.audioSession;
  let playingAt = 0, resumeFrom = 0;
  audio.addEventListener('timeupdate', () => { if (!audio.paused) playingAt = Date.now(); });
  if (session) {
    const asPlayer = () => { try { if (session.type !== 'playback') session.type = 'playback'; } catch (e) { /* read-only here */ } };
    asPlayer();
    audio.addEventListener('play', asPlayer);
    const onState = () => {
      note('sesión de audio: ' + session.state);
      if (session.state === 'interrupted') {
        if (!audio.paused || Date.now() - playingAt < 2000) resumeFrom = Date.now(); // the system may have paused it already
        audio.pause();
      } else if (resumeFrom) {
        const recent = Date.now() - resumeFrom < 15 * 60000;
        resumeFrom = 0;
        if (recent && current && audio.paused) audio.play().catch(err => note('no arranca: ' + err.name));
      }
    };
    try { session.addEventListener('statechange', onState); } catch (e) { session.onstatechange = onState; }
  }

  let seeking = false;
  $('seek').addEventListener('input', () => { seeking = true; showTime(Number($('seek').value), Number($('seek').max)); });
  $('seek').addEventListener('change', () => {
    seeking = false;
    if (!current) return;
    const to = Number($('seek').value);
    if (audio.dataset.id !== String(current.id)) { current.position = to; load(); pendingSeek = to; }
    else audio.currentTime = to;
  });
  $('play').addEventListener('click', toggle);
  // On a phone the small player opens to the whole screen (podcasts.css, body.playerOpen); on a tablet it is always open, and the class does nothing there
  $('openPlayer').addEventListener('click', () => document.body.classList.add('playerOpen'));
  $('collapse').addEventListener('click', () => document.body.classList.remove('playerOpen'));
  $('back').addEventListener('click', () => skip(-15));
  $('forward').addEventListener('click', () => skip(30));
  $('next').addEventListener('click', () => { if (current) playNext(current, false); });
  $('speed').addEventListener('change', async () => {
    if (!current) return;
    try { await post('/options', { id: current.podcastId, speed: Number($('speed').value) }); await loadState(); applySpeed(); showTime(audio.currentTime || current.position, audio.duration || current.duration); }
    catch (err) { quiet(err); }
  });

  // Before the page goes away (the phone locks or the app is closed) the place is kept
  document.addEventListener('visibilitychange', () => { note(document.visibilityState === 'hidden' ? 'a segundo plano' : 'a la vista'); if (document.visibilityState === 'hidden') saveProgress(true); });
  window.addEventListener('pagehide', () => {
    if (!current || audio.dataset.id !== String(current.id)) return;
    if (pendingSeek == null && audio.currentTime) keepPlace(current.id, audio.currentTime, isFinite(audio.duration) ? audio.duration : 0); // the request below may have nowhere to go
    try { navigator.sendBeacon && fetch(BASE + '/progress', { method: 'POST', keepalive: true, credentials: 'same-origin', headers: { 'X-Anaquel': '1', 'Content-Type': 'application/json' }, body: JSON.stringify({ id: current.id, position: audio.currentTime, duration: audio.duration || 0 }) }); } catch (e) { /* nothing to do */ }
  });

  document.addEventListener('keydown', e => {
    if (e.target.closest('input, select, textarea') || e.ctrlKey || e.metaKey || e.altKey) return;
    if (e.key === ' ') { e.preventDefault(); toggle(); }
    else if (e.key === 'ArrowLeft') skip(-15);
    else if (e.key === 'ArrowRight') skip(30);
  });

  // ---- tabs, podcast page and settings ----
  for (const b of document.querySelectorAll('#tabs button')) b.addEventListener('click', () => show(b.dataset.tab));
  $('backToPodcasts').addEventListener('click', () => show('podcasts'));
  $('refresh').addEventListener('click', async () => { try { await post('/refresh'); say('Buscando episodios nuevos; tardará un poco si hay muchos podcasts.'); setTimeout(refreshView, 8000); } catch (err) { quiet(err); } });
  $('podcastSpeed').addEventListener('change', async () => { await act('/options', { id: podcastShown.id, speed: Number($('podcastSpeed').value) }); if (current && current.podcastId === podcastShown.id) { fillSpeeds($('speed'), speedFor(current), true, current); applySpeed(); } });
  $('podcastAutoQueue').addEventListener('change', () => act('/options', { id: podcastShown.id, autoQueue: $('podcastAutoQueue').checked }));
  $('podcastAllPlayed').addEventListener('click', () => { if (confirm('¿Marcar como escuchados todos los episodios de «' + podcastShown.title + '»?')) act('/all-played', { id: podcastShown.id }); });
  $('podcastUnsubscribe').addEventListener('click', async () => {
    const p = podcastShown;
    if (!confirm(p.videos ? '¿Borrar el audio de todos los vídeos?' : '¿Darse de baja de «' + p.title + '»? Se borran sus episodios y por dónde ibas.')) return;
    try { await post('/unsubscribe', { id: p.id }); if (current && current.podcastId === p.id) stopCurrent(); await show('podcasts'); } catch (err) { quiet(err); }
  });

  $('subscribeForm').addEventListener('submit', async e => {
    e.preventDefault();
    say('Leyendo el feed…');
    try {
      const data = await post('/subscribe', { url: $('subscribeUrl').value });
      $('subscribeUrl').value = '';
      await loadState();
      const p = state.podcasts.find(x => x.id === data.id);
      say('');
      if (p) show('podcasts', p);
    } catch (err) { quiet(err); }
  });
  $('videoForm').addEventListener('submit', async e => {
    e.preventDefault();
    try { await post('/video', { url: $('videoUrl').value }); $('videoUrl').value = ''; say('El servidor está bajando su audio; irá al final de «A continuación».'); await loadState(); }
    catch (err) { quiet(err); }
  });
  $('importFile').addEventListener('change', async () => {
    const file = $('importFile').files[0];
    if (!file) return;
    say('Importando…');
    try {
      const data = await api('/import', { method: 'POST', body: await file.text() });
      say(data.added + ' podcasts nuevos' + (data.already ? ', ' + data.already + ' ya estaban' : '') + (data.marks ? ', con lo escuchado de ' + data.marks + ' episodios' : '') + '. El servidor los está leyendo: aparecerán en un rato.');
      $('importFile').value = '';
      await loadState();
    } catch (err) { quiet(err); }
  });
  $('generalSpeed').addEventListener('change', async () => { await act('/settings', { speed: Number($('generalSpeed').value) }); if (current) applySpeed(); });
  $('hours').addEventListener('change', () => act('/settings', { hours: Number($('hours').value) }));
  $('keepOnDevice').checked = keepOnDevice;
  $('keepOnDevice').addEventListener('change', () => { keepOnDevice = $('keepOnDevice').checked; store(KEEP, keepOnDevice); failedOnDevice.clear(); syncDevice(); });
  // What is really on the device, to tell what goes wrong where it cannot be watched (an iPhone away from home): one file at a time, because reading its size
  // reads the file
  $('checkDevice').addEventListener('click', async () => {
    const box = $('deviceCheck');
    box.hidden = false;
    const lines = ['Service worker al mando de la página: ' + (navigator.serviceWorker && navigator.serviceWorker.controller ? 'sí' : 'no') + (offline ? ' · sin conexión con Scrinium' : ''),
      'Sesión de audio: ' + (session ? session.type + ', ' + (session.state || '?') : 'este navegador no la tiene')];
    const show = () => { box.textContent = lines.join('\n'); };
    box.textContent = lines.join('\n') + '\nMirando…';
    try {
      const cache = await caches.open(AUDIO_CACHE);
      for (const request of await cache.keys()) {
        const id = Number(new URL(request.url).pathname.split('/').pop());
        const episode = state.queue.find(e => e.id === id);
        let size = '?';
        try { const saved = await cache.match(request); size = ((await saved.blob()).size / 1048576).toFixed(1) + ' MB, ' + (saved.headers.get('Content-Type') || 'sin tipo'); } catch (err) { size = 'no se puede leer: ' + err.message; }
        lines.push('· ' + (episode ? episode.title : 'episodio ' + id + ' (ya no está en la cola)') + ': ' + size);
        show();
      }
      if (lines.length === 2) lines.push('No hay ningún episodio guardado.');
    } catch (err) { lines.push('No se puede abrir lo guardado: ' + err.message); }
    lines.push('', 'Lo último que le pasó al reproductor:', ...stored(LOG, []).slice().reverse().map(([when, what]) => new Date(when).toLocaleString('es-ES', { day: 'numeric', month: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit' }) + ' · ' + what));
    show();
  });
  $('clearDevice').addEventListener('click', async () => {
    if (!confirm('¿Borrar el audio bajado a este dispositivo? Se volverá a bajar si «Bajar la cola» sigue marcado.')) return;
    try { await caches.delete(AUDIO_CACHE); } catch (err) { /* nothing kept */ }
    onDevice.clear(); failedOnDevice.clear();
    showDevice();
    if (keepOnDevice && !offline) syncDevice();
  });

  // While there are videos waiting for their audio, the lists keep up with them
  setInterval(async () => {
    if (document.visibilityState !== 'visible' || $('settings').hidden === false) return;
    if (!shown.some(e => e.state === 'pending' || e.state === 'running')) return;
    try { await refreshView(); } catch (err) { /* next time */ }
  }, 10000);

  note('página abierta' + (navigator.onLine === false ? ' sin red' : ''));
  show(new URLSearchParams(location.search).get('ver') || 'queue');
})();
