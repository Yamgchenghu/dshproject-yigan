/* ---------------- ADB 隧道（EXE ↔ APK，走 USB 线） ----------------
   EXE 侧 adb forward/reverse 把 127.0.0.1:8765 接到手机的 8765，
   之后仍然走同一套 /sync HTTP 协议，因此与局域网互通逻辑完全一致。 */

function adbBridge() {
  return !!(window.Android && typeof window.Android.usbTransportInit === 'function');
}

function adbStatusText() {
  let st = {};
  try {
    st = JSON.parse((window.Android.usbTransportStatus && window.Android.usbTransportStatus()) || '{}');
  } catch (e) { /* ignore */ }
  const found = st.adbFound ? '已找到 adb' : '未找到 adb.exe';
  const devices = st.devices || 0;
  const mode = st.mode ? ('模式：' + st.mode) : '';
  const msg = st.message || st.hint || '';
  return [found, '设备 ' + devices + ' 台', mode, msg].filter(Boolean).join(' · ');
}

function refreshAdbStatus() {
  const el = $('#adbStatus');
  if (!el) return;
  if (!adbBridge()) { el.textContent = 'ADB 隧道仅在 EXE 内可用'; return; }
  el.textContent = adbStatusText();
}

function openAdbModal() {
  if (!adbBridge()) { showToast('ADB 隧道需要 EXE', true); return; }
  openModal('adbModal');
  refreshAdbStatus();
}

/* 作为客户端：手机开服 → adb forward → 连 127.0.0.1:8765 */
async function adbJoin() {
  if (!adbBridge()) { showToast('ADB 隧道需要 EXE', true); return; }
  LAN.web = false;
  LAN.proto = 'adb';
  const cb = $('#lanWebMode');
  if (cb) { cb.checked = false; cb.disabled = false; }
  const st = $('#adbStatus');
  try {
    const r = JSON.parse(window.Android.usbTransportInit('guest') || '{}');
    refreshAdbStatus();
    if (!r.ok) {
      const why = r.message || r.error || 'adb forward 失败';
      if (st) st.textContent = 'ADB：' + why;
      showToast(why, true);
      return;
    }
    if (st) st.textContent = 'ADB：隧道已建立（127.0.0.1:8765）';
    $('#lanJoinAddr').value = '127.0.0.1:8765';
    closeModal('adbModal');
    await lanJoin();
  } catch (e) {
    showToast('ADB 加入失败：' + (e && e.message ? e.message : e), true);
  }
}

/* 作为房主：EXE 开服 → adb reverse → 手机连 127.0.0.1:8765 */
async function adbHost() {
  if (!adbBridge()) { showToast('ADB 隧道需要 EXE', true); return; }
  LAN.web = false;
  LAN.proto = 'adb';
  const cb = $('#lanWebMode');
  if (cb) { cb.checked = false; cb.disabled = false; }
  const st = $('#adbStatus');
  try {
    lanStartHost();
    if (!LAN.hostRunning) { if (st) st.textContent = 'ADB：开服失败，无法建立隧道'; return; }
    const r = JSON.parse(window.Android.usbTransportInit('host') || '{}');
    refreshAdbStatus();
    if (!r.ok) {
      const why = r.message || r.error || 'adb reverse 失败';
      if (st) st.textContent = 'ADB：' + why;
      showToast(why, true);
      return;
    }
    if (st) st.textContent = 'ADB：反向隧道已建立，请在手机上连接 127.0.0.1:' + LAN.port;
    showToast('隧道已建立，手机连 127.0.0.1:' + LAN.port);
    closeModal('adbModal');
  } catch (e) {
    showToast('ADB 开服失败：' + (e && e.message ? e.message : e), true);
  }
}
