// Discover: free sounds and songs from the web. Listen to one, add it to the board.

import { $, $$, ask, esc, html, i, on } from './core.js';
import { board, quiet, run, showPad, showView, state } from './app.js';
import { problem, toast } from './overlays.js';

const view = $('#discoverView');
const ideas = {
  sounds: [['📢', 'Airhorn'], ['👏', 'Applause'], ['😂', 'Laugh'], ['💨', 'Fart'], ['🥁', 'Drum roll'], ['💥', 'Explosion'], ['😱', 'Scream'], ['🚨', 'Siren'], ['🐱', 'Meow'], ['🐸', 'Frog'], ['👾', '8 bit'], ['🔔', 'Bell'], ['🚪', 'Door'], ['⚡', 'Whoosh'], ['🤖', 'Robot']],
  songs: [['🎷', 'Jazz'], ['🎸', 'Rock'], ['🎹', 'Piano'], ['🎧', 'Electronic'], ['🎻', 'Classical'], ['💃', 'Funk'], ['🎤', 'Hip hop'], ['🌴', 'Reggae'], ['🌙', 'Ambient'], ['🤘', 'Metal']],
};
const colors = ['tangerine', 'lemon', 'mint', 'sky', 'grape', 'rose', 'bone'];
let kind = 'sounds', query = '', page = 1, results = [], more = false, turn = 0, typing;

export function showDiscover() {
  showView('discover');
  if (!view.firstChild) build();
  $('#findText', view).focus({ preventScroll: true });
}

function build() {
  view.append(html(`<header class="bar"><h1>Discover</h1>
    <div class="tabs" role="group" aria-label="What to look for"><button data-kind="sounds">Sounds</button><button data-kind="songs">Songs</button></div>
    <label class="search wide">${i('search')}<input id="findText" spellcheck="false" maxlength="100"></label></header>`),
  html('<div class="find-scroll"><div id="found"></div></div>'));
  for (const b of $$('.tabs button', view)) b.onclick = () => switchTo(b.dataset.kind);
  const text = $('#findText', view);
  text.oninput = () => { clearTimeout(typing); typing = setTimeout(() => look(text.value), 600); };
  text.onkeydown = e => {
    if (e.key === 'Enter') look(text.value);
    if (e.key === 'Escape') look('');
  };
  look('');
}

function switchTo(next) {
  if (kind === next) return;
  kind = next;
  look(query);
}

async function look(text) {
  clearTimeout(typing);
  stop();
  const mine = ++turn;
  query = text.trim();
  page = 1;
  results = [];
  more = false;
  const input = $('#findText', view);
  if (input.value.trim() !== query) input.value = query;
  input.placeholder = kind === 'songs' ? 'Search free songs' : 'Search free sounds';
  for (const b of $$('.tabs button', view)) b.classList.toggle('on', b.dataset.kind === kind);
  if (!query) { renderIdeas(); return; }
  $('#found', view).replaceChildren(html(`<div class="found-list">${'<div class="found waiting"><i></i><span></span></div>'.repeat(7)}</div>`));
  try {
    const answer = await search(1);
    if (mine !== turn) return;
    results = answer.sounds;
    more = answer.more;
    render();
  } catch (error) {
    if (mine !== turn) return;
    message("That didn't work", error.message, 'Try again', () => look(query));
  }
}

const search = n => ask('discover.search', { text: query, songs: kind === 'songs', page: n });

async function lookFurther(button) {
  const mine = turn;
  button.disabled = true;
  try {
    const answer = await search(page + 1);
    if (mine !== turn) return;
    page++;
    const from = results.length;
    results.push(...answer.sounds.filter(s => !results.some(r => r.id === s.id)));
    more = answer.more;
    addRows(from);
  } catch (error) { problem(error.message); }
  button.disabled = false;
}

function message(title, text, label, act, memes = false) {
  const el = html(`<div class="found-none"><h2>${title}</h2><p>${esc(text)}</p><div class="row center"><button class="button${memes ? ' primary' : ''}">${label}</button></div></div>`);
  $('button', el).onclick = act;
  if (memes) {
    const other = kind === 'songs' ? 'sounds' : 'songs', second = html(`<button class="button">Search ${other} instead</button>`);
    second.onclick = () => switchTo(other);
    $('.row', el).append(second);
  }
  $('#found', view).replaceChildren(el);
}

const searchMemes = () => ask('open', { link: 'memes', text: query });

function renderIdeas() {
  show(html(`<div><p class="find-intro">${kind === 'songs' ? 'Songs by independent artists, free to play anywhere.' : 'Thousands of free sounds. Only you hear them until you add one to your board.'}</p>
    <div class="ideas">${ideas[kind].map(([emoji, name], n) => `<button class="idea" style="--c:var(--${colors[n % colors.length]});--n:${n}" data-find="${name}"><span>${emoji}</span><b>${name}</b></button>`).join('')}</div></div>`));
  for (const b of $$('.idea', view)) b.onclick = () => look(b.dataset.find);
}

