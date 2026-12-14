import { $, $$, applyLook, ask, esc, html, i, icon, logo, on, wave } from './core.js';
import { closeMenus, initOverlays, menu, problem, toast } from './overlays.js';
import { closeEditor, editing, openEditor, refreshEditor, editorFrame } from './editor.js';
import { drawFlow, initDeck, refreshDeck } from './deck.js';
import { refreshSettings, showSettings, settingsFrame } from './settings.js';
import { openSetup, setupFrame } from './setup.js';
import { showDiscover, stop as stopListening } from './discover.js';

export const state = { library: { boards: [] }, settings: {}, devices: {}, update: {}, board: '', view: 'board', playing: new Map(), frame: null, twist: '', paused: false, listeners: [] };

export const allPads = () => state.library.boards.flatMap(b => b.pads);
export const findPad = id => allPads().find(p => p.id === id);
export const boardOf = id => state.library.boards.find(b => b.pads.some(p => p.id === id));
export const board = () => state.library.boards.find(b => b.id === state.board) ?? state.library.boards[0];
/** Runs a request and shows what went wrong, if anything did. */
export const run = (method, params, files) => ask(method, params, files).catch(e => { problem(e.message); throw e; });
export const quiet = promise => promise.catch(() => {});

const grid = $('#grid'), search = $('#search');

// ---------- boards ----------

export function showBoard(id) {
  state.board = id;
  search.value = '';
  localStorage.board = id;
  showView('board');
  renderPads({ animate: true });
  $('#scroller').scrollTop = 0;
}

function renderBoards() {
  const list = $('#boards');
  list.replaceChildren(...state.library.boards.map(b => {
    const el = html(`<button class="rail-item" data-board="${b.id}"><span class="name">${esc(b.name)}</span><span class="count">${b.pads.length}</span><span class="beat"><i></i><i></i><i></i></span></button>`);
    el.classList.toggle('current', state.view === 'board' && b.id === state.board && !search.value);
    el.onclick = () => showBoard(b.id);
    el.oncontextmenu = e => { e.preventDefault(); boardMenu(b, e.clientX, e.clientY); };
    return el;
  }));
  $('#settingsButton').classList.toggle('current', state.view === 'settings');
  $('#discoverButton').classList.toggle('current', state.view === 'discover');
  if (document.activeElement !== $('#boardName')) $('#boardName').value = board()?.name ?? '';
}

function boardMenu(b, x, y) {
  const index = state.library.boards.indexOf(b);
  menu(x, y, [
    { icon: 'edit', text: 'Rename', run: () => { showBoard(b.id); $('#boardName').select(); } },
    index > 0 && { icon: 'arrow', text: 'Move up', run: () => quiet(run('board.move', { id: b.id, index: index - 1 })) },
    index < state.library.boards.length - 1 && { icon: 'arrow', text: 'Move down', run: () => quiet(run('board.move', { id: b.id, index: index + 1 })) },
    { icon: 'save', text: 'Share as a pack', run: async () => { if (await quiet(run('board.export', { id: b.id }))) toast('Pack saved. Friends can drop it on their Kazoo.'); } },
    { icon: 'spark', text: 'Add the starter sounds', run: () => quiet(run('starter.add', { board: b.id })) },
    '-',
    { icon: 'trash', text: 'Delete board', danger: true, run: async () => {
      await run('board.delete', { id: b.id });
      toast(`${b.name} is deleted`, { text: 'Undo', run: async () => { await run('board.restore', { id: b.id }); showBoard(b.id); } });
    } },
  ]);
}

// ---------- pads ----------

const modeIcons = { loop: 'loop', hold: 'hold', toggle: 'toggle', layer: 'layers' };

