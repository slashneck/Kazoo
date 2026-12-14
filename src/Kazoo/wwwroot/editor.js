// The panel on the right where one sound gets its look, key, trim and behavior.

import { $, $$, ask, esc, html, i, on, wave } from './core.js';
import { deletePad, findPad, press, quiet, renderPads, run, saveForDiscord, state } from './app.js';
import { closeMenus, popup, toast } from './overlays.js';

const panel = $('#editor');
let current = null, take = 0, waveFor = '', peaks = null, listening = false, saving;

const modes = [
  ['restart', 'restart', 'Play from the start'],
  ['layer', 'layers', 'Play on top of itself'],
  ['toggle', 'toggle', 'Play, press again to stop'],
  ['loop', 'loop', 'Repeat until pressed again'],
  ['hold', 'hold', 'Play while held'],
];
const emojis = ('😂 🤣 💀 😭 😱 😎 🤡 👹 🤨 😴 🥶 🤯 😈 👻 👽 🤖 👏 👍 👎 🙏 💪 🖕 👀 🧠 ' +
  '🔥 💥 ✨ 💯 ❤️ 💔 💸 🏆 🎉 🎺 📯 🥁 🪘 🎸 🎹 🎤 🔔 🚨 📢 💿 ✅ ❌ ❓ ❗ ⏰ 💣 🔫 ⚔️ ' +
  '🚗 🚀 🚽 🚪 🐐 🐱 🐶 🐸 🦆 🐔 🦗 🐍 🍕 🍺 ☕ 🍌').split(' ');

export const editing = () => current;

export function openEditor(id) {
  const pad = findPad(id);
  if (!pad) return;
  if (current === id) { panel.scrollTop = 0; return; }
  if (listening) ask('hotkey.cancel');
  listening = false;
  current = id;
  take = 0;
  waveFor = '';
  panel.hidden = false;
  panel.scrollTop = 0;
  render();
  for (const el of $$('#grid .pad')) el.classList.toggle('selected', el.dataset.id === id);
}

export function closeEditor() {
  if (!current) return;
  if (listening) ask('hotkey.cancel');
  listening = false;
  current = null;
  panel.hidden = true;
  panel.replaceChildren();
  for (const el of $$('#grid .pad.selected')) el.classList.remove('selected');
}

export function refreshEditor() {
  if (current && !panel.contains(document.activeElement?.closest?.('input')) && !listening) render();
}

/** Shows a change at once, and sends it a moment later so dragging a slider isn't a hundred requests. */
function change(values) {
  const pad = findPad(current), id = current;
  Object.assign(pad, values);
  renderPads();
  clearTimeout(saving?.timer);
  if (saving && saving.id !== id) ask('pad.update', { id: saving.id, ...saving.values });
  const all = { ...(saving?.id === id ? saving.values : {}), ...values };
  saving = { id, values: all, timer: setTimeout(() => { saving = null; quiet(run('pad.update', { id, ...all })); }, 120) };
}

const seconds = s => `${s.toFixed(2)} s`;

