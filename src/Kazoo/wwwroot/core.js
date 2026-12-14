// Shared by every page: the connection to the program, small DOM helpers and the icons.

const host = window.chrome?.webview;
const waiting = new Map();
const listeners = new Map();
let nextId = 1;

host?.addEventListener('message', ({ data }) => {
  if (data.event) {
    for (const f of listeners.get(data.event) ?? []) f(data.data);
    return;
  }
  const call = waiting.get(data.id);
  waiting.delete(data.id);
  if (!call) return;
  if (data.error) call.reject(new Error(data.error));
  else call.resolve(data.result);
});

/** Asks the program for something. Files dropped on the page can go along, the program then gets their paths. */
export function ask(method, params = {}, files) {
  return new Promise((resolve, reject) => {
    const id = nextId++;
    waiting.set(id, { resolve, reject });
    const message = { id, method, params };
    if (files) host.postMessageWithAdditionalObjects(message, files);
    else host.postMessage(message);
  });
}

export function on(event, f) {
  if (!listeners.has(event)) listeners.set(event, []);
  listeners.get(event).push(f);
}

export const $ = (selector, root = document) => root.querySelector(selector);
export const $$ = (selector, root = document) => [...root.querySelectorAll(selector)];
export const esc = text => String(text ?? '').replace(/[&<>"']/g, c => `&#${c.charCodeAt(0)};`);

export function html(markup) {
  const t = document.createElement('template');
  t.innerHTML = markup.trim();
  return t.content.firstElementChild;
}

const paths = {
  plus: '<path d="M12 5v14M5 12h14"/>',
  search: '<circle cx="11" cy="11" r="6.5"/><path d="M16 16l4 4"/>',
  settings: '<path d="M4 7h9M18 7h2M4 17h2M11 17h9"/><circle cx="15.5" cy="7" r="2.5"/><circle cx="8.5" cy="17" r="2.5"/>',
  more: '<path d="M5 12h.01M12 12h.01M19 12h.01" stroke-width="3"/>',
  headphones: '<path d="M4 15v-2a8 8 0 0116 0v2"/><rect x="3" y="14" width="4.5" height="6.5" rx="1.8"/><rect x="16.5" y="14" width="4.5" height="6.5" rx="1.8"/>',
  people: '<circle cx="9" cy="8.5" r="3.5"/><path d="M2.5 19.5c.6-3.6 3.2-5.5 6.5-5.5s5.900 1.900 6.500 5.500M15.500 5.300a3.500 3.500 0 010 6.400M18 14.600c2 .800 3.200 2.500 3.500 4.900"/>',
  stop: '<rect x="5" y="5" width="14" height="14" rx="3"/>',
  catch: '<path d="M12 4a8 8 0 11-7.400 5"/><path d="M4 4v5h5"/><path d="M12 8.500V12l2.500 1.800"/>',
  drop: '<path d="M12 4v11M7 10.500l5 5 5-5M5 20h14"/>',
  edit: '<path d="M4 20l1-4.500L16 4.500a2 2 0 013 0l.500.500a2 2 0 010 3L8.500 19z"/>',
  trash: '<path d="M5 7h14M10 7V4.500h4V7M7 7l.800 12.500h8.400L17 7"/>',
  copy: '<rect x="8.500" y="8.500" width="11" height="11" rx="2.500"/><path d="M15.500 5.500a2 2 0 00-2-1H6.500a2 2 0 00-2 2v7a2 2 0 001 2"/>',
  close: '<path d="M6 6l12 12M18 6L6 18"/>',
  loop: '<path d="M17 3.500L20 6.500 17 9.500"/><path d="M4 11.500v-1a4 4 0 014-4h12M7 20.500l-3-3 3-3"/><path d="M20 12.500v1a4 4 0 01-4 4H4"/>',
  hold: '<path d="M12 3v10M8 9.500l4 4 4-4M5 20h14"/>',
  layers: '<path d="M12 4l8.500 4.500L12 13 3.500 8.500zM3.500 13L12 17.500 20.500 13"/>',
  toggle: '<rect x="6" y="5" width="4" height="14" rx="1"/><rect x="14" y="5" width="4" height="14" rx="1"/>',
  restart: '<path d="M6 5v14M19 6l-9 6 9 6z"/>',
  play: '<path d="M8 5.500v13l10.500-6.500z"/>',
  save: '<path d="M12 4v11M7.500 11l4.500 4.500L16.500 11M5 19.500h14"/>',
  mic: '<rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5.500 11.500a6.500 6.500 0 0013 0M12 18v3"/>',
  folder: '<path d="M3.500 7a2 2 0 012-2h4l2 2.500h7a2 2 0 012 2V17a2 2 0 01-2 2h-13a2 2 0 01-2-2z"/>',
  image: '<rect x="3.500" y="4.500" width="17" height="15" rx="2.500"/><circle cx="9" cy="10" r="1.600"/><path d="M4 17l5-4 3 2.500 3.500-3.500 5 5"/>',
  deaf: '<path d="M4 15v-2a8 8 0 0112.500-6.600M19.500 10.200c.300.900.500 1.800.500 2.800v2M4 4l16 16"/><rect x="3" y="14" width="4.500" height="6.500" rx="1.800"/>',
  check: '<path d="M5 12.500l4.500 4.500L19 7.500"/>',
  wait: '<path d="M12 4a8 8 0 108 8"/>',
  arrow: '<path d="M5 12h14M13 6l6 6-6 6"/>',
  discover: '<circle cx="12" cy="12" r="8.500"/><path d="M15.500 8.500l-2 5-5 2 2-5z"/>',
  spark: '<path d="M12 3.500v5M12 15.500v5M3.500 12h5M15.500 12h5"/>',
};
export const icon = name => `<svg viewBox="0 0 24 24" aria-hidden="true">${paths[name] ?? ''}</svg>`;
export const i = name => `<span class="i">${icon(name)}</span>`;

export const logo = `<svg class="logo" viewBox="0 0 256 256" aria-hidden="true">
  <rect x="10" y="22" width="236" height="226" rx="56" fill="#b93a12"/>
  <g class="tile"><rect x="10" y="8" width="236" height="226" rx="56" fill="#ff6b35"/>
  <g class="horn"><path d="M40 124c0-19 13-33 32-33h40l104 15c7 1 12 8 12 18s-5 17-12 18l-104 15H72c-19 0-32-14-32-33z" fill="#fff6e5"/>
  <path d="M40 124c0-19 13-33 32-33h6v66h-6c-19 0-32-14-32-33z" fill="#ffd23f"/><rect x="100" y="60" width="56" height="44" rx="10" fill="#ffd23f"/>
  <ellipse cx="128" cy="61" rx="34" ry="13" fill="#fff6e5"/><ellipse cx="128" cy="61" rx="21" ry="7" fill="#1b1512"/></g></g></svg>`;

/** Peaks (0 to 100) as round bars. The drawing stretches to its box, the bars keep their width. */
export function wave(peaks, bars = peaks.length) {
  const step = peaks.length / bars;
  let d = '';
  for (let b = 0; b < bars; b++) {
    let v = 0;
    for (let k = Math.floor(b * step); k < Math.max(Math.floor(b * step) + 1, Math.floor((b + 1) * step)); k++) v = Math.max(v, peaks[k] ?? 0);
    const h = Math.max(1, v * 0.46);
    d += `M${(b + 0.5) * 10} ${(50 - h).toFixed(1)}V${(50 + h).toFixed(1)}`;
  }
  return `<svg class="wave" viewBox="0 0 ${bars * 10} 100" preserveAspectRatio="none" aria-hidden="true"><path d="${d}"/></svg>`;
}

export function applyLook(settings) {
  const light = settings.theme === 'light' || (settings.theme === 'system' && matchMedia('(prefers-color-scheme: light)').matches);
  document.documentElement.dataset.theme = light ? 'light' : 'dark';
  document.body.classList.toggle('still', !settings.animations || matchMedia('(prefers-reduced-motion: reduce)').matches);
}
