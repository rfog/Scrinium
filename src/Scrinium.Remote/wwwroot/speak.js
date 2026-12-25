// Reading aloud for the web (the reader and the Inbox), as rePub does with its books: the device's own voices (the text never leaves it, and it works offline), a sentence at
// a time, the one being read marked and kept in view. Pause cuts the sentence and going on repeats it whole, because pausing a voice does not work the same everywhere.
// The bar with its controls is made here, so a page only says what to read: ScriniumSpeak.start(document, element), and stop() when what is shown changes.
// The screen is kept on while it reads: when it locks, the system cuts the voice (a limit of the browser's voices, not of this page).
(() => {
  'use strict';
  const supported = 'speechSynthesis' in window && 'SpeechSynthesisUtterance' in window;
  const RATES = [0.8, 1, 1.2, 1.4, 1.6, 1.8, 2];
  const MARK = 'scrinium-speaking';
  const state = { on: false, playing: false, list: [], at: 0, gen: 0, watch: 0, doc: null, lang: 'es', wake: null, bar: null };

  const load = (key, fallback) => { try { return localStorage.getItem(key) ?? fallback; } catch (e) { return fallback; } };
  const save = (key, value) => { try { localStorage.setItem(key, value); } catch (e) { /* private mode */ } };
  const rate = () => { const r = Number(load('scrinium-tts-rate', '1')); return RATES.includes(r) ? r : 1; };

  // Spanish or English (or whatever the page says it is): the voice has to be of the language of the text
  function guessLanguage(doc, text) {
    const declared = (doc.documentElement.getAttribute('lang') || '').split('-')[0].toLowerCase();
    const words = (text.slice(0, 4000).toLowerCase().match(/\p{L}+/gu) || []);
    const count = list => words.filter(w => list.includes(w)).length;
    const es = count(['el', 'la', 'los', 'las', 'de', 'que', 'y', 'en', 'un', 'una', 'por', 'con', 'para', 'es', 'del', 'se', 'no']);
    const en = count(['the', 'of', 'and', 'to', 'in', 'is', 'that', 'for', 'it', 'with', 'as', 'was', 'on', 'are', 'this', 'be']);
    if (es > en * 1.5) return 'es';
    if (en > es * 1.5) return 'en';
    return declared || 'es';
  }

  function voices(lang) {
    // The good voices first; Apple's joke ones last
    const rank = v => /grandma|grandpa|eddy|flo\b|reed|rocko|sandy|shelley|albert|bahh|bells|boing|bubbles|cellos|jester|organ|superstar|trinoids|whisper|wobble|zarvox/i.test(v.name) ? -1
      : /premium|enhanced|mejorada|neural|natural|online/i.test(v.name) ? 2 : v.default ? 1 : 0;
    return speechSynthesis.getVoices().filter(v => v.lang.toLowerCase().replace('_', '-').split('-')[0] === lang)
      .sort((a, b) => rank(b) - rank(a) || a.name.localeCompare(b.name));
  }
  const voice = lang => { const list = voices(lang); return list.find(v => v.voiceURI === load('scrinium-tts-voice-' + lang, '')) || list[0] || null; };

  // ---- the text: paragraphs (the text nodes under one block) and their sentences ----
  const BLOCK = /^(P|LI|H[1-6]|BLOCKQUOTE|DD|DT|TD|TH|FIGCAPTION|PRE|DIV|SECTION|ARTICLE|MAIN|BODY|HEADER|FOOTER|ASIDE)$/;
  const SKIP = /^(SCRIPT|STYLE|NOSCRIPT|TEMPLATE|NAV|BUTTON|SELECT|TEXTAREA|SVG|MATH)$/;
  // Not worth hearing: the bar with a note's file name and its table of contents, and an article's line of feed, author and date and its address. Its title is read
  const NOT_READ = '.dp-meta, .dp-link, body > header, .aq-head, details.aq-toc';

  function paragraphs(root) {
    const doc = root.ownerDocument;
    const walker = doc.createTreeWalker(root, NodeFilter.SHOW_TEXT, {
      acceptNode: node => {
        for (let el = node.parentElement; el && el !== root.parentElement; el = el.parentElement) if (SKIP.test(el.tagName) || el.hidden || el.matches(NOT_READ)) return NodeFilter.FILTER_REJECT;
        return /\S/.test(node.nodeValue) ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_REJECT;
      },
    });
    const list = [];
    let current = null;
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      let block = node.parentElement;
      while (block && block !== root && !BLOCK.test(block.tagName)) block = block.parentElement;
      if (!current || current.block !== block) { current = { block, nodes: [] }; list.push(current); }
      current.nodes.push(node);
    }
    return list;
  }

  // Sentences of a text with their place in it. Very long ones are cut at a comma: some voices stop after fifteen seconds
  function sentences(text, lang) {
    let parts = [];
    if (window.Intl && Intl.Segmenter) for (const x of new Intl.Segmenter(lang, { granularity: 'sentence' }).segment(text)) parts.push([x.index, x.index + x.segment.length]);
    else for (const m of text.matchAll(/[^.!?…\n]+[.!?…]*[»”"')\]]*\s*/g)) parts.push([m.index, m.index + m[0].length]);
    const out = [];
    for (let [start, end] of parts) {
      // A line break inside a «sentence» (a plain text, a list) is a stop too
      const piece = text.slice(start, end);
      const breaks = [...piece.matchAll(/\n+/g)];
      let from = start;
      for (const b of breaks) { out.push([from, start + b.index]); from = start + b.index + b[0].length; }
      out.push([from, end]);
    }
    const cut = [];
    for (let [start, end] of out) {
      while (end - start > 240) {
        const at = text.slice(start, start + 240).search(/[,;:—][^,;:—]*$/);
        if (at < 40) break;
        cut.push([start, start + at + 1]);
        start += at + 1;
      }
      cut.push([start, end]);
    }
    return cut.filter(([s, e]) => /[\p{L}\p{N}]/u.test(text.slice(s, e)));
  }

  function build(root, lang) {
    const list = [];
    for (const p of paragraphs(root)) {
      const text = p.nodes.map(n => n.nodeValue).join('');
      for (const [start, end] of sentences(text, lang)) {
        const piece = text.slice(start, end);
        const lead = piece.length - piece.trimStart().length;
        list.push({ nodes: p.nodes, start: start + lead, end: start + piece.trimEnd().length, text: piece.trim() });
      }
    }
    return list;
  }

  function rangeOf(s) {
    const range = s.nodes[0].ownerDocument.createRange();
    let offset = 0, started = false;
    for (const node of s.nodes) {
      const length = node.nodeValue.length;
      if (!started && s.start <= offset + length) { range.setStart(node, Math.max(0, s.start - offset)); started = true; }
      if (started && s.end <= offset + length) { range.setEnd(node, Math.max(0, s.end - offset)); return range; }
      offset += length;
    }
    return started ? range : null;
  }

  function mark(s) {
    const win = state.doc && state.doc.defaultView;
    if (!win || !win.CSS || !win.CSS.highlights || !win.Highlight) return;
    const range = s && rangeOf(s);
    if (!range) { win.CSS.highlights.delete(MARK); return; }
    win.CSS.highlights.set(MARK, new win.Highlight(range));
    const rect = range.getBoundingClientRect();
    if (rect.top < 60 || rect.bottom > win.innerHeight - 80) range.startContainer.parentElement?.scrollIntoView({ block: 'center', behavior: 'smooth' });
  }

  // The colour of the sentence being read: in the page or frame that holds the text, whose own style cannot know about it
  function style(doc) {
    if (doc.getElementById('scrinium-speaking-style')) return;
    const s = doc.createElement('style');
    s.id = 'scrinium-speaking-style';
    s.textContent = '::highlight(' + MARK + ') { background:#ffe066; color:#000; }';
    (doc.head || doc.documentElement).appendChild(s);
  }

  // The first sentence on screen, so it reads from what is in front of the reader
  function firstVisible() {
    const win = state.doc.defaultView;
    for (let i = 0; i < state.list.length; i++) {
      const range = rangeOf(state.list[i]);
      const rect = range && range.getBoundingClientRect();
      if (rect && rect.bottom > 0 && rect.height > 0) return rect.top < win.innerHeight ? i : 0;
    }
    return 0;
  }

  function speak() {
    clearInterval(state.watch);
    if (!state.on || !state.playing) return;
    const s = state.list[state.at];
    if (!s) { stop(); return; }
    const gen = ++state.gen;
    mark(s);
    // The dash of a dialogue: some voices say «raya»; with a comma, they pause
    const u = new SpeechSynthesisUtterance(s.text.replace(/\s*—\s*/g, ', ').replace(/^[,\s]+/, ''));
    u.lang = state.lang;
    u.rate = rate();
    const v = voice(state.lang);
    if (v) { u.voice = v; u.lang = v.lang; }
    u.onend = () => { if (gen === state.gen && state.playing) advance(); };
    u.onerror = e => {
      if (gen !== state.gen || document.hidden || e.error === 'canceled' || e.error === 'interrupted') return;
      stop();
    };
    speechSynthesis.speak(u);
    // Some systems now and then do not say when a sentence ended: without this, the reading would stay still
    state.watch = setInterval(() => {
      if (gen === state.gen && state.playing && !document.hidden && !speechSynthesis.speaking && !speechSynthesis.pending) advance();
    }, 3000);
  }

  function advance() { clearInterval(state.watch); state.at++; speak(); }

  function restart() {
    clearInterval(state.watch);
    state.gen++;
    speechSynthesis.cancel();
    setTimeout(speak, 80);
  }

  // ---- the bar ----
  const el = (tag, text, title) => { const e = document.createElement(tag); if (text != null) e.textContent = text; if (title) { e.title = title; e.setAttribute('aria-label', title); } return e; };

  function bar() {
    if (state.bar) return state.bar;
    const b = el('div');
    b.id = 'speakBar';
    b.setAttribute('role', 'toolbar');
    b.setAttribute('aria-label', 'Lectura en voz alta');
    const close = el('button', '✕', 'Dejar de leer');
    const prev = el('button', '⏮', 'Frase anterior');
    const play = el('button', '⏸', 'Pausa');
    const next = el('button', '⏭', 'Frase siguiente');
    const speed = el('button', '', 'Velocidad de la voz');
    const pick = el('select', null, 'Voz');
    for (const button of [close, prev, play, next, speed]) button.type = 'button';
    close.addEventListener('click', stop);
    prev.addEventListener('click', () => { state.at = Math.max(0, state.at - 1); state.playing = true; render(); restart(); });
    next.addEventListener('click', () => { state.at = Math.min(state.list.length - 1, state.at + 1); state.playing = true; render(); restart(); });
    play.addEventListener('click', () => {
      state.playing = !state.playing;
      render();
      if (state.playing) restart(); else { state.gen++; clearInterval(state.watch); speechSynthesis.cancel(); }
    });
    speed.addEventListener('click', () => {
      save('scrinium-tts-rate', String(RATES[(RATES.indexOf(rate()) + 1) % RATES.length]));
      render();
      if (state.playing) restart();
    });
    pick.addEventListener('change', () => { save('scrinium-tts-voice-' + state.lang, pick.value); if (state.playing) restart(); });
    b.append(close, prev, play, next, speed, pick);
    document.body.appendChild(b);
    state.bar = { b, play, speed, pick };
    return state.bar;
  }

  function render() {
    const { b, play, speed, pick } = bar();
    b.hidden = !state.on;
    play.textContent = state.playing ? '⏸' : '▶';
    play.title = state.playing ? 'Pausa' : 'Seguir';
    play.setAttribute('aria-label', play.title);
    speed.textContent = String(rate()).replace('.', ',') + '×';
    const list = voices(state.lang);
    pick.replaceChildren(...list.map(v => new Option(v.name, v.voiceURI)));
    pick.hidden = list.length < 2;
    const chosen = voice(state.lang);
    if (chosen) pick.value = chosen.voiceURI;
  }

  // Voices arrive late on some systems (Chrome): the list is filled again when they do
  if (supported) speechSynthesis.addEventListener?.('voiceschanged', () => { if (state.on) render(); });

  /** Reads the text of <root> (of <doc>, the page or a frame of the same origin) from the first sentence on screen. False when there is nothing to read or no voice. */
  function start(doc, root, lang) {
    if (!supported || !doc || !root) return false;
    stop();
    state.doc = doc;
    const text = root.textContent || '';
    state.lang = (lang || guessLanguage(doc, text)).split('-')[0].toLowerCase();
    if (speechSynthesis.getVoices().length && !voices(state.lang).length) { alert('Este dispositivo no tiene ninguna voz en este idioma (' + state.lang + ').'); return false; }
    state.list = build(root, state.lang);
    if (!state.list.length) return false;
    style(doc);
    state.on = state.playing = true;
    state.at = firstVisible();
    render();
    try { navigator.wakeLock?.request('screen').then(w => { state.wake = w; }).catch(() => {}); } catch (e) { /* not here */ }
    if (speechSynthesis.speaking || speechSynthesis.pending) speechSynthesis.cancel();
    speak(); // in the same touch: iOS only lets speech start as a direct answer to one
    return true;
  }

  function stop() {
    if (!state.on && !state.doc) return;
    state.on = state.playing = false;
    state.gen++;
    clearInterval(state.watch);
    if (supported) speechSynthesis.cancel();
    try { const win = state.doc && state.doc.defaultView; win && win.CSS && win.CSS.highlights && win.CSS.highlights.delete(MARK); } catch (e) { /* the frame is gone */ }
    state.doc = null;
    state.list = [];
    try { state.wake && state.wake.release(); } catch (e) { /* already released */ }
    state.wake = null;
    if (state.bar) state.bar.b.hidden = true;
  }

  window.ScriniumSpeak = { supported, start, stop, get speaking() { return state.on; } };
})();
