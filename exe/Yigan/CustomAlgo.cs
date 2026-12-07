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
