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
        if (Array.Exists(cmdArgs, a => a.Equals("--bttest", StringComparison.OrdinalIgnoreCase)))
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
        var win = new MainWindow
        {
            SelfTestMode = Array.Exists(cmdArgs, a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)),
        };
        MainWindow = win;
        win.Show();
    }
}