function fillPad(el, pad) {
  const key = JSON.stringify([pad.name, pad.emoji, pad.image, pad.color, pad.hotkey, pad.mode, pad.takes.length, pad.takes[0]?.peaks]);
  if (el.dataset.key === key) return;
  el.dataset.key = key;
  el.style.setProperty('--c', `var(--${pad.color})`);
  el.classList.toggle('pictured', !!pad.image);
  el.setAttribute('aria-label', pad.name);
  const content = `
    <div class="top"><span class="emoji">${pad.image ? '' : esc(pad.emoji)}</span>${pad.hotkey ? `<kbd>${esc(pad.hotkey.label)}</kbd>` : ''}</div>
    ${wave(pad.takes[0]?.peaks ?? [], 28)}
    <div class="label"><span>${esc(pad.name)}</span>${pad.takes.length > 1 ? `<span class="many">${pad.takes.length} takes</span>` : ''}${modeIcons[pad.mode] ? i(modeIcons[pad.mode]) : ''}</div>`;
  const picture = pad.image ? `<div class="picture" style="background-image:url('https://images.kazoo/${esc(pad.image)}')"></div>` : '';
  $('.face', el).innerHTML = `<div class="layer rest">${picture}${content}</div><div class="layer lit" aria-hidden="true">${content}</div>`;
}

function createPad(pad) {
  const el = html(`<div class="pad" role="button" tabindex="0" data-id="${pad.id}"><div class="face"></div><div class="ring"></div>
    <div class="tools"><button class="tool" data-do="preview" data-tip="Only you hear it" aria-label="Play only for you">${icon('headphones')}</button><button class="tool" data-do="edit" data-tip="Customize" aria-label="Customize">${icon('edit')}</button></div></div>`);
  el.oncontextmenu = e => { e.preventDefault(); padMenu(pad.id, e.clientX, e.clientY); };
  el.onkeydown = e => {
    if (e.target !== el || e.repeat) return;
    if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); press(pad.id, e.altKey); }
    else if (e.key === 'e') openEditor(pad.id);
    else if (e.key === 'Delete') deletePad(pad.id);
    else if (e.key.startsWith('Arrow')) { e.preventDefault(); step(el, e.key); }
  };
  el.onkeyup = e => { if ((e.key === 'Enter' || e.key === ' ') && findPad(pad.id)?.mode === 'hold') ask('pad.release', { id: pad.id }); };
  el.onpointerdown = e => padDown(e, el, pad.id);
  for (const b of $$('.tool', el)) {
    b.onpointerdown = e => e.stopPropagation();
    b.onclick = e => {
      e.stopPropagation();
      if (b.dataset.do === 'edit') openEditor(pad.id);
      else press(pad.id, true);
    };
  }
  return el;
}

function step(el, key) {
  const pads = $$('.pad', grid), columns = getComputedStyle(grid).gridTemplateColumns.split(' ').length;
  const by = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -columns, ArrowDown: columns }[key];
  pads[pads.indexOf(el) + by]?.focus();
}

/** With once, a pad plays through a single time, whatever its mode. */
export function press(id, onlyMe = false, once = false) {
  quiet(run('pad.press', { id, onlyMe, once }));
}

export function renderPads({ animate = false } = {}) {
  const query = search.value.trim().toLowerCase();
  const pads = query ? allPads().filter(p => p.name.toLowerCase().includes(query) || p.emoji === query).sort((a, b) => b.plays - a.plays) : board()?.pads ?? [];
  const before = new Map($$('.pad', grid).map(el => [el.dataset.id, { el, box: el.getBoundingClientRect() }]));
  const moved = [];
  let fresh = 0;
  const nodes = pads.map(pad => {
    const old = before.get(pad.id);
    const el = old?.el ?? createPad(pad);
    fillPad(el, pad);
    el.classList.toggle('selected', editing() === pad.id);
    if (old) moved.push(old);
    else {
      el.classList.add('fresh');
      el.style.setProperty('--n', Math.min(fresh++, 14));
      el.addEventListener('animationend', () => el.classList.remove('fresh'), { once: true });
    }
    return el;
  });
  if (!query && pads.length) {
    const add = html(`<button class="add-tile">${i('plus')}<span>Add sounds</span></button>`);
    add.onclick = addMenu;
    nodes.push(add);
  }
  if (query && !pads.length) nodes.push(html(`<p class="board-tag">Nothing is called "${esc(query)}".</p>`));
  grid.replaceChildren(...nodes);
  grid.hidden = !nodes.length;
  if (!animate) {
    for (const { el, box } of moved) {
      const now = el.getBoundingClientRect(), dx = box.x - now.x, dy = box.y - now.y;
      if (dx || dy) el.animate([{ transform: `translate(${dx}px, ${dy}px)` }, { transform: 'none' }], { duration: document.body.classList.contains('still') ? 0 : 260, easing: 'cubic-bezier(.2,.8,.2,1)' });
    }
  }
  renderEmpty(!query && !pads.length);
  paint();
}

