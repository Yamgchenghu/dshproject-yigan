using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Yigan;

/// <summary>
/// 局域网自动发现客机侧：广播 YIGAN_DISCOVER 到 255.255.255.255:8767，
/// 收主机回的 {"service":"yigan","port":N}。
/// 与 APK MainActivity.discoverHost() 行为一致，结果经 window.__nativeDiscoveryResult 回传。
/// </summary>
public static class Discovery
{
    private static volatile bool _searching;

    /// <summary>同步返回 {"ok":true,"searching":true}，真正的结果走回调。</summary>
    public static string Start(Action<bool, string, int, string> done)
    {
        if (_searching) return "{\"ok\":true,\"searching\":true}";
        _searching = true;
        var t = new Thread(() => Probe(done)) { IsBackground = true, Name = "yigan-discovery" };
        t.Start();
        return "{\"ok\":true,\"searching\":true}";
    }

    private static void Probe(Action<bool, string, int, string> done)
    {
        UdpClient udp = null;
        try
        {
            udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            udp.EnableBroadcast = true;
            udp.Client.ReceiveTimeout = 1200;

            var probe = Encoding.UTF8.GetBytes(LanHost.DiscoveryProbe);
            var broadcast = new IPEndPoint(IPAddress.Broadcast, LanHost.DiscoveryPort);
            var remote = new IPEndPoint(IPAddress.Any, 0);

            // 最多 12 轮，每轮广播一次并等 1.2 秒
            for (int i = 0; i < 12; i++)
            {
                try { udp.Send(probe, probe.Length, broadcast); } catch { }
                try
                {
                    var data = udp.Receive(ref remote);
                    var text = Encoding.UTF8.GetString(data);
                    int port = 8765;
                    try
                    {
                        using var doc = JsonDocument.Parse(text);
                        if (doc.RootElement.TryGetProperty("port", out var p) && p.TryGetInt32(out int v)) port = v;
                    }
                    catch { }
                    _searching = false;
                    done(true, remote.Address.ToString(), port, "");
                    return;
                }
                catch (SocketException) { /* 本轮没收到，继续 */ }
            }
            _searching = false;
            done(false, "", 0, "未发现主机，请确认在同一局域网/网络共享");
        }
        catch (Exception e)
        {
            _searching = false;
            done(false, "", 0, e.Message ?? "检测失败");
        }
        finally
        {
            try { udp?.Close(); } catch { }
        }
    }
}
