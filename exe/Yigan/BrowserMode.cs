using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Yigan;

/// <summary>
/// 浏览器模式：目标机没有 WebView2 Runtime 时，自动改用系统里已有的浏览器。
///
/// 查找优先级（按用户要求）：Chrome → Edge → 火狐 → 360 → 夸克 → IE
///
/// 不同浏览器的启动方式不一样，这里按内核分类处理：
///   Chromium 系（Chrome / Edge / 360 / 夸克）：--app=URL 得到无地址栏独立窗口
///   Gecko 系（火狐）：没有 --app，退而用 -new-window
///   IE：无法运行 HTML5 游戏，只在提示里说明，不做无意义的尝试
/// </summary>
public static class BrowserMode
{
    private static WebHost _host;
    private static Process _browser;
    private static Thread _watch;

    public static bool Running => _host != null;

    /// <summary>浏览器内核类型。</summary>
    public enum Engine { Chromium, Gecko, Trident }

    public sealed class BrowserInfo
    {
        public string Name;
        public string Path;
        public Engine Engine;
    }

    /// <summary>按优先级列出候选浏览器。</summary>
    private static IEnumerable<BrowserInfo> Candidates()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        // 1) Chrome
        foreach (var p in new[]
        {
            Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(local, @"Google\Chrome\Application\chrome.exe"),
        })
            yield return new BrowserInfo { Name = "Chrome", Path = p, Engine = Engine.Chromium };

        // 2) Edge
        foreach (var p in new[]
        {
            Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"),
        })
            yield return new BrowserInfo { Name = "Edge", Path = p, Engine = Engine.Chromium };

        // 3) 火狐
        foreach (var p in new[]
        {
            Path.Combine(pf, @"Mozilla Firefox\firefox.exe"),
            Path.Combine(pf86, @"Mozilla Firefox\firefox.exe"),
        })
            yield return new BrowserInfo { Name = "Firefox", Path = p, Engine = Engine.Gecko };

        // 4) 360 浏览器（安全/极速，多个常见安装位置）
        foreach (var p in new[]
        {
            Path.Combine(pf86, @"360\360se6\Application\360se.exe"),
            Path.Combine(pf, @"360\360se6\Application\360se.exe"),
            Path.Combine(local, @"360Chrome\Chrome\Application\360chrome.exe"),
            Path.Combine(pf86, @"360Chrome\Chrome\Application\360chrome.exe"),
            Path.Combine(pf, @"360Chrome\Chrome\Application\360chrome.exe"),
            Path.Combine(pf86, @"360\360Chrome\Chrome\Application\360chrome.exe"),
        })
            yield return new BrowserInfo { Name = "360", Path = p, Engine = Engine.Chromium };

        // 5) 夸克
        foreach (var p in new[]
        {
            Path.Combine(local, @"Quark\Quark\Application\quark.exe"),
            Path.Combine(pf86, @"Quark\Quark\Application\quark.exe"),
            Path.Combine(pf, @"Quark\Quark\Application\quark.exe"),
            Path.Combine(local, @"Quark\Application\quark.exe"),
        })
            yield return new BrowserInfo { Name = "Quark", Path = p, Engine = Engine.Chromium };