function render() {
  const pad = findPad(current);
  if (!pad) return;
  take = Math.min(take, pad.takes.length - 1);
  const scroll = panel.scrollTop;
  panel.style.setProperty('--c', `var(--${pad.color})`);
  const el = html(`<div class="ed">
    <div class="ed-head">
      <button class="ed-emoji" data-tip="Emoji or picture" aria-label="Emoji or picture">${pad.image ? '' : esc(pad.emoji) || i('image')}</button>
      <input class="field" id="edName" maxlength="60" spellcheck="false" aria-label="Name">
      <button class="icon-button" id="edClose" aria-label="Close">${i('close')}</button>
    </div>
    <div class="swatches" role="group" aria-label="Color">${state.colors.map(c => `<button class="swatch${c === pad.color ? ' on' : ''}" data-color="${c}" style="--c:var(--${c})" aria-label="${c}"></button>`).join('')}</div>
    <div>
      <div class="trim"><div class="outside"></div><div class="inside"></div><div class="playhead"></div><div class="handle" data-edge="start"></div><div class="handle" data-edge="end"></div></div>
      <div class="trim-row"><span id="trimText"></span><button class="button small" id="edPlay">${i('headphones')}Listen</button></div>
    </div>
    <div><h3>Hotkey</h3><div id="edHotkey"></div></div>
    <div><h3>Volume<small id="volText"></small></h3><input type="range" id="edVolume" min="0" max="2" step="0.01" aria-label="Volume"></div>
    <label class="toggle-row"><span class="grow"><b>Even out the loudness</b><small>As loud as your other sounds, however the file was made.</small></span><input type="checkbox" class="switch" id="edLevel"></label>
    <div><h3>When you press it</h3><div class="choices">${modes.map(([id, ic, text]) => `<button class="choice${pad.mode === id ? ' on' : ''}" data-mode="${id}">${i(ic)}<span>${text}</span></button>`).join('')}</div></div>
    <div><h3>Speed<small id="speedText"></small></h3><input type="range" id="edSpeed" min="0.5" max="2" step="0.01" aria-label="Speed"></div>
    <div class="two"><div><h3>Fade in<small id="inText"></small></h3><input type="range" id="edIn" min="0" max="3" step="0.05" aria-label="Fade in"></div>
      <div><h3>Fade out<small id="outText"></small></h3><input type="range" id="edOut" min="0" max="3" step="0.05" aria-label="Fade out"></div></div>
    <div><h3>Takes</h3><div class="takes"></div><p class="note">Add more files and every press plays a random one.</p></div>
    ${pad.credit ? `<div><h3>Made by</h3><p class="note">${esc(pad.credit.by)}, ${esc(pad.credit.license)}${pad.credit.page ? ' <button class="link" id="edCredit">Open its page</button>' : ''}</p></div>` : ''}
    <div class="row wrap"><button class="button small" id="edDiscord">${i('save')}Save for Discord</button><button class="button small danger" id="edDelete">${i('trash')}Delete</button></div>
  </div>`);
  panel.replaceChildren(el);
  panel.scrollTop = scroll;

  const emoji = $('.ed-emoji', el);
  if (pad.image) emoji.style.backgroundImage = `url('https://images.kazoo/${pad.image}')`;
  emoji.onclick = () => emojiMenu(emoji);
  const name = $('#edName', el);
  name.value = pad.name;
  name.oninput = () => { if (name.value.trim()) change({ name: name.value.trim() }); };
  name.onkeydown = e => { if (e.key === 'Enter' || e.key === 'Escape') { e.stopPropagation(); name.blur(); } };
  $('#edClose', el).onclick = closeEditor;
  if (pad.credit?.page) $('#edCredit', el).onclick = () => ask('open', { link: 'credit', page: pad.credit.page });
  for (const s of $$('.swatch', el)) s.onclick = () => { change({ color: s.dataset.color }); render(); };
  for (const m of $$('.choice', el)) m.onclick = () => { change({ mode: m.dataset.mode }); $$('.choice', el).forEach(x => x.classList.toggle('on', x === m)); };
  $('#edPlay', el).onclick = () => press(current, true, true);
  $('#edDiscord', el).onclick = () => saveForDiscord(findPad(current));
  $('#edDelete', el).onclick = () => deletePad(current);
  const level = $('#edLevel', el);
  level.checked = pad.level;
  level.onchange = () => change({ level: level.checked });

  slider('#edVolume', 'volume', '#volText', v => `${Math.round(v * 100)} %`, 1);
  slider('#edSpeed', 'speed', '#speedText', v => `${v.toFixed(2)}x`, 1);
  slider('#edIn', 'fadeIn', '#inText', v => v ? `${v.toFixed(2)} s` : 'Off', 0);
  slider('#edOut', 'fadeOut', '#outText', v => v ? `${v.toFixed(2)} s` : 'Off', 0);
  hotkeyField($('#edHotkey', el), pad.hotkey, 'pad', pad.id);
  renderTakes();
  trimmer();
}

