#include <jni.h>
#include <string>

static std::string arg(const std::string& s, const std::string& key) {
    auto p = s.find("\"" + key + "\"");
    if (p == std::string::npos) return "";
    p = s.find(':', p);
    if (p == std::string::npos) return "";
    p++;
    while (p < s.size() && (s[p] == ' ' || s[p] == '"')) p++;
    auto e = p;
    while (e < s.size() && s[e] != '"' && s[e] != ',' && s[e] != '}') e++;
    return s.substr(p, e - p);
}

extern "C" JNIEXPORT jstring JNICALL
Java_com_dsh_billiards_CustomAlgo_nativeChoose(JNIEnv* env, jclass, jstring state) {
    const char* raw = env->GetStringUTFChars(state, nullptr);
    std::string s = raw ? raw : "{}";
    env->ReleaseStringUTFChars(state, raw);
    // 示例：优先选第一个候选；真实算法请解析 balls/candidates/freeBall。
    std::string id = "A1";
    auto p = s.find("\"candidates\":[[\"");
    if (p != std::string::npos) {
        p += 16;
        auto e = s.find('"', p);
        if (e != std::string::npos && e > p) id = s.substr(p, e - p);
    }
    std::string out = "{\"id\":\"" + id + "\",\"power\":55,\"try\":false,\"reason\":\"sample\"}";
    return env->NewStringUTF(out.c_str());
}
