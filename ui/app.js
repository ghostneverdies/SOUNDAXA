'use strict';

const $ = (s, r = document) => r.querySelector(s);
const $$ = (s, r = document) => [...r.querySelectorAll(s)];
const clamp = (v, a, b) => Math.max(a, Math.min(b, v));
const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)').matches;
const SPRING = 'cubic-bezier(.34,1.56,.64,1)';
const EASE = 'cubic-bezier(.2,.8,.2,1)';
const host = window.chrome && window.chrome.webview ? window.chrome.webview : null;
const post = (m) => { try { host && host.postMessage(m); } catch (e) { console.warn('post failed', e); } };
const anim = (el, frames, opts) => (reduceMotion || !el.animate ? null : el.animate(frames, opts));

addEventListener('wheel', (e) => { if (e.ctrlKey) e.preventDefault(); }, { passive: false, capture: true });
addEventListener('keydown', (e) => {
  const k = e.key.toLowerCase();
  if (e.ctrlKey && !e.altKey && ['+', '=', '-', '0'].includes(k) && !state.hotkeyRecording) {
    e.preventDefault();
    e.stopImmediatePropagation();
    if (k === '0') setScale(100);
    else stepScale(k === '-' ? -1 : 1);
    return;
  }
  const devTools = k === 'f12' || (e.ctrlKey && e.shiftKey && ['i', 'j', 'c'].includes(k));
  const browser = ['f3', 'f5', 'f7'].includes(k) || (e.ctrlKey && ['+', '-', '=', '0', 'r', 'p', 's', 'u', 'g', 'f'].includes(k));
  if (devTools || browser) e.preventDefault();
}, true);

async function warmUp() {
  if (!state.miHomeLoaded) {
    state.miHomeLoaded = true;
    requestInstantsHome();
  }
  const assets = Promise.all([document.fonts.ready, ...[...document.images].map((i) => i.decode().catch(() => {}))]);
  await Promise.race([assets, new Promise((done) => setTimeout(done, 1500))]);
  let sent = false;
  const painted = () => { if (!sent) { sent = true; post({ type: 'painted' }); } };
  requestAnimationFrame(() => requestAnimationFrame(painted));
  setTimeout(painted, 400);
}

const SCALES = [50, 67, 75, 80, 90, 100, 110, 125, 150, 175, 200];
const nearestScale = (v) => SCALES.reduce((a, b) => (Math.abs(b - v) < Math.abs(a - v) ? b : a));
let paintScale = null;

function setScale(value) {
  state.interfaceScale = nearestScale(value);
  if (paintScale) paintScale();
  post({ type: 'settings.set', interfaceScale: state.interfaceScale });
}

function stepScale(direction) {
  const i = SCALES.indexOf(nearestScale(state.interfaceScale));
  setScale(SCALES[clamp(i + direction, 0, SCALES.length - 1)]);
}

function scalePanel() {
  const panel = el('div', 'card-panel');
  const head = el('div', 'card-panel-head');
  head.append(el('h3', null, 'Interface scale'));
  const input = el('input', 'scale-input');
  input.type = 'range';
  input.min = '0';
  input.max = String(SCALES.length - 1);
  input.step = '1';
  input.setAttribute('aria-label', 'Interface scale');
  const marks = el('div', 'scale-marks');
  SCALES.forEach((v, i) => {
    const mark = button(v + '%', 'scale-mark');
    mark.style.setProperty('--p', i / (SCALES.length - 1));
    mark.addEventListener('click', () => setScale(v));
    marks.append(mark);
  });
  const fill = () => {
    input.style.setProperty('--v', (input.value / (SCALES.length - 1) * 100) + '%');
    [...marks.children].forEach((m, i) => m.classList.toggle('active', i === Number(input.value)));
  };
  paintScale = () => { input.value = String(SCALES.indexOf(nearestScale(state.interfaceScale))); fill(); };
  input.addEventListener('input', fill);
  // Applied on release, so the slider does not move under the pointer mid-drag.
  input.addEventListener('change', () => setScale(SCALES[Number(input.value)]));
  paintScale();
  panel.append(head, marks, input, el('div', 'mini-note', 'You can also use Ctrl +, Ctrl - and Ctrl 0 to reset.'));
  return panel;
}

const ICON = {
  grid: '<rect x="3" y="3" width="7" height="7" rx="2"/><rect x="14" y="3" width="7" height="7" rx="2"/><rect x="3" y="14" width="7" height="7" rx="2"/><rect x="14" y="14" width="7" height="7" rx="2"/>',
  list: '<path d="M8 6h13M8 12h13M8 18h13"/><circle cx="3.6" cy="6" r="1" fill="currentColor" stroke="none"/><circle cx="3.6" cy="12" r="1" fill="currentColor" stroke="none"/><circle cx="3.6" cy="18" r="1" fill="currentColor" stroke="none"/>',
  sparkle: '<path d="M12 3l1.9 5.1L19 10l-5.1 1.9L12 17l-1.9-5.1L5 10l5.1-1.9z"/><path d="M18.5 16.2l.8 2.2 2.2.8-2.2.8-.8 2.2-.8-2.2-2.2-.8 2.2-.8z"/>',
  youtube: '<rect x="2.5" y="5.5" width="19" height="13" rx="4"/><path d="M10 9.2v5.6l5-2.8z" fill="currentColor" stroke="none"/>',
  minimize: '<path d="M5 12h14"/>',
  maximize: '<rect x="5" y="5" width="14" height="14" rx="2"/>',
  restore: '<rect x="8" y="4" width="12" height="12" rx="2"/><path d="M16 20H5a1 1 0 0 1-1-1V8"/>',
  close: '<path d="M18 6 6 18M6 6l12 12"/>',
  search: '<circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/>',
  x: '<path d="M18 6 6 18M6 6l12 12"/>',
  volume: '<path d="M11 5 6 9H2v6h4l5 4V5z"/><path d="M15.5 8.5a5 5 0 0 1 0 7"/><path d="M19 5a10 10 0 0 1 0 14"/>',
  muted: '<path d="M11 5 6 9H2v6h4l5 4V5z"/><path d="m22 9-6 6M16 9l6 6"/>',
  repeat: '<path d="m17 2 4 4-4 4"/><path d="M3 11v-1a4 4 0 0 1 4-4h14"/><path d="m7 22-4-4 4-4"/><path d="M21 13v1a4 4 0 0 1-4 4H3"/>',
  folder: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7z"/>',
  stop: '<rect x="6" y="6" width="12" height="12" rx="2.5" fill="currentColor" stroke="none"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  music: '<path d="M9 18V5l12-2v13"/><circle cx="6" cy="18" r="3"/><circle cx="18" cy="16" r="3"/>',
  home: '<path d="M3 11l9-8 9 8"/><path d="M5 10v10h14V10"/>',
  refresh: '<path d="M21 12a9 9 0 1 1-2.64-6.36"/><path d="M21 3v6h-6"/>',
  chevron: '<path d="M6 9l6 6 6-6"/>',
  back: '<path d="M15 18l-6-6 6-6"/>',
  sliders: '<path d="M4 6h10M18 6h2M4 12h4M12 12h8M4 18h8M16 18h4"/><circle cx="16" cy="6" r="2"/><circle cx="10" cy="12" r="2"/><circle cx="14" cy="18" r="2"/>',
  scissors: '<circle cx="6" cy="6" r="3"/><circle cx="6" cy="18" r="3"/><path d="M20 4 8.12 15.88"/><path d="m14.47 14.48 5.53 5.52"/><path d="M8.12 8.12 12 12"/>',
  mic: '<rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0"/><path d="M12 18v3"/>',
  headphones: '<path d="M4 14v-2a8 8 0 0 1 16 0v2"/><rect x="3" y="14" width="4" height="6" rx="2"/><rect x="17" y="14" width="4" height="6" rx="2"/>',
  play: '<path d="M8 5v14l11-7z" fill="currentColor" stroke="none"/>',
  pause: '<rect x="7" y="5" width="3.5" height="14" rx="1" fill="currentColor" stroke="none"/><rect x="13.5" y="5" width="3.5" height="14" rx="1" fill="currentColor" stroke="none"/>',
  trash: '<path d="M3 6h18"/><path d="M8 6V4h8v2"/><path d="m6 6 1 14h10l1-14"/>',
  split: '<path d="M12 3v18"/><path d="M6 8l-4 4 4 4"/><path d="M18 8l4 4-4 4"/>',
  undo: '<path d="M9 14 4 9l5-5"/><path d="M4 9h10a6 6 0 0 1 0 12h-3"/>',
  check: '<path d="m5 12 5 5 9-10"/>',
  download: '<path d="M12 3v12"/><path d="m7 11 5 5 5-5"/><path d="M5 19h14"/>',
  settings: '<circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.7 1.7 0 0 0 .34 1.87l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.7 1.7 0 0 0-1.87-.34 1.7 1.7 0 0 0-1 1.55V21a2 2 0 1 1-4 0v-.09a1.7 1.7 0 0 0-1.11-1.55 1.7 1.7 0 0 0-1.87.34l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06A1.7 1.7 0 0 0 4.6 15a1.7 1.7 0 0 0-1.55-1H3a2 2 0 1 1 0-4h.09A1.7 1.7 0 0 0 4.6 8.9a1.7 1.7 0 0 0-.34-1.87l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06A1.7 1.7 0 0 0 8.96 4.6H9a1.7 1.7 0 0 0 1-1.55V3a2 2 0 1 1 4 0v.09a1.7 1.7 0 0 0 1 1.55 1.7 1.7 0 0 0 1.87-.34l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.7 1.7 0 0 0-.34 1.87V9a1.7 1.7 0 0 0 1.55 1H21a2 2 0 1 1 0 4h-.09a1.7 1.7 0 0 0-1.51 1z"/>',
};

