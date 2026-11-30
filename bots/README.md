# C++ 三模型（WASM）

来源：仓库 `AI-cpp-beating` 分支 `bots/`：

- `deepseek.cpp` → DeepSeek-C++ 1.0
- `minimax.cpp` → MiniMax-C++ 1.0
- `qwen.cpp` → Qwen-C++ 1.0

使用 Emscripten 编译为单文件 WASM：

```bash
em++ -O2 -std=c++17 -Iengine -D'__declspec(x)=' bots/deepseek.cpp \
  -o web/bots/deepseek.js -sMODULARIZE=1 -sEXPORT_NAME=createDeepseekBot \
  -sSINGLE_FILE=1 -sALLOW_MEMORY_GROWTH=1 \
  -sEXPORTED_FUNCTIONS='["_yigan_decide","_malloc","_free"]' \
  -sEXPORTED_RUNTIME_METHODS='["ccall","cwrap","UTF8ToString"]'
```

三模型都是 1.0，直接作为可选 AI，无需 API Key。APK 和 HTML 共用同一份 `.js`（内嵌 wasm）。
