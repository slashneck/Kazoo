// The bottom bar: the picture of what goes where, the twists and the two volume knobs.

import { $, ask, html, i } from './core.js';
import { quiet, run, state } from './app.js';
import { openSetup, setupOpen } from './setup.js';
import { toast } from './overlays.js';

const twists = { chipmunk: 'Chipmunk', slowed: 'Slowed', reverse: 'Reverse', underwater: 'Underwater', cave: 'Cave', phone: 'Phone', fried: 'Fried' };
const knobs = [];

export function initDeck() {
  const row = $('.twists');
  for (const [name, label] of Object.entries(twists)) {
    const b = html(`<button class="twist" data-twist-name="${name}" aria-pressed="false"><span>${label}</span></button>`);
    b.onclick = () => ask('twist', { name: state.twist === name ? '' : name });
    row.append(b);
  }
  $('.knobs').append(
    knob({ name: 'You', color: 'sky', volume: 'hearVolume', on: 'hearOn', level: 'hear', tip: 'How loud sounds are in your headphones', base: 0.6, words: ['Hear', 'Muted'],
      tips: ['You hear your sounds. Click to play them for the others only.', "You don't hear your sounds. Click to hear them again."] }),
    knob({ name: 'Others', color: 'tangerine', volume: 'sendVolume', on: 'sendOn', level: 'send', tip: 'How loud sounds are for everyone else', base: 0.6, words: ['Hear', 'Muted'],
      tips: ["The others hear your sounds. Click to keep them to yourself.", "The others don't hear your sounds. Click to send them again."] }));
  $('#stopAll').onclick = () => ask('stop');
  $('#flow').onclick = openSetup;
  refreshDeck();
  setInterval(checkListeners, 2500);
  checkListeners();
}

const ARC = 2 * Math.PI * 28, SWEEP = 0.75;

function knob({ name, color, volume, on, level, tip, tips, words, base }) {
  const el = html(`<div class="knob" style="--kc:var(--${color})">
    <div class="knob-dial" role="slider" tabindex="0" aria-label="Volume for ${name}" aria-valuemin="0" aria-valuemax="100" data-tip="${tip}. Drag, scroll or double-click to reset.">
      <svg viewBox="0 0 64 64"><circle class="knob-track" cx="32" cy="32" r="28" stroke-dasharray="${ARC * SWEEP} ${ARC}"/><circle class="knob-value" cx="32" cy="32" r="28"/>
      <circle class="cap" cx="32" cy="32" r="20" stroke="none"/><circle class="glow" cx="32" cy="32" r="20"/><path class="pointer" d="M32 17v7"/></svg></div>
    <div class="knob-side"><span><b>${name}</b> <small></small></span><button></button></div></div>`);
  const dial = $('.knob-dial', el), ring = $('.knob-value', el), pointer = $('.pointer', el), number = $('small', el), button = $('button', el);
  let value = 0, timer;

  const draw = () => {
    ring.setAttribute('stroke-dasharray', `${Math.max(0.01, value * ARC * SWEEP)} ${ARC}`);
    pointer.setAttribute('transform', `rotate(${-135 + value * 270} 32 32)`);
    number.textContent = Math.round(value * 100);
    dial.setAttribute('aria-valuenow', Math.round(value * 100));
  };
  const set = v => {
    value = Math.min(1, Math.max(0, v));
    draw();
    clearTimeout(timer);
    timer = setTimeout(() => { timer = null; quiet(run('settings.set', { [volume]: Math.round(value * 100) / 100 })); }, 40);
  };
  dial.onpointerdown = e => {
    if (e.button !== 0) return;
    dial.setPointerCapture(e.pointerId);
    el.classList.add('turning');
    let y = e.clientY, x = e.clientX;
    const move = m => {
      set(value + (y - m.clientY + m.clientX - x) / (m.shiftKey ? 700 : 170));
      ({ clientX: x, clientY: y } = m);
    };
    const up = () => { dial.removeEventListener('pointermove', move); el.classList.remove('turning'); };
    dial.addEventListener('pointermove', move);
    dial.addEventListener('pointerup', up, { once: true });
    dial.addEventListener('pointercancel', up, { once: true });
  };
  dial.addEventListener('wheel', e => { e.preventDefault(); set(value - Math.sign(e.deltaY) * 0.04); }, { passive: false });
  dial.ondblclick = () => set(base);
  dial.onkeydown = e => {
    const by = { ArrowUp: 0.02, ArrowRight: 0.02, ArrowDown: -0.02, ArrowLeft: -0.02, PageUp: 0.1, PageDown: -0.1 }[e.key];
    if (by) { e.preventDefault(); set(value + by); }
  };
  button.onclick = () => quiet(run('settings.set', { [on]: !state.settings[on] }));

  knobs.push({
    refresh() {
      const heard = state.settings[on];
      el.classList.toggle('off', !heard);
      button.innerHTML = `${i(heard ? 'headphones' : 'deaf')}${words[heard ? 0 : 1]}`;
      button.dataset.tip = tips[heard ? 0 : 1];
      button.setAttribute('aria-pressed', !heard);
      if (!timer && !el.classList.contains('turning')) { value = state.settings[volume]; draw(); }
    },
    frame(f) { dial.style.setProperty('--live', state.settings[on] && f.voices.length ? Math.min(1, f[level] * 1.6).toFixed(2) : 0); },
  });
  return el;
}

async function checkListeners() {
  if (document.hidden || !state.devices.cableRunning) { state.listeners = []; state.astray = null; refreshFlow(); return; }
  await findListeners();
  refreshFlow();
  hintAtFilters();
}