const ico = (name) => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${ICON[name] || ''}</svg>`;
const setIcon = (el, name) => { if (el) el.innerHTML = ico(name); };
$$('[data-icon]').forEach((el) => { el.innerHTML = ico(el.dataset.icon); });

const el = (tag, cls, text) => {
  const node = document.createElement(tag);
  if (cls) node.className = cls;
  if (text != null) node.textContent = text;
  return node;
};

const store = {
  get(k, d) { try { const v = localStorage.getItem('sx.' + k); return v === null ? d : JSON.parse(v); } catch { return d; } },
  set(k, v) { try { localStorage.setItem('sx.' + k, JSON.stringify(v)); } catch { } },
};

const fmt = (s) => {
  s = Math.max(0, Math.round(s || 0));
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
};
const displayName = (n) => String(n || '').replace(/\.[^.]+$/, '').replace(/_+/g, ' ');
const hueOf = (n) => { let h = 0; for (const c of String(n)) h = (h * 31 + c.codePointAt(0)) >>> 0; return h % 360; };

const PREVIEW_ID = 'myinstants-preview';

const state = {
  interfaceScale: 100,
  volume: 1,
  lastVolume: 1,
  muted: false,
  listeningVolume: 1,
  lastListeningVolume: 1,
  listeningMuted: false,
  dragging: false,
  draggingListening: false,
  loopAll: false,
  compact: false,
  tab: 'sounds',
  sounds: [],
  active: new Map(),
  devices: null,
  routing: null,
  instants: new Map(),
  miUrls: [],
  miSection: 0,
  miLoading: false,
  miMore: false,
  miHomeLoaded: false,
  previewUrl: '',
  previewPlaying: false,
  previewLoading: false,
  ytPlaying: false,
  ytStatusVisible: false,
  ytStatusText: '',
  maximized: false,
  board: { id: '', name: 'Offline library', loop: false, count: 0 },
  hotkeyRecording: null,
  clickRestart: false,
  allowOverlap: false,
  clickRestart: false,
  allowOverlap: false,
};

const pads = new Map();

const grid = $('#grid');
const emptyEl = $('#empty');
const noMatch = $('#nomatch');
const search = $('#search');
const stopBtn = $('#stopAll');
const countEl = $('#count');
const volBroadcast = $('#volBroadcast');
const volListening = $('#volListening');
const muteBroadcastBtn = $('#muteBroadcast');
const muteListeningBtn = $('#muteListening');
const broadcastVal = $('#broadcastVal');
const broadcastSlider = $('#broadcastSlider');
const listeningVal = $('#listeningVal');
const listeningSlider = $('#listeningSlider');
const menu = $('#menu');
const toasts = $('#toasts');
const dropEl = $('#drop');
const tabsBar = $('#tabs');
const tabIndicator = $('#tabIndicator');
const modalRoot = $('#modalRoot');

function toast(text, kind = 'info', ms = 3200) {
  if (!text) return;
  const t = el('div', 'toast ' + kind, text);
  toasts.append(t);
  anim(t, [{ opacity: 0, transform: 'translateY(14px) scale(.96)' }, { opacity: 1, transform: 'none' }], { duration: 280, easing: SPRING });
  setTimeout(() => {
    const a = anim(t, [{ opacity: 1 }, { opacity: 0, transform: 'translateY(6px)' }], { duration: 200, fill: 'forwards' });
    if (a) a.onfinish = () => t.remove(); else t.remove();
  }, ms);
  while (toasts.children.length > 4) toasts.firstElementChild.remove();
}

const views = { sounds: $('#view-sounds'), myinstants: $('#view-myinstants'), youtube: $('#view-youtube') };

function moveIndicator(btn) {
  if (!btn) return;
  tabIndicator.style.left = btn.offsetLeft + 'px';
  tabIndicator.style.width = btn.offsetWidth + 'px';
}

function setTab(name) {
  if (!views[name]) return;
  const changing = state.tab !== name;
  state.tab = name;
  for (const [key, view] of Object.entries(views)) {
    const on = key === name;
    view.classList.toggle('active', on);
    view.hidden = !on;
  }
  $$('.tab', tabsBar).forEach((b) => {
    const on = b.dataset.tab === name;
    b.classList.toggle('active', on);
    b.setAttribute('aria-selected', String(on));
    if (on) moveIndicator(b);
  });
  if (changing) closeMenu();
  syncYouTubeOverlay();
  if (name === 'youtube') setTimeout(scheduleYtSync, 380);
  if (name === 'myinstants' && !state.miHomeLoaded) {
    state.miHomeLoaded = true;
    requestInstantsHome();
  }
  if (name === 'sounds') search.focus({ preventScroll: true });
}

tabsBar.addEventListener('click', (e) => {
  const b = e.target.closest('.tab');
  if (b) setTab(b.dataset.tab);
});

const volumeBinders = { broadcast: null, listening: null, mic: null };

function paintVolumeBubble(slider, bubble, v, muted) {
  const pct = Math.round(v * 100);
  slider.style.setProperty('--p', String(v / 2));
  bubble.textContent = pct + '%';
  bubble.classList.toggle('off', pct === 100 || pct === 200);
  bubble.classList.toggle('muted', !!muted);
}

function paintBroadcastVolume() {
  const v = clamp(state.volume, 0, 2);
  volBroadcast.value = String(v);
  volBroadcast.style.setProperty('--v', (v / 2 * 100) + '%');
  const off = state.muted || v === 0;
  setIcon(muteBroadcastBtn, off ? 'muted' : 'volume');
  muteBroadcastBtn.setAttribute('aria-pressed', String(state.muted));
  muteBroadcastBtn.title = state.muted ? 'Unmute broadcast' : 'Mute broadcast';
  paintVolumeBubble(broadcastSlider, broadcastVal, v, state.muted);
  if (volumeBinders.broadcast) volumeBinders.broadcast(v, state.muted);
}

const ECHO_LOCK_MS = 500;
const volumeLock = { broadcast: 0, listening: 0, mic: 0 };
const volumeUnlocked = (which) => performance.now() >= volumeLock[which];

let broadcastSendQueued = false;
function sendBroadcastVolume() {
  volumeLock.broadcast = performance.now() + ECHO_LOCK_MS;
  if (broadcastSendQueued) return;
  broadcastSendQueued = true;
  requestAnimationFrame(() => {
    broadcastSendQueued = false;
    post({ type: 'setVolume', value: state.muted ? 0 : clamp(state.volume, 0, 2) });
  });
}

function paintListeningVolume() {
  const v = clamp(state.listeningVolume, 0, 2);
  volListening.value = String(v);
  volListening.style.setProperty('--v', (v / 2 * 100) + '%');
  const off = state.listeningMuted || v === 0;
  setIcon(muteListeningBtn, off ? 'muted' : 'volume');
  muteListeningBtn.setAttribute('aria-pressed', String(state.listeningMuted));
  muteListeningBtn.title = state.listeningMuted ? 'Unmute listening' : 'Mute listening';
  paintVolumeBubble(listeningSlider, listeningVal, v, state.listeningMuted);
  if (volumeBinders.listening) volumeBinders.listening(v, state.listeningMuted);
}

let listeningSendQueued = false;
function sendListeningVolume() {
  volumeLock.listening = performance.now() + ECHO_LOCK_MS;
  if (listeningSendQueued) return;
  listeningSendQueued = true;
  requestAnimationFrame(() => {
    listeningSendQueued = false;
    post({ type: 'routing.set', listeningVolume: state.listeningMuted ? 0 : clamp(state.listeningVolume, 0, 2) });
  });
}

function endVolumeDrag() { state.dragging = false; state.draggingListening = false; }
volBroadcast.addEventListener('pointerdown', () => { state.dragging = true; });
volBroadcast.addEventListener('change', endVolumeDrag);
addEventListener('pointerup', endVolumeDrag);
addEventListener('pointercancel', endVolumeDrag);
function onBroadcastInput(raw) {
  state.dragging = true;
  state.muted = false;
  state.volume = clamp(Number(raw) || 0, 0, 2);
  if (state.volume > 0) state.lastVolume = state.volume;
  paintBroadcastVolume();
  sendBroadcastVolume();
}
function toggleBroadcastMute() {
  state.muted = !state.muted;
  if (!state.muted && state.volume === 0) state.volume = state.lastVolume || 1;
  paintBroadcastVolume();
  sendBroadcastVolume();
}
volBroadcast.addEventListener('input', () => onBroadcastInput(volBroadcast.value));
muteBroadcastBtn.addEventListener('click', toggleBroadcastMute);

volListening.addEventListener('pointerdown', () => { state.draggingListening = true; });
volListening.addEventListener('change', endVolumeDrag);
function onListeningInput(raw) {
  state.draggingListening = true;
  state.listeningMuted = false;
  state.listeningVolume = clamp(Number(raw) || 0, 0, 2);
  if (state.listeningVolume > 0) state.lastListeningVolume = state.listeningVolume;
  paintListeningVolume();
  sendListeningVolume();
}
function toggleListeningMute() {
  state.listeningMuted = !state.listeningMuted;
  if (!state.listeningMuted && state.listeningVolume === 0) state.listeningVolume = state.lastListeningVolume || 1;
  paintListeningVolume();
  sendListeningVolume();
}
volListening.addEventListener('input', () => onListeningInput(volListening.value));
muteListeningBtn.addEventListener('click', toggleListeningMute);

let lastMicVolume = 1;
let micSendQueued = false;
function micVolume() {
  const v = Number(state.routing && state.routing.microphoneVolume);
  return Number.isFinite(v) ? clamp(v, 0, 2) : 1;
}
function setMicVolume(raw) {
  const v = clamp(Number(raw) || 0, 0, 2);
  if (v > 0) lastMicVolume = v;
  if (state.routing) state.routing.microphoneVolume = v;
  volumeLock.mic = performance.now() + ECHO_LOCK_MS;
  if (volumeBinders.mic) volumeBinders.mic(v);
  applyRoutingToUI();
  if (micSendQueued) return;
  micSendQueued = true;
  requestAnimationFrame(() => {
    micSendQueued = false;
    post({ type: 'routing.set', microphoneVolume: micVolume() });
  });
}
function toggleMicMute() { setMicVolume(micVolume() === 0 ? (lastMicVolume || 1) : 0); }

function syncLoopAll() {
  const b = $('#loopAll');
  b.setAttribute('aria-pressed', String(state.loopAll));
  for (const pad of pads.values()) pad.el.classList.toggle('loop', !!(state.loopAll || state.board.loop || (pad.data && pad.data.loop)));
}
$('#loopAll').addEventListener('click', () => {
  state.loopAll = !state.loopAll;
  syncLoopAll();
  post({ type: 'setLoopAll', value: state.loopAll });
});

function syncCompact() {
  grid.classList.toggle('list', state.compact);
  $('#miGrid').classList.toggle('list', state.compact);
  $('#miSkeleton').classList.toggle('list', state.compact);
  setIcon($('#density'), state.compact ? 'grid' : 'list');
  setIcon($('#miDensity'), state.compact ? 'grid' : 'list');
}
$('#density').addEventListener('click', () => {
  state.compact = !state.compact;
  syncCompact();
  post({ type: 'setCompact', value: state.compact });
});

$('#miDensity').addEventListener('click', () => $('#density').click());


const boardNameEl = $('#boardName');
const boardSubEl = $('#boardSub');

function syncBoardUI() {
  if (boardNameEl) boardNameEl.textContent = state.board.name || 'Offline library';
  if (boardSubEl) {
    const n = Number(state.board.count || 0);
    boardSubEl.textContent = n === 1 ? '1 sound' : `${n} sounds`;
  }
}

function dangerPanel(onDelete) {
  const panel = el('div', 'card-panel danger-panel');
  const head = el('div', 'card-panel-head');
  head.append(el('h3', null, 'Danger zone'));
  const row = el('div', 'setting-row');
  const text = el('div', 'setting-text');
  text.append(el('div', 'setting-title', 'Delete all sounds'));
  text.append(el('div', 'mini-note', 'Removes every sound from your offline library. This cannot be undone.'));
  const btn = button('Delete all sounds', 'btn danger');
  const idle = ico('trash') + '<span>Delete all sounds</span>';
  btn.innerHTML = idle;
  row.append(text, btn);
  panel.append(head, row);
  btn.addEventListener('click', () => {
    if (btn.dataset.armed !== 'true') {
      btn.dataset.armed = 'true';
      btn.innerHTML = ico('trash') + '<span>Click again to delete</span>';
      btn.classList.add('armed');
      setTimeout(() => { if (btn.isConnected) { btn.dataset.armed = 'false'; btn.innerHTML = idle; btn.classList.remove('armed'); } }, 2500);
      return;
    }
    post({ type: 'board.delete', id: state.board.id });
    onDelete();
  });
  return panel;
}
function updateCount() {
  const n = state.active.size
    + (state.previewPlaying || state.previewLoading ? 1 : 0)
    + (state.ytPlaying ? 1 : 0);
  countEl.textContent = n || '';
  stopBtn.disabled = n === 0;
  stopBtn.classList.toggle('live', n > 0);
}

function markPlaying(id) {
  const pad = pads.get(id);
  if (!pad) return;
  state.active.set(id, 0);
  pad.restartAt = 0;
  pad.el.classList.remove('stopping');
  pad.el.classList.add('playing');
  updateCount();
}

function padDurationText(pad) {
  const d = pad?.data?.duration;
  return d > 0 ? fmt(d) : '';
}

function markEnded(id) {
  const pad = pads.get(id);
  if (pad && pad.restartAt && performance.now() - pad.restartAt < 500) return;
  state.active.delete(id);
  if (pad) {
    pad.restartAt = 0;
    pad.el.classList.remove('playing', 'stopping');
    pad.fill.style.transform = 'scaleX(0)';
    pad.time.textContent = padDurationText(pad);
    pad.rem = null;
  }
  updateCount();
}

function trigger(id) {
  const pad = pads.get(id);
  if (!pad) return;
  const wasActive = state.active.has(id);
  post({ type: 'toggle', id, restart: false });
  if (wasActive) {
    if (state.clickRestart) {
      pad.restartAt = performance.now();
      pad.el.classList.remove('stopping');
      pad.el.classList.add('playing');
      pad.fill.style.transform = 'scaleX(0)';
      pad.rem = null;
      pad.time.textContent = pad.data?.duration > 0 ? fmt(pad.data.duration) : pad.time.textContent;
    } else {
      pad.el.classList.add('stopping');
    }
  } else {
    markPlaying(id);
    pad.restartAt = 0;
    pad.el.classList.remove('stopping');
    pad.rem = null;
    pad.time.textContent = pad.data?.duration > 0 ? fmt(pad.data.duration) : pad.time.textContent;
  }
}

function stopAll() {
  post({ type: 'stopAll' });
  state.active.forEach((_, id) => pads.get(id)?.el.classList.add('stopping'));
}

function onProgress(items, youtube) {
  const seen = new Set();
  for (const it of items || []) {
    if (it.id === PREVIEW_ID) { onPreviewProgress(it); continue; }
    const pad = pads.get(it.id);
    if (!pad) continue;
    seen.add(it.id);
    if (!state.active.has(it.id)) {
      state.active.set(it.id, 0);
      pad.el.classList.add('playing');
      pad.el.classList.remove('stopping');
      updateCount();
    }
    const p = clamp(Number(it.progress) || 0, 0, 1);
    if (pad.restartAt && performance.now() - pad.restartAt < 500 && p > 0.85) {
      pad.fill.style.transform = 'scaleX(0)';
      if (it.duration > 0) { pad.rem = null; pad.time.textContent = fmt(it.duration); }
      continue;
    }
    if (pad.restartAt && p < 0.2) pad.restartAt = 0;
    pad.fill.style.transform = `scaleX(${p})`;
    if (it.duration > 0) {
      const rem = Math.max(0, Math.ceil(it.duration * (1 - p)));
      if (rem !== pad.rem) { pad.rem = rem; pad.time.textContent = fmt(rem); }
    }
    pad.el.classList.toggle('loop', !!(state.loopAll || state.board.loop || it.loop || (pad.data && pad.data.loop)));
  }
  for (const id of [...state.active.keys()]) if (!seen.has(id)) markEnded(id);
  if (typeof youtube === 'boolean') setYtPlaying(youtube);
}

function createPad(data) {
  const b = el('button', 'pad');
  b.type = 'button';
  b.innerHTML = '<span class="fill"></span><span class="key"></span><span class="label"></span>' +
    `<span class="meta"><span class="eq"><i></i><i></i><i></i></span><span class="loop-badge" aria-hidden="true">${ico('repeat')}</span><span class="time"></span></span>`;
  const pad = {
    id: data.id,
    data,
    el: b,
    fill: $('.fill', b),
    label: $('.label', b),
    time: $('.time', b),
    key: $('.key', b),
    rem: null,
  };
  b.addEventListener('pointerdown', (e) => { if (e.button === 0) ripple(b, e); });
  b.addEventListener('click', (e) => {
    if (e.detail) b.blur();
    trigger(pad.id);
  });
  b.addEventListener('contextmenu', (e) => {
    e.preventDefault();
    e.stopPropagation();
    openMenu(pad.id, e.clientX, e.clientY);
  });
  pads.set(data.id, pad);
  return pad;
}

function updatePad(pad) {
  const d = pad.data;
  pad.el.style.setProperty('--hue', hueOf(d.name || d.id));
  pad.el.title = displayName(d.name);
  pad.label.textContent = displayName(d.name);
  pad.el.classList.toggle('loop', !!(state.loopAll || state.board.loop || d.loop));
  if (!state.active.has(d.id) && !pad.rem) pad.time.textContent = d.duration > 0 ? fmt(d.duration) : '';
}

function dropPad(id) {
  const pad = pads.get(id);
  if (!pad) return;
  pads.delete(id);
  if (state.active.delete(id)) updateCount();
  pad.el.classList.add('leaving');
  const a = anim(pad.el, [{ opacity: 1, transform: 'scale(1)' }, { opacity: 0, transform: 'scale(.82)' }], { duration: 200, easing: 'ease-in', fill: 'forwards' });
  if (a) a.onfinish = () => pad.el.remove(); else pad.el.remove();
}

function onLibrary(sounds, board) {
  state.sounds = Array.isArray(sounds) ? sounds : [];
  if (board) { state.board = { ...state.board, ...board }; syncBoardUI(); }
  const wanted = new Set(state.sounds.map((s) => s.id));
  for (const id of [...pads.keys()]) if (!wanted.has(id)) dropPad(id);

  for (const s of state.sounds) {
    let pad = pads.get(s.id);
    if (!pad) pad = createPad(s);
    pad.data = s;
    pad.id = s.id;
    updatePad(pad);
  }
  for (const s of state.sounds) {
    const pad = pads.get(s.id);
    if (pad) grid.appendChild(pad.el);
  }
  applyFilter();
}

function ripple(node, ev) {
  if (reduceMotion) return;
  const r = node.getBoundingClientRect();
  const size = Math.hypot(r.width, r.height) * 2;
  const s = document.createElement('span');
  s.className = 'ripple';
  s.style.cssText = `width:${size}px;height:${size}px;left:${ev.clientX - r.left - size / 2}px;top:${ev.clientY - r.top - size / 2}px`;
  node.append(s);
  s.addEventListener('animationend', () => s.remove());
}

const pulse = (node) => anim(node, [{ transform: 'scale(.93)' }, { transform: 'scale(1)' }], { duration: 260, easing: SPRING });

function applyFilter() {
  const q = search.value.trim().toLowerCase();
  const visible = [];
  for (const s of state.sounds) {
    const pad = pads.get(s.id);
    if (!pad) continue;
    const show = !q || String(s.name).toLowerCase().includes(q);
    pad.el.hidden = !show;
    if (show) {
      visible.push(s.id);
      pad.key.textContent = s.hotkey || '';
    } else {
      pad.key.textContent = '';
    }
  }
  emptyEl.hidden = state.sounds.length > 0;
  noMatch.hidden = !(state.sounds.length > 0 && visible.length === 0);
  $('span', noMatch).textContent = search.value.trim();
  search.placeholder = state.sounds.length
    ? `Search ${state.sounds.length} sound${state.sounds.length === 1 ? '' : 's'}…  ( / )`
    : 'Search sounds…';
  state.visibleIds = visible;
}

search.addEventListener('input', applyFilter);
search.addEventListener('keydown', (e) => {
  if (e.key === 'Enter' && state.visibleIds && state.visibleIds[0]) {
    trigger(state.visibleIds[0]);
    const pad = pads.get(state.visibleIds[0]);
    if (pad) pulse(pad.el);
  }
});
$('#clear').addEventListener('click', () => { search.value = ''; applyFilter(); search.focus(); });

let menuFor = null;

function openMenu(id, x, y) {
  const pad = pads.get(id);
  if (!pad) return;
  menuFor = id;
  const loop = !!pad.data.loop;
  const playing = state.active.has(id);
  menu.innerHTML =
    (playing
      ? `<button role="menuitem" data-act="stop">${ico('stop')}<span>Stop sound</span></button>`
      : `<button role="menuitem" data-act="play">${ico('play')}<span>Play</span></button>`) +
    `<button role="menuitemcheckbox" aria-checked="${loop}" data-act="loop">${ico('repeat')}<span>Loop</span><span class="check">${ico('check')}</span></button>` +
    `<button role="menuitem" data-act="settings">${ico('settings')}<span>Sound settings</span></button>` +
    `<button role="menuitem" data-act="edit">${ico('scissors')}<span>Edit sound</span></button>` +
    '<hr>' +
    `<button role="menuitem" data-act="reveal">${ico('folder')}<span>Show in folder</span></button>` +
    `<button role="menuitem" class="danger" data-act="remove">${ico('trash')}<span>Remove sound</span></button>`;
  menu.hidden = false;
  const w = menu.offsetWidth;
  const h = menu.offsetHeight;
  const px = Math.max(8, Math.min(x, innerWidth - w - 8));
  const py = Math.max(8, Math.min(y, innerHeight - h - 8));
  menu.style.left = px + 'px';
  menu.style.top = py + 'px';
  menu.style.transformOrigin = `${x - px}px ${y - py}px`;
  anim(menu, [{ opacity: 0, transform: 'scale(.9)' }, { opacity: 1, transform: 'scale(1)' }], { duration: 160, easing: EASE });
  $('button', menu).focus({ preventScroll: true });
}

function closeMenu() {
  menu.hidden = true;
  menuFor = null;
}

menu.addEventListener('click', (e) => {
  const b = e.target.closest('button');
  if (!b) return;
  const id = menuFor;
  const act = b.dataset.act;
  const pad = pads.get(id);
  if (!pad) { closeMenu(); return; }
  if (act === 'loop') {
    const loop = b.getAttribute('aria-checked') !== 'true';
    pad.data.loop = loop;
    pad.el.classList.toggle('loop', loop);
    post({ type: 'sound.loop', id, value: loop });
    closeMenu();
    return;
  }
  closeMenu();
  if (act === 'stop') {
    if (state.active.has(id)) {
      post({ type: 'stop', id });
      pad.el.classList.add('stopping');
    }
  }
  else if (act === 'play') {
    const wasActive = state.active.has(id);
    post({ type: 'toggle', id, restart: true });
    const pad = pads.get(id);
    if (pad) {
      pad.restartAt = wasActive ? performance.now() : 0;
      pad.rem = null;
      pad.el.classList.remove('stopping');
      pad.el.classList.add('playing');
      pad.fill.style.transform = 'scaleX(0)';
      if (pad.data?.duration > 0) pad.time.textContent = fmt(pad.data.duration);
      if (!wasActive) { state.active.set(id, 0); updateCount(); }
    }
  }
  else if (act === 'settings') openSoundSettings(id);
  else if (act === 'edit') openSoundEditor(id);
  else if (act === 'reveal') post({ type: 'reveal', id });
  else if (act === 'remove') post({ type: 'remove', id });
});

addEventListener('pointerdown', (e) => {
  if (!menu.hidden && !menu.contains(e.target)) closeMenu();
}, true);
addEventListener('blur', closeMenu);
addEventListener('resize', closeMenu);
addEventListener('scroll', closeMenu, true);
addEventListener('contextmenu', (e) => { if (!(e.target instanceof HTMLInputElement) && !(e.target instanceof HTMLTextAreaElement)) e.preventDefault(); });

let modal = null;

function closeModal() {
  if (!modal) return;
  const m = modal;
  modal = null;
  m.backdrop.remove();
  $$('.dd-pop').forEach((p) => p.remove());
  syncYouTubeOverlay();
  if (m.onClose) m.onClose();
}

function openModal({ title, subtitle, body, footer, onClose, wide = false }) {
  closeMenu();
  closeModal();
  const backdrop = el('div', 'modal-backdrop');
  const card = el('div', 'modal-card' + (wide ? ' modal-wide' : ''));
  const head = el('div', 'modal-head');
  const titles = el('div', 'modal-title');
  titles.append(el('h2', null, title));
  if (subtitle) titles.append(el('p', null, subtitle));
  const close = el('button', 'modal-close');
  close.type = 'button';
  close.setAttribute('aria-label', 'Close');
  close.innerHTML = ico('close');
  close.addEventListener('click', closeModal);
  head.append(titles, close);

  const content = el('div', 'modal-body');
  content.append(body);

  let foot;
  if (footer) {
    foot = footer;
    foot.classList.add('modal-foot');
  } else {
    foot = el('div', 'modal-foot');
    const spacer = el('div', 'spacer');
    const closeBtn = button('Close', 'btn subtle');
    closeBtn.addEventListener('click', closeModal);
    foot.append(spacer, closeBtn);
  }

  card.append(head, content, foot);
  backdrop.append(card);
  backdrop.addEventListener('pointerdown', (e) => { if (e.target === backdrop) closeModal(); });
  modalRoot.append(backdrop);
  modal = { backdrop, card, onClose };
  syncYouTubeOverlay();
  const focusable = card.querySelector('input, select, button:not(.modal-close)');
  requestAnimationFrame(() => focusable && focusable.focus());
  return { close: closeModal, body: content, card };
}

function button(label, cls = 'btn') {
  const b = el('button', cls, label);
  b.type = 'button';
  return b;
}

function switchRow(label, pressed, onChange) {
  const b = el('button', 'switch');
  b.type = 'button';
  b.setAttribute('aria-pressed', String(!!pressed));
  b.innerHTML = '<span class="track"></span><span class="switch-label"></span>';
  $('.switch-label', b).textContent = label;
  b.addEventListener('click', () => {
    if (b.disabled) return;
    const next = b.getAttribute('aria-pressed') !== 'true';
    b.setAttribute('aria-pressed', String(next));
    if (onChange) onChange(next);
  });
  return b;
}

function field(labelText, control) {
  const f = el('div', 'field');
  f.append(el('label', null, labelText), control);
  return f;
}


const previewWaiters = new Map();
function onSoundPreview(m) {
  const w = previewWaiters.get(m.id);
  if (!w) return;
  previewWaiters.delete(m.id);
  clearTimeout(w.timer);
  if (m.ok && m.file) w.resolve(m.file); else w.reject(new Error(m.error || 'conversion failed'));
}

function openSoundEditor(id) {
  const d = state.sounds.find(s => s.id === id);
  if (!d) return;
  const fileUrl = 'https://media.local/' + encodeURIComponent(d.file || '');
  const AC = window.AudioContext || window.webkitAudioContext;
  const MIN_CLIP = 0.05;
  const BINS = 4000;

  let ac = null;
  let buf = null;
  let peaks = null;
  let peakMax = 0.05;
  let sourceLen = Number(d.duration) || 0;
  let segs = [{ a: 0, b: sourceLen }];
  let selected = 0;
  let head = 0;
  let dirty = false;
  let closed = false;
  let saving = false;
  let scrubbing = false;
  let resumeAfterScrub = false;
  const history = [];

  let playing = false;
  let playCtx0 = 0;
  let playHead0 = 0;
  let raf = 0;
  let sources = [];

  const body = el('div', 'sound-edit');

  const edBtn = (icon, label, tip, cls = '') => {
    const b = button('', 'btn subtle ' + cls);
    b.innerHTML = ico(icon) + '<span>' + label + '</span>';
    b.title = tip;
    return b;
  };
  const bar = el('div', 'ed-bar');
  const playBtn = edBtn('play', 'Play', 'Play / pause (Space)', 'ed-play');
  const splitBtn = edBtn('split', 'Split', 'Split at the playhead (S)');
  const delBtn = edBtn('trash', 'Delete', 'Delete the selected clip (Del)', 'ed-del');
  const undoBtn = edBtn('undo', 'Undo', 'Undo (Ctrl+Z)');
  const clock = el('div', 'ed-clock', '0:00.00 / 0:00.00');
  bar.append(playBtn, el('div', 'ed-sep'), splitBtn, delBtn, undoBtn, clock);

  const track = el('div', 'ed-track loading');
  const clipsEl = el('div', 'ed-clips');
  const headEl = el('div', 'ed-head');
  track.append(clipsEl, headEl);

  const status = el('div', 'mini-note ed-status');
  body.append(bar, track, status);

  const foot = el('div', 'modal-foot');
  const cancel = button('Cancel', 'btn subtle');
  const save = button('Save', 'btn primary');
  foot.append(el('div', 'spacer'), cancel, save);

  const fmtSec = (s) => {
    s = Math.max(0, Number(s) || 0);
    return Math.floor(s / 60) + ':' + (s % 60).toFixed(2).padStart(5, '0');
  };
  const total = () => segs.reduce((n, s) => n + (s.b - s.a), 0);
  const locate = (t) => {
    let offset = 0;
    for (let i = 0; i < segs.length; i++) {
      const len = segs[i].b - segs[i].a;
      if (t < offset + len || i === segs.length - 1) return { i, offset };
      offset += len;
    }
    return { i: 0, offset: 0 };
  };
  const offsetOf = (idx) => segs.slice(0, idx).reduce((n, s) => n + (s.b - s.a), 0);

  function canSplit() {
    if (!buf) return false;
    const { i, offset } = locate(head);
    const inner = head - offset;
    const len = segs[i].b - segs[i].a;
    return inner > MIN_CLIP && len - inner > MIN_CLIP;
  }

  function updateUi() {
    const t = total();
    clock.textContent = fmtSec(head) + ' / ' + fmtSec(t);
    headEl.style.left = (t ? clamp(head / t, 0, 1) * 100 : 0) + '%';
    const playState = playing ? 'pause' : 'play';
    if (playBtn.dataset.state !== playState) {
      playBtn.dataset.state = playState;
      playBtn.innerHTML = ico(playState) + '<span>' + (playing ? 'Pause' : 'Play') + '</span>';
    }
    playBtn.disabled = !buf;
    splitBtn.disabled = !canSplit();
    delBtn.disabled = !buf || segs.length < 2;
    undoBtn.disabled = !history.length;
    save.disabled = !dirty || saving;
    [...clipsEl.children].forEach((c, i) => c.classList.toggle('selected', i === selected));
  }

  function peakRange(t0, t1) {
    if (!peaks || !sourceLen) return [0, 0];
    const i0 = clamp(Math.floor(t0 / sourceLen * BINS), 0, BINS - 1);
    const i1 = clamp(Math.max(i0 + 1, Math.ceil(t1 / sourceLen * BINS)), 1, BINS);
    let lo = 0, hi = 0;
    for (let i = i0; i < i1; i++) {
      if (peaks.min[i] < lo) lo = peaks.min[i];
      if (peaks.max[i] > hi) hi = peaks.max[i];
    }
    return [lo, hi];
  }

  function drawClip(cv, seg) {
    const host = cv.parentElement;
    const w = host.clientWidth, h = host.clientHeight;
    if (!w || !h) return;
    const dpr = window.devicePixelRatio || 1;
    cv.width = Math.round(w * dpr);
    cv.height = Math.round(h * dpr);
    cv.style.width = w + 'px';
    cv.style.height = h + 'px';
    const g = cv.getContext('2d');
    g.scale(dpr, dpr);
    const mid = h / 2;
    const scale = (h / 2) * 0.9 / peakMax;
    const n = Math.max(2, Math.floor(w / 2));
    const top = [], bottom = [];
    for (let k = 0; k <= n; k++) {
      const t0 = seg.a + (k / (n + 1)) * (seg.b - seg.a);
      const t1 = seg.a + ((k + 1) / (n + 1)) * (seg.b - seg.a);
      const [lo, hi] = peaks ? peakRange(t0, t1) : [-0.02, 0.02];
      const x = (k / n) * w;
      top.push([x, Math.min(mid - 1, mid - hi * scale)]);
      bottom.push([x, Math.max(mid + 1, mid - lo * scale)]);
    }
    g.beginPath();
    top.forEach(([x, y], i) => (i ? g.lineTo(x, y) : g.moveTo(x, y)));
    for (let i = bottom.length - 1; i >= 0; i--) g.lineTo(bottom[i][0], bottom[i][1]);
    g.closePath();
    g.fillStyle = peaks ? 'rgba(130, 228, 190, .38)' : 'rgba(130, 228, 190, .12)';
    g.fill();
    g.lineJoin = 'miter';
    g.lineWidth = 1.25;
    g.strokeStyle = peaks ? 'rgba(190, 248, 224, .95)' : 'rgba(190, 248, 224, .3)';
    g.stroke();
    g.beginPath();
    g.moveTo(0, mid + .5);
    g.lineTo(w, mid + .5);
    g.strokeStyle = 'rgba(255, 255, 255, .08)';
    g.lineWidth = 1;
    g.stroke();
  }

  function drawAll() {
    [...clipsEl.children].forEach((c, i) => { const cv = c.firstChild; if (cv && segs[i]) drawClip(cv, segs[i]); });
  }

  function renderClips() {
    clipsEl.textContent = '';
    segs.forEach((s) => {
      const c = el('div', 'ed-clip');
      c.style.flex = '0 0 ' + ((s.b - s.a) / (total() || 1) * 100) + '%';
      c.append(document.createElement('canvas'));
      clipsEl.append(c);
    });
    drawAll();
    updateUi();
  }

  const snapshot = () => history.push(JSON.stringify({ segs, selected, head }));

  function stopSources() {
    sources.forEach((s) => { try { s.onended = null; s.stop(); } catch { } });
    sources = [];
  }

  function pause() {
    if (!playing) return;
    head = Math.min(total(), playHead0 + Math.max(0, ac.currentTime - playCtx0));
    stopSources();
    playing = false;
    cancelAnimationFrame(raf);
    updateUi();
  }

  function play() {
    if (!buf || !ac || playing) return;
    ac.resume?.();
    if (head >= total() - 0.01) head = 0;
    const t0 = ac.currentTime + 0.05;
    let off = 0;
    for (const s of segs) {
      const len = s.b - s.a;
      if (head >= off + len) { off += len; continue; }
      const inner = Math.max(0, head - off);
      const src = ac.createBufferSource();
      src.buffer = buf;
      src.connect(ac.destination);
      src.start(t0 + (off + inner - head), s.a + inner, len - inner);
      sources.push(src);
      off += len;
    }
    playCtx0 = t0;
    playHead0 = head;
    playing = true;
    const tick = () => {
      if (!playing) return;
      head = Math.min(total(), playHead0 + Math.max(0, ac.currentTime - playCtx0));
      if (head >= total() - 0.003) {
        stopSources();
        playing = false;
        head = total();
      }
      const i = locate(head).i;
      if (i !== selected) selected = i;
      updateUi();
      if (playing) raf = requestAnimationFrame(tick);
    };
    raf = requestAnimationFrame(tick);
    updateUi();
  }

  const togglePlay = () => { playing ? pause() : play(); };

  function split() {
    if (!canSplit()) return;
    pause();
    const { i, offset } = locate(head);
    const s = segs[i];
    const cut = s.a + (head - offset);
    snapshot();
    segs = [...segs.slice(0, i), { a: s.a, b: cut }, { a: cut, b: s.b }, ...segs.slice(i + 1)];
    selected = i + 1;
    dirty = true;
    renderClips();
  }

  function removeSelected() {
    if (!buf || segs.length < 2) return;
    pause();
    snapshot();
    const cutAt = offsetOf(selected);
    segs = segs.filter((_, i) => i !== selected);
    head = Math.min(cutAt, total());
    selected = locate(head).i;
    dirty = true;
    renderClips();
  }

  function undo() {
    if (!history.length) return;
    pause();
    const prev = JSON.parse(history.pop());
    segs = prev.segs;
    selected = prev.selected;
    head = prev.head;
    dirty = history.length > 0;
    renderClips();
  }

  function seekFromX(clientX) {
    const r = track.getBoundingClientRect();
    const t = total();
    head = clamp((clientX - r.left) / Math.max(1, r.width), 0, 1) * t;
    selected = locate(Math.min(head, t - 0.0001)).i;
    updateUi();
  }

  track.addEventListener('pointerdown', (e) => {
    if (!buf || e.button !== 0) return;
    resumeAfterScrub = playing;
    pause();
    scrubbing = true;
    track.setPointerCapture?.(e.pointerId);
    seekFromX(e.clientX);
  });
  track.addEventListener('pointermove', (e) => { if (scrubbing) seekFromX(e.clientX); });
  const endScrub = () => {
    if (!scrubbing) return;
    scrubbing = false;
    if (resumeAfterScrub) { resumeAfterScrub = false; play(); }
  };
  track.addEventListener('pointerup', endScrub);
  track.addEventListener('pointercancel', endScrub);

  playBtn.addEventListener('click', togglePlay);
  splitBtn.addEventListener('click', split);
  delBtn.addEventListener('click', removeSelected);
  undoBtn.addEventListener('click', undo);

  const isTyping = (t) => t instanceof HTMLInputElement || t instanceof HTMLTextAreaElement || t instanceof HTMLSelectElement;
  const eat = (e) => { e.preventDefault(); e.stopPropagation(); e.stopImmediatePropagation(); };
  const onKey = (e) => {
    if (closed || !modal || modal.card !== m.card || isTyping(e.target)) return;
    const key = e.key.toLowerCase();
    if (e.code === 'Space') { eat(e); document.activeElement?.blur?.(); togglePlay(); }
    else if (key === 's' && !e.ctrlKey && !e.metaKey && !e.altKey) { eat(e); split(); }
    else if (key === 'delete' || key === 'backspace') { eat(e); removeSelected(); }
    else if (key === 'z' && (e.ctrlKey || e.metaKey)) { eat(e); undo(); }
  };
  const onKeyUp = (e) => { if (!closed && e.code === 'Space' && !isTyping(e.target)) eat(e); };
  window.addEventListener('keydown', onKey, true);
  window.addEventListener('keyup', onKeyUp, true);

  const ro = typeof ResizeObserver === 'function' ? new ResizeObserver(() => drawAll()) : null;

  const m = openModal({
    title: 'Edit sound',
    subtitle: d.name || 'Sound',
    body,
    footer: foot,
    wide: true,
    onClose: () => {
      closed = true;
      pause();
      stopSources();
      cancelAnimationFrame(raf);
      window.removeEventListener('keydown', onKey, true);
      window.removeEventListener('keyup', onKeyUp, true);
      ro?.disconnect();
      try { ac?.close(); } catch { }
    },
  });
  ro?.observe(track);
  renderClips();

  try { ac = new AC(); } catch { status.textContent = 'Audio is not available here.'; }

  const loadBuffer = async (url) => {
    const res = await fetch(url);
    if (!res.ok) throw new Error('HTTP ' + res.status);
    const arr = await res.arrayBuffer();
    return await ac.decodeAudioData(arr);
  };
  const why = (e) => (e && (e.message || e.name)) || 'decode failed';
  const convertedCopy = () => new Promise((resolve, reject) => {
    const timer = setTimeout(() => { previewWaiters.delete(d.id); reject(new Error('conversion timed out')); }, 20000);
    previewWaiters.set(d.id, { resolve, reject, timer });
    post({ type: 'sound.preview', id: d.id });
  });

  (async () => {
    if (!ac) return;
    try {
      try {
        buf = await loadBuffer(fileUrl);
      } catch (first) {
        const file = await convertedCopy().catch((e) => { throw new Error(why(first) + ' / ' + why(e)); });
        buf = await loadBuffer('https://media.local/' + encodeURI(file));
      }
      if (closed) return;
      sourceLen = buf.duration;
      segs = [{ a: 0, b: sourceLen }];
      peaks = { min: new Float32Array(BINS), max: new Float32Array(BINS) };
      const per = buf.length / BINS;
      for (let c = 0; c < buf.numberOfChannels; c++) {
        const data = buf.getChannelData(c);
        for (let i = 0; i < BINS; i++) {
          const from = Math.floor(i * per), to = Math.min(buf.length, Math.max(from + 1, Math.floor((i + 1) * per)));
          let lo = peaks.min[i], hi = peaks.max[i];
          for (let j = from; j < to; j++) { const v = data[j]; if (v < lo) lo = v; if (v > hi) hi = v; }
          peaks.min[i] = lo;
          peaks.max[i] = hi;
        }
      }
      peakMax = 0.05;
      for (let i = 0; i < BINS; i++) peakMax = Math.max(peakMax, peaks.max[i], -peaks.min[i]);
      track.classList.remove('loading');
      renderClips();
    } catch (err) {
      if (closed) return;
      track.classList.remove('loading');
      status.textContent = 'Could not load this sound for editing (' + why(err) + ').';
    }
  })();

  save.addEventListener('click', () => {
    if (!dirty || saving || !buf) return;
    pause();
    saving = true;
    save.textContent = 'Saving…';
    updateUi();
    post({ type: 'sound.edit', id: d.id, segments: segs.map((s) => [+s.a.toFixed(5), +s.b.toFixed(5)]) });
    setTimeout(() => m.close(), 250);
  });
  cancel.addEventListener('click', m.close);
}

function openSoundSettings(id) {
  const pad = pads.get(id);
  if (!pad) return;
  const d = pad.data;
  const body = el('div', 'stack');

  const name = el('input', 'text-input');
  name.type = 'text';
  name.maxLength = 80;
  name.value = d.name || '';
  name.spellcheck = false;

  const vol = el('input');
  vol.type = 'range';
  vol.min = '0';
  vol.max = '2';
  vol.step = '0.01';
  vol.value = String(clamp(d.volume == null ? 1 : d.volume, 0, 2));
  vol.style.width = '100%';
  vol.style.setProperty('--v', (vol.value / 2 * 100) + '%');
  const volVal = el('span', 'value-pill', Math.round(vol.value * 100) + '%');
  vol.addEventListener('input', () => {
    vol.style.setProperty('--v', (vol.value / 2 * 100) + '%');
    volVal.textContent = Math.round(vol.value * 100) + '%';
  });

  const loop = switchRow('Loop this sound', !!d.loop);

  const hotkey = el('button', 'hotkey-record');
  hotkey.type = 'button';
  const hotkeyVal = el('span', 'hotkey-value', d.hotkey || 'Unbound');
  const hotkeyHint = el('span', 'hotkey-hint', 'Click to record');
  const hotkeyInner = el('span', 'hotkey-inner');
  hotkeyInner.append(hotkeyVal, hotkeyHint);
  hotkey.append(hotkeyInner);
  let hotkeyDraft = d.hotkey || '';

  const HOTKEY_MODS = { Control: 'Ctrl', Alt: 'Alt', Shift: 'Shift', Meta: 'Win' };
  const HOTKEY_MOD_ORDER = ['Ctrl', 'Alt', 'Shift', 'Win'];
  const HOTKEY_PROTECTED = new Set(['Escape', 'Tab', 'Enter', 'CapsLock']);
  function hotkeyToken(e) {
    const code = e.code || '';
    const key = e.key || '';
    if (HOTKEY_MODS[key]) return HOTKEY_MODS[key];
    if (/^Numpad[0-9]$/.test(code)) return 'Num' + code.slice(-1);
    if (code === 'NumpadAdd') return 'Num+';
    if (code === 'NumpadSubtract') return 'Num-';
    if (code === 'NumpadMultiply') return 'Num*';
    if (code === 'NumpadDivide') return 'Num/';
    if (code === 'NumpadDecimal') return 'Num.';
    if (code === 'NumpadEnter') return 'NumEnter';
    if (/^F([1-9]|1[0-9]|2[0-4])$/.test(key)) return key.toUpperCase();
    if (/^Key[A-Z]$/.test(code)) return code.slice(3);
    if (/^Digit[0-9]$/.test(code)) return code.slice(5);
    if (key === ' ') return 'Space';
    if (key.length === 1 && /[a-zA-Z0-9]/.test(key)) return key.toUpperCase();
    if (key.length === 1 && /[!@#$%^&*()_+\-=\[\]{};:'",.<>/?\\|`~]/.test(key)) return key;
    const named = { ArrowUp:'Up', ArrowDown:'Down', ArrowLeft:'Left', ArrowRight:'Right', Home:'Home', End:'End', PageUp:'PageUp', PageDown:'PageDown', Insert:'Insert', Delete:'Delete', Backspace:'Backspace', Pause:'Pause', ScrollLock:'ScrollLock', PrintScreen:'PrintScreen', ContextMenu:'Menu' };
    return named[key] || '';
  }
  function normalizeHotkeyText(text) {
    let rest = String(text || '').trim();
    if (!rest) return '';
    const mods = [];
    let matched = true;
    while (matched) {
      matched = false;
      for (const [prefix, mod] of [['CTRL+','Ctrl'],['CONTROL+','Ctrl'],['ALT+','Alt'],['SHIFT+','Shift'],['WIN+','Win'],['META+','Win'],['CMD+','Win'],['SUPER+','Win']]) {
        if (rest.length > prefix.length && rest.toUpperCase().startsWith(prefix)) {
          if (!mods.includes(mod)) mods.push(mod);
          rest = rest.slice(prefix.length);
          matched = true;
          break;
        }
      }
    }
    const up = rest.toUpperCase();
    let main = '';
    if (/^NUM[0-9]$/.test(up)) main = 'Num' + up.slice(3);
    else if (up === 'NUMADD' || up === 'NUM+') main = 'Num+';
    else if (up === 'NUMSUBTRACT' || up === 'NUM-') main = 'Num-';
    else if (up === 'NUMMULTIPLY' || up === 'NUM*') main = 'Num*';
    else if (up === 'NUMDIVIDE' || up === 'NUM/') main = 'Num/';
    else if (up === 'NUMDECIMAL' || up === 'NUM.') main = 'Num.';
    else if (up === 'NUMENTER') main = 'NumEnter';
    else if (/^F([1-9]|1[0-9]|2[0-4])$/.test(up)) main = up;
    else if (/^[A-Z0-9]$/.test(up)) main = up;
    else if (rest === ' ') main = 'Space';
    else if (rest.length === 1) main = rest;
    else {
      const named = { SPACE:'Space',UP:'Up',DOWN:'Down',LEFT:'Left',RIGHT:'Right',HOME:'Home',END:'End',PAGEUP:'PageUp',PAGEDOWN:'PageDown',INSERT:'Insert',DELETE:'Delete',BACKSPACE:'Backspace',PAUSE:'Pause',SCROLLLOCK:'ScrollLock',PRINTSCREEN:'PrintScreen',MENU:'Menu' };
      main = named[up] || '';
    }
    mods.sort((a,b) => HOTKEY_MOD_ORDER.indexOf(a) - HOTKEY_MOD_ORDER.indexOf(b));
    if (!main) return '';
    return [...mods, main].join('+');
  }
  function displayHotkey(text) { return normalizeHotkeyText(text) || String(text || ''); }

  const setHotkeyDraft = (v, recording = false, msg = '') => {
    hotkeyDraft = v || '';
    hotkeyVal.textContent = hotkeyDraft || (recording ? 'Press keys...' : 'Unbound');
    hotkeyHint.textContent = recording ? (msg || 'Press up to 3 keys. Release to save. Backspace clears, Esc cancels.') : (hotkeyDraft ? 'Click to change' : 'Click to record');
    hotkey.classList.toggle('recording', recording);
    hotkey.classList.toggle('bound', !!hotkeyDraft && !recording);
  };
  setHotkeyDraft(displayHotkey(hotkeyDraft), false);
  hotkey.addEventListener('click', () => {
    if (state.hotkeyRecording && state.hotkeyRecording.__hkStop) { state.hotkeyRecording.__hkStop(displayHotkey(hotkeyDraft)); }
    if (state.hotkeyRecording === hotkey) return;
    state.hotkeyRecording = hotkey;
    setHotkeyDraft(displayHotkey(hotkeyDraft), true);
    const pressed = new Set();
    let candidate = [];
    let committed = false;
    const finish = (value) => {
      if (committed) return;
      committed = true;
      if (state.hotkeyRecording === hotkey) state.hotkeyRecording = null;
      window.removeEventListener('keydown', onKey, true);
      window.removeEventListener('keyup', onKeyUp, true);
      hotkey.__hkStop = null;
      setHotkeyDraft(value, false);
    };
    hotkey.__hkStop = (v) => finish(v);
    const updateCandidate = () => {
      const mods = HOTKEY_MOD_ORDER.filter(m => pressed.has(m));
      const main = [...pressed].find(k => !HOTKEY_MOD_ORDER.includes(k)) || '';
      candidate = main ? [...mods, main].slice(0, 3) : mods.slice(0, 3);
      if (candidate.length) hotkeyVal.textContent = candidate.join('+');
    };
    const onKey = (e) => {
      if (state.hotkeyRecording !== hotkey || committed) return;
      e.preventDefault();
      e.stopPropagation();
      if (e.repeat) return;
      if (e.key === 'Escape') { finish(displayHotkey(d.hotkey || '')); return; }
      if (e.key === 'Backspace' || e.key === 'Delete') { finish(''); return; }
      const token = hotkeyToken(e);
      if (!token) return;
      const isMod = HOTKEY_MOD_ORDER.includes(token);
      const hasMod = e.ctrlKey || e.altKey || e.shiftKey || e.metaKey;
      if (HOTKEY_PROTECTED.has(e.key)) {
        hotkeyHint.textContent = 'That key cannot be used as a hotkey.';
        return;
      }
      if (!isMod && !hasMod && ['Space', 'M', '/'].includes(token)) {
        hotkeyHint.textContent = 'That key is reserved by an app shortcut. Use a combo (e.g. Ctrl+' + token + ').';
        return;
      }
      // Max 3 keys total. If a new non-modifier arrives, replace previous non-modifier.
      if (!isMod) {
        for (const k of [...pressed]) if (!HOTKEY_MOD_ORDER.includes(k)) pressed.delete(k);
      }
      if (pressed.size >= 3 && !pressed.has(token)) {
        hotkeyHint.textContent = 'Use up to 3 keys. Release to save.';
        return;
      }
      pressed.add(token);
      // keep only up to 2 modifiers + 1 main key
      const mods = HOTKEY_MOD_ORDER.filter(m => pressed.has(m));
      const mains = [...pressed].filter(k => !HOTKEY_MOD_ORDER.includes(k));
      const trimmed = [...mods.slice(0, 2), ...mains.slice(0, 1)].slice(0, 3);
      pressed.clear(); trimmed.forEach(k => pressed.add(k));
      updateCandidate();
      hotkeyHint.textContent = candidate.length >= 2 ? 'Release to save (max 3 keys).' : 'Press up to 3 keys. Release to save.';
    };
    const onKeyUp = (e) => {
      if (state.hotkeyRecording !== hotkey || committed) return;
      e.preventDefault();
      e.stopPropagation();
      const token = hotkeyToken(e);
      if (token) pressed.delete(token);
      // Commit once user releases keys and we have a valid combo with a main key.
      const mods = HOTKEY_MOD_ORDER.filter(m => candidate.includes(m));
      const main = candidate.find(k => !HOTKEY_MOD_ORDER.includes(k));
      const hasPressed = [...pressed].length > 0;
      if (!hasPressed && main) {
        const dup = state.sounds.find(s => s.id !== d.id && normalizeHotkeyText(s.hotkey || '') === normalizeHotkeyText(candidate.join('+')));
        if (dup) {
          committed = true;
          state.hotkeyRecording = null;
          window.removeEventListener('keydown', onKey, true);
          window.removeEventListener('keyup', onKeyUp, true);
          setHotkeyDraft(displayHotkey(d.hotkey || ''), false);
          error.textContent = `Hotkey already used by "${dup.name}".`;
          return;
        }
        finish(normalizeHotkeyText(candidate.join('+')));
      } else if (!hasPressed && !main && candidate.length) {
        // modifier-only is not allowed
        hotkeyHint.textContent = 'Add a non-modifier key (letter, number, numpad, F-key).';
        candidate = [];
        hotkeyVal.textContent = 'Press keys...';
      }
    };
    window.addEventListener('keydown', onKey, true);
    window.addEventListener('keyup', onKeyUp, true);
  });

  const error = el('div', 'error-text');

  const nameField = field('Name', name);
  const volHead = el('div', 'card-panel-head');
  volHead.append(el('h3', null, 'Volume'), volVal);
  const volPanel = el('div', 'card-panel');
  volPanel.append(volHead, vol);

  const hotkeyPanel = el('div', 'card-panel');
  const hotkeyHead = el('div', 'card-panel-head');
  hotkeyHead.append(el('h3', null, 'Hotkey'));
  const hotkeyClear = button('Clear', 'btn subtle small');
  hotkeyClear.addEventListener('click', () => { state.hotkeyRecording = null; setHotkeyDraft('', false); });
  hotkeyHead.append(hotkeyClear);
  hotkeyPanel.append(hotkeyHead, hotkey);

  body.append(nameField, volPanel);
  const loopWrap = el('div', 'card-panel');
  loopWrap.append(loop);
  body.append(loopWrap, hotkeyPanel, error);

  const foot = el('div', 'modal-foot');
  const del = button('Remove', 'btn delete-btn');
  del.innerHTML = ico('trash') + '<span>Remove</span>';
  const spacer = el('div', 'spacer');
  const cancel = button('Cancel', 'btn subtle');
  const save = button('Save changes', 'btn primary');
  foot.append(del, spacer, cancel, save);

  const m = openModal({
    title: 'Sound settings',
    subtitle: 'Adjust how this pad behaves.',
    body,
    footer: foot,
  });

  cancel.addEventListener('click', m.close);
  save.addEventListener('click', () => {
    const value = name.value.trim();
    if (!value) { error.textContent = 'Enter a name for this sound.'; name.focus(); return; }
    const dup = (hotkeyDraft || '') ? state.sounds.find(s => s.id !== id && String(s.hotkey || '').toUpperCase() === String(hotkeyDraft || '').toUpperCase()) : null;
    if (dup) { error.textContent = `Hotkey already used by "${dup.name}".`; return; }
    post({
      type: 'sound.update',
      id,
      name: value,
      volume: +vol.value,
      loop: loop.getAttribute('aria-pressed') === 'true',
      hotkey: hotkeyDraft || '',
    });
    m.close();
  });
  del.addEventListener('click', () => {
    post({ type: 'remove', id });
    m.close();
  });
}

