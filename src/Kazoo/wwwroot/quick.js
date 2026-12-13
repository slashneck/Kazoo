import { $, applyLook, ask, esc, html, icon, on } from './core.js';

let pads = [], hits = [], at = 0;
const query = $('#query'), list = $('#list');
$('.i').innerHTML = icon('search');

/** Letters in order are enough: "stb" finds "Sad trombone". Earlier and closer together ranks higher. */
function score(name, text) {
  name = name.toLowerCase();
  const direct = name.indexOf(text);
  if (direct >= 0) return 1000 - direct * 2 - (direct && name[direct - 1] !== ' ' ? 100 : 0);
  let from = 0, points = 500;
  for (const c of text.replace(/\s/g, '')) {
    const next = name.indexOf(c, from);
    if (next < 0) return -1;
    points -= next && name[next - 1] === ' ' ? 1 : (next - from) * 6;
    from = next + 1;
  }
  return points;
}

function render() {
  const text = query.value.trim().toLowerCase();
  hits = pads.map(p => ({ p, s: text ? score(p.name, text) : 0 })).filter(h => h.s >= 0).sort((a, b) => b.s - a.s || b.p.plays - a.p.plays).slice(0, 7).map(h => h.p);
  at = Math.min(at, Math.max(0, hits.length - 1));
  list.replaceChildren(...hits.map((p, n) => {
    const el = html(`<button class="hit${n === at ? ' on' : ''}" role="option" aria-selected="${n === at}" tabindex="-1" style="--c:var(--${p.color})">${p.emoji ? `<span class="emoji">${esc(p.emoji)}</span>` : '<span class="dot"></span>'}<b>${esc(p.name)}</b><small>${esc(p.board)}</small>${p.hotkey ? `<kbd>${esc(p.hotkey.label)}</kbd>` : ''}</button>`);
    el.onclick = e => play(p, e.shiftKey);
    return el;
  }));
  if (!hits.length) list.append(html(`<p class="none">${pads.length ? 'Nothing sounds like that.' : 'Add some sounds to Kazoo first.'}</p>`));
}

function play(pad, stay) {
  if (!pad) return;
  ask('pad.press', { id: pad.id }).catch(() => {});
  pad.plays++;
  if (stay) query.select();
  else ask('quick.close');
}

const take = library => { pads = library.boards.flatMap(b => b.pads.map(p => ({ ...p, board: b.name }))); render(); };

query.oninput = () => { at = 0; render(); };
addEventListener('keydown', e => {
  if (e.key === 'Escape') ask('quick.close');
  else if (e.key === 'Enter') play(hits[at], e.shiftKey);
  else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); at = (at + (e.key === 'ArrowDown' ? 1 : -1) + hits.length) % Math.max(1, hits.length); render(); }
  else if (e.ctrlKey && e.key >= '1' && e.key <= '7') { e.preventDefault(); play(hits[e.key - 1], e.shiftKey); }
});
on('open', () => { query.value = ''; at = 0; render(); query.focus(); });
on('library', take);
on('settings', applyLook);

const init = await ask('app.init');
applyLook(init.settings);
take(init.library);
query.focus();
