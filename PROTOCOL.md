# 联机协议（APK / EXE）

一套协议三种承载：**Wi-Fi / USB 网络共享 / 手机热点** 都走 HTTP `POST /sync`，
**蓝牙** 走 RFCOMM 二进制帧，**跨端** 走 PeerJS(WebRTC)。

- 网络协议版本：`yigan-lan-3`（两端必须一致，否则拒绝加入）
- 主机（房主）是唯一权威方，客机只提交动作、拉取快照
- 端口默认 `8765`，可改

---

## 一、HTTP 通道（局域网 / USB 网络共享 / 热点）

APK 的 `LanHost.java` 与 EXE 的 `LanHost.cs` 都只是**极简 JSON 中转**，
协议本身完全由 `web/game.js` 拥有，因此两端天然互通。

### 1. `GET /ping`
探活，用来确认对方是不是同款服务。

```json
{"ok":true,"app":"yigan-exe","version":"1.4.33.1","port":8765,"web":true}
```

APK 端为 `{"ok":true,"app":"yigan-apk",...}`；`web:true` 表示该主机同时提供浏览器加入页。

### 2. `POST /sync` — 加入

```json
{"join":true,"name":"player","appVersion":"1.4.33","netVersion":"yigan-lan-3"}
```

返回：

```json
{"ok":true,"player":1,"version":1,"state":{"mode":"8ball","balls":[],"phase":"aim",...}}
```

`netVersion` 不一致时返回 `{"ok":false,"error":"协议不一致"}`。

### 3. `POST /sync` — 拉取 / 动作

```json
{"since":12,"clientId":"guest","action":{"type":"shot","angle":0.3,"power":0.6,"cue":{"x":250,"y":275}}}
```

或客户端回合的最终状态：

```json
{"since":12,"clientId":"guest","action":{"type":"shot-final","state":{"...":"..."}}}
```

返回 `{ok,version,events,state?}`。

### 4. 快照字段
`state` 含 `mode`、`R`、`balls`、`players`、`current`、`phase`、`scores`、`physics`、`log`、
`ballInHand`、`snooker` 等。EXE 只要输出同样的 JSON 字段即可与 APK 互通。

### 5. 服务端约束（两端一致）
| 项 | 值 |
| --- | --- |
| 请求体上限 | 256 KiB（超出回 `413 {"ok":false,"error":"too large"}`） |
| 长轮询等待 | 12 秒无事件回 `504`，客户端立即重试 |
| CORS | 允许任意来源，便于浏览器加入页 |
| `GET /` | 返回可直接加入的网页版（EXE 额外注入 `window.__YIGAN_CLIENT`） |

### 6. 无网/特殊网络
- **USB 网络共享**：手机开启「USB 网络共享」→ PC 或另一台手机拿到同一网段 IP → 主机开服，客机输 IP。
  1.4.33 起 `usbdata` 通道就是这条，不需要 adb。
- **手机热点 / 仅局域网热点**：手机开热点（或 `LocalOnlyHotspot`），另一台连上后输主机 IP。
- **防火墙**：Windows 首次监听会弹窗，需允许「专用网络」。

---

## 二、蓝牙通道（RFCOMM）

APK 与 EXE 用**同一套帧格式**，因此 APK↔APK、APK↔EXE 都能直连。

| 项 | 值 |
| --- | --- |
| 服务 UUID | `8b6d6f3a-2c1d-4e6f-9a7b-1f2e3d4c5b6a` |
| 服务名 | `Yigan` |
| 帧格式 | 4 字节大端长度 + UTF-8 JSON |
| 单帧上限 | 256 KiB |
| 房主 | `listenUsingRfcommWithServiceRecord` / Winsock `AF_BTH` + `bind` + `listen` |
| 客机 | `createRfcommSocketToServiceRecord` / Winsock `AF_BTH` + `connect` |

帧体：

```json
{"id":"1","body":"{\"join\":true,\"name\":\"guest\",\"netVersion\":\"yigan-lan-3\"}"}
```

`body` 就是上面 HTTP `/sync` 的同一份 JSON 字符串，所以业务逻辑零改动。

### 前置条件
- 两端先在系统里**完成配对**（Windows：设置 → 蓝牙和其他设备；Android：设置 → 蓝牙）。
- Windows 需打开蓝牙：EXE 会检测「适配器存在但射频关闭」并给出对应提示。
- 蓝牙带宽远低于 Wi-Fi，只传动作与增量事件，不传整包贴图。

