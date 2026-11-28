using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Yigan;

/// <summary>
/// 经典蓝牙 RFCOMM 通道（Windows 侧）。
///
/// 与 APK 的 MainActivity 保持完全一致的线格式：
///   帧 = 4 字节大端长度 + UTF-8 JSON
///   host  : 监听 RFCOMM 服务，收到请求放入 inbox，由 JS 轮询 btPoll
///   guest : 连接远端 RFCOMM 服务，发出的请求通过 __nativeBtResult 回投给 JS
///
/// Windows 上用 Winsock 的 AF_BTH（蓝牙套接字）实现，不依赖任何第三方库。
/// </summary>
public static class BtTunnel
{
    // 与 APK MainActivity.BT_UUID 相同，保证 EXE 与 APK 能互相发现
    private static readonly Guid ServiceUuid = new("8b6d6f3a-2c1d-4e6f-9a7b-1f2e3d4c5b6a");

    private const int AF_BTH = 32;
    private const int BTHPROTO_RFCOMM = 3;
    private const int SOCK_STREAM = 1;
    private const int BTH_ADDR_STR_LEN = 32;

    private static readonly object Gate = new();
    private static Socket _listen;
    private static Socket _conn;
    private static Thread _acceptThread;
    private static Thread _readThread;
    private static volatile bool _running;
    private static volatile bool _host;
    private static readonly ConcurrentQueue<string> Inbox = new();
    private static Action<bool, string> _statusSink;

    public static bool Running => _running;
    public static bool Connected => _conn != null && _conn.Connected;

    /// <summary>主窗口在初始化时注入回调，用来触发 window.__nativeBtStatus。</summary>
    public static void SetStatusSink(Action<bool, string> sink) => _statusSink = sink;

    private static void Status(bool connected, string error)
    {
        try { _statusSink?.Invoke(connected, error ?? ""); } catch { }
    }

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int WSAStringToAddress(string addressString, int addressFamily, IntPtr lpProtocolInfo,
        byte[] lpAddress, ref int lpAddressLength);

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int WSAAddressToString(byte[] lpsaAddress, int dwAddressLength, IntPtr lpProtocolInfo,
        StringBuilder lpszAddressString, ref int lpdwAddressStringLength);

    /// <summary>把 "AA:BB:CC:DD:EE:FF" 解析成 SOCKADDR_BTH 字节。</summary>
    private static byte[] AddressFromString(string mac)
    {
        var buf = new byte[40];
        int len = buf.Length;
        int rc = WSAStringToAddress(mac, AF_BTH, IntPtr.Zero, buf, ref len);
        if (rc != 0)
            throw new InvalidOperationException("蓝牙地址无效：" + mac);
        return buf;
    }

    /// <summary>构造 SOCKADDR_BTH（30 字节）：family(2) + btAddr(8) + serviceClassId(16) + port(4)。</summary>
    private static SocketAddress MakeBthAddress(string mac, Guid service, int port)
    {
        var sa = new SocketAddress((AddressFamily)AF_BTH, 30);
        sa[0] = (byte)AF_BTH;
        sa[1] = 0;
        // btAddr: 8 字节，全 0 表示 BDADDR_ANY
        if (!string.IsNullOrEmpty(mac) && mac != "00:00:00:00:00:00")
        {
            var parts = mac.Split(':');
            if (parts.Length == 6)
            {
                for (int i = 0; i < 6; i++)
                {
                    // 蓝牙地址按小端存放：sa[2..9] 依次是 addr 的低字节到高字节
                    sa[2 + i] = Convert.ToByte(parts[5 - i], 16);
                }
            }
        }
        if (service != Guid.Empty)
        {
            var g = service.ToByteArray();
            for (int i = 0; i < 16; i++) sa[10 + i] = g[i];
        }
        sa[26] = (byte)(port >> 24);
        sa[27] = (byte)(port >> 16);
        sa[28] = (byte)(port >> 8);
        sa[29] = (byte)port;
        return sa;
    }

