using System;
using System.Collections.Generic;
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
            var remote = new IPEndPoint(IPAddress.Any, 0);

            // 目标地址：全局广播 + 每个真实网卡的定向子网广播。
            // 只发 255.255.255.255 时，某些系统/路由器不把它回环到本网段，
            // 而且本机常带虚拟网卡（VPN/代理的 198.18.x.x），单靠全局广播容易选错出口网卡。
            var targets = new List<IPEndPoint> { new IPEndPoint(IPAddress.Broadcast, LanHost.DiscoveryPort) };
            try
            {
                foreach (var a in NetInfo.Adapters())
                {
                    if (a.LinkLocal) continue;
                    var directed = SubnetBroadcast(a.Ip, a.Prefix);
                    if (directed == null) continue;
                    var ep = new IPEndPoint(directed, LanHost.DiscoveryPort);
                    if (!targets.Exists(x => x.Address.Equals(ep.Address))) targets.Add(ep);
                }
            }
            catch { }

            // 最多 12 轮，每轮向所有目标广播一次并等 1.2 秒
            // 本机常带虚拟网卡（VPN/代理的 198.18.x.x），主机会从虚拟网卡也应答，
            // 那样拿到的 IP 手机根本连不上。所以来自虚拟网卡的应答只当兜底，优先用真实网卡的。
            string fallbackIp = ""; int fallbackPort = 0;
            for (int i = 0; i < 12; i++)
            {
                foreach (var t in targets) { try { udp.Send(probe, probe.Length, t); } catch { } }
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
                    string ip = remote.Address.ToString();
                    if (IsVirtualAddress(ip))
                    {
                        if (fallbackIp.Length == 0) { fallbackIp = ip; fallbackPort = port; }
                        continue; // 继续等真实网卡的应答
                    }
                    _searching = false;
                    done(true, ip, port, "");
                    return;
                }
                catch (SocketException) { /* 本轮没收到，继续 */ }
            }
            if (fallbackIp.Length > 0)
            {
                _searching = false;
                done(true, fallbackIp, fallbackPort, "");
                return;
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

    /// <summary>判断是否为虚拟网卡地址（VPN/代理/回环段），这类地址对端手机连不上。</summary>
    private static bool IsVirtualAddress(string ip)
    {
        if (string.IsNullOrEmpty(ip)) return true;
        if (ip.StartsWith("127.") || ip.StartsWith("169.254.")) return true;
        // 本机实测：Meta Tunnel（代理接管）会把域名解析到 198.18.0.0/15 的 fake-ip 段
        if (ip.StartsWith("198.18.") || ip.StartsWith("198.19.")) return true;
        try
        {
            foreach (var a in NetInfo.Adapters())
            {
                if (a.Ip != ip) continue;
                return a.Kind == "virtual" || a.LinkLocal;
            }
        }
        catch { }
        return false;
    }

    /// <summary>由 IP + 前缀长度算出定向子网广播地址（如 192.168.3.5/24 → 192.168.3.255）。</summary>
    private static IPAddress SubnetBroadcast(string ip, int prefix)
    {
        try
        {
            if (prefix <= 0 || prefix >= 32) return null;
            var bytes = IPAddress.Parse(ip).GetAddressBytes();
            if (bytes.Length != 4) return null;
            uint addr = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
            uint mask = prefix == 0 ? 0u : 0xFFFFFFFFu << (32 - prefix);
            uint bcast = addr | ~mask;
            return new IPAddress(new[]
            {
                (byte)(bcast >> 24), (byte)(bcast >> 16), (byte)(bcast >> 8), (byte)bcast
            });
        }
        catch { return null; }
    }
}