function renderEmpty(show) {
  const el = $('#empty');
  el.hidden = !show;
  if (!show || el.firstChild) return;
  el.append(html(`<div><div class="demo-pads">${['tangerine', 'lemon', 'mint', 'sky', 'grape'].map((c, n) => `<i style="--c:var(--${c});--n:${n}"></i>`).join('')}</div>
    <h2>It's quiet in here</h2><p>Drop sounds or videos anywhere on this window, or start with a dozen classics like the airhorn and the sad trombone.</p>
    <div class="row center"><button class="button primary" data-do="starter">Add starter sounds</button><button class="button" data-do="files">Choose files</button><button class="button" data-do="find">Find free sounds</button></div></div>`));
  $('[data-do=find]', el).onclick = showDiscover;
  $('[data-do=starter]', el).onclick = async e => {
    const button = e.currentTarget;
    button.disabled = true;
    await quiet(run('starter.add', { board: board().id }));
    button.disabled = false;
  };
  $('[data-do=files]', el).onclick = pickFiles;
}

function padMenu(id, x, y) {
  const pad = findPad(id), home = boardOf(id);
  const others = state.library.boards.filter(b => b !== home);
  menu(x, y, [
    { icon: 'edit', text: 'Customize', run: () => openEditor(id) },
    { icon: 'headphones', text: 'Play only for you', run: () => press(id, true) },
    { icon: 'copy', text: 'Duplicate', run: () => quiet(run('pad.duplicate', { id })) },
    { icon: 'save', text: "Save for Discord's soundboard", run: () => saveForDiscord(pad) },
    others.length && { label: 'Move to' },
    ...others.map(b => ({ icon: 'folder', text: b.name, run: () => movePad(id, b) })),
    '-',
    { icon: 'trash', text: 'Delete', danger: true, run: () => deletePad(id) },
  ]);
}

async function movePad(id, target) {
  const from = boardOf(id), index = from.pads.findIndex(p => p.id === id), name = findPad(id).name;
  await run('pad.move', { id, board: target.id, index: -1 });
  toast(`${name} is on ${target.name} now`, { text: 'Undo', run: () => run('pad.move', { id, board: from.id, index }) });
}

export async function saveForDiscord(pad) {
  const take = pad.takes[0], long = (take.end - take.start) / pad.speed > 5.1;
  if (await quiet(run('pad.discord', { id: pad.id }))) toast(long ? 'Saved. Discord only takes 5.2 seconds, so the end was cut.' : 'Saved. You can upload it in your Discord server settings now.');
}

export async function deletePad(id) {
  const name = findPad(id)?.name;
  if (editing() === id) closeEditor();
  await run('pad.delete', { id });
  toast(`${name} is deleted`, { text: 'Undo', run: () => run('pad.restore', { id }) });
}