let audioRefs = null;

function dropdown() {
  const root = el('div', 'dd');
  const trigger = el('button', 'dd-trigger');
  trigger.type = 'button';
  trigger.setAttribute('aria-haspopup', 'listbox');
  trigger.setAttribute('aria-expanded', 'false');
  const label = el('span', 'dd-label');
  const chev = el('span', 'dd-chev');
  chev.innerHTML = ico('chevron');
  trigger.append(label, chev);
  root.append(trigger);

  let options = [];
  let value = '';
  let pop = null;
  let active = -1;

  const paint = () => {
    const hit = options.find((o) => o.value === value);
    label.textContent = hit ? hit.label : '';
    trigger.title = hit ? hit.label : '';
  };

  const rows = () => (pop ? [...pop.children] : []);
  const setActive = (i, scroll = true) => {
    active = i;
    rows().forEach((r, n) => r.classList.toggle('active', n === i));
    const row = rows()[i];
    if (row && scroll) row.scrollIntoView({ block: 'nearest' });
  };

  const place = () => {
    if (!pop) return;
    const gap = 6;
    const margin = 12;
    const r = trigger.getBoundingClientRect();
    pop.style.minWidth = r.width + 'px';
    pop.style.maxHeight = '';
    const natural = pop.offsetHeight;
    const below = innerHeight - r.bottom - margin - gap;
    const above = r.top - margin - gap;
    const up = natural > below && above > below;
    const room = Math.max(120, up ? above : below);
    pop.style.maxHeight = Math.min(320, room) + 'px';
    const h = pop.offsetHeight;
    const w = pop.offsetWidth;
    pop.style.left = clamp(r.left, margin, Math.max(margin, innerWidth - w - margin)) + 'px';
    pop.style.top = (up ? r.top - gap - h : r.bottom + gap) + 'px';
    pop.classList.toggle('up', up);
  };

  const renderRows = () => {
    pop.textContent = '';
    options.forEach((o, i) => {
      const row = el('div', 'dd-opt');
      row.setAttribute('role', 'option');
      row.style.setProperty('--i', Math.min(i, 8));
      const text = el('span', 'dd-opt-text', o.label);
      const check = el('span', 'dd-check');
      check.innerHTML = ico('check');
      row.append(text, check);
      if (o.value === value) { row.classList.add('selected'); row.setAttribute('aria-selected', 'true'); }
      row.addEventListener('pointermove', () => { if (active !== i) setActive(i, false); });
      row.addEventListener('click', () => choose(i));
      pop.append(row);
    });
  };

  const onOutside = (e) => {
    if (pop && !pop.contains(e.target) && !root.contains(e.target)) close();
  };
  const onScroll = (e) => {
    if (pop && !pop.contains(e.target)) close(true);
  };
  const onKey = (e) => {
    if (!pop) return;
    const n = options.length;
    const handled = () => { e.preventDefault(); e.stopPropagation(); };
    switch (e.key) {
      case 'Escape': handled(); close(); trigger.focus(); break;
      case 'ArrowDown': handled(); setActive((active + 1) % n); break;
      case 'ArrowUp': handled(); setActive((active - 1 + n) % n); break;
      case 'Home': handled(); setActive(0); break;
      case 'End': handled(); setActive(n - 1); break;
      case 'Enter':
      case ' ': handled(); choose(active); break;
      case 'Tab': close(true); break;
      default: break;
    }
  };

  function open() {
    if (pop || !options.length) return;
    pop = el('div', 'dd-pop');
    pop.setAttribute('role', 'listbox');
    renderRows();
    document.body.append(pop);
    place();
    setActive(Math.max(0, options.findIndex((o) => o.value === value)));
    trigger.setAttribute('aria-expanded', 'true');
    root.classList.add('open');
    requestAnimationFrame(() => { if (pop) pop.classList.add('show'); });
    document.addEventListener('pointerdown', onOutside, true);
    document.addEventListener('keydown', onKey, true);
    addEventListener('scroll', onScroll, true);
    addEventListener('resize', closeNow);
  }

  function closeNow() { close(true); }

  function close(immediate = false) {
    if (!pop) return;
    const p = pop;
    pop = null;
    document.removeEventListener('pointerdown', onOutside, true);
    document.removeEventListener('keydown', onKey, true);
    removeEventListener('scroll', onScroll, true);
    removeEventListener('resize', closeNow);
    trigger.setAttribute('aria-expanded', 'false');
    root.classList.remove('open');
    p.classList.remove('show');
    if (immediate || reduceMotion) p.remove(); else setTimeout(() => p.remove(), 170);
  }

  function choose(i) {
    const o = options[i];
    if (!o) return;
    const changed = o.value !== value;
    value = o.value;
    paint();
    close();
    trigger.focus();
    if (changed) root.dispatchEvent(new Event('change', { bubbles: true }));
  }

  trigger.addEventListener('click', (e) => { if (e.detail === 0) return; if (pop) close(); else open(); });
  trigger.addEventListener('keydown', (e) => {
    if (pop) return;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp' || e.key === 'Enter' || e.key === ' ') { e.preventDefault(); open(); }
  });

  Object.defineProperty(root, 'value', {
    get: () => value,
    set: (v) => { value = v == null ? '' : String(v); paint(); if (pop) { renderRows(); setActive(Math.max(0, options.findIndex((o) => o.value === value)), false); } },
  });
  root.setOptions = (list) => {
    options = list;
    paint();
    if (pop) { renderRows(); place(); setActive(Math.min(active, options.length - 1), false); }
  };
  return root;
}

