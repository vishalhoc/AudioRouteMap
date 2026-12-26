(() => {
  'use strict';

  const LAYER_META = [
    { layer: 0, title: '0 · Applications', sub: 'Apps & Sessions (Start / End)', tip: 'Running Windows processes with active or recent audio sessions (volume, mute, peak meter, loaded audio DLLs).' },
    { layer: 1, title: '1 · Client APIs', sub: 'WASAPI · ASIO · MME · DS · MIDI', tip: 'Audio APIs used by apps: WASAPI (modern), ASIO, MME waveOut/waveIn (winmm.dll), DirectSound (dsound.dll), and MIDI.' },
    { layer: 2, title: '2 · WASAPI Engine', sub: 'audiodg.exe Mixer · Vol · SRC', tip: 'Windows Audio Engine (audiodg.exe) endpoints: Mix Format, Hardware Device Format, Engine Period latency (ms/frames), and Master Volume. Bypassed in Exclusive/ASIO mode.' },
    { layer: 3, title: '3 · APO / DSP / Plugins', sub: 'Effects · Voicemeeter · VST', tip: 'Audio Processing Objects (SFX→MFX→EFX), live DSP Routers (Voicemeeter), and opt-in VST2/VST3 / DSP Plugin Playground nodes.' },
    { layer: 4, title: '4 · KS Topology', sub: 'DAC/ADC · Pins · HW Vol/Mute', tip: 'Kernel Streaming topology inside the driver: Streaming pins, DAC/ADC, Hardware Volume/Mute, AGC, Loudness, Sum, Mux, and PeakMeter.' },
    { layer: 5, title: '5 · Kernel Drivers', sub: 'Windows .sys · DMA · Power', tip: 'PnP kernel-mode audio drivers (.sys binaries) handling DMA ring buffers, power idle sleep, and hardware/virtual transport.' },
    { layer: 6, title: '6 · Hardware / BT / Bus', sub: 'Jacks · Bluetooth · USB · Bus', tip: 'Physical destination or bus: 3.5mm jacks, HDMI/DP, Bluetooth A2DP/HFP MAC & profile, PCI/USB parent bus, or Virtual Bus.' }
  ];

  const state = {
    snapshot: null,
    activeTab: 'map',
    flowFilter: 'all',
    showOffline: false,
    showLegacyMap: true,
    showAsio: true,
    showKs: true,
    showLoadedApiLinks: true,
    showRouterBridges: false,
    hideSelf: true,
    hideSystemSounds: true,
    groupByApp: true,
    groupDevices: true,
    groupApps: false,
    search: '',
    paused: false,
    selectedNodeId: null,
    selectedEdgeId: null,
    selectedMultiIds: new Set(),
    selectedInspect: null,
    dirtyInspector: false,
    dirtyKey: '',
    hoverNodeId: null,
    zoom: 0.92,
    panX: 24,
    panY: 16,
    hasFittedOnce: false,
    nodePositions: new Map(),
    openDetails: new Set(),
    openDefMenuEpId: null,
    isDraggingSlider: false,
    pinnedNodeIds: new Set(),
    hiddenNodeIds: new Set(),
    expandedAsioIds: new Set(),
    nodeOrder: {},
    nodeLabelsCache: {},
    wireDragFilter: null,
    inspScrollTop: 0,
    lastInspKey: '',
    selectedRowKey: '',
    epSort: { col: 'name', dir: 1 },
    lastTabSig: {},
    appFilter: 'all', // all | live | muted | out | in
    apiFilter: 'all', // all | wasapi | asio | mme | ds | midi
    epFilter: 'all', // all | live | open | out | in | default | issues | muted
    stage3Filter: 'all', // all | apo | router | plugin | live | bypass | issues
    stage4Filter: 'all', // all | live | hwvol | muted | jack | virt | off
    stage5Filter: 'all', // all | act | virt | bt | sleep | err
    stage6Filter: 'all', // all | act | virt | bt | jack | off
    autoAlign: true,
    legacyHideUnmapped: false,
    peakHolds: new Map(),
    soloSessionBackup: null,
    duckOptOutPids: new Set()
  };

  // DOM refs
  const brandWrap = document.getElementById('brandWrap');
  const sysMeta = document.getElementById('sysMeta');
  const servicePills = document.getElementById('servicePills');
  const flowMenuLabel = document.getElementById('flowMenuLabel');
  const layersBadge = document.getElementById('layersBadge');
  const displayBadge = document.getElementById('displayBadge');
  const servicesCountBadge = document.getElementById('servicesCountBadge');
  const servicesStatusDot = document.getElementById('servicesStatusDot');
  const toolsActiveDot = document.getElementById('toolsActiveDot');
  const pluginsMenuLabel = document.getElementById('pluginsMenuLabel');
  const pluginsStateHint = document.getElementById('pluginsStateHint');
  const nodeContextMenu = document.getElementById('nodeContextMenu');
  const wireHintBar = document.getElementById('wireHintBar');
  const laneDropLine = document.getElementById('laneDropLine');
  const pinnedNodesTitle = document.getElementById('pinnedNodesTitle');
  const pinnedNodesList = document.getElementById('pinnedNodesList');
  const unpinAllBtn = document.getElementById('unpinAllBtn');
  const hiddenNodesTitle = document.getElementById('hiddenNodesTitle');
  const hiddenNodesList = document.getElementById('hiddenNodesList');
  const unhideAllBtn = document.getElementById('unhideAllBtn');
  const resetLaneOrderBtn = document.getElementById('resetLaneOrderBtn');
  const searchInput = document.getElementById('searchInput');
  const clearSearchBtn = document.getElementById('clearSearchBtn');
  const pauseBtn = document.getElementById('pauseBtn');
  const intervalSelect = document.getElementById('intervalSelect');
  const liveDot = document.getElementById('liveDot');
  const pauseLabel = document.getElementById('pauseLabel');
  const refreshBtn = document.getElementById('refreshBtn');
  const exportBtn = document.getElementById('exportBtn');
  const showOfflineToggle = document.getElementById('showOfflineToggle');
  const showLegacyMapToggle = document.getElementById('showLegacyMapToggle');
  const showAsioToggle = document.getElementById('showAsioToggle');
  const showKsToggle = document.getElementById('showKsToggle');
  const showLoadedApiLinksToggle = document.getElementById('showLoadedApiLinksToggle');
  const showRouterBridgesToggle = document.getElementById('showRouterBridgesToggle');
  const hideSelfToggle = document.getElementById('hideSelfToggle');
  const hideSysSoundsToggle = document.getElementById('hideSysSoundsToggle');
  const groupDevicesToggle = document.getElementById('groupDevicesToggle');
  const autoAlignToggle = document.getElementById('autoAlignToggle');
  const appGroupSeg = document.getElementById('appGroupSeg');
  function getAppGroupMode() {
    if (state.groupApps) return 'device';
    if (state.groupByApp) return 'app';
    return 'none';
  }
  function syncAppGroupSeg() {
    if (!appGroupSeg) return;
    const mode = getAppGroupMode();
    appGroupSeg.querySelectorAll('[data-app-group]').forEach(btn => {
      btn.classList.toggle('active', btn.dataset.appGroup === mode);
    });
  }
  const mapViewport = document.getElementById('mapViewport');
  const mapWorld = document.getElementById('mapWorld');
  const laneHeaders = document.getElementById('laneHeaders');
  const wiresSvg = document.getElementById('wiresSvg');
  const wireHitSvg = document.getElementById('wireHitSvg');
  const wireLabelsSvg = document.getElementById('wireLabelsSvg');
  const nodesLayer = document.getElementById('nodesLayer');
  const clearTraceBtn = document.getElementById('clearTraceBtn');
  const mapStats = document.getElementById('mapStats');
  const emptyMapOverlay = document.getElementById('emptyMapOverlay');
  const resetFiltersBtn = document.getElementById('resetFiltersBtn');
  const zoomReadout = document.getElementById('zoomResetBtn');
  const inspector = document.getElementById('inspector');
  const inspKicker = document.getElementById('inspKicker');
  const inspTitle = document.getElementById('inspTitle');
  const inspBody = document.getElementById('inspBody');
  const dirtyBanner = document.getElementById('dirtyBanner');
  const discardDirtyBtn = document.getElementById('discardDirtyBtn');
  const trayMixerBtn = document.getElementById('trayMixerBtn');
  const pluginsBtn = document.getElementById('pluginsBtn');
  const osTuningBtn = document.getElementById('osTuningBtn');
  const healthIssuesBtn = document.getElementById('healthIssuesBtn');
  const multiSelectBar = document.getElementById('multiSelectBar');
  const multiSelectCount = document.getElementById('multiSelectCount');
  const bulkConfigBtn = document.getElementById('bulkConfigBtn');
  const selectActiveEpsBtn = document.getElementById('selectActiveEpsBtn');
  const clearMultiBtn = document.getElementById('clearMultiBtn');
  const adminBtn = document.getElementById('adminBtn');
  const toastBanner = document.getElementById('toastBanner');
  const hoverTip = document.getElementById('hoverTip');
  let toastTimer = null;

  function showToast(msg, isErr = false) {
    toastBanner.textContent = msg;
    toastBanner.className = `toast show ${isErr ? 'err' : ''}`;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { toastBanner.classList.remove('show'); }, 3800);
  }

  // rAF-throttled custom hover tooltip (measures once on mouseover, moves via translate3d — zero layout thrash!)
  let tipW = 0, tipH = 0, tipRaf = null, tipX = 0, tipY = 0;
  document.addEventListener('mouseover', (e) => {
    const el = e.target.closest('[data-tip]');
    if (!el || !el.dataset.tip) {
      hoverTip.classList.remove('show');
      return;
    }
    hoverTip.textContent = el.dataset.tip;
    hoverTip.classList.add('show');
    tipW = hoverTip.offsetWidth || 180;
    tipH = hoverTip.offsetHeight || 28;
    const x = Math.max(8, Math.min(window.innerWidth - tipW - 12, e.clientX + 14));
    const y = Math.max(8, Math.min(window.innerHeight - tipH - 12, e.clientY + 14));
    hoverTip.style.left = '0px';
    hoverTip.style.top = '0px';
    hoverTip.style.transform = `translate3d(${x}px, ${y}px, 0)`;
  });
  document.addEventListener('mousemove', (e) => {
    if (!hoverTip.classList.contains('show')) return;
    tipX = e.clientX;
    tipY = e.clientY;
    if (tipRaf !== null) return;
    tipRaf = requestAnimationFrame(() => {
      tipRaf = null;
      const x = Math.max(8, Math.min(window.innerWidth - tipW - 12, tipX + 14));
      const y = Math.max(8, Math.min(window.innerHeight - tipH - 12, tipY + 14));
      hoverTip.style.transform = `translate3d(${x}px, ${y}px, 0)`;
    });
  });
  document.addEventListener('mouseout', (e) => {
    if (!e.relatedTarget || !e.relatedTarget.closest?.('[data-tip]')) {
      hoverTip.classList.remove('show');
    }
  });

  // Track expanded <details> and scroll position inside Inspector so auto-refresh never collapses them
  inspBody.addEventListener('toggle', (e) => {
    const det = e.target;
    if (det && det.tagName === 'DETAILS' && det.dataset.detailId) {
      if (det.open) state.openDetails.add(det.dataset.detailId);
      else state.openDetails.delete(det.dataset.detailId);
    }
  }, true);
  inspBody.addEventListener('scroll', () => {
    state.inspScrollTop = inspBody.scrollTop;
  });
  inspBody.addEventListener('dblclick', (e) => {
    const valEl = e.target.closest('.kv-v.copyable');
    if (!valEl) return;
    const text = (valEl.textContent || '').trim();
    if (!text) return;
    navigator.clipboard?.writeText(text).then(() => showToast(`Copied: ${text.length > 48 ? text.slice(0, 45) + '…' : text}`)).catch(() => {});
  });
  inspBody.addEventListener('mousedown', (e) => {
    if (e.target.type === 'range') state.isDraggingSlider = true;
  });
  function markInspectorDirty() {
    if (!state.dirtyInspector) {
      state.dirtyInspector = true;
      state.dirtyKey = state.lastInspKey;
      if (dirtyBanner) dirtyBanner.style.display = 'flex';
    }
  }
  function clearDirtyInspector() {
    state.dirtyInspector = false;
    state.dirtyKey = '';
    if (dirtyBanner) dirtyBanner.style.display = 'none';
  }
  inspBody.addEventListener('input', (e) => {
    const t = e.target;
    if (!t || t.type === 'range' || t.type === 'checkbox') return;
    if (t.tagName === 'INPUT' && ['number', 'text'].includes(t.type)) markInspectorDirty();
  });
  inspBody.addEventListener('change', (e) => {
    const t = e.target;
    if (!t || t.type === 'range') return;
    if (t.tagName === 'SELECT' || (t.tagName === 'INPUT' && ['number', 'text', 'checkbox'].includes(t.type))) {
      markInspectorDirty();
    }
  });
  discardDirtyBtn?.addEventListener('click', () => {
    clearDirtyInspector();
    refreshInspectorFromState();
  });
  function updateMultiSelectBar() {
    if (!multiSelectBar) return;
    const cnt = state.selectedMultiIds.size;
    if (cnt > 0 && state.activeTab === 'map') {
      multiSelectCount.textContent = `${cnt} node${cnt === 1 ? '' : 's'} selected (Ctrl+Click to toggle)`;
      multiSelectBar.style.display = 'flex';
    } else {
      multiSelectBar.style.display = 'none';
    }
  }
  bulkConfigBtn?.addEventListener('click', () => inspectBulkConfig());
  selectActiveEpsBtn?.addEventListener('click', () => {
    if (!state.snapshot) return;
    state.selectedMultiIds.clear();
    for (const ep of state.snapshot.endpoints) {
      if (ep.state === 'Active') state.selectedMultiIds.add(`ep:${ep.id}`);
    }
    updateMultiSelectBar();
    renderRoutingMap();
    inspectBulkConfig();
  });
  clearMultiBtn?.addEventListener('click', () => {
    state.selectedMultiIds.clear();
    updateMultiSelectBar();
    renderRoutingMap();
  });
  trayMixerBtn?.addEventListener('click', () => { closeAllMenus(); postCmd('openTrayMixer'); });
  pluginsBtn?.addEventListener('click', () => { closeAllMenus(); inspectPluginsPlayground(); });
  osTuningBtn?.addEventListener('click', () => { closeAllMenus(); inspectOsTuning(); });
  document.getElementById('settingsBtn')?.addEventListener('click', () => { closeAllMenus(); inspectSettings(); });
  document.getElementById('aboutBtn')?.addEventListener('click', () => { closeAllMenus(); inspectAbout(); });
  healthIssuesBtn?.addEventListener('click', () => { closeAllMenus(); inspectHealthReport(); });
  document.getElementById('openDriversTabBtn')?.addEventListener('click', () => {
    closeAllMenus();
    state.activeTab = 'drivers';
    document.querySelectorAll('.tab').forEach(b => b.classList.toggle('active', b.dataset.tab === 'drivers'));
    document.querySelectorAll('.view').forEach(v => v.classList.toggle('active', v.id === 'view-drivers'));
    renderActiveView();
  });

  // Floating Header Dropdown Menus (single-row compact toolbar)
  const menuWraps = Array.from(document.querySelectorAll('.menu-wrap'));
  function closeAllMenus(except = null) {
    menuWraps.forEach(w => {
      if (w !== except) {
        w.classList.remove('open');
        w.querySelector('.btn-dd')?.setAttribute('aria-expanded', 'false');
      }
    });
  }
  menuWraps.forEach(w => {
    const trigger = w.querySelector('.btn-dd');
    trigger?.addEventListener('click', (e) => {
      e.stopPropagation();
      const willOpen = !w.classList.contains('open');
      closeAllMenus(willOpen ? w : null);
      w.classList.toggle('open', willOpen);
      trigger.setAttribute('aria-expanded', String(willOpen));
      if (willOpen) clampOpenMenuPopover(w);
    });
  });
  window.addEventListener('resize', () => {
    const openWrap = document.querySelector('.menu-wrap.open');
    if (openWrap) clampOpenMenuPopover(openWrap);
    hideCtxMenu();
  });
  document.addEventListener('click', (e) => {
    if (!e.target.closest('.menu-wrap')) closeAllMenus();
  });
  window.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') closeAllMenus();
  });
  exportBtn?.addEventListener('click', () => closeAllMenus());
  adminBtn?.addEventListener('click', () => closeAllMenus());

  function syncToolbarMenuMeta() {
    if (flowMenuLabel) {
      const map = { all: 'All Flows', Render: 'Output', Capture: 'Input', activeSignal: 'Active Only' };
      flowMenuLabel.textContent = map[state.flowFilter] || 'All Flows';
    }
    if (layersBadge) {
      const cnt = [state.showOffline, state.showLegacyMap, state.showAsio, state.showKs, state.showLoadedApiLinks && state.showLegacyMap, state.showRouterBridges].filter(Boolean).length;
      layersBadge.textContent = String(cnt);
    }
    if (displayBadge) {
      const cnt = [state.hideSelf, state.hideSystemSounds, state.groupByApp, state.groupDevices, state.groupApps].filter(Boolean).length;
      const extra = state.hiddenNodeIds.size + state.pinnedNodeIds.size;
      displayBadge.textContent = extra > 0 ? `${cnt}·${extra}` : String(cnt);
    }
    renderPinnedHiddenMenus();
  }

  function lookupNodeLabel(id) {
    if (!id) return '';
    const live = state._mapNodesById?.get(id) || state.snapshot?.graph?.nodes?.find(n => n.id === id);
    if (live?.title) {
      state.nodeLabelsCache[id] = live.title;
      return live.title;
    }
    if (state.nodeLabelsCache[id]) return state.nodeLabelsCache[id];
    if (id.startsWith('devgrp:')) return id.replace(/^devgrp:\d+:/, '');
    if (id.startsWith('appgrp:')) return 'App Group';
    if (id.startsWith('ep:')) return id.slice(-12);
    if (id.startsWith('plugin:')) return id.slice(7);
    return id.length > 26 ? id.slice(0, 24) + '…' : id;
  }

  function renderPinnedHiddenMenus() {
    if (pinnedNodesTitle && pinnedNodesList) {
      const pins = [...state.pinnedNodeIds];
      pinnedNodesTitle.textContent = `Pinned Nodes (${pins.length})`;
      if (unpinAllBtn) unpinAllBtn.style.display = pins.length > 0 ? 'inline-block' : 'none';
      pinnedNodesList.innerHTML = pins.length === 0
        ? `<div class="dd-empty">Right-click any node → Pin</div>`
        : pins.map(id => `<div class="dd-node-row"><span class="dd-node-name" title="${esc(id)}">📌 ${esc(lookupNodeLabel(id))}</span><button type="button" class="dd-node-btn pin" data-unpin-id="${esc(id)}">Unpin</button></div>`).join('');
    }
    if (hiddenNodesTitle && hiddenNodesList) {
      const hids = [...state.hiddenNodeIds];
      hiddenNodesTitle.textContent = `Hidden Nodes (${hids.length})`;
      if (unhideAllBtn) unhideAllBtn.style.display = hids.length > 0 ? 'inline-block' : 'none';
      hiddenNodesList.innerHTML = hids.length === 0
        ? `<div class="dd-empty">None hidden</div>`
        : hids.map(id => `<div class="dd-node-row"><span class="dd-node-name" title="${esc(id)}">${esc(lookupNodeLabel(id))}</span><button type="button" class="dd-node-btn" data-unhide-id="${esc(id)}">Unhide</button></div>`).join('');
    }
    if (resetLaneOrderBtn) {
      resetLaneOrderBtn.style.display = Object.keys(state.nodeOrder || {}).length > 0 ? 'flex' : 'none';
    }
  }

  pinnedNodesList?.addEventListener('click', (e) => {
    const b = e.target.closest('[data-unpin-id]');
    if (!b) return;
    state.pinnedNodeIds.delete(b.dataset.unpinId);
    syncToolbarMenuMeta();
    persistSettings();
    renderRoutingMap();
  });
  unpinAllBtn?.addEventListener('click', () => {
    state.pinnedNodeIds.clear();
    syncToolbarMenuMeta();
    persistSettings();
    renderRoutingMap();
    showToast('Cleared all pinned nodes.');
  });
  hiddenNodesList?.addEventListener('click', (e) => {
    const b = e.target.closest('[data-unhide-id]');
    if (!b) return;
    const id = b.dataset.unhideId;
    state.hiddenNodeIds.delete(id);
    syncToolbarMenuMeta();
    persistSettings();
    renderRoutingMap();
    showToast(`Unhid "${lookupNodeLabel(id)}"`);
  });
  unhideAllBtn?.addEventListener('click', () => {
    const n = state.hiddenNodeIds.size;
    state.hiddenNodeIds.clear();
    syncToolbarMenuMeta();
    persistSettings();
    renderRoutingMap();
    showToast(`Unhid ${n} node(s).`);
  });
  resetLaneOrderBtn?.addEventListener('click', () => {
    state.nodeOrder = {};
    syncToolbarMenuMeta();
    persistSettings();
    renderRoutingMap();
    showToast('Reset custom node ordering to automatic.');
  });
  window.addEventListener('mouseup', () => {
    state.isDraggingSlider = false;
  });
  window.addEventListener('blur', () => {
    state.isDraggingSlider = false;
  });

  adminBtn.addEventListener('click', () => postCmd('restartAsAdmin'));

  function postCmd(command, payload = {}) {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage({ command, ...payload });
    }
  }

  function esc(v) {
    if (v === null || v === undefined) return '';
    return String(v)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  // Tabs
  document.getElementById('mainTabs').addEventListener('click', (e) => {
    const btn = e.target.closest('.tab');
    if (!btn) return;
    state.activeTab = btn.dataset.tab;
    document.querySelectorAll('.tab').forEach(b => b.classList.toggle('active', b === btn));
    document.querySelectorAll('.view').forEach(v => v.classList.toggle('active', v.id === `view-${state.activeTab}`));
    persistSettings();
    renderActiveView();
  });

  function clampOpenMenuPopover(wrap) {
    const pop = wrap?.querySelector('.dd-popover');
    if (!pop) return;
    pop.style.left = '';
    pop.style.right = '';
    requestAnimationFrame(() => {
      if (!wrap.classList.contains('open')) return;
      const r = pop.getBoundingClientRect();
      const vw = window.innerWidth;
      if (r.right > vw - 8) {
        pop.style.left = 'auto';
        pop.style.right = '0px';
      }
      const r2 = pop.getBoundingClientRect();
      if (r2.left < 8) {
        pop.style.right = 'auto';
        pop.style.left = `${Math.max(0, 8 - wrap.getBoundingClientRect().left)}px`;
      }
    });
  }

  let _persistTimer = null;
  let _persistPending = false;
  function buildSettingsPayload() {
    return {
      hideSelf: state.hideSelf,
      hideSystemSounds: state.hideSystemSounds,
      groupByApp: state.groupByApp,
      groupDevices: state.groupDevices,
      groupApps: state.groupApps,
      autoAlign: state.autoAlign !== false,
      showOffline: state.showOffline,
      showLegacyMap: state.showLegacyMap,
      showAsio: state.showAsio,
      showKs: state.showKs,
      showLoadedApiLinks: state.showLoadedApiLinks,
      showRouterBridges: state.showRouterBridges,
      autoCheckUpdates: state.autoCheckUpdates !== false,
      theme: state.theme || 'dark',
      activeTab: state.activeTab || 'map',
      inspectorWidth: Math.round(state.inspectorWidth || 410),
      mapZoom: Number.isFinite(state.zoom) ? Number(state.zoom.toFixed(4)) : 0.92,
      mapPanX: Number.isFinite(state.panX) ? Math.round(state.panX) : 24,
      mapPanY: Number.isFinite(state.panY) ? Math.round(state.panY) : 16,
      closeToTray: state.closeToTray !== false,
      autoStartTrayOnly: state.autoStartTrayOnly !== false,
      confirmBeforeDelete: state.confirmBeforeDelete !== false,
      compactNodeCards: !!state.compactNodeCards,
      autoFitOnFirstLoad: state.autoFitOnFirstLoad !== false,
      showEdgeAnimations: state.showEdgeAnimations !== false,
      smoothZoom: state.smoothZoom !== false,
      showTooltips: state.showTooltips !== false,
      diagnosticLogging: !!state.diagnosticLogging,
      flowFilter: state.flowFilter,
      pollIntervalMs: Number(intervalSelect?.value || 1500),
      pinnedNodeIds: [...state.pinnedNodeIds],
      hiddenNodeIds: [...state.hiddenNodeIds],
      expandedAsioIds: [...state.expandedAsioIds],
      appFilter: state.appFilter || 'all',
      apiFilter: state.apiFilter || 'all',
      epFilter: state.epFilter || 'all',
      stage3Filter: state.stage3Filter || 'all',
      stage4Filter: state.stage4Filter || 'all',
      stage5Filter: state.stage5Filter || 'all',
      stage6Filter: state.stage6Filter || 'all',
      legacyHideUnmapped: !!state.legacyHideUnmapped,
      nodeOrder: state.nodeOrder || {}
    };
  }
  function flushPersistSettings() {
    if (_persistTimer !== null) {
      clearTimeout(_persistTimer);
      _persistTimer = null;
    }
    if (!_persistPending) return;
    _persistPending = false;
    postCmd('saveSettings', { data: buildSettingsPayload() });
  }
  function persistSettings(immediate = false) {
    _persistPending = true;
    if (immediate) {
      flushPersistSettings();
      return;
    }
    if (_persistTimer !== null) clearTimeout(_persistTimer);
    _persistTimer = setTimeout(flushPersistSettings, 160);
  }
  window.addEventListener('beforeunload', flushPersistSettings);
  window.addEventListener('pagehide', flushPersistSettings);
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'hidden') flushPersistSettings();
  });

  function applyThemeMode(mode) {
    const m = (mode || 'dark').toLowerCase();
    state.theme = m === 'light' || m === 'system' ? m : 'dark';
    const effLight = state.theme === 'light' || (state.theme === 'system' && window.matchMedia?.('(prefers-color-scheme: light)').matches);
    document.documentElement.setAttribute('data-theme', effLight ? 'light' : 'dark');
  }
  window.matchMedia?.('(prefers-color-scheme: light)').addEventListener?.('change', () => {
    if (state.theme === 'system') applyThemeMode('system');
  });

  function applyBehaviorClasses() {
    document.body.classList.toggle('compact-cards', !!state.compactNodeCards);
    document.body.classList.toggle('no-edge-anim', state.showEdgeAnimations === false);
    document.body.classList.toggle('no-tooltips', state.showTooltips === false);
  }

  function applyLoadedSettings(cfg) {
    if (!cfg) return;
    if (typeof cfg.hideSelf === 'boolean') state.hideSelf = cfg.hideSelf;
    if (typeof cfg.hideSystemSounds === 'boolean') state.hideSystemSounds = cfg.hideSystemSounds;
    if (typeof cfg.groupByApp === 'boolean') state.groupByApp = cfg.groupByApp;
    if (typeof cfg.groupDevices === 'boolean') state.groupDevices = cfg.groupDevices;
    if (typeof cfg.groupApps === 'boolean') state.groupApps = cfg.groupApps;
    if (typeof cfg.autoAlign === 'boolean') state.autoAlign = cfg.autoAlign;
    if (typeof cfg.showOffline === 'boolean') state.showOffline = cfg.showOffline;
    if (typeof cfg.showLegacyMap === 'boolean') state.showLegacyMap = cfg.showLegacyMap;
    if (typeof cfg.showAsio === 'boolean') state.showAsio = cfg.showAsio;
    if (typeof cfg.showKs === 'boolean') state.showKs = cfg.showKs;
    if (typeof cfg.showLoadedApiLinks === 'boolean') state.showLoadedApiLinks = cfg.showLoadedApiLinks;
    if (typeof cfg.showRouterBridges === 'boolean') state.showRouterBridges = cfg.showRouterBridges;
    if (typeof cfg.autoCheckUpdates === 'boolean') state.autoCheckUpdates = cfg.autoCheckUpdates;
    if (typeof cfg.theme === 'string') state.theme = cfg.theme;
    if (typeof cfg.closeToTray === 'boolean') state.closeToTray = cfg.closeToTray;
    if (typeof cfg.autoStartTrayOnly === 'boolean') state.autoStartTrayOnly = cfg.autoStartTrayOnly;
    if (typeof cfg.confirmBeforeDelete === 'boolean') state.confirmBeforeDelete = cfg.confirmBeforeDelete;
    if (typeof cfg.compactNodeCards === 'boolean') state.compactNodeCards = cfg.compactNodeCards;
    if (typeof cfg.autoFitOnFirstLoad === 'boolean') state.autoFitOnFirstLoad = cfg.autoFitOnFirstLoad;
    if (typeof cfg.showEdgeAnimations === 'boolean') state.showEdgeAnimations = cfg.showEdgeAnimations;
    if (typeof cfg.smoothZoom === 'boolean') state.smoothZoom = cfg.smoothZoom;
    if (typeof cfg.showTooltips === 'boolean') state.showTooltips = cfg.showTooltips;
    if (typeof cfg.diagnosticLogging === 'boolean') state.diagnosticLogging = cfg.diagnosticLogging;
    if (typeof cfg.activeTab === 'string' && ['map', 'endpoints', 'apos', 'legacy', 'drivers'].includes(cfg.activeTab)) {
      state.activeTab = cfg.activeTab;
      document.querySelectorAll('.tab').forEach(b => {
        const isAct = b.dataset.tab === state.activeTab;
        b.classList.toggle('active', isAct);
        b.setAttribute('aria-selected', String(isAct));
      });
      document.querySelectorAll('.view').forEach(v => v.classList.toggle('active', v.id === `view-${state.activeTab}`));
    }
    if (typeof cfg.inspectorWidth === 'number' && cfg.inspectorWidth >= 320 && cfg.inspectorWidth <= 640) {
      state.inspectorWidth = Math.round(cfg.inspectorWidth);
      inspector.style.width = `${state.inspectorWidth}px`;
      document.documentElement.style.setProperty('--insp-w', `${state.inspectorWidth}px`);
    }
    if (typeof cfg.mapZoom === 'number' && Number.isFinite(cfg.mapZoom) && cfg.mapZoom >= 0.2 && cfg.mapZoom <= 2.5) {
      state.savedCamera = {
        zoom: cfg.mapZoom,
        panX: typeof cfg.mapPanX === 'number' && Number.isFinite(cfg.mapPanX) ? cfg.mapPanX : 24,
        panY: typeof cfg.mapPanY === 'number' && Number.isFinite(cfg.mapPanY) ? cfg.mapPanY : 16
      };
    } else {
      state.savedCamera = null;
    }
    if (typeof cfg.appFilter === 'string') state.appFilter = cfg.appFilter;
    if (typeof cfg.apiFilter === 'string') state.apiFilter = cfg.apiFilter;
    if (typeof cfg.epFilter === 'string') state.epFilter = cfg.epFilter;
    if (typeof cfg.stage3Filter === 'string') state.stage3Filter = cfg.stage3Filter;
    if (typeof cfg.stage4Filter === 'string') state.stage4Filter = cfg.stage4Filter;
    if (typeof cfg.stage5Filter === 'string') state.stage5Filter = cfg.stage5Filter;
    if (typeof cfg.stage6Filter === 'string') state.stage6Filter = cfg.stage6Filter;
    if (typeof cfg.legacyHideUnmapped === 'boolean') state.legacyHideUnmapped = cfg.legacyHideUnmapped;
    if (Array.isArray(cfg.expandedAsioIds)) state.expandedAsioIds = new Set(cfg.expandedAsioIds.filter(Boolean));
    applyThemeMode(state.theme);
    applyBehaviorClasses();
    if (autoAlignToggle) autoAlignToggle.checked = state.autoAlign !== false;
    if (typeof cfg.flowFilter === 'string' && cfg.flowFilter) state.flowFilter = cfg.flowFilter;
    if (Array.isArray(cfg.pinnedNodeIds)) state.pinnedNodeIds = new Set(cfg.pinnedNodeIds.filter(Boolean));
    if (Array.isArray(cfg.hiddenNodeIds)) state.hiddenNodeIds = new Set(cfg.hiddenNodeIds.filter(Boolean));
    if (cfg.nodeOrder && typeof cfg.nodeOrder === 'object') state.nodeOrder = { ...cfg.nodeOrder };

    if (showOfflineToggle) showOfflineToggle.checked = state.showOffline;
    if (showLegacyMapToggle) showLegacyMapToggle.checked = state.showLegacyMap;
    if (showAsioToggle) showAsioToggle.checked = state.showAsio;
    if (showKsToggle) showKsToggle.checked = state.showKs;
    if (showLoadedApiLinksToggle) showLoadedApiLinksToggle.checked = state.showLoadedApiLinks;
    if (showRouterBridgesToggle) showRouterBridgesToggle.checked = state.showRouterBridges;
    if (hideSelfToggle) hideSelfToggle.checked = state.hideSelf;
    if (hideSysSoundsToggle) hideSysSoundsToggle.checked = state.hideSystemSounds;
    if (groupDevicesToggle) groupDevicesToggle.checked = state.groupDevices;
    syncAppGroupSeg();
    if (cfg.pollIntervalMs && intervalSelect) {
      intervalSelect.value = String(cfg.pollIntervalMs);
      postCmd('setAutoRefresh', { enabled: !state.paused, intervalMs: Number(cfg.pollIntervalMs) });
    }
    syncLoadedApiChipState();
    document.querySelectorAll('#flowFilters .pill').forEach(p => p.classList.toggle('active', p.dataset.flow === state.flowFilter));
    syncToolbarMenuMeta();
  }

  // Flow filters
  document.getElementById('flowFilters').addEventListener('click', (e) => {
    const pill = e.target.closest('.pill');
    if (!pill) return;
    state.flowFilter = pill.dataset.flow;
    document.querySelectorAll('#flowFilters .pill').forEach(p => p.classList.toggle('active', p === pill));
    syncToolbarMenuMeta();
    closeAllMenus();
    persistSettings();
    renderActiveView();
  });

  showOfflineToggle.addEventListener('change', () => {
    state.showOffline = showOfflineToggle.checked;
    syncToolbarMenuMeta();
    persistSettings();
    renderActiveView();
  });
  function syncLoadedApiChipState() {
    const chip = showLoadedApiLinksToggle?.closest('.toggle-chip');
    if (chip) {
      chip.classList.toggle('disabled-chip', !state.showLegacyMap);
      showLoadedApiLinksToggle.disabled = !state.showLegacyMap;
    }
  }

  showLegacyMapToggle?.addEventListener('change', () => {
    state.showLegacyMap = showLegacyMapToggle.checked;
    syncLoadedApiChipState();
    syncToolbarMenuMeta();
    persistSettings();
    renderActiveView();
  });
  // Keep Layers / Display dropdown badges in sync for all checkbox toggles
  document.querySelectorAll('#layersMenuPop input[type="checkbox"], #displayMenuPop input[type="checkbox"]').forEach(cb => {
    cb.addEventListener('change', () => setTimeout(syncToolbarMenuMeta, 0));
  });
  syncToolbarMenuMeta();
  showAsioToggle?.addEventListener('change', () => {
    state.showAsio = showAsioToggle.checked;
    persistSettings();
    renderActiveView();
  });
  showKsToggle?.addEventListener('change', () => {
    state.showKs = showKsToggle.checked;
    persistSettings();
    renderActiveView();
  });
  showLoadedApiLinksToggle?.addEventListener('change', () => {
    state.showLoadedApiLinks = showLoadedApiLinksToggle.checked;
    if (state.showLoadedApiLinks && !state.showLegacyMap) {
      state.showLegacyMap = true;
      if (showLegacyMapToggle) showLegacyMapToggle.checked = true;
      syncLoadedApiChipState();
    }
    persistSettings();
    renderActiveView();
  });
  resetFiltersBtn?.addEventListener('click', () => {
    state.flowFilter = 'all';
    state.search = '';
    searchInput.value = '';
    state.showOffline = false;
    state.showLegacyMap = true;
    state.showAsio = true;
    state.showKs = true;
    state.showLoadedApiLinks = true;
    state.showRouterBridges = false;
    state.hideSelf = true;
    state.hideSystemSounds = true;
    state.groupByApp = true;
    state.groupDevices = true;
    state.groupApps = false;
    showOfflineToggle.checked = false;
    if (showLegacyMapToggle) showLegacyMapToggle.checked = true;
    if (showAsioToggle) showAsioToggle.checked = true;
    if (showKsToggle) showKsToggle.checked = true;
    if (showLoadedApiLinksToggle) showLoadedApiLinksToggle.checked = true;
    if (showRouterBridgesToggle) showRouterBridgesToggle.checked = false;
    if (hideSelfToggle) hideSelfToggle.checked = true;
    if (hideSysSoundsToggle) hideSysSoundsToggle.checked = true;
    if (groupDevicesToggle) groupDevicesToggle.checked = true;
    syncAppGroupSeg();
    syncLoadedApiChipState();
    document.querySelectorAll('#flowFilters .pill').forEach(p => p.classList.toggle('active', p.dataset.flow === 'all'));
    syncToolbarMenuMeta();
    persistSettings();
    renderActiveView();
  });
  intervalSelect?.addEventListener('change', () => {
    postCmd('setAutoRefresh', { enabled: !state.paused, intervalMs: Number(intervalSelect.value) });
    persistSettings();
    showToast(`Refresh interval set to ${Number(intervalSelect.value) / 1000}s`);
  });
  showRouterBridgesToggle?.addEventListener('change', () => {
    state.showRouterBridges = showRouterBridgesToggle.checked;
    persistSettings();
    renderActiveView();
  });
  hideSelfToggle?.addEventListener('change', () => {
    state.hideSelf = hideSelfToggle.checked;
    persistSettings();
    renderActiveView();
  });
  hideSysSoundsToggle?.addEventListener('change', () => {
    state.hideSystemSounds = hideSysSoundsToggle.checked;
    persistSettings();
    renderActiveView();
  });
  appGroupSeg?.addEventListener('click', (ev) => {
    const btn = ev.target.closest('[data-app-group]');
    if (!btn) return;
    const mode = btn.dataset.appGroup;
    state.groupByApp = mode === 'app';
    state.groupApps = mode === 'device';
    syncAppGroupSeg();
    syncToolbarMenuMeta();
    persistSettings();
    renderActiveView();
  });
  groupDevicesToggle?.addEventListener('change', () => {
    state.groupDevices = groupDevicesToggle.checked;
    persistSettings();
    renderActiveView();
  });
  autoAlignToggle?.addEventListener('change', () => {
    state.autoAlign = autoAlignToggle.checked;
    syncToolbarMenuMeta();
    persistSettings();
    renderActiveView();
  });

  searchInput.addEventListener('input', () => {
    state.search = searchInput.value.trim().toLowerCase();
    renderActiveView();
  });
  clearSearchBtn.addEventListener('click', () => {
    searchInput.value = '';
    state.search = '';
    renderActiveView();
  });

  pauseBtn.addEventListener('click', () => {
    state.paused = !state.paused;
    liveDot.classList.toggle('paused', state.paused);
    pauseLabel.textContent = state.paused ? 'Paused' : 'Live';
    postCmd('setAutoRefresh', { enabled: !state.paused });
  });

  refreshBtn.addEventListener('click', () => postCmd('refresh'));
  exportBtn.addEventListener('click', () => postCmd('exportJson'));

  document.getElementById('closeInspectorBtn').addEventListener('click', () => {
    state.selectedNodeId = null;
    state.selectedGroupItemId = null;
    state.selectedEdgeId = null;
    state.selectedInspect = null;
    state.selectedRowKey = '';
    clearDirtyInspector();
    inspector.classList.add('collapsed');
    signalPathBar?.classList.remove('insp-open');
    state.inspHistory = [];
    if (inspBackBtn) inspBackBtn.style.display = 'none';
    if (state.activeTab === 'map') renderRoutingMap();
    else { state.lastTabSig[state.activeTab] = ''; renderActiveView(); }
  });
  clearTraceBtn?.addEventListener('click', () => {
    state.selectedNodeId = null;
    state.selectedGroupItemId = null;
    state.selectedEdgeId = null;
    state.selectedInspect = null;
    state.selectedRowKey = '';
    clearDirtyInspector();
    inspector.classList.add('collapsed');
    signalPathBar?.classList.remove('insp-open');
    state.inspHistory = [];
    if (inspBackBtn) inspBackBtn.style.display = 'none';
    if (state.activeTab === 'map') renderRoutingMap();
  });

  // Keyboard shortcuts: Ctrl+F focuses search, Escape clears selection/search, F fits map
  window.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'f') {
      e.preventDefault();
      searchInput.focus();
      searchInput.select();
    } else if (e.key === 'Escape') {
      if (document.activeElement === searchInput && searchInput.value) {
        searchInput.value = '';
        state.search = '';
        renderActiveView();
      } else if (state.selectedNodeId || state.selectedGroupItemId || state.selectedEdgeId || state.selectedInspect || !inspector.classList.contains('collapsed')) {
        state.selectedNodeId = null;
        state.selectedGroupItemId = null;
        state.selectedEdgeId = null;
        state.selectedInspect = null;
        state.selectedRowKey = '';
        clearDirtyInspector();
        inspector.classList.add('collapsed');
        if (state.activeTab === 'map') renderRoutingMap();
      }
    } else if ((e.key === 'Delete' || e.key === 'Backspace') && state.activeTab === 'map' &&
               !['INPUT', 'SELECT', 'TEXTAREA'].includes(document.activeElement?.tagName)) {
      if (state.selectedEdgeId) {
        const eObj = state._mapEdgesById?.get(state.selectedEdgeId) || state.snapshot?.graph?.edges?.find(x => x.id === state.selectedEdgeId);
        if (eObj && disconnectPluginEdge(eObj)) e.preventDefault();
      } else if (state.selectedNodeId && state.selectedNodeId.startsWith('plugin:')) {
        const pid = state.selectedNodeId.slice(7);
        const pn = (state.snapshot?.plugins?.nodes || []).find(x => x.id === pid);
        if (pn) {
          e.preventDefault();
          if (confirm(`Delete plugin node "${pn.name}" from the Routing Map?`)) {
            postCmd('removePluginNode', { id: pn.id });
            state.selectedNodeId = null;
            state.selectedInspect = null;
            inspector.classList.add('collapsed');
            showToast(`Removed plugin "${pn.name}"`);
          }
        }
      }
    } else if (!e.ctrlKey && !e.metaKey && !e.altKey && e.key === ' ' && state.activeTab === 'map' &&
               state.selectedNodeId && state.selectedNodeId.startsWith('plugin:') &&
               !['INPUT', 'SELECT', 'TEXTAREA', 'BUTTON'].includes(document.activeElement?.tagName)) {
      const pid = state.selectedNodeId.slice(7).split(':')[0];
      const rt = (state.snapshot?.plugins?.runtimeStates || {})[pid] || {};
      e.preventDefault();
      postCmd(rt.isRunning ? 'stopPluginEngine' : 'startPluginEngine', { id: pid });
      showToast(rt.isRunning ? 'Stopping DSP engine...' : 'Starting DSP engine...');
    } else if ((e.ctrlKey || e.metaKey) && !e.shiftKey && e.key.toLowerCase() === 'z' &&
               !['INPUT', 'SELECT', 'TEXTAREA'].includes(document.activeElement?.tagName)) {
      if (state.pluginUndoStack && state.pluginUndoStack.length > 0) {
        e.preventDefault();
        const prevSnap = state.pluginUndoStack.pop();
        postCmd('updatePluginNode', prevSnap);
        showToast(`Undid last change on "${prevSnap.name}".`);
      }
    } else if (!e.ctrlKey && !e.metaKey && !e.altKey && e.key.toLowerCase() === 'f' && state.activeTab === 'map' &&
               !isEditableEl(document.activeElement)) {
      fitView(true);
    } else if (!e.ctrlKey && !e.metaKey && !e.altKey && state.activeTab === 'map' &&
               !isEditableEl(document.activeElement) && (e.key === '+' || e.key === '=')) {
      e.preventDefault();
      zoomWithFollow(Math.min(2.5, state.zoom * 1.2), 210);
    } else if (!e.ctrlKey && !e.metaKey && !e.altKey && state.activeTab === 'map' &&
               !isEditableEl(document.activeElement) && (e.key === '-' || e.key === '_')) {
      e.preventDefault();
      zoomWithFollow(Math.max(0.20, state.zoom / 1.2), 210);
    } else if (!e.ctrlKey && !e.metaKey && !e.altKey && state.activeTab === 'map' &&
               !isEditableEl(document.activeElement) && e.key === '0') {
      e.preventDefault();
      zoomWithFollow(1.0, 240);
    } else if (!e.ctrlKey && !e.metaKey && !e.altKey && !isEditableEl(document.activeElement) && e.key === '/') {
      e.preventDefault();
      searchInput.focus();
      searchInput.select();
    } else if (!e.ctrlKey && !e.metaKey && !e.altKey && !isEditableEl(document.activeElement) &&
               ['1', '2', '3', '4', '5'].includes(e.key)) {
      const tabOrder = ['map', 'endpoints', 'apos', 'legacy', 'drivers'];
      const targetTab = tabOrder[Number(e.key) - 1];
      const btn = document.querySelector(`.tab[data-tab="${targetTab}"]`);
      if (btn) { e.preventDefault(); btn.click(); }
    } else if (!e.ctrlKey && !e.metaKey && !e.altKey && !isEditableEl(document.activeElement) && e.key === '?') {
      e.preventDefault();
      showToast('Keys: ←/→ Follow path · ↑/↓ Lane · +/-/0 Zoom · F Fit · M Mute · P Pin · H Hide · 1-5 Tabs · / Search · Esc Clear');
    } else if (!e.ctrlKey && !e.metaKey && !e.altKey && state.activeTab === 'map' && state.selectedNodeId &&
               !isEditableEl(document.activeElement) && ['m', 'p', 'h', 'enter'].includes(e.key.toLowerCase())) {
      const node = state._mapNodesById?.get(state.selectedNodeId);
      const lk = e.key.toLowerCase();
      if (node) {
        if (lk === 'p') {
          e.preventDefault();
          if (state.pinnedNodeIds.has(node.id)) { state.pinnedNodeIds.delete(node.id); showToast(`Unpinned "${node.title}"`); }
          else { state.pinnedNodeIds.add(node.id); state.hiddenNodeIds.delete(node.id); showToast(`Pinned "${node.title}"`); }
          syncToolbarMenuMeta(); persistSettings(); renderRoutingMap();
        } else if (lk === 'h') {
          e.preventDefault();
          state.hiddenNodeIds.add(node.id); state.pinnedNodeIds.delete(node.id);
          state.selectedNodeId = null; inspector.classList.add('collapsed');
          syncToolbarMenuMeta(); persistSettings(); renderRoutingMap();
          showToast(`Hidden "${node.title}" — restore in Display ▾`);
        } else if (lk === 'm') {
          if (node.category === 'App') {
            const sess = state.snapshot?.sessions?.find(x => x.key === node.refId);
            if (sess) {
              e.preventDefault();
              sess.isMuted = !sess.isMuted;
              renderRoutingMap();
              postCmd('setSessionAudio', { endpointId: sess.endpointId, pid: sess.processId, sessionInstanceId: sess.sessionInstanceIdentifier, mute: sess.isMuted });
              showToast(`${sess.isMuted ? 'Muted' : 'Unmuted'} ${node.title}`);
            }
          } else if (node.refType === 'Endpoint' || node.category?.startsWith('Endpoint')) {
            const ep = state.snapshot?.endpoints?.find(x => x.id === node.refId);
            if (ep?.volume) {
              e.preventDefault();
              ep.volume.isMuted = !ep.volume.isMuted;
              renderRoutingMap();
              postCmd('setEndpointVolume', { endpointId: ep.id, mute: ep.volume.isMuted });
              showToast(`${ep.volume.isMuted ? 'Muted' : 'Unmuted'} ${node.title}`);
            }
          }
        } else if (lk === 'enter') {
          e.preventDefault();
          inspectTarget(node.refType, node.refId, node.id);
          zoomToNode(node.id, 240);
        }
      }
    } else if (!e.ctrlKey && !e.metaKey && !e.altKey && state.activeTab === 'map' && state.selectedNodeId &&
               ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown'].includes(e.key) &&
               !isEditableEl(document.activeElement)) {
      if (navigateConnectedNode(e.key, !!e.repeat)) e.preventDefault();
    }
  });

  function isEditableEl(el) {
    if (!el) return false;
    if (el.isContentEditable) return true;
    const tag = el.tagName;
    return tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA';
  }

  let _arrowInspectTimer = null;
  const _navBackFrom = new Map();
  function navigateConnectedNode(key, isRepeat = false) {
    const curId = state.selectedNodeId;
    const curNode = curId ? state._mapNodesById?.get(curId) : null;
    if (!curId || !curNode) return false;
    const curPos = state.nodePositions.get(curId);
    const curCy = curPos ? curPos.y + curPos.h / 2 : 0;
    const curLayer = curNode.layer;
    let nextId = null;

    if (key === 'ArrowRight' || key === 'ArrowLeft') {
      const wantHigher = key === 'ArrowRight';
      const adj = state._mapAdj;
      // Union BOTH fwd & rev edges so Capture paths (which flow right->left in audio order) navigate seamlessly left<->right!
      const allNbrs = [...new Set([
        ...(adj?.fwd?.get(curId) || []),
        ...(adj?.rev?.get(curId) || [])
      ])].filter(id => id !== curId && state._mapNodesById.has(id));

      const dirCands = allNbrs.filter(id => {
        const nb = state._mapNodesById.get(id);
        return nb && (wantHigher ? nb.layer > curLayer : nb.layer < curLayer);
      });
      if (dirCands.length === 0) return false;

      // Remember exact previous node so pressing opposite arrow on a shared hub walks right back to where you came from
      const backId = _navBackFrom.get(curId);
      if (backId && dirCands.includes(backId) && dirCands.length > 1) {
        nextId = backId;
      } else {
        dirCands.sort((a, b) => {
          const na = state._mapNodesById.get(a);
          const nb = state._mapNodesById.get(b);
          // Prefer closest adjacent stage first (no skipping L2 straight to L5 when L3 exists)
          const daStage = Math.abs(na.layer - curLayer);
          const dbStage = Math.abs(nb.layer - curLayer);
          if (daStage !== dbStage) return daStage - dbStage;
          if ((na.hasLiveAudio ? 1 : 0) !== (nb.hasLiveAudio ? 1 : 0))
            return nb.hasLiveAudio ? 1 : -1;
          if ((na.isActiveSignal ? 1 : 0) !== (nb.isActiveSignal ? 1 : 0))
            return nb.isActiveSignal ? 1 : -1;
          const pa = state.nodePositions.get(a);
          const pb = state.nodePositions.get(b);
          const da = pa ? Math.abs((pa.y + pa.h / 2) - curCy) : 999999;
          const db = pb ? Math.abs((pb.y + pb.h / 2) - curCy) : 999999;
          return da - db;
        });
        nextId = dirCands[0];
      }
      _navBackFrom.set(nextId, curId);
      if (_navBackFrom.size > 120) _navBackFrom.clear();
    } else {
      const layerArr = (state._lastLayers || []).find(arr => arr.includes(curId));
      if (!layerArr || layerArr.length < 2) return false;
      const idx = layerArr.indexOf(curId);
      const nextIdx = key === 'ArrowDown' ? (idx + 1) % layerArr.length : (idx - 1 + layerArr.length) % layerArr.length;
      nextId = layerArr[nextIdx];
    }

    if (!nextId) return false;
    const targetNode = state._mapNodesById.get(nextId);
    if (!targetNode) return false;

    // Fast path: swap .selected class, highlights & signal path bar instantly (<2ms, ZERO full DOM rebuild lag!)
    nodesLayer.querySelectorAll('.node-card.selected').forEach(el => el.classList.remove('selected'));
    const nextCard = nodesLayer.querySelector(`.node-card[data-id="${CSS.escape(nextId)}"]`);
    if (nextCard) nextCard.classList.add('selected');

    state.selectedNodeId = nextId;
    state.selectedEdgeId = null;
    state.selectedGroupItemId = null;
    if (state._mapAdj) updateHighlightClasses(state._mapAdj);
    renderSignalPathBar([...state._mapNodesById.values()], state._lastVisibleEdges || state.snapshot?.graph?.edges || []);
    zoomToNode(nextId, isRepeat ? 170 : 260);

    // Debounce heavier Inspector DOM rendering during rapid key holds so arrow traversal stays silky 60/120fps
    clearTimeout(_arrowInspectTimer);
    if (!inspector.classList.contains('collapsed') || !isRepeat) {
      _arrowInspectTimer = setTimeout(() => {
        if (state.selectedNodeId === nextId) {
          inspectTarget(targetNode.refType, targetNode.refId, targetNode.id);
        }
      }, isRepeat ? 95 : 25);
    }
    return true;
  }

  function pushPluginUndo(pn) {
    if (!pn) return;
    if (!state.pluginUndoStack) state.pluginUndoStack = [];
    state.pluginUndoStack.push({ ...pn, inputChannelMap: [...(pn.inputChannelMap || [])], outputChannelMap: [...(pn.outputChannelMap || [])] });
    if (state.pluginUndoStack.length > 25) state.pluginUndoStack.shift();
  }

  function disconnectPluginEdge(edge) {
    if (!edge) return false;
    const origFrom = edge._origFromId || edge.fromId || '';
    const origTo = edge._origToId || edge.toId || '';
    const stripPlugPin = (id) => {
      const m = (id || '').match(/^plugin:([^:]+)(?::(?:in|out):\d+)?$/i);
      return m ? `plugin:${m[1]}` : id;
    };
    const fromBase = stripPlugPin(origFrom);
    const toBase = stripPlugPin(origTo);
    const isPlugWire = edge.kind === 'PluginIn' || edge.kind === 'PluginOut' || fromBase.startsWith('plugin:') || toBase.startsWith('plugin:');
    if (!isPlugWire) return false;
    const plugList = state.snapshot?.plugins?.nodes || [];
    if (fromBase.startsWith('plugin:')) {
      const srcPn = plugList.find(x => `plugin:${x.id}` === fromBase);
      if (srcPn) {
        pushPluginUndo(srcPn);
        postCmd('updatePluginNode', { ...srcPn, outputTargetId: '' });
        state.selectedEdgeId = null;
        state.selectedInspect = null;
        inspector.classList.add('collapsed');
        showToast(`Disconnected wire from "${srcPn.name}" output (Ctrl+Z to undo).`);
        return true;
      }
    }
    if (toBase.startsWith('plugin:')) {
      const dstPn = plugList.find(x => `plugin:${x.id}` === toBase);
      if (dstPn) {
        pushPluginUndo(dstPn);
        postCmd('updatePluginNode', { ...dstPn, inputSourceId: '' });
        state.selectedEdgeId = null;
        state.selectedInspect = null;
        inspector.classList.add('collapsed');
        showToast(`Disconnected wire into "${dstPn.name}" input (Ctrl+Z to undo).`);
        return true;
      }
    }
    return false;
  }

  mapViewport.addEventListener('dblclick', (e) => {
    if (!e.target.closest('.node-card, .wire-hit, .multi-select-bar, .empty-map-overlay')) fitView(true);
  });

  // Zoom & Pan controls: persistent GPU compositor layer for smooth 60/120fps pan/zoom without backing-texture thrashing
  let camAnimRaf = null;
  let camMovingTimer = null;
  let isCameraMoving = false;
  let lastZoomPctText = '';
  let deferredSnapshotRender = false;
  function updateZoomReadout() {
    const txt = `${Math.round(state.zoom * 100)}%`;
    if (txt !== lastZoomPctText) {
      lastZoomPctText = txt;
      zoomReadout.textContent = txt;
    }
  }
  function settleCameraCrisp() {
    clearTimeout(camMovingTimer);
    camMovingTimer = null;
    isCameraMoving = false;
    mapViewport.classList.remove('camera-moving');
    const rx = Math.round(state.panX);
    const ry = Math.round(state.panY);
    const rz = Math.round(state.zoom * 100) / 100;
    state.panX = rx;
    state.panY = ry;
    state.zoom = rz;
    // Drop 3D promotion at rest & use crisp 2D transform so Chromium re-rasterizes text/SVG razor-sharp at the exact zoom DPI!
    mapWorld.style.transform = `translate(${rx}px, ${ry}px) scale(${rz})`;
    updateZoomReadout();
    if (state.hasFittedOnce && state.autoFitOnFirstLoad === false) {
      persistSettings();
    }
    if (deferredSnapshotRender) {
      deferredSnapshotRender = false;
      if (!state.isDraggingSlider) renderActiveView();
      const editingField = state.dirtyInspector || (inspector.contains(document.activeElement) &&
        ((document.activeElement?.tagName === 'SELECT') ||
         (document.activeElement?.tagName === 'INPUT' && ['text', 'number'].includes(document.activeElement?.type))));
      if (!state.isDraggingSlider && !editingField && !inspector.classList.contains('collapsed')) {
        refreshInspectorFromState();
      }
    }
  }
  function markCameraMoving() {
    if (!isCameraMoving && typeof hoverDelayTimer !== 'undefined' && hoverDelayTimer) {
      clearTimeout(hoverDelayTimer);
      hoverDelayTimer = null;
    }
    isCameraMoving = true;
    mapViewport.classList.add('camera-moving');
    clearTimeout(camMovingTimer);
    camMovingTimer = setTimeout(settleCameraCrisp, 140);
  }
  function cancelCameraAnim() {
    if (camAnimRaf !== null) {
      cancelAnimationFrame(camAnimRaf);
      camAnimRaf = null;
    }
    if (typeof wheelRaf !== 'undefined' && wheelRaf !== null) {
      cancelAnimationFrame(wheelRaf);
      wheelRaf = null;
    }
    if (typeof wheelTarget !== 'undefined') wheelTarget = null;
  }
  function applyTransform() {
    if (isCameraMoving) {
      mapWorld.style.transform = `translate3d(${state.panX}px, ${state.panY}px, 0) scale(${state.zoom})`;
    } else {
      const rx = Math.round(state.panX);
      const ry = Math.round(state.panY);
      const rz = Math.round(state.zoom * 100) / 100;
      mapWorld.style.transform = `translate(${rx}px, ${ry}px) scale(${rz})`;
    }
    updateZoomReadout();
  }
  function animateCameraTo(targetZoom, targetPanX, targetPanY, durationMs = 420) {
    cancelCameraAnim();
    const startZoom = state.zoom;
    const startPanX = state.panX;
    const startPanY = state.panY;
    if (state.smoothZoom === false || durationMs <= 0 ||
        (Math.abs(targetZoom - startZoom) < 0.002 &&
         Math.abs(targetPanX - startPanX) < 1 &&
         Math.abs(targetPanY - startPanY) < 1)) {
      state.zoom = targetZoom;
      state.panX = targetPanX;
      state.panY = targetPanY;
      settleCameraCrisp();
      return;
    }
    const t0 = performance.now();
    const easeOutCubic = (t) => 1 - Math.pow(1 - t, 3);
    const step = (now) => {
      const p = Math.min(1, (now - t0) / durationMs);
      const k = easeOutCubic(p);
      state.zoom = startZoom + (targetZoom - startZoom) * k;
      state.panX = startPanX + (targetPanX - startPanX) * k;
      state.panY = startPanY + (targetPanY - startPanY) * k;
      if (p < 1) {
        markCameraMoving();
        applyTransform();
        camAnimRaf = requestAnimationFrame(step);
      } else {
        camAnimRaf = null;
        settleCameraCrisp();
      }
    };
    camAnimRaf = requestAnimationFrame(step);
  }

  function zoomToNode(nodeId, durationMs = 260) {
    const pos = state.nodePositions.get(nodeId);
    if (!pos) return;
    const vw = mapViewport.clientWidth || 1000;
    const vh = mapViewport.clientHeight || 700;
    const inspOpen = !inspector.classList.contains('collapsed');
    const inspW = inspOpen ? Math.max(320, inspector.getBoundingClientRect().width || state.inspectorWidth || 410) : 0;
    const effectiveW = Math.max(320, vw - inspW);
    const targetZoom = state.zoom >= 0.95 ? Math.min(1.5, state.zoom) : 1.0;
    const cx = pos.x + pos.w / 2;
    const cy = pos.y + pos.h / 2 + 12;
    const targetPanX = effectiveW / 2 - cx * targetZoom;
    const targetPanY = vh / 2 - cy * targetZoom;
    animateCameraTo(targetZoom, targetPanX, targetPanY, durationMs);
  }

  function zoomWithFollow(newZoom, durationMs = 220) {
    const clamped = Math.max(0.20, Math.min(2.5, newZoom));
    if (state.selectedNodeId && state.nodePositions.has(state.selectedNodeId)) {
      const pos = state.nodePositions.get(state.selectedNodeId);
      const vw = mapViewport.clientWidth || 1000;
      const vh = mapViewport.clientHeight || 700;
      const inspOpen = !inspector.classList.contains('collapsed');
      const inspW = inspOpen ? Math.max(320, inspector.getBoundingClientRect().width || state.inspectorWidth || 410) : 0;
      const effectiveW = Math.max(320, vw - inspW);
      const cx = pos.x + pos.w / 2;
      const cy = pos.y + pos.h / 2 + 12;
      animateCameraTo(clamped, effectiveW / 2 - cx * clamped, vh / 2 - cy * clamped, durationMs);
      return;
    }
    const vw = mapViewport.clientWidth || 1000;
    const vh = mapViewport.clientHeight || 700;
    const ratio = clamped / state.zoom;
    animateCameraTo(clamped, vw / 2 - (vw / 2 - state.panX) * ratio, vh / 2 - (vh / 2 - state.panY) * ratio, durationMs);
  }

  document.getElementById('zoomInBtn').addEventListener('click', () => {
    zoomWithFollow(state.zoom * 1.2, 220);
  });
  document.getElementById('zoomOutBtn').addEventListener('click', () => {
    zoomWithFollow(state.zoom / 1.2, 220);
  });
  zoomReadout?.addEventListener('click', () => {
    zoomWithFollow(1.0, 240);
  });
  document.getElementById('fitBtn').addEventListener('click', () => fitView(true));

  // Smooth damped wheel zoom (handles deltaMode, Windows mice, trackpad pinch & two-finger horizontal swipe properly!)
  let wheelTarget = null;
  let wheelRaf = null;
  function stepWheelAnim() {
    if (!wheelTarget) { wheelRaf = null; return; }
    const k = state.smoothZoom === false ? 1.0 : 0.24;
    const dz = wheelTarget.zoom - state.zoom;
    const dx = wheelTarget.panX - state.panX;
    const dy = wheelTarget.panY - state.panY;
    if (Math.abs(dz) < 0.001 && Math.abs(dx) < 0.5 && Math.abs(dy) < 0.5) {
      state.zoom = wheelTarget.zoom;
      state.panX = wheelTarget.panX;
      state.panY = wheelTarget.panY;
      wheelTarget = null;
      wheelRaf = null;
      settleCameraCrisp();
      return;
    }
    state.zoom += dz * k;
    state.panX += dx * k;
    state.panY += dy * k;
    markCameraMoving();
    applyTransform();
    if (wireDragState) updateWirePreviewAtCursor();
    wheelRaf = requestAnimationFrame(stepWheelAnim);
  }
  mapViewport.addEventListener('wheel', (e) => {
    // Allow mouse-wheel volume adjustment directly over an App or Endpoint card's meter row (or Alt+wheel anywhere on the card)
    const appCard = e.target.closest?.('.node-card');
    if (appCard && !e.ctrlKey && (e.altKey || e.target.closest?.('.app-meter-row, .ep-meter-row, .vm-meter-row'))) {
      const node = state._mapNodesById?.get(appCard.dataset.id);
      if (node?.category === 'App') {
        const sess = state.snapshot?.sessions?.find(x => x.key === node.refId);
        if (sess) {
          e.preventDefault();
          e.stopPropagation();
          const step = e.deltaY < 0 ? 0.05 : -0.05;
          const nextVol = Math.max(0, Math.min(1, Math.round((sess.volumeScalar + step) * 20) / 20));
          sess.volumeScalar = nextVol;
          const volPct = Math.round(nextVol * 100);
          const lbl = appCard.querySelector('.app-vol-pct');
          if (lbl && !sess.isMuted) lbl.textContent = `${volPct}%`;
          const sl = appCard.querySelector(`[data-q-sess-vol="${CSS.escape(sess.key)}"]`);
          if (sl) sl.value = String(volPct);
          const qv = appCard.querySelector(`[data-q-val-for="sess:${CSS.escape(sess.key)}"]`);
          if (qv) qv.textContent = `${volPct}%`;
          clearTimeout(state._wheelVolTimer);
          state._wheelVolTimer = setTimeout(() => {
            postCmd('setSessionAudio', { endpointId: sess.endpointId, pid: sess.processId, sessionInstanceId: sess.sessionInstanceIdentifier, volume: nextVol });
          }, 90);
          return;
        }
      } else if (node?.category?.startsWith('Endpoint')) {
        const ep = state.snapshot?.endpoints?.find(x => x.id === node.refId);
        if (ep?.volume && ep.state === 'Active') {
          e.preventDefault();
          e.stopPropagation();
          const step = e.deltaY < 0 ? 0.05 : -0.05;
          const nextVol = Math.max(0, Math.min(1, Math.round((ep.volume.masterScalar + step) * 20) / 20));
          ep.volume.masterScalar = nextVol;
          const volPct = Math.round(nextVol * 100);
          const lbl = appCard.querySelector('.app-vol-pct');
          if (lbl && !ep.volume.isMuted) lbl.textContent = `${volPct}%`;
          const sl = appCard.querySelector(`[data-q-ep-vol="${CSS.escape(ep.id)}"]`);
          if (sl) sl.value = String(volPct);
          const qv = appCard.querySelector(`[data-q-val-for="ep:${CSS.escape(ep.id)}"]`);
          if (qv) qv.textContent = `${volPct}%`;
          clearTimeout(state._wheelVolTimer);
          state._wheelVolTimer = setTimeout(() => {
            postCmd('setEndpointVolume', { endpointId: ep.id, volume: nextVol });
          }, 90);
          return;
        }
      } else if (node?.category === 'RouterBus') {
        const [pidStr, busId] = (node.refId || '').split('|');
        const router = (state.snapshot?.virtualRouters || []).find(r => String(r.processId) === pidStr);
        const bus = router?.buses?.find(b => b.busId === busId);
        if (bus) {
          e.preventDefault();
          e.stopPropagation();
          const step = e.deltaY < 0 ? 1.5 : -1.5;
          const nextDb = Math.max(-60, Math.min(12, Math.round((Number(bus.gainDb || 0) + step) * 2) / 2));
          bus.gainDb = nextDb;
          const lbl = appCard.querySelector('.vm-gain-pill');
          if (lbl && !bus.isMuted) lbl.textContent = `${nextDb > 0 ? '+' : ''}${nextDb}dB`;
          const sl = appCard.querySelector(`[data-q-vm-gain="Bus[${bus.index}].Gain"]`);
          if (sl) sl.value = String(nextDb);
          const qv = appCard.querySelector(`[data-q-val-for="vm:${CSS.escape(node.refId)}"]`);
          if (qv) qv.textContent = `${nextDb}dB`;
          clearTimeout(state._wheelVolTimer);
          state._wheelVolTimer = setTimeout(() => {
            postCmd('setVmParam', { paramName: `Bus[${bus.index}].Gain`, value: nextDb });
          }, 90);
          return;
        }
      }
    }
    e.preventDefault();
    if (camAnimRaf !== null) {
      cancelAnimationFrame(camAnimRaf);
      camAnimRaf = null;
    }
    // Normalize deltaX / deltaY across pixel, line, and page modes
    const scale = e.deltaMode === 1 ? 16 : (e.deltaMode === 2 ? mapViewport.clientHeight : 1);
    const dy = e.deltaY * scale;
    const dx = e.deltaX * scale;

    // Two-finger horizontal trackpad swipe pans cleanly instead of zooming out!
    if (dy === 0 && dx !== 0) {
      markCameraMoving();
      if (wheelTarget) {
        wheelTarget.panX -= dx;
      } else {
        state.panX -= dx;
        applyTransform();
      }
      return;
    }
    if (dy === 0) return;

    const rect = mapViewport.getBoundingClientRect();
    const mx = e.clientX - rect.left;
    const my = e.clientY - rect.top;
    const base = wheelTarget || { zoom: state.zoom, panX: state.panX, panY: state.panY };
    // Exponential sensitivity (trackpad pinch sends ctrlKey + small deltas)
    const sens = e.ctrlKey ? 0.009 : 0.0018;
    const clampedDy = Math.max(-240, Math.min(240, dy));
    const factor = Math.exp(-clampedDy * sens);
    const nextZoom = Math.min(2.5, Math.max(0.20, base.zoom * factor));
    const ratio = nextZoom / base.zoom;
    wheelTarget = {
      zoom: nextZoom,
      panX: mx - (mx - base.panX) * ratio - (e.ctrlKey ? 0 : dx * 0.6),
      panY: my - (my - base.panY) * ratio
    };
    if (wheelRaf === null) wheelRaf = requestAnimationFrame(stepWheelAnim);
  }, { passive: false });

  let isPanning = false;
  let panMoved = false;
  let panStartX = 0;
  let panStartY = 0;
  let panPendingX = 0;
  let panPendingY = 0;
  let panRaf = null;
  function flushPanFrame() {
    panRaf = null;
    if (!isPanning) return;
    state.panX = panPendingX;
    state.panY = panPendingY;
    markCameraMoving();
    applyTransform();
  }
  mapViewport.addEventListener('mousedown', (e) => {
    if (e.button !== 0) return;
    if (e.target.closest('.node-card, .wire-hit, .multi-select-bar, .empty-map-overlay, .signal-path-bar, .wire-hint-bar')) return;
    cancelCameraAnim();
    isPanning = true;
    panMoved = false;
    panStartX = e.clientX - state.panX;
    panStartY = e.clientY - state.panY;
    panPendingX = state.panX;
    panPendingY = state.panY;
    mapViewport.classList.add('panning');
  });
  window.addEventListener('mousemove', (e) => {
    if (!isPanning) return;
    const nx = e.clientX - panStartX;
    const ny = e.clientY - panStartY;
    if (Math.abs(nx - state.panX) > 3 || Math.abs(ny - state.panY) > 3)
      panMoved = true;
    panPendingX = nx;
    panPendingY = ny;
    if (panRaf === null) panRaf = requestAnimationFrame(flushPanFrame);
  });
  window.addEventListener('mouseup', () => {
    if (isPanning) {
      if (panRaf !== null) {
        cancelAnimationFrame(panRaf);
        panRaf = null;
        state.panX = panPendingX;
        state.panY = panPendingY;
      }
      isPanning = false;
      mapViewport.classList.remove('panning');
      settleCameraCrisp();
      if (!panMoved && (state.selectedNodeId || state.selectedGroupItemId || state.selectedEdgeId || state.selectedInspect)) {
        state.selectedNodeId = null;
        state.selectedGroupItemId = null;
        state.selectedEdgeId = null;
        state.selectedInspect = null;
        clearDirtyInspector();
        inspector.classList.add('collapsed');
        renderRoutingMap();
      }
    }
  });

  function fitView(smooth = false) {
    if (state.nodePositions.size === 0) return;
    let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
    for (const pos of state.nodePositions.values()) {
      if (pos.x < minX) minX = pos.x;
      if (pos.y < minY) minY = pos.y;
      if (pos.x + pos.w > maxX) maxX = pos.x + pos.w;
      if (pos.y + pos.h > maxY) maxY = pos.y + pos.h;
    }
    // Include lane headers above the topmost cards
    minY = Math.min(minY, 56);
    const contentW = Math.max(1, maxX - minX + 40);
    const contentH = Math.max(1, maxY - minY + 40);
    const vw = mapViewport.clientWidth || 1000;
    const vh = mapViewport.clientHeight || 700;
    const zx = (vw - 36) / contentW;
    const zy = (vh - 76) / contentH;
    const targetZoom = Math.min(1.0, Math.max(0.20, Math.min(zx, zy)));
    const scaledW = contentW * targetZoom;
    const scaledH = contentH * targetZoom;
    const targetPanX = Math.max(16, (vw - scaledW) / 2 - (minX - 20) * targetZoom);
    const targetPanY = Math.max(38, (vh - scaledH) / 2 - (minY - 20) * targetZoom + 16);
    if (smooth) {
      animateCameraTo(targetZoom, targetPanX, targetPanY, 380);
    } else {
      cancelCameraAnim();
      state.zoom = targetZoom;
      state.panX = targetPanX;
      state.panY = targetPanY;
      applyTransform();
    }
  }

  // Receive live data from C#
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', (event) => {
      const msg = event.data;
      if (!msg) return;
      if (msg.type === 'settings') {
        if (msg.appVersion) {
          state.appVersion = msg.appVersion;
          const vh = document.getElementById('aboutVerHint');
          if (vh) vh.textContent = `v${msg.appVersion}`;
        }
        if (msg.appFlavor) state.appFlavor = msg.appFlavor;
        if (typeof msg.path === 'string') state.settingsPath = msg.path;
        if (typeof msg.logPath === 'string') state.diagLogPath = msg.logPath;
        if (typeof msg.startupEnabled === 'boolean') state.startupEnabled = msg.startupEnabled;
        if (typeof msg.startupTrayOnly === 'boolean') state.startupTrayOnly = msg.startupTrayOnly;
        applyLoadedSettings(msg.data);
        if (state.selectedInspect?.refType === 'Settings') inspectSettings();
        if (state.snapshot) {
          renderTopMeta();
          renderActiveView();
        }
      } else if (msg.type === 'updateInfo') {
        const wasChecking = !!state.checkingUpdate;
        state.lastUpdateInfo = msg.data;
        state.checkingUpdate = false;
        if (state.selectedInspect?.refType === 'About') inspectAbout();
        else if (!wasChecking && msg.data?.ok && msg.data?.updateAvailable)
          showToast(`Update available: v${msg.data.latestVersion} — open Tools ▾ → About & Updates.`);
      } else if (msg.type === 'snapshot') {
        state.snapshot = msg.data;
        renderTopMeta();
        if (isPanning || isCameraMoving || wheelRaf !== null) {
          deferredSnapshotRender = true;
        } else {
          if (!state.isDraggingSlider) renderActiveView();
          const editingField = state.dirtyInspector || (inspector.contains(document.activeElement) &&
            ((document.activeElement?.tagName === 'SELECT') ||
             (document.activeElement?.tagName === 'INPUT' && ['text', 'number'].includes(document.activeElement?.type))));
          if (!state.isDraggingSlider && !editingField && !inspector.classList.contains('collapsed')) {
            refreshInspectorFromState();
          }
        }
      } else if (msg.type === 'actionResult') {
        showToast(msg.message, !msg.ok);
        if (msg.ok) clearDirtyInspector();
        else if (state.selectedInspect?.refType === 'HealthReport') inspectHealthReport();
      } else if (msg.type === 'error') {
        sysMeta.textContent = `Error: ${msg.message}`;
      }
    });
  }

  function renderTopMeta() {
    const s = state.snapshot;
    if (!s) return;
    adminBtn.style.display = s.isElevated ? 'none' : 'flex';
    const activeEp = s.endpoints.filter(e => e.state === 'Active').length;
    const activeSess = s.sessions.filter(x => x.state === 'Active').length;
    const selfCount = s.graph.nodes.filter(n => n.category === 'App' && n.metrics?.IsSelf === 'true').length;
    const selfNote = selfCount > 0 && state.hideSelf ? ` (${selfCount} self hidden)` : '';
    const ts = new Date(s.timestampUtc).toLocaleTimeString();
    const fullMeta = `${s.machineName} · ${activeEp}/${s.endpoints.length} endpoints active · ${activeSess}/${s.sessions.length} streams${selfNote} · ${s.collectionDurationMs} ms · ${ts}`;
    sysMeta.textContent = `${activeEp}/${s.endpoints.length} ep · ${activeSess} live · ${s.collectionDurationMs}ms`;
    if (brandWrap) brandWrap.dataset.tip = fullMeta;

    const allSvcs = s.audioServices || [];
    const downCount = allSvcs.filter(sv => sv.status !== 'Running').length;
    if (servicesCountBadge) servicesCountBadge.textContent = String(allSvcs.length);
    if (servicesStatusDot) servicesStatusDot.classList.toggle('down', downCount > 0);
    servicePills.innerHTML = allSvcs.map(sv => {
      const up = sv.status === 'Running';
      const mem = sv.workingSetMb > 0 ? `${sv.workingSetMb}MB` : '—';
      const pid = sv.processId > 0 ? `#${sv.processId}` : '';
      return `<div class="svc-pill ${up ? '' : 'down'}" title="${esc(sv.displayName)} (${esc(sv.binaryPath)})">
        <span style="display:inline-flex;align-items:center;gap:6px"><span class="sdot"></span>${esc(sv.name)}</span>
        <span style="color:var(--text-muted)">${pid} · ${mem}</span>
      </div>`;
    }).join('');

    updateTabCounts(s);

    const pOn = !!s.plugins?.enabled;
    const pCnt = (s.plugins?.nodes || []).length;
    if (pluginsBtn) pluginsBtn.classList.toggle('plugins-on', pOn);
    if (pluginsMenuLabel) pluginsMenuLabel.textContent = pCnt > 0 ? `Plugins (${pCnt})` : 'Plugins (VST2/VST3)';
    if (pluginsStateHint) pluginsStateHint.textContent = pOn ? 'ON' : 'OFF';
    if (toolsActiveDot) toolsActiveDot.style.display = pOn ? 'inline-block' : 'none';
    syncToolbarMenuMeta();

    // Update live Path Health & Mismatch Diagnostics pill
    if (healthIssuesBtn) {
      const nodeIssues = (s.graph?.nodes || []).reduce((acc, n) => acc + ((n.healthIssues || []).length), 0);
      const edgeIssues = (s.graph?.edges || []).reduce((acc, e) => acc + ((e.healthIssues || []).length), 0);
      const total = nodeIssues + edgeIssues;
      const hasErr = (s.graph?.nodes || []).some(n => n.healthLevel === 'error') ||
                     (s.graph?.edges || []).some(e => e.healthLevel === 'error');
      if (total > 0) {
        healthIssuesBtn.textContent = `⚠ ${total}`;
        healthIssuesBtn.classList.toggle('has-error', hasErr);
        healthIssuesBtn.style.display = 'inline-flex';
      } else {
        healthIssuesBtn.style.display = 'none';
      }
    }
    updateMultiSelectBar();
  }

  function isSelfAppNode(n) {
    return n.category === 'App' && (n.metrics?.IsSelf === 'true' || /^audioroutemap(\.exe)?$/i.test((n.title || '').trim()));
  }

  function isSystemSoundsNode(n) {
    return n.category === 'App' && (n.metrics?.IsSystemSounds === 'true' || n.metrics?.PID === '0' || /^system sounds/i.test((n.title || '').trim()));
  }

  function updateTabCounts(s) {
    const leg = s.legacyApis;
    const counts = {
      map: s.graph.nodes.filter(n => (!state.hideSelf || !isSelfAppNode(n)) && (!state.hideSystemSounds || !isSystemSoundsNode(n)) && (state.showOffline || isNodeOnline(n) || n.isActiveSignal)).length,
      endpoints: s.endpoints.filter(e => state.showOffline || e.state === 'Active').length,
      apos: s.registeredApos.length,
      legacy: leg.waveOutDevices.length + leg.waveInDevices.length + leg.directSoundRender.length + leg.directSoundCapture.length + leg.asioDrivers.length + leg.midiOutDevices.length + leg.midiInDevices.length + leg.mixerDevices.length,
      drivers: s.kernelDevices.filter(k => state.showOffline || k.isPresent).length
    };
    document.querySelectorAll('#mainTabs .tab').forEach(btn => {
      const tab = btn.dataset.tab;
      if (counts[tab] === undefined) return;
      let badge = btn.querySelector('.tab-count');
      if (!badge) {
        badge = document.createElement('span');
        badge.className = 'tab-count';
        btn.appendChild(badge);
      }
      badge.textContent = counts[tab];
    });
  }

  function getLiveThreshold() {
    return state.snapshot?.liveSignalThreshold || 0.001; // -60 dBFS unified floor
  }

  function peakToMeterPct(peak) {
    if (!peak || peak <= getLiveThreshold()) return 0;
    const db = 20 * Math.log10(peak);
    return Math.min(100, Math.max(0, Math.round(((db + 60) / 60) * 100)));
  }

  function formatDbfs(peak) {
    if (!peak || peak <= getLiveThreshold()) return '-∞ dBFS';
    return `${(20 * Math.log10(peak)).toFixed(1)} dBFS`;
  }

  function formatDbShort(peak) {
    if (!peak || peak <= getLiveThreshold()) return '';
    return `${(20 * Math.log10(peak)).toFixed(1)}dB`;
  }

  function scalarToDbLabel(scalar) {
    if (!scalar || scalar <= 0.0001) return '-∞ dB';
    return `${(20 * Math.log10(scalar)).toFixed(1)} dB`;
  }

  function updatePeakHold(id, peak) {
    const now = performance.now();
    const prev = state.peakHolds.get(id);
    if (peak >= (prev?.peak || 0) || !prev || (now - prev.ts) > 1500) {
      if (peak > getLiveThreshold()) {
        state.peakHolds.set(id, { peak, ts: now });
        if (state.peakHolds.size > 300) {
          for (const [k, v] of state.peakHolds) {
            if (now - v.ts > 15000) state.peakHolds.delete(k);
          }
        }
        return peak;
      }
      if (prev && (now - prev.ts) > 1500) state.peakHolds.delete(id);
      return 0;
    }
    return prev.peak;
  }

  function getSessionBalanceFromChannels(chVols) {
    if (!Array.isArray(chVols) || chVols.length < 2) return 0;
    const l = Math.max(0, Math.min(1, Number(chVols[0] ?? 1)));
    const r = Math.max(0, Math.min(1, Number(chVols[1] ?? 1)));
    if (l === 0 && r === 0) return 0;
    if (l >= r) return l > 0 ? Math.round((1 - (r / l)) * -100) : 0;
    return r > 0 ? Math.round((1 - (l / r)) * 100) : 0;
  }

  function toggleSoloSession(sess) {
    if (!sess || !state.snapshot?.sessions) return;
    if (state.soloSessionBackup && state.soloSessionBackup.soloKey === sess.key) {
      // Restore all previously-muted states
      for (const [k, wasMuted] of state.soloSessionBackup.prevMuted.entries()) {
        const sObj = state.snapshot.sessions.find(x => x.key === k);
        if (!sObj) continue;
        sObj.isMuted = wasMuted;
        postCmd('setSessionAudio', { endpointId: sObj.endpointId, pid: sObj.processId, sessionInstanceId: sObj.sessionInstanceIdentifier, mute: wasMuted });
      }
      state.soloSessionBackup = null;
      showToast('Solo off — restored session mute states.');
      renderRoutingMap();
      return;
    }
    const prevMuted = new Map();
    const targets = state.snapshot.sessions.filter(x => x.dataFlow === sess.dataFlow && x.state === 'Active' && x.processId !== 0);
    for (const t of targets) {
      prevMuted.set(t.key, !!t.isMuted);
      const shouldMute = t.key !== sess.key;
      if (!!t.isMuted !== shouldMute) {
        t.isMuted = shouldMute;
        postCmd('setSessionAudio', { endpointId: t.endpointId, pid: t.processId, sessionInstanceId: t.sessionInstanceIdentifier, mute: shouldMute });
      }
    }
    state.soloSessionBackup = { soloKey: sess.key, prevMuted };
    showToast(`Solo ON: ${sess.friendlyAppName || sess.processName}`);
    renderRoutingMap();
  }

  function locateOnMap(nodeId) {
    if (!state.snapshot) return;
    state.activeTab = 'map';
    document.querySelectorAll('.tab').forEach(b => b.classList.toggle('active', b.dataset.tab === 'map'));
    document.querySelectorAll('.view').forEach(v => v.classList.toggle('active', v.id === 'view-map'));
    // If target node is hidden by current offline/flow filter, relax filters only if needed so user actually sees it
    const targetNode = state.snapshot.graph.nodes.find(n => n.id === nodeId);
    if (targetNode) {
      if (!isNodeOnline(targetNode) && !state.showOffline) {
        state.showOffline = true;
        showOfflineToggle.checked = true;
      }
      if ((targetNode.category === 'MME' || targetNode.category === 'DirectSound' || targetNode.category === 'MIDI') && !state.showLegacyMap) {
        state.showLegacyMap = true;
        if (showLegacyMapToggle) showLegacyMapToggle.checked = true;
      }
      if (targetNode.category === 'ASIO' && !state.showAsio) {
        state.showAsio = true;
        if (showAsioToggle) showAsioToggle.checked = true;
      }
      if (targetNode.category === 'KSTopology' && !state.showKs) {
        state.showKs = true;
        if (showKsToggle) showKsToggle.checked = true;
      }
      if (state.flowFilter === 'activeSignal' && !targetNode.isActiveSignal) {
        state.flowFilter = 'all';
        document.querySelectorAll('#flowFilters .pill').forEach(p => p.classList.toggle('active', p.dataset.flow === 'all'));
      }
    }
    state.selectedNodeId = nodeId;
    renderRoutingMap();
    // If target node was collapsed inside a DeviceGroup or AppGroup, find its parent card & expand the exact row!
    let focusId = nodeId;
    if (!state.nodePositions.has(nodeId) && state._mapNodesById) {
      if (state.nodePositions.has(`${nodeId}::IN`)) {
        focusId = `${nodeId}::IN`;
        state.selectedNodeId = focusId;
      } else if (state.nodePositions.has(`${nodeId}::OUT`)) {
        focusId = `${nodeId}::OUT`;
        state.selectedNodeId = focusId;
      } else {
        for (const [cid, cn] of state._mapNodesById.entries()) {
          const hitDg = (cn._groupedItems || []).find(it => it.id === nodeId);
          const hitAg = (cn._groupedApps || []).find(({ node: an }) => an.id === nodeId);
          const hitMem = Array.isArray(cn._memberIds) && cn._memberIds.includes(nodeId);
          if (hitDg || hitAg) {
            focusId = cid;
            state.selectedNodeId = null;
            state.selectedGroupItemId = nodeId;
            renderRoutingMap();
            break;
          } else if (hitMem) {
            focusId = cid;
            state.selectedNodeId = cid;
            renderRoutingMap();
            break;
          }
        }
      }
    }
    zoomToNode(focusId);
    const n = state.snapshot.graph.nodes.find(x => x.id === nodeId);
    if (n) inspectReference(n.refType, n.refId, n);
  }

  function renderActiveView() {
    if (!state.snapshot) return;
    updateMultiSelectBar();
    if (state.activeTab === 'map') renderRoutingMap();
    else if (state.activeTab === 'endpoints') renderEndpointsTab();
    else if (state.activeTab === 'apos') renderAposTab();
    else if (state.activeTab === 'legacy') renderLegacyTab();
    else if (state.activeTab === 'drivers') renderDriversTab();
  }

  function matchesValues(obj, q) {
    if (!q || obj == null) return true;
    const t = typeof obj;
    if (t === 'string' || t === 'number' || t === 'boolean')
      return String(obj).toLowerCase().includes(q);
    if (Array.isArray(obj))
      return obj.some(item => matchesValues(item, q));
    if (t === 'object')
      return Object.values(obj).some(v => matchesValues(v, q));
    return false;
  }

  function isNodeOnline(n) {
    return n.state === 'Active' || n.state === 'Virtual' || n.state === 'Inactive';
  }

  function matchesSearch(n) {
    if (!state.search) return true;
    const q = state.search;
    if ((n.title || '').toLowerCase().includes(q)) return true;
    if ((n.subtitle || '').toLowerCase().includes(q)) return true;
    if ((n.badge || '').toLowerCase().includes(q)) return true;
    if ((n.refId || '').toLowerCase().includes(q)) return true;
    if (n.metrics) {
      for (const v of Object.values(n.metrics)) {
        if (String(v).toLowerCase().includes(q)) return true;
      }
    }
    return false;
  }

  function getFilteredGraph() {
    const rawNodes = state.snapshot.graph.nodes;
    const rawEdges = state.snapshot.graph.edges;

    // Step 1: Filter by offline, self, system sounds, legacy wrappers, hidden, and flow.
    // Pinned nodes ALWAYS stay visible across ALL filtering!
    let allowed = new Set();
    const wireRevealSet = new Set();
    const wFilter = state.wireDragFilter;
    for (const n of rawNodes) {
      const isAsioSplitPinned = n.category === 'ASIO' && (state.pinnedNodeIds.has(`${n.id}::IN`) || state.pinnedNodeIds.has(`${n.id}::OUT`));
      const isPinned = state.pinnedNodeIds.has(n.id) || isAsioSplitPinned;
      const isHidden = state.hiddenNodeIds.has(n.id);
      let passes = true;
      if (!isPinned) {
        if (isHidden) passes = false;
        else if (state.hideSelf && isSelfAppNode(n)) passes = false;
        else if (state.hideSystemSounds && isSystemSoundsNode(n)) passes = false;
        else if (!state.showOffline && !isNodeOnline(n) && !n.isActiveSignal) passes = false;
        else if (!state.showLegacyMap && (n.category === 'MME' || n.category === 'DirectSound' || n.category === 'MIDI')) passes = false;
        else if (!state.showAsio && n.category === 'ASIO') passes = false;
        else if (!state.showKs && n.category === 'KSTopology') passes = false;
        else if (state.flowFilter === 'Render' && n.flow === 'Capture') passes = false;
        else if (state.flowFilter === 'Capture' && n.flow === 'Render') passes = false;
        else if (state.flowFilter === 'activeSignal' && !n.isActiveSignal && n.category !== 'Plugin') passes = false;
        // Stage 0 quick filter pills (All / Live / Muted / Out / In)
        if (passes && n.category === 'App' && state.appFilter !== 'all') {
          if (state.appFilter === 'live' && !n.hasLiveAudio) passes = false;
          else if (state.appFilter === 'muted' && n.metrics?.Muted !== 'true') passes = false;
          else if (state.appFilter === 'out' && n.flow !== 'Render') passes = false;
          else if (state.appFilter === 'in' && n.flow !== 'Capture') passes = false;
        }
        // Stage 1 quick filter pills (All / WASAPI / ASIO / MME / DS / MIDI)
        if (passes && n.layer === 1 && state.apiFilter !== 'all') {
          if (state.apiFilter === 'wasapi' && n.category !== 'WASAPI') passes = false;
          else if (state.apiFilter === 'asio' && n.category !== 'ASIO') passes = false;
          else if (state.apiFilter === 'mme' && n.category !== 'MME') passes = false;
          else if (state.apiFilter === 'ds' && n.category !== 'DirectSound') passes = false;
          else if (state.apiFilter === 'midi' && n.category !== 'MIDI') passes = false;
        }
        // Stage 2 quick filter pills (All / Live / Open / Out / In / Default / Issues / Muted)
        if (passes && n.layer === 2 && state.epFilter !== 'all') {
          if (state.epFilter === 'live' && !n.hasLiveAudio) passes = false;
          else if (state.epFilter === 'open' && !n.isActiveSignal) passes = false;
          else if (state.epFilter === 'out' && n.flow !== 'Render') passes = false;
          else if (state.epFilter === 'in' && n.flow !== 'Capture') passes = false;
          else if (state.epFilter === 'default' && n.metrics?.IsDefaultDevice !== 'true' && n.metrics?.IsDefaultComms !== 'true') passes = false;
          else if (state.epFilter === 'issues' && !n.healthLevel) passes = false;
          else if (state.epFilter === 'muted' && n.metrics?.Muted !== 'true') passes = false;
        }
        // Stage 3 quick filter pills (All / APO / Router / Plugin / Live / Bypass / Issues)
        if (passes && n.layer === 3 && state.stage3Filter !== 'all') {
          if (state.stage3Filter === 'apo' && n.category !== 'APO') passes = false;
          else if (state.stage3Filter === 'router' && n.category !== 'RouterBus') passes = false;
          else if (state.stage3Filter === 'plugin' && n.category !== 'Plugin') passes = false;
          else if (state.stage3Filter === 'live' && !n.hasLiveAudio) passes = false;
          else if (state.stage3Filter === 'bypass' && n.metrics?.Bypassed !== 'true' && n.metrics?.Muted !== 'true') passes = false;
          else if (state.stage3Filter === 'issues' && !n.healthLevel) passes = false;
        }
        // Stage 4 quick filter pills (All / Live / HW Vol / HW Mute / Jacks / Virtual / Offline)
        if (passes && n.layer === 4 && state.stage4Filter !== 'all') {
          if (state.stage4Filter === 'live' && !n.hasLiveAudio) passes = false;
          else if (state.stage4Filter === 'hwvol' && !n.metrics?.HwVol) passes = false;
          else if (state.stage4Filter === 'muted' && n.metrics?.HwMute !== 'true') passes = false;
          else if (state.stage4Filter === 'jack' && !(Number(n.metrics?.JackCount || 0) > 0)) passes = false;
          else if (state.stage4Filter === 'virt' && n.metrics?.IsVirtual !== 'true') passes = false;
          else if (state.stage4Filter === 'off' && n.state === 'Active') passes = false;
        }
        // Stage 5 quick filter pills (All / Active / Virtual / Bluetooth / Sleep / Issues)
        if (passes && n.layer === 5 && state.stage5Filter !== 'all') {
          if (state.stage5Filter === 'act' && n.state !== 'Active' && n.state !== 'Virtual') passes = false;
          else if (state.stage5Filter === 'virt' && n.badge !== 'VIRTUAL') passes = false;
          else if (state.stage5Filter === 'bt' && n.badge !== 'BTHENUM') passes = false;
          else if (state.stage5Filter === 'sleep' && !(Number(n.metrics?.PowerIdleSec || 0) > 0)) passes = false;
          else if (state.stage5Filter === 'err' && !n.healthLevel) passes = false;
        }
        // Stage 6 quick filter pills (All / Active / Virtual / Bluetooth / Jacks / Offline)
        if (passes && n.layer === 6 && state.stage6Filter !== 'all') {
          if (state.stage6Filter === 'act' && n.state !== 'Active' && n.state !== 'Virtual') passes = false;
          else if (state.stage6Filter === 'virt' && !(n.badge || '').includes('VIRT')) passes = false;
          else if (state.stage6Filter === 'bt' && !(n.badge || '').includes('BT')) passes = false;
          else if (state.stage6Filter === 'jack' && !n.metrics?.Jacks) passes = false;
          else if (state.stage6Filter === 'off' && (n.state === 'Active' || n.state === 'Virtual')) passes = false;
        }
      }
      if (passes) {
        allowed.add(n.id);
      } else if (wFilter && isNodeOnline(n) && isWireTargetCompatible(wFilter.fromNodeId, wFilter.fromDir, n.id, n)) {
        // Temporarily reveal compatible nodes hidden by filters so VST/DSP wiring always works!
        allowed.add(n.id);
        wireRevealSet.add(n.id);
      }
    }

    // Remove orphaned WASAPI hub nodes whose apps were all hidden by self/system sounds/filter
    if (state.hideSelf || state.hideSystemSounds) {
      const nodeById = new Map(rawNodes.map(n => [n.id, n]));
      for (const id of [...allowed]) {
        const n = nodeById.get(id);
        if (!n || n.category !== 'WASAPI') continue;
        const hasVisibleApp = rawEdges.some(e =>
          (e.toId === id && allowed.has(e.fromId) && nodeById.get(e.fromId)?.category === 'App') ||
          (e.fromId === id && allowed.has(e.toId) && nodeById.get(e.toId)?.category === 'App')
        );
        if (!hasVisibleApp) allowed.delete(id);
      }
    }

    // In Active Signal Only mode, keep ASIO nodes ONLY if they are genuinely active (never pull inactive ASIO drivers just because Voicemeeter is open!)
    if (state.showAsio && state.flowFilter === 'activeSignal') {
      const nodeById = new Map(rawNodes.map(n => [n.id, n]));
      for (const n of rawNodes) {
        if (n.category === 'ASIO' && n.isActiveSignal) allowed.add(n.id);
      }
      // Also keep any plugin node explicitly wired to an ASIO node
      for (const e of rawEdges) {
        if ((e.kind === 'PluginIn' || e.kind === 'PluginOut') && nodeById.get(e.fromId)?.category === 'ASIO' && allowed.has(e.toId))
          allowed.add(e.fromId);
        if ((e.kind === 'PluginIn' || e.kind === 'PluginOut') && nodeById.get(e.toId)?.category === 'ASIO' && allowed.has(e.fromId))
          allowed.add(e.toId);
      }
    }

    // If user explicitly enabled Show KS Devices in Active Signal Only mode, keep KS devices connected to any active endpoint/driver/router
    if (state.showKs && state.flowFilter === 'activeSignal') {
      const nodeById = new Map(rawNodes.map(n => [n.id, n]));
      const extraKsIds = new Set();
      for (const e of rawEdges) {
        const fNode = nodeById.get(e.fromId);
        const tNode = nodeById.get(e.toId);
        if (fNode?.category === 'KSTopology' && allowed.has(e.toId) && fNode.isActiveSignal) extraKsIds.add(e.fromId);
        if (tNode?.category === 'KSTopology' && allowed.has(e.fromId) && tNode.isActiveSignal) extraKsIds.add(e.toId);
      }
      for (const id of extraKsIds) allowed.add(id);
    }

    // If user explicitly enabled Loaded MME / DS Links, add ONLY the MME/DS nodes referenced by already-allowed App nodes
    // (never pull excluded Self or inactive App nodes back into the graph!).
    if (state.showLoadedApiLinks && state.showLegacyMap && state.flowFilter === 'activeSignal') {
      const nodeById = new Map(rawNodes.map(n => [n.id, n]));
      const extraLegacyIds = new Set();
      for (const e of rawEdges) {
        if (e.kind !== 'LoadedApiRef') continue;
        const fromNode = nodeById.get(e.fromId);
        const toNode = nodeById.get(e.toId);
        if (allowed.has(e.fromId) && toNode && (toNode.category === 'MME' || toNode.category === 'DirectSound'))
          extraLegacyIds.add(e.toId);
        if (allowed.has(e.toId) && fromNode && (fromNode.category === 'MME' || fromNode.category === 'DirectSound'))
          extraLegacyIds.add(e.fromId);
      }
      for (const id of extraLegacyIds) allowed.add(id);
    }

    // Step 2: If search query active, keep matching nodes + their full connected paths (plus pinned & wire-revealed nodes!)
    if (state.search) {
      const adj = buildAdjacency(rawEdges);
      const keep = new Set();
      for (const n of rawNodes) {
        if (!allowed.has(n.id)) continue;
        if (state.pinnedNodeIds.has(n.id) || wireRevealSet.has(n.id) || (wFilter && n.id === wFilter.fromNodeId)) {
          keep.add(n.id);
          continue;
        }
        if (matchesSearch(n)) {
          for (const cid of getConnectedSubgraph(n.id, adj)) {
            if (allowed.has(cid)) keep.add(cid);
          }
        }
      }
      allowed = keep;
    }

    let nodes = rawNodes.filter(n => allowed.has(n.id)).map(n => wireRevealSet.has(n.id) ? { ...n, _revealedForWire: true } : n);
    let edges = rawEdges.filter(e => {
      if (!allowed.has(e.fromId) || !allowed.has(e.toId)) return false;
      if (!state.showLoadedApiLinks && e.kind === 'LoadedApiRef') return false;
      if (!state.showRouterBridges && (e.kind === 'RouterInternalBridge' || e.kind === 'RouterInternalReturn')) return false;
      return true;
    });

    // Merge multiple sessions of the SAME application (by PID or System Sounds) into ONE clean App card.
    // Only run when groupApps (Group by Device) is OFF so multi-endpoint PIDs aren't silently dropped from other endpoints!
    if (state.groupByApp && !state.groupApps) {
      const pidGroups = new Map();
      const nodeToPidKey = new Map();
      const keptNodes = [];
      for (const n of nodes) {
        if (n.category !== 'App') { keptNodes.push(n); continue; }
        const pid = n.metrics?.PID || '0';
        const pKey = (pid === '0' || isSystemSoundsNode(n)) ? 'apppid:SYSTEM' : `apppid:${pid}`;
        if (!pidGroups.has(pKey)) pidGroups.set(pKey, []);
        pidGroups.get(pKey).push(n);
        nodeToPidKey.set(n.id, pKey);
      }

      for (const [pKey, list] of pidGroups.entries()) {
        if (list.length === 1) {
          nodeToPidKey.delete(list[0].id);
          keptNodes.push(list[0]);
          continue;
        }
        const sorted = [...list].sort((a, b) => (b.peakLevel || 0) - (a.peakLevel || 0) || (b.isActiveSignal ? 1 : 0) - (a.isActiveSignal ? 1 : 0));
        const primary = sorted[0];
        const anyLive = list.some(x => x.hasLiveAudio);
        const anyActive = list.some(x => x.isActiveSignal);
        const allMuted = list.every(x => x.metrics?.Muted === 'true');
        const mutedCnt = list.filter(x => x.metrics?.Muted === 'true').length;
        const maxPeak = Math.max(0, ...list.map(x => x.peakLevel || 0));
        const flows = new Set(list.map(x => x.flow));
        const mergedFlow = flows.size > 1 ? 'Bidirectional' : primary.flow;
        const mergedIssues = [...new Set(list.flatMap(x => x.healthIssues || []))];
        const mergedHealth = list.some(x => x.healthLevel === 'error') ? 'error'
          : (list.some(x => x.healthLevel === 'warn') ? 'warn' : '');
        const legacyAll = [...new Set(list.flatMap(x => (x.metrics?.LoadedDLLs || '').split(',').map(a => a.trim()).filter(Boolean)))].sort().join(', ');
        const memberSessions = list.map(x => state.snapshot?.sessions?.find(s => s.key === x.refId)).filter(Boolean);
        const volNote = allMuted ? 'All Muted' : (mutedCnt > 0 ? `${mutedCnt} muted` : `${list.length} endpoints`);
        const isSelfGrp = list.every(x => x.metrics?.IsSelf === 'true');
        const mergedBadge = isSelfGrp ? 'SELF'
          : (allMuted ? 'MUTED'
          : (anyLive ? 'LIVE'
          : (anyActive ? 'OPEN' : `${list.length} EP`)));
        keptNodes.push({
          ...primary,
          id: pKey,
          flow: mergedFlow,
          badge: mergedBadge,
          isActiveSignal: anyActive,
          hasLiveAudio: anyLive,
          peakLevel: maxPeak,
          healthLevel: mergedHealth,
          healthIssues: mergedIssues,
          _memberIds: list.map(x => x.id),
          _memberSessions: memberSessions,
          _memberNodes: sorted,
          subtitle: `PID ${primary.metrics?.PID || '0'} · ${volNote} · WASAPI`,
          metrics: {
            ...primary.metrics,
            APIs: 'WASAPI',
            LoadedDLLs: legacyAll,
            Muted: allMuted ? 'true' : 'false',
            Sessions: String(list.length)
          }
        });
      }

      const remapped = new Map();
      for (const e of edges) {
        const fid = nodeToPidKey.get(e.fromId) || e.fromId;
        const tid = nodeToPidKey.get(e.toId) || e.toId;
        if (fid === tid) continue;
        const rk = `${fid}->${tid}|${e.kind}`;
        if (!remapped.has(rk)) remapped.set(rk, { ...e, id: rk, fromId: fid, toId: tid });
        else {
          const ex = remapped.get(rk);
          if (e.isActiveSignal) ex.isActiveSignal = true;
          if (e.hasLiveAudio) ex.hasLiveAudio = true;
        }
      }
      nodes = keptNodes;
      edges = [...remapped.values()];
    }

    // Optional Voicemeeter-style Compact App Stack: group multiple App sessions sharing the same endpoint & flow
    if (state.groupApps) {
      const appGroups = new Map();
      const appToGroup = new Map();
      const keptNodes = [];
      for (const n of nodes) {
        if (n.category !== 'App') { keptNodes.push(n); continue; }
        const sess = state.snapshot.sessions.find(x => x.key === n.refId);
        if (!sess) { keptNodes.push(n); continue; }
        const gKey = `appgroup:${n.flow}:${sess.endpointId}`;
        if (!appGroups.has(gKey)) {
          appGroups.set(gKey, {
            id: gKey,
            epId: sess.endpointId,
            epName: sess.endpointName,
            flow: n.flow,
            apps: []
          });
        }
        appGroups.get(gKey).apps.push({ node: n, sess });
        appToGroup.set(n.id, gKey);
      }

      for (const grp of appGroups.values()) {
        // Deduplicate multiple sessions of the same PID inside one endpoint group card
        const dedupByPid = new Map();
        for (const entry of grp.apps) {
          const pk = (entry.sess.isSystemSounds || entry.sess.processId === 0) ? 'SYS' : `P${entry.sess.processId}`;
          const prev = dedupByPid.get(pk);
          if (!prev || entry.node.peakLevel > prev.node.peakLevel || (entry.node.isActiveSignal && !prev.node.isActiveSignal))
            dedupByPid.set(pk, entry);
        }
        grp.apps = [...dedupByPid.values()];
        if (grp.apps.length <= 1) {
          const single = grp.apps[0].node;
          appToGroup.delete(single.id);
          keptNodes.push(single);
          continue;
        }
        const anyLive = grp.apps.some(a => a.node.hasLiveAudio);
        const anyActive = grp.apps.some(a => a.node.isActiveSignal);
        const maxPeak = Math.max(0, ...grp.apps.map(a => a.node.peakLevel || 0));
        const grpIssues = [...new Set(grp.apps.flatMap(a => a.node.healthIssues || []))];
        const grpHealth = grp.apps.some(a => a.node.healthLevel === 'error') ? 'error'
          : (grp.apps.some(a => a.node.healthLevel === 'warn') ? 'warn' : '');
        const epShort = grp.epName.replace(/\s*\([^)]+\)\s*$/, '').trim();
        keptNodes.push({
          id: grp.id,
          layer: 0,
          layerName: 'Applications',
          category: 'AppGroup',
          flow: grp.flow,
          title: `${grp.apps.length} Apps ${grp.flow === 'Capture' ? '←' : '→'} ${epShort}`,
          subtitle: `${grp.epName} · WASAPI`,
          badge: anyLive ? 'LIVE' : `${grp.apps.length} APPS`,
          State: anyActive ? 'Active' : 'Inactive',
          state: anyActive ? 'Active' : 'Inactive',
          isActiveSignal: anyActive,
          hasLiveAudio: anyLive,
          peakLevel: maxPeak,
          healthLevel: grpHealth,
          healthIssues: grpIssues,
          refType: 'Endpoint',
          refId: grp.epId,
          _groupedApps: grp.apps,
          _memberIds: grp.apps.map(a => a.node.id),
          metrics: { Apps: String(grp.apps.length), Endpoint: grp.epName, APIs: 'WASAPI' }
        });
      }

      const remappedEdges = new Map();
      for (const e of edges) {
        const origF = e._origFromId || e.fromId;
        const origT = e._origToId || e.toId;
        const fid = appToGroup.get(e.fromId) || e.fromId;
        const tid = appToGroup.get(e.toId) || e.toId;
        if (fid === tid) continue;
        // Preserve per-row origin/target ID so wires attach EXACTLY to each individual row inside the group!
        const rk = `${origF}->${origT}|${e.kind}`;
        if (!remappedEdges.has(rk)) {
          remappedEdges.set(rk, { ...e, id: rk, fromId: fid, toId: tid, _origFromId: origF, _origToId: origT });
        } else {
          const ex = remappedEdges.get(rk);
          if (e.isActiveSignal) ex.isActiveSignal = true;
          if (e.hasLiveAudio) ex.hasLiveAudio = true;
        }
      }
      nodes = keptNodes;
      edges = [...remappedEdges.values()];
    }

    // Group repeated device/driver/BT/KS/API nodes within each stage into clean minimalist cards
    if (state.groupDevices) {
      const stripParens = (t) => {
        const s = (t || '').trim();
        const m = s.match(/\(([^)]+)\)\s*$/);
        return m ? m[1].trim() : s;
      };
      const getGroupSpec = (n) => {
        if (n.category === 'App' || n.category === 'AppGroup' || n.category === 'Plugin' || n.category === 'RouterBus')
          return null;
        if (n.layer === 1 && (n.category === 'MME' || n.category === 'DirectSound' || n.category === 'WASAPI')) {
          const epHint = (n.subtitle || '').split('·')[0].trim();
          const family = epHint.replace(/^(Voicemeeter\s+(In\s*\d+|Out\s*[AB]\d+|Input|AUX Input|VAIO3 Input))/i, 'Voicemeeter VAIO')
            .replace(/^(CABLE\s+(In 16ch|Input|Output))/i, 'VB-Audio Virtual Cable')
            .trim();
          if (!family) return null;
          return { key: `dg:1:${n.flow}:${family}`, layer: 1, title: family, sub: `${n.flow} APIs`, flow: n.flow };
        }
        if (n.layer === 2 && (n.category === 'EndpointRender' || n.category === 'EndpointCapture')) {
          const epObj = state.snapshot.endpoints.find(e => e.id === n.refId);
          const hwKey = epObj?.topology?.hardwareDeviceId || epObj?.interfaceName || stripParens(n.title);
          if (!hwKey || hwKey.length < 3) return null;
          const drvLabel = epObj?.interfaceName || stripParens(n.title);
          // Only group families that actually have multiple endpoints (single unique device stays ungrouped!)
          return { key: `dg:2:${n.flow}:${hwKey}`, layer: 2, title: drvLabel, sub: `${n.flow} Endpoints`, flow: n.flow };
        }
        if (n.layer === 4 && n.category === 'KSTopology') {
          const hw = n.metrics?.HardwareId || '';
          if (!hw) return null;
          const epObj = state.snapshot.endpoints.find(e => e.id === n.refId);
          const drvObj = state.snapshot.kernelDevices.find(k => k.instanceId.toUpperCase() === hw.toUpperCase());
          const friendlyCodec = drvObj?.friendlyName || epObj?.interfaceName || '';
          const shortHw = n.title.includes('Voicemeeter') ? 'Voicemeeter VAIO KS'
            : (n.title.includes('CABLE') ? 'Virtual Cable KS'
            : (friendlyCodec ? `${friendlyCodec.replace(/\s*\(VB-Audio [^)]+\)$/i, '').trim()} KS` : hw.split('\\').pop()));
          return { key: `dg:4:${n.flow}:${hw}`, layer: 4, title: shortHw, sub: 'KS Topology Pins', flow: n.flow };
        }
        if ((n.layer === 5 && n.category === 'Driver') || (n.layer === 6 && n.category === 'Hardware')) {
          const titleKey = (n.title || '').trim();
          if (!titleKey) return null;
          return { key: `dg:${n.layer}:${titleKey}`, layer: n.layer, title: titleKey, sub: n.layer === 5 ? 'Drivers' : 'Hardware / BT', flow: 'Bidirectional' };
        }
        return null;
      };

      const buckets = new Map();
      const nodeToBucket = new Map();
      for (const n of nodes) {
        const spec = getGroupSpec(n);
        if (!spec) continue;
        if (!buckets.has(spec.key)) buckets.set(spec.key, { spec, items: [] });
        buckets.get(spec.key).items.push(n);
      }

      const nextNodes = [];
      const emittedKeys = new Set();
      for (const n of nodes) {
        const spec = getGroupSpec(n);
        if (!spec) { nextNodes.push(n); continue; }
        const b = buckets.get(spec.key);
        if (!b || b.items.length <= 1) { nextNodes.push(n); continue; }
        nodeToBucket.set(n.id, spec.key);
        if (emittedKeys.has(spec.key)) continue;
        emittedKeys.add(spec.key);

        const items = b.items.sort((a, b2) => (b2.hasLiveAudio ? 1 : 0) - (a.hasLiveAudio ? 1 : 0) || (b2.isActiveSignal ? 1 : 0) - (a.isActiveSignal ? 1 : 0) || a.title.localeCompare(b2.title));
        const anyLive = items.some(x => x.hasLiveAudio);
        const anyActive = items.some(x => x.isActiveSignal);
        const hasErr = items.some(x => x.healthLevel === 'error');
        const hasWarn = items.some(x => x.healthLevel === 'warn');
        const maxPeak = Math.max(0, ...items.map(x => x.peakLevel || 0));
        const primary = items[0];
        const badges = [...new Set(items.map(x => x.badge).filter(Boolean))].slice(0, 3).join(' · ');

        nextNodes.push({
          id: spec.key,
          layer: spec.layer,
          layerName: primary.layerName,
          category: 'DeviceGroup',
          flow: spec.flow,
          title: spec.title,
          subtitle: `${items.length} ${spec.sub}${badges ? ` · ${badges}` : ''}`,
          badge: `${items.length}×`,
          state: anyActive ? 'Active' : primary.state,
          isActiveSignal: anyActive,
          hasLiveAudio: anyLive,
          peakLevel: maxPeak,
          healthLevel: hasErr ? 'error' : (hasWarn ? 'warn' : ''),
          healthIssues: items.flatMap(x => x.healthIssues || []).slice(0, 8),
          refType: primary.refType,
          refId: primary.refId,
          _groupedItems: items,
          metrics: { Group: spec.title, Count: String(items.length), Types: badges }
        });
      }

      const remappedEdges = new Map();
      for (const e of edges) {
        const origF = e._origFromId || e.fromId;
        const origT = e._origToId || e.toId;
        const fid = nodeToBucket.get(e.fromId) || e.fromId;
        const tid = nodeToBucket.get(e.toId) || e.toId;
        if (fid === tid) continue;
        // Keep distinct row-level wire connections so every inner node connects to its exact row!
        const rk = `${origF}->${origT}|${e.kind}`;
        if (!remappedEdges.has(rk)) {
          remappedEdges.set(rk, { ...e, id: rk, fromId: fid, toId: tid, _origFromId: origF, _origToId: origT });
        } else {
          const ex = remappedEdges.get(rk);
          if (e.isActiveSignal) ex.isActiveSignal = true;
          if (e.hasLiveAudio) ex.hasLiveAudio = true;
          if (e.healthLevel === 'error' || (e.healthLevel === 'warn' && ex.healthLevel !== 'error'))
            ex.healthLevel = e.healthLevel;
          if (e.healthIssues?.length)
            ex.healthIssues = [...new Set([...(ex.healthIssues || []), ...e.healthIssues])].slice(0, 8);
        }
      }
      nodes = nextNodes;
      edges = [...remappedEdges.values()];
    }

    // Apply hide filter to grouped cards as well (pinned groups stay visible)
    if (state.hiddenNodeIds.size > 0) {
      const keepIds = new Set();
      nodes = nodes.filter(n => {
        if (state.pinnedNodeIds.has(n.id) || !state.hiddenNodeIds.has(n.id)) {
          keepIds.add(n.id);
          return true;
        }
        return false;
      });
      edges = edges.filter(e => keepIds.has(e.fromId) && keepIds.has(e.toId));
    }

    // Split each ASIO driver into TWO separate full-height cards:
    //   1) <Name> · IN  (Capture / Insert Send — individual #1..#N input channels, NO scroll)
    //   2) <Name> · OUT (Render  / Insert Return — individual #1..#N output channels, NO scroll)
    // Run whenever ASIO nodes exist (even if Show ASIO is off, because pinned ::IN / ::OUT cards ALWAYS stay visible!)
    if (nodes.some(n => n.category === 'ASIO')) {
      const splitNodes = [];
      const asioInIdMap = new Map();
      const asioOutIdMap = new Map();
      for (const n of nodes) {
        if (n.category !== 'ASIO') { splitNodes.push(n); continue; }
        const inNames = (n.metrics?.InChannels || '').split('|').filter(Boolean);
        const outNames = (n.metrics?.OutChannels || '').split('|').filter(Boolean);
        if (!inNames.length && !outNames.length) { splitNodes.push(n); continue; }

        const inCardId = `${n.id}::IN`;
        const outCardId = `${n.id}::OUT`;
        const basePinned = state.pinnedNodeIds.has(n.id);
        const inPinned = state.pinnedNodeIds.has(inCardId);
        const outPinned = state.pinnedNodeIds.has(outCardId);
        const inHidden = state.hiddenNodeIds.has(inCardId) && !inPinned;
        const outHidden = state.hiddenNodeIds.has(outCardId) && !outPinned;
        const onlyPinnedHalves = !basePinned && !n.isActiveSignal && !n._revealedForWire &&
          (state.flowFilter === 'activeSignal' || !state.showAsio) && (inPinned || outPinned);

        const shortAsioTitle = (n.title || '').replace(/^Voicemeeter\s+/i, 'VM ');
        const srTxt = n.metrics?.SampleRate ? `${(parseFloat(n.metrics.SampleRate) / 1000).toFixed(1).replace(/\.0$/, '')}kHz` : '';
        const bufTxt = n.metrics?.Buffer ? `${parseInt(n.metrics.Buffer, 10)}f` : '';
        const latTxt = n.metrics?.LatencyMs ? `(${n.metrics.LatencyMs})` : '';
        const stTxt = n.metrics?.SampleType || '';
        const mkSplitSub = (dirLbl, cnt) => [
          `${cnt}ch ${dirLbl}`,
          srTxt,
          [bufTxt, latTxt].filter(Boolean).join(' '),
          stTxt
        ].filter(Boolean).join(' · ');

        if (inNames.length && !inHidden && (!onlyPinnedHalves || inPinned)) {
          asioInIdMap.set(n.id, inCardId);
          splitNodes.push({
            ...n,
            id: inCardId,
            flow: 'Capture',
            title: `${shortAsioTitle} · IN`,
            subtitle: mkSplitSub('IN', inNames.length),
            badge: `IN ${inNames.length}ch`,
            _asioDir: 'in',
            _asioBaseId: n.id,
            _asioChannels: inNames
          });
        }
        if (outNames.length && !outHidden && (!onlyPinnedHalves || outPinned)) {
          asioOutIdMap.set(n.id, outCardId);
          splitNodes.push({
            ...n,
            id: outCardId,
            flow: 'Render',
            title: `${shortAsioTitle} · OUT`,
            subtitle: mkSplitSub('OUT', outNames.length),
            badge: `OUT ${outNames.length}ch`,
            _asioDir: 'out',
            _asioBaseId: n.id,
            _asioChannels: outNames
          });
        }
      }
      if (asioInIdMap.size > 0 || asioOutIdMap.size > 0) {
        const nextEdges = [];
        for (const e of edges) {
          const origF = e._origFromId || e.fromId;
          const origT = e._origToId || e.toId;
          if (asioInIdMap.has(e.toId) || asioOutIdMap.has(e.toId)) {
            let target;
            if (e.kind === 'PluginOut' && e.fromId.startsWith('plugin:')) {
              const pn = (state.snapshot?.plugins?.nodes || []).find(x => `plugin:${x.id}` === e.fromId);
              const wantsIn = (pn?.outputTargetId || '').toLowerCase().includes(':in:');
              const dirKey = wantsIn ? 'in' : 'out';
              target = wantsIn
                ? (asioInIdMap.get(e.toId) || asioOutIdMap.get(e.toId))
                : (asioOutIdMap.get(e.toId) || asioInIdMap.get(e.toId));
              if (pn && (pn.outputTargetId || '').startsWith('asio:')) {
                const outCnt = Math.max(1, Math.min(8, pn.outputChannels || 2));
                const off = Number(pn.outputChannelOffset || 0);
                const mapArr = Array.isArray(pn.outputChannelMap) ? pn.outputChannelMap : [];
                const baseAsio = e.toId;
                for (let slot = 0; slot < outCnt; slot++) {
                  const chIdx = (slot < mapArr.length && mapArr[slot] >= 0) ? mapArr[slot] : (off + slot);
                  nextEdges.push({
                    ...e,
                    id: `${e.id}::to::ch${slot}`,
                    toId: target,
                    label: `${e.label || 'Out'} · Out ${slot + 1}→#${chIdx + 1}`,
                    _origFromId: `plugin:${pn.id}:out:${slot}`,
                    _origToId: `${baseAsio}:${dirKey}:${chIdx}`
                  });
                }
                continue;
              }
            } else {
              target = e.kind === 'EndpointToApi' || e.kind === 'PluginOut'
                ? (asioOutIdMap.get(e.toId) || asioInIdMap.get(e.toId))
                : (asioInIdMap.get(e.toId) || asioOutIdMap.get(e.toId));
            }
            nextEdges.push({ ...e, id: `${e.id}::to`, toId: target, _origFromId: origF, _origToId: origT });
          } else if (asioInIdMap.has(e.fromId) || asioOutIdMap.has(e.fromId)) {
            let src;
            if (e.kind === 'PluginIn' && e.toId.startsWith('plugin:')) {
              const pn = (state.snapshot?.plugins?.nodes || []).find(x => `plugin:${x.id}` === e.toId);
              const wantsOut = (pn?.inputSourceId || '').toLowerCase().includes(':out:');
              const dirKey = wantsOut ? 'out' : 'in';
              src = wantsOut
                ? (asioOutIdMap.get(e.fromId) || asioInIdMap.get(e.fromId))
                : (asioInIdMap.get(e.fromId) || asioOutIdMap.get(e.fromId));
              if (pn && (pn.inputSourceId || '').startsWith('asio:')) {
                const inCnt = Math.max(1, Math.min(8, pn.inputChannels || 2));
                const off = Number(pn.inputChannelOffset || 0);
                const mapArr = Array.isArray(pn.inputChannelMap) ? pn.inputChannelMap : [];
                const baseAsio = e.fromId;
                for (let slot = 0; slot < inCnt; slot++) {
                  const chIdx = (slot < mapArr.length && mapArr[slot] >= 0) ? mapArr[slot] : (off + slot);
                  nextEdges.push({
                    ...e,
                    id: `${e.id}::fr::ch${slot}`,
                    fromId: src,
                    label: `${e.label || 'In'} · #${chIdx + 1}→In ${slot + 1}`,
                    _origFromId: `${baseAsio}:${dirKey}:${chIdx}`,
                    _origToId: `plugin:${pn.id}:in:${slot}`
                  });
                }
                continue;
              }
            } else {
              src = e.kind === 'EndpointToApi'
                ? (asioInIdMap.get(e.fromId) || asioOutIdMap.get(e.fromId))
                : (asioOutIdMap.get(e.fromId) || asioInIdMap.get(e.fromId));
            }
            if (e.kind === 'AsioToDriver') {
              const inC = asioInIdMap.get(e.fromId);
              const outC = asioOutIdMap.get(e.fromId);
              if (inC) nextEdges.push({ ...e, id: `${e.id}::in`, fromId: inC, _origFromId: origF, _origToId: origT });
              if (outC) nextEdges.push({ ...e, id: `${e.id}::out`, fromId: outC, _origFromId: origF, _origToId: origT });
            } else {
              nextEdges.push({ ...e, id: `${e.id}::fr`, fromId: src, _origFromId: origF, _origToId: origT });
            }
          } else {
            nextEdges.push(e);
          }
        }
        nodes = splitNodes;
        edges = nextEdges;
      }
    }

    // Normalize non-ASIO plugin wires so they anchor accurately to the plugin's L pin instead of card center
    edges = edges.map(e => {
      if (e.kind === 'PluginIn' && !e._origToId && e.toId.startsWith('plugin:') && !e.toId.includes(':in:')) {
        return { ...e, _origFromId: e._origFromId || e.fromId, _origToId: `${e.toId}:in:0` };
      }
      if (e.kind === 'PluginOut' && !e._origFromId && e.fromId.startsWith('plugin:') && !e.fromId.includes(':out:')) {
        return { ...e, _origFromId: `${e.fromId}:out:0`, _origToId: e._origToId || e.toId };
      }
      return e;
    });

    return { nodes, edges };
  }

  // Helper: only treat Active endpoints NOT locked exclusively (or known 0x8889000A loopback-busy) as working for VST WASAPI
  function isEndpointWorking(ep) {
    if (!ep || ep.state !== 'Active' || ep.isExclusiveInUse) return false;
    const busy = state.snapshot?.plugins?.busyEndpointIds || [];
    if (busy.length && busy.some(id => id.toLowerCase() === (ep.id || '').toLowerCase())) return false;
    return true;
  }

  // Exact multi-API VST / DSP wiring compatibility check (WASAPI, MME, DirectSound, KS, native IASIO Insert & Virtual, and serial plugin chaining)
  function isWireTargetCompatible(fromId, fromDir, candId, candNode) {
    if (!fromId || !candId || fromId === candId || !candNode) return false;
    const fromIsApp = fromId.startsWith('app:') || fromId.startsWith('apppid:');
    const fromIsPlugin = fromId.startsWith('plugin:');
    const candIsPlugin = candNode.category === 'Plugin' || candId.startsWith('plugin:');
    const mappedEp = candNode.metrics?.MappedEndpointId || '';
    const epLookup = (id) => id ? state.snapshot?.endpoints?.find(e => e.id === id) : null;
    const isEpWorking = (id) => isEndpointWorking(epLookup(id));

    const isEp = (candNode.category === 'EndpointRender' || candNode.category === 'EndpointCapture' || candId.startsWith('ep:')) &&
      isEpWorking(candId.startsWith('ep:') ? candId.slice(3) : candNode.refId);
    const isRenderEp = (candNode.category === 'EndpointRender' || candId.startsWith('ep:{0.0.0')) &&
      isEpWorking(candId.startsWith('ep:') ? candId.slice(3) : candNode.refId);
    const isCaptureEp = (candNode.category === 'EndpointCapture' || candId.startsWith('ep:{0.0.1')) &&
      isEpWorking(candId.startsWith('ep:') ? candId.slice(3) : candNode.refId);
    if (fromIsApp) {
      const fromAppNode = state._mapNodesById?.get(fromId) || state.snapshot?.graph?.nodes?.find(n => n.id === fromId);
      if (!fromAppNode || fromAppNode.metrics?.PID === '0') return false;
      if (fromAppNode.flow === 'Capture') return isCaptureEp;
      return isRenderEp;
    }
    const ksEpId = candId.startsWith('ks:') ? candId.slice(3) : '';
    const isKsRender = candNode.category === 'KSTopology' && candId.startsWith('ks:{0.0.0') && isEpWorking(ksEpId);
    const isKsAny = candNode.category === 'KSTopology' && candId.startsWith('ks:') && isEpWorking(ksEpId);
    const isMmeRender = candNode.category === 'MME' && candId.startsWith('mme:out:') && isEpWorking(mappedEp);
    const isMmeAny = candNode.category === 'MME' && isEpWorking(mappedEp);
    const isDsRender = candNode.category === 'DirectSound' && candId.startsWith('ds:out:') && isEpWorking(mappedEp);
    const isDsAny = candNode.category === 'DirectSound' && isEpWorking(mappedEp);

    // Native exclusive IASIO host supports ALL probed x64 ASIO drivers (including Voicemeeter Insert 22ch & Potato Insert 34ch!)
    const isAsioNode = candNode.category === 'ASIO' || candId.startsWith('asio:');
    const hasAsioCh = !!(candNode.metrics?.InChannels || candNode.metrics?.OutChannels || (candNode._asioChannels || []).length > 0);
    const asioDrvOk = isAsioNode && (hasAsioCh || !!mappedEp || !!candNode.metrics?.MappedCaptureEndpointId);
    const isAsioInCh = candId.startsWith('asio:') && candId.includes(':in:');
    const isAsioOutCh = candId.startsWith('asio:') && candId.includes(':out:');
    const asioDir = candNode._asioDir || null;
    const isAsioRenderOk = asioDrvOk && (!asioDir || asioDir === 'out');
    const isAsioInOk = asioDrvOk && (!asioDir || asioDir === 'in' || !!mappedEp);
    const isAsioChInOk = isAsioInCh && asioDrvOk;
    const isAsioChOutOk = isAsioOutCh && asioDrvOk;
    if (fromIsPlugin) {
      let wouldCycle = false;
      if (candIsPlugin) {
        const fromBase = fromId.replace(/:(in|out):\d+$/i, '');
        const candBase = candId.replace(/:(in|out):\d+$/i, '');
        const pNodes = state.snapshot?.plugins?.nodes || [];
        const byPlugId = new Map(pNodes.map(x => [`plugin:${x.id}`, x]));
        const seen = new Set();
        let cur = fromDir === 'in' ? fromBase : candBase;
        const target = fromDir === 'in' ? candBase : fromBase;
        while (cur && !seen.has(cur)) {
          seen.add(cur);
          if (cur === target) { wouldCycle = true; break; }
          cur = (byPlugId.get(cur)?.outputTargetId || '').replace(/:(in|out):\d+$/i, '');
        }
      }
      if (wouldCycle) return false;
      if (fromDir === 'in') {
        return isEp || isKsAny || isMmeAny || isDsAny || isAsioInOk || isAsioChInOk || isAsioChOutOk || candIsPlugin;
      } else {
        return isRenderEp || isKsRender || isMmeRender || isDsRender || isAsioRenderOk || isAsioChOutOk || candIsPlugin;
      }
    }
    return candIsPlugin;
  }

  function buildAdjacency(edges) {
    const fwd = new Map();
    const rev = new Map();
    for (const e of edges) {
      if (!fwd.has(e.fromId)) fwd.set(e.fromId, []);
      fwd.get(e.fromId).push(e.toId);
      if (!rev.has(e.toId)) rev.set(e.toId, []);
      rev.get(e.toId).push(e.fromId);
    }
    return { fwd, rev };
  }

  function getConnectedSubgraph(startId, adj) {
    const visited = new Set([startId]);
    // Forward BFS
    const q1 = [startId];
    while (q1.length) {
      const cur = q1.shift();
      for (const nxt of (adj.fwd.get(cur) || [])) {
        if (!visited.has(nxt)) { visited.add(nxt); q1.push(nxt); }
      }
    }
    // Backward BFS
    const q2 = [startId];
    while (q2.length) {
      const cur = q2.shift();
      for (const prv of (adj.rev.get(cur) || [])) {
        if (!visited.has(prv)) { visited.add(prv); q2.push(prv); }
      }
    }
    return visited;
  }

  function renderRoutingMap() {
    const { nodes, edges } = getFilteredGraph();
    if (mapStats) {
      const liveCnt = nodes.filter(n => n.hasLiveAudio).length;
      mapStats.textContent = `${nodes.length} nodes · ${edges.length} links${liveCnt ? ` · ${liveCnt} live` : ''}`;
    }
    if (emptyMapOverlay) {
      emptyMapOverlay.style.display = nodes.length === 0 ? 'flex' : 'none';
    }

    // Fast GPU-friendly incremental patch: if topology & selection didn't change,
    // update ONLY live meter widths, badges & active-signal classes without rebuilding 300+ DOM cards & SVG paths!
    const selNodeObj = state.selectedNodeId ? nodes.find(x => x.id === state.selectedNodeId) : null;
    const activeSelEl = document.activeElement;
    const selectFocusedInMap = activeSelEl && activeSelEl.tagName === 'SELECT' && nodesLayer.contains(activeSelEl);
    const epLiveSig = (ep) => ep ? `${ep.id}:${ep.disableSysFx ? 1 : 0}${ep.allowExclusiveMode ? 1 : 0}${ep.exclusiveModePriority ? 1 : 0}${ep.isExclusiveInUse ? 1 : 0}${ep.isDefaultConsole ? 1 : 0}${ep.isDefaultMultimedia ? 1 : 0}${ep.isDefaultCommunications ? 1 : 0}${ep.listenEnabled ? 1 : 0}:${ep.listenTargetEndpointId || ''}:${ep.listenOnBattery ? 1 : 0}${ep.micAgcEnabled === true ? 1 : (ep.micAgcEnabled === false ? 0 : 'x')}${ep.micLoudnessEnabled === true ? 1 : (ep.micLoudnessEnabled === false ? 0 : 'x')}${ep.volume?.isMuted ? 1 : 0}:${Math.round((ep.volume?.masterScalar ?? 0) * 100)}` : '';
    const epDigestAll = (state.snapshot?.endpoints || []).map(epLiveSig).join(';');
    const sessDigestAll = (state.snapshot?.sessions || []).map(ss => `${ss.key}:${ss.state}:${ss.isMuted ? 1 : 0}:${Math.round((ss.volumeScalar ?? 0) * 100)}:${ss.persistedOutputEndpointId || ''}:${ss.persistedInputEndpointId || ''}:${ss.routePendingRestart ? 1 : 0}`).join(';');
    const selDigest = selNodeObj ? `${selNodeObj.metrics?.Muted}|${selNodeObj.metrics?.AllowExclusive}|${selNodeObj.metrics?.ExclusiveInUse}|${selNodeObj.metrics?.SysFx}|${selNodeObj.metrics?.IsDefaultDevice}|${selNodeObj.metrics?.IsDefaultComms}|${selNodeObj.healthLevel || ''}|${epDigestAll}|${selNodeObj.category === 'App' || selNodeObj.category === 'AppGroup' ? sessDigestAll : ''}` : epDigestAll;
    const multiSig = [...state.selectedMultiIds].sort().join(',');
    const pinSig = [...state.pinnedNodeIds].sort().join(',');
    const hidSig = [...state.hiddenNodeIds].sort().join(',');
    const ordSig = Object.entries(state.nodeOrder || {}).sort((a, b) => a[0].localeCompare(b[0])).map(([k, v]) => `${k}=${v}`).join(',');
    const wfSig = state.wireDragFilter ? `${state.wireDragFilter.fromNodeId}:${state.wireDragFilter.fromDir}` : '';
    const expAsioSig = [...state.expandedAsioIds].sort().join(',');
    const vmInsSig = (state.snapshot?.virtualRouters || []).map(r =>
      `${r.processId}:${r.postFxInsert ? 1 : 0}:${(r.insertChannels || []).map(b => b ? '1' : '0').join('')}:${(r.buses || []).map(b => `${b.busId}${b.isMuted ? 'M' : ''}${b.gainDb}${b.isEqOn ? 'E' : ''}${b.isMono ? 'N' : ''}${b.busMode || ''}`).join(',')}`
    ).join('|');
    const rtStates = state.snapshot?.plugins?.runtimeStates || {};
    const plugSig = (state.snapshot?.plugins?.nodes || []).map(p => {
      const rt = rtStates[p.id] || {};
      return `${p.id}:${p.bypassed ? 1 : 0}${p.enabled ? 1 : 0}:${p.gainDb}:${rt.isRunning ? 1 : 0}:${rt.status || ''}:${rt.xruns || 0}:${Math.round(rt.cpuPct || 0)}:${(rt.error || '').slice(0, 24)}:${p.inputChannels || 2}x${p.outputChannels || 2}:${rt.numInputs || 0}x${rt.numOutputs || 0}:${(p.inputChannelMap || []).join('.')}:${(p.outputChannelMap || []).join('.')}:${p.inputChannelOffset || 0}-${p.outputChannelOffset || 0}:${p.swapInputLR ? 1 : 0}${p.swapOutputLR ? 1 : 0}${p.monoSumInput ? 1 : 0}${p.invertPhaseL ? 1 : 0}${p.invertPhaseR ? 1 : 0}${p.dcBlockEnabled ? 1 : 0}${p.softClipEnabled !== false ? 1 : 0}:${p.inputSourceId || ''}>${p.outputTargetId || ''}`;
    }).join(';');
    const layoutSig = `${state.selectedNodeId || ''}|${state.selectedGroupItemId || ''}|${selDigest}|${multiSig}|${pinSig}|${hidSig}|${expAsioSig}|${vmInsSig}|${ordSig}|${wfSig}|${plugSig}|${state.openDefMenuEpId || ''}|${state.appFilter}|${state.apiFilter}|${state.epFilter}|${state.stage3Filter}|${state.stage4Filter}|${state.stage5Filter}|${state.stage6Filter}|${state.autoAlign ? 1 : 0}|${state.soloSessionBackup?.soloKey || ''}|${state.groupApps}|${state.groupByApp}|${state.groupDevices}|${state.hideSystemSounds}|${state.snapshot?.plugins?.enabled ? 1 : 0}|${nodes.map(n => `${n.id}:${n.healthLevel || ''}:${n._groupedItems?.length || 0}:${n._asioChannels?.length || 0}:${n._revealedForWire ? 1 : 0}:${n.metrics?.PeakR !== undefined ? 2 : 1}:${n.category === 'KSTopology' ? `${n.metrics?.HwMute || ''}:${n.metrics?.HwVol || ''}:${n.metrics?.JackConnected || ''}` : ''}:${n.category === 'Driver' ? `${n.metrics?.PowerIdleSec || ''}:${n.metrics?.InternalSR || ''}:${n.metrics?.ConnEps || ''}:${n.metrics?.BtBattery || ''}` : ''}`).join(',')}|${edges.map(e => `${e.id}:${e.healthLevel || ''}`).join(',')}`;
    // Cap nodeLabelsCache so long sessions stay lean
    const labelKeys = Object.keys(state.nodeLabelsCache);
    if (labelKeys.length > 250) {
      const nextCache = {};
      for (const id of state.pinnedNodeIds) if (state.nodeLabelsCache[id]) nextCache[id] = state.nodeLabelsCache[id];
      for (const id of state.hiddenNodeIds) if (state.nodeLabelsCache[id]) nextCache[id] = state.nodeLabelsCache[id];
      state.nodeLabelsCache = nextCache;
    }
    if ((state._lastMapSig === layoutSig || selectFocusedInMap) && nodesLayer.children.length === nodes.length) {
      // Prune stale multi-selected IDs & cap openDetails size so Sets stay bounded across long sessions
    const liveIds = new Set(nodes.map(x => x.id));
    for (const mid of state.selectedMultiIds) {
      if (!liveIds.has(mid) && !state.snapshot.graph.nodes.some(x => x.id === mid))
        state.selectedMultiIds.delete(mid);
    }
    if (state.openDetails.size > 250) {
      const keep = [...state.openDetails].slice(-180);
      state.openDetails = new Set(keep);
    }
    state._mapNodesById = new Map(nodes.map(x => [x.id, x]));
      state._mapEdgesById = new Map(edges.map(x => [x.id, x]));
      const nodeElById = new Map();
      for (const el of nodesLayer.children) {
        if (el.dataset?.id) nodeElById.set(el.dataset.id, el);
      }
      for (const n of nodes) {
        const el = nodeElById.get(n.id);
        if (!el) continue;
        el.classList.toggle('live-audio', !!n.hasLiveAudio);
        el.classList.toggle('active-signal', !n.hasLiveAudio && !!n.isActiveSignal);
        el.classList.toggle('health-warn', n.healthLevel === 'warn');
        el.classList.toggle('health-error', n.healthLevel === 'error');
        el.classList.toggle('multi-selected', state.selectedMultiIds.has(n.id));
        const badgeEl = el.querySelector('.node-badge');
        if (badgeEl) {
          if (badgeEl.textContent !== n.badge) badgeEl.textContent = n.badge;
          badgeEl.classList.toggle('live', !!n.hasLiveAudio);
          badgeEl.classList.toggle('stream', !n.hasLiveAudio && !!n.isActiveSignal && n.badge !== 'MUTED');
          badgeEl.classList.toggle('warn', !n.hasLiveAudio && (n.badge === 'BYPASSED' || n.badge === 'MUTED'));
          badgeEl.classList.toggle('muted-b', n.badge === 'MUTED');
        }
        // Keep subtitle, title, inline mute, and vol% live on incremental polls (fixes frozen -6.8 dBFS / stale vol!)
        const subEl = el.querySelector('.node-sub');
        if (subEl && n.subtitle && subEl.textContent !== n.subtitle) {
          subEl.textContent = n.subtitle;
          subEl.title = n.subtitle;
        }
        const titleEl = el.querySelector('.node-title');
        if (titleEl && n.category === 'App' && titleEl.dataset.rawTitle !== n.title) {
          titleEl.textContent = n.title;
          titleEl.title = n.title;
          titleEl.dataset.rawTitle = n.title;
        }
        if (n.category === 'App' || n.category.startsWith('Endpoint') || n.category === 'RouterBus') {
          const isMutedApp = n.metrics?.Muted === 'true';
          const qMuteBtn = el.querySelector('.app-inline-mute');
          if (qMuteBtn) {
            qMuteBtn.classList.toggle('muted', isMutedApp);
            qMuteBtn.dataset.cur = isMutedApp ? '1' : '0';
          }
          const volLbl = el.querySelector('.app-vol-pct');
          if (volLbl) {
            const nextVol = isMutedApp ? 'MUTE' : (n.metrics?.VolPct ? `${n.metrics.VolPct}%` : '—');
            if (volLbl.textContent !== nextVol) volLbl.textContent = nextVol;
            volLbl.classList.toggle('muted', isMutedApp);
          }
          const vmGainLbl = el.querySelector('.vm-gain-pill');
          if (vmGainLbl) {
            const gd = Number(n.metrics?.GainDb ?? 0);
            const nextG = isMutedApp ? 'MUTE' : `${gd > 0 ? '+' : ''}${gd}dB`;
            if (vmGainLbl.textContent !== nextG) vmGainLbl.textContent = nextG;
            vmGainLbl.classList.toggle('muted', isMutedApp);
          }
          const holdP = updatePeakHold(n.id, isMutedApp ? 0 : (n.peakLevel || 0));
          const holdPct = peakToMeterPct(holdP);
          const fL = el.querySelector('.meter-fill.ch-l');
          const fR = el.querySelector('.meter-fill.ch-r');
          if (fL && fR) {
            const pkL = Number(n.metrics?.PeakL ?? n.peakLevel ?? 0);
            const pkR = Number(n.metrics?.PeakR ?? n.peakLevel ?? 0);
            const pL = isMutedApp ? 0 : peakToMeterPct(pkL);
            const pR = isMutedApp ? 0 : peakToMeterPct(pkR);
            const holdPL = peakToMeterPct(updatePeakHold(`${n.id}:L`, isMutedApp ? 0 : pkL));
            const holdPR = peakToMeterPct(updatePeakHold(`${n.id}:R`, isMutedApp ? 0 : pkR));
            fL.style.clipPath = `inset(0 ${100 - pL}% 0 0)`;
            fR.style.clipPath = `inset(0 ${100 - pR}% 0 0)`;
            const phL = el.querySelector('.meter-peak-hold.ch-l');
            const phR = el.querySelector('.meter-peak-hold.ch-r');
            if (phL) { phL.style.left = `${holdPL}%`; phL.style.opacity = holdPL > 0 ? '1' : '0'; }
            if (phR) { phR.style.left = `${holdPR}%`; phR.style.opacity = holdPR > 0 ? '1' : '0'; }
          } else {
            el.querySelectorAll('.meter-peak-hold').forEach(ph => {
              ph.style.left = `${holdPct}%`;
              ph.style.opacity = holdPct > 0 ? '1' : '0';
            });
          }
        }
        const monoFill = el.querySelector('.meter-fill:not(.ch-l):not(.ch-r)');
        if (monoFill) {
          const pctM = peakToMeterPct(n.peakLevel);
          monoFill.style.clipPath = `inset(0 ${100 - pctM}% 0 0)`;
        }
        // Live 0 dBFS clip latch & numeric dBFS update
        if (n.peakLevel >= 0.985) {
          if (!state.clipLatches) state.clipLatches = new Map();
          const prevC = state.clipLatches.get(n.id) || 0;
          if (n.peakLevel > prevC) state.clipLatches.set(n.id, n.peakLevel);
        }
        const dbEl = el.querySelector('.node-db-val');
        if (dbEl) {
          const isC = n.peakLevel >= 0.985 || (state.clipLatches?.has(n.id));
          const isH = !isC && n.peakLevel >= 0.89;
          dbEl.textContent = formatDbShort(n.peakLevel);
          dbEl.classList.toggle('clip', isC);
          dbEl.classList.toggle('hot', isH);
        }
        const mBarEl = el.querySelector('.meter-bar');
        if (mBarEl) mBarEl.classList.toggle('has-clip', n.peakLevel >= 0.985 || !!state.clipLatches?.has(n.id));
        if (n.category === 'AppGroup' && n._groupedApps) {
          for (const { node: an, sess } of n._groupedApps) {
            const row = el.querySelector(`.app-stack-row[data-stack-sess="${CSS.escape(sess.key)}"]`);
            if (!row) continue;
            const dot = row.querySelector('.app-stack-dot');
            if (dot) {
              dot.classList.toggle('live', !!an.hasLiveAudio);
              dot.classList.toggle('stream', !an.hasLiveAudio && !!an.isActiveSignal);
            }
            const vp = row.querySelector('.app-stack-vol');
            if (vp) vp.textContent = sess.isMuted ? 'M' : `${Math.round(sess.volumeScalar * 100)}%`;
            const mb = row.querySelector('.app-stack-mute');
            if (mb) {
              mb.classList.toggle('muted', !!sess.isMuted);
              mb.dataset.cur = sess.isMuted ? '1' : '0';
            }
          }
        }
      }
      const wireElById = new Map();
      for (const el of wiresSvg.children) {
        if (el.dataset?.edgeId) wireElById.set(el.dataset.edgeId, el);
      }
      for (const e of edges) {
        const w = wireElById.get(e.id);
        if (w) {
          w.classList.toggle('active-signal', !!e.hasLiveAudio);
          w.classList.toggle('health-warn', e.healthLevel === 'warn');
          w.classList.toggle('health-error', e.healthLevel === 'error');
        }
      }
      if (camAnimRaf === null) applyTransform();
      return;
    }
    state._lastMapSig = layoutSig;
    const adj = buildAdjacency(edges);

    // Group by layer and separate Output (Render) above Bidirectional above Input (Capture)
    const layers = Array.from({ length: 7 }, () => []);
    for (const n of nodes) {
      if (n.layer >= 0 && n.layer < 7) layers[n.layer].push(n);
    }

    const flowRank = (f) => f === 'Render' ? 0 : (f === 'Bidirectional' ? 1 : 2);

    layers[2].sort((a, b) => {
      if (flowRank(a.flow) !== flowRank(b.flow)) return flowRank(a.flow) - flowRank(b.flow);
      if (a.isActiveSignal !== b.isActiveSignal) return a.isActiveSignal ? -1 : 1;
      return a.title.localeCompare(b.title);
    });

    const yOrder = new Map();
    layers[2].forEach((n, idx) => yOrder.set(n.id, idx * 96));

    function sortLayerByNeighbors(layerIdx, neighborMap) {
      layers[layerIdx].sort((a, b) => {
        if (state.flowFilter === 'all' && flowRank(a.flow) !== flowRank(b.flow))
          return flowRank(a.flow) - flowRank(b.flow);
        const avg = (node) => {
          const ns = neighborMap.get(node.id) || [];
          const vals = ns.map(id => yOrder.get(id)).filter(v => v !== undefined);
          if (vals.length === 0) return 999999;
          return vals.reduce((s, x) => s + x, 0) / vals.length;
        };
        const da = avg(a), db = avg(b);
        if (da !== db) return da - db;
        if (a.isActiveSignal !== b.isActiveSignal) return a.isActiveSignal ? -1 : 1;
        return a.title.localeCompare(b.title);
      });
      layers[layerIdx].forEach((n, idx) => yOrder.set(n.id, idx * 96));
    }

    sortLayerByNeighbors(1, adj.fwd);
    sortLayerByNeighbors(0, adj.fwd);
    // Pass 2: refine Layer 1 using BOTH Layer 0 (apps) and Layer 2 (endpoints) neighbors to minimize diagonal wire crossings!
    if (layers[1].length > 1) {
      layers[1].sort((a, b) => {
        if (state.flowFilter === 'all' && flowRank(a.flow) !== flowRank(b.flow))
          return flowRank(a.flow) - flowRank(b.flow);
        const avgBoth = (node) => {
          const ns = [...(adj.rev.get(node.id) || []), ...(adj.fwd.get(node.id) || [])];
          const vals = ns.map(id => yOrder.get(id)).filter(v => v !== undefined);
          if (vals.length === 0) return yOrder.get(node.id) ?? 999999;
          return vals.reduce((s, x) => s + x, 0) / vals.length;
        };
        const da = avgBoth(a), db = avgBoth(b);
        if (da !== db) return da - db;
        return a.title.localeCompare(b.title);
      });
      layers[1].forEach((n, idx) => yOrder.set(n.id, idx * 96));
    }
    sortLayerByNeighbors(3, adj.rev);
    sortLayerByNeighbors(4, adj.rev);
    sortLayerByNeighbors(5, adj.rev);
    sortLayerByNeighbors(6, adj.rev);

    // Apply user's custom manual ordering per layer (Move Up/Down/Top/Bottom & direct drag!)
    for (let l = 0; l < 7; l++) {
      if (layers[l].length < 2) continue;
      const hasCustom = layers[l].some(n => typeof state.nodeOrder[n.id] === 'number');
      if (!hasCustom) continue;
      layers[l].sort((a, b) => {
        const oa = typeof state.nodeOrder[a.id] === 'number' ? state.nodeOrder[a.id] : 100000;
        const ob = typeof state.nodeOrder[b.id] === 'number' ? state.nodeOrder[b.id] : 100000;
        return oa - ob;
      });
    }
    // Keep latest rendered layer order snapshot for right-click Move Up/Down/Top/Bottom
    state._lastLayers = layers.map(arr => arr.map(n => n.id));

    // Compute exact coordinates with generous horizontal gap for expanded cards, wires & floating edge labels
    state.nodePositions.clear();
    const colWidth = 396;
    const nodeWidth = 268;
    const startX = 20;
    const startY = 134;
    let maxW = 7 * colWidth + 60;
    let maxH = 600;

    for (let l = 0; l < 7; l++) {
      let y = startY;
      const x = startX + l * colWidth;
      let prevFlow = null;
      for (const n of layers[l]) {
        if (prevFlow === 'Render' && n.flow === 'Capture') y += 22;
        prevFlow = n.flow;
        const isEpCard = n.category.startsWith('Endpoint');
        const hasMeter = n.category === 'App' || n.category === 'WASAPI' || isEpCard || n.category === 'RouterBus' || n.category === 'Plugin';
        const isStereoApp = n.category === 'App' && n.metrics?.PeakR !== undefined;
        const isStereoEp = isEpCard && n.metrics?.PeakR !== undefined;
        const hasWinTitle = n.category === 'App' && !!n.metrics?.WindowTitle;
        let h;
        if (n.category === 'AppGroup') h = 46 + (n._groupedApps?.length || 2) * 26;
        else if (n.category === 'DeviceGroup') h = 46 + (n._groupedItems?.length || 2) * 23;
        else if (isStereoApp) h = hasWinTitle ? 98 : 84;
        else if (n.category === 'App') h = hasWinTitle ? 90 : 76;
        else if (isEpCard) h = n.state === 'Active' ? (isStereoEp ? 92 : 84) : 62;
        else if (n.category === 'RouterBus') h = 84;
        else h = hasMeter ? 68 : 58;
        state.nodePositions.set(n.id, { x, y, w: nodeWidth, h });
        y += h + 18;
      }
      if (y + 40 > maxH) maxH = y + 40;
    }

    // Cross-stage side-by-side & average-center vertical alignment engine:
    // 1-to-1 chains align horizontally straight across; shared hubs settle at the exact weighted average Y center of their connections!
    if (state.autoAlign) {
      const GAP = 14;
      // Fix #4: compact intra-lane spacing inside L1 when ungrouped (prevents L1 sprawl pulling L2/L3 apart)
      const laneGap = (l) => (l === 1 && layers[1].length > Math.max(12, layers[2].length * 2)) ? 8 : GAP;
      const adjAll = Array.from({ length: 7 }, () => new Map());
      for (const e of edges) {
        const aPos = state.nodePositions.get(e.fromId);
        const bPos = state.nodePositions.get(e.toId);
        if (!aPos || !bPos) continue;
        const la = Math.round((aPos.x - startX) / colWidth);
        const lb = Math.round((bPos.x - startX) / colWidth);
        if (la === lb || la < 0 || la > 6 || lb < 0 || lb > 6) continue;
        const dist = Math.abs(la - lb);
        const baseW = e.hasLiveAudio ? 3.2 : (e.isActiveSignal ? 1.8 : ((e.kind === 'LoadedApiRef' || e.kind === 'AsioToDriver') ? 0.3 : 1.1));
        const w = dist === 1 ? baseW : baseW * (0.45 / dist);
        if (!adjAll[la].has(e.fromId)) adjAll[la].set(e.fromId, []);
        if (!adjAll[lb].has(e.toId)) adjAll[lb].set(e.toId, []);
        adjAll[la].get(e.fromId).push({ id: e.toId, w, dist });
        adjAll[lb].get(e.toId).push({ id: e.fromId, w, dist });
      }
      const layerHasCustom = layers.map(arr => arr.some(n => typeof state.nodeOrder[n.id] === 'number'));
      const relaxLane = (l) => {
        const arr = layers[l];
        if (!arr || arr.length === 0) return;
        const gap = laneGap(l);
        const items = arr.map((n, origIdx) => {
          const p = state.nodePositions.get(n.id);
          const nbrs = adjAll[l].get(n.id) || [];
          let sumW = 0, sumY = 0;
          for (const nb of nbrs) {
            const np = state.nodePositions.get(nb.id);
            if (!np) continue;
            sumW += nb.w;
            sumY += nb.w * (np.y + np.h / 2);
          }
          const targetTop = sumW > 0 ? Math.max(startY, (sumY / sumW) - p.h / 2) : Number.POSITIVE_INFINITY;
          return { n, p, origIdx, hasNbr: sumW > 0, targetTop, y: p.y };
        });
        // Fix #2: unconnected nodes always park cleanly below connected chains (never block alignment)
        let conn = items;
        let unconn = [];
        if (!layerHasCustom[l]) {
          conn = items.filter(it => it.hasNbr);
          unconn = items.filter(it => !it.hasNbr);
          conn.sort((a, b) => {
            if (Math.abs(a.targetTop - b.targetTop) > 1) return a.targetTop - b.targetTop;
            return a.origIdx - b.origIdx;
          });
        }
        // Forward collision push-down pass
        let curY = startY;
        for (const it of conn) {
          it.y = Number.isFinite(it.targetTop) ? Math.max(it.targetTop, curY) : curY;
          curY = it.y + it.p.h + gap;
        }
        // Fix #1: Two-way cluster centering (tw=2) shifts contiguous blocks BOTH UP and DOWN toward weighted center
        for (let tw = 0; tw < 2; tw++) {
          for (let i = conn.length - 1; i >= 0; i--) {
            if (!conn[i].hasNbr) continue;
            const minY = i === 0 ? startY : (conn[i - 1].y + conn[i - 1].p.h + gap);
            if (conn[i].y > conn[i].targetTop && conn[i].y > minY) {
              const pull = Math.min(conn[i].y - conn[i].targetTop, conn[i].y - minY);
              conn[i].y -= pull;
            }
          }
          let i = 0;
          while (i < conn.length) {
            if (!conn[i].hasNbr) { i++; continue; }
            let j = i;
            while (j + 1 < conn.length && conn[j + 1].hasNbr &&
                   (conn[j + 1].y - (conn[j].y + conn[j].p.h) <= gap + 1)) {
              j++;
            }
            let errSum = 0;
            for (let k = i; k <= j; k++) errSum += (conn[k].targetTop - conn[k].y);
            const avgShift = errSum / (j - i + 1);
            if (avgShift < -0.5) {
              const prevBottom = i === 0 ? startY : (conn[i - 1].y + conn[i - 1].p.h + gap);
              const shift = Math.max(avgShift, prevBottom - conn[i].y);
              if (shift < 0) {
                for (let k = i; k <= j; k++) conn[k].y += shift;
              }
            } else if (avgShift > 0.5) {
              const maxShift = j + 1 < conn.length
                ? (conn[j + 1].y - gap - (conn[j].y + conn[j].p.h))
                : avgShift;
              const shift = Math.min(avgShift, Math.max(0, maxShift));
              if (shift > 0) {
                for (let k = i; k <= j; k++) conn[k].y += shift;
              }
            }
            i = j + 1;
          }
        }
        // Park unconnected nodes neatly at bottom with a subtle divider gap
        if (unconn.length > 0) {
          let botY = conn.length > 0 ? (conn[conn.length - 1].y + conn[conn.length - 1].p.h + gap + 20) : startY;
          for (const it of unconn) {
            it.y = botY;
            botY += it.p.h + gap;
          }
        }
        const merged = unconn.length > 0 ? conn.concat(unconn) : conn;
        for (const it of merged) it.p.y = Math.round(it.y);
        if (!layerHasCustom[l]) layers[l] = merged.map(it => it.n);
      };
      const sweeps = nodes.length > 350 ? 8 : 16;
      for (let pass = 0; pass < sweeps; pass++) {
        for (let l = 0; l < 7; l++) relaxLane(l);
        for (let l = 6; l >= 0; l--) relaxLane(l);
      }
      // Fix #3: Global vertical top compaction so connected graphs never leave dead space at the top
      let minConnY = Number.POSITIVE_INFINITY;
      for (let l = 0; l < 7; l++) {
        for (const n of layers[l]) {
          if (!(adjAll[l].get(n.id)?.length)) continue;
          const p = state.nodePositions.get(n.id);
          if (p && p.y < minConnY) minConnY = p.y;
        }
      }
      if (Number.isFinite(minConnY) && minConnY > startY + 2) {
        const shiftUp = Math.round(minConnY - startY);
        for (let l = 0; l < 7; l++) {
          for (const n of layers[l]) {
            const p = state.nodePositions.get(n.id);
            if (p) p.y = Math.max(startY, p.y - shiftUp);
          }
        }
      }
      maxH = 600;
      for (let l = 0; l < 7; l++) {
        for (const n of layers[l]) {
          const p = state.nodePositions.get(n.id);
          if (p && p.y + p.h + 40 > maxH) maxH = p.y + p.h + 40;
        }
      }
      state._lastLayers = layers.map(arr => arr.map(n => n.id));
    }

    // Render lane headers with role subtitles, Stage 0/1/2 quick filter pills & directional arrows
    const appFilterPills = [
      { id: 'all', lbl: 'All' },
      { id: 'live', lbl: 'Live' },
      { id: 'muted', lbl: 'Muted' },
      { id: 'out', lbl: 'Out' },
      { id: 'in', lbl: 'In' }
    ];
    const apiFilterPills = [
      { id: 'all', lbl: 'All' },
      { id: 'wasapi', lbl: 'WASAPI' },
      { id: 'asio', lbl: 'ASIO' },
      { id: 'mme', lbl: 'MME' },
      { id: 'ds', lbl: 'DS' },
      { id: 'midi', lbl: 'MIDI' }
    ];
    const epFilterPills = [
      { id: 'all', lbl: 'All' },
      { id: 'live', lbl: 'Live' },
      { id: 'open', lbl: 'Open' },
      { id: 'out', lbl: 'Out' },
      { id: 'in', lbl: 'In' },
      { id: 'default', lbl: 'Def' },
      { id: 'issues', lbl: 'Issues' },
      { id: 'muted', lbl: 'Mute' }
    ];
    const stage3FilterPills = [
      { id: 'all', lbl: 'All' },
      { id: 'apo', lbl: 'APO' },
      { id: 'router', lbl: 'DSP' },
      { id: 'plugin', lbl: 'VST' },
      { id: 'live', lbl: 'Live' },
      { id: 'bypass', lbl: 'Bypass' },
      { id: 'issues', lbl: 'Issues' }
    ];
    const stage4FilterPills = [
      { id: 'all', lbl: 'All' },
      { id: 'live', lbl: 'Live' },
      { id: 'hwvol', lbl: 'HW' },
      { id: 'muted', lbl: 'Mute' },
      { id: 'jack', lbl: 'Jack' },
      { id: 'virt', lbl: 'Virt' },
      { id: 'off', lbl: 'Off' }
    ];
    const stage5FilterPills = [
      { id: 'all', lbl: 'All' },
      { id: 'act', lbl: 'Act' },
      { id: 'virt', lbl: 'Virt' },
      { id: 'bt', lbl: 'BT' },
      { id: 'sleep', lbl: 'Slp' },
      { id: 'err', lbl: 'Err' }
    ];
    const stage6FilterPills = [
      { id: 'all', lbl: 'All' },
      { id: 'act', lbl: 'Act' },
      { id: 'virt', lbl: 'Virt' },
      { id: 'bt', lbl: 'BT' },
      { id: 'jack', lbl: 'Jack' },
      { id: 'off', lbl: 'Off' }
    ];
    const soloBannerHtml = state.soloSessionBackup
      ? `<button type="button" class="lane-solo-pill" data-clear-solo="1" data-tip="Click to turn Solo OFF and restore previous mute states">SOLO ×</button>`
      : '';
    laneHeaders.innerHTML = LAYER_META.map((m, idx) => {
      const x = startX + m.layer * colWidth;
      const arrowX = x + nodeWidth + Math.round((colWidth - nodeWidth - 28) / 2);
      const arrowHtml = idx < LAYER_META.length - 1
        ? `<div class="lane-flow-arrow" style="left:${arrowX}px" title="Playback (Render) flows left → right · Capture (Mic) flows right → left">⇄</div>`
        : '';
      const filterBar = m.layer === 0
        ? `<div class="lane-app-filters">${appFilterPills.map(fp => `<button type="button" class="lane-fp ${state.appFilter === fp.id ? 'active' : ''}" data-app-filter="${fp.id}">${fp.lbl}</button>`).join('')}${soloBannerHtml}</div>`
        : (m.layer === 1
            ? `<div class="lane-app-filters">${apiFilterPills.map(fp => `<button type="button" class="lane-fp ${state.apiFilter === fp.id ? 'active' : ''}" data-api-filter="${fp.id}">${fp.lbl}</button>`).join('')}</div>`
            : (m.layer === 2
                ? `<div class="lane-app-filters">${epFilterPills.map(fp => `<button type="button" class="lane-fp ${state.epFilter === fp.id ? 'active' : ''}" data-ep-filter="${fp.id}">${fp.lbl}</button>`).join('')}</div>`
                : (m.layer === 3
                    ? `<div class="lane-app-filters">${stage3FilterPills.map(fp => `<button type="button" class="lane-fp ${state.stage3Filter === fp.id ? 'active' : ''}" data-s3-filter="${fp.id}">${fp.lbl}</button>`).join('')}</div>`
                    : (m.layer === 4
                        ? `<div class="lane-app-filters">${stage4FilterPills.map(fp => `<button type="button" class="lane-fp ${state.stage4Filter === fp.id ? 'active' : ''}" data-s4-filter="${fp.id}">${fp.lbl}</button>`).join('')}</div>`
                        : (m.layer === 5
                            ? `<div class="lane-app-filters">${stage5FilterPills.map(fp => `<button type="button" class="lane-fp ${state.stage5Filter === fp.id ? 'active' : ''}" data-s5-filter="${fp.id}">${fp.lbl}</button>`).join('')}</div>`
                            : `<div class="lane-app-filters">${stage6FilterPills.map(fp => `<button type="button" class="lane-fp ${state.stage6Filter === fp.id ? 'active' : ''}" data-s6-filter="${fp.id}">${fp.lbl}</button>`).join('')}</div>`)))));
      return `<div class="lane-header lane-header-tall" style="left:${x}px" data-tip="${esc(m.tip)}">
        <div class="lane-header-top"><span class="lh-title">${esc(m.title)}</span><span class="count">${layers[m.layer].length}</span></div>
        <div class="lane-header-sub">${esc(m.sub)}</div>
        ${filterBar}
      </div>${arrowHtml}`;
    }).join('');

    // Crisp icon-only SVG glyphs for Spatial Audio, Exclusive Mode, SysFx/APO, and Mute
    const SVG_SPATIAL_ON = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><circle cx="8" cy="8" r="2.2"/><path d="M4.2 11.8a5.4 5.4 0 0 1 0-7.6M11.8 4.2a5.4 5.4 0 0 1 0 7.6"/><path d="M2 13.6a8.2 8.2 0 0 1 0-11.2M14 2.4a8.2 8.2 0 0 1 0 11.2"/></svg>`;
    const SVG_SPATIAL_OFF = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><circle cx="8" cy="8" r="2.2"/><path d="M4.2 11.8a5.4 5.4 0 0 1 0-7.6M11.8 4.2a5.4 5.4 0 0 1 0 7.6"/><path d="M2.5 2.5l11 11"/></svg>`;
    const SVG_LOCK_ON = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><rect x="3.2" y="7" width="9.6" height="6.8" rx="1.5"/><path d="M5.2 7V5a2.8 2.8 0 0 1 5.6 0v2"/></svg>`;
    const SVG_LOCK_OFF = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><rect x="3.2" y="7" width="9.6" height="6.8" rx="1.5"/><path d="M5.2 7V5a2.8 2.8 0 0 1 5-1.6"/></svg>`;
    const SVG_FX_ON = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M8 1.8l1.6 3.7 3.7 1.6-3.7 1.6L8 12.4l-1.6-3.7L2.7 7.1l3.7-1.6z"/></svg>`;
    const SVG_FX_OFF = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M8 2.2l1.4 3.2 3.2 1.4-2.1 1M4.8 10.6L3.4 7.4l2.1-1"/><path d="M2.5 2.5l11 11"/></svg>`;
    const SVG_MUTE = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M2.5 6h2.6l3.4-2.8v9.6L5.1 10H2.5z"/><path d="M11 6l3.2 4M14.2 6L11 10"/></svg>`;
    const SVG_DEF_CHECK = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="2"><path d="M3 8.5l3.2 3.2L13 4.8"/></svg>`;
    const SVG_DEF_PHONE = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.6"><path d="M3.2 2.8l2.2-.5 1.3 3-1.5 1.2a8.2 8.2 0 0 0 4.3 4.3l1.2-1.5 3 1.3-.5 2.2c-.2.8-1 1.4-1.9 1.3A11.4 11.4 0 0 1 1.9 4.7c-.1-.9.5-1.7 1.3-1.9z"/></svg>`;
    const SVG_VC = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><rect x="5.6" y="1.8" width="4.8" height="7.6" rx="2.4"/><path d="M3.5 7.8a4.5 4.5 0 0 0 9 0M8 12.3v2.2"/></svg>`;
    const SVG_AGC = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M2.5 11.5a5.8 5.8 0 1 1 11 0"/><path d="M8 10.5l3.5-4.3"/></svg>`;
    const SVG_LOUD = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.6"><path d="M2.5 12.5V9M6 12.5V6.5M9.5 12.5V4M13 12.5V2"/></svg>`;
    const SVG_BOLT = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M9 1.5L3 9h4.8L7 14.5 13 7H8.2z"/></svg>`;
    const SVG_SHIELD = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M8 1.6l5.4 2.2v3.7c0 3.4-2.3 5.8-5.4 6.9-3.1-1.1-5.4-3.5-5.4-6.9V3.8z"/></svg>`;

    const buildEndpointIconStrip = (n, isExpanded) => {
      const m = n.metrics || {};
      const spatialOn = m.Spatial === 'true';
      const spatialKnown = m.Spatial === 'true' || m.Spatial === 'false';
      const exclOn = m.AllowExclusive === 'true';
      const exclInUse = m.ExclusiveInUse === 'true';
      const exclBy = m.ExclusiveInUseBy || 'Active Exclusive / KS Client';
      const isDefDev = m.IsDefaultDevice === 'true';
      const isDefComms = m.IsDefaultComms === 'true';
      const fxBypassed = m.SysFx === 'Bypassed';
      const muted = m.Muted === 'true';
      const canEdit = n.state === 'Active';
      const spatialTip = spatialKnown
        ? `Spatial Audio: ${spatialOn ? 'Available / Supported' : 'Off / Not Available'} (read-only OS status)`
        : 'Spatial Audio: Status unavailable on this endpoint';
      const exclTip = `Exclusive Allowed (Ex.A): ${exclOn ? 'ON' : 'OFF'}${canEdit ? ' — click to toggle' : ''}`;
      const fxTip = `APOs / SysFx: ${fxBypassed ? 'Bypassed (Raw)' : 'Enabled'}${canEdit ? ' — click to toggle' : ''}`;

      return `<span class="node-icon-strip">
        ${isDefDev ? `<span class="node-ico on def-ok" data-tip="Default Audio Device (Console / Multimedia)">${SVG_DEF_CHECK}</span>` : ''}
        ${isDefComms ? `<span class="node-ico on def-comms" data-tip="Default Communications Device (Voice / Calls)">${SVG_DEF_PHONE}</span>` : ''}
        ${exclInUse ? `<span class="node-ico exc-pill" data-tip="Ex.C — Exclusive / KS Mode In Use by: ${esc(exclBy)}">Ex.C</span>` : ''}
        <span class="node-ico ${spatialOn ? 'on spatial' : ''}" data-tip="${esc(spatialTip)}">${spatialOn ? SVG_SPATIAL_ON : SVG_SPATIAL_OFF}</span>
        ${canEdit
          ? `<button type="button" class="node-ico clickable ${exclOn ? 'on excl' : ''}" data-q-excl="${esc(n.refId)}" data-cur="${exclOn ? 1 : 0}" data-tip="${esc(exclTip)}">${exclOn ? SVG_LOCK_ON : SVG_LOCK_OFF}</button>`
          : `<span class="node-ico ${exclOn ? 'on excl' : ''}" data-tip="${esc(exclTip)}">${exclOn ? SVG_LOCK_ON : SVG_LOCK_OFF}</span>`}
        ${canEdit
          ? `<button type="button" class="node-ico clickable ${fxBypassed ? 'warn' : 'on sysfx'}" data-q-sysfx="${esc(n.refId)}" data-cur="${fxBypassed ? 1 : 0}" data-tip="${esc(fxTip)}">${fxBypassed ? SVG_FX_OFF : SVG_FX_ON}</button>`
          : (fxBypassed ? `<span class="node-ico warn" data-tip="${esc(fxTip)}">${SVG_FX_OFF}</span>` : '')}
        ${muted ? `<span class="node-ico danger" data-tip="Endpoint is Muted">${SVG_MUTE}</span>` : ''}
      </span>`;
    };

    const resolveNodeEndpoint = (n, s) => {
      if (!s) return { ep: null, allEps: [] };
      if (n.refType === 'Endpoint' || n.refType === 'ApoPipeline' || n.refType === 'KsTopology') {
        const ep = s.endpoints.find(e => e.id === n.refId) || null;
        return { ep, allEps: ep ? [ep] : [] };
      }
      if (n.refType === 'KernelDevice') {
        const kd = s.kernelDevices.find(k => k.instanceId === n.refId);
        if (!kd) return { ep: null, allEps: [] };
        const allEps = (kd.connectedEndpointIds || [])
          .map(id => s.endpoints.find(e => e.id === id))
          .filter(Boolean);
        // Prefer an Active Render endpoint, then any Active endpoint, then the first connected endpoint
        const ep = allEps.find(e => e.state === 'Active' && e.dataFlow === 'Render')
          || allEps.find(e => e.state === 'Active')
          || allEps[0]
          || null;
        return { ep, allEps };
      }
      return { ep: null, allEps: [] };
    };

    const buildExpandedDetailsHtml = (n) => {
      const m = n.metrics || {};
      const s = state.snapshot;
      const chips = [];
      for (const [k, v] of Object.entries(m)) {
        if (!v || ['IsSelf', 'HasVolume', 'Muted', 'Spatial', 'AllowExclusive', 'ExclusivePriority', 'ExclusiveInUse', 'ExclusiveInUseBy', 'IsDefaultDevice', 'IsDefaultComms', 'SRC'].includes(k)) continue;
        if (n.category === 'App' && ['PID', 'APIs', 'Volume'].includes(k)) continue;
        if (n.category === 'Driver' && ['ClassSubKey', 'Driver', 'Service', 'Version', 'Bus', 'Status', 'DriverMissing'].includes(k)) continue;
        if (k === 'Peak' && v === '-∞ dBFS') continue;
        const cCls = (k === 'SysFx' && v === 'Bypassed') ? 'warn' : (k === 'Peak' ? 'live' : '');
        chips.push(`<span class="node-chip ${cCls}">${esc(k)}: ${esc(v)}</span>`);
      }
      if (m.SRC === 'true') chips.push(`<span class="node-chip warn">SRC Active</span>`);

      let controlsHtml = '';
      const { ep, allEps } = resolveNodeEndpoint(n, s);
      if (ep) {
        const volPct = ep.volume ? Math.round(ep.volume.masterScalar * 100) : 0;
        const showEpTarget = n.category !== 'EndpointRender' && n.category !== 'EndpointCapture';
        const spatialOn = ep.isSpatialAudioAvailable === true;
        const exclOn = ep.allowExclusiveMode !== false;
        const exclInUse = !!ep.isExclusiveInUse;
        const isDefDev = !!(ep.isDefaultConsole || ep.isDefaultMultimedia);
        const isDefComms = !!ep.isDefaultCommunications;
        const fxBypassed = ep.disableSysFx === true;
        const canEdit = ep.state === 'Active';
        controlsHtml = `<div class="node-quick-controls">
          ${showEpTarget ? `
            <div style="display:flex;align-items:center;justify-content:space-between;gap:6px;width:100%;margin-bottom:2px">
              <span class="mono dim" style="font-size:9.5px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap" title="${esc(ep.friendlyName)}">Device: ${esc(ep.friendlyName)}</span>
              <span class="node-icon-strip">
                ${isDefDev ? `<span class="node-ico on def-ok" data-tip="Default Audio Device">${SVG_DEF_CHECK}</span>` : ''}
                ${isDefComms ? `<span class="node-ico on def-comms" data-tip="Default Communications Device">${SVG_DEF_PHONE}</span>` : ''}
                ${exclInUse ? `<span class="node-ico exc-pill" data-tip="Ex.C — Exclusive / KS Mode In Use by: ${esc(ep.exclusiveInUseBy || 'Client')}">Ex.C</span>` : ''}
                <span class="node-ico ${spatialOn ? 'on spatial' : ''}" data-tip="Spatial Audio: ${ep.isSpatialAudioAvailable === true ? 'Available' : (ep.isSpatialAudioAvailable === false ? 'Off' : 'Unknown')}">${spatialOn ? SVG_SPATIAL_ON : SVG_SPATIAL_OFF}</span>
                ${canEdit
                  ? `<button type="button" class="node-ico clickable ${exclOn ? 'on excl' : ''}" data-q-excl="${esc(ep.id)}" data-cur="${exclOn ? 1 : 0}" data-tip="Exclusive Allowed (Ex.A): ${exclOn ? 'ON' : 'OFF'} — click to toggle">${exclOn ? SVG_LOCK_ON : SVG_LOCK_OFF}</button>`
                  : `<span class="node-ico ${exclOn ? 'on excl' : ''}" data-tip="Exclusive Allowed (Ex.A): ${exclOn ? 'ON' : 'OFF'}">${exclOn ? SVG_LOCK_ON : SVG_LOCK_OFF}</span>`}
                ${canEdit
                  ? `<button type="button" class="node-ico clickable ${fxBypassed ? 'warn' : 'on sysfx'}" data-q-sysfx="${esc(ep.id)}" data-cur="${fxBypassed ? 1 : 0}" data-tip="APOs / SysFx: ${fxBypassed ? 'Bypassed' : 'Enabled'} — click to toggle">${fxBypassed ? SVG_FX_OFF : SVG_FX_ON}</button>`
                  : ''}
              </span>
            </div>` : ''}
          ${ep.volume ? `
            <input type="range" class="ctrl-slider" data-q-ep-vol="${esc(ep.id)}" min="0" max="100" value="${volPct}" data-tip="Adjust endpoint master volume" />
            <span class="q-val" data-q-val-for="ep:${esc(ep.id)}">${volPct}%</span>
            <button type="button" class="mini-btn ${ep.volume.isMuted ? 'danger active' : ''}" data-q-ep-mute="${esc(ep.id)}" data-cur="${ep.volume.isMuted ? 1 : 0}">${ep.volume.isMuted ? 'Unmute' : 'Mute'}</button>
          ` : (ep.state === 'Active' ? `<span class="node-chip warn" data-tip="Endpoint is currently opened in Exclusive/KS mode or unavailable.">No WASAPI Vol (KS/Excl)</span>` : '')}
          ${ep.state === 'Active' ? `
            <button type="button" class="mini-btn ${(ep.isDefaultConsole || ep.isDefaultCommunications) ? 'active' : ''}" data-q-ep-def-toggle="${esc(ep.id)}" data-tip="Choose Default Device, Default Communications, or Both.">${(ep.isDefaultConsole && ep.isDefaultMultimedia && ep.isDefaultCommunications) ? 'Default: Both ▾' : (ep.isDefaultConsole ? 'Default: Device ▾' : (ep.isDefaultCommunications ? 'Default: Comms ▾' : 'Set Default ▾'))}</button>
            ${state.openDefMenuEpId === ep.id ? `
              <div class="def-role-menu" style="display:flex;flex-wrap:wrap;gap:4px;width:100%;margin-top:4px;padding-top:5px;border-top:1px dashed rgba(148,163,184,0.2)">
                <button type="button" class="mini-btn ${(ep.isDefaultConsole && ep.isDefaultMultimedia) ? 'active' : ''}" data-q-ep-def-role="${esc(ep.id)}" data-role="Console" data-tip="Set as Default Device (Console + Multimedia).">Default Device</button>
                <button type="button" class="mini-btn ${ep.isDefaultCommunications ? 'active' : ''}" data-q-ep-def-role="${esc(ep.id)}" data-role="Communications" data-tip="Set as Default Communications Device (voice/calls).">Default Comms</button>
                <button type="button" class="mini-btn ${(ep.isDefaultConsole && ep.isDefaultMultimedia && ep.isDefaultCommunications) ? 'active' : ''}" data-q-ep-def-role="${esc(ep.id)}" data-role="All" data-tip="Set as both Default Device AND Default Communications.">Both (All)</button>
              </div>` : ''}
          ` : ''}
          ${ep.state === 'Disabled' ? `<button type="button" class="mini-btn active" data-q-ep-enable="${esc(ep.id)}">Enable</button>` : ''}
          ${canEdit ? (() => {
            const isRawOn = fxBypassed && exclOn && !!ep.exclusiveModePriority && (ep.dataFlow !== 'Capture' || (ep.micAgcEnabled !== true && ep.micLoudnessEnabled !== true));
            return `<div class="node-fx-bar">
            <button type="button" class="fx-chip ${!fxBypassed ? 'on-amber' : ''}" data-q-sysfx="${esc(ep.id)}" data-cur="${fxBypassed ? 1 : 0}" data-tip="APO / SysFx: ${!fxBypassed ? 'ON' : 'OFF (Bypassed)'} — click to toggle">${SVG_FX_ON}APO</button>
            ${ep.dataFlow === 'Capture' || ep.hasVoiceClarityApo ? `<button type="button" class="fx-chip ${ep.hasVoiceClarityApo && !fxBypassed ? 'on-amber' : ''}" ${ep.hasVoiceClarityApo ? `data-q-sysfx="${esc(ep.id)}" data-cur="${fxBypassed ? 1 : 0}"` : 'disabled'} data-tip="${ep.hasVoiceClarityApo ? `Voice Clarity (VocaEffectPack): ${!fxBypassed ? 'ON' : 'OFF'} — toggled via Disable_SysFx` : 'Voice Clarity: Not registered on this device'}">${SVG_VC}VC</button>` : ''}
            ${ep.dataFlow === 'Capture' ? `<button type="button" class="fx-chip ${ep.micAgcEnabled === true ? 'on-amber' : ''}" ${ep.micAgcEnabled !== undefined && ep.micAgcEnabled !== null ? `data-q-mic-agc="${esc(ep.id)}" data-cur="${ep.micAgcEnabled ? 1 : 0}"` : 'disabled'} data-tip="${ep.micAgcEnabled !== undefined && ep.micAgcEnabled !== null ? `Hardware AGC: ${ep.micAgcEnabled ? 'ON' : 'OFF'} — click to toggle` : 'Hardware AGC: Not exposed by driver'}">${SVG_AGC}AGC</button>` : ''}
            ${ep.dataFlow === 'Capture' ? `<button type="button" class="fx-chip ${ep.micLoudnessEnabled === true ? 'on-amber' : ''}" ${ep.micLoudnessEnabled !== undefined && ep.micLoudnessEnabled !== null ? `data-q-mic-loud="${esc(ep.id)}" data-cur="${ep.micLoudnessEnabled ? 1 : 0}"` : 'disabled'} data-tip="${ep.micLoudnessEnabled !== undefined && ep.micLoudnessEnabled !== null ? `Hardware Loudness: ${ep.micLoudnessEnabled ? 'ON' : 'OFF'} — click to toggle` : 'Hardware Loudness: Not exposed by driver'}">${SVG_LOUD}Loud</button>` : ''}
            <button type="button" class="fx-chip ${exclOn ? 'on-cyan' : ''}" data-q-excl="${esc(ep.id)}" data-cur="${exclOn ? 1 : 0}" data-tip="Allow Exclusive Mode (Ex.A): ${exclOn ? 'ON' : 'OFF'} — click to toggle">${SVG_LOCK_ON}Ex.A</button>
            <button type="button" class="fx-chip ${ep.exclusiveModePriority ? 'on-violet' : ''}" data-q-excl-prio="${esc(ep.id)}" data-cur="${ep.exclusiveModePriority ? 1 : 0}" data-tip="Exclusive Priority (Ex.P): ${ep.exclusiveModePriority ? 'ON' : 'OFF'} — click to toggle">${SVG_BOLT}Ex.P</button>
            <button type="button" class="fx-chip raw-all ${isRawOn ? 'raw-active' : ''}" data-q-raw-ep="${esc(ep.id)}" data-cur="${isRawOn ? 1 : 0}" data-flow="${esc(ep.dataFlow)}" data-tip="${isRawOn ? 'Raw Mode is ON (APO bypassed + Ex.A/P ON). Click to restore APO enhancements.' : `Click to enable Raw Mode (${ep.dataFlow === 'Capture' ? 'bypass APO, Voice Clarity, HW AGC/Loudness + Ex.A/P ON' : 'bypass APO/SysFx + Ex.A/P ON'})`}">${SVG_SHIELD}${isRawOn ? 'Raw ON' : 'Raw'}</button>
          </div>`;
          })() : ''}
          ${allEps.length > 1 ? `<div style="width:100%;font-size:9.5px;color:var(--text-muted);font-family:var(--mono);margin-top:2px">+${allEps.length - 1} more endpoint${allEps.length === 2 ? '' : 's'} — see Inspector drawer</div>` : ''}
        </div>`;
      } else if (n.category === 'App' && s) {
        const sess = s.sessions.find(x => x.key === n.refId);
        const memberSessions = Array.isArray(n._memberSessions) && n._memberSessions.length > 1 ? n._memberSessions : null;
        if (sess) {
          const volPct = Math.round(sess.volumeScalar * 100);
          const volDb = scalarToDbLabel(sess.volumeScalar);
          const isSolo = state.soloSessionBackup?.soloKey === sess.key;
          const outEps = s.endpoints.filter(e => e.state === 'Active' && e.dataFlow === 'Render');
          const inEps = s.endpoints.filter(e => e.state === 'Active' && e.dataFlow === 'Capture');
          const curOut = sess.persistedOutputEndpointId || '';
          const curIn = sess.persistedInputEndpointId || '';
          const effOutEp = outEps.find(e => e.id === curOut) || outEps.find(e => e.isDefaultConsole) || outEps[0];
          const effInEp = inEps.find(e => e.id === curIn) || inEps.find(e => e.isDefaultConsole) || inEps[0];
          const outScopeTxt = curOut ? `override` : `global default`;
          const inScopeTxt = curIn ? `override` : `global default`;
          const outRawOn = effOutEp && effOutEp.disableSysFx === true && effOutEp.allowExclusiveMode && effOutEp.exclusiveModePriority;
          const outFxHtml = effOutEp ? `<div class="node-fx-bar" style="border-top:none;padding-top:1px;margin-top:2px;grid-column:1 / -1">
            <button type="button" class="fx-chip ${effOutEp.disableSysFx !== true ? 'on-amber' : ''}" data-q-sysfx="${esc(effOutEp.id)}" data-cur="${effOutEp.disableSysFx === true ? 1 : 0}" data-tip="[${esc(effOutEp.friendlyName)} — ${outScopeTxt}] APO/SysFx: ${effOutEp.disableSysFx !== true ? 'ON' : 'OFF'}">${SVG_FX_ON}APO</button>
            <button type="button" class="fx-chip ${effOutEp.allowExclusiveMode ? 'on-cyan' : ''}" data-q-excl="${esc(effOutEp.id)}" data-cur="${effOutEp.allowExclusiveMode ? 1 : 0}" data-tip="[${esc(effOutEp.friendlyName)} — ${outScopeTxt}] Ex.A: ${effOutEp.allowExclusiveMode ? 'ON' : 'OFF'}">${SVG_LOCK_ON}Ex.A</button>
            <button type="button" class="fx-chip ${effOutEp.exclusiveModePriority ? 'on-violet' : ''}" data-q-excl-prio="${esc(effOutEp.id)}" data-cur="${effOutEp.exclusiveModePriority ? 1 : 0}" data-tip="[${esc(effOutEp.friendlyName)} — ${outScopeTxt}] Ex.P: ${effOutEp.exclusiveModePriority ? 'ON' : 'OFF'}">${SVG_BOLT}Ex.P</button>
            <button type="button" class="fx-chip raw-all ${outRawOn ? 'raw-active' : ''}" data-q-raw-ep="${esc(effOutEp.id)}" data-cur="${outRawOn ? 1 : 0}" data-flow="Render" data-tip="${outRawOn ? `Raw Mode ON on '${esc(effOutEp.friendlyName)}' (${outScopeTxt}) — click to restore APO` : `Enable Raw Mode on '${esc(effOutEp.friendlyName)}' (${outScopeTxt})`}">${SVG_SHIELD}${outRawOn ? 'Raw ON' : 'Raw'}</button>
          </div>` : '';
          const inRawOn = effInEp && effInEp.disableSysFx === true && effInEp.allowExclusiveMode && effInEp.exclusiveModePriority && effInEp.micAgcEnabled !== true && effInEp.micLoudnessEnabled !== true;
          const inFxHtml = effInEp ? `<div class="node-fx-bar" style="border-top:none;padding-top:1px;margin-top:2px;grid-column:1 / -1">
            <button type="button" class="fx-chip ${effInEp.disableSysFx !== true ? 'on-amber' : ''}" data-q-sysfx="${esc(effInEp.id)}" data-cur="${effInEp.disableSysFx === true ? 1 : 0}" data-tip="[${esc(effInEp.friendlyName)} — ${inScopeTxt}] Mic APO/SysFx: ${effInEp.disableSysFx !== true ? 'ON' : 'OFF'}">${SVG_FX_ON}APO</button>
            <button type="button" class="fx-chip ${effInEp.hasVoiceClarityApo && effInEp.disableSysFx !== true ? 'on-amber' : ''}" ${effInEp.hasVoiceClarityApo ? `data-q-sysfx="${esc(effInEp.id)}" data-cur="${effInEp.disableSysFx === true ? 1 : 0}"` : 'disabled'} data-tip="Voice Clarity">${SVG_VC}VC</button>
            <button type="button" class="fx-chip ${effInEp.micAgcEnabled === true ? 'on-amber' : ''}" ${effInEp.micAgcEnabled !== undefined && effInEp.micAgcEnabled !== null ? `data-q-mic-agc="${esc(effInEp.id)}" data-cur="${effInEp.micAgcEnabled ? 1 : 0}"` : 'disabled'} data-tip="HW AGC">${SVG_AGC}AGC</button>
            <button type="button" class="fx-chip ${effInEp.micLoudnessEnabled === true ? 'on-amber' : ''}" ${effInEp.micLoudnessEnabled !== undefined && effInEp.micLoudnessEnabled !== null ? `data-q-mic-loud="${esc(effInEp.id)}" data-cur="${effInEp.micLoudnessEnabled ? 1 : 0}"` : 'disabled'} data-tip="HW Loudness">${SVG_LOUD}Loud</button>
            <button type="button" class="fx-chip ${effInEp.allowExclusiveMode ? 'on-cyan' : ''}" data-q-excl="${esc(effInEp.id)}" data-cur="${effInEp.allowExclusiveMode ? 1 : 0}" data-tip="[${esc(effInEp.friendlyName)} — ${inScopeTxt}] Mic Ex.A: ${effInEp.allowExclusiveMode ? 'ON' : 'OFF'}">${SVG_LOCK_ON}Ex.A</button>
            <button type="button" class="fx-chip raw-all ${inRawOn ? 'raw-active' : ''}" data-q-raw-ep="${esc(effInEp.id)}" data-cur="${inRawOn ? 1 : 0}" data-flow="Capture" data-tip="${inRawOn ? `Raw Mic ON on '${esc(effInEp.friendlyName)}' (${inScopeTxt}) — click to restore APO` : `Enable Raw Mic Mode on '${esc(effInEp.friendlyName)}' (${inScopeTxt})`}">${SVG_SHIELD}${inRawOn ? 'Raw ON' : 'Raw'}</button>
          </div>` : '';
          const isCaptureOnly = sess.dataFlow === 'Capture' && !memberSessions;
          const outRouteBlock = `<div class="node-route-grid">
            <span class="node-route-lbl out">OUT</span>
            <select class="node-route-sel" data-q-app-route-pid="${sess.processId}" data-q-app-route-flow="Render" data-tip="Switch Output device for ${esc(sess.friendlyAppName || sess.processName)} (PID ${sess.processId}) via Windows IAudioPolicyConfig.">
              <option value="" ${curOut === '' ? 'selected' : ''}>System Default Output</option>
              ${outEps.map(e => `<option value="${esc(e.id)}" ${curOut === e.id ? 'selected' : ''}>${esc(e.friendlyName)}</option>`).join('')}
            </select>
            ${outFxHtml}
          </div>`;
          const inRouteBlock = `<div class="node-route-grid">
            <span class="node-route-lbl in">IN</span>
            <select class="node-route-sel" data-q-app-route-pid="${sess.processId}" data-q-app-route-flow="Capture" data-tip="Switch Input (Mic) device for ${esc(sess.friendlyAppName || sess.processName)} (PID ${sess.processId}) via Windows IAudioPolicyConfig.">
              <option value="" ${curIn === '' ? 'selected' : ''}>System Default Input</option>
              ${inEps.map(e => `<option value="${esc(e.id)}" ${curIn === e.id ? 'selected' : ''}>${esc(e.friendlyName)}</option>`).join('')}
            </select>
            ${inFxHtml}
          </div>`;
          const multiSessHtml = memberSessions
            ? `<div class="app-multi-list">
                <div class="app-multi-hdr">All Active Sessions (${memberSessions.length})</div>
                ${memberSessions.map(ms => {
                  const mShort = (ms.endpointName || '').replace(/\s*\([^)]+\)\s*$/, '').trim();
                  const mLive = !ms.isMuted && ms.peakLevel > getLiveThreshold();
                  return `<div class="app-multi-row">
                    <span class="app-stack-dot ${mLive ? 'live' : (ms.state === 'Active' ? 'stream' : '')}"></span>
                    <span class="app-flow-tag ${ms.dataFlow === 'Capture' ? 'in' : 'out'}">${ms.dataFlow === 'Capture' ? 'IN' : 'OUT'}</span>
                    <span class="app-multi-ep" title="${esc(ms.endpointName)}">${esc(mShort)}</span>
                    <span class="app-multi-vol">${ms.isMuted ? 'M' : `${Math.round(ms.volumeScalar * 100)}%`}</span>
                    <button type="button" class="app-stack-mute ${ms.isMuted ? 'muted' : ''}" data-q-sess-mute="${esc(ms.key)}" data-cur="${ms.isMuted ? 1 : 0}" title="${ms.isMuted ? 'Unmute' : 'Mute'}">M</button>
                  </div>`;
                }).join('')}
              </div>`
            : '';
          const oppNote = isCaptureOnly
            ? `<details class="opp-override-det"><summary>+ Output Override &amp; FX</summary>${outRouteBlock}</details>`
            : `<details class="opp-override-det"><summary>+ Mic Override &amp; FX</summary>${inRouteBlock}</details>`;
          controlsHtml = `<div class="node-quick-controls" style="flex-direction:column;align-items:stretch;gap:5px">
            ${multiSessHtml}
            <div style="display:flex;align-items:center;gap:5px;width:100%">
              <input type="range" class="ctrl-slider" style="flex:1" data-q-sess-vol="${esc(sess.key)}" min="0" max="100" value="${volPct}" data-tip="Adjust app session volume (${volPct}% · ${volDb})" />
              <span class="q-val" data-q-val-for="sess:${esc(sess.key)}">${volPct}%</span>
              <button type="button" class="mini-btn ${sess.isMuted ? 'danger active' : ''}" data-q-sess-mute="${esc(sess.key)}" data-cur="${sess.isMuted ? 1 : 0}">${sess.isMuted ? 'Unmute' : 'Mute'}</button>
              ${sess.processId > 0 ? `<button type="button" class="mini-btn ${isSolo ? 'solo-on' : ''}" data-q-sess-solo="${esc(sess.key)}" data-tip="${isSolo ? 'Disable Solo and restore previous mute states' : 'Solo: mute all other active apps of this flow'}">S</button>` : ''}
            </div>
            ${sess.processId > 0 ? `
              ${isCaptureOnly ? inRouteBlock : outRouteBlock}
              ${!curOut && !isCaptureOnly ? `<div class="app-scope-hint">FX chips affect System Default Output globally</div>` : (!curIn && isCaptureOnly ? `<div class="app-scope-hint">FX chips affect System Default Input globally</div>` : '')}
              ${oppNote}
            ` : ''}
            ${sess.exePath ? `<div style="display:flex;gap:4px;justify-content:flex-end;margin-top:2px">
              <button type="button" class="mini-btn" data-q-open-loc="${esc(sess.exePath)}" title="Show executable in Explorer">Folder</button>
              <button type="button" class="mini-btn" data-q-copy="${esc(sess.exePath)}" title="Copy executable path">Copy Path</button>
            </div>` : ''}
          </div>`;
        }
      } else if (n.category === 'Plugin' && s) {
        const pn = (s.plugins?.nodes || []).find(x => x.id === n.refId);
        if (pn) {
          const isByp = pn.bypassed || !pn.enabled;
          const rt = s.plugins?.runtimeStates?.[pn.id] || {};
          const isRun = !!rt.isRunning;
          const isVst2 = (pn.kind || '').toUpperCase() === 'VST2';
          const isVst3 = (pn.kind || '').toUpperCase() === 'VST3';
          const isVst = isVst2 || isVst3;
          const inChCnt = Math.max(1, Math.min(8, pn.inputChannels || 2));
          const outChCnt = Math.max(1, Math.min(8, pn.outputChannels || 2));
          const maxPlugIn = Math.max(8, rt.numInputs || 8);
          const maxPlugOut = Math.max(8, rt.numOutputs || 8);
          const stClass = isRun ? 'ok' : (rt.status === 'ERROR' ? 'err' : 'warn');
          const stText = isRun
            ? `LIVE DSP · ${(rt.sampleRate / 1000).toFixed(1)}kHz · ${rt.latencyMs}ms · ${rt.cpuPct}% CPU${rt.xruns ? ` · ${rt.xruns} xruns` : ''}`
            : (rt.status === 'ERROR' ? `ERROR: ${rt.error || 'Engine failed'}` : 'Engine stopped (press ▶ Start)');
          controlsHtml = `<div class="node-quick-controls" style="flex-direction:column;align-items:stretch;gap:5px">
            <div class="plugin-rt-banner ${stClass}">${esc(stText)}</div>
            <div style="display:flex;gap:4px;align-items:center;flex-wrap:wrap">
              <button type="button" class="mini-btn ${isRun ? 'danger active' : 'fix-btn'}" data-q-plugin-engine="${esc(pn.id)}" data-run="${isRun ? 1 : 0}" data-tip="${isRun ? 'Stop live audio engine' : 'Start real-time audio engine'}">${isRun ? '■ Stop' : '▶ Start'}</button>
              ${isVst ? `<button type="button" class="mini-btn active" data-q-plugin-gui="${esc(pn.id)}" data-tip="Open native ${esc(pn.kind)} plugin editor window">GUI</button>` : ''}
              <button type="button" class="mini-btn ${isByp ? 'danger active' : ''}" data-q-plugin-bypass="${esc(pn.id)}" data-cur="${isByp ? 1 : 0}">${isByp ? 'Enable' : 'Bypass'}</button>
              <button type="button" class="mini-btn danger" data-q-plugin-del="${esc(pn.id)}" title="Remove plugin node from map">×</button>
            </div>
            <div class="ch-stepper-bar">
              <div class="ch-stepper" title="Active plugin INPUT channels (plugin reports ${rt.numInputs || 2} in)">
                <button type="button" class="ch-stepper-btn" data-q-pl-ch="${esc(pn.id)}" data-dir="in" data-delta="-1" ${inChCnt <= 1 ? 'disabled' : ''}>−</button>
                <span>IN ${inChCnt}ch</span>
                <button type="button" class="ch-stepper-btn" data-q-pl-ch="${esc(pn.id)}" data-dir="in" data-delta="1" ${inChCnt >= maxPlugIn ? 'disabled' : ''}>+</button>
              </div>
              <div class="ch-stepper" title="Active plugin OUTPUT channels (plugin reports ${rt.numOutputs || 2} out)">
                <button type="button" class="ch-stepper-btn" data-q-pl-ch="${esc(pn.id)}" data-dir="out" data-delta="-1" ${outChCnt <= 1 ? 'disabled' : ''}>−</button>
                <span>OUT ${outChCnt}ch</span>
                <button type="button" class="ch-stepper-btn" data-q-pl-ch="${esc(pn.id)}" data-dir="out" data-delta="1" ${outChCnt >= maxPlugOut ? 'disabled' : ''}>+</button>
              </div>
            </div>
            <div class="pl-toggle-row">
              <button type="button" class="pl-toggle-chip ${pn.monoSumInput ? 'on' : ''}" data-q-pl-flag="${esc(pn.id)}" data-flag="monoSumInput" title="Sum L+R input to Mono">Mono</button>
              <button type="button" class="pl-toggle-chip ${pn.swapInputLR ? 'on' : ''}" data-q-pl-flag="${esc(pn.id)}" data-flag="swapInputLR" title="Swap Input L↔R">Swp In</button>
              <button type="button" class="pl-toggle-chip ${pn.swapOutputLR ? 'on' : ''}" data-q-pl-flag="${esc(pn.id)}" data-flag="swapOutputLR" title="Swap Output L↔R">Swp Out</button>
              <button type="button" class="pl-toggle-chip ${pn.invertPhaseL ? 'warn-on' : ''}" data-q-pl-flag="${esc(pn.id)}" data-flag="invertPhaseL" title="Invert polarity Ch 1 (L)">ØL</button>
              <button type="button" class="pl-toggle-chip ${pn.invertPhaseR ? 'warn-on' : ''}" data-q-pl-flag="${esc(pn.id)}" data-flag="invertPhaseR" title="Invert polarity Ch 2 (R)">ØR</button>
            </div>
            <div style="display:flex;gap:5px;align-items:center">
              <input type="range" class="ctrl-slider" data-q-plugin-gain="${esc(pn.id)}" min="-60" max="24" step="0.5" value="${pn.gainDb}" data-tip="Adjust plugin output Gain (dB)" />
              <span class="q-val" data-q-val-for="plug:${esc(pn.id)}">${pn.gainDb}dB</span>
            </div>
          </div>`;
        }
      } else if (n.category === 'RouterBus' && s) {
        const [pidStr, busId] = (n.refId || '').split('|');
        const router = (s.virtualRouters || []).find(r => String(r.processId) === pidStr);
        const bus = router?.buses?.find(b => b.busId === busId);
        if (bus) {
          controlsHtml = `<div class="node-quick-controls">
            <input type="range" class="ctrl-slider" data-q-vm-gain="Bus[${bus.index}].Gain" data-q-vm-key="${esc(n.refId)}" min="-60" max="12" step="0.5" value="${bus.gainDb}" data-tip="Adjust Voicemeeter bus gain (dB)" />
            <span class="q-val" data-q-val-for="vm:${esc(n.refId)}">${bus.gainDb}dB</span>
            <button type="button" class="mini-btn ${bus.isMuted ? 'danger active' : ''}" data-q-vm-param="Bus[${bus.index}].Mute" data-q-val="${bus.isMuted ? 0 : 1}">${bus.isMuted ? 'Unmute' : 'Mute'}</button>
            <button type="button" class="mini-btn" data-q-vm-param="Command.Restart" data-q-val="1" data-tip="Restart Voicemeeter audio engine">Restart</button>
          </div>`;
        }
      }

      return `${chips.length ? `<div class="node-chips">${chips.join('')}</div>` : ''}${controlsHtml}`;
    };

    // Render node cards
    nodesLayer.innerHTML = nodes.map(n => {
      const pos = state.nodePositions.get(n.id);
      if (!pos) return '';
      const isExpanded = n.id === state.selectedNodeId;
      const isEp = n.category.startsWith('Endpoint');
      const flowCls = n.flow === 'Capture' ? 'capture' : (n.flow === 'Bidirectional' ? 'bidirectional' : 'render');
      const offCls = isNodeOnline(n) ? '' : 'offline';
      const sigCls = n.hasLiveAudio ? 'live-audio' : (n.isActiveSignal ? 'active-signal' : '');
      const expCls = isExpanded ? 'selected selected-expanded' : '';
      const multiCls = state.selectedMultiIds.has(n.id) ? 'multi-selected' : '';
      const healthCls = n.healthLevel === 'error' ? 'health-error' : (n.healthLevel === 'warn' ? 'health-warn' : '');
      const healthDot = n.healthLevel
        ? `<span class="node-health-dot ${n.healthLevel}" data-tip="${esc((n.healthIssues || []).join('\n'))}">!</span>`
        : '';
      const badgeCls = n.hasLiveAudio ? 'live' : ((n.badge === 'BYPASSED' || n.badge === 'MUTED') ? 'warn' : (n.isActiveSignal ? 'stream' : ''));
      const badgeMutedCls = n.badge === 'MUTED' ? 'muted-b' : '';
      const hasMeter = n.category === 'App' || n.category === 'WASAPI' || isEp || n.category === 'RouterBus' || n.category === 'Plugin';
      const isAppCard = n.category === 'App';
      const isWasapiHub = n.category === 'WASAPI';
      const hasApisLine = false;
      const pct = peakToMeterPct(n.peakLevel);
      const mainSub = n.subtitle;

      if (n.category === 'AppGroup') {
        const hasExpRow = (n._groupedApps || []).some(({ node: an }) => state.selectedGroupItemId === an.id);
        const rowsHtml = (n._groupedApps || []).map(({ node: an, sess }) => {
          const dotCls = an.hasLiveAudio ? 'live' : (an.isActiveSignal ? 'stream' : '');
          const isRowExp = state.selectedGroupItemId === an.id;
          const appDisp = sess.friendlyAppName || sess.processName;
          const tip = `${appDisp} (PID ${sess.processId}) · WASAPI${sess.loadedLegacyDlls?.length ? ` (DLLs: ${sess.loadedLegacyDlls.join(', ')})` : ''} · Vol ${Math.round(sess.volumeScalar * 100)}%${an.metrics?.Peak ? ` · ${an.metrics.Peak}` : ''}`;
          const rowPorts = state.snapshot?.plugins?.enabled
            ? `<span class="port-handle row-port in-port" data-port-node="${esc(an.id)}" data-port-dir="in" title="Drop wire into ${esc(appDisp)}"></span><span class="port-handle row-port out-port" data-port-node="${esc(an.id)}" data-port-dir="out" title="Drag wire from ${esc(appDisp)}"></span>`
            : '';
          const icoHtml = sess.iconDataUrl
            ? `<img class="app-stack-ico" src="${sess.iconDataUrl}" alt="" />`
            : '';
          return `<div class="dev-row-wrap">
            <div class="app-stack-row ${isRowExp ? 'row-active' : ''}" data-stack-sess="${esc(sess.key)}" data-row-node-id="${esc(an.id)}" data-tip="${esc(tip)}">
              ${rowPorts}
              <span class="app-stack-dot ${dotCls}"></span>
              ${icoHtml}
              <span class="app-stack-name">${esc(appDisp)}</span>
              <span class="app-stack-vol">${sess.isMuted ? 'M' : `${Math.round(sess.volumeScalar * 100)}%`}</span>
              <button type="button" class="app-stack-mute ${sess.isMuted ? 'muted' : ''}" data-q-sess-mute="${esc(sess.key)}" data-cur="${sess.isMuted ? 1 : 0}" title="${sess.isMuted ? 'Unmute' : 'Mute'} ${esc(appDisp)}">M</button>
            </div>
            ${isRowExp ? `<div class="dev-row-expanded">${buildExpandedDetailsHtml(an)}</div>` : ''}
          </div>`;
        }).join('');
        const grpHealth = (n._groupedApps || []).some(({ node: an }) => an.healthLevel === 'error') ? 'error'
          : ((n._groupedApps || []).some(({ node: an }) => an.healthLevel === 'warn') ? 'warn' : '');
        const grpHCls = grpHealth === 'error' ? 'health-error' : (grpHealth === 'warn' ? 'health-warn' : '');
        return `<div class="node-card dev-group-card ${flowCls} ${sigCls} ${multiCls} ${grpHCls} ${hasExpRow ? 'has-expanded-row' : (isExpanded ? 'selected' : '')}"
                     data-id="${esc(n.id)}"
                     style="left:${pos.x}px;top:${pos.y}px;min-height:${pos.h}px">
          <div class="node-top">
            <div class="node-title" title="${esc(n.title)}">${esc(n.title)}</div>
            <div class="node-badge ${badgeCls}">${esc(n.badge)}</div>
          </div>
          <div class="app-stack-list">${rowsHtml}</div>
        </div>`;
      }

      if (n.category === 'DeviceGroup') {
        const hasExpRow = (n._groupedItems || []).some(it => state.selectedGroupItemId === it.id);
        const rowsHtml = (n._groupedItems || []).map(it => {
          const dCls = it.healthLevel === 'error' ? 'error' : (it.hasLiveAudio ? 'live' : (it.healthLevel === 'warn' ? 'warn' : (it.isActiveSignal ? 'stream' : '')));
          const epHint = (it.subtitle || '').split('·')[0].trim().replace(/\s*\(VB-Audio [^)]+\)$/i, '').replace(/^Voicemeeter\s+/i, 'VM ');
          let shortName;
          if (it.layer === 1) {
            const apiTag = it.category === 'WASAPI' ? 'WASAPI' : (it.category === 'DirectSound' ? 'DS' : it.title.replace('MME waveOut', 'MME').replace('MME waveIn', 'MME'));
            shortName = `${apiTag} · ${epHint || it.title}`;
          } else {
            shortName = it.title
              .replace(/^Voicemeeter\s+/i, 'VM ')
              .replace(/\s*\(VB-Audio [^)]+\)$/i, '')
              .replace(/^Speaker\s*·\s*/i, '')
              .replace(/^LineConnector\s*·\s*/i, '');
          }
          const metaTxt = it.category === 'KSTopology' ? (it.badge || '').replace(' KS parts', 'p')
            : (it.layer === 1 ? '' : (it.metrics?.SR || it.metrics?.Version || it.badge || ''));
          const isRowExp = state.selectedGroupItemId === it.id;
          const wf = state.wireDragFilter;
          const rowCompat = wf && isWireTargetCompatible(wf.fromNodeId, wf.fromDir, it.id, it);
          const rowCompatCls = wf ? (it.id === wf.fromNodeId ? '' : (rowCompat ? 'row-compat' : 'row-incompat')) : '';
          const rowPorts = state.snapshot?.plugins?.enabled
            ? `<span class="port-handle row-port in-port" data-port-node="${esc(it.id)}" data-port-dir="in" title="Drop Plugin Output into ${esc(shortName)}"></span><span class="port-handle row-port out-port" data-port-node="${esc(it.id)}" data-port-dir="out" title="Drag wire from ${esc(shortName)} to Plugin Input"></span>`
            : '';
          return `<div class="dev-row-wrap">
            <div class="dev-group-row ${isRowExp ? 'row-active' : ''} ${rowCompatCls}" data-dg-ref-type="${esc(it.refType)}" data-dg-ref-id="${esc(it.refId)}" data-dg-node-id="${esc(it.id)}" data-row-node-id="${esc(it.id)}" data-tip="${esc(`${it.title}\n${it.subtitle}`)}">
              ${rowPorts}
              <span class="dev-row-dot ${dCls}"></span>
              <span class="dev-row-name">${esc(shortName)}</span>
              ${metaTxt ? `<span class="dev-row-meta">${esc(metaTxt)}</span>` : ''}
            </div>
            ${isRowExp ? `<div class="dev-row-expanded">${buildExpandedDetailsHtml(it)}</div>` : ''}
          </div>`;
        }).join('');
        const gPinned = state.pinnedNodeIds.has(n.id);
        const gPinChip = gPinned ? `<span class="pin-chip" title="Pinned — stays visible across all filters">📌</span>` : '';
        const gWireCls = (() => {
          const wf = state.wireDragFilter;
          if (!wf) return '';
          if (n._groupedItems.some(it => it.id === wf.fromNodeId)) return 'wire-source';
          const anyOk = n._groupedItems.some(it => isWireTargetCompatible(wf.fromNodeId, wf.fromDir, it.id, it));
          return anyOk ? `wire-compat ${wf.fromDir === 'in' ? 'wire-compat-in' : ''}` : 'wire-incompat';
        })();
        return `<div class="node-card dev-group-card ${flowCls} ${offCls} ${sigCls} ${healthCls} ${gPinned ? 'pinned-node' : ''} ${gWireCls} ${hasExpRow ? 'has-expanded-row' : (isExpanded ? 'selected' : '')}"
                     data-id="${esc(n.id)}"
                     style="left:${pos.x}px;top:${pos.y}px;min-height:${pos.h}px">
          <div class="node-top">
            ${healthDot}
            ${gPinChip}
            <div class="node-title" title="${esc(n.title)}">${esc(n.title)}</div>
            <div class="node-badge ${badgeCls}">${esc(n.badge)}</div>
          </div>
          <div class="dev-group-list">${rowsHtml}</div>
        </div>`;
      }

      const plugCls = n.category === 'Plugin' ? 'plugin-card' : '';
      const isPinned = state.pinnedNodeIds.has(n.id);
      const pinChip = isPinned ? `<span class="pin-chip" title="Pinned — stays visible across all filters">📌</span>` : '';
      const wireCls = (() => {
        const wf = state.wireDragFilter;
        if (!wf) return '';
        if (n.id === wf.fromNodeId) return 'wire-source';
        const ok = isWireTargetCompatible(wf.fromNodeId, wf.fromDir, n.id, n);
        return ok ? `wire-compat ${wf.fromDir === 'in' ? 'wire-compat-in' : ''} ${n._revealedForWire ? 'wire-revealed' : ''}` : 'wire-incompat';
      })();
      const revealedTag = n._revealedForWire ? `<span class="wire-revealed-tag">Hidden</span>` : '';
      const canWireNode = n.category === 'Plugin' ||
        n.category === 'App' ||
        n.category.startsWith('Endpoint') ||
        n.category === 'KSTopology' ||
        ((n.category === 'MME' || n.category === 'DirectSound' || n.category === 'ASIO') && (!!n.metrics?.MappedEndpointId || !!n.metrics?.MappedCaptureEndpointId));
      const wirePortsHtml = ((state.snapshot?.plugins?.enabled || n.category === 'App') && canWireNode)
        ? (n.category === 'App'
            ? `<div class="port-handle out-port" data-port-node="${esc(n.id)}" data-port-dir="out" title="Drag wire onto an Endpoint to route this app (IAudioPolicyConfig)"></div>`
            : `<div class="port-handle in-port" data-port-node="${esc(n.id)}" data-port-dir="in" title="${n.category === 'Plugin' ? 'Plugin Input — drag or drop wire here' : 'Drop Plugin Output or App wire here'}"></div><div class="port-handle out-port" data-port-node="${esc(n.id)}" data-port-dir="out" title="${n.category === 'Plugin' ? 'Drag wire from Plugin Output to target node' : 'Drag wire to a Plugin Input'}"></div>`)
        : '';

      // Render ASIO channels:
      // - For Voicemeeter INSERT drivers (22ch/34ch), group into INDIVIDUAL Strip sub-cards (IN#1..IN#8) inside 1 container card!
      // - Each individual Left/Right/Surround channel keeps its own .port-handle.row-port connector (ZERO scrollbars!).
      let asioChHtml = '';
      if (n.category === 'ASIO' && Array.isArray(n._asioChannels) && n._asioChannels.length > 0) {
        const dir = n._asioDir; // 'in' | 'out'
        const hasOutMap = !!n.metrics?.MappedEndpointId;
        const hasInMap = !!n.metrics?.MappedCaptureEndpointId;
        const isInsert = /insert/i.test(n.refId || n.title || '');
        const epTargetName = dir === 'in'
          ? (hasInMap ? (state.snapshot.endpoints.find(e => e.id === n.metrics.MappedCaptureEndpointId)?.friendlyName || '') : '')
          : (hasOutMap ? (state.snapshot.endpoints.find(e => e.id === n.metrics.MappedEndpointId)?.friendlyName || '') : '');
        const wf = state.wireDragFilter;
        const vmStrips = state.snapshot?.virtualRouters?.[0]?.strips || [];
        const renderChRow = (chName, idx, shortLabel) => {
          const chId = `asio:${n.refId}:${dir}:${idx}`;
          const portDir = dir === 'in' ? 'out' : 'in';
          const showPort = !!state.snapshot?.plugins?.enabled;
          const rowCompat = wf && isWireTargetCompatible(wf.fromNodeId, wf.fromDir, chId, n);
          const rowCompatCls = wf ? (chId === wf.fromNodeId ? '' : (rowCompat ? 'row-compat' : 'row-incompat')) : '';
          const tagCls = isInsert ? (dir === 'in' ? 'send' : 'ret') : (epTargetName ? (dir === 'in' ? 'cap' : 'ren') : 'ins');
          const tagTxt = isInsert ? (dir === 'in' ? 'SEND' : 'RET') : `Ch${idx + 1}`;
          const tip = isInsert
            ? `#${idx + 1} ${chName} — Native IASIO ${dir === 'in' ? 'Insert Send → VST Input' : 'VST Output → Insert Return'} (enable PATCH INSERT in Voicemeeter)`
            : `#${idx + 1} ${chName}${epTargetName ? ` → ${epTargetName}` : ''} (Drag port to wire VST/DSP)`;
          // Default Layer 1 ASIO channel dots to the RIGHT edge facing Layers 2/3/5 so dots match wire direction cleanly!
          const defaultSideCls = 'port-side-right';
          return `<div class="asio-ch-row ${rowCompatCls}" data-row-node-id="${esc(chId)}" data-tip="${esc(tip)}">
            ${showPort ? `<span class="port-handle row-port unconn-dim ${portDir === 'in' ? 'in-port' : 'out-port'} ${defaultSideCls}" data-port-node="${esc(chId)}" data-port-dir="${portDir}" title="${dir === 'in' ? `Drag #${idx + 1} ${chName} to Plugin Input pin` : `Drop Plugin Output pin into #${idx + 1} ${chName}`}"></span>` : ''}
            <span class="asio-ch-idx">#${idx + 1}</span>
            <span class="asio-ch-name">${esc(shortLabel || chName)}</span>
            <span class="asio-ch-tag ${tagCls}">${tagTxt}</span>
          </div>`;
        };

        if (isInsert) {
          const groups = new Map();
          n._asioChannels.forEach((chName, idx) => {
            const m = chName.match(/^IN#(\d+)\s*(.*)$/i);
            const stripNum = m ? parseInt(m[1], 10) : 1;
            const roleLbl = m ? (m[2].trim() || `Ch ${idx + 1}`) : chName;
            if (!groups.has(stripNum)) groups.set(stripNum, []);
            groups.get(stripNum).push({ chName, idx, roleLbl });
          });

          // Find which strip numbers actually have a connected wire to any Plugin node!
          const connectedStrips = new Set();
          for (const e of edges) {
            if (e.fromId === n.id && e._origFromId) {
              const cm = e._origFromId.match(/:(\d+)$/);
              if (cm) {
                const cIdx = parseInt(cm[1], 10);
                const cName = n._asioChannels[cIdx] || '';
                const sm = cName.match(/^IN#(\d+)/i);
                if (sm) connectedStrips.add(parseInt(sm[1], 10));
              }
            }
            if (e.toId === n.id && e._origToId) {
              const cm = e._origToId.match(/:(\d+)$/);
              if (cm) {
                const cIdx = parseInt(cm[1], 10);
                const cName = n._asioChannels[cIdx] || '';
                const sm = cName.match(/^IN#(\d+)/i);
                if (sm) connectedStrips.add(parseInt(sm[1], 10));
              }
            }
          }
          // Default collapsed when at least 1 strip is connected (user can expand/collapse anytime; also expand during wire drag!)
          const isForceExp = !!state.wireDragFilter || state.expandedAsioIds.has(n.id);
          const isCollapsed = connectedStrips.size > 0 && !isForceExp;
          const allEntries = [...groups.entries()].sort((a, b) => a[0] - b[0]);
          const shownEntries = isCollapsed ? allEntries.filter(([sNum]) => connectedStrips.has(sNum)) : allEntries;
          const hiddenCnt = allEntries.length - shownEntries.length;

          const vmRouter0 = state.snapshot?.virtualRouters?.[0];
          const insStates = vmRouter0?.insertChannels || [];
          const stripCardsHtml = shownEntries.map(([sNum, chs]) => {
            const vmSt = vmStrips.find(st => st.index === sNum - 1);
            const stName = vmSt?.name || `Voicemeeter Strip ${sNum}`;
            const chIndices = chs.map(c => c.idx);
            const allInsOn = chIndices.length > 0 && chIndices.every(i => !!insStates[i]);
            const anyInsOn = chIndices.some(i => !!insStates[i]);
            const insBtn = vmRouter0
              ? `<button type="button" class="vm-ins-btn ${allInsOn ? 'on' : (anyInsOn ? 'partial' : '')}" data-q-vm-ins="${chIndices.join(',')}" data-val="${allInsOn ? 0 : 1}" data-tip="1-click toggle Voicemeeter Patch.insert for ${esc(stName)} (channels ${chIndices.map(i => '#' + (i + 1)).join(', ')})">${allInsOn ? 'i ON' : 'i OFF'}</button>`
              : '';
            return `<div class="asio-strip-card">
              <div class="asio-strip-head">
                <span class="asio-strip-idx">IN#${sNum}</span>
                <span class="asio-strip-name" title="${esc(stName)}">${esc(stName)}</span>
                ${insBtn}
                <span class="asio-strip-cnt">${chs.length}ch</span>
              </div>
              ${chs.map(c => renderChRow(c.chName, c.idx, c.roleLbl)).join('')}
            </div>`;
          }).join('');
          const postFxBtn = vmRouter0
            ? `<button type="button" class="vm-ins-btn ${vmRouter0.postFxInsert ? 'on' : ''}" data-q-vm-param="Patch.PostFxInsert" data-q-val="${vmRouter0.postFxInsert ? 0 : 1}" data-tip="Toggle Voicemeeter Insert tap point between PRE-FX and POST-FX.">${vmRouter0.postFxInsert ? 'POST' : 'PRE'}</button>`
            : '';
          const toggleLbl = isCollapsed
            ? `▸ Expand (+${hiddenCnt})`
            : (connectedStrips.size > 0 ? '▾ Connected Only' : '▾ Collapse');
          const subHdr = `<div class="asio-collapse-bar">
            <span style="font-size:9px;font-weight:700;color:#c4b5fd">${dir === 'in' ? 'INSERT SEND → VST IN' : 'INSERT RETURN ← VST OUT'}</span>
            <span style="display:flex;gap:3px;align-items:center">
              ${postFxBtn}
              ${connectedStrips.size > 0 ? `<button type="button" class="asio-collapse-btn" data-q-asio-toggle="${esc(n.id)}" data-tip="Toggle between connected strips only and all ${allEntries.length} Voicemeeter strips.">${toggleLbl}</button>` : `<span style="font-size:9px;color:var(--text-muted)">${allEntries.length} Strips</span>`}
            </span>
          </div>`;
          const footNote = (isCollapsed && hiddenCnt > 0)
            ? `<div class="asio-collapsed-note">${hiddenCnt} unconnected strip${hiddenCnt === 1 ? '' : 's'} hidden — click Expand to wire</div>`
            : '';
          asioChHtml = `<div class="asio-strip-grid">${subHdr}${stripCardsHtml}${footNote}</div>`;
        } else {
          const rows = n._asioChannels.map((chName, idx) => renderChRow(chName, idx, chName)).join('');
          const subHdr = epTargetName
            ? `<div style="font-size:9px;font-weight:700;padding:0 4px 2px;color:${dir === 'in' ? 'var(--capture)' : 'var(--render)'}">${dir === 'in' ? 'CAPTURE ←' : 'RENDER →'} ${esc(epTargetName.replace(/\s*\(VB-Audio [^)]+\)$/i, ''))}</div>`
            : `<div style="font-size:9px;font-weight:700;padding:0 4px 2px;color:#c4b5fd">Native IASIO ${dir === 'in' ? 'Input' : 'Output'} Channels</div>`;
          asioChHtml = `<div class="asio-ch-list">${subHdr}${rows}</div>`;
        }
      }

      // Render explicit per-channel L / R / Ch 3..N wire ports directly on EVERY Plugin node card!
      // Dynamically place BOTH IN and OUT pins on the SAME side when source & target are on the same side (e.g. Insert Send & Return both LEFT of plugin)!
      let pluginPinsHtml = '';
      if (n.category === 'Plugin' && state.snapshot?.plugins?.enabled) {
        const pn = (state.snapshot.plugins.nodes || []).find(x => x.id === n.refId);
        if (pn) {
          const inCnt = Math.max(1, Math.min(8, pn.inputChannels || 2));
          const outCnt = Math.max(1, Math.min(8, pn.outputChannels || 2));
          const inMap = Array.isArray(pn.inputChannelMap) ? pn.inputChannelMap : [];
          const outMap = Array.isArray(pn.outputChannelMap) ? pn.outputChannelMap : [];
          const inOff = Number(pn.inputChannelOffset || 0);
          const outOff = Number(pn.outputChannelOffset || 0);
          const slotLabel = (i, total) => total === 1 ? 'Mono' : (i === 0 ? 'L' : (i === 1 ? 'R' : `Ch${i + 1}`));
          const inEdgeObj = edges.find(e => e.toId === n.id && e.kind === 'PluginIn');
          const outEdgeObj = edges.find(e => e.fromId === n.id && e.kind === 'PluginOut');
          const inSrcPos = inEdgeObj ? state.nodePositions.get(inEdgeObj.fromId) : null;
          const outDstPos = outEdgeObj ? state.nodePositions.get(outEdgeObj.toId) : null;
          const inGoesRight = !!(inSrcPos && inSrcPos.x > pos.x);
          const outGoesLeft = !!(outDstPos && outDstPos.x < pos.x);
          const sideCls = (!inGoesRight && outGoesLeft) ? 'same-left' : ((inGoesRight && !outGoesLeft) ? 'same-right' : '');

          const inPins = Array.from({ length: inCnt }, (_, i) => {
            const chNum = ((i < inMap.length && inMap[i] >= 0) ? inMap[i] : (inOff + i)) + 1;
            const pid = `plugin:${pn.id}:in:${i}`;
            return `<div class="plugin-io-pin in" data-row-node-id="${esc(pid)}" data-pin-side="${inGoesRight ? 'right' : 'left'}" title="Drop source wire onto Plugin In ${i + 1} (${slotLabel(i, inCnt)})">
              <span class="port-handle row-port in-port" data-port-node="${esc(pid)}" data-port-dir="in"></span>
              <span class="pin-slot">${slotLabel(i, inCnt)}</span>
              <span class="pin-map">${pn.inputSourceId ? `←#${chNum}` : ''}</span>
            </div>`;
          }).join('');
          const outPins = Array.from({ length: outCnt }, (_, i) => {
            const chNum = ((i < outMap.length && outMap[i] >= 0) ? outMap[i] : (outOff + i)) + 1;
            const pid = `plugin:${pn.id}:out:${i}`;
            return `<div class="plugin-io-pin out" data-row-node-id="${esc(pid)}" data-pin-side="${outGoesLeft ? 'left' : 'right'}" title="Drag Plugin Out ${i + 1} (${slotLabel(i, outCnt)}) to target channel">
              <span class="pin-map">${pn.outputTargetId ? `#${chNum}→` : ''}</span>
              <span class="pin-slot">${slotLabel(i, outCnt)}</span>
              <span class="port-handle row-port out-port" data-port-node="${esc(pid)}" data-port-dir="out"></span>
            </div>`;
          }).join('');
          pluginPinsHtml = `<div class="plugin-io-grid ${sideCls}">
            <div class="plugin-io-col"><div class="plugin-io-hdr in"><span>IN (${inCnt})</span></div>${inPins}</div>
            <div class="plugin-io-col"><div class="plugin-io-hdr out"><span>OUT (${outCnt})</span></div>${outPins}</div>
          </div>`;
        }
      }
      // Real native Windows app icon for Layer 0 Application cards
      let appIconHtml = '';
      if (n.category === 'App' && state.snapshot?.sessions) {
        const sessObj = state.snapshot.sessions.find(x => x.key === n.refId) ||
          state.snapshot.sessions.find(x => String(x.processId) === n.metrics?.PID && n.metrics?.PID !== '0');
        if (sessObj?.iconDataUrl) {
          appIconHtml = `<img class="app-node-ico" src="${sessObj.iconDataUrl}" alt="" />`;
        } else {
          const init = (n.title || 'A').trim().slice(0, 1).toUpperCase();
          appIconHtml = `<span class="app-node-ico-fb">${esc(init)}</span>`;
        }
      }
      const finalWirePortsHtml = (asioChHtml || pluginPinsHtml) ? '' : wirePortsHtml;
      if (!state.clipLatches) state.clipLatches = new Map();
      if (n.peakLevel >= 0.985) {
        const prevC = state.clipLatches.get(n.id) || 0;
        if (n.peakLevel > prevC) state.clipLatches.set(n.id, n.peakLevel);
      }
      const latchedPeak = state.clipLatches.get(n.id) || 0;
      const isClipping = n.peakLevel >= 0.985 || latchedPeak > 0;
      const isHot = !isClipping && n.peakLevel >= 0.89;
      const dbShort = formatDbShort(n.peakLevel);
      const holdPeak = isAppCard ? updatePeakHold(n.id, n.peakLevel || 0) : 0;
      const holdPct = peakToMeterPct(holdPeak);
      const clipPillHtml = isClipping
        ? `<button type="button" class="clip-pill" data-clear-clip="${esc(n.id)}" data-tip="0 dBFS clean limit reached (${(20 * Math.log10(Math.max(n.peakLevel, latchedPeak))).toFixed(1)} dBFS)! Click to clear clip latch.">CLIP 0dB</button>`
        : (isHot ? `<span class="clip-pill hot" data-tip="Near 0 dBFS clean limit (${dbShort}) — reduce gain slightly for headroom.">HOT</span>` : '');
      const diagSummary = (msg) => {
        if (/CLIPPING|0 dBFS/i.test(msg)) return 'CLIP 0dB';
        if (/Near 0 dBFS/i.test(msg)) return 'HOT ≈0dB';
        if (/Route change pending/i.test(msg)) return 'RESTART TO MOVE';
        if (/volume is 0%/i.test(msg)) return '0% VOL';
        if (/MUTED/i.test(msg)) return 'MUTED';
        if (/volume is at 0%/i.test(msg)) return '0% VOL';
        if (/Channel mismatch/i.test(msg)) {
          const m = msg.match(/(\d+ch).*?(\d+ch)/i);
          return m ? `CH ${m[1]}≠${m[2]}` : 'CH MISMATCH';
        }
        if (/SRC active|SR mismatch|Sample rate mismatch|≠/i.test(msg)) {
          const m = msg.match(/(\d{4,6})\s*Hz.*?(\d{4,6})\s*Hz/);
          if (m) {
            const a = Math.round(Number(m[1]) / 1000 * 10) / 10;
            const b = Math.round(Number(m[2]) / 1000 * 10) / 10;
            const lo = Math.min(a, b), hi = Math.max(a, b);
            const srcTag = /VB-Audio internal/i.test(msg) ? 'VB'
              : (/Bus\s+([AB]\d)/i.test(msg) ? msg.match(/Bus\s+([AB]\d)/i)[1]
              : (/Mix\s+\d/i.test(msg) ? 'MIX' : 'SR'));
            return `${srcTag} ${lo}k≠${hi}k`;
          }
          return 'SR MISMATCH';
        }
        if (/Bit-depth/i.test(msg)) return 'BIT TRUNC';
        if (/downmix/i.test(msg)) return 'DOWNMIX';
        if (/Idle sleep/i.test(msg)) return 'IDLE SLEEP';
        if (/HFP|HSP/i.test(msg)) return 'BT HFP';
        if (/High latency/i.test(msg)) return 'HIGH LAT';
        if (/XRUN/i.test(msg)) return 'XRUNS';
        if (/CPU/i.test(msg)) return 'HIGH CPU';
        if (/Missing ASIO|Driver problem/i.test(msg)) return 'DRIVER ERR';
        if (/Voice Clarity|Windows 11 effects/i.test(msg)) return 'FX ON';
        if (/Allow Exclusive/i.test(msg)) return 'Ex.A OFF';
        return msg.length > 18 ? msg.slice(0, 16) + '…' : msg;
      };
      const shownIssues = (n.healthIssues || []).filter(m => !/CLIPPING|0 dBFS/i.test(m) || !isClipping);
      const dedupMap = new Map();
      for (const m of shownIssues) {
        const key = diagSummary(m);
        const isErr = /MUTED|DRIVER ERR|Missing ASIO|\b0 Hz\b|CLIPPING/i.test(m);
        if (!dedupMap.has(key)) dedupMap.set(key, { key, count: 1, isErr, msgs: [m] });
        else {
          const ex = dedupMap.get(key);
          ex.count++;
          if (isErr) ex.isErr = true;
          ex.msgs.push(m);
        }
      }
      const dedupList = [...dedupMap.values()];
      const maxPills = isExpanded ? 4 : 2;
      const diagStripHtml = dedupList.length > 0
        ? `<div class="node-diag-strip">${dedupList.slice(0, maxPills).map(d => {
            return `<span class="node-diag-pill ${d.isErr ? 'error' : 'warn'}" data-tip="${esc(d.msgs.join('\n'))}">${d.isErr ? '✕' : '⚠'} ${esc(d.key)}${d.count > 1 ? ` ×${d.count}` : ''}</span>`;
          }).join('')}${dedupList.length > maxPills ? `<span class="node-diag-pill warn" data-tip="${esc(shownIssues.join('\n'))}">+${dedupList.length - maxPills}</span>` : ''}</div>`
        : '';
      const appFlowPill = (isAppCard || isWasapiHub || isEp || n.category === 'RouterBus' || n.category === 'APO' || n.category === 'KSTopology')
        ? `<span class="app-flow-tag ${n.flow === 'Capture' ? 'in' : (n.flow === 'Bidirectional' ? 'io' : 'out')}">${n.flow === 'Capture' ? 'IN' : (n.flow === 'Bidirectional' ? 'I/O' : 'OUT')}</span>`
        : '';
      const wasapiModePill = (isWasapiHub && n.metrics?.ModeShort)
        ? `<span class="app-cnt-pill" title="WASAPI transport mode: ${esc(n.metrics.Mode || n.metrics.ModeShort)}">${esc(n.metrics.ModeShort)}</span>`
        : '';
      const appCntPill = (isAppCard && Array.isArray(n._memberSessions) && n._memberSessions.length > 1)
        ? `<span class="app-cnt-pill" title="${n._memberSessions.length} active endpoints grouped under this PID">×${n._memberSessions.length}</span>`
        : '';
      const appWinTitleHtml = (isAppCard && n.metrics?.WindowTitle)
        ? `<div class="app-win-title" title="${esc(n.metrics.WindowTitle)}">${esc(n.metrics.WindowTitle)}</div>`
        : '';
      const appLegacyTip = ((isAppCard || isWasapiHub) && n.metrics?.LoadedDLLs)
        ? `\nLoaded legacy DLLs (process-wide): ${n.metrics.LoadedDLLs}`
        : '';
      const appMeterHtml = (() => {
        const isMutedApp = n.metrics?.Muted === 'true';
        const volPctLbl = isMutedApp ? 'MUTE' : `${n.metrics?.VolPct ?? 100}%`;
        const isStereo = n.metrics?.PeakR !== undefined;
        const pkL = Number(n.metrics?.PeakL ?? n.peakLevel ?? 0);
        const pkR = Number(n.metrics?.PeakR ?? n.peakLevel ?? 0);
        const pL = isMutedApp ? 0 : peakToMeterPct(pkL);
        const pR = isMutedApp ? 0 : peakToMeterPct(pkR);
        const holdPL = peakToMeterPct(updatePeakHold(`${n.id}:L`, isMutedApp ? 0 : pkL));
        const holdPR = peakToMeterPct(updatePeakHold(`${n.id}:R`, isMutedApp ? 0 : pkR));
        const muteSvg = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.6"><path d="M2.5 6h2.6l3.4-2.8v9.6L5.1 10H2.5z"/><path class="sp-wave" d="M11 5.2a4 4 0 0 1 0 5.6"/><path class="sp-x" d="M11 6l3.2 4M14.2 6L11 10"/></svg>`;
        const barsHtml = isStereo
          ? `<div class="meter-stereo">
              <div class="meter-bar stereo-lane ${isClipping ? 'has-clip' : ''}"><div class="meter-fill ch-l" style="clip-path:inset(0 ${100 - pL}% 0 0)"></div><span class="meter-peak-hold ch-l" style="left:${holdPL}%;opacity:${holdPL > 0 ? 1 : 0}"></span></div>
              <div class="meter-bar stereo-lane ${isClipping ? 'has-clip' : ''}"><div class="meter-fill ch-r" style="clip-path:inset(0 ${100 - pR}% 0 0)"></div><span class="meter-peak-hold ch-r" style="left:${holdPR}%;opacity:${holdPR > 0 ? 1 : 0}"></span></div>
            </div>`
          : `<div class="meter-bar meter-ticks ${isClipping ? 'has-clip' : ''}" style="flex:1;margin-top:0"><div class="meter-fill" style="clip-path:inset(0 ${100 - pct}% 0 0)"></div><span class="meter-peak-hold" style="left:${holdPct}%;opacity:${holdPct > 0 ? 1 : 0}"></span></div>`;
        return `<div class="node-db-row app-meter-row">
          <button type="button" class="app-inline-mute ${isMutedApp ? 'muted' : ''}" data-q-sess-mute="${esc(n.refId)}" data-cur="${isMutedApp ? 1 : 0}" title="${isMutedApp ? 'Unmute app' : 'Mute app'}">${muteSvg}</button>
          <span class="app-vol-pct ${isMutedApp ? 'muted' : ''}" title="Mouse wheel over card to adjust volume">${volPctLbl}</span>
          ${barsHtml}
          <span class="node-db-val ${isClipping ? 'clip' : (isHot ? 'hot' : '')}">${dbShort}</span>
          ${clipPillHtml}
        </div>`;
      })();
      const epMeterRowHtml = (() => {
        const isMutedEp = n.metrics?.Muted === 'true';
        const hasVol = n.metrics?.HasVolume === 'true';
        const volPctLbl = isMutedEp ? 'MUTE' : (n.metrics?.VolPct ? `${n.metrics.VolPct}%` : '—');
        const isStereo = n.metrics?.PeakR !== undefined;
        const pkL = Number(n.metrics?.PeakL ?? n.peakLevel ?? 0);
        const pkR = Number(n.metrics?.PeakR ?? n.peakLevel ?? 0);
        const pL = isMutedEp ? 0 : peakToMeterPct(pkL);
        const pR = isMutedEp ? 0 : peakToMeterPct(pkR);
        const holdPL = peakToMeterPct(updatePeakHold(`${n.id}:L`, isMutedEp ? 0 : pkL));
        const holdPR = peakToMeterPct(updatePeakHold(`${n.id}:R`, isMutedEp ? 0 : pkR));
        const holdPEp = peakToMeterPct(updatePeakHold(n.id, isMutedEp ? 0 : (n.peakLevel || 0)));
        const muteSvg = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.6"><path d="M2.5 6h2.6l3.4-2.8v9.6L5.1 10H2.5z"/><path class="sp-wave" d="M11 5.2a4 4 0 0 1 0 5.6"/><path class="sp-x" d="M11 6l3.2 4M14.2 6L11 10"/></svg>`;
        const barsHtml = isStereo
          ? `<div class="meter-stereo">
              <div class="meter-bar stereo-lane ${isClipping ? 'has-clip' : ''}"><div class="meter-fill ch-l" style="clip-path:inset(0 ${100 - pL}% 0 0)"></div><span class="meter-peak-hold ch-l" style="left:${holdPL}%;opacity:${holdPL > 0 ? 1 : 0}"></span></div>
              <div class="meter-bar stereo-lane ${isClipping ? 'has-clip' : ''}"><div class="meter-fill ch-r" style="clip-path:inset(0 ${100 - pR}% 0 0)"></div><span class="meter-peak-hold ch-r" style="left:${holdPR}%;opacity:${holdPR > 0 ? 1 : 0}"></span></div>
            </div>`
          : `<div class="meter-bar meter-ticks ${isClipping ? 'has-clip' : ''}" style="flex:1;margin-top:0"><div class="meter-fill" style="clip-path:inset(0 ${100 - pct}% 0 0)"></div><span class="meter-peak-hold" style="left:${holdPEp}%;opacity:${holdPEp > 0 ? 1 : 0}"></span></div>`;
        if (n.state !== 'Active') {
          return `<div class="ep-bottom-row"><span class="dim mono" style="font-size:9px">${esc(n.state)}</span>${buildEndpointIconStrip(n, isExpanded)}</div>`;
        }
        return `<div class="ep-meter-row">
          ${hasVol ? `<button type="button" class="app-inline-mute ${isMutedEp ? 'muted' : ''}" data-q-ep-mute="${esc(n.refId)}" data-cur="${isMutedEp ? 1 : 0}" title="${isMutedEp ? 'Unmute endpoint' : 'Mute endpoint'}">${muteSvg}</button>` : ''}
          ${hasVol ? `<span class="app-vol-pct ${isMutedEp ? 'muted' : ''}" title="Mouse wheel over meter row to adjust endpoint volume">${volPctLbl}</span>` : ''}
          ${barsHtml}
          <span class="node-db-val ${isClipping ? 'clip' : (isHot ? 'hot' : '')}">${dbShort}</span>
          ${clipPillHtml}
        </div>
        <div class="ep-bottom-row">
          <span class="dim mono" style="font-size:9px">${esc(n.metrics?.VolDb || '')}</span>
          ${buildEndpointIconStrip(n, isExpanded)}
        </div>`;
      })();
      const vmMeterRowHtml = (() => {
        if (n.category !== 'RouterBus') return '';
        const [pidStr, busId] = (n.refId || '').split('|');
        const router = state.snapshot?.virtualRouters?.find(r => String(r.processId) === pidStr);
        const bus = router?.buses?.find(b => b.busId === busId);
        const isMutedVm = n.metrics?.Muted === 'true';
        const gainDb = Number(n.metrics?.GainDb ?? bus?.gainDb ?? 0);
        const gainLbl = isMutedVm ? 'MUTE' : `${gainDb > 0 ? '+' : ''}${gainDb}dB`;
        const pkL = Number(n.metrics?.PeakL ?? n.peakLevel ?? 0);
        const pkR = Number(n.metrics?.PeakR ?? n.peakLevel ?? 0);
        const pL = isMutedVm ? 0 : peakToMeterPct(pkL);
        const pR = isMutedVm ? 0 : peakToMeterPct(pkR);
        const holdPL = peakToMeterPct(updatePeakHold(`${n.id}:L`, isMutedVm ? 0 : pkL));
        const holdPR = peakToMeterPct(updatePeakHold(`${n.id}:R`, isMutedVm ? 0 : pkR));
        const muteSvg = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.6"><path d="M2.5 6h2.6l3.4-2.8v9.6L5.1 10H2.5z"/><path class="sp-wave" d="M11 5.2a4 4 0 0 1 0 5.6"/><path class="sp-x" d="M11 6l3.2 4M14.2 6L11 10"/></svg>`;
        return `<div class="node-db-row vm-meter-row">
          ${bus ? `<button type="button" class="app-inline-mute ${isMutedVm ? 'muted' : ''}" data-q-vm-param="Bus[${bus.index}].Mute" data-q-val="${isMutedVm ? 0 : 1}" title="${isMutedVm ? 'Unmute bus' : 'Mute bus'}">${muteSvg}</button>` : ''}
          <span class="app-vol-pct vm-gain-pill ${isMutedVm ? 'muted' : ''}" title="Mouse wheel over meter row to adjust bus gain (dB)">${gainLbl}</span>
          <div class="meter-stereo">
            <div class="meter-bar stereo-lane ${isClipping ? 'has-clip' : ''}"><div class="meter-fill ch-l" style="clip-path:inset(0 ${100 - pL}% 0 0)"></div><span class="meter-peak-hold ch-l" style="left:${holdPL}%;opacity:${holdPL > 0 ? 1 : 0}"></span></div>
            <div class="meter-bar stereo-lane ${isClipping ? 'has-clip' : ''}"><div class="meter-fill ch-r" style="clip-path:inset(0 ${100 - pR}% 0 0)"></div><span class="meter-peak-hold ch-r" style="left:${holdPR}%;opacity:${holdPR > 0 ? 1 : 0}"></span></div>
          </div>
          <span class="node-db-val ${isClipping ? 'clip' : (isHot ? 'hot' : '')}">${dbShort}</span>
          ${clipPillHtml}
        </div>`;
      })();
      const meterRowHtml = isEp
        ? epMeterRowHtml
        : (isAppCard
            ? appMeterHtml
            : (n.category === 'RouterBus'
                ? vmMeterRowHtml
                : (hasMeter ? `<div class="node-db-row"><div class="meter-bar meter-ticks ${isClipping ? 'has-clip' : ''}" style="flex:1;margin-top:0"><div class="meter-fill" style="clip-path:inset(0 ${100 - pct}% 0 0)"></div></div>${dbShort ? `<span class="node-db-val ${isClipping ? 'clip' : (isHot ? 'hot' : '')}">${dbShort}</span>` : ''}${clipPillHtml}</div>` : '')));
      const ksMetaStripHtml = (() => {
        if (n.category !== 'KSTopology') return '';
        const pills = [];
        if (n.metrics?.ViaVm === 'true') pills.push(`<span class="ks-mini-chip vm" data-tip="Consumed by Voicemeeter DSP router — direct KS bridge is dimmed.">Via VM</span>`);
        if (n.metrics?.JackSummary) {
          const jClr = n.metrics?.JackColor ? `<span class="ks-jack-dot" style="background:${esc(n.metrics.JackColor)}"></span>` : '';
          const jCls = n.metrics?.JackConnected === 'true' ? 'ok' : 'off';
          pills.push(`<span class="ks-mini-chip ${jCls}" data-tip="${esc(n.metrics.JackSummary)}">${jClr}${esc(n.metrics.JackSummary.split(' · ')[0])}${n.metrics?.JackConnected === 'false' ? ' · Unplugged' : ''}</span>`);
        }
        return pills.length ? `<div class="ks-meta-strip">${pills.join('')}</div>` : '';
      })();
      const drvMetaStripHtml = (() => {
        if (n.category !== 'Driver') return '';
        const pills = [];
        const ce = Number(n.metrics?.ConnEps || 0);
        if (ce > 0) pills.push(`<span class="ks-mini-chip ok">${ce} EP${ce === 1 ? '' : 's'}</span>`);
        const slp = Number(n.metrics?.PowerIdleSec || 0);
        if (slp > 0) pills.push(`<span class="ks-mini-chip off" data-tip="PowerSettings idle sleep timeout — may cause wake-up pops/stutter">Sleep ${slp}s</span>`);
        if (n.metrics?.InternalSR) pills.push(`<span class="ks-mini-chip vm">${esc(n.metrics.InternalSR.replace(' Hz', '').replace('000', 'kHz'))}</span>`);
        if (n.metrics?.BtBattery) pills.push(`<span class="ks-mini-chip ${n.metrics?.BtConnected === 'true' ? 'ok' : ''}">${n.metrics?.BtConnected === 'true' ? 'Connected · ' : ''}${esc(n.metrics.BtBattery)}</span>`);
        if (n.metrics?.DriverMissing === 'true') pills.push(`<span class="ks-mini-chip off">Missing .sys</span>`);
        return pills.length ? `<div class="ks-meta-strip">${pills.join('')}</div>` : '';
      })();
      const hwMetaStripHtml = (() => {
        if (n.category !== 'Hardware') return '';
        const pills = [];
        if (n.metrics?.['BT Battery']) pills.push(`<span class="ks-mini-chip ${n.metrics?.['BT Connected'] === 'Yes' ? 'ok' : ''}">${n.metrics?.['BT Connected'] === 'Yes' ? 'Connected · ' : ''}${esc(n.metrics['BT Battery'])}</span>`);
        const jc = Number(n.metrics?.JackCount || 0);
        const jp = Number(n.metrics?.JackPlugged || 0);
        if (jc > 0) pills.push(`<span class="ks-mini-chip ${jp > 0 ? 'ok' : 'off'}">${jp}/${jc} jack${jc === 1 ? '' : 's'} plugged</span>`);
        return pills.length ? `<div class="ks-meta-strip">${pills.join('')}</div>` : '';
      })();
      return `<div class="node-card ${flowCls} ${offCls} ${sigCls} ${expCls} ${multiCls} ${healthCls} ${plugCls} ${asioChHtml ? 'asio-ch-card' : ''} ${isPinned ? 'pinned-node' : ''} ${wireCls}"
                   data-id="${esc(n.id)}"
                   style="left:${pos.x}px;top:${pos.y}px;${(asioChHtml || pluginPinsHtml || diagStripHtml || ksMetaStripHtml || drvMetaStripHtml || hwMetaStripHtml) ? 'height:auto;min-height:' + pos.h + 'px' : 'height:' + pos.h + 'px'}">
        ${finalWirePortsHtml}
        <div class="node-top">
          ${healthDot}
          ${pinChip}
          ${appIconHtml}
          <div class="node-title" data-raw-title="${esc(n.title)}" title="${esc(n.title)}">${esc(n.title)}${revealedTag}</div>
          ${appCntPill}
          ${wasapiModePill}
          ${appFlowPill}
          <div class="node-badge ${badgeCls} ${badgeMutedCls}">${esc(n.badge)}</div>
        </div>
        ${appWinTitleHtml}
        <div class="node-sub" title="${esc((n.subtitle || '') + appLegacyTip)}">${esc(mainSub)}</div>
        ${meterRowHtml}
        ${ksMetaStripHtml}
        ${drvMetaStripHtml}
        ${hwMetaStripHtml}
        ${diagStripHtml}
        ${pluginPinsHtml}
        ${isExpanded ? buildExpandedDetailsHtml(n) : ''}
        ${asioChHtml}
      </div>`;
    }).join('');

    // FIX 2: Measure actual rendered heights (especially selected-expanded & grouped cards)
    // and push every node below down so ZERO cards ever overlap or hide behind an expanded node!
    const elMap = new Map();
    for (const el of nodesLayer.children) {
      if (el.dataset?.id) elMap.set(el.dataset.id, el);
    }
    // Two-pass READ -> WRITE reflow so zero interleaved forced synchronous layouts happen!
    const measuredHeights = new Map();
    for (const [cardId, el] of elMap.entries()) {
      measuredHeights.set(cardId, el && el.offsetHeight > 0 ? el.offsetHeight : 0);
    }
    const pendingTopWrites = [];
    let reflowedMaxH = maxH;
    for (let l = 0; l < 7; l++) {
      let cursorY = startY;
      let prevFlow = null;
      for (const n of layers[l]) {
        if (prevFlow && prevFlow !== n.flow && (prevFlow === 'Render' || n.flow === 'Capture')) cursorY += 18;
        prevFlow = n.flow;
        const pos = state.nodePositions.get(n.id);
        const el = elMap.get(n.id);
        if (!pos) continue;
        const mh = measuredHeights.get(n.id) || 0;
        const actualH = mh > 0 ? Math.max(pos.h, mh) : pos.h;
        if (pos.y !== cursorY) {
          pos.y = cursorY;
          if (el) pendingTopWrites.push([el, cursorY]);
        }
        pos.h = actualH;
        cursorY += actualH + 18;
      }
      if (cursorY + 40 > reflowedMaxH) reflowedMaxH = cursorY + 40;
    }
    maxH = reflowedMaxH;
    for (const [el, y] of pendingTopWrites) el.style.top = `${y}px`;

    // Zoom-independent row Y center measurement (uses offsetTop chain inside card)
    const rowAnchorY = new Map();
    for (const [cardId, el] of elMap.entries()) {
      const pos = state.nodePositions.get(cardId);
      if (!pos) continue;
      el.querySelectorAll('[data-row-node-id]').forEach(rowEl => {
        const rid = rowEl.dataset.rowNodeId;
        if (!rid) return;
        let offY = rowEl.offsetHeight / 2;
        let cur = rowEl;
        while (cur && cur !== el) {
          offY += cur.offsetTop;
          cur = cur.offsetParent;
        }
        rowAnchorY.set(rid, pos.y + offY);
      });
    }

    // Compute distributed left/right port Y coordinates so multi-wire connections never overlap
    const leftGroups = new Map();
    const rightGroups = new Map();
    for (const e of edges) {
      const a = state.nodePositions.get(e.fromId);
      const b = state.nodePositions.get(e.toId);
      if (!a || !b) continue;
      const isRev = a.x > b.x;
      const fromSide = isRev ? leftGroups : rightGroups;
      const toSide = isRev ? rightGroups : leftGroups;
      if (!fromSide.has(e.fromId)) fromSide.set(e.fromId, []);
      fromSide.get(e.fromId).push({ e, otherY: b.y, isStart: true });
      if (!toSide.has(e.toId)) toSide.set(e.toId, []);
      toSide.get(e.toId).push({ e, otherY: a.y, isStart: false });
    }

    const startPortY = new Map();
    const endPortY = new Map();
    for (const groups of [leftGroups, rightGroups]) {
      for (const [nid, list] of groups.entries()) {
        const nodePos = state.nodePositions.get(nid);
        list.sort((i1, i2) => i1.otherY - i2.otherY);
        const pad = 14;
        const span = Math.max(0, nodePos.h - pad * 2);
        list.forEach((item, i) => {
          const yOff = list.length === 1 ? nodePos.h / 2 : pad + (span * i) / (list.length - 1);
          if (item.isStart) startPortY.set(item.e.id, nodePos.y + yOff);
          else endPortY.set(item.e.id, nodePos.y + yOff);
        });
      }
    }

    // Render SVG Bezier wires with directional arrowheads & port dots; hit-paths & click-only labels sit in top SVG overlays
    wiresSvg.setAttribute('width', maxW);
    wiresSvg.setAttribute('height', maxH);
    wireHitSvg.setAttribute('width', maxW);
    wireHitSvg.setAttribute('height', maxH);
    wireLabelsSvg.setAttribute('width', maxW);
    wireLabelsSvg.setAttribute('height', maxH);
    const CH_COLORS = ['#38bdf8', '#a78bfa', '#34d399', '#fbbf24', '#fb7185', '#22d3ee', '#f472b6', '#a3e635'];
    const defsHtml = `<defs>
      <marker id="arr-render" viewBox="0 0 8 8" refX="6.2" refY="4" markerWidth="5.2" markerHeight="5.2" orient="auto"><path d="M 0 1.1 L 6.8 4 L 0 6.9 z" fill="#38bdf8"/></marker>
      <marker id="arr-capture" viewBox="0 0 8 8" refX="6.2" refY="4" markerWidth="5.2" markerHeight="5.2" orient="auto"><path d="M 0 1.1 L 6.8 4 L 0 6.9 z" fill="#34d399"/></marker>
      <marker id="arr-bidirectional" viewBox="0 0 8 8" refX="6.2" refY="4" markerWidth="5.2" markerHeight="5.2" orient="auto"><path d="M 0 1.1 L 6.8 4 L 0 6.9 z" fill="#a78bfa"/></marker>
      ${CH_COLORS.map((hex, i) => `<marker id="arr-ch-${i}" viewBox="0 0 8 8" refX="6.2" refY="4" markerWidth="5.2" markerHeight="5.2" orient="auto"><path d="M 0 1.1 L 6.8 4 L 0 6.9 z" fill="${hex}"/></marker>`).join('')}
    </defs>`;

    const edgeDisplayLabel = (e) => {
      if (e.kind === 'LoadedApiRef') return e.label || 'DLL loaded';
      if (e.kind === 'RouterInternalBridge' || e.kind === 'RouterInternalReturn') return `Internal: ${e.label || 'Bridge'}`;
      return e.label || '';
    };

    const wiresHtml = [];
    const hitsHtml = [];
    const portsHtml = [];
    const labelsHtml = [];

    // Helper: route wires that skip intermediate columns cleanly around colliding cards (e.g. L2 -> L4 skipping L3)
    const layerByNodeId = new Map(nodes.map(n => [n.id, n.layer]));
    const rectsOverlapY = (yTop, yBot, rect) => !(yBot < rect.y - 6 || yTop > rect.y + rect.h + 6);
    const findClearCorridorY = (la, lb, targetY) => {
      const minL = Math.min(la, lb);
      const maxL = Math.max(la, lb);
      if (maxL - minL <= 1) return null;
      const blockers = [];
      for (let l = minL + 1; l < maxL; l++) {
        for (const bn of layers[l]) {
          const bp = state.nodePositions.get(bn.id);
          if (bp) blockers.push(bp);
        }
      }
      if (!blockers.length) return null;
      const hitsDirect = blockers.some(bp => rectsOverlapY(targetY - 6, targetY + 6, bp));
      if (!hitsDirect) return null;

      // Candidate horizontal corridors: above topmost blocker, below bottommost blocker, and midpoints of gaps
      const sorted = [...blockers].sort((r1, r2) => r1.y - r2.y);
      const candidates = [sorted[0].y - 16];
      for (let i = 0; i < sorted.length - 1; i++) {
        const gTop = sorted[i].y + sorted[i].h;
        const gBot = sorted[i + 1].y;
        if (gBot - gTop >= 12) candidates.push((gTop + gBot) / 2);
      }
      candidates.push(sorted[sorted.length - 1].y + sorted[sorted.length - 1].h + 16);

      // Keep only corridors that do not overlap any blocker
      const clear = candidates.filter(cy => blockers.every(bp => !rectsOverlapY(cy - 3, cy + 3, bp)));
      if (!clear.length) return candidates[0];
      clear.sort((c1, c2) => Math.abs(c1 - targetY) - Math.abs(c2 - targetY));
      return clear[0];
    };

    // Precompute pairs that have opposite-direction edges (e.g. virtual bus ks <-> drv) so curves separate cleanly
    const pairKey = (u, v) => u < v ? `${u}\0${v}` : `${v}\0${u}`;
    const pairDirs = new Map();
    for (const e of edges) {
      const pk = pairKey(e.fromId, e.toId);
      if (!pairDirs.has(pk)) pairDirs.set(pk, new Set());
      pairDirs.get(pk).add(`${e.fromId}\0${e.toId}`);
    }

    // Track parallel lane counts so multi-channel wires sharing a corridor NEVER stack on top of each other!
    const corridorLaneMap = new Map();
    const pairLaneMap = new Map();
    // Track actual connected port side & color so every HTML connector dot sits EXACTLY where its wire lands!
    const connectedRowPorts = new Map();

    for (const e of edges) {
      const a = state.nodePositions.get(e.fromId);
      const b = state.nodePositions.get(e.toId);
      if (!a || !b) continue;
      const aEl = elMap.get(e.fromId);
      const bEl = elMap.get(e.toId);
      const isSameLayer = Math.abs(a.x - b.x) < 10;
      const isRev = a.x > b.x;
      const rowY1 = e._origFromId ? rowAnchorY.get(e._origFromId) : undefined;
      const rowY2 = e._origToId ? rowAnchorY.get(e._origToId) : undefined;
      const aExp = aEl?.classList.contains('selected-expanded') || aEl?.classList.contains('has-expanded-row');
      const bExp = bEl?.classList.contains('selected-expanded') || bEl?.classList.contains('has-expanded-row');
      const axL = aExp ? a.x - 25 : a.x;
      const axR = aExp ? a.x + a.w + 25 : a.x + a.w;
      const bxL = bExp ? b.x - 25 : b.x;
      const bxR = bExp ? b.x + b.w + 25 : b.x + b.w;
      const hasRowOut = rowY1 !== undefined;
      const hasRowIn = rowY2 !== undefined;
      const x1 = isSameLayer ? (axR + (hasRowOut ? 1 : 0)) : (isRev ? (axL - (hasRowOut ? 1 : 0)) : (axR + (hasRowOut ? 1 : 0)));
      const y1 = hasRowOut ? rowY1 : (startPortY.get(e.id) ?? (a.y + a.h / 2));
      const x2 = isSameLayer ? (bxR + 6) : (isRev ? (bxR + (hasRowIn ? 7 : 3)) : (bxL - (hasRowIn ? 7 : 3)));
      const y2 = hasRowIn ? rowY2 : (endPortY.get(e.id) ?? (b.y + b.h / 2));
      const pk = pairKey(e.fromId, e.toId);
      const hasOpposite = (pairDirs.get(pk)?.size || 0) > 1;
      const pIdx = pairLaneMap.get(pk) || 0;
      pairLaneMap.set(pk, pIdx + 1);
      const arcOff = hasOpposite ? (isRev ? 18 : -18) : (pIdx > 0 && rowY1 === undefined && rowY2 === undefined ? ((pIdx % 2 === 0 ? 1 : -1) * Math.ceil(pIdx / 2) * 8) : 0);

      const la = layerByNodeId.get(e.fromId) ?? 0;
      const lb = layerByNodeId.get(e.toId) ?? 0;
      const rawCorridorY = (!isSameLayer && !hasOpposite) ? findClearCorridorY(la, lb, (y1 + y2) / 2) : null;

      let d, mx, my;
      if (isSameLayer) {
        const loopX = Math.max(x1, x2) + 46 + pIdx * 10;
        d = `M ${x1} ${y1} C ${loopX} ${y1}, ${loopX} ${y2}, ${x2} ${y2}`;
        mx = loopX;
        my = (y1 + y2) / 2;
      } else if (rawCorridorY !== null) {
        const cKey = `${Math.min(la, lb)}-${Math.max(la, lb)}:${Math.round(rawCorridorY / 10)}`;
        const laneIdx = corridorLaneMap.get(cKey) || 0;
        corridorLaneMap.set(cKey, laneIdx + 1);
        const dir = isRev ? -1 : 1;
        const laneShiftY = (laneIdx === 0 ? 0 : (laneIdx % 2 === 1 ? -1 : 1) * Math.ceil(laneIdx / 2) * 8);
        const cy = rawCorridorY + laneShiftY;
        const gutterPad = 36 + Math.min(28, laneIdx * 8);
        const gutter1 = x1 + dir * gutterPad;
        const gutter2 = x2 - dir * gutterPad;
        d = `M ${x1} ${y1} C ${gutter1} ${y1}, ${gutter1} ${cy}, ${gutter1 + dir * 24} ${cy} L ${gutter2 - dir * 24} ${cy} C ${gutter2} ${cy}, ${gutter2} ${y2}, ${x2} ${y2}`;
        mx = (gutter1 + gutter2) / 2;
        my = cy;
      } else {
        const dx = Math.max(52, Math.abs(x2 - x1) * 0.46);
        d = isRev
          ? `M ${x1} ${y1} C ${x1 - dx} ${y1 + arcOff}, ${x2 + dx} ${y2 + arcOff}, ${x2} ${y2}`
          : `M ${x1} ${y1} C ${x1 + dx} ${y1 + arcOff}, ${x2 - dx} ${y2 + arcOff}, ${x2} ${y2}`;
        mx = (x1 + x2) / 2;
        my = (y1 + y2) / 2 + arcOff * 0.75;
      }

      const cls = e.flow === 'Capture' ? 'capture' : (e.flow === 'Bidirectional' ? 'bidirectional' : 'render');
      const sig = e.hasLiveAudio ? 'active-signal' : '';
      const isLegacyApiEdge = !e.hasLiveAudio && (e.kind === 'LoadedApiRef' ||
        ((e.kind === 'ApiToEndpoint' || e.kind === 'EndpointToApi') && (e.fromId.startsWith('mme:') || e.fromId.startsWith('ds:') || e.toId.startsWith('mme:') || e.toId.startsWith('ds:'))));
      const kindCls = isLegacyApiEdge ? 'loaded-ref' : ((e.kind === 'RouterInternalBridge' || e.kind === 'RouterInternalReturn') ? 'router-internal' : (e.kind === 'AsioToDriver' && !e.hasLiveAudio ? 'bypass-dim' : ''));
      const eHealthCls = e.healthLevel === 'error' ? 'health-error' : (e.healthLevel === 'warn' ? 'health-warn' : '');
      const chMatch = (e.id || '').match(/::ch(\d+)$/);
      const chIdx = chMatch ? (parseInt(chMatch[1], 10) % CH_COLORS.length) : -1;
      const dynStroke = (chIdx >= 0 && !eHealthCls) ? CH_COLORS[chIdx] : '';
      const markerId = (chIdx >= 0 && !eHealthCls) ? `arr-ch-${chIdx}` : `arr-${cls}`;
      const styleAttr = dynStroke ? ` style="stroke:${dynStroke};"` : '';
      const dotStyle = dynStroke ? ` style="fill:${dynStroke}"` : '';

      wiresHtml.push(`<path class="wire ${cls} ${sig} ${kindCls} ${eHealthCls}" data-edge-id="${esc(e.id)}" data-from="${esc(e.fromId)}" data-to="${esc(e.toId)}" marker-end="url(#${markerId})" d="${d}"${styleAttr}></path>`);
      hitsHtml.push(`<path class="wire-hit" data-edge-id="${esc(e.id)}" d="${d}"><title>Click to view connection: ${esc(e.label || e.kind)}</title></path>`);
      // Record exact connected port side & color for row-level HTML connector dots (avoids double dots!)
      const portHex = dynStroke || (cls === 'capture' ? '#34d399' : (cls === 'bidirectional' ? '#a78bfa' : '#38bdf8'));
      if (e._origFromId && hasRowOut) connectedRowPorts.set(e._origFromId, { side: isSameLayer ? 'right' : (isRev ? 'left' : 'right'), color: portHex, isLive: !!e.hasLiveAudio });
      else portsHtml.push(`<circle class="port-dot ${cls}" data-edge-id="${esc(e.id)}" data-from="${esc(e.fromId)}" data-to="${esc(e.toId)}" cx="${x1}" cy="${y1}" r="3.2"${dotStyle}/>`);
      if (e._origToId && hasRowIn) connectedRowPorts.set(e._origToId, { side: isSameLayer ? 'right' : (isRev ? 'right' : 'left'), color: portHex, isLive: !!e.hasLiveAudio });
      else portsHtml.push(`<circle class="port-dot ${cls}" data-edge-id="${esc(e.id)}" data-from="${esc(e.fromId)}" data-to="${esc(e.toId)}" cx="${isRev ? x2 - 2 : x2 + 2}" cy="${y2}" r="2.8"${dotStyle}/>`);

      if (e.label) {
        const fullLbl = edgeDisplayLabel(e);
        const lw = Math.max(46, fullLbl.length * 6.0 + 16);
        labelsHtml.push(`<g class="wire-label-group" data-edge-id="${esc(e.id)}" data-from="${esc(e.fromId)}" data-to="${esc(e.toId)}" style="display:none">
          <rect class="wire-label-bg ${cls}" x="${mx - lw / 2}" y="${my - 9}" width="${lw}" height="18" rx="5"/>
          <text class="wire-label-text" x="${mx}" y="${my}">${esc(fullLbl)}</text>
        </g>`);
      }
    }

    wiresSvg.innerHTML = defsHtml + wiresHtml.join('') + portsHtml.join('');
    wireHitSvg.innerHTML = hitsHtml.join('');
    // Apply exact dynamic side + glowing channel color to every connected HTML row port dot!
    for (const [portId, info] of connectedRowPorts.entries()) {
      const pEl = nodesLayer.querySelector(`.port-handle.row-port[data-port-node="${CSS.escape(portId)}"]`);
      if (!pEl) continue;
      pEl.classList.remove('unconn-dim', 'port-side-left', 'port-side-right');
      pEl.classList.add('is-connected', info.side === 'right' ? 'port-side-right' : 'port-side-left');
      pEl.style.setProperty('--port-clr', info.color);
      pEl.closest('.asio-ch-row')?.classList.add('is-connected');
      pEl.closest('.asio-ch-row')?.style.setProperty('border-color', info.color + '88');
    }
    const prevWireEl = wireLabelsSvg.querySelector('.wire-drag-preview');
    wireLabelsSvg.innerHTML = labelsHtml.join('');
    if (prevWireEl) wireLabelsSvg.appendChild(prevWireEl);

    // Save current map context for delegated node & wire events (zero per-render listener churn)
    // Prune stale multi-selected IDs & cap openDetails size so Sets stay bounded across long sessions
    const liveIds = new Set(nodes.map(x => x.id));
    for (const mid of state.selectedMultiIds) {
      if (!liveIds.has(mid) && !state.snapshot.graph.nodes.some(x => x.id === mid))
        state.selectedMultiIds.delete(mid);
    }
    if (state.openDetails.size > 250) {
      const keep = [...state.openDetails].slice(-180);
      state.openDetails = new Set(keep);
    }
    state._mapNodesById = new Map(nodes.map(x => [x.id, x]));
    state._mapEdgesById = new Map(edges.map(x => [x.id, x]));
    state._mapAdj = adj;
    state._lastVisibleEdges = edges;
    if (state.hoverNodeId && !state._mapNodesById.has(state.hoverNodeId))
      state.hoverNodeId = null;
    if (state.selectedEdgeId && !state._mapEdgesById.has(state.selectedEdgeId))
      state.selectedEdgeId = null;

    updateHighlightClasses(adj);
    renderSignalPathBar(nodes, edges);
    if (camAnimRaf === null) applyTransform();
    if (!state.hasFittedOnce && nodes.length > 0 && mapViewport.clientWidth > 0 && mapViewport.clientHeight > 0) {
      state.hasFittedOnce = true;
      if (state.autoFitOnFirstLoad === false && state.savedCamera) {
        state.zoom = state.savedCamera.zoom;
        state.panX = state.savedCamera.panX;
        state.panY = state.savedCamera.panY;
        applyTransform();
      } else {
        fitView(false);
      }
    }
  }

    const signalPathBar = document.getElementById('signalPathBar');
    function renderSignalPathBar(curNodes, curEdges) {
      if (!signalPathBar) return;
      const focusId = state.selectedNodeId;
      if (!focusId || !curNodes || !curEdges) {
        signalPathBar.style.display = 'none';
        return;
      }
      const byId = new Map(curNodes.map(x => [x.id, x]));
      if (!byId.has(focusId)) { signalPathBar.style.display = 'none'; return; }

      // Walk upstream (incoming) and downstream (outgoing) to trace the cleanest active chain
      const up = [];
      const seenU = new Set([focusId]);
      let curU = focusId;
      while (up.length < 7) {
        const inc = curEdges.filter(e => e.toId === curU && !seenU.has(e.fromId) && byId.has(e.fromId));
        if (!inc.length) break;
        inc.sort((a, b) => (b.hasLiveAudio ? 4 : 0) + (b.isActiveSignal ? 2 : 0) - ((a.hasLiveAudio ? 4 : 0) + (a.isActiveSignal ? 2 : 0)));
        const pick = inc[0].fromId;
        seenU.add(pick);
        up.unshift(pick);
        curU = pick;
      }
      const down = [];
      const seenD = new Set([focusId, ...up]);
      let curD = focusId;
      while (down.length < 7) {
        const out = curEdges.filter(e => e.fromId === curD && !seenD.has(e.toId) && byId.has(e.toId));
        if (!out.length) break;
        out.sort((a, b) => (b.hasLiveAudio ? 4 : 0) + (b.isActiveSignal ? 2 : 0) - ((a.hasLiveAudio ? 4 : 0) + (a.isActiveSignal ? 2 : 0)));
        const pick = out[0].toId;
        seenD.add(pick);
        down.push(pick);
        curD = pick;
      }

      const chain = [...up, focusId, ...down];
      if (chain.length < 2) { signalPathBar.style.display = 'none'; return; }
      const layerTag = (n) => {
        if (n.layer === 0) return 'APP';
        if (n.layer === 1) return n.category === 'ASIO' ? 'ASIO' : (n.category === 'WASAPI' ? 'WAS' : 'API');
        if (n.layer === 2) return 'EP';
        if (n.layer === 3) return n.category === 'RouterBus' ? 'DSP' : (n.category === 'Plugin' ? 'VST' : 'APO');
        if (n.layer === 4) return 'KS';
        if (n.layer === 5) return 'DRV';
        return n.badge?.includes('BT') ? 'BT' : 'HW';
      };
      const shortTitle = (n) => {
        let t = (n.title || n.id).replace(/^\((.+)\)$/, '$1').trim();
        if (t.length > 22) t = t.slice(0, 20) + '…';
        return t;
      };
      const focusNode = byId.get(focusId);
      const isCap = focusNode?.flow === 'Capture';
      const issueCnt = chain.reduce((sum, id) => sum + ((byId.get(id)?.healthIssues?.length) || 0), 0);
      const inspOpen = !inspector.classList.contains('collapsed');
      signalPathBar.classList.toggle('insp-open', inspOpen);
      signalPathBar.innerHTML =
        `<span class="sp-label">Path</span>` +
        `<span class="sp-dir ${isCap ? 'in' : 'out'}">${isCap ? 'IN' : 'OUT'}</span>` +
        chain.map((id, i) => {
          const n = byId.get(id);
          const hCls = n.healthLevel === 'error' ? 'error' : (n.healthLevel === 'warn' ? 'warn' : '');
          const dotCls = n.healthLevel === 'error' ? 'error' : (n.healthLevel === 'warn' ? 'warn' : (n.hasLiveAudio ? 'live' : ''));
          const curCls = id === focusId ? 'current' : '';
          const degOut = curEdges.filter(e => e.fromId === id).length;
          const brTxt = degOut > 1 ? `<span class="sp-branch" title="${degOut} outgoing branches">+${degOut - 1}</span>` : '';
          const arrow = i < chain.length - 1 ? `<span class="sp-arrow">→</span>` : '';
          return `<button type="button" class="sp-hop ${curCls} ${hCls}" data-sp-jump="${esc(id)}" title="${esc(n.layerName + ': ' + n.title + (n.subtitle ? '\n' + n.subtitle : '') + (n.healthIssues?.length ? '\n' + n.healthIssues.join('\n') : ''))}"><span class="sp-dot ${dotCls}"></span><span class="sp-tag">${layerTag(n)}</span>${esc(shortTitle(n))}${brTxt}</button>${arrow}`;
        }).join('') +
        (issueCnt > 0 ? `<span class="sp-issue-pill" title="${issueCnt} diagnostic issue(s) along this signal path">⚠ ${issueCnt}</span>` : '') +
        `<button type="button" class="sp-dismiss" data-sp-close="1" title="Clear signal path bar">&times;</button>`;
      signalPathBar.style.display = 'flex';
    }
    signalPathBar?.addEventListener('mousedown', (ev) => ev.stopPropagation());
    signalPathBar?.addEventListener('click', (ev) => {
      ev.stopPropagation();
      if (ev.target.closest('[data-sp-close]')) {
        state.selectedNodeId = null;
        state.selectedEdgeId = null;
        state.selectedInspect = null;
        inspector.classList.add('collapsed');
        renderRoutingMap();
        return;
      }
      const btn = ev.target.closest('[data-sp-jump]');
      if (!btn) return;
      const targetId = btn.dataset.spJump;
      const n = state._mapNodesById?.get(targetId);
      if (!n) return;
      state.selectedNodeId = targetId;
      state.selectedEdgeId = null;
      inspectReference(n.refType, n.refId, n);
      clearDirtyInspector();
      renderRoutingMap();
      zoomToNode(targetId);
    });

    // Delegated events on nodesLayer & wireHitSvg (registered once, never re-allocated on 1.5s poll ticks)
  let hoverDelayTimer = null;
  let wireDragState = null;

  let wireAutoPanRaf = null;
  let lastWireClientX = 0;
  let lastWireClientY = 0;
  function stopWireAutoPan() {
    if (wireAutoPanRaf !== null) {
      cancelAnimationFrame(wireAutoPanRaf);
      wireAutoPanRaf = null;
    }
  }
  function updateWirePreviewAtCursor() {
    if (!wireDragState) return;
    const pt = clientToWorld(lastWireClientX, lastWireClientY);
    const dx = Math.max(40, Math.abs(pt.x - wireDragState.startX) * 0.45);
    const dir = wireDragState.fromDir === 'out' ? 1 : -1;
    const d = `M ${wireDragState.startX} ${wireDragState.startY} C ${wireDragState.startX + dir * dx} ${wireDragState.startY}, ${pt.x - dir * dx} ${pt.y}, ${pt.x} ${pt.y}`;
    wireLabelsSvg.querySelector('.wire-drag-preview')?.setAttribute('d', d);
  }
  function stepWireAutoPan() {
    if (!wireDragState) { wireAutoPanRaf = null; return; }
    const rect = mapViewport.getBoundingClientRect();
    const edge = 72;
    const maxSpeed = 18;
    let vx = 0, vy = 0;
    if (lastWireClientY < rect.top + edge) {
      vy = Math.min(maxSpeed, Math.max(3, ((rect.top + edge) - lastWireClientY) / edge * maxSpeed));
    } else if (lastWireClientY > rect.bottom - edge) {
      vy = -Math.min(maxSpeed, Math.max(3, (lastWireClientY - (rect.bottom - edge)) / edge * maxSpeed));
    }
    if (lastWireClientX < rect.left + edge) {
      vx = Math.min(maxSpeed, Math.max(3, ((rect.left + edge) - lastWireClientX) / edge * maxSpeed));
    } else if (lastWireClientX > rect.right - edge) {
      vx = -Math.min(maxSpeed, Math.max(3, (lastWireClientX - (rect.right - edge)) / edge * maxSpeed));
    }
    if (vx !== 0 || vy !== 0) {
      state.panX += vx;
      state.panY += vy;
      markCameraMoving();
      applyTransform();
      updateWirePreviewAtCursor();
      wireAutoPanRaf = requestAnimationFrame(stepWireAutoPan);
    } else {
      wireAutoPanRaf = null;
    }
  }

  function clearWireDragPreview() {
    stopWireAutoPan();
    clearActiveDrop();
    wireLabelsSvg.querySelector('.wire-drag-preview')?.remove();
    nodesLayer.classList.remove('wiring-active');
    if (wireHintBar) wireHintBar.style.display = 'none';
    const hadFilter = !!state.wireDragFilter;
    wireDragState = null;
    state.wireDragFilter = null;
    if (hadFilter) renderRoutingMap();
  }

  function clientToWorld(cx, cy) {
    const rect = mapViewport.getBoundingClientRect();
    return {
      x: (cx - rect.left - state.panX) / state.zoom,
      y: (cy - rect.top - state.panY) / state.zoom
    };
  }

  // Right-click context menus (Nodes, Wires & Empty Map Canvas)
  function hideCtxMenu() {
    if (nodeContextMenu) nodeContextMenu.style.display = 'none';
  }
  function openCtxMenu(ev, html, onClick) {
    if (!nodeContextMenu) return;
    closeAllMenus();
    nodeContextMenu.innerHTML = html;
    nodeContextMenu.style.display = 'flex';
    const mw = nodeContextMenu.offsetWidth || 236;
    const mh = nodeContextMenu.offsetHeight || 280;
    const left = Math.min(window.innerWidth - mw - 8, Math.max(8, ev.clientX));
    const top = Math.min(window.innerHeight - mh - 8, Math.max(8, ev.clientY));
    nodeContextMenu.style.left = `${left}px`;
    nodeContextMenu.style.top = `${top}px`;
    nodeContextMenu.onclick = onClick;
  }
  document.addEventListener('click', (e) => {
    if (!e.target.closest('#nodeContextMenu')) hideCtxMenu();
  });
  window.addEventListener('blur', hideCtxMenu);
  mapViewport?.addEventListener('wheel', hideCtxMenu, { passive: true });
  window.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') {
      hideCtxMenu();
      if (wireDragState) clearWireDragPreview();
    }
  });

  function copyTextToast(text, label) {
    if (!text) return;
    navigator.clipboard?.writeText(String(text))
      .then(() => showToast(`Copied ${label}`))
      .catch(() => showToast(`Clipboard unavailable`, true));
  }

  function moveNodeInLane(nodeId, action) {
    const layers = state._lastLayers || [];
    const layerArr = layers.find(arr => arr.includes(nodeId));
    if (!layerArr || layerArr.length < 2) return;
    const idx = layerArr.indexOf(nodeId);
    const next = [...layerArr];
    next.splice(idx, 1);
    if (action === 'top') next.unshift(nodeId);
    else if (action === 'bottom') next.push(nodeId);
    else if (action === 'up') next.splice(Math.max(0, idx - 1), 0, nodeId);
    else if (action === 'down') next.splice(Math.min(next.length, idx + 1), 0, nodeId);
    next.forEach((id, i) => { state.nodeOrder[id] = i; });
    syncToolbarMenuMeta();
    persistSettings();
    renderRoutingMap();
  }

  function reorderNodeBefore(dragId, targetId, insertAfter) {
    const layers = state._lastLayers || [];
    const layerArr = layers.find(arr => arr.includes(dragId) && arr.includes(targetId));
    if (!layerArr || dragId === targetId) return;
    const next = layerArr.filter(id => id !== dragId);
    let tIdx = next.indexOf(targetId);
    if (tIdx < 0) return;
    if (insertAfter) tIdx++;
    next.splice(tIdx, 0, dragId);
    next.forEach((id, i) => { state.nodeOrder[id] = i; });
    syncToolbarMenuMeta();
    persistSettings();
    renderRoutingMap();
  }

  nodesLayer.addEventListener('contextmenu', (ev) => {
    const card = ev.target.closest('.node-card');
    if (!card) return;
    ev.preventDefault();
    ev.stopPropagation();
    const cardId = card.dataset.id;
    const node = state._mapNodesById?.get(cardId);
    if (!node || !nodeContextMenu) return;
    state.nodeLabelsCache[cardId] = node.title;
    const isPinned = state.pinnedNodeIds.has(cardId);
    const layerArr = (state._lastLayers || []).find(arr => arr.includes(cardId)) || [];
    const idx = layerArr.indexOf(cardId);
    const isFirst = idx <= 0;
    const isLast = idx < 0 || idx >= layerArr.length - 1;
    const isPlugin = node.category === 'Plugin';
    const isApp = node.category === 'App';
    const appSess = isApp ? state.snapshot?.sessions?.find(x => x.key === node.refId) : null;
    const isSoloApp = appSess && state.soloSessionBackup?.soloKey === appSess.key;
    const epObj = (node.refType === 'Endpoint' || node.category?.startsWith('Endpoint'))
      ? state.snapshot?.endpoints?.find(x => x.id === node.refId)
      : null;
    const pn = isPlugin ? (state.snapshot?.plugins?.nodes || []).find(x => `plugin:${x.id}` === cardId) : null;
    const rt = pn ? ((state.snapshot?.plugins?.runtimeStates || {})[pn.id] || {}) : null;
    const flowCls = node.flow === 'Capture' ? 'capture' : (node.flow === 'Bidirectional' ? 'virtual' : '');

    const html = `
      <div class="ctx-head ${flowCls}">
        <div class="ctx-title">${esc(node.title)}</div>
        <div class="ctx-sub">${esc(node.layerName)} · #${idx + 1}/${layerArr.length || 1}${isPinned ? ' · 📌 Pinned' : ''}</div>
      </div>
      ${appSess ? `
        <div class="ctx-section-lbl">Application</div>
        <button class="ctx-item" data-ctx="appMute"><span>${appSess.isMuted ? '🔊 Unmute App' : '🔇 Mute App'}</span><span class="ctx-hint">${Math.round(appSess.volumeScalar * 100)}%</span></button>
        ${appSess.processId > 0 ? `<button class="ctx-item" data-ctx="appSolo"><span>${isSoloApp ? 'Restore All (Solo OFF)' : '🎯 Solo App'}</span><span class="ctx-hint">${esc(appSess.dataFlow)}</span></button>` : ''}
        ${appSess.exePath ? `<button class="ctx-item" data-ctx="appFolder"><span>Open File Location</span><span class="ctx-hint">Explorer</span></button>` : ''}
        ${appSess.processId > 0 ? `<button class="ctx-item" data-ctx="appCopyPid"><span>Copy PID (${appSess.processId})</span><span class="ctx-hint">Copy</span></button>` : ''}
        ${appSess.exePath ? `<button class="ctx-item" data-ctx="appCopyPath"><span>Copy Exe Path</span><span class="ctx-hint">Copy</span></button>` : ''}
        <div class="ctx-sep"></div>` : ''}
      ${epObj ? `
        <div class="ctx-section-lbl">Endpoint</div>
        ${epObj.volume && epObj.state === 'Active' ? `<button class="ctx-item" data-ctx="epMute"><span>${epObj.volume.isMuted ? '🔊 Unmute Endpoint' : '🔇 Mute Endpoint'}</span><span class="ctx-hint">${Math.round((epObj.volume.masterScalar || 0) * 100)}%</span></button>` : ''}
        ${epObj.state === 'Active' ? `<button class="ctx-item" data-ctx="epDefAll"><span>★ Set Default (${epObj.dataFlow === 'Capture' ? 'Mic' : 'Playback'})</span><span class="ctx-hint">All roles</span></button>` : ''}
        ${epObj.state === 'Active' ? `<button class="ctx-item" data-ctx="epDefComms"><span>Set Default Communications</span><span class="ctx-hint">Comms</span></button>` : ''}
        ${epObj.state === 'Active' && epObj.dataFlow === 'Render' ? `<button class="ctx-item" data-ctx="epTone"><span>♪ Play Test Tone (440 Hz)</span><span class="ctx-hint">1.2s</span></button>` : ''}
        <button class="ctx-item" data-ctx="openSoundSettings"><span>Windows Sound Settings</span><span class="ctx-hint">OS</span></button>
        <div class="ctx-sep"></div>` : ''}
      ${pn ? `
        <div class="ctx-section-lbl">DSP / Plugin</div>
        <button class="ctx-item" data-ctx="plToggle"><span>${rt?.isRunning ? '■ Stop DSP Engine' : '▶ Start DSP Engine'}</span><span class="ctx-hint">${esc(pn.kind)}</span></button>
        ${(pn.kind === 'VST2' || pn.kind === 'VST3') ? `<button class="ctx-item" data-ctx="plGui"><span>Open Plugin GUI</span><span class="ctx-hint">Window</span></button>` : ''}
        <div class="ctx-sep"></div>` : ''}
      <div class="ctx-section-lbl">Node &amp; Lane</div>
      <button class="ctx-item" data-ctx="inspect"><span>Inspect Details</span><span class="ctx-hint">Panel</span></button>
      <button class="ctx-item" data-ctx="trace"><span>Focus &amp; Zoom to Node</span><span class="ctx-hint">Zoom</span></button>
      <button class="ctx-item" data-ctx="pin"><span>${isPinned ? 'Unpin Node' : '📌 Pin Node (Always Show)'}</span><span class="ctx-hint">${isPinned ? 'Pinned' : 'Keep'}</span></button>
      <button class="ctx-item" data-ctx="copyTitle"><span>Copy Title</span><span class="ctx-hint">Copy</span></button>
      <button class="ctx-item" data-ctx="copyId"><span>Copy Node ID</span><span class="ctx-hint">ID</span></button>
      <div class="ctx-sep"></div>
      <button class="ctx-item" data-ctx="top" ${isFirst ? 'disabled' : ''}><span>⤒ Move to Top</span><span class="ctx-hint">Lane</span></button>
      <button class="ctx-item" data-ctx="up" ${isFirst ? 'disabled' : ''}><span>↑ Move Up</span><span class="ctx-hint">Lane</span></button>
      <button class="ctx-item" data-ctx="down" ${isLast ? 'disabled' : ''}><span>↓ Move Down</span><span class="ctx-hint">Lane</span></button>
      <button class="ctx-item" data-ctx="bottom" ${isLast ? 'disabled' : ''}><span>⤓ Move to Bottom</span><span class="ctx-hint">Lane</span></button>
      <div class="ctx-sep"></div>
      <button class="ctx-item danger" data-ctx="hide"><span>Hide ${node._groupedItems ? 'Group' : 'Node'}</span><span class="ctx-hint">Display ▾</span></button>`;

    openCtxMenu(ev, html, (ce) => {
      const btn = ce.target.closest('[data-ctx]');
      if (!btn || btn.disabled) return;
      const act = btn.dataset.ctx;
      hideCtxMenu();
      if (act === 'pin') {
        if (state.pinnedNodeIds.has(cardId)) {
          state.pinnedNodeIds.delete(cardId);
          showToast(`Unpinned "${node.title}"`);
        } else {
          state.pinnedNodeIds.add(cardId);
          state.hiddenNodeIds.delete(cardId);
          showToast(`Pinned "${node.title}" — stays visible across all filters.`);
        }
        syncToolbarMenuMeta();
        persistSettings();
        renderRoutingMap();
      } else if (act === 'hide') {
        state.hiddenNodeIds.add(cardId);
        state.pinnedNodeIds.delete(cardId);
        if (state.selectedNodeId === cardId) {
          state.selectedNodeId = null;
          inspector.classList.add('collapsed');
        }
        syncToolbarMenuMeta();
        persistSettings();
        renderRoutingMap();
        showToast(`Hidden "${node.title}" — restore anytime in Display ▾`);
      } else if (act === 'top' || act === 'up' || act === 'down' || act === 'bottom') {
        moveNodeInLane(cardId, act);
      } else if (act === 'inspect') {
        state.selectedNodeId = cardId;
        state.selectedEdgeId = null;
        inspectTarget(node.refType, node.refId, node.id);
        renderRoutingMap();
      } else if (act === 'trace') {
        locateOnMap(cardId);
      } else if (act === 'copyTitle') {
        copyTextToast(node.title, 'node title');
      } else if (act === 'copyId') {
        copyTextToast(cardId, 'node ID');
      } else if (act === 'plToggle' && pn) {
        postCmd(rt?.isRunning ? 'stopPluginEngine' : 'startPluginEngine', { id: pn.id });
      } else if (act === 'plGui' && pn) {
        postCmd('openPluginEditor', { id: pn.id });
      } else if (act === 'appMute' && appSess) {
        const nextMute = !appSess.isMuted;
        appSess.isMuted = nextMute;
        renderRoutingMap();
        postCmd('setSessionAudio', { endpointId: appSess.endpointId, pid: appSess.processId, sessionInstanceId: appSess.sessionInstanceIdentifier, mute: nextMute });
      } else if (act === 'appSolo' && appSess) {
        toggleSoloSession(appSess);
      } else if (act === 'appFolder' && appSess?.exePath) {
        postCmd('openFileLocation', { path: appSess.exePath });
      } else if (act === 'appCopyPid' && appSess) {
        copyTextToast(appSess.processId, `PID ${appSess.processId}`);
      } else if (act === 'appCopyPath' && appSess?.exePath) {
        copyTextToast(appSess.exePath, 'executable path');
      } else if (act === 'epMute' && epObj?.volume) {
        const nextMute = !epObj.volume.isMuted;
        epObj.volume.isMuted = nextMute;
        renderRoutingMap();
        postCmd('setEndpointVolume', { endpointId: epObj.id, mute: nextMute });
      } else if (act === 'epDefAll' && epObj) {
        postCmd('setDefaultEndpoint', { endpointId: epObj.id, role: 'All' });
      } else if (act === 'epDefComms' && epObj) {
        postCmd('setDefaultEndpoint', { endpointId: epObj.id, role: 'Communications' });
      } else if (act === 'epTone' && epObj) {
        postCmd('playTestTone', { endpointId: epObj.id, channel: 'stereo', freqHz: 440, durationMs: 1200 });
      } else if (act === 'openSoundSettings') {
        postCmd('openSoundSettings', { uri: 'ms-settings:sound' });
      }
    });
  });

  // Right-click context menu on SVG wires
  wireHitSvg?.addEventListener('contextmenu', (ev) => {
    const hit = ev.target.closest('.wire-hit');
    if (!hit) return;
    const edgeId = hit.dataset.edgeId;
    const edge = state._mapEdgesById?.get(edgeId);
    if (!edge) return;
    ev.preventDefault();
    ev.stopPropagation();
    const fromNode = state._mapNodesById?.get(edge.fromId);
    const toNode = state._mapNodesById?.get(edge.toId);
    const fromLabel = fromNode?.title || edge.fromId;
    const toLabel = toNode?.title || edge.toId;
    const flowCls = edge.flow === 'Capture' ? 'capture' : (edge.flow === 'Bidirectional' ? 'virtual' : '');
    const isPlugWire = edge.kind === 'PluginInput' || edge.kind === 'PluginOutput' || edge.kind === 'PluginChain';
    const html = `
      <div class="ctx-head ${flowCls}">
        <div class="ctx-title">${esc(fromLabel)} → ${esc(toLabel)}</div>
        <div class="ctx-sub">${esc(edge.flow)} · ${esc(edge.kind)}${edge.hasLiveAudio ? ' · ● Live' : ''}</div>
      </div>
      <button class="ctx-item" data-wctx="inspect"><span>Inspect Connection</span><span class="ctx-hint">Panel</span></button>
      <button class="ctx-item" data-wctx="focusFrom"><span>Focus Source Node</span><span class="ctx-hint">Start</span></button>
      <button class="ctx-item" data-wctx="focusTo"><span>Focus Target Node</span><span class="ctx-hint">End</span></button>
      <button class="ctx-item" data-wctx="copyRoute"><span>Copy Route Summary</span><span class="ctx-hint">Copy</span></button>
      ${isPlugWire ? `<div class="ctx-sep"></div><button class="ctx-item danger" data-wctx="disconnect"><span>✂ Disconnect Wire</span><span class="ctx-hint">Del</span></button>` : ''}`;
    openCtxMenu(ev, html, (ce) => {
      const btn = ce.target.closest('[data-wctx]');
      if (!btn) return;
      const act = btn.dataset.wctx;
      hideCtxMenu();
      if (act === 'inspect') {
        state.selectedEdgeId = edge.id;
        state.selectedNodeId = null;
        inspectEdge(edge);
        renderRoutingMap();
      } else if (act === 'focusFrom') {
        locateOnMap(edge.fromId);
      } else if (act === 'focusTo') {
        locateOnMap(edge.toId);
      } else if (act === 'copyRoute') {
        copyTextToast(`${fromLabel} -> ${toLabel} (${edge.label || edge.kind})`, 'route summary');
      } else if (act === 'disconnect') {
        disconnectPluginEdge(edge);
      }
    });
  });

  // Right-click context menu on empty map canvas
  mapViewport?.addEventListener('contextmenu', (ev) => {
    if (ev.target.closest('.node-card, .wire-hit, .canvas-controls, .signal-path-bar, .multi-select-bar, .empty-map-overlay')) return;
    ev.preventDefault();
    const hidCnt = state.hiddenNodeIds.size;
    const pinCnt = state.pinnedNodeIds.size;
    const hasCustomOrd = Object.keys(state.nodeOrder || {}).length > 0;
    const html = `
      <div class="ctx-head canvas">
        <div class="ctx-title">Routing Map</div>
        <div class="ctx-sub">${Math.round(state.zoom * 100)}% zoom · ${state.paused ? 'Paused' : 'Live telemetry'}</div>
      </div>
      <div class="ctx-section-lbl">View</div>
      <button class="ctx-item" data-cctx="fit"><span>Fit Graph to Window</span><span class="ctx-hint">F</span></button>
      <button class="ctx-item" data-cctx="zoom100"><span>Reset Zoom to 100%</span><span class="ctx-hint">1:1</span></button>
      <button class="ctx-item ${state.autoAlign !== false ? 'active-item' : ''}" data-cctx="toggleAlign"><span>${state.autoAlign !== false ? '✓ ' : ''}Auto-Align Side-by-Side</span><span class="ctx-hint">${state.autoAlign !== false ? 'ON' : 'OFF'}</span></button>
      <button class="ctx-item ${state.flowFilter === 'activeSignal' ? 'active-item' : ''}" data-cctx="toggleActive"><span>${state.flowFilter === 'activeSignal' ? '✓ ' : ''}Active Signal Only</span><span class="ctx-hint">Filter</span></button>
      <div class="ctx-sep"></div>
      <div class="ctx-section-lbl">Telemetry &amp; Layout</div>
      <button class="ctx-item" data-cctx="togglePause"><span>${state.paused ? '▶ Resume Live Updates' : '⏸ Pause Live Updates'}</span><span class="ctx-hint">${state.paused ? 'Paused' : 'Live'}</span></button>
      <button class="ctx-item" data-cctx="refresh"><span>↻ Force Full Refresh</span><span class="ctx-hint">Scan</span></button>
      ${hidCnt > 0 ? `<button class="ctx-item" data-cctx="unhideAll"><span>Show All Hidden Nodes</span><span class="ctx-hint">${hidCnt}</span></button>` : ''}
      ${pinCnt > 0 ? `<button class="ctx-item" data-cctx="unpinAll"><span>Unpin All Nodes</span><span class="ctx-hint">${pinCnt}</span></button>` : ''}
      ${hasCustomOrd ? `<button class="ctx-item" data-cctx="resetOrd"><span>Reset Custom Lane Order</span><span class="ctx-hint">⇅</span></button>` : ''}
      <div class="ctx-sep"></div>
      <button class="ctx-item" data-cctx="exportSnap"><span>Export Snapshot JSON</span><span class="ctx-hint">.json</span></button>
      <button class="ctx-item" data-cctx="settings"><span>Open Settings</span><span class="ctx-hint">Prefs</span></button>`;
    openCtxMenu(ev, html, (ce) => {
      const btn = ce.target.closest('[data-cctx]');
      if (!btn) return;
      const act = btn.dataset.cctx;
      hideCtxMenu();
      if (act === 'fit') fitView(true);
      else if (act === 'zoom100') {
        const vw = mapViewport.clientWidth || 1000;
        const vh = mapViewport.clientHeight || 700;
        const ratio = 1.0 / state.zoom;
        animateCameraTo(1.0, vw / 2 - (vw / 2 - state.panX) * ratio, vh / 2 - (vh / 2 - state.panY) * ratio, 240);
      } else if (act === 'toggleAlign') {
        state.autoAlign = state.autoAlign === false;
        if (autoAlignToggle) autoAlignToggle.checked = state.autoAlign;
        syncToolbarMenuMeta();
        persistSettings();
        renderRoutingMap();
      } else if (act === 'toggleActive') {
        state.flowFilter = state.flowFilter === 'activeSignal' ? 'all' : 'activeSignal';
        document.querySelectorAll('#flowFilters .pill').forEach(p => p.classList.toggle('active', p.dataset.flow === state.flowFilter));
        syncToolbarMenuMeta();
        persistSettings();
        renderActiveView();
      } else if (act === 'togglePause') pauseBtn?.click();
      else if (act === 'refresh') postCmd('refresh');
      else if (act === 'unhideAll') {
        state.hiddenNodeIds.clear();
        syncToolbarMenuMeta();
        persistSettings();
        renderRoutingMap();
        showToast('All hidden nodes restored.');
      } else if (act === 'unpinAll') {
        state.pinnedNodeIds.clear();
        syncToolbarMenuMeta();
        persistSettings();
        renderRoutingMap();
        showToast('Cleared all pinned nodes.');
      } else if (act === 'resetOrd') {
        state.nodeOrder = {};
        syncToolbarMenuMeta();
        persistSettings();
        renderRoutingMap();
        showToast('Reset custom lane order.');
      } else if (act === 'exportSnap') postCmd('exportJson');
      else if (act === 'settings') inspectSettings();
    });
  });

  // Direct vertical lane drag by dragging a node's top bar (.node-top)
  let laneDragState = null;
  nodesLayer.addEventListener('mousedown', (ev) => {
    if (ev.button !== 0) return;
    const portEl = ev.target.closest('.port-handle');
    if (portEl) {
      ev.preventDefault();
      ev.stopPropagation();
      const fromNodeId = portEl.dataset.portNode;
      const fromDir = portEl.dataset.portDir; // 'out' or 'in'
      const cardEl = portEl.closest('.node-card');
      const cardId = cardEl?.dataset.id || fromNodeId;
      const rowEl = portEl.closest('[data-row-node-id]');
      const pos = state.nodePositions.get(cardId);
      let startX = pos ? (fromDir === 'out' ? pos.x + pos.w : pos.x) : 0;
      let startY = pos ? (pos.y + pos.h / 2) : 0;
      if (rowEl && cardEl && pos) {
        const cr = cardEl.getBoundingClientRect();
        const rr = rowEl.getBoundingClientRect();
        startY = pos.y + (state.zoom > 0 ? ((rr.top + rr.height / 2) - cr.top) / state.zoom : (rowEl.offsetTop + rowEl.offsetHeight / 2));
      }
      wireDragState = { fromNodeId, fromDir, cardId, startX, startY };
      lastWireClientX = ev.clientX;
      lastWireClientY = ev.clientY;
      state.wireDragFilter = { fromNodeId, fromDir };
      // Re-render map immediately to reveal hidden compatible targets & dim incompatible nodes!
      renderRoutingMap();
      // Re-anchor wire start position after reveal reflow so the wire never detaches from its port!
      const postPos = state.nodePositions.get(cardId);
      if (postPos) {
        wireDragState.startX = fromDir === 'out' ? postPos.x + postPos.w : postPos.x;
        wireDragState.startY = postPos.y + postPos.h / 2;
        if (rowEl) {
          const newCard = nodesLayer.querySelector(`.node-card[data-id="${CSS.escape(cardId)}"]`);
          const newRow = newCard?.querySelector(`[data-row-node-id="${CSS.escape(fromNodeId)}"]`);
          if (newCard && newRow) {
            const cr = newCard.getBoundingClientRect();
            const rr = newRow.getBoundingClientRect();
            wireDragState.startY = postPos.y + (state.zoom > 0 ? ((rr.top + rr.height / 2) - cr.top) / state.zoom : (newRow.offsetTop + newRow.offsetHeight / 2));
          }
        }
      }
      nodesLayer.classList.add('wiring-active');

      if (wireHintBar) {
        const isPlug = fromNodeId.startsWith('plugin:');
        const lbl = isPlug
          ? (fromDir === 'in'
            ? 'Wiring Plugin INPUT → WASAPI / MME / DSound / KS / ASIO Virtual / Plugins · Move near edge to auto-pan · Esc to cancel'
            : 'Wiring Plugin OUTPUT → Render (WASAPI / MME / DSound / KS / ASIO Virtual) / Plugins · Move near edge to auto-pan · Esc to cancel')
          : (fromDir === 'out'
            ? 'Dragging source → Drop on a highlighted Plugin INPUT · Move near edge to auto-pan · Esc to cancel'
            : 'Dragging target → Drop on a highlighted Plugin OUTPUT · Move near edge to auto-pan · Esc to cancel');
        wireHintBar.textContent = lbl;
        wireHintBar.style.display = 'block';
      }

      let prev = wireLabelsSvg.querySelector('.wire-drag-preview');
      if (!prev) {
        prev = document.createElementNS('http://www.w3.org/2000/svg', 'path');
        prev.setAttribute('class', 'wire-drag-preview');
        wireLabelsSvg.appendChild(prev);
      }
      prev.setAttribute('d', `M ${startX} ${startY} L ${startX} ${startY}`);
      return;
    }

    if (ev.target.type === 'range' || ev.target.tagName === 'SELECT') {
      ev.stopPropagation();
      if (ev.target.type === 'range') state.isDraggingSlider = true;
      return;
    }

    // Start direct vertical lane reorder when pressing on a node's top header bar
    const topBar = ev.target.closest('.node-top');
    const dragCard = topBar?.closest('.node-card');
    if (dragCard && !ev.ctrlKey && !ev.shiftKey && !ev.target.closest('button, input, select')) {
      const id = dragCard.dataset.id;
      const layerArr = (state._lastLayers || []).find(arr => arr.includes(id));
      if (layerArr && layerArr.length > 1) {
        laneDragState = { id, startY: ev.clientY, active: false, targetId: null, after: false, el: dragCard, layerArr };
      }
    }
  });

  let activeDropEl = null;
  function clearActiveDrop() {
    if (activeDropEl) {
      activeDropEl.classList.remove('drop-ready', 'drop-ready-row');
      activeDropEl = null;
    }
  }
  window.addEventListener('mousemove', (ev) => {
    // Handle direct vertical lane reorder drag
    if (laneDragState) {
      if (!laneDragState.active && Math.abs(ev.clientY - laneDragState.startY) > 6) {
        laneDragState.active = true;
        laneDragState.el.classList.add('lane-dragging');
      }
      if (laneDragState.active && laneDropLine) {
        const pt = clientToWorld(ev.clientX, ev.clientY);
        let bestId = null, bestAfter = false, bestDist = Infinity, lineY = 0, lineX = 0, lineW = 268;
        for (const sid of laneDragState.layerArr) {
          if (sid === laneDragState.id) continue;
          const p = state.nodePositions.get(sid);
          if (!p) continue;
          const midY = p.y + p.h / 2;
          const d = Math.abs(pt.y - midY);
          if (d < bestDist) {
            bestDist = d;
            bestId = sid;
            bestAfter = pt.y > midY;
            lineY = bestAfter ? p.y + p.h + 7 : p.y - 10;
            lineX = p.x;
            lineW = p.w;
          }
        }
        laneDragState.targetId = bestId;
        laneDragState.after = bestAfter;
        if (bestId) {
          laneDropLine.style.display = 'block';
          laneDropLine.style.left = `${state.panX + lineX * state.zoom}px`;
          laneDropLine.style.top = `${state.panY + lineY * state.zoom}px`;
          laneDropLine.style.width = `${lineW * state.zoom}px`;
        }
      }
      return;
    }
    if (!wireDragState) return;
    lastWireClientX = ev.clientX;
    lastWireClientY = ev.clientY;
    updateWirePreviewAtCursor();
    if (wireAutoPanRaf === null) wireAutoPanRaf = requestAnimationFrame(stepWireAutoPan);

    const underEl = document.elementFromPoint(ev.clientX, ev.clientY);
    const underRow = underEl?.closest?.('[data-row-node-id]');
    const under = underEl?.closest?.('.node-card');
    let nextDrop = null;
    let nextCls = '';
    if (underRow && underRow.dataset.rowNodeId !== wireDragState.fromNodeId) {
      nextDrop = underRow;
      nextCls = 'drop-ready-row';
    } else if (under && under.dataset.id !== wireDragState.cardId && !under.classList.contains('dev-group-card')) {
      nextDrop = under;
      nextCls = 'drop-ready';
    }
    if (nextDrop !== activeDropEl) {
      clearActiveDrop();
      if (nextDrop) {
        nextDrop.classList.add(nextCls);
        activeDropEl = nextDrop;
      }
    }
  });

  window.addEventListener('mouseup', (ev) => {
    if (laneDragState) {
      const ld = laneDragState;
      laneDragState = null;
      ld.el?.classList.remove('lane-dragging');
      if (laneDropLine) laneDropLine.style.display = 'none';
      if (ld.active && ld.targetId) {
        reorderNodeBefore(ld.id, ld.targetId, ld.after);
        showToast('Moved node inside its stage.');
      }
      return;
    }
    if (!wireDragState) return;
    const drag = wireDragState;
    const dropEl = document.elementFromPoint(ev.clientX, ev.clientY);
    const dropCard = dropEl?.closest?.('.node-card');
    const dropPort = dropEl?.closest?.('.port-handle');
    const dropRow = dropEl?.closest?.('[data-row-node-id]');
    clearWireDragPreview();
    if (!dropCard || (dropCard.dataset.id === drag.cardId && (!dropRow || dropRow.dataset.rowNodeId === drag.fromNodeId))) return;

    let targetNodeId = dropPort?.dataset.portNode
      || dropRow?.dataset.rowNodeId
      || state._mapNodesById?.get(dropCard.dataset.id)?._groupedItems?.[0]?.id
      || dropCard.dataset.id;

    // Normalize split ASIO card body drops (::IN / ::OUT) to channel-scoped IDs (:in:0 / :out:0)
    if (targetNodeId.startsWith('asio:') && (targetNodeId.endsWith('::IN') || targetNodeId.endsWith('::OUT'))) {
      const isIn = targetNodeId.endsWith('::IN');
      const base = targetNodeId.slice(0, isIn ? -4 : -5);
      targetNodeId = `${base}:${isIn ? 'in' : 'out'}:0`;
    }

    const parsePluginPin = (id) => {
      const m = (id || '').match(/^plugin:([^:]+):(in|out):(\d+)$/i);
      return m ? { plugId: m[1], baseId: `plugin:${m[1]}`, dir: m[2].toLowerCase(), slot: parseInt(m[3], 10) } : null;
    };
    const normPlugId = (id) => {
      const p = parsePluginPin(id);
      return p ? p.baseId : id;
    };
    const resolveCandNode = (id) => {
      const normId = normPlugId(id);
      const direct = state._mapNodesById?.get(normId) || state.snapshot?.graph?.nodes?.find(n => n.id === normId);
      if (direct) return direct;
      if (id.startsWith('asio:')) {
        const m = id.match(/^(asio:.+):(in|out):(\d+)$/i);
        if (m) {
          const base = state.snapshot?.graph?.nodes?.find(n => n.id === m[1]);
          if (base) return { ...base, _asioDir: m[2].toLowerCase() };
        }
      }
      return null;
    };
    const parseAsioChannelOffset = (id) => {
      const m = (id || '').match(/^asio:.+:(in|out):(\d+)$/i);
      return m ? parseInt(m[2], 10) : null;
    };
    const applySlotChannel = (pn, isInput, slotIdx, chIdx) => {
      const cntKey = isInput ? 'inputChannels' : 'outputChannels';
      const mapKey = isInput ? 'inputChannelMap' : 'outputChannelMap';
      const offKey = isInput ? 'inputChannelOffset' : 'outputChannelOffset';
      const curCnt = Math.max(1, Math.min(8, pn[cntKey] || 2));
      const nextCnt = Math.max(curCnt, Math.min(8, slotIdx + 1));
      const curOff = Number(pn[offKey] || 0);
      const curMap = Array.isArray(pn[mapKey]) ? [...pn[mapKey]] : [];
      while (curMap.length < nextCnt) curMap.push(curOff + curMap.length);
      curMap[slotIdx] = chIdx;
      return { [cntKey]: nextCnt, [mapKey]: curMap, [offKey]: slotIdx === 0 ? chIdx : curMap[0] };
    };

    const candNode = resolveCandNode(targetNodeId);
    const fromPin = parsePluginPin(drag.fromNodeId);
    const toPin = parsePluginPin(targetNodeId);
    const fromBase = fromPin ? fromPin.baseId : drag.fromNodeId;
    const toBase = toPin ? toPin.baseId : targetNodeId;
    // Per-app drag-to-route: App -> Endpoint calls Windows IAudioPolicyConfig (setAppEndpoint)
    if (fromBase.startsWith('app:') || fromBase.startsWith('apppid:')) {
      const appNode = state._mapNodesById?.get(fromBase) || state.snapshot?.graph?.nodes?.find(n => n.id === fromBase);
      const sess = appNode ? state.snapshot?.sessions?.find(x => x.key === appNode.refId) : null;
      const targetEpId = toBase.startsWith('ep:') ? toBase.slice(3) : (candNode?.refType === 'Endpoint' ? candNode.refId : '');
      const targetEp = targetEpId ? state.snapshot?.endpoints?.find(e => e.id === targetEpId) : null;
      if (sess && sess.processId > 0 && targetEp && targetEp.state === 'Active' && targetEp.dataFlow === sess.dataFlow) {
        postCmd('setAppEndpoint', { pid: sess.processId, flow: targetEp.dataFlow, endpointId: targetEp.id });
        showToast(`Routing ${sess.friendlyAppName || sess.processName} → ${targetEp.friendlyName}`);
      } else {
        showToast(`Drop onto an active ${appNode?.flow === 'Capture' ? 'Input (Mic)' : 'Output'} Endpoint to route this app.`, true);
      }
      return;
    }
    if (!isWireTargetCompatible(fromBase, drag.fromDir, toBase, candNode)) {
      showToast('Incompatible connection. Plugin Input needs Render/Capture/ASIO/Plugin; Plugin Output needs Render/ASIO/Plugin.', true);
      return;
    }

    const pluginList = state.snapshot?.plugins?.nodes || [];
    const syncChainLink = (srcPlug, dstPlug) => {
      postCmd('updatePluginNode', { ...srcPlug, outputTargetId: `plugin:${dstPlug.id}` });
      showToast(`Chained ${srcPlug.name} → ${dstPlug.name}`);
    };
    const targetChOff = parseAsioChannelOffset(targetNodeId);
    const fromChOff = parseAsioChannelOffset(drag.fromNodeId);
    if (fromBase.startsWith('plugin:') && drag.fromDir === 'out') {
      const pn = pluginList.find(x => `plugin:${x.id}` === fromBase);
      const dstPn = pluginList.find(x => `plugin:${x.id}` === toBase);
      if (pn && dstPn) { pushPluginUndo(pn); syncChainLink(pn, dstPn); }
      else if (pn) {
        pushPluginUndo(pn);
        let patch = { ...pn, outputTargetId: targetNodeId };
        if (targetChOff !== null) {
          patch = { ...patch, ...applySlotChannel(pn, false, fromPin ? fromPin.slot : 0, targetChOff) };
        }
        postCmd('updatePluginNode', patch);
        showToast(`Wired ${pn.name} Out ${(fromPin?.slot ?? 0) + 1} → ${candNode?.title || 'target'}${targetChOff !== null ? ` (#${targetChOff + 1})` : ''} (Ctrl+Z to undo)`);
      }
    } else if (fromBase.startsWith('plugin:') && drag.fromDir === 'in') {
      const pn = pluginList.find(x => `plugin:${x.id}` === fromBase);
      const srcPn = pluginList.find(x => `plugin:${x.id}` === toBase);
      if (pn && srcPn) { pushPluginUndo(srcPn); syncChainLink(srcPn, pn); }
      else if (pn) {
        pushPluginUndo(pn);
        let patch = { ...pn, inputSourceId: targetNodeId };
        if (targetChOff !== null) {
          patch = { ...patch, ...applySlotChannel(pn, true, fromPin ? fromPin.slot : 0, targetChOff) };
        }
        postCmd('updatePluginNode', patch);
        showToast(`Wired ${candNode?.title || 'source'}${targetChOff !== null ? ` (#${targetChOff + 1})` : ''} → ${pn.name} In ${(fromPin?.slot ?? 0) + 1} (Ctrl+Z to undo)`);
      }
    } else if (toBase.startsWith('plugin:')) {
      const pn = pluginList.find(x => `plugin:${x.id}` === toBase);
      if (pn) {
        pushPluginUndo(pn);
        if (drag.fromDir === 'out') {
          let patch = { ...pn, inputSourceId: drag.fromNodeId };
          if (fromChOff !== null) {
            patch = { ...patch, ...applySlotChannel(pn, true, toPin ? toPin.slot : 0, fromChOff) };
          }
          postCmd('updatePluginNode', patch);
          showToast(`Wired source${fromChOff !== null ? ` (#${fromChOff + 1})` : ''} → ${pn.name} In ${(toPin?.slot ?? 0) + 1}`);
        } else {
          let patch = { ...pn, outputTargetId: drag.fromNodeId };
          if (fromChOff !== null) {
            patch = { ...patch, ...applySlotChannel(pn, false, toPin ? toPin.slot : 0, fromChOff) };
          }
          postCmd('updatePluginNode', patch);
          showToast(`Wired ${pn.name} Out ${(toPin?.slot ?? 0) + 1} → target${fromChOff !== null ? ` (#${fromChOff + 1})` : ''}`);
        }
      }
    }
  });
  nodesLayer.addEventListener('input', (ev) => {
    const t = ev.target;
    if (t.dataset.qEpVol) {
      const lbl = nodesLayer.querySelector(`[data-q-val-for="ep:${CSS.escape(t.dataset.qEpVol)}"]`);
      if (lbl) lbl.textContent = `${t.value}%`;
    } else if (t.dataset.qSessVol) {
      const lbl = nodesLayer.querySelector(`[data-q-val-for="sess:${CSS.escape(t.dataset.qSessVol)}"]`);
      if (lbl) lbl.textContent = `${t.value}%`;
    } else if (t.dataset.qVmGain) {
      const lbl = nodesLayer.querySelector(`[data-q-val-for="vm:${CSS.escape(t.dataset.qVmKey)}"]`);
      if (lbl) lbl.textContent = `${t.value}dB`;
    } else if (t.dataset.qPluginGain) {
      const lbl = nodesLayer.querySelector(`[data-q-val-for="plug:${CSS.escape(t.dataset.qPluginGain)}"]`);
      if (lbl) lbl.textContent = `${t.value}dB`;
    }
  });
  nodesLayer.addEventListener('change', (ev) => {
    const t = ev.target;
    if (t.dataset.qEpVol) {
      postCmd('setEndpointVolume', { endpointId: t.dataset.qEpVol, volume: Number(t.value) / 100 });
    } else if (t.dataset.qSessVol) {
      const sess = state.snapshot?.sessions.find(x => x.key === t.dataset.qSessVol);
      if (sess) postCmd('setSessionAudio', { endpointId: sess.endpointId, pid: sess.processId, sessionInstanceId: sess.sessionInstanceIdentifier, volume: Number(t.value) / 100 });
    } else if (t.dataset.qVmGain) {
      postCmd('setVmParam', { paramName: t.dataset.qVmGain, value: Number(t.value) });
    } else if (t.dataset.qAppRoutePid) {
      postCmd('setAppEndpoint', { pid: Number(t.dataset.qAppRoutePid), flow: t.dataset.qAppRouteFlow, endpointId: t.value });
    } else if (t.dataset.qPluginGain) {
      const pn = (state.snapshot?.plugins?.nodes || []).find(x => x.id === t.dataset.qPluginGain);
      if (pn) postCmd('updatePluginNode', { ...pn, gainDb: Number(t.value) });
    }
  });
      laneHeaders.addEventListener('click', (ev) => {
    const fp = ev.target.closest('[data-app-filter]');
    if (fp) {
      ev.stopPropagation();
      state.appFilter = fp.dataset.appFilter || 'all';
      persistSettings();
      renderRoutingMap();
      return;
    }
    const ap = ev.target.closest('[data-api-filter]');
    if (ap) {
      ev.stopPropagation();
      state.apiFilter = ap.dataset.apiFilter || 'all';
      persistSettings();
      renderRoutingMap();
      return;
    }
    const epf = ev.target.closest('[data-ep-filter]');
    if (epf) {
      ev.stopPropagation();
      state.epFilter = epf.dataset.epFilter || 'all';
      persistSettings();
      renderRoutingMap();
      return;
    }
    const s3f = ev.target.closest('[data-s3-filter]');
    if (s3f) {
      ev.stopPropagation();
      state.stage3Filter = s3f.dataset.s3Filter || 'all';
      persistSettings();
      renderRoutingMap();
      return;
    }
    const s4f = ev.target.closest('[data-s4-filter]');
    if (s4f) {
      ev.stopPropagation();
      state.stage4Filter = s4f.dataset.s4Filter || 'all';
      persistSettings();
      renderRoutingMap();
      return;
    }
    const s5f = ev.target.closest('[data-s5-filter]');
    if (s5f) {
      ev.stopPropagation();
      state.stage5Filter = s5f.dataset.s5Filter || 'all';
      persistSettings();
      renderRoutingMap();
      return;
    }
    const s6f = ev.target.closest('[data-s6-filter]');
    if (s6f) {
      ev.stopPropagation();
      state.stage6Filter = s6f.dataset.s6Filter || 'all';
      persistSettings();
      renderRoutingMap();
      return;
    }
    const cs = ev.target.closest('[data-clear-solo]');
    if (cs && state.soloSessionBackup) {
      ev.stopPropagation();
      const sObj = state.snapshot?.sessions?.find(x => x.key === state.soloSessionBackup.soloKey);
      if (sObj) toggleSoloSession(sObj);
      else { state.soloSessionBackup = null; renderRoutingMap(); }
    }
  });

  nodesLayer.addEventListener('click', (ev) => {
    if (ev.target.closest('.port-handle')) { ev.stopPropagation(); return; }
    if (ev.target.tagName === 'SELECT') { ev.stopPropagation(); return; }
    const qBtn = ev.target.closest('button[data-clear-clip], button[data-q-excl], button[data-q-excl-prio], button[data-q-sysfx], button[data-q-mic-agc], button[data-q-mic-loud], button[data-q-raw-ep], button[data-q-ep-mute], button[data-q-ep-def-toggle], button[data-q-ep-def-role], button[data-q-ep-enable], button[data-q-sess-mute], button[data-q-sess-solo], button[data-q-open-loc], button[data-q-copy], button[data-q-vm-param], button[data-q-vm-ins], button[data-q-plugin-bypass], button[data-q-plugin-del], button[data-q-plugin-engine], button[data-q-plugin-gui], button[data-q-pl-ch], button[data-q-pl-flag], button[data-q-asio-toggle], input[type="range"]');
    if (qBtn) {
      ev.stopPropagation();
      if (qBtn.dataset.clearClip) {
        state.clipLatches?.delete(qBtn.dataset.clearClip);
        renderRoutingMap();
        showToast('Cleared 0 dBFS clip latch.');
      } else if (qBtn.dataset.qVmIns) {
        const val = Number(qBtn.dataset.val || 0);
        const idxs = qBtn.dataset.qVmIns.split(',').map(x => Number(x)).filter(x => Number.isFinite(x));
        for (const k of idxs) {
          postCmd('setVmParam', { paramName: `Patch.insert[${k}]`, value: val });
        }
        showToast(`Voicemeeter Patch Insert (${idxs.map(i => '#' + (i + 1)).join(',')}) → ${val ? 'ON' : 'OFF'}`);
      } else if (qBtn.dataset.qAsioToggle) {
        const aid = qBtn.dataset.qAsioToggle;
        if (state.expandedAsioIds.has(aid)) state.expandedAsioIds.delete(aid);
        else state.expandedAsioIds.add(aid);
        persistSettings();
        renderRoutingMap();
      } else if (qBtn.dataset.qPlCh) {
        const pn = (state.snapshot?.plugins?.nodes || []).find(x => x.id === qBtn.dataset.qPlCh);
        if (pn) {
          const isIn = qBtn.dataset.dir === 'in';
          const delta = Number(qBtn.dataset.delta || 0);
          const rt = (state.snapshot?.plugins?.runtimeStates || {})[pn.id] || {};
          const maxCh = Math.max(8, isIn ? (rt.numInputs || 8) : (rt.numOutputs || 8));
          const cur = Math.max(1, Math.min(maxCh, (isIn ? pn.inputChannels : pn.outputChannels) || 2));
          const next = Math.max(1, Math.min(maxCh, cur + delta));
          if (next !== cur) {
            postCmd('updatePluginNode', isIn ? { ...pn, inputChannels: next } : { ...pn, outputChannels: next });
          }
        }
      } else if (qBtn.dataset.qPlFlag) {
        const pn = (state.snapshot?.plugins?.nodes || []).find(x => x.id === qBtn.dataset.qPlFlag);
        if (pn) {
          const flag = qBtn.dataset.flag;
          postCmd('updatePluginNode', { ...pn, [flag]: !pn[flag] });
        }
      } else if (qBtn.dataset.qPluginEngine) {
        postCmd(qBtn.dataset.run === '1' ? 'stopPluginEngine' : 'startPluginEngine', { id: qBtn.dataset.qPluginEngine });
      } else if (qBtn.dataset.qPluginGui) {
        postCmd('openPluginEditor', { id: qBtn.dataset.qPluginGui });
      } else if (qBtn.dataset.qPluginBypass) {
        const pn = (state.snapshot?.plugins?.nodes || []).find(x => x.id === qBtn.dataset.qPluginBypass);
        if (pn) postCmd('updatePluginNode', { ...pn, bypassed: qBtn.dataset.cur !== '1', enabled: true });
      } else if (qBtn.dataset.qPluginDel) {
        postCmd('removePluginNode', { id: qBtn.dataset.qPluginDel });
      } else if (qBtn.dataset.qExcl) {
        const epId = qBtn.dataset.qExcl;
        const nextAllow = qBtn.dataset.cur !== '1';
        const epObj = state.snapshot?.endpoints?.find(x => x.id === epId);
        if (epObj) { epObj.allowExclusiveMode = nextAllow; renderRoutingMap(); }
        postCmd('setExclusiveMode', { endpointId: epId, allow: nextAllow });
      } else if (qBtn.dataset.qExclPrio) {
        const epId = qBtn.dataset.qExclPrio;
        const nextPrio = qBtn.dataset.cur !== '1';
        const epObj = state.snapshot?.endpoints?.find(x => x.id === epId);
        if (epObj) { epObj.exclusiveModePriority = nextPrio; renderRoutingMap(); }
        postCmd('setExclusiveMode', { endpointId: epId, priority: nextPrio });
      } else if (qBtn.dataset.qSysfx) {
        const epId = qBtn.dataset.qSysfx;
        const nextEnabled = qBtn.dataset.cur === '1';
        const epObj = state.snapshot?.endpoints?.find(x => x.id === epId);
        if (epObj) { epObj.disableSysFx = !nextEnabled; renderRoutingMap(); }
        postCmd('setSysFxEnabled', { endpointId: epId, enabled: nextEnabled });
      } else if (qBtn.dataset.qMicAgc) {
        const epId = qBtn.dataset.qMicAgc;
        const nextOn = qBtn.dataset.cur !== '1';
        const epObj = state.snapshot?.endpoints?.find(x => x.id === epId);
        if (epObj) { epObj.micAgcEnabled = nextOn; renderRoutingMap(); }
        postCmd('setMicAgc', { endpointId: epId, enabled: nextOn });
      } else if (qBtn.dataset.qMicLoud) {
        const epId = qBtn.dataset.qMicLoud;
        const nextOn = qBtn.dataset.cur !== '1';
        const epObj = state.snapshot?.endpoints?.find(x => x.id === epId);
        if (epObj) { epObj.micLoudnessEnabled = nextOn; renderRoutingMap(); }
        postCmd('setMicLoudness', { endpointId: epId, enabled: nextOn });
      } else if (qBtn.dataset.qRawEp) {
        const epId = qBtn.dataset.qRawEp;
        const enableRaw = qBtn.dataset.cur !== '1';
        const isCap = qBtn.dataset.flow === 'Capture';
        const epObj = state.snapshot?.endpoints?.find(x => x.id === epId);
        if (epObj) {
          epObj.disableSysFx = enableRaw;
          if (enableRaw) { epObj.allowExclusiveMode = true; epObj.exclusiveModePriority = true; if (isCap) { if (epObj.micAgcEnabled === true) epObj.micAgcEnabled = false; if (epObj.micLoudnessEnabled === true) epObj.micLoudnessEnabled = false; } }
          renderRoutingMap();
        }
        postCmd('setRawEndpointMode', { endpointId: epId, enableRaw, isCapture: isCap });
      } else if (qBtn.dataset.qEpMute) {
        const epId = qBtn.dataset.qEpMute;
        const nextMute = qBtn.dataset.cur !== '1';
        const epObj = state.snapshot?.endpoints?.find(x => x.id === epId);
        if (epObj?.volume) { epObj.volume.isMuted = nextMute; renderRoutingMap(); }
        postCmd('setEndpointVolume', { endpointId: epId, mute: nextMute });
      }
      else if (qBtn.dataset.qEpDefToggle) {
        state.openDefMenuEpId = (state.openDefMenuEpId === qBtn.dataset.qEpDefToggle) ? null : qBtn.dataset.qEpDefToggle;
        renderRoutingMap();
      }
      else if (qBtn.dataset.qEpDefRole) {
        postCmd('setDefaultEndpoint', { endpointId: qBtn.dataset.qEpDefRole, role: qBtn.dataset.role });
        state.openDefMenuEpId = null;
      }
      else if (qBtn.dataset.qEpEnable) postCmd('setEndpointEnabled', { endpointId: qBtn.dataset.qEpEnable, enabled: true });
      else if (qBtn.dataset.qSessMute) {
        const sess = state.snapshot?.sessions.find(x => x.key === qBtn.dataset.qSessMute);
        if (sess) {
          const nextMute = qBtn.dataset.cur !== '1';
          sess.isMuted = nextMute;
          renderRoutingMap();
          postCmd('setSessionAudio', { endpointId: sess.endpointId, pid: sess.processId, sessionInstanceId: sess.sessionInstanceIdentifier, mute: nextMute });
        }
      } else if (qBtn.dataset.qSessSolo) {
        const sess = state.snapshot?.sessions.find(x => x.key === qBtn.dataset.qSessSolo);
        if (sess) toggleSoloSession(sess);
      } else if (qBtn.dataset.qOpenLoc) {
        postCmd('openFileLocation', { path: qBtn.dataset.qOpenLoc });
      } else if (qBtn.dataset.qCopy) {
        const txt = qBtn.dataset.qCopy;
        navigator.clipboard?.writeText(txt).then(() => showToast('Copied to clipboard.')).catch(() => {});
      } else if (qBtn.dataset.qVmParam) {
        postCmd('setVmParam', { paramName: qBtn.dataset.qVmParam, value: Number(qBtn.dataset.qVal) });
      }
      return;
    }

    const dgRow = ev.target.closest('.dev-group-row');
    if (dgRow) {
      ev.stopPropagation();
      const clickedId = dgRow.dataset.dgNodeId;
      const isSame = state.selectedGroupItemId === clickedId;
      state.selectedGroupItemId = isSame ? null : clickedId;
      state.selectedNodeId = null;
      state.selectedEdgeId = null;
      if (!isSame) {
        const rType = dgRow.dataset.dgRefType;
        const rId = dgRow.dataset.dgRefId;
        const origNode = state.snapshot?.graph?.nodes?.find(x => x.id === clickedId) || null;
        inspectReference(rType, rId, origNode);
      }
      renderRoutingMap();
      return;
    }

    const stackRow = ev.target.closest('.app-stack-row');
    if (stackRow) {
      ev.stopPropagation();
      const sKey = stackRow.dataset.stackSess;
      const rowNodeId = stackRow.dataset.rowNodeId;
      const isSame = state.selectedGroupItemId === rowNodeId;
      state.selectedGroupItemId = isSame ? null : rowNodeId;
      state.selectedNodeId = null;
      state.selectedEdgeId = null;
      if (!isSame) inspectReference('Session', sKey);
      renderRoutingMap();
      return;
    }

    const el = ev.target.closest('.node-card');
    if (!el) return;
    ev.stopPropagation();
    const id = el.dataset.id;
    // Ctrl+Click or Shift+Click toggles multi-node selection for Bulk Configuration
    if (ev.ctrlKey || ev.shiftKey) {
      if (state.selectedMultiIds.has(id)) state.selectedMultiIds.delete(id);
      else state.selectedMultiIds.add(id);
      updateMultiSelectBar();
      renderRoutingMap();
      return;
    }
    const changed = state.selectedNodeId !== id;
    state.selectedNodeId = id;
    state.selectedGroupItemId = null;
    state.selectedEdgeId = null;
    const node = state._mapNodesById?.get(id);
    if (node) inspectReference(node.refType, node.refId, node);
    renderRoutingMap();
    if (changed || state.zoom < 0.85) zoomToNode(id);
  });
  wireHitSvg.addEventListener('click', (ev) => {
    const path = ev.target.closest('.wire-hit');
    if (!path) return;
    ev.stopPropagation();
    const eid = path.dataset.edgeId;
    state.selectedEdgeId = (state.selectedEdgeId === eid) ? null : eid;
    state.selectedNodeId = null;
    state.selectedGroupItemId = null;
    clearDirtyInspector();
    if (state.selectedEdgeId) {
      state.selectedInspect = null;
      inspectEdge(state._mapEdgesById?.get(state.selectedEdgeId));
    } else {
      state.selectedInspect = null;
      inspector.classList.add('collapsed');
    }
    renderRoutingMap();
  });
  // Responsive hover delay (280ms) to trace connected chains without flashing while skimming across cards
  nodesLayer.addEventListener('mouseover', (ev) => {
    if (wireDragState) return;
    const el = ev.target.closest('.node-card');
    if (!el) return;
    const id = el.dataset.id;
    if (state.hoverNodeId === id) return;
    clearTimeout(hoverDelayTimer);
    hoverDelayTimer = setTimeout(() => {
      if (state.hoverNodeId !== id && !wireDragState) {
        state.hoverNodeId = id;
        updateHighlightClasses(state._mapAdj);
      }
    }, 280);
  });
  nodesLayer.addEventListener('mouseout', (ev) => {
    const el = ev.target.closest('.node-card');
    if (!el) return;
    const nextEl = ev.relatedTarget?.closest?.('.node-card');
    if (nextEl === el) return;
    clearTimeout(hoverDelayTimer);
    hoverDelayTimer = null;
    if (state.hoverNodeId === el.dataset.id) {
      state.hoverNodeId = null;
      updateHighlightClasses(state._mapAdj);
    }
  });

  function inspectEdge(edge) {
    if (!edge || !state.snapshot) return;
    inspector.classList.remove('collapsed');
    const fromNode = state.snapshot.graph.nodes.find(n => n.id === edge.fromId);
    const toNode = state.snapshot.graph.nodes.find(n => n.id === edge.toId);
    const origFrom = edge._origFromId || edge.fromId || '';
    const origTo = edge._origToId || edge.toId || '';
    const isPlugWire = edge.kind === 'PluginIn' || edge.kind === 'PluginOut' || origFrom.startsWith('plugin:') || origTo.startsWith('plugin:');
    inspKicker.textContent = `CONNECTION · ${edge.flow.toUpperCase()}`;
    inspTitle.textContent = edge.label || edge.kind;
    inspBody.innerHTML =
      `<div class="insp-action-bar">
        ${isPlugWire ? `<button class="ctrl-btn danger" id="edgeDisconnectBtn" data-tip="Disconnect this VST/DSP wire (shortcut: Delete key).">Disconnect Wire (Del)</button>` : ''}
        ${fromNode ? `<button class="ctrl-btn" id="edgeFromBtn">Inspect Source</button>` : ''}
        ${toNode ? `<button class="ctrl-btn" id="edgeToBtn">Inspect Target</button>` : ''}
      </div>` +
      renderHealthSection(edge.healthIssues, edge.healthLevel, 'Path Health Warnings on This Wire') +
      kvGroup('Connection Details', [
        ['Label', edge.label],
        ['Kind', edge.kind],
        ['Flow Direction', edge.flow],
        ['Source Node', fromNode ? `${fromNode.title} (${fromNode.layerName})` : origFrom],
        ['Target Node', toNode ? `${toNode.title} (${toNode.layerName})` : origTo],
        ['Active Stream', edge.isActiveSignal ? 'Yes' : 'No'],
        ['Live Audio Signal', edge.hasLiveAudio ? 'Yes' : 'No (Silent / Reference)']
      ]);
    document.getElementById('edgeDisconnectBtn')?.addEventListener('click', () => disconnectPluginEdge(edge));
    document.getElementById('edgeFromBtn')?.addEventListener('click', () => {
      if (fromNode) {
        state.selectedEdgeId = null;
        state.selectedNodeId = fromNode.id;
        inspectReference(fromNode.refType, fromNode.refId, fromNode);
        updateHighlightClasses(state._mapAdj);
      }
    });
    document.getElementById('edgeToBtn')?.addEventListener('click', () => {
      if (toNode) {
        state.selectedEdgeId = null;
        state.selectedNodeId = toNode.id;
        inspectReference(toNode.refType, toNode.refId, toNode);
        updateHighlightClasses(state._mapAdj);
      }
    });
  }

  function updateHighlightClasses(cachedAdj) {
    if (clearTraceBtn) {
      if (state.selectedEdgeId && state._mapEdgesById?.has(state.selectedEdgeId)) {
        const se = state._mapEdgesById.get(state.selectedEdgeId);
        clearTraceBtn.textContent = `Line: ${(se.label || se.kind).slice(0, 20)} ×`;
        clearTraceBtn.style.display = 'inline-flex';
      } else if (state.selectedNodeId && state.snapshot) {
        const selNode = state.snapshot.graph.nodes.find(x => x.id === state.selectedNodeId);
        const selTitle = selNode ? (selNode.title.length > 20 ? selNode.title.slice(0, 19) + '…' : selNode.title) : 'Node';
        clearTraceBtn.textContent = `Tracing: ${selTitle} ×`;
        clearTraceBtn.style.display = 'inline-flex';
      } else {
        clearTraceBtn.style.display = 'none';
      }
    }

    // Wire labels ONLY ever display for the single line explicitly clicked by the user!
    wireLabelsSvg.querySelectorAll('.wire-label-group').forEach(g => {
      g.style.display = (state.selectedEdgeId && g.dataset.edgeId === state.selectedEdgeId) ? 'block' : 'none';
    });

    if (state.selectedEdgeId && state._mapEdgesById?.has(state.selectedEdgeId)) {
      const se = state._mapEdgesById.get(state.selectedEdgeId);
      nodesLayer.querySelectorAll('.node-card').forEach(el => {
        const inSet = el.dataset.id === se.fromId || el.dataset.id === se.toId;
        el.classList.toggle('highlighted', inSet);
        el.classList.toggle('dimmed', !inSet);
        el.classList.remove('selected');
      });
      wiresSvg.querySelectorAll('.wire, .port-dot').forEach(w => {
        const isSel = w.dataset.edgeId === state.selectedEdgeId;
        w.classList.toggle('selected-wire', isSel);
        w.classList.toggle('highlighted', isSel);
        w.classList.toggle('dimmed', !isSel);
      });
      return;
    }

    let focusId = state.hoverNodeId || state.selectedNodeId;
    const visibleIds = state._mapNodesById;
    if (focusId && visibleIds && !visibleIds.has(focusId)) {
      if (state.hoverNodeId === focusId) state.hoverNodeId = null;
      focusId = state.selectedNodeId && visibleIds.has(state.selectedNodeId) ? state.selectedNodeId : null;
    }
    if (!focusId || !state.snapshot) {
      nodesLayer.querySelectorAll('.node-card').forEach(el => {
        el.classList.remove('dimmed', 'highlighted');
        el.classList.toggle('selected', el.dataset.id === state.selectedNodeId);
      });
      wiresSvg.querySelectorAll('.wire, .port-dot').forEach(w => w.classList.remove('dimmed', 'highlighted', 'selected-wire'));
      return;
    }

    const adj = cachedAdj || buildAdjacency(getFilteredGraph().edges);
    const connected = getConnectedSubgraph(focusId, adj);

    nodesLayer.querySelectorAll('.node-card').forEach(el => {
      const id = el.dataset.id;
      const inSet = connected.has(id);
      el.classList.toggle('highlighted', inSet);
      el.classList.toggle('dimmed', !inSet);
      el.classList.toggle('selected', id === state.selectedNodeId);
    });

    wiresSvg.querySelectorAll('.wire, .port-dot').forEach(w => {
      const inSet = connected.has(w.dataset.from) && connected.has(w.dataset.to);
      w.classList.remove('selected-wire');
      w.classList.toggle('highlighted', inSet);
      w.classList.toggle('dimmed', !inSet);
    });
  }

  // Helper: check if an endpoint currently has active sessions or live audio
  function isEndpointActiveSignal(epId) {
    const s = state.snapshot;
    if (!s) return false;
    const ep = s.endpoints.find(e => e.id === epId);
    if (ep?.peakMeter?.masterPeak > 0.00005) return true;
    return s.sessions.some(x => x.endpointId === epId && x.state === 'Active' && (!state.hideSelf || !x.processName.toLowerCase().includes('audioroutemap')));
  }

  function isKernelDeviceActiveSignal(kd) {
    const s = state.snapshot;
    if (!s) return false;
    const n = s.graph.nodes.find(x => x.id === `drv:${kd.instanceId}`);
    return !!n?.isActiveSignal;
  }

  // TAB 2: Endpoints & Latency Matrix (+ Active Sessions table + Sorting + Inline Mute + Locate on Map)
  function renderEndpointsTab() {
    const s = state.snapshot;
    const epMap = new Map(s.endpoints.map(e => [e.id, e]));
    let eps = s.endpoints.slice();
    if (!state.showOffline) eps = eps.filter(e => e.state === 'Active');
    if (state.flowFilter === 'Render' || state.flowFilter === 'Capture')
      eps = eps.filter(e => e.dataFlow === state.flowFilter);
    if (state.flowFilter === 'activeSignal')
      eps = eps.filter(e => isEndpointActiveSignal(e.id));
    if (state.search)
      eps = eps.filter(e => matchesValues(e, state.search));

    const { col, dir } = state.epSort;
    eps.sort((a, b) => {
      let va, vb;
      if (col === 'flow') { va = a.dataFlow; vb = b.dataFlow; }
      else if (col === 'state') { va = a.state; vb = b.state; }
      else if (col === 'sr') { va = a.mixFormat?.sampleRate || 0; vb = b.mixFormat?.sampleRate || 0; }
      else if (col === 'period') { va = a.latency?.currentEnginePeriodMs || a.latency?.defaultDevicePeriodMs || 999; vb = b.latency?.currentEnginePeriodMs || b.latency?.defaultDevicePeriodMs || 999; }
      else if (col === 'vol') { va = a.volume?.masterScalar ?? -1; vb = b.volume?.masterScalar ?? -1; }
      else if (col === 'peak') { va = a.peakMeter?.masterPeak || 0; vb = b.peakMeter?.masterPeak || 0; }
      else if (col === 'apo') { va = a.apoPipeline?.stages?.length || 0; vb = b.apoPipeline?.stages?.length || 0; }
      else { va = a.friendlyName || ''; vb = b.friendlyName || ''; }
      if (typeof va === 'number' && typeof vb === 'number') return (va - vb) * dir;
      return String(va).localeCompare(String(vb)) * dir;
    });

    const selfIds = new Set(s.graph.nodes.filter(n => n.category === 'App' && n.metrics?.IsSelf === 'true').map(n => n.refId));
    let sessRows = s.sessions.filter(x => (!state.hideSelf || !selfIds.has(x.key)));
    const epTabSig = `ep|${state.search}|${state.flowFilter}|${state.showOffline}|${state.hideSelf}|${col}:${dir}|${state.selectedRowKey}|${eps.map(e => `${e.id}:${e.state}:${e.isDefaultConsole}:${e.isDefaultCommunications}:${e.volume?.isMuted}:${Math.round((e.volume?.masterScalar||0)*100)}:${Math.round((e.peakMeter?.masterPeak||0)*100)}:${e.mixFormat?.sampleRate}`).join(',')}|${sessRows.map(x => `${x.key}:${x.state}:${x.isMuted}:${Math.round((x.volumeScalar||0)*100)}:${Math.round((x.peakLevel||0)*100)}`).join(',')}`;
    const epWrapCheck = document.getElementById('endpointsWrap');
    if (state.lastTabSig.endpoints === epTabSig && epWrapCheck?.children?.length > 0) return;
    state.lastTabSig.endpoints = epTabSig;
    if (state.flowFilter === 'Render' || state.flowFilter === 'Capture')
      sessRows = sessRows.filter(x => x.dataFlow === state.flowFilter);
    if (state.flowFilter === 'activeSignal')
      sessRows = sessRows.filter(x => x.state === 'Active' || x.peakLevel > 0.00005);
    if (state.search)
      sessRows = sessRows.filter(x => matchesValues(x, state.search));

    const sortArrow = (c) => state.epSort.col === c ? `<span class="sort-arrow">${state.epSort.dir === 1 ? '▲' : '▼'}</span>` : '';
    const wrap = document.getElementById('endpointsTableWrap');
    wrap.innerHTML = `<div class="section-card">
      <div class="section-head">
        <span>Audio Endpoints, Formats &amp; Real-Time WASAPI Latency</span>
        <span class="sub">${eps.length} endpoints · click headers to sort</span>
      </div>
      <table class="data-table">
        <thead>
          <tr>
            <th class="sortable" data-sort="flow">Flow${sortArrow('flow')}</th>
            <th class="sortable" data-sort="name">Endpoint${sortArrow('name')}</th>
            <th class="sortable" data-sort="state">State / Roles${sortArrow('state')}</th>
            <th class="sortable" data-sort="sr">Mix Format (Engine)${sortArrow('sr')}</th>
            <th>Device Format (HW)</th>
            <th class="sortable" data-sort="period">Engine Period${sortArrow('period')}</th>
            <th class="sortable" data-sort="vol">Volume / Peak${sortArrow('vol')}</th>
            <th class="sortable" data-sort="apo">APOs / SysFx${sortArrow('apo')}</th>
            <th>Actions</th>
          </tr>
        </thead>
        <tbody>
          ${eps.length === 0 ? `<tr><td colspan="9" class="empty-row">No endpoints match the current filters.</td></tr>` : eps.map(ep => {
            const roles = [];
            if (ep.isDefaultConsole) roles.push('<span class="tag render">Console</span>');
            if (ep.isDefaultMultimedia) roles.push('<span class="tag render">Media</span>');
            if (ep.isDefaultCommunications) roles.push('<span class="tag virtual">Comms</span>');
            const lat = ep.latency;
            const periodStr = lat
              ? (lat.currentEnginePeriodMs > 0
                  ? `${lat.currentEnginePeriodMs} ms (${lat.currentEnginePeriodFrames}f) · min ${lat.minEnginePeriodMs} ms`
                  : `def ${lat.defaultDevicePeriodMs} ms · min ${lat.minDevicePeriodMs} ms`)
              : '—';
            const epDbStr = ep.volume ? (Math.abs(ep.volume.masterDb) < 0.05 ? '0 dB' : `${ep.volume.masterDb} dB`) : '';
            const vol = ep.volume ? `${Math.round(ep.volume.masterScalar * 100)}% (${epDbStr})${ep.volume.isMuted ? ' MUTED' : ''}` : '—';
            const peakVal = ep.peakMeter?.masterPeak || 0;
            const peakPct = peakToMeterPct(peakVal);
            const hasEpStereo = Array.isArray(ep.peakMeter?.channelPeaks) && ep.peakMeter.channelPeaks.length >= 2;
            const epTblMeter = hasEpStereo
              ? `<div class="tbl-stereo-meter">
                  <div class="meter-bar stereo-lane"><div class="meter-fill" style="clip-path:inset(0 ${100 - peakToMeterPct(ep.peakMeter.channelPeaks[0])}% 0 0)"></div></div>
                  <div class="meter-bar stereo-lane"><div class="meter-fill" style="clip-path:inset(0 ${100 - peakToMeterPct(ep.peakMeter.channelPeaks[1])}% 0 0)"></div></div>
                </div>`
              : `<div class="inline-meter"><div style="width:${peakPct}%"></div></div>`;
            const apoCount = ep.apoPipeline?.stages?.length || 0;
            const sysFxTag = ep.disableSysFx ? '<span class="tag warn">Bypassed</span>' : `<span class="tag capture">${apoCount} APOs</span>`;
            const resamp = ep.formatResamplingActive ? '<span class="tag warn" data-tip="Mix Format differs from Device Format — Windows performs real-time SRC/channel conversion.">SRC</span>' : '';
            const exclTag = `${ep.isExclusiveInUse ? `<span class="tag danger" data-tip="Ex.C — Actively held in Exclusive/KS mode by: ${esc(ep.exclusiveInUseBy || 'Client')}">Ex.C</span>` : ''}${ep.allowExclusiveMode === false ? '<span class="tag" data-tip="Exclusive mode disabled (Ex.A OFF)">No Excl</span>' : ''}`;
            const selCls = state.selectedRowKey === `Endpoint:${ep.id}` ? 'row-selected' : '';
            return `<tr class="clickable ${selCls}" data-ep="${esc(ep.id)}">
              <td><span class="tag ${ep.dataFlow === 'Render' ? 'render' : 'capture'}">${esc(ep.dataFlow)}</span></td>
              <td><strong>${esc(ep.friendlyName)}</strong><div class="mono dim">${esc(ep.formFactor)} · ${esc(ep.jackSubTypeName)}${ep.topology?.hardwareDeviceId ? ` · ${esc(ep.topology.hardwareDeviceId.split('\\')[0])}` : ''}</div></td>
              <td><span class="tag ${ep.state === 'Active' ? 'capture' : ''}">${esc(ep.state)}</span> ${roles.join('')}</td>
              <td class="mono">${esc(ep.mixFormat?.summary || '—')} ${resamp}</td>
              <td class="mono">${esc(ep.deviceFormat?.summary || '—')} ${exclTag}</td>
              <td class="mono">${esc(periodStr)}</td>
              <td class="mono">${esc(vol)}<div class="dim">${formatDbfs(peakVal)}</div>${epTblMeter}</td>
              <td>${sysFxTag}</td>
              <td>
                ${ep.volume ? `<button class="mini-btn ${ep.volume.isMuted ? 'danger active' : ''}" data-ep-mute="${esc(ep.id)}" data-cur-mute="${ep.volume.isMuted ? 1 : 0}">${ep.volume.isMuted ? 'Unmute' : 'Mute'}</button>` : ''}
                <button class="mini-btn" data-locate="ep:${esc(ep.id)}">Map</button>
              </td>
            </tr>`;
          }).join('')}
        </tbody>
      </table>
    </div>

    <div class="section-card">
      <div class="section-head">
        <span>Application Audio Sessions (Windows Volume Mixer)</span>
        <span class="sub">${sessRows.length} sessions${state.hideSelf ? ' · self hidden' : ''}</span>
      </div>
      <table class="data-table">
        <thead>
          <tr>
            <th>Flow</th>
            <th>Application</th>
            <th>State</th>
            <th>Target Endpoint</th>
            <th>APIs</th>
            <th>Volume / Peak</th>
            <th>Actions</th>
          </tr>
        </thead>
        <tbody>
          ${sessRows.length === 0 ? `<tr><td colspan="7" class="empty-row">No audio sessions match the current filters.</td></tr>` : sessRows.map(x => {
            const epNode = epMap.get(x.endpointId);
            const gNode = s.graph.nodes.find(n => n.id === `app:${x.key}`);
            const effPeak = gNode?.peakLevel ?? x.peakLevel ?? 0;
            const appDisp = x.friendlyAppName || x.processName;
            const ico = x.iconDataUrl ? `<img class="app-stack-ico" src="${x.iconDataUrl}" alt="" style="vertical-align:middle;margin-right:5px" />` : '';
            const badgeTxt = x.isMuted ? 'MUTED' : (gNode?.hasLiveAudio ? 'LIVE' : esc(x.state));
            const badgeCls = x.isMuted ? 'warn' : (gNode?.hasLiveAudio ? 'capture' : (x.state === 'Active' ? 'render' : ''));
            const pendingTag = x.routePendingRestart ? ' <span class="tag warn" data-tip="Per-app route changed — restart app to move stream">Restart</span>' : '';
            const legacyTxt = x.loadedLegacyDlls?.length ? ` <span class="dim" data-tip="Loaded legacy DLLs in process (not necessarily active transport)">(+${esc(x.loadedLegacyDlls.join(', '))})</span>` : '';
            const winSub = x.windowTitle && x.windowTitle !== appDisp ? `<div class="dim" style="font-size:10px;font-style:italic;max-width:220px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap" title="${esc(x.windowTitle)}">${esc(x.windowTitle)}</div>` : '';
            const flowEps = s.endpoints.filter(e => e.state === 'Active' && e.dataFlow === x.dataFlow);
            const curRoute = x.dataFlow === 'Capture' ? (x.persistedInputEndpointId || '') : (x.persistedOutputEndpointId || '');
            const routeSel = x.processId > 0
              ? `<select class="ctrl-select tbl-route-sel" data-sess-route-pid="${x.processId}" data-sess-route-flow="${esc(x.dataFlow)}">
                  <option value="" ${curRoute === '' ? 'selected' : ''}>System Default</option>
                  ${flowEps.map(fe => `<option value="${esc(fe.id)}" ${curRoute === fe.id ? 'selected' : ''}>${esc(fe.friendlyName)}</option>`).join('')}
                </select>`
              : '';
            const hasStereo = Array.isArray(x.channelPeaks) && x.channelPeaks.length >= 2;
            const tblMeter = hasStereo
              ? `<div class="tbl-stereo-meter">
                  <div class="meter-bar stereo-lane"><div class="meter-fill" style="clip-path:inset(0 ${100 - peakToMeterPct(x.channelPeaks[0])}% 0 0)"></div></div>
                  <div class="meter-bar stereo-lane"><div class="meter-fill" style="clip-path:inset(0 ${100 - peakToMeterPct(x.channelPeaks[1])}% 0 0)"></div></div>
                </div>`
              : `<div class="inline-meter"><div style="width:${peakToMeterPct(effPeak)}%"></div></div>`;
            const selCls = state.selectedRowKey === `Session:${x.key}` ? 'row-selected' : '';
            return `<tr class="clickable ${selCls}" data-sess="${esc(x.key)}">
              <td><span class="tag ${x.dataFlow === 'Render' ? 'render' : 'capture'}">${esc(x.dataFlow)}</span></td>
              <td>${ico}<strong>${esc(appDisp)}</strong><div class="mono dim">${esc(x.processName)} · PID ${x.processId}${x.isSystemSounds ? ' · System' : ''}</div>${winSub}</td>
              <td><span class="tag ${badgeCls}">${badgeTxt}</span>${pendingTag}</td>
              <td class="mono">${esc(epNode?.friendlyName || x.endpointName)}${routeSel}</td>
              <td class="mono">${esc(x.activeApi || 'WASAPI')}${legacyTxt}</td>
              <td class="mono">${Math.round(x.volumeScalar * 100)}% <span class="dim">${scalarToDbLabel(x.volumeScalar)}</span>${x.isMuted ? ' MUTED' : ''}<div class="dim">${formatDbfs(effPeak)}</div>${tblMeter}</td>
              <td>
                <button class="mini-btn ${x.isMuted ? 'danger active' : ''}" data-sess-mute="${esc(x.key)}" data-cur-mute="${x.isMuted ? 1 : 0}">${x.isMuted ? 'Unmute' : 'Mute'}</button>
                <button class="mini-btn" data-locate="app:${esc(x.key)}">Map</button>
              </td>
            </tr>`;
          }).join('')}
        </tbody>
      </table>
    </div>`;

    wrap.querySelectorAll('th.sortable').forEach(th => {
      th.addEventListener('click', () => {
        const c = th.dataset.sort;
        if (state.epSort.col === c) state.epSort.dir *= -1;
        else state.epSort = { col: c, dir: 1 };
        renderEndpointsTab();
      });
    });
    wrap.querySelectorAll('tr[data-ep]').forEach(tr => {
      tr.addEventListener('click', () => {
        state.selectedRowKey = `Endpoint:${tr.dataset.ep}`;
        inspectReference('Endpoint', tr.dataset.ep);
        renderEndpointsTab();
      });
    });
    wrap.querySelectorAll('tr[data-sess]').forEach(tr => {
      tr.addEventListener('click', () => {
        state.selectedRowKey = `Session:${tr.dataset.sess}`;
        inspectReference('Session', tr.dataset.sess);
        renderEndpointsTab();
      });
    });
    wrap.querySelectorAll('[data-ep-mute]').forEach(btn => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        postCmd('setEndpointVolume', { endpointId: btn.dataset.epMute, mute: btn.dataset.curMute !== '1' });
      });
    });
    wrap.querySelectorAll('[data-sess-mute]').forEach(btn => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const x = s.sessions.find(ss => ss.key === btn.dataset.sessMute);
        if (x) postCmd('setSessionAudio', { endpointId: x.endpointId, pid: x.processId, sessionInstanceId: x.sessionInstanceIdentifier, mute: btn.dataset.curMute !== '1' });
      });
    });
    wrap.querySelectorAll('[data-sess-route-pid]').forEach(sel => {
      sel.addEventListener('click', (e) => e.stopPropagation());
      sel.addEventListener('change', (e) => {
        e.stopPropagation();
        postCmd('setAppEndpoint', { pid: Number(sel.dataset.sessRoutePid), flow: sel.dataset.sessRouteFlow, endpointId: sel.value });
      });
    });
    wrap.querySelectorAll('[data-locate]').forEach(btn => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        locateOnMap(btn.dataset.locate);
      });
    });
  }

  // TAB 3: APOs & Effects (clickable registered APOs + usage count + activeSignal filter + render cache)
  function renderAposTab() {
    const s = state.snapshot;
    const boundCounts = new Map();
    for (const ep of s.endpoints) {
      for (const st of (ep.apoPipeline?.stages || [])) {
        const key = (st.apo.clsid || '').toUpperCase();
        boundCounts.set(key, (boundCounts.get(key) || 0) + 1);
      }
    }

    let eps = s.endpoints.filter(e => (e.apoPipeline?.stages?.length || 0) > 0);
    if (!state.showOffline) eps = eps.filter(e => e.state === 'Active');
    if (state.flowFilter === 'Render' || state.flowFilter === 'Capture')
      eps = eps.filter(e => e.dataFlow === state.flowFilter);
    if (state.flowFilter === 'activeSignal')
      eps = eps.filter(e => isEndpointActiveSignal(e.id));
    if (state.search) eps = eps.filter(e => matchesValues(e, state.search));

    let sysApos = s.registeredApos;
    if (state.flowFilter === 'activeSignal')
      sysApos = sysApos.filter(a => (boundCounts.get((a.clsid || '').toUpperCase()) || 0) > 0);
    if (state.search) sysApos = sysApos.filter(a => matchesValues(a, state.search));

    const sig = `apos|${state.showOffline}|${state.flowFilter}|${state.search}|${state.selectedRowKey}|${eps.map(e => `${e.id}:${e.state}:${e.disableSysFx}:${e.apoPipeline?.stages?.length || 0}`).join(',')}|${sysApos.length}`;
    if (state.lastTabSig.apos === sig) return;
    state.lastTabSig.apos = sig;

    const wrap = document.getElementById('aposWrap');
    wrap.innerHTML = `
      <div class="section-card">
        <div class="section-head">
          <span>Active &amp; Bound Endpoint APO Pipelines (SFX → MFX → EFX inside audiodg.exe)</span>
          <span class="sub">${eps.length} endpoints with APOs</span>
        </div>
        <table class="data-table">
          <thead>
            <tr>
              <th>Endpoint</th>
              <th>SysFx / Modes</th>
              <th>Stage</th>
              <th>APO Name</th>
              <th>Company / Version</th>
              <th>DLL Binary</th>
              <th>Actions</th>
            </tr>
          </thead>
          <tbody>
            ${eps.length === 0 ? `<tr><td colspan="7" class="empty-row">No bound APO pipelines match the current filters.</td></tr>` : eps.flatMap(ep => ep.apoPipeline.stages.map((st, idx) => {
              const ver = st.apo.fileVersion || st.apo.version;
              const co = st.apo.companyName || st.apo.copyright || '—';
              const selCls = state.selectedRowKey === `Endpoint:${ep.id}` ? 'row-selected' : '';
              return `<tr class="clickable ${selCls}" data-ep="${esc(ep.id)}">
                <td>${idx === 0 ? `<strong>${esc(ep.friendlyName)}</strong> <span class="tag ${ep.dataFlow === 'Render' ? 'render' : 'capture'}">${esc(ep.dataFlow)}</span>` : '<span class="dim">↳</span>'}</td>
                <td>${idx === 0 ? `${ep.disableSysFx ? '<span class="tag warn">Bypassed</span>' : '<span class="tag capture">Enabled</span>'}${(ep.apoPipeline.processingModes || []).length ? `<div class="mono dim" style="margin-top:2px">${esc(ep.apoPipeline.processingModes.join(', '))}</div>` : ''}` : ''}</td>
                <td><span class="tag virtual">${esc(st.stage)}</span></td>
                <td><strong>${esc(st.apo.friendlyName)}</strong><div class="mono dim">${esc(st.apo.clsid)}</div></td>
                <td class="mono">${esc(co)}${ver ? ` · v${esc(ver)}` : ''}</td>
                <td class="mono dim">${esc(st.apo.dllPath)}</td>
                <td>${idx === 0 ? `<button class="mini-btn" data-locate="apo:${esc(ep.id)}">Map</button>` : `<button class="mini-btn" data-apo-clsid="${esc(st.apo.clsid)}">APO</button>`}</td>
              </tr>`;
            })).join('')}
          </tbody>
        </table>
      </div>

      <div class="section-card">
        <div class="section-head">
          <span>All Registered System APOs (HKLM\\SOFTWARE\\Classes\\AudioEngine\\AudioProcessingObjects)</span>
          <span class="sub">${sysApos.length} registered APOs · click any row to inspect registry</span>
        </div>
        <table class="data-table">
          <thead>
            <tr>
              <th>Status</th>
              <th>Friendly Name</th>
              <th>Company / Copyright</th>
              <th>Version</th>
              <th>Flags</th>
              <th>DLL Path</th>
              <th>CLSID</th>
            </tr>
          </thead>
          <tbody>
            ${sysApos.length === 0 ? `<tr><td colspan="7" class="empty-row">No registered APOs match the current filters.</td></tr>` : sysApos.map(a => {
              const cnt = boundCounts.get((a.clsid || '').toUpperCase()) || 0;
              const selCls = state.selectedRowKey === `Apo:${a.clsid}` ? 'row-selected' : '';
              return `<tr class="clickable ${selCls}" data-apo-row="${esc(a.clsid)}">
                <td>${cnt > 0 ? `<span class="tag capture">Bound (${cnt})</span>` : `<span class="tag">Unused</span>`}</td>
                <td><strong>${esc(a.friendlyName)}</strong></td>
                <td>${esc(a.companyName || a.copyright || '—')}</td>
                <td class="mono">${esc(a.fileVersion || a.version || '—')}</td>
                <td class="mono">${esc(a.flagsText)}</td>
                <td class="mono dim">${esc(a.dllPath)}</td>
                <td class="mono dim">${esc(a.clsid)}</td>
              </tr>`;
            }).join('')}
          </tbody>
        </table>
      </div>
    `;

    wrap.querySelectorAll('tr[data-ep]').forEach(tr => {
      tr.addEventListener('click', () => {
        state.selectedRowKey = `Endpoint:${tr.dataset.ep}`;
        inspectReference('Endpoint', tr.dataset.ep);
        state.lastTabSig.apos = '';
        renderAposTab();
      });
    });
    wrap.querySelectorAll('tr[data-apo-row]').forEach(tr => {
      tr.addEventListener('click', () => {
        state.selectedRowKey = `Apo:${tr.dataset.apoRow}`;
        inspectReference('Apo', tr.dataset.apoRow);
        state.lastTabSig.apos = '';
        renderAposTab();
      });
    });
    wrap.querySelectorAll('[data-apo-clsid]').forEach(btn => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        state.selectedRowKey = `Apo:${btn.dataset.apoClsid}`;
        inspectReference('Apo', btn.dataset.apoClsid);
        state.lastTabSig.apos = '';
        renderAposTab();
      });
    });
    wrap.querySelectorAll('[data-locate]').forEach(btn => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        locateOnMap(btn.dataset.locate);
      });
    });
  }

  // TAB 4: Legacy & MIDI APIs (full inspectors + Active Signal/Offline filtering + ASIO/MIDI/Mixer relations)
  function renderLegacyTab() {
    const s = state.snapshot;
    const leg = s.legacyApis;
    const epById = new Map(s.endpoints.map(e => [e.id, e]));
    const epName = (id) => epById.get(id)?.friendlyName || id || '—';
    const isEpVisible = (id) => !id || state.showOffline || !epById.has(id) || epById.get(id).state === 'Active';
    const isEpSig = (id) => !!(id && isEndpointActiveSignal(id));
    const q = state.search;
    const showRender = state.flowFilter !== 'Capture';
    const showCapture = state.flowFilter !== 'Render';
    const onlyActive = state.flowFilter === 'activeSignal';

    const waveRows = [
      ...(showRender ? leg.waveOutDevices : []),
      ...(showCapture ? leg.waveInDevices : [])
    ].filter(w => (!state.legacyHideUnmapped || !!w.mappedEndpointId) && isEpVisible(w.mappedEndpointId) && (!onlyActive || isEpSig(w.mappedEndpointId)) && (!q || matchesValues(w, q) || epName(w.mappedEndpointId).toLowerCase().includes(q)));

    const dsRows = [
      ...(showRender ? leg.directSoundRender : []),
      ...(showCapture ? leg.directSoundCapture : [])
    ].filter(d => (!state.legacyHideUnmapped || !!d.mappedEndpointId) && isEpVisible(d.mappedEndpointId) && (!onlyActive || isEpSig(d.mappedEndpointId)) && (!q || matchesValues(d, q) || epName(d.mappedEndpointId).toLowerCase().includes(q)));

    const asioRows = leg.asioDrivers.filter(a =>
      (!onlyActive || (a.relatedEndpointIds || []).some(isEpSig)) &&
      (!q || matchesValues(a, q)));

    const midiRows = [
      ...(showRender ? leg.midiOutDevices : []),
      ...(showCapture ? leg.midiInDevices : [])
    ].filter(m => !onlyActive && (!q || matchesValues(m, q)));

    const mixerRows = leg.mixerDevices.filter(mx =>
      (!state.legacyHideUnmapped || !!mx.mappedEndpointId) &&
      isEpVisible(mx.mappedEndpointId) &&
      (!onlyActive || isEpSig(mx.mappedEndpointId)) &&
      (!q || matchesValues(mx, q)));

    const sig = `legacy|${state.showOffline}|${state.legacyHideUnmapped}|${state.flowFilter}|${state.search}|${state.selectedRowKey}|${waveRows.map(w => `${w.deviceId}:${w.mappedEndpointId}`).join(',')}|${dsRows.map(d => `${d.guid}:${d.mappedEndpointId}`).join(',')}|${asioRows.map(a => `${a.name}:${a.sampleRate}:${a.bufferSize}:${a.probeError || ''}`).join(',')}|${midiRows.length}|${mixerRows.length}`;
    if (state.lastTabSig.legacy === sig) return;
    state.lastTabSig.legacy = sig;

    const wrap = document.getElementById('legacyWrap');
    wrap.innerHTML = `
      <div class="section-card" style="padding:8px 14px;display:flex;align-items:center;gap:12px;flex-wrap:wrap;justify-content:space-between">
        <label style="display:inline-flex;align-items:center;gap:6px;font-size:11.5px;color:var(--text-dim);cursor:pointer">
          <input type="checkbox" id="legHideUnmappedChk" ${state.legacyHideUnmapped ? 'checked' : ''} />
          <span>Hide unmapped MME / DirectSound / Mixer devices</span>
        </label>
        <button type="button" class="ctrl-btn" id="legReprobeAsioBtn" data-tip="Clear cached IASIO probes and re-query live sample rates, buffers, latencies, and channel names.">↻ Re-Probe ASIO Drivers</button>
      </div>
      <div class="section-card">
        <div class="section-head"><span>MME WaveOut / WaveIn (winmm.dll) → WASAPI Endpoint Mapping</span><span class="sub">${waveRows.filter(w => w.direction === 'WaveOut').length} Out · ${waveRows.filter(w => w.direction === 'WaveIn').length} In</span></div>
        <table class="data-table">
          <thead><tr><th>Direction</th><th>ID</th><th>MME Device Name (32-char)</th><th>Ch</th><th>Formats / Support</th><th>Driver Ver</th><th>Mapped WASAPI Endpoint</th><th>Actions</th></tr></thead>
          <tbody>
            ${waveRows.length === 0 ? `<tr><td colspan="8" class="empty-row">No MME devices match the current filters.</td></tr>` : waveRows.map(w => {
              const rType = w.direction === 'WaveOut' ? 'WaveOut' : 'WaveIn';
              const mapId = w.direction === 'WaveOut' ? `mme:out:${w.deviceId}` : `mme:in:${w.deviceId}`;
              const selCls = state.selectedRowKey === `${rType}:${w.deviceId}` ? 'row-selected' : '';
              return `<tr class="clickable ${selCls}" data-leg-type="${rType}" data-leg-id="${w.deviceId}" data-ep="${esc(w.mappedEndpointId)}">
                <td><span class="tag ${w.direction === 'WaveOut' ? 'render' : 'capture'}">${esc(w.direction)}</span></td>
                <td class="mono">${w.deviceId}</td>
                <td><strong>${esc(w.name)}</strong></td>
                <td class="mono">${w.channels}</td>
                <td class="mono">${esc(w.formatsSummary)}${w.supportSummary ? `<div class="dim">${esc(w.supportSummary)}</div>` : ''}</td>
                <td class="mono">${esc(w.driverVersion)}</td>
                <td>${esc(epName(w.mappedEndpointId))}</td>
                <td><button class="mini-btn" data-locate="${esc(mapId)}">Map</button></td>
              </tr>`;
            }).join('')}
          </tbody>
        </table>
      </div>

      <div class="section-card">
        <div class="section-head"><span>DirectSound Render &amp; Capture (dsound.dll)</span><span class="sub">${dsRows.filter(d => d.direction === 'Render').length} Render · ${dsRows.filter(d => d.direction === 'Capture').length} Capture</span></div>
        <table class="data-table">
          <thead><tr><th>Direction</th><th>Description</th><th>GUID</th><th>Module</th><th>Mapped WASAPI Endpoint</th><th>Actions</th></tr></thead>
          <tbody>
            ${dsRows.length === 0 ? `<tr><td colspan="6" class="empty-row">No DirectSound devices match the current filters.</td></tr>` : dsRows.map(d => {
              const mapId = d.direction === 'Render' ? `ds:out:${d.guid}` : `ds:in:${d.guid}`;
              const selCls = state.selectedRowKey === `DirectSound:${d.guid}` ? 'row-selected' : '';
              return `<tr class="clickable ${selCls}" data-leg-type="DirectSound" data-leg-id="${esc(d.guid)}" data-ep="${esc(d.mappedEndpointId)}">
                <td><span class="tag ${d.direction === 'Render' ? 'render' : 'capture'}">${esc(d.direction)}</span></td>
                <td><strong>${esc(d.description)}</strong></td>
                <td class="mono dim">${esc(d.guid)}</td>
                <td class="mono dim">${esc(d.module || '—')}</td>
                <td>${esc(epName(d.mappedEndpointId))}</td>
                <td><button class="mini-btn" data-locate="${esc(mapId)}">Map</button></td>
              </tr>`;
            }).join('')}
          </tbody>
        </table>
      </div>

      <div class="section-card">
        <div class="section-head"><span>ASIO Drivers (HKLM\\SOFTWARE\\ASIO · x64 / WOW6432 / HKCU)</span><span class="sub">${asioRows.length} drivers</span></div>
        <table class="data-table">
          <thead><tr><th>ASIO Driver</th><th>Company / Version</th><th>Mapped / Related Endpoints</th><th>InprocServer32 DLL</th><th>Actions</th></tr></thead>
          <tbody>
            ${asioRows.length === 0 ? `<tr><td colspan="5" class="empty-row">No ASIO drivers match the current filters.</td></tr>` : asioRows.map(a => {
              const relEps = (a.relatedEndpointIds || []).map(id => epName(id));
              const selCls = state.selectedRowKey === `Asio:${a.name}` ? 'row-selected' : '';
              const bitBadge = a.bitness ? `<span class="tag virtual">${esc(a.bitness)}</span>` : '';
              const missBadge = a.driverExists === false ? `<span class="tag warn">MISSING</span>` : (a.probeError ? `<span class="tag warn" data-tip="${esc(a.probeError)}">PROBE ERR</span>` : '');
              const mapLine = a.mappedEndpointId ? `<div class="mono" style="color:var(--render)">OUT → ${esc(epName(a.mappedEndpointId))}</div>` : '';
              const mapCapLine = a.mappedCaptureEndpointId ? `<div class="mono" style="color:var(--capture)">IN ← ${esc(epName(a.mappedCaptureEndpointId))}</div>` : '';
              const latMs = (a.sampleRate > 0 && a.bufferSize > 0) ? `${(a.bufferSize * 1000 / a.sampleRate).toFixed(1)}ms` : '';
              const rangeTxt = (a.minBuffer || a.maxBuffer) ? ` (${a.minBuffer}–${a.maxBuffer})` : '';
              const chBadge = (a.inputChannels || a.outputChannels) ? `<span class="tag">${a.inputChannels}in/${a.outputChannels}out${a.sampleRate ? ` · ${a.sampleRate / 1000}k` : ''}${a.bufferSize ? ` · ${a.bufferSize}f${latMs ? ` (${latMs})` : ''}` : ''}${a.sampleTypeName ? ` · ${esc(a.sampleTypeName)}` : ''}</span>` : '';
              return `<tr class="clickable ${selCls}" data-leg-type="Asio" data-leg-id="${esc(a.name)}">
                <td><strong>${esc(a.name)}</strong> ${bitBadge} ${chBadge} ${missBadge}<div class="mono dim">${esc(a.clsid)}${rangeTxt}</div></td>
                <td class="mono">${esc(a.companyName || '—')}${a.fileVersion ? ` · ${esc(a.fileVersion)}` : ''}</td>
                <td class="mono dim">${mapCapLine}${mapLine}${!mapCapLine && !mapLine ? `${relEps.length ? `${relEps.length} internal strip taps` : `${(a.relatedKernelDeviceIds || []).length} drivers`}` : ''}</td>
                <td class="mono dim">${esc(a.dllPath)}</td>
                <td>
                  <button class="mini-btn" data-locate="asio:${esc(a.name)}">Map</button>
                  <button class="mini-btn" data-leg-copy="${esc(a.clsid)}" title="Copy CLSID">CLSID</button>
                  ${a.dllPath ? `<button class="mini-btn" data-leg-folder="${esc(a.dllPath)}" title="Open DLL folder in Explorer">Dir</button>` : ''}
                </td>
              </tr>`;
            }).join('')}
          </tbody>
        </table>
      </div>

      <div class="section-card">
        <div class="section-head"><span>MIDI Out / MIDI In &amp; MME Mixers</span><span class="sub">${midiRows.filter(m => m.direction === 'MidiOut').length} MidiOut · ${midiRows.filter(m => m.direction === 'MidiIn').length} MidiIn · ${mixerRows.length} Mixers</span></div>
        <table class="data-table">
          <thead><tr><th>Type</th><th>ID</th><th>Name</th><th>Technology / Destinations</th><th>Mapped Device / Endpoint</th><th>Version</th><th>Actions</th></tr></thead>
          <tbody>
            ${(midiRows.length === 0 && mixerRows.length === 0) ? `<tr><td colspan="7" class="empty-row">No MIDI ports or mixers match the current filters.</td></tr>` : ''}
            ${midiRows.map(m => {
              const midKey = `${m.direction}:${m.deviceId}`;
              const selCls = state.selectedRowKey === `Midi:${midKey}` ? 'row-selected' : '';
              return `<tr class="clickable ${selCls}" data-leg-type="Midi" data-leg-id="${esc(midKey)}">
                <td><span class="tag virtual">${esc(m.direction)}</span></td>
                <td class="mono">${m.deviceId}</td>
                <td><strong>${esc(m.name)}</strong></td>
                <td class="mono">${esc(m.technology)}</td>
                <td class="mono dim">${esc(m.mappedPnpId || '—')}</td>
                <td class="mono">${esc(m.driverVersion)}</td>
                <td><button class="mini-btn" data-locate="midi:${esc(midKey)}">Map</button></td>
              </tr>`;
            }).join('')}
            ${mixerRows.map(mx => {
              const selCls = state.selectedRowKey === `Mixer:${mx.deviceId}` ? 'row-selected' : '';
              return `<tr class="clickable ${selCls}" data-leg-type="Mixer" data-leg-id="${mx.deviceId}">
                <td><span class="tag">Mixer</span></td>
                <td class="mono">${mx.deviceId}</td>
                <td><strong>${esc(mx.name)}</strong></td>
                <td class="mono">${mx.destinations} destinations</td>
                <td class="mono dim">${esc(epName(mx.mappedEndpointId))}</td>
                <td class="mono">${esc(mx.driverVersion)}</td>
                <td>${mx.mappedEndpointId ? `<button class="mini-btn" data-locate="ep:${esc(mx.mappedEndpointId)}">Map</button>` : ''}</td>
              </tr>`;
            }).join('')}
          </tbody>
        </table>
      </div>
    `;

    wrap.querySelector('#legHideUnmappedChk')?.addEventListener('change', (e) => {
      state.legacyHideUnmapped = e.target.checked;
      persistSettings();
      renderLegacyTab();
    });
    wrap.querySelector('#legReprobeAsioBtn')?.addEventListener('click', () => {
      postCmd('reprobeAsio');
    });
    wrap.querySelectorAll('[data-leg-copy]').forEach(btn => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        navigator.clipboard?.writeText(btn.dataset.legCopy).then(() => showToast('Copied CLSID.')).catch(() => {});
      });
    });
    wrap.querySelectorAll('[data-leg-folder]').forEach(btn => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        postCmd('openFileLocation', { path: btn.dataset.legFolder });
      });
    });
    wrap.querySelectorAll('tr[data-leg-type]').forEach(tr => {
      tr.addEventListener('click', () => {
        const t = tr.dataset.legType;
        const id = tr.dataset.legId;
        state.selectedRowKey = `${t}:${id}`;
        inspectReference(t, id);
        state.lastTabSig.legacy = '';
        renderLegacyTab();
      });
    });
    wrap.querySelectorAll('[data-locate]').forEach(btn => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        locateOnMap(btn.dataset.locate);
      });
    });
  }

  // TAB 5: Kernel Drivers, Bus, Live DSP Routers & Audio Services
  function renderDriversTab() {
    const s = state.snapshot;
    const epById = new Map(s.endpoints.map(e => [e.id, e]));
    let kds = s.kernelDevices;
    if (!state.showOffline) kds = kds.filter(k => k.isPresent);
    if (state.flowFilter === 'Render' || state.flowFilter === 'Capture')
      kds = kds.filter(k => (k.connectedEndpointIds || []).some(id => epById.get(id)?.dataFlow === state.flowFilter));
    if (state.flowFilter === 'activeSignal')
      kds = kds.filter(k => isKernelDeviceActiveSignal(k));
    if (state.search) kds = kds.filter(k => matchesValues(k, state.search));

    const svcs = s.audioServices.filter(sv => !state.search || matchesValues(sv, state.search));
    const routers = s.virtualRouters || [];

    const wrap = document.getElementById('driversWrap');
    const sc = s.systemConfig || {};
    const drvSig = `${state.search}|${state.flowFilter}|${state.showOffline}|${state.selectedRowKey}|${sc.duckingPreference}|${sc.monoMixEnabled}|${sc.systemResponsiveness}|${kds.map(k => `${k.instanceId}:${k.status}:${k.powerIdleConservationSec}:${k.driverVersion}`).join(',')}|${svcs.map(sv => `${sv.name}:${sv.status}:${sv.processId}`).join(',')}|${routers.map(r => `${r.processId}:${r.buses.map(b => `${b.busId}:${b.sampleRate}:${b.isMuted}`).join('.')}`).join(',')}`;
    if (state.lastTabSig.drivers === drvSig && wrap.children.length > 0) return;
    state.lastTabSig.drivers = drvSig;
    const duckMap = { 0: 'Mute all', 1: '-80%', 2: '-50%', 3: 'Do nothing' };
    const sleepWarnCnt = kds.filter(k => !k.isVirtual && (k.powerIdleConservationSec || 0) > 0).length;
    wrap.innerHTML = `
      <div class="section-card">
        <div class="section-head">
          <span>OS Audio Tuning &amp; Driver PowerSettings</span>
          <span class="sub">Ducking: ${esc(duckMap[sc.duckingPreference] || sc.duckingPreference)} · Mono Mix: ${sc.monoMixEnabled ? 'ON' : 'OFF'} · MMCSS Resp: ${sc.systemResponsiveness ?? 20}% · ${sleepWarnCnt} driver${sleepWarnCnt === 1 ? '' : 's'} with idle sleep &gt;0s · <button class="mini-btn active" id="driversOpenOsTuningBtn">Configure OS Tuning</button></span>
        </div>
      </div>
      ${routers.length ? routers.map(r => `
      <div class="section-card">
        <div class="section-head"><span>Live DSP Router: ${esc(r.edition)} (PID ${r.processId})</span><span class="sub">${r.strips.length} strips · ${r.buses.length} buses · <button class="mini-btn" data-vm-quick="Command.Restart" data-vm-val="1">Restart Engine</button></span></div>
        <table class="data-table">
          <thead><tr><th>Bus</th><th>Kind</th><th>Assigned Device / Mode</th><th>Gain / Mute</th><th>Live Level</th><th>Feeding Strips</th><th>Actions</th></tr></thead>
          <tbody>
            ${r.buses.filter(b => b.deviceName || b.targetEndpointId).map(b => `
              <tr class="clickable" data-vm-bus="${r.processId}|${esc(b.busId)}">
                <td><span class="tag virtual">${esc(b.busId)}</span></td>
                <td><strong>${esc(b.kind)}</strong></td>
                <td class="mono">${esc(b.deviceName || 'Unassigned')}${b.driverMode ? ` · ${esc(b.driverMode)}` : ''}${b.sampleRate ? ` · ${b.sampleRate}Hz` : ''}</td>
                <td class="mono">${b.gainDb} dB${b.isMuted ? ' <span class="tag danger">MUTED</span>' : ''}</td>
                <td class="mono">${formatDbfs(b.peakLevel)}<div class="inline-meter"><div style="width:${peakToMeterPct(b.peakLevel)}%"></div></div></td>
                <td class="mono dim">${esc(r.strips.filter(st => (st.routedBuses || []).includes(b.busId)).map(st => st.name).join(', ') || 'No inputs')}</td>
                <td>
                  <button class="mini-btn ${b.isMuted ? 'danger active' : ''}" data-vm-quick="Bus[${b.index}].Mute" data-vm-val="${b.isMuted ? 0 : 1}">${b.isMuted ? 'Unmute' : 'Mute'}</button>
                  <button class="mini-btn" data-locate="vm:${r.processId}:${esc(b.busId)}">Map</button>
                </td>
              </tr>
            `).join('')}
          </tbody>
        </table>
        <table class="data-table" style="border-top:1px solid var(--border)">
          <thead><tr><th>Input Strip</th><th>Source Device</th><th>Gain / Mute</th><th>Live Level</th><th>Bus Routing Matrix (click to toggle)</th></tr></thead>
          <tbody>
            ${r.strips.map(st => `
              <tr>
                <td><strong>${esc(st.name)}</strong><div class="mono dim">${esc(st.kind)} #${st.index + 1}</div></td>
                <td class="mono dim">${esc(st.sourceDeviceName || 'Unassigned')}${st.sourceDriverMode ? ` · ${esc(st.sourceDriverMode)}` : ''}</td>
                <td class="mono">${st.gainDb} dB <button class="mini-btn ${st.isMuted ? 'danger active' : ''}" data-vm-quick="Strip[${st.index}].Mute" data-vm-val="${st.isMuted ? 0 : 1}">${st.isMuted ? 'Unmute' : 'Mute'}</button></td>
                <td class="mono">${formatDbfs(st.peakLevel)}<div class="inline-meter"><div style="width:${peakToMeterPct(st.peakLevel)}%"></div></div></td>
                <td>${r.buses.map(b => {
                  const on = (st.routedBuses || []).includes(b.busId);
                  return `<button class="vm-route-pill ${on ? 'on' : ''}" data-vm-quick="Strip[${st.index}].${esc(b.busId)}" data-vm-val="${on ? 0 : 1}" title="${on ? 'Disconnect' : 'Route'} ${esc(st.name)} → ${esc(b.busId)}">${esc(b.busId)}</button>`;
                }).join('')}</td>
              </tr>
            `).join('')}
          </tbody>
        </table>
      </div>`).join('') : ''}

      <div class="section-card">
        <div class="section-head"><span>Kernel Audio Drivers, Hardware Bus &amp; Bluetooth Stack</span><span class="sub">${kds.length} PnP devices</span></div>
        <table class="data-table">
          <thead><tr><th>Device</th><th>Bus / Status</th><th>Driver (.sys) &amp; Version</th><th>Connected Endpoints</th><th>Parent Bus Chain</th><th>Actions</th></tr></thead>
          <tbody>
            ${kds.length === 0 ? `<tr><td colspan="6" class="empty-row">No kernel audio drivers match the current filters.</td></tr>` : kds.map(k => {
              const statusCls = k.problemCode > 0 || (k.status || '').startsWith('Problem') ? 'danger' : (k.status === 'Started' ? 'capture' : '');
              const connEps = (k.connectedEndpointIds || []).map(id => epById.get(id)?.friendlyName || '').filter(Boolean);
              const selCls = state.selectedRowKey === `KernelDevice:${k.instanceId}` ? 'row-selected' : '';
              return `<tr class="clickable ${selCls}" data-kd="${esc(k.instanceId)}">
                <td>
                  <strong>${esc(k.friendlyName || k.serviceName)}</strong>
                  <div class="mono dim">${esc(k.instanceId)}</div>
                  ${k.bluetooth ? `<span class="tag render">BT ${esc(k.bluetooth.macAddress)} · ${esc(k.bluetooth.profileName)}</span>` : ''}
                </td>
                <td><span class="tag ${k.isVirtual ? 'virtual' : 'capture'}">${esc(k.busType)}</span> <span class="tag ${statusCls}">${esc(k.status)}</span></td>
                <td class="mono">${esc(k.serviceName || '—')}<div>${esc(k.driverBinaryPath)}</div><div class="dim">${k.driverVersion ? `INF v${esc(k.driverVersion)}` : ''}${k.driverBinaryVersion && k.driverBinaryVersion !== k.driverVersion ? ` · BIN ${esc(k.driverBinaryVersion)}` : ''}</div></td>
                <td class="mono dim">${connEps.length ? `<details class="inline-details"><summary>${connEps.length} endpoint${connEps.length === 1 ? '' : 's'}</summary><div class="dll-wrap">${connEps.map(n => `<span class="tag">${esc(n)}</span>`).join('')}</div></details>` : '—'}</td>
                <td class="mono dim">${k.parentChain.map(p => esc(p.name || p.instanceId)).join(' ← ') || '—'}</td>
                <td><button class="mini-btn" data-locate="drv:${esc(k.instanceId)}">Map</button></td>
              </tr>`;
            }).join('')}
          </tbody>
        </table>
      </div>

      <div class="section-card">
        <div class="section-head"><span>Windows Audio Services &amp; Isolation Process (audiodg.exe)</span><span class="sub">${svcs.length} services/processes · click to inspect loaded DLLs</span></div>
        <table class="data-table">
          <thead><tr><th>Service / Process</th><th>Status / Start</th><th>PID</th><th>Memory / Threads</th><th>Binary Path / Loaded Audio DLLs</th></tr></thead>
          <tbody>
            ${svcs.length === 0 ? `<tr><td colspan="5" class="empty-row">No audio services match the current search.</td></tr>` : svcs.map(sv => {
              const selCls = state.selectedRowKey === `AudioService:${sv.name}:${sv.processId}` ? 'row-selected' : '';
              return `<tr class="clickable ${selCls}" data-svc="${esc(sv.name)}:${sv.processId}">
                <td><strong>${esc(sv.name)}</strong><div class="dim">${esc(sv.displayName)}</div></td>
                <td><span class="tag ${sv.status === 'Running' ? 'capture' : 'warn'}">${esc(sv.status)}</span>${sv.startType ? `<div class="mono dim" style="margin-top:2px">${esc(sv.startType)}</div>` : ''}</td>
                <td class="mono">${sv.processId || '—'}</td>
                <td class="mono">${sv.workingSetMb > 0 ? `${sv.workingSetMb} MB · ${sv.threadCount} thr` : '—'}</td>
                <td class="mono dim">${esc(sv.binaryPath)}${sv.loadedAudioDlls?.length ? `<details class="inline-details"><summary>${sv.loadedAudioDlls.length} loaded audio DLLs</summary><div class="dll-wrap">${sv.loadedAudioDlls.map(d => `<span class="tag">${esc(d.split('\\').pop())}</span>`).join('')}</div></details>` : ''}</td>
              </tr>`;
            }).join('')}
          </tbody>
        </table>
      </div>
    `;

    wrap.querySelectorAll('tr[data-kd]').forEach(tr => {
      tr.addEventListener('click', () => {
        state.selectedRowKey = `KernelDevice:${tr.dataset.kd}`;
        inspectReference('KernelDevice', tr.dataset.kd);
        renderDriversTab();
      });
    });
    wrap.querySelectorAll('tr[data-svc]').forEach(tr => {
      tr.addEventListener('click', () => {
        state.selectedRowKey = `AudioService:${tr.dataset.svc}`;
        inspectReference('AudioService', tr.dataset.svc);
        renderDriversTab();
      });
    });
    wrap.querySelectorAll('tr[data-vm-bus]').forEach(tr => {
      tr.addEventListener('click', () => {
        state.selectedRowKey = `RouterBus:${tr.dataset.vmBus}`;
        inspectReference('RouterBus', tr.dataset.vmBus);
      });
    });
    wrap.querySelectorAll('[data-vm-quick]').forEach(btn => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        postCmd('setVmParam', { paramName: btn.dataset.vmQuick, value: Number(btn.dataset.vmVal) });
      });
    });
    wrap.querySelectorAll('[data-locate]').forEach(btn => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        locateOnMap(btn.dataset.locate);
      });
    });
    document.getElementById('driversOpenOsTuningBtn')?.addEventListener('click', () => inspectOsTuning());
  }

  const FIELD_TIPS = {
    'Endpoint ID': 'Unique Windows MMDevice identifier ({0.0.0...} = Render/Output, {0.0.1...} = Capture/Input).',
    'Form Factor': 'Physical category reported by the driver (Speakers, Headphones, Microphone, Headset, HDMI/DP, etc.).',
    'Jack SubType': 'KSNODETYPE GUID identifying the connector type at the driver boundary.',
    'Physical Speakers': 'Speaker channel layout mask reported by hardware (FL=Front Left, FR=Front Right, FC=Center, LFE=Subwoofer).',
    'Default Roles': 'Console = general apps & games; Multimedia = media players; Communications = voice/video calls.',
    'Event-Driven Mode': 'Whether the driver supports low-jitter hardware interrupt/event-driven buffer notifications.',
    'Spatial Audio': 'Whether Windows Sonic / Spatial Audio object streams are supported on this endpoint.',
    'DirectSound GUID': 'Legacy DirectSound device GUID mapped to this WASAPI endpoint.',
    'WASAPI Mix Format': 'Internal shared-mode format used by the Windows Audio Engine (audiodg.exe) to mix all app streams together.',
    'Mix Channel Mask': 'Active channel speaker bitmask used by the shared-mode mixer.',
    'Hardware Device Format': 'Actual sample rate and bit depth sent from Windows Audio Engine to the driver/hardware.',
    'OEM Format': 'Factory default format configured in the driver INF.',
    'Sample Rate Conversion': 'If Mix Format differs from Device Format, Windows runs real-time Sample Rate/Bit Conversion (SRC).',
    'IAudioClient3': 'Modern Windows 10/11 low-latency audio engine API supporting sub-10ms shared-mode buffer periods.',
    'Current Engine Period': 'Engine Rate / Cadence: how often audiodg.exe wakes up to mix and transfer a buffer (e.g. 480 frames @ 48 kHz = 10 ms). Smaller = lower latency.',
    'Default Engine Period': 'Default shared-mode buffer period chosen by the driver for normal operation.',
    'Min Engine Period': 'Lowest latency buffer period the driver supports in shared mode (IAudioClient3).',
    'Max Engine Period': 'Largest buffer period supported in shared mode.',
    'Policy Period (Default/Min)': 'Configured Audio Engine policy period (SetProcessingPeriod) in milliseconds.',
    'Fundamental Step': 'Buffer period granularity in frames required by the driver when changing Engine Period.',
    'Device Default Period': 'Default interval (ms) between processing passes by the audio engine.',
    'Device Min Period': 'Minimum interval (ms) supported by the device driver.',
    'Master Level': 'Windows Endpoint Master Volume scalar percentage and attenuation in decibels (dB).',
    'Muted': 'Endpoint master mute status in Windows Audio Engine.',
    'Range / Step': 'Hardware/software dB attenuation range and volume step granularity.',
    'Hardware Support': 'Whether Volume, Mute, and PeakMeter are executed in hardware/driver or software.',
    'Per-Channel dB': 'Current dB level of each audio channel (e.g. Left, Right).',
    'Disable_SysFx': 'Registry flag in FxProperties (1 = Bypass all APO audio enhancements, 0 = APOs active).',
    'Processing Modes': 'Signal processing modes supported by the endpoint APOs (Default, Raw, Media, Movie, Communications).',
    'Hardware Device ID': 'Exact PnP Device Instance ID of the kernel driver connected to this endpoint.',
    'KS Node Path': 'Internal Kernel Streaming (KS) hardware subunits inside the .sys driver (DAC, ADC, Volume, Mute, Sum, Mux, PeakMeter).',
    'Volume': 'Application or channel gain/attenuation level.',
    'Live Peak': 'Real-time peak sample amplitude measured on this stream.',
    'Detected APIs': 'Audio APIs detected via loaded DLLs in the application process (WASAPI, DirectSound, MME, XAudio2, ASIO).',
    'MAC Address': 'Bluetooth hardware MAC address of the connected wireless audio device.',
    'Profile': 'Bluetooth transport profile: A2DP = high-quality stereo playback; HFP/HSP = bidirectional voice/mic.',
    'Driver Binary (.sys)': 'Kernel-mode Windows audio driver file handling DMA and hardware communication.'
  };

  function kvGroup(title, rows, groupTip = '') {
    const valid = rows.filter(r => r[1] !== undefined && r[1] !== null && r[1] !== '');
    if (valid.length === 0) return '';
    return `<div class="insp-group">
      <div class="insp-group-title" ${groupTip ? `data-tip="${esc(groupTip)}"` : ''}>${esc(title)}</div>
      ${valid.map(([k, v, rawHtml, customTip]) => {
        const tip = customTip || FIELD_TIPS[k] || '';
        return `<div class="kv-row">
          <span class="kv-k" ${tip ? `data-tip="${esc(tip)}"` : ''}>${esc(k)}</span>
          <span class="kv-v ${rawHtml ? '' : 'copyable'}" ${rawHtml ? '' : `title="Double-click to copy value"`}>${rawHtml ? v : esc(v)}</span>
        </div>`;
      }).join('')}
    </div>`;
  }

  function renderRegistrySection(title, regKeys, scopeId) {
    if (!regKeys || regKeys.length === 0) return '';
    return `<div class="insp-group">
      <div class="insp-group-title" data-tip="Live raw Windows Registry keys & values read directly from HKLM for this node.">${esc(title)} (${regKeys.length} keys)</div>
      ${regKeys.map((rk, i) => {
        const did = `reg:${scopeId}:${rk.path}`;
        const isOpen = state.openDetails.has(did);
        return `
        <details class="reg-details" data-detail-id="${esc(did)}" ${isOpen ? 'open' : ''}>
          <summary class="reg-summary">${esc(rk.path)} (${rk.values.length})</summary>
          ${rk.values.map(v => `<div class="kv-row">
            <span class="kv-k">${esc(v.name)}<span class="reg-type">${esc(v.type)}</span></span>
            <span class="kv-v">${esc(v.data)}</span>
          </div>`).join('')}
        </details>`;
      }).join('')}
    </div>`;
  }

  function renderDriverConfigSection(cfg, scopeId) {
    if (!cfg) return '';
    const settings = cfg.settings || [];
    const headerRows = [
      ['Driver Name', cfg.driverName],
      ['Driver Version', cfg.driverVersion],
      ['Driver Binary', cfg.driverBinary],
      ['Config Store', cfg.registrySubKey ? `HKLM\\${cfg.registrySubKey}` : 'Windows CoreAudio (IPolicyConfig)']
    ];
    let html = kvGroup(`Driver & Internal Engine Info (${cfg.providerType})`, headerRows, 'Driver metadata and internal buffer configuration.');
    if (cfg.supportsEdit && settings.length > 0) {
      const dDid = `drvcfg:${scopeId}`;
      const isOpen = state.openDetails.has(dDid);
      const primarySettings = settings.filter(s => !s.name.match(/_Latency\d+$/));
      const slotSettings = settings.filter(s => s.name.match(/_Latency\d+$/));

      const renderRow = (st) => {
        if (st.kind === 'bool') {
          return `<div class="ctrl-row">
            <label data-tip="Registry DWORD ${esc(st.name)} in HKLM\\${esc(cfg.registrySubKey)}">${esc(st.label)}</label>
            <button type="button" class="ctrl-btn ${st.value ? 'active' : ''}" data-drv-sub="${esc(cfg.registrySubKey)}" data-drv-name="${esc(st.name)}" data-drv-val="${(st.value ? 0 : 1)}">${st.value ? 'ON (1)' : 'OFF (0)'}</button>
          </div>`;
        }
        const opts = (st.options || []).slice();
        if (!opts.includes(st.value)) opts.unshift(st.value);
        return `<div class="ctrl-row">
          <label data-tip="Registry DWORD ${esc(st.name)} in HKLM\\${esc(cfg.registrySubKey)}">${esc(st.label)}${st.unit ? ` (${esc(st.unit)})` : ''}</label>
          <div style="display:flex;gap:5px;align-items:center">
            <select class="ctrl-select" data-drv-sel="${esc(st.name)}" style="max-width:125px">
              ${opts.map(o => `<option value="${o}" ${o === st.value ? 'selected' : ''}>${o}${st.unit ? ` ${esc(st.unit)}` : ''}</option>`).join('')}
            </select>
            <button type="button" class="ctrl-btn" data-drv-apply="${esc(st.name)}" data-drv-sub="${esc(cfg.registrySubKey)}">Save</button>
          </div>
        </div>`;
      };

      html += `<div class="insp-group">
        <div class="insp-group-title" data-tip="Editable driver-level latency, sample rate & loopback values stored in HKLM\\${esc(cfg.registrySubKey)}.">Editable ${esc(cfg.providerType)} Driver Settings</div>
        <div class="ctrl-block">
          ${primarySettings.map(renderRow).join('')}
          ${slotSettings.length > 0 ? `
          <details class="reg-details" data-detail-id="${esc(dDid)}" ${isOpen ? 'open' : ''}>
            <summary class="reg-summary">Per-I/O Slot Latencies (${slotSettings.length} slots)</summary>
            <div style="padding-top:6px;display:flex;flex-direction:column;gap:6px">
              ${slotSettings.map(renderRow).join('')}
            </div>
          </details>` : ''}
          ${cfg.statsNote ? `<div class="insp-note">${esc(cfg.statsNote)}</div>` : ''}
        </div>
      </div>`;
    } else if (cfg.statsNote) {
      html += `<div class="insp-group"><div class="insp-group-title">Driver Buffer Telemetry Note</div><div class="ctrl-block"><div class="insp-note">${esc(cfg.statsNote)}</div></div></div>`;
    }
    return html;
  }

  function bindDriverConfigControls() {
    inspBody.querySelectorAll('button[data-drv-name]').forEach(btn => {
      btn.addEventListener('click', () => {
        postCmd('setDriverConfig', { subKey: btn.dataset.drvSub, valueName: btn.dataset.drvName, value: Number(btn.dataset.drvVal) });
      });
    });
    inspBody.querySelectorAll('button[data-drv-apply]').forEach(btn => {
      btn.addEventListener('click', () => {
        const name = btn.dataset.drvApply;
        const sel = inspBody.querySelector(`select[data-drv-sel="${CSS.escape(name)}"]`);
        if (sel) postCmd('setDriverConfig', { subKey: btn.dataset.drvSub, valueName: name, value: Number(sel.value) });
      });
    });
  }

  function refreshInspectorFromState() {
    if (!state.snapshot) return;
    if (state.selectedEdgeId) {
      const eObj = state._mapEdgesById?.get(state.selectedEdgeId) || state.snapshot.graph.edges.find(x => x.id === state.selectedEdgeId);
      if (eObj) inspectEdge(eObj);
    } else if (state.selectedInspect) {
      const { refType, refId, nodeId } = state.selectedInspect;
      if (refType === 'OsTuning') inspectOsTuning();
      else if (refType === 'HealthReport') inspectHealthReport();
      else if (refType === 'BulkConfig') inspectBulkConfig();
      else if (refType === 'PluginsPlayground') inspectPluginsPlayground(true);
      else if (refType === 'About') return; // preserve live update state while polling
      else {
        const n = nodeId
          ? (state._mapNodesById?.get(nodeId) || state.snapshot.graph.nodes.find(x => x.id === nodeId) ||
             (nodeId.includes('::') ? state.snapshot.graph.nodes.find(x => x.id === nodeId.slice(0, nodeId.lastIndexOf('::'))) : null))
          : null;
        inspectReference(refType, refId, n);
      }
    }
  }

  function getIssueHint(msg) {
    if (!msg) return '';
    if (msg.startsWith('SRC active:'))
      return 'How to fix: Set Hardware Format to match Mix SR (or enable Ex.A and use Exclusive/WDM-KS/ASIO in your app to bypass audiodg.exe resampling).';
    if (msg.startsWith('Channel mismatch:'))
      return 'How to fix: Match Hardware Format channel count to Mix channels if supported. On Bluetooth HFP headsets (e.g. 3ch→1ch), this is normal — use Exclusive/WDM-KS or a dedicated mic to bypass.';
    if (msg.includes('Disable_SysFx is not set to 1'))
      return 'How to fix: Click Fix (or toggle APOs / SysFx OFF) to bypass Windows software effects & Voice Clarity.';
    if (msg.startsWith('Idle sleep timeout:'))
      return 'How to fix: Set Driver Idle Sleep to 0s (Always Awake) to stop wakeup clicks or mic start delays.';
    return '';
  }

  function renderHealthSection(issues, level, title = 'Health & Mismatch Diagnostics') {
    if (!issues || !issues.length) return '';
    const cls = level === 'error' ? 'error' : 'warn';
    const curNodeId = state.selectedNodeId || (state.selectedInspect?.refType === 'Endpoint' ? `ep:${state.selectedInspect.refId}` : '');
    const itemsHtml = issues.map((msg, i) => {
      const hint = getIssueHint(msg);
      const fix = resolveIssueFix({ msg, nodeId: curNodeId, edgeId: state.selectedEdgeId });
      return `<div class="health-item ${cls}">
        <div class="health-item-head">
          <span style="min-width:0">${level === 'error' ? '✖ ' : '⚠ '}${esc(msg)}</span>
          ${fix ? `<button type="button" class="mini-btn fix-btn" data-insp-fix-idx="${i}" data-tip="${esc(fix.tip)}">${esc(fix.label)}</button>` : ''}
        </div>
        ${hint ? `<div class="health-item-hint">${esc(hint)}</div>` : ''}
      </div>`;
    }).join('');
    if (!state._inspFixBindings) {
      state._inspFixBindings = true;
      inspBody.addEventListener('click', (ev) => {
        const b = ev.target.closest('[data-insp-fix-idx]');
        if (!b) return;
        const list = state._lastInspFixes || [];
        const fx = list[Number(b.dataset.inspFixIdx)];
        if (fx) {
          b.disabled = true;
          b.textContent = '…';
          postCmd(fx.cmd, fx.payload);
        }
      });
    }
    state._lastInspFixes = issues.map(msg => resolveIssueFix({ msg, nodeId: curNodeId, edgeId: state.selectedEdgeId }));
    return `<div class="insp-group">
      <div class="insp-group-title">${esc(title)} (${issues.length})</div>
      <div class="health-box">${itemsHtml}</div>
    </div>`;
  }

  function renderDriverPowerSection(kd) {
    if (!kd || !kd.driverClassSubKey) return '';
    const cur = kd.powerIdleConservationSec;
    const perf = kd.powerIdlePerformanceSec;
    const hasVal = cur !== undefined && cur !== null;
    if (!hasVal) return '';
    return `<div class="insp-group">
      <div class="insp-group-title" data-tip="Driver idle sleep timeout stored in HKLM\\SYSTEM\\CurrentControlSet\\Control\\Class\\${esc(kd.driverClassSubKey)}\\PowerSettings. Setting 0s disables idle sleep to eliminate wake-up pops, clicks, and stutter.">Driver PowerSettings · Idle Sleep Timeout</div>
      <div class="ctrl-block">
        <div class="ctrl-row">
          <label>Conservation / Perf Idle</label>
          <span class="mono">${cur}s / ${perf ?? cur}s ${cur === 0 ? '<span class="tag capture">Always Awake</span>' : '<span class="tag warn">Sleeps After Idle</span>'}</span>
        </div>
        <div class="ctrl-row">
          <input type="number" min="0" max="300" step="1" class="ctrl-input" id="kdPowerIdleInput" data-pwr-input="${esc(kd.driverClassSubKey)}" value="${cur}" style="max-width:85px" />
          <button type="button" class="ctrl-btn ${cur === 0 ? 'active' : ''}" data-pwr-set="${esc(kd.driverClassSubKey)}" data-pwr-val="0">0s (Disable Sleep)</button>
          <button type="button" class="ctrl-btn" data-pwr-apply="${esc(kd.driverClassSubKey)}">Save</button>
        </div>
        <div class="insp-note">Editable via Administrator rights. Changes apply after restarting the audio driver or rebooting Windows.</div>
      </div>
    </div>`;
  }

  function bindDriverPowerControls(container = inspBody) {
    container.querySelectorAll('button[data-pwr-set]').forEach(btn => {
      btn.addEventListener('click', () => {
        postCmd('setDriverPowerIdle', { classSubKey: btn.dataset.pwrSet, idleSeconds: Number(btn.dataset.pwrVal) });
      });
    });
    container.querySelectorAll('button[data-pwr-apply]').forEach(btn => {
      btn.addEventListener('click', () => {
        const key = btn.dataset.pwrApply;
        const inp = container.querySelector(`input[data-pwr-input="${CSS.escape(key)}"]`);
        if (inp) postCmd('setDriverPowerIdle', { classSubKey: key, idleSeconds: Number(inp.value) });
      });
    });
  }

  function findSupportedFormatForRate(ep, targetSr, preferBits) {
    if (!ep) return null;
    const list = ep.supportedFormats || [];
    const curCh = ep.deviceFormat?.channels || ep.mixFormat?.channels || 2;
    const curBits = preferBits || ep.deviceFormat?.bitsPerSample || 24;
    const curFloat = ep.deviceFormat?.subFormatName === 'IEEE_FLOAT';
    // Prefer exact SR + channels + bits + float -> SR + channels + bits -> SR + channels -> SR
    return list.find(f => f.sampleRate === targetSr && f.channels === curCh && f.bitsPerSample === curBits && f.isFloat === curFloat)
      || list.find(f => f.sampleRate === targetSr && f.channels === curCh && f.bitsPerSample === curBits)
      || list.find(f => f.sampleRate === targetSr && f.channels === curCh)
      || list.find(f => f.sampleRate === targetSr)
      || null;
  }

  function resolveIssueFix(it) {
    const s = state.snapshot;
    if (!s || !it || !it.msg) return null;
    const msg = it.msg;
    const epById = new Map((s.endpoints || []).map(e => [e.id, e]));
    const kdById = new Map((s.kernelDevices || []).map(k => [k.instanceId, k]));
    const node = it.nodeId ? (s.graph?.nodes || []).find(n => n.id === it.nodeId) : null;
    const edge = it.edgeId ? (s.graph?.edges || []).find(e => e.id === it.edgeId) : null;

    // 1. Exclusive stream active while Ex.A is OFF
    if (msg.includes('while Allow Exclusive (Ex.A) is OFF') && node?.refType === 'Endpoint') {
      return {
        label: 'Fix',
        tip: 'Enable Allow Exclusive Mode (Ex.A = ON) via IPolicyConfig.',
        key: `excl:${node.refId}`,
        cmd: 'setExclusiveMode',
        payload: { endpointId: node.refId, allow: true }
      };
    }

    // 2. Windows 11 Voice Clarity / Offload / Composite APOs active while Disable_SysFx != 1
    if (msg.includes('Disable_SysFx is not set to 1') && node?.refType === 'Endpoint') {
      return {
        label: 'Fix',
        tip: 'Bypass Windows 11 Device Default Effects / Voice Clarity (Disable_SysFx = 1).',
        key: `sysfx:${node.refId}`,
        cmd: 'setSysFxEnabled',
        payload: { endpointId: node.refId, enabled: false }
      };
    }

    // 3. Muted endpoint while active/live audio
    if (msg.startsWith('Endpoint is MUTED') && node?.refType === 'Endpoint') {
      return {
        label: 'Fix',
        tip: 'Unmute this endpoint immediately.',
        key: `epmute:${node.refId}`,
        cmd: 'setEndpointVolume',
        payload: { endpointId: node.refId, mute: false }
      };
    }

    // 4. Muted Voicemeeter Bus while routed strips have live audio
    const busMuteMatch = msg.match(/^Bus (\w+) is MUTED/);
    if (busMuteMatch && node?.refType === 'RouterBus') {
      const [pidStr, busId] = (node.refId || '').split('|');
      const r = (s.virtualRouters || []).find(x => String(x.processId) === pidStr);
      const b = r?.buses?.find(x => x.busId === busId);
      if (b) {
        return {
          label: 'Fix',
          tip: `Unmute Voicemeeter Bus ${b.busId}.`,
          key: `vmbusmute:${r.processId}:${b.index}`,
          cmd: 'setVmParam',
          payload: { paramName: `Bus[${b.index}].Mute`, value: 0 }
        };
      }
    }

    // 5. Muted Voicemeeter Strip while source has live audio
    const stripMuteMatch = msg.match(/^Strip '([^']+)' is MUTED/);
    if (stripMuteMatch) {
      const stName = stripMuteMatch[1];
      for (const r of (s.virtualRouters || [])) {
        const st = r.strips?.find(x => x.name === stName);
        if (st) {
          return {
            label: 'Fix',
            tip: `Unmute Voicemeeter Strip '${st.name}'.`,
            key: `vmstmute:${r.processId}:${st.index}`,
            cmd: 'setVmParam',
            payload: { paramName: `Strip[${st.index}].Mute`, value: 0 }
          };
        }
      }
    }

    // 6. Active driver idle sleep timeout > 0s
    if (msg.startsWith('Idle sleep timeout:') && node?.refType === 'KernelDevice') {
      const kd = kdById.get(node.refId);
      if (kd?.driverClassSubKey) {
        return {
          label: 'Fix',
          tip: 'Set driver PowerSettings ConservationIdleTime & PerformanceIdleTime to 0s (disable sleep; Admin required).',
          key: `pwr:${kd.driverClassSubKey}`,
          cmd: 'setDriverPowerIdle',
          payload: { classSubKey: kd.driverClassSubKey, idleSeconds: 0 }
        };
      }
    }

    // 7. VB-Audio driver internal SR != connected endpoints (e.g. 44100 vs 48000)
    const drvSrMatch = msg.match(/^Internal SR (\d+) Hz ≠ \d+ connected endpoint[^(]*\((\d+) Hz/);
    if (drvSrMatch && node?.refType === 'KernelDevice') {
      const targetSr = Number(drvSrMatch[2]);
      const kd = kdById.get(node.refId);
      const srSt = kd?.driverConfig?.supportsEdit
        ? (kd.driverConfig.settings || []).find(st => st.name.endsWith('_SR'))
        : null;
      if (srSt && targetSr > 0) {
        return {
          label: `Fix → ${targetSr / 1000}k`,
          tip: `Set HKLM\\${kd.driverConfig.registrySubKey}\\${srSt.name} = ${targetSr} Hz (Admin + engine restart required).`,
          key: `drvcfg:${kd.driverConfig.registrySubKey}:${srSt.name}`,
          cmd: 'setDriverConfig',
          payload: { subKey: kd.driverConfig.registrySubKey, valueName: srSt.name, value: targetSr }
        };
      }
    }

    // 8. Endpoint SR != VB-Audio internal SR
    const epVbSrMatch = msg.match(/^Sample rate mismatch: Endpoint (\d+) Hz ≠ VB-Audio internal SR (\d+) Hz/);
    if (epVbSrMatch && node?.refType === 'Endpoint') {
      const ep = epById.get(node.refId);
      const targetSr = Number(epVbSrMatch[2]);
      const fmt = findSupportedFormatForRate(ep, targetSr);
      if (ep && fmt) {
        return {
          label: `Fix → ${targetSr / 1000}k`,
          tip: `Change '${ep.friendlyName}' format to ${fmt.label} to match VB-Audio internal SR.`,
          key: `epfmt:${ep.id}:${targetSr}`,
          cmd: 'setEndpointFormat',
          payload: { endpointId: ep.id, sampleRate: fmt.sampleRate, bitsPerSample: fmt.bitsPerSample, channels: fmt.channels, isFloat: fmt.isFloat }
        };
      }
    }

    // 9. Cross-path SR mismatch: '<src>' (X Hz) -> Bus B (Y Hz)
    const srcBusMatch = msg.match(/^SR mismatch: '([^']+)' \((\d+) Hz\) → Bus \w+ \((\d+) Hz\)/);
    if (srcBusMatch) {
      const targetSr = Number(srcBusMatch[3]);
      let ep = node?.refType === 'Endpoint' ? epById.get(node.refId) : null;
      if (!ep && edge?.fromId?.startsWith('ep:')) ep = epById.get(edge.fromId.slice(3));
      if (!ep) ep = (s.endpoints || []).find(e => e.state === 'Active' && e.friendlyName === srcBusMatch[1]);
      const fmt = findSupportedFormatForRate(ep, targetSr);
      if (ep && fmt) {
        return {
          label: `Fix → ${targetSr / 1000}k`,
          tip: `Change '${ep.friendlyName}' to ${fmt.label} to match Bus rate (${targetSr} Hz).`,
          key: `epfmt:${ep.id}:${targetSr}`,
          cmd: 'setEndpointFormat',
          payload: { endpointId: ep.id, sampleRate: fmt.sampleRate, bitsPerSample: fmt.bitsPerSample, channels: fmt.channels, isFloat: fmt.isFloat }
        };
      }
    }

    // 10. Bus SR != Target endpoint SR
    const busTgtMatch = msg.match(/^Bus \w+ \((\d+) Hz\) ≠ Target '([^']+)' \((\d+) Hz\)/);
    if (busTgtMatch) {
      const busSr = Number(busTgtMatch[1]);
      let ep = node?.refType === 'Endpoint' ? epById.get(node.refId) : null;
      if (!ep) ep = (s.endpoints || []).find(e => e.state === 'Active' && e.friendlyName === busTgtMatch[2]);
      const fmt = findSupportedFormatForRate(ep, busSr);
      if (ep && fmt) {
        return {
          label: `Fix → ${busSr / 1000}k`,
          tip: `Change '${ep.friendlyName}' to ${fmt.label} to match Bus rate (${busSr} Hz).`,
          key: `epfmt:${ep.id}:${busSr}`,
          cmd: 'setEndpointFormat',
          payload: { endpointId: ep.id, sampleRate: fmt.sampleRate, bitsPerSample: fmt.bitsPerSample, channels: fmt.channels, isFloat: fmt.isFloat }
        };
      }
    }

    // 11. Cable SR mismatch: <ren> (X Hz) -> <cap> (Y Hz)
    const cableSrMatch = msg.match(/^Cable SR mismatch: .+ \((\d+) Hz\) → (.+) \((\d+) Hz\)/);
    if (cableSrMatch) {
      const renSr = Number(cableSrMatch[1]);
      const capEp = (s.endpoints || []).find(e => e.state === 'Active' && e.dataFlow === 'Capture' && e.friendlyName === cableSrMatch[2]);
      const fmt = findSupportedFormatForRate(capEp, renSr);
      if (capEp && fmt) {
        return {
          label: `Fix → ${renSr / 1000}k`,
          tip: `Match '${capEp.friendlyName}' to ${fmt.label}.`,
          key: `epfmt:${capEp.id}:${renSr}`,
          cmd: 'setEndpointFormat',
          payload: { endpointId: capEp.id, sampleRate: fmt.sampleRate, bitsPerSample: fmt.bitsPerSample, channels: fmt.channels, isFloat: fmt.isFloat }
        };
      }
    }

    // 12. Bit-depth truncation (ONLY offer Fix if target endpoint actually supports higher bit depth!)
    const bitMatch = msg.match(/^Bit-depth truncation: (\d+)-bit → (\d+)-bit(?: \((.+)\))?/);
    if (bitMatch) {
      const wantBits = Number(bitMatch[1]);
      let ep = node?.refType === 'Endpoint' ? epById.get(node.refId) : null;
      if (!ep && bitMatch[3]) ep = (s.endpoints || []).find(e => e.state === 'Active' && e.friendlyName === bitMatch[3]);
      if (ep && ep.deviceFormat) {
        const fmt = findSupportedFormatForRate(ep, ep.deviceFormat.sampleRate, wantBits);
        if (fmt && fmt.bitsPerSample >= wantBits) {
          return {
            label: `Fix → ${fmt.bitsPerSample}b`,
            tip: `Upgrade '${ep.friendlyName}' to ${fmt.label}.`,
            key: `epfmt:${ep.id}:${fmt.sampleRate}:${fmt.bitsPerSample}`,
            cmd: 'setEndpointFormat',
            payload: { endpointId: ep.id, sampleRate: fmt.sampleRate, bitsPerSample: fmt.bitsPerSample, channels: fmt.channels, isFloat: fmt.isFloat }
          };
        }
      }
    }

    // 13. Disabled target endpoint on active Voicemeeter bus
    const disTargetMatch = msg.match(/^Bus \w+ targets '([^']+)' which is Disabled$/);
    if (disTargetMatch) {
      const ep = (s.endpoints || []).find(e => e.friendlyName === disTargetMatch[1] && e.state === 'Disabled');
      if (ep) {
        return {
          label: 'Enable',
          tip: `Re-enable disabled endpoint '${ep.friendlyName}'.`,
          key: `epen:${ep.id}`,
          cmd: 'setEndpointEnabled',
          payload: { endpointId: ep.id, enabled: true }
        };
      }
    }

    // 14. SRC active: Mix X Hz != Device Y Hz
    const srcActMatch = msg.match(/^SRC active: Mix (\d+) Hz ≠ Device (\d+) Hz/);
    if (srcActMatch && node?.refType === 'Endpoint') {
      const ep = epById.get(node.refId);
      const wantSr = Number(srcActMatch[1]);
      const fmt = findSupportedFormatForRate(ep, wantSr);
      if (ep && fmt) {
        return {
          label: `Fix → ${wantSr / 1000}k`,
          tip: `Set '${ep.friendlyName}' hardware format to ${fmt.label} to eliminate SRC.`,
          key: `epfmt:${ep.id}:${wantSr}`,
          cmd: 'setEndpointFormat',
          payload: { endpointId: ep.id, sampleRate: fmt.sampleRate, bitsPerSample: fmt.bitsPerSample, channels: fmt.channels, isFloat: fmt.isFloat }
        };
      }
      if (ep && !ep.allowExclusiveMode) {
        return {
          label: 'Enable Ex.A',
          tip: 'Enable Exclusive Mode (Ex.A) so apps can bypass audiodg.exe resampling.',
          key: `excl:${ep.id}`,
          cmd: 'setExclusiveMode',
          payload: { endpointId: ep.id, allow: true }
        };
      }
      if (ep) {
        return {
          label: 'Sound Settings',
          tip: 'Open Windows Sound Settings to review/change hardware format.',
          key: `snd:${ep.id}`,
          cmd: 'openSoundSettings',
          payload: { uri: 'ms-settings:sound' }
        };
      }
    }

    // 15. Channel mismatch: Mix Xch != Device Ych
    const chMisMatch = msg.match(/^Channel mismatch: Mix (\d+)ch ≠ Device (\d+)ch/);
    if (chMisMatch && node?.refType === 'Endpoint') {
      const ep = epById.get(node.refId);
      const wantCh = Number(chMisMatch[1]);
      const curSr = ep?.deviceFormat?.sampleRate || 0;
      const fmt = ep && curSr > 0
        ? (ep.supportedFormats || []).find(f => f.sampleRate === curSr && f.channels === wantCh)
        : null;
      if (ep && fmt) {
        return {
          label: `Fix → ${wantCh}ch`,
          tip: `Change '${ep.friendlyName}' to ${fmt.label} to match Mix channels.`,
          key: `epfmt:${ep.id}:${curSr}:${wantCh}`,
          cmd: 'setEndpointFormat',
          payload: { endpointId: ep.id, sampleRate: fmt.sampleRate, bitsPerSample: fmt.bitsPerSample, channels: fmt.channels, isFloat: fmt.isFloat }
        };
      }
      if (ep && !ep.allowExclusiveMode) {
        return {
          label: 'Enable Ex.A',
          tip: 'Enable Exclusive Mode (Ex.A) to allow direct hardware access without channel up/downmix.',
          key: `excl:${ep.id}`,
          cmd: 'setExclusiveMode',
          payload: { endpointId: ep.id, allow: true }
        };
      }
      if (ep) {
        return {
          label: 'Sound Settings',
          tip: 'Open Windows Sound Settings (common on BT HFP 3ch→1ch; switch to A2DP or dedicated mic to avoid).',
          key: `snd:${ep.id}`,
          cmd: 'openSoundSettings',
          payload: { uri: 'ms-settings:sound' }
        };
      }
    }

    return null;
  }

  function inspectHealthReport() {
    if (!state.snapshot) return;
    inspector.classList.remove('collapsed');
    clearDirtyInspector();
    state.selectedInspect = { refType: 'HealthReport', refId: 'all', nodeId: null };
    const inspKey = 'HealthReport:all';
    const items = [];
    for (const n of state.snapshot.graph?.nodes || []) {
      for (const msg of (n.healthIssues || [])) {
        items.push({ kind: 'node', level: n.healthLevel || 'warn', title: n.title, sub: n.layerName, msg, nodeId: n.id });
      }
    }
    for (const e of state.snapshot.graph?.edges || []) {
      for (const msg of (e.healthIssues || [])) {
        items.push({ kind: 'edge', level: e.healthLevel || 'warn', title: e.label || e.kind, sub: `${e.flow} Link`, msg, edgeId: e.id, nodeId: e.fromId });
      }
    }
    items.sort((a, b) => (a.level === 'error' ? 0 : 1) - (b.level === 'error' ? 0 : 1));
    items.forEach(it => { it.fix = resolveIssueFix(it); });

    // Deduplicate fixes by key for the top "Fix All" button
    const uniqueFixes = [];
    const seenFixKeys = new Set();
    for (const it of items) {
      if (it.fix && !seenFixKeys.has(it.fix.key)) {
        seenFixKeys.add(it.fix.key);
        uniqueFixes.push(it.fix);
      }
    }

    const errCnt = items.filter(x => x.level === 'error').length;
    const warnCnt = items.length - errCnt;
    inspKicker.textContent = 'PATH HEALTH & MISMATCH DIAGNOSTICS';
    inspTitle.textContent = items.length ? `${items.length} Issue${items.length === 1 ? '' : 's'} (${errCnt} err, ${warnCnt} warn)` : 'All Paths Healthy';
    inspBody.innerHTML = items.length === 0
      ? `<div class="insp-note">No sample rate mismatches, muted active paths, driver problems, or active idle-sleep warnings detected.</div>`
      : `<div class="insp-action-bar" style="flex-wrap:wrap">
          ${uniqueFixes.length ? `<button type="button" class="ctrl-btn active" id="healthFixAllBtn" data-tip="Apply all ${uniqueFixes.length} safe, verified auto-fixes now. Hardware/unsupported issues are skipped.">Fix All Auto-Fixable (${uniqueFixes.length})</button>` : ''}
          <button type="button" class="ctrl-btn" id="healthBulkAlignBtn">Bulk Align</button>
          <button type="button" class="ctrl-btn" id="healthOsTuningBtn">OS Tuning</button>
        </div>
        <div class="insp-group">
          <div class="insp-group-title">Detected Path Issues (${items.length})</div>
          <div class="health-box">
            ${items.map((it, idx) => `<div class="health-item ${it.level === 'error' ? 'error' : 'warn'}">
              <div class="health-item-head">
                <span style="min-width:0">${it.level === 'error' ? '✖' : '⚠'} ${esc(it.title)} <span class="dim mono">· ${esc(it.sub)}</span></span>
                <div class="health-item-actions">
                  ${it.fix ? `<button type="button" class="mini-btn fix-btn" data-health-fix="${idx}" data-tip="${esc(it.fix.tip)}">${esc(it.fix.label)}</button>` : ''}
                  <button type="button" class="mini-btn" data-health-jump="${idx}">Locate</button>
                </div>
              </div>
              <div>${esc(it.msg)}</div>
              ${(() => { const h = getIssueHint(it.msg); return h ? `<div class="health-item-hint">${esc(h)}</div>` : ''; })()}
            </div>`).join('')}
          </div>
        </div>`;
    restoreInspectorScroll(inspKey);
    document.getElementById('healthFixAllBtn')?.addEventListener('click', async (ev) => {
      if (!uniqueFixes.length) return;
      const btn = ev.currentTarget;
      btn.disabled = true;
      btn.textContent = 'Fixing…';
      for (const fx of uniqueFixes) {
        postCmd(fx.cmd, fx.payload);
        await new Promise(r => setTimeout(r, 120));
      }
      showToast(`Applied ${uniqueFixes.length} auto-fix(es).`);
    });
    document.getElementById('healthBulkAlignBtn')?.addEventListener('click', () => {
      state.selectedMultiIds.clear();
      for (const ep of state.snapshot.endpoints) if (ep.state === 'Active') state.selectedMultiIds.add(`ep:${ep.id}`);
      updateMultiSelectBar();
      renderRoutingMap();
      inspectBulkConfig();
    });
    document.getElementById('healthOsTuningBtn')?.addEventListener('click', () => inspectOsTuning());
    inspBody.querySelectorAll('[data-health-fix]').forEach(btn => {
      btn.addEventListener('click', () => {
        const it = items[Number(btn.dataset.healthFix)];
        if (it?.fix) {
          btn.disabled = true;
          btn.textContent = '…';
          postCmd(it.fix.cmd, it.fix.payload);
        }
      });
    });
    inspBody.querySelectorAll('[data-health-jump]').forEach(btn => {
      btn.addEventListener('click', () => {
        const it = items[Number(btn.dataset.healthJump)];
        if (it?.nodeId) locateOnMap(it.nodeId);
      });
    });
  }

  function inspectPluginsPlayground(fromPoll = false) {
    if (!state.snapshot) return;
    const pl = state.snapshot.plugins || { enabled: false, searchPaths: [], discoveredPlugins: [], nodes: [] };
    const runCnt = pl.runningEngineCount || 0;
    const structSig = `${pl.enabled}|${(pl.searchPaths || []).join('|')}|${(pl.discoveredPlugins || []).map(v => v.path).join('|')}|${(pl.nodes || []).map(pn => {
      const rt = (pl.runtimeStates || {})[pn.id] || {};
      return `${pn.id}:${pn.name}:${pn.kind}:${rt.isRunning ? 1 : 0}:${rt.status || ''}:${rt.error || ''}`;
    }).join(',')}`;

    // NEVER wipe the Plugins panel DOM mid-poll when nothing structural changed or user is typing in an input/select!
    if (fromPoll && state.selectedInspect?.refType === 'PluginsPlayground') {
      const typing = ['INPUT', 'SELECT', 'TEXTAREA'].includes(document.activeElement?.tagName) && inspBody.contains(document.activeElement);
      if (typing || state._lastPluginsSig === structSig) {
        // Patch ONLY live CPU / SR / latency text in place without disturbing clicks, hover, or focus
        inspTitle.textContent = pl.enabled ? `Plugin Support: ON (${(pl.nodes || []).length} nodes${runCnt > 0 ? ` · ${runCnt} LIVE` : ''})` : 'Plugin Support: OFF';
        for (const pn of (pl.nodes || [])) {
          const rt = (pl.runtimeStates || {})[pn.id] || {};
          const subEl = inspBody.querySelector(`[data-pl-sub="${CSS.escape(pn.id)}"]`);
          if (subEl && rt.isRunning)
            subEl.textContent = `${(rt.sampleRate / 1000).toFixed(1)}kHz · ${rt.latencyMs}ms · ${rt.cpuPct}% CPU`;
        }
        return;
      }
    }
    state._lastPluginsSig = structSig;

    inspector.classList.remove('collapsed');
    clearDirtyInspector();
    state.selectedInspect = { refType: 'PluginsPlayground', refId: 'all', nodeId: null };
    const inspKey = 'PluginsPlayground:all';
    const presets = [
      ['Gain', 'Gain / Trim'],
      ['EQ', '3-Band EQ'],
      ['Compressor', 'Compressor'],
      ['Limiter', 'Limiter'],
      ['Gate', 'Noise Gate'],
      ['StereoWidth', 'Stereo Width']
    ];

    inspKicker.textContent = 'NATIVE VST2 / VST3 & DSP AUDIO ENGINE';
    inspTitle.textContent = pl.enabled ? `Plugin Support: ON (${(pl.nodes || []).length} nodes${runCnt > 0 ? ` · ${runCnt} LIVE` : ''})` : 'Plugin Support: OFF';

    inspBody.innerHTML = `
      <div class="insp-group">
        <div class="insp-group-title">Master Plugin Support Toggle</div>
        <div class="ctrl-block">
          <div class="ctrl-row">
            <label data-tip="When OFF, all live plugin engines stop, zero VST folders are scanned, and zero plugin nodes are added (zero CPU/RAM overhead).">Enable Plugin &amp; VST Playground</label>
            <button type="button" class="ctrl-btn ${pl.enabled ? 'active' : ''}" id="plMasterToggleBtn">${pl.enabled ? 'ON — Disable' : 'OFF — Enable'}</button>
          </div>
          <div class="insp-note">All plugin nodes, VST2 state chunks, folders, and wiring save permanently to <code>Documents\\AudioRouteMap\\settings.json</code>.</div>
        </div>
      </div>

      ${!pl.enabled ? `<div class="insp-note">Plugin support is currently <strong>disabled</strong> for maximum performance and zero background scanning. Click <strong>OFF — Enable</strong> above to unlock real-time VST2 (.dll), VST3 (.vst3) &amp; Built-In DSP hosting.</div>` : `
      <div class="insp-group">
        <div class="insp-group-title">Add Live Built-In DSP Node</div>
        <div class="ctrl-block">
          <div class="ctrl-btn-row">
            ${presets.map(([t, l]) => `<button type="button" class="ctrl-btn" data-add-builtin="${t}" data-add-label="${l}">+ ${esc(l)}</button>`).join('')}
          </div>
        </div>
      </div>

      <div class="insp-group">
        <div class="insp-group-title">Plugin Nodes on Map (${(pl.nodes || []).length}) ${runCnt > 0 ? `<span class="plugin-live-dot">● ${runCnt} LIVE</span>` : ''}</div>
        <div class="ctrl-block">
          ${(pl.nodes || []).length > 0 ? `<div class="ctrl-btn-row" style="margin-bottom:4px">
            <button type="button" class="ctrl-btn active" id="plStartAllBtn">▶ Start All</button>
            <button type="button" class="ctrl-btn danger" id="plStopAllBtn">■ Stop All</button>
          </div>` : ''}
          ${(pl.nodes || []).length === 0
            ? `<div class="insp-note">No plugin nodes added yet. Add a Built-In DSP node above or any scanned <strong>VST2 (.dll)</strong> below, wire Input → Output Render endpoints, then press <strong>▶ Start</strong>!</div>`
            : `<div class="plugin-list">${pl.nodes.map(pn => {
              const rt = (pl.runtimeStates || {})[pn.id] || {};
              const isRun = !!rt.isRunning;
              const isVst2 = (pn.kind || '').toUpperCase() === 'VST2';
              const isVst3 = (pn.kind || '').toUpperCase() === 'VST3';
              return `
              <div class="plugin-row">
                <span class="plugin-fmt-pill ${isRun ? 'live' : (rt.status === 'ERROR' ? 'err' : '')}">${esc(isRun ? 'LIVE' : (pn.kind === 'Builtin' ? 'DSP' : pn.kind))}</span>
                <div class="plugin-row-meta">
                  <div class="plugin-row-name">${esc(pn.name)}</div>
                  <div class="plugin-row-sub" data-pl-sub="${esc(pn.id)}">${isRun ? `${(rt.sampleRate / 1000).toFixed(1)}kHz · ${rt.latencyMs}ms · ${rt.cpuPct}% CPU` : (rt.status === 'ERROR' ? esc(rt.error || 'Error') : `${pn.gainDb} dB · Stopped`)}</div>
                </div>
                <button type="button" class="mini-btn ${isRun ? 'danger active' : 'fix-btn'}" data-pl-run="${esc(pn.id)}" data-isrun="${isRun ? 1 : 0}">${isRun ? '■' : '▶'}</button>
                ${(isVst2 || isVst3) ? `<button type="button" class="mini-btn active" data-pl-gui="${esc(pn.id)}" title="Open native ${esc(pn.kind)} GUI">GUI</button>` : ''}
                <button type="button" class="mini-btn" data-pl-edit="${esc(pn.id)}">Wire</button>
                <button type="button" class="mini-btn danger" data-pl-del="${esc(pn.id)}">×</button>
              </div>`;
            }).join('')}</div>`}
        </div>
      </div>

      <div class="insp-group">
        <div class="insp-group-title">VST2 / VST3 Folders &amp; Scanner (${(pl.discoveredPlugins || []).length} found)</div>
        <div class="ctrl-block">
          <div class="ctrl-row">
            <input type="text" class="ctrl-input" id="plFolderInput" placeholder="C:\\Program Files\\Steinberg\\VSTPlugins" />
            <button type="button" class="ctrl-btn" id="plBrowseFolderBtn" data-tip="Open Windows folder browser dialog to pick a VST folder.">Browse…</button>
            <button type="button" class="ctrl-btn" id="plAddFolderBtn">Add</button>
            <button type="button" class="ctrl-btn active" id="plScanBtn">Scan</button>
          </div>
          <div style="display:flex;flex-direction:column;gap:3px">
            ${(pl.searchPaths || []).map(fp => `
              <div class="bulk-ep-chip">
                <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap" title="${esc(fp)}">${esc(fp)}</span>
                <button type="button" class="mini-btn danger" data-pl-rm-dir="${esc(fp)}" style="margin:0;padding:1px 5px">×</button>
              </div>`).join('')}
          </div>
          ${(pl.discoveredPlugins || []).length === 0
            ? `<div class="insp-note">No .vst3 or .dll VST plugins found in the configured folders above. You can add any custom VST folder or use the Built-In DSP nodes.</div>`
            : `<div class="plugin-list">${pl.discoveredPlugins.map((v, i) => {
              return `
              <div class="plugin-row">
                <span class="plugin-fmt-pill live">${esc(v.format + ' LIVE')}</span>
                <div class="plugin-row-meta">
                  <div class="plugin-row-name">${esc(v.name)}</div>
                  <div class="plugin-row-sub">${esc(v.vendor || v.category)}${v.version ? ` · v${esc(v.version)}` : ''} · ${v.sizeKb} KB</div>
                </div>
                <button type="button" class="mini-btn fix-btn" data-pl-add-vst="${i}" title="Add live x64 ${esc(v.format)} node to Routing Map">+ Map</button>
              </div>`;
            }).join('')}</div>`}
          <div class="insp-note"><strong>VST2 (.dll, x64)</strong>, <strong>VST3 (.vst3, x64)</strong>, &amp; <strong>Built-In DSP</strong> nodes ALL run natively inside AudioRouteMap's real-time WASAPI audio engine with native plugin GUI windows and smooth clock-drift resampling!</div>
        </div>
      </div>`}`;
    restoreInspectorScroll(inspKey);

    document.getElementById('plMasterToggleBtn')?.addEventListener('click', () => {
      postCmd('setPluginSupport', { enabled: !pl.enabled });
    });
    document.getElementById('plStartAllBtn')?.addEventListener('click', () => postCmd('startAllPluginEngines'));
    document.getElementById('plStopAllBtn')?.addEventListener('click', () => postCmd('stopAllPluginEngines'));
    document.getElementById('plScanBtn')?.addEventListener('click', () => postCmd('scanVstPlugins'));
    document.getElementById('plBrowseFolderBtn')?.addEventListener('click', () => postCmd('browseVstFolder'));
    document.getElementById('plAddFolderBtn')?.addEventListener('click', () => {
      const val = document.getElementById('plFolderInput').value.trim();
      if (val) postCmd('addVstSearchPath', { path: val });
    });
    inspBody.querySelectorAll('[data-pl-rm-dir]').forEach(b => b.addEventListener('click', () => {
      postCmd('removeVstSearchPath', { path: b.dataset.plRmDir });
    }));
    inspBody.querySelectorAll('[data-add-builtin]').forEach(b => b.addEventListener('click', () => {
      postCmd('addPluginNode', { kind: 'Builtin', name: b.dataset.addLabel, processorType: b.dataset.addBuiltin });
    }));
    inspBody.querySelectorAll('[data-pl-add-vst]').forEach(b => b.addEventListener('click', () => {
      const v = pl.discoveredPlugins?.[Number(b.dataset.plAddVst)];
      if (v) postCmd('addPluginNode', { kind: v.format, name: v.name, pluginPath: v.path, processorType: v.category });
    }));
    inspBody.querySelectorAll('[data-pl-run]').forEach(b => b.addEventListener('click', () => {
      postCmd(b.dataset.isrun === '1' ? 'stopPluginEngine' : 'startPluginEngine', { id: b.dataset.plRun });
    }));
    inspBody.querySelectorAll('[data-pl-gui]').forEach(b => b.addEventListener('click', () => {
      postCmd('openPluginEditor', { id: b.dataset.plGui });
    }));
    inspBody.querySelectorAll('[data-pl-edit]').forEach(b => b.addEventListener('click', () => {
      const id = b.dataset.plEdit;
      state.selectedNodeId = `plugin:${id}`;
      locateOnMap(`plugin:${id}`);
    }));
    inspBody.querySelectorAll('[data-pl-del]').forEach(b => b.addEventListener('click', () => {
      postCmd('removePluginNode', { id: b.dataset.plDel });
    }));
  }

  function inspectSettings() {
    state.selectedInspect = { refType: 'Settings', refId: 'settings' };
    inspector.classList.remove('collapsed');
    clearDirtyInspector();
    inspKicker.textContent = 'PREFERENCES';
    inspTitle.textContent = 'Settings';

    const curTheme = (state.theme || 'dark').toLowerCase();
    const rowSwitch = (id, title, desc, checked) => `
      <div class="settings-row">
        <div class="settings-row-info">
          <div class="settings-row-title">${title}</div>
          <div class="settings-row-desc">${desc}</div>
        </div>
        <input type="checkbox" class="settings-switch" id="${id}" ${checked ? 'checked' : ''} />
      </div>`;

    inspBody.innerHTML = `
      <div class="insp-group">
        <div class="insp-group-title">Appearance</div>
        <div class="settings-row">
          <div class="settings-row-info">
            <div class="settings-row-title">Theme</div>
            <div class="settings-row-desc">Applies instantly to the Map, Inspector, Titlebar, and Tray Quick Mixer.</div>
          </div>
          <div class="settings-seg" id="setThemeSeg">
            <button type="button" data-theme-val="dark" class="${curTheme === 'dark' ? 'active' : ''}">Dark</button>
            <button type="button" data-theme-val="light" class="${curTheme === 'light' ? 'active' : ''}">Light</button>
            <button type="button" data-theme-val="system" class="${curTheme === 'system' ? 'active' : ''}">System</button>
          </div>
        </div>
        ${rowSwitch('setCompactCards', 'Compact Node Cards', 'Tighter padding and labels to fit more audio nodes on screen.', !!state.compactNodeCards)}
        ${rowSwitch('setEdgeAnim', 'Signal Wire Animations', 'Animate active audio flow along connecting wires.', state.showEdgeAnimations !== false)}
        ${rowSwitch('setSmoothZoom', 'Smooth Camera Zoom', 'Animate pan &amp; zoom transitions when focusing nodes.', state.smoothZoom !== false)}
        ${rowSwitch('setTooltips', 'Hover Tooltips', 'Show explanatory tooltips when hovering controls.', state.showTooltips !== false)}
      </div>

      <div class="insp-group">
        <div class="insp-group-title">Startup &amp; System Tray</div>
        ${rowSwitch('setStartupEnabled', 'Run at Windows Startup', 'Adds AudioRouteMap to HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run.', !!state.startupEnabled)}
        ${rowSwitch('setStartupTrayOnly', 'Start Only in System Tray', 'Launches silently in the tray (--tray) without opening the main window on sign-in.', !!state.startupTrayOnly)}
        ${rowSwitch('setCloseToTray', 'Close Window to System Tray', 'Closing the main window frees WebView2 RAM (~40–60 MB) and keeps the tray mixer active. Disable to exit completely.', state.closeToTray !== false)}
        ${rowSwitch('setAutoCheckUpdates', 'Auto-Check GitHub Updates', 'Quietly check for newer releases shortly after launch.', state.autoCheckUpdates !== false)}
      </div>

      <div class="insp-group">
        <div class="insp-group-title">Map &amp; Safety</div>
        <div class="settings-row">
          <div class="settings-row-info">
            <div class="settings-row-title">Default Polling Interval</div>
            <div class="settings-row-desc">How often meters, sessions, and volumes refresh live.</div>
          </div>
          <select id="setPollSel">
            <option value="750" ${Number(intervalSelect?.value) === 750 ? 'selected' : ''}>0.75s (Fast)</option>
            <option value="1500" ${Number(intervalSelect?.value) === 1500 || !intervalSelect?.value ? 'selected' : ''}>1.5s (Balanced)</option>
            <option value="3000" ${Number(intervalSelect?.value) === 3000 ? 'selected' : ''}>3s (Low CPU)</option>
            <option value="5000" ${Number(intervalSelect?.value) === 5000 ? 'selected' : ''}>5s (Minimal)</option>
          </select>
        </div>
        ${rowSwitch('setAutoFit', 'Auto-Fit Graph on Launch', 'Automatically frame the active audio routing map when opened.', state.autoFitOnFirstLoad !== false)}
        ${rowSwitch('setConfirmDelete', 'Confirm Before Delete', 'Show confirmation prompt before removing VST plugins or nodes.', state.confirmBeforeDelete !== false)}
        ${rowSwitch('setHideSelf', 'Hide AudioRouteMap (Self)', 'Hide this app’s own sessions from the routing map.', state.hideSelf !== false)}
        ${rowSwitch('setHideSys', 'Hide System Sounds (PID 0)', 'Declutter Windows system notification audio streams.', state.hideSystemSounds !== false)}
      </div>

      <div class="insp-group">
        <div class="insp-group-title">Diagnostics &amp; Data</div>
        ${rowSwitch('setDiagLog', 'Diagnostic Error Logging', 'Logs non-fatal internal errors to diag.log (0% overhead when OFF).', !!state.diagnosticLogging)}
        <div class="kv-row" style="margin-top:6px"><div class="kv-k">Settings File</div><div class="kv-v mono" style="font-size:10px;word-break:break-all">${esc(state.settingsPath || 'Documents\\AudioRouteMap\\settings.json')}</div></div>
        <div class="settings-actions">
          <button type="button" class="ctrl-btn" id="setExportBtn">Export Settings…</button>
          <button type="button" class="ctrl-btn" id="setImportBtn">Import Settings…</button>
          <button type="button" class="ctrl-btn" id="setOpenFolderBtn">Open Settings Folder</button>
          <button type="button" class="ctrl-btn" id="setOpenLogBtn">Open Diag Log</button>
          <button type="button" class="ctrl-btn" id="setResetUiBtn">Reset UI Defaults</button>
        </div>
      </div>
    `;

    document.getElementById('setThemeSeg')?.addEventListener('click', (e) => {
      const b = e.target.closest('[data-theme-val]');
      if (!b) return;
      applyThemeMode(b.dataset.themeVal);
      document.querySelectorAll('#setThemeSeg button').forEach(x => x.classList.toggle('active', x === b));
      persistSettings();
      showToast(`Theme set to ${b.dataset.themeVal.toUpperCase()}.`);
    });

    const bindSw = (id, fn) => document.getElementById(id)?.addEventListener('change', (e) => { fn(e.target.checked); persistSettings(); });
    bindSw('setCompactCards', v => { state.compactNodeCards = v; applyBehaviorClasses(); renderRoutingMap(); });
    bindSw('setEdgeAnim', v => { state.showEdgeAnimations = v; applyBehaviorClasses(); });
    bindSw('setSmoothZoom', v => { state.smoothZoom = v; });
    bindSw('setTooltips', v => { state.showTooltips = v; applyBehaviorClasses(); });
    bindSw('setCloseToTray', v => { state.closeToTray = v; });
    bindSw('setAutoCheckUpdates', v => { state.autoCheckUpdates = v; });
    bindSw('setAutoFit', v => { state.autoFitOnFirstLoad = v; });
    bindSw('setConfirmDelete', v => { state.confirmBeforeDelete = v; });
    bindSw('setHideSelf', v => { state.hideSelf = v; if (hideSelfToggle) hideSelfToggle.checked = v; renderActiveView(); });
    bindSw('setHideSys', v => { state.hideSystemSounds = v; if (hideSysSoundsToggle) hideSysSoundsToggle.checked = v; renderActiveView(); });
    bindSw('setDiagLog', v => { state.diagnosticLogging = v; showToast(v ? 'Diagnostic logging enabled.' : 'Diagnostic logging disabled (0 overhead).'); });

    document.getElementById('setStartupEnabled')?.addEventListener('change', (e) => {
      state.startupEnabled = e.target.checked;
      postCmd('setStartupEnabled', { enabled: e.target.checked, trayOnly: !!document.getElementById('setStartupTrayOnly')?.checked });
    });
    document.getElementById('setStartupTrayOnly')?.addEventListener('change', (e) => {
      state.autoStartTrayOnly = e.target.checked;
      state.startupTrayOnly = e.target.checked;
      persistSettings();
      if (state.startupEnabled) {
        postCmd('setStartupEnabled', { enabled: true, trayOnly: e.target.checked });
      }
    });
    document.getElementById('setPollSel')?.addEventListener('change', (e) => {
      const ms = Number(e.target.value);
      if (intervalSelect) intervalSelect.value = String(ms);
      postCmd('setAutoRefresh', { enabled: !state.paused, intervalMs: ms });
      persistSettings();
      showToast(`Polling interval set to ${ms / 1000}s.`);
    });
    document.getElementById('setExportBtn')?.addEventListener('click', () => { flushPersistSettings(); postCmd('exportSettings'); });
    document.getElementById('setImportBtn')?.addEventListener('click', () => postCmd('importSettings'));
    document.getElementById('setOpenFolderBtn')?.addEventListener('click', () => postCmd('openSettingsFolder'));
    document.getElementById('setOpenLogBtn')?.addEventListener('click', () => postCmd('openDiagLog'));
    document.getElementById('setResetUiBtn')?.addEventListener('click', () => {
      postCmd('resetSettings', { keepPlugins: true });
    });
  }

  function inspectAbout() {
    inspector.classList.remove('collapsed');
    state.selectedInspect = { refType: 'About', refId: 'about', nodeId: null };
    const ver = state.appVersion || '3.4.0';
    const flavor = state.appFlavor || 'Framework-Dependent';
    const u = state.lastUpdateInfo;
    const isChecking = !!state.checkingUpdate;

    let updateStatusHtml = `<div class="insp-note">Click <strong>Check for Updates</strong> to check GitHub Releases for a newer version.</div>`;
    if (isChecking) {
      updateStatusHtml = `<div class="insp-note">Checking <code>api.github.com/repos/vishalhoc/AudioRouteMap/releases/latest</code>...</div>`;
    } else if (u && !u.ok) {
      updateStatusHtml = `<div class="insp-note warn">Update check failed: ${esc(u.error || 'Network error')}</div>`;
    } else if (u && u.ok && u.updateAvailable) {
      const mb = u.assetSizeBytes ? ` (${(u.assetSizeBytes / (1024 * 1024)).toFixed(1)} MB)` : '';
      updateStatusHtml = `<div class="insp-note" style="border-color:rgba(52,211,153,0.5);background:rgba(16,185,129,0.1);color:#a7f3d0">
        <strong>Update Available: v${esc(u.latestVersion)}</strong> — ${esc(u.releaseName)}
      </div>
      ${u.releaseNotes ? `<div class="update-notes">${esc(u.releaseNotes)}</div>` : ''}
      ${u.assetUrl ? `<button type="button" class="ctrl-btn active" id="abInstallBtn">⬇ Download &amp; Install v${esc(u.latestVersion)}${esc(mb)}</button>` : ''}
      <button type="button" class="ctrl-btn" id="abReleasePageBtn">Open Release Page on GitHub</button>`;
    } else if (u && u.ok && !u.updateAvailable) {
      updateStatusHtml = `<div class="insp-note" style="border-color:rgba(56,189,248,0.45);color:#bae6fd">
        ✓ You are running the latest version (<strong>v${esc(u.latestVersion || ver)}</strong>).
      </div>`;
    }

    inspKicker.textContent = 'ABOUT & UPDATES';
    inspTitle.textContent = 'Windows Audio Route Map';
    inspBody.innerHTML = `
      <div class="about-hero">
        <div class="about-logo">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M3 12h3l3-7 4 14 3-7h5"/></svg>
        </div>
        <div>
          <div class="about-title">Audio Route Map</div>
          <div class="about-ver-row">
            <span class="about-ver-pill">v${esc(ver)}</span>
            <span class="about-flavor-pill">${esc(flavor)} · x64</span>
          </div>
          <div style="font-size:10px;color:var(--text-muted);margin-top:3px">Real-time Windows Audio Stack, Native VST2/VST3 &amp; IASIO Host</div>
        </div>
      </div>

      <div class="insp-group">
        <div class="insp-group-title">GitHub Updates</div>
        <div class="update-box">
          <div style="display:flex;gap:6px">
            <button type="button" class="ctrl-btn active" id="abCheckBtn" style="flex:1" ${isChecking ? 'disabled' : ''}>${isChecking ? 'Checking...' : '↻ Check for Updates'}</button>
            <button type="button" class="ctrl-btn" id="abGithubBtn">GitHub ↗</button>
          </div>
          <label class="toggle-chip dd-toggle" style="margin-top:2px" data-tip="Quietly check GitHub Releases for a newer version 3.5s after launch.">
            <input type="checkbox" id="abAutoCheckToggle" ${state.autoCheckUpdates !== false ? 'checked' : ''} />
            <span>Auto-check for updates on startup</span>
          </label>
          ${updateStatusHtml}
        </div>
      </div>

      <div class="insp-group">
        <div class="insp-group-title">Thanks &amp; Open Acknowledgments</div>
        <div style="display:flex;flex-direction:column;gap:6px">
          <div class="credit-card">
            <div class="credit-name">VB-Audio Software — Voicemeeter Remote API</div>
            <div class="credit-role">Special thanks to Vincent Burel &amp; VB-Audio for <code>VoicemeeterRemote64.dll</code>, Virtual Audio Cable, and the Voicemeeter Virtual / Insert ASIO drivers that make live DSP bus control and Insert routing possible.</div>
          </div>
          <div class="credit-card">
            <div class="credit-name">Steinberg Media Technologies — VST2 / VST3 &amp; ASIO</div>
            <div class="credit-role">Thanks for the open plugin and low-latency audio driver specifications powering native x64 VST2/VST3 hosting and <code>IASIO</code> streaming directly inside AudioRouteMap.</div>
          </div>
          <div class="credit-card">
            <div class="credit-name">Microsoft — CoreAudio, WASAPI &amp; WebView2</div>
            <div class="credit-role">Windows CoreAudio / <code>IAudioClient3</code> / Kernel Streaming APIs, .NET 8 WPF/WinForms, and Chromium WebView2 GPU-accelerated graph rendering.</div>
          </div>
        </div>
      </div>

      <div class="insp-group">
        <div class="insp-group-title">Author &amp; Links</div>
        <div class="kv-grid">
          <div class="kv-row"><div class="kv-k">Developer</div><div class="kv-v">vishalhoc</div></div>
          <div class="kv-row"><div class="kv-k">Repository</div><div class="kv-v"><a href="#" id="abRepoLink" style="color:#7dd3fc">github.com/vishalhoc/AudioRouteMap</a></div></div>
          <div class="kv-row"><div class="kv-k">Settings File</div><div class="kv-v mono" style="font-size:10px">OneDrive\\Documents\\AudioRouteMap\\settings.json</div></div>
        </div>
      </div>`;

    document.getElementById('abCheckBtn')?.addEventListener('click', () => {
      state.checkingUpdate = true;
      inspectAbout();
      postCmd('checkForUpdate');
    });
    document.getElementById('abAutoCheckToggle')?.addEventListener('change', (ev) => {
      state.autoCheckUpdates = !!ev.target.checked;
      persistSettings();
    });
    document.getElementById('abGithubBtn')?.addEventListener('click', () => postCmd('openUrl', { url: 'https://github.com/vishalhoc/AudioRouteMap' }));
    document.getElementById('abRepoLink')?.addEventListener('click', (e) => {
      e.preventDefault();
      postCmd('openUrl', { url: 'https://github.com/vishalhoc/AudioRouteMap' });
    });
    document.getElementById('abReleasePageBtn')?.addEventListener('click', () => {
      postCmd('openUrl', { url: u?.htmlUrl || 'https://github.com/vishalhoc/AudioRouteMap/releases' });
    });
    document.getElementById('abInstallBtn')?.addEventListener('click', () => {
      if (!u?.assetUrl) return;
      if (!confirm(`Download and install AudioRouteMap v${u.latestVersion}?\n\nThe app will restart automatically. Your settings in OneDrive\\Documents\\AudioRouteMap\\settings.json will be preserved.`)) return;
      postCmd('installUpdate', { assetUrl: u.assetUrl });
    });
  }

  function inspectOsTuning() {
    if (!state.snapshot) return;
    inspector.classList.remove('collapsed');
    state.selectedInspect = { refType: 'OsTuning', refId: 'system', nodeId: null };
    const inspKey = 'OsTuning:system';
    const sc = state.snapshot.systemConfig || {};
    const duckLabels = [
      [0, 'Mute all other sounds'],
      [1, 'Reduce volume by 80%'],
      [2, 'Reduce volume by 50%'],
      [3, 'Do nothing (recommended)']
    ];
    const renderMmcss = (task, keyPrefix) => {
      if (!task || !task.taskName) return '';
      return `<div class="insp-group">
        <div class="insp-group-title">MMCSS · Tasks\\${esc(task.taskName)}</div>
        <div class="ctrl-block">
          <div class="ctrl-row">
            <label>Priority (1–8)</label>
            <input type="number" min="1" max="8" class="ctrl-input" id="${keyPrefix}Prio" value="${task.priority || 6}" style="max-width:75px" />
            <button type="button" class="ctrl-btn" data-mmcss-save="${esc(task.taskName)}" data-mmcss-name="Priority" data-mmcss-src="${keyPrefix}Prio">Save</button>
          </div>
          <div class="ctrl-row">
            <label>Scheduling Category</label>
            <select class="ctrl-select" id="${keyPrefix}Sched" style="max-width:110px">
              ${['High', 'Medium', 'Low'].map(v => `<option value="${v}" ${task.schedulingCategory === v ? 'selected' : ''}>${v}</option>`).join('')}
            </select>
            <button type="button" class="ctrl-btn" data-mmcss-save="${esc(task.taskName)}" data-mmcss-name="Scheduling Category" data-mmcss-src="${keyPrefix}Sched">Save</button>
          </div>
          <div class="ctrl-row">
            <label>SFIO Priority</label>
            <select class="ctrl-select" id="${keyPrefix}Sfio" style="max-width:110px">
              ${['High', 'Normal', 'Low'].map(v => `<option value="${v}" ${task.sfioPriority === v ? 'selected' : ''}>${v}</option>`).join('')}
            </select>
            <button type="button" class="ctrl-btn" data-mmcss-save="${esc(task.taskName)}" data-mmcss-name="SFIO Priority" data-mmcss-src="${keyPrefix}Sfio">Save</button>
          </div>
          <div class="ctrl-row">
            <label>Background Only</label>
            <button type="button" class="ctrl-btn ${task.backgroundOnly === 'False' ? 'active' : ''}" data-mmcss-btn="${esc(task.taskName)}" data-mmcss-name="Background Only" data-mmcss-val="${task.backgroundOnly === 'True' ? 'False' : 'True'}">${esc(task.backgroundOnly || 'Unknown')}</button>
          </div>
        </div>
      </div>`;
    };
    const powerDrivers = (state.snapshot.kernelDevices || []).filter(k => k.isPresent && k.driverClassSubKey && k.powerIdleConservationSec !== undefined && k.powerIdleConservationSec !== null);

    inspKicker.textContent = 'WINDOWS OS AUDIO & KERNEL TUNING';
    inspTitle.textContent = 'MMCSS, Ducking & Driver Sleep';
    inspBody.innerHTML =
      `<div class="insp-action-bar" style="flex-wrap:wrap">
        <button type="button" class="ctrl-btn raw-mic-btn" id="osRawMicAllBtn" data-tip="Apply Raw Mic Mode to ALL active microphones: Disable SysFx &amp; Voice Clarity, disable Ducking, enable Exclusive Bypass (Ex.A + Priority), and disable HW AGC/Loudness if exposed.">Bypass All Active Mics (Raw Mic Mode)</button>
        <button type="button" class="ctrl-btn ${sc.startupEnabled ? 'active' : ''}" id="osStartupBtn" data-tip="Automatically launch AudioRouteMap quietly in the System Tray (~4.5 MB RAM) when Windows starts.">${sc.startupEnabled ? 'Startup: ON (Tray)' : 'Startup: OFF'}</button>
        <button type="button" class="ctrl-btn" id="osRestartAudiosrvBtn" data-tip="Restart Windows Audio service (Audiosrv) — Admin required.">Restart Audiosrv</button>
        <button type="button" class="ctrl-btn" id="osRestartBuilderBtn" data-tip="Restart Windows Audio Endpoint Builder service (Admin required).">Restart EndpointBuilder</button>
      </div>
      <div class="insp-group">
        <div class="insp-group-title">User Audio Policy (HKCU · No Admin Needed)</div>
        <div class="ctrl-block">
          <div class="ctrl-row">
            <label data-tip="Windows Communications tab: automatically lower or mute playback when a voice call is detected.">Communications Ducking</label>
          </div>
          <div class="ctrl-row">
            <select class="ctrl-select" id="sysDuckSelect">
              ${duckLabels.map(([v, l]) => `<option value="${v}" ${sc.duckingPreference === v ? 'selected' : ''}>${v}: ${esc(l)}</option>`).join('')}
            </select>
            <button type="button" class="ctrl-btn" id="sysDuckSaveBtn">Save</button>
          </div>
          <div class="ctrl-row">
            <label data-tip="Combine Left & Right channels into Mono (HKCU AccessibilityMonoMixState).">Accessibility Mono Mix</label>
            <button type="button" class="ctrl-btn ${sc.monoMixEnabled ? 'active' : ''}" id="sysMonoBtn">${sc.monoMixEnabled ? 'ON (Mono)' : 'OFF (Stereo)'}</button>
          </div>
        </div>
      </div>
      <div class="insp-group">
        <div class="insp-group-title">MMCSS SystemProfile (HKLM · Admin Required)</div>
        <div class="ctrl-block">
          <div class="ctrl-row">
            <label data-tip="Percent of CPU reserved for low-priority background tasks (0–100%). Lower (e.g. 10% or 0%) favors real-time audio.">SystemResponsiveness (%)</label>
            <input type="number" min="0" max="100" class="ctrl-input" id="sysRespInput" value="${sc.systemResponsiveness ?? 20}" style="max-width:75px" />
            <button type="button" class="ctrl-btn" id="sysRespSaveBtn">Save</button>
          </div>
          <div class="insp-note">Changes to HKLM MMCSS require Administrator rights and restart/reboot to take full effect.</div>
        </div>
      </div>
      ${renderMmcss(sc.audioTask, 'mmA')}
      ${renderMmcss(sc.proAudioTask, 'mmP')}
      <div class="insp-group">
        <div class="insp-group-title">Hardware Driver Idle Sleep (PowerSettings · ${powerDrivers.length})</div>
        <div class="ctrl-block">
          ${powerDrivers.length === 0
            ? `<div class="insp-note">No audio drivers expose PowerSettings idle timers in Registry.</div>`
            : powerDrivers.map(kd => `<div class="ctrl-row" style="border-top:1px solid rgba(35,48,70,0.45);padding-top:6px">
                <div style="min-width:0;flex:1">
                  <div style="font-size:11px;font-weight:600;color:#fff;white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${esc(kd.friendlyName || kd.serviceName)}</div>
                  <div class="mono dim" style="font-size:10px">${esc(kd.driverClassSubKey.split('\\').pop())} · ${kd.powerIdleConservationSec === 0 ? 'Always Awake' : `${kd.powerIdleConservationSec}s sleep`}</div>
                </div>
                <input type="number" min="0" max="300" class="ctrl-input" data-pwr-input="${esc(kd.driverClassSubKey)}" value="${kd.powerIdleConservationSec}" style="max-width:58px" />
                <button type="button" class="mini-btn ${kd.powerIdleConservationSec === 0 ? 'active' : ''}" data-pwr-set="${esc(kd.driverClassSubKey)}" data-pwr-val="0">0s</button>
                <button type="button" class="mini-btn" data-pwr-apply="${esc(kd.driverClassSubKey)}">Save</button>
              </div>`).join('')}
        </div>
      </div>`;
    restoreInspectorScroll(inspKey);
    document.getElementById('osRawMicAllBtn')?.addEventListener('click', () => postCmd('bypassAllActiveMics'));
    document.getElementById('osStartupBtn')?.addEventListener('click', () => postCmd('setStartupEnabled', { enabled: !sc.startupEnabled }));
    document.getElementById('osRestartAudiosrvBtn')?.addEventListener('click', () => {
      if (confirm('Restart Windows Audio Service (Audiosrv)? Audio will briefly cut out for 1–2 seconds.'))
        postCmd('restartAudioService', { serviceName: 'Audiosrv' });
    });
    document.getElementById('osRestartBuilderBtn')?.addEventListener('click', () => {
      if (confirm('Restart AudioEndpointBuilder? Windows will re-enumerate all audio devices.'))
        postCmd('restartAudioService', { serviceName: 'AudioEndpointBuilder' });
    });
    document.getElementById('sysDuckSaveBtn')?.addEventListener('click', () => {
      postCmd('setSystemAudio', { setting: 'ducking', value: String(document.getElementById('sysDuckSelect').value) });
    });
    document.getElementById('sysMonoBtn')?.addEventListener('click', () => {
      postCmd('setSystemAudio', { setting: 'monomix', value: sc.monoMixEnabled ? 'false' : 'true' });
    });
    document.getElementById('sysRespSaveBtn')?.addEventListener('click', () => {
      postCmd('setSystemAudio', { setting: 'responsiveness', value: String(document.getElementById('sysRespInput').value) });
    });
    inspBody.querySelectorAll('[data-mmcss-save]').forEach(btn => {
      btn.addEventListener('click', () => {
        const src = document.getElementById(btn.dataset.mmcssSrc);
        if (src) postCmd('setSystemAudio', { setting: 'mmcssTask', taskName: btn.dataset.mmcssSave, valueName: btn.dataset.mmcssName, value: String(src.value) });
      });
    });
    inspBody.querySelectorAll('[data-mmcss-btn]').forEach(btn => {
      btn.addEventListener('click', () => {
        postCmd('setSystemAudio', { setting: 'mmcssTask', taskName: btn.dataset.mmcssBtn, valueName: btn.dataset.mmcssName, value: btn.dataset.mmcssVal });
      });
    });
    bindDriverPowerControls(inspBody);
  }

  function inspectBulkConfig() {
    if (!state.snapshot) return;
    inspector.classList.remove('collapsed');
    state.selectedInspect = { refType: 'BulkConfig', refId: 'multi', nodeId: null };
    const inspKey = 'BulkConfig:multi';

    const epMap = new Map();
    const sessMap = new Map();
    const vbConfigs = new Map();
    const expandedIds = [];
    for (const nid of state.selectedMultiIds) {
      const mapCard = state._mapNodesById?.get(nid);
      if (mapCard?._groupedItems?.length) {
        for (const it of mapCard._groupedItems) expandedIds.push(it.id);
      } else if (mapCard?._groupedApps?.length) {
        for (const { node: an } of mapCard._groupedApps) expandedIds.push(an.id);
      } else if (mapCard?._memberIds?.length) {
        for (const mid of mapCard._memberIds) expandedIds.push(mid);
      } else {
        expandedIds.push(nid);
      }
    }
    for (const nid of expandedIds) {
      const gn = state.snapshot.graph.nodes.find(x => x.id === nid);
      if (!gn) continue;
      if (gn.refType === 'Session') {
        const ss = state.snapshot.sessions.find(x => x.key === gn.refId);
        if (ss) sessMap.set(ss.key, ss);
      } else if (gn.refType === 'Endpoint') {
        const ep = state.snapshot.endpoints.find(e => e.id === gn.refId);
        if (ep) epMap.set(ep.id, ep);
      } else if (gn.refType === 'KernelDevice') {
        const kd = state.snapshot.kernelDevices.find(k => k.instanceId === gn.refId);
        if (kd) {
          for (const eid of (kd.connectedEndpointIds || [])) {
            const ep = state.snapshot.endpoints.find(e => e.id === eid);
            if (ep) epMap.set(ep.id, ep);
          }
          if (kd.driverConfig?.supportsEdit) vbConfigs.set(`${kd.driverConfig.registrySubKey}|${kd.driverConfig.valuePrefix}_SR`, kd.driverConfig);
        }
      } else if (gn.refType === 'RouterBus') {
        const [pidStr, busId] = (gn.refId || '').split('|');
        const r = (state.snapshot.virtualRouters || []).find(x => String(x.processId) === pidStr);
        const bus = r?.buses?.find(b => b.busId === busId);
        if (bus?.targetEndpointId) {
          const ep = state.snapshot.endpoints.find(e => e.id === bus.targetEndpointId);
          if (ep) epMap.set(ep.id, ep);
        }
      }
    }
    const eps = [...epMap.values()];
    const selApps = [...sessMap.values()];
    for (const ep of eps) {
      if (ep.driverConfig?.supportsEdit) vbConfigs.set(`${ep.driverConfig.registrySubKey}|${ep.driverConfig.valuePrefix}_SR`, ep.driverConfig);
    }
    const bulkAppsHtml = selApps.length > 0 ? `<div class="insp-group">
      <div class="insp-group-title">Bulk App Session Actions (${selApps.length} selected)</div>
      <div class="ctrl-block">
        <div class="bulk-ep-list">
          ${selApps.map(ss => `<div class="bulk-ep-chip">
            <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap">${esc(ss.friendlyAppName || ss.processName)}</span>
            <span class="dim">${ss.isMuted ? 'MUTED' : `${Math.round(ss.volumeScalar * 100)}%`} · ${ss.dataFlow === 'Capture' ? 'IN' : 'OUT'}</span>
          </div>`).join('')}
        </div>
        <div class="ctrl-btn-row" style="margin-top:6px;flex-wrap:wrap;gap:4px">
          <button type="button" class="ctrl-btn danger" id="bulkAppsMuteBtn">Mute All</button>
          <button type="button" class="ctrl-btn" id="bulkAppsUnmuteBtn">Unmute All</button>
          <button type="button" class="ctrl-btn" id="bulkAppsResetRouteBtn">Reset Routes</button>
        </div>
      </div>
    </div>` : '';

    // Compute intersection of sampleRate + bitsPerSample + isFloat across selected endpoints
    let commonPairs = [];
    if (eps.length > 0) {
      const fmtKey = (f) => `${f.sampleRate}|${f.bitsPerSample}|${f.isFloat ? 1 : 0}`;
      const sets = eps.filter(e => (e.supportedFormats || []).length > 0).map(e => new Set(e.supportedFormats.map(fmtKey)));
      if (sets.length > 0) {
        const first = sets[0];
        commonPairs = [...first].filter(k => sets.every(st => st.has(k))).map(k => {
          const [sr, b, fl] = k.split('|');
          return { sampleRate: Number(sr), bitsPerSample: Number(b), isFloat: fl === '1' };
        }).sort((a, b) => a.sampleRate - b.sampleRate || a.bitsPerSample - b.bitsPerSample);
      }
    }

    inspKicker.textContent = `BULK CONFIGURATOR · ${eps.length} EP${selApps.length ? ` · ${selApps.length} APPS` : ''}`;
    inspTitle.textContent = (eps.length || selApps.length)
      ? `${eps.length ? `${eps.length} Endpoint${eps.length === 1 ? '' : 's'}` : ''}${eps.length && selApps.length ? ' + ' : ''}${selApps.length ? `${selApps.length} App${selApps.length === 1 ? '' : 's'}` : ''}`
      : 'Select Nodes to Align';
    inspBody.innerHTML = bulkAppsHtml + (eps.length === 0
      ? (selApps.length ? '' : `<div class="insp-note">Hold <strong>Ctrl</strong> and click any Apps, Endpoints, KS nodes, Drivers, or Voicemeeter Buses on the Routing Map — or click <strong>Select Active</strong> in the bottom bar to align every active device at once.</div>`)
      : `<div class="insp-group">
          <div class="insp-group-title">Selected Endpoints (${eps.length})</div>
          <div class="ctrl-block">
            <div class="bulk-ep-list">
              ${eps.map(e => `<div class="bulk-ep-chip">
                <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap">${esc(e.friendlyName)}</span>
                <span class="dim">${e.deviceFormat ? `${e.deviceFormat.sampleRate / 1000}k/${e.deviceFormat.bitsPerSample}b/${e.deviceFormat.channels}ch` : e.state}</span>
              </div>`).join('')}
            </div>
          </div>
        </div>
        <div class="insp-group">
          <div class="insp-group-title">Apply Matching Config to All Selected</div>
          <div class="ctrl-block">
            <div class="ctrl-row">
              <label>Sample Rate &amp; Bit Depth</label>
            </div>
            <div class="ctrl-row">
              <select class="ctrl-select" id="bulkFmtSelect">
                <option value="">— Keep current format —</option>
                ${commonPairs.length ? `<optgroup label="Supported by ALL selected (${commonPairs.length})">${commonPairs.map(p => `<option value="${p.sampleRate}|${p.bitsPerSample}|${p.isFloat ? 1 : 0}">${p.sampleRate} Hz · ${p.bitsPerSample}-bit ${p.isFloat ? 'Float' : 'PCM'} (keep ch)</option>`).join('')}</optgroup>` : ''}
                <optgroup label="Standard Align Presets (keep ch)">
                  <option value="48000|24|0">48000 Hz · 24-bit PCM</option>
                  <option value="48000|16|0">48000 Hz · 16-bit PCM</option>
                  <option value="44100|24|0">44100 Hz · 24-bit PCM</option>
                  <option value="44100|16|0">44100 Hz · 16-bit PCM</option>
                  <option value="96000|24|0">96000 Hz · 24-bit PCM</option>
                </optgroup>
              </select>
            </div>
            <div class="ctrl-row">
              <label>Engine Period (ms, optional)</label>
              <input type="number" step="0.5" min="1" max="50" class="ctrl-input" id="bulkPeriodInput" placeholder="Keep" style="max-width:95px" />
            </div>
            <div class="ctrl-row">
              <label>Exclusive Allowed (Ex.A)</label>
              <select class="ctrl-select" id="bulkExclAllow" style="max-width:120px">
                <option value="">Keep</option><option value="true">ON</option><option value="false">OFF</option>
              </select>
            </div>
            <div class="ctrl-row">
              <label>Exclusive Priority</label>
              <select class="ctrl-select" id="bulkExclPrio" style="max-width:120px">
                <option value="">Keep</option><option value="true">ON</option><option value="false">OFF</option>
              </select>
            </div>
            <div class="ctrl-row">
              <label>APOs / SysFx</label>
              <select class="ctrl-select" id="bulkSysFx" style="max-width:120px">
                <option value="">Keep</option><option value="true">Enable APOs</option><option value="false">Bypass (Raw)</option>
              </select>
            </div>
            <div class="ctrl-row">
              <label>Endpoint Mute</label>
              <select class="ctrl-select" id="bulkMute" style="max-width:120px">
                <option value="">Keep</option><option value="false">Unmute All</option><option value="true">Mute All</option>
              </select>
            </div>
            <label style="display:flex;align-items:center;gap:6px;font-size:11px;color:var(--text-dim);margin-top:2px">
              <input type="checkbox" id="bulkResetFmt" /> Reset all to OEM factory default format
            </label>
            <div class="ctrl-btn-row" style="margin-top:4px">
              <button type="button" class="ctrl-btn active" id="bulkApplyBtn" style="flex:1">Apply to All ${eps.length} Endpoints</button>
              <button type="button" class="ctrl-btn" id="bulkClearBtn">Clear</button>
            </div>
          </div>
        </div>
        ${vbConfigs.size > 0 ? `<div class="insp-group">
          <div class="insp-group-title">Sync VB-Audio Internal Driver SR</div>
          <div class="ctrl-block">
            ${[...vbConfigs.values()].map(cfg => {
              const srSt = (cfg.settings || []).find(s => s.name.endsWith('_SR'));
              if (!srSt) return '';
              return `<div class="ctrl-row">
                <label class="mono" style="font-size:10.5px">${esc(cfg.valuePrefix)}_SR (${srSt.value} Hz)</label>
                <div style="display:flex;gap:4px">
                  <button type="button" class="mini-btn" data-drv-name="${esc(srSt.name)}" data-drv-sub="${esc(cfg.registrySubKey)}" data-drv-val="44100">44.1k</button>
                  <button type="button" class="mini-btn" data-drv-name="${esc(srSt.name)}" data-drv-sub="${esc(cfg.registrySubKey)}" data-drv-val="48000">48k</button>
                </div>
              </div>`;
            }).join('')}
            <div class="insp-note">Aligns VB-Audio's internal ring-buffer clock with your endpoints to prevent drift/crackling (requires Admin + engine restart).</div>
          </div>
        </div>` : ''}`);
    restoreInspectorScroll(inspKey);
    bindDriverConfigControls();
    document.getElementById('bulkAppsMuteBtn')?.addEventListener('click', () => {
      for (const ss of selApps) {
        ss.isMuted = true;
        postCmd('setSessionAudio', { endpointId: ss.endpointId, pid: ss.processId, sessionInstanceId: ss.sessionInstanceIdentifier, mute: true });
      }
      renderRoutingMap();
      inspectBulkConfig();
    });
    document.getElementById('bulkAppsUnmuteBtn')?.addEventListener('click', () => {
      for (const ss of selApps) {
        ss.isMuted = false;
        postCmd('setSessionAudio', { endpointId: ss.endpointId, pid: ss.processId, sessionInstanceId: ss.sessionInstanceIdentifier, mute: false });
      }
      renderRoutingMap();
      inspectBulkConfig();
    });
    document.getElementById('bulkAppsResetRouteBtn')?.addEventListener('click', () => {
      const pids = new Set();
      for (const ss of selApps) {
        if (ss.processId > 0) pids.add(`${ss.processId}|${ss.dataFlow}`);
      }
      for (const pair of pids) {
        const [p, f] = pair.split('|');
        postCmd('setAppEndpoint', { pid: Number(p), flow: f, endpointId: '' });
      }
      showToast(`Reset routes to System Default for ${pids.size} app flow(s).`);
    });
    document.getElementById('bulkClearBtn')?.addEventListener('click', () => {
      state.selectedMultiIds.clear();
      updateMultiSelectBar();
      renderRoutingMap();
      inspectBulkConfig();
    });
    document.getElementById('bulkApplyBtn')?.addEventListener('click', () => {
      const fmtRaw = document.getElementById('bulkFmtSelect').value;
      const periodRaw = document.getElementById('bulkPeriodInput').value;
      const optBool = (id) => { const v = document.getElementById(id).value; return v === '' ? null : (v === 'true'); };
      const payload = {
        endpointIds: eps.map(e => e.id),
        periodMs: periodRaw ? Number(periodRaw) : null,
        allowExclusive: optBool('bulkExclAllow'),
        exclusivePriority: optBool('bulkExclPrio'),
        sysFxEnabled: optBool('bulkSysFx'),
        mute: optBool('bulkMute'),
        resetFormat: !!document.getElementById('bulkResetFmt').checked
      };
      if (fmtRaw) {
        const [sr, bits, fl] = fmtRaw.split('|');
        payload.sampleRate = Number(sr);
        payload.bitsPerSample = Number(bits);
        payload.isFloat = fl === '1';
      }
      postCmd('bulkConfigureEndpoints', payload);
    });
  }

  function restoreInspectorScroll(inspKey) {
    if (state.lastInspKey === inspKey) {
      inspBody.scrollTop = state.inspScrollTop;
    } else {
      clearDirtyInspector();
      state.lastInspKey = inspKey;
      state.inspScrollTop = 0;
      inspBody.scrollTop = 0;
    }
    if (inspFilterInput?.value) applyInspectorFilter();
  }

  // Floating Inspector: Back navigation stack, drag-to-resize, and live field filter
  const inspBackBtn = document.getElementById('inspBackBtn');
  const inspFilterInput = document.getElementById('inspFilterInput');
  const inspResizer = document.getElementById('inspResizer');
  state.inspHistory = [];
  const savedInspW = Number(localStorage.getItem('arm.inspWidth') || 410);
  if (savedInspW >= 320 && savedInspW <= 640) {
    inspector.style.width = `${savedInspW}px`;
    document.documentElement.style.setProperty('--insp-w', `${savedInspW}px`);
  }
  const applyInspectorFilter = () => {
    const q = (inspFilterInput?.value || '').trim().toLowerCase();
    inspBody.querySelectorAll('.insp-group').forEach(grp => {
      if (!q) {
        grp.style.display = '';
        grp.querySelectorAll('.kv-row').forEach(r => { r.style.display = ''; });
        return;
      }
      const titleHit = (grp.querySelector('.insp-group-title')?.textContent || '').toLowerCase().includes(q);
      const rows = grp.querySelectorAll('.kv-row');
      if (titleHit || rows.length === 0) {
        grp.style.display = titleHit ? '' : ((grp.textContent || '').toLowerCase().includes(q) ? '' : 'none');
        rows.forEach(r => { r.style.display = ''; });
      } else {
        let anyRow = false;
        rows.forEach(r => {
          const hit = (r.textContent || '').toLowerCase().includes(q);
          r.style.display = hit ? '' : 'none';
          if (hit) anyRow = true;
        });
        grp.style.display = anyRow ? '' : 'none';
      }
    });
  };
  inspFilterInput?.addEventListener('input', applyInspectorFilter);
  inspBackBtn?.addEventListener('click', () => {
    const prev = state.inspHistory.pop();
    inspBackBtn.style.display = state.inspHistory.length ? 'inline-flex' : 'none';
    if (prev) inspectReference(prev.refType, prev.refId, prev.graphNode, true);
  });
  inspResizer?.addEventListener('mousedown', (ev) => {
    ev.preventDefault();
    inspector.classList.add('resizing');
    const startX = ev.clientX;
    const startW = inspector.offsetWidth || 410;
    const onMove = (me) => {
      const nextW = Math.max(320, Math.min(Math.min(640, window.innerWidth - 36), startW + (startX - me.clientX)));
      inspector.style.width = `${nextW}px`;
      document.documentElement.style.setProperty('--insp-w', `${nextW}px`);
    };
    const onUp = () => {
      inspector.classList.remove('resizing');
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      const w = inspector.offsetWidth || 410;
      state.inspectorWidth = w;
      try { localStorage.setItem('arm.inspWidth', String(w)); } catch {}
      persistSettings();
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  });

  function inspectReference(refType, refId, graphNode, fromHistory = false) {
    if (!state.snapshot) return;
    if (!fromHistory && state.selectedInspect &&
        (state.selectedInspect.refType !== refType || state.selectedInspect.refId !== refId)) {
      state.inspHistory.push({ refType: state.selectedInspect.refType, refId: state.selectedInspect.refId });
      if (state.inspHistory.length > 16) state.inspHistory.shift();
      if (inspBackBtn) inspBackBtn.style.display = 'inline-flex';
    }
    inspector.classList.remove('collapsed');
    signalPathBar?.classList.add('insp-open');
    // Track the currently inspected object regardless of which tab opened it so live refreshes never revert to an old map node
    const keepSplitAsio = !graphNode && state.selectedNodeId && refType === 'Asio' &&
      (state.selectedNodeId === `asio:${refId}::IN` || state.selectedNodeId === `asio:${refId}::OUT`);
    state.selectedInspect = { refType, refId, nodeId: graphNode?.id || (keepSplitAsio ? state.selectedNodeId : null) };
    if (!graphNode && !keepSplitAsio) {
      state.selectedNodeId = null;
      state.selectedEdgeId = null;
    }
    const inspKey = `${refType}:${refId}`;

    if (refType === 'Endpoint') {
      const ep = state.snapshot.endpoints.find(e => e.id === refId);
      if (!ep) return;
      inspKicker.textContent = `${ep.dataFlow.toUpperCase()} ENDPOINT · ${ep.state.toUpperCase()}`;
      inspTitle.textContent = ep.friendlyName;

      let html = '';
      const epGraphNode = state.snapshot.graph?.nodes?.find(x => x.id === `ep:${ep.id}`);
      html += renderHealthSection(epGraphNode?.healthIssues, epGraphNode?.healthLevel);

      const volPct = ep.volume ? Math.round(ep.volume.masterScalar * 100) : 100;
      const supportedFmts = ep.supportedFormats || [];
      let fmtMatched = false;
      const fmtOptionsList = supportedFmts.map((f, idx) => {
        const curMatch = ep.deviceFormat &&
          f.sampleRate === ep.deviceFormat.sampleRate &&
          f.bitsPerSample === ep.deviceFormat.bitsPerSample &&
          f.isFloat === (ep.deviceFormat.subFormatName === 'IEEE_FLOAT');
        if (curMatch) fmtMatched = true;
        return `<option value="${idx}" ${curMatch ? 'selected' : ''}>${esc(f.label)}</option>`;
      });
      if (!fmtMatched && ep.deviceFormat && supportedFmts.length > 0) {
        const df = ep.deviceFormat;
        const lbl = `${df.sampleRate} Hz · ${df.bitsPerSample}-bit ${df.subFormatName === 'IEEE_FLOAT' ? 'Float' : 'PCM'} · ${df.channels}ch (Current)`;
        fmtOptionsList.unshift(`<option value="-1" selected>${esc(lbl)}</option>`);
      }
      const fmtOptions = fmtOptionsList.join('');

      const curPeriod = ep.latency?.policyDefaultPeriodMs || ep.latency?.currentEnginePeriodMs || ep.latency?.defaultDevicePeriodMs || 10;
      const chSlidersHtml = (ep.volume?.channelVolumesScalar || []).length > 1
        ? ep.volume.channelVolumesScalar.map((sc, ci) => {
            const pct = Math.round(sc * 100);
            const chName = ep.volume.channelVolumesScalar.length === 2 ? (ci === 0 ? 'Left (Ch 1)' : 'Right (Ch 2)') : `Ch ${ci + 1}`;
            return `<div class="ctrl-row">
              <label style="min-width:72px" data-tip="Adjust individual channel balance/gain (${chName}).">${chName}</label>
              <input type="range" class="ctrl-slider ep-ch-slider" data-ch="${ci}" min="0" max="100" value="${pct}" />
              <span class="mono" style="min-width:34px;text-align:right" id="epChVal${ci}">${pct}%</span>
            </div>`;
          }).join('')
        : '';

      html += `<div class="insp-group">
        <div class="insp-group-title" data-tip="Real-time Windows CoreAudio & IPolicyConfig controls for this endpoint.">Live Audio Configuration Controls</div>
        <div class="ctrl-block">
          ${ep.volume ? `
          <div class="ctrl-row">
            <label data-tip="Endpoint master volume in Windows mixer (IAudioEndpointVolume).">Master Vol (<span id="epVolVal">${volPct}% · ${ep.volume.masterDb} dB</span>)</label>
          </div>
          <div class="ctrl-row">
            <input type="range" class="ctrl-slider" id="epVolSlider" min="0" max="100" value="${volPct}" data-tip="Drag to adjust endpoint master volume." />
            <button class="ctrl-btn ${ep.volume.isMuted ? 'danger active' : ''}" id="epMuteBtn" data-tip="Toggle Windows endpoint Mute state immediately.">${ep.volume.isMuted ? 'Unmute' : 'Mute'}</button>
          </div>
          ${chSlidersHtml}` : (ep.state === 'Active' ? `<div class="insp-note">WASAPI volume/meter is unavailable on this endpoint (typically because another app such as Voicemeeter holds it in Exclusive / KS mode).</div>` : '')}

          <div class="ctrl-btn-row">
            <button class="ctrl-btn ${ep.isDefaultConsole && ep.isDefaultMultimedia ? 'active' : ''}" id="epDefConsoleBtn" data-tip="Set as Default Device for standard apps, games, and media (Console + Multimedia).">Default Device</button>
            <button class="ctrl-btn ${ep.isDefaultCommunications ? 'active' : ''}" id="epDefCommsBtn" data-tip="Set as Default Communications Device for voice/video calls.">Default Comms</button>
            <button class="ctrl-btn ${ep.isDefaultConsole && ep.isDefaultCommunications ? 'active' : ''}" id="epDefAllBtn" data-tip="Set as Default for Console, Multimedia, and Communications.">Default (All)</button>
            <button class="ctrl-btn ${ep.state === 'Disabled' ? '' : 'danger'}" id="epEnableBtn" data-tip="Enable or disable this audio endpoint in Windows (SetEndpointVisibility).">${ep.state === 'Disabled' ? 'Enable Device' : 'Disable Device'}</button>
          </div>
          ${ep.state === 'Active' && ep.dataFlow === 'Render' ? `
          <div class="ctrl-btn-row">
            <button class="ctrl-btn" data-test-tone="left" data-tip="Play a 1.5s 440 Hz sine wave on LEFT channel to verify routing.">Test L</button>
            <button class="ctrl-btn" data-test-tone="right" data-tip="Play a 1.5s 440 Hz sine wave on RIGHT channel to verify routing.">Test R</button>
            <button class="ctrl-btn" data-test-tone="stereo" data-tip="Play a 1.5s 440 Hz Stereo sine wave to verify routing.">Test Stereo 440Hz</button>
          </div>` : ''}

          ${fmtOptions ? `
          <div class="ctrl-row">
            <label data-tip="Hardware-verified sample rates & bit depths supported by this driver (probed via Exclusive IsFormatSupported).">Hardware Format (Sample Rate / Bit Depth)</label>
          </div>
          <div class="ctrl-row">
            <select class="ctrl-select" id="epFmtSelect" data-tip="Only formats genuinely accepted by this audio driver are listed.">${fmtOptions}</select>
            <button class="ctrl-btn" id="epFmtApplyBtn" data-tip="Apply selected sample rate & bit depth via IPolicyConfig::SetDeviceFormat.">Apply</button>
            <button class="ctrl-btn" id="epFmtResetBtn" data-tip="Reset format back to the driver's factory OEM default (ResetDeviceFormat).">OEM Reset</button>
          </div>` : ''}

          ${ep.state === 'Active' && ep.dataFlow === 'Render' ? `
          <div class="ctrl-row">
            <label data-tip="Change physical speaker channel layout (PKEY_AudioEndpoint_PhysicalSpeakers).">Speaker Layout</label>
            <select class="ctrl-select" id="epSpkLayoutSel" style="max-width:130px">
              <option value="3" ${ep.physicalSpeakersMask === 3 ? 'selected' : ''}>Stereo (2.0)</option>
              <option value="51" ${ep.physicalSpeakersMask === 51 ? 'selected' : ''}>Quad (4.0)</option>
              <option value="63" ${ep.physicalSpeakersMask === 63 ? 'selected' : ''}>5.1 Surround</option>
              <option value="1599" ${ep.physicalSpeakersMask === 1599 ? 'selected' : ''}>7.1 Surround</option>
            </select>
            <button class="ctrl-btn" id="epSpkLayoutBtn">Set</button>
          </div>` : ''}

          ${ep.state === 'Active' && (ep.toneControls || []).length ? `
          <div class="ctrl-row" style="flex-direction:column;align-items:stretch;gap:6px;margin-top:4px">
            <label data-tip="Live hardware KS topology tone controls (IAudioBass / IAudioMidrange / IAudioTreble).">Hardware Tone Controls</label>
            ${ep.toneControls.map(tc => `
            <div style="display:flex;align-items:center;gap:8px">
              <span style="min-width:62px;font-size:11px;color:var(--text-muted)">${esc(tc.band)}</span>
              <input type="range" class="vol-slider" data-tone-band="${esc(tc.band)}" min="${tc.minDb}" max="${tc.maxDb}" step="${tc.stepDb || 0.5}" value="${tc.levelDb}" style="flex:1" />
              <span data-tone-lbl="${esc(tc.band)}" style="min-width:52px;text-align:right;font-size:11px;font-family:var(--mono)">${Number(tc.levelDb) > 0 ? '+' : ''}${Number(tc.levelDb).toFixed(1)} dB</span>
            </div>`).join('')}
          </div>` : ''}

          ${ep.state === 'Active' ? `
          <div class="ctrl-row">
            <label data-tip="Engine Period (Engine Rate): how often audiodg.exe wakes up to mix & send a buffer (ms). Lower = lower latency, higher = less CPU. Note: many drivers lock this to 10 ms.">Engine Period (ms)</label>
            <input type="number" step="0.5" min="1" max="50" class="ctrl-input" id="epPeriodInput" value="${curPeriod}" style="max-width:70px" data-tip="Enter engine buffer period in milliseconds (e.g. 2, 5, 10)." />
            <button class="ctrl-btn" data-period="2" data-tip="Low latency 2 ms engine period (if driver supports it).">2ms</button>
            <button class="ctrl-btn" data-period="5" data-tip="Balanced 5 ms engine period.">5ms</button>
            <button class="ctrl-btn" data-period="10" data-tip="Standard Windows 10 ms engine period.">10ms</button>
            <button class="ctrl-btn" id="epPeriodApplyBtn" data-tip="Apply custom Engine Period via IPolicyConfig::SetProcessingPeriod.">Set</button>
          </div>` : ''}
        </div>
      </div>`;

      // Real Per-Effect Icon Toggle Grid (each effect separate + 1-click All Raw)
      if (ep.state === 'Active') {
        const sc = state.snapshot.systemConfig || {};
        const duckOn = sc.duckingPreference !== undefined && sc.duckingPreference !== 3;
        const monoOn = !!sc.monoMixEnabled;
        const apoOn = ep.disableSysFx !== true;
        const hasVc = !!ep.hasVoiceClarityApo;
        const hasAgc = ep.micAgcEnabled !== undefined && ep.micAgcEnabled !== null;
        const hasLoud = ep.micLoudnessEnabled !== undefined && ep.micLoudnessEnabled !== null;
        const fxTypes = [];
        if (ep.hasStandardApos) fxTypes.push('SFX/MFX/EFX');
        if (ep.hasCompositeApos) fxTypes.push('Composite');
        if (ep.hasOffloadApos) fxTypes.push('Offload');
        if (hasVc) fxTypes.push('Voice Clarity');
        const audiodgStatus = ep.audiodgBypassStatus || (ep.isExclusiveInUse ? 'Bypassed (Exclusive/KS)' : 'Shared Mixer');
        const audiodgTagCls = ep.isExclusiveInUse ? 'capture' : (audiodgStatus.includes('SRC') ? 'warn' : '');

        const I_APO = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M8 1.8l1.6 3.7 3.7 1.6-3.7 1.6L8 12.4l-1.6-3.7L2.7 7.1l3.7-1.6z"/></svg>`;
        const I_VC = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><rect x="5.6" y="1.8" width="4.8" height="7.6" rx="2.4"/><path d="M3.5 7.8a4.5 4.5 0 0 0 9 0M8 12.3v2.2"/></svg>`;
        const I_AGC = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M2.5 11.5a5.8 5.8 0 1 1 11 0"/><path d="M8 10.5l3.5-4.3"/></svg>`;
        const I_LOUD = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.6"><path d="M2.5 12.5V9M6 12.5V6.5M9.5 12.5V4M13 12.5V2"/></svg>`;
        const I_LOCK = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><rect x="3.2" y="7" width="9.6" height="6.8" rx="1.5"/><path d="M5.2 7V5a2.8 2.8 0 0 1 5.6 0v2"/></svg>`;
        const I_BOLT = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M9 1.5L3 9h4.8L7 14.5 13 7H8.2z"/></svg>`;
        const I_DUCK = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M3.2 2.8l2.2-.5 1.3 3-1.5 1.2a8.2 8.2 0 0 0 4.3 4.3l1.2-1.5 3 1.3-.5 2.2c-.2.8-1 1.4-1.9 1.3A11.4 11.4 0 0 1 1.9 4.7c-.1-.9.5-1.7 1.3-1.9z"/></svg>`;
        const I_MONO = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><circle cx="5.7" cy="8" r="3.2"/><circle cx="10.3" cy="8" r="3.2"/></svg>`;
        const I_SHIELD = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M8 1.6l5.4 2.2v3.7c0 3.4-2.3 5.8-5.4 6.9-3.1-1.1-5.4-3.5-5.4-6.9V3.8z"/></svg>`;

        html += `<div class="insp-group">
          <div class="insp-group-title" data-tip="Click each icon card to toggle that specific audio effect individually, or click Bypass All at Once below.">Effects &amp; Bypass Controls</div>
          <div class="ctrl-block">
            <div class="ctrl-row" data-tip="Shared Mixer (audiodg.exe) mixes multiple apps into 32-bit float and hosts APOs. You cannot disable it while sharing a device; to bypass it, enable Ex.A and use Exclusive Mode, WDM-KS, or ASIO in your app. SRC only runs when Mix sample rate ≠ Device sample rate; Ch Mix runs when channel counts differ.">
              <label>audiodg.exe Path</label>
              <span class="tag ${audiodgTagCls}">${esc(audiodgStatus)}</span>
            </div>
            <div class="fx-icon-grid">
              <button type="button" class="fx-card ${apoOn ? 'on-amber' : 'off-ok'}" id="fxCardApoBtn" data-tip="Standard/Composite/Offload APOs (Disable_SysFx).">
                ${I_APO}<span class="fx-card-meta"><span class="fx-card-name">APOs / SysFx</span><span class="fx-card-state">${apoOn ? 'ON' : 'OFF (Bypassed)'}</span></span>
              </button>
              <button type="button" class="fx-card ${hasVc && apoOn ? 'on-amber' : (hasVc ? 'off-ok' : '')}" id="fxCardVcBtn" ${hasVc ? '' : 'disabled'} data-tip="${hasVc ? 'Windows 11 Voice Clarity (VocaEffectPack) — toggled via Disable_SysFx.' : 'Voice Clarity is not registered on this endpoint.'}">
                ${I_VC}<span class="fx-card-meta"><span class="fx-card-name">Voice Clarity</span><span class="fx-card-state">${hasVc ? (apoOn ? 'ON' : 'OFF') : 'N/A'}</span></span>
              </button>
              <button type="button" class="fx-card ${hasAgc && ep.micAgcEnabled ? 'on-amber' : (hasAgc ? 'off-ok' : '')}" id="epMicAgcBtn" ${hasAgc ? '' : 'disabled'} data-tip="${hasAgc ? 'Hardware KS Auto-Gain Control (IAudioAutoGainControl).' : 'Driver does not expose IAudioAutoGainControl.'}">
                ${I_AGC}<span class="fx-card-meta"><span class="fx-card-name">HW AGC</span><span class="fx-card-state">${hasAgc ? (ep.micAgcEnabled ? 'ON' : 'OFF') : 'N/A'}</span></span>
              </button>
              <button type="button" class="fx-card ${hasLoud && ep.micLoudnessEnabled ? 'on-amber' : (hasLoud ? 'off-ok' : '')}" id="epMicLoudBtn" ${hasLoud ? '' : 'disabled'} data-tip="${hasLoud ? 'Hardware KS Loudness (IAudioLoudness).' : 'Driver does not expose IAudioLoudness.'}">
                ${I_LOUD}<span class="fx-card-meta"><span class="fx-card-name">HW Loudness</span><span class="fx-card-state">${hasLoud ? (ep.micLoudnessEnabled ? 'ON' : 'OFF') : 'N/A'}</span></span>
              </button>
              <button type="button" class="fx-card ${ep.allowExclusiveMode ? 'on-cyan' : ''}" id="fxCardExclABtn" data-tip="Allow Exclusive Mode (Ex.A) so apps can bypass audiodg.exe.">
                ${I_LOCK}<span class="fx-card-meta"><span class="fx-card-name">Exclusive (Ex.A)</span><span class="fx-card-state">${ep.allowExclusiveMode ? 'ON' : 'OFF'}</span></span>
              </button>
              <button type="button" class="fx-card ${ep.exclusiveModePriority ? 'on-violet' : ''}" id="fxCardExclPBtn" data-tip="Give Exclusive Mode streams priority over Shared Mode.">
                ${I_BOLT}<span class="fx-card-meta"><span class="fx-card-name">Excl Priority</span><span class="fx-card-state">${ep.exclusiveModePriority ? 'ON' : 'OFF'}</span></span>
              </button>
              <button type="button" class="fx-card ${duckOn ? 'on-amber' : 'off-ok'}" id="fxCardDuckBtn" data-tip="Windows Communications Ducking (global HKCU setting).">
                ${I_DUCK}<span class="fx-card-meta"><span class="fx-card-name">Win Ducking</span><span class="fx-card-state">${duckOn ? `ON (Mode ${sc.duckingPreference})` : 'OFF'}</span></span>
              </button>
              <button type="button" class="fx-card ${monoOn ? 'on-violet' : 'off-ok'}" id="fxCardMonoBtn" data-tip="Windows Accessibility Mono Mix (global HKCU setting).">
                ${I_MONO}<span class="fx-card-meta"><span class="fx-card-name">Mono Mix</span><span class="fx-card-state">${monoOn ? 'MONO' : 'STEREO'}</span></span>
              </button>
            </div>
            <button type="button" class="fx-all-btn" id="${ep.dataFlow === 'Capture' ? 'epRawMicBtn' : 'epRawOutAllBtn'}">
              ${I_SHIELD}<span>${ep.dataFlow === 'Capture' ? 'Bypass ALL Mic Effects at Once (Raw Mic)' : 'Bypass ALL Output Effects at Once (Raw)'}</span>
            </button>
            ${fxTypes.length ? `<div class="mono dim" style="font-size:10px">Registered FX: ${esc(fxTypes.join(' · '))}</div>` : ''}
            <div class="insp-note">Proprietary DSP inside closed-source <code>.sys</code> drivers / BT firmware has no Windows bypass API.</div>
          </div>
        </div>`;

        if (ep.dataFlow === 'Capture') {
          const renderTargets = (state.snapshot.endpoints || []).filter(e => e.dataFlow === 'Render' && e.state === 'Active');
          const curListenTgt = ep.listenTargetEndpointId || '';
          html += `<div class="insp-group">
            <div class="insp-group-title" data-tip="Same as Windows Sound Control Panel → Recording → Properties → Listen tab. Routes this microphone directly to any speaker or headphone.">Listen to This Device (Line-In / Sidetone)</div>
            <div class="ctrl-block">
              <div class="ctrl-row" style="justify-content:space-between">
                <label style="flex:1">Listen to this device</label>
                <button type="button" class="ctrl-btn ${ep.listenEnabled ? 'active' : ''}" id="epListenToggleBtn">${ep.listenEnabled ? 'Enabled (ON)' : 'Disabled (OFF)'}</button>
              </div>
              <div class="ctrl-row" style="margin-top:5px">
                <label style="min-width:96px">Playback through</label>
                <select class="ctrl-select" id="epListenTargetSel">
                  <option value="" ${curListenTgt === '' ? 'selected' : ''}>Default Playback Device</option>
                  ${renderTargets.map(r => `<option value="${esc(r.id)}" ${curListenTgt.toLowerCase() === r.id.toLowerCase() ? 'selected' : ''}>${esc(r.friendlyName)}</option>`).join('')}
                </select>
                <button type="button" class="ctrl-btn" id="epListenApplyBtn">Apply</button>
              </div>
              <label style="display:flex;align-items:center;gap:6px;margin-top:5px;font-size:11px;color:var(--text-dim);cursor:pointer">
                <input type="checkbox" id="epListenBatChk" ${ep.listenOnBattery !== false ? 'checked' : ''} />
                <span>Continue running when on battery power</span>
              </label>
              <div class="insp-note">Changes Windows' native <code>Listen</code> setting directly (PKEY <code>{24DBB0FC-...},0/1/2</code>) and draws the live <strong>Listen →</strong> wire on the map.</div>
            </div>
          </div>`;
        }
      }

      html += kvGroup('Identity & Roles', [
        ['Endpoint ID', ep.id],
        ['Form Factor', ep.formFactor],
        ['Jack SubType', ep.jackSubTypeName],
        ['Physical Speakers', ep.physicalSpeakersText],
        ['Default Roles', [ep.isDefaultConsole && 'Console', ep.isDefaultMultimedia && 'Multimedia', ep.isDefaultCommunications && 'Communications'].filter(Boolean).join(', ') || 'None'],
        ['Event-Driven Mode', ep.supportsEventDriven?.toString()],
        ['Spatial Audio', ep.isSpatialAudioAvailable === true ? 'Available' : (ep.isSpatialAudioAvailable === false ? 'No' : '')],
        ['DirectSound GUID', ep.directSoundGuid]
      ], 'Core Windows endpoint identity and default device role bindings.');

      if (ep.driverConfig) {
        html += renderDriverConfigSection(ep.driverConfig, ep.id);
      }
      const epKd = ep.topology?.hardwareDeviceId
        ? state.snapshot.kernelDevices.find(k => k.instanceId.toLowerCase() === ep.topology.hardwareDeviceId.toLowerCase())
        : null;
      if (epKd && epKd.driverClassSubKey && epKd.powerIdleConservationSec !== undefined && epKd.powerIdleConservationSec !== null) {
        html += renderDriverPowerSection(epKd);
      }
      const kwStage = (ep.apoPipeline?.stages || []).find(st => /keyword|kd/i.test((st.stage || '') + ' ' + (st.apo?.friendlyName || '')));
      const sigModes = ep.signalProcessingModes || [];
      if (sigModes.length > 0 || kwStage) {
        const modeChips = sigModes.map(m => `<span class="node-chip">${esc(m)}</span>`).join('');
        html += `<div class="insp-group">
          <div class="insp-group-title" data-tip="Hardware/OS signal-processing modes and always-on wake-word APOs advertised in FxProperties. Applies universally to Intel SST, AMD ACP, Qualcomm, Realtek, USB, and Bluetooth endpoints.">DSP Modes &amp; Wake-Word Pipeline</div>
          <div class="ctrl-block">
            ${sigModes.length > 0 ? `<div class="kv-row" style="padding:2px 0;border:none"><div class="kv-k">Signal Modes</div><div class="node-chips" style="margin-top:0;justify-content:flex-end">${modeChips}</div></div>` : ''}
            ${kwStage ? `<div class="kv-row" style="padding:4px 0 0;border:none"><div class="kv-k">Keyword MFX</div><div class="kv-v mono" style="font-size:10.5px">${esc(kwStage.apo?.friendlyName || kwStage.stage)}${ep.disableSysFx ? ' · Bypassed' : ' · Active'}</div></div>` : ''}
            <div class="insp-note" style="margin-top:6px">Firmware-level DSP (mic-array geometry, PDM decimation, BT SCO/A2DP codec DSP) runs inside the driver/hardware and cannot be disabled by Windows APIs. Use <strong>APOs / SysFx OFF</strong> above to bypass software APOs and <strong>Idle Sleep → 0s</strong> to prevent wakeup clicks/delays.</div>
          </div>
        </div>`;
      }
      html += `<div class="insp-group">
        <div class="insp-group-title">What You Can Edit Per Stage</div>
        <div class="ctrl-block">
          <div class="insp-note"><strong>Client API:</strong> Per-app volume/mute, MMCSS priority, Communications ducking. (API choice itself is controlled by each app.)<br/>
          <strong>WASAPI Engine:</strong> Sample rate, bit depth, Engine Period (ms), Exclusive Mode (Ex.A/Priority), Default roles, Mono Mix.<br/>
          <strong>APO Stage:</strong> Enable/Bypass SysFx (<code>Disable_SysFx</code>). Custom EQ/DSP requires vendor panel.<br/>
          <strong>KS / Driver Stage:</strong> Hardware idle sleep (<code>PowerSettings</code>) &amp; VB-Audio internal SR/latency registry.</div>
        </div>
      </div>`;

      const isRealSrc = ep.mixFormat && ep.deviceFormat && ep.mixFormat.sampleRate !== ep.deviceFormat.sampleRate;
      html += kvGroup('Sample Rate, Bit Depth & Formats', [
        ['WASAPI Mix Format', ep.mixFormat?.summary],
        ['Mix Channel Mask', ep.mixFormat?.channelMaskText],
        ['Hardware Device Format', ep.deviceFormat?.summary],
        ['OEM Format', ep.oemFormat?.summary],
        ['Sample Rate Conversion', isRealSrc ? `ACTIVE (Mix ${ep.mixFormat.sampleRate} Hz ≠ Device ${ep.deviceFormat.sampleRate} Hz)` : (ep.formatResamplingActive ? 'Same SR (Float Mix → PCM Device, Normal)' : 'Bit-Exact Match (No SRC)')]
      ], 'Shared mixer format vs actual driver/hardware format.');

      if (ep.latency) {
        html += kvGroup('Real-Time Engine Latency & Period', [
          ['IAudioClient3', ep.latency.hasAudioClient3 ? 'Supported' : 'Legacy IAudioClient'],
          ['Current Engine Period', ep.latency.currentEnginePeriodMs ? `${ep.latency.currentEnginePeriodMs} ms (${ep.latency.currentEnginePeriodFrames} frames)` : ''],
          ['Default Engine Period', ep.latency.defaultEnginePeriodMs ? `${ep.latency.defaultEnginePeriodMs} ms (${ep.latency.defaultEnginePeriodFrames} frames)` : ''],
          ['Min Engine Period', ep.latency.minEnginePeriodMs ? `${ep.latency.minEnginePeriodMs} ms (${ep.latency.minEnginePeriodFrames} frames)` : ''],
          ['Max Engine Period', ep.latency.maxEnginePeriodMs ? `${ep.latency.maxEnginePeriodMs} ms (${ep.latency.maxEnginePeriodFrames} frames)` : ''],
          ['Policy Period (Default/Min)', ep.latency.policyDefaultPeriodMs ? `${ep.latency.policyDefaultPeriodMs} ms / ${ep.latency.policyMinPeriodMs} ms` : ''],
          ['Fundamental Step', ep.latency.fundamentalPeriodFrames ? `${ep.latency.fundamentalPeriodFrames} frames` : ''],
          ['Device Default Period', `${ep.latency.defaultDevicePeriodMs} ms`],
          ['Device Min Period', `${ep.latency.minDevicePeriodMs} ms`]
        ], 'Engine buffer cadence (ms & frames) controlling latency between apps, audiodg.exe, and the driver.');
      }

      if (ep.volume || ep.isExclusiveInUse) {
        html += kvGroup('Endpoint Volume & Exclusive Status', [
          ['Ex.C (Exclusive In Use)', ep.isExclusiveInUse ? `YES — ${ep.exclusiveInUseBy || 'Active Client'}` : 'No'],
          ['Ex.A (Exclusive Allowed)', ep.allowExclusiveMode ? 'YES' : 'No'],
          ['Master Level', ep.volume ? `${Math.round(ep.volume.masterScalar * 100)}% (${ep.volume.masterDb} dB)` : ''],
          ['Muted', ep.volume ? (ep.volume.isMuted ? 'YES' : 'No') : ''],
          ['Range / Step', ep.volume ? `${ep.volume.minDb} dB .. ${ep.volume.maxDb} dB (step ${ep.volume.incrementDb} dB)` : ''],
          ['Hardware Support', ep.volume?.hardwareSupportText || ''],
          ['Per-Channel dB', ep.volume?.channelVolumesDb?.join(', ') || '']
        ]);
      }

      if (ep.apoPipeline?.stages?.length) {
        html += kvGroup('APO Pipeline (audiodg.exe)', [
          ['Disable_SysFx', ep.disableSysFx ? 'YES (1 = APOs Bypassed)' : 'No (0 = APOs Active)'],
          ['Processing Modes', ep.apoPipeline.processingModes?.join(', ')],
          ['UI Extension DLL', ep.apoPipeline.uiDllPath],
          ...ep.apoPipeline.stages.map(s => [
            `${s.stage} #${s.order + 1}`,
            `${s.apo.friendlyName}\n${s.apo.dllPath} (v${s.apo.fileVersion || s.apo.version}) [${s.apo.flagsText}]`,
            false,
            `APO COM CLSID ${s.apo.clsid} · ${s.apo.copyright || s.apo.companyName}`
          ])
        ], 'Audio Processing Objects running inside audiodg.exe in Stream (SFX) → Mode (MFX) → Endpoint (EFX) order.');
        const apoRegKeys = ep.apoPipeline.stages.flatMap(s => s.apo.registryKeys || []);
        html += renderRegistrySection('APO CLSID Registry Keys', apoRegKeys, ep.id);
      }

      if (ep.topology) {
        html += kvGroup('Kernel Streaming (KS) Topology', [
          ['Hardware Device ID', ep.topology.hardwareDeviceId],
          ['Endpoint Connector', `${ep.topology.endpointConnectorType} (${ep.topology.endpointConnectorDataFlow})`],
          ['KS Node Path', ep.topology.ksNodeSummary],
          ['Total KS Parts', String(ep.topology.nodes?.length || 0)],
          ...(ep.topology.nodes || []).filter(n => n.hardwareVolumeDb !== undefined || n.hardwareMuted !== undefined).map(n => [
            `KS Subunit: ${n.name || n.subTypeName}`,
            `${n.hardwareVolumeDb !== undefined ? `${n.hardwareVolumeDb} dB` : ''}${n.hardwareMuted ? ' [MUTED]' : ''}`,
            false,
            'Live hardware subunit state queried directly via IDeviceTopology (IAudioVolumeLevel / IAudioMute).'
          ])
        ], 'Kernel driver internal pin & subunit graph from IDeviceTopology.');

        if (ep.topology.nodes?.length) {
          const ksDid = `ksparts:${ep.id}`;
          const ksOpen = state.openDetails.has(ksDid);
          html += `<div class="insp-group">
            <div class="insp-group-title" data-tip="Every Kernel Streaming connector and subunit discovered via IDeviceTopology.">All KS Topology Parts (${ep.topology.nodes.length})</div>
            <details class="reg-details" data-detail-id="${esc(ksDid)}" ${ksOpen ? 'open' : ''}>
              <summary class="reg-summary">Expand all ${ep.topology.nodes.length} KS parts</summary>
              ${ep.topology.nodes.map((n, i) => `<div class="kv-row">
                <span class="kv-k">#${i + 1} ${esc(n.partType)} · ${esc(n.subTypeName)}</span>
                <span class="kv-v">${esc(n.name || n.connectorType || '')}${n.dataFlow ? ` (${esc(n.dataFlow)})` : ''}${n.hardwareVolumeDb !== undefined ? ` · ${n.hardwareVolumeDb} dB` : ''}${n.hardwareMuted ? ' [MUTED]' : ''}${n.controlInterfaces?.length ? `\n[${esc(n.controlInterfaces.join(', '))}]` : ''}</span>
              </div>`).join('')}
            </details>
          </div>`;
        }

        if (ep.topology.jacks?.length) {
          html += kvGroup('Physical Jacks (IKsJackDescription)', ep.topology.jacks.flatMap((j, idx) => [
            [`Jack #${idx + 1}`, `${j.connectionType} · ${j.geoLocation} (${j.portConnection})`],
            [`Jack #${idx + 1} Color`, j.colorHex ? `<span class="swatch" style="background:${esc(j.colorHex)}"></span>${esc(j.colorHex)}` : 'None', true],
            [`Jack #${idx + 1} Plugged`, j.isConnected ? 'Connected' : 'Unplugged'],
            [`Jack #${idx + 1} Capabilities`, j.jackCapabilitiesText]
          ]));
        }
      }

      html += renderRegistrySection('Endpoint Registry Keys & Values', ep.registryKeys || [], ep.id);

      const rawPropRows = Object.entries(ep.properties || {});
      if (rawPropRows.length) {
        const pDid = `props:${ep.id}`;
        const pOpen = state.openDetails.has(pDid);
        html += `<div class="insp-group">
          <div class="insp-group-title" data-tip="All raw PKEY values stored on the MMDevice IPropertyStore.">IPropertyStore Properties (${rawPropRows.length})</div>
          <details class="reg-details" data-detail-id="${esc(pDid)}" ${pOpen ? 'open' : ''}>
            <summary class="reg-summary">Expand all ${rawPropRows.length} PKEY entries</summary>
            ${rawPropRows.map(([k, v]) => `<div class="kv-row"><span class="kv-k">${esc(k)}</span><span class="kv-v">${esc(v)}</span></div>`).join('')}
          </details>
        </div>`;
      }

      inspBody.innerHTML = html;
      restoreInspectorScroll(inspKey);
      bindDriverConfigControls();
      bindDriverPowerControls(inspBody);

      // Bind live endpoint controls
      const sl = document.getElementById('epVolSlider');
      if (sl) {
        sl.addEventListener('input', () => {
          document.getElementById('epVolVal').textContent = `${sl.value}%`;
        });
        sl.addEventListener('change', () => {
          postCmd('setEndpointVolume', { endpointId: ep.id, volume: Number(sl.value) / 100 });
        });
      }
      inspBody.querySelectorAll('.ep-ch-slider').forEach(csl => {
        const ch = Number(csl.dataset.ch);
        csl.addEventListener('input', () => {
          const lbl = document.getElementById(`epChVal${ch}`);
          if (lbl) lbl.textContent = `${csl.value}%`;
        });
        csl.addEventListener('change', () => {
          postCmd('setEndpointChannelVolume', { endpointId: ep.id, channel: ch, volume: Number(csl.value) / 100 });
        });
      });
      document.getElementById('epMuteBtn')?.addEventListener('click', () => {
        postCmd('setEndpointVolume', { endpointId: ep.id, mute: !ep.volume?.isMuted });
      });
      document.getElementById('epDefConsoleBtn')?.addEventListener('click', () => {
        postCmd('setDefaultEndpoint', { endpointId: ep.id, role: 'Console' });
      });
      document.getElementById('epDefCommsBtn')?.addEventListener('click', () => {
        postCmd('setDefaultEndpoint', { endpointId: ep.id, role: 'Communications' });
      });
      document.getElementById('epDefAllBtn')?.addEventListener('click', () => {
        postCmd('setDefaultEndpoint', { endpointId: ep.id, role: 'All' });
      });
      document.getElementById('epEnableBtn')?.addEventListener('click', () => {
        if (ep.state !== 'Disabled' && !confirm(`Disable Windows audio endpoint "${ep.friendlyName}"?`)) return;
        postCmd('setEndpointEnabled', { endpointId: ep.id, enabled: ep.state === 'Disabled' });
      });
      inspBody.querySelectorAll('[data-test-tone]').forEach(btn => {
        btn.addEventListener('click', () => {
          postCmd('playTestTone', { endpointId: ep.id, channel: btn.dataset.testTone, freqHz: 440, durationMs: 1500 });
        });
      });
      document.getElementById('epFmtApplyBtn')?.addEventListener('click', () => {
        const idx = Number(document.getElementById('epFmtSelect').value);
        if (idx < 0) {
          showToast('That format is already active.', false);
          return;
        }
        const f = ep.supportedFormats?.[idx];
        if (f) postCmd('setEndpointFormat', { endpointId: ep.id, sampleRate: f.sampleRate, bitsPerSample: f.bitsPerSample, channels: f.channels, isFloat: f.isFloat });
      });
      document.getElementById('epFmtResetBtn')?.addEventListener('click', () => {
        postCmd('resetEndpointFormat', { endpointId: ep.id });
      });
      document.getElementById('epSpkLayoutBtn')?.addEventListener('click', () => {
        const mask = Number(document.getElementById('epSpkLayoutSel').value);
        if (Number.isFinite(mask) && mask > 0) postCmd('setSpeakerLayout', { endpointId: ep.id, channelMask: mask });
      });
      inspBody.querySelectorAll('[data-tone-band]').forEach(sl => {
        const band = sl.dataset.toneBand;
        const lbl = inspBody.querySelector(`[data-tone-lbl="${band}"]`);
        sl.addEventListener('input', () => {
          const v = Number(sl.value);
          if (lbl) lbl.textContent = `${v > 0 ? '+' : ''}${v.toFixed(1)} dB`;
        });
        sl.addEventListener('change', () => {
          postCmd('setEndpointTone', { endpointId: ep.id, band, levelDb: Number(sl.value) });
        });
      });
      document.getElementById('epPeriodApplyBtn')?.addEventListener('click', () => {
        const val = Number(document.getElementById('epPeriodInput').value);
        if (Number.isFinite(val) && val > 0) postCmd('setProcessingPeriod', { endpointId: ep.id, periodMs: val });
      });
      inspBody.querySelectorAll('[data-period]').forEach(btn => {
        btn.addEventListener('click', () => {
          postCmd('setProcessingPeriod', { endpointId: ep.id, periodMs: Number(btn.dataset.period) });
        });
      });
      document.getElementById('epExclAllowBtn')?.addEventListener('click', () => {
        postCmd('setExclusiveMode', { endpointId: ep.id, allow: !ep.allowExclusiveMode });
      });
      document.getElementById('epExclPrioBtn')?.addEventListener('click', () => {
        postCmd('setExclusiveMode', { endpointId: ep.id, priority: !ep.exclusiveModePriority });
      });
      document.getElementById('epPrepExclBypassBtn')?.addEventListener('click', () => {
        postCmd('prepareExclusiveBypass', { endpointId: ep.id });
      });
      document.getElementById('epSysFxOnBtn')?.addEventListener('click', () => {
        postCmd('setSysFxEnabled', { endpointId: ep.id, enabled: true });
      });
      document.getElementById('epSysFxOffBtn')?.addEventListener('click', () => {
        postCmd('setSysFxEnabled', { endpointId: ep.id, enabled: false });
      });
      document.getElementById('epRawMicBtn')?.addEventListener('click', () => {
        postCmd('bypassAllMicEffects', { endpointId: ep.id });
      });
      document.getElementById('epRawOutAllBtn')?.addEventListener('click', () => {
        const isRawOn = ep.disableSysFx === true && ep.allowExclusiveMode && ep.exclusiveModePriority;
        postCmd('setRawEndpointMode', { endpointId: ep.id, enableRaw: !isRawOn, isCapture: false });
      });
      document.getElementById('fxCardApoBtn')?.addEventListener('click', () => {
        postCmd('setSysFxEnabled', { endpointId: ep.id, enabled: ep.disableSysFx === true });
      });
      document.getElementById('fxCardVcBtn')?.addEventListener('click', () => {
        postCmd('setSysFxEnabled', { endpointId: ep.id, enabled: ep.disableSysFx === true });
      });
      document.getElementById('fxCardExclABtn')?.addEventListener('click', () => {
        postCmd('setExclusiveMode', { endpointId: ep.id, allow: !ep.allowExclusiveMode });
      });
      document.getElementById('fxCardExclPBtn')?.addEventListener('click', () => {
        postCmd('setExclusiveMode', { endpointId: ep.id, priority: !ep.exclusiveModePriority });
      });
      document.getElementById('fxCardDuckBtn')?.addEventListener('click', () => {
        const cur = state.snapshot.systemConfig?.duckingPreference ?? 3;
        postCmd('setSystemAudio', { setting: 'ducking', value: String(cur === 3 ? 2 : 3) });
      });
      document.getElementById('fxCardMonoBtn')?.addEventListener('click', () => {
        const cur = !!state.snapshot.systemConfig?.monoMixEnabled;
        postCmd('setSystemAudio', { setting: 'monomix', value: cur ? 'false' : 'true' });
      });
      document.getElementById('epMicAgcBtn')?.addEventListener('click', () => {
        postCmd('setMicAgc', { endpointId: ep.id, enabled: !ep.micAgcEnabled });
      });
      document.getElementById('epMicLoudBtn')?.addEventListener('click', () => {
        postCmd('setMicLoudness', { endpointId: ep.id, enabled: !ep.micLoudnessEnabled });
      });
      document.getElementById('epListenToggleBtn')?.addEventListener('click', () => {
        const nextEn = !ep.listenEnabled;
        ep.listenEnabled = nextEn;
        postCmd('setMicListen', {
          endpointId: ep.id,
          enabled: nextEn,
          targetEndpointId: document.getElementById('epListenTargetSel')?.value ?? (ep.listenTargetEndpointId || ''),
          onBattery: document.getElementById('epListenBatChk')?.checked ?? true
        });
      });
      document.getElementById('epListenApplyBtn')?.addEventListener('click', () => {
        const tgt = document.getElementById('epListenTargetSel')?.value ?? '';
        const bat = document.getElementById('epListenBatChk')?.checked ?? true;
        ep.listenTargetEndpointId = tgt;
        ep.listenOnBattery = bat;
        postCmd('setMicListen', { endpointId: ep.id, targetEndpointId: tgt, onBattery: bat });
      });
      document.getElementById('epListenBatChk')?.addEventListener('change', (ev) => {
        ep.listenOnBattery = ev.target.checked;
        postCmd('setMicListen', { endpointId: ep.id, onBattery: ev.target.checked });
      });
    }
    else if (refType === 'Session') {
      const s = state.snapshot.sessions.find(x => x.key === refId);
      if (!s) return;
      const gSess = state.snapshot.graph.nodes.find(n => n.id === `app:${s.key}`);
      const effPeak = gSess?.peakLevel ?? s.peakLevel ?? 0;
      const peakDesc = gSess?.metrics?.Peak || formatDbfs(effPeak);
      const appDisp = s.friendlyAppName || s.processName;
      const isSolo = state.soloSessionBackup?.soloKey === s.key;
      const curBal = getSessionBalanceFromChannels(s.channelVolumes);
      const balLbl = curBal === 0 ? 'Center' : (curBal < 0 ? `L ${Math.abs(curBal)}%` : `R ${curBal}%`);
      const isDuckOut = state.duckOptOutPids.has(s.processId);
      inspKicker.textContent = `AUDIO SESSION · ${s.dataFlow.toUpperCase()}${s.routePendingRestart ? ' · RESTART PENDING' : ''}`;
      inspTitle.textContent = appDisp;
      const volPct = Math.round(s.volumeScalar * 100);
      const volDb = scalarToDbLabel(s.volumeScalar);
      const outEps = state.snapshot.endpoints.filter(e => e.state === 'Active' && e.dataFlow === 'Render');
      const inEps = state.snapshot.endpoints.filter(e => e.state === 'Active' && e.dataFlow === 'Capture');
      const curOut = s.persistedOutputEndpointId || '';
      const curIn = s.persistedInputEndpointId || '';
      inspBody.innerHTML =
        `<div class="insp-action-bar">
          <button class="ctrl-btn" id="sessLocateBtn">Show on Map</button>
          <button class="ctrl-btn" id="sessOpenEpBtn">Inspect Endpoint</button>
          ${s.exePath ? `<button class="ctrl-btn" id="sessOpenFolderBtn">Folder</button>` : ''}
        </div>` +
        (s.routePendingRestart ? `<div class="insp-note" style="margin-bottom:8px">Per-app route changed in Windows policy, but this stream is still open on <strong>${esc(s.endpointName)}</strong>. Restart <strong>${esc(appDisp)}</strong> to move it.</div>` : '') +
        `<div class="insp-group">
          <div class="insp-group-title" data-tip="Adjust per-application volume & mute inside Windows Volume Mixer (ISimpleAudioVolume).">Live Application Session Controls</div>
          <div class="ctrl-block">
            <div class="ctrl-row">
              <label data-tip="Per-app mixer volume scalar relative to the endpoint master volume.">Session Volume (<span id="sessVolVal">${volPct}% · ${volDb}</span>)</label>
            </div>
            <div class="ctrl-row">
              <input type="range" class="ctrl-slider" id="sessVolSlider" min="0" max="100" value="${volPct}" />
              <button class="ctrl-btn ${s.isMuted ? 'danger active' : ''}" id="sessMuteBtn" data-tip="Mute or unmute this application's audio session only.">${s.isMuted ? 'Unmute' : 'Mute'}</button>
              ${s.processId > 0 ? `<button class="ctrl-btn ${isSolo ? 'solo-on' : ''}" id="sessSoloBtn" data-tip="${isSolo ? 'Turn Solo OFF and restore previous mute states' : 'Solo: mute all other active apps of this flow'}">${isSolo ? 'Solo ON' : 'Solo'}</button>` : ''}
            </div>
          </div>
        </div>` +
        (s.processId > 0 ? (() => {
          const effOutEp = outEps.find(e => e.id === curOut) || outEps.find(e => e.isDefaultConsole) || outEps[0];
          const effInEp = inEps.find(e => e.id === curIn) || inEps.find(e => e.isDefaultConsole) || inEps[0];
          const outRawOn = effOutEp && effOutEp.disableSysFx === true && effOutEp.allowExclusiveMode && effOutEp.exclusiveModePriority;
          const inRawOn = effInEp && effInEp.disableSysFx === true && effInEp.allowExclusiveMode && effInEp.exclusiveModePriority && effInEp.micAgcEnabled !== true && effInEp.micLoudnessEnabled !== true;
          const I_APO = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M8 1.8l1.6 3.7 3.7 1.6-3.7 1.6L8 12.4l-1.6-3.7L2.7 7.1l3.7-1.6z"/></svg>`;
          const I_VC = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><rect x="5.6" y="1.8" width="4.8" height="7.6" rx="2.4"/><path d="M3.5 7.8a4.5 4.5 0 0 0 9 0M8 12.3v2.2"/></svg>`;
          const I_AGC = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M2.5 11.5a5.8 5.8 0 1 1 11 0"/><path d="M8 10.5l3.5-4.3"/></svg>`;
          const I_LOUD = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.6"><path d="M2.5 12.5V9M6 12.5V6.5M9.5 12.5V4M13 12.5V2"/></svg>`;
          const I_LOCK = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><rect x="3.2" y="7" width="9.6" height="6.8" rx="1.5"/><path d="M5.2 7V5a2.8 2.8 0 0 1 5.6 0v2"/></svg>`;
          const I_BOLT = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M9 1.5L3 9h4.8L7 14.5 13 7H8.2z"/></svg>`;
          const I_SHIELD = `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M8 1.6l5.4 2.2v3.7c0 3.4-2.3 5.8-5.4 6.9-3.1-1.1-5.4-3.5-5.4-6.9V3.8z"/></svg>`;
          const outFxBar = effOutEp ? `<div class="node-fx-bar" style="border-top:none;padding-top:0;margin-top:2px">
            <button type="button" class="fx-chip ${effOutEp.disableSysFx !== true ? 'on-amber' : ''}" data-s-fx="sysfx" data-ep="${esc(effOutEp.id)}" data-cur="${effOutEp.disableSysFx === true ? 1 : 0}" data-tip="Output APO/SysFx (${curOut ? 'override device' : 'global default'})">${I_APO}APO</button>
            <button type="button" class="fx-chip ${effOutEp.allowExclusiveMode ? 'on-cyan' : ''}" data-s-fx="exclA" data-ep="${esc(effOutEp.id)}" data-cur="${effOutEp.allowExclusiveMode ? 1 : 0}" data-tip="Output Allow Exclusive (Ex.A)">${I_LOCK}Ex.A</button>
            <button type="button" class="fx-chip ${effOutEp.exclusiveModePriority ? 'on-violet' : ''}" data-s-fx="exclP" data-ep="${esc(effOutEp.id)}" data-cur="${effOutEp.exclusiveModePriority ? 1 : 0}" data-tip="Output Exclusive Priority (Ex.P)">${I_BOLT}Ex.P</button>
            <button type="button" class="fx-chip raw-all ${outRawOn ? 'raw-active' : ''}" data-s-fx="rawOut" data-ep="${esc(effOutEp.id)}" data-cur="${outRawOn ? 1 : 0}" data-tip="${outRawOn ? 'Raw Mode ON — click to restore APO' : `Enable Raw Mode on '${esc(effOutEp.friendlyName)}'`}">${I_SHIELD}${outRawOn ? 'Raw ON' : 'Raw'}</button>
          </div>` : '';
          const inFxBar = effInEp ? `<div class="node-fx-bar" style="border-top:none;padding-top:0;margin-top:2px">
            <button type="button" class="fx-chip ${effInEp.disableSysFx !== true ? 'on-amber' : ''}" data-s-fx="sysfx" data-ep="${esc(effInEp.id)}" data-cur="${effInEp.disableSysFx === true ? 1 : 0}" data-tip="Mic APO/SysFx (${curIn ? 'override device' : 'global default'})">${I_APO}APO</button>
            <button type="button" class="fx-chip ${effInEp.hasVoiceClarityApo && effInEp.disableSysFx !== true ? 'on-amber' : ''}" ${effInEp.hasVoiceClarityApo ? `data-s-fx="sysfx" data-ep="${esc(effInEp.id)}" data-cur="${effInEp.disableSysFx === true ? 1 : 0}"` : 'disabled'} data-tip="Voice Clarity">${I_VC}VC</button>
            <button type="button" class="fx-chip ${effInEp.micAgcEnabled === true ? 'on-amber' : ''}" ${effInEp.micAgcEnabled !== undefined && effInEp.micAgcEnabled !== null ? `data-s-fx="agc" data-ep="${esc(effInEp.id)}" data-cur="${effInEp.micAgcEnabled ? 1 : 0}"` : 'disabled'} data-tip="HW AGC">${I_AGC}AGC</button>
            <button type="button" class="fx-chip ${effInEp.micLoudnessEnabled === true ? 'on-amber' : ''}" ${effInEp.micLoudnessEnabled !== undefined && effInEp.micLoudnessEnabled !== null ? `data-s-fx="loud" data-ep="${esc(effInEp.id)}" data-cur="${effInEp.micLoudnessEnabled ? 1 : 0}"` : 'disabled'} data-tip="HW Loudness">${I_LOUD}Loud</button>
            <button type="button" class="fx-chip ${effInEp.allowExclusiveMode ? 'on-cyan' : ''}" data-s-fx="exclA" data-ep="${esc(effInEp.id)}" data-cur="${effInEp.allowExclusiveMode ? 1 : 0}" data-tip="Mic Exclusive Allowed">${I_LOCK}Ex.A</button>
            <button type="button" class="fx-chip raw-all ${inRawOn ? 'raw-active' : ''}" data-s-fx="rawIn" data-ep="${esc(effInEp.id)}" data-cur="${inRawOn ? 1 : 0}" data-tip="${inRawOn ? 'Raw Mic ON — click to restore APO' : `Enable Raw Mic Mode on '${esc(effInEp.friendlyName)}'`}">${I_SHIELD}${inRawOn ? 'Raw ON' : 'Raw'}</button>
          </div>` : '';
          return `<div class="insp-group">
            <div class="insp-group-title" data-tip="Per-app Windows Output & Input endpoint override via IAudioPolicyConfigFactory (same API as Windows 11 Volume Mixer).">Per-App Output &amp; Input Routing + Bypass</div>
            <div class="ctrl-block">
              <div class="ctrl-row">
                <label style="min-width:44px">Output</label>
                <select class="ctrl-select" id="sessOutSelect">
                  <option value="" ${curOut === '' ? 'selected' : ''}>System Default Output</option>
                  ${outEps.map(e => `<option value="${esc(e.id)}" ${curOut === e.id ? 'selected' : ''}>${esc(e.friendlyName)}</option>`).join('')}
                </select>
                <button type="button" class="ctrl-btn" id="sessOutResetBtn" title="Reset Output to System Default">↺</button>
              </div>
              ${outFxBar}
              ${!curOut ? `<div class="app-scope-hint">Using System Default — Output FX chips affect all default-device apps globally.</div>` : ''}
              <div class="ctrl-row" style="margin-top:4px">
                <label style="min-width:44px">Input</label>
                <select class="ctrl-select" id="sessInSelect">
                  <option value="" ${curIn === '' ? 'selected' : ''}>System Default Input</option>
                  ${inEps.map(e => `<option value="${esc(e.id)}" ${curIn === e.id ? 'selected' : ''}>${esc(e.friendlyName)}</option>`).join('')}
                </select>
                <button type="button" class="ctrl-btn" id="sessInResetBtn" title="Reset Input to System Default">↺</button>
              </div>
              ${inFxBar}
              ${!curIn ? `<div class="app-scope-hint">Using System Default — Mic FX chips affect all default-mic apps globally.</div>` : ''}
              <div class="ctrl-row" style="margin-top:6px">
                <label data-tip="Per-app stereo L/R balance via IChannelAudioVolume (double-click to center).">Balance (<span id="sessBalVal">${balLbl}</span>)</label>
                <input type="range" class="ctrl-slider" id="sessBalSlider" min="-100" max="100" step="5" value="${curBal}" title="Double-click to reset to Center" />
              </div>
              ${Array.isArray(s.channelVolumes) && s.channelVolumes.length > 2 ? (() => {
                const chNames = ['FL', 'FR', 'FC', 'LFE', 'BL', 'BR', 'SL', 'SR'];
                return `<details class="opp-override-det" open style="margin-top:5px"><summary>Per-Channel Levels (${s.channelVolumes.length}ch)</summary>
                  <div class="sess-ch-grid">${s.channelVolumes.map((cv, ci) => {
                    const pct = Math.round(cv * 100);
                    const lbl = chNames[ci] || `C${ci + 1}`;
                    return `<div class="sess-ch-row">
                      <span class="ch-lbl">${lbl}</span>
                      <input type="range" class="ctrl-slider" data-sess-ch="${ci}" min="0" max="100" value="${pct}" style="flex:1" />
                      <span class="ch-val" data-sess-ch-val="${ci}">${pct}%</span>
                    </div>`;
                  }).join('')}</div>
                </details>`;
              })() : ''}
              <div class="ctrl-row" style="margin-top:4px">
                <label data-tip="SetDuckingPreference on IAudioSessionControl2 (Windows provides no getter, so both actions are explicit).">Comms Ducking</label>
                <button type="button" class="mini-btn ${isDuckOut ? 'active' : ''}" id="sessDuckOptOutBtn" data-opt="1">Opt Out</button>
                <button type="button" class="mini-btn" id="sessDuckFollowBtn" data-opt="0">Follow OS</button>
              </div>
            </div>
          </div>`;
        })() : '') +
        kvGroup('Application Process', [
          ['Friendly Name', appDisp],
          ['Window Title', s.windowTitle || ''],
          ['Process Name', s.processName],
          ['PID', String(s.processId)],
          ['Executable', s.exePath],
          ['State', s.state],
          ['System Sounds', s.isSystemSounds ? 'Yes' : 'No'],
          ['Target Endpoint', s.endpointName],
          ['Route Pending', s.routePendingRestart ? 'Yes (restart app)' : 'No']
        ]) +
        kvGroup('Session Audio & Volume', [
          ['Volume', `${volPct}% (${volDb})`],
          ['Muted', s.isMuted ? 'YES' : 'No'],
          ['Channel Volumes', s.channelVolumes?.map(v => `${Math.round(v * 100)}%`).join(', ')],
          ['Channel Peaks', s.channelPeaks?.map(v => formatDbfs(v)).join(' / ')],
          ['Live Peak', peakDesc],
          ['Active Transport', s.activeApi || 'WASAPI'],
          ['Loaded Legacy DLLs', s.loadedLegacyDlls?.join(', ') || 'None'],
          ['Session ID', s.sessionIdentifier]
        ]) +
        kvGroup('Loaded Audio Modules in Process', s.loadedAudioModules?.map((m, i) => [`Module #${i + 1}`, m]) || []);
      restoreInspectorScroll(inspKey);

      document.getElementById('sessLocateBtn')?.addEventListener('click', () => locateOnMap(`app:${s.key}`));
      document.getElementById('sessOpenEpBtn')?.addEventListener('click', () => inspectReference('Endpoint', s.endpointId));
      document.getElementById('sessOpenFolderBtn')?.addEventListener('click', () => postCmd('openFileLocation', { path: s.exePath }));
      document.getElementById('sessSoloBtn')?.addEventListener('click', () => { toggleSoloSession(s); inspectReference('Session', s.key); });
      const ssl = document.getElementById('sessVolSlider');
      if (ssl) {
        ssl.addEventListener('input', () => {
          const v = Number(ssl.value);
          document.getElementById('sessVolVal').textContent = `${v}% · ${scalarToDbLabel(v / 100)}`;
        });
        ssl.addEventListener('change', () => {
          postCmd('setSessionAudio', { endpointId: s.endpointId, pid: s.processId, sessionInstanceId: s.sessionInstanceIdentifier, volume: Number(ssl.value) / 100 });
        });
      }
      document.getElementById('sessMuteBtn')?.addEventListener('click', () => {
        postCmd('setSessionAudio', { endpointId: s.endpointId, pid: s.processId, sessionInstanceId: s.sessionInstanceIdentifier, mute: !s.isMuted });
      });
      document.getElementById('sessOutSelect')?.addEventListener('change', (ev) => {
        postCmd('setAppEndpoint', { pid: s.processId, flow: 'Render', endpointId: ev.target.value });
      });
      document.getElementById('sessInSelect')?.addEventListener('change', (ev) => {
        postCmd('setAppEndpoint', { pid: s.processId, flow: 'Capture', endpointId: ev.target.value });
      });
      document.getElementById('sessOutResetBtn')?.addEventListener('click', () => {
        postCmd('setAppEndpoint', { pid: s.processId, flow: 'Render', endpointId: '' });
      });
      const bsl = document.getElementById('sessBalSlider');
      const applyBal = (val) => {
        const b = Number(val) / 100;
        const left = b > 0 ? (1 - b) : 1;
        const right = b < 0 ? (1 + b) : 1;
        const lbl = document.getElementById('sessBalVal');
        if (lbl) lbl.textContent = val === 0 ? 'Center' : (val < 0 ? `L ${Math.abs(val)}%` : `R ${val}%`);
        postCmd('setSessionChannelBalance', { endpointId: s.endpointId, pid: s.processId, sessionInstanceId: s.sessionInstanceIdentifier, left, right });
      };
      bsl?.addEventListener('input', () => {
        const val = Number(bsl.value);
        const lbl = document.getElementById('sessBalVal');
        if (lbl) lbl.textContent = val === 0 ? 'Center' : (val < 0 ? `L ${Math.abs(val)}%` : `R ${val}%`);
      });
      bsl?.addEventListener('change', () => applyBal(Number(bsl.value)));
      bsl?.addEventListener('dblclick', () => { bsl.value = '0'; applyBal(0); });
      inspBody.querySelectorAll('input[data-sess-ch]').forEach(sl => {
        sl.addEventListener('input', () => {
          const vl = inspBody.querySelector(`[data-sess-ch-val="${sl.dataset.sessCh}"]`);
          if (vl) vl.textContent = `${sl.value}%`;
        });
        sl.addEventListener('change', () => {
          postCmd('setSessionChannelVolume', {
            endpointId: s.endpointId,
            pid: s.processId,
            sessionInstanceId: s.sessionInstanceIdentifier,
            channelIndex: Number(sl.dataset.sessCh),
            volume: Number(sl.value) / 100
          });
        });
      });
      document.getElementById('sessDuckOptOutBtn')?.addEventListener('click', () => {
        state.duckOptOutPids.add(s.processId);
        postCmd('setSessionDuckingOptOut', { endpointId: s.endpointId, pid: s.processId, sessionInstanceId: s.sessionInstanceIdentifier, optOut: true });
        inspectReference('Session', s.key);
      });
      document.getElementById('sessDuckFollowBtn')?.addEventListener('click', () => {
        state.duckOptOutPids.delete(s.processId);
        postCmd('setSessionDuckingOptOut', { endpointId: s.endpointId, pid: s.processId, sessionInstanceId: s.sessionInstanceIdentifier, optOut: false });
        inspectReference('Session', s.key);
      });
      document.getElementById('sessInResetBtn')?.addEventListener('click', () => {
        postCmd('setAppEndpoint', { pid: s.processId, flow: 'Capture', endpointId: '' });
      });
      inspBody.querySelectorAll('button[data-s-fx]').forEach(btn => {
        btn.addEventListener('click', () => {
          const epId = btn.dataset.ep;
          const act = btn.dataset.sFx;
          if (act === 'sysfx') postCmd('setSysFxEnabled', { endpointId: epId, enabled: btn.dataset.cur === '1' });
          else if (act === 'exclA') postCmd('setExclusiveMode', { endpointId: epId, allow: btn.dataset.cur !== '1' });
          else if (act === 'exclP') postCmd('setExclusiveMode', { endpointId: epId, priority: btn.dataset.cur !== '1' });
          else if (act === 'agc') postCmd('setMicAgc', { endpointId: epId, enabled: btn.dataset.cur !== '1' });
          else if (act === 'loud') postCmd('setMicLoudness', { endpointId: epId, enabled: btn.dataset.cur !== '1' });
          else if (act === 'rawOut') {
            postCmd('setRawEndpointMode', { endpointId: epId, enableRaw: btn.dataset.cur !== '1', isCapture: false });
          } else if (act === 'rawIn') {
            postCmd('setRawEndpointMode', { endpointId: epId, enableRaw: btn.dataset.cur !== '1', isCapture: true });
          }
        });
      });
    }
    else if (refType === 'KernelDevice') {
      const kd = state.snapshot.kernelDevices.find(k => k.instanceId === refId);
      if (!kd) return;
      const connEps = (kd.connectedEndpointIds || [])
        .map(id => state.snapshot.endpoints.find(e => e.id === id))
        .filter(Boolean);
      const kdGraphNode = state.snapshot.graph?.nodes?.find(x => x.id === `drv:${kd.instanceId}`);
      inspKicker.textContent = `KERNEL DRIVER · ${kd.busType}`;
      inspTitle.textContent = kd.friendlyName || kd.serviceName || kd.instanceId;
      inspBody.innerHTML =
        `<div class="insp-action-bar">
          <button class="ctrl-btn" id="kdLocateBtn">Show on Map</button>
          ${kd.driverBinaryPath ? `<button class="ctrl-btn" id="kdOpenSysBtn">.sys Folder</button>` : ''}
          <button class="ctrl-btn" id="kdCopyIdBtn">Copy ID</button>
          ${kd.hardwareIds?.length ? `<button class="ctrl-btn" id="kdCopyHwidBtn">Copy HWID</button>` : ''}
        </div>` +
        renderHealthSection(kdGraphNode?.healthIssues, kdGraphNode?.healthLevel) +
        (connEps.length ? `<div class="insp-group"><div class="insp-group-title">Connected Endpoints (${connEps.length})</div><div class="ctrl-block"><div class="ctrl-btn-row">${connEps.map(ep => `<button class="ctrl-btn" data-open-ep="${esc(ep.id)}">${esc(ep.friendlyName)} (${esc(ep.dataFlow)})</button>`).join('')}</div></div></div>` : '') +
        (kd.driverConfig ? renderDriverConfigSection(kd.driverConfig, kd.instanceId) : '') +
        renderDriverPowerSection(kd) +
        kvGroup('Kernel Driver & PnP Identity', [
          ['Instance ID', kd.instanceId],
          ['Class', kd.class],
          ['Status', kd.status],
          ['Service Name', kd.serviceName],
          ['Driver Binary (.sys)', kd.driverBinaryPath ? `${kd.driverBinaryPath}${kd.driverBinaryExists === false ? ' [MISSING]' : ''}` : ''],
          ['Binary Version', kd.driverBinaryVersion],
          ['INF Driver Version', `${kd.driverVersion}${kd.driverDate ? ` (${kd.driverDate})` : ''}`],
          ['Provider', kd.driverProvider],
          ['INF File', kd.infPath],
          ['PDO Name', kd.physicalDeviceObjectName],
          ['Location', kd.locationInfo]
        ]) +
        (kd.bluetooth ? kvGroup('Bluetooth Transport', [
          ['MAC Address', kd.bluetooth.macAddress],
          ['Profile', kd.bluetooth.profileName],
          ['Connected', kd.bluetooth.isConnected === true ? 'Yes (Connected)' : (kd.bluetooth.isConnected === false ? 'No (Paired)' : '—')],
          ['Battery', kd.bluetooth.batteryPercent !== undefined && kd.bluetooth.batteryPercent !== null ? `${kd.bluetooth.batteryPercent}%` : '—'],
          ['Service UUID', kd.bluetooth.profileUuid]
        ]) : '') +
        kvGroup('Parent Hardware Bus Chain', kd.parentChain.map((p, i) => [`Level ${i + 1} (${p.bus})`, `${p.name}\n${p.instanceId}`])) +
        kvGroup('Hardware IDs', kd.hardwareIds.map((h, i) => [`HWID #${i + 1}`, h])) +
        renderRegistrySection('Driver & PnP Registry Keys', kd.registryKeys || [], kd.instanceId);
      restoreInspectorScroll(inspKey);
      bindDriverConfigControls();
      bindDriverPowerControls(inspBody);
      document.getElementById('kdLocateBtn')?.addEventListener('click', () => locateOnMap(`drv:${kd.instanceId}`));
      document.getElementById('kdOpenSysBtn')?.addEventListener('click', () => postCmd('openFileLocation', { path: kd.driverBinaryPath }));
      document.getElementById('kdCopyIdBtn')?.addEventListener('click', () => navigator.clipboard?.writeText(kd.instanceId).then(() => showToast('Copied Instance ID.')).catch(() => {}));
      document.getElementById('kdCopyHwidBtn')?.addEventListener('click', () => navigator.clipboard?.writeText(kd.hardwareIds[0] || '').then(() => showToast('Copied Hardware ID.')).catch(() => {}));
      inspBody.querySelectorAll('[data-open-ep]').forEach(b => b.addEventListener('click', () => inspectReference('Endpoint', b.dataset.openEp)));
    }
    else if (refType === 'RouterBus') {
      const [pidStr, busId] = (refId || '').split('|');
      const router = (state.snapshot.virtualRouters || []).find(r => String(r.processId) === pidStr);
      const bus = router?.buses?.find(b => b.busId === busId);
      if (!router || !bus) return;
      inspKicker.textContent = `DSP ROUTER · ${bus.busId} (${bus.driverMode || 'DSP'})`;
      inspTitle.textContent = `${router.edition} · Bus ${bus.busId}`;
      const feeding = (router.strips || []).filter(st => (st.routedBuses || []).includes(bus.busId));
      const targetEp = state.snapshot.endpoints.find(e => e.id === bus.targetEndpointId);
      const targetKd = state.snapshot.kernelDevices.find(k => k.instanceId === bus.targetKernelDeviceId);
      const vmGraphNode = state.snapshot.graph?.nodes?.find(x => x.id === `vm:${router.processId}:${bus.busId}`);
      const feedingEps = feeding.map(st => state.snapshot.endpoints.find(e => e.id === st.sourceEndpointId)).filter(Boolean);
      const alignIds = [...new Set([...(targetEp ? [targetEp.id] : []), ...feedingEps.map(e => e.id)])];
      const tgtFmt = targetEp?.deviceFormat || targetEp?.mixFormat;
      const busSr = Number(bus.sampleRate || tgtFmt?.sampleRate || 0);
      const srOptions = [...new Set([44100, 48000, 88200, 96000, ...(targetEp?.supportedFormats || []).map(f => Number(f.sampleRate)).filter(Boolean)])].sort((a, b) => a - b);
      const stripSrRows = feedingEps.map(ep => {
        const srf = ep.deviceFormat?.sampleRate || ep.mixFormat?.sampleRate || 0;
        const mism = busSr > 0 && srf > 0 && srf !== busSr;
        return `<div class="kv-row" style="padding:2px 0"><span class="kv-k" style="font-size:10px">${esc(ep.friendlyName.replace(' (VB-Audio Voicemeeter VAIO)', ''))}</span><span class="kv-v mono" style="font-size:10px;color:${mism ? 'var(--warn)' : 'var(--capture)'}">${srf ? `${srf} Hz${mism ? ' ⚠' : ' ✓'}` : '—'}</span></div>`;
      }).join('');
      const srPanelHtml = `<div class="insp-group">
        <div class="insp-group-title" data-tip="Voicemeeter physical buses (A1–A5) follow their target Windows device's sample rate (or Voicemeeter's Preferred SR). Align all inputs & target to match for zero resampling.">Sample Rate &amp; Clock Sync</div>
        <div class="ctrl-block">
          <div class="ctrl-row" style="justify-content:space-between">
            <span style="font-size:11px;color:var(--text-dim)">Bus ${esc(bus.busId)} Current</span>
            <span class="mono" style="font-weight:700;color:var(--render)">${busSr ? `${busSr} Hz` : 'Stopped / Unknown'}</span>
          </div>
          ${stripSrRows}
          ${targetEp ? `<div class="ctrl-row" style="margin-top:6px">
            <label style="min-width:68px">Target SR</label>
            <select class="ctrl-select" id="vmTargetSrSel">
              ${srOptions.map(sr => `<option value="${sr}" ${(tgtFmt?.sampleRate === sr) ? 'selected' : ''}>${sr} Hz</option>`).join('')}
            </select>
            <button type="button" class="ctrl-btn" id="vmApplyTargetSrBtn">Apply</button>
          </div>` : ''}
          <div class="ctrl-row" style="margin-top:5px">
            <label style="min-width:68px" data-tip="Sets Voicemeeter's Preferred Main Sample Rate (Option.sr) and restarts engine.">VM Main SR</label>
            <div style="display:flex;gap:4px;flex-wrap:wrap">
              <button type="button" class="mini-btn ${busSr === 44100 ? 'active' : ''}" data-vm-sr="44100">44.1 kHz</button>
              <button type="button" class="mini-btn ${busSr === 48000 ? 'active' : ''}" data-vm-sr="48000">48 kHz</button>
              <button type="button" class="mini-btn ${busSr === 96000 ? 'active' : ''}" data-vm-sr="96000">96 kHz</button>
            </div>
          </div>
          ${alignIds.length > 0 ? `<div class="ctrl-row" style="margin-top:6px;flex-wrap:wrap;gap:4px">
            <button type="button" class="ctrl-btn" id="vmAlign441Btn" style="flex:1" data-tip="Set Target + all ${feedingEps.length} feeding input strip(s) to 44100 Hz together (zero resampling).">Align All → 44.1k</button>
            <button type="button" class="ctrl-btn" id="vmAlign48Btn" style="flex:1" data-tip="Set Target + all ${feedingEps.length} feeding input strip(s) to 48000 Hz together (best for Bluetooth A2DP / HDMI).">Align All → 48k</button>
          </div>` : ''}
          <div class="insp-note" style="margin-top:4px">Tip: Bluetooth headphones often stay at 48 kHz — use <strong>Align All → 48k</strong> to lock every Voicemeeter input strip to match Bus ${esc(bus.busId)}.</div>
        </div>
      </div>`;
      inspBody.innerHTML =
        `<div class="insp-action-bar">
          <button class="ctrl-btn" id="vmLocateBtn">Show on Map</button>
          ${targetEp ? `<button class="ctrl-btn" id="vmOpenEpBtn">Inspect Endpoint</button>` : ''}
          ${targetKd ? `<button class="ctrl-btn" id="vmOpenKdBtn">Inspect Driver</button>` : ''}
        </div>` +
        renderHealthSection(vmGraphNode?.healthIssues, vmGraphNode?.healthLevel) +
        srPanelHtml +
        `<div class="insp-group">
          <div class="insp-group-title" data-tip="Control Voicemeeter DSP Bus gain, mute, and input strip routing live via VoicemeeterRemote64.dll.">Live Voicemeeter DSP Bus Console</div>
          <div class="vm-console">
            <div class="vm-bus-hero">
              <div class="vm-bus-hero-top">
                <div class="vm-bus-badge">BUS <span class="vmb-pill">${esc(bus.busId)}</span> <span style="font-weight:400;color:var(--text-dim);font-size:10.5px">${esc(bus.kind || 'Output')}</span></div>
                <span class="vm-db-pill" id="vmBusGainVal">${Number(bus.gainDb) > 0 ? '+' : ''}${bus.gainDb} dB</span>
              </div>
              <div class="vm-bus-slider-row">
                <input type="range" class="ctrl-slider" id="vmBusGainSlider" min="-60" max="12" step="0.5" value="${bus.gainDb}" style="flex:1" />
                <button class="vm-btn ${bus.isMuted ? 'danger-on' : ''}" id="vmBusMuteBtn" style="min-width:64px" data-tip="Mute or unmute Bus ${esc(bus.busId)}.">${bus.isMuted ? 'Muted' : 'Mute'}</button>
              </div>
            </div>

            ${feeding.length ? `<div class="vm-strips-list">${feeding.map(st => `
              <div class="vm-strip-card ${st.isMuted ? 'muted' : ''}">
                <div class="vm-strip-head">
                  <span class="vm-strip-name" title="${esc(st.name)}">${esc(st.name)}</span>
                  <span class="vm-strip-db">${Number(st.gainDb) > 0 ? '+' : ''}${st.gainDb} dB</span>
                  <button class="vm-route-pill" data-vm-param="Strip[${st.index}].${bus.busId}" data-vm-val="0" title="Remove this strip from Bus ${esc(bus.busId)}">${esc(bus.busId)} ×</button>
                </div>
                <div class="vm-strip-btns">
                  <button class="vm-btn ${st.isMuted ? 'danger-on' : ''}" data-vm-param="Strip[${st.index}].Mute" data-vm-val="${st.isMuted ? 0 : 1}" data-tip="Mute or unmute ${esc(st.name)}.">${st.isMuted ? 'Unmute' : 'Mute'}</button>
                  <button class="vm-btn ${st.isSolo ? 'is-on' : ''}" data-vm-param="Strip[${st.index}].Solo" data-vm-val="${st.isSolo ? 0 : 1}" data-tip="Toggle Solo on ${esc(st.name)}.">${st.isSolo ? 'Solo ON' : 'Solo'}</button>
                  <button class="vm-btn ${st.isMono ? 'is-on' : ''}" data-vm-param="Strip[${st.index}].Mono" data-vm-val="${st.isMono ? 0 : 1}" data-tip="Toggle Mono sum on ${esc(st.name)}.">${st.isMono ? 'Mono ON' : 'Mono'}</button>
                  <button class="vm-btn ${(st.comp || 0) > 0 ? 'is-on' : ''}" data-vm-param="Strip[${st.index}].Comp" data-vm-val="${(st.comp || 0) > 0 ? 0 : 2}" data-tip="Toggle Compressor on ${esc(st.name)} (currently ${st.comp || 0}).">Comp${(st.comp || 0) > 0 ? ` ${st.comp}` : ''}</button>
                  <button class="vm-btn ${(st.gate || 0) > 0 ? 'is-on' : ''}" data-vm-param="Strip[${st.index}].Gate" data-vm-val="${(st.gate || 0) > 0 ? 0 : 2}" data-tip="Toggle Noise Gate on ${esc(st.name)} (currently ${st.gate || 0}).">Gate${(st.gate || 0) > 0 ? ` ${st.gate}` : ''}</button>
                </div>
              </div>
            `).join('')}</div>` : ''}

            <div class="vm-footer-box">
              <div class="vm-footer-row">
                <button class="vm-btn ${bus.isEqOn ? 'is-on' : ''}" data-vm-param="Bus[${bus.index}].EQ.on" data-vm-val="${bus.isEqOn ? 0 : 1}" data-tip="Toggle Bus EQ.">EQ ${bus.isEqOn ? 'ON' : 'OFF'}</button>
                <button class="vm-btn ${bus.isMono ? 'is-on' : ''}" data-vm-param="Bus[${bus.index}].Mono" data-vm-val="${bus.isMono ? 0 : 1}" data-tip="Toggle Mono sum on Bus ${esc(bus.busId)}.">Mono ${bus.isMono ? 'ON' : 'OFF'}</button>
              </div>
              <div class="vm-seg">
                <button class="vm-btn ${(bus.busMode || 'normal') === 'normal' ? 'is-on' : ''}" data-vm-param="Bus[${bus.index}].Mode.normal" data-vm-val="1" data-tip="Normal Stereo mode.">Normal</button>
                <button class="vm-btn ${bus.busMode === 'Amix' ? 'is-on' : ''}" data-vm-param="Bus[${bus.index}].Mode.Amix" data-vm-val="1" data-tip="Mix Down A mode.">Mix A</button>
                <button class="vm-btn ${bus.busMode === 'Bmix' ? 'is-on' : ''}" data-vm-param="Bus[${bus.index}].Mode.Bmix" data-vm-val="1" data-tip="Mix Down B mode.">Mix B</button>
              </div>
              <button class="vm-restart-btn" data-vm-param="Command.Restart" data-vm-val="1" data-tip="Restart Voicemeeter's audio engine if a device stalls.">↻ Restart Voicemeeter Audio Engine</button>
            </div>
          </div>
        </div>` +
        kvGroup('Voicemeeter DSP Output Bus', [
          ['Router Process', `${router.edition} (PID ${router.processId})`],
          ['Executable', router.exePath],
          ['Bus Output', `${bus.busId} (${bus.kind})`],
          ['Assigned Device', bus.deviceName],
          ['Driver Mode', bus.driverMode],
          ['Sample Rate', bus.sampleRate ? `${bus.sampleRate} Hz` : ''],
          ['Bus Gain / Mute', `${bus.gainDb} dB · ${bus.isMuted ? 'MUTED' : 'Active'}`],
          ['Hardware ID', bus.hardwareId],
          ['Target Endpoint', targetEp?.friendlyName],
          ['Target Kernel Driver', targetKd ? `${targetKd.friendlyName} (${targetKd.serviceName})` : '']
        ]) +
        kvGroup('Routed Input Strips Feeding This Bus', feeding.map(st => [
          `Strip ${st.index + 1}: ${st.name}`,
          `${st.kind} · ${st.gainDb} dB · ${st.isMuted ? 'MUTED' : 'Active'} → [${st.routedBuses.join(', ')}]`
        ]));
      restoreInspectorScroll(inspKey);
      document.getElementById('vmLocateBtn')?.addEventListener('click', () => locateOnMap(`vm:${router.processId}:${bus.busId}`));
      document.getElementById('vmOpenEpBtn')?.addEventListener('click', () => { if (targetEp) inspectReference('Endpoint', targetEp.id); });
      document.getElementById('vmOpenKdBtn')?.addEventListener('click', () => { if (targetKd) inspectReference('KernelDevice', targetKd.instanceId); });
      document.getElementById('vmApplyTargetSrBtn')?.addEventListener('click', () => {
        if (!targetEp) return;
        const sr = Number(document.getElementById('vmTargetSrSel')?.value || 48000);
        const bits = tgtFmt?.bitsPerSample || 24;
        const ch = tgtFmt?.channels || 2;
        const isFloat = !!tgtFmt?.isFloat;
        postCmd('setEndpointFormat', { endpointId: targetEp.id, sampleRate: sr, bitsPerSample: bits, channels: ch, isFloat });
      });
      inspBody.querySelectorAll('[data-vm-sr]').forEach(btn => {
        btn.addEventListener('click', () => {
          const sr = Number(btn.dataset.vmSr);
          postCmd('setVmParam', { paramName: 'Option.sr', value: sr });
          setTimeout(() => postCmd('setVmParam', { paramName: 'Command.Restart', value: 1 }), 200);
          showToast(`Voicemeeter Preferred SR → ${sr} Hz (restarting engine).`);
        });
      });
      document.getElementById('vmAlign441Btn')?.addEventListener('click', () => {
        postCmd('bulkConfigureEndpoints', { endpointIds: alignIds, sampleRate: 44100 });
        showToast(`Aligning ${alignIds.length} endpoint(s) → 44100 Hz...`);
      });
      document.getElementById('vmAlign48Btn')?.addEventListener('click', () => {
        postCmd('bulkConfigureEndpoints', { endpointIds: alignIds, sampleRate: 48000 });
        showToast(`Aligning ${alignIds.length} endpoint(s) → 48000 Hz...`);
      });

      const bsl = document.getElementById('vmBusGainSlider');
      if (bsl) {
        bsl.addEventListener('input', () => {
          document.getElementById('vmBusGainVal').textContent = `${Number(bsl.value) > 0 ? '+' : ''}${bsl.value} dB`;
        });
        bsl.addEventListener('change', () => {
          postCmd('setVmParam', { paramName: `Bus[${bus.index}].Gain`, value: Number(bsl.value) });
        });
      }
      document.getElementById('vmBusMuteBtn')?.addEventListener('click', () => {
        postCmd('setVmParam', { paramName: `Bus[${bus.index}].Mute`, value: bus.isMuted ? 0 : 1 });
      });
      inspBody.querySelectorAll('[data-vm-param]').forEach(btn => {
        btn.addEventListener('click', () => {
          postCmd('setVmParam', { paramName: btn.dataset.vmParam, value: Number(btn.dataset.vmVal) });
        });
      });
    }
    else if (refType === 'KsTopology') {
      const ep = state.snapshot.endpoints.find(e => e.id === refId);
      if (!ep) return;
      const topo = ep.topology || {};
      const parts = topo.nodes || [];
      const edges = topo.edges || [];
      const jacks = topo.jacks || [];
      const drv = state.snapshot.kernelDevices.find(k => k.instanceId.toUpperCase() === (topo.hardwareDeviceId || '').toUpperCase());
      const ksGraphNode = state.snapshot.graph?.nodes?.find(x => x.id === `ks:${ep.id}`);
      inspKicker.textContent = `KS TOPOLOGY · ${ep.dataFlow.toUpperCase()} · ${ep.state.toUpperCase()}`;
      inspTitle.textContent = ep.friendlyName;

      // Build ordered signal flow summary from real topology edges
      const partByGid = new Map(parts.map(p => [p.globalId, p]));
      const orderedNames = [];
      const seenOrd = new Set();
      if (edges.length > 0) {
        const hasIncoming = new Set(edges.map(e => e.toGlobalId));
        let startIds = edges.map(e => e.fromGlobalId).filter(id => !hasIncoming.has(id));
        if (!startIds.length) startIds = [edges[0].fromGlobalId];
        const q = [startIds[0]];
        while (q.length && orderedNames.length < 16) {
          const cur = q.shift();
          if (!cur || seenOrd.has(cur)) continue;
          seenOrd.add(cur);
          const p = partByGid.get(cur);
          if (p) orderedNames.push(p.partType === 'Subunit' ? p.subTypeName : (p.name || p.connectorType || 'Pin'));
          for (const ed of edges) {
            if (ed.fromGlobalId === cur && !seenOrd.has(ed.toGlobalId)) q.push(ed.toGlobalId);
          }
        }
      }
      const volSubunits = parts.filter(p => p.hardwareVolumeDb !== undefined && p.hardwareVolumeDb !== null);
      const muteSubunits = parts.filter(p => p.hardwareMuted !== undefined && p.hardwareMuted !== null);

      inspBody.innerHTML =
        `<div class="insp-action-bar">
          <button type="button" class="ctrl-btn" id="ksLocateBtn">Show on Map</button>
          <button type="button" class="ctrl-btn" id="ksOpenEpBtn">Inspect Endpoint</button>
          ${drv ? `<button type="button" class="ctrl-btn" id="ksOpenDrvBtn">Inspect Driver</button>` : ''}
        </div>` +
        renderHealthSection(ksGraphNode?.healthIssues, ksGraphNode?.healthLevel) +
        (orderedNames.length ? `<div class="insp-group">
          <div class="insp-group-title">Signal Path (${orderedNames.length} hops · ${edges.length} edges)</div>
          <div class="ctrl-block"><div class="ks-flow-chain">${orderedNames.map((nm, i) => `<span class="tag ${i === 0 || i === orderedNames.length - 1 ? 'render' : 'virtual'}">${esc(nm)}</span>${i < orderedNames.length - 1 ? '<span class="dim">→</span>' : ''}`).join('')}</div></div>
        </div>` : '') +
        ((volSubunits.length || muteSubunits.length) ? `<div class="insp-group">
          <div class="insp-group-title">Hardware KS Subunit Controls</div>
          <div class="ctrl-block" style="gap:7px">
            ${volSubunits.map(s => {
              const mn = s.hardwareVolumeMinDb ?? -60;
              const mx = s.hardwareVolumeMaxDb ?? 20;
              const stp = s.hardwareVolumeStepDb || 0.5;
              const chNote = s.hardwareVolumeChannelCount > 1 ? ` (${s.hardwareVolumeChannelCount}ch)` : '';
              return `<div style="display:flex;flex-direction:column;gap:3px">
                <div style="display:flex;justify-content:space-between;font-size:11px">
                  <span><strong>${esc(s.name || s.subTypeName)}</strong><span class="dim">${esc(chNote)}</span></span>
                  <span class="mono" data-ks-vol-lbl="${s.localId}">${s.hardwareVolumeDb > 0 ? '+' : ''}${Number(s.hardwareVolumeDb).toFixed(1)} dB</span>
                </div>
                <input type="range" class="ctrl-slider" data-ks-vol-lid="${s.localId}" min="${mn}" max="${mx}" step="${stp}" value="${s.hardwareVolumeDb}" />
              </div>`;
            }).join('')}
            ${muteSubunits.length ? `<div class="ctrl-btn-row">${muteSubunits.map(s => `<button type="button" class="ctrl-btn ${s.hardwareMuted ? 'danger active' : ''}" data-ks-mute-lid="${s.localId}" data-cur="${s.hardwareMuted ? 1 : 0}">${esc(s.name || s.subTypeName)}: ${s.hardwareMuted ? 'MUTED' : 'Unmuted'}</button>`).join('')}</div>` : ''}
          </div>
        </div>` : '') +
        (jacks.length ? `<div class="insp-group">
          <div class="insp-group-title">Physical Jacks (${jacks.length})</div>
          <div class="ctrl-block" style="gap:6px">
            ${jacks.map((j, idx) => `<div class="apo-stage-row">
              ${j.colorHex ? `<span class="swatch" style="background:${esc(j.colorHex)};margin:0"></span>` : `<span class="swatch" style="background:#334155;margin:0"></span>`}
              <div style="flex:1;min-width:0">
                <div style="font-size:11.5px;font-weight:600">${esc(j.connectionType)} · ${esc(j.geoLocation)}</div>
                <div class="mono dim" style="font-size:9.5px">${esc(j.portConnection)}${j.jackCapabilitiesText ? ` · ${esc(j.jackCapabilitiesText)}` : ''}</div>
              </div>
              <span class="tag ${j.isConnected ? 'capture' : 'warn'}">${j.isConnected ? 'Plugged' : 'Unplugged'}</span>
            </div>`).join('')}
          </div>
        </div>` : '') +
        kvGroup('Topology Identity', [
          ['Endpoint', ep.friendlyName],
          ['Hardware Device ID', topo.hardwareDeviceId || '—'],
          ['Endpoint Connector', `${topo.endpointConnectorType || '—'} (${topo.endpointConnectorDataFlow || ep.dataFlow})`],
          ['KS Summary', topo.ksNodeSummary || '—'],
          ['Total Parts / Edges', `${parts.length} parts · ${edges.length} edges${topo.isTruncated ? ' (TRUNCATED)' : ''}`]
        ]) +
        (parts.length ? `<div class="insp-group">
          <div class="insp-group-title">All KS Parts (${parts.length})</div>
          <div class="ctrl-block" style="gap:4px">
            ${parts.map((p, i) => {
              const noIface = p.partType === 'Subunit' && (!p.controlInterfaces || p.controlInterfaces.length === 0);
              return `<div class="kv-row" style="padding:3px 0">
                <span class="kv-k" style="font-size:10px">#${i + 1} ${esc(p.partType)} · ${esc(p.subTypeName)}</span>
                <span class="kv-v" style="font-size:10px">${esc(p.name || p.connectorType || '')}${noIface ? ' <span class="tag">read-only</span>' : ''}${p.controlInterfaces?.length ? `<div class="mono dim">${esc(p.controlInterfaces.join(', '))}</div>` : ''}</span>
              </div>`;
            }).join('')}
          </div>
        </div>` : '');
      restoreInspectorScroll(inspKey);
      document.getElementById('ksLocateBtn')?.addEventListener('click', () => locateOnMap(`ks:${ep.id}`));
      document.getElementById('ksOpenEpBtn')?.addEventListener('click', () => inspectReference('Endpoint', ep.id));
      document.getElementById('ksOpenDrvBtn')?.addEventListener('click', () => { if (drv) inspectReference('KernelDevice', drv.instanceId); });
      inspBody.querySelectorAll('[data-ks-vol-lid]').forEach(sl => {
        sl.addEventListener('input', () => {
          const lbl = inspBody.querySelector(`[data-ks-vol-lbl="${sl.dataset.ksVolLid}"]`);
          const v = Number(sl.value);
          if (lbl) lbl.textContent = `${v > 0 ? '+' : ''}${v.toFixed(1)} dB`;
        });
        sl.addEventListener('change', () => {
          postCmd('setKsSubunitVolume', { endpointId: ep.id, localId: Number(sl.dataset.ksVolLid), levelDb: Number(sl.value) });
        });
      });
      inspBody.querySelectorAll('[data-ks-mute-lid]').forEach(btn => {
        btn.addEventListener('click', () => {
          postCmd('setKsSubunitMute', { endpointId: ep.id, localId: Number(btn.dataset.ksMuteLid), muted: btn.dataset.cur !== '1' });
        });
      });
    }
    else if (refType === 'ApoPipeline') {
      const ep = state.snapshot.endpoints.find(e => e.id === refId);
      if (!ep) return;
      const pipe = ep.apoPipeline || {};
      const stages = pipe.stages || [];
      const bypassed = ep.disableSysFx === true;
      inspKicker.textContent = `APO PIPELINE · ${ep.dataFlow.toUpperCase()} · ${bypassed ? 'BYPASSED' : (ep.state === 'Active' ? 'ACTIVE' : ep.state.toUpperCase())}`;
      inspTitle.textContent = ep.friendlyName;
      const stagesHtml = stages.length
        ? stages.map((st, i) => `
          <div class="apo-stage-row">
            <span class="tag virtual">${esc(st.stage)}</span>
            <div style="flex:1;min-width:0">
              <div style="font-weight:600;font-size:11.5px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap">${esc(st.apo?.friendlyName || st.apo?.clsid || 'APO')}</div>
              <div class="mono dim" style="font-size:9.5px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap">${esc(st.apo?.companyName || '')}${st.apo?.fileVersion ? ` · v${esc(st.apo.fileVersion)}` : ''}</div>
            </div>
            <button type="button" class="mini-btn" data-open-apo="${esc(st.apo?.clsid || '')}">Inspect</button>
          </div>`).join('')
        : (ep.hasVoiceClarityApo
            ? `<div class="insp-note">Windows 11 Voice Clarity APO property is registered on this endpoint (no classic SFX/MFX/EFX entries).</div>`
            : `<div class="insp-note">No APO stages registered on this endpoint.</div>`);
      inspBody.innerHTML =
        `<div class="insp-action-bar">
          <button type="button" class="ctrl-btn" id="apLocateBtn">Show on Map</button>
          <button type="button" class="ctrl-btn" id="apOpenEpBtn">Inspect Endpoint</button>
          ${ep.state === 'Active' ? `<button type="button" class="ctrl-btn ${bypassed ? 'active' : 'danger'}" id="apToggleFxBtn">${bypassed ? 'Enable FX' : 'Bypass FX'}</button>` : ''}
        </div>` +
        `<div class="insp-group">
          <div class="insp-group-title">Ordered APO Pipeline (${stages.length} stage${stages.length === 1 ? '' : 's'}${ep.hasVoiceClarityApo ? ' + Voice Clarity' : ''})</div>
          <div class="ctrl-block" style="gap:5px">${stagesHtml}</div>
        </div>` +
        kvGroup('Pipeline Flags & Processing Modes', [
          ['Endpoint', ep.friendlyName],
          ['Endpoint State', ep.state],
          ['Disable_SysFx', bypassed ? 'Bypassed (1)' : 'Enabled (0)'],
          ['Voice Clarity APO', ep.hasVoiceClarityApo ? 'Present' : 'No'],
          ['Offload APOs', ep.hasOffloadApos ? 'Present' : 'No'],
          ['Composite APOs', ep.hasCompositeApos ? 'Present' : 'No'],
          ['Processing Modes', (pipe.processingModes || []).join(', ') || 'Default'],
          ['UI CLSID', pipe.uiClsid || '—'],
          ['UI DLL', pipe.uiDllPath || '—']
        ]);
      restoreInspectorScroll(inspKey);
      document.getElementById('apLocateBtn')?.addEventListener('click', () => locateOnMap(`apo:${ep.id}`));
      document.getElementById('apOpenEpBtn')?.addEventListener('click', () => inspectReference('Endpoint', ep.id));
      document.getElementById('apToggleFxBtn')?.addEventListener('click', () => {
        postCmd('setSysFxEnabled', { endpointId: ep.id, enabled: bypassed });
      });
      inspBody.querySelectorAll('[data-open-apo]').forEach(b => b.addEventListener('click', () => {
        if (b.dataset.openApo) inspectReference('Apo', b.dataset.openApo);
      }));
    }
    else if (refType === 'Apo') {
      const a = state.snapshot.registeredApos.find(x => x.clsid.toUpperCase() === (refId || '').toUpperCase());
      if (!a) return;
      inspKicker.textContent = 'REGISTERED AUDIO PROCESSING OBJECT (APO)';
      inspTitle.textContent = a.friendlyName || a.clsid;
      const boundEps = state.snapshot.endpoints.filter(ep => (ep.apoPipeline?.stages || []).some(st => st.apo.clsid.toUpperCase() === a.clsid.toUpperCase()));
      inspBody.innerHTML =
        (boundEps.length ? `<div class="insp-group"><div class="insp-group-title">Bound Endpoints (${boundEps.length})</div><div class="ctrl-block"><div class="ctrl-btn-row">${boundEps.map(ep => `<button class="ctrl-btn" data-open-ep="${esc(ep.id)}">${esc(ep.friendlyName)} (${esc(ep.dataFlow)})</button>`).join('')}</div></div></div>` : '') +
        kvGroup('APO Identity & Limits', [
          ['Friendly Name', a.friendlyName],
          ['CLSID', a.clsid],
          ['COM Class Name', a.clsidName],
          ['Company / Copyright', a.companyName || a.copyright],
          ['File Version', a.fileVersion],
          ['APO Version', a.version],
          ['Flags', a.flagsText],
          ['DLL Path', a.dllPath],
          ['Input Connections', `${a.minInputConnections} .. ${a.maxInputConnections}`],
          ['Output Connections', `${a.minOutputConnections} .. ${a.maxOutputConnections}`],
          ['Max Instances', String(a.maxInstances)]
        ]) +
        renderRegistrySection('APO COM & Registration Keys', a.registryKeys || [], a.clsid);
      restoreInspectorScroll(inspKey);
      inspBody.querySelectorAll('[data-open-ep]').forEach(b => b.addEventListener('click', () => inspectReference('Endpoint', b.dataset.openEp)));
    }
    else if (refType === 'WasapiHub') {
      const [flow, epId] = (refId || '').split('|');
      const hubNode = state.snapshot.graph.nodes.find(n => n.id === `wasapi:${flow}:${epId}`);
      const ep = state.snapshot.endpoints.find(e => e.id === epId);
      if (!hubNode) return;
      const m = hubNode.metrics || {};
      const attached = (m.AttachedApps || '').split('|').filter(Boolean);
      inspKicker.textContent = `WASAPI HUB · ${(flow || '').toUpperCase()} · ${(m.ModeShort || 'SHR')}`;
      inspTitle.textContent = ep?.friendlyName || hubNode.title;
      inspBody.innerHTML =
        `<div class="insp-action-bar">
          <button class="ctrl-btn" id="whLocateBtn">Show on Map</button>
          ${ep ? `<button class="ctrl-btn active" id="whOpenEpBtn">Inspect Endpoint</button>` : ''}
        </div>` +
        kvGroup('WASAPI Transport Hub', [
          ['Primary API', m.PrimaryAPI || 'WASAPI (AudioSes.dll)'],
          ['Transport Mode', m.Mode || 'Shared'],
          ['Flow', flow || hubNode.flow],
          ['Mix Format', ep?.mixFormat?.summary || m.MixFmt || '—'],
          ['Engine Period', m.Period || '—'],
          ['Apps Attached', `${m.AppCount || attached.length} (${m.LiveCount || 0} live)`],
          ['Live Peak', formatDbfs(hubNode.peakLevel || 0)],
          ['Loaded Legacy DLLs', m.LoadedDLLs || 'None']
        ]) +
        kvGroup(`Attached Applications (${attached.length})`, attached.map((a, i) => [`Session #${i + 1}`, a]));
      restoreInspectorScroll(inspKey);
      document.getElementById('whLocateBtn')?.addEventListener('click', () => locateOnMap(hubNode.id));
      document.getElementById('whOpenEpBtn')?.addEventListener('click', () => { if (ep) inspectReference('Endpoint', ep.id); });
    }
    else if (refType === 'WaveOut' || refType === 'WaveIn') {
      const list = refType === 'WaveOut' ? state.snapshot.legacyApis.waveOutDevices : state.snapshot.legacyApis.waveInDevices;
      const w = list.find(x => String(x.deviceId) === String(refId));
      if (!w) return;
      const mapEp = state.snapshot.endpoints.find(e => e.id === w.mappedEndpointId);
      inspKicker.textContent = `MME ${w.direction.toUpperCase()} · DEVICE #${w.deviceId}`;
      inspTitle.textContent = w.name;
      inspBody.innerHTML =
        `<div class="insp-action-bar">
          <button class="ctrl-btn" id="legLocateBtn">Show on Routing Map</button>
          ${mapEp ? `<button class="ctrl-btn" id="legOpenEpBtn">Inspect Endpoint</button>` : ''}
        </div>` +
        kvGroup('MME (winmm.dll) Device Details', [
          ['Direction', w.direction],
          ['Device ID', String(w.deviceId)],
          ['Name (32-char limit)', w.name],
          ['Channels', String(w.channels)],
          ['Formats', w.formatsSummary],
          ['Support Flags', w.supportSummary],
          ['Driver Version', w.driverVersion],
          ['Manufacturer / Product', `${w.manufacturerId} / ${w.productId}`],
          ['Mapped WASAPI Endpoint', mapEp?.friendlyName || w.mappedEndpointId || 'Unmapped']
        ]);
      restoreInspectorScroll(inspKey);
      document.getElementById('legLocateBtn')?.addEventListener('click', () => locateOnMap(`${w.direction === 'WaveOut' ? 'mme:out:' : 'mme:in:'}${w.deviceId}`));
      document.getElementById('legOpenEpBtn')?.addEventListener('click', () => { if (mapEp) inspectReference('Endpoint', mapEp.id); });
    }
    else if (refType === 'DirectSound') {
      const allDs = [...state.snapshot.legacyApis.directSoundRender, ...state.snapshot.legacyApis.directSoundCapture];
      const d = allDs.find(x => x.guid === refId);
      if (!d) return;
      const mapEp = state.snapshot.endpoints.find(e => e.id === d.mappedEndpointId);
      inspKicker.textContent = `DIRECTSOUND ${d.direction.toUpperCase()}`;
      inspTitle.textContent = d.description;
      inspBody.innerHTML =
        `<div class="insp-action-bar">
          <button class="ctrl-btn" id="legLocateBtn">Show on Routing Map</button>
          ${mapEp ? `<button class="ctrl-btn" id="legOpenEpBtn">Inspect Endpoint</button>` : ''}
        </div>` +
        kvGroup('DirectSound Device Details', [
          ['Direction', d.direction],
          ['Description', d.description],
          ['GUID', d.guid],
          ['Module', d.module],
          ['Mapped WASAPI Endpoint', mapEp?.friendlyName || d.mappedEndpointId || 'Unmapped']
        ]);
      restoreInspectorScroll(inspKey);
      document.getElementById('legLocateBtn')?.addEventListener('click', () => locateOnMap(`${d.direction === 'Render' ? 'ds:out:' : 'ds:in:'}${d.guid}`));
      document.getElementById('legOpenEpBtn')?.addEventListener('click', () => { if (mapEp) inspectReference('Endpoint', mapEp.id); });
    }
    else if (refType === 'Asio') {
      const a = state.snapshot.legacyApis.asioDrivers.find(x => x.name === refId);
      if (!a) return;
      const relEps = (a.relatedEndpointIds || []).map(id => state.snapshot.endpoints.find(e => e.id === id)?.friendlyName || id);
      const inChs = a.inputChannelNames || [];
      const outChs = a.outputChannelNames || [];
      inspKicker.textContent = 'ASIO LOW-LATENCY DRIVER (IASIO PROBED)';
      inspTitle.textContent = a.name;
      const isInsertDrv = /insert/i.test(a.name || '');
      const bufMsTxt = (a.sampleRate > 0 && a.bufferSize > 0) ? `${(a.bufferSize * 1000 / a.sampleRate).toFixed(1)} ms` : '—';
      const inLatTxt = a.inputLatencyFrames > 0 ? `${a.inputLatencyFrames} f${a.sampleRate > 0 ? ` (${(a.inputLatencyFrames * 1000 / a.sampleRate).toFixed(1)} ms)` : ''}` : '—';
      const outLatTxt = a.outputLatencyFrames > 0 ? `${a.outputLatencyFrames} f${a.sampleRate > 0 ? ` (${(a.outputLatencyFrames * 1000 / a.sampleRate).toFixed(1)} ms)` : ''}` : '—';
      inspBody.innerHTML =
        `<div class="insp-action-bar">
          <button class="ctrl-btn" id="legLocateBtn">Show on Map</button>
          <button class="ctrl-btn" id="asioReprobeBtn">↻ Re-Probe</button>
          ${a.dllPath ? `<button class="ctrl-btn" id="asioOpenDirBtn">DLL Folder</button>` : ''}
          <button class="ctrl-btn" id="asioCopyClsidBtn">Copy CLSID</button>
        </div>` +
        (a.probeError ? `<div class="insp-note" style="margin:6px 0"><strong>IASIO Probe Failed:</strong> ${esc(a.probeError)}</div>` : '') +
        (isInsertDrv ? `<div class="insp-note" style="margin:6px 0"><strong>Native IASIO Insert Mode (like Cantabile):</strong> Wire a VST plugin's <strong>Input</strong> AND <strong>Output</strong> to the <em>same</em> <strong>${esc(a.name)}</strong> strip pair (e.g. <code>#1-2 IN#1 Left / Right</code>), then enable <strong>PATCH INSERT</strong> (or click the strip's <strong>i</strong> button) inside Voicemeeter.</div>` : '') +
        kvGroup('ASIO Registration & Live IASIO Probe', [
          ['Name', a.name],
          ['Description', a.description],
          ['Bitness', a.bitness || 'x64'],
          ['DLL Present', a.driverExists === false ? 'NO (Missing)' : 'YES'],
          ['Channels', `${a.inputChannels || inChs.length} In / ${a.outputChannels || outChs.length} Out`],
          ['Sample Type', a.sampleTypeName || '—'],
          ['Sample Rate / Buffer', `${a.sampleRate ? `${a.sampleRate} Hz` : '—'} / ${a.bufferSize ? `${a.bufferSize} smp (${bufMsTxt})` : '—'}`],
          ['Buffer Range', (a.minBuffer || a.maxBuffer) ? `${a.minBuffer}–${a.maxBuffer} smp` : '—'],
          ['Driver Latencies (In / Out)', `${inLatTxt} / ${outLatTxt}`],
          ['Paired Output (Render)', a.mappedEndpointId ? (state.snapshot.endpoints.find(e => e.id === a.mappedEndpointId)?.friendlyName || a.mappedEndpointId) : 'Internal / Insert only'],
          ['Paired Input (Capture)', a.mappedCaptureEndpointId ? (state.snapshot.endpoints.find(e => e.id === a.mappedCaptureEndpointId)?.friendlyName || a.mappedCaptureEndpointId) : 'Internal / Insert only'],
          ['CLSID', a.clsid],
          ['Company', a.companyName],
          ['File Version', a.fileVersion],
          ['InprocServer32 DLL', a.dllPath]
        ]) +
        (inChs.length ? kvGroup(`Input Channels (${inChs.length})`, inChs.map((c, i) => [`IN ${i + 1}`, c])) : '') +
        (outChs.length ? kvGroup(`Output Channels (${outChs.length})`, outChs.map((c, i) => [`OUT ${i + 1}`, c])) : '') +
        kvGroup('Related Endpoints', relEps.map((n, i) => [`Endpoint #${i + 1}`, n])) +
        kvGroup('Related Kernel Drivers', (a.relatedKernelDeviceIds || []).map((id, i) => [`Driver #${i + 1}`, id]));
      restoreInspectorScroll(inspKey);
      document.getElementById('legLocateBtn')?.addEventListener('click', () => locateOnMap(`asio:${a.name}`));
      document.getElementById('asioReprobeBtn')?.addEventListener('click', () => postCmd('reprobeAsio'));
      document.getElementById('asioOpenDirBtn')?.addEventListener('click', () => postCmd('openFileLocation', { path: a.dllPath }));
      document.getElementById('asioCopyClsidBtn')?.addEventListener('click', () => {
        navigator.clipboard?.writeText(a.clsid || '').then(() => showToast('Copied CLSID.')).catch(() => {});
      });
    }
    else if (refType === 'Midi') {
      const [dir, idStr] = (refId || '').split(':');
      const list = dir === 'MidiOut' ? state.snapshot.legacyApis.midiOutDevices : state.snapshot.legacyApis.midiInDevices;
      const m = list.find(x => String(x.deviceId) === idStr);
      if (!m) return;
      inspKicker.textContent = `${m.direction.toUpperCase()} PORT #${m.deviceId}`;
      inspTitle.textContent = m.name;
      inspBody.innerHTML =
        `<div class="insp-action-bar"><button class="ctrl-btn" id="legLocateBtn">Show on Routing Map</button></div>` +
        kvGroup('MIDI Port Details', [
          ['Direction', m.direction],
          ['Device ID', String(m.deviceId)],
          ['Name', m.name],
          ['Technology', m.technology],
          ['Voices / Notes', m.voices || m.notes ? `${m.voices} / ${m.notes}` : ''],
          ['Channel Mask', m.channelMask ? `0x${m.channelMask.toString(16).toUpperCase()}` : ''],
          ['Driver Version', m.driverVersion],
          ['Manufacturer / Product', `${m.manufacturerId} / ${m.productId}`],
          ['Mapped PnP ID', m.mappedPnpId]
        ]);
      restoreInspectorScroll(inspKey);
      document.getElementById('legLocateBtn')?.addEventListener('click', () => locateOnMap(`midi:${m.direction}:${m.deviceId}`));
    }
    else if (refType === 'Mixer') {
      const mx = state.snapshot.legacyApis.mixerDevices.find(x => String(x.deviceId) === String(refId));
      if (!mx) return;
      const mapEp = state.snapshot.endpoints.find(e => e.id === mx.mappedEndpointId);
      inspKicker.textContent = `MME MIXER #${mx.deviceId}`;
      inspTitle.textContent = mx.name;
      inspBody.innerHTML =
        (mapEp ? `<div class="insp-action-bar"><button class="ctrl-btn" id="legOpenEpBtn">Inspect Endpoint</button></div>` : '') +
        kvGroup('Mixer Details', [
          ['Device ID', String(mx.deviceId)],
          ['Name', mx.name],
          ['Destinations', String(mx.destinations)],
          ['Driver Version', mx.driverVersion],
          ['Manufacturer / Product', `${mx.manufacturerId} / ${mx.productId}`],
          ['Mapped Endpoint', mapEp?.friendlyName || mx.mappedEndpointId || 'Unmapped']
        ]);
      restoreInspectorScroll(inspKey);
      document.getElementById('legOpenEpBtn')?.addEventListener('click', () => { if (mapEp) inspectReference('Endpoint', mapEp.id); });
    }
    else if (refType === 'AudioService') {
      const sv = state.snapshot.audioServices.find(x => `${x.name}:${x.processId}` === refId);
      if (!sv) return;
      inspKicker.textContent = `AUDIO SERVICE · ${sv.status.toUpperCase()}`;
      inspTitle.textContent = sv.name;
      inspBody.innerHTML =
        kvGroup('Service / Process Details', [
          ['Name', sv.name],
          ['Display Name', sv.displayName],
          ['Status', sv.status],
          ['Start Type', sv.startType],
          ['Process ID', sv.processId ? String(sv.processId) : ''],
          ['Process Name', sv.processName],
          ['Working Set', sv.workingSetMb > 0 ? `${sv.workingSetMb} MB` : ''],
          ['Threads', sv.threadCount ? String(sv.threadCount) : ''],
          ['Binary Path', sv.binaryPath]
        ]) +
        kvGroup(`Loaded Audio DLLs (${(sv.loadedAudioDlls || []).length})`, (sv.loadedAudioDlls || []).map((d, i) => [`DLL #${i + 1}`, d]));
      restoreInspectorScroll(inspKey);
    }
    else if (refType === 'PluginNode') {
      const pn = (state.snapshot.plugins?.nodes || []).find(x => x.id === refId);
      if (!pn) return;
      inspKicker.textContent = `PLUGIN NODE · ${(pn.kind || 'DSP').toUpperCase()}`;
      inspTitle.textContent = pn.name;

      // Build strictly WORKING wireable options (exclude Exclusive/In-Use endpoints that fail WASAPI 0x8889000A,
      // while adding REAL Native Exclusive IASIO Send/Return drivers including Insert 22ch & Potato Insert 34ch!)
      const activeEps = state.snapshot.endpoints.filter(e => e.state === 'Active');
      const workingEps = activeEps.filter(e => isEndpointWorking(e));
      const renderEps = workingEps.filter(e => e.dataFlow === 'Render');
      const captureEps = workingEps.filter(e => e.dataFlow === 'Capture');
      const workingEpIds = new Set(workingEps.map(e => e.id));
      const leg = state.snapshot.legacyApis || {};
      const dsOut = (leg.directSoundRender || []).filter(d => workingEpIds.has(d.mappedEndpointId));
      const dsIn = (leg.directSoundCapture || []).filter(d => workingEpIds.has(d.mappedEndpointId));
      const mmeOut = (leg.waveOutDevices || []).filter(w => workingEpIds.has(w.mappedEndpointId));
      const mmeIn = (leg.waveInDevices || []).filter(w => workingEpIds.has(w.mappedEndpointId));
      const hiddenBusyCount = activeEps.length - workingEps.length;
      // Build real Cantabile-style named channel selector options (IASIO real names up to 34ch, or real endpoint channel count!)
      const buildChannelOptsHtml = (targetId, dir, curOff) => {
        const offNow = Number(curOff) || 0;
        if (targetId && targetId.startsWith('asio:')) {
          const rest = targetId.slice(5);
          const idx = Math.max(rest.lastIndexOf(':in:'), rest.lastIndexOf(':out:'));
          const drvName = idx > 0 ? rest.slice(0, idx) : rest;
          const asio = (leg.asioDrivers || []).find(x => x.name === drvName);
          const names = dir === 'in' ? (asio?.inputChannelNames || []) : (asio?.outputChannelNames || []);
          if (names.length > 0) {
            const opts = [];
            for (let i = 0; i < names.length; i += 2) {
              const nm = i + 1 < names.length ? `#${i + 1}-${i + 2}: ${names[i]} / ${names[i + 1]}` : `#${i + 1}: ${names[i]}`;
              opts.push(`<option value="${i}" ${offNow === i ? 'selected' : ''}>${esc(nm)}</option>`);
            }
            return opts.join('');
          }
        }
        let chCount = 2;
        if (targetId && (targetId.startsWith('ep:') || targetId.startsWith('ks:'))) {
          const ep = state.snapshot.endpoints.find(e => e.id === targetId.slice(3));
          chCount = ep?.mixFormat?.channels || ep?.deviceFormat?.channels || 2;
        } else if (targetId && targetId.startsWith('mme:out:')) {
          const w = (leg.waveOutDevices || []).find(x => String(x.deviceId) === targetId.slice(8));
          const ep = w ? state.snapshot.endpoints.find(e => e.id === w.mappedEndpointId) : null;
          chCount = ep?.mixFormat?.channels || w?.channels || 2;
        } else if (targetId && targetId.startsWith('ds:out:')) {
          const d = (leg.directSoundRender || []).find(x => x.guid === targetId.slice(7));
          const ep = d ? state.snapshot.endpoints.find(e => e.id === d.mappedEndpointId) : null;
          chCount = ep?.mixFormat?.channels || 2;
        }
        const pairs = Math.max(1, Math.ceil(chCount / 2));
        const opts = [];
        const spkNames = ['L / R', 'C / LFE', 'SL / SR', 'BL / BR', 'Ch 9 / 10', 'Ch 11 / 12', 'Ch 13 / 14', 'Ch 15 / 16'];
        for (let p = 0; p < pairs; p++) {
          const off = p * 2;
          const lbl = chCount > 2 ? `#${off + 1}-${off + 2}: ${spkNames[p] || `Ch ${off + 1}-${off + 2}`}` : `Ch 1–2 (Stereo)`;
          opts.push(`<option value="${off}" ${offNow === off ? 'selected' : ''}>${esc(lbl)}</option>`);
        }
        return opts.join('');
      };

      const asioInputOpts = [];
      const asioOutputOpts = [];
      for (const a of (leg.asioDrivers || [])) {
        if (a.driverExists === false) continue;
        const inCnt = (a.inputChannelNames || []).length || a.inputChannels || 0;
        const outCnt = (a.outputChannelNames || []).length || a.outputChannels || 0;
        if (inCnt <= 0 && outCnt <= 0) continue;
        const isInsert = /insert/i.test(a.name || '');
        if (isInsert) {
          asioInputOpts.push({ id: `asio:${a.name}:in:0`, label: `[ASIO INSERT ${inCnt}ch SEND] ${a.name}` });
          asioOutputOpts.push({ id: `asio:${a.name}:out:0`, label: `[ASIO INSERT ${outCnt}ch RETURN] ${a.name}` });
          continue;
        }
        if (a.mappedCaptureEndpointId && workingEpIds.has(a.mappedCaptureEndpointId)) {
          const capName = state.snapshot.endpoints.find(e => e.id === a.mappedCaptureEndpointId)?.friendlyName || 'Capture';
          asioInputOpts.push({ id: `asio:${a.name}:in:0`, label: `[ASIO IN ${inCnt}ch] ${a.name} → ${capName}` });
        } else if (inCnt > 0) {
          asioInputOpts.push({ id: `asio:${a.name}:in:0`, label: `[ASIO IN ${inCnt}ch Native] ${a.name}` });
        }
        if (a.mappedEndpointId && a.mappedEndpointId.startsWith('{0.0.0') && workingEpIds.has(a.mappedEndpointId)) {
          const renName = state.snapshot.endpoints.find(e => e.id === a.mappedEndpointId)?.friendlyName || 'Render';
          asioInputOpts.push({ id: `asio:${a.name}:out:0`, label: `[ASIO OUT ${outCnt}ch Loop] ${a.name} → ${renName}` });
          asioOutputOpts.push({ id: `asio:${a.name}:out:0`, label: `[ASIO OUT ${outCnt}ch] ${a.name} → ${renName}` });
        } else if (outCnt > 0) {
          asioOutputOpts.push({ id: `asio:${a.name}:out:0`, label: `[ASIO OUT ${outCnt}ch Native] ${a.name}` });
        }
      }
      const otherPlugs = (state.snapshot.plugins?.nodes || []).filter(other => other.id !== pn.id);

      const savedWarnOpt = (cur, listHtml) => {
        if (!cur || listHtml.includes(`value="${esc(cur)}"`)) return '';
        const epId = cur.startsWith('ep:') || cur.startsWith('ks:') ? cur.slice(3) : '';
        const epObj = epId ? state.snapshot.endpoints.find(e => e.id === epId) : null;
        const lbl = epObj ? `⚠ ${epObj.friendlyName} (Exclusive / Busy)` : `⚠ ${cur} (Unavailable)`;
        return `<option value="${esc(cur)}" selected>${esc(lbl)}</option>`;
      };

      const inputBodyHtml = ''
        + (asioInputOpts.length ? `<optgroup label="Native ASIO (Insert Send/Return · Virtual · Hardware)">${asioInputOpts.map(o => `<option value="${esc(o.id)}" ${curIdMatch(pn.inputSourceId, o.id) ? 'selected' : ''}>${esc(o.label)}</option>`).join('')}</optgroup>` : '')
        + (renderEps.length ? `<optgroup label="WASAPI Render Loopback (Working)">${renderEps.map(ep => `<option value="ep:${esc(ep.id)}" ${pn.inputSourceId === `ep:${ep.id}` ? 'selected' : ''}>${esc(ep.friendlyName)}</option>`).join('')}</optgroup>` : '')
        + (captureEps.length ? `<optgroup label="WASAPI Capture Microphones (Working)">${captureEps.map(ep => `<option value="ep:${esc(ep.id)}" ${pn.inputSourceId === `ep:${ep.id}` ? 'selected' : ''}>${esc(ep.friendlyName)}</option>`).join('')}</optgroup>` : '')
        + (dsOut.length || dsIn.length ? `<optgroup label="DirectSound (Working)">${dsOut.map(d => `<option value="ds:out:${esc(d.guid)}" ${pn.inputSourceId === `ds:out:${d.guid}` ? 'selected' : ''}>[DS Out] ${esc(d.description)}</option>`).join('')}${dsIn.map(d => `<option value="ds:in:${esc(d.guid)}" ${pn.inputSourceId === `ds:in:${d.guid}` ? 'selected' : ''}>[DS In] ${esc(d.description)}</option>`).join('')}</optgroup>` : '')
        + (mmeOut.length || mmeIn.length ? `<optgroup label="MME (Working)">${mmeOut.map(w => `<option value="mme:out:${w.deviceId}" ${pn.inputSourceId === `mme:out:${w.deviceId}` ? 'selected' : ''}>[waveOut ${w.deviceId}] ${esc(w.name)}</option>`).join('')}${mmeIn.map(w => `<option value="mme:in:${w.deviceId}" ${pn.inputSourceId === `mme:in:${w.deviceId}` ? 'selected' : ''}>[waveIn ${w.deviceId}] ${esc(w.name)}</option>`).join('')}</optgroup>` : '')
        + (workingEps.length ? `<optgroup label="KS Topology (Working)">${workingEps.map(ep => `<option value="ks:${esc(ep.id)}" ${pn.inputSourceId === `ks:${ep.id}` ? 'selected' : ''}>[KS] ${esc(ep.friendlyName)}</option>`).join('')}</optgroup>` : '')
        + (otherPlugs.length ? `<optgroup label="Serial Chain (From Another Plugin)">${otherPlugs.map(o => `<option value="plugin:${esc(o.id)}" ${pn.inputSourceId === `plugin:${o.id}` ? 'selected' : ''}>${esc(o.name)} (${esc(o.kind)})</option>`).join('')}</optgroup>` : '');

      const outputBodyHtml = ''
        + (asioOutputOpts.length ? `<optgroup label="Native ASIO (Insert Return · Virtual · Hardware)">${asioOutputOpts.map(o => `<option value="${esc(o.id)}" ${curIdMatch(pn.outputTargetId, o.id) ? 'selected' : ''}>${esc(o.label)}</option>`).join('')}</optgroup>` : '')
        + (renderEps.length ? `<optgroup label="WASAPI Render Endpoints (Working)">${renderEps.map(ep => `<option value="ep:${esc(ep.id)}" ${pn.outputTargetId === `ep:${ep.id}` ? 'selected' : ''}>${esc(ep.friendlyName)}</option>`).join('')}</optgroup>` : '')
        + (dsOut.length ? `<optgroup label="DirectSound Render (Working)">${dsOut.map(d => `<option value="ds:out:${esc(d.guid)}" ${pn.outputTargetId === `ds:out:${d.guid}` ? 'selected' : ''}>[DS] ${esc(d.description)}</option>`).join('')}</optgroup>` : '')
        + (mmeOut.length ? `<optgroup label="MME waveOut (Working)">${mmeOut.map(w => `<option value="mme:out:${w.deviceId}" ${pn.outputTargetId === `mme:out:${w.deviceId}` ? 'selected' : ''}>[waveOut ${w.deviceId}] ${esc(w.name)}</option>`).join('')}</optgroup>` : '')
        + (renderEps.length ? `<optgroup label="KS Topology Render (Working)">${renderEps.map(ep => `<option value="ks:${esc(ep.id)}" ${pn.outputTargetId === `ks:${ep.id}` ? 'selected' : ''}>[KS] ${esc(ep.friendlyName)}</option>`).join('')}</optgroup>` : '')
        + (otherPlugs.length ? `<optgroup label="Serial Chain (Into Another Plugin)">${otherPlugs.map(o => `<option value="plugin:${esc(o.id)}" ${pn.outputTargetId === `plugin:${o.id}` ? 'selected' : ''}>${esc(o.name)} (${esc(o.kind)})</option>`).join('')}</optgroup>` : '');

      function curIdMatch(saved, optId) {
        if (saved === optId) return true;
        if (!saved || !optId || !saved.startsWith('asio:') || !optId.startsWith('asio:')) return false;
        const sBase = saved.replace(/:(in|out):\d+$/i, '');
        const oBase = optId.replace(/:(in|out):\d+$/i, '');
        return sBase === oBase && ((saved.includes(':in:') && optId.includes(':in:')) || (saved.includes(':out:') && optId.includes(':out:')));
      }

      const inputOptsHtml = (cur) => `<option value="" ${!cur ? 'selected' : ''}>— Unconnected —</option>${savedWarnOpt(cur, inputBodyHtml.includes('selected') ? `value="${esc(cur)}"` : inputBodyHtml)}${inputBodyHtml}`;
      const outputOptsHtml = (cur) => `<option value="" ${!cur ? 'selected' : ''}>— Unconnected —</option>${savedWarnOpt(cur, outputBodyHtml.includes('selected') ? `value="${esc(cur)}"` : outputBodyHtml)}${outputBodyHtml}`;
      const isByp = pn.bypassed || !pn.enabled;
      const rt = (state.snapshot.plugins?.runtimeStates || {})[pn.id] || {};
      const isRun = !!rt.isRunning;
      const isVst2 = (pn.kind || '').toUpperCase() === 'VST2';
      const isVst3 = (pn.kind || '').toUpperCase() === 'VST3';
      const inPct = peakToMeterPct(rt.inputPeak || 0);
      const outPct = peakToMeterPct(rt.outputPeak || 0);
      const inDbLbl = isRun ? formatDbfs(rt.inputPeak || 0) : '—';
      const outDbLbl = isRun ? formatDbfs(rt.outputPeak || 0) : '—';
      const stClass = isRun ? 'ok' : (rt.status === 'ERROR' ? 'err' : 'warn');
      const stMsg = isRun
        ? `LIVE DSP · ${rt.sampleRate} Hz · ${rt.latencyMs} ms · ${rt.cpuPct}% CPU${rt.xruns ? ` · ${rt.xruns} xruns` : ''}`
        : (rt.status === 'ERROR'
          ? (rt.error || 'Engine error')
          : 'Engine stopped — press ▶ Start Engine to process real audio.');

      const inChCnt = Math.max(1, Math.min(8, pn.inputChannels || 2));
      const outChCnt = Math.max(1, Math.min(8, pn.outputChannels || 2));
      const maxPlugIn = Math.max(8, rt.numInputs || 8);
      const maxPlugOut = Math.max(8, rt.numOutputs || 8);
      const inMapArr = Array.isArray(pn.inputChannelMap) ? pn.inputChannelMap : [];
      const outMapArr = Array.isArray(pn.outputChannelMap) ? pn.outputChannelMap : [];
      const slotName = (i, tot) => tot === 1 ? 'Mono' : (i === 0 ? 'In 1 (L)' : (i === 1 ? 'In 2 (R)' : `In ${i + 1}`));
      const outSlotName = (i, tot) => tot === 1 ? 'Mono' : (i === 0 ? 'Out 1 (L)' : (i === 1 ? 'Out 2 (R)' : `Out ${i + 1}`));
      const buildSingleChOpts = (targetId, dir, selIdx) => {
        if (targetId && targetId.startsWith('asio:')) {
          const rest = targetId.slice(5);
          const idx = Math.max(rest.lastIndexOf(':in:'), rest.lastIndexOf(':out:'));
          const drvName = idx > 0 ? rest.slice(0, idx) : rest;
          const asio = (leg.asioDrivers || []).find(x => x.name === drvName);
          const names = dir === 'in' ? (asio?.inputChannelNames || []) : (asio?.outputChannelNames || []);
          if (names.length > 0) {
            return names.map((nm, i) => `<option value="${i}" ${selIdx === i ? 'selected' : ''}>#${i + 1}: ${esc(nm)}</option>`).join('');
          }
        }
        let chCount = 8;
        if (targetId && (targetId.startsWith('ep:') || targetId.startsWith('ks:'))) {
          const ep = state.snapshot.endpoints.find(e => e.id === targetId.slice(3));
          chCount = Math.max(2, ep?.mixFormat?.channels || ep?.deviceFormat?.channels || 2);
        }
        const spk = ['Left', 'Right', 'Center', 'LFE', 'SL', 'SR', 'BL', 'BR'];
        return Array.from({ length: chCount }, (_, i) => `<option value="${i}" ${selIdx === i ? 'selected' : ''}>#${i + 1}: ${spk[i] || `Ch ${i + 1}`}</option>`).join('');
      };
      const inMatrixRows = Array.from({ length: inChCnt }, (_, i) => {
        const curIdx = (i < inMapArr.length && inMapArr[i] >= 0) ? inMapArr[i] : ((pn.inputChannelOffset || 0) + i);
        return `<div class="ch-matrix-row">
          <span class="ch-matrix-badge">${esc(slotName(i, inChCnt))}</span>
          <select class="ctrl-select pl-in-slot-sel" data-slot="${i}">${buildSingleChOpts(pn.inputSourceId, 'in', curIdx)}</select>
        </div>`;
      }).join('');
      const outMatrixRows = Array.from({ length: outChCnt }, (_, i) => {
        const curIdx = (i < outMapArr.length && outMapArr[i] >= 0) ? outMapArr[i] : ((pn.outputChannelOffset || 0) + i);
        return `<div class="ch-matrix-row">
          <span class="ch-matrix-badge out">${esc(outSlotName(i, outChCnt))}</span>
          <select class="ctrl-select pl-out-slot-sel" data-slot="${i}">${buildSingleChOpts(pn.outputTargetId, 'out', curIdx)}</select>
        </div>`;
      }).join('');

      inspBody.innerHTML =
        `<div class="insp-action-bar">
          <button type="button" class="ctrl-btn ${isRun ? 'danger' : 'active'}" id="plEngineBtn">${isRun ? '■ Stop Engine' : '▶ Start Engine'}</button>
          ${(isVst2 || isVst3) ? `<button type="button" class="ctrl-btn active" id="plOpenGuiBtn">Open Plugin GUI</button>` : ''}
          <button type="button" class="ctrl-btn" id="plLocateBtn">Show on Map</button>
          <button type="button" class="ctrl-btn ${isByp ? 'active' : 'danger'}" id="plBypassBtn">${isByp ? 'Enable' : 'Bypass'}</button>
          <button type="button" class="ctrl-btn danger" id="plDeleteBtn">Delete</button>
        </div>
        <div class="insp-group">
          <div class="insp-group-title">Real-Time Audio Engine Status</div>
          <div class="ctrl-block">
            <div class="plugin-rt-banner ${stClass}">${esc(stMsg)}</div>
            <div style="display:grid;grid-template-columns:1fr 1fr;gap:8px;margin-top:4px">
              <div>
                <div style="font-size:9.5px;color:var(--text-dim);margin-bottom:2px">INPUT PEAK (${esc(inDbLbl)})</div>
                <div class="node-meter"><div class="node-meter-fill" style="width:${isRun ? inPct : 0}%"></div></div>
              </div>
              <div>
                <div style="font-size:9.5px;color:var(--text-dim);margin-bottom:2px">OUTPUT PEAK (${esc(outDbLbl)})</div>
                <div class="node-meter"><div class="node-meter-fill" style="width:${isRun ? outPct : 0}%"></div></div>
              </div>
            </div>
            ${isRun ? `<div class="insp-note" style="margin-top:4px"><strong>Live Path:</strong> ${esc(rt.resolvedInputName || '—')} → <strong>${esc(rt.effectName || pn.name)}</strong> → ${esc(rt.resolvedOutputName || '—')}</div>` : ''}
          </div>
        </div>
        <div class="insp-group">
          <div class="insp-group-title">Patchbay Routing (Input → Plugin → Output)</div>
          <div class="ctrl-block">
            <div class="ctrl-row">
              <label style="min-width:52px">Name</label>
              <input type="text" class="ctrl-input" id="plNameInput" value="${esc(pn.name)}" />
            </div>
            <div class="ctrl-row">
              <label style="min-width:52px">Input</label>
              <select class="ctrl-select" id="plInputSel">${inputOptsHtml(pn.inputSourceId)}</select>
            </div>
            <div class="ctrl-row">
              <label style="min-width:52px">Output</label>
              <select class="ctrl-select" id="plOutputSel">${outputOptsHtml(pn.outputTargetId)}</select>
            </div>
            <div class="ctrl-row">
              <label style="min-width:52px">Buffer</label>
              <select class="ctrl-select" id="plBufSel">
                ${[0, 64, 128, 256, 512, 1024, 2048].map(b => `<option value="${b}" ${(pn.preferredBufferFrames || 0) === b ? 'selected' : ''}>${b === 0 ? 'Driver Default (Auto)' : `${b} samples`}</option>`).join('')}
              </select>
            </div>
            <div class="insp-note"><strong>Working endpoints only${hiddenBusyCount > 0 ? ` (${hiddenBusyCount} busy/exclusive hidden)` : ''}:</strong> For <strong>Voicemeeter Insert ASIO</strong>, pair the <em>same</em> driver on both sides and enable <strong>PATCH INSERT</strong> (or the strip's <strong>i</strong> button) in Voicemeeter.</div>
          </div>
        </div>
        <div class="insp-group">
          <div class="insp-group-title">Channel Control Matrix (Plugin reports ${rt.numInputs || 2} In / ${rt.numOutputs || 2} Out)</div>
          <div class="ctrl-block">
            <div class="ch-stepper-bar">
              <div class="ch-stepper">
                <button type="button" class="ch-stepper-btn" id="plInDecBtn" ${inChCnt <= 1 ? 'disabled' : ''}>−</button>
                <span>IN ${inChCnt}ch</span>
                <button type="button" class="ch-stepper-btn" id="plInIncBtn" ${inChCnt >= maxPlugIn ? 'disabled' : ''}>+</button>
              </div>
              <div class="ch-stepper">
                <button type="button" class="ch-stepper-btn" id="plOutDecBtn" ${outChCnt <= 1 ? 'disabled' : ''}>−</button>
                <span>OUT ${outChCnt}ch</span>
                <button type="button" class="ch-stepper-btn" id="plOutIncBtn" ${outChCnt >= maxPlugOut ? 'disabled' : ''}>+</button>
              </div>
            </div>
            <div style="font-size:9.5px;font-weight:700;color:#6ee7b7;margin-top:6px">INPUT CHANNEL PINS (Source → Plugin)</div>
            <div class="ch-matrix-grid">${inMatrixRows}</div>
            <div style="display:flex;align-items:center;justify-content:space-between;margin-top:8px">
              <span style="font-size:9.5px;font-weight:700;color:#c4b5fd">OUTPUT CHANNEL PINS (Plugin → Target)</span>
              <button type="button" class="mini-btn" id="plMatchRetBtn" title="Copy Input channel pins directly to Output return pins">Match = Send</button>
            </div>
            <div class="ch-matrix-grid">${outMatrixRows}</div>
            <div class="pl-toggle-row" style="margin-top:8px">
              <button type="button" class="pl-toggle-chip ${pn.monoSumInput ? 'on' : ''}" data-pl-instant-flag="monoSumInput" data-tip="Sum Left + Right input to Mono before entering the plugin (instant save &amp; apply).">Mono In</button>
              <button type="button" class="pl-toggle-chip ${pn.swapInputLR ? 'on' : ''}" data-pl-instant-flag="swapInputLR" data-tip="Swap Left &amp; Right input channels before the plugin (instant save &amp; apply).">Swap In L/R</button>
              <button type="button" class="pl-toggle-chip ${pn.swapOutputLR ? 'on' : ''}" data-pl-instant-flag="swapOutputLR" data-tip="Swap Left &amp; Right output channels after the plugin (instant save &amp; apply).">Swap Out L/R</button>
              <button type="button" class="pl-toggle-chip ${pn.invertPhaseL ? 'warn-on' : ''}" data-pl-instant-flag="invertPhaseL" data-tip="Invert polarity (180°) on Ch 1 / Left to fix mic phase cancellation (instant).">ØL Invert</button>
              <button type="button" class="pl-toggle-chip ${pn.invertPhaseR ? 'warn-on' : ''}" data-pl-instant-flag="invertPhaseR" data-tip="Invert polarity (180°) on Ch 2 / Right (instant).">ØR Invert</button>
              <button type="button" class="pl-toggle-chip ${pn.dcBlockEnabled ? 'on' : ''}" data-pl-instant-flag="dcBlockEnabled" data-tip="1-pole ~10 Hz high-pass filter to remove subsonic DC offset from mics or analog inputs (instant).">DC Block</button>
              <button type="button" class="pl-toggle-chip ${pn.softClipEnabled !== false ? 'on' : ''}" data-pl-instant-flag="softClipEnabled" data-tip="Tanh safety soft-clipper at the final stage to prevent harsh digital clipping (click toggles ON/OFF instantly).">Soft Clip</button>
              <button type="button" class="pl-toggle-chip ${pn.autoStartEngine ? 'on' : ''}" data-pl-instant-flag="autoStartEngine" data-tip="Automatically start this plugin audio engine whenever AudioRouteMap launches (instant).">Auto-Start</button>
            </div>
            <div style="display:flex;gap:6px;margin-top:8px">
              <button type="button" class="ctrl-btn active" id="plSaveBtn" style="flex:1" data-tip="Save name, Input/Output routing, channel matrix, buffer size, and slider values permanently.">Save Routing &amp; Parameters</button>
              <button type="button" class="ctrl-btn" id="plResetHostBtn" data-tip="Reset Trim, Pan, Width, Wet/Dry, Phase, Swap, DC Block, and Ceiling to neutral defaults.">Reset</button>
            </div>
          </div>
        </div>
        <div class="insp-group">
          <div class="insp-group-title" data-tip="Real-time host-stage gain, stereo image, safety ceiling, and built-in dynamics parameters.">Host Gain, Stereo, Ceiling &amp; DSP Parameters</div>
          <div class="ctrl-block">
            <div class="ctrl-row"><label data-tip="Pre-plugin drive/trim gain (-24 to +24 dB) applied before the VST/DSP stage.">Input Trim (<span id="plInTrimVal">${pn.inputTrimDb || 0} dB</span>)</label></div>
            <input type="range" class="ctrl-slider" id="plInTrimSlider" min="-24" max="24" step="0.5" value="${pn.inputTrimDb || 0}" />
            <div class="ctrl-row"><label data-tip="Post-plugin output level trim (-60 to +24 dB).">Output Trim (<span id="plGainVal">${pn.gainDb} dB</span>)</label></div>
            <input type="range" class="ctrl-slider" id="plGainSlider" min="-60" max="24" step="0.5" value="${pn.gainDb}" />
            <div class="ctrl-row"><label data-tip="Stereo balance/pan (-100% Left to +100% Right, C = centered).">Pan (<span id="plPanVal">${(pn.pan || 0) === 0 ? 'C' : ((pn.pan || 0) < 0 ? `L ${Math.round(Math.abs(pn.pan) * 100)}%` : `R ${Math.round(pn.pan * 100)}%`)}</span>)</label></div>
            <input type="range" class="ctrl-slider" id="plPanSlider" min="-100" max="100" step="1" value="${Math.round((pn.pan || 0) * 100)}" />
            <div class="ctrl-row"><label data-tip="Mid/Side stereo width (0% = mono, 100% = natural stereo, 200% = wide).">Stereo Width (<span id="plWidthVal">${Math.round((pn.stereoWidth ?? 1) * 100)}%</span>)</label></div>
            <input type="range" class="ctrl-slider" id="plWidthSlider" min="0" max="200" step="1" value="${Math.round((pn.stereoWidth ?? 1) * 100)}" />
            <div class="ctrl-row"><label data-tip="Parallel mix between dry original signal (0%) and processed plugin output (100%).">Wet / Dry (<span id="plWetVal">${Math.round(pn.wetDry * 100)}%</span>)</label></div>
            <input type="range" class="ctrl-slider" id="plWetSlider" min="0" max="100" step="1" value="${Math.round(pn.wetDry * 100)}" />
            <div class="ctrl-row"><label data-tip="Safety ceiling for Soft Clip limiter (-12.0 to 0.0 dBFS). Only active when Soft Clip is ON.">Clip Ceiling (<span id="plCeilVal">${(pn.clipCeilingDb ?? 0).toFixed(1)} dBFS</span>)</label></div>
            <input type="range" class="ctrl-slider" id="plCeilSlider" min="-12" max="0" step="0.5" value="${pn.clipCeilingDb ?? 0}" />
            <div class="ctrl-row"><label data-tip="Dynamics threshold used by built-in Compressor, Limiter, and Gate nodes.">Threshold (<span id="plThrVal">${pn.thresholdDb} dB</span>)</label></div>
            <input type="range" class="ctrl-slider" id="plThrSlider" min="-60" max="0" step="0.5" value="${pn.thresholdDb}" />
            <div class="ctrl-row"><label data-tip="Compression ratio used by built-in Compressor nodes.">Ratio (<span id="plRatVal">${pn.ratio}:1</span>)</label></div>
            <input type="range" class="ctrl-slider" id="plRatSlider" min="1" max="20" step="0.5" value="${pn.ratio}" />
          </div>
        </div>
        ${kvGroup('Plugin Identity', [
          ['Format', isVst2 ? 'VST2 (x64 Native Live DSP)' : (isVst3 ? 'VST3 (x64 Native Live DSP)' : 'Built-In Real-Time DSP')],
          ['Processor', rt.effectName || pn.processorType],
          ['Vendor', rt.vendorName || 'AudioRouteMap'],
          ['Native I/O', rt.numInputs ? `${rt.numInputs} in / ${rt.numOutputs} out (${rt.numParams} params)` : '2 in / 2 out'],
          ['Active Pins', `${inChCnt} in / ${outChCnt} out`],
          ['Binary Path', pn.pluginPath || 'Built-in DSP Node'],
          ['Saved State', pn.chunkBase64 ? `Persisted (${pn.chunkBase64.length} chars)` : 'Default preset']
        ])}`;
      restoreInspectorScroll(inspKey);
      document.getElementById('plEngineBtn')?.addEventListener('click', () => postCmd(isRun ? 'stopPluginEngine' : 'startPluginEngine', { id: pn.id }));
      document.getElementById('plOpenGuiBtn')?.addEventListener('click', () => postCmd('openPluginEditor', { id: pn.id }));
      document.getElementById('plLocateBtn')?.addEventListener('click', () => locateOnMap(`plugin:${pn.id}`));
      document.getElementById('plBypassBtn')?.addEventListener('click', () => postCmd('updatePluginNode', { ...pn, bypassed: !isByp, enabled: true }));
      document.getElementById('plDeleteBtn')?.addEventListener('click', () => {
        if (!confirm(`Delete plugin node "${pn.name}" from the Routing Map?`)) return;
        postCmd('removePluginNode', { id: pn.id });
        inspectPluginsPlayground();
      });
      document.getElementById('plInDecBtn')?.addEventListener('click', () => postCmd('updatePluginNode', { ...pn, inputChannels: Math.max(1, inChCnt - 1) }));
      document.getElementById('plInIncBtn')?.addEventListener('click', () => postCmd('updatePluginNode', { ...pn, inputChannels: Math.min(maxPlugIn, inChCnt + 1) }));
      document.getElementById('plOutDecBtn')?.addEventListener('click', () => postCmd('updatePluginNode', { ...pn, outputChannels: Math.max(1, outChCnt - 1) }));
      document.getElementById('plOutIncBtn')?.addEventListener('click', () => postCmd('updatePluginNode', { ...pn, outputChannels: Math.min(maxPlugOut, outChCnt + 1) }));
      document.getElementById('plMatchRetBtn')?.addEventListener('click', () => {
        const inVals = [...inspBody.querySelectorAll('.pl-in-slot-sel')].map(s => Number(s.value));
        inspBody.querySelectorAll('.pl-out-slot-sel').forEach((sel, idx) => {
          if (idx < inVals.length) sel.value = String(inVals[idx]);
        });
        markInspectorDirty();
        showToast('Matched Output return pins to Input send pins.');
      });
      inspBody.querySelectorAll('button[data-pl-instant-flag]').forEach(btn => {
        btn.addEventListener('click', () => {
          const flag = btn.dataset.plInstantFlag;
          const curVal = flag === 'softClipEnabled' ? (pn.softClipEnabled !== false) : !!pn[flag];
          const nextVal = !curVal;
          pn[flag] = nextVal;
          btn.classList.toggle(flag === 'invertPhaseL' || flag === 'invertPhaseR' ? 'warn-on' : 'on', nextVal);
          postCmd('updatePluginNode', { ...pn, [flag]: nextVal });
        });
      });
      document.getElementById('plResetHostBtn')?.addEventListener('click', () => {
        postCmd('updatePluginNode', {
          ...pn,
          inputTrimDb: 0,
          gainDb: 0,
          pan: 0,
          stereoWidth: 1,
          wetDry: 1,
          clipCeilingDb: 0,
          monoSumInput: false,
          swapInputLR: false,
          swapOutputLR: false,
          invertPhaseL: false,
          invertPhaseR: false,
          dcBlockEnabled: false,
          softClipEnabled: true
        });
        clearDirtyInspector();
        showToast('Reset host stage parameters to neutral defaults.');
      });
      const autoPairInsertAsio = (changedVal, side) => {
        if (!changedVal || !changedVal.startsWith('asio:') || !/insert/i.test(changedVal)) return;
        const m = changedVal.match(/^(asio:.+):(in|out):(\d+)$/i);
        if (!m) return;
        const drvBase = m[1];
        const otherSel = document.getElementById(side === 'in' ? 'plOutputSel' : 'plInputSel');
        if (!otherSel) return;
        const otherVal = otherSel.value || '';
        const otherNeedsPair = !otherVal || (/insert/i.test(otherVal) && !otherVal.startsWith(`${drvBase}:`));
        if (otherNeedsPair) {
          const targetDir = side === 'in' ? 'out' : 'in';
          const wantVal = `${drvBase}:${targetDir}:0`;
          if ([...otherSel.options].some(o => o.value === wantVal)) {
            otherSel.value = wantVal;
            const slotCls = targetDir === 'in' ? '.pl-in-slot-sel' : '.pl-out-slot-sel';
            inspBody.querySelectorAll(slotCls).forEach((s, i) => { s.innerHTML = buildSingleChOpts(wantVal, targetDir, i); });
            showToast(`Auto-paired ${side === 'in' ? 'Output RETURN' : 'Input SEND'} to match ${drvBase.slice(5)}.`);
          }
        }
      };
      document.getElementById('plInputSel')?.addEventListener('change', (ev) => {
        inspBody.querySelectorAll('.pl-in-slot-sel').forEach((s, i) => { s.innerHTML = buildSingleChOpts(ev.target.value, 'in', i); });
        autoPairInsertAsio(ev.target.value, 'in');
        markInspectorDirty();
      });
      document.getElementById('plOutputSel')?.addEventListener('change', (ev) => {
        inspBody.querySelectorAll('.pl-out-slot-sel').forEach((s, i) => { s.innerHTML = buildSingleChOpts(ev.target.value, 'out', i); });
        autoPairInsertAsio(ev.target.value, 'out');
        markInspectorDirty();
      });
      const itSl = document.getElementById('plInTrimSlider');
      const gSl = document.getElementById('plGainSlider');
      const pSl = document.getElementById('plPanSlider');
      const wdSl = document.getElementById('plWidthSlider');
      const wSl = document.getElementById('plWetSlider');
      const cSl = document.getElementById('plCeilSlider');
      const tSl = document.getElementById('plThrSlider');
      const rSl = document.getElementById('plRatSlider');
      itSl?.addEventListener('input', () => { document.getElementById('plInTrimVal').textContent = `${itSl.value} dB`; markInspectorDirty(); });
      gSl?.addEventListener('input', () => { document.getElementById('plGainVal').textContent = `${gSl.value} dB`; markInspectorDirty(); });
      pSl?.addEventListener('input', () => {
        const v = Number(pSl.value);
        document.getElementById('plPanVal').textContent = v === 0 ? 'C' : (v < 0 ? `L ${Math.abs(v)}%` : `R ${v}%`);
        markInspectorDirty();
      });
      wdSl?.addEventListener('input', () => { document.getElementById('plWidthVal').textContent = `${wdSl.value}%`; markInspectorDirty(); });
      wSl?.addEventListener('input', () => { document.getElementById('plWetVal').textContent = `${wSl.value}%`; markInspectorDirty(); });
      cSl?.addEventListener('input', () => { document.getElementById('plCeilVal').textContent = `${Number(cSl.value).toFixed(1)} dBFS`; markInspectorDirty(); });
      tSl?.addEventListener('input', () => { document.getElementById('plThrVal').textContent = `${tSl.value} dB`; markInspectorDirty(); });
      rSl?.addEventListener('input', () => { document.getElementById('plRatVal').textContent = `${rSl.value}:1`; markInspectorDirty(); });
      document.getElementById('plSaveBtn')?.addEventListener('click', () => {
        const inMap = [...inspBody.querySelectorAll('.pl-in-slot-sel')].map(s => Number(s.value));
        const outMap = [...inspBody.querySelectorAll('.pl-out-slot-sel')].map(s => Number(s.value));
        postCmd('updatePluginNode', {
          ...pn,
          name: document.getElementById('plNameInput').value,
          inputSourceId: document.getElementById('plInputSel').value,
          outputTargetId: document.getElementById('plOutputSel').value,
          inputChannels: inMap.length,
          outputChannels: outMap.length,
          inputChannelMap: inMap,
          outputChannelMap: outMap,
          inputChannelOffset: inMap[0] ?? 0,
          outputChannelOffset: outMap[0] ?? 0,
          preferredBufferFrames: Number(document.getElementById('plBufSel')?.value || 0),
          inputTrimDb: Number(itSl?.value || 0),
          gainDb: Number(gSl.value),
          pan: Number(pSl?.value || 0) / 100,
          stereoWidth: Number(wdSl?.value ?? 100) / 100,
          wetDry: Number(wSl.value) / 100,
          clipCeilingDb: Number(cSl?.value ?? 0),
          thresholdDb: Number(tSl.value),
          ratio: Number(rSl.value)
        });
        clearDirtyInspector();
      });
    }
    else if (graphNode) {
      inspKicker.textContent = `${graphNode.layerName.toUpperCase()}`;
      inspTitle.textContent = graphNode.title;
      inspBody.innerHTML = kvGroup('Node Details', [
        ['Category', graphNode.category],
        ['Flow', graphNode.flow],
        ['State', graphNode.state],
        ['Subtitle', graphNode.subtitle],
        ...Object.entries(graphNode.metrics || {})
      ]);
      restoreInspectorScroll(inspKey);
    }
  }
})();
