function updateLanUI() {
  const hostBtn = $('#lanHostBtn');
  const webHostBtn = $('#lanWebHostBtn');
  const addr = $('#lanAddress');
  const hostNew = $('#lanHostNew');
  const leave = $('#lanLeave');
  if (!hostBtn) return;
  const native = lanBridge();
  const webMode = webLanEnabled() || !native;
  const toggle = $('#lanWebMode');
  if (toggle) {
    if (!native) { toggle.checked = true; toggle.disabled = true; toggle.closest('.lan-web-toggle').classList.add('disabled'); }
    else toggle.disabled = !!LAN.hostRunning || !!LAN.role;
  }
  const portRow = $('#lanPortRow');
  const webRow = $('#lanWebHostRow');
  if (portRow) portRow.hidden = webMode;
  if (webRow) webRow.hidden = !webMode;
  if (hostBtn) { hostBtn.disabled = !!LAN.hostRunning; hostBtn.textContent = LAN.hostRunning ? '运行中' : '开启服务器'; }
  if (webHostBtn) { webHostBtn.disabled = !!LAN.hostRunning; webHostBtn.textContent = LAN.hostRunning ? '配对码已生成' : '生成配对码'; }
  if (hostNew) hostNew.hidden = !(G && G.net && G.net.role === 'host');
  if (leave) leave.hidden = !(LAN.role || LAN.hostRunning);

  const title = $('#lanTitle');
  if (title) title.textContent = LAN.bt ? '蓝牙联机' : (webMode ? '跨端联机' : '局域网联机');
  const protoName = $('#lanProtoName');
  if (protoName) protoName.textContent = LAN.bt ? '蓝牙 RFCOMM' : (webMode ? 'PeerJS 配对码' : '主机 IP 直连');

  const usbRow = $('#lanUsbRow');
  if (usbRow) usbRow.hidden = webMode || !!LAN.hostRunning || !!LAN.role || LAN.proto !== 'usbdata';
  const usbInfo = $('#lanUsbInfo');
  if (usbInfo && !usbRow.hidden) {
    if (CAPS.usbAdapter) {
      usbInfo.textContent = 'USB-C 直连数据：检测到 USB 网络共享网卡，主机开服后把 IP 给另一台即可';
    } else {
      usbInfo.textContent = 'USB-C 直连数据：未检测到 USB 网络共享网卡，请在手机开启「USB 网络共享」后重新插线';
    }
  }

  if (LAN.hostRunning) {
    if (LAN.bt) {
      lanStatus('#lanHostStatus', LAN.connected ? `已连接：${LAN.guestName}` : '等待蓝牙连接…', LAN.connected ? 'ok' : '');
    } else if (LAN.connected) lanStatus('#lanHostStatus', `已连接：${LAN.guestName}`, 'ok');
    else lanStatus('#lanHostStatus', webMode ? '等待另一台设备输入配对码…' : '等待玩家加入…', '');
    if (LAN.bt) {
      addr.textContent = '蓝牙 RFCOMM 通道\n已配对设备可直接加入';
    } else if (LAN.web) {
      addr.textContent = LAN.code ? `配对码：${LAN.code}
在另一台设备选“跨端联机”并输入此码` : '正在生成配对码…';
    } else {
      const lines = LAN.ips.length ? LAN.ips.map((ip) => `${ip}:${LAN.port}`).join('\n') : '未检测到局域网 IP\n请确认 Wi-Fi 已连接';
      addr.textContent = lines + `\n房主模式：${modeName(S.mode)}`;
    }
    addr.style.whiteSpace = 'pre-line';
  } else {
    lanStatus('#lanHostStatus', webMode ? '未开启 · 跨端联机' : '未开启', '');
    addr.textContent = '—';
    addr.style.whiteSpace = '';
  }
  const joinLabel = $('#lanJoinLabel');
  const joinAddr = $('#lanJoinAddr');
  if (joinLabel) joinLabel.textContent = webMode ? '配对码' : '主机地址';
  if (joinAddr) joinAddr.placeholder = webMode ? 'ABC123' : '192.168.1.10:8765';
  const joinBtn = $('#lanJoinBtn');
  if (joinBtn) {
    joinBtn.disabled = LAN.connecting || (G && G.net && G.net.role === 'guest');
    joinBtn.textContent = LAN.connecting ? '连接中…' : (webMode ? '加入配对码' : '连接服务器');
  }
  if (G && G.net && G.net.role === 'guest' && LAN.connected) {
    lanStatus('#lanJoinStatus', LAN.bt ? '已连接 · 蓝牙' : (LAN.web ? `已连接 · 配对码 ${LAN.code}` : `已连接 ${LAN.hostUrl.replace('http://', '')}`), 'ok');
  }
  const badge = $('#roomBadge');
  if (badge) {
    if (LAN.hostRunning) {
      badge.hidden = false;
      badge.textContent = LAN.bt ? `蓝牙房 · ${modeName(S.mode)}` : (LAN.web ? `房间 ${LAN.code} · ${modeName(S.mode)}` : `${(LAN.ips[0] || '本机')}:${LAN.port} · ${modeName(S.mode)}`);
    } else if (G && G.net && G.net.role === 'guest') {
      badge.hidden = false;
      badge.textContent = LAN.bt ? '蓝牙已加入' : (LAN.web ? `已加入 ${LAN.code}` : `已加入 ${LAN.hostUrl.replace('http://', '')}`);
    } else badge.hidden = true;
  }
}
