import { WIDTH, HEIGHT, FOOT, clamp, constrain, jumpTo, advance } from './physics.js';

const home = document.getElementById('stage-home');
const measure = document.getElementById('home-measure');
const panel = home.querySelector('.home-panel-shell');

const toggle = document.getElementById('dayti-enabled');
const pet = document.createElement('div');
pet.id = 'dayti'; pet.hidden = true;
pet.innerHTML = '<button id="dayti-button" type="button" aria-label="deytty: перетащить и бросить, стрелки — передвинуть, пробел — прыгнуть"><span class="dayti-sprite" aria-hidden="true"></span></button><output id="dayti-speech" aria-live="polite" hidden></output>';
document.body.append(pet);
const button = pet.querySelector('button'), sprite = pet.querySelector('span'), speech = pet.querySelector('output');
button.title = 'перетащи и брось · стрелки — передвинуть · пробел — прыгнуть';
const motion = matchMedia('(prefers-reduced-motion: reduce)');
const STORAGE_KEY = 'deytt.dayti.enabled';
const body = { x: 0, y: 0, vx: 0, vy: 0, support: null };
let enabled = true, placed = false, raf = 0, lastFrame = 0, timer, speechTimer;
let wasReduced = null;
let drag = null, ignoreClickUntil = 0, tapTime = 0, taps = 0, pendingMeasure = false;
let surfaces = [], lastSurfaceCheck = 0, spinAngle = 0, tumbling = false, lastStatus = '', lastSpeech = '', spokeAt = -Infinity, remark = 0;
try { enabled = localStorage.getItem(STORAGE_KEY) !== 'false'; } catch { /* Storage is optional. */ }
toggle.checked = enabled;
const reduced = () => motion.matches || home.classList.contains('reduce-motion');
const idleRemarks = ['пока прогуляюсь по кнопкам', 'эту кнопку я только перешагну', 'косынка на месте. можно в путь', 'если мешаю — перетащи меня'];