function fillSelect(select, devices, selected, noneLabel, disconnectedLabel) {
  const current = selected || '';
  const present = devices.some((d) => d.id === current);
  const options = [];
  if (noneLabel != null) options.push({ value: '', label: noneLabel });
  for (const d of devices) options.push({ value: d.id, label: d.name + (d.isDefault ? ' (default)' : '') });
  if (current && !present && disconnectedLabel) options.push({ value: current, label: disconnectedLabel });
  select.setOptions(options);
  select.value = current;
  select.classList.toggle('danger', !!current && !present);
}

function applyRoutingToUI() {
  const r = state.routing;
  if (!r) return;

  const rs = $('#routeStatus');
  const text = $('#routeText');
  rs.classList.toggle('danger', !!r.danger);
  rs.classList.toggle('warn', !r.danger && (r.busy || r.reconnect));
  rs.classList.toggle('ok', !r.danger && !r.busy && !!r.broadcastConnected);
  text.textContent = r.status || 'Audio router';

  const micAvail = !!r.microphoneAvailable;
  const micConfigured = !!r.microphoneConfigured;
  const micConnected = !!r.microphoneConnected;

  const micMuted = micConfigured && micVolume() === 0;
  rs.classList.toggle('mic-muted', micMuted);
  text.textContent = micMuted ? 'Mic muted' : (r.status || 'Audio router');

  const chipMic = $('#chipMic');
  chipMic.disabled = !micAvail;
  chipMic.setAttribute('aria-pressed', String(!!r.microphoneEnabled && micAvail));
  chipMic.classList.toggle('unavailable', micConfigured && !micConnected);

  const hearMic = $('#chipHearMic');
  hearMic.disabled = !micAvail || !r.microphoneEnabled;
  hearMic.setAttribute('aria-pressed', String(!!r.hearMicrophone && micAvail && !!r.microphoneEnabled));

  const hearSounds = $('#chipHearSounds');
  hearSounds.setAttribute('aria-pressed', String(!!r.hearSounds));

  if (!audioRefs) return;
  const a = audioRefs;
  a.status.textContent = r.status || '';
  if (volumeUnlocked('mic')) a.micTile.paint(micVolume(), false);

  a.swMic.setAttribute('aria-pressed', String(!!r.microphoneEnabled && micAvail));
  a.swMic.disabled = !micAvail;
  a.swHearSounds.setAttribute('aria-pressed', String(!!r.hearSounds));
  a.swHearMic.setAttribute('aria-pressed', String(!!r.hearMicrophone && micAvail && !!r.microphoneEnabled));
  a.swHearMic.disabled = !micAvail || !r.microphoneEnabled;
  a.swNoise.setAttribute('aria-pressed', String(!!r.noiseCancellation));
  a.swEcho.setAttribute('aria-pressed', String(!!r.echoCancellation));

  a.micNote.textContent = micConfigured && !micConnected
    ? 'This microphone is disconnected. Reconnect it, then press Refresh devices.'
    : micAvail
      ? ''
      : micConfigured
        ? 'The saved microphone is not available. Microphone features are disabled.'
        : 'No microphone selected. Pick an input device to enable the mic.';
  a.micNote.classList.toggle('error-text', !micAvail);
  a.micNote.classList.toggle('mini-note', micAvail);

  if (a.syncAudioDirty) a.syncAudioDirty();
}