let hinted = false;

/** Kazoo can't see or change these switches, so it says it once per start, when a call begins. */
function hintAtFilters() {
  if (hinted || !state.settings.filterHint || setupOpen() || state.astray || !state.listeners.some(isDiscord)) return;
  hinted = true;
  toast('Krisp in Discord muffles sounds, and Automatic Gain Control makes them far too loud. Turn both off while you use Kazoo.',
    { text: 'OK', run: () => {} }, { stay: true, second: { text: "Don't show again", run: () => quiet(run('settings.set', { filterHint: false })) } });
}

/** Who is on the virtual mic, and whether Discord is on the wrong mic or speaker. */
export async function findListeners() {
  const now = await ask('listeners').catch(() => null);
  state.listeners = now?.here ?? [];
  state.astray = now?.speaker.some(isDiscord) ? 'speaker' : !now?.here.some(isDiscord) && now?.elsewhere.some(isDiscord) ? 'mic' : null;
}

const isDiscord = name => /discord|vesktop|vencord|legcord/i.test(name);
export const listenerName = () => {
  const names = state.listeners ?? [];
  return names.some(isDiscord) ? 'Discord' : names[0] ? names[0][0].toUpperCase() + names[0].slice(1) : null;
};

export function refreshDeck() {
  for (const k of knobs) k.refresh();
  document.body.dataset.twist = state.twist;
  for (const b of document.querySelectorAll('.twist')) {
    b.classList.toggle('on', b.dataset.twistName === state.twist);
    b.setAttribute('aria-pressed', b.dataset.twistName === state.twist);
  }
  refreshFlow();
}

function refreshFlow() {
  const flow = $('#flow'), who = listenerName(), up = !!state.devices.cableRunning;
  flow.classList.toggle('broken', !up);
  const astray = up && state.astray;
  flow.classList.toggle('astray', !!astray);
  $('b', flow).textContent = !up ? 'Not connected' : astray ? 'Discord' : who ?? 'Ready';
  $('small', flow).textContent = !up ? 'Connect Discord' : astray ? `is on the wrong ${astray}` : who ? 'is listening' : 'Join a call';
  $('.flow-mic', flow).textContent = state.settings.sendMic ? 'Your mic' : 'Mic is off';
  flow.dataset.tip = !up ? 'Only you hear your sounds. Click to set up Discord.' : astray ? 'Click to see what to change in Discord.' : who ? `${who} hears your mic and your sounds` : 'Discord shows up here once you are in a call';
}

let micLevel = 0, soundLevel = 0, spread = 0, colors, colorsFor;

/** Two strings, your mic and your sounds, that become one on the way to Discord. They swing with the real levels. */
export function drawFlow(now) {
  const canvas = $('#flow canvas'), f = state.frame;
  if (f) for (const k of knobs) k.frame(f);
  const k = devicePixelRatio, w = canvas.clientWidth, h = canvas.clientHeight;
  if (!w) return;
  if (canvas.width !== Math.round(w * k)) { canvas.width = Math.round(w * k); canvas.height = Math.round(h * k); }
  const theme = document.documentElement.dataset.theme;
  if (colorsFor !== theme) {
    const css = getComputedStyle(document.documentElement);
    colors = { mic: css.getPropertyValue('--text-2'), sound: css.getPropertyValue('--tangerine'), idle: css.getPropertyValue('--line-2'), text: css.getPropertyValue('--text') };
    colorsFor = theme;
  }
  const up = !!state.devices.cableRunning, sending = state.settings.sendOn;
  const playing = f?.voices.some(v => !v.onlyMe) && sending ? Math.max(...f.voices.map(v => v.level)) : 0;
  micLevel += ((state.settings.sendMic ? f?.mic ?? 0 : 0) - micLevel) * 0.25;
  soundLevel += (Math.min(1, playing) - soundLevel) * 0.25;
  spread += ((up ? 1 : 0) - spread) * 0.12;

  const c = canvas.getContext('2d');
  c.setTransform(k, 0, 0, k, 0, 0);
  c.clearRect(0, 0, w, h);
  c.lineWidth = 2.5;
  c.lineCap = 'round';
  const still = document.body.classList.contains('still');
  const x0 = 76, x1 = w - 142, join = x0 + (x1 - x0) * 0.62, gap = (1 - spread) * 26;
  const line = (y, level, color, speed) => {
    c.strokeStyle = color;
    c.beginPath();
    const end = up || spread > 0.5 ? x1 : join - gap;
    for (let x = x0; x <= end; x += 2) {
      const t = Math.min(1, (x - x0) / (join - x0)), s = t * t * (3 - 2 * t);
      const swing = still ? 0 : Math.sin(x * 0.11 - now * speed) * Math.sin(Math.PI * Math.min(1, (x - x0) / (x1 - x0))) * Math.min(15, level * 42);
      const at = y + (h / 2 - y) * s * spread + swing;
      x === x0 ? c.moveTo(x, at) : c.lineTo(x, at);
    }
    c.stroke();
  };
  line(17, micLevel, state.settings.sendMic ? colors.mic : colors.idle, 0.012);
  line(h - 17, soundLevel, sending ? colors.sound : colors.idle, 0.016);
  c.fillStyle = up ? (listenerName() ? colors.sound : colors.text) : colors.idle;
  c.beginPath();
  c.arc(x1 + 6, h / 2, 5 + Math.min(4, Math.max(micLevel, soundLevel) * 8) * spread, 0, 7);
  c.fill();
}
