using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Yigan;

/// <summary>
/// C++ 自定义算法加载器（Windows 版）。
///
/// 与 Android 的 CustomAlgo.java 等价，但平台接口不同：
///   Android: System.load(.so) + JNI nativeChoose(state) → String
///   Windows: LoadLibrary(.dll) + 导出函数 nativeChoose(state) → const char*
///
/// 因此 EXE 用的插件是 **.dll**（不是 .so）。算法作者需要把
/// Android 的 JNI 入口改成一个普通的 C 导出函数，例如：
///
///   extern "C" __declspec(dllexport)
///   const char* nativeChoose(const char* stateJson) { ... }
///
/// 返回值必须是 JSON，例如：
///   {"id":"A1","power":55,"try":false,"reason":"sample"}
///
/// 仓库里的 algo/custom_algo_sample.cpp 是 Android 版示例，
/// 下方 CustomAlgoSampleDll 注释里给出了对应的 Windows 版写法。
/// </summary>
public static class CustomAlgo
{
    private static readonly object _gate = new object();
    private static IntPtr _lib = IntPtr.Zero;
    private static ChooseFn _choose;
    private static volatile bool _loaded;
    private static volatile string _name = "";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr ChooseFn(IntPtr stateJson);

    public static bool IsLoaded => _loaded;
    public static string Name => _name;

    /// <summary>已加载插件所在路径（供状态显示）。</summary>
    public static string LoadedPath { get; private set; } = "";

    /// <summary>插件目录：&lt;数据目录&gt;\custom-algo\algorithm.dll</summary>
    public static string PluginDir => Path.Combine(Paths.DataDir, "custom-algo");
    public static string PluginPath => Path.Combine(PluginDir, "algorithm.dll");

    /// <summary>加载插件。返回 {"ok":...,"loaded":...,"name":...,"error":...}。</summary>
    public static string Load(string path, string label)
    {
        lock (_gate)
        {
            try
            {
                // 已经是同一个文件：直接返回当前状态
                if (_loaded && !string.IsNullOrEmpty(LoadedPath) &&
                    string.Equals(Path.GetFullPath(path), Path.GetFullPath(LoadedPath),
                                  StringComparison.OrdinalIgnoreCase))
                    return StatusJson(true, "");

                // 换算法：先卸载旧的。这样玩家可以在内置算法之间自由切换，
                // 不用重启程序。
                if (_loaded) Unload();

                if (!File.Exists(path))
                    return StatusJson(false, "插件文件不存在：" + path);

                // Windows 的 LoadLibrary 不做架构校验，先确认位数，避免加载后崩溃
                if (!IsArchitectureMatch(path, out string archErr))
                    return StatusJson(false, archErr);

                IntPtr lib = NativeLibrary.Load(path);
                if (lib == IntPtr.Zero)
                    return StatusJson(false, "加载失败：" + Marshal.GetLastWin32Error());

                IntPtr fn;
                try
                {
                    fn = NativeLibrary.GetExport(lib, "nativeChoose");
                }
                catch
                {
                    NativeLibrary.Free(lib);
                    return StatusJson(false, "插件缺少导出函数 nativeChoose");
                }
                if (fn == IntPtr.Zero)
                {
                    NativeLibrary.Free(lib);
                    return StatusJson(false, "插件缺少导出函数 nativeChoose");
                }

                _lib = lib;
                _choose = Marshal.GetDelegateForFunctionPointer<ChooseFn>(fn);
                _name = label ?? "";
                LoadedPath = path;
                _loaded = true;
                return StatusJson(true, "");
            }
            catch (Exception e)
            {
                return StatusJson(false, e.Message);
            }
        }
    }

