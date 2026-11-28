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
  let usbAdapter = false;
  let adbFound = false;
  if (exe) {
    try { adbFound = !!(window.YiganNative.adb && window.YiganNative.adb().adbFound); } catch (e) { adbFound = false; }
    try {
      const info = window.YiganNative.adapters('usbnet');
      usbAdapter = !!((info && info.adapters) || []).length;
    } catch (e) { usbAdapter = false; }
  }
  return {
    platform: PLATFORM,
    exe,
    lan: native,
    cross: typeof window.Peer === 'function',
    // 1.4.33 起 USB-C 直连数据 = USB 网络共享 + 自定义 /sync JSON，不再需要 adb
    usbdata: native,
    usbdataReady: native,
    usbAdapter,
    bt: btNative,
    adb: !!(exe && adbFound),
  };
})();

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

/* 1.4.31 起「局域网 / USB-C 网络共享 / 热点」共用同一套 HTTP 主机 IP 直连；
   1.4.33 起 usbdata 也并入这条通道（USB 网络共享 + /sync JSON）。 */
const PROTOCOLS = {
  cross: { label: '跨端联机', web: true, kind: 'peer' },
  lan: { label: '局域网 / USB-C / 热点', web: false, kind: 'http' },
  usbdata: { label: 'USB-C 直连数据', web: false, kind: 'http', adapter: 'usb' },
  bt: { label: '蓝牙', web: false, kind: 'bt' },
  adb: { label: 'ADB 隧道', web: false, kind: 'adb' },
};

const ADAPTER_HINTS = {
  usbdata: { adapter: 'usb', miss: '未检测到 USB 网络共享网卡：请先在手机开启「USB 网络共享」，插好数据线。' },
};

function protocolSupported(p) {
  switch (p) {
    case 'cross': return CAPS.cross;
    case 'lan': return CAPS.lan;
    case 'usbdata': return CAPS.usbdata;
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
    case 'usbdata':
      if (!CAPS.usbdata) return 'USB-C 直连数据需要 APK 或 EXE';
      return '';
    case 'adb': return CAPS.adb ? '' : (CAPS.exe ? '未检测到 adb.exe / 设备' : 'ADB 隧道需要 EXE');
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
