// Three steps that get sounds into Discord: your devices, the virtual mic, and a check that it works.

import { $, ask, esc, html, i, on } from './core.js';
import { allPads, board, press, quiet, run, state } from './app.js';
import { findListeners, listenerName } from './deck.js';
import { options } from './settings.js';
import { problem } from './overlays.js';

const root = $('#setup');
let step = 0, timer, lists;

export const setupOpen = () => !root.hidden;

export async function openSetup() {
  if (!root.hidden) return;
  root.hidden = false;
  root.innerHTML = `<div class="setup-top"><div class="steps"><i></i><i></i><i></i></div><button class="button small" id="skip">Later</button></div><div id="setupBody" style="display:grid"></div>`;
  $('#skip', root).onclick = close;
  quiet(ask('mic.want', { on: true }));
  await show(state.settings.setupDone && state.devices.cableRunning ? 2 : 0);
}

function close() {
  clearInterval(timer);
  root.hidden = true;
  root.replaceChildren();
  quiet(ask('mic.want', { on: false }));
  if (!state.settings.setupDone) quiet(run('settings.set', { setupDone: true }));
}

function page(markup) {
  clearInterval(timer);
  const el = html(`<div class="setup-body">${markup}</div>`);
  $('#setupBody', root).replaceChildren(el);
  root.querySelectorAll('.steps i').forEach((s, n) => s.classList.toggle('done', n <= step));
  return el;
}

async function show(n) {
  step = n;
  lists = await ask('devices');
  if (root.hidden) return;
  [devicesPage, cablePage, discordPage][n]();
}

function devicesPage() {
  const el = page(`<h1>Let's get you loud</h1><p>Kazoo plays sounds to you and to everyone in your call. First, where do you listen and what do you talk into?</p>
    <label class="setup-field"><b>Headphones</b><select id="out"></select></label>
    <label class="setup-field"><b>Microphone</b><select id="in"></select><div class="meter"><i></i></div></label>
    <p class="note">Say something. The bar should move.</p>
    <div class="setup-foot"><button class="button primary" id="next">Looks good</button></div>`);
  const out = $('#out', el), mic = $('#in', el);
  options(out, lists.outputs, state.settings.headphonesId, 'Windows default');
  options(mic, lists.inputs, state.settings.micId, 'Windows default');
  out.onchange = () => quiet(run('settings.set', { headphonesId: out.value }));
  mic.onchange = () => quiet(run('settings.set', { micId: mic.value }));
  $('#next', el).onclick = () => show(1);
}

const stages = {
  download: ['Getting VB-CABLE', 'Straight from VB-Audio, 1.3 MB.'],
  install: ['Installing', 'Windows asks for your OK. Choose Yes, and Install if it asks about the driver.'],
  wait: ['Waiting for Windows', 'The new mic shows up in a moment.'],
};
let installing = false;
on('cableStep', name => {
  const box = $('.big-status', root);
  if (installing && box) box.innerHTML = `${i('wait')}<div><b>${stages[name][0]}</b><small>${stages[name][1]}</small></div>`;
});

async function cablePage() {
  if (lists.cables.length) {
    const id = state.settings.cableId, known = lists.cables.some(c => c.id === id);
    if (!known || !state.devices.cableRunning) await quiet(run('cable.use', { id: known ? id : lists.cables[0].id }));
    if (!root.hidden) show(2);
    return;
  }
  const el = page(`<h1>One click and Discord hears it</h1><p>Discord only listens to a microphone. Kazoo adds a virtual one that carries your voice and your sounds together, and takes it from there. Uninstalling Kazoo removes it again.</p>
    <div class="big-status">${i('mic')}<div><b>Virtual mic</b><small>Windows will ask for permission once.</small></div></div>
    <p class="note">It's VB-CABLE by VB-Audio, made by Vincent Burel. It is donationware and all participations are welcome: <button class="link" id="donate">vb-cable.com</button></p>
    <div class="setup-foot"><button class="button" id="back">Back</button><button class="button primary" id="get">Set it up for me</button><span class="grow"><button class="link" id="without">Use Kazoo without Discord</button></span></div>`);
  $('#donate', el).onclick = () => ask('open', { link: 'vbdonate' });
  $('#back', el).onclick = () => show(0);
  $('#without', el).onclick = close;
  const box = $('.big-status', el), get = $('#get', el);
  const say = (symbol, title, text) => { box.className = 'big-status'; box.innerHTML = `${i(symbol)}<div><b>${title}</b><small>${text}</small></div>`; };
  get.onclick = async () => {
    installing = get.disabled = $('#back', el).disabled = true;
    box.className = 'big-status wait';
    let outcome;
    try { outcome = await ask('cable.install'); }
    catch (error) { say('close', "That didn't work", `${esc(error.message)} <button class="link" id="manual">Open the website</button>`); $('#manual', el).onclick = () => ask('open', { link: 'vbcable' }); }
    installing = get.disabled = $('#back', el).disabled = false;
    if (root.hidden) return;
    if (outcome === 'ready') show(2);
    else if (outcome === 'cancelled') { say('mic', 'Nothing was installed', 'Windows needs your permission to add the mic. Try again whenever you like.'); get.textContent = 'Try again'; }
    else if (outcome === 'restart') { say('wait', 'Almost there', 'It is installed. Restart the PC once and open Kazoo again, the rest happens by itself.'); get.hidden = true; }
  };
  timer = setInterval(async () => { // also moves on when somebody installs a cable on their own
    if (installing) return;
    const now = await ask('devices').catch(() => null);
    if (now?.cables.length && step === 1 && !root.hidden && !installing) { clearInterval(timer); lists = now; cablePage(); }
  }, 1500);
}