function fillAudioDevices() {
  const d = state.devices;
  if (!audioRefs || !d) return;
  const a = audioRefs;
  const selected = d.selected || {};
  fillSelect(a.selBroadcast, d.broadcast || [], selected.broadcast, null, 'VB-CABLE (not connected)');
  fillSelect(a.selListening, d.listening || [], selected.listening, 'None', 'Saved output (not connected)');
  fillSelect(a.selMicrophone, d.microphones || [], selected.microphone, 'None', 'Saved microphone (disconnected)');
  applyRoutingToUI();
}

function volumeTile(label, note) {
  const root = el('div', 'vol-control flat');
  const mute = el('button', 'mute');
  mute.type = 'button';
  mute.innerHTML = ico('volume');
  const meta = el('div', 'vol-meta');
  const name = el('span', 'vol-label', label);
  if (note) name.append(el('small', null, note));
  meta.append(name);
  const slider = el('div', 'vol-slider');
  const val = el('span', 'vol-bubble', '100%');
  const input = el('input');
  input.type = 'range';
  input.min = '0';
  input.max = '2';
  input.step = '0.01';
  input.setAttribute('aria-label', label);
  const scale = el('div', 'vol-scale');
  scale.setAttribute('aria-hidden', 'true');
  scale.append(el('span', 's100', '100%'), el('span', 's200', '200%'));
  slider.append(val, input, scale);
  root.append(mute, meta, slider);
  return {
    root, mute, input,
    paint(value, muted) {
      const v = clamp(Number(value) || 0, 0, 2);
      input.value = String(v);
      input.style.setProperty('--v', (v / 2 * 100) + '%');
      const off = !!muted || v === 0;
      setIcon(mute, off ? 'muted' : 'volume');
      mute.setAttribute('aria-pressed', String(!!muted || v === 0));
      mute.title = off ? 'Unmute' : 'Mute';
      paintVolumeBubble(slider, val, v, muted);
    },
  };
}