### 状态查询
`Android.btStatus()` / EXE 同名接口返回：

```json
{"state":"idle","connected":false,"host":false,"hasRadio":true,"adapterPresent":true,"bonded":2,"hint":"已配对 2 台设备，可直接选择加入。"}
```

---

## 三、跨端通道（PeerJS / WebRTC）

与 HTML 版完全一致：`web/peerjs.min.js`，配对码进房，点对点同步。
不需要端口、不需要同一局域网，但需要互联网信令服务器。
EXE 直接复用这份实现，所以 EXE↔APK、EXE↔网页 都能跨端联机。

---

## 四、EXE 原生桥（`window.Android` 兼容层）

EXE 把 C# 的 `Bridge` 暴露成与 APK 同名的 `window.Android`，因此 `web/game.js` 不需要分支：

| 方法 | 说明 |
| --- | --- |
| `lanStart(port)` / `lanStop()` / `lanStatus()` | 开/关 HTTP 主机 |
| `lanPoll()` / `lanReply(id, body)` | 主机侧取出待处理请求并应答 |
| `httpPost(url, body)` / `httpGet(url)` | 客机侧 HTTP（绕过浏览器同源/混合内容限制） |
| `btHostStart()` / `btConnect(mac)` / `btPoll()` / `btReply(id, body)` / `btRequest(body)` / `btStop()` | 蓝牙 RFCOMM |
| `btBonded()` / `btStatus()` / `btOpenSettings()` | 已配对设备、状态与提示 |
| `loadPrefs()` / `savePrefs(json)` | 配置持久化 |
| `pickSaveFile` / `pickOpenFile` / `saveReplayArchive` / `listReplayArchives` / `readReplayArchive` / `deleteReplayArchive` | 回放存档 |
| `vibrate(ms)` / `exit()` | 无副作用兼容 |

回调：`window.__nativeHttpResult(id, status, b64)`、`window.__nativeBtResult(id, body)`、
`window.__nativeBtStatus(connected, error)`、`window.__nativeFileResult(json)`。

---

## 五、版本号约定

- APK：`APP_VERSION`，如 `1.4.46`
- EXE：`{APK 版本}.{EXE 修改次数}`，如 `1.4.46.1`
- 联机校验只看 `netVersion`（`yigan-lan-3`），不看 `appVersion`，所以 EXE 的小版本升级不会破坏与 APK 的互通

### 版本号上报规则

**联机握手一律上报 APK 版号**，EXE 的构建号不上网：

| 场景 | 字段 | 值 |
|---|---|---|
| join 请求 | `appVersion` | `APP_VERSION`（APK 版号，如 `1.4.46`） |
| `GET /ping` | `version` | `APP_VERSION`（APK 版号） |
| `GET /ping` | `exeVersion` | EXE 构建号（如 `1.4.46.1`，仅诊断用） |
| 关于页 / 窗口标题 / 安装包名 | — | EXE 构建号 |

这样 EXE 与同版 APK 联机时不会触发「版本不一致」提示，EXE 侧的修改次数也不影响对端判断。


## 六、USB-C ADB 隧道

数据线直连，不经过 Wi-Fi：EXE 用 `adb` 把 TCP 8765 接到手机，之后仍是同一套 `/sync` JSON。

### EXE 加入手机房间（forward）
- 手机开服 → EXE 执行 `adb forward tcp:8765 tcp:8765` → EXE 连 `127.0.0.1:8765`。
- 手机端无需改动。

### 手机加入 EXE 房间（reverse）
- EXE 开服 → EXE 执行 `adb reverse tcp:8765 tcp:8765` → 手机连 `127.0.0.1:8765`。

### 前置条件
- 电脑有 `adb.exe`（Android Platform Tools），也可放在 EXE 同级目录。
- 手机开启「USB 调试」并授权本机；无线调试需先自行 `adb connect`。
- 未检测到 adb 时，协议菜单里的「USB-C ADB 隧道」置灰并给出原因。

---

## 七、局域网自动发现（1.4.37+）

- 端口：UDP **8767**。
- 探测：客机向 `255.255.255.255:8767` 广播 `YIGAN_DISCOVER`，最多 12 轮、每轮等 1.2 秒。
- 应答：主机回 `{"service":"yigan","port":<HTTP 端口>}`。
- 客机拿到 IP 与端口后自动填入并加入。EXE 与 APK 实现完全一致，可互相发现。

