namespace Yigan;

/// <summary>
/// 注入到页面的胶水层：把 EXE 的原生能力包装成与 APK 完全一致的 window.Android 接口，
/// 这样 web/game.js 里已有的联机/存档/文件/API 调用可以原样运行。
/// 额外暴露 window.YiganExe 描述本机能力（多协议联机、网卡列表、平台）。
/// </summary>
public static class NativeShim
{
    public const string Script = @"(function(){
  if (window.__yiganExeShim) return;
  window.__yiganExeShim = true;
  var H = function(){
    try { return window.chrome && window.chrome.webview && window.chrome.webview.hostObjects ? window.chrome.webview.hostObjects.sync : null; }
    catch (e) { return null; }
  };
  function host(name){ var h = H(); if (!h) return null; try { return h[name]; } catch (e) { return null; } }
  function call(name, fn, args, fallback){
    var obj = host(name);
    if (!obj) return fallback;
    try {
      var v = obj[fn].apply(obj, args || []);
      return (v === undefined || v === null) ? fallback : v;
    } catch (e) {
      try { console.warn('native ' + name + '.' + fn + ' failed', e); } catch (e2) {}
      return fallback;
    }
  }
  var pendingHttp = {};
  window.__nativeHttpResult = function (id, status, b64) {
    var cb = pendingHttp[id];
    if (!cb) return;
    delete pendingHttp[id];
    try { cb(status, b64); } catch (e) {}
  };
  var pendingFile = {};
  window.__nativeFileResult = function (payload) {
    var data = payload;
    if (typeof payload === 'string') { try { data = JSON.parse(payload); } catch (e) { return; } }
    if (!data) return;
    var cb = pendingFile[data.id];
    if (!cb) return;
    delete pendingFile[data.id];
    try { cb(data); } catch (e) {}
  };

  var exe = {
    platform: 'windows',
    version: call('bridge', 'GetVersion', [], ''),
    net: call('bridge', 'NetInfoJson', [''], '{}'),
    usb: call('bridge', 'UsbStatusJson', [], '{}'),
    adb: call('bridge', 'AdbStatusJson', [], '{}'),
  };
  try { window.YiganExe = JSON.parse(JSON.stringify(exe)); } catch (e) { window.YiganExe = { platform: 'windows' }; }

