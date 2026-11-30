using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace Yigan;

/// <summary>
/// WebView2 浏览器内核定位。
///
/// 目标机可能**没有网络**，装不了 WebView2 Runtime，所以这里做两件事：
///   1) 按优先级给出候选内核目录
///   2) 都不可用时，给出可执行的离线解决建议（而不是让程序直接崩溃）
///
/// 注意：Edge 浏览器目录**不能**直接当 WebView2 内核用 ——
/// WebView2 需要 msedgewebview2.exe，Edge 目录里只有 msedge.exe。
/// 所以真正可用的来源只有：系统装的 WebView2 Runtime，或随程序分发的内核。
/// </summary>
public static class WebView2Locator
{
    public static IEnumerable<string> CandidateFolders()
    {
        // 1) 系统安装的 WebView2 Runtime：传 null 让 SDK 走默认查找
        yield return null;

        // 2) 随程序分发的内核（便携场景：把内核放在 exe 同级 WebView2\ 里）
        foreach (var d in LocalRuntimeFolders()) yield return d;
    }

    /// <summary>系统是否装了 WebView2 Runtime（用于给出准确提示）。</summary>
    public static bool SystemRuntimePresent()
    {
        foreach (var root in new[]
        {
            @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application",
            @"C:\Program Files\Microsoft\EdgeWebView\Application",
        })
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var d in Directory.GetDirectories(root))
                {
                    if (File.Exists(Path.Combine(d, "msedgewebview2.exe"))) return true;
                }
            }
            catch { }
        }
        return false;
    }

    /// <summary>随程序分发的内核是否存在。</summary>
    public static bool LocalRuntimePresent()
    {
        foreach (var d in LocalRuntimeFolders())
        {
            if (File.Exists(Path.Combine(d, "msedgewebview2.exe"))) return true;
        }
        return false;
    }

    /// <summary>缺少内核时给用户看的离线解决说明。</summary>
    public static string MissingRuntimeHelp()
    {
        return
            "这台电脑缺少「Microsoft Edge WebView2 运行时」，游戏界面无法显示。\n\n" +
            "如果这台电脑不能上网，请用下面任意一种离线方式解决：\n\n" +
            "方法一（推荐）：在能上网的电脑上下载 WebView2 离线安装包\n" +
            "    https://go.microsoft.com/fwlink/p/?LinkId=2124701\n" +
            "    （文件名为 MicrosoftEdgeWebview2Setup.exe，约 130 MB）\n" +
            "    拷到这台电脑双击安装即可，装完不用联网。\n\n" +
            "方法二：把另一台已装好 WebView2 的电脑上的内核目录\n" +
            "    C:\\Program Files (x86)\\Microsoft\\EdgeWebView\\Application\\<版本号>\n" +
            "    整个复制到本程序所在目录，改名为 WebView2\\\n" +
            "    （程序会自动识别并使用它，无需安装）\n\n" +
            "说明：Windows 11 和较新的 Windows 10 通常已自带该运行时，\n" +
            "      若提示缺失，多半是被精简版系统删掉了。";
    }

    /// <summary>程序目录下自带的 WebView2 内核：&lt;exe目录&gt;\WebView2\ 或 \WebView2\&lt;版本&gt;。</summary>
    private static IEnumerable<string> LocalRuntimeFolders()
    {
        string[] roots =
        {
            Path.Combine(Paths.ExeDir ?? ".", "WebView2"),
            Path.Combine(Paths.ExeDir ?? ".", "WebView2Runtime"),
        };
        foreach (var root in roots)
        {
            string direct = null;
            try { direct = root; } catch { }
            if (direct == null) continue;

            // 根目录本身就是内核（含 msedgewebview2.exe）
            if (HasBrowser(direct)) yield return direct;

            // 根目录下按版本号建子目录
            string[] subs;
            try { subs = Directory.GetDirectories(root); } catch { subs = Array.Empty<string>(); }
            Array.Sort(subs, StringComparer.OrdinalIgnoreCase);
            Array.Reverse(subs); // 版本号大的优先
            foreach (var s in subs)
            {
                if (HasBrowser(s)) yield return s;
            }
        }
    }

    private static bool HasBrowser(string dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            return File.Exists(Path.Combine(dir, "msedgewebview2.exe"));
        }
        catch { return false; }
    }

}
