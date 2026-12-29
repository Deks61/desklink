(() => {
  'use strict';

  const PRESETS = {
    eco: { fps: 5, quality: 45, scale: 0.5 },
    balanced: { fps: 10, quality: 65, scale: 0.75 },
    sharp: { fps: 15, quality: 80, scale: 1.0 }
  };

  const state = {
    authenticated: false,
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
    viewScale: 1,
    viewTx: 0,
    viewTy: 0,
    powerTimerTarget: null,
    powerTimerAction: null,
    powerTimerTick: null,
    confirmCallback: null
  };

  const $ = (id) => document.getElementById(id);

  // Toast helper
  let toastTimer = null;
  function toast(msg, isError = false) {
    const el = $('toast');
    el.textContent = msg;
    el.classList.toggle('err', isError);
    el.classList.remove('hidden');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.add('hidden'), 2600);
  }

  // API helper with CSRF header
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

  // Confirm modal
  function askConfirm(title, text, onOk) {
    $('confirm-title').textContent = title;
    $('confirm-text').textContent = text;
    state.confirmCallback = onOk;
    $('confirm-modal').classList.remove('hidden');
  }

  $('confirm-cancel').addEventListener('click', () => {
    $('confirm-modal').classList.add('hidden');
    state.confirmCallback = null;
  });

  $('confirm-ok').addEventListener('click', () => {
    const cb = state.confirmCallback;
    $('confirm-modal').classList.add('hidden');
    state.confirmCallback = null;
    if (cb) cb();
  });

  // PIN screen logic
  function renderPinDots() {
    const dots = $('pin-dots').children;
    for (let i = 0; i < dots.length; i++) {
      dots[i].classList.toggle('filled', i < state.pinBuffer.length);
    }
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

  function showAppShell(machineName) {
    state.authenticated = true;
    if (machineName) $('machine-name').textContent = machineName;
    $('pin-screen').classList.add('hidden');
    $('app-shell').classList.remove('hidden');
    startControlWs();
    loadSystemInfo();
    loadFiles();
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
        state.pinBuffer = '';
        renderPinDots();
        showAppShell(data.machineName);
        return;
      }
      state.pinBuffer = '';
      renderPinDots();
      if (resp.status === 429) {
        startLockCountdown(data.retryAfterSeconds || 30);
      } else {
        $('pin-error').textContent = 'Неверный PIN-код';
      }
    } catch {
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
    try { await api('/api/auth/logout', { method: 'POST' }); } catch {}
    showPinScreen();
  });

  // Tabs
  function switchTab(tab) {
    state.activeTab = tab;
    document.querySelectorAll('.bottom-nav button').forEach((b) => {
      b.classList.toggle('active', b.dataset.tab === tab);
    });
    document.querySelectorAll('.view').forEach((v) => {
      v.classList.toggle('active', v.id === `tab-${tab}`);
    });
    if (tab === 'screen' && state.authenticated && !document.hidden) {
      startScreenWs();
    } else {
      stopScreenWs();
    }
    if (tab === 'files' && state.authenticated) loadFiles();
  }

  document.querySelectorAll('.bottom-nav button').forEach((btn) => {
    btn.addEventListener('click', () => switchTab(btn.dataset.tab));
  });

  document.addEventListener('visibilitychange', () => {
    if (document.hidden) {
      stopScreenWs();
    } else if (state.authenticated && state.activeTab === 'screen') {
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
      } catch {}
    };

    ws.onclose = () => {
      if (state.controlWs === ws) state.controlWs = null;
      setConnDot('offline');
      if (state.authenticated) {
        state.controlReconnectTimer = setTimeout(startControlWs, 2000);
      }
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

  // Trackpad with gestures + rAF batching
  const trackpad = $('trackpad');
  const sensSlider = $('touch-sens');
  const sensVal = $('touch-sens-val');
  const savedSens = localStorage.getItem('dl_touch_sens');
  if (savedSens) sensSlider.value = savedSens;
  sensVal.textContent = `${Number(sensSlider.value).toFixed(1)}×`;
  sensSlider.addEventListener('input', () => {
    sensVal.textContent = `${Number(sensSlider.value).toFixed(1)}×`;
    localStorage.setItem('dl_touch_sens', sensSlider.value);
  });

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

  let tpState = {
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
      tpState.longPressTimer = setTimeout(() => {
        if (!tpState.moved && tpState.activeCount === 1) {
          tpState.dragging = true;
          sendCtrl({ t: 'down', b: 'left' });
          if (navigator.vibrate) navigator.vibrate(25);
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

      if (Math.hypot(dx, dy) > 2) tpState.twoFingerMoved = true;
      tpState.scrollAccumY += dy * 2.8;
      tpState.scrollAccumX += dx * 2.8;

      const sdy = Math.trunc(tpState.scrollAccumY);
      const sdx = Math.trunc(tpState.scrollAccumX);
      if (Math.abs(sdy) >= 24 || Math.abs(sdx) >= 24) {
        tpState.scrollAccumY -= sdy;
        tpState.scrollAccumX -= sdx;
        sendCtrl({ t: 'scroll', dx: -sdx, dy: sdy });
      }
    }
  }, { passive: false });

  trackpad.addEventListener('touchend', (e) => {
    e.preventDefault();
    clearLongPress();

    if (tpState.dragging && e.touches.length === 0) {
      tpState.dragging = false;
      sendCtrl({ t: 'up', b: 'left' });
      tpState.activeCount = 0;
      return;
    }

    if (tpState.activeCount === 2 && e.touches.length === 0) {
      if (!tpState.twoFingerMoved) {
        sendCtrl({ t: 'click', b: 'right' });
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
          tpState.lastTapTime = 0;
        } else {
          sendCtrl({ t: 'click', b: 'left' });
          tpState.lastTapTime = now;
        }
      }
      tpState.activeCount = 0;
    }
  }, { passive: false });

  // Physical mouse buttons
  function bindMouseBtn(id, button) {
    const el = $(id);
    let pressed = false;
    el.addEventListener('pointerdown', (e) => {
      e.preventDefault();
      pressed = true;
      el.classList.add('pressed');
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

  // Text & hotkeys
  function sendTextFromInput(inputEl) {
    const text = inputEl.value;
    if (!text) return;
    if (sendCtrl({ t: 'text', s: text })) {
      inputEl.value = '';
    } else {
      toast('Нет связи с ПК', true);
    }
  }

  $('text-form').addEventListener('submit', (e) => {
    e.preventDefault();
    sendTextFromInput($('text-input'));
  });

  $('screen-kb-bar').addEventListener('submit', (e) => {
    e.preventDefault();
    sendTextFromInput($('screen-kb-input'));
  });

  document.querySelectorAll('.key-btn').forEach((btn) => {
    btn.addEventListener('click', () => {
      const keys = btn.dataset.key.split('+');
      sendCtrl({ t: 'key', k: keys });
    });
  });

  // Screen WebSocket + pinch-to-zoom + coordinate mapping
  const screenViewport = $('screen-viewport');
  const screenImg = $('screen-img');
  const screenStatus = $('screen-status');

  function applyViewportTransform() {
    screenImg.style.transform = `translate(${state.viewTx}px, ${state.viewTy}px) scale(${state.viewScale})`;
  }

  function resetViewportTransform() {
    state.viewScale = 1;
    state.viewTx = 0;
    state.viewTy = 0;
    applyViewportTransform();
  }

  function clampViewportPan() {
    const vw = screenViewport.clientWidth;
    const vh = screenViewport.clientHeight;
    const minTx = vw * (1 - state.viewScale);
    const minTy = vh * (1 - state.viewScale);
    state.viewTx = Math.min(0, Math.max(minTx, state.viewTx));
    state.viewTy = Math.min(0, Math.max(minTy, state.viewTy));
  }

  function clientToNormalized(clientX, clientY) {
    const vr = screenViewport.getBoundingClientRect();
    const vw = vr.width;
    const vh = vr.height;
    // Invert transform on image element (object-fit: contain inside vw x vh).
    const imgX = (clientX - vr.left - state.viewTx) / state.viewScale;
    const imgY = (clientY - vr.top - state.viewTy) / state.viewScale;

    const natRatio = state.screenNaturalW / Math.max(1, state.screenNaturalH);
    const boxRatio = vw / Math.max(1, vh);
    let drawW, drawH, offX, offY;
    if (natRatio > boxRatio) {
      drawW = vw;
      drawH = vw / natRatio;
      offX = 0;
      offY = (vh - drawH) / 2;
    } else {
      drawH = vh;
      drawW = vh * natRatio;
      offX = (vw - drawW) / 2;
      offY = 0;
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
          }
        } catch {}
        return;
      }

      const nextUrl = URL.createObjectURL(ev.data);
      const oldUrl = state.lastFrameUrl;
      state.lastFrameUrl = nextUrl;
      screenImg.src = nextUrl;
      if (oldUrl) URL.revokeObjectURL(oldUrl);
      screenStatus.classList.add('hidden');
    };

    ws.onclose = () => {
      if (state.screenWs === ws) state.screenWs = null;
      if (state.authenticated && state.activeTab === 'screen' && !document.hidden) {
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
    $('btn-screen-pause').textContent = state.screenPaused ? 'Старт' : 'Пауза';
    $('btn-screen-pause').classList.toggle('active', state.screenPaused);
    sendScreenCfg();
  });

  $('btn-screen-kb').addEventListener('click', () => {
    const bar = $('screen-kb-bar');
    bar.classList.toggle('hidden');
    if (!bar.classList.contains('hidden')) $('screen-kb-input').focus();
  });

  $('btn-screen-fs').addEventListener('click', () => {
    if (document.fullscreenElement) {
      document.exitFullscreen().catch(() => {});
    } else if (screenViewport.requestFullscreen) {
      screenViewport.requestFullscreen().catch(() => {});
    }
  });

  $('screen-modes').addEventListener('click', (e) => {
    const btn = e.target.closest('button');
    if (!btn) return;
    state.screenMode = btn.dataset.mode;
    $('screen-modes').querySelectorAll('button').forEach((b) => b.classList.toggle('active', b === btn));
  });

  // Screen gestures (tap + pan + pinch-to-zoom)
  let sv = {
    mode: 'none',
    startX: 0,
    startY: 0,
    lastX: 0,
    lastY: 0,
    moved: false,
    startDist: 0,
    startScale: 1,
    startMidX: 0,
    startMidY: 0,
    startTx: 0,
    startTy: 0
  };

  screenViewport.addEventListener('touchstart', (e) => {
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
      }
    }
    if (e.touches.length === 0) sv.mode = 'none';
  }, { passive: false });

  // Media & Power
  function applyAudioUi(volume, muted) {
    const vol = Math.max(0, Math.min(100, Number(volume) || 0));
    $('vol-slider').value = String(vol);
    $('vol-label').textContent = muted ? 'Muted' : `${vol}%`;
    $('btn-mute').classList.toggle('active', Boolean(muted));
  }

  let volDebounce = null;
  $('vol-slider').addEventListener('input', (e) => {
    const vol = Number(e.target.value);
    $('vol-label').textContent = `${vol}%`;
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
    try {
      const resp = await api('/api/audio/mute', { method: 'POST' });
      const data = await resp.json();
      applyAudioUi(data.volume, data.muted);
    } catch {}
  });

  document.querySelectorAll('[data-media]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      try {
        await api('/api/media', { method: 'POST', json: { action: btn.dataset.media } });
      } catch {}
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
      const label = state.powerTimerAction === 'restart' ? 'Перезагрузка' : 'Выключение';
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
      if (action === 'lock') {
        runPowerAction('lock');
      } else if (action === 'sleep') {
        askConfirm('Сон', 'Перевести ПК в спящий режим?', () => runPowerAction('sleep'));
      } else if (action === 'restart') {
        askConfirm('Перезагрузка', 'Перезагрузить компьютер прямо сейчас?', () => runPowerAction('restart'));
      } else if (action === 'shutdown') {
        askConfirm('Выключение', 'Выключить компьютер прямо сейчас?', () => runPowerAction('shutdown'));
      }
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
        dl.className = 'btn-chip';
        dl.style.textDecoration = 'none';
        dl.textContent = '↓';
        dl.href = `/api/files/download?name=${encodeURIComponent(f.name)}`;
        dl.setAttribute('download', f.name);

        const del = document.createElement('button');
        del.type = 'button';
        del.className = 'btn-chip btn-danger';
        del.textContent = '✕';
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
        li.append(meta, actions);
        list.appendChild(li);
      });
    } catch {}
  }

  $('btn-files-refresh').addEventListener('click', loadFiles);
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

      xhr.onload = () => {
        if (xhr.status >= 200 && xhr.status < 300) resolve();
        else reject(new Error(`HTTP ${xhr.status}`));
      };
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
      for (let i = 0; i < files.length; i++) {
        await uploadSingleFile(files[i], i, files.length);
      }
      toast(`Загружено файлов: ${files.length}`);
      loadFiles();
    } catch {
      toast('Ошибка загрузки файла', true);
    } finally {
      wrap.classList.add('hidden');
      e.target.value = '';
    }
  });

  // System info
  async function loadSystemInfo() {
    try {
      const resp = await api('/api/system/info');
      const data = await resp.json();
      if (data.machineName) $('machine-name').textContent = data.machineName;
      if (data.audio) applyAudioUi(data.audio.volume, data.audio.muted);
      if (data.powerTimer) applyPowerTimer(data.powerTimer);
      populateMonitors(data.monitors);
    } catch {}
  }

  // Bootstrap
  async function init() {
    if ('serviceWorker' in navigator) {
      navigator.serviceWorker.register('/sw.js').catch(() => {});
    }

    const params = new URLSearchParams(location.search);
    if (params.get('pair') === 'expired') {
      history.replaceState({}, '', '/');
      toast('QR-ссылка истекла или уже использована', true);
    }

    try {
      const resp = await fetch('/api/auth/status', { credentials: 'same-origin' });
      const data = await resp.json();
      if (data.authenticated) {
        showAppShell(data.machineName);
      } else {
        showPinScreen(data.paused ? 'Доступ на ПК поставлен на паузу' : '');
      }
    } catch {
      showPinScreen('Нет связи с ПК');
    }
  }

  init();
})();
