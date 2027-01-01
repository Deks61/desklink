(() => {
  'use strict';

  const PRESETS = {
    eco: { fps: 5, quality: 45, scale: 0.5 },
    balanced: { fps: 10, quality: 65, scale: 0.75 },
    sharp: { fps: 15, quality: 80, scale: 1.0 },
    game: { fps: 30, quality: 58, scale: 0.7 }
  };

  const GAME_PRESETS = {
    shooter: {
      stick: { up: 'w', down: 's', left: 'a', right: 'd' },
      stickLabels: ['W', 'S', 'A', 'D'],
      roles: {
        a: { type: 'key', code: 'space', label: 'Space' },
        b: { type: 'key', code: 'c', label: 'C' },
        x: { type: 'key', code: 'r', label: 'R' },
        y: { type: 'key', code: 'f', label: 'F' },
        lt: { type: 'mouse', code: 'right', label: 'ПКМ' },
        lb: { type: 'key', code: 'q', label: 'Q' },
        rt: { type: 'mouse', code: 'left', label: 'ЛКМ' },
        rb: { type: 'key', code: 'e', label: 'E' },
        du: { type: 'key', code: '1', label: '1' },
        dd: { type: 'key', code: '2', label: '2' },
        dl: { type: 'key', code: '3', label: '3' },
        dr: { type: 'key', code: '4', label: '4' }
      }
    },
    arcade: {
      stick: { up: 'up', down: 'down', left: 'left', right: 'right' },
      stickLabels: ['▲', '▼', '◀', '▶'],
      roles: {
        a: { type: 'key', code: 'space', label: 'Space' },
        b: { type: 'key', code: 'esc', label: 'Esc' },
        x: { type: 'key', code: 'z', label: 'Z' },
        y: { type: 'key', code: 'x', label: 'X' },
        lt: { type: 'key', code: 'lshift', label: 'Shift' },
        lb: { type: 'key', code: 'q', label: 'Q' },
        rt: { type: 'key', code: 'enter', label: 'Enter' },
        rb: { type: 'key', code: 'e', label: 'E' },
        du: { type: 'key', code: 'w', label: 'W' },
        dd: { type: 'key', code: 's', label: 'S' },
        dl: { type: 'key', code: 'a', label: 'A' },
        dr: { type: 'key', code: 'd', label: 'D' }
      }
    }
  };

  const state = {
    authenticated: false,
    machineId: '',
    desktopState: 'unknown',
    serviceMode: false,
    activeTab: 'remote',
    pinBuffer: '',
    lockTimer: null,
    controlWs: null,
    controlReconnectTimer: null,
    screenWs: null,
    screenPaused: false,
    screenMode: 'click',
    screenMonitor: 0,
    screenPreset: 'balanced',
    screenNaturalW: 1920,
    screenNaturalH: 1080,
    lastFrameUrl: null,
    fpsFrames: 0,
    fpsLastTime: 0,
    viewScale: 1,
    viewTx: 0,
    viewTy: 0,
    powerTimerTarget: null,
    powerTimerAction: null,
    powerTimerTick: null,
    confirmCallback: null,
    gameMode: false,
    prevPresetBeforeGame: 'balanced'
  };

  const $ = (id) => document.getElementById(id);

  function haptic(ms = 10) {
    if (navigator.vibrate) {
      try { navigator.vibrate(ms); } catch {}
    }
  }

  let toastTimer = null;
  function toast(msg, isError = false, durationMs = 2600) {
    const el = $('toast');
    el.textContent = msg;
    el.classList.toggle('err', isError);
    el.classList.remove('hidden');
    el.style.animation = 'none';
    void el.offsetWidth;
    el.style.animation = '';
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.add('hidden'), durationMs);
  }

  async function api(path, options = {}) {
    const headers = Object.assign({ 'X-DeskLink-Client': '1' }, options.headers || {});
    if (options.json !== undefined) {
      headers['Content-Type'] = 'application/json';
      options.body = JSON.stringify(options.json);
      delete options.json;
    }
    const resp = await fetch(path, Object.assign({}, options, { headers, credentials: 'same-origin' }));
    if (resp.status === 401 && path !== '/api/auth/login') {
      showPinScreen('Сессия завершена — введите PIN');
      throw new Error('unauthorized');
    }
    if (resp.status === 503) {
      $('paused-badge').classList.remove('hidden');
      const data = await resp.json().catch(() => ({}));
      toast(data.message || 'Доступ поставлен на паузу', true);
      throw new Error('paused');
    }
    $('paused-badge').classList.add('hidden');
    return resp;
  }

  function wsUrl(path) {
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    return `${proto}//${location.host}${path}`;
  }

  // Bottom sheet confirmation
  function askConfirm(title, text, onOk) {
    $('confirm-title').textContent = title;
    $('confirm-text').textContent = text;
    state.confirmCallback = onOk;
    $('confirm-modal').classList.remove('hidden');
    haptic(12);
  }

  $('confirm-cancel').addEventListener('click', () => {
    $('confirm-modal').classList.add('hidden');
    state.confirmCallback = null;
  });

  $('confirm-modal').addEventListener('click', (e) => {
    if (e.target === $('confirm-modal')) {
      $('confirm-modal').classList.add('hidden');
      state.confirmCallback = null;
    }
  });

  $('confirm-ok').addEventListener('click', () => {
    const cb = state.confirmCallback;
    $('confirm-modal').classList.add('hidden');
    state.confirmCallback = null;
    haptic(18);
    if (cb) cb();
  });

  // PIN screen
  function renderPinDots() {
    const dots = $('pin-dots').children;
    for (let i = 0; i < dots.length; i++) {
      dots[i].classList.toggle('filled', i < state.pinBuffer.length);
    }
  }

  function shakePinDots() {
    const el = $('pin-dots');
    el.classList.remove('shake');
    void el.offsetWidth;
    el.classList.add('shake');
    haptic(35);
    setTimeout(() => el.classList.remove('shake'), 400);
  }

  function showPinScreen(errorText = '') {
    state.authenticated = false;
    stopControlWs();
    stopScreenWs();
    state.pinBuffer = '';
    renderPinDots();
    $('pin-error').textContent = errorText;
    $('app-shell').classList.add('hidden');
    $('pin-screen').classList.remove('hidden');
  }

  function showAppShell(machineName, machineId) {
    state.authenticated = true;
    if (machineName) $('machine-name').textContent = machineName;
    if (machineId) state.machineId = machineId;
    $('pin-screen').classList.add('hidden');
    $('app-shell').classList.remove('hidden');
    updateUnlockBadge();
    startControlWs();
    loadSystemInfo();
    loadFiles();
    ensureRoamingToken(state.machineId);
  }

  async function submitPin() {
    const pin = state.pinBuffer;
    $('pin-error').textContent = '';
    try {
      const resp = await fetch('/api/auth/login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-DeskLink-Client': '1' },
        credentials: 'same-origin',
        body: JSON.stringify({ pin })
      });
      const data = await resp.json().catch(() => ({}));
      if (resp.ok) {
        haptic(16);
        state.pinBuffer = '';
        renderPinDots();
        showAppShell(data.machineName, data.machineId || state.machineId);
        return;
      }
      shakePinDots();
      state.pinBuffer = '';
      renderPinDots();
      if (resp.status === 429) startLockCountdown(data.retryAfterSeconds || 30);
      else $('pin-error').textContent = 'Неверный PIN-код';
    } catch {
      shakePinDots();
      $('pin-error').textContent = 'Нет связи с ПК';
    }
  }

  function startLockCountdown(seconds) {
    clearInterval(state.lockTimer);
    let left = Math.max(1, seconds);
    const update = () => {
      if (left <= 0) {
        clearInterval(state.lockTimer);
        $('pin-error').textContent = '';
        return;
      }
      $('pin-error').textContent = `Слишком много попыток. Ждите ${left} с.`;
      left--;
    };
    update();
    state.lockTimer = setInterval(update, 1000);
  }

  $('numpad').addEventListener('click', (e) => {
    const btn = e.target.closest('button');
    if (!btn) return;
    haptic(8);
    if (btn.dataset.digit !== undefined) {
      if (state.pinBuffer.length < 6) {
        state.pinBuffer += btn.dataset.digit;
        renderPinDots();
        if (state.pinBuffer.length === 6) submitPin();
      }
    } else if (btn.dataset.action === 'back') {
      state.pinBuffer = state.pinBuffer.slice(0, -1);
      renderPinDots();
    } else if (btn.dataset.action === 'clear') {
      state.pinBuffer = '';
      renderPinDots();
    }
  });

  $('btn-logout').addEventListener('click', async () => {
    try {
      if (state.machineId && window.DeskLinkAndroid && typeof window.DeskLinkAndroid.clearTrustedToken === 'function') {
        window.DeskLinkAndroid.clearTrustedToken(state.machineId);
      }
      await api('/api/auth/logout', { method: 'POST' });
    } catch {}
    showPinScreen();
  });

  // Floating Bottom Nav with sliding pill
  function switchTab(tab, idx = 0) {
    state.activeTab = tab;
    $('nav-pill').style.transform = `translateX(${idx * 100}%)`;
    document.querySelectorAll('.bottom-nav button').forEach((b) => {
      b.classList.toggle('active', b.dataset.tab === tab);
    });
    document.querySelectorAll('.view').forEach((v) => {
      v.classList.toggle('active', v.id === `tab-${tab}`);
    });
    haptic(6);

    if (tab === 'screen' && state.authenticated && !document.hidden) startScreenWs();
    else stopScreenWs();
    if (tab === 'files' && state.authenticated) loadFiles();
  }

  document.querySelectorAll('.bottom-nav button').forEach((btn) => {
    btn.addEventListener('click', () => switchTab(btn.dataset.tab, Number(btn.dataset.idx) || 0));
  });

  document.addEventListener('visibilitychange', () => {
    if (document.hidden) {
      if (state.gameMode) releaseAllGameInputs();
      stopScreenWs();
    } else if (state.authenticated && (state.activeTab === 'screen' || state.gameMode)) {
      startScreenWs();
    }
  });

  // Control WebSocket
  function setConnDot(status) {
    const dot = $('conn-dot');
    dot.classList.remove('online', 'offline');
    if (status === 'online') dot.classList.add('online');
    else if (status === 'offline') dot.classList.add('offline');
  }

  function startControlWs() {
    if (state.controlWs && (state.controlWs.readyState === WebSocket.OPEN || state.controlWs.readyState === WebSocket.CONNECTING)) {
      return;
    }
    clearTimeout(state.controlReconnectTimer);
    setConnDot('connecting');

    const ws = new WebSocket(wsUrl('/ws/control'));
    state.controlWs = ws;

    ws.onopen = () => setConnDot('online');
    ws.onmessage = (ev) => {
      try {
        const msg = JSON.parse(ev.data);
        if (msg.t === 'audio') applyAudioUi(msg.volume, msg.muted);
        else if (msg.t === 'desktop') applyDesktopState(msg.state);
      } catch {}
    };
    ws.onclose = () => {
      if (state.controlWs === ws) state.controlWs = null;
      releaseAllGameInputsLocalOnly();
      setConnDot('offline');
      if (state.authenticated) state.controlReconnectTimer = setTimeout(startControlWs, 2000);
    };
  }

  function stopControlWs() {
    clearTimeout(state.controlReconnectTimer);
    if (state.controlWs) {
      const ws = state.controlWs;
      state.controlWs = null;
      try { ws.close(); } catch {}
    }
  }

  function sendCtrl(payload) {
    if (state.controlWs && state.controlWs.readyState === WebSocket.OPEN) {
      state.controlWs.send(JSON.stringify(payload));
      return true;
    }
    return false;
  }

  // Trackpad with spotlight, ripples, gesture badge & rAF batching
  const trackpad = $('trackpad');
  const tpSpotlight = $('tp-spotlight');
  const tpGestureBadge = $('tp-gesture-badge');
  const sensSlider = $('touch-sens');
  const sensVal = $('touch-sens-val');
  const savedSens = localStorage.getItem('dl_touch_sens');
  if (savedSens) sensSlider.value = savedSens;
  sensVal.textContent = `${Number(sensSlider.value).toFixed(1)}×`;
  sensSlider.addEventListener('input', () => {
    sensVal.textContent = `${Number(sensSlider.value).toFixed(1)}×`;
    localStorage.setItem('dl_touch_sens', sensSlider.value);
  });

  let badgeTimer = null;
  function showGestureBadge(label) {
    tpGestureBadge.textContent = label;
    tpGestureBadge.classList.remove('hidden');
    clearTimeout(badgeTimer);
    badgeTimer = setTimeout(() => tpGestureBadge.classList.add('hidden'), 650);
  }

  function spawnRipple(container, clientX, clientY, cls = '') {
    const rect = container.getBoundingClientRect();
    const dot = document.createElement('span');
    dot.className = `tp-ripple ${cls}`.trim();
    dot.style.left = `${clientX - rect.left}px`;
    dot.style.top = `${clientY - rect.top}px`;
    container.appendChild(dot);
    setTimeout(() => dot.remove(), 450);
  }

  function moveSpotlight(clientX, clientY) {
    const rect = trackpad.getBoundingClientRect();
    tpSpotlight.style.transform = `translate3d(${clientX - rect.left}px, ${clientY - rect.top}px, 0)`;
    tpSpotlight.classList.add('visible');
  }

  let pendingDx = 0;
  let pendingDy = 0;
  let rafScheduled = false;
  function queueMove(dx, dy) {
    pendingDx += dx;
    pendingDy += dy;
    if (!rafScheduled) {
      rafScheduled = true;
      requestAnimationFrame(() => {
        rafScheduled = false;
        const ix = Math.round(pendingDx);
        const iy = Math.round(pendingDy);
        pendingDx -= ix;
        pendingDy -= iy;
        if (ix !== 0 || iy !== 0) sendCtrl({ t: 'move', dx: ix, dy: iy });
      });
    }
  }

  const tpState = {
    activeCount: 0,
    lastX: 0,
    lastY: 0,
    startX: 0,
    startY: 0,
    startTime: 0,
    moved: false,
    dragging: false,
    longPressTimer: null,
    lastTapTime: 0,
    twoFingerMoved: false,
    twoLastX: 0,
    twoLastY: 0,
    scrollAccumX: 0,
    scrollAccumY: 0
  };

  function clearLongPress() {
    if (tpState.longPressTimer) {
      clearTimeout(tpState.longPressTimer);
      tpState.longPressTimer = null;
    }
  }

  trackpad.addEventListener('touchstart', (e) => {
    e.preventDefault();
    const count = e.touches.length;
    tpState.activeCount = count;
    clearLongPress();

    if (count === 1) {
      const t = e.touches[0];
      tpState.lastX = tpState.startX = t.clientX;
      tpState.lastY = tpState.startY = t.clientY;
      tpState.startTime = Date.now();
      tpState.moved = false;
      moveSpotlight(t.clientX, t.clientY);
      tpState.longPressTimer = setTimeout(() => {
        if (!tpState.moved && tpState.activeCount === 1) {
          tpState.dragging = true;
          sendCtrl({ t: 'down', b: 'left' });
          spawnRipple(trackpad, t.clientX, t.clientY, 'drag');
          showGestureBadge('Drag');
          haptic(25);
        }
      }, 420);
    } else if (count === 2) {
      if (tpState.dragging) {
        sendCtrl({ t: 'up', b: 'left' });
        tpState.dragging = false;
      }
      const a = e.touches[0];
      const b = e.touches[1];
      tpState.twoLastX = (a.clientX + b.clientX) / 2;
      tpState.twoLastY = (a.clientY + b.clientY) / 2;
      tpState.twoFingerMoved = false;
      tpState.scrollAccumX = 0;
      tpState.scrollAccumY = 0;
      moveSpotlight(tpState.twoLastX, tpState.twoLastY);
    }
  }, { passive: false });

  trackpad.addEventListener('touchmove', (e) => {
    e.preventDefault();
    const sens = Number(sensSlider.value) || 1.6;

    if (e.touches.length === 1 && tpState.activeCount === 1) {
      const t = e.touches[0];
      const rawDx = t.clientX - tpState.lastX;
      const rawDy = t.clientY - tpState.lastY;
      tpState.lastX = t.clientX;
      tpState.lastY = t.clientY;
      moveSpotlight(t.clientX, t.clientY);

      if (!tpState.moved && Math.hypot(t.clientX - tpState.startX, t.clientY - tpState.startY) > 7) {
        tpState.moved = true;
        clearLongPress();
      }
      const speed = Math.hypot(rawDx, rawDy);
      const accel = 1 + Math.min(speed / 18, 1.4);
      queueMove(rawDx * sens * accel, rawDy * sens * accel);
    } else if (e.touches.length === 2) {
      const a = e.touches[0];
      const b = e.touches[1];
      const cx = (a.clientX + b.clientX) / 2;
      const cy = (a.clientY + b.clientY) / 2;
      const dx = cx - tpState.twoLastX;
      const dy = cy - tpState.twoLastY;
      tpState.twoLastX = cx;
      tpState.twoLastY = cy;
      moveSpotlight(cx, cy);

      if (Math.hypot(dx, dy) > 2) tpState.twoFingerMoved = true;
      tpState.scrollAccumY += dy * 2.8;
      tpState.scrollAccumX += dx * 2.8;

      const sdy = Math.trunc(tpState.scrollAccumY);
      const sdx = Math.trunc(tpState.scrollAccumX);
      if (Math.abs(sdy) >= 24 || Math.abs(sdx) >= 24) {
        tpState.scrollAccumY -= sdy;
        tpState.scrollAccumX -= sdx;
        sendCtrl({ t: 'scroll', dx: -sdx, dy: sdy });
        showGestureBadge('Скролл');
      }
    }
  }, { passive: false });

  trackpad.addEventListener('touchend', (e) => {
    e.preventDefault();
    clearLongPress();
    if (e.touches.length === 0) tpSpotlight.classList.remove('visible');

    if (tpState.dragging && e.touches.length === 0) {
      tpState.dragging = false;
      sendCtrl({ t: 'up', b: 'left' });
      tpState.activeCount = 0;
      return;
    }

    if (tpState.activeCount === 2 && e.touches.length === 0) {
      if (!tpState.twoFingerMoved) {
        sendCtrl({ t: 'click', b: 'right' });
        spawnRipple(trackpad, tpState.twoLastX, tpState.twoLastY, 'right');
        showGestureBadge('ПКМ');
        haptic(12);
      }
      tpState.activeCount = 0;
      return;
    }

    if (tpState.activeCount === 1 && e.touches.length === 0) {
      const elapsed = Date.now() - tpState.startTime;
      if (!tpState.moved && elapsed < 260) {
        const now = Date.now();
        if (now - tpState.lastTapTime < 280) {
          sendCtrl({ t: 'dblclick', b: 'left' });
          spawnRipple(trackpad, tpState.startX, tpState.startY);
          showGestureBadge('2× ЛКМ');
          haptic(14);
          tpState.lastTapTime = 0;
        } else {
          sendCtrl({ t: 'click', b: 'left' });
          spawnRipple(trackpad, tpState.startX, tpState.startY);
          showGestureBadge('ЛКМ');
          haptic(8);
          tpState.lastTapTime = now;
        }
      }
      tpState.activeCount = 0;
    }
  }, { passive: false });

  function bindMouseBtn(id, button) {
    const el = $(id);
    let pressed = false;
    el.addEventListener('pointerdown', (e) => {
      e.preventDefault();
      pressed = true;
      el.classList.add('pressed');
      haptic(8);
      sendCtrl({ t: 'down', b: button });
    });
    const release = () => {
      if (!pressed) return;
      pressed = false;
      el.classList.remove('pressed');
      sendCtrl({ t: 'up', b: button });
    };
    el.addEventListener('pointerup', release);
    el.addEventListener('pointercancel', release);
    el.addEventListener('pointerleave', release);
  }
  bindMouseBtn('btn-lmb', 'left');
  bindMouseBtn('btn-mmb', 'middle');
  bindMouseBtn('btn-rmb', 'right');

  function sendTextFromInput(inputEl) {
    const text = inputEl.value;
    if (!text) return;
    if (sendCtrl({ t: 'text', s: text })) {
      inputEl.value = '';
      haptic(8);
    } else {
      toast('Нет связи с ПК', true);
    }
  }

  $('text-form').addEventListener('submit', (e) => { e.preventDefault(); sendTextFromInput($('text-input')); });
  $('screen-kb-bar').addEventListener('submit', (e) => { e.preventDefault(); sendTextFromInput($('screen-kb-input')); });

  document.querySelectorAll('.key-btn').forEach((btn) => {
    btn.addEventListener('click', () => {
      haptic(6);
      sendCtrl({ t: 'key', k: btn.dataset.key.split('+') });
    });
  });

  // Screen WebSocket + Live FPS + Zoom Pill + Tap Ripple
  const screenViewport = $('screen-viewport');
  const screenImg = $('screen-img');
  const screenStatus = $('screen-status');
  const livePill = $('screen-live-pill');
  const fpsLabel = $('screen-fps-label');
  const zoomPill = $('btn-zoom-reset');

  function applyViewportTransform() {
    screenImg.style.transform = `translate(${state.viewTx}px, ${state.viewTy}px) scale(${state.viewScale})`;
    if (state.viewScale > 1.05) {
      zoomPill.textContent = `${state.viewScale.toFixed(1)}× ↺`;
      zoomPill.classList.remove('hidden');
    } else {
      zoomPill.classList.add('hidden');
    }
  }

  function resetViewportTransform() {
    state.viewScale = 1;
    state.viewTx = 0;
    state.viewTy = 0;
    applyViewportTransform();
  }

  zoomPill.addEventListener('click', (e) => { e.stopPropagation(); resetViewportTransform(); haptic(8); });

  function clampViewportPan() {
    const vw = screenViewport.clientWidth;
    const vh = screenViewport.clientHeight;
    state.viewTx = Math.min(0, Math.max(vw * (1 - state.viewScale), state.viewTx));
    state.viewTy = Math.min(0, Math.max(vh * (1 - state.viewScale), state.viewTy));
  }

  function clientToNormalized(clientX, clientY) {
    const vr = screenViewport.getBoundingClientRect();
    const vw = vr.width;
    const vh = vr.height;
    const imgX = (clientX - vr.left - state.viewTx) / state.viewScale;
    const imgY = (clientY - vr.top - state.viewTy) / state.viewScale;

    const natRatio = state.screenNaturalW / Math.max(1, state.screenNaturalH);
    const boxRatio = vw / Math.max(1, vh);
    let drawW, drawH, offX, offY;
    if (natRatio > boxRatio) {
      drawW = vw; drawH = vw / natRatio; offX = 0; offY = (vh - drawH) / 2;
    } else {
      drawH = vh; drawW = vh * natRatio; offX = (vw - drawW) / 2; offY = 0;
    }

    const nx = (imgX - offX) / Math.max(1, drawW);
    const ny = (imgY - offY) / Math.max(1, drawH);
    if (nx < 0 || nx > 1 || ny < 0 || ny > 1) return null;
    return { x: nx, y: ny };
  }

  function sendScreenCfg() {
    if (!state.screenWs || state.screenWs.readyState !== WebSocket.OPEN) return;
    const p = PRESETS[state.screenPreset] || PRESETS.balanced;
    state.screenWs.send(JSON.stringify({
      t: 'cfg',
      monitor: state.screenMonitor,
      fps: p.fps,
      quality: p.quality,
      scale: p.scale,
      paused: state.screenPaused
    }));
  }

  function populateMonitors(monitors) {
    if (!Array.isArray(monitors) || monitors.length === 0) return;
    const sel = $('monitor-select');
    const prev = sel.value;
    sel.innerHTML = '';
    monitors.forEach((m) => {
      const opt = document.createElement('option');
      opt.value = String(m.index);
      opt.textContent = `Экран ${m.index + 1} (${m.width}×${m.height})`;
      sel.appendChild(opt);
    });
    if ([...sel.options].some((o) => o.value === prev)) sel.value = prev;
  }

  function startScreenWs() {
    if (state.screenWs && (state.screenWs.readyState === WebSocket.OPEN || state.screenWs.readyState === WebSocket.CONNECTING)) {
      return;
    }
    screenStatus.textContent = 'Подключение к экрану...';
    screenStatus.classList.remove('hidden');
    livePill.classList.add('hidden');
    state.fpsFrames = 0;
    state.fpsLastTime = performance.now();

    const ws = new WebSocket(wsUrl('/ws/screen'));
    ws.binaryType = 'blob';
    state.screenWs = ws;

    ws.onopen = () => sendScreenCfg();
    ws.onmessage = (ev) => {
      if (typeof ev.data === 'string') {
        try {
          const msg = JSON.parse(ev.data);
          if (msg.t === 'meta') {
            if (msg.width > 0 && msg.height > 0) {
              state.screenNaturalW = msg.width;
              state.screenNaturalH = msg.height;
            }
            populateMonitors(msg.monitors);
          } else if (msg.t === 'status') {
            screenStatus.textContent = msg.message || '';
            screenStatus.classList.remove('hidden');
            livePill.classList.add('hidden');
            if (state.gameMode) {
              const gBan = $('game-status-banner');
              if (gBan) { gBan.textContent = msg.message || 'Экран недоступен'; gBan.classList.remove('hidden'); }
            }
          }
        } catch {}
        return;
      }

      const nextUrl = URL.createObjectURL(ev.data);
      const oldUrl = state.lastFrameUrl;
      state.lastFrameUrl = nextUrl;
      if (state.gameMode) {
        const gImg = $('game-screen-img');
        if (gImg) gImg.src = nextUrl;
        const gBan = $('game-status-banner');
        if (gBan) gBan.classList.add('hidden');
      } else {
        screenImg.src = nextUrl;
      }
      if (oldUrl) URL.revokeObjectURL(oldUrl);
      screenStatus.classList.add('hidden');
      livePill.classList.remove('hidden');

      state.fpsFrames++;
      const now = performance.now();
      if (now - state.fpsLastTime >= 1000) {
        const fps = Math.round((state.fpsFrames * 1000) / (now - state.fpsLastTime));
        fpsLabel.textContent = state.screenPaused ? 'PAUSE' : `LIVE · ${fps} FPS`;
        const gFps = $('game-fps-text');
        if (gFps) gFps.textContent = state.screenPaused ? 'PAUSE' : `${fps} FPS`;
        state.fpsFrames = 0;
        state.fpsLastTime = now;
      }
    };

    ws.onclose = () => {
      if (state.screenWs === ws) state.screenWs = null;
      livePill.classList.add('hidden');
      if (state.authenticated && (state.activeTab === 'screen' || state.gameMode) && !document.hidden) {
        screenStatus.textContent = 'Поток закрыт';
        screenStatus.classList.remove('hidden');
      }
    };
  }

  function stopScreenWs() {
    if (state.screenWs) {
      const ws = state.screenWs;
      state.screenWs = null;
      try { ws.close(); } catch {}
    }
    if (state.lastFrameUrl) {
      URL.revokeObjectURL(state.lastFrameUrl);
      state.lastFrameUrl = null;
    }
    livePill.classList.add('hidden');
  }

  $('monitor-select').addEventListener('change', (e) => {
    state.screenMonitor = Number(e.target.value) || 0;
    resetViewportTransform();
    sendScreenCfg();
  });

  $('preset-select').addEventListener('change', (e) => {
    state.screenPreset = e.target.value;
    sendScreenCfg();
  });

  $('btn-screen-pause').addEventListener('click', () => {
    state.screenPaused = !state.screenPaused;
    $('btn-screen-pause').classList.toggle('active', state.screenPaused);
    fpsLabel.textContent = state.screenPaused ? 'PAUSE' : 'LIVE';
    sendScreenCfg();
  });

  $('btn-screen-kb').addEventListener('click', () => {
    const bar = $('screen-kb-bar');
    bar.classList.toggle('hidden');
    if (!bar.classList.contains('hidden')) $('screen-kb-input').focus();
  });

  $('btn-screen-fs').addEventListener('click', () => {
    if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
    else if (screenViewport.requestFullscreen) screenViewport.requestFullscreen().catch(() => {});
  });

  $('screen-modes').addEventListener('click', (e) => {
    const btn = e.target.closest('button');
    if (!btn) return;
    state.screenMode = btn.dataset.mode;
    $('screen-modes').querySelectorAll('button').forEach((b) => b.classList.toggle('active', b === btn));
    haptic(6);
  });

  const sv = { mode: 'none', startX: 0, startY: 0, lastX: 0, lastY: 0, moved: false, startDist: 0, startScale: 1, startMidX: 0, startMidY: 0, startTx: 0, startTy: 0 };

  screenViewport.addEventListener('touchstart', (e) => {
    if (e.target === zoomPill) return;
    e.preventDefault();
    if (e.touches.length === 1) {
      const t = e.touches[0];
      sv.mode = 'single';
      sv.startX = sv.lastX = t.clientX;
      sv.startY = sv.lastY = t.clientY;
      sv.moved = false;
    } else if (e.touches.length === 2) {
      const a = e.touches[0];
      const b = e.touches[1];
      const vr = screenViewport.getBoundingClientRect();
      sv.mode = 'pinch';
      sv.startDist = Math.max(10, Math.hypot(b.clientX - a.clientX, b.clientY - a.clientY));
      sv.startScale = state.viewScale;
      sv.startMidX = (a.clientX + b.clientX) / 2 - vr.left;
      sv.startMidY = (a.clientY + b.clientY) / 2 - vr.top;
      sv.startTx = state.viewTx;
      sv.startTy = state.viewTy;
    }
  }, { passive: false });

  screenViewport.addEventListener('touchmove', (e) => {
    e.preventDefault();
    if (sv.mode === 'single' && e.touches.length === 1) {
      const t = e.touches[0];
      const dx = t.clientX - sv.lastX;
      const dy = t.clientY - sv.lastY;
      sv.lastX = t.clientX;
      sv.lastY = t.clientY;
      if (Math.hypot(t.clientX - sv.startX, t.clientY - sv.startY) > 6) sv.moved = true;

      if (state.viewScale > 1.02 && sv.moved) {
        state.viewTx += dx;
        state.viewTy += dy;
        clampViewportPan();
        applyViewportTransform();
      } else if (state.screenMode === 'move' && sv.moved) {
        const pt = clientToNormalized(t.clientX, t.clientY);
        if (pt && state.screenWs && state.screenWs.readyState === WebSocket.OPEN) {
          state.screenWs.send(JSON.stringify({ t: 'tap', x: pt.x, y: pt.y, action: 'move' }));
        }
      }
    } else if (sv.mode === 'pinch' && e.touches.length === 2) {
      const a = e.touches[0];
      const b = e.touches[1];
      const vr = screenViewport.getBoundingClientRect();
      const dist = Math.max(10, Math.hypot(b.clientX - a.clientX, b.clientY - a.clientY));
      const nextScale = Math.min(4, Math.max(1, sv.startScale * (dist / sv.startDist)));
      const midX = (a.clientX + b.clientX) / 2 - vr.left;
      const midY = (a.clientY + b.clientY) / 2 - vr.top;
      const ratio = nextScale / sv.startScale;
      state.viewScale = nextScale;
      state.viewTx = midX - (sv.startMidX - sv.startTx) * ratio;
      state.viewTy = midY - (sv.startMidY - sv.startTy) * ratio;
      clampViewportPan();
      applyViewportTransform();
    }
  }, { passive: false });

  screenViewport.addEventListener('touchend', (e) => {
    e.preventDefault();
    if (sv.mode === 'single' && !sv.moved && e.touches.length === 0) {
      const pt = clientToNormalized(sv.startX, sv.startY);
      if (pt && state.screenWs && state.screenWs.readyState === WebSocket.OPEN) {
        state.screenWs.send(JSON.stringify({ t: 'tap', x: pt.x, y: pt.y, action: state.screenMode }));
        spawnRipple(screenViewport, sv.startX, sv.startY, state.screenMode === 'rclick' ? 'right' : '');
        haptic(8);
      }
    }
    if (e.touches.length === 0) sv.mode = 'none';
  }, { passive: false });

  // Media & Power (Capsule Volume)
  function applyAudioUi(volume, muted) {
    const vol = Math.max(0, Math.min(100, Number(volume) || 0));
    $('vol-slider').value = String(vol);
    $('capsule-fill').style.width = `${vol}%`;
    $('capsule-volume').classList.toggle('muted', Boolean(muted));
    $('vol-label').textContent = muted ? 'Muted' : `${vol}%`;

    const icon = $('vol-icon');
    if (muted || vol === 0) {
      icon.innerHTML = '<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><line x1="23" y1="9" x2="17" y2="15"/><line x1="17" y1="9" x2="23" y2="15"/>';
    } else if (vol < 50) {
      icon.innerHTML = '<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/>';
    } else {
      icon.innerHTML = '<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/><path d="M19.07 4.93a10 10 0 0 1 0 14.14"/>';
    }
  }

  let volDebounce = null;
  $('vol-slider').addEventListener('input', (e) => {
    const vol = Number(e.target.value);
    applyAudioUi(vol, false);
    if (!sendCtrl({ t: 'vol', v: vol })) {
      clearTimeout(volDebounce);
      volDebounce = setTimeout(async () => {
        try {
          const resp = await api('/api/audio/volume', { method: 'POST', json: { volume: vol } });
          const data = await resp.json();
          applyAudioUi(data.volume, data.muted);
        } catch {}
      }, 120);
    }
  });

  $('btn-mute').addEventListener('click', async () => {
    haptic(10);
    try {
      const resp = await api('/api/audio/mute', { method: 'POST' });
      const data = await resp.json();
      applyAudioUi(data.volume, data.muted);
    } catch {}
  });

  document.querySelectorAll('[data-media]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      haptic(10);
      try { await api('/api/media', { method: 'POST', json: { action: btn.dataset.media } }); } catch {}
    });
  });

  function applyPowerTimer(timer) {
    clearInterval(state.powerTimerTick);
    const statusEl = $('timer-status');
    const cancelBtn = $('btn-timer-cancel');

    if (!timer || !timer.targetUtc || !timer.remainingSeconds || timer.remainingSeconds <= 0) {
      state.powerTimerTarget = null;
      statusEl.textContent = 'Не активен';
      cancelBtn.classList.add('hidden');
      return;
    }

    state.powerTimerAction = timer.action;
    state.powerTimerTarget = Date.now() + timer.remainingSeconds * 1000;
    cancelBtn.classList.remove('hidden');

    const tick = () => {
      const left = Math.max(0, Math.ceil((state.powerTimerTarget - Date.now()) / 1000));
      if (left <= 0) {
        clearInterval(state.powerTimerTick);
        statusEl.textContent = 'Не активен';
        cancelBtn.classList.add('hidden');
        return;
      }
      const m = Math.floor(left / 60);
      const s = left % 60;
      const label = state.powerTimerAction === 'restart' ? 'Ребут' : 'Выключение';
      statusEl.textContent = `${label} через ${m}:${String(s).padStart(2, '0')}`;
    };
    tick();
    state.powerTimerTick = setInterval(tick, 1000);
  }

  async function runPowerAction(action, delayMinutes = 0) {
    try {
      const resp = await api('/api/power', { method: 'POST', json: { action, delayMinutes } });
      const data = await resp.json();
      applyPowerTimer(data.powerTimer);
      toast('Команда отправлена');
    } catch {}
  }

  document.querySelectorAll('[data-power]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const action = btn.dataset.power;
      if (action === 'lock') { haptic(10); runPowerAction('lock'); }
      else if (action === 'sleep') askConfirm('Сон', 'Перевести ПК в спящий режим?', () => runPowerAction('sleep'));
      else if (action === 'restart') askConfirm('Перезагрузка', 'Перезагрузить компьютер прямо сейчас?', () => runPowerAction('restart'));
      else if (action === 'shutdown') askConfirm('Выключение', 'Выключить компьютер прямо сейчас?', () => runPowerAction('shutdown'));
    });
  });

  document.querySelectorAll('[data-delay]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const mins = Number(btn.dataset.delay);
      askConfirm('Таймер выключения', `Выключить ПК через ${mins} мин.?`, () => runPowerAction('shutdown', mins));
    });
  });

  $('btn-timer-cancel').addEventListener('click', () => runPowerAction('cancel'));

  // Clipboard
  $('btn-clip-pull').addEventListener('click', async () => {
    try {
      const resp = await api('/api/clipboard');
      const data = await resp.json();
      $('clip-text').value = data.text || '';
      toast('Буфер загружен с ПК');
    } catch {}
  });

  $('btn-clip-push').addEventListener('click', async () => {
    try {
      await api('/api/clipboard', { method: 'POST', json: { text: $('clip-text').value } });
      toast('Отправлено в буфер ПК');
    } catch {}
  });

  $('btn-clip-copy').addEventListener('click', async () => {
    const text = $('clip-text').value;
    if (!text) return;
    try {
      if (navigator.clipboard && window.isSecureContext) {
        await navigator.clipboard.writeText(text);
      } else {
        const ta = document.createElement('textarea');
        ta.value = text;
        ta.style.position = 'fixed';
        ta.style.opacity = '0';
        document.body.appendChild(ta);
        ta.select();
        document.execCommand('copy');
        document.body.removeChild(ta);
      }
      toast('Скопировано в телефон');
    } catch {
      toast('Не удалось скопировать', true);
    }
  });

  // Files
  function formatSize(bytes) {
    if (bytes < 1024) return `${bytes} Б`;
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} КБ`;
    if (bytes < 1024 * 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(1)} МБ`;
    return `${(bytes / (1024 * 1024 * 1024)).toFixed(2)} ГБ`;
  }

  function fileExt(name) {
    const i = name.lastIndexOf('.');
    return i >= 0 ? name.slice(i + 1, i + 5) : 'FILE';
  }

  async function loadFiles() {
    try {
      const resp = await api('/api/files');
      const data = await resp.json();
      const list = $('files-list');
      list.innerHTML = '';
      const files = data.files || [];
      if (files.length === 0) {
        const empty = document.createElement('li');
        empty.className = 'muted';
        empty.textContent = 'Папка обмена пока пуста.';
        list.appendChild(empty);
        return;
      }

      files.forEach((f) => {
        const li = document.createElement('li');
        li.className = 'file-item';

        const badge = document.createElement('div');
        badge.className = 'file-badge';
        badge.textContent = fileExt(f.name);

        const meta = document.createElement('div');
        meta.className = 'file-meta';
        const nameEl = document.createElement('div');
        nameEl.className = 'file-name';
        nameEl.textContent = f.name;
        const sizeEl = document.createElement('div');
        sizeEl.className = 'file-size';
        sizeEl.textContent = formatSize(f.size);
        meta.append(nameEl, sizeEl);

        const actions = document.createElement('div');
        actions.className = 'file-actions';

        const dl = document.createElement('a');
        dl.className = 'btn-chip icon-only';
        dl.style.textDecoration = 'none';
        dl.innerHTML = '<svg viewBox="0 0 24 24" class="svg-icon-sm"><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" y1="15" x2="12" y2="3"/></svg>';
        dl.href = `/api/files/download?name=${encodeURIComponent(f.name)}`;
        dl.setAttribute('download', f.name);

        const del = document.createElement('button');
        del.type = 'button';
        del.className = 'btn-chip icon-only btn-danger';
        del.innerHTML = '<svg viewBox="0 0 24 24" class="svg-icon-sm"><polyline points="3 6 5 6 21 6"/><path d="M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6"/><path d="M10 11v6M14 11v6"/></svg>';
        del.addEventListener('click', () => {
          askConfirm('Удалить файл', `Удалить «${f.name}» с ПК?`, async () => {
            try {
              const r = await api(`/api/files?name=${encodeURIComponent(f.name)}`, { method: 'DELETE' });
              if (r.ok) {
                toast('Файл удалён');
                loadFiles();
              }
            } catch {}
          });
        });

        actions.append(dl, del);
        li.append(badge, meta, actions);
        list.appendChild(li);
      });
    } catch {}
  }

  $('btn-files-refresh').addEventListener('click', () => { haptic(6); loadFiles(); });
  $('btn-file-pick').addEventListener('click', () => $('file-input').click());

  function uploadSingleFile(file, index, total) {
    return new Promise((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      xhr.open('POST', '/api/files/upload');
      xhr.setRequestHeader('X-DeskLink-Client', '1');
      xhr.setRequestHeader('X-File-Name', encodeURIComponent(file.name));
      xhr.withCredentials = true;

      xhr.upload.onprogress = (ev) => {
        if (ev.lengthComputable) {
          const pct = Math.round(((index + ev.loaded / ev.total) / total) * 100);
          $('upload-progress-fill').style.width = `${pct}%`;
          $('upload-progress-text').textContent = `${pct}%`;
        }
      };
      xhr.onload = () => (xhr.status >= 200 && xhr.status < 300 ? resolve() : reject(new Error(`HTTP ${xhr.status}`)));
      xhr.onerror = () => reject(new Error('network'));
      xhr.send(file);
    });
  }

  $('file-input').addEventListener('change', async (e) => {
    const files = Array.from(e.target.files || []);
    if (files.length === 0) return;

    const wrap = $('upload-progress-wrap');
    wrap.classList.remove('hidden');
    $('upload-progress-fill').style.width = '0%';
    $('upload-progress-text').textContent = '0%';

    try {
      for (let i = 0; i < files.length; i++) await uploadSingleFile(files[i], i, files.length);
      toast(`Загружено файлов: ${files.length}`);
      loadFiles();
    } catch {
      toast('Ошибка загрузки файла', true);
    } finally {
      wrap.classList.add('hidden');
      e.target.value = '';
    }
  });

  // Roaming trust token & Lockscreen unlock helpers
  function hasAndroidBridge() {
    return !!(window.DeskLinkAndroid && typeof window.DeskLinkAndroid.getTrustedToken === 'function');
  }

  async function ensureRoamingToken(machineId) {
    if (!machineId || !hasAndroidBridge()) return;
    try {
      const existing = window.DeskLinkAndroid.getTrustedToken(machineId);
      if (existing && existing.length > 10) return;
      const resp = await api('/api/auth/roaming-token', { method: 'POST' });
      if (!resp.ok) return;
      const data = await resp.json();
      if (data && data.token && typeof window.DeskLinkAndroid.saveTrustedToken === 'function') {
        window.DeskLinkAndroid.saveTrustedToken(machineId, data.token);
      }
    } catch {}
  }

  async function tryResumeTrustedSession(machineId) {
    if (!machineId || !hasAndroidBridge()) return false;
    try {
      const token = window.DeskLinkAndroid.getTrustedToken(machineId);
      if (!token) return false;
      const resp = await fetch('/api/auth/resume', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-DeskLink-Client': '1' },
        credentials: 'same-origin',
        body: JSON.stringify({ token })
      });
      if (resp.ok) return true;
      if (resp.status === 401 && typeof window.DeskLinkAndroid.clearTrustedToken === 'function') {
        window.DeskLinkAndroid.clearTrustedToken(machineId);
      }
    } catch {}
    return false;
  }

  function unlockStorageKey() {
    return `dl_unlock_${state.machineId || 'default'}`;
  }

  function loadUnlockConfig() {
    try {
      let raw = '';
      if (state.machineId && window.DeskLinkAndroid && typeof window.DeskLinkAndroid.getUnlockConfig === 'function') {
        raw = window.DeskLinkAndroid.getUnlockConfig(state.machineId) || '';
      }
      if (!raw) raw = localStorage.getItem(unlockStorageKey()) || '';
      if (!raw) return { password: '', pressEnter: true, useSas: false };
      const parsed = JSON.parse(raw);
      return {
        password: typeof parsed.password === 'string' ? parsed.password : '',
        pressEnter: parsed.pressEnter !== false,
        useSas: !!parsed.useSas
      };
    } catch {
      return { password: '', pressEnter: true, useSas: false };
    }
  }

  function saveUnlockConfig(cfg) {
    const raw = JSON.stringify({
      password: cfg.password || '',
      pressEnter: cfg.pressEnter !== false,
      useSas: !!cfg.useSas
    });
    if (state.machineId && window.DeskLinkAndroid && typeof window.DeskLinkAndroid.saveUnlockConfig === 'function') {
      window.DeskLinkAndroid.saveUnlockConfig(state.machineId, raw);
    } else {
      try { localStorage.setItem(unlockStorageKey(), raw); } catch {}
    }
    updateUnlockBadge();
  }

  function clearUnlockConfig() {
    if (state.machineId && window.DeskLinkAndroid && typeof window.DeskLinkAndroid.clearUnlockConfig === 'function') {
      window.DeskLinkAndroid.clearUnlockConfig(state.machineId);
    }
    try { localStorage.removeItem(unlockStorageKey()); } catch {}
    updateUnlockBadge();
  }

  function updateUnlockBadge() {
    const badge = $('unlock-saved-badge');
    if (!badge) return;
    const cfg = loadUnlockConfig();
    badge.textContent = cfg.password ? 'Пароль сохранён' : 'Не задан';
    badge.style.color = cfg.password ? '#38d9a9' : '';
  }

  function applyServiceMode(isSvc) {
    state.serviceMode = !!isSvc;
    const cardWarn = $('unlock-service-warn');
    const bannerWarn = $('banner-service-warn');
    if (cardWarn) cardWarn.classList.toggle('hidden', state.serviceMode);
    if (bannerWarn) bannerWarn.classList.toggle('hidden', state.serviceMode);
  }

  function applyDesktopState(deskState) {
    if (!deskState) return;
    state.desktopState = deskState;
    const locked = deskState === 'lockscreen';
    const banner = $('lockscreen-banner');
    const sasChip = $('btn-screen-sas');
    if (banner) banner.classList.toggle('hidden', !locked);
    if (sasChip) sasChip.classList.toggle('hidden', !locked);
  }

  function openUnlockModal() {
    const cfg = loadUnlockConfig();
    $('unlock-pwd-input').value = cfg.password || '';
    $('unlock-pwd-input').type = 'password';
    $('unlock-enter-chk').checked = cfg.pressEnter !== false;
    $('unlock-sas-chk').checked = !!cfg.useSas;
    $('unlock-modal').classList.remove('hidden');
    haptic(10);
  }

  function closeUnlockModal() {
    $('unlock-modal').classList.add('hidden');
  }

  async function runUnlock(cfgOverride = null) {
    const cfg = cfgOverride || loadUnlockConfig();
    if (!cfg.password) {
      openUnlockModal();
      return;
    }
    toast('Бужу ПК и ввожу пароль...');
    haptic(14);
    try {
      const resp = await api('/api/system/unlock', {
        method: 'POST',
        json: {
          password: cfg.password,
          pressEnter: cfg.pressEnter !== false,
          useSas: !!cfg.useSas
        }
      });
      const data = await resp.json().catch(() => ({}));
      if (data.state === 'unlocked' || data.state === 'already_unlocked') {
        applyDesktopState('default');
        toast(data.message || 'ПК разблокирован!');
      } else if (data.state === 'service_required' || data.state === 'input_blocked') {
        toast(data.message || 'Требуется Служба Windows на ПК', true, 5000);
      } else {
        toast(data.message || 'Команда отправлена', !data.ok, data.ok ? 3000 : 4500);
      }
    } catch {}
  }

  async function sendSas() {
    haptic(12);
    try {
      const resp = await api('/api/system/sas', { method: 'POST' });
      const data = await resp.json().catch(() => ({}));
      toast(data.ok ? 'Отправлено Ctrl+Alt+Del' : 'Ctrl+Alt+Del недоступен (включите службу Windows)', !data.ok);
    } catch {}
  }

  $('btn-banner-unlock').addEventListener('click', () => runUnlock());
  $('btn-banner-sas').addEventListener('click', sendSas);
  $('btn-banner-settings').addEventListener('click', openUnlockModal);
  $('btn-screen-unlock').addEventListener('click', () => runUnlock());
  $('btn-screen-sas').addEventListener('click', sendSas);
  $('btn-media-unlock').addEventListener('click', () => runUnlock());
  $('btn-media-unlock-cfg').addEventListener('click', openUnlockModal);

  $('unlock-modal').addEventListener('click', (e) => {
    if (e.target === $('unlock-modal')) closeUnlockModal();
  });
  $('btn-unlock-eye').addEventListener('click', () => {
    const inp = $('unlock-pwd-input');
    inp.type = inp.type === 'password' ? 'text' : 'password';
  });
  $('btn-unlock-save').addEventListener('click', () => {
    const cfg = {
      password: $('unlock-pwd-input').value,
      pressEnter: $('unlock-enter-chk').checked,
      useSas: $('unlock-sas-chk').checked
    };
    saveUnlockConfig(cfg);
    closeUnlockModal();
    toast(cfg.password ? 'Пароль сохранён на телефоне' : 'Настройки сохранены');
  });
  $('btn-unlock-run').addEventListener('click', async () => {
    const cfg = {
      password: $('unlock-pwd-input').value,
      pressEnter: $('unlock-enter-chk').checked,
      useSas: $('unlock-sas-chk').checked
    };
    saveUnlockConfig(cfg);
    closeUnlockModal();
    await runUnlock(cfg);
  });
  $('btn-unlock-delete').addEventListener('click', () => {
    clearUnlockConfig();
    $('unlock-pwd-input').value = '';
    closeUnlockModal();
    toast('Пароль удалён с телефона');
  });

  async function loadSystemInfo() {
    try {
      const resp = await api('/api/system/info');
      const data = await resp.json();
      if (data.machineName) $('machine-name').textContent = data.machineName;
      if (data.machineId) {
        state.machineId = data.machineId;
        updateUnlockBadge();
      }
      if (typeof data.serviceMode === 'boolean') applyServiceMode(data.serviceMode);
      if (data.desktopState) applyDesktopState(data.desktopState);
      if (data.audio) applyAudioUi(data.audio.volume, data.audio.muted);
      if (data.powerTimer) applyPowerTimer(data.powerTimer);
      populateMonitors(data.monitors);
    } catch {}
  }

  // ===================================================================
  // Steam-Style Fullscreen Game Mode Controller
  // ===================================================================
  const gameState = {
    preset: localStorage.getItem('dl_game_preset') === 'arcade' ? 'arcade' : 'shooter',
    touchMode: localStorage.getItem('dl_game_touch') === 'tap' ? 'tap' : 'look',
    fit: localStorage.getItem('dl_game_fit') === 'cover' ? 'cover' : 'contain',
    autoSprint: localStorage.getItem('dl_game_autosprint') !== '0',
    opacity: Number(localStorage.getItem('dl_game_opacity')) || 72,
    lookSens: Number(localStorage.getItem('dl_game_look')) || 1.6,
    hudHidden: false,
    editingLayout: false,
    sprintLocked: false,
    heldKeys: new Set(),
    heldMouse: new Set(),
    stickKeys: new Set()
  };

  function releaseAllGameInputsLocalOnly() {
    gameState.heldKeys.clear();
    gameState.heldMouse.clear();
    gameState.stickKeys.clear();
    gameState.sprintLocked = false;
    const sl = $('btn-game-sprint-lock');
    if (sl) sl.classList.remove('locked');
    document.querySelectorAll('#game-overlay .pressed').forEach((el) => el.classList.remove('pressed'));
  }

  function releaseAllGameInputs() {
    if (gameState.heldKeys.size > 0 || gameState.heldMouse.size > 0) {
      sendCtrl({ t: 'release_all' });
    }
    releaseAllGameInputsLocalOnly();
  }

  function setGameKey(code, down) {
    if (!code) return;
    if (down) {
      if (gameState.heldKeys.has(code)) return;
      gameState.heldKeys.add(code);
      sendCtrl({ t: 'keydown', k: code });
    } else {
      if (!gameState.heldKeys.has(code)) return;
      gameState.heldKeys.delete(code);
      sendCtrl({ t: 'keyup', k: code });
    }
  }

  function setGameMouse(button, down) {
    if (!button) return;
    if (down) {
      if (gameState.heldMouse.has(button)) return;
      gameState.heldMouse.add(button);
      sendCtrl({ t: 'down', b: button });
    } else {
      if (!gameState.heldMouse.has(button)) return;
      gameState.heldMouse.delete(button);
      sendCtrl({ t: 'up', b: button });
    }
  }

  function applyGamePreset(presetName) {
    gameState.preset = GAME_PRESETS[presetName] ? presetName : 'shooter';
    localStorage.setItem('dl_game_preset', gameState.preset);
    const preset = GAME_PRESETS[gameState.preset];

    document.querySelectorAll('[data-glegend]').forEach((el) => {
      const role = el.dataset.glegend;
      if (preset.roles[role]) el.textContent = preset.roles[role].label;
    });

    const ticks = document.querySelectorAll('#game-stick-base .stick-tick');
    if (ticks.length === 4) {
      preset.stickLabels.forEach((lbl, idx) => { ticks[idx].textContent = lbl; });
    }

    document.querySelectorAll('#game-preset-row button').forEach((b) => {
      b.classList.toggle('active', b.dataset.gpreset === gameState.preset);
    });
  }

  function applyGameOpacity(val) {
    gameState.opacity = Math.max(25, Math.min(100, Number(val) || 72));
    localStorage.setItem('dl_game_opacity', String(gameState.opacity));
    $('game-overlay').style.setProperty('--game-ctrl-opacity', String(gameState.opacity / 100));
    $('rng-game-opacity').value = String(gameState.opacity);
    $('game-opacity-val').textContent = `${gameState.opacity}%`;
  }

  function applyGameLookSens(val) {
    gameState.lookSens = Math.max(0.5, Math.min(3.5, Number(val) || 1.6));
    localStorage.setItem('dl_game_look', String(gameState.lookSens));
    $('rng-game-look').value = String(gameState.lookSens);
    $('game-look-val').textContent = `${gameState.lookSens.toFixed(1)}×`;
  }

  function applyGameFit(fit) {
    gameState.fit = fit === 'cover' ? 'cover' : 'contain';
    localStorage.setItem('dl_game_fit', gameState.fit);
    $('game-screen-wrap').classList.toggle('cover', gameState.fit === 'cover');
    document.querySelectorAll('#game-fit-row button').forEach((b) => {
      b.classList.toggle('active', b.dataset.gfit === gameState.fit);
    });
  }

  function applyGameTouchMode(mode) {
    gameState.touchMode = mode === 'tap' ? 'tap' : 'look';
    localStorage.setItem('dl_game_touch', gameState.touchMode);
    document.querySelectorAll('#game-touchmode-row button').forEach((b) => {
      b.classList.toggle('active', b.dataset.gtouch === gameState.touchMode);
    });
  }

  function loadGameLayout() {
    try {
      const saved = JSON.parse(localStorage.getItem('dl_game_layout_v1') || '{}');
      document.querySelectorAll('#game-controls .game-cluster').forEach((el) => {
        const pos = saved[el.dataset.cluster];
        if (pos && typeof pos.x === 'number' && typeof pos.y === 'number') {
          el.style.setProperty('--tx', `${pos.x}px`);
          el.style.setProperty('--ty', `${pos.y}px`);
          el.dataset.tx = String(pos.x);
          el.dataset.ty = String(pos.y);
        }
      });
    } catch {}
  }

  function saveGameLayout() {
    const out = {};
    document.querySelectorAll('#game-controls .game-cluster').forEach((el) => {
      out[el.dataset.cluster] = {
        x: Number(el.dataset.tx) || 0,
        y: Number(el.dataset.ty) || 0
      };
    });
    try { localStorage.setItem('dl_game_layout_v1', JSON.stringify(out)); } catch {}
  }

  function resetGameLayout() {
    try { localStorage.removeItem('dl_game_layout_v1'); } catch {}
    document.querySelectorAll('#game-controls .game-cluster').forEach((el) => {
      el.style.setProperty('--tx', '0px');
      el.style.setProperty('--ty', '0px');
      el.dataset.tx = '0';
      el.dataset.ty = '0';
    });
  }

  function setGameEditMode(editing) {
    gameState.editingLayout = editing;
    $('game-overlay').classList.toggle('editing', editing);
    $('game-edit-banner').classList.toggle('hidden', !editing);
    if (editing) {
      gameState.hudHidden = false;
      $('game-controls').classList.remove('hud-hidden');
      $('btn-game-toggle-hud').textContent = 'Скрыть кнопки';
      releaseAllGameInputs();
    }
  }

  function enterGameMode() {
    if (!state.authenticated || state.gameMode) return;
    state.gameMode = true;
    state.prevPresetBeforeGame = state.screenPreset;
    state.screenPreset = 'game';
    $('preset-select').value = 'game';
    state.screenPaused = false;

    applyGamePreset(gameState.preset);
    applyGameOpacity(gameState.opacity);
    applyGameLookSens(gameState.lookSens);
    applyGameFit(gameState.fit);
    applyGameTouchMode(gameState.touchMode);
    $('chk-game-autosprint').checked = gameState.autoSprint;
    loadGameLayout();

    $('game-overlay').classList.remove('hidden');
    $('game-menu-sheet').classList.add('hidden');
    $('game-status-banner').classList.remove('hidden');
    $('game-status-banner').textContent = 'Подключение к экрану ПК...';

    if (window.DeskLinkAndroid && typeof window.DeskLinkAndroid.setGameMode === 'function') {
      try { window.DeskLinkAndroid.setGameMode(true); } catch {}
    } else {
      if (document.documentElement.requestFullscreen) {
        document.documentElement.requestFullscreen().catch(() => {});
      }
      if (screen.orientation && screen.orientation.lock) {
        screen.orientation.lock('landscape').catch(() => {});
      }
    }

    haptic(14);
    if (state.screenWs && state.screenWs.readyState === WebSocket.OPEN) {
      sendScreenCfg();
      if (state.lastFrameUrl) {
        $('game-screen-img').src = state.lastFrameUrl;
        $('game-status-banner').classList.add('hidden');
      }
    } else {
      startScreenWs();
    }

    document.querySelectorAll('#game-quality-row button').forEach((b) => {
      b.classList.toggle('active', b.dataset.gq === state.screenPreset);
    });
  }

  function exitGameMode() {
    if (!state.gameMode) return;
    setGameEditMode(false);
    releaseAllGameInputs();
    state.gameMode = false;
    state.screenPreset = state.prevPresetBeforeGame || 'balanced';
    $('preset-select').value = state.screenPreset;
    $('game-kb-bar').classList.add('hidden');
    $('game-menu-sheet').classList.add('hidden');
    $('game-overlay').classList.add('hidden');

    if (window.DeskLinkAndroid && typeof window.DeskLinkAndroid.setGameMode === 'function') {
      try { window.DeskLinkAndroid.setGameMode(false); } catch {}
    } else {
      if (screen.orientation && screen.orientation.unlock) {
        try { screen.orientation.unlock(); } catch {}
      }
      if (document.fullscreenElement && document.exitFullscreen) {
        document.exitFullscreen().catch(() => {});
      }
    }

    if (state.activeTab === 'screen') {
      if (state.lastFrameUrl) screenImg.src = state.lastFrameUrl;
      sendScreenCfg();
    } else {
      stopScreenWs();
    }
    haptic(10);
  }

  window.DeskLinkExitGameMode = exitGameMode;

  $('btn-top-game').addEventListener('click', enterGameMode);
  $('btn-screen-game').addEventListener('click', enterGameMode);
  $('btn-game-exit-quick').addEventListener('click', exitGameMode);
  $('btn-game-exit').addEventListener('click', exitGameMode);

  $('btn-game-menu').addEventListener('click', () => {
    $('game-menu-sheet').classList.remove('hidden');
    haptic(8);
  });
  $('btn-game-menu-close').addEventListener('click', () => $('game-menu-sheet').classList.add('hidden'));
  $('game-menu-sheet').addEventListener('click', (e) => {
    if (e.target === $('game-menu-sheet')) $('game-menu-sheet').classList.add('hidden');
  });

  $('game-preset-row').addEventListener('click', (e) => {
    const btn = e.target.closest('button');
    if (!btn) return;
    releaseAllGameInputs();
    applyGamePreset(btn.dataset.gpreset);
    haptic(8);
  });

  $('game-touchmode-row').addEventListener('click', (e) => {
    const btn = e.target.closest('button');
    if (!btn) return;
    applyGameTouchMode(btn.dataset.gtouch);
    haptic(8);
  });

  $('game-quality-row').addEventListener('click', (e) => {
    const btn = e.target.closest('button');
    if (!btn) return;
    state.screenPreset = btn.dataset.gq;
    $('preset-select').value = state.screenPreset;
    document.querySelectorAll('#game-quality-row button').forEach((b) => {
      b.classList.toggle('active', b === btn);
    });
    sendScreenCfg();
    haptic(8);
  });

  $('game-fit-row').addEventListener('click', (e) => {
    const btn = e.target.closest('button');
    if (!btn) return;
    applyGameFit(btn.dataset.gfit);
    haptic(8);
  });

  $('chk-game-autosprint').addEventListener('change', (e) => {
    gameState.autoSprint = e.target.checked;
    localStorage.setItem('dl_game_autosprint', gameState.autoSprint ? '1' : '0');
  });
  $('rng-game-opacity').addEventListener('input', (e) => applyGameOpacity(e.target.value));
  $('rng-game-look').addEventListener('input', (e) => applyGameLookSens(e.target.value));

  $('btn-game-edit-layout').addEventListener('click', () => {
    $('game-menu-sheet').classList.add('hidden');
    setGameEditMode(true);
  });
  $('btn-game-layout-done').addEventListener('click', () => {
    saveGameLayout();
    setGameEditMode(false);
    toast('Раскладка сохранена');
  });
  $('btn-game-layout-reset').addEventListener('click', () => {
    resetGameLayout();
    haptic(10);
  });

  $('btn-game-toggle-hud').addEventListener('click', () => {
    gameState.hudHidden = !gameState.hudHidden;
    $('game-controls').classList.toggle('hud-hidden', gameState.hudHidden);
    $('btn-game-toggle-hud').textContent = gameState.hudHidden ? 'Показать кнопки' : 'Скрыть кнопки';
    $('game-menu-sheet').classList.add('hidden');
  });

  $('btn-game-kb').addEventListener('click', () => {
    const bar = $('game-kb-bar');
    bar.classList.toggle('hidden');
    if (!bar.classList.contains('hidden')) $('game-kb-input').focus();
  });
  $('game-kb-bar').addEventListener('submit', (e) => {
    e.preventDefault();
    sendTextFromInput($('game-kb-input'));
    $('game-kb-bar').classList.add('hidden');
  });

  // Shift lock pill
  $('btn-game-sprint-lock').addEventListener('click', () => {
    gameState.sprintLocked = !gameState.sprintLocked;
    $('btn-game-sprint-lock').classList.toggle('locked', gameState.sprintLocked);
    setGameKey('lshift', gameState.sprintLocked);
    haptic(10);
  });

  // Bind holdable utility keys (Tab, Esc, Ctrl)
  document.querySelectorAll('#game-util-bar [data-gkey]').forEach((btn) => {
    const code = btn.dataset.gkey;
    const activePtrs = new Set();
    btn.addEventListener('pointerdown', (e) => {
      e.preventDefault();
      e.stopPropagation();
      try { btn.setPointerCapture(e.pointerId); } catch {}
      activePtrs.add(e.pointerId);
      btn.classList.add('pressed');
      setGameKey(code, true);
      haptic(8);
    });
    const rel = (e) => {
      if (!activePtrs.delete(e.pointerId)) return;
      if (activePtrs.size === 0) {
        btn.classList.remove('pressed');
        setGameKey(code, false);
      }
    };
    btn.addEventListener('pointerup', rel);
    btn.addEventListener('pointercancel', rel);
  });

  // Bind holdable role buttons (ABXY, LT/LB/RT/RB, D-Pad)
  document.querySelectorAll('#game-controls [data-grole]').forEach((btn) => {
    const role = btn.dataset.grole;
    const activePtrs = new Set();
    let heldBinding = null;
    btn.addEventListener('pointerdown', (e) => {
      if (gameState.editingLayout) return;
      e.preventDefault();
      e.stopPropagation();
      try { btn.setPointerCapture(e.pointerId); } catch {}
      const binding = (GAME_PRESETS[gameState.preset] || GAME_PRESETS.shooter).roles[role];
      if (!binding) return;
      heldBinding = binding;
      activePtrs.add(e.pointerId);
      btn.classList.add('pressed');
      if (binding.type === 'mouse') setGameMouse(binding.code, true);
      else setGameKey(binding.code, true);
      haptic(8);
    });
    const rel = (e) => {
      if (!activePtrs.delete(e.pointerId)) return;
      if (activePtrs.size === 0) {
        btn.classList.remove('pressed');
        if (heldBinding) {
          if (heldBinding.type === 'mouse') setGameMouse(heldBinding.code, false);
          else setGameKey(heldBinding.code, false);
          heldBinding = null;
        }
      }
    };
    btn.addEventListener('pointerup', rel);
    btn.addEventListener('pointercancel', rel);
  });

  // Virtual analog left stick (8-way WASD / Arrows + auto-sprint ring)
  const stickBase = $('game-stick-base');
  const stickKnob = $('game-stick-knob');
  let stickPtrId = null;

  function updateStickKeys(nx, ny, distRatio) {
    const preset = GAME_PRESETS[gameState.preset] || GAME_PRESETS.shooter;
    const next = new Set();
    if (distRatio >= 0.22) {
      if (ny < -0.32) next.add(preset.stick.up);
      if (ny > 0.32) next.add(preset.stick.down);
      if (nx < -0.32) next.add(preset.stick.left);
      if (nx > 0.32) next.add(preset.stick.right);
      if (gameState.autoSprint && distRatio > 0.86) next.add('lshift');
    }

    stickBase.classList.toggle('sprinting', next.has('lshift'));

    for (const prevKey of Array.from(gameState.stickKeys)) {
      if (!next.has(prevKey)) {
        gameState.stickKeys.delete(prevKey);
        if (!(prevKey === 'lshift' && gameState.sprintLocked)) setGameKey(prevKey, false);
      }
    }
    for (const k of next) {
      if (!gameState.stickKeys.has(k)) {
        gameState.stickKeys.add(k);
        setGameKey(k, true);
      }
    }
  }

  function handleStickMove(clientX, clientY) {
    const rect = stickBase.getBoundingClientRect();
    const cx = rect.left + rect.width / 2;
    const cy = rect.top + rect.height / 2;
    const maxR = rect.width * 0.34;
    let dx = clientX - cx;
    let dy = clientY - cy;
    const dist = Math.hypot(dx, dy);
    const clamped = Math.min(dist, maxR);
    if (dist > 0.001) {
      dx = (dx / dist) * clamped;
      dy = (dy / dist) * clamped;
    }
    stickKnob.style.transform = `translate3d(${dx}px, ${dy}px, 0)`;
    updateStickKeys(dx / Math.max(1, maxR), dy / Math.max(1, maxR), clamped / Math.max(1, maxR));
  }

  stickBase.addEventListener('pointerdown', (e) => {
    if (gameState.editingLayout || stickPtrId !== null) return;
    e.preventDefault();
    e.stopPropagation();
    stickPtrId = e.pointerId;
    try { stickBase.setPointerCapture(e.pointerId); } catch {}
    handleStickMove(e.clientX, e.clientY);
  });
  stickBase.addEventListener('pointermove', (e) => {
    if (e.pointerId !== stickPtrId) return;
    e.preventDefault();
    handleStickMove(e.clientX, e.clientY);
  });
  const endStick = (e) => {
    if (e.pointerId !== stickPtrId) return;
    stickPtrId = null;
    stickKnob.style.transform = 'translate3d(0, 0, 0)';
    updateStickKeys(0, 0, 0);
  };
  stickBase.addEventListener('pointerup', endStick);
  stickBase.addEventListener('pointercancel', endStick);

  // Hybrid right/background camera look & direct tap surface
  const lookLayer = $('game-look-layer');
  const lookPtrs = new Map();
  let lookPendDx = 0;
  let lookPendDy = 0;
  let lookRaf = false;

  function queueLookMove(dx, dy) {
    lookPendDx += dx;
    lookPendDy += dy;
    if (!lookRaf) {
      lookRaf = true;
      requestAnimationFrame(() => {
        lookRaf = false;
        const ix = Math.round(lookPendDx);
        const iy = Math.round(lookPendDy);
        lookPendDx -= ix;
        lookPendDy -= iy;
        if (ix !== 0 || iy !== 0) sendCtrl({ t: 'move', dx: ix, dy: iy });
      });
    }
  }

  function gameClientToNormalized(clientX, clientY) {
    const img = $('game-screen-img');
    const vr = $('game-screen-wrap').getBoundingClientRect();
    const vw = vr.width;
    const vh = vr.height;
    const natRatio = state.screenNaturalW / Math.max(1, state.screenNaturalH);
    const boxRatio = vw / Math.max(1, vh);
    let drawW, drawH, offX, offY;
    if (gameState.fit === 'cover') {
      if (natRatio > boxRatio) {
        drawH = vh; drawW = vh * natRatio; offX = (vw - drawW) / 2; offY = 0;
      } else {
        drawW = vw; drawH = vw / natRatio; offX = 0; offY = (vh - drawH) / 2;
      }
    } else if (natRatio > boxRatio) {
      drawW = vw; drawH = vw / natRatio; offX = 0; offY = (vh - drawH) / 2;
    } else {
      drawH = vh; drawW = vh * natRatio; offX = (vw - drawW) / 2; offY = 0;
    }
    const nx = (clientX - vr.left - offX) / Math.max(1, drawW);
    const ny = (clientY - vr.top - offY) / Math.max(1, drawH);
    if (nx < 0 || nx > 1 || ny < 0 || ny > 1) return null;
    return { x: nx, y: ny };
  }

  lookLayer.addEventListener('pointerdown', (e) => {
    if (gameState.editingLayout) return;
    e.preventDefault();
    try { lookLayer.setPointerCapture(e.pointerId); } catch {}
    lookPtrs.set(e.pointerId, {
      sx: e.clientX, sy: e.clientY,
      lx: e.clientX, ly: e.clientY,
      t0: Date.now(), moved: false
    });
  });
  lookLayer.addEventListener('pointermove', (e) => {
    const info = lookPtrs.get(e.pointerId);
    if (!info) return;
    e.preventDefault();
    const dx = e.clientX - info.lx;
    const dy = e.clientY - info.ly;
    info.lx = e.clientX;
    info.ly = e.clientY;
    if (!info.moved && Math.hypot(e.clientX - info.sx, e.clientY - info.sy) > 8) info.moved = true;
    if (gameState.touchMode === 'look') {
      queueLookMove(dx * gameState.lookSens * 1.45, dy * gameState.lookSens * 1.45);
    }
  });
  const endLook = (e) => {
    const info = lookPtrs.get(e.pointerId);
    if (!info) return;
    lookPtrs.delete(e.pointerId);
    const elapsed = Date.now() - info.t0;
    if (!info.moved && elapsed < 240) {
      if (gameState.touchMode === 'tap') {
        const pt = gameClientToNormalized(info.sx, info.sy);
        if (pt && state.screenWs && state.screenWs.readyState === WebSocket.OPEN) {
          state.screenWs.send(JSON.stringify({ t: 'tap', x: pt.x, y: pt.y, action: 'click' }));
          haptic(8);
        }
      } else {
        sendCtrl({ t: 'click', b: 'left' });
        haptic(6);
      }
    }
  };
  lookLayer.addEventListener('pointerup', endLook);
  lookLayer.addEventListener('pointercancel', endLook);

  // Drag-to-reposition clusters when Edit Layout is active
  document.querySelectorAll('#game-controls .game-cluster').forEach((cluster) => {
    let dragPtr = null;
    let sx = 0, sy = 0, bx = 0, by = 0;
    cluster.addEventListener('pointerdown', (e) => {
      if (!gameState.editingLayout) return;
      e.preventDefault();
      e.stopPropagation();
      dragPtr = e.pointerId;
      try { cluster.setPointerCapture(e.pointerId); } catch {}
      sx = e.clientX; sy = e.clientY;
      bx = Number(cluster.dataset.tx) || 0;
      by = Number(cluster.dataset.ty) || 0;
    });
    cluster.addEventListener('pointermove', (e) => {
      if (e.pointerId !== dragPtr) return;
      e.preventDefault();
      const nx = Math.round(bx + (e.clientX - sx));
      const ny = Math.round(by + (e.clientY - sy));
      cluster.dataset.tx = String(nx);
      cluster.dataset.ty = String(ny);
      cluster.style.setProperty('--tx', `${nx}px`);
      cluster.style.setProperty('--ty', `${ny}px`);
    });
    const stopDrag = (e) => {
      if (e.pointerId !== dragPtr) return;
      dragPtr = null;
    };
    cluster.addEventListener('pointerup', stopDrag);
    cluster.addEventListener('pointercancel', stopDrag);
  });

  async function init() {
    if ('serviceWorker' in navigator) navigator.serviceWorker.register('/sw.js').catch(() => {});

    if (window.DeskLinkAndroid && typeof window.DeskLinkAndroid.openServerPicker === 'function') {
      const openPicker = () => window.DeskLinkAndroid.openServerPicker();
      const btnTop = $('btn-switch-pc');
      const btnPin = $('btn-pin-switch-pc');
      if (btnTop) { btnTop.classList.remove('hidden'); btnTop.addEventListener('click', openPicker); }
      if (btnPin) { btnPin.classList.remove('hidden'); btnPin.addEventListener('click', openPicker); }
    }

    const params = new URLSearchParams(location.search);
    if (params.get('pair') === 'expired') {
      history.replaceState({}, '', '/');
      toast('QR-ссылка истекла или уже использована', true);
    }

    try {
      const resp = await fetch('/api/auth/status', { credentials: 'same-origin' });
      const data = await resp.json();
      if (data.machineId) state.machineId = data.machineId;
      if (typeof data.serviceMode === 'boolean') applyServiceMode(data.serviceMode);
      if (data.authenticated) {
        showAppShell(data.machineName, data.machineId);
      } else if (!data.paused && data.machineId && await tryResumeTrustedSession(data.machineId)) {
        showAppShell(data.machineName, data.machineId);
        toast('Устройство опознано автоматически');
      } else {
        showPinScreen(data.paused ? 'Доступ на ПК поставлен на паузу' : '');
      }
    } catch {
      showPinScreen('Нет связи с ПК');
    }
  }

  init();
})();