function discordPage() {
  const name = state.devices.cable?.micName;
  if (!name) { show(1); return; }
  const auto = state.settings.autoMic;
  const el = page(`<h1>You're connected</h1><p>Everyone in your call hears your voice and your sounds together. Your real mic comes back by itself when you close Kazoo.</p>
    <div class="big-status wait" id="heard">${i('wait')}<div><b>Waiting for Discord</b><small>Join a voice channel and it shows up here.</small></div></div>
    <p style="margin:26px 0 14px"><b>Sounds muffled or cut off?</b></p>
    <ol class="todo"><li><span>Under Voice & Video, set <b>Noise Suppression</b> (Krisp) to off while you use Kazoo. It keeps speech and removes the rest, so it damages your sounds. Turn <b>Automatic Gain Control</b> off too, it makes them far too loud, and <b>Echo Cancellation</b> if something still sounds off. Turn them back on when you talk without Kazoo.</span></li>
      <li><span>Keep <b>Input Device</b> on ${auto ? `<b>Default</b>, or pick <span class="device-name">${esc(name)}</span>.` : `<span class="device-name">${esc(name)}</span>.`}</span></li></ol>
    <div class="setup-foot"><button class="button primary" id="done">Start playing</button><span class="grow"><button class="button" id="hear">${i('headphones')}Hear what they hear</button></span></div>`);
  $('#done', el).onclick = close;
  $('#hear', el).onclick = hear;
  const check = async () => {
    await findListeners();
    const who = listenerName(), box = $('#heard', el), now = state.astray ?? who ?? '';
    if (!box || box.dataset.now === now) return;
    box.dataset.now = now;
    $('h1', el).textContent = state.astray ? 'Almost there' : "You're connected";
    box.className = `big-status ${who && !state.astray ? 'good' : 'wait'}`;
    box.innerHTML = state.astray === 'mic' ? `${i('mic')}<div><b>Discord is on another mic</b><small>In Discord under Voice & Video, set Input Device to ${esc(name)}.</small></div>`
      : state.astray === 'speaker' ? `${i('headphones')}<div><b>Discord plays into the cable</b><small>In Discord under Voice & Video, set Output Device to your headphones. Otherwise people hear themselves.</small></div>`
      : who ? `${i('check')}<div><b>${esc(who)} is listening</b><small>Go press something.</small></div>`
      : `${i('wait')}<div><b>Waiting for Discord</b><small>Join a voice channel and it shows up here.</small></div>`;
  };
  check();
  timer = setInterval(check, 1200);
}

/** Records the virtual mic for four seconds, with a sound in it, and plays it back. */
async function hear(e) {
  const button = e.currentTarget;
  button.disabled = true;
  if (!allPads().length) await quiet(run('starter.add', { board: board().id }));
  const recording = ask('cable.hear');
  button.textContent = 'Say something';
  setTimeout(() => { const pad = allPads()[0]; if (pad) press(pad.id); }, 1500);
  try { button.textContent = await recording ? 'This is what they hear' : 'Nothing came through'; }
  catch (error) { problem(error.message); }
  setTimeout(() => { button.disabled = false; button.innerHTML = `${i('headphones')}Hear what they hear`; }, 4200);
}

export function setupFrame(frame) {
  if (root.hidden) return;
  const bar = $('.meter i', root);
  if (bar) bar.style.transform = `scaleX(${Math.min(1, Math.sqrt(frame.mic)).toFixed(3)})`;
}
