using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace Yigan;

/// <summary>
/// --nettest 模式：不开 UI，直接起一个 LanHost，用真实 HTTP 客户端模拟 APK 客户端
/// 完成 join → 出杆 → 拉取快照 的完整往返，验证与 APK 的线协议一致。
/// </summary>
public static class NetTest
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

        sb.Append("Yigan EXE nettest ").Append(Program.ExeVersion)
          .Append("  ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');
        sb.Append("----------------------------------------------\n");

        var host = new LanHost { WebRoot = WebAssets.Prepare() };
        int port = 8801 + Random.Shared.Next(0, 60);
        string startJson = host.Start(port);
        using var doc0 = System.Text.Json.JsonDocument.Parse(startJson);
        bool started = doc0.RootElement.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
        Check("host.start", started, startJson);
        if (!started) return Finish(sb, pass, fail);
        port = doc0.RootElement.GetProperty("port").GetInt32();

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        string baseUrl = "http://127.0.0.1:" + port;

        // ping
        try
        {
            var ping = await http.GetStringAsync(baseUrl + "/ping");
            Check("host.ping", ping.Contains("\"app\":\"yigan-exe\""), ping);
        }
        catch (Exception e) { Check("host.ping", false, e.Message); }

        // 主机侧应答循环：模拟 JS 的 lanPollHost/lanReply
        var cts = new System.Threading.CancellationTokenSource();
        var responder = Task.Run(async () =>
        {
            var seen = new List<string>();
            while (!cts.IsCancellationRequested)
            {
                string poll = host.Poll();
                using var d = System.Text.Json.JsonDocument.Parse(poll);
                foreach (var item in d.RootElement.EnumerateArray())
                {
                    string id = item.GetProperty("id").GetString();
                    string body = item.GetProperty("body").GetString();
                    using var bd = System.Text.Json.JsonDocument.Parse(body);
                    string reply;
                    if (bd.RootElement.TryGetProperty("join", out var j) && j.GetBoolean())
                    {
                        seen.Add("join:" + (bd.RootElement.TryGetProperty("name", out var n) ? n.GetString() : "?"));
                        reply = "{\"ok\":true,\"player\":1,\"version\":1,\"state\":{\"mode\":\"8ball\",\"balls\":[],\"phase\":\"aim\"}}";
                    }
                    else if (bd.RootElement.TryGetProperty("ping", out _))
                    {
                        seen.Add("ping");
                        reply = "{\"ok\":true,\"version\":2}";
                    }
                    else
                    {
                        seen.Add("other");
                        reply = "{\"ok\":true,\"version\":3}";
                    }
                    host.Reply(id, reply);
                }
                await Task.Delay(20);
            }
            return seen;
        });

        // 模拟 APK 客户端 join
        try
        {
            var payload = "{\"join\":true,\"name\":\"APK玩家\",\"appVersion\":\"1.4.28\",\"netVersion\":\"yigan-lan-3\"}";
            var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var res = await http.PostAsync(baseUrl + "/sync", content);
            string text = await res.Content.ReadAsStringAsync();
            bool ok = res.IsSuccessStatusCode && text.Contains("\"ok\":true") && text.Contains("\"state\"");
            Check("client.join", ok, (int)res.StatusCode + " " + Trim(text, 160));
        }
        catch (Exception e) { Check("client.join", false, e.Message); }

        // 连续多次请求（验证连接复用/并发）
        int okCount = 0;
        try
        {
            var tasks = new List<Task<bool>>();
            for (int i = 0; i < 8; i++)
            {
                tasks.Add(Task.Run(async () =>
                {
                    var c = new StringContent("{\"ping\":true}", Encoding.UTF8, "application/json");
                    var r = await http.PostAsync(baseUrl + "/sync", c);
                    return r.IsSuccessStatusCode;
                }));
            }
            var results = await Task.WhenAll(tasks);
            foreach (var r in results) if (r) okCount++;
            Check("client.concurrent", okCount == 8, okCount + "/8");
        }
        catch (Exception e) { Check("client.concurrent", false, e.Message); }

        // 浏览器页面（HTML 版通信）
        try
        {
            string page = await http.GetStringAsync(baseUrl + "/");
            Check("client.webPage", page.Contains("__YIGAN_CLIENT") && page.Contains("game.js"), "len=" + page.Length);
        }
        catch (Exception e) { Check("client.webPage", false, e.Message); }

        // 大包体拒绝
        try
        {
            var big = new StringContent(new string('x', 300 * 1024), Encoding.UTF8, "application/json");
            var r = await http.PostAsync(baseUrl + "/sync", big);
            Check("host.tooLarge", (int)r.StatusCode == 413, ((int)r.StatusCode).ToString());
        }
        catch (Exception e) { Check("host.tooLarge", false, e.Message); }

        cts.Cancel();
        List<string> seenList = null;
        try { seenList = await responder; } catch { }
        Check("host.sawJoin", seenList != null && seenList.Exists(s => s.StartsWith("join:APK")), seenList == null ? "none" : string.Join(",", seenList));

        host.Stop();
        Check("host.stop", !host.Running, "running=" + host.Running);
        return Finish(sb, pass, fail);
    }

    private static string Finish(StringBuilder sb, int pass, int fail)
    {
        sb.Append("----------------------------------------------\n");
        sb.Append("pass=").Append(pass).Append("  fail=").Append(fail).Append('\n');
        var text = sb.ToString();
        try { File.WriteAllText(Path.Combine(Paths.DataDir, "nettest.log"), text, new UTF8Encoding(false)); } catch { }
        return text;
    }

    private static string Trim(string s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s.Substring(0, n) + "…");
}