export function fill(range) {
  range.style.setProperty('--v', `${((range.value - range.min) / (range.max - range.min)) * 100}%`);
}

function slider(selector, key, label, format, base) {
  const input = $(selector, panel), text = $(label, panel);
  const show = () => { text.textContent = format(+input.value); fill(input); };
  input.value = findPad(current)[key];
  show();
  input.oninput = () => { show(); change({ [key]: +input.value }); };
  input.ondblclick = () => { input.value = base; input.oninput(); };
}

function renderTakes() {
  const pad = findPad(current), box = $('.takes', panel);
  box.replaceChildren(...pad.takes.map((t, n) => {
    const row = html(`<div class="take${n === take ? ' on' : ''}"><button>Take ${n + 1}, ${seconds(t.end - t.start)}</button>${pad.takes.length > 1 ? `<button class="tool" aria-label="Remove take">${i('close')}</button>` : ''}</div>`);
    row.firstElementChild.onclick = () => { take = n; waveFor = ''; renderTakes(); trimmer(); };
    const remove = $('.tool', row);
    if (remove) remove.onclick = () => quiet(run('pad.removeTake', { id: current, take: n }));
    return row;
  }));
  const add = html(`<button class="button small">${i('plus')}Add a take</button>`);
  add.onclick = () => quiet(run('pad.addTakes', { id: current }));
  box.append(add);
}

// ---------- trimming ----------

async function trimmer() {
  const pad = findPad(current), t = pad.takes[take], box = $('.trim', panel), key = `${t.file}`;
  const place = () => {
    box.style.setProperty('--a', `${(t.start / t.duration) * 100}%`);
    box.style.setProperty('--b', `${(t.end / t.duration) * 100}%`);
    $('[data-edge=start]', box).style.left = `${(t.start / t.duration) * 100}%`;
    $('[data-edge=end]', box).style.left = `${(t.end / t.duration) * 100}%`;
    $('#trimText', panel).textContent = t.end - t.start < t.duration - 0.02 ? `${seconds(t.end - t.start)} of ${seconds(t.duration)}` : seconds(t.duration);
  };
  place();
  box.onpointerdown = e => {
    if (e.button !== 0) return;
    e.preventDefault();
    const area = box.getBoundingClientRect(), at = x => Math.min(1, Math.max(0, (x - area.x) / area.width)) * t.duration;
    const edge = e.target.dataset.edge ?? (Math.abs(at(e.clientX) - t.start) < Math.abs(at(e.clientX) - t.end) ? 'start' : 'end');
    const least = Math.min(0.05, t.duration);
    box.setPointerCapture(e.pointerId);
    const move = m => {
      t[edge] = edge === 'start' ? Math.min(at(m.clientX), t.end - least) : Math.max(at(m.clientX), t.start + least);
      place();
    };
    move(e);
    box.onpointermove = move;
    box.onpointerup = box.onpointercancel = async () => {
      box.onpointermove = box.onpointerup = box.onpointercancel = null;
      const id = current;
      const updated = await quiet(run('pad.trim', { id, take, start: t.start, end: t.end }));
      const now = findPad(id);
      if (!updated || !now) return;
      now.takes = updated.takes;
      renderPads();
      if (current === id) { renderTakes(); trimmer(); press(id, true, true); }
    };
  };
  if (waveFor !== key || !peaks) {
    waveFor = key;
    peaks = null;
    const loaded = await quiet(ask('pad.wave', { id: current, take, count: 90 }));
    if (waveFor !== key || !loaded) return;
    peaks = loaded;
  }
  $('.outside', box).innerHTML = $('.inside', box).innerHTML = wave(peaks);
}

