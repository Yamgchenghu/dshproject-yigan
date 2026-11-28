using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Yigan;

/// <summary>
/// 与 APK 版 LanHost.java 等价的 HTTP 中继，另外多做了两件事：
///  1) GET / 直接把 web 版页面发给浏览器，浏览器打开即作为客户端加入（“HTML 版通信”）；
///  2) GET /ping 用于探测主机是否在线。
/// POST /sync 的请求体仍然是原样 JSON，交给 JS 处理，因此与 APK 完全互通。
/// </summary>
public sealed class LanHost
{
    private readonly object _gate = new object();
    private readonly Queue<Request> _inbox = new Queue<Request>();
    private readonly Dictionary<string, Request> _waiting = new Dictionary<string, Request>();
    private TcpListener _listener;
    private Thread _acceptThread;
    private UdpClient _discovery;
    private Thread _discoveryThread;
    private int _seq;
    private int _port;
    private volatile bool _running;
    private string _webRoot;

    /// <summary>与 APK LanHost.java 一致的 UDP 发现端口与探测口令。</summary>
    public const int DiscoveryPort = 8767;
    public const string DiscoveryProbe = "YIGAN_DISCOVER";


    private sealed class Request
    {
        public string Id;
        public string Body;
        public readonly TaskCompletionSource<string> Tcs =
            new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public bool Running => _running;
    public int Port => _port;
    public string WebRoot { get => _webRoot; set => _webRoot = value; }

