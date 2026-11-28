/* ---------------- ADB（USB）通道 ----------------
   上游 1.4.38 的面板是给 APK 自建 ADB Host 用的（adbUsbStart/adbUsbStatus）。
   EXE 没有 USB Host 能力，改用 adb forward/reverse 把 127.0.0.1:8765 接到手机，
   之后依旧走同一套 /sync JSON，所以这里只覆盖这几个函数，其余保持上游不变。 */

function adbBridge() {
  return !!(window.Android && typeof window.Android.usbTransportInit === 'function');
}

function adbStatusText() {
  let st = {};
  try {
    st = JSON.parse((window.Android.usbTransportStatus && window.Android.usbTransportStatus()) || '{}');
  } catch (e) { /* ignore */ }
  const head = st.adbFound ? '已找到 adb' : '未找到 adb.exe';
  const devices = (st.devices || 0) + ' 台设备';
  const mode = st.mode ? ('模式 ' + st.mode) : '';
  const msg = st.message || st.hint || '';
  const tail = (st.log || '').trim().split('\n').slice(-4).join('\n');
  return [head, devices, mode, msg].filter(Boolean).join(' · ') + (tail ? '\n' + tail : '');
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

/* 「本机作为 ADB Host」按钮在 EXE 下改为：开服并建立 adb reverse 隧道（手机连进来）。 */
function adbStart() {
  if (!adbBridge()) { showToast('ADB 隧道需要 EXE', true); return; }
  // 上游 1.4.49 的防连点：2.5 秒内不接受重复点击，避免重复建隧道
  const btn = $('#adbConnectBtn');
  if (btn && btn.disabled) return;
  if (btn) { btn.disabled = true; setTimeout(() => { if (btn) btn.disabled = false; }, 2500); }
  LAN.web = false;
  LAN.proto = 'adb';
  const cb = $('#lanWebMode');
  if (cb) { cb.checked = false; cb.disabled = false; }
  const el = $('#adbStatus');
  try {
    if (!LAN.hostRunning) lanStartHost();
    if (!LAN.hostRunning) { if (el) el.textContent = 'ADB：开服失败，无法建立反向隧道'; return; }
    const r = JSON.parse(window.Android.usbTransportInit('host') || '{}');
    refreshAdbStatus();
    if (!r.ok) {
      const why = r.message || r.error || 'adb reverse 失败';
      if (el) el.textContent = 'ADB：' + why;
      showToast(why, true);
      return;
    }
    if (el) el.textContent = 'ADB：反向隧道已建立，手机连 127.0.0.1:' + LAN.port;
    showToast('隧道已建立，手机连 127.0.0.1:' + LAN.port);
  } catch (e) {
    showToast('ADB 开服失败：' + (e && e.message ? e.message : e), true);
  }
}

/* 「ADB 通了，加入 127.0.0.1:8765」：EXE 侧先 forward 到手机，再按上游逻辑加入。 */
async function adbJoin() {
  if (!adbBridge()) { showToast('ADB 隧道需要 EXE', true); return; }
  LAN.web = false;
  LAN.proto = 'adb';
  const cb = $('#lanWebMode');
  if (cb) { cb.checked = false; cb.disabled = false; }
  const el = $('#adbStatus');
  try {
    const r = JSON.parse(window.Android.usbTransportInit('guest') || '{}');
    refreshAdbStatus();
    if (!r.ok) {
      const why = r.message || r.error || 'adb forward 失败';
      if (el) el.textContent = 'ADB：' + why;
      showToast(why, true);
      return;
    }
    try { closeModal('adbModal'); } catch (e) { /* ignore */ }
    $('#lanJoinAddr').value = '127.0.0.1:8765';
    await lanJoin();
  } catch (e) {
    showToast('ADB 加入失败：' + (e && e.message ? e.message : e), true);
  }
}
