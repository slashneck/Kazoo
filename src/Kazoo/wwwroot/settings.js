// The settings tab.

import { $, $$, ask, esc, html, i, logo } from './core.js';
import { quiet, run, showView, state } from './app.js';
import { fill, hotkeyField } from './editor.js';
import { openSetup } from './setup.js';

const view = $('#settingsView');
const set = values => quiet(run('settings.set', values));
let lists = null, wantsMic = false;

const hotkeys = [
  ['stopHotkey', 'Stop all sounds', 'Also works while hotkeys are off.'],
  ['searchHotkey', 'Quick search', 'Opens a small box over your game. Type a few letters, press Enter.'],
  ['catchHotkey', 'Catch', 'Turns what you just heard into a sound.'],
  ['randomHotkey', 'Random sound', 'Plays any of your sounds. Good luck.'],
  ['pauseHotkey', 'Hotkeys on and off', 'For when you need the keys for something else.'],
];

const row = (title, note, control) => `<div class="set"><span class="grow"><b>${title}</b>${note ? `<small>${note}</small>` : ''}</span>${control}</div>`;
const toggle = (key, title, note) => `<label class="set toggle-row"><span class="grow"><b>${title}</b>${note ? `<small>${note}</small>` : ''}</span><input type="checkbox" class="switch" data-set="${key}"></label>`;
const range = (key, min, max, step) => `<input type="range" data-set="${key}" min="${min}" max="${max}" step="${step}" aria-label="${key}">`;

export async function showSettings(section) {
  showView('settings');
  render();
  view.scrollTop = 0;
  if (section) $(`#set-${section}`, view)?.scrollIntoView({ behavior: 'smooth' });
  lists = await ask('devices').catch(() => null);
  refreshSettings();
}

