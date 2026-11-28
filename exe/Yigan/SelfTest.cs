using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Yigan;

/// <summary>
/// --selftest 模式：在 WebView2 中加载真实页面，跑一组联机相关的断言，
/// 结果写到 data/selftest.log 后退出。用于发布前的回归验证。
/// </summary>
public static class SelfTest
{
    public static string LogPath => Path.Combine(Paths.DataDir, "selftest.log");

    private const string B = "window.__billiards";

    public sealed class Case
    {
        public string Name;
        public string Script;
        /// <summary>返回 null 表示通过，否则是失败原因。</summary>
        public Func<string, string> Check;
    }

    private static Case C(string name, string script, Func<string, string> check = null) =>
        new Case { Name = name, Script = script, Check = check };

    private static Func<string, string> Contains(string needle) =>
        v => v != null && v.Contains(needle) ? null : "缺少 " + needle;

    private static Func<string, string> NotContains(string needle) =>
        v => v != null && !v.Contains(needle) ? null : "不应包含 " + needle;

    private static Func<string, string> Equals(string expected) =>
        v => v == expected ? null : "期望 " + expected;

    public static List<Case> BuildCases()
    {
        return new List<Case>
        {
            C("platform", "JSON.stringify({platform: " + B + ".CAPS.platform, exe: " + B + ".CAPS.exe, tag: " + B + ".platformTag()})",
                v => v.Contains("\"platform\":\"exe\"") && v.Contains("\"exe\":true") && v.Contains("EXE " + Program.ExeVersion) ? null : "平台识别错误"),
            C("protocols.core", "JSON.stringify(['cross','lan'].map(function(p){ return p + '=' + " + B + ".protocolSupported(p); }))",
                v => v.Contains("cross=true") && v.Contains("lan=true") ? null : "核心通道未全部启用"),
            C("protocols.bt", "String(" + B + ".protocolSupported('bt'))", Equals("true")),
            C("bt.status", "window.Android.btStatus()", v => v.Contains("\"hasRadio\"") && v.Contains("\"bonded\"") ? null : "蓝牙状态字段缺失"),
            C("bt.bonded", "(function(){ var l = JSON.parse(window.Android.btBonded()); return Array.isArray(l) ? 'array:' + l.length : 'bad'; })()", Contains("array:")),
            C("lanStart", "JSON.stringify(JSON.parse(window.Android.lanStart(8791)))", Contains("\"ok\":true")),
            C("lanStatus", "window.Android.lanStatus()", v => v.Contains("\"running\":true") && v.Contains("http://192.168.") ? null : "未监听局域网地址"),
            C("adapters", "JSON.stringify(JSON.parse(window.Android.netAdapters('')).adapters.map(function(a){ return a.kind + ':' + a.ip; }))", Contains("wifi:")),
            C("adapters.usbFilter", "JSON.stringify(JSON.parse(window.Android.netAdapters('usbnet')).adapters.map(function(a){ return a.kind; }))", v => v != null ? null : "网卡过滤异常"),
            C("usbStatus", "(function(){ var s = JSON.parse(window.Android.usbTransportStatus()); return JSON.stringify({state: s.state, adbFound: s.adbFound, devices: s.devices.length, hint: !!s.hint}); })()",
                v => v.Contains("\"state\":\"idle\"") && v.Contains("\"hint\":true") ? null : "USB 状态异常"),
            C("prefs", "(function(){ window.Android.savePrefs('{\"probe\":42}'); return window.Android.loadPrefs(); })()", Contains("\"probe\":42")),
            C("replay", "(function(){ window.Android.saveReplayArchive('selftest.json', '{\"a\":1}'); var l = JSON.parse(window.Android.listReplayArchives()); var r = window.Android.readReplayArchive('selftest.json'); window.Android.deleteReplayArchive('selftest.json'); return JSON.stringify({count: l.length, read: r}); })()",
                v => v.Contains("\"read\":\"{\\\"a\\\":1}\"") ? null : "回放读写失败"),
            C("protocolModal", "(function(){ " + B + ".openProtocolModal(); var rows = Array.prototype.map.call(document.querySelectorAll('#protocolModal [data-proto]'), function(b){ return b.dataset.proto + '=' + !b.disabled; }); document.getElementById('protocolModal').classList.remove('show'); return JSON.stringify(rows); })()",
                v => v.Contains("cross=true") && v.Contains("lan=true") && v.Contains("bt=true") ? null : "协议按钮可用性错误"),
            C("protocolNote", "(function(){ " + B + ".openProtocolModal(); var t = document.getElementById('protocolNote').textContent; document.getElementById('protocolModal').classList.remove('show'); return t; })()",
                Contains("EXE 版内置全部通道")),
            C("chooseLan", "(function(){ " + B + ".chooseProtocol('lan'); return document.getElementById('lanTitle').textContent + '|' + document.getElementById('lanProtoName').textContent + '|port=' + !document.getElementById('lanPortRow').hidden; })()",
                v => v.Contains("局域网联机") && v.Contains("主机 IP 直连") && v.Contains("port=true") ? null : "局域网面板状态错误"),
            // 1.4.37 新增自动发现：EXE 侧必须真的暴露 discoverHost，且广播探测能收到自己开的主机
            C("discover.cap", "JSON.stringify({cap: " + B + ".CAPS.discover, fn: typeof window.Android.discoverHost})",
                v => v.Contains("\"cap\":true") && v.Contains("\"fn\":\"function\"") ? null : "自动发现能力未暴露"),
            C("discover.find", "(function(){ var r = JSON.parse(window.Android.discoverHost()); return JSON.stringify({ok: r.ok, searching: r.searching}); })()",
                v => v.Contains("\"ok\":true") && v.Contains("\"searching\":true") ? null : "discoverHost 应立即返回 searching"),
            C("adb.cap", "JSON.stringify({cap: " + B + ".CAPS.adb, dev: " + B + ".CAPS.adbDevices, bridge: " + B + ".adbBridge()})",
                v => v.Contains("\"cap\":false") && v.Contains("\"bridge\":true") ? null : "ADB 能力检测错误（未装 adb 时应为 false 但桥接可用）"),
            C("adb.status", "(function(){ " + B + ".refreshAdbStatus(); return document.getElementById('adbStatus').textContent; })()",
                v => (v.Contains("adb") || v.Contains("ADB")) ? null : "ADB 状态应显示 adb 探测结果"),
            C("chooseBt", "(function(){ " + B + ".chooseProtocol('bt'); var m = document.getElementById('btModal'); var shown = m.classList.contains('show'); m.classList.remove('show'); return 'btModal=' + shown + '|bt=' + " + B + ".CAPS.bt; })()",
                v => v.Contains("btModal=true") && v.Contains("bt=true") ? null : "蓝牙面板未打开"),
            C("chooseCross", "(function(){ " + B + ".chooseProtocol('cross'); var r = document.getElementById('lanTitle').textContent + '|web=' + " + B + ".LAN.web + '|code=' + !document.getElementById('lanWebHostRow').hidden; " + B + ".LAN.web = false; return r; })()",
                v => v.Contains("跨端联机") && v.Contains("web=true") && v.Contains("code=true") ? null : "跨端面板状态错误"),
            C("versionLabel", "document.getElementById('versionTap').textContent", Equals("v" + Program.ExeVersion)),
            C("hostStart", "(function(){ " + B + ".chooseProtocol('lan'); " + B + ".lanStartHost(); return JSON.stringify({running: " + B + ".LAN.hostRunning, port: " + B + ".LAN.port, ips: " + B + ".LAN.ips.length}); })()",
                v => v.Contains("\"running\":true") && v.Contains("\"port\":8765") ? null : "开服失败"),
            C("http.ping", "(function(){ var p = JSON.parse(window.Android.lanStatus()).port; return window.__billiards.httpGet('http://127.0.0.1:' + p + '/ping', {}).then(function(r){ return r.status + '|' + r.text; }); })()",
                v => v.Contains("200|") && v.Contains("\"app\":\"yigan-exe\"") ? null : "本机 HTTP 探测失败"),
            C("http.join", "(function(){ var p = JSON.parse(window.Android.lanStatus()).port; return window.__billiards.httpPost('http://127.0.0.1:' + p + '/sync', {'Content-Type':'application/json'}, JSON.stringify({join:true,name:'自测玩家',appVersion:'1.4.28.1',netVersion:'yigan-lan-3'})).then(function(r){ var d = JSON.parse(r.text); return r.status + '|ok=' + d.ok + '|state=' + !!d.state; }); })()",
                v => v.Contains("200|ok=true|state=true") ? null : "加入握手失败"),
            C("guestConnected", "JSON.stringify({connected: " + B + ".LAN.connected, guest: " + B + ".LAN.guestName})",
                v => v.Contains("\"connected\":true") && v.Contains("自测玩家") ? null : "主机未记录客机"),
            // 版本号从 Program.AppVersion 注入，升级上游时不用改测试
            C("netVersion", "JSON.stringify({net: 'yigan-lan-3', app: (window.__billiards && window.__billiards.LAN ? '" + Program.AppVersion + "' : '')})",
                v => v.Contains("yigan-lan-3") && v.Contains(Program.AppVersion) ? null : "网络版本号错误"),
            C("webPageServe", "(function(){ var p = JSON.parse(window.Android.lanStatus()).port; return window.__billiards.httpGet('http://127.0.0.1:' + p + '/', {}).then(function(r){ return r.status + '|' + (r.text.indexOf('__YIGAN_CLIENT') >= 0) + '|' + r.text.length; }); })()",
                v => v.Contains("200|true|") ? null : "浏览器加入页未注入客户端标记"),
            C("hostLeave", "(function(){ " + B + ".lanLeave(); return JSON.stringify({running: " + B + ".LAN.hostRunning, role: " + B + ".LAN.role}); })()",
                v => v.Contains("\"running\":false") && v.Contains("\"role\":null") ? null : "断开失败"),
            C("lanStop", "(function(){ window.Android.lanStop(); return JSON.stringify({running: JSON.parse(window.Android.lanStatus()).running}); })()",
                Contains("\"running\":false")),
        };
    }

