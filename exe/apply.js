// 把 exe/snippets/* 的 EXE 适配层打回 web/（基线：上游 1.4.33）。
// game.js 是 CRLF，片段在写入前统一换行。
// 幂等：重复运行会先剥离旧补丁再重新应用。
const fs = require('fs');
const path = require('path');

const root = path.resolve(__dirname, '..');
const gamePath = path.join(root, 'web', 'game.js');
const htmlPath = path.join(root, 'web', 'index.html');
const cssPath = path.join(root, 'web', 'style.css');

const normalize = (s) => s.replace(/\r\n/g, '\n');
let game = normalize(fs.readFileSync(gamePath, 'utf8'));
const snippet = (name) => normalize(fs.readFileSync(path.join(__dirname, 'snippets', name), 'utf8')).replace(/\n$/, '');

function findBlock(src, header) {
  const start = src.indexOf(header);
  if (start < 0) throw new Error('未找到：' + header);
  let i = src.indexOf('{', start + header.length - 1);
  if (i < 0) throw new Error('未找到函数体：' + header);
  let depth = 0;
  for (let j = i; j < src.length; j++) {
    if (src[j] === '{') depth++;
    else if (src[j] === '}') {
      depth--;
      if (depth === 0) return { start, end: j + 1 };
    }
  }
  throw new Error('花括号不匹配：' + header);
}

function replaceFunction(src, header, body) {
  const { start, end } = findBlock(src, header);
  return src.slice(0, start) + body + src.slice(end);
}

/* ---------- 1. 能力检测层 ---------- */
const CAPS_START = '\n/* ---------------- 平台能力检测（APK / EXE / 浏览器） ---------------- */';
const CAPS_END = '\nfunction lanClientName(id) {';
let capsStart = game.indexOf(CAPS_START);
if (capsStart >= 0) {
  const endIdx = game.indexOf(CAPS_END, capsStart);
  if (endIdx < 0) throw new Error('能力层结尾锚点丢失');
  game = game.slice(0, capsStart) + game.slice(endIdx);
}
if (!game.includes(CAPS_END)) throw new Error('未找到 lanClientName 锚点');
game = game.replace(CAPS_END, CAPS_START + '\n' + snippet('caps.js') + '\n' + CAPS_END.slice(1));

/* ---------- 2. 协议选择弹窗 ---------- */
const protoSrc = snippet('protocol.js');
const protoSplit = protoSrc.indexOf('function chooseProtocol(p) {');
if (protoSplit < 0) throw new Error('protocol.js 缺少 chooseProtocol');
game = replaceFunction(game, 'function openProtocolModal() {', protoSrc.slice(0, protoSplit).replace(/\n+$/, '') + '\n');
game = replaceFunction(game, 'function chooseProtocol(p) {', protoSrc.slice(protoSplit));

/* ---------- 3. 联机面板刷新 ---------- */
game = replaceFunction(game, 'function updateLanUI() {', snippet('updateLanUI.js'));