function levelMeter(label, SEGMENTS = 48) {
  const MAX = 2;
  const ATTACK_INSTANT = true;
  const RELEASE_PER_MS = 0.00065;
  const wrap = el('div', 'meter-wrap');
  const meter = el('div', 'meter segmented');
  meter.setAttribute('role', 'meter');
  meter.setAttribute('aria-label', label);
  meter.setAttribute('aria-valuemin', '0');
  meter.setAttribute('aria-valuemax', '200');
  const segs = [];
  for (let i = 0; i < SEGMENTS; i++) {
    const seg = el('i');
    const pos = (i + 1) / SEGMENTS;
    let hue;
    if (pos <= 0.5) hue = 145;
    else if (pos <= 0.625) hue = 145 - (pos - 0.5) / 0.125 * 95;
    else hue = 50 - (pos - 0.625) / 0.375 * 50;
    seg.style.setProperty('--hue', String(Math.round(hue)));
    segs.push(seg);
    meter.append(seg);
  }
  const scale = el('div', 'meter-scale');
  const l0 = el('span', 'tick t0', '0');
  const l100 = el('span', 'tick t100', '100%');
  const l200 = el('span', 'tick t200', '200%');
  scale.append(l0, l100, l200);
  wrap.append(meter, scale);

  let shown = 0;
  let target = 0;
  let lit = 0;
  let raf = 0;
  let last = 0;
  function render() {
    const next = Math.round(shown * SEGMENTS);
    if (next === lit) return;
    lit = next;
    for (let i = 0; i < SEGMENTS; i++) segs[i].classList.toggle('on', i < lit);
  }
  function frame(t) {
    const dt = last ? Math.min(100, t - last) : 16;
    last = t;
    if (shown > target) shown = Math.max(target, shown - RELEASE_PER_MS * dt);
    render();
    if (shown > target || shown > 0) {
      if (shown <= 0.0001 && target <= 0) { shown = 0; render(); raf = 0; last = 0; return; }
      raf = requestAnimationFrame(frame);
    } else { raf = 0; last = 0; }
  }
  function paintMeter(raw) {
    const peak = clamp(Number(raw) || 0, 0, MAX);
    target = peak / MAX;
    meter.setAttribute('aria-valuenow', String(Math.round(peak * 100)));
    if (ATTACK_INSTANT && target > shown) { shown = target; render(); }
    if (!raf) raf = requestAnimationFrame(frame);
  }
  return { meter: wrap, paintMeter };
}

