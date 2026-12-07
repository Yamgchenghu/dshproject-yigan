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
    // 不再硬编码文件名：上游 1.5.4 起 web/ 多了 bots/ 子目录（三个 WASM 模型），
    // 写死列表会把它们漏掉。这里改成枚举所有以 Yigan.Web. 开头的资源，
    // 并把资源名里的 "." 还原成目录分隔符。
    private const string ResourcePrefix = "Yigan.Web.";

    public static string Prepare()
    {
        var version = Program.ExeVersion;
        var dir = Path.Combine(Path.GetTempPath(), "yigan-exe-web-" + version);
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch { }
        Directory.CreateDirectory(dir);

        var asm = Assembly.GetExecutingAssembly();
        foreach (var res in asm.GetManifestResourceNames())
        {
            if (!res.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;

            // 资源名形如 Yigan.Web.peerjs.min.js。MSBuild 用 "." 当分隔符，
            // 目录分隔符和文件名里本来就有的点混在一起，无法直接区分。
            //
            // 已知 web/ 下的子目录只有 bots 和 avatars（2.1.11），
            // 把它们的 "<dir>." 前缀换回目录分隔符即可；其余的点原样保留，
            // 这样 peerjs.min.js 这类带点的文件名才不会被打散。
            var rel = res.Substring(ResourcePrefix.Length);
            foreach (var sub in new[] { "bots", "avatars" })
            {
                if (rel.StartsWith(sub + ".", StringComparison.Ordinal))
                {
                    rel = sub + Path.DirectorySeparatorChar + rel.Substring(sub.Length + 1);
                    break;
                }
            }
            var full = Path.Combine(dir, rel);
            var parent = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            using var stream = asm.GetManifestResourceStream(res);
            if (stream == null) continue;
            using var fs = File.Create(full);
            stream.CopyTo(fs);
        }
        return dir;
    }
}
