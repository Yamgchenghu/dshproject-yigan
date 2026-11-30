using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;

namespace Yigan;

/// <summary>
/// 安装 / 卸载逻辑。
///
/// 设计要点：安装包就是主程序本身（同一个自包含 exe），不额外打包一层安装器。
/// 好处是体积不翻倍，且目标机不需要任何运行时依赖 —— 主程序本身就是 self-contained。
///
///   YiganQingtai.exe                 正常游玩
///   YiganQingtai.exe --install       安装（复制到 %LOCALAPPDATA%\Programs\YiganQingtai、建快捷方式、写卸载项）
///   YiganQingtai.exe --uninstall     卸载
/// </summary>
public static class Setup
{
    public const string AppName = "一杆清台";
    public const string AppId = "YiganQingtai";
    public const string ExeName = "YiganQingtai.exe";
    public const string Publisher = "DSH";

    public static string InstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", AppId);

    public static string InstalledExe => Path.Combine(InstallDir, ExeName);

    /// <summary>当前进程的 exe 路径（单文件发布时是 exe 本身，不是解包目录）。</summary>
    public static string SelfPath
    {
        get
        {
            var p = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
            return Path.Combine(AppContext.BaseDirectory, ExeName);
        }
    }

    /// <summary>是否已经安装（安装目录里有 exe，且当前不是从安装目录运行的）。</summary>
    public static bool IsInstalled
    {
        get
        {
            try
            {
                if (!File.Exists(InstalledExe)) return false;
                return !string.Equals(
                    Path.GetFullPath(SelfPath), Path.GetFullPath(InstalledExe),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    /// <summary>当前是否从安装目录运行。</summary>
    public static bool RunningFromInstallDir
    {
        get
        {
            try
            {
                return string.Equals(
                    Path.GetDirectoryName(Path.GetFullPath(SelfPath)),
                    Path.GetFullPath(InstallDir),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    // ---------- 入口 ----------

    /// <summary>执行安装。返回 true 表示已安装（或用户选择跳过）。</summary>
    public static bool RunInstall(bool ask)
    {
        if (RunningFromInstallDir) return true;

        if (ask)
        {
            var r = MessageBox.Show(
                "把「" + AppName + "」安装到这台电脑吗？\n\n" +
                "安装位置：\n" + InstallDir + "\n\n" +
                "会创建桌面和开始菜单快捷方式，可在「应用和功能」里卸载。\n" +
                "游戏存档和设置会保留。",
                AppName + " " + Program.ExeVersion,
                MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return false;
        }

        try
        {
            Directory.CreateDirectory(InstallDir);

            // 覆盖前先结束安装目录里正在运行的旧版本
            KillRunning(InstalledExe);

            var self = SelfPath;
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(InstalledExe),
                               StringComparison.OrdinalIgnoreCase))
            {
                // 先写 .new 再替换，避免中途失败留下坏文件
                var tmp = InstalledExe + ".new";
                File.Copy(self, tmp, true);
                if (File.Exists(InstalledExe)) File.Delete(InstalledExe);
                File.Move(tmp, InstalledExe);
            }

            var icon = InstalledExe + ",0";
            CreateShortcut(DesktopShortcut(), InstalledExe, InstallDir, icon, AppName);
            var sm = StartMenuFolder();
            Directory.CreateDirectory(sm);
            CreateShortcut(Path.Combine(sm, AppName + ".lnk"), InstalledExe, InstallDir, icon, AppName);

            WriteUninstallEntry();
            return true;
        }
        catch (Exception e)
        {
            MessageBox.Show("安装失败：\n\n" + e.Message, AppName,
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>执行卸载（卸载程序就是安装目录里的同一个 exe，用 --uninstall 触发）。</summary>
    public static void RunUninstall(bool ask)
    {
        if (ask)
        {
            var r = MessageBox.Show(
                "确定要卸载「" + AppName + "」吗？\n\n" +
                "程序文件和快捷方式会被删除，游戏存档与设置会保留。",
                AppName, MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return;
        }

        KillRunning(InstalledExe);

        TryDelete(DesktopShortcut());
        var sm = StartMenuFolder();
        TryDelete(Path.Combine(sm, AppName + ".lnk"));
        try
        {
            if (Directory.Exists(sm) && Directory.GetFileSystemEntries(sm).Length == 0)
                Directory.Delete(sm);
        }
        catch { }

        DeleteUninstallEntry();

        // 删程序文件，保留 data（存档/设置）。
        // 本进程可能正从 InstallDir 运行，自己的 exe 删不掉，交给 cmd 延迟删除。
        bool selfInside = RunningFromInstallDir;
        var self = SelfPath;
        try
        {
            if (Directory.Exists(InstallDir))
            {
                foreach (var f in Directory.GetFiles(InstallDir))
                {
                    if (selfInside && string.Equals(Path.GetFullPath(f), Path.GetFullPath(self),
                                                    StringComparison.OrdinalIgnoreCase))
                        continue;
                    TryDelete(f);
                }
                foreach (var d in Directory.GetDirectories(InstallDir))
                {
                    if (string.Equals(Path.GetFileName(d), "data", StringComparison.OrdinalIgnoreCase))
                        continue;
                    try { Directory.Delete(d, true); } catch { }
                }
            }
        }
        catch { }

        if (selfInside)
        {
            try
            {
                var cmd = "/c ping 127.0.0.1 -n 2 >nul & del /f /q \"" + self + "\"";
                Process.Start(new ProcessStartInfo("cmd.exe", cmd)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
            }
            catch { }
        }
    }

    // ---------- 快捷方式 ----------

    private static string DesktopShortcut() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");

    private static string StartMenuFolder() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppId);

    private static void CreateShortcut(string lnkPath, string target, string workDir, string icon, string desc)
    {
        try
        {
            var dir = Path.GetDirectoryName(lnkPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic sc = shell.CreateShortcut(lnkPath);
            sc.TargetPath = target;
            sc.WorkingDirectory = workDir;
            sc.IconLocation = icon;
            sc.Description = desc;
            sc.Save();
            Marshal.FinalReleaseComObject(sc);
            Marshal.FinalReleaseComObject(shell);
        }
        catch { }
    }

    // ---------- 注册表 ----------

    private const string UninstallKey =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\YiganQingtai";

    private static void WriteUninstallEntry()
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
            if (k == null) return;
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", Program.ExeVersion);
            k.SetValue("Publisher", Publisher);
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("DisplayIcon", InstalledExe + ",0");
            // 卸载走同一个 exe 的 --uninstall，所以删掉原始安装包也不影响卸载
            k.SetValue("UninstallString", "\"" + InstalledExe + "\" --uninstall");
            k.SetValue("QuietUninstallString", "\"" + InstalledExe + "\" --uninstall --silent");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            try
            {
                k.SetValue("EstimatedSize",
                    (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
            }
            catch { }
        }
        catch { }
    }

    private static void DeleteUninstallEntry()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
    }

    // ---------- 工具 ----------

    private static void KillRunning(string exePath)
    {
        try
        {
            var name = Path.GetFileNameWithoutExtension(exePath);
            var selfPid = Environment.ProcessId;
            foreach (var p in Process.GetProcessesByName(name))
            {
                if (p.Id == selfPid) continue;
                try { p.Kill(); p.WaitForExit(4000); } catch { }
            }
        }
        catch { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
