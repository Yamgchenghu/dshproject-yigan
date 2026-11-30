// 内置 C++ 算法：让玩家不接 API key 也能和强 AI 打
//
// EXE 把对抗赛的三份优胜算法编译成 DLL 打包进来（deepseek / qwen / minimax）。
// 原生侧提供：
//   window.Android.builtinAlgoList()       → [{id,label}, ...]
//   window.Android.builtinAlgoLoad(name)   → {ok,loaded,name,path,error}
//
// 这里做两件事：
//   1) 启动时自动加载默认算法，玩家不需要手动装插件
//   2) 把「内置算法」加进对手下拉框，选它就能直接玩
//
// 注意：本文件由 apply.js 读取后注入 game.js，注入点见 apply.js。

(function () {
  'use strict';
  var A = window.Android;
  if (!A || typeof A.builtinAlgoLoad !== 'function') return;   // 非 EXE 环境
  if (window.__builtinAlgoReady) return;                        // 幂等

  // 已经装过插件（含用户自选）就不覆盖
  try {
    var st = JSON.parse(A.customAlgoStatus() || '{}');
    if (st && st.loaded) { window.__builtinAlgoReady = true; return; }
  } catch (e) { }

  // 默认加载 deepseek（三份里综合最强）
  try {
    var r = JSON.parse(A.builtinAlgoLoad('deepseek') || '{}');
    if (r && r.loaded) {
      window.__builtinAlgoReady = true;
      window.__builtinAlgoName = r.name || 'DeepSeek V4.1';
      console.log('[内置算法] 已加载：' + window.__builtinAlgoName);
    }
  } catch (e) {
    console.log('[内置算法] 加载失败：' + e.message);
  }
})();