/** Moves the line through the waveform while the sound plays. */
export function editorFrame() {
  if (!current) return;
  const line = $('.playhead', panel), pad = findPad(current), voice = state.playing.get(current);
  if (!line || !pad) return;
  const shown = voice && voice.take === take;
  line.style.opacity = shown ? 1 : 0;
  if (!shown) return;
  const t = pad.takes[take], p = state.twist === 'reverse' ? 1 - voice.progress : voice.progress;
  line.style.left = `${((t.start + p * (t.end - t.start)) / t.duration) * 100}%`;
}

// ---------- emoji ----------

function emojiMenu(anchor) {
  const id = current, box = anchor.getBoundingClientRect();
  const el = html(`<div class="menu emoji-menu"><input class="field" placeholder="Type or paste any emoji" maxlength="12" aria-label="Emoji"><div class="emoji-grid">${emojis.map(e => `<button>${e}</button>`).join('')}</div>
    <button class="item" data-do="picture">${i('image')}<span>Use a picture or GIF</span></button><button class="item" data-do="none">${i('close')}<span>Nothing</span></button></div>`);
  const pick = emoji => { closeMenus(); if (current === id) { change({ emoji, image: '' }); render(); } };
  for (const b of $$('.emoji-grid button', el)) b.onclick = () => pick(b.textContent);
  const input = $('input', el);
  input.oninput = () => { const found = input.value.match(/\p{Extended_Pictographic}[\p{Emoji_Modifier}‍️\p{Extended_Pictographic}]*|\p{Regional_Indicator}{2}/u); if (found) pick(found[0]); };
  input.onkeydown = e => { if (e.key === 'Enter' && input.value.trim()) pick(input.value.trim().slice(0, 3)); };
  $('[data-do=none]', el).onclick = () => pick('');
  $('[data-do=picture]', el).onclick = () => { closeMenus(); quiet(run('pad.image', { id })); };
  popup(el, box.x, box.bottom + 8);
  input.focus();
}

// ---------- hotkeys ----------

/** A field that shows a hotkey and records a new one when clicked. Used for pads and in the settings. */
export function hotkeyField(box, hotkey, kind, name) {
  const typing = hotkey && !hotkey.ctrl && !hotkey.alt && !hotkey.win && ((hotkey.key >= 48 && hotkey.key <= 90) || hotkey.key === 32 || hotkey.key === 13 || hotkey.key >= 186 && hotkey.key <= 222);
  const el = html(`<div><div class="hotkey" role="button" tabindex="0">${hotkey ? `<b>${esc(hotkey.label)}</b><button class="clear" aria-label="Remove hotkey">${i('close')}</button>` : '<span>Click, then press a key</span>'}</div>
    ${typing && name !== 'pushToTalk' ? '<p class="note warn">This also fires while you type. Adding Ctrl or Alt, or using the numpad, avoids that.</p>' : ''}</div>`);
  box.replaceChildren(el);
  const field = $('.hotkey', el);
  const redraw = key => hotkeyField(box, key, kind, name);
  field.onclick = async e => {
    if (e.target.closest('.clear')) {
      redraw(null);
      await quiet(run(kind === 'pad' ? 'pad.clearHotkey' : 'hotkey.clear', { id: name, name }));
      return;
    }
    if (field.classList.contains('listening')) { ask('hotkey.cancel'); return; }
    field.classList.add('listening');
    field.innerHTML = '<span>Press a key or mouse button, Esc cancels</span>';
    listening = true;
    const cancel = () => ask('hotkey.cancel');
    addEventListener('blur', cancel, { once: true });
    const result = await quiet(run(kind === 'pad' ? 'pad.hotkey' : 'hotkey.set', { id: name, name }));
    removeEventListener('blur', cancel);
    listening = false;
    if (!result || result.cancelled) { redraw(hotkey); return; }
    redraw(kind === 'pad' ? result.hotkey : result.settings[name]);
    if (result.tookFrom) toast(`That key was on ${result.tookFrom}. It's here now.`);
  };
  field.onkeydown = e => { if (e.key === 'Enter' && !field.classList.contains('listening') && e.target === field) field.click(); };
}

on('library', () => { if (current && !findPad(current)) closeEditor(); });