// Pressing and dragging. A pad plays when you let go, so dragging one around never makes a noise.
// Pads that play while held start right away and can't be dragged.
function padDown(e, el, id) {
  if (e.button !== 0) return;
  const hold = findPad(id).mode === 'hold', x0 = e.clientX, y0 = e.clientY, onlyMe = e.altKey;
  let ghost, box, target = null;
  el.classList.add('down');
  grid.setPointerCapture(e.pointerId); // not the pad itself: it moves around in the page while dragging
  if (hold) press(id, onlyMe);

  const move = m => {
    if (hold || search.value) return;
    if (!ghost) {
      if (Math.hypot(m.clientX - x0, m.clientY - y0) < 8) return;
      box = el.getBoundingClientRect();
      ghost = el.cloneNode(true);
      ghost.classList.add('ghost');
      ghost.classList.remove('down', 'selected');
      Object.assign(ghost.style, { width: `${box.width}px`, height: `${box.height}px` });
      ghost.style.setProperty('--gx', `${x0 - box.x}px`);
      ghost.style.setProperty('--gy', `${y0 - box.y}px`);
      document.body.append(ghost);
      document.body.classList.add('dragging');
      el.classList.add('ghosted');
    }
    ghost.style.left = `${box.x + m.clientX - x0}px`;
    ghost.style.top = `${box.y + m.clientY - y0}px`;
    const under = document.elementsFromPoint(m.clientX, m.clientY);
    const overBoard = under.find(n => n.dataset?.board && n.dataset.board !== state.board);
    $$('.rail-item.target').forEach(n => n.classList.remove('target'));
    overBoard?.classList.add('target');
    ghost.classList.toggle('small', !!overBoard);
    const overPad = under.map(n => n.closest('#grid .pad')).find(n => n && n !== el);
    target = overBoard ? { board: overBoard.dataset.board } : target?.board ? null : target;
    if (overPad && !overPad.getAnimations().length) {
      const pads = $$('.pad', grid), from = pads.indexOf(el), to = pads.indexOf(overPad);
      const boxes = pads.map(p => p.getBoundingClientRect());
      if (from < to) overPad.after(el); else overPad.before(el);
      pads.forEach((p, n) => {
        const now = p.getBoundingClientRect();
        if (p !== el && (now.x !== boxes[n].x || now.y !== boxes[n].y)) p.animate([{ transform: `translate(${boxes[n].x - now.x}px, ${boxes[n].y - now.y}px)` }, { transform: 'none' }], { duration: 200, easing: 'cubic-bezier(.2,.8,.2,1)' });
      });
      target = { index: to };
    }
  };
  const up = u => {
    grid.removeEventListener('pointermove', move);
    grid.removeEventListener('pointerup', up);
    grid.removeEventListener('pointercancel', up);
    document.body.classList.remove('dragging');
    el.classList.remove('down', 'ghosted');
    $$('.rail-item.target').forEach(n => n.classList.remove('target'));
    if (hold) { ask('pad.release', { id }); return; }
    if (ghost) {
      const end = el.getBoundingClientRect(), now = ghost.getBoundingClientRect();
      ghost.remove();
      if (u.type === 'pointercancel') { renderPads(); return; }
      if (target?.board) movePad(id, state.library.boards.find(b => b.id === target.board));
      else {
        el.animate([{ transform: `translate(${now.x - end.x}px, ${now.y - end.y}px)` }, { transform: 'none' }], { duration: 220, easing: 'cubic-bezier(.2,.8,.2,1)' });
        if (target) quiet(run('pad.move', { id, board: state.board, index: target.index }));
      }
      return;
    }
    if (u.type === 'pointerup' && el.contains(document.elementFromPoint(u.clientX, u.clientY))) press(id, onlyMe || u.altKey);
  };
  grid.addEventListener('pointermove', move);
  grid.addEventListener('pointerup', up);
  grid.addEventListener('pointercancel', up);
}

// ---------- adding ----------

let recording = null;

function addMenu(e) {
  const box = e.currentTarget.getBoundingClientRect();
  menu(box.x, box.bottom + 6, [
    { icon: 'folder', text: 'Choose files', run: pickFiles },
    { icon: 'discover', text: 'Find free sounds', run: showDiscover },
    { icon: 'mic', text: 'Record something', run: record },
    { icon: 'catch', text: 'Catch what just played', run: catchNow },
    { icon: 'spark', text: 'Add the starter sounds', run: () => quiet(run('starter.add', { board: board().id })) },
  ], box);
}

async function pickFiles() {
  imported(await quiet(run('import.pick', { board: board().id })));
}

function imported(result) {
  if (!result) return;
  if (result.openBoard) showBoard(result.openBoard);
  const { added, failed } = result;
  if (failed.length === 1) problem(`${failed[0].name}: ${failed[0].error}`);
  else if (failed.length) problem(`${failed.length} files couldn't be added. They may be damaged or have no sound.`);
  if (added.length) $(`.pad[data-id="${added[0]}"]`)?.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  if (added.length === 1) openEditor(added[0]);
}

async function record() {
  if (recording) return;
  if (!await ask('record.start').then(() => true, e => problem(e.message))) return;
  const began = Date.now();
  recording = toast('', { text: 'Done', run: () => finish(true) }, { stay: true, second: { text: 'Cancel', run: () => finish(false) } });
  const label = $('span', recording);
  const tick = setInterval(() => { label.textContent = `Recording your mic, ${((Date.now() - began) / 1000).toFixed(1)} s`; }, 100);
  async function finish(keep) {
    clearInterval(tick);
    recording = null;
    const id = await quiet(run('record.stop', { keep, board: board().id }));
    if (id) openEditor(id);
    else if (keep) problem('Nothing was recorded');
  }
}