function render() {
  view.innerHTML = `<div class="settings"><h1>Settings</h1>
    <section><h2>General</h2>
      <div class="version">${logo}<span class="grow"><b>Kazoo ${esc(state.version)}</b><small id="updateText"></small><div class="progress" hidden><i></i></div></span><button class="button small" id="updateButton"></button></div>
      ${toggle('checkForUpdates', 'Update automatically', 'New versions download quietly and install when you are away from the PC and not in a call.')}
      ${toggle('startWithWindows', 'Start with Windows', 'Kazoo starts in the tray, so your hotkeys are ready right away.')}
      ${toggle('closeToTray', 'Close to tray', 'Keeps Kazoo and your hotkeys running when you close the window. When this is off, closing the window quits Kazoo.')}
    </section>
    <section><h2>Look</h2>
      ${row('Theme', '', `<select data-set="theme"><option value="dark">Dark</option><option value="light">Light</option><option value="system">Same as Windows</option></select>`)}
      ${row('Pad size', '', range('padSize', 130, 260, 2))}
      ${toggle('animations', 'Animations', '')}
    </section>
    <section><h2>Sound</h2>
      ${row('Headphones', 'Where you hear your sounds.', '<select data-devices="headphonesId"></select>')}
      ${row('Microphone', 'Your real one. Kazoo mixes it with your sounds.', '<select data-devices="micId"></select>')}
      ${row('Mic volume', '', range('micVolume', 0, 2, 0.01))}
      <div class="meter" style="margin-bottom:18px"><i></i></div>
    </section>
    <section><h2>Discord</h2>
      ${row('Virtual mic', '<span id="cableText"></span>', '<button class="button small" id="connect"></button>')}
      <p class="note warn" style="margin:2px 0 18px">Noise Suppression (Krisp) in Discord makes sounds muffled or cuts them off, and Automatic Gain Control makes them far too loud. Turn both off under Voice & Video while you use Kazoo, and back on when you talk without it.</p>
      ${toggle('autoMic', 'Discord finds it by itself', 'Makes the virtual mic the Windows default while Kazoo runs, so any app on the default input hears your voice and your sounds. If another program changes it, Kazoo takes it back. Your real mic comes back when Kazoo closes.')}
      ${toggle('sendMic', 'Send my mic along', 'Leave this on. Otherwise people in the call only hear your sounds, not you.')}
      ${toggle('duckWhileTalking', 'Sounds step back when I talk', 'Turns them down while you speak, so people still understand you.')}
      ${row('Push to talk key', 'Using push to talk in Discord? Set the same key here and Kazoo holds it while a sound plays.', '<div data-hotkey="pushToTalk"></div>')}
    </section>
    <section><h2>Reaction sounds</h2>
      ${row('When I join a call', 'Everyone hears it. The mic test in Discord counts as a call too.', '<select data-set="joinSound" data-sounds></select>')}
      ${row('When I leave a call', 'Only you hear it, because you are out already.', '<select data-set="leaveSound" data-sounds></select>')}
    </section>
    <section><h2>Hotkeys</h2>
      ${hotkeys.map(([key, title, note]) => row(title, note, `<div data-hotkey="${key}"></div>`)).join('')}
      <label class="set toggle-row"><span class="grow"><b>Hotkeys are on</b><small>Switches the keys of all your sounds off and on.</small></span><input type="checkbox" class="switch" id="hotkeysOn"></label>
    </section>
    <section id="set-catch"><h2>Catch</h2>
      ${toggle('catchEnabled', 'Remember what just played', 'Somebody said something legendary? Press Catch and the last seconds become a sound. It stays in memory on this PC and is overwritten all the time until you press it. Ask people before you share clips of them.')}
      <p class="note warn" id="catchProblem" hidden></p>
      ${row('How far back', '', `<select data-set="catchSeconds" data-number><option value="10">10 seconds</option><option value="20">20 seconds</option><option value="30">30 seconds</option><option value="60">60 seconds</option></select>`)}
      ${row('Listen to', 'Your own sounds are never part of it.', `<select data-set="catchSource"><option value="all">Everything on this PC</option><option value="discord">Only Discord</option></select>`)}
    </section>
    <section><h2>About</h2>
      <p class="note" style="max-width:56ch">Everything stays on this PC. No account and no tracking. Kazoo goes online to ask GitHub for a new version, which you can switch off above, to get the virtual mic from VB-Audio when you set it up, and to find sounds when you search in Discover.</p>
      <p class="note"><button class="link" data-open="github">Source code</button> &nbsp; <button class="link" data-open="releases">What's new</button> &nbsp; <button class="link" data-open="license">License (GPL 3.0)</button> &nbsp; <button class="link" data-open="data">Open my sounds folder</button></p>
    </section></div>`;

  for (const el of $$('[data-set]', view)) {
    const key = el.dataset.set;
    if (el.type === 'checkbox') el.onchange = () => set({ [key]: el.checked });
    else if (el.type === 'range') { let t; el.oninput = () => { fill(el); clearTimeout(t); t = setTimeout(() => set({ [key]: +el.value }), 60); }; }
    else el.onchange = () => set({ [key]: 'number' in el.dataset ? +el.value : el.value });
  }
  for (const el of $$('[data-devices]', view)) el.onchange = () => set({ [el.dataset.devices]: el.value });
  for (const el of $$('[data-open]', view)) el.onclick = () => ask('open', { link: el.dataset.open });
  for (const el of $$('[data-hotkey]', view)) hotkeyField(el, state.settings[el.dataset.hotkey], 'setting', el.dataset.hotkey);
  $('#hotkeysOn', view).onchange = e => ask('pause', { on: !e.target.checked });
  $('#connect', view).onclick = openSetup;
  $('#updateButton', view).onclick = () => {
    const { state: s, canInstall } = state.update;
    if (s === 'ready') ask('update.install');
    else if (s === 'available' && !canInstall) ask('open', { link: 'releases' });
    else quiet(run('update.check'));
  };
  refreshSettings();
}