    /// <summary>调用算法。stateJson 原样传入，返回插件给出的 JSON。</summary>
    public static string Choose(string stateJson)
    {
        if (!_loaded) return "{\"error\":\"未加载自定义算法\"}";
        IntPtr buf = IntPtr.Zero;
        try
        {
            var input = stateJson ?? "{}";
            // 用 UTF-8 传参，插件按 const char* 读取
            var bytes = Encoding.UTF8.GetBytes(input + "\0");
            buf = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, buf, bytes.Length);

            IntPtr ret = _choose(buf);
            if (ret == IntPtr.Zero) return "{\"error\":\"算法返回空指针\"}";

            string text = Marshal.PtrToStringUTF8(ret) ?? "";
            if (string.IsNullOrWhiteSpace(text)) return "{\"error\":\"算法返回空字符串\"}";
            return text;
        }
        catch (Exception e)
        {
            // 插件内部崩溃不能拖垮整个程序，这里兜住并回传错误
            return "{\"error\":" + Json.Str(e.Message) + "}";
        }
        finally
        {
            if (buf != IntPtr.Zero) { try { Marshal.FreeHGlobal(buf); } catch { } }
        }
    }

    /// <summary>卸载插件（主要用于切换/退出）。</summary>
    public static void Unload()
    {
        lock (_gate)
        {
            try
            {
                if (_lib != IntPtr.Zero) NativeLibrary.Free(_lib);
            }
            catch { }
            _lib = IntPtr.Zero;
            _choose = null;
            _loaded = false;
            LoadedPath = "";
        }
    }

    public static string Status() => StatusJson(_loaded, "");

    // ---------------------------------------------------------------- 内置算法
    /// <summary>
    /// 内置算法清单。这些是「一杆清台 AI 算法对抗赛」的优胜作品，
    /// 编译成 DLL 后以嵌入资源的形式打包进 EXE，用户开箱即用，不需要另外下载插件。
    ///
    /// 名字 → 资源名。资源名规则：Yigan.BuiltinAlgo.&lt;名字&gt;.dll
    /// </summary>
    public static readonly string[] BuiltinNames = { "deepseek", "qwen", "minimax" };

    /// <summary>内置算法的展示名。</summary>
    public static string BuiltinLabel(string name) => name switch
    {
        "deepseek" => "DeepSeek V4.1 Flash High",
        "qwen"     => "Qwen4-Max Low",
        "minimax"  => "MiniMax M3.1 Flash High",
        _          => name,
    };

    /// <summary>把内置算法解包到插件目录，返回 DLL 路径；失败返回 null。</summary>
    public static string ExtractBuiltin(string name)
    {
        try
        {
            if (Array.IndexOf(BuiltinNames, name) < 0) return null;
            var dir = Path.Combine(Paths.DataDir, "builtin-algo");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, name + ".dll");

            // 已经解包过且大小一致就直接复用
            var asm = typeof(CustomAlgo).Assembly;
            using var stream = asm.GetManifestResourceStream("Yigan.BuiltinAlgo." + name + ".dll");
            if (stream == null) return null;
            if (File.Exists(target) && new FileInfo(target).Length == stream.Length) return target;

            using (var fs = File.Create(target)) stream.CopyTo(fs);
            return target;
        }
        catch { return null; }
    }

    /// <summary>加载指定名字的内置算法。</summary>
    public static string LoadBuiltin(string name)
    {
        var path = ExtractBuiltin(name);
        if (path == null) return StatusJson(false, "内置算法不存在：" + name);
        return Load(path, BuiltinLabel(name));
    }

    /// <summary>列出内置算法（供页面显示）。返回 JSON 数组字符串。</summary>
    public static string BuiltinListJson()
    {
        var sb = new StringBuilder("[");
        for (int i = 0; i < BuiltinNames.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("{\"id\":").Append(Json.Str(BuiltinNames[i]));
            sb.Append(",\"label\":").Append(Json.Str(BuiltinLabel(BuiltinNames[i])));
            sb.Append('}');
        }
        sb.Append(']');
        return sb.ToString();
    }

    private static string StatusJson(bool ok, string error)
    {
        var sb = new StringBuilder();
        sb.Append("{\"ok\":").Append(ok ? "true" : "false");
        sb.Append(",\"loaded\":").Append(_loaded ? "true" : "false");
        sb.Append(",\"name\":").Append(Json.Str(_name ?? ""));
        sb.Append(",\"path\":").Append(Json.Str(LoadedPath ?? ""));
        sb.Append(",\"error\":").Append(Json.Str(error ?? ""));
        sb.Append('}');
        return sb.ToString();
    }

    /// <summary>检查 DLL 的位数是否与当前进程一致（都是 x64）。</summary>
    private static bool IsArchitectureMatch(string path, out string error)
    {
        error = "";
        try
        {
            using var fs = File.OpenRead(path);
            using var br = new BinaryReader(fs);
            if (fs.Length < 0x40) { error = "文件太小，不是有效的 DLL"; return false; }
            fs.Seek(0x3C, SeekOrigin.Begin);
            int peOffset = br.ReadInt32();
            if (peOffset <= 0 || peOffset + 6 > fs.Length) { error = "不是有效的 DLL"; return false; }
            fs.Seek(peOffset, SeekOrigin.Begin);
            if (br.ReadUInt32() != 0x00004550) { error = "不是有效的 DLL"; return false; }
            ushort machine = br.ReadUInt16();
            // 0x8664 = x64, 0x14c = x86, 0xAA64 = ARM64
            if (machine != 0x8664)
            {
                error = machine == 0x14c
                    ? "这是 32 位 DLL，本程序是 64 位，无法加载。请用 x64 重新编译。"
                    : "DLL 架构不匹配（需要 x64）";
                return false;
            }
            return true;
        }
        catch (Exception e)
        {
            error = "读取 DLL 失败：" + e.Message;
            return false;
        }
    }
}
