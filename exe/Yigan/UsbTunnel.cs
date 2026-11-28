using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Yigan;

/// <summary>
/// USB-C 数据通道：通过 adb 端口转发把手机与电脑连成一条纯数据线链路。
///   手机开服 → adb forward tcp:8765 tcp:8765 → 电脑连 127.0.0.1:8765（走 USB 线，不经过 Wi-Fi）
///   电脑开服 → adb reverse tcp:8765 tcp:8765 → 手机连 127.0.0.1:8765
/// 这样 APK 端不需要任何改动，只要打开 USB 调试即可。
/// </summary>
public sealed class UsbTunnel
{
    private readonly Action<string> _log;
    private readonly object _gate = new object();
    private string _role = "";
    private int _port;
    private string _serial = "";
    private string _adb = "";
    private string _state = "idle";     // idle / ready / error / no-adb / no-device
    private string _message = "";
    private string _mode = "";          // forward / reverse
    private Process _watcher;
    private readonly StringBuilder _lines = new StringBuilder();

    /// <summary>记录一条 adb 操作日志（环形，保留最后 ~8KB），供面板显示排查用。</summary>
    private void Note(string msg)
    {
        lock (_gate)
        {
            _lines.Append(DateTime.Now.ToString("HH:mm:ss")).Append(' ').Append(msg).Append('\n');
            if (_lines.Length > 8000) _lines.Remove(0, _lines.Length - 6000);
        }
        _log?.Invoke(msg);
    }

    private string LogTail()
    {
        lock (_gate)
        {
            var s = _lines.ToString();
            return s.Length <= 1200 ? s : s.Substring(s.Length - 1200);
        }
    }

    public UsbTunnel(Action<string> log) { _log = log; }

