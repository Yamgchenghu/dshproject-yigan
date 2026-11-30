using System;
using System.IO;
using System.Windows;

namespace Yigan;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            try
            {
                var ex = args.ExceptionObject as Exception;
                MessageBox.Show("发生未处理的错误：\n" + (ex?.Message ?? "unknown"), "一杆清台 EXE",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { }
        };
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                MessageBox.Show("发生未处理的错误：\n" + args.Exception.Message, "一杆清台 EXE",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { }
            args.Handled = true;
        };
        var cmdArgs = Environment.GetCommandLineArgs();

        // 浏览器模式（无 WebView2 时的回退）需要本进程在后台常驻做本地服务，
        // 主窗口会被隐藏。默认 ShutdownMode 是 OnMainWindowClose，
        // 主窗口一隐藏/关闭进程就退出，浏览器随即 ERR_CONNECTION_REFUSED，
        // 所以这里一开始就改成显式关闭，由浏览器退出时主动 Shutdown。
        // 统一设为显式关闭：正常模式下由 MainWindow.Closing 主动 Shutdown，
        // 浏览器模式下由「浏览器进程退出」回调主动 Shutdown。
        // 这样无论走哪条路径，后台服务都不会因为窗口隐藏而提前消失。
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // 安装 / 卸载：安装包就是本 exe 自身，不额外打包一层安装器，
        // 因此目标机不需要 .NET 运行时（本程序是 self-contained）。
        if (HasFlag(cmdArgs, "--uninstall"))
        {
            Setup.RunUninstall(!HasFlag(cmdArgs, "--silent"));
            Shutdown(0);
            return;
        }
        if (HasFlag(cmdArgs, "--install"))
        {
            bool installed = Setup.RunInstall(!HasFlag(cmdArgs, "--silent"));
            if (installed && !HasFlag(cmdArgs, "--nolaunch"))
            {
                // 装完直接从安装目录启动，让用户看到的就是装好的那份
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Setup.InstalledExe)
                    {
                        UseShellExecute = true,
                        WorkingDirectory = Setup.InstallDir,
                    });
                }
                catch { }
            }
            Shutdown(0);
            return;
        }
        if (HasFlag(cmdArgs, "--bttest"))
        {
            var log = BtTest.Run();
            try { Console.Out.Write(log); Console.Out.Flush(); } catch { }
            Shutdown(0);
            return;
        }
        if (Array.Exists(cmdArgs, a => a.Equals("--nettest", StringComparison.OrdinalIgnoreCase)) ||
            Array.Exists(cmdArgs, a => a.Equals("--pairtest", StringComparison.OrdinalIgnoreCase)))
        {
            bool pair = Array.Exists(cmdArgs, a => a.Equals("--pairtest", StringComparison.OrdinalIgnoreCase));
            var log = System.Threading.Tasks.Task.Run(() => pair ? PairTest.RunAsync() : NetTest.RunAsync())
                .GetAwaiter().GetResult();
            string file = Path.Combine(Paths.DataDir, pair ? "pairtest.log" : "nettest.log");
            try { File.WriteAllText(file, log, new System.Text.UTF8Encoding(false)); } catch { }
            try { Console.Out.Write(log); Console.Out.Flush(); } catch { }
            Shutdown(0);
            return;
        }
        // 首次双击（还没安装、也不是从安装目录运行）时询问是否安装。
        // 本程序是 self-contained 的，目标机不需要 .NET 运行时；
        // 安装包就是本 exe 自身，所以不存在「安装器 + 主程序」两份体积。
        // 测试模式不弹安装框，否则自动化会卡在对话框上
        bool testMode = HasFlag(cmdArgs, "--selftest") || HasFlag(cmdArgs, "--nettest")
                        || HasFlag(cmdArgs, "--pairtest") || HasFlag(cmdArgs, "--bttest")
                        || HasFlag(cmdArgs, "--browsermode");
        if (!testMode && !Setup.RunningFromInstallDir && !HasFlag(cmdArgs, "--portable"))
        {
            if (Setup.IsInstalled)
            {
                // 已装过，但用户双击的是下载下来的那份 —— 直接打开已安装版本，避免出现两份
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Setup.InstalledExe)
                    {
                        UseShellExecute = true,
                        WorkingDirectory = Setup.InstallDir,
                    });
                    Shutdown(0);
                    return;
                }
                catch { /* 打不开就按便携方式继续运行 */ }
            }
            else
            {
                var r = MessageBox.Show(
                    "要把「一杆清台」安装到这台电脑吗？\n\n" +
                    "安装位置：\n" + Setup.InstallDir + "\n\n" +
                    "会创建桌面和开始菜单快捷方式，可在「应用和功能」里卸载。\n" +
                    "选「否」则本次直接运行，不安装。",
                    "一杆清台 " + Program.ExeVersion,
                    MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.Cancel)
                {
                    Shutdown(0);
                    return;
                }
                if (r == MessageBoxResult.Yes)
                {
                    if (Setup.RunInstall(ask: false))
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Setup.InstalledExe)
                            {
                                UseShellExecute = true,
                                WorkingDirectory = Setup.InstallDir,
                            });
                        }
                        catch { }
                        Shutdown(0);
                        return;
                    }
                }
            }
        }

        var win = new MainWindow
        {
            SelfTestMode = Array.Exists(cmdArgs, a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)),
            // 强制走浏览器模式，用于验证「没有 WebView2 时的自动回退」
            ForceBrowserMode = HasFlag(cmdArgs, "--browsermode"),
        };
        MainWindow = win;
        win.Show();
    }

    private static bool HasFlag(string[] args, string flag) =>
        Array.Exists(args, a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
}
