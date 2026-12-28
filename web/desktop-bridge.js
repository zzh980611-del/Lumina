/**
 * Lumina Emby Native Desktop Bridge
 * Communicates with LuminaEmby.exe built-in local host (Zero external runtime).
 */
window.luminaAPI = (function () {
  const DEFAULT_CONFIG = {
    theme: 'dark',
    servers: [],
    activeServerId: null,
    playback: {
      volume: 0.9,
      muted: false,
      speed: 1.0,
      preferDirectPlay: true,
      skipStep: 10,
      externalPlayerPath: ''
    },
    subtitles: {
      preset: 'classic',
      fontFamily: '"Microsoft YaHei UI", "PingFang SC", "Segoe UI", sans-serif',
      fontSize: 30,
      secondaryScale: 0.78,
      lineGap: 6,
      bottomOffset: 8,
      primaryColor: '#FFFFFF',
      secondaryColor: '#D6DAE3',
      strokeWidth: 2,
      strokeColor: '#000000',
      shadowBlur: 6,
      bgOpacity: 0.45,
      bgBlur: 4,
      bold: false,
      autoLoadCompanion: true
    },
    recentLocal: []
  };

  function deepMerge(target, source) {
    const out = { ...target };
    if (source && typeof source === 'object' && !Array.isArray(source)) {
      for (const k of Object.keys(source)) {
        if (source[k] && typeof source[k] === 'object' && !Array.isArray(source[k]) && target[k]) {
          out[k] = deepMerge(target[k], source[k]);
        } else {
          out[k] = source[k];
        }
      }
    }
    return out;
  }

  async function postJson(url, body) {
    const res = await fetch(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body || {})
    });
    return res.json();
  }

  // Heartbeat + clean shutdown beacon for LuminaEmby.exe lifecycle
  function sendHeartbeat() {
    fetch('/api/heartbeat', { method: 'POST', keepalive: true }).catch(() => {});
  }
  sendHeartbeat();
  setInterval(sendHeartbeat, 3000);
  window.addEventListener('beforeunload', () => {
    try { navigator.sendBeacon('/api/shutdown', '{}'); } catch {}
  });

  // Listen to Windows dark/light preference changes
  const mq = window.matchMedia('(prefers-color-scheme: dark)');
  const themeCallbacks = [];
  mq.addEventListener('change', (e) => {
    const eff = e.matches ? 'dark' : 'light';
    themeCallbacks.forEach((cb) => cb(eff));
  });

  const fsCallbacks = [];
  document.addEventListener('fullscreenchange', () => {
    const isFs = Boolean(document.fullscreenElement);
    fsCallbacks.forEach((cb) => cb(isFs));
  });

  return {
    getNativeTheme: async () => {
      try {
        const res = await fetch('/api/system-theme');
        const json = await res.json();
        return json.theme === 'light' ? 'light' : 'dark';
      } catch {
        return mq.matches ? 'dark' : 'light';
      }
    },
    onSystemThemeChanged: (cb) => themeCallbacks.push(cb),
    setThemeColorMeta: (effectiveTheme) => {
      const meta = document.getElementById('themeColorMeta');
      if (meta) meta.setAttribute('content', effectiveTheme === 'light' ? '#f3f3f3' : '#202020');
    },

    setFullScreen: async (flag) => {
      try {
        if (flag && !document.fullscreenElement) {
          await document.documentElement.requestFullscreen();
        } else if (!flag && document.fullscreenElement) {
          await document.exitFullscreen();
        }
      } catch {}
      return Boolean(document.fullscreenElement);
    },
    onFullScreenChanged: (cb) => fsCallbacks.push(cb),

    getConfig: async () => {
      try {
        const res = await fetch('/api/config');
        const saved = await res.json();
        return deepMerge(DEFAULT_CONFIG, saved);
      } catch {
        return JSON.parse(JSON.stringify(DEFAULT_CONFIG));
      }
    },
    saveConfig: async (cfg) => {
      try {
        await postJson('/api/config', cfg);
        return true;
      } catch {
        return false;
      }
    },

    embyRequest: (opts) => postJson('/api/emby-proxy', opts),

    openVideoDialog: async () => {
      const res = await fetch('/api/dialog/open-video', { method: 'POST' });
      return res.json();
    },
    openSubtitleDialog: async () => {
      const res = await fetch('/api/dialog/open-subtitle', { method: 'POST' });
      return res.json();
    },
    selectExternalPlayer: async () => {
      const res = await fetch('/api/dialog/select-external-player', { method: 'POST' });
      const json = await res.json();
      return json ? json.path : null;
    },
    readFileBuffer: async (filePath) => {
      const json = await postJson('/api/read-file', { filePath });
      if (!json.ok) return json;
      const binStr = atob(json.base64);
      const bytes = new Uint8Array(binStr.length);
      for (let i = 0; i < binStr.length; i++) bytes[i] = binStr.charCodeAt(i);
      return { ok: true, data: bytes, name: json.name };
    },
    findCompanionSubtitles: (videoPath) => postJson('/api/companion-subtitles', { videoPath }),
    getLocalStreamUrl: (filePath) => `/api/local-stream?path=${encodeURIComponent(filePath)}`,
    saveScreenshot: (payload) => postJson('/api/dialog/save-screenshot', payload),
    saveTextFile: (payload) => postJson('/api/dialog/save-text', payload),
    launchExternalPlayer: (payload) => postJson('/api/launch-external', payload)
  };
})();
