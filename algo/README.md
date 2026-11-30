# 一杆清台 C++ 自定义算法 ABI（v1）

APK 载入的是 **Android arm64-v8a JNI `.so`**，不是 PC 的 .dll/.so。

## 必须导出的函数

Java 类：`com.dsh.billiards.CustomAlgo`
静态 native 方法：`nativeChoose(String stateJson)`

因此 `.so` 必须导出：

```cpp
extern "C" JNIEXPORT jstring JNICALL
Java_com_dsh_billiards_CustomAlgo_nativeChoose(JNIEnv* env, jclass, jstring state);
```

输入是一个 JSON 字符串，输出必须是 JSON 字符串。

## 输入

包含 `game/mode/balls/candidates/legal/target/current/inHand/freeBall/sandbox/sandboxHistory` 等。
`candidates` 每项为 `[id,target,pocket,cutDeg,powerPct,cueX,cueY]`。

## 输出

```json
{"id":"A1","power":55,"try":false,"reason":"..."}
```

或：

```json
{"angle":30.5,"power":60,"try":true,"reason":"先推演"}
```

- `try=true` 请求一次沙箱；APK 会再次调用，并带 `sandboxHistory`。
- 自由球优先返回候选 `id`，候选自带 `cueX/cueY`，不要返回坐标。
- 输出不合法或抛异常时，APK 回退本地算法。

## 编译

需要 Android NDK：

```bash
aarch64-linux-android21-clang++ -shared -fPIC \
  -o libcustomalg.so custom_algo_sample.cpp
```

把生成的 `.so` 传到手机，在设置 → 对局 → 自定义 C++ → 选择 .so。
切换不同插件需要重启 App。

## 注意

- 只支持 **arm64-v8a**（当前 APK 的 ABI）。
- 这是任意原生代码，只加载你信任的 `.so`。
- 插件崩溃会拖垮游戏进程。
