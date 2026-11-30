using System;
using System.Text.Json;

namespace Yigan;

/// <summary>
/// 浏览器模式下把本地服务的 /api/* 请求转成 Bridge 调用。
///
/// 浏览器里没法直接调 C#，所以这些能力统一走本地 HTTP：
///   /api/lan/start | poll | reply | stop | status  —— 局域网开服
///   /api/discover                                  —— 自动发现主机
///   /api/prefs                                     —— 设置存取
/// </summary>
public static class BrowserApi
{
    public static string Handle(Bridge bridge, string method, string path, string body)
    {
        var p = (path ?? "").Split('?')[0].ToLowerInvariant();

        switch (p)
        {
            case "/api/lan/start":
            {
                int port = 8765;
                try
                {
                    using var d = JsonDocument.Parse(string.IsNullOrEmpty(body) ? "{}" : body);
                    if (d.RootElement.TryGetProperty("port", out var pe) && pe.TryGetInt32(out var pv))
                        port = pv <= 0 ? 8765 : pv;
                }
                catch { }
                return bridge.LanStart(port);
            }
            case "/api/lan/poll":
                return bridge.LanPoll();
            case "/api/lan/reply":
            {
                string id = "", b = "";
                try
                {
                    using var d = JsonDocument.Parse(string.IsNullOrEmpty(body) ? "{}" : body);
                    if (d.RootElement.TryGetProperty("id", out var ie)) id = ie.GetString() ?? "";
                    if (d.RootElement.TryGetProperty("body", out var be)) b = be.GetString() ?? "";
                }
                catch { }
                bridge.LanReply(id, b);
                return "{\"ok\":true}";
            }
            case "/api/lan/stop":
                bridge.LanStop();
                return "{\"ok\":true}";
            case "/api/lan/status":
                return bridge.LanStatus();

            case "/api/discover":
                return bridge.DiscoverHost();

            case "/api/prefs":
                if (method == "POST")
                {
                    string raw = "";
                    try
                    {
                        using var d = JsonDocument.Parse(string.IsNullOrEmpty(body) ? "{}" : body);
                        if (d.RootElement.TryGetProperty("raw", out var re)) raw = re.GetString() ?? "";
                    }
                    catch { }
                    bridge.SavePrefs(raw);
                    return "{\"ok\":true}";
                }
                return bridge.LoadPrefs();

            default:
                return "{\"ok\":false,\"error\":\"未知接口\"}";
        }
    }
}