function buildAudioModal() {
  const body = el('div', 'stack');

  const gridWrap = el('div', 'field-grid');
  const selBroadcast = dropdown();
  const selListening = dropdown();
  gridWrap.append(field('Broadcast (VB-CABLE)', selBroadcast), field('Listening output', selListening));

  const selMicrophone = dropdown();
  const micNote = el('div', 'mini-note');
  const micField = field('Microphone input', selMicrophone);
  micField.append(micNote);

  const refreshRow = el('div', 'refresh-row');
  const refresh = button('Refresh devices', 'btn subtle refresh-devices');
  refresh.innerHTML = ico('refresh') + '<span>Refresh devices</span>';
  const refreshNote = el('div', 'mini-note', '');
  refreshRow.append(refresh, refreshNote);

  const levels = el('div', 'card-panel');
  const levelsHead = el('div', 'card-panel-head');
  levelsHead.append(el('h3', null, 'Levels'));

  const bTile = volumeTile('Broadcast');
  const listenTile = volumeTile('Sounds you hear');
  const micTile = volumeTile('Microphone level');
  const bMeter = levelMeter('Broadcast output level');
  const listenMeter = levelMeter('Listening output level');
  const micMeter = levelMeter('Microphone output level');
  levels.append(levelsHead, bTile.root, bMeter.meter, listenTile.root, listenMeter.meter, micTile.root, micMeter.meter);
  const paintMeters = (m) => {
    bMeter.paintMeter(m.broadcast);
    listenMeter.paintMeter(m.listening);
    micMeter.paintMeter(m.microphone);
  };

  const radios = el('div', 'card-panel');
  const radiosHead = el('div', 'card-panel-head');
  radiosHead.append(el('h3', null, 'Monitoring & processing'));
  const switches = el('div', 'switch-row');
  const swMic = switchRow('Microphone on', false);
  const swHearSounds = switchRow('Hear sounds', true);
  const swHearMic = switchRow('Hear microphone', false);
  const swNoise = switchRow('Noise cancellation', false);
  const swEcho = switchRow('Echo cancellation', false);
  switches.append(swMic, swHearSounds, swHearMic, swNoise, swEcho);
  radios.append(radiosHead, switches);

  const playback = el('div', 'card-panel');
  const playbackHead = el('div', 'card-panel-head');
  playbackHead.append(el('h3', null, 'Playback'));
  const playbackSwitches = el('div', 'switch-row');
  const swRestart = switchRow('Restart on click', !!state.clickRestart);
  const swOverlap = switchRow('Play over others', !!state.allowOverlap);
  playbackSwitches.append(swRestart, swOverlap);
  playback.append(playbackHead, playbackSwitches);

  const status = el('div', 'mini-note');
  body.append(gridWrap, micField, refreshRow, levels, radios, playback, scalePanel(), dangerPanel(() => m.close()), status);

  const foot = el('div', 'modal-foot');
  const reconnect = button('Reconnect', 'btn subtle');
  const spacer = el('div', 'spacer');
  const cancel = button('Cancel', 'btn subtle');
  const apply = button('Apply', 'btn primary');
  apply.disabled = true;
  apply.hidden = true;
  foot.append(reconnect, spacer, cancel, apply);

  const m = openModal({
    title: 'Settings',
    subtitle: 'Audio devices, routing, and playback behavior.',
    body,
    footer: foot,
    onClose: () => { paintScale = null; audioRefs = null; volumeBinders.broadcast = volumeBinders.listening = volumeBinders.mic = null; },
  });

  const gather = () => ({
    broadcast: selBroadcast.value,
    listening: selListening.value,
    microphone: selMicrophone.value,
    listeningVolume: state.listeningMuted ? 0 : state.listeningVolume,
    microphoneVolume: micVolume(),
    microphoneEnabled: swMic.getAttribute('aria-pressed') === 'true',
    hearSounds: swHearSounds.getAttribute('aria-pressed') === 'true',
    hearMicrophone: swHearMic.getAttribute('aria-pressed') === 'true',
    noiseCancellation: swNoise.getAttribute('aria-pressed') === 'true',
    echoCancellation: swEcho.getAttribute('aria-pressed') === 'true',
  });
  const dirtyKey = () => {
    const { listeningVolume, microphoneVolume, ...rest } = gather();
    return JSON.stringify(rest);
  };
  let original = '';
  const syncAudioDirty = () => {
    const dirty = original !== '' && dirtyKey() !== original;
    apply.hidden = !dirty;
    apply.disabled = !dirty || !state.devices;
  };

  bTile.input.addEventListener('pointerdown', () => { state.dragging = true; });
  bTile.input.addEventListener('input', () => onBroadcastInput(bTile.input.value));
  bTile.mute.addEventListener('click', toggleBroadcastMute);
  listenTile.input.addEventListener('pointerdown', () => { state.draggingListening = true; });
  listenTile.input.addEventListener('input', () => onListeningInput(listenTile.input.value));
  listenTile.mute.addEventListener('click', toggleListeningMute);
  micTile.input.addEventListener('input', () => setMicVolume(micTile.input.value));
  micTile.mute.addEventListener('click', toggleMicMute);

  audioRefs = {
    selBroadcast, selListening, selMicrophone, micNote,
    bTile, listenTile, micTile, paintMeters,
    swMic, swHearSounds, swHearMic, swNoise, swEcho,
    status, apply, syncAudioDirty, getOriginal: () => original, setOriginal: (v) => { original = v; syncAudioDirty(); },
  };
  volumeBinders.broadcast = (v, muted) => bTile.paint(v, muted);
  volumeBinders.listening = (v, muted) => listenTile.paint(v, muted);
  volumeBinders.mic = (v) => micTile.paint(v, false);
  paintBroadcastVolume();
  paintListeningVolume();
  micTile.paint(micVolume(), false);
  fillAudioDevices();
  original = dirtyKey();
  syncAudioDirty();

  for (const c of [selBroadcast, selListening, selMicrophone]) c.addEventListener('change', syncAudioDirty);
  for (const sw of [swMic, swHearSounds, swHearMic, swNoise, swEcho]) sw.addEventListener('click', () => setTimeout(syncAudioDirty, 0));

  swRestart.addEventListener('click', () => {
    const v = swRestart.getAttribute('aria-pressed') === 'true';
    state.clickRestart = v;
    post({ type: 'settings.set', clickRestart: v });
  });
  swOverlap.addEventListener('click', () => {
    const v = swOverlap.getAttribute('aria-pressed') === 'true';
    state.allowOverlap = v;
    post({ type: 'settings.set', allowOverlap: v });
  });


  refresh.addEventListener('click', () => {
    refresh.classList.remove('spin');
    void refresh.offsetWidth;
    refresh.classList.add('spin');
    post({ type: 'routing.refresh' });
    setTimeout(() => refresh.classList.remove('spin'), 700);
  });
  reconnect.addEventListener('click', () => post({ type: 'routing.apply', ...gather() }));
  cancel.addEventListener('click', m.close);
  apply.addEventListener('click', () => {
    post({ type: 'routing.apply', ...gather() });
    m.close();
  });
}

$('#openAudio').addEventListener('click', buildAudioModal);

// Same 0-200% scale as the sliders above, so no second set of labels.
const mainMeters = [['#broadcastVolControl', 'Broadcast output level'], ['#listeningVolControl', 'Listening output level']]
  .map(([id, label]) => {
    const m = levelMeter(label, 80);
    m.meter.querySelector('.meter-scale').remove();
    $(id).append(m.meter);
    return m;
  });

$('#chipMic').addEventListener('click', () => {
  const r = state.routing;
  if (!r || !r.microphoneAvailable) return;
  post({ type: 'routing.set', microphoneEnabled: !r.microphoneEnabled });
});
$('#chipHearSounds').addEventListener('click', () => {
  const r = state.routing;
  if (!r) return;
  post({ type: 'routing.set', hearSounds: !r.hearSounds });
});
$('#chipHearMic').addEventListener('click', () => {
  const r = state.routing;
  if (!r || !r.microphoneAvailable || !r.microphoneEnabled) return;
  post({ type: 'routing.set', hearMicrophone: !r.hearMicrophone });
});

const miGrid = $('#miGrid');
const miSkeleton = $('#miSkeleton');
const miEmpty = $('#miEmpty');
const miStatus = $('#miStatus');
const miMore = $('#miMore');

function instantCard(item) {
  const card = el('button', 'pad mi-card');
  card.type = 'button';
  card.style.setProperty('--hue', hueOf(item.name || item.url));

  const add = el('span', 'mi-add');
  add.setAttribute('role', 'button');
  add.tabIndex = 0;
  add.setAttribute('aria-label', 'Save offline');
  add.title = 'Save offline';
  add.innerHTML = ico('download');

  card.innerHTML = '<span class="fill"></span><span class="key"></span><span class="label"></span>' +
    `<span class="meta"><span class="eq"><i></i><i></i><i></i></span><span class="time"></span></span>`;
  card.append(add);

  const ref = {
    el: card,
    add,
    fill: $('.fill', card),
    label: $('.label', card),
    time: $('.time', card),
    key: $('.key', card),
    data: item,
    rem: null,
  };
  ref.label.textContent = displayName(item.name || 'Myinstants sound');
  ref.time.textContent = item.duration > 0 ? fmt(item.duration) : '';
  state.instants.set(item.url, ref);

  paintInstantSaved(item.url, !!item.saved, !!item.saving);

  const preview = () => post({ type: 'myinstants.preview', url: item.url, name: item.name || '' });
  card.addEventListener('pointerdown', (e) => { if (e.button === 0) ripple(card, e); });
  card.addEventListener('click', (e) => {
    if (e.target.closest('.mi-add')) return;
    if (e.detail) card.blur();
    if (ref.data?.duration > 0 && !ref.el.classList.contains('playing')) ref.time.textContent = fmt(ref.data.duration);
    preview();
  });
  card.addEventListener('contextmenu', (e) => {
    e.preventDefault();
    e.stopPropagation();
    ripple(card, e);
    pulse(card);
  });
  add.addEventListener('pointerdown', (e) => { e.stopPropagation(); });
  add.addEventListener('mousedown', (e) => { e.stopPropagation(); e.preventDefault(); });
  add.addEventListener('click', (e) => {
    e.stopPropagation();
    e.preventDefault();
    if (add.classList.contains('saved') || add.classList.contains('saving')) return;
    add.classList.add('saving');
    add.innerHTML = ico('refresh');
    post({ type: 'myinstants.add', url: item.url, name: item.name || '' });
  });
  add.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); e.stopPropagation(); add.click(); }
  });

  return card;
}

function clearInstants() {
  miGrid.innerHTML = '';
  state.instants.clear();
  state.miUrls = [];
}

function appendInstants(items) {
  for (const item of items || []) {
    if (!item || !item.url || state.instants.has(item.url)) continue;
    state.miUrls.push(item.url);
    miGrid.append(instantCard(item));
  }
  updateMiEmpty();
}

function updateMiEmpty() {
  miEmpty.hidden = state.miLoading || state.miUrls.length > 0;
  if (!miEmpty.hidden) {
    $('#miEmptyTitle').textContent = miStatus.textContent || 'Find a sound';
    $('#miEmptyDetail').textContent = state.miSection === 0
      ? 'Search the Myinstants library, then preview or save it offline.'
      : 'Nothing here yet. Try another section or search.';
  }
}

function paintInstantSaved(url, saved, saving) {
  const ref = state.instants.get(url);
  if (!ref) return;
  ref.add.classList.toggle('saved', !!saved);
  ref.add.classList.toggle('saving', !!saving);
  ref.add.setAttribute('aria-disabled', String(!!saved || !!saving));
  ref.add.innerHTML = ico(saving ? 'refresh' : saved ? 'check' : 'download');
  ref.add.title = saving ? 'Downloading...' : saved ? 'Already in library' : 'Download to offline library';
}

function onPreviewProgress(it) {
  if (!state.previewUrl) return;
  const ref = state.instants.get(state.previewUrl);
  if (!ref) return;
  const dur = Number(it.duration) || Number(ref.data?.duration) || 0;
  if (dur > 0 && ref.data) ref.data.duration = dur;
  const p = clamp(Number(it.progress) || 0, 0, 1);
  ref.fill.style.transform = `scaleX(${p})`;
  if (dur > 0) {
    const rem = Math.max(0, Math.ceil(dur * (1 - p)));
    if (rem !== ref.rem) { ref.rem = rem; ref.time.textContent = fmt(rem); }
  }
}

function clearPreviewCard(url) {
  const ref = state.instants.get(url);
  if (!ref) return;
  ref.el.classList.remove('playing', 'stopping');
  ref.fill.style.transform = 'scaleX(0)';
  ref.time.textContent = (ref.data?.duration > 0 ? fmt(ref.data.duration) : ref.time.textContent);
  ref.rem = null;
}

function setPreview(url, playing, loading, title) {
  if (url && state.previewUrl && state.previewUrl !== url) clearPreviewCard(state.previewUrl);
  if (!url) {
    if (state.previewUrl) clearPreviewCard(state.previewUrl);
    state.previewUrl = '';
    state.previewPlaying = false;
    state.previewLoading = false;
    updateCount();
    return;
  }
  state.previewUrl = url;
  state.previewPlaying = !!playing;
  if (loading != null) state.previewLoading = !!loading;
  updateCount();
  const ref = state.instants.get(url);
  if (!ref) return;
  ref.el.classList.toggle('playing', !!playing || !!state.previewLoading);
  ref.el.classList.toggle('stopping', false);
  if (playing || state.previewLoading) {
    if (ref.data?.duration > 0 && !ref.time.textContent) ref.time.textContent = fmt(ref.data.duration);
  } else {
    ref.fill.style.transform = 'scaleX(0)';
    ref.time.textContent = (ref.data?.duration > 0 ? fmt(ref.data.duration) : ref.time.textContent);
    ref.rem = null;
  }
}

function requestInstantsHome() {
  state.miSection = 0;
  $$('#miSections button').forEach((b) => b.classList.toggle('active', b.dataset.section === '0'));
  $('#miSearch').value = '';
  post({ type: 'myinstants.home' });
}

function requestSearch(reset = true) {
  post({ type: 'myinstants.search', query: $('#miSearch').value.trim(), section: state.miSection });
}

let searchTimer = null;
$('#miSearch').addEventListener('input', () => {
  clearTimeout(searchTimer);
  searchTimer = setTimeout(() => {
    const q = $('#miSearch').value.trim();
    if (!q) requestInstantsHome();
    else requestSearch();
  }, 420);
});
$('#miSearch').addEventListener('keydown', (e) => {
  if (e.key === 'Enter') {
    clearTimeout(searchTimer);
    const q = $('#miSearch').value.trim();
    if (q) requestSearch(); else requestInstantsHome();
  }
});
$('#miClear').addEventListener('click', () => {
  $('#miSearch').value = '';
  requestInstantsHome();
  $('#miSearch').focus();
});
$('#miHome').addEventListener('click', () => {
  $('#miSearch').value = '';
  requestInstantsHome();
});
$('#miRefresh').addEventListener('click', (e) => {
  const b = e.currentTarget;
  b.classList.add('spin');
  if (state.miLoading) return;
  if ($('#miSearch').value.trim()) requestSearch(); else requestInstantsHome();
});
$('#miSections').addEventListener('click', (e) => {
  const b = e.target.closest('button');
  if (!b) return;
  state.miSection = Number(b.dataset.section) || 0;
  $$('#miSections button').forEach((x) => x.classList.toggle('active', x === b));
  $('#miSearch').value = '';
  requestSearch();
});
miMore.addEventListener('click', () => {
  if (state.miLoading || !state.miMore) return;
  miMore.disabled = true;
  post({ type: 'myinstants.more' });
});

