// algo.cpp — 你的 C++ 台球算法
//
// 这是起始模板：它能跑，但很笨（只会选候选里评分最高的那个）。
// 你的任务是让它变强。
//
// 编译（二选一）：
//     build.bat               <- 推荐，自动找编译器
//     cl /LD /utf-8 /O2 /EHsc /std:c++17 algo.cpp /Fe:algorithm.dll
//
// 自测：
//     referee.exe algorithm.dll --games 20
//
// ============================================================
//  协议速查（完整说明见 RULES.md）
// ============================================================
//  输入 stateJson 里你最可能用到的字段：
//    "game"    模式名："经典八球" / "九球" / "十球" / "轮转追分" / "斯诺克" / "6 红球斯诺克"
//    "cue"     白球坐标 [x,y]，可能为 null
//    "balls"   在台球 [[id,num,type,x,y], ...]
//              type: S=全色 T=花色 E=黑八 Q=白球 R=红球 C=彩球
//    "cands"   候选杆 [[id,target,pocket,cutDeg,powerPct,cueX,cueY], ...]
//              id 形如 "A1"；按评分从高到低排好，A1 最好
//    "potted"  已落袋的球号
//    "break"   是否开球
//    "open"    球桌是否开放（八球未分组）
//    "inHand"  是否自由球
//    "R"       球半径（八球 11.2，斯诺克 9.4）
//
//  输出（任选一种）：
//    {"id":"A1"}                    选候选（推荐）
//    {"id":"A1","power":62}         选候选 + 力度 0-100
//    {"angle":45.2,"power":70}      直接给角度（度）与力度
//    {"angle":45.2,"power":70,"try":true}   要求引擎先模拟验证（消耗沙盒次数）
//
//  坐标约定：x 向右，y 向下，角度单位「度」，0° 指向右，90° 指向下。
//  球桌范围：x ∈ [50, 950]，y ∈ [50, 500]，袋口在四角与上下边中点。
// ============================================================

#include "player_api.h"

#include <string>
#include <vector>
#include <cmath>
#include <cstdio>

using namespace yigan;

// 你的决策函数。返回值必须指向一块持续有效的内存（这里用 static）。
extern "C" __declspec(dllexport)
const char* yigan_decide(const char* stateJson) {
    static std::string out;

    State st = parseState(stateJson);

    // 没有候选：朝最近的球推一杆，避免空杆
    if (st.cands.empty()) {
        double bestD = 1e18, ang = 0;
        if (st.cue.size() == 2) {
            for (auto& b : st.balls) {
                if (b.id == 0) continue;
                double d = std::hypot(b.x - st.cue[0], b.y - st.cue[1]);
                if (d < bestD) {
                    bestD = d;
                    ang = angleDeg(st.cue[0], st.cue[1], b.x, b.y);
                }
            }
        }
        char buf[128];
        std::snprintf(buf, sizeof buf, "{\"angle\":%.2f,\"power\":50,\"reason\":\"no-cands\"}", ang);
        out = buf;
        return out.c_str();
    }

    // ---------- 模板策略：选评分最高的候选 ----------
    // 候选已经按评分排序，A1 就是最好的。
    // 想变强？试试下面这些方向：
    //   1. 别只选 A1：有些球进了会留下难打的下一杆（走位）
    //   2. 开球（st.breakShot）可以考虑不同的角度与力度
    //   3. 自由球（st.inHand）时选一个更容易进球的 cueX/cueY
    //   4. 八球要规划：先清自己的球，最后打黑八
    //   5. 九球/十球必须按号码顺序，考虑做球
    //   6. 斯诺克红彩交替，注意分值高的彩球
    // 八球：还没清完自己的球时，绝对不要碰黑八（会直接判负）
    // 这是模板里唯一「聪明」的地方，你可以在此基础上继续改进。
    const CandInfo* pick = &st.cands[0];
    if (st.game.find("八球") != std::string::npos && !st.openTable) {
        // 台面上还剩几颗非黑八球？
        int remain = 0;
        for (auto& b : st.balls) {
            if (b.id == 0 || b.num == 8) continue;
            remain++;
        }
        if (remain > 0) {
            // 选第一个目标不是黑八的候选
            for (auto& c : st.cands) {
                bool isEight = false;
                for (auto& b : st.balls)
                    if (b.id == c.target && b.num == 8) { isEight = true; break; }
                if (!isEight) { pick = &c; break; }
            }
        }
    }

    const CandInfo& c = *pick;
    char buf[192];
    std::snprintf(buf, sizeof buf,
                  "{\"id\":\"%s\",\"power\":%.0f,\"reason\":\"template\"}",
                  c.id.c_str(), c.powerPct);
    out = buf;
    return out.c_str();
}