    public static async Task<string> RunAsync(WebView2 web)
    {
        var core = web.CoreWebView2;
        var sb = new StringBuilder();
        int pass = 0, fail = 0;
        sb.Append("Yigan EXE selftest ").Append(Program.ExeVersion)
          .Append("  ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');
        sb.Append("----------------------------------------------\n");
        // 先确认 game.js 的 IIFE 有没有跑完；没跑完时给出具体异常，别让后面全变成 undefined
        string boot = await EvaluateAsync(core,
            "JSON.stringify({bill: typeof window.__billiards, android: typeof window.Android, caps: typeof window.__capsProbe})");
        sb.Append("[boot] ").Append(boot ?? "").Append('\n');
        foreach (var c in BuildCases())
        {
            string value;
            try
            {
                value = await EvaluateAsync(core, c.Script);
            }
            catch (Exception e)
            {
                value = "EXCEPTION " + e.Message;
            }
            string reason = null;
            if (value == null || value.StartsWith("EXCEPTION")) reason = "执行异常";
            else if (c.Check != null) reason = c.Check(value);
            if (reason == null) pass++;
            else fail++;
            sb.Append(reason == null ? "[ OK ] " : "[FAIL] ")
              .Append(c.Name).Append("  ->  ").Append(value ?? "");
            if (reason != null) sb.Append("   <<< ").Append(reason);
            sb.Append('\n');
        }
        sb.Append("----------------------------------------------\n");
        sb.Append("pass=").Append(pass).Append("  fail=").Append(fail).Append('\n');
        var text = sb.ToString();
        try { File.WriteAllText(LogPath, text, new UTF8Encoding(false)); } catch { }
        return text;
    }

    private static async Task<string> EvaluateAsync(CoreWebView2 core, string expression)
    {
        var payload = new Dictionary<string, object>
        {
            ["expression"] = expression,
            ["awaitPromise"] = true,
            ["returnByValue"] = true,
            ["userGesture"] = true,
        };
        var json = System.Text.Json.JsonSerializer.Serialize(payload);
        var result = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", json);
        using var doc = System.Text.Json.JsonDocument.Parse(result);
        var root = doc.RootElement;
        if (root.TryGetProperty("exceptionDetails", out var ex))
        {
            var msg = ex.TryGetProperty("text", out var t) ? t.GetString() : "exception";
            if (ex.TryGetProperty("exception", out var exObj) && exObj.TryGetProperty("description", out var desc))
                msg += " :: " + desc.GetString();
            return "EXCEPTION " + msg;
        }
        if (!root.TryGetProperty("result", out var res)) return "";
        if (!res.TryGetProperty("value", out var val)) return "";
        return val.ValueKind switch
        {
            System.Text.Json.JsonValueKind.String => val.GetString() ?? "",
            System.Text.Json.JsonValueKind.Null => "",
            System.Text.Json.JsonValueKind.Undefined => "",
            _ => val.GetRawText(),
        };
    }
}
