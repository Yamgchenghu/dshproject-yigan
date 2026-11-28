# 一杆清台 · Windows EXE 版

基于上游 APK 版（`main` 分支）同一套 `web/` 前端，用 **.NET 8 + WPF + WebView2** 打包成
单文件 Windows 桌面程序。游戏逻辑、物理、AI、联机协议全部与 APK 版共用，不另写一份。

当前版本：**1.4.45.1**（= 上游 `1.4.45` + 第 1 次 EXE 修改）

---

## 一、下载与运行

1. 到 Releases 下载 `YiganQingtai-1.4.45.1-win-x64.exe`。
2. 双击即可运行，**无需安装**，也无需单独装 .NET 运行时（已自包含）。
3. 需要 **WebView2 Runtime**。Win10/11 一般已内置；若提示缺失，装一次
   [Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) 即可。

数据位置：exe 同级的 `data\` 目录（不可写时自动退回 `%LOCALAPPDATA%\YiganQingtai\`），
内含 `settings.json`、回放存档 `reviews\`、自测日志 `*.log`。

---

## 二、与 APK 版的区别

| 能力 | APK | EXE |
| --- | --- | --- |
| 跨端联机（PeerJS 配对码） | ✅ | ✅ 与 HTML 版同一套实现 |
| 局域网联机（主机 IP 直连） | ✅ | ✅ 与 APK 完全互通 |
| USB-C 网络共享 / 热点 | ✅ | ✅ 同一 HTTP 通道 |
| USB-C ADB 隧道（数据线） | ✅ 需 adb.exe | — EXE 单向发起，APK 端无需改动 |
| 蓝牙联机（经典 RFCOMM） | ✅ | ✅ 同一帧格式，可与 APK 直连 |
| 回放 / AI / 大模型 / 开发者终端 | ✅ | ✅ |

联机协议见 [PROTOCOL.md](PROTOCOL.md)。核心约定：`netVersion = yigan-lan-3`，
端口默认 `8765`，`POST /sync` 传 JSON，主机为权威方。

### 局域网和安卓连机怎么用
1. 手机和 PC 连同一个 Wi-Fi（或用手机开热点 / USB 网络共享）。
2. PC 上「多人联机 → 局域网 / USB 网络共享 / 热点 → 开服」，记下显示的 `IP:端口`。
3. 手机 APK 里「多人联机 → 局域网」，输入那个 `IP:端口` 加入。
4. 反过来也行：手机开服，PC 输入手机 IP。

> **自动发现**（1.4.37+）：不用手输 IP。手机端在「加入」页点「自动发现主机」，
> 会通过 UDP 8767 广播找到同一网络里的 EXE 主机并自动填入地址。
> EXE 与 APK 使用完全相同的发现协议，可互相发现。

> 浏览器也能直接加入：在任意设备浏览器打开 `http://<主机IP>:8765/` 即可。

### USB-C 数据线联机（ADB 隧道）
只有 EXE 提供这条路：用 `adb` 把 TCP 8765 通过数据线接到手机，不经过 Wi-Fi。

