// Scrinium's service worker. Two jobs:
// 1. Receive what Android shares to the installed app («Compartir» › Scrinium, the manifest's share_target) and pass it on to the Inbox through the page's own
//    requests (/api/upload, /api/note, with the session). The minimal server does not read multipart forms, so the form is read here.
// 2. Keep what was last seen so the page opens without the server (away from the VPN): the page itself (network first, so an update shows at once), and the answers of
//    the searches, previews, Inbox list (network first too; offline, the last answer goes out marked «X-Scrinium-Cached» so the page says so). Never cached:
//    files and PDFs (big), jobs, saves, the viewer. Logging out clears it all (the page asks with a «clear» message).
// 3. Play the podcast episodes the page kept on the device (podcasts.js puts them in AUDIO) at /podcasts-offline/ID, answering the ranges Safari asks for: it will not
//    play nor jump without them. The audio is not cleared on logout: it is only the queue, and the page removes what leaves it.
'use strict';

const SHELL = 'scrinium-shell-1', DATA = 'scrinium-data-1', AUDIO = 'scrinium-podcasts-audio-1', MAX_DATA = 80;
const SHELL_FILES = ['/', '/app.js', '/app.css', '/manifest.webmanifest', '/icon-192.png'];

self.addEventListener('install', event => {
  self.skipWaiting();
  event.waitUntil(caches.open(SHELL).then(cache => cache.addAll(SHELL_FILES)).catch(() => {}));
});
self.addEventListener('activate', event => event.waitUntil((async () => {
  for (const name of await caches.keys()) if (name !== SHELL && name !== DATA && name !== AUDIO) await caches.delete(name);
  await self.clients.claim();
})()));

self.addEventListener('message', event => {
  if (event.data && event.data.type === 'clear') event.waitUntil(caches.delete(DATA));
});

// The answers worth keeping for the last-seen view
const keepsAnswer = path =>
  path === '/api/session' || path === '/api/indexes' || path === '/api/search' || path === '/api/preview' || path === '/api/preview-page' || path === '/api/inbox' || path === '/api/v1/podcasts/state';
const PODCAST_SHELL = ['/podcasts', '/podcasts.js', '/podcasts.css', '/podcasts.webmanifest', '/apple-touch-icon.png', '/podcasts-touch-icon.png', '/podcasts-icon-192.png'];
const isShell = path => SHELL_FILES.includes(path) || path === '/compartir' || PODCAST_SHELL.includes(path);

self.addEventListener('fetch', event => {
  const request = event.request;
  const url = new URL(request.url);
  if (url.origin !== self.location.origin) return;
  if (request.method === 'GET' && url.pathname.startsWith('/podcasts-offline/')) { event.respondWith(keptAudio(request, url.pathname)); return; }
  if (request.method === 'POST' && url.pathname === '/compartir-recibir') { event.respondWith(receive(request)); return; }
  if (request.method !== 'GET') return; // saves, jobs, logins: always the network
  if (keepsAnswer(url.pathname)) event.respondWith(networkFirst(request, DATA, true, quickAnswer(url.pathname)));
  else if (isShell(url.pathname)) event.respondWith(networkFirst(request, SHELL, false, true));
  // everything else (files, PDFs, the viewer, job events) goes to the network as usual
});

// The network gets NETWORK_WAIT for the pages' own files and the small answers they cannot start without: away from home with mobile data, a request to the
// server's private address does not fail, it hangs until the phone gives up (a minute or more), and the page waited with it. Past that the last copy goes out, if
// there is one, and the answer that arrives later still updates it. Searches and previews may be slow for real, and keep waiting.
const NETWORK_WAIT = 4000;
const quickAnswer = path => path === '/api/session' || path === '/api/v1/podcasts/state';

async function networkFirst(request, cacheName, marked, quick) {
  // A server in trouble (restarting, say) or something else answering in its place (an airport's wifi, with its own page) does not take the last copy's place
  const foreign = response => quick && marked && (response.status >= 500 || (response.ok && !(response.headers.get('Content-Type') || '').includes('json')));
  let cache = null;
  try { cache = await caches.open(cacheName); } catch (err) { return fetch(request); } // no cache storage (a private window, a full disk): the page works as before
  const fromNetwork = fetch(request).then(async response => {
    if (response.ok && !foreign(response)) { try { await cache.put(request, response.clone()); if (marked) trim(cache); } catch (err) { /* it was only a copy */ } }
    return response;
  });
  fromNetwork.catch(() => {}); // when the copy went out instead, a failure later is nobody's business
  let timer;
  const late = new Promise(resolve => { if (quick) timer = setTimeout(() => resolve(null), NETWORK_WAIT); });
  let response = null, failed = false;
  try { response = await Promise.race([fromNetwork, late]); } catch (err) { failed = true; }
  clearTimeout(timer);
  const saved = response && !foreign(response) ? null : await cache.match(request).catch(() => null);
  if (response && !saved) return response;
  if (!saved) {
    if (!failed) { try { return await fromNetwork; } catch (err) { /* below */ } } // slow, and nothing kept: better late than nothing
    return new Response(JSON.stringify({ error: 'Sin conexión con Scrinium y nada guardado de esto.' }), { status: 503, headers: { 'Content-Type': 'application/json' } });
  }
  if (!marked) return saved;
  const headers = new Headers(saved.headers);
  headers.set('X-Scrinium-Cached', '1');
  return new Response(await saved.blob(), { status: saved.status, headers });
}

