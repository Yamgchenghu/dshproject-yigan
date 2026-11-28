function webLanSupported() { return typeof window.Peer === 'function'; }

function webLanReset() {
  try { if (WEB_LAN.conn) WEB_LAN.conn.close(); } catch (e) {}
  try { if (WEB_LAN.peer) WEB_LAN.peer.destroy(); } catch (e) {}
  WEB_LAN.peer = null; WEB_LAN.conn = null; WEB_LAN.requests = []; WEB_LAN.pending.clear(); WEB_LAN.code = ''; WEB_LAN.joined = false;
}

function webRoomCode() {
  const chars = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
  let c = '';
  for (let i = 0; i < 6; i++) c += chars[Math.floor(Math.random() * chars.length)];
  return c;
}

function webHostStart() {
  if (!webLanSupported()) return Promise.reject(new Error('PeerJS 未加载'));
  webLanReset();
  const code = webRoomCode();
  WEB_LAN.code = code;
  LAN.code = code;
  return new Promise((resolve, reject) => {
    const peer = new Peer('yigan-' + code, { debug: 0 });
    WEB_LAN.peer = peer;
    let opened = false;
    peer.on('open', () => {
      opened = true;
      resolve(code);
    });
    peer.on('error', (err) => {
      if (!opened) reject(new Error(err.type || err.message || 'PeerJS error'));
      else showToast('跨端联机错误：' + (err.type || err.message || ''), true);
    });
    peer.on('connection', (conn) => {
      if (WEB_LAN.conn) { try { conn.close(); } catch (e) {} return; }
      WEB_LAN.conn = conn;
      LAN.connected = false;
      conn.on('open', () => { LAN.connected = true; updateLanUI(); });
      conn.on('data', (data) => {
        if (!data || data.t !== 'req') return;
        WEB_LAN.requests.push({ id: String(data.id), body: String(data.body || '{}') });
      });
      conn.on('close', () => {
        if (WEB_LAN.conn === conn) WEB_LAN.conn = null;
        LAN.connected = false;
        updateLanUI();
        showToast('跨端连接已断开', true);
      });
    });
  });
}

async function webGuestConnect(code) {
  if (!webLanSupported()) throw new Error('PeerJS 未加载');
  webLanReset();
  const room = String(code || '').trim().toUpperCase().replace(/[^A-Z0-9]/g, '');
  if (room.length < 4) throw new Error('配对码格式不对');
  WEB_LAN.code = room;
  LAN.code = room;
  return new Promise((resolve, reject) => {
    const peer = new Peer({ debug: 0 });
    WEB_LAN.peer = peer;
    let settled = false;
    const fail = (msg) => { if (!settled) { settled = true; reject(new Error(msg)); } };
    peer.on('open', () => {
      const conn = peer.connect('yigan-' + room, { reliable: true });
      WEB_LAN.conn = conn;
      conn.on('open', () => { settled = true; resolve(conn); });
      conn.on('data', (data) => {
        if (!data || data.t !== 'res') return;
        const p = WEB_LAN.pending.get(String(data.id));
        if (!p) return;
        WEB_LAN.pending.delete(String(data.id));
        clearTimeout(p.timer);
        p.resolve(String(data.body || '{}'));
      });
      conn.on('close', () => { LAN.connected = false; updateLanUI(); showToast('跨端连接已断开', true); });
    });
    peer.on('error', (err) => fail(err.type || err.message || 'PeerJS error'));
    setTimeout(() => fail('连接超时'), 12000);
  });
}

function webRequest(body) {
  return new Promise((resolve, reject) => {
    if (!WEB_LAN.conn) { reject(new Error('跨端连接未建立')); return; }
    const id = 'w' + Date.now().toString(36) + Math.random().toString(36).slice(2, 6);
    const timer = setTimeout(() => { WEB_LAN.pending.delete(id); reject(new Error('主机响应超时')); }, 7000);
    WEB_LAN.pending.set(id, { resolve, reject, timer });
    try {
      WEB_LAN.conn.send({ t: 'req', id, body: JSON.stringify(body) });
    } catch (e) {
      clearTimeout(timer); WEB_LAN.pending.delete(id); reject(e);
    }
  }).then((text) => {
    let data;
    try { data = JSON.parse(text); } catch (e) { throw new Error('主机返回格式错误'); }
    if (!data.ok && data.error) throw new Error(data.error);
    return data;
  });
}
