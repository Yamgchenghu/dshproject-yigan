(() => {
'use strict';
const $ = (s) => document.querySelector(s);
const W = 1000, H = 550;
const SHEET = { x: 80, y: 60, w: 840, h: 440 };
const HOUSE = { x: 500, y: 410 };
const START = { x: 500, y: 95 };
const R = 12, HOG = 185, RING = 72;
const RED = '#d9534f', BLUE = '#4f8fd9';
const canvas = $('#cSheet'), ctx = canvas.getContext('2d');
let C = null, raf = 0, last = 0, power = 0.55, angle = Math.PI / 2, spin = 1;
let sweeping = false, replaying = false;
const S = (() => { try { return JSON.parse(localStorage.getItem('yigan.settings.v1') || '{}'); } catch (e) { return {}; } })();

function clamp(v, a, b) { return Math.max(a, Math.min(b, v)); }
function clone(v) { return JSON.parse(JSON.stringify(v)); }
function sleep(ms) { return new Promise((r) => setTimeout(r, ms)); }

function newGame(mode) {
  const m = mode || ($('#cMode') ? $('#cMode').value : 'ai');
  C = {
    mode: m, end: 1, maxEnds: 4, score: [0, 0], stones: [], current: 0,
    throws: [0, 0], hammer: 1, phase: 'aim', angle: Math.PI / 2, power: 0.55, spin: 1,
    history: [], winner: null, sweep: false, lastResult: '',
  };
  startEnd();
  $('#cSettingsModal').classList.remove('show');
  $('#cReplayModal').classList.remove('show');
  if (m === 'ai' || m === 'llm') aiTurn();
}

function startEnd() {
  C.stones = [];
  C.throws = [0, 0];
  C.current = 1 - C.hammer;
  C.phase = 'aim';
  C.history = C.history || [];
  updateHud();
}
function teamName(t) { return t === 0 ? '红队' : '蓝队'; }
function humanTurn() { return C && !C.winner && !replaying && (C.mode === 'pvp' || C.current === 0); }

function updateHud() {
  $('#cRedScore').textContent = C.score[0];
  $('#cBlueScore').textContent = C.score[1];
  $('#cEnd').textContent = `第 ${C.end} / ${C.maxEnds} 局`;
  const who = C.mode === 'pvp' ? teamName(C.current) : (C.current === 0 ? '你' : 'AI');
  const left = 4 - C.throws[C.current];
  $('#cStatus').textContent = C.winner ? `${C.winner === 0 ? '红队' : '蓝队'}获胜` : `${who}投壶 · 本局还剩 ${left} 壶`;
  $('#cThrow').disabled = !!C.winner || !humanTurn() || C.phase !== 'aim';
  $('#cPowerStone').style.bottom = (power * 100) + '%';
  $('#cPowerFill').style.height = (power * 100) + '%';
  $('#cSpinL').classList.toggle('active', spin < 0);
  $('#cSpinR').classList.toggle('active', spin > 0);
}

function draw() {
  ctx.clearRect(0, 0, W, H);
  ctx.fillStyle = '#0b0e0b'; ctx.fillRect(0, 0, W, H);
  const g = ctx.createLinearGradient(0, SHEET.y, 0, SHEET.y + SHEET.h);
  g.addColorStop(0, '#d9edf5'); g.addColorStop(.5, '#c8e2ee'); g.addColorStop(1, '#b7d5e4');
  ctx.fillStyle = g; ctx.fillRect(SHEET.x, SHEET.y, SHEET.w, SHEET.h);
  ctx.strokeStyle = 'rgba(30,70,90,.55)'; ctx.lineWidth = 2;
  ctx.strokeRect(SHEET.x, SHEET.y, SHEET.w, SHEET.h);
  // hog line + center line
  ctx.strokeStyle = 'rgba(30,70,90,.4)'; ctx.lineWidth = 2;
  ctx.beginPath(); ctx.moveTo(SHEET.x, HOG); ctx.lineTo(SHEET.x + SHEET.w, HOG); ctx.stroke();
  ctx.setLineDash([5, 7]); ctx.strokeStyle = 'rgba(30,70,90,.25)';
  ctx.beginPath(); ctx.moveTo(HOUSE.x, SHEET.y); ctx.lineTo(HOUSE.x, SHEET.y + SHEET.h); ctx.stroke(); ctx.setLineDash([]);
  // house
  const rings = [72, 54, 36, 18];
  rings.forEach((r, i) => {
    ctx.beginPath(); ctx.arc(HOUSE.x, HOUSE.y, r, 0, Math.PI * 2);
    ctx.fillStyle = i % 2 ? '#f2f7fa' : '#e04a4a'; ctx.fill();
    ctx.strokeStyle = 'rgba(30,70,90,.3)'; ctx.lineWidth = 1; ctx.stroke();
  });
  ctx.beginPath(); ctx.arc(HOUSE.x, HOUSE.y, 4, 0, Math.PI * 2); ctx.fillStyle = '#fff'; ctx.fill();
  // stones
  for (const s of C.stones) drawStone(s);
  // aim
  if (C.phase === 'aim' && humanTurn()) {
    ctx.save(); ctx.setLineDash([8, 8]); ctx.strokeStyle = 'rgba(227,193,115,.9)'; ctx.lineWidth = 2;
    ctx.beginPath(); ctx.moveTo(START.x, START.y); ctx.lineTo(START.x + Math.cos(angle) * 260, START.y + Math.sin(angle) * 260); ctx.stroke(); ctx.restore();
  }
}

function drawStone(s) {
  ctx.save();
  ctx.beginPath(); ctx.arc(s.x, s.y, R + 2, 0, Math.PI * 2); ctx.fillStyle = 'rgba(0,0,0,.2)'; ctx.fill();
  ctx.beginPath(); ctx.arc(s.x, s.y, R, 0, Math.PI * 2);
  const g = ctx.createRadialGradient(s.x - 4, s.y - 5, 2, s.x, s.y, R);
  g.addColorStop(0, '#f4f0e6'); g.addColorStop(.55, s.team === 0 ? '#d46a66' : '#6f9fd6'); g.addColorStop(1, s.team === 0 ? '#8e2d2d' : '#2b4f80');
  ctx.fillStyle = g; ctx.fill();
  ctx.beginPath(); ctx.arc(s.x, s.y, 5, 0, Math.PI * 2); ctx.fillStyle = s.team === 0 ? '#b52d2d' : '#2d5f9e'; ctx.fill();
  ctx.beginPath(); ctx.arc(s.x, s.y, 2, 0, Math.PI * 2); ctx.fillStyle = '#f4f0e6'; ctx.fill();
  ctx.restore();
}

function step(dt) {
  const dec = (sweeping ? 28 : 55) * dt;
  for (const s of C.stones) {
    if (!s.moving) continue;
    const sp = Math.hypot(s.vx, s.vy);
    if (sp > 0) {
      const nx = s.vx / sp, ny = s.vy / sp;
      s.vx += -ny * s.spin * 14 * dt;
      s.vy += nx * s.spin * 14 * dt;
      const ns = Math.max(0, sp - dec);
      s.vx = nx * ns + (-ny * s.spin * 14 * dt);
      s.vy = ny * ns + (nx * s.spin * 14 * dt);
      if (ns <= 1) { s.vx = 0; s.vy = 0; s.moving = false; }
    }
    s.x += s.vx * dt; s.y += s.vy * dt;
  }
  // collisions
  for (let i = 0; i < C.stones.length; i++) for (let j = i + 1; j < C.stones.length; j++) {
    const a = C.stones[i], b = C.stones[j];
    let dx = b.x - a.x, dy = b.y - a.y, d = Math.hypot(dx, dy);
    if (d >= R * 2 || d < .001) continue;
    const nx = dx / d, ny = dy / d, ov = R * 2 - d;
    a.x -= nx * ov / 2; a.y -= ny * ov / 2; b.x += nx * ov / 2; b.y += ny * ov / 2;
    const rv = (b.vx - a.vx) * nx + (b.vy - a.vy) * ny;
    if (rv < 0) {
      const imp = -(1.9) * rv / 2;
      a.vx -= imp * nx; a.vy -= imp * ny; b.vx += imp * nx; b.vy += imp * ny;
      a.moving = b.moving = true;
    }
  }
  // out of sheet
  C.stones = C.stones.filter((s) => s.x > SHEET.x - R && s.x < SHEET.x + SHEET.w + R && s.y > SHEET.y - R && s.y < SHEET.y + SHEET.h + R);
}

function throwStone() {
  if (!C || C.winner || C.phase !== 'aim' || replaying) return;
  const can = humanTurn() || ((C.mode === 'ai' || C.mode === 'llm') && C.current === 1);
  if (!can) return;
  C.phase = 'sliding';
  const before = clone(C.stones);
  const s = { x: START.x, y: START.y, vx: Math.cos(angle) * (280 + power * 620), vy: Math.sin(angle) * (280 + power * 620), team: C.current, moving: true, spin };
  C.stones.push(s);
  const frames = [];
  const stepDt = 1 / 120;
  let t = 0;
  const tick = () => {
    step(stepDt); t += stepDt;
    if (frames.length < 900) frames.push({ t, stones: C.stones.map((x) => [x.x, x.y, x.team, x.moving]) });
    draw(); updateHud();
    if (C.stones.some((x) => x.moving)) { requestAnimationFrame(tick); return; }
    finishThrow(before, frames, s);
  };
  requestAnimationFrame(tick);
}

function finishThrow(before, frames, thrown) {
  // hog line foul: thrown stone must pass hog line
  if (thrown && thrown.y < HOG && C.stones.includes(thrown)) {
    C.stones = C.stones.filter((s) => s !== thrown);
    C.lastResult = '未过前置线，壶移除';
  } else C.lastResult = '';
  C.history.push({ team: C.current, angle, power, spin, before, frames });
  C.throws[C.current]++;
  if (C.throws[0] >= 4 && C.throws[1] >= 4) { scoreEnd(); return; }
  C.current = 1 - C.current;
  C.phase = 'aim';
  updateHud();
  if (C.mode === 'ai' || C.mode === 'llm') aiTurn();
}

function scoreEnd() {
  const inHouse = C.stones.filter((s) => Math.hypot(s.x - HOUSE.x, s.y - HOUSE.y) <= RING);
  let best = null, bd = Infinity;
  for (const s of inHouse) { const d = Math.hypot(s.x - HOUSE.x, s.y - HOUSE.y); if (d < bd) { bd = d; best = s; } }
  let pts = 0;
  if (best) {
    const oppDist = inHouse.filter((s) => s.team !== best.team).reduce((m, s) => Math.min(m, Math.hypot(s.x - HOUSE.x, s.y - HOUSE.y)), Infinity);
    pts = inHouse.filter((s) => s.team === best.team && Math.hypot(s.x - HOUSE.x, s.y - HOUSE.y) < oppDist).length;
    C.score[best.team] += pts;
    C.lastResult = `${teamName(best.team)} +${pts}`;
  } else C.lastResult = '本局 0:0';
  C.phase = 'resolving';
  updateHud();
  setTimeout(() => {
    if (C.end >= C.maxEnds) {
      C.winner = C.score[0] === C.score[1] ? -1 : (C.score[0] > C.score[1] ? 0 : 1);
      C.phase = 'over'; updateHud(); draw(); return;
    }
    C.end++;
    C.hammer = 1 - C.hammer;
    startEnd();
    if (C.mode === 'ai' || C.mode === 'llm') aiTurn();
  }, 1100);
}

function aiTurn() {
  if (!C || C.winner || C.phase !== 'aim' || C.current !== 1) return;
  setTimeout(async () => {
    if (!C || C.winner || C.phase !== 'aim' || C.current !== 1) return;
    let a = Math.PI / 2, p = 0.62, sp = 1;
    const target = C.stones.filter((s) => s.team === 0 && Math.hypot(s.x - HOUSE.x, s.y - HOUSE.y) < RING)[0];
    if (C.mode === 'llm') {
      const r = await askLLM();
      if (r) { a = r.angle; p = r.power; sp = r.spin; }
    } else {
      const tx = target ? target.x : HOUSE.x, ty = target ? target.y : HOUSE.y;
      a = Math.atan2(ty - START.y, tx - START.x);
      const diff = S.difficulty || 'normal';
      const err = diff === 'easy' ? .055 : diff === 'master' ? .012 : .028;
      a += (Math.random() * 2 - 1) * err;
      p = clamp(.55 + Math.random() * .25, .45, .9);
      sp = Math.random() < .5 ? -1 : 1;
    }
    angle = a; power = p; spin = sp;
    updateHud(); draw();
    setTimeout(() => { if (C && C.phase === 'aim' && C.current === 1) throwStone(); }, 500);
  }, 700);
}

async function askLLM() {
  try {
    const profiles = Array.isArray(S.aiProfiles) ? S.aiProfiles : [];
    const profile = profiles.find((x) => x.id === ($('#cProfile') && $('#cProfile').value)) || profiles[0];
    if (!profile || !profile.baseUrl || !profile.model || !profile.apiKey) return null;
    const base = profile.baseUrl.replace(/\/$/, '');
    const body = { model: profile.model, messages: [{ role: 'system', content: '你是冰壶算法。只返回 JSON：{"angle":角度,"power":0到1,"spin":-1或1}。' }, { role: 'user', content: JSON.stringify({ house: [HOUSE.x, HOUSE.y], start: [START.x, START.y], stones: C.stones.map((s) => [s.team, Math.round(s.x), Math.round(s.y)]), end: C.end, score: C.score }) }], temperature: .3, max_tokens: 120 };
    const res = await fetch(base + '/chat/completions', { method: 'POST', headers: { 'Content-Type': 'application/json', Authorization: 'Bearer ' + profile.apiKey }, body: JSON.stringify(body) });
    const data = await res.json();
    const text = data.choices?.[0]?.message?.content || '';
    const m = text.match(/\{[\s\S]*\}/); if (!m) return null;
    const o = JSON.parse(m[0]);
    return { angle: Number(o.angle) * Math.PI / 180, power: clamp(Number(o.power), .1, 1), spin: o.spin < 0 ? -1 : 1 };
  } catch (e) { return null; }
}

function sandbox() {
  if (!C || C.winner || C.phase !== 'aim' || !humanTurn()) return;
  const save = clone(C.stones);
  const s = { x: START.x, y: START.y, vx: Math.cos(angle) * (280 + power * 620), vy: Math.sin(angle) * (280 + power * 620), team: C.current, moving: true, spin };
  C.stones.push(s);
  for (let i = 0; i < 900 && C.stones.some((x) => x.moving); i++) step(1 / 120);
  const best = C.stones.filter((x) => Math.hypot(x.x - HOUSE.x, x.y - HOUSE.y) < RING).length;
  C.stones = save;
  draw();
  $('#cStatus').textContent = `沙箱结果：预计 ${best} 壶在大本营`;
  setTimeout(updateHud, 1300);
}

function openSettings() {
  const profiles = Array.isArray(S.aiProfiles) ? S.aiProfiles : [];
  $('#cProfile').innerHTML = profiles.map((p) => `<option value="${p.id}">${p.name || p.id}</option>`).join('') || '<option value="">无配置</option>';
  if (S.curlingMode) $('#cMode').value = S.curlingMode;
  if (S.difficulty) $('#cDifficulty').value = S.difficulty;
  $('#cSettingsModal').classList.add('show');
}

function applySettings() {
  S.curlingMode = $('#cMode').value; S.difficulty = $('#cDifficulty').value;
  try { localStorage.setItem('yigan.settings.v1', JSON.stringify(S)); } catch (e) {}
  newGame(S.curlingMode);
}

function openReplay() {
  const list = $('#cReplayList');
  list.innerHTML = C.history.map((h, i) => `<div class="c-replay-item"><span>#${i + 1} ${teamName(h.team)}</span><b>${(h.angle * 180 / Math.PI).toFixed(1)}° · ${Math.round(h.power * 100)}%</b></div>`).join('') || '<div class="c-replay-item">还没有投壶记录</div>';
  $('#cReplayModal').classList.add('show');
}

async function playReplay() {
  if (!C.history.length) return;
  $('#cReplayModal').classList.remove('show');
  replaying = true;
  const live = { stones: clone(C.stones), phase: C.phase, current: C.current };
  for (const h of C.history) {
    C.stones = clone(h.before);
    for (const f of h.frames) {
      C.stones = f.stones.map((s) => ({ x: s[0], y: s[1], team: s[2], moving: false, vx: 0, vy: 0 }));
      draw(); await sleep(16);
    }
    await sleep(250);
  }
  C.stones = live.stones; C.phase = live.phase; C.current = live.current;
  replaying = false; draw(); updateHud();
}

// input
canvas.addEventListener('pointerdown', (e) => {
  if (!humanTurn() || C.phase !== 'aim') return;
  const r = canvas.getBoundingClientRect();
  const x = (e.clientX - r.left) / r.width * W, y = (e.clientY - r.top) / r.height * H;
  angle = Math.atan2(y - START.y, x - START.x);
  angle = clamp(angle, 0.35, Math.PI - 0.35);
  C.angle = angle; draw();
});
const stoneBtn = $('#cPowerStone');
function setPowerFromEvent(e) {
  const track = $('.c-power-track').getBoundingClientRect();
  power = clamp(1 - (e.clientY - track.top) / track.height, .08, 1);
  C.power = power; updateHud(); draw();
}
stoneBtn.addEventListener('pointerdown', (e) => { stoneBtn.setPointerCapture(e.pointerId); setPowerFromEvent(e); });
stoneBtn.addEventListener('pointermove', (e) => { if (stoneBtn.hasPointerCapture(e.pointerId)) setPowerFromEvent(e); });
$('#cSpinL').addEventListener('click', () => { spin = -1; C.spin = spin; updateHud(); });
$('#cSpinR').addEventListener('click', () => { spin = 1; C.spin = spin; updateHud(); });
$('#cThrow').addEventListener('click', throwStone);
$('#cSandbox').addEventListener('click', sandbox);
$('#cSweep').addEventListener('pointerdown', () => { sweeping = true; $('#cSweep').textContent = '扫冰中'; });
['pointerup', 'pointercancel', 'pointerleave'].forEach((ev) => $('#cSweep').addEventListener(ev, () => { sweeping = false; $('#cSweep').textContent = '按住扫冰'; }));
$('#cSettings').addEventListener('click', openSettings);
$('#cApply').addEventListener('click', applySettings);
$('#cReplay').addEventListener('click', openReplay);
$('#cPlayReplay').addEventListener('click', playReplay);
$('#cBack').addEventListener('click', () => { location.href = 'index.html'; });
document.querySelectorAll('[data-cclose]').forEach((b) => b.addEventListener('click', () => $('#' + b.dataset.cclose).classList.remove('show')));

function resize() {
  const dpr = Math.min(2, window.devicePixelRatio || 1);
  const r = canvas.getBoundingClientRect();
  canvas.width = Math.round(r.width * dpr); canvas.height = Math.round(r.height * dpr);
  ctx.setTransform(canvas.width / W, 0, 0, canvas.height / H, 0, 0);
  draw();
}
window.addEventListener('resize', resize);
newGame('ai');
resize();
})();