  var api = {
    platform: 'windows',
    appVersion: exe.version,
    lanStart: function (port) { return call('bridge', 'LanStart', [port | 0], '{\""ok\"":false,\""error\"":\""\u539f\u751f\u63a5\u53e3\u4e0d\u53ef\u7528\""}'); },
    lanPoll: function () { return call('bridge', 'LanPoll', [], '[]'); },
    lanReply: function (id, body) { return call('bridge', 'LanReply', [String(id), String(body)], null); },
    lanStop: function () { return call('bridge', 'LanStop', [], null); },
    lanStatus: function () { return call('bridge', 'LanStatus', [], '{}'); },
    discoverHost: function () { return call('bridge', 'DiscoverHost', [], '{\""ok\"":false,\""error\"":\""\u81ea\u52a8\u53d1\u73b0\u4e0d\u53ef\u7528\""}'); },
    netAdapters: function (proto) { return call('bridge', 'NetAdapters', [String(proto || '')], '{\""adapters\"":[],\""preferred\"":[]}'); },
    openNetworkSettings: function (mode) { return call('bridge', 'OpenNetworkSettings', [String(mode || '')], null); },
    usbTransportStatus: function () { return call('bridge', 'UsbTransportStatus', [], '{}'); },
    usbTransportInit: function (role) { return call('bridge', 'UsbTransportInit', [String(role || '')], '{}'); },
    usbTransportPoll: function () { return call('bridge', 'UsbTransportPoll', [], '[]'); },
    usbTransportSend: function (data) { return call('bridge', 'UsbTransportSend', [String(data || '')], null); },
    usbTransportStop: function () { return call('bridge', 'UsbTransportStop', [], null); },
    btStatus: function () { return call('bridge', 'BtStatus', [], '{}'); },
    btBonded: function () { return call('bridge', 'BtBonded', [], '[]'); },
    btHostStart: function () { return call('bridge', 'BtHostStart', [], '{\""ok\"":false}'); },
    btConnect: function (addr) { return call('bridge', 'BtConnect', [String(addr || '')], '{\""ok\"":false}'); },
    btPoll: function () { return call('bridge', 'BtPoll', [], '[]'); },
    btReply: function (id, body) { return call('bridge', 'BtReply', [String(id || ''), String(body || '{}')], null); },
    btRequest: function (id, body) { return call('bridge', 'BtRequest', [String(id || ''), String(body || '{}')], null); },
    btStop: function () { return call('bridge', 'BtStop', [], null); },
    btOpenSettings: function () { return call('bridge', 'BtOpenSettings', [], null); },
    httpPost: function (id, url, headers, body) {
      pendingHttp[String(id)] = null;
      var obj = host('bridge');
      if (!obj) { window.__nativeHttpResult(id, -1, btoa(unescape(encodeURIComponent(JSON.stringify({ error: { message: '原生 HTTP 不可用' } }))))); return; }
      try { obj.HttpPost(String(id), String(url), String(headers || ''), String(body || '')); }
      catch (e) { window.__nativeHttpResult(id, -1, btoa(unescape(encodeURIComponent(JSON.stringify({ error: { message: String(e) } }))))); }
    },
    httpGet: function (id, url, headers) {
      var obj = host('bridge');
      if (!obj) { window.__nativeHttpResult(id, -1, btoa(unescape(encodeURIComponent(JSON.stringify({ error: { message: '原生 HTTP 不可用' } }))))); return; }
      try { obj.HttpGet(String(id), String(url), String(headers || '')); }
      catch (e) { window.__nativeHttpResult(id, -1, btoa(unescape(encodeURIComponent(JSON.stringify({ error: { message: String(e) } }))))); }
    },
    loadPrefs: function () { return call('bridge', 'LoadPrefs', [], ''); },
    savePrefs: function (json) { return call('bridge', 'SavePrefs', [String(json || '')], null); },
    // ---------- C++ 自定义算法（对应 Android 的 CustomAlgo / JNI） ----------
    // 与 APK 接口同名同签名：installCustomAlgo(name, b64) / customAlgoStatus() / customAlgoChoose(stateJson)
    installCustomAlgo: function (name, b64) { return call('bridge', 'InstallCustomAlgo', [String(name || ''), String(b64 || '')], '{\""ok\"":false,\""error\"":\""\u539f\u751f\u63a5\u53e3\u4e0d\u53ef\u7528\""}'); },
    customAlgoStatus: function () { return call('bridge', 'CustomAlgoStatus', [], '{\""loaded\"":false,\""name\"":\""\"",\""error\"":\""\u539f\u751f\u63a5\u53e3\u4e0d\u53ef\u7528\""}'); },
    customAlgoChoose: function (stateJson) { return call('bridge', 'CustomAlgoChoose', [String(stateJson || '')], '{\""status\"":-1,\""text\"":\""\"",\""error\"":\""\u539f\u751f\u63a5\u53e3\u4e0d\u53ef\u7528\""}'); },
    pickCustomAlgo: function () { return call('bridge', 'PickCustomAlgo', [], null); },
    builtinAlgoList: function () { return call('bridge', 'BuiltinAlgoList', [], '[]'); },
    builtinAlgoLoad: function (name) { return call('bridge', 'BuiltinAlgoLoad', [String(name || '')], null); },
    replayArchiveDir: function () { return call('bridge', 'ReplayArchiveDir', [], ''); },
    saveReplayArchive: function (name, content) { return call('bridge', 'SaveReplayArchive', [String(name || ''), String(content || '')], 'ERR:no native'); },
    listReplayArchives: function () { return call('bridge', 'ListReplayArchives', [], '[]'); },
    readReplayArchive: function (name) { return call('bridge', 'ReadReplayArchive', [String(name || '')], 'ERR:no native'); },
    deleteReplayArchive: function (name) { return call('bridge', 'DeleteReplayArchive', [String(name || '')], 'ERR:no native'); },
    saveReplay: function (name, content) { return call('bridge', 'SaveReplay', [String(name || ''), String(content || '')], 'ERR:no native'); },
    pickSaveFile: function (id, name, mime, content) {
      pendingFile[String(id)] = null;
      var obj = host('bridge');
      if (!obj) { window.__nativeFileResult({ id: String(id), ok: false, error: '原生文件接口不可用' }); return; }
      try { obj.PickSaveFile(String(id), String(name || ''), String(mime || ''), String(content || '')); }
      catch (e) { window.__nativeFileResult({ id: String(id), ok: false, error: String(e) }); }
    },
    pickOpenFile: function (id, mime) {
      pendingFile[String(id)] = null;
      var obj = host('bridge');
      if (!obj) { window.__nativeFileResult({ id: String(id), ok: false, error: '原生文件接口不可用' }); return; }
      try { obj.PickOpenFile(String(id), String(mime || '')); }
      catch (e) { window.__nativeFileResult({ id: String(id), ok: false, error: String(e) }); }
    },
    vibrate: function () { },
    exit: function () { return call('bridge', 'Exit', [], null); },
  };
  window.Android = api;

  // EXE 专用：多协议联机能力 + 网卡信息刷新
  window.YiganNative = {
    isExe: true,
    version: exe.version,
    protocols: ['cross', 'lan', 'usbnet', 'hotspot', 'usbdata', 'bt'],
    adapters: function (proto) {
      var raw = api.netAdapters(proto);
      try { return JSON.parse(raw); } catch (e) { return { adapters: [], preferred: [] }; }
    },
    adb: function () { try { return JSON.parse(call('bridge', 'AdbStatusJson', [], '{}')); } catch (e) { return {}; } },
    usb: function () { try { return JSON.parse(api.usbTransportStatus()); } catch (e) { return {}; } },
    openSettings: function (mode) { api.openNetworkSettings(mode); },
    openDevTools: function () { return call('bridge', 'OpenDevTools', [], null); },
    fullscreen: function () { return call('bridge', 'ToggleFullscreen', [], null); },
    dataDir: function () { return call('bridge', 'DataDir', [], ''); },
    log: function () { return call('bridge', 'LogText', [], ''); },
  };
})();";
}