async function catchNow() {
  if (!state.settings.catchEnabled) {
    showSettings('catch');
    toast('Switch Catch on first. From then on it remembers the last seconds.');
    return;
  }
  const id = await quiet(run('catch'));
  if (!id) return;
  const button = $('#catchButton');
  button.classList.remove('got');
  void button.offsetWidth;
  button.classList.add('got');
  showPad(id);
}

export function showPad(id) {
  const home = boardOf(id);
  if (!home) return;
  showBoard(home.id);
  openEditor(id);
  $(`.pad[data-id="${id}"]`)?.scrollIntoView({ block: 'center' });
}

let dragDepth = 0;
const hasFiles = e => [...(e.dataTransfer?.types ?? [])].includes('Files');
addEventListener('dragenter', e => { if (hasFiles(e)) { e.preventDefault(); dragDepth++; $('#drop').hidden = false; } });
addEventListener('dragover', e => e.preventDefault());
addEventListener('dragleave', () => { if (dragDepth && !--dragDepth) $('#drop').hidden = true; });
addEventListener('drop', async e => {
  e.preventDefault();
  dragDepth = 0;
  $('#drop').hidden = true;
  if (!e.dataTransfer.files.length) return;
  if (state.view !== 'board') showBoard(board().id);
  imported(await quiet(run('import.files', { board: board().id }, e.dataTransfer.files)));
});

// ---------- what is playing ----------

/** Fills pads as they play. The program reports about 30 times a second, the frames between are estimated. */
function paint(now = performance.now()) {
  for (const el of $$('.pad', grid)) {
    const voice = state.playing.get(el.dataset.id);
    el.classList.toggle('on', !!voice);
    if (!voice) continue;
    el.classList.toggle('private', voice.onlyMe);
    const p = voice.progress + voice.perSecond * (now - voice.at) / 1000;
    el.style.setProperty('--p', Math.min(1, p).toFixed(4));
    el.style.setProperty('--l', Math.min(1, voice.level).toFixed(3));
  }
}

function loop(now) {
  if (state.playing.size) paint(now);
  drawFlow(now);
  requestAnimationFrame(loop);
}

on('frame', frame => {
  const had = state.playing.size, at = performance.now();
  state.frame = frame;
  state.playing = new Map(frame.voices.filter(v => v.pad).map(v => [v.pad, { ...v, at }]));
  if (had && !state.playing.size) paint();
  if (had || state.playing.size) {
    const homes = new Set([...state.playing.keys()].map(id => boardOf(id)?.id));
    for (const el of $$('#boards .rail-item')) el.classList.toggle('sounding', homes.has(el.dataset.board));
  }
  $('#stopAll').classList.toggle('busy', frame.voices.length > 0);
  editorFrame();
  settingsFrame(frame);
  setupFrame(frame);
});

on('hit', id => {
  const pad = findPad(id);
  if (pad) pad.plays++;
  const ring = $(`#grid .pad[data-id="${id}"] .ring`);
  if (!ring) return;
  ring.classList.remove('go');
  void ring.offsetWidth;
  ring.classList.add('go');
});

on('library', library => {
  state.library = library;
  if (!library.boards.some(b => b.id === state.board)) state.board = library.boards[0].id;
  renderBoards();
  renderPads();
  if (editing() && !findPad(editing())) closeEditor();
  refreshEditor();
});
on('settings', settings => {
  state.settings = settings;
  applyLook(settings);
  refreshChrome();
  refreshDeck();
  refreshSettings();
});
on('devices', devices => { state.devices = devices; refreshDeck(); refreshChrome(); refreshSettings(); });
on('twist', twist => { state.twist = twist; refreshDeck(); });
on('paused', paused => { state.paused = paused; refreshSettings(); toast(paused ? 'Hotkeys are off' : 'Hotkeys are on'); });
on('update', update => { state.update = update; refreshChrome(); refreshSettings(); });
on('problem', problem);
on('caught', showPad);
on('openPad', showPad);
let importToast;
on('importing', p => {
  if (!p) { importToast?.close(); importToast = null; return; }
  importToast ??= toast('', null, { stay: true });
  $('span', importToast).textContent = `Adding sounds, ${p.done} of ${p.total}`;
});