**EXE 加入手机房间**
1. 手机 APK 当房主：多人联机 → 局域网 → 开服。
2. 电脑装 [Android Platform Tools](https://developer.android.com/tools/releases/platform-tools)，
   确保 `adb devices` 能看到手机（手机已开「USB 调试」并授权）。
3. EXE：多人联机 → **USB-C ADB 隧道** → **加入手机房间**。
4. EXE 自动执行 `adb forward tcp:8765 tcp:8765`，然后连 `127.0.0.1:8765`。

**手机加入 EXE 房间**
1. EXE：多人联机 → USB-C ADB 隧道 → **电脑开服（手机加入）**。
2. EXE 开服后执行 `adb reverse tcp:8765 tcp:8765`。
3. 手机 APK 里输入 `127.0.0.1:8765` 加入。

> `adb.exe` 不在 PATH 时，可把 `adb.exe` 和它的 dll 放到 EXE 同级目录。
> 没检测到 adb 时，协议菜单里的「USB-C ADB 隧道」会置灰并说明原因。
> 普通玩家优先用局域网或蓝牙；ADB 适合没网线没 Wi-Fi、但插着数据线的场合。

### 蓝牙和安卓连机怎么用
1. 先在 Windows「设置 → 蓝牙和其他设备」里把手机配对好（手机端也确认配对）。
2. EXE 里「多人联机 → 蓝牙 → 刷新设备」，选中手机 → 「连接加入」；
   或在手机 APK 里当房主，EXE 选设备加入。
3. 蓝牙带宽小，适合没有 Wi-Fi 的场合；有 Wi-Fi 时优先局域网。

---

## 三、从源码构建

前置：Windows 10/11 x64、[.NET SDK 8](https://dotnet.microsoft.com/download)、Node.js（仅用于打前端补丁）。

```powershell
# 1. 取上游前端（保持与 APK 一致）
git checkout origin/main -- web/

# 2. 打 EXE 适配补丁（能力检测层、协议菜单、联机面板、测试钩子）
node exe/apply.js
node --check web/game.js

# 3. 构建
cd exe/Yigan
dotnet build -c Release

# 4. 打包单文件
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true
```

产物：`exe/Yigan/bin/Release/net8.0-windows/win-x64/publish/YiganQingtai.exe`

> `web/` 一旦从上游重新同步，**必须重跑 `node exe/apply.js`**，否则协议菜单会退回 APK 版本。
> `apply.js` 是幂等的，重复执行不会叠加补丁。

---

## 四、测试

EXE 自带四套无界面自测，全部通过才算可发布：

```powershell
$exe = "exe\Yigan\bin\Release\net8.0-windows\win-x64\YiganQingtai.exe"
& $exe --selftest    # 27 项：平台能力、协议菜单、局域网面板、HTTP 往返、版本号
& $exe --nettest     #  8 项：真实 LanHost + HttpClient 模拟 APK 客机
& $exe --pairtest    # 11 项：两个真实主机互连（join / 出杆 / 拒绝旧协议 / 网页加入页）
& $exe --bttest      #  4 项：蓝牙适配器枚举、RFCOMM 监听、无适配器时优雅失败
```

结果写入 exe 同级的 `data\{selftest,nettest,pairtest,bttest}.log`。

当前状态：**50/50 全部通过**。

---

## 五、目录结构

```
exe/
  apply.js              # 把 EXE 适配层打进 web/（幂等）
  snippets/
    caps.js             # 平台能力检测 CAPS / PROTOCOLS / 协议可用性
    protocol.js         # 联机方式选择弹窗
    updateLanUI.js      # 联机面板刷新（局域网/跨端/蓝牙三种形态）
  Yigan/
    Program.cs          # AppVersion / NetVersion
    App.xaml(.cs)       # 启动与 --selftest/--nettest/--pairtest/--bttest 分发
    MainWindow.cs       # WebView2 宿主、原生回调注入
    Bridge.cs           # window.Android 兼容层（C#）
    NativeShim.cs       # 纯 JS 侧 window.Android 兜底
    LanHost.cs          # HTTP 主机（/sync、/ping、/）与网卡枚举
    BtTunnel.cs         # 蓝牙 RFCOMM（Winsock AF_BTH + bthprops）
    UsbTunnel.cs        # adb 隧道（USB-C 数据，需 adb，默认不启用）
    Paths.cs            # 数据目录、Web 资源解包
    SelfTest.cs         # --selftest
    NetTest.cs          # --nettest
    PairTest.cs         # --pairtest
    BtTest.cs           # --bttest
```

---

## 六、常见问题

**开服后手机连不上**
Windows 防火墙首次会弹窗，要允许「专用网络」；确认两台在同一网段；公司/公共 Wi-Fi 常隔离客户端。

**蓝牙面板显示“蓝牙已关闭”**
适配器在但射频没开，去「设置 → 蓝牙和其他设备」打开蓝牙；再确认手机已配对。

**蓝牙面板显示“未检测到蓝牙适配器”**
硬件没有或驱动异常，设备管理器确认。

**USB-C 直连数据面板提示没有 USB 网卡**
在手机上开「USB 网络共享」，而不是只插线；插好后 PC 会多出一个网卡，重新打开面板即可看到。

**版本号怎么看**
设置 → 关于 → 版本号，EXE 版显示 `v1.4.45.1`（APK 是 `v1.4.45`）。