    private static Socket NewBthSocket()
    {
        var s = new Socket((AddressFamily)AF_BTH, SocketType.Stream, (ProtocolType)BTHPROTO_RFCOMM);
        return s;
    }

    // ---------------- 房主 ----------------

    public static string HostStart()
    {
        try
        {
            StopInternal();
            var listen = NewBthSocket();
            var any = MakeBthAddress(null, ServiceUuid, 0);
            listen.Bind(new BthEndPoint(any));
            listen.Listen(1);
            _listen = listen;
            _host = true;
            _running = true;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "yigan-bt-accept" };
            _acceptThread.Start();
            return JsonSerializer.Serialize(new { ok = true, name = "一杆清台 EXE" });
        }
        catch (Exception e)
        {
            StopInternal();
            return JsonSerializer.Serialize(new { ok = false, error = Describe(e) });
        }
    }

    private static void AcceptLoop()
    {
        while (_running)
        {
            try
            {
                var sock = _listen.Accept();
                _conn = sock;
                Status(true, "");
                StartRead(sock);
            }
            catch (Exception e)
            {
                if (_running) Status(false, "蓝牙连接断开：" + Describe(e));
                break;
            }
        }
    }

    // ---------------- 客机 ----------------

    public static string Connect(string mac)
    {
        try
        {
            StopInternal();
            if (string.IsNullOrWhiteSpace(mac))
                return JsonSerializer.Serialize(new { ok = false, error = "请先选择已配对设备" });
            _host = false;
            _running = true;
            var sock = NewBthSocket();
            var target = new BthEndPoint(MakeBthAddress(mac, ServiceUuid, 0));
            new Thread(() =>
            {
                try
                {
                    sock.Connect(target);
                    _conn = sock;
                    Status(true, "");
                    StartRead(sock);
                }
                catch (Exception e)
                {
                    Status(false, "连接失败：" + Describe(e));
                    try { sock.Dispose(); } catch { }
                    _running = false;
                }
            }) { IsBackground = true, Name = "yigan-bt-connect" }.Start();
            return JsonSerializer.Serialize(new { ok = true, connecting = true });
        }
        catch (Exception e)
        {
            return JsonSerializer.Serialize(new { ok = false, error = Describe(e) });
        }
    }

    // ---------------- 读写 ----------------

    private static void StartRead(Socket sock)
    {
        if (_readThread != null) return;
        _readThread = new Thread(() =>
        {
            var header = new byte[4];
            try
            {
                while (_running && sock.Connected)
                {
                    if (!ReadExact(sock, header, 4)) break;
                    int len = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
                    if (len <= 0 || len > 512 * 1024) break;
                    var body = new byte[len];
                    if (!ReadExact(sock, body, len)) break;
                    string json = Encoding.UTF8.GetString(body);
                    if (_host)
                    {
                        Inbox.Enqueue(json);
                    }
                    else
                    {
                        try
                        {
                            using var d = JsonDocument.Parse(json);
                            string id = d.RootElement.TryGetProperty("id", out var i) ? i.GetString() : "";
                            string payload = d.RootElement.TryGetProperty("body", out var b) ? b.GetString() : "{}";
                            _resultSink?.Invoke(id ?? "", payload ?? "{}");
                        }
                        catch { }
                    }
                }
            }
            catch { }
            finally
            {
                Status(false, "蓝牙连接已断开");
            }
        }) { IsBackground = true, Name = "yigan-bt-read" };
        _readThread.Start();
    }

    private static Action<string, string> _resultSink;
    public static void SetResultSink(Action<string, string> sink) => _resultSink = sink;

    private static bool ReadExact(Socket sock, byte[] buf, int count)
    {
        int got = 0;
        while (got < count)
        {
            int n = sock.Receive(buf, got, count - got, SocketFlags.None);
            if (n <= 0) return false;
            got += n;
        }
        return true;
    }

    private static void WriteFrame(string json)
    {
        var sock = _conn;
        if (sock == null) return;
        try
        {
            var data = Encoding.UTF8.GetBytes(json);
            var frame = new byte[4 + data.Length];
            frame[0] = (byte)(data.Length >> 24);
            frame[1] = (byte)(data.Length >> 16);
            frame[2] = (byte)(data.Length >> 8);
            frame[3] = (byte)data.Length;
            Array.Copy(data, 0, frame, 4, data.Length);
            lock (Gate) { sock.Send(frame); }
        }
        catch { Status(false, "蓝牙写入失败"); }
    }

    public static string Poll()
    {
        var list = new List<string>();
        int n = 0;
        while (n < 16 && Inbox.TryDequeue(out var item)) { list.Add(item); n++; }
        return JsonSerializer.Serialize(list);
    }

    public static void Reply(string id, string body) =>
        WriteFrame(JsonSerializer.Serialize(new { id = id ?? "", body = body ?? "{}" }));

    public static void Request(string id, string body) =>
        WriteFrame(JsonSerializer.Serialize(new { id = id ?? "", body = body ?? "{}" }));

    public static void Stop()
    {
        StopInternal();
    }

    private static void StopInternal()
    {
        _running = false;
        try { _listen?.Dispose(); } catch { }
        try { _conn?.Dispose(); } catch { }
        _listen = null;
        _conn = null;
        _readThread = null;
        _acceptThread = null;
        Inbox.Clear();
        _host = false;
    }

    // ---------------- 设备枚举 ----------------

    /// <summary>已配对的经典蓝牙设备（对应 APK 的 btBonded）。</summary>
    public static string BondedJson()
    {
        var list = new List<object>();
        try
        {
            foreach (var (name, mac) in PairedDevices())
                list.Add(new { name, address = mac });
        }
        catch { }
        return JsonSerializer.Serialize(list);
    }

    public static string StatusJson()
    {
        bool hasRadio = false;
        try { hasRadio = EnumerateRadios().Count > 0; } catch { }
        var bonded = new List<(string name, string mac)>();
        try { bonded = PairedDevices(); } catch { }
        bool adapterPresent = hasRadio || BluetoothAdapterPresent();
        string hint;
        if (!adapterPresent)
            hint = "未检测到蓝牙适配器，请在设备管理器确认蓝牙硬件已启用。";
        else if (!hasRadio)
            hint = "蓝牙已关闭：请在 Windows「设置 → 蓝牙和其他设备」中打开蓝牙后重试。";
        else if (bonded.Count == 0)
            hint = "还没有已配对的设备：请先在 Windows「设置 → 蓝牙和其他设备」中与手机配对。";
        else
            hint = "已配对 " + bonded.Count + " 台设备，可直接选择加入。";
        return JsonSerializer.Serialize(new
        {
            state = _running ? (Connected ? "connected" : (_host ? "listening" : "connecting")) : "idle",
            connected = Connected,
            host = _host,
            hasRadio,
            adapterPresent,
            bonded = bonded.Count,
            hint,
        });
    }

    /// <summary>硬件在但射频关闭时，BluetoothFindFirstRadio 返回 0，用 PnP 再确认一次。</summary>
    private static bool BluetoothAdapterPresent()
    {
        try
        {
            const string key = @"SYSTEM\CurrentControlSet\Control\Class\{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}";
            using var baseKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
            if (baseKey == null) return false;
            foreach (var sub in baseKey.GetSubKeyNames())
            {
                using var dev = baseKey.OpenSubKey(sub);
                if (dev?.GetValue("ProviderName") != null) return true;
            }
        }
        catch { }
        return false;
    }

    private readonly struct RadioDevice
    {
        public readonly string name;
        public readonly string mac;
        public RadioDevice(string n, string m) { name = n; mac = m; }
    }
    // BLUETOOTH_DEVICE_INFO 只需前几个字段即可读名字/地址
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_DEVICE_INFO
    {
        public int dwSize;
        public long Address;
        public int ulClassofDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
        public long stLastSeen;
        public long stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
    }

    private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public int dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [DllImport("bthprops.cpl", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS p, ref BLUETOOTH_DEVICE_INFO info);

    [DllImport("bthprops.cpl", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindNextDevice(IntPtr h, ref BLUETOOTH_DEVICE_INFO info);

    [DllImport("bthprops.cpl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindDeviceClose(IntPtr h);

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS p, out IntPtr radio);

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_FIND_RADIO_PARAMS { public int dwSize; }

    [DllImport("bthprops.cpl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindRadioClose(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr h);

    private static List<RadioDevice> EnumerateRadios()
    {
        var result = new List<RadioDevice>();
        var prm = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
        IntPtr hFind = BluetoothFindFirstRadio(ref prm, out IntPtr radio);
        if (hFind == IntPtr.Zero) return result;
        try
        {
            int index = 0;
            while (radio != IntPtr.Zero)
            {
                result.Add(new RadioDevice("本地蓝牙 #" + (++index), ""));
                try { CloseHandle(radio); } catch { }
                var next = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
                if (!BluetoothFindNextRadio(hFind, out radio)) break;
                _ = next;
            }
        }
        catch { }
        finally { try { BluetoothFindRadioClose(hFind); } catch { } }
        return result;
    }

    [DllImport("bthprops.cpl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindNextRadio(IntPtr hFind, out IntPtr radio);

    /// <summary>枚举已配对设备（含名字与 MAC）。</summary>
    public static List<(string name, string mac)> PairedDevices()
    {
        var list = new List<(string, string)>();
        var prm = new BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
            fReturnAuthenticated = true,
            fReturnRemembered = true,
            fReturnConnected = true,
            fReturnUnknown = false,
            fIssueInquiry = false,
            cTimeoutMultiplier = 1,
        };
        var info = new BLUETOOTH_DEVICE_INFO { dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>() };
        IntPtr h = BluetoothFindFirstDevice(ref prm, ref info);
        if (h == IntPtr.Zero) return list;
        try
        {
            do
            {
                string mac = FormatAddress(info.Address);
                list.Add((string.IsNullOrWhiteSpace(info.szName) ? mac : info.szName, mac));
                info.dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>();
            } while (BluetoothFindNextDevice(h, ref info));
        }
        finally { try { BluetoothFindDeviceClose(h); } catch { } }
        return list;
    }

    private static string FormatAddress(long addr)
    {
        var b = BitConverter.GetBytes(addr);
        // 蓝牙地址在 BLUETOOTH_ADDRESS 中为 6 字节小端
        return string.Format("{0:X2}:{1:X2}:{2:X2}:{3:X2}:{4:X2}:{5:X2}", b[5], b[4], b[3], b[2], b[1], b[0]);
    }

    private static string Describe(Exception e)
    {
        if (e is SocketException se)
        {
            return se.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => "远端未开启蓝牙房或未配对",
                SocketError.TimedOut => "蓝牙连接超时",
                SocketError.HostUnreachable or SocketError.HostDown => "蓝牙设备不可达，请确认已配对且蓝牙已开启",
                _ => "蓝牙错误：" + se.Message,
            };
        }
        return e.Message;
    }

    /// <summary>SOCKADDR_BTH 的托管表示，供 Socket.Bind / Connect 使用。</summary>
    private sealed class BthEndPoint : EndPoint
    {
        private readonly SocketAddress _sa;
        public BthEndPoint(SocketAddress sa) { _sa = sa; }
        public override AddressFamily AddressFamily => (AddressFamily)AF_BTH;
        public override SocketAddress Serialize() => _sa;
        public override EndPoint Create(SocketAddress socketAddress) => new BthEndPoint(socketAddress);
    }
}
