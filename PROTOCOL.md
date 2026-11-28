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
