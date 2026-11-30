using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Yigan;

/// <summary>
/// 浏览器版本地服务。
///
/// 为什么需要它：浏览器里的 fetch 受同源策略(CORS)限制，无法直接请求
/// 安卓主机 http://192.168.x.x:8765/sync。所以由本进程做代理：
/// 页面把请求发到 http://127.0.0.1:&lt;port&gt;/proxy（同源，无 CORS 问题），
/// 本进程再代为访问真实地址，把状态码和响应体原样返回。
///
/// 同时它也是静态文件服务器，把 web/ 资源提供给浏览器。
/// </summary>
public sealed class WebHost
{
    private TcpListener _listener;
    private Thread _accept;
    private volatile bool _running;
    private string _webRoot;
    private int _port;
    private string _version;

    /// <summary>由主程序注入的能力提供者（局域网开服、发现、设置存取）。</summary>
    public Func<string, string, string, string> ApiHandler;

    public int Port => _port;

    public string Start(string webRoot, int requestedPort = 0, string version = "")
    {
        _webRoot = webRoot;
        _version = version;
        var l = new TcpListener(IPAddress.Loopback, requestedPort);
        l.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        l.Start(64);
        _listener = l;
        _port = ((IPEndPoint)l.LocalEndpoint).Port;
        _running = true;
        _accept = new Thread(AcceptLoop) { IsBackground = true, Name = "yiganweb-accept" };
        _accept.Start();
        return "{\"ok\":true,\"port\":" + _port + "}";
    }

    public void Stop()
    {
        _running = false;
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    private void AcceptLoop()
    {
        while (_running)
        {
            TcpClient c;
            try { c = _listener.AcceptTcpClient(); }
            catch { if (!_running) break; continue; }
            _ = Task.Run(() => Handle(c));
        }
    }

    private async Task Handle(TcpClient client)
    {
        try
        {
            using var _ = client;
            client.NoDelay = true;
            using var stream = client.GetStream();
            var req = await ReadRequestAsync(stream);
            if (req == null) return;

            if (req.Method == "OPTIONS")
            {
                // 预检：允许本机页面跨到本服务的任何路径
                await WriteResponseAsync(stream, 204, "text/plain", "", extraHeaders: CorsHeaders());
                return;
            }

            var path = req.Path;
            if (path.StartsWith("/proxy", StringComparison.OrdinalIgnoreCase))
            {
                await HandleProxyAsync(stream, req);
                return;
            }
            if (path.StartsWith("/bridge.js", StringComparison.OrdinalIgnoreCase))
            {
                // 注入脚本：给浏览器模式补上 window.Android
                var js = BrowserBridge.Script(_port, _version ?? "");
                await WriteResponseAsync(stream, 200, "application/javascript; charset=utf-8", js,
                    new Dictionary<string, string> { ["Cache-Control"] = "no-store" });
                return;
            }
            if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                await HandleApiAsync(stream, req);
                return;
            }

            await ServeStaticAsync(stream, path);
        }
        catch { }
    }

    // ---------- API（浏览器模式的原生能力） ----------

    private async Task HandleApiAsync(Stream stream, HttpRequest req)
    {
        string result;
        try
        {
            result = ApiHandler?.Invoke(req.Method, req.Path, req.Body) ?? "{\"ok\":false,\"error\":\"无处理器\"}";
        }
        catch (Exception e)
        {
            result = "{\"ok\":false,\"error\":" + Json.Str(e.Message) + "}";
        }
        await WriteResponseAsync(stream, 200, "application/json; charset=utf-8", result, CorsHeaders());
    }

    // ---------- 代理 ----------

    private async Task HandleProxyAsync(Stream stream, HttpRequest req)
    {
        // 目标地址放在 X-Target 头里；方法和 body 原样转发
        string target = req.Headers.TryGetValue("x-target", out var t) ? t : null;
        if (string.IsNullOrEmpty(target))
        {
            await WriteResponseAsync(stream, 400, "application/json",
                "{\"ok\":false,\"error\":\"缺少 X-Target\"}", CorsHeaders());
            return;
        }

        int status = -1;
        string text;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var msg = new HttpRequestMessage(
                req.Method == "POST" ? HttpMethod.Post : HttpMethod.Get, target);

            // 转发内容类型
            if (req.Headers.TryGetValue("content-type", out var ct) && !string.IsNullOrEmpty(ct))
                msg.Content = new StringContent(req.Body ?? "", Encoding.UTF8, ct);
            else if (req.Method == "POST")
                msg.Content = new StringContent(req.Body ?? "", Encoding.UTF8, "application/json");

            using var resp = await http.SendAsync(msg);
            status = (int)resp.StatusCode;
            text = await resp.Content.ReadAsStringAsync();
        }
        catch (Exception e)
        {
            text = "{\"ok\":false,\"error\":" + Json.Str(e.Message) + "}";
        }