// Keeps the last answers only: the oldest go (the cache lists its keys oldest first). Never the podcasts' queue nor the session: without them the page opens empty
// offline, however much was searched since
async function trim(cache) {
  const keys = (await cache.keys()).filter(key => !quickAnswer(new URL(key.url).pathname));
  for (const key of keys.slice(0, Math.max(0, keys.length - MAX_DATA))) await cache.delete(key);
}

// An episode kept on the device, whole or the piece asked for
async function keptAudio(request, key) {
  let saved = null;
  try { saved = await (await caches.open(AUDIO)).match(key); } catch (err) { /* no cache storage */ }
  if (!saved) return new Response('Este episodio no está en el dispositivo.', { status: 404 });
  const blob = await saved.blob();
  const type = saved.headers.get('Content-Type') || 'audio/mpeg', size = blob.size;
  const range = /^bytes=(\d*)-(\d*)$/.exec((request.headers.get('Range') || '').trim());
  if (!range || (range[1] === '' && range[2] === ''))
    return new Response(blob, { status: 200, headers: { 'Content-Type': type, 'Content-Length': String(size), 'Accept-Ranges': 'bytes' } });
  let start, end;
  if (range[1] === '') { start = Math.max(0, size - Number(range[2])); end = size - 1; }
  else { start = Number(range[1]); end = range[2] === '' ? size - 1 : Math.min(Number(range[2]), size - 1); }
  if (start >= size || start > end) return new Response('', { status: 416, headers: { 'Content-Range': 'bytes */' + size } });
  return new Response(blob.slice(start, end + 1, type), {
    status: 206, headers: { 'Content-Type': type, 'Content-Length': String(end - start + 1), 'Content-Range': 'bytes ' + start + '-' + end + '/' + size, 'Accept-Ranges': 'bytes' },
  });
}

const back = message => Response.redirect('/?compartido=' + encodeURIComponent(message), 303);

async function receive(request) {
  let form;
  try { form = await request.formData(); }
  catch (err) { return back('No se pudo leer lo compartido.'); }

  const headers = { 'X-Anaquel': '1' };
  const files = form.getAll('files').filter(f => f && typeof f !== 'string' && f.size > 0);
  const saved = [], failed = [];
  try {
    for (const file of files) {
      const res = await fetch('/api/upload?name=' + encodeURIComponent(file.name || 'Compartido'), {
        method: 'POST', credentials: 'same-origin', body: file, headers: Object.assign({ 'Content-Type': file.type || 'application/octet-stream' }, headers),
      });
      if (res.status === 401) return back('login');
      const data = await res.json().catch(() => ({}));
      if (res.ok) saved.push(data.name || file.name); else failed.push((file.name || 'fichero') + ': ' + (data.error || 'error ' + res.status));
    }

    // A page or a text shared from another app. Android puts the address in «text» more often than in «url»
    let title = String(form.get('title') || '').trim(), text = String(form.get('text') || '').trim(), link = String(form.get('url') || '').trim();
    if (!link && /^https?:\/\/\S+$/i.test(text)) { link = text; text = ''; }
    if (!files.length && (text || link)) {
      const res = await fetch('/api/note', {
        method: 'POST', credentials: 'same-origin', body: JSON.stringify({ title, url: link, text }), headers: Object.assign({ 'Content-Type': 'application/json' }, headers),
      });
      if (res.status === 401) return back('login');
      const data = await res.json().catch(() => ({}));
      if (res.ok) saved.push(data.message || 'nota'); else failed.push(data.error || 'error ' + res.status);
    }
  } catch (err) { return back('No hay conexión con Anaquel: vuelve a compartir cuando estés en casa o con la VPN.'); }

  if (!saved.length && !failed.length) return back('No había nada que guardar.');
  return back((saved.length ? 'Al Inbox: ' + saved.join(' · ') : '') + (failed.length ? (saved.length ? ' — ' : '') + 'No se pudo: ' + failed.join(' · ') : ''));
}
