(() => {
'use strict';
const $ = (s) => document.querySelector(s);
const W = 1000, H = 550;
const FIELD = { x: 250, y: 25, w: 500, h: 500 };
const CIRCLE = { x: 500, y: 275, r: 85 };
const START = { x: 500, y: 505 };
const R = 9;
const canvas = $('#mField'), ctx = canvas.getContext('2d');
let view = { scale: 1, ox: 0, oy: 0, dpr: 1 };
let M = null, power = .55, angle = -Math.PI / 2, fine = 0, replaying = false, last = 0;
function loadSharedSettings() {
  let raw = '';
  try { if (window.Android && typeof window.Android.loadPrefs === 'function') raw = window.Android.loadPrefs() || ''; } catch (e) {}
  if (!raw) { try { raw = localStorage.getItem('yigan.settings.v1') || ''; } catch (e) {} }
  try { return raw ? JSON.parse(raw) : {}; } catch (e) { return {}; }
}
function saveSharedSettings() {
  const raw = JSON.stringify(S);
  try { localStorage.setItem('yigan.settings.v1', raw); } catch (e) {}
  try { if (window.Android && typeof window.Android.savePrefs === 'function') window.Android.savePrefs(raw); } catch (e) {}
}
const S = loadSharedSettings();
const TEAM = ['#e05a5a', '#5a9ae0', '#e0b45a', '#8fd08f'];
const MARBLE_NAMES = ['P1', 'P2', 'P3', 'P4'];
const clamp = (v, a, b) => Math.max(a, Math.min(b, v));
const clone = (v) => JSON.parse(JSON.stringify(v));
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const MODEL_AVATARS = {deepseek:'avatars/deepseek.png',openai:'avatars/gpt.png',claude:'avatars/claude.png',gemini:'avatars/gemini.png',zhipu:'avatars/glm.png',qwen:'avatars/qwen.png',moonshot:'avatars/kimi.png'};
function avatarForProfile(p){ if(!p) return ''; const k=String(p.provider||'').toLowerCase(); if(MODEL_AVATARS[k]) return MODEL_AVATARS[k]; const t=(String(p.model||'')+' '+String(p.name||'')).toLowerCase(); for(const [x,v] of Object.entries(MODEL_AVATARS)){ if(t.includes(x)||(x==='openai'&&t.includes('gpt'))||(x==='zhipu'&&t.includes('glm'))||(x==='moonshot'&&t.includes('kimi'))) return v; } if(t.includes('grok')) return 'avatars/grok.png'; return ''; }
function newGame(mode) {
  const m = mode || ($('#mMode') ? $('#mMode').value : 'ai');
  const n = clamp(parseInt(($('#mPlayers') && $('#mPlayers').value) || S.marblePlayers || '2', 10) || 2, 2, 4);
  S.marblePlayers = n;
  M = { mode: m, players: n, scores: Array(n).fill(0), current: 0, targets: [], shooter: null, phase: 'aim', history: [], winner: null, end: 0, log: [] };
  for (let t = 0; t < n * 2; t++) {
    const a = Math.random() * Math.PI * 2, rr = Math.random() * (CIRCLE.r - 22);
    M.targets.push({ x: CIRCLE.x + Math.cos(a) * rr, y: CIRCLE.y + Math.sin(a) * rr, vx: 0, vy: 0, team: t % n, moving: false });
  }
  resetShooter();
  $('#mSettingsModal').classList.remove('show'); $('#mReplayModal').classList.remove('show');
  updateHud(); draw();
  if (M.mode === 'ai' || M.mode === 'llm') aiTurn();
}
function resetShooter() {
  const off = (M.current - (M.players - 1) / 2) * 48;
  M.shooter = { x: START.x + off, y: START.y, vx: 0, vy: 0, team: M.current, moving: false };
}
function humanTurn() { return M && !M.winner && !replaying && (M.mode === 'pvp' || M.current === 0); }
function updateHud() {
  $('#mScore').innerHTML = M.scores.map((s, i) => `<div class="pcard ${M.current === i ? 'active' : ''}"><div class="pava" style="color:${TEAM[i]}">${i === 0 ? '你' : 'AI'}</div><div class="pmain"><div class="ptop"><b>${MARBLE_NAMES[i]}</b><span class="ptag">${i === 0 ? 'YOU' : 'AI'}</span></div><div class="pballs"><span class="log-line">弹珠</span></div></div><div class="pnum"><b>${s}</b><small>分</small></div></div>`).join('');
  let who = M.mode === 'pvp' ? `P${M.current + 1}` : (M.current === 0 ? '你' : `AI ${M.current}`);
  const mt = $('#mMatchLine'); if (mt) mt.textContent = `${who} 回合`;
  $('#mModeTag2').textContent = `${M.players}P`;
  $('#mStatus').textContent = (M.winner !== null && M.winner !== undefined) ? (M.winner === -1 ? '平局' : `${M.winner === 0 ? '你' : MARBLE_NAMES[M.winner]}获胜`) : `${who}：拖拽瞄准，拉动弹珠松手`;
  const fill = $('#mCueFill'); if (fill) fill.style.height = (power * 100) + '%';
  const stick = $('#mCueStick'); if (stick) stick.style.transform = `translateY(${power * 46}px)`;
  const lg = $('#mLog'); if (lg) lg.innerHTML = (M.log || []).slice(-4).map((t) => `<div class="log-line">${t}</div>`).join('');
}
function drawRod() {
  const a = angle + fine, cx = M.shooter.x, cy = M.shooter.y;
  const len = 40 + power * 90;
  const x1 = cx - Math.cos(a) * (R + 9), y1 = cy - Math.sin(a) * (R + 9);
  const x2 = cx - Math.cos(a) * (R + 9 + len), y2 = cy - Math.sin(a) * (R + 9 + len);
  ctx.save(); ctx.lineCap = 'round'; ctx.strokeStyle = '#3a2417'; ctx.lineWidth = 8; ctx.beginPath(); ctx.moveTo(x1, y1); ctx.lineTo(x2, y2); ctx.stroke();
  ctx.strokeStyle = '#c8a05c'; ctx.lineWidth = 2.5; ctx.beginPath(); ctx.moveTo(x1, y1); ctx.lineTo(x2, y2); ctx.stroke(); ctx.fillStyle = '#e3c173'; ctx.beginPath(); ctx.arc(x2, y2, 4, 0, Math.PI * 2); ctx.fill(); ctx.restore();
}

function draw() {
  ctx.clearRect(0, 0, W, H); ctx.fillStyle = '#0b0e0b'; ctx.fillRect(0, 0, W, H);
  // ground
  const g = ctx.createLinearGradient(0, FIELD.y, 0, FIELD.y + FIELD.h);
  g.addColorStop(0, '#b8a98c'); g.addColorStop(1, '#8f8168');
  ctx.fillStyle = g; ctx.fillRect(FIELD.x, FIELD.y, FIELD.w, FIELD.h);
  ctx.strokeStyle = 'rgba(40,35,25,.65)'; ctx.lineWidth = 4; ctx.strokeRect(FIELD.x, FIELD.y, FIELD.w, FIELD.h);
  // chalk circle
  ctx.beginPath(); ctx.arc(CIRCLE.x, CIRCLE.y, CIRCLE.r, 0, Math.PI * 2);
  ctx.strokeStyle = 'rgba(250,250,235,.82)'; ctx.lineWidth = 3; ctx.setLineDash([10, 8]); ctx.stroke(); ctx.setLineDash([]);
  // start line
  ctx.strokeStyle = 'rgba(250,250,235,.55)'; ctx.lineWidth = 2;
  ctx.beginPath(); ctx.moveTo(FIELD.x + 30, START.y); ctx.lineTo(FIELD.x + FIELD.w - 30, START.y); ctx.stroke();
  for (const t of M.targets) drawMarble(t, false);
  if (M.shooter) drawMarble(M.shooter, true);
  if (M.phase === 'aim' && M.shooter) drawRod();
  if (M.phase === 'aim' && humanTurn()) {
    ctx.save(); ctx.setLineDash([8, 8]); ctx.strokeStyle = 'rgba(227,193,115,.9)'; ctx.lineWidth = 2;
    ctx.beginPath(); ctx.moveTo(M.shooter.x, M.shooter.y); ctx.lineTo(M.shooter.x + Math.cos(angle + fine) * 180, M.shooter.y + Math.sin(angle + fine) * 180); ctx.stroke(); ctx.restore();
  }
}
function drawMarble(b, shooter) {
  ctx.save();
  ctx.beginPath(); ctx.arc(b.x + 2, b.y + 3, R + 1, 0, Math.PI * 2); ctx.fillStyle = 'rgba(0,0,0,.25)'; ctx.fill();
  const c = TEAM[b.team] || '#ddd';
  const g = ctx.createRadialGradient(b.x - 3, b.y - 4, 1, b.x, b.y, R);
  g.addColorStop(0, '#fff'); g.addColorStop(.35, c); g.addColorStop(1, '#1a1a1a');
  ctx.beginPath(); ctx.arc(b.x, b.y, R, 0, Math.PI * 2); ctx.fillStyle = g; ctx.fill();
  ctx.strokeStyle = shooter ? '#f5e7b0' : 'rgba(255,255,255,.35)'; ctx.lineWidth = shooter ? 2 : 1; ctx.stroke();
  ctx.restore();
}
function step(dt) {
  const all = [...M.targets, M.shooter].filter(Boolean);
  const dec = 140 * dt;
  for (const b of all) {
    if (!b.moving) continue;
    const sp = Math.hypot(b.vx, b.vy);
    if (sp <= dec) { b.vx = 0; b.vy = 0; b.moving = false; }
    else { const k = (sp - dec) / sp; b.vx *= k; b.vy *= k; }
    b.x += b.vx * dt; b.y += b.vy * dt;
  }
  // wall bounce
  for (const b of all) {
    if (b.x < FIELD.x + R) { b.x = FIELD.x + R; b.vx = Math.abs(b.vx) * .72; }
    else if (b.x > FIELD.x + FIELD.w - R) { b.x = FIELD.x + FIELD.w - R; b.vx = -Math.abs(b.vx) * .72; }
    if (b.y < FIELD.y + R) { b.y = FIELD.y + R; b.vy = Math.abs(b.vy) * .72; }
    else if (b.y > FIELD.y + FIELD.h - R) { b.y = FIELD.y + FIELD.h - R; b.vy = -Math.abs(b.vy) * .72; }
  }
  for (let i = 0; i < M.targets.length; i++) {
    const a = M.targets[i];
    for (const b of [M.shooter, ...M.targets.slice(i + 1)]) {
      if (!b || a === b) continue;
      if (Math.hypot(b.x - a.x, b.y - a.y) < 2 * R) collide(a, b);
    }
  }
}
function collide(a, b) {
  let dx = b.x - a.x, dy = b.y - a.y, d = Math.hypot(dx, dy);
  if (d < .001) { dx = .1; dy = 0; d = .1; }
  const nx = dx / d, ny = dy / d, ov = 2 * R - d;
  a.x -= nx * ov / 2; a.y -= ny * ov / 2; b.x += nx * ov / 2; b.y += ny * ov / 2;
  const rv = (b.vx - a.vx) * nx + (b.vy - a.vy) * ny;
  if (rv < 0) {
    const imp = -(1.88) * rv / 2;
    a.vx -= imp * nx; a.vy -= imp * ny; b.vx += imp * nx; b.vy += imp * ny;
    a.moving = b.moving = true;
  }
}
function fire(a = angle + fine, p = power, force = false) {
  if (!M || M.winner || M.phase !== 'aim' || (!force && !humanTurn())) return;
  angle = a; power = p; M.phase = 'sliding';
  const before = clone({ targets: M.targets, shooter: M.shooter });
  const sh = M.shooter;
  sh.vx = Math.cos(a) * (260 + p * 720); sh.vy = Math.sin(a) * (260 + p * 720); sh.moving = true;
  const frames = [];
  const tick = () => {
    step(1 / 120);
    if (frames.length < 700) frames.push({ targets: M.targets.map((b) => [b.x, b.y, b.moving]), shooter: [sh.x, sh.y, sh.moving] });
    draw();
    if (M.targets.some((b) => b.moving) || sh.moving) { requestAnimationFrame(tick); return; }
    finishShot(before, frames);
  };
  requestAnimationFrame(tick);
}
function showMarblesOver() {
  if (!M || (M.winner !== 0 && M.winner !== 1 && M.winner !== 2 && M.winner !== 3 && M.winner !== -1)) return;
  const win = M.winner === -1 ? '' : (M.winner === 0 ? 'VICTORY' : 'LOSE');
  $('#mOverTitle').textContent = M.winner === -1 ? 'DRAW' : win;
  $('#mOverEmblem').textContent = M.winner === -1 ? '🤝' : (M.winner === 0 ? '🏆' : '●');
  $('#mOverSub').textContent = M.winner === -1 ? '平局' : (M.winner === 0 ? '你赢了' : `${MARBLE_NAMES[M.winner]}赢了`);
  $('#mOverScore').textContent = M.scores.join(' : ');
  $('#mOverModal').classList.add('show');
}

function finishShot(before, frames) {
  const sh = M.shooter;
  const outside = M.targets.filter((b) => Math.hypot(b.x - CIRCLE.x, b.y - CIRCLE.y) > CIRCLE.r);
  M.targets = M.targets.filter((b) => !outside.includes(b));
  M.scores[M.current] += outside.length;
  M.history.push({ team: M.current, angle, power, before, frames, knocked: outside.length });
  const inside = Math.hypot(sh.x - CIRCLE.x, sh.y - CIRCLE.y) <= CIRCLE.r;
  M.end++;
  if (M.targets.length === 0) {
    const mx = Math.max(...M.scores);
    const winners = M.scores.map((x, i) => x === mx ? i : -1).filter((i) => i >= 0);
    M.winner = winners.length === 1 ? winners[0] : -1;
    M.phase = 'over'; updateHud(); draw(); showMarblesOver(); return;
  }
  if (!inside) M.current = (M.current + 1) % M.players;
  resetShooter();
  M.phase = 'aim'; updateHud(); draw();
  if ((M.mode === 'ai' || M.mode === 'llm') && M.current !== 0) aiTurn();
}
function aiTurn() {
  if (!M || M.winner || M.phase !== 'aim' || M.current === 0) return;
  setTimeout(async () => {
    if (!M || M.winner || M.phase !== 'aim' || M.current === 0) return;
    const t = M.targets.filter((b) => Math.hypot(b.x - CIRCLE.x, b.y - CIRCLE.y) < CIRCLE.r)[0] || M.targets[0];
    let a = t ? Math.atan2(t.y - M.shooter.y, t.x - M.shooter.x) : -Math.PI / 2;
    let p = .55;
    if (M.mode === 'llm' && M.current === 1) { const r = await askLLM(); if (r) { a = r.angle; p = r.power; } }
    else {
      const diff = S.difficulty || 'normal';
      const err = diff === 'easy' ? .08 : diff === 'master' ? .015 : .035;
      a += (Math.random() * 2 - 1) * err;
      p = clamp(.45 + Math.hypot((t ? t.x : CIRCLE.x) - M.shooter.x, (t ? t.y : CIRCLE.y) - M.shooter.y) / 900, .4, .95);
      a = Math.atan2(t.y - M.shooter.y, t.x - M.shooter.x) + (Math.random() * 2 - 1) * err;
    }
    M.log = M.log || []; M.log.push(`${M.current === 0 ? '你' : 'AI ' + M.current}：角度 ${(a * 180 / Math.PI).toFixed(1)}° · 力度 ${Math.round(p * 100)}%`); if (M.log.length > 20) M.log.shift();
    angle = a; fine = 0; power = p; updateHud(); draw();
    setTimeout(() => { if (M && M.phase === 'aim' && M.current !== 0) fire(a, p, true); }, 450);
  }, 600);
}
async function askLLM() {
  try {
    const profiles = Array.isArray(S.aiProfiles) ? S.aiProfiles : [];
    const profile = profiles.find((x) => x.id === ($('#mProfile') && $('#mProfile').value)) || profiles[0];
    if (!profile || !profile.baseUrl || !profile.model || !profile.apiKey) return null;
    const thinkLevel = ($('#mThink') && $('#mThink').value) || S.marbleThink || 'low';
    const body = { model: profile.model, messages: [{ role: 'system', content: '思考强度=' + thinkLevel + '。只返回 JSON: {"angle":角度,"power":0到1}' }, { role: 'user', content: JSON.stringify({ circle: [CIRCLE.x, CIRCLE.y, CIRCLE.r], shooter: [M.shooter.x, M.shooter.y], targets: M.targets.map((b) => [Math.round(b.x), Math.round(b.y)]) }) }], temperature: .3, max_tokens: 80 };
    const res = await fetch(profile.baseUrl.replace(/\/$/, '') + '/chat/completions', { method: 'POST', headers: { 'Content-Type': 'application/json', Authorization: 'Bearer ' + profile.apiKey }, body: JSON.stringify(body) });
    const data = await res.json(); const text = data.choices?.[0]?.message?.content || '';
    const m = text.match(/\{[\s\S]*\}/); if (!m) return null; const o = JSON.parse(m[0]);
    return { angle: Number(o.angle) * Math.PI / 180, power: clamp(Number(o.power), .1, 1) };
  } catch (e) { return null; }
}
function sandbox() {
  if (!M || M.winner || M.phase !== 'aim' || !humanTurn()) return;
  const save = clone({ targets: M.targets, shooter: M.shooter });
  const sh = M.shooter; sh.vx = Math.cos(angle) * (260 + power * 720); sh.vy = Math.sin(angle) * (260 + power * 720); sh.moving = true;
  for (let i = 0; i < 700 && (M.targets.some((b) => b.moving) || sh.moving); i++) step(1 / 120);
  const out = M.targets.filter((b) => Math.hypot(b.x - CIRCLE.x, b.y - CIRCLE.y) > CIRCLE.r).length;
  M.targets = save.targets; M.shooter = save.shooter; draw();
  $('#mStatus').textContent = `沙箱：预计打出 ${out} 颗彩头`;
  setTimeout(updateHud, 1300);
}
function openSettings() {
  const ps = Array.isArray(S.aiProfiles) ? S.aiProfiles : [];
  $('#mProfile').innerHTML = ps.map((p) => `<option value="${p.id}">${p.name || p.id}</option>`).join('') || '<option value="">无配置</option>';
  if (S.marbleMode) $('#mMode').value = S.marbleMode;
  const _ps=Array.isArray(S.aiProfiles)?S.aiProfiles:[]; const _p=_ps[0]; const _av=$('#mProfileAvatar'); if(_av) _av.src=avatarForProfile(_p);
  if (S.marblePlayers) $('#mPlayers').value = String(S.marblePlayers);
  if (S.marbleThink) $('#mThink').value = S.marbleThink;
  if (S.difficulty) $('#mDifficulty').value = S.difficulty;
  $('#mSettingsModal').classList.add('show');
}
function applySettings() { S.marbleMode = $('#mMode').value; S.marblePlayers = parseInt($('#mPlayers').value, 10) || 2; S.difficulty = $('#mDifficulty').value; S.marbleThink = $('#mThink').value; saveSharedSettings(); newGame(S.marbleMode); }
function openReplay() {
  $('#mReplayList').innerHTML = M.history.map((h, i) => `<div class="m-replay-item"><span>#${i + 1} P${h.team + 1}</span><b>${Math.round(h.power * 100)}% · 出圈 ${h.knocked}</b></div>`).join('') || '<div class="m-replay-item">还没有投弹记录</div>';
  $('#mReplayModal').classList.add('show');
}
async function playReplay() {
  if (!M.history.length) return; $('#mReplayModal').classList.remove('show'); replaying = true;
  const live = clone({ targets: M.targets, shooter: M.shooter, phase: M.phase });
  for (const h of M.history) {
    M.targets = clone(h.before.targets); M.shooter = clone(h.before.shooter);
    for (const f of h.frames) {
      M.targets = f.targets.map((x, i) => ({ ...M.targets[i], x: x[0], y: x[1], vx: 0, vy: 0, moving: false }));
      M.shooter = { ...M.shooter, x: f.shooter[0], y: f.shooter[1], vx: 0, vy: 0, moving: false };
      draw(); await sleep(16);
    }
    await sleep(220);
  }
  M.targets = live.targets; M.shooter = live.shooter; M.phase = live.phase; replaying = false; draw(); updateHud();
}
// input
canvas.addEventListener('pointerdown', (e) => {
  if (!humanTurn() || M.phase !== 'aim') return;
  const r = canvas.getBoundingClientRect();
  const x = (e.clientX - r.left - view.ox) / view.scale, y = (e.clientY - r.top - view.oy) / view.scale;
  angle = Math.atan2(y - M.shooter.y, x - M.shooter.x); fine = 0; draw();
});
const mCueTrack = $('#mCueTrack');
function setPower(e) { const t = mCueTrack.getBoundingClientRect(); power = clamp((e.clientY - t.top) / t.height, .08, 1); updateHud(); draw(); }
let mCueDrag = false;
if (mCueTrack) {
  mCueTrack.addEventListener('pointerdown', (e) => { if (!humanTurn() || M.phase !== 'aim') return; mCueDrag = true; mCueTrack.setPointerCapture(e.pointerId); setPower(e); });
  mCueTrack.addEventListener('pointermove', (e) => { if (mCueDrag) setPower(e); });
  mCueTrack.addEventListener('pointerup', (e) => { if (!mCueDrag) return; mCueDrag = false; setPower(e); if (M && M.phase === 'aim' && humanTurn()) fire(); });
  mCueTrack.addEventListener('pointercancel', () => { mCueDrag = false; });
}
$('#mProfile').addEventListener('change', () => { const ps=Array.isArray(S.aiProfiles)?S.aiProfiles:[]; const p=ps.find(x=>x.id===$('#mProfile').value); const im=$('#mProfileAvatar'); if(im) im.src=avatarForProfile(p); });
$('#mFineReset').addEventListener('click', () => { fine = 0; $('#mFineVal').textContent = '0.0°'; draw(); });
$('#mSandbox').addEventListener('click', sandbox);
let mFineDrag=null;
const mKnob=$('#mFineKnob');
if(mKnob){mKnob.addEventListener('pointerdown',(e)=>{mFineDrag={id:e.pointerId,y:e.clientY,f:fine};try{mKnob.setPointerCapture(e.pointerId)}catch(err){};e.preventDefault();});mKnob.addEventListener('pointermove',(e)=>{if(!mFineDrag||e.pointerId!==mFineDrag.id)return;fine=clamp(mFineDrag.f+(e.clientY-mFineDrag.y)*0.0008,-.08,.08);$('#mFineVal').textContent=(fine*180/Math.PI).toFixed(1)+'°';mKnob.style.transform='rotate('+(fine*180/Math.PI*1.5)+'deg)';draw();});mKnob.addEventListener('pointerup',()=>{mFineDrag=null});}
$('#mSettings').addEventListener('click', openSettings);
$('#mApply').addEventListener('click', applySettings);
$('#mSettingsHome').addEventListener('click', () => { location.href = 'index.html'; });
$('#mReplay').addEventListener('click', openReplay);
$('#mPlayReplay').addEventListener('click', playReplay);
$('#mBack').addEventListener('click', () => { $('#mLobby').classList.add('show'); });
$('#mLobbyBack').addEventListener('click', () => { location.href = 'index.html'; });
$('#mStart').addEventListener('click', () => { $('#mLobby').classList.remove('show'); newGame($('#mMode').value || 'ai'); });
$('#mLobbySettings').addEventListener('click', openSettings);
$('#mLobbyReplay').addEventListener('click', openReplay);
$('#mOverAgain').addEventListener('click', () => { $('#mOverModal').classList.remove('show'); newGame($('#mMode').value || 'ai'); });
$('#mOverMenu').addEventListener('click', () => { location.href = 'index.html'; });
$('#mOverReplay').addEventListener('click', () => { $('#mOverModal').classList.remove('show'); openReplay(); });
document.querySelectorAll('[data-mclose]').forEach((b) => b.addEventListener('click', () => $('#' + b.dataset.mclose).classList.remove('show')));
function resize() {
  const dpr = Math.min(2, window.devicePixelRatio || 1);
  const r = canvas.getBoundingClientRect();
  canvas.width = Math.max(1, Math.round(r.width * dpr));
  canvas.height = Math.max(1, Math.round(r.height * dpr));
  const scale = Math.min(canvas.width / W, canvas.height / H);
  const ox = (canvas.width - W * scale) / 2;
  const oy = (canvas.height - H * scale) / 2;
  view = { scale: scale / dpr, ox: ox / dpr, oy: oy / dpr, dpr };
  ctx.setTransform(scale, 0, 0, scale, ox, oy);
  draw();
}
window.addEventListener('resize', resize);
newGame('ai');
resize();
})();
