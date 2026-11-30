// 模拟器自检：确认物理与摆球和真机一致
#include "../shared/yigan_sim.h"
#include <cstdio>

using namespace yigan;

int main() {
    printf("=== 摆球检查 ===\n");
    const char* names[] = {"8ball", "9ball", "10ball", "rotation", "snooker", "snooker6"};
    Mode modes[] = {M_8BALL, M_9BALL, M_10BALL, M_ROTATION, M_SNOOKER, M_SNOOKER6};

    for (int i = 0; i < 6; i++) {
        Game g = newGame(modes[i]);
        int reds = 0, colors = 0, obj = 0;
        for (auto& b : g.balls) {
            if (b.type == RED) reds++;
            if (b.type == COLOR) colors++;
            if (b.id != 0) obj++;
        }
        printf("%-10s R=%.1f 球数=%2zu 目标球=%2d 红=%d 彩=%d\n",
               names[i], g.R, g.balls.size(), obj, reds, colors);
    }

    printf("\n=== 开球测试（8球，全力直击）===\n");
    Game g = newGame(M_8BALL);
    Ball* cue = g.cueBall();
    printf("白球位置: (%.1f, %.1f)\n", cue->x, cue->y);

    // 朝球堆顶点打
    Ball* apex = nullptr;
    for (auto& b : g.balls) if (b.id != 0) { apex = &b; break; }
    double ang = std::atan2(apex->y - cue->y, apex->x - cue->x);
    printf("瞄准: (%.1f, %.1f) 角度=%.1f°\n", apex->x, apex->y, ang * 180 / PI);

    bool settled = shoot(g, ang, 1.0);
    printf("静止: %s\n", settled ? "是" : "否");
    printf("首次接触: %s\n", g.firstContact ? "有" : "无");
    printf("入袋 %zu 颗:", g.pottedThisShot.size());
    for (int id : g.pottedThisShot) printf(" #%d", id);
    printf("\n");

    int remain = 0;
    for (auto& b : g.balls) if (b.active && b.id != 0) remain++;
    printf("台面剩余目标球: %d\n", remain);

    printf("\n=== 单球直推入袋测试 ===\n");
    Game g2 = newGame(M_9BALL);
    // 清空只留 1 号球，放到左上角袋前方
    for (auto& b : g2.balls) if (b.id != 0 && b.num != 1) b.active = false;
    Ball* one = nullptr;
    for (auto& b : g2.balls) if (b.num == 1) one = &b;
    one->x = 300; one->y = 300;
    Ball* c2 = g2.cueBall();
    c2->x = 150; c2->y = 300;
    // 瞄向左上角袋
    double a2 = std::atan2(POCKETS[0].y - one->y, POCKETS[0].x - one->x);
    printf("1号球 (%.0f,%.0f) 袋口 (%.0f,%.0f) 角度=%.1f°\n",
           one->x, one->y, POCKETS[0].x, POCKETS[0].y, a2 * 180 / PI);

    // 打白球到幽灵球位置
    Vec od = normv(POCKETS[0].x - one->x, POCKETS[0].y - one->y);
    double gx = one->x - od.x * 2 * g2.R;
    double gy = one->y - od.y * 2 * g2.R;
    double a3 = std::atan2(gy - c2->y, gx - c2->x);
    shoot(g2, a3, 0.45);
    printf("入袋 %zu 颗:", g2.pottedThisShot.size());
    for (int id : g2.pottedThisShot) printf(" #%d", id);
    printf("\n");

    printf("\n自检完成\n");
    return 0;
}
