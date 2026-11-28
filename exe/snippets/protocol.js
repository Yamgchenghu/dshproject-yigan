function openProtocolModal() {
  if (!G) return;
  if (G.net) { openLanModal(G.net.role === 'host' ? 'host' : 'join'); return; }
  $$('#protocolModal [data-proto]').forEach((b) => {
    const p = b.dataset.proto;
    const ok = protocolSupported(p);
    b.classList.toggle('disabled', !ok);
    b.disabled = !ok;
    b.classList.toggle('ok', ok);
    let tag = b.querySelector('.tag');
    if (!ok) {
      const reason = protocolReason(p);
      if (!tag) {
        tag = document.createElement('span');
        tag.className = 'tag';
        b.appendChild(tag);
      }
      tag.textContent = reason;
      b.title = reason;
    } else if (tag) {
      tag.remove();
      b.title = '';
    }
  });
  const note = $('#protocolNote');
  if (note) {
    const tips = [];
    if (CAPS.exe) {
      tips.push('EXE 版内置全部通道；局域网 / USB-C / 热点可与 APK 互通。');
    } else if (CAPS.platform === 'apk') {
      tips.push('APK 版支持局域网、USB 网络共享、热点与蓝牙。');
    } else {
      tips.push('HTML 版只能用跨端联机；局域网 / USB / 热点 / 蓝牙需要 APK 或 EXE。');
    }
    if (CAPS.exe && !CAPS.bt) tips.push('未检测到可用蓝牙适配器，蓝牙联机不可用。');
    note.textContent = tips.join(' ');
  }
  openModal('protocolModal');
}

function chooseProtocol(p) {
  if (!protocolSupported(p)) {
    showToast(protocolReason(p) || '该通道不可用', true);
    return;
  }
  if (p === 'bt') { closeModal('protocolModal'); openBtModal(); return; }
  if (p === 'adb') { closeModal('protocolModal'); openAdbModal(); return; }
  if (p === 'usbdata') {
    LAN.web = false;
    LAN.proto = 'usbdata';
    const cb = $('#lanWebMode');
    if (cb) { cb.checked = false; cb.disabled = false; }
    closeModal('protocolModal');
    openLanModal('host');
    updateLanUI();
    const hint = adapterHint('usbdata');
    showToast(hint || 'USB-C 直连：一台开启 USB 网络共享，主机开服，另一台输入主机 IP');
    return;
  }
  const cb = $('#lanWebMode');
  if (cb) { cb.checked = p === 'cross'; cb.disabled = false; }
  LAN.web = p === 'cross';
  LAN.proto = p;
  closeModal('protocolModal');
  openLanModal('host');
  updateLanUI();
}
