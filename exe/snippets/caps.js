/* ---------------- 平台能力检测（APK / EXE / 浏览器） ---------------- */
const EXE_NATIVE = (() => {
  try {
    if (window.YiganNative && window.YiganNative.isExe) return window.YiganNative;
  } catch (e) { /* ignore */ }
  return null;
})();

const PLATFORM = (() => {
  if (EXE_NATIVE) return 'exe';
  if (window.Android && typeof window.Android.lanStart === 'function') return 'apk';
  return 'web';
})();

const CAPS = (() => {
  const native = !!(window.Android && typeof window.Android.lanStart === 'function');
  const exe = !!EXE_NATIVE;
  const btNative = !!(window.Android && typeof window.Android.btHostStart === 'function');
  const discoverNative = !!(window.Android && typeof window.Android.discoverHost === 'function');
  // ADB 隧道：EXE 用 adb forward/reverse 把 127.0.0.1:8765 接到手机，走 USB 线不经过 Wi-Fi
  let adbFound = false, adbDevices = 0;
  if (exe) {
    try {
      const st = window.YiganNative.adb ? window.YiganNative.adb() : {};
      adbFound = !!st.adbFound;
      adbDevices = st.devices || 0;
    } catch (e) { adbFound = false; }
  }
  // 1.4.36 起上游已移除 USB 裸数据接口，这里同步移除，不再对外宣称可用
  return {
    platform: PLATFORM,
    exe,
    lan: native,
    cross: typeof window.Peer === 'function',
    discover: discoverNative,
    bt: btNative,
    adb: !!(exe && adbFound),
    adbDevices,
  };
})();

/* 1.4.37 上游误删了这个定义（多处仍在调用），这里补回来，否则 updateLanUI/lanJoin 全部抛错。 */
function webLanEnabled() { const cb = document.getElementById('lanWebMode'); return !!(cb && cb.checked); }

function exeVersion() {
  try {
    if (EXE_NATIVE && EXE_NATIVE.version) return EXE_NATIVE.version;
  } catch (e) { /* ignore */ }
  return '';
}

function platformTag() {
  if (CAPS.exe) return 'EXE ' + (exeVersion() || APP_VERSION);
  if (CAPS.platform === 'apk') return 'APK ' + APP_VERSION;
  return 'WEB ' + APP_VERSION;
}

/* 1.4.36 起 USB 裸数据接口已移除；「局域网 / USB 网络共享 / 热点」统一走
   主机 IP 直连的 HTTP 通道，不再有独立协议项。 */
const PROTOCOLS = {
  cross: { label: '跨端联机', web: true, kind: 'peer' },
  lan: { label: '局域网 / USB 网络共享 / 热点', web: false, kind: 'http' },
  bt: { label: '蓝牙', web: false, kind: 'bt' },
  adb: { label: 'USB-C ADB 隧道', web: false, kind: 'adb' },
};

/* 网卡类型提示：USB 网络共享在 Windows 上表现为一张 usb 类网卡。 */
const ADAPTER_HINTS = {
  usbnet: { adapter: 'usb', miss: '未检测到 USB 网络共享网卡：请先在手机开启「USB 网络共享」，插好数据线。' },
};

function protocolSupported(p) {
  switch (p) {
    case 'cross': return CAPS.cross;
    case 'lan': return CAPS.lan;
    case 'bt': return CAPS.bt;
    case 'adb': return CAPS.adb;
    default: return false;
  }
}

function protocolReason(p) {
  switch (p) {
    case 'bt':
      if (CAPS.bt) return '';
      return CAPS.exe ? '蓝牙需要 Windows 蓝牙适配器与已配对设备' : '蓝牙需要 APK 或 EXE 原生通道';
    case 'adb':
      if (CAPS.adb) return '';
      if (!CAPS.exe) return 'ADB 隧道需要 EXE';
      return '未找到 adb.exe 或手机：请安装 Android Platform Tools 并开启 USB 调试';
    case 'cross': return CAPS.cross ? '' : 'PeerJS 未加载，无法跨端联机';
    case 'lan':
      if (CAPS.lan) return '';
      return '浏览器版只能用跨端联机';
    default: return '未知联机方式';
  }
}

function adapterHint(proto) {
  const d = ADAPTER_HINTS[proto];
  if (!d || !EXE_NATIVE) return '';
  let info;
  try { info = EXE_NATIVE.adapters(proto); } catch (e) { return ''; }
  const list = (info && info.adapters) || [];
  const hit = list.filter((a) => a.kind === d.adapter);
  if (!hit.length) return d.miss;
  return '使用网卡：' + hit.map((a) => a.label + ' ' + a.ip).join('、');
}

function exeAdapters() {
  if (!EXE_NATIVE) return [];
  try {
    const info = EXE_NATIVE.adapters('');
    return (info && info.adapters) || [];
  } catch (e) { return []; }
}

/* 蓝牙：APK 用 RFCOMM，EXE 用 Windows 蓝牙 RFCOMM，同一帧格式
   （4 字节大端长度 + UTF-8 JSON），因此两边可以直接互通。 */
function btSupported() { return !!(window.Android && typeof window.Android.btHostStart === 'function'); }