        var body = "{\"status\":" + status + ",\"text\":" + Json.Str(text ?? "") + "}";
        await WriteResponseAsync(stream, 200, "application/json", body, CorsHeaders());
    }

    // ---------- 静态文件 ----------

    private async Task ServeStaticAsync(Stream stream, string path)
    {
        if (path == "/" || path.Length == 0) path = "/index.html";
        path = path.Split('?')[0].Split('#')[0];
        var name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(name)) name = "index.html";

        var full = Path.Combine(_webRoot ?? ".", name);
        if (!File.Exists(full))
        {
            await WriteResponseAsync(stream, 404, "text/plain", "not found");
            return;
        }

        var mime = name switch
        {
            "index.html" => "text/html; charset=utf-8",
            "game.js" => "application/javascript; charset=utf-8",
            "style.css" => "text/css; charset=utf-8",
            "peerjs.min.js" => "application/javascript; charset=utf-8",
            "icon.png" => "image/png",
            _ => "application/octet-stream",
        };

        byte[] bytes;
        if (name.Equals("index.html", StringComparison.OrdinalIgnoreCase))
        {
            // 在 <head> 最前面注入桥接脚本：必须早于 game.js 执行，
            // 这样 game.js 跑起来时 window.Android 已经存在，联机逻辑才走原生分支。
            var html = File.ReadAllText(full, Encoding.UTF8);
            var inject = "<script src=\"/bridge.js\"></script>";
            var idx = html.IndexOf("<head>", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) html = html.Insert(idx + 6, inject);
            else html = inject + html;
            bytes = Encoding.UTF8.GetBytes(html);
        }
        else
        {
            bytes = File.ReadAllBytes(full);
        }

        await WriteResponseAsync(stream, 200, mime, bytes, new Dictionary<string, string>
        {
            ["Cache-Control"] = "no-store",
        });
    }

    // ---------- HTTP 基础 ----------

    private sealed class HttpRequest
    {
        public string Method = "GET";
        public string Path = "/";
        public Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
        public string Body = "";
    }

    private static async Task<HttpRequest> ReadRequestAsync(NetworkStream stream)
    {
        var buf = new List<byte>(4096);
        var one = new byte[1];
        // 读头部直到 \r\n\r\n
        while (true)
        {
            int n;
            try { n = await stream.ReadAsync(one, 0, 1); } catch { return null; }
            if (n <= 0) return null;
            buf.Add(one[0]);
            int c = buf.Count;
            if (c >= 4 && buf[c - 4] == 13 && buf[c - 3] == 10 && buf[c - 2] == 13 && buf[c - 1] == 10)
                break;
            if (c > 64 * 1024) return null;
        }

        var head = Encoding.UTF8.GetString(buf.ToArray());
        var lines = head.Split("\r\n");
        if (lines.Length == 0) return null;
        var parts = lines[0].Split(' ');
        var req = new HttpRequest();
        if (parts.Length >= 2) { req.Method = parts[0].ToUpperInvariant(); req.Path = parts[1]; }
        for (int i = 1; i < lines.Length; i++)
        {
            var idx = lines[i].IndexOf(':');
            if (idx <= 0) continue;
            var k = lines[i].Substring(0, idx).Trim();
            var v = lines[i].Substring(idx + 1).Trim();
            req.Headers[k] = v;
        }

        int len = 0;
        if (req.Headers.TryGetValue("content-length", out var cl)) int.TryParse(cl, out len);
        if (len > 0)
        {
            var body = new byte[len];
            int read = 0;
            while (read < len)
            {
                int n;
                try { n = await stream.ReadAsync(body, read, len - read); } catch { break; }
                if (n <= 0) break;
                read += n;
            }
            req.Body = Encoding.UTF8.GetString(body, 0, read);
        }
        return req;
    }

    private static Dictionary<string, string> CorsHeaders() => new()
    {
        ["Access-Control-Allow-Origin"] = "*",
        ["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS",
        ["Access-Control-Allow-Headers"] = "*",
        ["Access-Control-Max-Age"] = "600",
    };

    private static async Task WriteResponseAsync(Stream stream, int status, string mime, string body,
        Dictionary<string, string> extraHeaders = null)
    {
        await WriteResponseAsync(stream, status, mime, Encoding.UTF8.GetBytes(body ?? ""), extraHeaders);
    }

    private static async Task WriteResponseAsync(Stream stream, int status, string mime, byte[] body,
        Dictionary<string, string> extraHeaders = null)
    {
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(StatusText(status)).Append("\r\n");
        sb.Append("Content-Type: ").Append(mime).Append("\r\n");
        sb.Append("Content-Length: ").Append(body?.Length ?? 0).Append("\r\n");
        sb.Append("Connection: close\r\n");
        if (extraHeaders != null)
        {
            foreach (var kv in extraHeaders) sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
        }
        sb.Append("\r\n");
        var head = Encoding.UTF8.GetBytes(sb.ToString());
        try
        {
            await stream.WriteAsync(head, 0, head.Length);
            if (body != null && body.Length > 0) await stream.WriteAsync(body, 0, body.Length);
            await stream.FlushAsync();
        }
        catch { }
    }

    private static string StatusText(int s) => s switch
    {
        200 => "OK", 204 => "No Content", 400 => "Bad Request",
        404 => "Not Found", 413 => "Payload Too Large", 500 => "Internal Server Error",
        _ => "OK",
    };
}