    public string Start(int requestedPort)
    {
        Stop();
        try
        {
            var listener = new TcpListener(IPAddress.Any, requestedPort);
            listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            listener.Start(32);
            _listener = listener;
            _port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _running = true;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "yigan-lan-accept" };
            _acceptThread.Start();
            StartDiscovery();

            var ips = NetInfo.LocalIps();
            var sb = new StringBuilder();
            sb.Append("{\"ok\":true,\"port\":").Append(_port).Append(",\"ips\":[");
            for (int i = 0; i < ips.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Json.Str(ips[i]));
            }
            sb.Append(']');
            if (ips.Count > 0) sb.Append(",\"ip\":").Append(Json.Str(ips[0]));
            sb.Append(",\"web\":true");
            sb.Append('}');
            return sb.ToString();
        }
        catch (Exception e)
        {
            Stop();
            return "{\"ok\":false,\"error\":" + Json.Str(e.Message ?? "无法开服") + "}";
        }
    }

    /// <summary>UDP 发现应答：监听 8767，收到 YIGAN_DISCOVER 就回 {"service":"yigan","port":N}。
    /// 与 APK LanHost.startDiscovery() 完全一致，因此安卓的“自动发现主机”能直接找到 EXE。</summary>
    private void StartDiscovery()
    {
        try
        {
            var udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            udp.EnableBroadcast = true;
            _discovery = udp;
            int httpPort = _port;
            _discoveryThread = new Thread(() =>
            {
                var remote = new IPEndPoint(IPAddress.Any, 0);
                while (_running)
                {
                    try
                    {
                        var data = udp.Receive(ref remote);
                        var msg = System.Text.Encoding.UTF8.GetString(data);
                        if (msg.StartsWith(DiscoveryProbe, StringComparison.Ordinal))
                        {
                            var reply = System.Text.Encoding.UTF8.GetBytes(
                                "{\"service\":\"yigan\",\"port\":" + httpPort + "}");
                            udp.Send(reply, reply.Length, remote);
                        }
                    }
                    catch
                    {
                        if (!_running) break;
                    }
                }
            })
            { IsBackground = true, Name = "yigan-lan-discovery" };
            _discoveryThread.Start();
        }
        catch
        {
            // 8767 被占用（例如另一个 EXE 已开服）时静默降级：手动输 IP 仍然可用
            _discovery = null;
            _discoveryThread = null;
        }
    }

    private void AcceptLoop()
    {
        while (_running)
        {
            TcpClient client;
            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch
            {
                if (!_running) return;
                continue;
            }
            var t = new Thread(() => Handle(client)) { IsBackground = true, Name = "yigan-lan-conn" };
            t.Start();
        }
    }

    public string Poll()
    {
        var sb = new StringBuilder("[");
        bool first = true;
        lock (_gate)
        {
            int n = 0;
            while (n < 16 && _inbox.Count > 0)
            {
                var r = _inbox.Dequeue();
                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"id\":").Append(Json.Str(r.Id)).Append(",\"body\":").Append(Json.Str(r.Body ?? "")).Append('}');
                n++;
            }
        }
        sb.Append(']');
        return sb.ToString();
    }

    public void Reply(string id, string body)
    {
        if (string.IsNullOrEmpty(id)) return;
        Request r = null;
        lock (_gate)
        {
            if (_waiting.TryGetValue(id, out r)) _waiting.Remove(id);
        }
        r?.Tcs.TrySetResult(string.IsNullOrEmpty(body) ? "{}" : body);
    }

    public void Stop()
    {
        _running = false;
        try { _listener?.Stop(); } catch { }
        _listener = null;
        try { _discovery?.Close(); } catch { }
        _discovery = null;
        _discoveryThread = null;
        List<Request> pending;
        lock (_gate)
        {
            pending = new List<Request>(_waiting.Values);
            _waiting.Clear();
            _inbox.Clear();
        }
        foreach (var r in pending) r.Tcs.TrySetResult("{\"ok\":false,\"error\":\"server stopped\"}");
        _acceptThread = null;
    }

    public string Status()
    {
        var sb = new StringBuilder();
        sb.Append("{\"running\":").Append(_running ? "true" : "false")
          .Append(",\"port\":").Append(_port)
          .Append(",\"web\":true,\"urls\":[");
        var ips = NetInfo.LocalIps();
        for (int i = 0; i < ips.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(Json.Str("http://" + ips[i] + ":" + _port + "/"));
        }
        sb.Append("]}");
        return sb.ToString();
    }

    private void Handle(TcpClient client)
    {
        try
        {
            client.ReceiveTimeout = 15000;
            client.SendTimeout = 20000;
            using var stream = client.GetStream();
            var reader = new LineReader(stream);
            string requestLine = reader.ReadLine();
            if (requestLine == null) { client.Close(); return; }
            var parts = requestLine.Split(' ');
            string method = parts.Length > 0 ? parts[0] : "";
            string path = parts.Length > 1 ? parts[1] : "/";
            string hostHeader = "";
            int contentLength = 0;
            string line;
            while ((line = reader.ReadLine()) != null && line.Length > 0)
            {
                int i = line.IndexOf(':');
                if (i <= 0) continue;
                string k = line.Substring(0, i).Trim();
                string v = line.Substring(i + 1).Trim();
                if (k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(v, out contentLength);
                }
                else if (k.Equals("Host", StringComparison.OrdinalIgnoreCase))
                {
                    hostHeader = v;
                }
            }
            if (method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                WriteResponse(client, stream, 204, "text/plain", Array.Empty<byte>());
                return;
            }
            if (method.Equals("GET", StringComparison.OrdinalIgnoreCase) || method.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
            {
                HandleGet(client, stream, path, hostHeader, method.Equals("HEAD", StringComparison.OrdinalIgnoreCase));
                return;
            }
            if (!method.Equals("POST", StringComparison.OrdinalIgnoreCase) || !path.StartsWith("/sync"))
            {
                WriteJson(client, stream, 404, "{\"ok\":false,\"error\":\"not found\"}");
                return;
            }
            if (contentLength < 0) contentLength = 0;
            if (contentLength > 256 * 1024)
            {
                // 先把请求体读掉再回 413，否则客户端会看到连接被重置
                try { reader.ReadBody(contentLength); } catch { }
                WriteJson(client, stream, 413, "{\"ok\":false,\"error\":\"too large\"}");
                return;
            }
            var body = reader.ReadBody(contentLength);
            var req = new Request
            {
                Id = "r" + Interlocked.Increment(ref _seq),
                Body = Encoding.UTF8.GetString(body),
            };
            lock (_gate)
            {
                _waiting[req.Id] = req;
                _inbox.Enqueue(req);
            }
            if (!req.Tcs.Task.Wait(12000))
            {
                lock (_gate) { _waiting.Remove(req.Id); }
                WriteJson(client, stream, 504, "{\"ok\":false,\"error\":\"host busy\"}");
                return;
            }
            WriteJson(client, stream, 200, req.Tcs.Task.Result);
        }
        catch
        {
            try { client.Close(); } catch { }
        }
    }

    private void HandleGet(TcpClient client, NetworkStream stream, string rawPath, string hostHeader, bool headOnly)
    {
        string path = rawPath;
        int q = path.IndexOf('?');
        if (q >= 0) path = path.Substring(0, q);
        if (path == "/ping" || path == "/health")
        {
            WriteJson(client, stream, 200,
                "{\"ok\":true,\"app\":\"yigan-exe\",\"version\":" + Json.Str(Program.AppVersion) +
                ",\"exeVersion\":" + Json.Str(Program.ExeVersion) +
                ",\"port\":" + _port + ",\"web\":true}");
            return;
        }
        if (path == "/" || path.Length == 0) path = "/index.html";
        if (_webRoot == null || !Directory.Exists(_webRoot))
        {
            WriteJson(client, stream, 503, "{\"ok\":false,\"error\":\"web assets missing\"}");
            return;
        }
        var rel = path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        if (rel.Contains(".."))
        {
            WriteJson(client, stream, 400, "{\"ok\":false,\"error\":\"bad path\"}");
            return;
        }
        var full = Path.GetFullPath(Path.Combine(_webRoot, rel));
        if (!full.StartsWith(Path.GetFullPath(_webRoot), StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
        {
            WriteJson(client, stream, 404, "{\"ok\":false,\"error\":\"not found\"}");
            return;
        }
        byte[] data = File.ReadAllBytes(full);
        string ext = Path.GetExtension(full).ToLowerInvariant();
        string mime = ext switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "application/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".png" => "image/png",
            ".ico" => "image/x-icon",
            ".json" => "application/json; charset=utf-8",
            _ => "application/octet-stream",
        };
        if (ext == ".html")
        {
            var text = Encoding.UTF8.GetString(data);
            text = text.Replace("<head>", "<head>\n<meta name=\"yigan-client\" content=\"html\">", StringComparison.OrdinalIgnoreCase);
            var inject = "<script>window.__YIGAN_CLIENT={html:true,origin:location.origin,host:" +
                         Json.Str(hostHeader) + "};</script>\n<script src=\"peerjs.min.js\"></script>";
            text = text.Replace("<script src=\"peerjs.min.js\"></script>", inject, StringComparison.OrdinalIgnoreCase);
            if (!text.Contains("__YIGAN_CLIENT"))
            {
                text = text.Replace("</body>", inject + "\n</body>", StringComparison.OrdinalIgnoreCase);
            }
            data = Encoding.UTF8.GetBytes(text);
        }
        WriteResponse(client, stream, 200, mime, data, headOnly);
    }

    private static void WriteJson(TcpClient client, NetworkStream stream, int status, string body)
    {
        WriteResponse(client, stream, status, "application/json; charset=utf-8",
            Encoding.UTF8.GetBytes(body ?? ""), false);
    }

    private static void WriteResponse(TcpClient client, NetworkStream stream, int status, string mime, byte[] data, bool headOnly = false)
    {
        try
        {
            string reason = status switch
            {
                200 => "OK",
                204 => "No Content",
                400 => "Bad Request",
                404 => "Not Found",
                413 => "Payload Too Large",
                503 => "Service Unavailable",
                504 => "Gateway Timeout",
                _ => "Error",
            };
            var head = new StringBuilder();
            head.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n")
                .Append("Content-Type: ").Append(mime).Append("\r\n")
                .Append("Access-Control-Allow-Origin: *\r\n")
                .Append("Access-Control-Allow-Headers: content-type\r\n")
                .Append("Access-Control-Allow-Methods: POST, OPTIONS, GET\r\n")
                .Append("Cache-Control: no-store\r\n")
                .Append("Content-Length: ").Append(data?.Length ?? 0).Append("\r\n")
                .Append("Connection: close\r\n\r\n");
            var headBytes = Encoding.ASCII.GetBytes(head.ToString());
            stream.Write(headBytes, 0, headBytes.Length);
            if (!headOnly && data != null && data.Length > 0) stream.Write(data, 0, data.Length);
            stream.Flush();
        }
        catch { }
        finally
        {
            try { client.Close(); } catch { }
        }
    }

    private sealed class LineReader
    {
        private readonly Stream _stream;
        private readonly byte[] _buf = new byte[8192];
        private int _pos;
        private int _len;

        public LineReader(Stream stream) { _stream = stream; }

        public string ReadLine()
        {
            var sb = new List<byte>(128);
            while (true)
            {
                if (_pos >= _len)
                {
                    _len = _stream.Read(_buf, 0, _buf.Length);
                    _pos = 0;
                    if (_len <= 0) return sb.Count == 0 ? null : Encoding.UTF8.GetString(sb.ToArray());
                }
                byte c = _buf[_pos++];
                if (c == (byte)'\n') break;
                if (c != (byte)'\r') sb.Add(c);
                if (sb.Count > 8192) break;
            }
            return Encoding.UTF8.GetString(sb.ToArray());
        }

        /// <summary>读取指定长度的请求体，先消费缓冲区中已读到的字节。</summary>
        public byte[] ReadBody(int length)
        {
            if (length <= 0) return Array.Empty<byte>();
            var body = new byte[length];
            int written = 0;
            int buffered = _len - _pos;
            if (buffered > 0)
            {
                int take = Math.Min(buffered, length);
                Array.Copy(_buf, _pos, body, 0, take);
                _pos += take;
                written = take;
            }
            while (written < length)
            {
                int n = _stream.Read(body, written, length - written);
                if (n <= 0) break;
                written += n;
            }
            if (written != length) Array.Resize(ref body, written);
            return body;
        }
    }
}

/// <summary>本机网卡/IP 检测：区分 Wi-Fi、USB 网络共享、蓝牙 PAN、热点与虚拟网卡。</summary>
public static class NetInfo
{
    public sealed class Adapter
    {
        public string Name;
        public string Desc;
        public string Ip;
        public int Prefix;
        public string Gateway;
        public string Kind;      // wifi / usb / bt / hotspot / ethernet / virtual / other
        public string Label;
        public bool Preferred;
        public bool LinkLocal;
    }

    public static List<Adapter> Adapters()
    {
        var list = new List<Adapter>();
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
        catch { return list; }
        foreach (var nic in nics)
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); } catch { continue; }
            string desc = nic.Description ?? "";
            string name = nic.Name ?? "";
            string kind = Classify(nic.NetworkInterfaceType, desc, name);
            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var ip = ua.Address.ToString();
                if (ip.StartsWith("127.")) continue;
                bool linkLocal = ip.StartsWith("169.254.");
                string gw = "";
                foreach (var g in props.GatewayAddresses)
                {
                    if (g.Address.AddressFamily == AddressFamily.InterNetwork) { gw = g.Address.ToString(); break; }
                }
                list.Add(new Adapter
                {
                    Name = name,
                    Desc = desc,
                    Ip = ip,
                    Prefix = ua.PrefixLength,
                    Gateway = gw,
                    Kind = kind,
                    LinkLocal = linkLocal,
                    Preferred = !linkLocal && kind != "virtual",
                    Label = LabelOf(kind, name),
                });
            }
        }
        list.Sort((a, b) =>
        {
            int r = Rank(a).CompareTo(Rank(b));
            return r != 0 ? r : string.CompareOrdinal(a.Ip, b.Ip);
        });
        return list;
    }

    private static int Rank(Adapter x)
    {
        if (x.LinkLocal) return 9;
        return x.Kind switch
        {
            "wifi" => 0,
            "hotspot" => 1,
            "usb" => 2,
            "bt" => 3,
            "ethernet" => 4,
            "virtual" => 7,
            _ => 5,
        };
    }

    private static string Classify(NetworkInterfaceType type, string desc, string name)
    {
        string d = (desc + " " + name).ToLowerInvariant();
        if (d.Contains("wi-fi direct") || d.Contains("wifi direct") || d.Contains("mobile hotspot")) return "hotspot";
        if (d.Contains("bluetooth")) return "bt";
        if (d.Contains("rndis") || d.Contains("remote ndis") || d.Contains("usb ethernet") ||
            d.Contains("usb-ncm") || d.Contains("usb ncm") || d.Contains("android")) return "usb";
        if (d.Contains("hyper-v") || d.Contains("vmware") || d.Contains("virtualbox") || d.Contains("vbox") ||
            d.Contains("tap-windows") || d.Contains("wintun") || d.Contains("tailscale") || d.Contains("zerotier") ||
            d.Contains("wireguard") || d.Contains("vpn") || d.Contains("meta tunnel") || d.Contains("npcap") ||
            d.Contains("loopback") || d.Contains("pseudo")) return "virtual";
        if (type == NetworkInterfaceType.Wireless80211) return "wifi";
        if (type == NetworkInterfaceType.Ethernet || type == NetworkInterfaceType.GigabitEthernet) return "ethernet";
        return "other";
    }

    private static string LabelOf(string kind, string name)
    {
        string baseName = kind switch
        {
            "wifi" => "Wi-Fi",
            "hotspot" => "Wi-Fi 热点",
            "usb" => "USB 网络共享",
            "bt" => "蓝牙 PAN",
            "ethernet" => "以太网",
            "virtual" => "虚拟网卡",
            _ => "网络",
        };
        if (!string.IsNullOrEmpty(name) && !name.Equals(baseName, StringComparison.OrdinalIgnoreCase)) return baseName + " · " + name;
        return baseName;
    }

    public static List<string> LocalIps()
    {
        var result = new List<string>();
        foreach (var a in Adapters())
        {
            if (a.LinkLocal) continue;
            if (!result.Contains(a.Ip)) result.Add(a.Ip);
        }
        return result;
    }

    public static List<Adapter> ForProtocol(string proto)
    {
        var all = Adapters();
        if (string.IsNullOrEmpty(proto)) return all;
        string want = proto switch
        {
            "usbnet" => "usb",
            "hotspot" => "hotspot",
            "bt" => "bt",
            _ => "",
        };
        if (want.Length == 0) return all;
        var first = all.FindAll(a => a.Kind == want && !a.LinkLocal);
        var rest = all.FindAll(a => a.Kind != want);
        first.AddRange(rest);
        return first;
    }

    public static string AdaptersJson(string proto)
    {
        var sb = new StringBuilder();
        var list = ForProtocol(proto);
        sb.Append("{\"adapters\":[");
        for (int i = 0; i < list.Count; i++)
        {
            var a = list[i];
            if (i > 0) sb.Append(',');
            sb.Append("{\"name\":").Append(Json.Str(a.Name))
              .Append(",\"desc\":").Append(Json.Str(a.Desc))
              .Append(",\"ip\":").Append(Json.Str(a.Ip))
              .Append(",\"prefix\":").Append(a.Prefix)
              .Append(",\"gateway\":").Append(Json.Str(a.Gateway))
              .Append(",\"kind\":").Append(Json.Str(a.Kind))
              .Append(",\"label\":").Append(Json.Str(a.Label))
              .Append(",\"preferred\":").Append(a.Preferred ? "true" : "false")
              .Append(",\"linkLocal\":").Append(a.LinkLocal ? "true" : "false")
              .Append('}');
        }
        sb.Append("],\"preferred\":[");
        bool firstIp = true;
        foreach (var a in list)
        {
            if (a.LinkLocal) continue;
            if (!firstIp) sb.Append(',');
            firstIp = false;
            sb.Append("{\"ip\":").Append(Json.Str(a.Ip)).Append(",\"label\":").Append(Json.Str(a.Label)).Append('}');
        }
        sb.Append("]}");
        return sb.ToString();
    }
}

/// <summary>极小的 JSON 字符串转义工具（避免依赖序列化器）。</summary>
public static class Json
{
    public static string Str(string s)
    {
        if (s == null) return "null";
        var sb = new StringBuilder(s.Length + 2);
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