/* ---------- 4. 版本号显示 ---------- */
game = game.replace(
  /  if \(ver\) \{?[^\n]*ver\.textContent = 'v' \+ [^\n]*\n/,
  "  if (ver) { ver.textContent = 'v' + (CAPS.exe ? (exeVersion() || APP_VERSION) : APP_VERSION); ver.title = platformTag() + ' · 连续点击 7 次开启开发者模式'; }\r\n"
);

/* ---------- 5. 测试钩子导出 ---------- */
const EXPORT_ANCHOR = '  buildBallInHandCandidates, ballInHandPlacements, chooseAiCuePosition, applyCandidateCue, stateForModel, recordApiFailure, apiConnCount, apiRespCount, apiFailureError,';
if (!game.includes(EXPORT_ANCHOR)) throw new Error('未找到导出锚点');
const exportBlock = [
  '  CAPS, PROTOCOLS, PLATFORM, protocolSupported, protocolReason, adapterHint, exeAdapters, platformTag,',
  '  openProtocolModal, chooseProtocol, updateLanUI, lanStartHost, lanJoin, lanLeave, EXE_NATIVE,',
  '  httpPost, httpGet, lanPost, lanPollHost, lanHandleHostRequest, USB_LAN, BT_LAN, btBridge, btPoll, btReply, btStop,',
].join('\r\n');
// 先移除旧导出块，保证幂等
game = game.replace(/\r\n  CAPS, PROTOCOLS, PLATFORM[\s\S]*?btReply, btStop,/g, '');
game = game.replace(EXPORT_ANCHOR, EXPORT_ANCHOR + '\n' + exportBlock);

fs.writeFileSync(gamePath, game, 'utf8');
console.log('game.js patched');

/* ---------- HTML ---------- */
let html = fs.readFileSync(htmlPath, 'utf8');
const nl = html.includes('\r\n') ? '\r\n' : '\n';
const setAttr = (needle, replacement, label) => {
  if (html.includes(replacement)) return;
  if (!html.includes(needle)) throw new Error('index.html 未找到：' + label);
  html = html.replace(needle, replacement);
};

setAttr('<p class="protocol-note">HTML 版只能用跨端联机；USB/热点/蓝牙需要 APK。</p>',
  '<p class="protocol-note" id="protocolNote">HTML 版只能用跨端联机；USB/热点/蓝牙需要 APK。</p>', 'protocolNote');

setAttr('<div><div class="eyebrow">LAN PLAY</div><h2>局域网联机</h2></div>',
  '<div><div class="eyebrow">LAN PLAY</div><h2 id="lanTitle">局域网联机</h2><div class="lan-proto" id="lanProtoName">主机 IP 直连</div></div>', 'lanTitle');

if (!html.includes('id="lanUsbRow"')) {
  const anchor = '<div class="local-hotspot-info" id="localHotspotInfo" hidden></div>';
  if (!html.includes(anchor)) throw new Error('index.html 未找到 localHotspotInfo');
  html = html.replace(anchor, anchor + nl + '    <div class="lan-usb" id="lanUsbRow" hidden><div class="lan-usb-info" id="lanUsbInfo">USB-C 直连数据</div></div>');
}

html = html.replace('<small>APK↔APK，经典蓝牙 RFCOMM</small>', '<small>经典蓝牙 RFCOMM，APK↔APK / APK↔EXE</small>');
fs.writeFileSync(htmlPath, html, 'utf8');
console.log('index.html patched');

/* ---------- CSS ---------- */
let css = fs.readFileSync(cssPath, 'utf8');
if (!css.includes('.lan-usb-info')) {
  const cnl = css.includes('\r\n') ? '\r\n' : '\n';
  const anchor = '.protocol-note{padding:8px 18px 14px;font-size:8px;color:#71857a;line-height:1.4}';
  if (!css.includes(anchor)) throw new Error('style.css 未找到 protocol-note');
  const add = [
    '.protocol-list button{position:relative}',
    '.protocol-list button b{display:flex;align-items:center;gap:6px}',
    '.protocol-list button .tag{margin-top:3px;font-size:7px;line-height:1.35;color:#c9a24a;opacity:.9}',
    '.protocol-list button.ok{border-color:rgba(94,214,150,.45)}',
    '.lan-proto{margin-top:2px;font-size:8px;letter-spacing:.06em;color:#7d938a;text-transform:uppercase}',
    '.lan-usb{padding:0 18px}',
    '.lan-usb-info{padding:8px 10px;border-radius:8px;background:rgba(255,255,255,.04);border:1px solid rgba(255,255,255,.07);font-size:8px;line-height:1.5;color:#8fa79b}',
  ].join(cnl);
  css = css.replace(anchor, add + cnl + anchor);
  fs.writeFileSync(cssPath, css, 'utf8');
  console.log('style.css patched');
}
