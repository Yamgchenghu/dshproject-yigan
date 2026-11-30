using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Yigan;

/// <summary>
/// 暴露给页面的原生对象（window.chrome.webview.hostObjects.sync.bridge）。
/// 方法集合与 APK 的 Bridge 一一对应，另外增加网卡探测 / ADB 隧道 / 窗口控制。
/// </summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.AutoDual)]
public sealed class Bridge
{
    private readonly MainWindow _win;
    private readonly LanHost _lan = new LanHost();
    private readonly UsbTunnel _usb;
    private readonly HttpClient _http;
    private readonly StringBuilder _log = new StringBuilder();
    private Action<string> _sink;

    /// <summary>原生 → 页面的脚本注入通道（由 MainWindow 设置）。</summary>
    public void SetSink(Action<string> sink) => _sink = sink;

    public Bridge(MainWindow win)
    {
        _win = win;
        _lan.WebRoot = WebAssets.Prepare();
        _usb = new UsbTunnel(msg => Log(msg));
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 6,
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(120) };
    }

    // ---------- 基础信息 ----------
    public string GetVersion() => Program.ExeVersion;
    public string DataDir() => Paths.DataDir;
    public string LogText() { lock (_log) return _log.ToString(); }
    public string NetInfoJson(string proto) => NetInfo.AdaptersJson(proto ?? "");
    public string NetAdapters(string proto) => NetInfo.AdaptersJson(proto ?? "");
    public string AdbStatusJson() => _usb.StatusJson();
    public string UsbStatusJson() => _usb.StatusJson();

    private void Log(string msg)
    {
        lock (_log)
        {
            _log.Append(DateTime.Now.ToString("HH:mm:ss")).Append(' ').Append(msg).Append('\n');
            if (_log.Length > 20000) _log.Remove(0, _log.Length - 16000);
        }
    }

    // ---------- 局域网 HTTP 中继（与 APK LanHost 等价） ----------
    public string LanStart(int port) => _lan.Start(port <= 0 ? 8765 : port);
    public string LanPoll() => _lan.Poll();
    public void LanReply(string id, string body) => _lan.Reply(id, body);
    public void LanStop() => _lan.Stop();
    public string LanStatus() => _lan.Status();

    /// <summary>局域网自动发现（与 APK discoverHost 一致），结果异步回调 __nativeDiscoveryResult。</summary>
    public string DiscoverHost()
    {
        return Discovery.Start((ok, ip, port, error) =>
        {
            _sink?.Invoke("window.__nativeDiscoveryResult&&window.__nativeDiscoveryResult(" +
                (ok ? "true" : "false") + "," + Json.Str(ip ?? "") + "," + port + "," + Json.Str(error ?? "") + ");");
        });
    }

    // ---------- 网络设置 / 窗口 ----------
    public void OpenNetworkSettings(string mode)
    {
        try
        {
            string uri = (mode ?? "").ToLowerInvariant() switch
            {
                "usb" => "ms-settings:network-usb",
                "hotspot" => "ms-settings:network-mobilehotspot",
                "bluetooth" => "ms-settings:bluetooth",
                _ => "ms-settings:network",
            };
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log("open settings failed: " + e.Message);
        }
    }

    public void OpenDevTools() => _win.Dispatcher.BeginInvoke(new Action(() => _win.OpenDevToolsPublic()));

    public void ToggleFullscreen() => _win.Dispatcher.BeginInvoke(new Action(() => _win.ToggleFullscreenPublic()));

    public void Exit() => _win.Dispatcher.BeginInvoke(new Action(() => Application.Current.Shutdown(0)));

    // ---------- USB-C 数据通道（ADB 隧道） ----------
    public string UsbTransportInit(string role)
    {
        try { return _usb.Init(role ?? "", _lan.Port); }
        catch (Exception e) { return "{\"ok\":false,\"error\":" + Json.Str(e.Message) + "}"; }
    }

    public string UsbTransportStatus() => _usb.StatusJson();
    public string UsbTransportPoll() => "[]";
    public void UsbTransportSend(string data) { _usb.Send(data); }
    public void UsbTransportStop() => _usb.Stop();

    // ---------- 经典蓝牙 RFCOMM（与 APK 同帧格式，可互通） ----------
    public string BtStatus() => BtTunnel.StatusJson();
    public string BtBonded() => BtTunnel.BondedJson();
    public string BtHostStart() => BtTunnel.HostStart();
    public string BtConnect(string address) => BtTunnel.Connect(address ?? "");
    public string BtPoll() => BtTunnel.Poll();
    public void BtReply(string id, string body) => BtTunnel.Reply(id ?? "", body ?? "{}");
    public void BtRequest(string id, string body) => BtTunnel.Request(id ?? "", body ?? "{}");
    public void BtStop() => BtTunnel.Stop();
    public void BtOpenSettings() => OpenNetworkSettings("bt");

    // ---------- HTTP 代理（API 调用，绕过浏览器 CORS） ----------
    public void HttpPost(string id, string url, string headers, string body)
    {
        Task.Run(async () =>
        {
            int status = -1;
            string text;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Content = new StringContent(body ?? "", Encoding.UTF8, "application/json");
                ApplyHeaders(req, headers);
                using var res = await _http.SendAsync(req).ConfigureAwait(false);
                status = (int)res.StatusCode;
                text = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                status = -1;
                text = "{\"error\":{\"message\":" + Json.Str(e.Message ?? "network") + "}}";
            }
            _win.PostJson("__nativeHttpResult", "[" + Json.Str(id) + "," + status + "," + Json.Str(Convert.ToBase64String(Encoding.UTF8.GetBytes(text))) + "]");
        });
    }

    public void HttpGet(string id, string url, string headers)
    {
        Task.Run(async () =>
        {
            int status = -1;
            string text;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                ApplyHeaders(req, headers);
                using var res = await _http.SendAsync(req).ConfigureAwait(false);
                status = (int)res.StatusCode;
                text = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                status = -1;
                text = "{\"error\":{\"message\":" + Json.Str(e.Message ?? "network") + "}}";
            }
            _win.PostJson("__nativeHttpResult", "[" + Json.Str(id) + "," + status + "," + Json.Str(Convert.ToBase64String(Encoding.UTF8.GetBytes(text))) + "]");
        });
    }

    private static void ApplyHeaders(HttpRequestMessage req, string headers)
    {
        req.Headers.TryAddWithoutValidation("User-Agent", "YiganQingtai/1.0 Windows");
        req.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip, deflate");
        if (string.IsNullOrEmpty(headers)) return;
        foreach (var line in headers.Split('\n'))
        {
            int i = line.IndexOf(':');
            if (i <= 0) continue;
            string k = line.Substring(0, i).Trim();
            string v = line.Substring(i + 1).Trim();
            if (k.Length == 0 || v.Length == 0) continue;
            if (k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                if (req.Content != null)
                {
                    req.Content.Headers.Remove("Content-Type");
                    req.Content.Headers.TryAddWithoutValidation("Content-Type", v);
                }
                continue;
            }
            req.Headers.TryAddWithoutValidation(k, v);
        }
    }

    // ---------- 设置 ----------
    public string LoadPrefs()
    {
        try
        {
            var f = Paths.PrefsFile;
            if (!File.Exists(f)) return "";
            return File.ReadAllText(f, Encoding.UTF8);
        }
        catch { return ""; }
    }

    public void SavePrefs(string json)
    {
        try
        {
            File.WriteAllText(Paths.PrefsFile, json ?? "", new UTF8Encoding(false));
        }
        catch { }
    }

    // ---------- 回放存档 ----------
    public string ReplayArchiveDir() => Paths.ReplayDir;

    private static string SafeName(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in (name ?? "replay.json"))
        {
            if (char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-') sb.Append(c);
            else sb.Append('_');
        }
        var safe = sb.ToString();
        if (safe.Length == 0) safe = "replay";
        if (!safe.ToLowerInvariant().EndsWith(".json")) safe += ".json";
        return safe;
    }

    private static void PruneReplayDir(string dir)
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-30);
            foreach (var f in Directory.GetFiles(dir, "*.json"))
            {
                if (File.GetLastWriteTimeUtc(f) < cutoff) File.Delete(f);
            }
        }
        catch { }
    }

    public string SaveReplayArchive(string name, string content)
    {
        try
        {
            var dir = Paths.ReplayDir;
            PruneReplayDir(dir);
            var file = Path.Combine(dir, SafeName(name));
            File.WriteAllText(file, content ?? "", new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            return file;
        }
        catch (Exception e) { return "ERR:" + e.Message; }
    }

    public string ListReplayArchives()
    {
        var sb = new StringBuilder("[");
        try
        {
            var dir = Paths.ReplayDir;
            PruneReplayDir(dir);
            var files = Directory.GetFiles(dir, "*.json");
            Array.Sort(files, (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
            bool first = true;
            foreach (var f in files)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"name\":").Append(Json.Str(Path.GetFileName(f)))
                  .Append(",\"size\":").Append(new FileInfo(f).Length)
                  .Append(",\"mtime\":").Append(new DateTimeOffset(File.GetLastWriteTimeUtc(f)).ToUnixTimeMilliseconds())
                  .Append('}');
            }
        }
        catch { }
        sb.Append(']');
        return sb.ToString();
    }

    public string ReadReplayArchive(string name)
    {
        try
        {
            var file = Path.Combine(Paths.ReplayDir, SafeName(name));
            if (!File.Exists(file)) return "ERR:not found";
            return File.ReadAllText(file, Encoding.UTF8);
        }
        catch (Exception e) { return "ERR:" + e.Message; }
    }

    public string DeleteReplayArchive(string name)
    {
        try
        {
            var file = Path.Combine(Paths.ReplayDir, SafeName(name));
            if (File.Exists(file)) File.Delete(file);
            return "OK";
        }
        catch (Exception e) { return "ERR:" + e.Message; }
    }

    public string SaveReplay(string name, string content)
    {
        try
        {
            var dir = Path.Combine(Paths.DataDir, "replays");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, SafeName(name));
            File.WriteAllText(file, content ?? "", new UTF8Encoding(false));
            return file;
        }
        catch (Exception e) { return "ERR:" + e.Message; }
    }

    // ---------- 文件选择 ----------
    public void PickSaveFile(string id, string name, string mime, string content)
    {
        _win.Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "保存文件",
                    FileName = string.IsNullOrEmpty(name) ? "yigan-replay.json" : name,
                    Filter = FilterOf(name, mime),
                    AddExtension = true,
                    OverwritePrompt = true,
                };
                bool ok = dlg.ShowDialog(_win) == true;
                if (!ok)
                {
                    _win.PostFileResult(id, false, "", null, "已取消");
                    return;
                }
                var bytes = Encoding.UTF8.GetBytes(content ?? "");
                File.WriteAllBytes(dlg.FileName, bytes);
                _win.PostFileResult(id, true, Path.GetFileName(dlg.FileName), bytes, "");
            }
            catch (Exception e)
            {
                _win.PostFileResult(id, false, "", null, e.Message);
            }
        }));
    }

    // ---------- C++ 自定义算法（与 Android CustomAlgo 接口对齐） ----------
    // Android 用 .so + JNI；Windows 用 .dll + 导出函数 nativeChoose。
    // 接口名保持一致，game.js 无需改动。

    /// <summary>载入插件：name 为显示名，b64 为 DLL 的 Base64 内容。</summary>
    public string InstallCustomAlgo(string name, string b64)
    {
        try
        {
            if (string.IsNullOrEmpty(b64))
                return "{\"ok\":false,\"error\":\"没有收到文件内容\"}";

            byte[] data;
            try { data = Convert.FromBase64String(b64); }
            catch { return "{\"ok\":false,\"error\":\"文件内容解码失败\"}"; }

            if (data.Length < 1024)
                return "{\"ok\":false,\"error\":\"文件太小，不是有效的 DLL\"}";

            Directory.CreateDirectory(CustomAlgo.PluginDir);
            var target = CustomAlgo.PluginPath;
            File.WriteAllBytes(target, data);

            return CustomAlgo.Load(target, name ?? "");
        }
        catch (Exception e)
        {
            return "{\"ok\":false,\"error\":" + Json.Str(e.Message) + "}";
        }
    }

    /// <summary>查询插件状态；若磁盘上已有插件则自动载入（与 Android 行为一致）。</summary>
    public string CustomAlgoStatus()
    {
        try
        {
            if (!CustomAlgo.IsLoaded && File.Exists(CustomAlgo.PluginPath))
                CustomAlgo.Load(CustomAlgo.PluginPath, "C++ 算法");
        }
        catch { }
        return CustomAlgo.Status();
    }

    /// <summary>调用插件决策，返回插件给出的 JSON。</summary>
    public string CustomAlgoChoose(string stateJson) => CustomAlgo.Choose(stateJson);

    // ---------- 内置算法（对抗赛优胜作品，打包在 EXE 里） ----------

    /// <summary>列出内置算法。</summary>
    public string BuiltinAlgoList() => CustomAlgo.BuiltinListJson();

    /// <summary>加载内置算法。name 为空时加载默认的 deepseek。</summary>
    public string BuiltinAlgoLoad(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) name = "deepseek";
        return CustomAlgo.LoadBuiltin(name.Trim());
    }

    /// <summary>选择插件文件（.dll）并载入，结果经 __nativeFileResult 回传。</summary>
    public void PickCustomAlgo()
    {
        _win.Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "选择 C++ 算法插件（.dll）",
                    Filter = "算法插件 (*.dll)|*.dll|所有文件 (*.*)|*.*",
                    CheckFileExists = true,
                };
                if (dlg.ShowDialog(_win) != true) return;

                var bytes = File.ReadAllBytes(dlg.FileName);
                var b64 = Convert.ToBase64String(bytes);
                var name = Path.GetFileName(dlg.FileName);
                // 复用 JS 侧的安装入口，保证行为与 Android 一致
                _win.PostScript("try{window.__nativeCustomAlgoPicked&&window.__nativeCustomAlgoPicked("
                    + Json.Str(name) + "," + Json.Str(b64) + ");}catch(e){}");
            }
            catch (Exception e)
            {
                Log("选择算法插件失败：" + e.Message);
            }
        }));
    }
    public void PickOpenFile(string id, string mime)
    {
        _win.Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "打开文件",
                    Filter = FilterOf("", mime),
                    CheckFileExists = true,
                };
                if (dlg.ShowDialog(_win) != true)
                {
                    _win.PostFileResult(id, false, "", null, "已取消");
                    return;
                }
                var bytes = File.ReadAllBytes(dlg.FileName);
                _win.PostFileResult(id, true, Path.GetFileName(dlg.FileName), bytes, "");
            }
            catch (Exception e)
            {
                _win.PostFileResult(id, false, "", null, e.Message);
            }
        }));
    }

    private static string FilterOf(string name, string mime)
    {
        string ext = (Path.GetExtension(name ?? "") ?? "").ToLowerInvariant();
        if (ext == ".json") return "JSON 文件|*.json|所有文件|*.*";
        if (ext == ".yigan") return "一杆清台存档|*.yigan|所有文件|*.*";
        if (ext == ".txt") return "文本文件|*.txt|所有文件|*.*";
        if (!string.IsNullOrEmpty(mime) && mime.Contains("json")) return "JSON 文件|*.json|所有文件|*.*";
        return "所有文件|*.*";
    }

    public void Shutdown()
    {
        try { _lan.Stop(); } catch { }
        try { _usb.Stop(); } catch { }
        try { _http.Dispose(); } catch { }
    }
}