function onInstants(m) {
  if (m.reset) {
    clearInstants();
    state.miMore = false;
    miMore.hidden = true;
  }
  if (m.loading != null) {
    state.miLoading = !!m.loading;
    miSkeleton.hidden = !(state.miLoading && (m.reset || state.miUrls.length === 0));
    miMore.disabled = state.miLoading;
    const refreshBtn = $('#miRefresh');
    refreshBtn?.classList.toggle('spin', !!state.miLoading);
    if (m.loadingMore) miStatus.textContent = 'Loading more…';
  } else {
    const refreshBtn = $('#miRefresh');
    if (!state.miLoading) refreshBtn?.classList.remove('spin');
  }
  if (m.items && m.items.length) {
    appendInstants(m.items);
    state.miLoading = false;
    miSkeleton.hidden = true;
  }
  if (m.error) toast(m.error, 'error');
  if (m.status) miStatus.textContent = m.status;
  if (m.more != null) {
    state.miMore = !!m.more;
    miMore.hidden = !state.miMore;
    miMore.disabled = false;
  }
  if (!m.loading) {
    miSkeleton.hidden = true;
    miMore.disabled = false;
  }
  updateMiEmpty();
  if (m.loadingMore === false) miMore.disabled = false;
}

const ytStage = $('#ytStage');
const ytMessage = $('#ytMessage');

function ytRect() {
  const r = ytStage.getBoundingClientRect();
  return { x: r.left, y: r.top, width: r.width, height: r.height };
}

function syncYouTubeOverlay() {
  if (state.tab !== 'youtube') {
    post({ type: 'youtube.hide' });
    return;
  }
  if (modal) {
    post({ type: 'youtube.occlude', hidden: true });
    return;
  }
  post({ type: 'youtube.occlude', hidden: false });
  const r = ytRect();
  post({ type: 'youtube.show', x: r.x, y: r.y, width: r.width, height: r.height });
}

function setYtPlaying(playing) { state.ytPlaying = !!playing; updateCount(); }

function setYtStatus(text, visible) {
  state.ytStatusText = text || '';
  state.ytStatusVisible = !!visible && !!text;
  ytMessage.textContent = state.ytStatusText;
  ytMessage.hidden = !state.ytStatusVisible;
}

let ytResizeFrame = 0;
function scheduleYtSync() {
  if (state.tab !== 'youtube') return;
  cancelAnimationFrame(ytResizeFrame);
  ytResizeFrame = requestAnimationFrame(() => {
    if (state.tab !== 'youtube' || modal) return;
    const r = ytRect();
    post({ type: 'youtube.show', x: r.x, y: r.y, width: r.width, height: r.height });
  });
}

if ('ResizeObserver' in window) new ResizeObserver(scheduleYtSync).observe(ytStage);
addEventListener('resize', () => {
  const active = $('.tab.active', tabsBar);
  if (active) moveIndicator(active);
  scheduleYtSync();
});

const winMax = $('#winMax');
$('#titlebar').addEventListener('mousedown', (e) => {
  if (e.button !== 0 || e.target.closest('.tabs, .window-controls')) return;
  e.preventDefault();
  post({ type: e.detail === 2 ? 'window.maximize' : 'window.drag' });
});
$('#winMin').addEventListener('click', () => post({ type: 'window.minimize' }));
winMax.addEventListener('click', () => post({ type: 'window.maximize' }));
$('#winClose').addEventListener('click', () => post({ type: 'window.close' }));

function setMaximized(max) {
  state.maximized = !!max;
  winMax.innerHTML = ico(max ? 'restore' : 'maximize');
  winMax.title = max ? 'Restore' : 'Maximize';
  winMax.setAttribute('aria-label', max ? 'Restore' : 'Maximize');
}

$('#add').addEventListener('click', () => post({ type: 'add' }));
$('#folder').addEventListener('click', () => post({ type: 'openFolder' }));
stopBtn.addEventListener('click', stopAll);
emptyEl.addEventListener('click', () => post({ type: 'add' }));
emptyEl.addEventListener('keydown', (e) => {
  if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); post({ type: 'add' }); }
});

function onImporting(m) {
  const bar = $('#importBar');
  if (!m.active) { bar.hidden = true; $('#importFill').style.width = '0%'; return; }
  bar.hidden = false;
  const total = m.total || 0;
  const done = m.index || 0;
  $('#importFill').style.width = total ? Math.round((done / total) * 100) + '%' : '10%';
  $('#importText').textContent = m.name
    ? `Importing ${m.name} (${done}/${total})`
    : total ? `Importing ${done} of ${total}…` : 'Importing…';
}

addEventListener('keydown', (e) => {
  const t = e.target;
  const typing = t instanceof HTMLInputElement || t instanceof HTMLTextAreaElement || t instanceof HTMLSelectElement;

  if (!menu.hidden && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) {
    e.preventDefault();
    const items = $$('button', menu);
    const i = items.indexOf(document.activeElement);
    items[(i + (e.key === 'ArrowDown' ? 1 : -1) + items.length) % items.length].focus();
    return;
  }
  if (e.ctrlKey && e.key.toLowerCase() === 'o') { e.preventDefault(); post({ type: 'add' }); return; }
  if (e.ctrlKey && e.key.toLowerCase() === 'f') {
    e.preventDefault();
    if (state.tab === 'myinstants') { $('#miSearch').focus(); $('#miSearch').select(); }
    else if (state.tab === 'sounds') { search.focus(); search.select(); }
    return;
  }

  if (e.key === 'Escape') {
    if (modal) { closeModal(); return; }
    if (!menu.hidden) { closeMenu(); return; }
    if (typing && t.value) {
      t.value = '';
      if (t === search) applyFilter();
      else if (t === $('#miSearch')) requestInstantsHome();
      return;
    }
    if (typing) { t.blur(); return; }
    stopAll();
    return;
  }

  if (typing || state.hotkeyRecording) return;

  if (e.key === '/' && !e.ctrlKey && !e.altKey && !e.metaKey) {
    e.preventDefault();
    if (state.tab === 'myinstants') { $('#miSearch').focus(); $('#miSearch').select(); }
    else if (state.tab === 'sounds') { search.focus(); search.select(); }
    return;
  }
  if (e.key.toLowerCase() === 'm' && !e.ctrlKey && !e.altKey && !e.metaKey) { state.muted = !state.muted; if (!state.muted && state.volume === 0) state.volume = state.lastVolume || 1; paintBroadcastVolume(); sendBroadcastVolume(); return; }
  if (e.key === ' ' && !(t instanceof HTMLButtonElement) && !e.ctrlKey && !e.altKey && !e.metaKey) { e.preventDefault(); stopAll(); return; }

  if (state.tab === 'sounds') {
    const mods = [];
    if (e.ctrlKey) mods.push('Ctrl');
    if (e.altKey) mods.push('Alt');
    if (e.shiftKey) mods.push('Shift');
    if (e.metaKey) mods.push('Win');
    const code = e.code || '';
    const key = e.key || '';
    const named = { ArrowUp:'Up', ArrowDown:'Down', ArrowLeft:'Left', ArrowRight:'Right', Home:'Home', End:'End', PageUp:'PageUp', PageDown:'PageDown', Insert:'Insert', Delete:'Delete', Backspace:'Backspace', Pause:'Pause', ScrollLock:'ScrollLock', PrintScreen:'PrintScreen', ContextMenu:'Menu', ' ':'Space' };
    let main = '';
    if (/^Numpad[0-9]$/.test(code)) main = 'Num' + code.slice(-1);
    else if (code === 'NumpadAdd') main = 'Num+';
    else if (code === 'NumpadSubtract') main = 'Num-';
    else if (code === 'NumpadMultiply') main = 'Num*';
    else if (code === 'NumpadDivide') main = 'Num/';
    else if (code === 'NumpadDecimal') main = 'Num.';
    else if (code === 'NumpadEnter') main = 'NumEnter';
    else if (/^F([1-9]|1[0-9]|2[0-4])$/.test(key)) main = key.toUpperCase();
    else if (/^Key[A-Z]$/.test(code)) main = code.slice(3);
    else if (/^Digit[0-9]$/.test(code)) main = code.slice(5);
    else if (key.length === 1 && /[a-zA-Z0-9]/.test(key)) main = key.toUpperCase();
    else if (key.length === 1) main = key;
    else main = named[key] || '';
    if (!main || ['Control','Alt','Shift','Meta'].includes(key)) return;
    const combo = [...mods, main].join('+').toUpperCase();
    const sound = state.sounds.find(s => String(s.hotkey || '').toUpperCase() === combo);
    if (sound) {
      e.preventDefault();
      trigger(sound.id);
      const pad = pads.get(sound.id);
      if (pad) pulse(pad.el);
    }
  }
});

let dragDepth = 0;
const hasFiles = (e) => e.dataTransfer && [...e.dataTransfer.types].includes('Files');
addEventListener('dragenter', (e) => { if (!hasFiles(e)) return; e.preventDefault(); dragDepth++; dropEl.classList.add('on'); });
addEventListener('dragover', (e) => { if (!hasFiles(e)) return; e.preventDefault(); e.dataTransfer.dropEffect = 'copy'; });
addEventListener('dragleave', (e) => {
  if (!hasFiles(e)) return;
  if (--dragDepth <= 0) { dragDepth = 0; dropEl.classList.remove('on'); }
});
addEventListener('drop', (e) => {
  if (!hasFiles(e)) return;
  e.preventDefault();
  dragDepth = 0;
  dropEl.classList.remove('on');
  if (!e.dataTransfer.files.length) return;
  try {
    host.postMessageWithAdditionalObjects({ type: 'drop' }, e.dataTransfer.files);
  } catch {
    toast('Drag & drop isn’t supported by this WebView2 runtime. Use “Add sounds” instead.', 'error', 4000);
  }
});

host && host.addEventListener('message', (e) => {
  const m = e.data;
  if (!m || !m.type) return;
  switch (m.type) {
    case 'warmup':
      warmUp();
      break;

    case 'state':
      if (!state.dragging && typeof m.volume === 'number') {
        state.volume = clamp(m.volume, 0, 2);
        if (state.volume > 0) state.lastVolume = state.volume;
        state.muted = state.volume === 0;
        paintBroadcastVolume();
      }
      state.loopAll = !!m.loopAll;
      if (typeof m.clickRestart === 'boolean') state.clickRestart = m.clickRestart;
      if (typeof m.interfaceScale === 'number') { state.interfaceScale = m.interfaceScale; if (paintScale) paintScale(); }
      if (typeof m.allowOverlap === 'boolean') state.allowOverlap = m.allowOverlap;
      if (m.board) { state.board = { ...state.board, ...m.board }; syncBoardUI(); }
      syncLoopAll();
      state.compact = !!m.compact;
      syncCompact();
      break;

    case 'library':
      onLibrary(m.sounds, m.board);
      break;

    case 'sound.preview':
      onSoundPreview(m);
      break;

    case 'progress':
      onProgress(m.items, m.youtube);
      break;

    case 'toast':
      toast(m.text, m.kind || 'info');
      break;

    case 'importing':
      onImporting(m);
      break;

    case 'devices':
      state.devices = m;
      if (audioRefs) fillAudioDevices();
      break;

    case 'routing':
      state.routing = m;
      if (!state.draggingListening && volumeUnlocked('listening') && typeof m.listeningVolume === 'number') {
        const lv = clamp(m.listeningVolume, 0, 2);
        state.listeningVolume = lv;
        if (lv > 0) state.lastListeningVolume = lv;
        state.listeningMuted = lv === 0;
        paintListeningVolume();
      }
      applyRoutingToUI();
      break;

    case 'routing.meter':
      mainMeters[0].paintMeter(m.broadcast);
      mainMeters[1].paintMeter(m.listening);
      if (audioRefs) audioRefs.paintMeters(m);
      break;

    case 'myinstants':
      onInstants(m);
      break;

    case 'myinstants.update':
      paintInstantSaved(m.url, m.saved, m.saving);
      break;

    case 'myinstants.preview':
      setPreview(m.url, m.playing, m.loading, m.title);
      break;

    case 'myinstants.playback':
      if (m.url && m.url !== state.previewUrl) state.previewUrl = m.url;
      if (!m.playing) {
        setPreview('', false, false);
      } else if (m.url) {
        setPreview(m.url, true, false);
      }
      break;

    case 'youtube.state':
      setYtPlaying(!!m.playing);
      break;

    case 'youtube.status':
      setYtStatus(m.text || '', !!m.visible);
      break;

    case 'window.state':
      setMaximized(!!m.maximized);
      break;
  }
});


setMaximized(false);
paintBroadcastVolume();
paintListeningVolume();
syncBoardUI();
syncLoopAll();
syncCompact();
updateCount();
applyFilter();
requestAnimationFrame(() => {
  const active = $('.tab.active', tabsBar);
  if (active) moveIndicator(active);
});
post({ type: 'ready' });