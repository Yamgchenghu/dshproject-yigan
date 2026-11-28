using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace Yigan;

/// <summary>程序路径 / 数据目录 / 版本号。</summary>
public static class Paths
{
    /// <summary>exe 所在目录；单文件发布时是 exe 本身的位置。</summary>
    public static string ExeDir
    {
        get
        {
            var p = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(p)) return Path.GetDirectoryName(p);
            return AppDomain.CurrentDomain.BaseDirectory;
        }
    }

    /// <summary>存档 / 设置目录：exe 同级 data（可写）→ 失败则退回 %LOCALAPPDATA%。</summary>
    public static string DataDir
    {
        get
        {
            var local = Path.Combine(ExeDir ?? ".", "data");
            try
            {
                Directory.CreateDirectory(local);
                var probe = Path.Combine(local, ".w");
                File.WriteAllText(probe, "1");
                File.Delete(probe);
                return local;
            }
            catch
            {
                var roaming = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "YiganQingtai");
                Directory.CreateDirectory(roaming);
                return roaming;
            }
        }
    }

    public static string ReplayDir
    {
        get
        {
            var dir = Path.Combine(DataDir, "reviews");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string PrefsFile => Path.Combine(DataDir, "settings.json");
}

/// <summary>把 web 资源释放到临时目录，供 WebView2 通过虚拟域名加载。</summary>
public static class WebAssets
{
    private static readonly string[] Files = { "index.html", "game.js", "style.css", "peerjs.min.js", "icon.png" };

    public static string Prepare()
    {
        var version = Program.AppVersion;
        var dir = Path.Combine(Path.GetTempPath(), "yigan-exe-web-" + version);
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch { }
        Directory.CreateDirectory(dir);
        var asm = Assembly.GetExecutingAssembly();
        foreach (var name in Files)
        {
            using var stream = asm.GetManifestResourceStream("Yigan.Web." + name);
            if (stream == null) continue;
            using var fs = File.Create(Path.Combine(dir, name));
            stream.CopyTo(fs);
        }
        return dir;
    }
}
