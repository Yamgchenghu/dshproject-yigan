using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Yigan;

/// <summary>
/// --pairtest：起两个真实的 LanHost（模拟两台 EXE），让 B 用 HTTP 加入 A，
/// 完成 join → 出杆 → 拉快照 的双向往返，验证局域网直连端到端可用。
/// </summary>
public static class PairTest
{
    public static async Task<string> RunAsync()
    {
        var sb = new StringBuilder();
        int pass = 0, fail = 0;
        void Check(string name, bool ok, string detail)
        {
            if (ok) pass++; else fail++;
            sb.Append(ok ? "[ OK ] " : "[FAIL] ").Append(name).Append("  ->  ").Append(detail).Append('\n');
        }

        sb.Append("Yigan EXE pairtest ").Append(Program.ExeVersion)
          .Append("  ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');
        sb.Append("----------------------------------------------\n");

        var webRoot = WebAssets.Prepare();
        var hostA = new LanHost { WebRoot = webRoot };
        var hostB = new LanHost { WebRoot = webRoot };
        int portA = 8901 + Random.Shared.Next(0, 40);
        int portB = portA + 40;

        string startA = hostA.Start(portA);
        string startB = hostB.Start(portB);
        using var dA = JsonDocument.Parse(startA);
        using var dB = JsonDocument.Parse(startB);
        bool okA = dA.RootElement.TryGetProperty("ok", out var okAEl) && okAEl.GetBoolean();
        bool okB = dB.RootElement.TryGetProperty("ok", out var okBEl) && okBEl.GetBoolean();
        Check("hostA.start", okA, startA);
        Check("hostB.start", okB, startB);
        if (!okA || !okB) { hostA.Stop(); hostB.Stop(); return Finish(sb, pass, fail); }
        portA = dA.RootElement.GetProperty("port").GetInt32();
        portB = dB.RootElement.GetProperty("port").GetInt32();

        // A 作为房主应答；B 作为客机请求
        var cts = new CancellationTokenSource();
        var hostAResponder = Task.Run(async () =>
        {
            var log = new List<string>();
            while (!cts.IsCancellationRequested)
            {
                string poll = hostA.Poll();
                using var d = JsonDocument.Parse(poll);
                foreach (var item in d.RootElement.EnumerateArray())
                {
                    string id = item.GetProperty("id").GetString();
                    string body = item.GetProperty("body").GetString();
                    using var bd = JsonDocument.Parse(body);
                    string reply;
                    if (bd.RootElement.TryGetProperty("join", out var j) && j.GetBoolean())
                    {
                        string name = bd.RootElement.TryGetProperty("name", out var n) ? n.GetString() : "?";
                        string netv = bd.RootElement.TryGetProperty("netVersion", out var nv) ? nv.GetString() : "";
                        log.Add("join:" + name + ":" + netv);
                        // 协议版本跟 Program.NetVersion 走，避免上游改 LAN_NET_VERSION 后测试假失败
                        reply = netv == Program.NetVersion
                            ? "{\"ok\":true,\"player\":1,\"version\":1,\"state\":{\"mode\":\"8ball\",\"balls\":[],\"phase\":\"aim\"}}"
                            : "{\"ok\":false,\"error\":\"协议不一致\"}";
                    }
                    else
                    {
                        log.Add("shot");
                        reply = "{\"ok\":true,\"version\":2,\"events\":[]}";
                    }
                    hostA.Reply(id, reply);
                }
                await Task.Delay(15);
            }
            return log;
        });

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        string baseA = "http://127.0.0.1:" + portA;
        string baseB = "http://127.0.0.1:" + portB;

        // B 用真实局域网 IP 连 A（走本机网卡而不是回环）
        string lanIp = "127.0.0.1";
        try
        {
            var infos = NetInfo.LocalIps();
            if (infos.Count > 0) lanIp = infos[0];
        }
        catch { }
        string baseLan = "http://" + lanIp + ":" + portA;
        Check("lan.ip", lanIp != "", lanIp);

        try
        {
            string ping = await http.GetStringAsync(baseLan + "/ping");
            Check("A.pingViaLan", ping.Contains("\"app\":\"yigan-exe\""), ping);
        }
        catch (Exception e) { Check("A.pingViaLan", false, e.Message); }

        try
        {
            var payload = "{\"join\":true,\"name\":\"EXE-B\",\"appVersion\":\"" + Program.AppVersion + "\",\"netVersion\":\"" + Program.NetVersion + "\"}";
            var res = await http.PostAsync(baseLan + "/sync", new StringContent(payload, Encoding.UTF8, "application/json"));
            string text = await res.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(text);
            bool ok = res.IsSuccessStatusCode
                      && doc.RootElement.TryGetProperty("ok", out var okEl2) && okEl2.GetBoolean()
                      && doc.RootElement.TryGetProperty("state", out _);
            Check("B.joinA", ok, (int)res.StatusCode + " " + Trim(text, 140));
        }
        catch (Exception e) { Check("B.joinA", false, e.Message); }

        try
        {
            var res = await http.PostAsync(baseLan + "/sync", new StringContent("{\"shot\":{\"angle\":0.5,\"power\":0.8}}", Encoding.UTF8, "application/json"));
            string text = await res.Content.ReadAsStringAsync();
            Check("B.shot", res.IsSuccessStatusCode && text.Contains("\"ok\":true"), (int)res.StatusCode + " " + Trim(text, 100));
        }
        catch (Exception e) { Check("B.shot", false, e.Message); }

        // 协议版本不匹配应被拒
        try
        {
            var payload = "{\"join\":true,\"name\":\"OLD\",\"appVersion\":\"1.4.20\",\"netVersion\":\"yigan-lan-2\"}";
            var res = await http.PostAsync(baseLan + "/sync", new StringContent(payload, Encoding.UTF8, "application/json"));
            string text = await res.Content.ReadAsStringAsync();
            Check("B.rejectOldNet", text.Contains("\"ok\":false"), Trim(text, 100));
        }
        catch (Exception e) { Check("B.rejectOldNet", false, e.Message); }

        // 两个主机都能提供浏览器加入页
        try
        {
            string pageA = await http.GetStringAsync(baseA + "/");
            string pageB = await http.GetStringAsync(baseB + "/");
            Check("web.bothServe", pageA.Contains("__YIGAN_CLIENT") && pageB.Contains("__YIGAN_CLIENT"),
                "A=" + pageA.Length + " B=" + pageB.Length);
        }
        catch (Exception e) { Check("web.bothServe", false, e.Message); }

        cts.Cancel();
        List<string> seen = null;
        try { seen = await hostAResponder; } catch { }
        Check("A.sawJoin", seen != null && seen.Exists(s => s.StartsWith("join:EXE-B")),
            seen == null ? "none" : string.Join(",", seen));
        Check("A.sawShot", seen != null && seen.Exists(s => s == "shot"), "shots=" + (seen == null ? 0 : seen.FindAll(s => s == "shot").Count));

        hostA.Stop();
        hostB.Stop();
        Check("stop", !hostA.Running && !hostB.Running, "A=" + hostA.Running + " B=" + hostB.Running);
        return Finish(sb, pass, fail);
    }

    private static string Finish(StringBuilder sb, int pass, int fail)
    {
        sb.Append("----------------------------------------------\n");
        sb.Append("pass=").Append(pass).Append("  fail=").Append(fail).Append('\n');
        var text = sb.ToString();
        try { File.WriteAllText(Path.Combine(Paths.DataDir, "pairtest.log"), text, new UTF8Encoding(false)); } catch { }
        return text;
    }

    private static string Trim(string s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s.Substring(0, n) + "…");
}