    public static string FindAdb()
    {
        var candidates = new List<string>();
        var env = Environment.GetEnvironmentVariable("ADB");
        if (!string.IsNullOrEmpty(env)) candidates.Add(env);
        candidates.Add(Path.Combine(Paths.ExeDir ?? ".", "adb.exe"));
        candidates.Add(Path.Combine(Paths.ExeDir ?? ".", "platform-tools", "adb.exe"));
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(local, "Android", "Sdk", "platform-tools", "adb.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "AppData", "Local", "Android", "Sdk", "platform-tools", "adb.exe"));
        candidates.Add(@"C:\platform-tools\adb.exe");
        candidates.Add(@"C:\adb\adb.exe");
        foreach (var c in candidates)
        {
            try { if (!string.IsNullOrEmpty(c) && File.Exists(c)) return c; } catch { }
        }
        // PATH 查找
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try
            {
                var p = Path.Combine(dir.Trim(), "adb.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return "";
    }

    private static (int code, string stdout, string stderr) Run(string exe, string args, int timeoutMs = 12000)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi);
            if (p == null) return (-1, "", "cannot start");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (-2, "", "timeout");
            }
            Task.WaitAll(new Task[] { outTask, errTask }, 3000);
            return (p.ExitCode, outTask.Result ?? "", errTask.Result ?? "");
        }
        catch (Exception e)
        {
            return (-1, "", e.Message);
        }
    }

    /// <summary>列出 USB 连接中的设备序列号。</summary>
    public static List<string> Devices(string adb)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(adb)) return list;
        var r = Run(adb, "devices");
        if (r.code != 0) return list;
        foreach (var line in (r.stdout ?? "").Split('\n'))
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith("List of devices")) continue;
            var parts = t.Split('\t', ' ');
            if (parts.Length < 2) continue;
            if (parts[1].Trim() != "device") continue;
            list.Add(parts[0].Trim());
        }
        return list;
    }

    public string StatusJson()
    {
        string adb;
        lock (_gate) adb = _adb;
        if (string.IsNullOrEmpty(adb)) adb = FindAdb();
        List<string> devices;
        try { devices = Devices(adb); } catch { devices = new List<string>(); }
        var sb = new StringBuilder();
        sb.Append("{\"ok\":").Append(_state == "ready" ? "true" : "false")
          .Append(",\"state\":").Append(Json.Str(_state))
          .Append(",\"role\":").Append(Json.Str(_role))
          .Append(",\"mode\":").Append(Json.Str(_mode))
          .Append(",\"port\":").Append(_port)
          .Append(",\"serial\":").Append(Json.Str(_serial))
          .Append(",\"adb\":").Append(Json.Str(adb))
          .Append(",\"adbFound\":").Append(adb.Length > 0 ? "true" : "false")
          .Append(",\"message\":").Append(Json.Str(_message))
          .Append(",\"devices\":[");
        for (int i = 0; i < devices.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(Json.Str(devices[i]));
        }
        sb.Append("],\"hint\":").Append(Json.Str(
            adb.Length == 0
                ? "未检测到 adb。安装 Android Platform Tools 后即可用数据线联机（也可把 adb.exe 放到 exe 同级目录）。"
                : devices.Count == 0
                    ? "未检测到 USB 设备。请在手机上打开「开发者选项 → USB 调试」并允许本机授权。"
                    : ""));
        sb.Append(",\"log\":").Append(Json.Str(LogTail()));
        sb.Append('}');
        return sb.ToString();
    }

    public string Init(string role, int hostPort)
    {
        lock (_gate)
        {
            _role = role;
            _port = hostPort > 0 ? hostPort : 8765;
            _adb = FindAdb();
            _mode = "";
            _message = "";
            if (_adb.Length == 0)
            {
                _state = "no-adb";
                _message = "未检测到 adb";
                Note("adb.exe 未找到，PATH 与 exe 同级目录都没有");
                return StatusJson();
            }
            var devices = Devices(_adb);
            if (devices.Count == 0)
            {
                _state = "no-device";
                _message = "未检测到 USB 设备";
                Note("adb devices 没有返回设备（检查 USB 调试授权）");
                return StatusJson();
            }
            _serial = devices[0];
            if (role == "host")
            {
                // 电脑开服：让手机能通过 127.0.0.1:port 访问电脑
                var r = Run(_adb, "-s " + _serial + " reverse tcp:" + _port + " tcp:" + _port);
                if (r.code != 0)
                {
                    _state = "error";
                    _message = "adb reverse 失败：" + Trim(r.stderr);
                    Note("adb reverse 失败: " + Trim(r.stderr));
                    return StatusJson();
                }
                _mode = "reverse";
                _message = "电脑已开服；请在手机加入地址填 127.0.0.1:" + _port;
                Note("adb reverse tcp:" + _port + " 成功（设备 " + _serial + "）");
            }
            else
            {
                // 电脑加入：把手机的端口映射到本机
                var r = Run(_adb, "-s " + _serial + " forward tcp:" + _port + " tcp:" + _port);
                if (r.code != 0)
                {
                    _state = "error";
                    _message = "adb forward 失败：" + Trim(r.stderr);
                    Note("adb forward 失败: " + Trim(r.stderr));
                    return StatusJson();
                }
                _mode = "forward";
                _message = "数据线已连通；请在电脑加入地址填 127.0.0.1:" + _port;
                Note("adb forward tcp:" + _port + " 成功（设备 " + _serial + "）");
            }
            _state = "ready";
            Note("隧道就绪：" + _mode + " 端口 " + _port + " 设备 " + _serial);
            return StatusJson();
        }
    }

    private static string Trim(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Trim();
        return s.Length > 200 ? s.Substring(0, 200) : s;
    }

    public void Send(string data) { /* 由 HTTP 层承载，无需额外发送 */ }

    public void Stop()
    {
        lock (_gate)
        {
            if (_adb.Length > 0 && _serial.Length > 0)
            {
                try
                {
                    if (_mode == "forward") Run(_adb, "-s " + _serial + " forward --remove tcp:" + _port, 6000);
                    else if (_mode == "reverse") Run(_adb, "-s " + _serial + " reverse --remove tcp:" + _port, 6000);
                }
                catch { }
            }
            try { _watcher?.Kill(true); } catch { }
            _watcher = null;
            _state = "idle";
            _mode = "";
            _message = "";
            _serial = "";
        }
    }
}
