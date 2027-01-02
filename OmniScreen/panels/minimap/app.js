// OmniScreen - Dubs Mint Minimap WebUI
// Independent WebUI settings + Canvas tactical renderer + OmniScreen bridge.js integration
(function () {
  'use strict';

  var URL_STATE = '/api/v1/dubs-minimap/state';
  var URL_TERRAIN = '/api/v1/dubs-minimap/terrain';
  var URL_TEXTURE = '/api/v1/dubs-minimap/texture';
  var URL_SILHOUETTE = '/api/v1/dubs-minimap/silhouette/image';
  var URL_CAMERA_SET = '/api/v1/dubs-minimap/camera/set';
  var URL_OMNI_I18N = '/api/v1/omniscreen/i18n';
  var I18N_PREFIX = 'ODMMUI_';
  var SETTINGS_KEY = 'omniscreen.dubs_minimap.settings.v1';
  var MAX_TINT_CACHE = 256;
  var MIN_ZOOM = 1.0;
  var MAX_ZOOM = 8.0;

  // Compact English offline fallback (overridden at runtime by RimWorld Keyed XML via OmniScreen)
  var FALLBACK_STRINGS = {
    anchor: 'Anchor',
    anchorTip: 'Save current camera position and zoom; click minimap while active to jump back',
    locator: 'Locator',
    locatorTip: 'Highlight all things on map matching the currently selected thing',
    zoomGroupAria: 'Zoom',
    zoomOut: 'Zoom Out',
    zoomReset: 'Reset Zoom (1.0x)',
    zoomIn: 'Zoom In',
    settings: 'Settings',
    settingsTip: 'Independent WebUI settings (does not affect in-game settings)',
    helpTip: 'How to hide the in-game minimap',
    helpAria: 'How to hide the in-game minimap',
    helpTitle: 'Hide In-Game Minimap',
    helpIntro: 'This WebUI minimap keeps updating even when the in-game minimap is hidden. To hide it in RimWorld:',
    helpStepIcon: 'Click the minimap icon in RimWorld\'s bottom-right toolbar.',
    helpStepKey: 'Or bind a toggle hotkey in Options → Keyboard Configuration → Mint Minimap.',
    retry: 'Retry',
    waitingMap: 'Waiting for Colony Map',
    waitingMapDesc: 'Load a save and enter a map view to display the live minimap.',
    worldViewTitle: 'World Map Active',
    worldViewDesc: 'Return to a colony map to resume live tactical tracking.',
    noSignal: 'No Signal',
    noSignalComms: 'Requires a powered comms console',
    noSignalTacs: 'Requires an active Rimatomics TACS radar',
    openWebSettings: 'Open WebUI Settings',
    pausedTag: 'Paused',
    mainMenuTag: 'Main Menu',
    worldTag: 'World',
    errSchemaMismatch: 'API schema mismatch: missing "inGame" field',
    errApi: 'Mint Minimap API error: {0}',
    errCameraJump: 'Camera jump failed: {0}',
    drawerAria: 'WebUI Minimap Settings',
    drawerTitle: 'Independent WebUI Settings',
    drawerSubtitle: 'Stored locally in browser; never alters in-game minimap settings',
    reset: 'Reset',
    closeAria: 'Close',
    secGeneral: 'Mode & General',
    signalMode: 'Signal Mode',
    sigFollow: 'Follow In-Game Mode',
    sigFree: 'Free (Always On)',
    sigComms: 'Comms Console',
    sigRimatomics: 'Rimatomics TACS',
    refreshRate: 'Refresh Rate',
    rateUltra: 'Ultra (50ms / 20Hz)',
    rateFast: 'Fast (100ms / 10Hz)',
    rateNormal: 'Normal (200ms / 5Hz)',
    rateEco: 'Eco (500ms / 2Hz)',
    coords: 'Coordinates',
    attackAlerts: 'Attack Alerts (WebUI)',
    secTerrain: 'Terrain Rendering',
    showFog: 'Fogged Areas',
    greenify: 'Draw Plants',
    realBuildings: 'Real Building Colour',
    naturalTerrain: 'Real Terrain Colour',
    naturalPlantCol: 'Real Plant Colour',
    colGround: 'Ground',
    colPlants: 'Plants',
    colEdifice: 'Edifice',
    colWater: 'Water',
    colFog: 'Fog',
    secLayers: 'Tactical Layers',
    colonists: 'Colonists',
    hostiles: 'Hostiles',
    prisoners: 'Prisoners',
    friendlies: 'Friendlies',
    colonyAnimals: 'Colony Animals',
    predators: 'Predators',
    wildlife: 'Wildlife',
    fires: 'Fires',
    smallArms: 'Small Arms',
    projectiles: 'Mortars / Pods',
    factionColours: 'Faction Colours',
    secMarkers: 'Markers & Scale',
    icoScale: 'Icon Scale',
    icoScaleColonist: 'Colonist Scale',
    style0: 'Dot + Centre',
    style1: 'Dot',
    style2: 'Diamond',
    style3: 'Egg',
    style4: 'Ring',
    style5: 'Silhouette',
    style6: 'Predator Icon',
    anchorPill: 'Anchor: {0}, {1}',
    locatorPill: 'Finder: {0} ({1})',
    locatorEmpty: 'Finder: Select a thing in-game'
  };

  var activeStrings = Object.assign({}, FALLBACK_STRINGS);

  function formatTemplate(template, args) {
    if (window.OmniScreen && typeof window.OmniScreen.formatString === 'function') {
      return window.OmniScreen.formatString.apply(window.OmniScreen, [template].concat(args));
    }
    var str = String(template);
    return str.replace(/\{(\d+)\}/g, function (match, idxStr) {
      var idx = Number(idxStr);
      if (idx >= 0 && idx < args.length && args[idx] !== undefined && args[idx] !== null) {
        return String(args[idx]);
      }
      return match;
    });
  }

  function t(key) {
    var tpl = activeStrings[key] !== undefined
      ? activeStrings[key]
      : (FALLBACK_STRINGS[key] !== undefined ? FALLBACK_STRINGS[key] : key);
    if (arguments.length <= 1) {
      return String(tpl);
    }
    var args = Array.prototype.slice.call(arguments, 1);
    return formatTemplate(tpl, args);
  }

  function getRequestedLangParam() {
    try {
      var q = new URLSearchParams(window.location.search).get('lang');
      return typeof q === 'string' ? q.trim() : '';
    } catch (_) {
      return '';
    }
  }

  var POLL_PRESETS = [50, 100, 200, 500];

  function normalizePollMs(val) {
    var num = Number(val);
    if (!Number.isFinite(num) || num <= 0) return 100;
    // Migrate legacy presets (150 -> 100, 300 -> 200, 600 -> 500) to nearest current option
    var best = POLL_PRESETS[0];
    var bestDiff = Math.abs(num - best);
    for (var i = 1; i < POLL_PRESETS.length; i++) {
      var d = Math.abs(num - POLL_PRESETS[i]);
      if (d < bestDiff) {
        best = POLL_PRESETS[i];
        bestDiff = d;
      }
    }
    return best;
  }

  function createDefaultSettings() {
    return {
      signalMode: 'follow',
      pollMs: 100,
      coords: false,
      attackAlerts: false,
      showFog: true,
      greenify: false,
      realBuildings: false,
      naturalTerrain: false,
      naturalPlantCol: false,
      groundCol: '#07080d',
      plantCol: '#526852',
      edificeCol: '#808080',
      waterCol: '#153f49',
      fogCol: '#141414',
      showFires: true,
      showHostiles: true,
      showColonyAnimals: true,
      showAnimals: false,
      showPredators: true,
      showColonists: true,
      showPrisoners: true,
      showFriendlies: true,
      smallArmsFire: true,
      showProjectiles: true,
      factionColours: false,
      icoScale: 1.0,
      icoScaleColonist: 1.0,
      markers: {
        colonist: { col: '#2effff', marker: 5 },
        hostile: { col: '#ff2e2e', marker: 5 },
        animal: { col: '#2eff2e', marker: 5 },
        predator: { col: '#ff2e2e', marker: 5 },
        prisoner: { col: '#ffff2e', marker: 5 },
        friendly: { col: '#2e2eff', marker: 5 },
        colonyAnimal: { col: '#ffb62e', marker: 5 }
      }
    };
  }

  function loadSettings() {
    var def = createDefaultSettings();
    try {
      var raw = window.localStorage.getItem(SETTINGS_KEY);
      if (!raw) return def;
      var parsed = JSON.parse(raw);
      if (!parsed || typeof parsed !== 'object') return def;
      Object.keys(def).forEach(function (k) {
        if (k === 'markers') return;
        if (parsed[k] !== undefined && typeof parsed[k] === typeof def[k]) {
          def[k] = k === 'pollMs' ? normalizePollMs(parsed[k]) : parsed[k];
        }
      });
      if (parsed.markers && typeof parsed.markers === 'object') {
        Object.keys(def.markers).forEach(function (mk) {
          var src = parsed.markers[mk];
          if (src && typeof src === 'object') {
            if (typeof src.col === 'string' && /^#[0-9a-f]{6}$/i.test(src.col)) {
              def.markers[mk].col = src.col;
            }
            if (typeof src.marker === 'number' && src.marker >= 0 && src.marker <= 6) {
              def.markers[mk].marker = Math.round(src.marker);
            }
          }
        });
      }
    } catch (err) {
      console.warn('[MintMinimap] Failed to read saved WebUI settings:', err);
    }
    return def;
  }

  function saveSettings() {
    try {
      window.localStorage.setItem(SETTINGS_KEY, JSON.stringify(settings));
    } catch (err) {
      console.warn('[MintMinimap] Failed to persist WebUI settings:', err);
    }
  }

  var settings = loadSettings();

  // DOM References
  var elStage = document.getElementById('minimap-stage');
  var elCanvas = document.getElementById('minimap-canvas');
  var ctx = elCanvas.getContext('2d');
  var elBtnAnchor = document.getElementById('btn-anchor');
  var elBtnLocator = document.getElementById('btn-locator');
  var elBtnZoomOut = document.getElementById('btn-zoom-out');
  var elBtnZoomReset = document.getElementById('btn-zoom-reset');
  var elBtnZoomIn = document.getElementById('btn-zoom-in');
  var elStatusBadge = document.getElementById('status-badge');
  var elBtnSettings = document.getElementById('btn-settings');
  var elBtnHelp = document.getElementById('btn-help');
  var elHelpPopover = document.getElementById('help-popover');
  var elBtnCloseHelp = document.getElementById('btn-close-help');
  var elPillAnchor = document.getElementById('pill-anchor');
  var elPillLocator = document.getElementById('pill-locator');
  var elHudCoords = document.getElementById('hud-coords');
  var elHudZoom = document.getElementById('hud-zoom');
  var elErrorBanner = document.getElementById('error-banner');
  var elErrorText = document.getElementById('error-text');
  var elBtnRetry = document.getElementById('btn-retry');
  var elEmptyOverlay = document.getElementById('empty-overlay');
  var elEmptyTitle = document.getElementById('empty-title');
  var elEmptyDesc = document.getElementById('empty-desc');
  var elNoSignalOverlay = document.getElementById('nosignal-overlay');
  var elNoSignalReason = document.getElementById('nosignal-reason');
  var elBtnNoSignalSettings = document.getElementById('btn-nosignal-settings');
  var elDrawer = document.getElementById('settings-drawer');
  var elBtnResetSettings = document.getElementById('btn-reset-settings');
  var elBtnCloseSettings = document.getElementById('btn-close-settings');
  var elMarkerList = document.getElementById('marker-list');
  var elSignalSelect = document.getElementById('set-signal-mode');
  var elPollSelect = document.getElementById('set-poll-ms');
  var elIcoScale = document.getElementById('set-ico-scale');
  var elIcoScaleColonist = document.getElementById('set-ico-scale-colonist');
  var elValIcoScale = document.getElementById('val-ico-scale');
  var elValIcoScaleColonist = document.getElementById('val-ico-scale-colonist');

  // Runtime state
  var state = null;
  var isVisible = true;
  var pollingActive = false;
  var pollTimer = null;
  var rafId = 0;
  var lastRenderMs = 0;
  var fetchInFlight = false;
  var terrainFetchSeq = 0;

  var zoom = 1.0;
  var anchor = { active: false, mapId: -1, x: 0, z: 0, rootSize: 24 };
  var locatorActive = false;
  var dragging = false;
  var dragTarget = null;
  var optimisticHold = null;
  var camSendInFlight = false;
  var camQueuedTarget = null;
  var lastCamSendMs = 0;
  var camFlushTimer = null;

  // 60fps interpolated camera & pawn motion caches
  var camDisplay = { initialized: false, mapId: -1, x: 0, z: 0, halfW: 16, halfH: 10 };
  var pawnMotion = new Map();

  // Computed draw rect of the map inside canvas CSS pixels
  var mapDrawRect = { x: 0, y: 0, w: 1, h: 1 };
  var stageCssW = 1;
  var stageCssH = 1;

  // Terrain image state
  var terrainImg = null;
  var loadedTerrainKey = '';
  var terrainReloadQueued = false;

  // Sprite & Silhouette Image Caches
  var NAMED_SPRITES = [
    'DotGeneric', 'DotTip',
    'DotDiamond', 'DotDiamond1', 'DotDiamond2', 'DotDiamond3',
    'DotEgg', 'DotEgg1', 'DotEgg2', 'DotEgg3',
    'DotPredator', 'DotProjectile',
    'IncapIcon', 'FireA', 'PingBase',
    'statico1', 'statico2', 'statico3'
  ];
  var spriteImages = new Map();
  var silhouetteImages = new Map();
  var tintedCache = new Map();
  var markerPreviewCanvases = new Map();

  function preloadNamedSprites() {
    for (var i = 0; i < NAMED_SPRITES.length; i++) {
      (function (name) {
        var img = new Image();
        img.onload = function () {
          spriteImages.set(name, img);
          if (name === 'DotGeneric' || name === 'DotTip' || name === 'DotDiamond' || name === 'DotEgg' || name === 'DotPredator') {
            redrawAllMarkerPreviews();
          }
        };
        img.onerror = function () {
          console.warn('[MintMinimap] Failed to load texture sprite:', name);
        };
        img.src = URL_TEXTURE + '?name=' + encodeURIComponent(name);
      })(NAMED_SPRITES[i]);
    }
    ensureSilhouetteImage('preview');
  }

  function ensureSilhouetteImage(silKey) {
    var key = silKey || 'preview';
    if (silhouetteImages.has(key)) {
      return silhouetteImages.get(key);
    }
    var rec = { img: null, loading: true };
    silhouetteImages.set(key, rec);
    var img = new Image();
    img.onload = function () {
      rec.img = img;
      rec.loading = false;
      if (key === 'preview') {
        redrawAllMarkerPreviews();
      }
    };
    img.onerror = function () {
      rec.loading = false;
      console.warn('[MintMinimap] Failed to load silhouette image:', key);
    };
    img.src = URL_SILHOUETTE + '?key=' + encodeURIComponent(key);
    return rec;
  }

  function parseHexRgb(hex) {
    if (typeof hex !== 'string') return { r: 255, g: 255, b: 255 };
    var clean = hex.replace('#', '').trim();
    if (clean.length === 3) {
      clean = clean[0] + clean[0] + clean[1] + clean[1] + clean[2] + clean[2];
    }
    if (clean.length !== 6) return { r: 255, g: 255, b: 255 };
    return {
      r: parseInt(clean.slice(0, 2), 16) || 0,
      g: parseInt(clean.slice(2, 4), 16) || 0,
      b: parseInt(clean.slice(4, 6), 16) || 0
    };
  }

  // Exact RGB-multiply tint cache matching RimWorld GUI.color * texture
  function getTintedCanvas(cacheKey, img, hexColor) {
    if (!img || !img.complete || img.naturalWidth <= 0) return null;
    var normHex = (hexColor || '#ffffff').toLowerCase();
    if (normHex === '#ffffff') return img;

    var fullKey = cacheKey + '|' + normHex;
    var cached = tintedCache.get(fullKey);
    if (cached) return cached;

    var w = img.naturalWidth;
    var h = img.naturalHeight;
    var off = document.createElement('canvas');
    off.width = w;
    off.height = h;
    var octx = off.getContext('2d');
    octx.drawImage(img, 0, 0);
    try {
      var imgData = octx.getImageData(0, 0, w, h);
      var d = imgData.data;
      var rgb = parseHexRgb(normHex);
      var cr = rgb.r / 255;
      var cg = rgb.g / 255;
      var cb = rgb.b / 255;
      for (var i = 0; i < d.length; i += 4) {
        if (d[i + 3] === 0) continue;
        d[i] = Math.round(d[i] * cr);
        d[i + 1] = Math.round(d[i + 1] * cg);
        d[i + 2] = Math.round(d[i + 2] * cb);
      }
      octx.putImageData(imgData, 0, 0);
    } catch (err) {
      console.warn('[MintMinimap] Tint multiply failed for', cacheKey, err);
      return img;
    }

    if (tintedCache.size >= MAX_TINT_CACHE) {
      var firstKey = tintedCache.keys().next().value;
      tintedCache.delete(firstKey);
    }
    tintedCache.set(fullKey, off);
    return off;
  }

  // Terrain Query Builder (purely driven by independent WebUI settings)
  function buildTerrainSettingsQuery() {
    var strip = function (hex) {
      return String(hex || '').replace('#', '').toLowerCase();
    };
    return (
      'fog=' + (settings.showFog ? '1' : '0') +
      '&plants=' + (settings.greenify ? '1' : '0') +
      '&realBld=' + (settings.realBuildings ? '1' : '0') +
      '&realTer=' + (settings.naturalTerrain ? '1' : '0') +
      '&realPlt=' + (settings.naturalPlantCol ? '1' : '0') +
      '&cG=' + encodeURIComponent(strip(settings.groundCol)) +
      '&cP=' + encodeURIComponent(strip(settings.plantCol)) +
      '&cE=' + encodeURIComponent(strip(settings.edificeCol)) +
      '&cW=' + encodeURIComponent(strip(settings.waterCol)) +
      '&cF=' + encodeURIComponent(strip(settings.fogCol))
    );
  }

  function requestTerrainIfNeeded(force) {
    if (!state || !state.inGame || !state.mapSize || state.mapSize.x <= 0) return;
    var key = state.mapId + ':' + state.terrainVersion + ':' + buildTerrainSettingsQuery();
    if (!force && key === loadedTerrainKey) return;

    loadedTerrainKey = key;
    var seq = ++terrainFetchSeq;
    var url = URL_TERRAIN + '?' + buildTerrainSettingsQuery() + '&v=' + encodeURIComponent(String(state.mapId) + '_' + String(state.terrainVersion));

    var img = new Image();
    img.onload = function () {
      if (seq !== terrainFetchSeq) return;
      terrainImg = img;
    };
    img.onerror = function () {
      if (seq !== terrainFetchSeq) return;
      loadedTerrainKey = '';
      console.warn('[MintMinimap] Failed to load terrain PNG:', url);
    };
    img.src = url;
  }

  // Error Banner (Fail-Loud Redline 5)
  function showError(msg) {
    elErrorText.textContent = msg;
    elErrorBanner.classList.remove('is-hidden');
  }

  function clearError() {
    elErrorBanner.classList.add('is-hidden');
    elErrorText.textContent = '';
  }

  // Signal Gate Evaluation (independent WebUI setting)
  function evaluateSignalOff() {
    if (!state || !state.inGame || !state.signal) return { off: false, reason: '' };
    var mode = settings.signalMode;
    var effective = 0;
    if (mode === 'follow') {
      effective = Number(state.signal.gamePrereqMode) || 0;
    } else if (mode === 'free') {
      effective = 0;
    } else if (mode === 'comms') {
      effective = 1;
    } else if (mode === 'rimatomics') {
      effective = 2;
    }

    if (effective === 1 && !state.signal.hasCommsConsole) {
      return { off: true, reason: t('noSignalComms') };
    }
    if (effective === 2 && (!state.signal.rimatomicsInstalled || !state.signal.rimatomicsRadarActive)) {
      return { off: true, reason: t('noSignalTacs') };
    }
    return { off: false, reason: '' };
  }

  function scheduleNextPoll(delayMs) {
    if (!pollingActive || !isVisible) return;
    if (pollTimer) {
      clearTimeout(pollTimer);
      pollTimer = null;
    }
    var wait = Math.max(10, Math.round(delayMs));
    pollTimer = setTimeout(function () {
      pollTimer = null;
      fetchState();
    }, wait);
  }

  function syncMotionTargetsFromState(prevMapId) {
    if (!state || !state.inGame || state.worldSelected || !state.mapSize || state.mapSize.x <= 0) {
      pawnMotion.clear();
      camDisplay.initialized = false;
      camDisplay.mapId = -1;
      dragTarget = null;
      optimisticHold = null;
      return;
    }

    if (prevMapId !== state.mapId) {
      pawnMotion.clear();
      camDisplay.initialized = false;
      camDisplay.mapId = state.mapId;
      dragTarget = null;
      optimisticHold = null;
    }

    // Update pawn interpolation targets (snap on spawn or >=12-cell teleport)
    var pawns = Array.isArray(state.pawns) ? state.pawns : [];
    var seenIds = new Set();
    for (var i = 0; i < pawns.length; i++) {
      var p = pawns[i];
      seenIds.add(p.id);
      var m = pawnMotion.get(p.id);
      if (!m) {
        pawnMotion.set(p.id, { x: p.x, z: p.z, tx: p.x, tz: p.z });
      } else {
        var dx = p.x - m.x;
        var dz = p.z - m.z;
        if (dx * dx + dz * dz >= 144) {
          m.x = p.x;
          m.z = p.z;
        }
        m.tx = p.x;
        m.tz = p.z;
      }
    }
    pawnMotion.forEach(function (_, id) {
      if (!seenIds.has(id)) {
        pawnMotion.delete(id);
      }
    });

    // Release optimisticHold cleanly once the in-game camera converges or times out
    if (!dragging && optimisticHold) {
      if (optimisticHold.mapId !== state.mapId) {
        optimisticHold = null;
      } else if (state.camera) {
        var cdx = state.camera.x - optimisticHold.x;
        var cdz = state.camera.z - optimisticHold.z;
        var age = performance.now() - optimisticHold.ts;
        if (cdx * cdx + cdz * cdz <= 0.64 || age > 900) {
          optimisticHold = null;
        }
      }
    }
  }

  // State Fetching (self-paced loop, zero skipped beats)
  function fetchState() {
    if (!isVisible || fetchInFlight) return;
    if (pollTimer) {
      clearTimeout(pollTimer);
      pollTimer = null;
    }
    fetchInFlight = true;
    var reqStartMs = performance.now();
    var url = URL_STATE + (locatorActive ? '?locators=1' : '');

    window
      .fetch(url, { method: 'GET', cache: 'no-store' })
      .then(function (res) {
        if (!res.ok) {
          throw new Error('HTTP ' + res.status + ' ' + (res.statusText || ''));
        }
        return res.json();
      })
      .then(function (data) {
        fetchInFlight = false;
        if (!data || typeof data !== 'object' || data.inGame === undefined) {
          console.warn('[MintMinimap] Unexpected /state payload keys:', data ? Object.keys(data) : data);
          showError(t('errSchemaMismatch'));
          scheduleNextPoll(Math.max(400, settings.pollMs || 100));
          return;
        }
        clearError();
        var prevMapId = state ? state.mapId : -1;
        state = data;
        if (prevMapId !== state.mapId && anchor.active && anchor.mapId !== state.mapId) {
          anchor.active = false;
          syncToolbarState();
        }
        syncMotionTargetsFromState(prevMapId);
        if (terrainReloadQueued) {
          terrainReloadQueued = false;
          requestTerrainIfNeeded(true);
        } else {
          requestTerrainIfNeeded(false);
        }
        updateHudAndOverlays();
        var elapsed = performance.now() - reqStartMs;
        scheduleNextPoll((settings.pollMs || 100) - elapsed);
      })
      .catch(function (err) {
        fetchInFlight = false;
        console.warn('[MintMinimap] GET /state failed:', err);
        showError(t('errApi', err && err.message ? err.message : String(err)));
        scheduleNextPoll(Math.max(500, settings.pollMs || 100));
      });
  }

  function updateHudAndOverlays() {
    if (!state) return;

    // Toolbar badge
    if (!state.inGame) {
      elStatusBadge.textContent = t('mainMenuTag');
      elEmptyTitle.textContent = t('waitingMap');
      elEmptyDesc.textContent = t('waitingMapDesc');
      elEmptyOverlay.classList.remove('is-hidden');
      elNoSignalOverlay.classList.add('is-hidden');
      elHudCoords.classList.add('is-hidden');
      elHudZoom.classList.add('is-hidden');
      updatePills();
      return;
    }

    if (state.worldSelected) {
      elStatusBadge.textContent = t('worldTag');
      elEmptyTitle.textContent = t('worldViewTitle');
      elEmptyDesc.textContent = t('worldViewDesc');
      elEmptyOverlay.classList.remove('is-hidden');
      elNoSignalOverlay.classList.add('is-hidden');
      elHudCoords.classList.add('is-hidden');
      elHudZoom.classList.add('is-hidden');
      updatePills();
      return;
    }

    elEmptyOverlay.classList.add('is-hidden');

    var label = state.mapName || 'Mint Minimap';
    if (state.paused) {
      label += ' · ' + t('pausedTag');
    }
    elStatusBadge.textContent = label;

    var sig = evaluateSignalOff();
    if (sig.off) {
      elNoSignalReason.textContent = sig.reason;
      elNoSignalOverlay.classList.remove('is-hidden');
      elHudCoords.classList.add('is-hidden');
      elHudZoom.classList.add('is-hidden');
    } else {
      elNoSignalOverlay.classList.add('is-hidden');
      if (settings.coords && state.camera) {
        elHudCoords.textContent = String(state.camera.mapX) + ' × ' + String(state.camera.mapZ);
        elHudCoords.classList.remove('is-hidden');
      } else {
        elHudCoords.classList.add('is-hidden');
      }
      if (zoom > 1.01) {
        elHudZoom.textContent = zoom.toFixed(1) + 'x';
        elHudZoom.classList.remove('is-hidden');
      } else {
        elHudZoom.classList.add('is-hidden');
      }
    }

    updatePills();
  }

  function updatePills() {
    if (anchor.active && state && state.inGame && anchor.mapId === state.mapId) {
      elPillAnchor.textContent = t('anchorPill', Math.round(anchor.x), Math.round(anchor.z));
      elPillAnchor.classList.remove('is-hidden');
    } else {
      elPillAnchor.classList.add('is-hidden');
    }

    if (locatorActive && state && state.inGame) {
      var loc = state.locator;
      if (loc && loc.activeDefLabel) {
        var visibleCount = 0;
        var items = Array.isArray(loc.items) ? loc.items : [];
        for (var i = 0; i < items.length; i++) {
          if (!settings.showFog || !items[i].fogged) visibleCount++;
        }
        elPillLocator.textContent = t('locatorPill', loc.activeDefLabel, visibleCount);
      } else {
        elPillLocator.textContent = t('locatorEmpty');
      }
      elPillLocator.classList.remove('is-hidden');
    } else {
      elPillLocator.classList.add('is-hidden');
    }
  }

  // Camera Glide Write Endpoint (0ms local tracking + coalesced latest-target sender)
  function clampToCameraBounds(x, z) {
    var mx = state.mapSize.x;
    var mz = state.mapSize.z;
    var minX = mx > 4 ? 2 : 0;
    var maxX = mx > 4 ? mx - 2 : mx;
    var minZ = mz > 4 ? 2 : 0;
    var maxZ = mz > 4 ? mz - 2 : mz;
    return {
      x: Math.max(minX, Math.min(maxX, x)),
      z: Math.max(minZ, Math.min(maxZ, z))
    };
  }

  function flushCameraSendIfReady() {
    if (!camQueuedTarget || camSendInFlight) return;
    var now = performance.now();
    var minInterval = camQueuedTarget.drag ? 40 : 0;
    var elapsed = now - lastCamSendMs;
    if (elapsed < minInterval) {
      if (!camFlushTimer) {
        camFlushTimer = setTimeout(function () {
          camFlushTimer = null;
          flushCameraSendIfReady();
        }, Math.max(4, Math.ceil(minInterval - elapsed)));
      }
      return;
    }

    if (camFlushTimer) {
      clearTimeout(camFlushTimer);
      camFlushTimer = null;
    }

    var next = camQueuedTarget;
    camQueuedTarget = null;
    camSendInFlight = true;
    lastCamSendMs = now;

    var body = {
      x: Number(next.x.toFixed(2)),
      z: Number(next.z.toFixed(2)),
      drag: Boolean(next.drag)
    };
    if (typeof next.rootSize === 'number' && next.rootSize > 0) {
      body.rootSize = Number(next.rootSize.toFixed(2));
    }

    window
      .fetch(URL_CAMERA_SET, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body)
      })
      .then(function (res) {
        if (!res.ok) {
          throw new Error('HTTP ' + res.status);
        }
        return res.json();
      })
      .then(function () {
        camSendInFlight = false;
        flushCameraSendIfReady();
      })
      .catch(function (err) {
        camSendInFlight = false;
        console.warn('[MintMinimap] POST /camera/set failed:', err);
        showError(t('errCameraJump', err && err.message ? err.message : String(err)));
        flushCameraSendIfReady();
      });
  }

  function queueCameraMove(x, z, rootSize, isDrag) {
    if (!state || !state.inGame || !state.mapSize || state.mapSize.x <= 0) return;
    var clamped = clampToCameraBounds(x, z);
    var now = performance.now();

    if (isDrag) {
      dragTarget = { x: clamped.x, z: clamped.z, mapId: state.mapId };
    }
    optimisticHold = { x: clamped.x, z: clamped.z, mapId: state.mapId, ts: now };

    if (settings.coords) {
      elHudCoords.textContent = String(Math.floor(clamped.x)) + ' × ' + String(Math.floor(clamped.z));
    }

    camQueuedTarget = {
      x: clamped.x,
      z: clamped.z,
      rootSize: rootSize,
      drag: Boolean(isDrag)
    };
    flushCameraSendIfReady();
  }

  // Canvas Layout & Sizing
  function resizeCanvas() {
    var rect = elStage.getBoundingClientRect();
    stageCssW = Math.max(1, Math.floor(rect.width));
    stageCssH = Math.max(1, Math.floor(rect.height));
    var dpr = Math.min(window.devicePixelRatio || 1, 2);
    var targetW = Math.round(stageCssW * dpr);
    var targetH = Math.round(stageCssH * dpr);
    if (elCanvas.width !== targetW || elCanvas.height !== targetH) {
      elCanvas.width = targetW;
      elCanvas.height = targetH;
    }
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  }

  function computeMapDrawRect(mapX, mapZ, camX, camZ) {
    var aspect = mapZ / mapX;
    var baseW, baseH;
    if (stageCssW * aspect <= stageCssH) {
      baseW = stageCssW;
      baseH = stageCssW * aspect;
    } else {
      baseH = stageCssH;
      baseW = stageCssH / aspect;
    }

    var w = baseW * zoom;
    var h = baseH * zoom;
    var x = (stageCssW - w) * 0.5;
    var y = (stageCssH - h) * 0.5;

    if (zoom > 1.001 && !anchor.active) {
      var u = Math.max(0, Math.min(1, camX / mapX));
      var v = Math.max(0, Math.min(1, 1 - camZ / mapZ));
      x = stageCssW * 0.5 - w * u;
      y = stageCssH * 0.5 - h * v;
      if (w <= stageCssW) {
        x = (stageCssW - w) * 0.5;
      } else {
        x = Math.min(0, Math.max(stageCssW - w, x));
      }
      if (h <= stageCssH) {
        y = (stageCssH - h) * 0.5;
      } else {
        y = Math.min(0, Math.max(stageCssH - h, y));
      }
    }

    mapDrawRect.x = x;
    mapDrawRect.y = y;
    mapDrawRect.w = w;
    mapDrawRect.h = h;
  }

  function worldToCanvas(wx, wz, mapX, mapZ) {
    var nx = Math.max(0, Math.min(1, wx / mapX));
    var nz = Math.max(0, Math.min(1, wz / mapZ));
    return {
      x: mapDrawRect.x + nx * mapDrawRect.w,
      y: mapDrawRect.y + (1 - nz) * mapDrawRect.h
    };
  }

  function canvasToWorld(px, py, mapX, mapZ) {
    var nx = (px - mapDrawRect.x) / Math.max(1, mapDrawRect.w);
    var nz = 1 - (py - mapDrawRect.y) / Math.max(1, mapDrawRect.h);
    return {
      x: Math.max(0, Math.min(mapX, nx * mapX)),
      z: Math.max(0, Math.min(mapZ, nz * mapZ))
    };
  }

  // Exact Marker Renderer (1:1 faithful to MainTabWindow_MiniMap.DrawMarker)
  function drawMarkerOnCtx(targetCtx, cx, cy, colHex, markerStyle, scale, rot, silKey, silScale) {
    var s = scale;
    var style = markerStyle;

    if (style === 6) {
      s = Math.max(1.55, s);
      var predImg = spriteImages.get('DotPredator');
      var predSize = Math.round(11 * s);
      if (predImg) {
        var tintedPred = getTintedCanvas('DotPredator', predImg, colHex);
        if (tintedPred) {
          targetCtx.drawImage(tintedPred, Math.round(cx - predSize / 2), Math.round(cy - predSize / 2), predSize, predSize);
          return;
        }
      }
      style = 1;
    }

    var baseSize = Math.round(11 * s);
    if (baseSize < 2) return;

    if (style === 5) {
      var silRec = ensureSilhouetteImage(silKey || 'preview');
      if (silRec && silRec.img && silRec.img.complete && silRec.img.naturalWidth > 0) {
        var clampedDraw = typeof silScale === 'number' && silScale > 0 ? Math.max(1.4, Math.min(3.0, silScale)) : 2.4;
        var silSize = Math.round(baseSize * clampedDraw * 0.75);
        var tintedSil = getTintedCanvas('sil:' + (silKey || 'preview'), silRec.img, colHex);
        if (tintedSil) {
          var drawX = Math.round(cx - silSize / 2);
          var drawY = Math.round(cy - silSize / 2);
          if (rot === 3) {
            targetCtx.save();
            targetCtx.translate(Math.round(cx), Math.round(cy));
            targetCtx.scale(-1, 1);
            targetCtx.drawImage(tintedSil, -Math.round(silSize / 2), -Math.round(silSize / 2), silSize, silSize);
            targetCtx.restore();
          } else {
            targetCtx.drawImage(tintedSil, drawX, drawY, silSize, silSize);
          }
          return;
        }
      }
      style = 1;
    }

    var half = baseSize / 2;
    var x0 = Math.round(cx - half);
    var y0 = Math.round(cy - half);

    if (style === 0) {
      var dot0 = spriteImages.get('DotGeneric');
      var tip0 = spriteImages.get('DotTip');
      if (dot0) {
        var tDot0 = getTintedCanvas('DotGeneric', dot0, colHex);
        if (tDot0) targetCtx.drawImage(tDot0, x0, y0, baseSize, baseSize);
      } else {
        drawFallbackCircle(targetCtx, cx, cy, half * 0.85, colHex);
      }
      if (tip0) {
        var tipSize = Math.max(2, Math.round(baseSize * 0.3));
        targetCtx.drawImage(tip0, Math.round(cx - tipSize / 2), Math.round(cy - tipSize / 2), tipSize, tipSize);
      } else {
        drawFallbackCircle(targetCtx, cx, cy, Math.max(1.2, half * 0.28), '#ffffff');
      }
      return;
    }

    if (style === 1) {
      var dot1 = spriteImages.get('DotGeneric');
      if (dot1) {
        var tDot1 = getTintedCanvas('DotGeneric', dot1, colHex);
        if (tDot1) targetCtx.drawImage(tDot1, x0, y0, baseSize, baseSize);
      } else {
        drawFallbackCircle(targetCtx, cx, cy, half * 0.85, colHex);
      }
      return;
    }

    if (style === 2 || style === 3) {
      var prefix = style === 2 ? 'DotDiamond' : 'DotEgg';
      var rIdx = rot >= 0 && rot <= 3 ? rot : 0;
      var sprName = rIdx === 0 ? prefix : prefix + rIdx;
      var dirImg = spriteImages.get(sprName) || spriteImages.get(prefix);
      if (dirImg) {
        var tDir = getTintedCanvas(sprName, dirImg, colHex);
        if (tDir) {
          targetCtx.drawImage(tDir, x0, y0, baseSize, baseSize);
          return;
        }
      }
      drawFallbackCircle(targetCtx, cx, cy, half * 0.8, colHex);
      return;
    }

    if (style === 4) {
      var tip4 = spriteImages.get('DotTip');
      if (tip4) {
        targetCtx.drawImage(tip4, x0, y0, baseSize, baseSize);
        var inner4 = Math.max(2, Math.round(baseSize * 0.7));
        var tInner4 = getTintedCanvas('DotTip', tip4, colHex);
        if (tInner4) {
          targetCtx.drawImage(tInner4, Math.round(cx - inner4 / 2), Math.round(cy - inner4 / 2), inner4, inner4);
        }
      } else {
        drawFallbackCircle(targetCtx, cx, cy, half * 0.9, '#ffffff');
        drawFallbackCircle(targetCtx, cx, cy, half * 0.63, colHex);
      }
    }
  }

  function drawFallbackCircle(targetCtx, cx, cy, r, fill) {
    targetCtx.fillStyle = fill;
    targetCtx.beginPath();
    targetCtx.arc(cx, cy, Math.max(1.5, r), 0, Math.PI * 2);
    targetCtx.fill();
  }

  // Main Render Loop (60fps when visible & in-game; paused when minimized)
  function renderFrame(nowMs) {
    if (!isVisible) {
      rafId = 0;
      return;
    }

    resizeCanvas();
    ctx.clearRect(0, 0, stageCssW, stageCssH);

    if (!state || !state.inGame || state.worldSelected || !state.mapSize || state.mapSize.x <= 0) {
      rafId = window.requestAnimationFrame(renderFrame);
      return;
    }

    var sig = evaluateSignalOff();
    if (sig.off) {
      var frameIdx = Math.floor(nowMs / 120) % 3;
      var staticImg = spriteImages.get('statico' + (frameIdx + 1));
      if (staticImg && staticImg.complete && staticImg.naturalWidth > 0) {
        ctx.imageSmoothingEnabled = false;
        ctx.drawImage(staticImg, 0, 0, stageCssW, stageCssH);
      } else {
        ctx.fillStyle = '#11141a';
        ctx.fillRect(0, 0, stageCssW, stageCssH);
      }
      rafId = window.requestAnimationFrame(renderFrame);
      return;
    }

    var dt = lastRenderMs > 0
      ? Math.min(0.05, Math.max(0.001, (nowMs - lastRenderMs) * 0.001))
      : 0.016;
    lastRenderMs = nowMs;

    var mapX = state.mapSize.x;
    var mapZ = state.mapSize.z;
    var cam = state.camera || { x: mapX / 2, z: mapZ / 2, rootSize: 24, viewRect: null };
    var vr = cam.viewRect;
    var targetHalfW = vr ? Math.max(1, (vr.maxX - vr.minX) * 0.5) : 16;
    var targetHalfH = vr ? Math.max(1, (vr.maxZ - vr.minZ) * 0.5) : 10;

    if (!camDisplay.initialized || camDisplay.mapId !== state.mapId) {
      camDisplay.initialized = true;
      camDisplay.mapId = state.mapId;
      camDisplay.x = cam.x;
      camDisplay.z = cam.z;
      camDisplay.halfW = targetHalfW;
      camDisplay.halfH = targetHalfH;
    } else {
      if (dragging && dragTarget && dragTarget.mapId === state.mapId) {
        if (zoom <= 1.001) {
          // 1:1 zero-latency cursor lock while dragging full map
          camDisplay.x = dragTarget.x;
          camDisplay.z = dragTarget.z;
        } else {
          // Smooth follow when zoomed in to prevent viewport feedback oscillation
          var dragZoomAlpha = 1 - Math.exp(-14 * dt);
          camDisplay.x += (dragTarget.x - camDisplay.x) * dragZoomAlpha;
          camDisplay.z += (dragTarget.z - camDisplay.z) * dragZoomAlpha;
        }
      } else if (optimisticHold && optimisticHold.mapId === state.mapId) {
        var holdAlpha = 1 - Math.exp(-22 * dt);
        camDisplay.x += (optimisticHold.x - camDisplay.x) * holdAlpha;
        camDisplay.z += (optimisticHold.z - camDisplay.z) * holdAlpha;
      } else {
        var cdx = cam.x - camDisplay.x;
        var cdz = cam.z - camDisplay.z;
        if (cdx * cdx + cdz * cdz >= 4225) {
          // Instant snap for cross-map jumps (>= 65 cells)
          camDisplay.x = cam.x;
          camDisplay.z = cam.z;
        } else {
          var pollHz = 1000 / Math.max(50, settings.pollMs || 100);
          var camAlpha = 1 - Math.exp(-Math.max(10, pollHz * 1.5) * dt);
          camDisplay.x += cdx * camAlpha;
          camDisplay.z += cdz * camAlpha;
        }
      }

      var sizeAlpha = 1 - Math.exp(-18 * dt);
      camDisplay.halfW += (targetHalfW - camDisplay.halfW) * sizeAlpha;
      camDisplay.halfH += (targetHalfH - camDisplay.halfH) * sizeAlpha;
    }

    var effCamX = camDisplay.x;
    var effCamZ = camDisplay.z;

    computeMapDrawRect(mapX, mapZ, effCamX, effCamZ);

    // Background around map aspect margins
    ctx.fillStyle = '#090b0f';
    ctx.fillRect(0, 0, stageCssW, stageCssH);

    ctx.save();
    ctx.beginPath();
    ctx.rect(mapDrawRect.x, mapDrawRect.y, mapDrawRect.w, mapDrawRect.h);
    ctx.clip();

    // 1. Base terrain PNG (crisp pixel art, FilterMode.Point)
    if (terrainImg && terrainImg.complete && terrainImg.naturalWidth > 0) {
      ctx.imageSmoothingEnabled = false;
      ctx.drawImage(terrainImg, mapDrawRect.x, mapDrawRect.y, mapDrawRect.w, mapDrawRect.h);
      ctx.imageSmoothingEnabled = true;
    } else {
      ctx.fillStyle = settings.groundCol || '#07080d';
      ctx.fillRect(mapDrawRect.x, mapDrawRect.y, mapDrawRect.w, mapDrawRect.h);
    }

    var nowSec = nowMs * 0.001;
    var mCfg = settings.markers;
    var pawnRate = Math.max(8, (1000 / Math.max(50, settings.pollMs || 100)) * 1.45);
    var pawnAlpha = 1 - Math.exp(-pawnRate * dt);

    // 2. Pawns (matching MainTabWindow_MiniMap.DrawAllPawns exact order & rules, 60fps interpolated)
    var pawns = Array.isArray(state.pawns) ? state.pawns : [];
    var selectedPawns = [];
    for (var i = 0; i < pawns.length; i++) {
      var p = pawns[i];
      var pm = pawnMotion.get(p.id);
      var pxWorld = p.x;
      var pzWorld = p.z;
      if (pm) {
        pm.x += (pm.tx - pm.x) * pawnAlpha;
        pm.z += (pm.tz - pm.z) * pawnAlpha;
        pxWorld = pm.x;
        pzWorld = pm.z;
      }

      if (settings.showFog && p.fogged) continue;
      if (p.selected) selectedPawns.push({ p: p, x: pxWorld, z: pzWorld });

      var pos = worldToCanvas(pxWorld, pzWorld, mapX, mapZ);

      if (p.cat === 'colonist') {
        if (!settings.showColonists) continue;
        if (p.downed) {
          var incapImg = spriteImages.get('IncapIcon');
          var pulse = 0.65 + 0.35 * Math.sin(nowSec * Math.PI * 2);
          var incapSize = Math.round(32 * 0.5 * pulse * settings.icoScaleColonist);
          if (incapImg && incapImg.complete && incapImg.naturalWidth > 0) {
            ctx.drawImage(incapImg, Math.round(pos.x - incapSize / 2), Math.round(pos.y - incapSize / 2), incapSize, incapSize);
          } else {
            drawFallbackCircle(ctx, pos.x, pos.y, Math.max(4, incapSize * 0.35), '#ff5555');
          }
        } else {
          drawMarkerOnCtx(ctx, pos.x, pos.y, mCfg.colonist.col, mCfg.colonist.marker, settings.icoScaleColonist, p.rot, p.silKey, p.silScale);
        }
      } else if (p.cat === 'prisoner') {
        if (!settings.showPrisoners) continue;
        drawMarkerOnCtx(ctx, pos.x, pos.y, mCfg.prisoner.col, mCfg.prisoner.marker, settings.icoScale, p.rot, p.silKey, p.silScale);
      } else if (p.cat === 'hostile') {
        if (!settings.showHostiles) continue;
        var hCol = settings.factionColours && p.factionCol ? p.factionCol : mCfg.hostile.col;
        drawMarkerOnCtx(ctx, pos.x, pos.y, hCol, mCfg.hostile.marker, settings.icoScale, p.rot, p.silKey, p.silScale);
      } else if (p.cat === 'colonyAnimal') {
        if (!settings.showColonyAnimals) continue;
        drawMarkerOnCtx(ctx, pos.x, pos.y, mCfg.colonyAnimal.col, mCfg.colonyAnimal.marker, settings.icoScale, p.rot, p.silKey, p.silScale);
      } else if (p.cat === 'animal') {
        if (settings.showPredators && p.isPredator) {
          drawMarkerOnCtx(ctx, pos.x, pos.y, mCfg.predator.col, mCfg.predator.marker, settings.icoScale, p.rot, p.silKey, p.silScale);
        } else if (settings.showAnimals) {
          drawMarkerOnCtx(ctx, pos.x, pos.y, mCfg.animal.col, mCfg.animal.marker, settings.icoScale, p.rot, p.silKey, p.silScale);
        }
      } else {
        if (!settings.showFriendlies) continue;
        var fCol = settings.factionColours && p.factionCol ? p.factionCol : mCfg.friendly.col;
        drawMarkerOnCtx(ctx, pos.x, pos.y, fCol, mCfg.friendly.marker, settings.icoScale, p.rot, p.silKey, p.silScale);
      }
    }

    // Selected pawns white highlight on top (matching DrawAllPawns lines 1327-1333)
    if (settings.showColonists && selectedPawns.length > 0) {
      for (var s = 0; s < selectedPawns.length; s++) {
        var spEntry = selectedPawns[s];
        var sp = spEntry.p;
        var spos = worldToCanvas(spEntry.x, spEntry.z, mapX, mapZ);
        drawMarkerOnCtx(ctx, spos.x, spos.y, '#ffffff', mCfg.colonist.marker, settings.icoScaleColonist * 1.4, sp.rot, sp.silKey, sp.silScale);
      }
    }

    // 3. Same-Thing Locators (SneakyFinder)
    var projImg = spriteImages.get('DotProjectile');
    if (locatorActive && state.locator && Array.isArray(state.locator.items)) {
      var locSize = Math.max(4, Math.round(32 * settings.icoScale * 0.3));
      for (var l = 0; l < state.locator.items.length; l++) {
        var li = state.locator.items[l];
        if (settings.showFog && li.fogged) continue;
        var lpos = worldToCanvas(li.x, li.z, mapX, mapZ);
        if (projImg && projImg.complete && projImg.naturalWidth > 0) {
          ctx.drawImage(projImg, Math.round(lpos.x - locSize / 2), Math.round(lpos.y - locSize / 2), locSize, locSize);
        } else {
          drawFallbackCircle(ctx, lpos.x, lpos.y, locSize * 0.35, '#ffe066');
        }
      }
    }

    // 4. Fires (flickering FireA matching MainTabWindow_MiniMap.DrawFires)
    if (settings.showFires && Array.isArray(state.fires)) {
      var fireImg = spriteImages.get('FireA');
      for (var f = 0; f < state.fires.length; f++) {
        var fire = state.fires[f];
        var fpos = worldToCanvas(fire.x, fire.z, mapX, mapZ);
        var flick = (Math.sin((nowSec + 397 * (fire.id % 571)) * 4) + 1) * 0.2;
        var fScale = 0.3 + flick * 0.7;
        var fSize = Math.max(5, Math.round(64 * 0.18 * fScale));
        if (fireImg && fireImg.complete && fireImg.naturalWidth > 0) {
          ctx.drawImage(fireImg, Math.round(fpos.x - fSize / 2), Math.round(fpos.y - fSize / 2), fSize, fSize);
        } else {
          drawFallbackCircle(ctx, fpos.x, fpos.y, fSize * 0.4, '#ff7722');
        }
      }
    }

    // 5. Projectiles & ActiveTransporters (Drop Pods)
    var projs = Array.isArray(state.projectiles) ? state.projectiles : [];
    for (var pr = 0; pr < projs.length; pr++) {
      var item = projs[pr];
      if (settings.showFog && item.fogged) continue;
      var pScale = 0;
      if (item.kind === 'small' && settings.smallArmsFire) pScale = 0.5;
      else if (item.kind === 'overhead' && settings.showProjectiles) pScale = 1.0;
      else if (item.kind === 'pod' && settings.showProjectiles) pScale = settings.icoScale * 0.3;
      if (pScale <= 0) continue;

      var prPos = worldToCanvas(item.x, item.z, mapX, mapZ);
      var prSize = Math.max(3, Math.round(24 * pScale));
      if (projImg && projImg.complete && projImg.naturalWidth > 0) {
        ctx.drawImage(projImg, Math.round(prPos.x - prSize / 2), Math.round(prPos.y - prSize / 2), prSize, prSize);
      } else {
        drawFallbackCircle(ctx, prPos.x, prPos.y, prSize * 0.35, '#ffffff');
      }
    }

    // 6. Camera Viewport Rect (matching MainTabWindow_MiniMap.DrawCam, 60fps interpolated)
    if (cam && cam.viewRect) {
      var halfW = Math.max(2, (camDisplay.halfW / mapX) * mapDrawRect.w);
      var halfH = Math.max(2, (camDisplay.halfH / mapZ) * mapDrawRect.h);
      var cpos = worldToCanvas(effCamX, effCamZ, mapX, mapZ);
      var rx = Math.round(cpos.x - halfW) + 0.5;
      var ry = Math.round(cpos.y - halfH) + 0.5;
      var rw = Math.round(halfW * 2);
      var rh = Math.round(halfH * 2);

      ctx.strokeStyle = 'rgba(0, 0, 0, 0.35)';
      ctx.lineWidth = 1;
      ctx.strokeRect(rx + 1, ry + 1, rw, rh);

      ctx.strokeStyle = '#9a9a9a';
      ctx.lineWidth = 1;
      ctx.strokeRect(rx, ry, rw, rh);
    }

    // 7. Anchor Pin visual indicator (when active on current map)
    if (anchor.active && anchor.mapId === state.mapId) {
      var apos = worldToCanvas(anchor.x, anchor.z, mapX, mapZ);
      ctx.strokeStyle = '#ffd666';
      ctx.lineWidth = 1.5;
      ctx.beginPath();
      ctx.moveTo(apos.x - 6, apos.y);
      ctx.lineTo(apos.x + 6, apos.y);
      ctx.moveTo(apos.x, apos.y - 6);
      ctx.lineTo(apos.x, apos.y + 6);
      ctx.stroke();
      ctx.beginPath();
      ctx.arc(apos.x, apos.y, 4, 0, Math.PI * 2);
      ctx.stroke();
    }

    // 8. Pings (MotePlayerPing + independent WebUI Attack Alerts)
    var pings = Array.isArray(state.pings) ? state.pings : [];
    var pingImg = spriteImages.get('PingBase');
    for (var pg = 0; pg < pings.length; pg++) {
      var ping = pings[pg];
      if (ping.source === 'webAlert' && !settings.attackAlerts) continue;
      var pgPos = worldToCanvas(ping.x, ping.z, mapX, mapZ);
      var pgSize = Math.max(8, Math.round(64 * 0.14 * Math.max(0.4, ping.scale || 1)));
      if (pingImg && pingImg.complete && pingImg.naturalWidth > 0) {
        var tintedPing = getTintedCanvas('PingBase', pingImg, ping.col || '#ffff00');
        if (tintedPing) {
          ctx.drawImage(tintedPing, Math.round(pgPos.x - pgSize / 2), Math.round(pgPos.y - pgSize / 2), pgSize, pgSize);
          continue;
        }
      }
      ctx.strokeStyle = ping.col || '#ffff00';
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(pgPos.x, pgPos.y, pgSize * 0.45, 0, Math.PI * 2);
      ctx.stroke();
    }

    ctx.restore();

    // Subtle crisp map boundary so dark ground/fog edges stay clearly delineated
    ctx.strokeStyle = 'rgba(255, 255, 255, 0.14)';
    ctx.lineWidth = 1;
    ctx.strokeRect(
      Math.round(mapDrawRect.x) + 0.5,
      Math.round(mapDrawRect.y) + 0.5,
      Math.max(1, Math.round(mapDrawRect.w) - 1),
      Math.max(1, Math.round(mapDrawRect.h) - 1)
    );

    rafId = window.requestAnimationFrame(renderFrame);
  }

  // Pointer & Wheel Interactions on Canvas
  function handlePointerMove(ev, isDrag) {
    if (!state || !state.inGame || state.worldSelected || !state.mapSize || state.mapSize.x <= 0) return;
    if (evaluateSignalOff().off) return;

    if (anchor.active && anchor.mapId === state.mapId) {
      queueCameraMove(anchor.x, anchor.z, anchor.rootSize, false);
      return;
    }

    var rect = elCanvas.getBoundingClientRect();
    var px = ev.clientX - rect.left;
    var py = ev.clientY - rect.top;
    var wpos = canvasToWorld(px, py, state.mapSize.x, state.mapSize.z);
    queueCameraMove(wpos.x, wpos.z, null, isDrag);
  }

  elCanvas.addEventListener('pointerdown', function (ev) {
    if (ev.button !== 0) return;
    if (!state || !state.inGame || state.worldSelected) return;
    if (anchor.active && anchor.mapId === state.mapId) {
      handlePointerMove(ev, false);
      return;
    }
    dragging = true;
    try { elCanvas.setPointerCapture(ev.pointerId); } catch (_) {}
    handlePointerMove(ev, true);
  });

  elCanvas.addEventListener('pointermove', function (ev) {
    if (!dragging) return;
    if (anchor.active) return;
    handlePointerMove(ev, true);
  });

  function stopDrag(ev) {
    if (!dragging) return;
    dragging = false;
    try { elCanvas.releasePointerCapture(ev.pointerId); } catch (_) {}
    if (dragTarget && state && state.inGame && dragTarget.mapId === state.mapId) {
      queueCameraMove(dragTarget.x, dragTarget.z, null, false);
    }
    dragTarget = null;
  }
  elCanvas.addEventListener('pointerup', stopDrag);
  elCanvas.addEventListener('pointercancel', stopDrag);

  function setZoom(nextZoom) {
    zoom = Math.max(MIN_ZOOM, Math.min(MAX_ZOOM, Math.round(nextZoom * 10) / 10));
    elBtnZoomReset.textContent = zoom.toFixed(1) + 'x';
    updateHudAndOverlays();
  }

  elCanvas.addEventListener('wheel', function (ev) {
    if (anchor.active) return;
    ev.preventDefault();
    var factor = ev.deltaY < 0 ? 1.2 : 1 / 1.2;
    setZoom(zoom * factor);
  }, { passive: false });

  elBtnZoomIn.addEventListener('click', function () {
    setZoom(zoom * 1.25);
  });
  elBtnZoomOut.addEventListener('click', function () {
    setZoom(zoom / 1.25);
  });
  elBtnZoomReset.addEventListener('click', function () {
    setZoom(1.0);
  });

  // Toolbar Actions
  function syncToolbarState() {
    elBtnAnchor.classList.toggle('is-active', anchor.active);
    elBtnAnchor.setAttribute('aria-pressed', anchor.active ? 'true' : 'false');
    elBtnLocator.classList.toggle('is-active', locatorActive);
    elBtnLocator.setAttribute('aria-pressed', locatorActive ? 'true' : 'false');
    updatePills();
  }

  elBtnAnchor.addEventListener('click', function () {
    if (anchor.active) {
      anchor.active = false;
    } else if (state && state.inGame && state.camera) {
      anchor.active = true;
      anchor.mapId = state.mapId;
      anchor.x = state.camera.x;
      anchor.z = state.camera.z;
      anchor.rootSize = state.camera.rootSize || 24;
    }
    syncToolbarState();
  });

  elBtnLocator.addEventListener('click', function () {
    locatorActive = !locatorActive;
    syncToolbarState();
    fetchState();
  });

  function setHelpOpen(open) {
    if (!elHelpPopover || !elBtnHelp) return;
    if (open) {
      setDrawerOpen(false);
    }
    elHelpPopover.classList.toggle('is-hidden', !open);
    elBtnHelp.classList.toggle('is-active', open);
    elBtnHelp.setAttribute('aria-expanded', open ? 'true' : 'false');
  }

  function setDrawerOpen(open) {
    if (open && elHelpPopover && !elHelpPopover.classList.contains('is-hidden')) {
      setHelpOpen(false);
    }
    elDrawer.classList.toggle('is-hidden', !open);
    elBtnSettings.classList.toggle('is-active', open);
    elBtnSettings.setAttribute('aria-expanded', open ? 'true' : 'false');
    if (open) {
      redrawAllMarkerPreviews();
    }
  }

  elBtnSettings.addEventListener('click', function () {
    setDrawerOpen(elDrawer.classList.contains('is-hidden'));
  });
  elBtnCloseSettings.addEventListener('click', function () {
    setDrawerOpen(false);
  });
  elBtnNoSignalSettings.addEventListener('click', function () {
    setDrawerOpen(true);
  });
  if (elBtnHelp) {
    elBtnHelp.addEventListener('click', function (ev) {
      ev.stopPropagation();
      setHelpOpen(elHelpPopover.classList.contains('is-hidden'));
    });
  }
  if (elBtnCloseHelp) {
    elBtnCloseHelp.addEventListener('click', function () {
      setHelpOpen(false);
    });
  }
  document.addEventListener('click', function (ev) {
    if (!elHelpPopover || elHelpPopover.classList.contains('is-hidden')) return;
    if (elHelpPopover.contains(ev.target) || (elBtnHelp && elBtnHelp.contains(ev.target))) return;
    setHelpOpen(false);
  });
  document.addEventListener('keydown', function (ev) {
    if (ev.key !== 'Escape') return;
    if (elHelpPopover && !elHelpPopover.classList.contains('is-hidden')) {
      setHelpOpen(false);
    } else if (!elDrawer.classList.contains('is-hidden')) {
      setDrawerOpen(false);
    }
  });
  elBtnRetry.addEventListener('click', function () {
    fetchState();
  });

  // Independent Settings Drawer Construction & Binding
  var MARKER_ROWS = [
    { key: 'colonist', labelKey: 'colonists' },
    { key: 'hostile', labelKey: 'hostiles' },
    { key: 'animal', labelKey: 'wildlife' },
    { key: 'predator', labelKey: 'predators' },
    { key: 'prisoner', labelKey: 'prisoners' },
    { key: 'friendly', labelKey: 'friendlies' },
    { key: 'colonyAnimal', labelKey: 'colonyAnimals' }
  ];

  function buildMarkerRowsDom() {
    elMarkerList.innerHTML = '';
    markerPreviewCanvases.clear();

    for (var i = 0; i < MARKER_ROWS.length; i++) {
      (function (item) {
        var row = document.createElement('div');
        row.className = 'marker-row';

        var lbl = document.createElement('span');
        lbl.className = 'marker-row-label';
        lbl.setAttribute('data-i18n', item.labelKey);
        lbl.textContent = t(item.labelKey);

        var prevCanvas = document.createElement('canvas');
        prevCanvas.className = 'marker-preview';
        prevCanvas.width = 22;
        prevCanvas.height = 22;
        markerPreviewCanvases.set(item.key, prevCanvas);

        var sel = document.createElement('select');
        sel.className = 'marker-style-select';
        for (var s = 0; s <= 6; s++) {
          var opt = document.createElement('option');
          opt.value = String(s);
          opt.textContent = t('style' + s);
          sel.appendChild(opt);
        }
        sel.value = String(settings.markers[item.key].marker);
        sel.addEventListener('change', function () {
          settings.markers[item.key].marker = Number(sel.value) || 0;
          saveSettings();
          drawSingleMarkerPreview(item.key);
        });

        var colInp = document.createElement('input');
        colInp.type = 'color';
        colInp.className = 'marker-color-input';
        colInp.value = settings.markers[item.key].col;
        colInp.addEventListener('input', function () {
          settings.markers[item.key].col = colInp.value;
          saveSettings();
          drawSingleMarkerPreview(item.key);
        });

        row.appendChild(lbl);
        row.appendChild(prevCanvas);
        row.appendChild(sel);
        row.appendChild(colInp);
        elMarkerList.appendChild(row);
      })(MARKER_ROWS[i]);
    }
  }

  function drawSingleMarkerPreview(key) {
    var canvas = markerPreviewCanvases.get(key);
    if (!canvas) return;
    var pctx = canvas.getContext('2d');
    pctx.clearRect(0, 0, canvas.width, canvas.height);
    var cfg = settings.markers[key];
    if (!cfg) return;
    drawMarkerOnCtx(pctx, 11, 11, cfg.col, cfg.marker, 1.15, 0, 'preview', 2.0);
  }

  function redrawAllMarkerPreviews() {
    markerPreviewCanvases.forEach(function (_, key) {
      drawSingleMarkerPreview(key);
    });
  }

  function syncSettingsUiFromModel() {
    elSignalSelect.value = settings.signalMode;
    elPollSelect.value = String(settings.pollMs);
    elIcoScale.value = String(settings.icoScale);
    elIcoScaleColonist.value = String(settings.icoScaleColonist);
    elValIcoScale.textContent = settings.icoScale.toFixed(2);
    elValIcoScaleColonist.textContent = settings.icoScaleColonist.toFixed(2);

    var inputs = elDrawer.querySelectorAll('[data-setting]');
    for (var i = 0; i < inputs.length; i++) {
      var inp = inputs[i];
      var key = inp.getAttribute('data-setting');
      if (inp.type === 'checkbox') {
        inp.checked = Boolean(settings[key]);
      } else if (inp.type === 'color') {
        inp.value = settings[key] || '#000000';
      }
    }

    buildMarkerRowsDom();
    redrawAllMarkerPreviews();
  }

  function bindSettingsEvents() {
    elSignalSelect.addEventListener('change', function () {
      settings.signalMode = elSignalSelect.value;
      saveSettings();
      updateHudAndOverlays();
    });

    elPollSelect.addEventListener('change', function () {
      settings.pollMs = normalizePollMs(elPollSelect.value);
      saveSettings();
      restartPolling();
    });

    elIcoScale.addEventListener('input', function () {
      settings.icoScale = Number(elIcoScale.value) || 1.0;
      elValIcoScale.textContent = settings.icoScale.toFixed(2);
      saveSettings();
    });

    elIcoScaleColonist.addEventListener('input', function () {
      settings.icoScaleColonist = Number(elIcoScaleColonist.value) || 1.0;
      elValIcoScaleColonist.textContent = settings.icoScaleColonist.toFixed(2);
      saveSettings();
    });

    var inputs = elDrawer.querySelectorAll('[data-setting]');
    for (var i = 0; i < inputs.length; i++) {
      (function (inp) {
        var key = inp.getAttribute('data-setting');
        var isTerrain = inp.getAttribute('data-terrain') === '1';
        var evName = inp.type === 'color' ? 'input' : 'change';
        inp.addEventListener(evName, function () {
          settings[key] = inp.type === 'checkbox' ? Boolean(inp.checked) : inp.value;
          saveSettings();
          if (isTerrain) {
            requestTerrainIfNeeded(true);
          }
          updateHudAndOverlays();
        });
      })(inputs[i]);
    }

    elBtnResetSettings.addEventListener('click', function () {
      settings = createDefaultSettings();
      saveSettings();
      syncSettingsUiFromModel();
      restartPolling();
      requestTerrainIfNeeded(true);
      updateHudAndOverlays();
    });
  }

  function applyI18n() {
    var nodes = document.querySelectorAll('[data-i18n]');
    for (var i = 0; i < nodes.length; i++) {
      var k = nodes[i].getAttribute('data-i18n');
      if (k) nodes[i].textContent = t(k);
    }
    var titled = document.querySelectorAll('[data-i18n-title]');
    for (var j = 0; j < titled.length; j++) {
      var tk = titled[j].getAttribute('data-i18n-title');
      if (tk) titled[j].setAttribute('title', t(tk));
    }
    var placeholders = document.querySelectorAll('[data-i18n-placeholder]');
    for (var p = 0; p < placeholders.length; p++) {
      var pk = placeholders[p].getAttribute('data-i18n-placeholder');
      if (pk) placeholders[p].setAttribute('placeholder', t(pk));
    }
    var ariaLabels = document.querySelectorAll('[data-i18n-aria-label]');
    for (var a = 0; a < ariaLabels.length; a++) {
      var ak = ariaLabels[a].getAttribute('data-i18n-aria-label');
      if (ak) ariaLabels[a].setAttribute('aria-label', t(ak));
    }
  }

  function applyTranslationsPayload(payload) {
    if (!payload || typeof payload !== 'object' || !payload.strings || typeof payload.strings !== 'object') {
      return;
    }
    var incoming = payload.strings;
    var keys = Object.keys(incoming);
    if (keys.length === 0) {
      return;
    }
    activeStrings = Object.assign({}, FALLBACK_STRINGS);
    for (var i = 0; i < keys.length; i++) {
      var k = keys[i];
      if (typeof incoming[k] === 'string' && incoming[k].length > 0) {
        activeStrings[k] = incoming[k];
      }
    }
    if (typeof payload.langCode === 'string' && payload.langCode.trim()) {
      document.documentElement.lang = payload.langCode.trim();
    }
    applyI18n();
    buildMarkerRowsDom();
    redrawAllMarkerPreviews();
    updateHudAndOverlays();
  }

  function loadNativeTranslations() {
    var requestedLang = getRequestedLangParam();
    var promise = null;

    if (window.OmniScreen && typeof window.OmniScreen.getTranslations === 'function') {
      var opts = requestedLang ? { lang: requestedLang } : undefined;
      promise = window.OmniScreen.getTranslations(I18N_PREFIX, opts);
    } else if (window.OmniScreen && typeof window.fetch === 'function') {
      var query = '?prefix=' + encodeURIComponent(I18N_PREFIX) +
        (requestedLang ? '&lang=' + encodeURIComponent(requestedLang) : '');
      promise = window
        .fetch(URL_OMNI_I18N + query, { method: 'GET', credentials: 'same-origin' })
        .then(function (res) {
          if (!res || !res.ok) return null;
          var ctype = res.headers && res.headers.get('content-type');
          if (ctype && ctype.toLowerCase().indexOf('json') < 0) return null;
          return res.json();
        })
        .catch(function (err) {
          console.debug('[MintMinimap] Optional OmniScreen i18n endpoint unavailable, using offline fallback:', err && err.message ? err.message : err);
          return null;
        });
    }

    if (!promise || typeof promise.then !== 'function') {
      return;
    }

    promise
      .then(function (payload) {
        applyTranslationsPayload(payload);
      })
      .catch(function (err) {
        console.debug('[MintMinimap] Failed to apply native translations, keeping offline fallback:', err && err.message ? err.message : err);
      });
  }

  function parseColorLuminance(raw) {
    if (!raw || typeof raw !== 'string') return null;
    var s = raw.trim().toLowerCase();
    if (!s) return null;
    var hex = s.match(/^#([0-9a-f]{3}|[0-9a-f]{6}|[0-9a-f]{8})$/);
    if (hex) {
      var h = hex[1];
      var r = h.length === 3 ? parseInt(h[0] + h[0], 16) : parseInt(h.slice(0, 2), 16);
      var g = h.length === 3 ? parseInt(h[1] + h[1], 16) : parseInt(h.slice(2, 4), 16);
      var b = h.length === 3 ? parseInt(h[2] + h[2], 16) : parseInt(h.slice(4, 6), 16);
      return (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255;
    }
    var rgb = s.match(/^rgba?\(\s*([\d.]+)\s*[,\s]\s*([\d.]+)\s*[,\s]\s*([\d.]+)/);
    if (rgb) {
      return (0.2126 * Number(rgb[1]) + 0.7152 * Number(rgb[2]) + 0.0722 * Number(rgb[3])) / 255;
    }
    return null;
  }

  // Adaptive icon polarity driven directly by CSS tokens (immune to color transition races)
  function syncIconContrast(tokens) {
    var root = document.documentElement;
    var cs = window.getComputedStyle(root);
    function readToken(name, fallback) {
      var v = (tokens && typeof tokens[name] === 'string' && tokens[name].trim()) ||
              (cs.getPropertyValue(name) || '').trim();
      return v || fallback;
    }
    function polarity(colorStr, fallbackPolarity) {
      var lum = parseColorLuminance(colorStr);
      if (lum === null) return fallbackPolarity;
      return lum < 0.45 ? 'dark' : 'light';
    }
    var isLightScheme = root.getAttribute('data-color-scheme') === 'light';
    var defaultRest = isLightScheme ? '#2c241b' : '#f2eee6';
    var defaultPrimary = isLightScheme ? '#fff9f0' : '#fff8e6';

    var btnText = readToken('--btn-text', defaultRest);
    var btnTextHover = readToken('--btn-text-hover', btnText);
    var primaryText = readToken('--btn-primary-text', defaultPrimary);
    var primaryTextHover = readToken('--btn-primary-text-hover', primaryText);

    var restPol = polarity(btnText, isLightScheme ? 'dark' : 'light');
    var activePol = polarity(primaryText, 'light');
    root.setAttribute('data-icon-rest', restPol);
    root.setAttribute('data-icon-hover', polarity(btnTextHover, restPol));
    root.setAttribute('data-icon-active', activePol);
    root.setAttribute('data-icon-active-hover', polarity(primaryTextHover, activePol));
  }

  function observeThemeStyleChanges() {
    if (typeof window.MutationObserver !== 'function') return;
    var rafPending = false;
    function scheduleSync() {
      if (rafPending) return;
      rafPending = true;
      window.requestAnimationFrame(function () {
        rafPending = false;
        syncIconContrast();
      });
    }
    var rootObserver = new window.MutationObserver(scheduleSync);
    rootObserver.observe(document.documentElement, {
      attributes: true,
      attributeFilter: ['data-theme', 'data-color-scheme', 'style']
    });
    if (document.head) {
      var headObserver = new window.MutationObserver(scheduleSync);
      headObserver.observe(document.head, {
        childList: true,
        subtree: true,
        characterData: true
      });
    }
  }

  // Polling & Lifecycle Management
  function stopPolling() {
    pollingActive = false;
    if (pollTimer) {
      clearTimeout(pollTimer);
      pollTimer = null;
    }
    if (camFlushTimer) {
      clearTimeout(camFlushTimer);
      camFlushTimer = null;
    }
    if (rafId) {
      window.cancelAnimationFrame(rafId);
      rafId = 0;
    }
    lastRenderMs = 0;
  }

  function startPolling() {
    stopPolling();
    if (!isVisible) return;
    pollingActive = true;
    fetchState();
    rafId = window.requestAnimationFrame(renderFrame);
  }

  function restartPolling() {
    if (isVisible) {
      startPolling();
    }
  }

  // OmniScreen SDK Integration (Tier L1 + Shared Bus, zero hard dependency)
  function initOmniScreenIntegration() {
    if (!window.OmniScreen) return;

    // Note: bridge.js returns { id, colorScheme, tokens } — read .id, never .theme
    if (typeof window.OmniScreen.onThemeChange === 'function') {
      window.OmniScreen.onThemeChange(function (info) {
        if (info && info.id) {
          document.documentElement.setAttribute('data-theme', info.id);
        }
        if (info && info.colorScheme) {
          document.documentElement.setAttribute('data-color-scheme', info.colorScheme);
        }
        syncIconContrast(info && info.tokens);
        window.requestAnimationFrame(function () { syncIconContrast(info && info.tokens); });
      }, { immediate: true });
    }

    if (typeof window.OmniScreen.onVisibilityChange === 'function') {
      window.OmniScreen.onVisibilityChange(function (ev) {
        var nextState = typeof ev === 'string'
          ? ev
          : (ev && ev.state) || (ev && ev.hidden ? 'hidden' : 'visible');
        var nextVis = nextState === 'visible';
        if (nextVis === isVisible) return;
        isVisible = nextVis;
        if (!isVisible) {
          stopPolling();
        } else {
          startPolling();
        }
      });
    }

    // Subscribe to lightweight pulse over OmniScreen's shared single SSE bus
    if (typeof window.OmniScreen.subscribe === 'function') {
      window.OmniScreen.subscribe('dubs-minimap.tick', function (payload) {
        if (!isVisible || !payload || typeof payload !== 'object') return;
        if (state && (payload.mapId !== state.mapId || payload.terrainVersion !== state.terrainVersion)) {
          terrainReloadQueued = true;
          fetchState();
        }
      });
    }
  }

  // Browser tab visibility fallback (when opened standalone)
  document.addEventListener('visibilitychange', function () {
    if (window.OmniScreen && window.OmniScreen.isEmbedded) return;
    isVisible = !document.hidden;
    if (!isVisible) {
      stopPolling();
    } else {
      startPolling();
    }
  });

  window.addEventListener('resize', resizeCanvas);

  // Boot
  applyI18n();
  syncSettingsUiFromModel();
  bindSettingsEvents();
  syncToolbarState();
  preloadNamedSprites();
  initOmniScreenIntegration();
  observeThemeStyleChanges();
  loadNativeTranslations();
  syncIconContrast();
  startPolling();
})();
