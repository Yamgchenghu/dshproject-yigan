using System;
using System.Text;

namespace Yigan;

/// <summary>
/// 浏览器模式下注入到页面里的桥接脚本。
///
/// 浏览器里没有 window.Android，游戏会退回纯网页模式（丢功能）。
/// 这里用本地服务把它补回来：
///   - httpPost / httpGet  → 走 /proxy 由本进程代发，绕开 CORS
///   - lanStart / lanPoll / lanReply / lanStop → 走 /api/lan*
///   - discoverHost → 走 /api/discover
///   - loadPrefs / savePrefs → 走 /api/prefs
///
/// 注入时机是页面最前面，保证 game.js 执行时 window.Android 已经存在。
/// </summary>
public static class BrowserBridge
{
    /// <summary>浏览器模式无法加载本机 DLL，统一用这条说明。</summary>
    private const string BrowserNoAlgo = "浏览器模式不支持 C++ 算法";
    /// <summary>生成桥接脚本。bridgePort 是本地服务端口。</summary>
    public static string Script(int bridgePort, string version)
    {
        var sb = new StringBuilder();
        sb.Append("(function(){\n");
        sb.Append("'use strict';\n");
        sb.Append("var B = 'http://127.0.0.1:").Append(bridgePort).Append("';\n");
        sb.Append("var VER = ").Append(Json.Str(version)).Append(";\n");

        // 注意：下面这段是 JavaScript，用普通 C# 字符串拼接，
        // 避免逐字字符串里双引号转义容易出错的问题。
        sb.Append("var EMPTY = '{\"status\":-1,\"text\":\"\"}';\n");
        sb.Append(@"
function call(method, path, body, cb) {
  var x = new XMLHttpRequest();
  x.open(method, B + path, true);
  x.timeout = 35000;
  if (body !== undefined && body !== null) x.setRequestHeader('Content-Type', 'application/json');
  x.onload = function() { if (cb) { try { cb(x.responseText); } catch (e) {} } };
  x.onerror = function() { if (cb) { try { cb(''); } catch (e) {} } };
  x.ontimeout = function() { if (cb) { try { cb(''); } catch (e) {} } };
  try { x.send(body === undefined ? null : body); } catch (e) { if (cb) cb(''); }
}

function syncCall(method, path, body) {
  try {
    var x = new XMLHttpRequest();
    x.open(method, B + path, false);
    if (body !== undefined && body !== null) x.setRequestHeader('Content-Type', 'application/json');
    x.send(body === undefined ? null : body);
    return x.responseText || '';
  } catch (e) { return ''; }
}

function deliverHttp(id, text) {
  if (!window.__nativeHttpResult) return;
  var out = EMPTY;
  try {
    var d = JSON.parse(text || EMPTY);
    out = JSON.stringify({ status: d.status, text: d.text });
  } catch (e) {}
  try { window.__nativeHttpResult(id, out); } catch (e) {}
}

var Android = {};
Android.__browserMode = true;

/* ---------- 局域网 HTTP 代理（绕开 CORS） ---------- */
Android.httpPost = function(id, url, headers, body) {
  call('POST', '/proxy', JSON.stringify({ target: url, headers: headers || '', body: body || '' }),
       function(text) { deliverHttp(id, text); });
};
Android.httpGet = function(id, url, headers) {
  call('POST', '/proxy', JSON.stringify({ target: url, headers: headers || '', body: '' }),
       function(text) { deliverHttp(id, text); });
};

/* ---------- 局域网开服 ---------- */
Android.lanStart = function(port) { return syncCall('POST', '/api/lan/start', JSON.stringify({ port: port || 8765 })); };
Android.lanPoll = function() { return syncCall('GET', '/api/lan/poll'); };
Android.lanReply = function(id, body) { call('POST', '/api/lan/reply', JSON.stringify({ id: id, body: body || '' })); };
Android.lanStop = function() { call('POST', '/api/lan/stop', '{}'); };
Android.lanStatus = function() { return syncCall('GET', '/api/lan/status'); };

/* ---------- 自动发现 ---------- */
Android.discoverHost = function() { return syncCall('POST', '/api/discover', '{}'); };

/* ---------- 设置存取 ---------- */
Android.loadPrefs = function() { return syncCall('GET', '/api/prefs'); };
Android.savePrefs = function(raw) { call('POST', '/api/prefs', JSON.stringify({ raw: raw || '' })); };
// C++ 自定义算法在浏览器模式下不可用：浏览器沙箱里没法 LoadLibrary 加载本机 DLL。
// 保留同名函数，返回明确的「不可用」状态，避免页面调用时抛 TypeError。
Android.installCustomAlgo = function(name, b64) { return '{""ok"":false,""error"":""' + BrowserNoAlgo + '""}'; };
Android.customAlgoStatus = function() { return '{""loaded"":false,""name"":"""",""error"":""' + BrowserNoAlgo + '""}'; };
Android.customAlgoChoose = function(stateJson) { return '{""status"":-1,""text"":"""",""error"":""' + BrowserNoAlgo + '""}'; };
Android.pickCustomAlgo = function() { };

/* ---------- 版本 / 平台 ---------- */
Android.getVersion = function() { return VER; };

/* ---------- 浏览器里没有的能力：置空，让 game.js 走降级分支 ---------- */
Android.vibrate = function() {};
Android.exit = function() { try { window.close(); } catch (e) {} };
Android.btHostStart = null;
Android.btConnect = null;
Android.usbTransportInit = null;
Android.adbUsbStart = null;
Android.pickOpenFile = null;
Android.pickSaveFile = null;
Android.openNetworkSettings = function() {};
Android.startLocalOnlyHotspot = null;

window.Android = Android;

/* 让 JS 认出这是 EXE 环境（走同一套联机逻辑） */
window.YiganNative = {
  isExe: true,
  version: VER,
  browserMode: true,
  dataDir: '',
  openSettings: function() {},
  openDevTools: function() {},
  fullscreen: function() {},
  log: function() {},
  protocols: function() { return ['cross', 'lan']; }
};
");

        sb.Append("})();\n");
        return sb.ToString();
    }
}