function show(el) {
  const note = html(`<p class="note find-note">Found with <button class="link">Openverse</button>, from ${kind === 'songs' ? 'Jamendo' : 'Freesound'}. All of it has an open license, and Kazoo remembers who made it.</p>`);
  $('button', note).onclick = () => ask('open', { link: 'openverse' });
  if (kind === 'sounds') {
    const memes = html('<p class="note">Looking for a meme? <button class="link">Search MyInstants</button> in your browser and drop the download on Kazoo.</p>');
    $('button', memes).onclick = searchMemes;
    el.append(memes);
  }
  el.append(note);
  $('#found', view).replaceChildren(el);
  $('.find-scroll', view).scrollTop = 0;
}

const time = s => s >= 60 ? `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, '0')}` : `${s < 10 ? s.toFixed(1) : Math.round(s)} s`;

function row(sound, n) {
  const { title, credit } = sound;
  const el = html(`<div class="found" data-id="${sound.id}" style="--c:var(--${colors[n % colors.length]});--n:${n % 20}"><button class="found-play" aria-label="Listen to ${esc(title)}">${i('play')}${i('stop')}${i('wait')}</button>
    <div class="grow"><b>${esc(title)}</b><small>by ${esc(credit.by)}, ${credit.page ? `<button class="link" data-tip="Open its page">${esc(credit.license)}</button>` : esc(credit.license)}</small></div>
    <span class="found-time">${time(sound.seconds)}</span><button class="button small found-add"></button><div class="found-bar"></div></div>`);
  $('.found-play', el).onclick = () => listen(sound);
  if (credit.page) $('.link', el).onclick = () => ask('open', { link: 'credit', page: credit.page });
  const add = $('.found-add', el);
  const label = () => {
    add.innerHTML = sound.added ? `${i('check')}Added` : `${i('plus')}Add`;
    add.classList.toggle('done', sound.added);
  };
  label();
  add.onclick = async () => {
    const target = board();
    add.disabled = true;
    add.innerHTML = `${i('wait')}<span>Adding</span>`;
    const id = await quiet(run('discover.add', { id: sound.id, board: target.id }));
    add.disabled = false;
    if (id) {
      sound.added = true;
      toast(`${title} is on ${target.name}`, { text: 'Show', run: () => showPad(id) });
    }
    label();
  };
  return el;
}

function render() {
  if (!results.length) {
    message('Nothing found', `There is no free ${kind === 'songs' ? 'song' : 'sound'} for "${query}". Memes usually belong to somebody, but MyInstants in your browser may have it. Drop the download on Kazoo and it's a pad.`,
      'Look on MyInstants', searchMemes, true);
    return;
  }
  show(html('<div><div class="found-list"></div><div class="found-more"></div></div>'));
  addRows(0);
}

function addRows(from) {
  $('.found-list', view).append(...results.slice(from).map((s, n) => row(s, from + n)));
  const foot = $('.found-more', view);
  foot.replaceChildren();
  if (!more) return;
  const button = html('<button class="button">Show more</button>');
  button.onclick = () => lookFurther(button);
  foot.append(button);
}

// ---------- listening ----------

let wanted = '';

async function listen({ id }) {
  const again = wanted === id || state.playing.has('find:' + id);
  stop();
  if (again) return;
  wanted = id;
  paint();
  try { await ask('discover.play', { id }); }
  catch (error) { if (wanted === id) problem(error.message); }
  if (wanted === id) wanted = '';
  setTimeout(paint, 80); // the next frame knows about it
}

export function stop() {
  wanted = '';
  ask('discover.play', { id: '' }); // also forgets a download that is still on its way
  for (const id of state.playing.keys()) if (id.startsWith('find:')) ask('pad.stop', { id });
}

function paint() {
  for (const el of $$('.found[data-id]', view)) {
    const voice = state.playing.get('find:' + el.dataset.id);
    el.classList.toggle('on', !!voice);
    el.classList.toggle('loading', wanted === el.dataset.id && !voice);
    if (voice) el.style.setProperty('--p', Math.min(1, voice.progress).toFixed(4));
  }
}

// Freesound is slow, so there is always something to see while a sound arrives
on('arriving', ({ id, p }) => {
  const el = $(`.found[data-id="${id}"]`, view), text = el && $('.found-add:disabled span:last-child', el);
  el?.style.setProperty('--b', p.toFixed(3));
  if (text) text.textContent = p < 1 ? `${Math.round(p * 100)}%` : 'Adding';
});
on('frame', () => { if (state.view === 'discover') paint(); });