        // 6) IE（仅用于报错提示，见 MissingBrowserHelp）
        yield return new BrowserInfo
        {
            Name = "IE",
            Path = Path.Combine(pf86, @"Internet Explorer\iexplore.exe"),
            Engine = Engine.Trident,
        };
    }

    /// <summary>返回第一个真实存在的可用浏览器（跳过 IE，它跑不了这个游戏）。</summary>
    public static BrowserInfo FindUsable()
    {
        foreach (var b in Candidates())
        {
            if (b.Engine == Engine.Trident) continue; // IE 不参与
            try { if (File.Exists(b.Path)) return b; } catch { }
        }
        return null;
    }

    /// <summary>兼容旧调用：返回可用浏览器的路径。</summary>
    public static string FindBrowser() => FindUsable()?.Path;

    /// <summary>启动浏览器模式。返回 false 表示没有可用浏览器。</summary>
    public static bool Start(string webRoot, Bridge bridge, Action onBrowserExit)
    {
        var b = FindUsable();
        if (b == null) return false;

        try
        {
            _host = new WebHost();
            _host.ApiHandler = (method, path, body) => BrowserApi.Handle(bridge, method, path, body);
            var startJson = _host.Start(webRoot, 0, Program.ExeVersion);
            var url = "http://127.0.0.1:" + _host.Port + "/index.html?bridge=" + _host.Port;

            // 独立的浏览器配置目录，避免和用户日常浏览混在一起
            var profile = Path.Combine(Paths.DataDir, "BrowserProfile-" + b.Name);
            Directory.CreateDirectory(profile);

            var args = b.Engine switch
            {
                // Chromium 系：--app 得到无地址栏独立窗口
                Engine.Chromium =>
                    "--app=\"" + url + "\""
                    + " --user-data-dir=\"" + profile + "\""
                    + " --window-size=1200,820"
                    + " --no-first-run --no-default-browser-check"
                    + " --disable-background-mode"
                    + " --disable-features=Translate",

                // 火狐没有 --app，用独立配置目录 + 新窗口；-kiosk 会全屏，这里不用
                Engine.Gecko =>
                    "-new-window \"" + url + "\""
                    + " -profile \"" + profile + "\""
                    + " -no-remote",

                _ => "\"" + url + "\"",
            };

            var psi = new ProcessStartInfo(b.Path)
            {
                UseShellExecute = false,
                Arguments = args,
            };
            _browser = Process.Start(psi);
            if (_browser == null) return false;

            // 关键：Chromium 系浏览器启动后会立刻 fork 出真正的浏览器进程，
            // 我们拿到的这个 Process 很快 Exit，直接 WaitForExit 会误判「用户关掉了浏览器」，
            // 导致后台服务被停掉，浏览器随即 ERR_CONNECTION_REFUSED。
            // 所以改为轮询：确认浏览器窗口真正消失（连续一段时间没有该浏览器的窗口）后才退出。
            _watch = new Thread(() =>
            {
                try
                {
                    // 先等它把真正的进程拉起来
                    Thread.Sleep(3000);
                    string procName = Path.GetFileNameWithoutExtension(b.Path);
                    int goneTicks = 0;
                    while (goneTicks < 6)   // 连续 6 次（约 6 秒）没有窗口才认为已关闭
                    {
                        Thread.Sleep(1000);
                        bool alive = false;
                        try
                        {
                            foreach (var p in Process.GetProcessesByName(procName))
                            {
                                try
                                {
                                    if (!p.HasExited && p.MainWindowHandle != IntPtr.Zero)
                                    {
                                        alive = true;
                                        break;
                                    }
                                }
                                catch { }
                            }
                        }
                        catch { }
                        if (alive) goneTicks = 0; else goneTicks++;
                    }
                }
                catch { }
                try { _host?.Stop(); } catch { }
                try { onBrowserExit?.Invoke(); } catch { }
            })
            { IsBackground = true, Name = "yigan-browser-watch" };
            _watch.Start();
            return true;
        }
        catch
        {
            try { _host?.Stop(); } catch { }
            _host = null;
            return false;
        }
    }

    public static void Stop()
    {
        try { _browser?.Kill(); } catch { }
        try { _host?.Stop(); } catch { }
        _host = null;
    }

    /// <summary>一个可用浏览器都没有时给用户的说明。</summary>
    public static string MissingBrowserHelp()
    {
        return
            "这台电脑既没有 WebView2 运行时，也没有找到可用的现代浏览器。\n\n" +
            "游戏需要 Chromium 或 Gecko 内核的浏览器（支持 HTML5 + WebGL）。\n" +
            "已按以下顺序查找但都没找到：\n" +
            "    Chrome → Edge → 火狐 → 360 → 夸克\n\n" +
            "说明：IE 无法运行本游戏（不支持 HTML5/WebGL），所以没有使用它。\n\n" +
            "离线解决办法（任选一种）：\n" +
            "1) 在能上网的电脑下载 Chrome 或 Edge 的离线安装包，拷过来安装\n" +
            "2) 在能上网的电脑下载 WebView2 离线安装包\n" +
            "   https://go.microsoft.com/fwlink/p/?LinkId=2124701\n" +
            "3) 把另一台电脑上的 WebView2 内核目录整个复制到本程序目录，\n" +
            "   改名为 WebView2\\（程序会自动识别）";
    }
}