function say(text, force = false) {
  const now = performance.now();
  if (!text || pet.hidden || (text === lastSpeech && now - spokeAt < 8000) || (!force && now - spokeAt < 6000)) return;
  clearTimeout(speechTimer);
  speech.textContent = text; speech.hidden = false;
  lastSpeech = text; spokeAt = now;
  speechTimer = setTimeout(() => { speech.hidden = true; }, 4500);
}
function collectSurfaces() {
  const activeStage = home.classList.contains('is-active') ? home : null;
  const items = activeStage
    ? [...activeStage.querySelectorAll('#home-action,#home-measure,#compact-action'), ...document.querySelectorAll('.nav-item,.desktop-header button')]
    : [...document.querySelectorAll('.nav-item,.desktop-header button')];
  const prevHidden = pet.style.pointerEvents;
  pet.style.pointerEvents = 'none';
  const prevVis = pet.style.visibility;
  pet.style.visibility = 'hidden';
  surfaces = items.filter(el => {
    if (el.closest('[hidden],[aria-hidden="true"],[inert],.stage-view:not(.is-active)')) return false;
    const cs = getComputedStyle(el);
    if (cs.display === 'none' || cs.visibility === 'hidden' || parseFloat(cs.opacity) < 0.1 || cs.pointerEvents === 'none') return false;
    const r = el.getBoundingClientRect();
    if (r.width < 36 || r.height < 20 || r.top < FOOT + 8 || r.bottom > innerHeight - 8 || r.left < 0 || r.right > innerWidth) return false;
    const cx = r.left + r.width / 2, cy = r.top + Math.min(r.height / 2, 16);
    const hit = document.elementFromPoint(cx, cy);
    return Boolean(hit && (el === hit || el.contains(hit)));
  }).map((el, index) => {
    const r = el.getBoundingClientRect();
    return { id: el.id || `nav-${index}`, el, left: r.left + 4, right: r.right - 4, top: r.top };
  });
  pet.style.pointerEvents = prevHidden;
  pet.style.visibility = prevVis;
  surfaces.push({ id: 'floor', el: null, left: 8, right: innerWidth - 8, top: innerHeight - (HEIGHT - FOOT) - 8 });
}
function render() {
  constrain(body, innerWidth, innerHeight);
  if (!drag && body.y + HEIGHT >= innerHeight - 10 && innerWidth >= 780 &&
      document.documentElement.matches('[data-material][data-layout="classic"]') &&
      !home.classList.contains('is-zoomed')) {
    body.x = Math.min(body.x, panel.getBoundingClientRect().left - WIDTH - 12);
  }
  pet.style.transform = `translate3d(${body.x}px,${body.y}px,0)`;
  pet.dataset.surface = body.support || '';
  if (Math.abs(body.vx) > 5) pet.dataset.facing = body.vx < 0 ? 'left' : 'right';
}
function stop() {
  cancelAnimationFrame(raf); raf = 0; lastFrame = 0;
  clearTimeout(timer);
  tumbling = false; spinAngle = 0;
  pet.dataset.state = 'idle'; pet.dataset.pose = 'idle'; delete pet.dataset.sleepFrame;
  pet.getAnimations({ subtree: true }).forEach(animation => animation.cancel());
  sprite.style.rotate = '';
  body.vx = body.vy = 0;
}
function schedule(delay = 8000 + Math.random() * 6000) {
  clearTimeout(timer);
  if (!pet.hidden && !reduced() && !drag) timer = setTimeout(roam, delay);
}
function impact(speed) {
  if (reduced()) return;
  const squash = clamp(speed / 2400, 0.08, 0.23);
  sprite.animate([{ scale: `1.08 ${1 - squash}`, translate: '0 3px' }, { scale: '.98 1.04' }, { scale: '1 1', translate: '0 0' }], { duration: 220, easing: 'ease-out' }).finished.catch(() => {});
}
function onLanding(landing) {
  raf = 0; lastFrame = 0; body.vx = 0; tumbling = false; spinAngle = 0;
  pet.dataset.state = 'idle'; pet.dataset.pose = 'idle'; sprite.style.rotate = '';
  render(); impact(landing.impact);
  if (landing.surface.id === 'floor') { schedule(); return; }
  if (Math.random() < 0.25) { sleepOn(landing.surface); return; }
  timer = setTimeout(() => walkOff(landing.surface), 1200);
}
function walkOff(surface) {
  if (pet.hidden || reduced() || drag) return;
  stop();
  body.vx = body.x + WIDTH / 2 < (surface.left + surface.right) / 2 ? -115 : 115;
  start();
}
function sleepOn(surface) {
  stop();
  speech.hidden = true;
  pet.dataset.state = 'sleeping'; pet.dataset.sleepFrame = '0';
  timer = setTimeout(() => {
    pet.dataset.sleepFrame = '1';
    timer = setTimeout(() => {
      pet.dataset.sleepFrame = '2';
      timer = setTimeout(() => walkOff(surface), 18000 + Math.random() * 12000);
    }, 450);
  }, 550);
}
function tick(now) {
  if (pet.hidden || reduced() || drag) { raf = 0; return; }
  const dt = lastFrame ? (now - lastFrame) / 1000 : 1 / 60;
  lastFrame = now;
  if (now - lastSurfaceCheck > 150) {
    lastSurfaceCheck = now;
    collectSurfaces();
    if (body.support && !surfaces.some(s => s.id === body.support)) body.support = null;
  }
  const wasSupport = body.support;
  const landing = advance(body, dt, surfaces, innerWidth, innerHeight);
  if (wasSupport && wasSupport !== 'floor' && !body.support && !tumbling) {
    const tumbleDir = body.vx >= 0 ? 1 : -1;
    tumbling = true;
    body.vy = -175;
    body.vx = tumbleDir * 140;
  }
  if (body.support) {
    tumbling = false;
    spinAngle = 0;
    pet.dataset.state = Math.abs(body.vx) > 5 ? 'walking' : 'idle';
    sprite.style.rotate = '';
  } else if (tumbling) {
    spinAngle += (body.vx >= 0 ? 1 : -1) * 720 * Math.min(dt, 1 / 30);
    pet.dataset.state = body.vy < 0 ? 'jumping' : 'falling';
    sprite.style.rotate = `${spinAngle}deg`;
  } else {
    pet.dataset.state = body.vy < 0 ? 'jumping' : 'falling';
    sprite.style.rotate = `${clamp(body.vx / 65, -12, 12)}deg`;
  }
  render();
  if (landing) { onLanding(landing); return; }
  raf = requestAnimationFrame(tick);
}
function start() {
  if (pet.hidden || reduced()) return;
  cancelAnimationFrame(raf); lastFrame = 0;
  raf = requestAnimationFrame(tick);
}
function hopTo(element) {
  if (pet.hidden || drag || reduced()) return;
  stop(); collectSurfaces();
  const r = element.getBoundingClientRect();
  const targetX = body.x + WIDTH / 2 > r.left + r.width / 2 ? r.left + 18 : r.right - WIDTH - 18;
  jumpTo(body, { x: clamp(targetX, 8, innerWidth - WIDTH - 8), y: Math.max(8, r.top - FOOT) });
  start();
}
function roam() {
  if (pet.hidden || reduced() || drag) return;
  collectSurfaces();
  const targets = surfaces.filter(s => s.id !== 'floor' && s.id !== body.support && s.el);
  if (!targets.length) { schedule(); return; }
  say(idleRemarks[remark++ % idleRemarks.length]);
  pet.dataset.pose = 'happy';
  timer = setTimeout(() => {
    if (pet.hidden || reduced() || drag) return;
    const pick = targets[remark % targets.length];
    if (pick?.el) hopTo(pick.el);
  }, 650);
}
function releasePointer() {
  const current = drag;
  drag = null;
  if (current && button.hasPointerCapture(current.id)) button.releasePointerCapture(current.id);
  return current;
}
button.addEventListener('pointerdown', event => {
  if (event.button !== 0 || drag) return;
  event.stopPropagation();
  stop();
  drag = { id: event.pointerId, ox: event.clientX - body.x, oy: event.clientY - body.y, sx: event.clientX, sy: event.clientY, x: event.clientX, y: event.clientY, time: event.timeStamp, vx: 0, vy: 0, moved: false };
  button.setPointerCapture(event.pointerId);
});
button.addEventListener('pointermove', event => {
  if (!drag || event.pointerId !== drag.id) return;
  event.stopPropagation();
  const dt = Math.max(1, event.timeStamp - drag.time) / 1000;
  drag.vx = clamp((event.clientX - drag.x) / dt, -1200, 1200) * .65 + drag.vx * .35;
  drag.vy = clamp((event.clientY - drag.y) / dt, -1200, 1200) * .65 + drag.vy * .35;
  drag.x = event.clientX; drag.y = event.clientY; drag.time = event.timeStamp;
  drag.moved ||= Math.hypot(event.clientX - drag.sx, event.clientY - drag.sy) > 4;
  if (!drag.moved) return;
  event.preventDefault(); body.support = null;
  body.x = event.clientX - drag.ox; body.y = event.clientY - drag.oy;
  pet.dataset.state = 'dragging'; pet.dataset.pose = 'happy';
  sprite.style.rotate = `${clamp(drag.vx / 100, -8, 8)}deg`;
  render();
});
function finishDrag(event, cancelled = false) {
  if (!drag || event.pointerId !== drag.id) return;
  event.stopPropagation();
  const current = releasePointer();
  if (!current.moved) { pet.dataset.state = 'idle'; schedule(); return; }
  ignoreClickUntil = performance.now() + 300;
  body.support = null; sprite.style.rotate = ''; pet.dataset.pose = 'idle';
  const fresh = !cancelled && event.timeStamp - current.time < 80;
  body.vx = fresh ? current.vx : 0; body.vy = fresh ? current.vy : 0;
  if (Math.hypot(body.vx, body.vy) > 600) say('аккуратно, я без парашюта');
  collectSurfaces();
  if (reduced()) { pet.dataset.state = 'idle'; render(); return; }
  pet.dataset.state = body.vy < 0 ? 'jumping' : 'falling'; start();
}
button.addEventListener('pointerup', event => finishDrag(event));
button.addEventListener('pointercancel', event => finishDrag(event, true));
button.addEventListener('lostpointercapture', event => finishDrag(event, true));
button.addEventListener('click', event => {
  event.stopPropagation();
  if (performance.now() < ignoreClickUntil) return;
  stop();
  const now = performance.now();
  taps = now - tapTime < 1500 ? taps + 1 : 1; tapTime = now;
  pet.dataset.pose = taps >= 4 ? 'annoyed' : 'happy';
  if (taps >= 4) { say('пожалуйста, помедленнее — я не кнопка', true); schedule(); return; }
  if (!reduced()) { collectSurfaces(); body.support = null; body.vx = (taps % 2 ? -1 : 1) * 75; body.vy = -350; start(); }
});
button.addEventListener('keydown', event => {
  const delta = { ArrowLeft: [-15, 0], ArrowRight: [15, 0], ArrowUp: [0, -15], ArrowDown: [0, 15] }[event.key];
  if (!delta) return;
  event.preventDefault(); event.stopPropagation(); stop(); body.support = null;
  body.x += delta[0]; body.y += delta[1]; render(); say('подвинулся'); schedule();
});
measure.addEventListener('click', () => {
  if (measure.disabled || pet.hidden) return;
  pendingMeasure = true; say('сейчас посмотрим на скорость и отклик', true);
  hopTo(measure);
});
function onPresentation(event) {
  const state = event.detail;
  if (pet.hidden || !state || typeof state !== 'object') return;
  const en = document.documentElement.lang === 'en';
  if (state.status) {
    const key = [state.status, state.statusTone, state.city].join('|');
    if (key !== lastStatus) {
      lastStatus = key;
      const location = state.city ? ` · ${state.city}` : '';
      const comment = state.statusTone === 'good'
        ? (en ? '. all clear' : '. можно выдохнуть')
        : state.statusTone === 'error' || state.statusTone === 'bad'
          ? (en ? '. let us check what happened' : '. давай проверим, что случилось')
          : (en ? '. standing by' : '. я пока подожду');
      say(`${String(state.status).toLowerCase()}${location}${comment}`, true);
    }
  }
  if (state.measuring === true || state.speed === '…' || state.latency === '…') { pendingMeasure = true; return; }
  if (!pendingMeasure) return;
  const number = value => Number.parseFloat(String(value ?? '').replace(',', '.'));
  const speed = number(state.speed), latency = number(state.latency);
  if (state.measuring === false || Number.isFinite(speed) || Number.isFinite(latency)) {
    pendingMeasure = false;
    const parts = [];
    if (Number.isFinite(speed) && speed >= 0) parts.push(`${speed.toLocaleString(en ? 'en-US' : 'ru-RU')} ${en ? 'Mbps' : 'мбит/с'}`);
    if (Number.isFinite(latency) && latency >= 0) parts.push(en ? `ping ${latency.toLocaleString('en-US')} ms` : `отклик ${latency.toLocaleString('ru-RU')} мс`);
    say(parts.length
      ? (en ? `check complete: ${parts.join(' · ')}` : `замер готов: ${parts.join(' · ')}`)
      : (en ? 'check did not complete. try again?' : 'замер не получился. попробуем ещё?'), true);
  }
}
window.addEventListener('deytt:home-presentation', onPresentation);
function sync() {
  const hidden = !enabled || document.hidden || home.inert;
  const nextReduced = reduced();
  const changed = nextReduced !== wasReduced;
  wasReduced = nextReduced;
  if (hidden !== pet.hidden || changed) {
    releasePointer(); stop(); pet.hidden = hidden;
    if (hidden) { pendingMeasure = false; clearTimeout(speechTimer); speech.hidden = true; return; }
    if (!placed) {
      const r = measure.getBoundingClientRect(); body.x = r.right - WIDTH - 12; body.y = innerHeight - HEIGHT - 8; placed = true;
    }
    collectSurfaces(); render(); schedule(4000 + Math.random() * 3000);
  }
}
toggle.addEventListener('change', () => {
  enabled = toggle.checked;
  try { localStorage.setItem(STORAGE_KEY, String(enabled)); } catch { /* Storage is optional. */ }
  sync();
});
const surfaceObserver = new ResizeObserver(() => {
  collectSurfaces();
  render();
});
surfaceObserver.observe(panel);
surfaceObserver.observe(home.querySelector('#home-error'));
new MutationObserver(sync).observe(home, { attributes: true, attributeFilter: ['class', 'inert'] });
document.addEventListener('visibilitychange', sync);
motion.addEventListener('change', sync);
window.addEventListener('resize', () => { releasePointer(); stop(); body.support = null; collectSurfaces(); render(); if (!pet.hidden && !reduced()) start(); });
sync();
if (window.deyttHomePresentation) onPresentation({ detail: window.deyttHomePresentation });