export function refreshChrome() {
  const { settings, devices, update } = state;
  grid.style.setProperty('--pad-size', `${settings.padSize}px`);
  const c = $('#catchButton'), key = $('kbd', c);
  c.classList.toggle('off', !settings.catchEnabled);
  c.classList.toggle('live', !!devices.catchRunning);
  c.dataset.tip = settings.catchEnabled ? `Turns the last ${settings.catchSeconds} seconds into a sound` : 'Turns what you just heard into a sound';
  key.hidden = !settings.catchHotkey;
  key.textContent = settings.catchHotkey?.label ?? '';
  const chip = $('#updateChip');
  chip.hidden = !(update.state === 'ready' || (update.state === 'available' && !update.canInstall));
  chip.innerHTML = update.state === 'ready' ? `Restart to update<small>Version ${esc(update.available)} is ready</small>` : `Version ${esc(update.available)} is out<small>Get it on GitHub</small>`;
  chip.onclick = () => ask(update.state === 'ready' ? 'update.install' : 'open', { link: 'releases' });
}

// ---------- start ----------

async function start() {
  for (const el of $$('[data-i]')) el.innerHTML = icon(el.dataset.i);
  $('#brand').innerHTML = `${logo}<span>Kazoo</span>`;
  $('#brand svg').onclick = e => {
    const svg = e.currentTarget;
    svg.classList.remove('toot');
    void svg.getBoundingClientRect();
    svg.classList.add('toot');
    quiet(ask('logo.play'));
  };
  const init = await ask('app.init');
  Object.assign(state, init);
  state.board = init.library.boards.some(b => b.id === localStorage.board) ? localStorage.board : init.library.boards[0].id;
  applyLook(state.settings);
  initOverlays();
  initDeck();
  refreshChrome();
  renderBoards();
  renderPads({ animate: true });

  $('#addSounds').onclick = addMenu;
  $('#addBoard').onclick = async () => { showBoard(await run('board.add', { name: 'New board' })); $('#boardName').select(); };
  $('#boardMenu').onclick = e => { const b = e.currentTarget.getBoundingClientRect(); boardMenu(board(), b.right - 210, b.bottom + 6); };
  $('#settingsButton').onclick = () => showSettings();
  $('#discoverButton').onclick = showDiscover;
  $('#catchButton').onclick = catchNow;
  const name = $('#boardName');
  name.onkeydown = e => { if (e.key === 'Enter' || e.key === 'Escape') { if (e.key === 'Escape') name.value = board().name; name.blur(); } };
  name.onblur = () => { if (name.value.trim() && name.value !== board().name) quiet(run('board.rename', { id: board().id, name: name.value })); else name.value = board().name; };
  search.oninput = () => { renderBoards(); renderPads(); };
  search.onkeydown = e => {
    if (e.key === 'Escape') { search.value = ''; search.oninput(); search.blur(); }
    if (e.key === 'Enter') { const first = $('.pad', grid); if (first) press(first.dataset.id, e.altKey); }
    if (e.key === 'ArrowDown') { e.preventDefault(); $('.pad', grid)?.focus(); }
  };
  addEventListener('keydown', e => {
    if (e.ctrlKey && e.key === 'f') { e.preventDefault(); if (state.view !== 'board') showBoard(board().id); search.select(); }
    if (e.ctrlKey && e.key === ',') showSettings();
    if (e.key === 'Escape' && !closeMenus() && editing() && !/INPUT|SELECT/.test(document.activeElement?.tagName)) closeEditor();
  });
  matchMedia('(prefers-color-scheme: light)').addEventListener('change', () => applyLook(state.settings));

  document.body.classList.remove('booting');
  requestAnimationFrame(loop);
  if (!state.settings.setupDone) openSetup();
}

export function showView(view) {
  if (state.view === 'discover' && view !== 'discover') stopListening();
  state.view = view;
  for (const name of ['board', 'discover', 'settings']) $(`#${name}View`).hidden = name !== view;
  if (view !== 'board') closeEditor();
  renderBoards();
}

start();
