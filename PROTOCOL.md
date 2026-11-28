# 联机协议（APK / 未来 EXE）

HTTP POST /sync，JSON；主机是权威方。

## 加入
```json
{"join":true,"name":"player","appVersion":"1.4.25","netVersion":"yigan-lan-3"}
```
返回 `{ok,version,state,events}`；`state` 为完整球局快照。

## 拉取/动作
```json
{"since":12,"clientId":"guest","action":{"type":"shot","angle":0.3,"power":0.6,"cue":{"x":250,"y":275}}}
```
或客户端回合最终状态：
```json
{"since":12,"clientId":"guest","action":{"type":"shot-final","state":{...}}}
```
返回 `{ok,version,events,state?}`。

## 快照
`state` 含 mode、R、balls、players、current、phase、scores、physics、log、ballInHand、snooker 等。EXE 只需实现同样的 JSON 字段即可与 APK 互通。

## USB-C 预留接口

为未来 EXE（Windows/PC）与 APK 通过 USB-C 互通保留。当前 APK 只有接口，不执行 USB 传输。

### 方向
- `USB to C`：PC 作为 Host，Android 作为 Device；JS role = `pc-host`。
- `C to USB`：Android 作为 Host，PC 作为 Device；JS role = `android-host`。

### 帧格式
- 4 字节大端长度 + UTF-8 JSON。
- 单帧最大 256 KiB。
- 握手：
```json
{"type":"hello","appVersion":"1.4.27","netVersion":"yigan-lan-3","role":"pc-host","caps":["sync"]}
```
- 之后复用 HTTP `/sync` 的 request/response JSON：
```json
{"join":true,"name":"pc","clientId":"pc","appVersion":"1.4.27","netVersion":"yigan-lan-3"}
{"clientId":"pc","since":12,"action":{"type":"shot","angle":0.3,"power":0.6,"cue":{"x":250,"y":275}}}
```
- 主机仍为房主；PC 可作为房主或客户端。
- 保活：每 2 秒 `{"type":"ping"}` / `{"type":"pong"}`。
- 当前 APK bridge：
  - `Android.usbTransportInit(role)`
  - `Android.usbTransportPoll()`
  - `Android.usbTransportSend(json)`
  - `Android.usbTransportStop()`
  - `Android.usbTransportStatus()`

## 蓝牙 RFCOMM

APK↔APK：主机 `btHostStart`，客户端 `btConnect(address)`。帧与 USB 相同：4 字节长度 + UTF-8 JSON。主机 `btPoll/btReply`，客户端 `btRequest` 回调 `__nativeBtResult`。HTML 不支持蓝牙 Classic。
