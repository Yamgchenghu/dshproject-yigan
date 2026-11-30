// 内置算法导出适配层
//
// 三个交卷算法的导出函数都是 yigan_decide（本地裁判用），
// 而 EXE 的 CustomAlgo 加载器找的是 nativeChoose（与 Android 同名）。
// 这里用一个极薄的包装把两个名字接起来，算法本体一行不改。
//
// 用法：编译时把本文件和算法的 .cpp 一起交给编译器，
//       例如  cl /LD algo.cpp builtin_shim.cpp /Fe:xxx.dll

#include <cstring>

// 交卷算法提供这个
extern "C" const char* yigan_decide(const char* stateJson);

// EXE 加载器找这个
extern "C" __declspec(dllexport)
const char* nativeChoose(const char* stateJson) {
    return yigan_decide(stateJson);
}