export function options(select, list, chosen, label) {
  const standard = list.find(d => d.default && !d.virtual);
  select.innerHTML = `<option value="">${standard ? `${label} (${esc(standard.name)})` : label}</option>` + list.filter(d => !d.virtual || d.id === chosen).map(d => `<option value="${esc(d.id)}">${esc(d.name)}</option>`).join('');
  select.value = list.some(d => d.id === chosen) ? chosen : '';
}

/** Every sound by board, plus a random one from each board. */
function sounds(select) {
  select.innerHTML = '<option value="">Nothing</option>' + state.library.boards.filter(b => b.pads.length).map(b => `<optgroup label="${esc(b.name)}">
    <option value="board:${esc(b.id)}">Any sound from ${esc(b.name)}</option>${b.pads.map(p => `<option value="${esc(p.id)}">${esc(p.name)}</option>`).join('')}</optgroup>`).join('');
}

export function refreshSettings() {
  const open = state.view === 'settings' && !!view.firstChild;
  if (open !== wantsMic) {
    wantsMic = open;
    ask('mic.want', { on: open }).catch(() => {}); // the level meter needs it
  }
  if (!open) return;
  const s = state.settings;
  for (const el of $$('[data-sounds]', view)) if (el !== document.activeElement) sounds(el);
  for (const el of $$('[data-set]', view)) {
    if (el === document.activeElement && el.type === 'range') continue;
    if (el.type === 'checkbox') el.checked = s[el.dataset.set];
    else el.value = s[el.dataset.set];
    if (el.type === 'range') fill(el);
  }
  if (lists) {
    options($('[data-devices=headphonesId]', view), lists.outputs, s.headphonesId, 'Windows default');
    options($('[data-devices=micId]', view), lists.inputs, s.micId, 'Windows default');
  }
  const { cable, cableRunning, catchProblem } = state.devices;
  $('#cableText', view).textContent = cableRunning ? s.autoMic ? 'Running. Keep the input device in Discord on Default.' : `Running. Pick "${cable.micName}" as the input device in Discord.` : 'Not set up yet, so only you hear your sounds.';
  $('#connect', view).textContent = cableRunning ? 'Check the connection' : 'Connect Discord';
  $('#hotkeysOn', view).checked = !state.paused;
  $('#catchProblem', view).hidden = !s.catchEnabled || !catchProblem && state.catchSupported;
  $('#catchProblem', view).textContent = state.catchSupported ? catchProblem ?? '' : 'Catch needs Windows 11.';
  if (!state.catchSupported) $('[data-set=catchEnabled]', view).disabled = true;

  const u = state.update, text = $('#updateText', view), button = $('#updateButton', view), bar = $('.progress', view);
  const [line, action] = {
    idle: ['', 'Check for updates'],
    checking: ['Looking for a new version', 'Checking'],
    latest: ['This is the newest version.', 'Check again'],
    available: [`Version ${u.available} is out.`, u.canInstall ? 'Download' : 'Open GitHub'],
    downloading: [`Downloading ${u.available}, ${Math.round((u.progress ?? 0) * 100)} %`, 'Downloading'],
    ready: [`Version ${u.available} is ready.`, 'Restart to update'],
    error: [`${u.error}. Nothing was changed.`, 'Try again'],
  }[u.state] ?? ['', 'Check for updates'];
  text.textContent = line;
  button.textContent = action;
  button.disabled = u.state === 'checking' || u.state === 'downloading';
  button.classList.toggle('primary', u.state === 'ready');
  bar.hidden = u.state !== 'downloading';
  bar.firstElementChild.style.width = `${(u.progress ?? 0) * 100}%`;
}

export function settingsFrame(frame) {
  if (wantsMic) $('.settings .meter i', view).style.transform = `scaleX(${Math.min(1, Math.sqrt(frame.mic * state.settings.micVolume)).toFixed(3)})`;
}
