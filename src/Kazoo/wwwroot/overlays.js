// Menus, toasts and tooltips.

import { $, $$, esc, html, i } from './core.js';

let open = null;

export function closeMenus() {
  if (!open) return false;
  open.el.remove();
  removeEventListener('pointerdown', open.away, true);
  open.focus?.focus?.();
  open = null;
  return true;
}

/** Shows any element as a menu next to a point. */
export function popup(el, x, y) {
  closeMenus();
  const focus = document.activeElement;
  $('#menus').append(el);
  const box = el.getBoundingClientRect();
  el.style.left = `${Math.max(8, Math.min(x, innerWidth - box.width - 8))}px`;
  el.style.top = `${y + box.height > innerHeight - 8 ? Math.max(8, Math.min(y, innerHeight) - box.height - 8) : y}px`;
  const away = e => { if (!el.contains(e.target)) { e.target.closest?.('button, .pad') || e.preventDefault(); closeMenus(); } };
  addEventListener('pointerdown', away, true);
  open = { el, away, focus };
}

export function menu(x, y, items) {
  const el = html('<div class="menu" role="menu"></div>');
  for (const item of items) {
    if (!item) continue;
    if (item === '-') { el.append(html('<hr>')); continue; }
    if (item.label) { el.append(html(`<div class="menu-label">${esc(item.label)}</div>`)); continue; }
    const button = html(`<button class="item${item.danger ? ' danger' : ''}" role="menuitem">${i(item.icon)}<span>${esc(item.text)}</span></button>`);
    button.onclick = () => { closeMenus(); item.run(); };
    el.append(button);
  }
  popup(el, x, y);
  el.onkeydown = e => {
    const all = $$('.item', el), at = all.indexOf(document.activeElement);
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); all[(at + (e.key === 'ArrowDown' ? 1 : -1) + all.length) % all.length].focus(); }
  };
  $('.item', el)?.focus({ focusVisible: false });
}

export function toast(text, action, { stay = false, bad = false, second } = {}) {
  const el = html(`<div class="toast${bad ? ' bad' : ''}"><span>${esc(text)}</span></div>`);
  el.close = () => {
    el.classList.add('out');
    setTimeout(() => el.remove(), 260);
  };
  for (const a of [action, second]) {
    if (!a) continue;
    const button = html(`<button>${esc(a.text)}</button>`);
    button.onclick = () => { el.close(); a.run(); };
    el.append(button);
  }
  const others = $$('#toasts .toast:not(.out)');
  if (others.length > 2) others[0].close();
  $('#toasts').append(el);
  if (!stay) setTimeout(el.close, action ? 7000 : 3800);
  return el;
}

let lastProblem = 0, lastText = '';
export function problem(text) {
  if (text === lastText && Date.now() - lastProblem < 3000) return; // a hotkey pressed five times needs one message
  lastProblem = Date.now();
  lastText = text;
  toast(text, null, { bad: true });
}

export function initOverlays() {
  const tip = $('#tip');
  let timer;
  const hide = () => { clearTimeout(timer); tip.hidden = true; };
  addEventListener('pointerover', e => {
    hide();
    const el = e.target.closest?.('[data-tip]');
    if (!el) return;
    timer = setTimeout(() => {
      if (!el.isConnected) return;
      tip.textContent = el.dataset.tip;
      tip.hidden = false;
      const a = el.getBoundingClientRect(), b = tip.getBoundingClientRect();
      tip.style.left = `${Math.max(8, Math.min(a.x + a.width / 2 - b.width / 2, innerWidth - b.width - 8))}px`;
      tip.style.top = `${a.y - b.height - 8 < 4 ? a.bottom + 8 : a.y - b.height - 8}px`;
    }, 450);
  });
  addEventListener('pointerdown', hide, true);
  addEventListener('keydown', hide, true);
}
