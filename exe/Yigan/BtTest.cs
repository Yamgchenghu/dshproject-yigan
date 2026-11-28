using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text;

namespace Yigan;

/// <summary>
/// --bttest：不弹 UI，直接验证 Windows 蓝牙适配器可用性与 RFCOMM 监听/枚举，
/// 确认 BtTunnel 的 Win32 调用在本机真的能跑通（没有适配器时如实报告）。
/// </summary>
public static class BtTest
{
    public static string Run()
    {
        var sb = new StringBuilder();
        int pass = 0, fail = 0;
        void Check(string name, bool ok, string detail)
        {
            if (ok) pass++; else fail++;
            sb.Append(ok ? "[ OK ] " : "[FAIL] ").Append(name).Append("  ->  ").Append(detail).Append('\n');
        }

        sb.Append("Yigan EXE bttest ").Append(Program.AppVersion)
          .Append("  ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');
        sb.Append("----------------------------------------------\n");

        string status = BtTunnel.StatusJson();
        Check("bt.statusShape", status.Contains("\"hasRadio\"") && status.Contains("\"hint\""), status);

        List<(string name, string mac)> paired = null;
        try { paired = BtTunnel.PairedDevices(); } catch { }
        Check("bt.pairedEnum", paired != null, paired == null ? "枚举抛异常" : "已配对 " + paired.Count + " 台");

        bool hasRadio = false;
        try { hasRadio = BtTunnel.StatusJson().Contains("\"hasRadio\":true"); } catch { }
        sb.Append("       适配器：").Append(hasRadio ? "可用" : "未检测到").Append('\n');

        if (hasRadio)
        {
            string start = BtTunnel.HostStart();
            Check("bt.hostStart", start.Contains("\"ok\":true"), start);
            string st = BtTunnel.StatusJson();
            Check("bt.listening", st.Contains("\"state\":\"listening\"") || st.Contains("\"state\":\"connected\""), st);
            BtTunnel.Stop();
            Check("bt.stop", !BtTunnel.Running, "running=" + BtTunnel.Running);
        }
        else
        {
            // 没有适配器时，HostStart 必须优雅失败而不是崩溃
            string start = BtTunnel.HostStart();
            Check("bt.hostStartFailsClean", start.Contains("\"ok\":false") && start.Contains("\"error\""), start);
            BtTunnel.Stop();
            Check("bt.stop", !BtTunnel.Running, "running=" + BtTunnel.Running);
        }

        sb.Append("----------------------------------------------\n");
        sb.Append("pass=").Append(pass).Append("  fail=").Append(fail).Append('\n');
        var text = sb.ToString();
        try { File.WriteAllText(Path.Combine(Paths.DataDir, "bttest.log"), text, new UTF8Encoding(false)); } catch { }
        return text;
    }
}
